using Newtonsoft.Json.Linq;

namespace RvtMcp.TestHarness.Core;

public sealed class TestSessionCoordinator
{
    public async Task<TestSessionInfo> EnsureAsync(
        int revitYear,
        IHarnessToolClient client,
        string? explicitTarget = null,
        CancellationToken cancellationToken = default)
    {
        var available = await CallRequiredAsync(client, "revit_list_available_targets", new JObject(), cancellationToken);
        var targets = available.SelectToken("$.data.targets") as JArray ?? new JArray();
        var selected = SelectTarget(targets, revitYear, explicitTarget);
        var reused = selected != null;

        if (selected == null)
        {
            var ensured = await CallRequiredAsync(client, "revit_ensure_session", new JObject
            {
                ["version"] = revitYear.ToString(),
                ["role"] = "test",
                ["reuse_existing"] = true
            }, cancellationToken);
            selected = ensured["data"] as JObject
                       ?? throw new InvalidOperationException("REVIT_SESSION_ENSURE_RESULT_INVALID");
            reused = selected.Value<bool?>("reused") ?? false;
        }

        var targetId = selected.Value<string>("target_id")
                       ?? throw new InvalidOperationException("REVIT_TARGET_ID_MISSING");
        var switched = await CallRequiredAsync(client, "revit_switch_target", new JObject
        {
            ["target_id"] = targetId,
            ["verify"] = false
        }, cancellationToken);
        if (switched.SelectToken("$.data.ok")?.Value<bool?>() != true)
            throw new InvalidOperationException("REVIT_TARGET_SWITCH_FAILED");

        await CallRequiredAsync(client, "revit_list_documents", new JObject(), cancellationToken);
        return new TestSessionInfo
        {
            TargetId = targetId,
            Pid = selected.Value<int?>("pid") ?? 0,
            RevitYear = revitYear,
            Role = selected.Value<string>("role") ?? "test",
            Ownership = selected.Value<string>("ownership") ?? "self",
            Reused = reused,
            StartedByHarness = !reused,
            HandshakeVerified = true
        };
    }

    private static JObject? SelectTarget(JArray targets, int revitYear, string? explicitTarget)
    {
        var candidates = targets.OfType<JObject>().Where(target =>
            target.Value<string>("year") == revitYear.ToString() &&
            target.Value<string>("role") == "test" &&
            target.Value<string>("ownership") == "self").ToArray();
        if (!string.IsNullOrWhiteSpace(explicitTarget))
        {
            var exact = targets.OfType<JObject>().FirstOrDefault(target =>
                string.Equals(target.Value<string>("target_id"), explicitTarget, StringComparison.OrdinalIgnoreCase));
            if (exact == null) throw new InvalidOperationException("REVIT_TARGET_NOT_FOUND");
            if (exact.Value<string>("role") != "test" || exact.Value<string>("ownership") != "self")
                throw new InvalidOperationException("TARGET_OWNED_BY_ANOTHER_TASK");
            if (exact.Value<string>("year") != revitYear.ToString())
                throw new InvalidOperationException("REVIT_TARGET_YEAR_MISMATCH");
            return exact;
        }
        if (candidates.Length > 1)
            throw new InvalidOperationException("REVIT_TARGET_AMBIGUOUS: pass --target <target_id>");
        return candidates.SingleOrDefault();
    }

    private static async Task<JObject> CallRequiredAsync(
        IHarnessToolClient client,
        string tool,
        JObject arguments,
        CancellationToken cancellationToken)
    {
        var result = await client.CallAsync(tool, arguments, cancellationToken) as JObject
                     ?? throw new InvalidOperationException($"{tool.ToUpperInvariant()}_RESULT_INVALID");
        if (result.Value<bool?>("is_error") == true ||
            result.SelectToken("$.data.success")?.Value<bool?>() == false ||
            result.SelectToken("$.data.ok")?.Value<bool?>() == false)
            throw new InvalidOperationException($"TOOL_CALL_FAILED:{tool}:{result["data"]}");
        return result;
    }
}
