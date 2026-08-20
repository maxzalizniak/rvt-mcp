using System.Diagnostics;
using Newtonsoft.Json.Linq;

namespace RvtMcp.TestHarness.Core;

public interface IHarnessToolClient : IAsyncDisposable
{
    Task<JToken?> CallAsync(string tool, JObject arguments, CancellationToken cancellationToken);
}

public sealed class ScenarioRunner
{
    private readonly HarnessPaths _paths;
    private readonly FixtureStore _fixtures;
    private readonly ReportRenderer _reports;

    public ScenarioRunner(HarnessPaths paths)
    {
        _paths = paths;
        _fixtures = new FixtureStore(paths);
        _reports = new ReportRenderer();
    }

    public ScenarioDefinition LoadScenario(string scenarioId)
    {
        var path = Path.Combine(_paths.ScenarioRoot, scenarioId + ".json");
        if (!File.Exists(path)) throw new InvalidOperationException($"SCENARIO_NOT_FOUND:{scenarioId}");
        return Newtonsoft.Json.JsonConvert.DeserializeObject<ScenarioDefinition>(File.ReadAllText(path))
               ?? throw new InvalidOperationException($"SCENARIO_INVALID:{scenarioId}");
    }

    public async Task<RunResult> RunAsync(
        ScenarioDefinition scenario,
        int? revitYear,
        IHarnessToolClient client,
        string? rerunCommand = null,
        CancellationToken cancellationToken = default,
        string? targetId = null)
    {
        var started = DateTimeOffset.UtcNow;
        var runId = $"{started:yyyyMMdd-HHmmssfff}-{Safe(scenario.Id)}";
        var runDirectory = Path.Combine(_paths.RunRoot, runId);
        Directory.CreateDirectory(Path.Combine(runDirectory, "evidence"));
        var result = new RunResult
        {
            RunId = runId,
            ScenarioId = scenario.Id,
            Profile = scenario.Profile,
            RevitYear = revitYear,
            TargetId = targetId,
            StartedUtc = started,
            RerunCommand = rerunCommand ?? BuildRerunCommand(scenario, revitYear)
        };

        FixtureResolution? fixture = null;
        WorkCopy? workCopy = null;
        var variables = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["run_dir"] = runDirectory,
            ["run_id"] = runId,
            ["evidence_dir"] = Path.Combine(runDirectory, "evidence"),
            ["temp_dir"] = Path.GetTempPath().TrimEnd(Path.DirectorySeparatorChar),
            ["revit_year"] = revitYear?.ToString() ?? string.Empty
        };
        var context = new JObject { ["calls"] = new JObject(), ["variables"] = JObject.FromObject(variables) };

        try
        {
            await StageAsync(result, "validation", async () =>
            {
                if (!HarnessValues.Profiles.Contains(scenario.Profile)) throw new InvalidOperationException("SCENARIO_PROFILE_INVALID");
                if (revitYear.HasValue && scenario.SupportedRevitVersions.Count > 0 && !scenario.SupportedRevitVersions.Contains(revitYear.Value))
                    throw new InvalidOperationException("SCENARIO_REVIT_VERSION_UNSUPPORTED");
                await Task.CompletedTask;
            });

            if (!string.IsNullOrWhiteSpace(scenario.FixtureId))
            {
                if (!revitYear.HasValue) throw new InvalidOperationException("REVIT_YEAR_REQUIRED");
                await StageAsync(result, "fixture", async () =>
                {
                    fixture = _fixtures.Resolve(scenario.FixtureId, scenario.FixtureSourceRevitVersion ?? revitYear.Value);
                    if (!fixture.Exists) throw new InvalidOperationException(fixture.ErrorCode ?? "FIXTURE_NOT_AVAILABLE");
                    workCopy = _fixtures.CreateWorkCopy(fixture, runDirectory);
                    result.FixtureHash = fixture.Manifest!.Sha256;
                    result.FixtureRevitBuild = fixture.Manifest.RevitBuild;
                    result.WorkCopy = Path.GetRelativePath(runDirectory, workCopy.Path).Replace('\\', '/');
                    variables["baseline_file"] = workCopy.BaselinePath;
                    variables["work_file"] = workCopy.Path;
                    context["variables"] = JObject.FromObject(variables);
                    await Task.CompletedTask;
                });
            }

            await ExecuteCalls("observations_before", scenario.ObservationsBefore, result, context, variables, client, cancellationToken);
            if (scenario.Act != null) await ExecuteCalls("act", new[] { scenario.Act }, result, context, variables, client, cancellationToken);
            await ExecuteCalls("observations_after", scenario.ObservationsAfter, result, context, variables, client, cancellationToken);

            await StageAsync(result, "evidence", () =>
            {
                CaptureEvidence(result, runDirectory);
                CaptureDiagnostics(result);
                return Task.CompletedTask;
            });

            await StageAsync(result, "assertions", async () =>
            {
                foreach (var assertion in scenario.Assertions)
                {
                    try { result.Assertions.Add(ScenarioAssertions.Evaluate(assertion, context, _paths.RepositoryRoot)); }
                    catch (Exception exception)
                    {
                        result.Assertions.Add(new AssertionResult { Type = assertion.Type, Passed = false, Message = assertion.Message ?? exception.Message });
                    }
                }
                if (result.Assertions.Any(item => !item.Passed)) throw new InvalidOperationException("ASSERTION_FAILED");
                await Task.CompletedTask;
            });

            if (workCopy != null)
            {
                await StageAsync(result, "baseline_integrity", async () =>
                {
                    if (!string.Equals(CanonicalJson.Sha256File(workCopy.BaselinePath), workCopy.BaselineHash, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("BASELINE_MUTATED");
                    await Task.CompletedTask;
                });
            }
            result.Success = true;
        }
        catch (Exception exception)
        {
            result.Success = false;
            result.ErrorCode = ParseErrorCode(exception);
            result.Error = exception.ToString();
        }
        finally
        {
            try
            {
                await CleanupTestCopyAsync(scenario, result, client, cancellationToken);
            }
            catch (Exception cleanupException)
            {
                result.Success = false;
                result.ErrorCode ??= ParseErrorCode(cleanupException);
                result.Error ??= cleanupException.ToString();
                result.Warnings.Add("Harness не зміг гарантовано закрити test copy; перед наступним mutable test потрібна перевірка відкритих документів.");
            }
            result.FinishedUtc = DateTimeOffset.UtcNow;
            _reports.WriteAll(runDirectory, result);
        }

        return result;
    }

    private static async Task CleanupTestCopyAsync(
        ScenarioDefinition scenario,
        RunResult result,
        IHarnessToolClient client,
        CancellationToken cancellationToken)
    {
        if (scenario.Profile == "review" || scenario.ResetPolicy == "keep_open") return;
        var successfulOpens = result.Calls.Count(call =>
            call.Tool == "revit_open_document" && !call.IsError &&
            call.Result?.SelectToken("$.data.document.path") != null);
        var successfulCloses = result.Calls.Count(call => call.Tool == "revit_close_document" && !call.IsError);
        if (successfulOpens <= successfulCloses) return;
        if (result.Calls.Any(call => call.Tool == "revit_close_document" && call.IsError))
        {
            result.Warnings.Add("Cleanup не повторював close_document після timeout/error: результат попереднього close невідомий.");
            return;
        }

        await StageAsync(result, "cleanup", async () =>
        {
            var started = DateTimeOffset.UtcNow;
            var stopwatch = Stopwatch.StartNew();
            var value = await client.CallAsync(
                "revit_close_document",
                new JObject { ["save"] = false, ["discard_changes"] = true },
                cancellationToken);
            stopwatch.Stop();
            var cleanup = new CallResult
            {
                Id = "harness_cleanup",
                Tool = "revit_close_document",
                Params = new JObject { ["save"] = false, ["discard_changes"] = true },
                StartedUtc = started,
                DurationMs = stopwatch.ElapsedMilliseconds,
                IsError = LooksLikeError(value),
                Result = value
            };
            result.Calls.Add(cleanup);
            if (cleanup.IsError) throw new InvalidOperationException("HARNESS_CLEANUP_FAILED");
        });
    }

    private static async Task ExecuteCalls(
        string stageName,
        IEnumerable<ToolCallSpec> calls,
        RunResult result,
        JObject context,
        IReadOnlyDictionary<string, string> variables,
        IHarnessToolClient client,
        CancellationToken cancellationToken)
    {
        var list = calls.ToList();
        if (list.Count == 0) return;
        await StageAsync(result, stageName, async () =>
        {
            foreach (var call in list)
            {
                var parameters = (JObject)ReplaceVariables(call.Params.DeepClone(), variables);
                var started = DateTimeOffset.UtcNow;
                var stopwatch = Stopwatch.StartNew();
                JToken? value;
                var isError = false;
                try { value = await client.CallAsync(call.Tool, parameters, cancellationToken); }
                catch (Exception exception)
                {
                    value = new JObject { ["error"] = exception.Message };
                    isError = true;
                }
                stopwatch.Stop();
                var callResult = new CallResult
                {
                    Id = call.Id,
                    Tool = call.Tool,
                    Params = parameters,
                    StartedUtc = started,
                    DurationMs = stopwatch.ElapsedMilliseconds,
                    IsError = isError || LooksLikeError(value),
                    Result = value
                };
                result.Calls.Add(callResult);
                ((JObject)context["calls"]!)[call.Id] = JObject.FromObject(callResult);
                if (call.ExpectError)
                {
                    if (!callResult.IsError)
                        throw new InvalidOperationException($"EXPECTED_TOOL_ERROR_NOT_RETURNED:{call.Tool}");
                    continue;
                }
                if (callResult.IsError) throw new InvalidOperationException($"TOOL_CALL_FAILED:{call.Tool}");
                if (call.AwaitFileJob)
                {
                    callResult.Completion = await AwaitFileJobAsync(call, value, client, cancellationToken);
                    ((JObject)context["calls"]!)[call.Id] = JObject.FromObject(callResult);
                    AppendFileJobStages(result, callResult.Completion);
                    var hasFailures = FileJobHasFailures(callResult.Completion);
                    if (call.ExpectFileJobFailure && !hasFailures)
                        throw new InvalidOperationException($"EXPECTED_FILE_JOB_FAILURE_NOT_RETURNED:{call.Tool}");
                    if (!call.ExpectFileJobFailure && hasFailures)
                        throw new InvalidOperationException($"FILE_JOB_FAILED:{call.Tool}");
                }
            }
        });
    }

    private static async Task<JToken?> AwaitFileJobAsync(
        ToolCallSpec call,
        JToken? startResult,
        IHarnessToolClient client,
        CancellationToken cancellationToken)
    {
        var jobId = startResult?.SelectToken("$.data.job_id")?.Value<string>()
                    ?? throw new InvalidOperationException("FILE_JOB_ID_MISSING");
        var timeoutMs = Math.Clamp(call.TimeoutMs, 1000, 3600000);
        var pollIntervalMs = Math.Clamp(call.PollIntervalMs, 100, 30000);
        var stopwatch = Stopwatch.StartNew();
        JToken? status = null;
        while (stopwatch.ElapsedMilliseconds < timeoutMs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            status = await client.CallAsync(
                "revit_get_file_job",
                new JObject { ["job_id"] = jobId },
                cancellationToken);
            if (LooksLikeError(status)) throw new InvalidOperationException("FILE_JOB_STATUS_FAILED");
            var state = status?.SelectToken("$.data.state")?.Value<string>();
            if (state is "completed" or "cancelled" or "attention_required") return status;
            await Task.Delay(pollIntervalMs, cancellationToken);
        }
        throw new TimeoutException($"FILE_JOB_TIMEOUT:{jobId}:{timeoutMs}");
    }

    private static bool FileJobHasFailures(JToken? completion)
    {
        var state = completion?.SelectToken("$.data.state")?.Value<string>();
        var failed = completion?.SelectToken("$.data.counts.failed")?.Value<int?>() ?? 0;
        var recovery = completion?.SelectToken("$.data.counts.recovery")?.Value<int?>() ?? 0;
        return state is "cancelled" or "attention_required" || failed > 0 || recovery > 0;
    }

    private static void AppendFileJobStages(RunResult result, JToken? completion)
    {
        var stages = completion?.SelectTokens("$.data.results[*].stages[*]") ?? Enumerable.Empty<JToken>();
        foreach (var stage in stages)
        {
            var started = ReadDateTimeOffset(stage["started_at"]) ?? DateTimeOffset.MinValue;
            var finished = ReadDateTimeOffset(stage["finished_at"]) ?? started;
            result.Stages.Add(new StageResult
            {
                Name = "file_job:" + (stage.Value<string>("name") ?? "unknown"),
                State = stage.Value<string>("state") ?? "unknown",
                StartedUtc = started,
                FinishedUtc = finished,
                DurationMs = stage.Value<long?>("duration_ms") ?? 0,
                ErrorCode = stage.Value<string>("error_code"),
                Details = stage["details"] as JObject
            });
        }
    }

    private static DateTimeOffset? ReadDateTimeOffset(JToken? token)
    {
        if (token is not JValue value || value.Value == null) return null;
        if (value.Value is DateTimeOffset offset) return offset;
        if (value.Value is DateTime dateTime)
        {
            if (dateTime.Kind == DateTimeKind.Unspecified)
                dateTime = DateTime.SpecifyKind(dateTime, DateTimeKind.Utc);
            return new DateTimeOffset(dateTime);
        }
        return DateTimeOffset.TryParse(
            value.Value.ToString(),
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal,
            out var parsed)
            ? parsed
            : null;
    }

    private static void CaptureEvidence(RunResult result, string runDirectory)
    {
        var evidenceDirectory = Path.Combine(runDirectory, "evidence");
        Directory.CreateDirectory(evidenceDirectory);
        var paths = result.Calls
            .SelectMany(call => FindEvidencePaths(call.Result).Concat(FindEvidencePaths(call.Completion)))
            .Distinct(StringComparer.OrdinalIgnoreCase);
        foreach (var path in paths)
        {
            if (!File.Exists(path)) continue;
            var fullPath = Path.GetFullPath(path);
            if (IsUnder(fullPath, runDirectory))
            {
                result.Evidence.Add(Path.GetRelativePath(runDirectory, fullPath).Replace('\\', '/'));
                continue;
            }
            var targetName = result.Evidence.Count.ToString("D3") + "-" + Path.GetFileName(fullPath);
            var target = Path.Combine(evidenceDirectory, targetName);
            File.Copy(fullPath, target, overwrite: false);
            result.Evidence.Add(Path.GetRelativePath(runDirectory, target).Replace('\\', '/'));
        }
    }

    private static void CaptureDiagnostics(RunResult result)
    {
        foreach (var call in result.Calls)
        {
            foreach (var token in new[] { call.Result, call.Completion }.Where(value => value != null))
            {
                foreach (var dialog in FindDiagnosticValues(token!, "dialogs"))
                    AddUnique(result.Dialogs, $"{call.Id}: {dialog}");
                foreach (var warning in FindDiagnosticValues(token!, "warnings", "watchdog_warnings"))
                    AddUnique(result.Warnings, $"{call.Id}: {warning}");
            }
        }
    }

    private static IEnumerable<string> FindDiagnosticValues(JToken token, params string[] propertyNames)
    {
        var names = propertyNames.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var properties = token is JContainer container
            ? container.DescendantsAndSelf().OfType<JProperty>()
            : Enumerable.Empty<JProperty>();
        foreach (var property in properties.Where(value => names.Contains(value.Name)))
        {
            if (property.Value is JArray array)
            {
                foreach (var value in array)
                    yield return value.Type == JTokenType.String ? value.Value<string>()! : value.ToString(Newtonsoft.Json.Formatting.None);
            }
            else if (property.Value.Type != JTokenType.Null)
                yield return property.Value.Type == JTokenType.String
                    ? property.Value.Value<string>()!
                    : property.Value.ToString(Newtonsoft.Json.Formatting.None);
        }
    }

    private static void AddUnique(ICollection<string> values, string value)
    {
        if (!values.Contains(value, StringComparer.Ordinal)) values.Add(value);
    }

    private static IEnumerable<string> FindEvidencePaths(JToken? token)
    {
        if (token == null) yield break;
        var values = token is JContainer container
            ? container.Descendants().OfType<JValue>()
            : token is JValue scalar ? new[] { scalar } : Enumerable.Empty<JValue>();
        foreach (var value in values.Where(item => item.Type == JTokenType.String))
        {
            var text = value.Value<string>();
            if (string.IsNullOrWhiteSpace(text) || !Path.IsPathFullyQualified(text)) continue;
            var extension = Path.GetExtension(text);
            if (extension.Equals(".png", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".jpg", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".jpeg", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".rvt", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".rfa", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".json", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".log", StringComparison.OrdinalIgnoreCase) ||
                extension.Equals(".txt", StringComparison.OrdinalIgnoreCase))
                yield return text;
        }
    }

    private static bool IsUnder(string path, string directory)
    {
        var root = Path.GetFullPath(directory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        return path.StartsWith(root, StringComparison.OrdinalIgnoreCase);
    }

    private static async Task StageAsync(RunResult result, string name, Func<Task> action)
    {
        var stage = new StageResult { Name = name, State = "running", StartedUtc = DateTimeOffset.UtcNow };
        result.Stages.Add(stage);
        var stopwatch = Stopwatch.StartNew();
        try
        {
            await action();
            stage.State = "passed";
        }
        catch (Exception exception)
        {
            stage.State = "failed";
            stage.ErrorCode = ParseErrorCode(exception);
            stage.Details = new JObject { ["message"] = exception.Message };
            throw;
        }
        finally
        {
            stopwatch.Stop();
            stage.FinishedUtc = DateTimeOffset.UtcNow;
            stage.DurationMs = stopwatch.ElapsedMilliseconds;
        }
    }

    private static JToken ReplaceVariables(JToken token, IReadOnlyDictionary<string, string> variables)
    {
        if (token is JValue { Type: JTokenType.String } value)
        {
            var text = value.Value<string>() ?? string.Empty;
            foreach (var pair in variables) text = text.Replace("${" + pair.Key + "}", pair.Value, StringComparison.Ordinal);
            return new JValue(text);
        }
        if (token is JContainer container)
        {
            foreach (var child in container.Children().ToList())
            {
                if (child is JProperty property) property.Value = ReplaceVariables(property.Value, variables);
                else child.Replace(ReplaceVariables(child, variables));
            }
        }
        return token;
    }

    private static bool LooksLikeError(JToken? value)
    {
        if (value is JObject obj && (obj.Value<bool?>("isError") == true || obj.Value<bool?>("is_error") == true)) return true;
        var text = value?.Type == JTokenType.String ? value.Value<string>() : null;
        return text?.StartsWith("Error:", StringComparison.OrdinalIgnoreCase) == true;
    }

    private static string ParseErrorCode(Exception exception)
    {
        var message = exception.Message;
        var separator = message.IndexOf(':');
        return separator > 0 ? message[..separator] : message.Replace(' ', '_').ToUpperInvariant();
    }

    private static string Safe(string value) => string.Concat(value.Select(character => char.IsLetterOrDigit(character) || character is '-' or '_' ? character : '-'));

    private static string BuildRerunCommand(ScenarioDefinition scenario, int? revitYear) =>
        $".zbt-dev/tools/Invoke-RvtMcpTestHarness.ps1 run --scenario {scenario.Id}" +
        (revitYear.HasValue ? $" --revit {revitYear.Value}" : string.Empty) +
        " --server <path-to-rvt-mcp-server>";
}
