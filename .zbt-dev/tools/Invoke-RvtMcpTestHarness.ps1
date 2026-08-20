[CmdletBinding()]
param(
    [Parameter(ValueFromRemainingArguments = $true)]
    [string[]]$HarnessArguments
)

$ErrorActionPreference = 'Stop'
$repoRoot = [System.IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..\..'))
$project = Join-Path $repoRoot 'tests\RvtMcp.TestHarness.Cli\RvtMcp.TestHarness.Cli.csproj'

Push-Location $repoRoot
try {
    & dotnet run --project $project --no-restore -- @HarnessArguments
    exit $LASTEXITCODE
}
finally {
    Pop-Location
}
