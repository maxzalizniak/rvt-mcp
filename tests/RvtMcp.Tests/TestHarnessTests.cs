#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin.Batch;
using RvtMcp.TestHarness.Core;
using RvtMcp.Shared.Security;
using Xunit;

namespace RvtMcp.Tests;

public sealed class TestHarnessTests
{
    [Fact]
    public void Session_owner_identity_uses_stable_precedence_and_fingerprint()
    {
        var values = new Dictionary<string, string?>
        {
            ["RVT_MCP_SESSION_OWNER"] = null,
            ["CODEX_THREAD_ID"] = "thread-a",
            ["CODEX_SESSION_ID"] = "session-b"
        };
        var owner = SessionOwnerIdentity.Resolve(name => values.TryGetValue(name, out var value) ? value : null);
        Assert.True(owner.IsAvailable);
        Assert.Equal("CODEX_THREAD_ID", owner.Source);
        Assert.Equal(SessionOwnerIdentity.Fingerprint("thread-a"), owner.OwnerId);
        Assert.DoesNotContain("thread-a", owner.OwnerId);

        values["RVT_MCP_SESSION_OWNER_ID"] = owner.OwnerId.ToUpperInvariant();
        var direct = SessionOwnerIdentity.Resolve(name => values.TryGetValue(name, out var value) ? value : null);
        Assert.Equal(owner.OwnerId, direct.OwnerId);
        Assert.Equal("RVT_MCP_SESSION_OWNER_ID", direct.Source);
    }

    [Fact]
    public void Session_owner_identity_is_unavailable_without_supported_context()
    {
        var owner = SessionOwnerIdentity.Resolve(_ => null);
        Assert.False(owner.IsAvailable);
        Assert.Null(owner.OwnerId);
    }

    [Fact]
    public void Discovery_v3_is_unowned_and_v4_reads_owner_metadata()
    {
        using var temp = new TemporaryDirectory();
        var pid = System.Diagnostics.Process.GetCurrentProcess().Id;
        var v3Path = Path.Combine(temp.Path, "v3.json");
        File.WriteAllText(v3Path, $@"{{""schema_version"":3,""target_id"":""2025:{pid}"",""revit_year"":2025,""role"":""test"",""transport"":""pipe"",""pipe_name"":""pipe-v3"",""auth_token"":""token"",""pid"":{pid}}}");
        Assert.True(RvtMcp.Server.AuthToken.TryParseDiscovery(v3Path, out var v3));
        Assert.Equal(3, v3.SchemaVersion);
        Assert.Null(v3.OwnerId);
        Assert.Equal("unowned", RvtMcp.Server.SessionOwnership.Classify(v3, "owner"));

        var v4Path = Path.Combine(temp.Path, "v4.json");
        File.WriteAllText(v4Path, $@"{{""schema_version"":4,""target_id"":""2025:{pid}"",""revit_year"":2025,""role"":""test"",""owner_id"":""owner"",""started_utc"":""2026-08-20T10:00:00Z"",""transport"":""pipe"",""pipe_name"":""pipe-v4"",""auth_token"":""token"",""pid"":{pid}}}");
        Assert.True(RvtMcp.Server.AuthToken.TryParseDiscovery(v4Path, out var v4));
        Assert.Equal("owner", v4.OwnerId);
        Assert.Equal("self", RvtMcp.Server.SessionOwnership.Classify(v4, "owner"));
        Assert.Equal("other", RvtMcp.Server.SessionOwnership.Classify(v4, "different"));
        Assert.StartsWith("TARGET_OWNED_BY_ANOTHER_TASK", RvtMcp.Server.SessionOwnership.AccessError(v4, "different"));
    }

    [Fact]
    public void Test_session_lease_is_exclusive_and_released_on_dispose()
    {
        using var temp = new TemporaryDirectory();
        using (var first = TestSessionLease.Acquire("owner", 2025, "run-a", temp.Path))
        {
            var conflict = Assert.Throws<InvalidOperationException>(() =>
                TestSessionLease.Acquire("owner", 2025, "run-b", temp.Path));
            Assert.StartsWith("TARGET_LEASE_HELD:", conflict.Message);
            Assert.Contains("run-a", conflict.Message);
        }
        using var next = TestSessionLease.Acquire("owner", 2025, "run-c", temp.Path);
        Assert.Equal("run-c", next.Info.RunId);
    }

    [Fact]
    public async Task Test_session_coordinator_reuses_only_owned_test_target()
    {
        await using var client = new QueueToolClient(
            JObject.Parse(@"{""is_error"":false,""data"":{""targets"":[{""target_id"":""2025:10"",""year"":""2025"",""role"":""test"",""ownership"":""other"",""pid"":10},{""target_id"":""2025:11"",""year"":""2025"",""role"":""test"",""ownership"":""self"",""pid"":11}]}}"),
            JObject.Parse(@"{""is_error"":false,""data"":{""ok"":true}}"),
            WrappedDocuments());

        var session = await new TestSessionCoordinator().EnsureAsync(2025, client);

        Assert.Equal("2025:11", session.TargetId);
        Assert.Equal(11, session.Pid);
        Assert.True(session.Reused);
        Assert.Equal(new[] { "revit_list_available_targets", "revit_switch_target", "revit_list_documents" },
            client.Calls.Select(call => call.Tool).ToArray());
    }

    [Fact]
    public async Task Test_session_coordinator_starts_owned_target_when_missing()
    {
        await using var client = new QueueToolClient(
            JObject.Parse(@"{""is_error"":false,""data"":{""targets"":[]}}"),
            JObject.Parse(@"{""is_error"":false,""data"":{""target_id"":""2025:12"",""year"":""2025"",""role"":""test"",""ownership"":""self"",""pid"":12,""reused"":false}}"),
            JObject.Parse(@"{""is_error"":false,""data"":{""ok"":true}}"),
            WrappedDocuments());

        var session = await new TestSessionCoordinator().EnsureAsync(2025, client);

        Assert.Equal("2025:12", session.TargetId);
        Assert.True(session.StartedByHarness);
        Assert.Equal("revit_ensure_session", client.Calls[1].Tool);
        Assert.Equal("test", client.Calls[1].Arguments.Value<string>("role"));
    }

    [Fact]
    public async Task Test_session_coordinator_rejects_explicit_foreign_target()
    {
        await using var client = new QueueToolClient(
            JObject.Parse(@"{""is_error"":false,""data"":{""targets"":[{""target_id"":""2025:10"",""year"":""2025"",""role"":""test"",""ownership"":""other"",""pid"":10}]}}"));
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            new TestSessionCoordinator().EnsureAsync(2025, client, "2025:10"));
        Assert.Equal("TARGET_OWNED_BY_ANOTHER_TASK", error.Message);
    }

    [Fact]
    public void Canonical_hash_ignores_object_property_order()
    {
        var first = JObject.Parse(@"{""b"":2,""a"":{""y"":2,""x"":1}}");
        var second = JObject.Parse(@"{""a"":{""x"":1,""y"":2},""b"":2}");
        Assert.Equal(CanonicalJson.Sha256(first), CanonicalJson.Sha256(second));
    }

    [Fact]
    public void Fixture_cache_key_changes_for_each_required_dimension()
    {
        var store = new FixtureStore(new HarnessPaths(Path.GetTempPath()));
        var recipe = new FixtureRecipe { Id = "tiny", RecipeVersion = 1, SupportedVersions = new List<int> { 2025 } };
        var baseline = store.ComputeCacheKey(recipe, 2025, "25.1", "en-US", "1");
        Assert.NotEqual(baseline, store.ComputeCacheKey(recipe, 2026, "25.1", "en-US", "1"));
        Assert.NotEqual(baseline, store.ComputeCacheKey(recipe, 2025, "25.2", "en-US", "1"));
        Assert.NotEqual(baseline, store.ComputeCacheKey(recipe, 2025, "25.1", "uk-UA", "1"));
        Assert.NotEqual(baseline, store.ComputeCacheKey(recipe, 2025, "25.1", "en-US", "2"));
        Assert.NotEqual(baseline, store.ComputeCacheKey(recipe, 2025, "25.1", "en-US", "1",
            new Dictionary<string, string> { ["template"] = new string('a', 64) }));
    }

    [Fact]
    public void Resolve_rejects_baseline_when_hash_does_not_match()
    {
        using var temp = new TemporaryDirectory();
        var paths = new HarnessPaths(temp.Path);
        var cache = Path.Combine(paths.FixtureRoot, "tiny", "2025", "key");
        Directory.CreateDirectory(cache);
        var model = Path.Combine(cache, "tiny.rvt");
        File.WriteAllText(model, "actual");
        var manifest = Manifest("tiny", 2025, new string('0', 64), new FileInfo(model).Length);
        File.WriteAllText(Path.Combine(cache, "manifest.json"), JsonConvert.SerializeObject(manifest));
        var resolution = new FixtureStore(paths).Resolve("tiny", 2025);
        Assert.False(resolution.Exists);
        Assert.Equal("FIXTURE_CACHE_INVALID", resolution.ErrorCode);
    }

    [Fact]
    public void Seed_import_rejects_wrong_hash_without_copying_model()
    {
        using var temp = new TemporaryDirectory();
        var source = Path.Combine(temp.Path, "source");
        Directory.CreateDirectory(source);
        var model = Path.Combine(source, "seed.rvt");
        File.WriteAllText(model, "seed");
        File.WriteAllText(Path.Combine(source, "manifest.json"), JsonConvert.SerializeObject(
            Manifest("legacy", 2019, new string('f', 64), new FileInfo(model).Length)));
        var result = new FixtureStore(new HarnessPaths(temp.Path)).ImportSeeds(source);
        Assert.Empty(result.Imported);
        Assert.Single(result.Rejected);
    }

    [Fact]
    public void Report_renderer_writes_json_junit_and_html()
    {
        using var temp = new TemporaryDirectory();
        var result = new RunResult
        {
            RunId = "run",
            ScenarioId = "scenario",
            Profile = "smoke",
            StartedUtc = DateTimeOffset.UtcNow,
            FinishedUtc = DateTimeOffset.UtcNow,
            Success = true,
            Assertions = new List<AssertionResult>
            {
                new() { Type = "exists", Passed = true, Message = "value exists" }
            }
        };
        new ReportRenderer().WriteAll(temp.Path, result);
        Assert.True(File.Exists(Path.Combine(temp.Path, "result.json")));
        Assert.True(File.Exists(Path.Combine(temp.Path, "junit.xml")));
        Assert.Contains("scenario", File.ReadAllText(Path.Combine(temp.Path, "index.html")));
    }

    [Fact]
    public void Tool_catalog_records_exposed_and_gated_wrappers_separately()
    {
        var service = new CatalogService();
        var discovered = new[] { new DiscoveredTool { Name = "revit_visible" } };
        var catalog = service.Sync(
            discovered,
            new ToolCatalogDocument(),
            new Dictionary<string, string> { ["revit_visible"] = "meta", ["revit_gated"] = "meta" },
            new HashSet<string> { "revit_visible", "revit_gated" });
        Assert.Equal(1, catalog.SourceToolCount);
        Assert.Equal(2, catalog.SourceWrapperCount);
        Assert.Equal(new[] { "revit_gated" }, catalog.GatedTools);
    }

    [Fact]
    public void Review_decision_requires_explicit_user_approval()
    {
        using var temp = new TemporaryDirectory();
        var paths = new HarnessPaths(temp.Path);
        Directory.CreateDirectory(Path.GetDirectoryName(paths.CatalogPath)!);
        new CatalogService().Save(paths.CatalogPath, new ToolCatalogDocument
        {
            SourceToolCount = 1,
            SourceWrapperCount = 1,
            Tools = new List<ToolCatalogEntry>
            {
                new() { Tool = "revit_example", ReviewStatus = "demonstrated" }
            }
        });
        var service = new ReviewService(paths, new CatalogService());
        var error = Assert.Throws<InvalidOperationException>(() => service.RecordDecision("revit_example", "keep", "agent", "test"));
        Assert.Equal("USER_APPROVAL_REQUIRED", error.Message);
    }

    [Fact]
    public void Assertion_evaluator_supports_delta_and_duration_budget()
    {
        var context = JObject.Parse(@"{""before"":2,""after"":5,""duration"":99}");
        Assert.True(ScenarioAssertions.Evaluate(
            new AssertionSpec { Type = "delta", Actual = "$.after", Baseline = "$.before", Expected = 3 },
            context, Path.GetTempPath()).Passed);
        Assert.True(ScenarioAssertions.Evaluate(
            new AssertionSpec { Type = "duration_under", Actual = "$.duration", Expected = 100 },
            context, Path.GetTempPath()).Passed);
    }

    [Fact]
    public async Task Scenario_runner_awaits_file_job_and_projects_worker_stages()
    {
        using var temp = new TemporaryDirectory();
        var scenario = new ScenarioDefinition
        {
            Id = "file-job",
            Tool = "revit_start_file_job",
            Profile = "contract",
            Act = new ToolCallSpec
            {
                Id = "start",
                Tool = "revit_start_file_job",
                AwaitFileJob = true,
                TimeoutMs = 5000,
                PollIntervalMs = 100
            },
            Assertions = new List<AssertionSpec>
            {
                new() { Type = "equal", Actual = "$.calls.start.completion.data.state", Expected = "completed" }
            }
        };
        await using var client = new QueueToolClient(
            JObject.Parse(@"{""is_error"":false,""data"":{""job_id"":""job-1""}}"),
            JObject.Parse(@"{""is_error"":false,""data"":{""state"":""completed"",""counts"":{""failed"":0,""recovery"":0},""results"":[{""stages"":[{""name"":""validation"",""state"":""passed"",""duration_ms"":3}]}]}}"));

        var result = await new ScenarioRunner(new HarnessPaths(temp.Path)).RunAsync(scenario, 2025, client);

        Assert.True(result.Success);
        Assert.Equal("completed", result.Calls.Single().Completion?.SelectToken("$.data.state")?.Value<string>());
        Assert.Contains(result.Stages, stage => stage.Name == "file_job:validation" && stage.State == "passed");
    }

    [Fact]
    public async Task Scenario_runner_accepts_an_explicitly_expected_tool_error()
    {
        using var temp = new TemporaryDirectory();
        var scenario = new ScenarioDefinition
        {
            Id = "negative-contract",
            Tool = "revit_get_current_view_info",
            Profile = "contract",
            Act = new ToolCallSpec
            {
                Id = "current",
                Tool = "revit_get_current_view_info",
                ExpectError = true
            },
            Assertions = new List<AssertionSpec>
            {
                new() { Type = "equal", Actual = "$.calls.current.is_error", Expected = true }
            }
        };
        await using var client = new QueueToolClient(
            JObject.Parse(@"{""is_error"":true,""data"":null,""error"":""No document is open.""}"));

        var result = await new ScenarioRunner(new HarnessPaths(temp.Path)).RunAsync(scenario, 2025, client);

        Assert.True(result.Success);
        Assert.True(result.Calls.Single().IsError);
    }

    [Fact]
    public async Task Scenario_runner_accepts_expected_file_job_failure_and_captures_diagnostics()
    {
        using var temp = new TemporaryDirectory();
        var scenario = new ScenarioDefinition
        {
            Id = "negative-file-job",
            Tool = "revit_start_file_job",
            Profile = "contract",
            Act = new ToolCallSpec
            {
                Id = "start",
                Tool = "revit_start_file_job",
                AwaitFileJob = true,
                ExpectFileJobFailure = true,
                TimeoutMs = 5000,
                PollIntervalMs = 100
            }
        };
        await using var client = new QueueToolClient(
            JObject.Parse(@"{""is_error"":false,""data"":{""job_id"":""job-1""}}"),
            JObject.Parse(@"{""is_error"":false,""data"":{""state"":""completed"",""counts"":{""failed"":1,""recovery"":0},""warnings"":[""worker warning""],""results"":[{""dialogs"":[{""message"":""dialog text""}],""stages"":[{""name"":""compilation"",""state"":""failed"",""started_at"":""2026-08-19T12:14:14.4227748Z"",""finished_at"":""2026-08-19T12:14:17.0713918Z"",""error_code"":""DYNAMIC_CODE_COMPILATION_FAILED"",""duration_ms"":3}]}]}}"));

        var result = await new ScenarioRunner(new HarnessPaths(temp.Path)).RunAsync(scenario, 2025, client);

        Assert.True(result.Success);
        Assert.Contains(result.Stages, stage =>
            stage.Name == "file_job:compilation" && stage.State == "failed" &&
            stage.StartedUtc.Year == 2026 && stage.FinishedUtc > stage.StartedUtc);
        Assert.Contains(result.Warnings, warning => warning.Contains("worker warning", StringComparison.Ordinal));
        Assert.Contains(result.Dialogs, dialog => dialog.Contains("dialog text", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Scenario_runner_copies_external_screenshot_into_evidence()
    {
        using var temp = new TemporaryDirectory();
        var screenshot = Path.Combine(Path.GetTempPath(), "RvtMcpHarnessTests", Guid.NewGuid().ToString("N") + ".png");
        Directory.CreateDirectory(Path.GetDirectoryName(screenshot)!);
        File.WriteAllBytes(screenshot, new byte[] { 1, 2, 3 });
        var scenario = new ScenarioDefinition
        {
            Id = "capture",
            Tool = "revit_capture_view_image",
            Profile = "contract",
            Act = new ToolCallSpec { Id = "capture", Tool = "revit_capture_view_image" }
        };
        await using var client = new QueueToolClient(JObject.FromObject(new
        {
            is_error = false,
            data = new { saved_path = screenshot, image_format = "png" }
        }));

        var result = await new ScenarioRunner(new HarnessPaths(temp.Path)).RunAsync(scenario, 2025, client);

        Assert.True(result.Success);
        var relative = Assert.Single(result.Evidence);
        Assert.True(File.Exists(Path.Combine(temp.Path, ".zbt-dev", "runs", result.RunId, relative)));
        File.Delete(screenshot);
    }

    [Fact]
    public async Task Scenario_runner_blocks_dirty_runtime_session()
    {
        using var temp = new TemporaryDirectory();
        var scenario = new ScenarioDefinition { Id = "dirty", Tool = "revit_get_current_view_info", Profile = "smoke" };
        await using var client = new QueueToolClient(WrappedDocuments(new JObject
        {
            ["title"] = "Leftover",
            ["path"] = @"C:\Tests\leftover.rvt",
            ["is_modified"] = true
        }));

        var result = await new ScenarioRunner(new HarnessPaths(temp.Path)).RunAsync(scenario, 2025, client);

        Assert.False(result.Success);
        Assert.Equal("TEST_SESSION_DIRTY", result.ErrorCode);
        Assert.NotNull(result.DirtyState);
        Assert.False(result.DirtyState!.Clean);
    }

    [Fact]
    public async Task Scenario_runner_cleanup_closes_only_exact_work_copy()
    {
        using var temp = new TemporaryDirectory();
        var paths = new HarnessPaths(temp.Path);
        var cache = Path.Combine(paths.FixtureRoot, "tiny", "2025", "key");
        Directory.CreateDirectory(cache);
        var model = Path.Combine(cache, "tiny.rvt");
        File.WriteAllText(model, "fixture");
        var manifest = Manifest("tiny", 2025, CanonicalJson.Sha256File(model), new FileInfo(model).Length);
        File.WriteAllText(Path.Combine(cache, "manifest.json"), JsonConvert.SerializeObject(manifest));
        var runId = "fixed-cleanup";
        var workFile = Path.Combine(paths.RunRoot, runId, "work", "tiny.rvt");
        var scenario = new ScenarioDefinition
        {
            Id = "cleanup",
            Tool = "revit_get_current_view_info",
            Profile = "smoke",
            FixtureId = "tiny",
            ResetPolicy = "close_discard"
        };
        await using var client = new QueueToolClient(
            WrappedDocuments(),
            WrappedDocuments(new JObject { ["title"] = "tiny", ["path"] = workFile, ["is_modified"] = true }),
            JObject.Parse(@"{""is_error"":false,""data"":{""success"":true}}"),
            JObject.Parse(@"{""is_error"":false,""data"":{""success"":true}}"),
            WrappedDocuments());

        var result = await new ScenarioRunner(paths).RunAsync(scenario, 2025, client, runId: runId);

        Assert.True(result.Success);
        var activate = client.Calls.Single(call => call.Tool == "revit_activate_document");
        Assert.Equal(Path.GetFullPath(workFile), Path.GetFullPath(activate.Arguments.Value<string>("path")!));
        Assert.Contains(client.Calls, call => call.Tool == "revit_close_document" &&
            call.Arguments.Value<bool>("discard_changes"));
    }

    [Fact]
    public void Review_demonstration_requires_matching_successful_run_and_never_records_decision()
    {
        using var temp = new TemporaryDirectory();
        var paths = new HarnessPaths(temp.Path);
        Directory.CreateDirectory(Path.GetDirectoryName(paths.CatalogPath)!);
        Directory.CreateDirectory(paths.ScenarioRoot);
        new CatalogService().Save(paths.CatalogPath, new ToolCatalogDocument
        {
            SourceToolCount = 1,
            SourceWrapperCount = 1,
            Tools = new List<ToolCatalogEntry> { new() { Tool = "revit_example", Toolset = "meta" } }
        });
        File.WriteAllText(Path.Combine(paths.ScenarioRoot, "example.json"), JsonConvert.SerializeObject(new ScenarioDefinition
        {
            Id = "example", Tool = "revit_example", Profile = "contract", Act = new ToolCallSpec { Id = "act", Tool = "revit_example" }
        }));
        var service = new ReviewService(paths, new CatalogService());
        service.Prepare("revit_example", 2025);
        var dossier = service.Show("revit_example");
        Assert.Contains("Набір інструментів (`Toolset`)", dossier);
        Assert.Contains("Системні можливості (`meta`)", dossier);
        Assert.Contains("Походження (`Provenance`)", dossier);
        Assert.Contains("Життєвий цикл (`Lifecycle`)", dossier);
        Assert.Contains("Статус рев'ю (`Review status`)", dossier);
        Assert.Contains("Статус тестування (`Test status`)", dossier);
        Assert.Contains("Цільові версії (`Target Revit`)", dossier);
        Assert.Contains("Рішення (`Decision`)", dossier);
        Assert.Contains("\"input_schema\"", dossier);
        Assert.Contains("\"output_schema\"", dossier);
        Assert.Contains("\"annotations\"", dossier);
        Assert.DoesNotContain("| Логічний блок |", dossier);
        foreach (var key in HarnessValues.RubricKeys) Assert.Contains($"(`{key}`)", dossier);
        Assert.Contains("| Toolset | Tool | Review | Decision | Test | Lifecycle | Provenance |",
            File.ReadAllText(Path.Combine(paths.ReviewRoot, "index.md")));
        var runDirectory = Path.Combine(paths.RunRoot, "run-1");
        Directory.CreateDirectory(runDirectory);
        File.WriteAllText(Path.Combine(runDirectory, "result.json"), JsonConvert.SerializeObject(new RunResult
        {
            RunId = "run-1", ScenarioId = "example", RevitYear = 2025, Success = true
        }));

        var tool = service.RecordDemonstration("revit_example", "run-1", "keep candidate");

        Assert.Equal("demonstrated", tool.ReviewStatus);
        Assert.Equal("passed", tool.TestStatus);
        Assert.Null(tool.Decision);
        var demonstratedDossier = service.Show("revit_example");
        Assert.Contains("<!-- runtime-evidence:start -->", demonstratedDossier);
        Assert.Contains("Run: `run-1`", demonstratedDossier);
        Assert.Contains("Рекомендація агента: keep candidate", demonstratedDossier);
    }

    [Fact]
    public void File_job_stage_serializes_public_contract_names()
    {
        var json = JsonConvert.SerializeObject(new FileJobStageResult
        {
            Name = "compilation",
            State = "failed",
            StartedAt = DateTime.UtcNow,
            FinishedAt = DateTime.UtcNow,
            DurationMs = 4,
            ErrorCode = "FILE_JOB_PREFLIGHT_COMPILATION_FAILED"
        });
        Assert.Contains("\"started_at\"", json);
        Assert.Contains("\"finished_at\"", json);
        Assert.Contains("\"duration_ms\"", json);
        Assert.Contains("\"error_code\"", json);
    }

    private static FixtureManifest Manifest(string id, int year, string hash, long size) => new()
    {
        Id = id,
        RecipeVersion = 1,
        RevitYear = year,
        RevitBuild = "test",
        Locale = "en-US",
        BuilderVersion = "test",
        CreatedUtc = DateTimeOffset.UtcNow,
        Sha256 = hash,
        Size = size
    };

    private static JObject WrappedDocuments(params JObject[] documents) => JObject.FromObject(new
    {
        is_error = false,
        data = new { data = new { count = documents.Length, documents } }
    });

    private sealed class TemporaryDirectory : IDisposable
    {
        public TemporaryDirectory()
        {
            Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "RvtMcpHarnessTests", Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch { }
        }
    }

    private sealed class QueueToolClient : IHarnessToolClient
    {
        private readonly Queue<JToken?> _results;
        public QueueToolClient(params JToken?[] results) => _results = new Queue<JToken?>(results);
        public List<(string Tool, JObject Arguments)> Calls { get; } = new();
        public Task<JToken?> CallAsync(string tool, JObject arguments, CancellationToken cancellationToken)
        {
            Calls.Add((tool, (JObject)arguments.DeepClone()));
            return Task.FromResult(_results.Dequeue());
        }
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
