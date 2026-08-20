using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RvtMcp.TestHarness.Core;

public static class HarnessValues
{
    public static readonly HashSet<string> Profiles = new(StringComparer.Ordinal)
    {
        "contract", "smoke", "review", "persistence", "upgrade", "certification"
    };

    public static readonly HashSet<string> ReviewStatuses = new(StringComparer.Ordinal)
    {
        "pending", "prepared", "demonstrated", "decided", "verified"
    };

    public static readonly HashSet<string> Decisions = new(StringComparer.Ordinal)
    {
        "keep", "improve", "merge", "replace", "hide_default", "deprecate", "remove", "defer"
    };

    public static readonly HashSet<string> TestStatuses = new(StringComparer.Ordinal)
    {
        "missing", "ready", "passed", "failed", "exempt"
    };

    public static readonly HashSet<string> Lifecycles = new(StringComparer.Ordinal)
    {
        "legacy_unreviewed", "experimental", "stable", "deprecated"
    };

    public static readonly HashSet<string> Provenances = new(StringComparer.Ordinal)
    {
        "upstream", "fork", "modified_in_fork"
    };

    public static readonly HashSet<string> AssertionTypes = new(StringComparer.Ordinal)
    {
        "exists", "equal", "count", "delta", "file_exists", "file_version", "duration_under"
    };

    public static readonly string[] RubricKeys =
    {
        "user_value", "granularity", "duplication", "naming_description",
        "tool_selection", "schemas", "structured_errors", "risk_semantics",
        "undo_retry", "revit_transactions", "compatibility", "performance_context",
        "default_surface"
    };
}

public sealed class ToolCatalogDocument
{
    [JsonProperty("schema_version")]
    public int SchemaVersion { get; set; } = 1;

    [JsonProperty("generated_utc")]
    public DateTimeOffset GeneratedUtc { get; set; }

    [JsonProperty("source_tool_count")]
    public int SourceToolCount { get; set; }

    [JsonProperty("source_wrapper_count")]
    public int SourceWrapperCount { get; set; }

    [JsonProperty("gated_tools")]
    public List<string> GatedTools { get; set; } = new();

    [JsonProperty("tools")]
    public List<ToolCatalogEntry> Tools { get; set; } = new();
}

public sealed class ToolCatalogEntry
{
    [JsonProperty("tool")]
    public string Tool { get; set; } = string.Empty;

    [JsonProperty("title")]
    public string? Title { get; set; }

    [JsonProperty("description")]
    public string? Description { get; set; }

    [JsonProperty("toolset")]
    public string Toolset { get; set; } = "unassigned";

    [JsonProperty("profile")]
    public string Profile { get; set; } = "smoke";

    [JsonProperty("fixture")]
    public string? Fixture { get; set; }

    [JsonProperty("review_status")]
    public string ReviewStatus { get; set; } = "pending";

    [JsonProperty("decision")]
    public string? Decision { get; set; }

    [JsonProperty("test_status")]
    public string TestStatus { get; set; } = "missing";

    [JsonProperty("lifecycle")]
    public string Lifecycle { get; set; } = "legacy_unreviewed";

    [JsonProperty("provenance")]
    public string Provenance { get; set; } = "upstream";

    [JsonProperty("risk")]
    public string Risk { get; set; } = "unknown";

    [JsonProperty("input_schema")]
    public JToken? InputSchema { get; set; }

    [JsonProperty("output_schema")]
    public JToken? OutputSchema { get; set; }

    [JsonProperty("annotations")]
    public JObject? Annotations { get; set; }

    [JsonProperty("dossier")]
    public string? Dossier { get; set; }

    [JsonProperty("recommendation")]
    public string? Recommendation { get; set; }

    [JsonProperty("decision_note")]
    public string? DecisionNote { get; set; }

    [JsonProperty("decision_recorded_utc")]
    public DateTimeOffset? DecisionRecordedUtc { get; set; }

    [JsonProperty("rubric")]
    public Dictionary<string, string> Rubric { get; set; } = new(StringComparer.Ordinal);
}

public sealed class DiscoveredTool
{
    public string Name { get; init; } = string.Empty;
    public string? Title { get; init; }
    public string? Description { get; init; }
    public JToken? InputSchema { get; init; }
    public JToken? OutputSchema { get; init; }
    public JObject? Annotations { get; init; }
}

public sealed class ScenarioDefinition
{
    [JsonProperty("schema_version")]
    public int SchemaVersion { get; set; } = 1;

    [JsonProperty("id")]
    public string Id { get; set; } = string.Empty;

    [JsonProperty("tool")]
    public string Tool { get; set; } = string.Empty;

    [JsonProperty("title")]
    public string Title { get; set; } = string.Empty;

    [JsonProperty("profile")]
    public string Profile { get; set; } = "smoke";

    [JsonProperty("tags")]
    public List<string> Tags { get; set; } = new();

    [JsonProperty("supported_revit_versions")]
    public List<int> SupportedRevitVersions { get; set; } = new();

    [JsonProperty("fixture_id")]
    public string? FixtureId { get; set; }

    [JsonProperty("fixture_source_revit_version")]
    public int? FixtureSourceRevitVersion { get; set; }

    [JsonProperty("observations_before")]
    public List<ToolCallSpec> ObservationsBefore { get; set; } = new();

    [JsonProperty("act")]
    public ToolCallSpec? Act { get; set; }

    [JsonProperty("observations_after")]
    public List<ToolCallSpec> ObservationsAfter { get; set; } = new();

    [JsonProperty("assertions")]
    public List<AssertionSpec> Assertions { get; set; } = new();

    [JsonProperty("reset_policy")]
    public string ResetPolicy { get; set; } = "baseline_restore";

    [JsonProperty("evidence")]
    public List<string> Evidence { get; set; } = new();

    [JsonProperty("budgets")]
    public JObject Budgets { get; set; } = new();
}

public sealed class ToolCallSpec
{
    [JsonProperty("id")]
    public string Id { get; set; } = string.Empty;

    [JsonProperty("tool")]
    public string Tool { get; set; } = string.Empty;

    [JsonProperty("params")]
    public JObject Params { get; set; } = new();

    [JsonProperty("await_file_job")]
    public bool AwaitFileJob { get; set; }

    [JsonProperty("expect_error")]
    public bool ExpectError { get; set; }

    [JsonProperty("expect_file_job_failure")]
    public bool ExpectFileJobFailure { get; set; }

    [JsonProperty("timeout_ms")]
    public int TimeoutMs { get; set; } = 120000;

    [JsonProperty("poll_interval_ms")]
    public int PollIntervalMs { get; set; } = 1000;
}

public sealed class AssertionSpec
{
    [JsonProperty("type")]
    public string Type { get; set; } = string.Empty;

    [JsonProperty("actual")]
    public string? Actual { get; set; }

    [JsonProperty("expected")]
    public JToken? Expected { get; set; }

    [JsonProperty("baseline")]
    public string? Baseline { get; set; }

    [JsonProperty("message")]
    public string? Message { get; set; }
}

public sealed class FixtureRecipe
{
    [JsonProperty("schema_version")]
    public int SchemaVersion { get; set; } = 1;

    [JsonProperty("id")]
    public string Id { get; set; } = string.Empty;

    [JsonProperty("recipe_version")]
    public int RecipeVersion { get; set; } = 1;

    [JsonProperty("kind")]
    public string Kind { get; set; } = "generated";

    [JsonProperty("supported_versions")]
    public List<int> SupportedVersions { get; set; } = new();

    [JsonProperty("unit_system")]
    public string UnitSystem { get; set; } = "metric";

    [JsonProperty("builder")]
    public JObject Builder { get; set; } = new();

    [JsonProperty("expected_inventory")]
    public JObject ExpectedInventory { get; set; } = new();

    [JsonProperty("dependencies")]
    public List<string> Dependencies { get; set; } = new();
}

public sealed class FixtureManifest
{
    [JsonProperty("schema_version")]
    public int SchemaVersion { get; set; } = 1;

    [JsonProperty("id")]
    public string Id { get; set; } = string.Empty;

    [JsonProperty("recipe_version")]
    public int RecipeVersion { get; set; }

    [JsonProperty("revit_year")]
    public int RevitYear { get; set; }

    [JsonProperty("revit_build")]
    public string RevitBuild { get; set; } = string.Empty;

    [JsonProperty("locale")]
    public string Locale { get; set; } = string.Empty;

    [JsonProperty("builder_version")]
    public string BuilderVersion { get; set; } = string.Empty;

    [JsonProperty("created_utc")]
    public DateTimeOffset CreatedUtc { get; set; }

    [JsonProperty("sha256")]
    public string Sha256 { get; set; } = string.Empty;

    [JsonProperty("size")]
    public long Size { get; set; }

    [JsonProperty("inventory")]
    public JObject Inventory { get; set; } = new();

    [JsonProperty("dependency_hashes")]
    public Dictionary<string, string> DependencyHashes { get; set; } = new(StringComparer.Ordinal);
}

public sealed class RunResult
{
    [JsonProperty("schema_version")]
    public int SchemaVersion { get; set; } = 1;

    [JsonProperty("run_id")]
    public string RunId { get; set; } = string.Empty;

    [JsonProperty("scenario_id")]
    public string ScenarioId { get; set; } = string.Empty;

    [JsonProperty("profile")]
    public string Profile { get; set; } = string.Empty;

    [JsonProperty("revit_year")]
    public int? RevitYear { get; set; }

    [JsonProperty("target_id")]
    public string? TargetId { get; set; }

    [JsonProperty("session")]
    public TestSessionInfo? Session { get; set; }

    [JsonProperty("session_lease")]
    public SessionLeaseInfo? SessionLease { get; set; }

    [JsonProperty("dirty_state")]
    public DirtyStateResult? DirtyState { get; set; }

    [JsonProperty("fixture_hash")]
    public string? FixtureHash { get; set; }

    [JsonProperty("fixture_revit_build")]
    public string? FixtureRevitBuild { get; set; }

    [JsonProperty("work_copy")]
    public string? WorkCopy { get; set; }

    [JsonProperty("rerun_command")]
    public string? RerunCommand { get; set; }

    [JsonProperty("started_utc")]
    public DateTimeOffset StartedUtc { get; set; }

    [JsonProperty("finished_utc")]
    public DateTimeOffset FinishedUtc { get; set; }

    [JsonProperty("success")]
    public bool Success { get; set; }

    [JsonProperty("error_code")]
    public string? ErrorCode { get; set; }

    [JsonProperty("error")]
    public string? Error { get; set; }

    [JsonProperty("calls")]
    public List<CallResult> Calls { get; set; } = new();

    [JsonProperty("assertions")]
    public List<AssertionResult> Assertions { get; set; } = new();

    [JsonProperty("stages")]
    public List<StageResult> Stages { get; set; } = new();

    [JsonProperty("evidence")]
    public List<string> Evidence { get; set; } = new();

    [JsonProperty("warnings")]
    public List<string> Warnings { get; set; } = new();

    [JsonProperty("dialogs")]
    public List<string> Dialogs { get; set; } = new();
}

public sealed class TestSessionInfo
{
    [JsonProperty("target_id")]
    public string TargetId { get; set; } = string.Empty;

    [JsonProperty("pid")]
    public int Pid { get; set; }

    [JsonProperty("year")]
    public int RevitYear { get; set; }

    [JsonProperty("role")]
    public string Role { get; set; } = "test";

    [JsonProperty("ownership")]
    public string Ownership { get; set; } = "self";

    [JsonProperty("reused")]
    public bool Reused { get; set; }

    [JsonProperty("started_by_harness")]
    public bool StartedByHarness { get; set; }

    [JsonProperty("handshake_verified")]
    public bool HandshakeVerified { get; set; }
}

public sealed class SessionLeaseInfo
{
    [JsonProperty("owner_id")]
    public string OwnerId { get; set; } = string.Empty;

    [JsonProperty("revit_year")]
    public int RevitYear { get; set; }

    [JsonProperty("run_id")]
    public string RunId { get; set; } = string.Empty;

    [JsonProperty("holder_pid")]
    public int HolderPid { get; set; }

    [JsonProperty("lock_file")]
    public string LockFile { get; set; } = string.Empty;

    [JsonProperty("acquired_utc")]
    public DateTimeOffset AcquiredUtc { get; set; }
}

public sealed class DirtyStateResult
{
    [JsonProperty("checked")]
    public bool Checked { get; set; }

    [JsonProperty("clean")]
    public bool Clean { get; set; }

    [JsonProperty("documents")]
    public JArray Documents { get; set; } = new();
}

public sealed class CallResult
{
    [JsonProperty("id")]
    public string Id { get; set; } = string.Empty;

    [JsonProperty("tool")]
    public string Tool { get; set; } = string.Empty;

    [JsonProperty("params")]
    public JObject Params { get; set; } = new();

    [JsonProperty("started_utc")]
    public DateTimeOffset StartedUtc { get; set; }

    [JsonProperty("duration_ms")]
    public long DurationMs { get; set; }

    [JsonProperty("is_error")]
    public bool IsError { get; set; }

    [JsonProperty("result")]
    public JToken? Result { get; set; }

    [JsonProperty("completion")]
    public JToken? Completion { get; set; }
}

public sealed class AssertionResult
{
    [JsonProperty("type")]
    public string Type { get; set; } = string.Empty;

    [JsonProperty("passed")]
    public bool Passed { get; set; }

    [JsonProperty("message")]
    public string Message { get; set; } = string.Empty;

    [JsonProperty("actual")]
    public JToken? Actual { get; set; }

    [JsonProperty("expected")]
    public JToken? Expected { get; set; }
}

public sealed class StageResult
{
    [JsonProperty("name")]
    public string Name { get; set; } = string.Empty;

    [JsonProperty("state")]
    public string State { get; set; } = string.Empty;

    [JsonProperty("started_utc")]
    public DateTimeOffset StartedUtc { get; set; }

    [JsonProperty("finished_utc")]
    public DateTimeOffset FinishedUtc { get; set; }

    [JsonProperty("duration_ms")]
    public long DurationMs { get; set; }

    [JsonProperty("error_code")]
    public string? ErrorCode { get; set; }

    [JsonProperty("details")]
    public JObject? Details { get; set; }
}

public sealed class ValidationIssue
{
    public string Code { get; init; } = string.Empty;
    public string Path { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
}
