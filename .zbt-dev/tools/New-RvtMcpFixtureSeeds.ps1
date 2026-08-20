[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [int[]]$RevitVersions,
    [string[]]$FixtureIds,
    [string]$OutputDirectory,
    [int]$TimeoutSeconds = 900
)

$ErrorActionPreference = 'Stop'
$repoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$recipeRoot = Join-Path $repoRoot 'tests\TestHarness\fixtures\recipes'
$project = Join-Path $repoRoot 'tests\RvtMcp.FixtureGenerator\RvtMcp.FixtureGenerator.csproj'
$builderVersion = '1.0.0'
if ([string]::IsNullOrWhiteSpace($OutputDirectory)) {
    $OutputDirectory = Join-Path $repoRoot '.zbt-dev\models\fixtures'
}
$OutputDirectory = [System.IO.Path]::GetFullPath($OutputDirectory)

function Get-RevitExecutable {
    param([int]$Year)
    $candidates = @(
        "C:\Program Files\Autodesk\Revit $Year\Revit.exe"
    )
    foreach ($candidate in $candidates) {
        if (Test-Path -LiteralPath $candidate) { return $candidate }
    }
    return $null
}

if (-not $RevitVersions -or $RevitVersions.Count -eq 0) {
    $RevitVersions = 2019..2027 | Where-Object { Get-RevitExecutable $_ }
}
if (-not $RevitVersions -or $RevitVersions.Count -eq 0) {
    throw 'No supported Revit installation was found.'
}

$recipes = Get-ChildItem -LiteralPath $recipeRoot -Filter '*.json' -File |
    ForEach-Object {
        $recipe = Get-Content -LiteralPath $_.FullName -Raw | ConvertFrom-Json
        [pscustomobject]@{ Path = $_.FullName; Recipe = $recipe }
    } |
    Where-Object { $_.Recipe.kind -eq 'generated' }
if ($FixtureIds -and $FixtureIds.Count -gt 0) {
    $wanted = [System.Collections.Generic.HashSet[string]]::new([string[]]$FixtureIds, [System.StringComparer]::Ordinal)
    $recipes = @($recipes | Where-Object { $wanted.Contains([string]$_.Recipe.id) })
}
if (-not $recipes -or $recipes.Count -eq 0) {
    throw 'No generated fixture recipes matched the request.'
}

$plan = foreach ($year in $RevitVersions) {
    $executable = Get-RevitExecutable $year
    $supported = @($recipes | Where-Object { @($_.Recipe.supported_versions) -contains $year })
    [pscustomobject]@{
        revit_year = $year
        executable = $executable
        fixtures = @($supported.Recipe.id)
        output_directory = $OutputDirectory
    }
}
if ($WhatIfPreference) {
    [pscustomobject]@{ ok = $true; what_if = $true; plan = @($plan) } | ConvertTo-Json -Depth 8
    exit 0
}

$results = [System.Collections.Generic.List[object]]::new()
foreach ($entry in $plan) {
    $year = [int]$entry.revit_year
    if ([string]::IsNullOrWhiteSpace([string]$entry.executable)) {
        $results.Add([pscustomobject]@{ revit_year = $year; success = $false; error_code = 'REVIT_NOT_INSTALLED' })
        continue
    }
    if (-not $entry.fixtures -or $entry.fixtures.Count -eq 0) {
        $results.Add([pscustomobject]@{ revit_year = $year; success = $true; skipped = $true; reason = 'NO_SUPPORTED_FIXTURES' })
        continue
    }

    $running = Get-CimInstance Win32_Process -Filter "Name = 'Revit.exe'" -ErrorAction SilentlyContinue |
        Where-Object { $_.ExecutablePath -eq $entry.executable }
    if ($running) {
        $results.Add([pscustomobject]@{ revit_year = $year; success = $false; error_code = 'REVIT_ALREADY_RUNNING'; pids = @($running.ProcessId) })
        continue
    }

    $requestId = [guid]::NewGuid().ToString('N')
    $artifactRoot = Join-Path $repoRoot ".zbt-dev\artifacts\fixture-generator\$year\$requestId"
    $requestRoot = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) "RvtMcp\fixture-generator\$year\$requestId"
    $resultPath = Join-Path $requestRoot 'result.json'
    $logPath = Join-Path $requestRoot 'generator.log'
    $addinBase = Join-Path ([Environment]::GetFolderPath('ApplicationData')) "Autodesk\Revit\Addins\$year"
    $addinRoot = Join-Path $addinBase "RvtMcpFixtureGenerator-$requestId"
    $addinManifest = Join-Path $addinBase "RvtMcpFixtureGenerator-$requestId.addin"
    $previousRequest = [Environment]::GetEnvironmentVariable('RVT_MCP_FIXTURE_REQUEST', 'Process')

    try {
        New-Item -ItemType Directory -Path $artifactRoot, $requestRoot, $addinRoot -Force | Out-Null
        & dotnet publish $project -c Release -o $artifactRoot -p:RevitVersion=$year --nologo
        if ($LASTEXITCODE -ne 0) { throw "Generator build failed for Revit $year." }

        $generatorDll = Join-Path $artifactRoot 'RvtMcp.FixtureGenerator.dll'
        Copy-Item -LiteralPath $generatorDll -Destination $addinRoot -Force
        $newtonsoft = Join-Path $artifactRoot 'Newtonsoft.Json.dll'
        if (Test-Path -LiteralPath $newtonsoft) {
            Copy-Item -LiteralPath $newtonsoft -Destination $addinRoot -Force
        }
        $deployedDll = Join-Path $addinRoot 'RvtMcp.FixtureGenerator.dll'
        $addinXml = @"
<?xml version="1.0" encoding="utf-8" standalone="no"?>
<RevitAddIns>
  <AddIn Type="Application">
    <Name>RvtMcp Fixture Generator</Name>
    <Assembly>$deployedDll</Assembly>
    <AddInId>3D0AE968-7A83-49A0-92F4-671CCEA9A2B7</AddInId>
    <FullClassName>RvtMcp.FixtureGenerator.FixtureGeneratorApplication</FullClassName>
    <VendorId>BIMWRIGHT</VendorId>
    <VendorDescription>Disposable rvt-mcp test fixture generator</VendorDescription>
  </AddIn>
</RevitAddIns>
"@
        Set-Content -LiteralPath $addinManifest -Value $addinXml -Encoding UTF8

        $recipePaths = @($recipes | Where-Object { @($_.Recipe.supported_versions) -contains $year } | ForEach-Object Path)
        $request = [ordered]@{
            schema_version = 1
            request_id = $requestId
            revit_year = $year
            output_directory = $OutputDirectory
            builder_version = $builderVersion
            recipe_paths = $recipePaths
            result_path = $resultPath
            log_path = $logPath
        }
        $requestPath = Join-Path $requestRoot 'request.json'
        $request | ConvertTo-Json -Depth 8 | Set-Content -LiteralPath $requestPath -Encoding UTF8
        [Environment]::SetEnvironmentVariable('RVT_MCP_FIXTURE_REQUEST', $requestPath, 'Process')

        $process = Start-Process -FilePath $entry.executable -ArgumentList '/nosplash' -PassThru
        $deadline = [DateTime]::UtcNow.AddSeconds($TimeoutSeconds)
        while (-not (Test-Path -LiteralPath $resultPath) -and -not $process.HasExited -and [DateTime]::UtcNow -lt $deadline) {
            Start-Sleep -Seconds 1
            $process.Refresh()
        }
        if (-not (Test-Path -LiteralPath $resultPath)) {
            $code = if ([DateTime]::UtcNow -ge $deadline) { 'GENERATOR_TIMEOUT' } else { 'GENERATOR_EXITED_WITHOUT_RESULT' }
            throw "$code`: Revit $year did not produce result.json."
        }
        $generatorResult = Get-Content -LiteralPath $resultPath -Raw | ConvertFrom-Json
        $results.Add([pscustomobject]@{
            revit_year = $year
            success = [bool]$generatorResult.success
            result_path = $resultPath
            log_path = $logPath
            items = @($generatorResult.items)
        })
    }
    catch {
        $results.Add([pscustomobject]@{
            revit_year = $year
            success = $false
            error_code = 'GENERATOR_FAILED'
            error = $_.Exception.Message
            result_path = $resultPath
            log_path = $logPath
        })
    }
    finally {
        [Environment]::SetEnvironmentVariable('RVT_MCP_FIXTURE_REQUEST', $previousRequest, 'Process')
        $resolvedBase = [System.IO.Path]::GetFullPath($addinBase).TrimEnd('\') + '\'
        $resolvedRoot = [System.IO.Path]::GetFullPath($addinRoot)
        if ($resolvedRoot.StartsWith($resolvedBase, [System.StringComparison]::OrdinalIgnoreCase) -and
            [System.IO.Path]::GetFileName($resolvedRoot).StartsWith('RvtMcpFixtureGenerator-', [System.StringComparison]::Ordinal)) {
            Remove-Item -LiteralPath $resolvedRoot -Recurse -Force -ErrorAction SilentlyContinue
        }
        if (Test-Path -LiteralPath $addinManifest) {
            Remove-Item -LiteralPath $addinManifest -Force -ErrorAction SilentlyContinue
        }
    }
}

$success = @($results | Where-Object { -not $_.success }).Count -eq 0
[pscustomobject]@{ ok = $success; output_directory = $OutputDirectory; results = @($results) } | ConvertTo-Json -Depth 12
if (-not $success) { exit 1 }
