using System.Net;
using System.Text;
using System.Xml.Linq;
using Newtonsoft.Json;

namespace RvtMcp.TestHarness.Core;

public sealed class ReportRenderer
{
    public void WriteAll(string runDirectory, RunResult result)
    {
        Directory.CreateDirectory(runDirectory);
        File.WriteAllText(Path.Combine(runDirectory, "result.json"), JsonConvert.SerializeObject(result, Formatting.Indented) + Environment.NewLine);
        new XDocument(BuildJUnit(result)).Save(Path.Combine(runDirectory, "junit.xml"));
        File.WriteAllText(Path.Combine(runDirectory, "index.html"), BuildHtml(result), new UTF8Encoding(false));
    }

    private static XElement BuildJUnit(RunResult result)
    {
        var failures = result.Assertions.Count(assertion => !assertion.Passed) + (result.ErrorCode == null ? 0 : 1);
        var suite = new XElement("testsuite",
            new XAttribute("name", result.ScenarioId),
            new XAttribute("tests", Math.Max(1, result.Assertions.Count)),
            new XAttribute("failures", failures),
            new XAttribute("time", Math.Max(0, (result.FinishedUtc - result.StartedUtc).TotalSeconds).ToString("0.###", System.Globalization.CultureInfo.InvariantCulture)));

        if (result.Assertions.Count == 0)
        {
            var test = new XElement("testcase", new XAttribute("name", result.ScenarioId));
            if (!result.Success) test.Add(new XElement("failure", new XAttribute("message", result.ErrorCode ?? "RUN_FAILED"), result.Error));
            suite.Add(test);
        }
        else
        {
            foreach (var assertion in result.Assertions)
            {
                var test = new XElement("testcase", new XAttribute("name", assertion.Message));
                if (!assertion.Passed) test.Add(new XElement("failure", new XAttribute("message", assertion.Type), assertion.Message));
                suite.Add(test);
            }
        }
        return suite;
    }

    private static string BuildHtml(RunResult result)
    {
        static string E(object? value) => WebUtility.HtmlEncode(value?.ToString() ?? string.Empty);
        var builder = new StringBuilder();
        builder.AppendLine("<!doctype html><html lang=\"uk\"><head><meta charset=\"utf-8\"><title>rvt-mcp harness report</title>");
        builder.AppendLine("<style>body{font-family:Segoe UI,Arial,sans-serif;margin:32px;color:#1f2937}table{border-collapse:collapse;width:100%;margin:16px 0}th,td{border:1px solid #d1d5db;padding:8px;text-align:left;vertical-align:top}.ok{color:#047857}.bad{color:#b91c1c}pre{white-space:pre-wrap;background:#f3f4f6;padding:12px;border-radius:6px}</style></head><body>");
        var runCss = result.Success ? "ok" : "bad";
        var runLabel = result.Success ? "PASS" : "FAIL";
        builder.AppendLine($"<h1>{E(result.ScenarioId)}</h1><p class=\"{runCss}\">{runLabel} · {E(result.RunId)} · {E(result.Profile)}</p>");
        builder.AppendLine($"<p>Revit: {E(result.RevitYear)} · Target: <code>{E(result.TargetId)}</code> · Fixture build: {E(result.FixtureRevitBuild)} · Fixture SHA-256: <code>{E(result.FixtureHash)}</code></p>");
        if (result.Session != null)
            builder.AppendLine($"<p>Session PID: {result.Session.Pid} · Ownership: {E(result.Session.Ownership)} · Reused: {result.Session.Reused} · Started by harness: {result.Session.StartedByHarness} · Handshake: {result.Session.HandshakeVerified}</p>");
        if (result.SessionLease != null)
            builder.AppendLine($"<p>Lease owner: <code>{E(result.SessionLease.OwnerId)}</code> · Holder PID: {result.SessionLease.HolderPid} · Acquired: {E(result.SessionLease.AcquiredUtc)}</p>");
        if (result.DirtyState != null)
            builder.AppendLine($"<p>Dirty-state preflight: <strong class=\"{(result.DirtyState.Clean ? "ok" : "bad")}\">{(result.DirtyState.Clean ? "CLEAN" : "DIRTY")}</strong> · Open documents: {result.DirtyState.Documents.Count}</p>");
        builder.AppendLine($"<p>Work copy: <code>{E(result.WorkCopy)}</code></p>");
        if (!string.IsNullOrWhiteSpace(result.RerunCommand)) builder.AppendLine($"<h2>Повторити лише цей сценарій</h2><pre>{E(result.RerunCommand)}</pre>");
        if (!string.IsNullOrWhiteSpace(result.Error)) builder.AppendLine($"<h2>Failure</h2><p><strong>{E(result.ErrorCode)}</strong></p><pre>{E(result.Error)}</pre>");
        builder.AppendLine("<h2>Stages</h2><table><tr><th>Stage</th><th>State</th><th>Duration</th><th>Error</th></tr>");
        foreach (var stage in result.Stages) builder.AppendLine($"<tr><td>{E(stage.Name)}</td><td>{E(stage.State)}</td><td>{stage.DurationMs} ms</td><td>{E(stage.ErrorCode)}</td></tr>");
        builder.AppendLine("</table><h2>Assertions</h2><table><tr><th>Type</th><th>Result</th><th>Message</th><th>Actual</th><th>Expected</th></tr>");
        foreach (var assertion in result.Assertions)
        {
            var assertionCss = assertion.Passed ? "ok" : "bad";
            var assertionLabel = assertion.Passed ? "PASS" : "FAIL";
            builder.AppendLine($"<tr><td>{E(assertion.Type)}</td><td class=\"{assertionCss}\">{assertionLabel}</td><td>{E(assertion.Message)}</td><td><pre>{E(assertion.Actual?.ToString(Formatting.Indented))}</pre></td><td><pre>{E(assertion.Expected?.ToString(Formatting.Indented))}</pre></td></tr>");
        }
        builder.AppendLine("</table><h2>Evidence</h2><ul>");
        foreach (var evidence in result.Evidence) builder.AppendLine($"<li><code>{E(evidence)}</code></li>");
        builder.AppendLine("</ul>");
        if (result.Warnings.Count > 0) builder.AppendLine($"<h2>Warnings</h2><pre>{E(string.Join(Environment.NewLine, result.Warnings))}</pre>");
        if (result.Dialogs.Count > 0) builder.AppendLine($"<h2>Dialogs</h2><pre>{E(string.Join(Environment.NewLine, result.Dialogs))}</pre>");
        builder.AppendLine("<h2>Calls</h2>");
        foreach (var call in result.Calls)
        {
            builder.AppendLine($"<h3>{E(call.Id)} · {E(call.Tool)} · {call.DurationMs} ms</h3><h4>Parameters</h4><pre>{E(call.Params.ToString(Formatting.Indented))}</pre><h4>Result</h4><pre>{E(call.Result?.ToString(Formatting.Indented))}</pre>");
            if (call.Completion != null) builder.AppendLine($"<h4>Completion</h4><pre>{E(call.Completion.ToString(Formatting.Indented))}</pre>");
        }
        builder.AppendLine("</body></html>");
        return builder.ToString();
    }
}
