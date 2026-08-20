using System.Diagnostics;
using System.Text.Json;
using ModelContextProtocol.Client;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.TestHarness.Core;

return await HarnessCli.RunAsync(args);

internal static class HarnessCli
{
    private const int UsageError = 2;
    private const int ContractError = 3;
    private const int FixtureError = 4;
    private const int RuntimeError = 5;

    public static async Task<int> RunAsync(string[] args)
    {
        try
        {
            if (args.Length == 0) return Fail(UsageError, "COMMAND_REQUIRED", Usage());
            var paths = HarnessPaths.Discover();
            var command = args[0];
            var subcommand = args.Length > 1 && !args[1].StartsWith("--", StringComparison.Ordinal) ? args[1] : null;
            var optionStart = subcommand == null ? 1 : 2;
            var options = CliOptions.Parse(args.Skip(optionStart).ToArray());

            return (command, subcommand) switch
            {
                ("catalog", "sync") => await CatalogSync(paths, options),
                ("catalog", "validate") => CatalogValidate(paths),
                ("list", _) => List(paths, options),
                ("plan", _) => Plan(paths, options),
                ("fixture", "ensure") => await FixtureEnsure(paths, options),
                ("seed", "import") => SeedImport(paths, options),
                ("review", "prepare") => ReviewPrepare(paths, options),
                ("review", "show") => ReviewShow(paths, options),
                ("review", "demonstrate") => ReviewDemonstrate(paths, options),
                ("review", "record") => ReviewRecord(paths, options),
                ("run", _) => await RunScenario(paths, options),
                ("report", _) => Report(paths, options),
                _ => Fail(UsageError, "COMMAND_UNKNOWN", Usage())
            };
        }
        catch (Exception exception)
        {
            return Fail(RuntimeError, ErrorCode(exception), exception.Message);
        }
    }

    private static async Task<int> CatalogSync(HarnessPaths paths, CliOptions options)
    {
        var server = options.Required("server");
        await using var client = await McpHarnessToolClient.StartAsync(server, paths.RepositoryRoot);
        var discovered = await client.ListToolsAsync();
        var upstreamSource = ReadUpstreamProgram(paths.RepositoryRoot);
        var upstreamTools = CatalogService.ReadToolNamesFromProgramText(upstreamSource.Split('\n'));
        var upstreamFingerprints = CatalogService.ReadToolFingerprints(upstreamSource.Split('\n'));
        var localFingerprints = CatalogService.ReadToolFingerprints(File.ReadLines(paths.ProgramSourcePath));
        var modified = upstreamTools
            .Where(name => localFingerprints.TryGetValue(name, out var local) &&
                           upstreamFingerprints.TryGetValue(name, out var upstream) &&
                           !string.Equals(local, upstream, StringComparison.Ordinal))
            .ToHashSet(StringComparer.Ordinal);
        var service = new CatalogService();
        var catalog = service.Sync(discovered, service.Load(paths.CatalogPath), CatalogService.ReadToolsets(paths.ProgramSourcePath), upstreamTools, modified);
        EnrichCatalogFromScenarios(paths, catalog);
        service.Save(paths.CatalogPath, catalog);
        var goldenCount = CountGoldenTools(paths.GoldenToolsPath);
        return Ok(new
        {
            command = "catalog sync",
            catalog = Path.GetRelativePath(paths.RepositoryRoot, paths.CatalogPath).Replace('\\', '/'),
            actual_count = catalog.SourceToolCount,
            source_wrapper_count = catalog.SourceWrapperCount,
            gated_tools = catalog.GatedTools,
            golden_count = goldenCount,
            drift = catalog.SourceToolCount - goldenCount,
            fork_only = catalog.Tools.Count(tool => tool.Provenance == "fork")
            , modified_in_fork = catalog.Tools.Count(tool => tool.Provenance == "modified_in_fork")
        });
    }

    private static int CatalogValidate(HarnessPaths paths)
    {
        var issues = new ContractValidator().ValidateAll(paths);
        if (issues.Count > 0) return Fail(ContractError, "CONTRACT_VALIDATION_FAILED", issues);
        return Ok(new { command = "catalog validate", valid = true, issues = Array.Empty<object>() });
    }

    private static int List(HarnessPaths paths, CliOptions options)
    {
        var catalog = new CatalogService().Load(paths.CatalogPath);
        var toolset = options.Optional("toolset");
        var reviewStatus = options.Optional("review-status");
        var tools = catalog.Tools
            .Where(tool => toolset == null || tool.Toolset == toolset)
            .Where(tool => reviewStatus == null || tool.ReviewStatus == reviewStatus)
            .ToArray();
        return Ok(new { count = tools.Length, tools });
    }

    private static int Plan(HarnessPaths paths, CliOptions options)
    {
        var scenarioId = options.Required("scenario");
        var revitYear = options.RequiredInt("revit");
        var scenario = new ScenarioRunner(paths).LoadScenario(scenarioId);
        var fixture = scenario.FixtureId == null ? null : new FixtureStore(paths).Resolve(scenario.FixtureId, revitYear);
        return Ok(new
        {
            scenario,
            revit_year = revitYear,
            fixture = fixture == null ? null : new { fixture.Exists, fixture.ErrorCode, fixture.ModelPath, fixture.ManifestPath },
            calls = scenario.ObservationsBefore.Concat(scenario.Act == null ? Array.Empty<ToolCallSpec>() : new[] { scenario.Act }).Concat(scenario.ObservationsAfter)
        });
    }

    private static async Task<int> FixtureEnsure(HarnessPaths paths, CliOptions options)
    {
        var fixtureId = options.Required("fixture");
        var revitYear = options.RequiredInt("revit");
        var store = new FixtureStore(paths);
        var recipe = store.LoadRecipe(fixtureId);
        if (!recipe.SupportedVersions.Contains(revitYear)) return Fail(FixtureError, "FIXTURE_REVIT_VERSION_UNSUPPORTED", new { fixtureId, revitYear });
        var resolution = store.Resolve(fixtureId, revitYear);
        if (!resolution.Exists && recipe.Kind == "generated" && options.Optional("no-generate") != "true")
        {
            var script = Path.Combine(paths.RepositoryRoot, ".zbt-dev", "tools", "New-RvtMcpFixtureSeeds.ps1");
            var info = new ProcessStartInfo("powershell.exe")
            {
                WorkingDirectory = paths.RepositoryRoot,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true
            };
            info.ArgumentList.Add("-ExecutionPolicy");
            info.ArgumentList.Add("Bypass");
            info.ArgumentList.Add("-File");
            info.ArgumentList.Add(script);
            info.ArgumentList.Add("-RevitVersions");
            info.ArgumentList.Add(revitYear.ToString());
            info.ArgumentList.Add("-FixtureIds");
            info.ArgumentList.Add(fixtureId);
            using var process = Process.Start(info) ?? throw new InvalidOperationException("FIXTURE_GENERATOR_START_FAILED");
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            var generatorOutput = await stdoutTask;
            var generatorError = await stderrTask;
            if (process.ExitCode != 0)
                return Fail(FixtureError, "FIXTURE_GENERATOR_FAILED", new { output = generatorOutput, error = generatorError });
            resolution = store.Resolve(fixtureId, revitYear);
        }
        if (!resolution.Exists && recipe.Kind == "seeded" && options.Optional("no-download") != "true")
        {
            try
            {
                var imported = await new SeedReleaseService(paths).DownloadAndImportAsync(fixtureId, revitYear);
                if (imported.Rejected.Count > 0)
                    return Fail(FixtureError, "SEED_RELEASE_IMPORT_FAILED", imported);
                resolution = store.Resolve(fixtureId, revitYear);
            }
            catch (InvalidOperationException exception) when (exception.Message.StartsWith("SEED_RELEASE_", StringComparison.Ordinal))
            {
                return Fail(FixtureError, ErrorCode(exception), new
                {
                    fixture = fixtureId,
                    revit_year = revitYear,
                    seed_import = "seed import --from <directory>"
                });
            }
        }
        if (!resolution.Exists)
            return Fail(FixtureError, recipe.Kind == "seeded" ? "LEGACY_SEED_NOT_AVAILABLE" : resolution.ErrorCode ?? "FIXTURE_NOT_AVAILABLE", new
            {
                fixture = fixtureId,
                revit_year = revitYear,
                generator = ".zbt-dev/tools/New-RvtMcpFixtureSeeds.ps1",
                seed_import = "seed import --from <directory>"
            });
        return Ok(new { cache_hit = true, resolution.ModelPath, resolution.ManifestPath, resolution.Manifest });
    }

    private static int SeedImport(HarnessPaths paths, CliOptions options)
    {
        var result = new FixtureStore(paths).ImportSeeds(options.Required("from"));
        if (result.Rejected.Count > 0) return Fail(FixtureError, "SEED_IMPORT_PARTIAL_FAILURE", result);
        return Ok(result);
    }

    private static int ReviewPrepare(HarnessPaths paths, CliOptions options)
    {
        var service = new ReviewService(paths, new CatalogService());
        var preparation = service.Prepare(options.Required("tool"), options.OptionalInt("revit"));
        return Ok(new { preparation.Tool.Tool, preparation.Tool.ReviewStatus, dossier = preparation.DossierPath });
    }

    private static int ReviewShow(HarnessPaths paths, CliOptions options)
    {
        var tool = options.Required("tool");
        return Ok(new { tool, dossier = new ReviewService(paths, new CatalogService()).Show(tool) });
    }

    private static int ReviewRecord(HarnessPaths paths, CliOptions options)
    {
        var item = new ReviewService(paths, new CatalogService()).RecordDecision(
            options.Required("tool"), options.Required("decision"), options.Optional("approved-by") ?? string.Empty, options.Optional("note") ?? string.Empty);
        return Ok(new { item.Tool, item.ReviewStatus, item.Decision, item.DecisionNote, item.DecisionRecordedUtc });
    }

    private static int ReviewDemonstrate(HarnessPaths paths, CliOptions options)
    {
        var item = new ReviewService(paths, new CatalogService()).RecordDemonstration(
            options.Required("tool"), options.Required("run"), options.Optional("recommendation") ?? "Потребує обговорення з користувачем.");
        return Ok(new { item.Tool, item.ReviewStatus, item.TestStatus, item.Recommendation, item.Dossier });
    }

    private static async Task<int> RunScenario(HarnessPaths paths, CliOptions options)
    {
        var scenarioId = options.Optional("scenario");
        var tool = options.Optional("tool");
        var profile = options.Optional("profile");
        var scenarios = Directory.EnumerateFiles(paths.ScenarioRoot, "*.json", SearchOption.AllDirectories)
            .Select(path => JsonConvert.DeserializeObject<ScenarioDefinition>(File.ReadAllText(path)))
            .Where(item => item != null)
            .Cast<ScenarioDefinition>()
            .Where(item => scenarioId == null || item.Id == scenarioId)
            .Where(item => tool == null || item.Tool == tool)
            .Where(item => profile == null || item.Profile == profile)
            .ToArray();
        if (scenarios.Length == 0) return Fail(UsageError, "SCENARIO_NOT_FOUND", new { scenarioId, tool, profile });
        if (scenarios.Length > 1) return Fail(UsageError, "SCENARIO_SELECTION_AMBIGUOUS", scenarios.Select(item => item.Id).ToArray());
        var revitYear = options.OptionalInt("revit");
        var server = options.Required("server");
        await using var client = await McpHarnessToolClient.StartAsync(server, paths.RepositoryRoot);
        var selectedTarget = await client.SelectTargetAsync(revitYear, options.Optional("target"));
        var rerun = $".zbt-dev/tools/Invoke-RvtMcpTestHarness.ps1 run --scenario {scenarios[0].Id}" +
                    (revitYear.HasValue ? $" --revit {revitYear.Value}" : string.Empty) +
                    $" --server \"{Path.GetFullPath(server)}\"";
        var result = await new ScenarioRunner(paths).RunAsync(scenarios[0], revitYear, client, rerun, targetId: selectedTarget);
        if (!result.Success) return Fail(RuntimeError, result.ErrorCode ?? "SCENARIO_FAILED", result);
        return Ok(result);
    }

    private static int Report(HarnessPaths paths, CliOptions options)
    {
        var runId = options.Required("run");
        var runDirectory = Path.GetFullPath(Path.Combine(paths.RunRoot, runId));
        if (!runDirectory.StartsWith(Path.GetFullPath(paths.RunRoot), StringComparison.OrdinalIgnoreCase))
            return Fail(UsageError, "RUN_ID_INVALID", runId);
        var resultPath = Path.Combine(runDirectory, "result.json");
        if (!File.Exists(resultPath)) return Fail(UsageError, "RUN_NOT_FOUND", runId);
        var result = JsonConvert.DeserializeObject<RunResult>(File.ReadAllText(resultPath))!;
        new ReportRenderer().WriteAll(runDirectory, result);
        return Ok(new { run_id = runId, result = resultPath, junit = Path.Combine(runDirectory, "junit.xml"), html = Path.Combine(runDirectory, "index.html") });
    }

    private static string ReadUpstreamProgram(string repositoryRoot)
    {
        var info = new ProcessStartInfo("git", "show upstream/master:src/server/Program.cs")
        {
            WorkingDirectory = repositoryRoot,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        using var process = Process.Start(info) ?? throw new InvalidOperationException("GIT_START_FAILED");
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        if (process.ExitCode != 0) throw new InvalidOperationException("UPSTREAM_SOURCE_UNAVAILABLE");
        return output;
    }

    private static int CountGoldenTools(string path)
    {
        var token = JToken.Parse(File.ReadAllText(path));
        return token is JArray array ? array.Count : token["tools"]?.Count() ?? 0;
    }

    private static void EnrichCatalogFromScenarios(HarnessPaths paths, ToolCatalogDocument catalog)
    {
        if (!Directory.Exists(paths.ScenarioRoot)) return;
        var scenarios = Directory.EnumerateFiles(paths.ScenarioRoot, "*.json", SearchOption.AllDirectories)
            .Select(path => JsonConvert.DeserializeObject<ScenarioDefinition>(File.ReadAllText(path)))
            .Where(item => item != null)
            .Cast<ScenarioDefinition>()
            .GroupBy(item => item.Tool, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => group
                    .OrderBy(item => item.Tags.Contains("negative", StringComparer.Ordinal) ? 1 : 0)
                    .ThenBy(item => item.Profile == "review" ? 0 : 1)
                    .ThenBy(item => item.Id, StringComparer.Ordinal)
                    .First(),
                StringComparer.Ordinal);
        foreach (var tool in catalog.Tools)
        {
            if (!scenarios.TryGetValue(tool.Tool, out var scenario)) continue;
            tool.Profile = scenario.Profile;
            tool.Fixture = scenario.FixtureId;
            if (tool.TestStatus == "missing") tool.TestStatus = "ready";
        }
    }

    private static int Ok(object value)
    {
        Console.WriteLine(JsonConvert.SerializeObject(new { ok = true, value }, Formatting.Indented));
        return 0;
    }

    private static int Fail(int exitCode, string code, object? details)
    {
        Console.WriteLine(JsonConvert.SerializeObject(new { ok = false, error = new { code, details } }, Formatting.Indented));
        return exitCode;
    }

    private static string ErrorCode(Exception exception)
    {
        var message = exception.Message;
        var index = message.IndexOf(':');
        return index > 0 ? message[..index] : "HARNESS_ERROR";
    }

    private static string Usage() => "catalog sync|validate; list; plan; fixture ensure; seed import; review prepare|show|demonstrate|record; run; report";
}

internal sealed class McpHarnessToolClient : IHarnessToolClient
{
    private readonly McpClient _client;

    private McpHarnessToolClient(McpClient client) => _client = client;

    public static async Task<McpHarnessToolClient> StartAsync(string serverPath, string workingDirectory)
    {
        var fullPath = Path.GetFullPath(serverPath);
        if (!File.Exists(fullPath)) throw new FileNotFoundException("MCP_SERVER_NOT_FOUND", fullPath);
        var isDll = string.Equals(Path.GetExtension(fullPath), ".dll", StringComparison.OrdinalIgnoreCase);
        var transport = new StdioClientTransport(new StdioClientTransportOptions
        {
            Name = "rvt-mcp-test-harness",
            Command = isDll ? "dotnet" : fullPath,
            Arguments = isDll ? new[] { fullPath } : Array.Empty<string>(),
            WorkingDirectory = workingDirectory,
            EnvironmentVariables = new Dictionary<string, string?>
            {
                ["BIMWRIGHT_TOOLSETS"] = "all",
                ["BIMWRIGHT_ENABLE_ADAPTIVE_BAKE"] = "false"
            }
        });
        return new McpHarnessToolClient(await McpClient.CreateAsync(transport));
    }

    public async Task<IReadOnlyList<DiscoveredTool>> ListToolsAsync()
    {
        var tools = await _client.ListToolsAsync();
        return tools.Select(tool =>
        {
            var protocol = JObject.Parse(System.Text.Json.JsonSerializer.Serialize(tool.ProtocolTool));
            return new DiscoveredTool
            {
                Name = tool.Name,
                Title = protocol.Value<string>("title"),
                Description = tool.Description,
                InputSchema = protocol["inputSchema"],
                OutputSchema = protocol["outputSchema"],
                Annotations = protocol["annotations"] as JObject
            };
        }).ToArray();
    }

    public async Task<string?> SelectTargetAsync(int? revitYear, string? explicitTarget)
    {
        if (!revitYear.HasValue && string.IsNullOrWhiteSpace(explicitTarget)) return null;
        var available = await CallAsync("revit_list_available_targets", new JObject(), CancellationToken.None);
        if (available?.Value<bool?>("is_error") == true)
            throw new InvalidOperationException("REVIT_TARGET_DISCOVERY_FAILED");
        var targets = available?.SelectToken("$.data.targets") as JArray ?? new JArray();
        var matches = targets.OfType<JObject>()
            .Where(target => string.IsNullOrWhiteSpace(explicitTarget)
                ? target.Value<string>("year") == revitYear?.ToString()
                : target.Value<string>("target_id") == explicitTarget)
            .ToArray();
        if (matches.Length == 0) throw new InvalidOperationException("REVIT_TARGET_NOT_FOUND");
        if (matches.Length > 1) throw new InvalidOperationException("REVIT_TARGET_AMBIGUOUS: pass --target <target_id>");
        var selected = matches[0];
        if (revitYear.HasValue && selected.Value<string>("year") != revitYear.Value.ToString())
            throw new InvalidOperationException("REVIT_TARGET_YEAR_MISMATCH");
        var targetId = selected.Value<string>("target_id") ?? throw new InvalidOperationException("REVIT_TARGET_ID_MISSING");
        var switched = await CallAsync(
            "revit_switch_target",
            new JObject { ["target_id"] = targetId, ["verify"] = false },
            CancellationToken.None);
        if (switched?.Value<bool?>("is_error") == true || switched?.SelectToken("$.data.ok")?.Value<bool?>() != true)
            throw new InvalidOperationException("REVIT_TARGET_SWITCH_FAILED");
        var handshake = await CallAsync("revit_list_documents", new JObject(), CancellationToken.None);
        if (handshake?.Value<bool?>("is_error") == true)
            throw new InvalidOperationException("REVIT_TARGET_UNAVAILABLE");
        return targetId;
    }

    public async Task<JToken?> CallAsync(string tool, JObject arguments, CancellationToken cancellationToken)
    {
        var dictionary = arguments.Properties().ToDictionary(property => property.Name, property => ToClr(property.Value), StringComparer.Ordinal);
        var response = await _client.CallToolAsync(tool, dictionary!, cancellationToken: cancellationToken);
        var protocol = JObject.Parse(System.Text.Json.JsonSerializer.Serialize(response));
        var text = protocol["content"]?.FirstOrDefault()?["text"]?.Value<string>();
        JToken? data = null;
        if (!string.IsNullOrWhiteSpace(text))
        {
            try { data = JToken.Parse(text); }
            catch { data = new JValue(text); }
        }
        var wrappedError = data?.Type == JTokenType.String &&
                           data.Value<string>()?.StartsWith("Error:", StringComparison.OrdinalIgnoreCase) == true;
        return new JObject
        {
            ["is_error"] = (protocol.Value<bool?>("isError") ?? false) || wrappedError,
            ["data"] = data,
            ["structured_content"] = protocol["structuredContent"],
            ["content"] = protocol["content"]
        };
    }

    public ValueTask DisposeAsync() => _client.DisposeAsync();

    private static object? ToClr(JToken token) => token switch
    {
        JObject obj => obj.Properties().ToDictionary(property => property.Name, property => ToClr(property.Value), StringComparer.Ordinal),
        JArray array => array.Select(ToClr).ToArray(),
        JValue value => value.Value,
        _ => token.ToString(Formatting.None)
    };
}

internal sealed class CliOptions
{
    private readonly Dictionary<string, string> _values = new(StringComparer.Ordinal);

    public static CliOptions Parse(string[] args)
    {
        var result = new CliOptions();
        for (var index = 0; index < args.Length; index++)
        {
            var current = args[index];
            if (!current.StartsWith("--", StringComparison.Ordinal)) throw new InvalidOperationException($"OPTION_INVALID:{current}");
            var key = current[2..];
            if (index + 1 >= args.Length || args[index + 1].StartsWith("--", StringComparison.Ordinal))
                result._values[key] = "true";
            else result._values[key] = args[++index];
        }
        return result;
    }

    public string Required(string key) => Optional(key) ?? throw new InvalidOperationException($"OPTION_REQUIRED:{key}");
    public int RequiredInt(string key) => int.TryParse(Required(key), out var value) ? value : throw new InvalidOperationException($"OPTION_INTEGER_REQUIRED:{key}");
    public string? Optional(string key) => _values.TryGetValue(key, out var value) ? value : null;
    public int? OptionalInt(string key) => Optional(key) is { } text && int.TryParse(text, out var value) ? value : null;
}
