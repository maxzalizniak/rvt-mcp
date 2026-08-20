using System.Text.RegularExpressions;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RvtMcp.TestHarness.Core;

public sealed class CatalogService
{
    private static readonly Regex ToolsetRegex = new("Toolset\\(\"([^\"]+)\"\\)", RegexOptions.Compiled);
    private static readonly Regex ToolRegex = new("McpServerTool\\(Name\\s*=\\s*\"([^\"]+)\"", RegexOptions.Compiled);

    public ToolCatalogDocument Load(string path)
    {
        if (!File.Exists(path))
        {
            return new ToolCatalogDocument();
        }

        return JsonConvert.DeserializeObject<ToolCatalogDocument>(File.ReadAllText(path))
               ?? new ToolCatalogDocument();
    }

    public void Save(string path, ToolCatalogDocument catalog)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonConvert.SerializeObject(catalog, Formatting.Indented) + Environment.NewLine);
    }

    public ToolCatalogDocument Sync(
        IEnumerable<DiscoveredTool> discovered,
        ToolCatalogDocument existing,
        IReadOnlyDictionary<string, string> toolsets,
        ISet<string> upstreamTools,
        ISet<string>? modifiedInFork = null)
    {
        var previous = existing.Tools.ToDictionary(tool => tool.Tool, StringComparer.Ordinal);
        var tools = new List<ToolCatalogEntry>();

        foreach (var source in discovered.OrderBy(tool => tool.Name, StringComparer.Ordinal))
        {
            previous.TryGetValue(source.Name, out var item);
            item ??= new ToolCatalogEntry
            {
                Tool = source.Name,
                ReviewStatus = "pending",
                TestStatus = "missing",
                Lifecycle = "legacy_unreviewed",
                Fixture = "minimal-project"
            };
            item.Provenance = !upstreamTools.Contains(source.Name)
                ? "fork"
                : modifiedInFork?.Contains(source.Name) == true ? "modified_in_fork" : "upstream";

            item.Title = source.Title;
            item.Description = source.Description;
            item.Toolset = toolsets.TryGetValue(source.Name, out var toolset) ? toolset : "unassigned";
            item.InputSchema = source.InputSchema?.DeepClone();
            item.OutputSchema = source.OutputSchema?.DeepClone();
            item.Annotations = source.Annotations == null ? null : (JObject)source.Annotations.DeepClone();
            item.Risk = InferRisk(source.Annotations);
            item.Profile = item.Risk == "read_only" ? "smoke" : item.Profile;

            foreach (var rubricKey in HarnessValues.RubricKeys)
            {
                item.Rubric.TryAdd(rubricKey, "n/a");
            }

            tools.Add(item);
        }

        return new ToolCatalogDocument
        {
            SchemaVersion = 1,
            GeneratedUtc = DateTimeOffset.UtcNow,
            SourceToolCount = tools.Count,
            SourceWrapperCount = toolsets.Count,
            GatedTools = toolsets.Keys.Except(tools.Select(tool => tool.Tool), StringComparer.Ordinal).OrderBy(name => name, StringComparer.Ordinal).ToList(),
            Tools = tools.OrderBy(tool => tool.Toolset, StringComparer.Ordinal)
                .ThenBy(tool => tool.Tool, StringComparer.Ordinal)
                .ToList()
        };
    }

    public static IReadOnlyDictionary<string, string> ReadToolsets(string programSourcePath)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        var current = "unassigned";
        foreach (var line in File.ReadLines(programSourcePath))
        {
            var toolsetMatch = ToolsetRegex.Match(line);
            if (toolsetMatch.Success)
            {
                current = toolsetMatch.Groups[1].Value;
            }

            var toolMatch = ToolRegex.Match(line);
            if (toolMatch.Success)
            {
                result[toolMatch.Groups[1].Value] = current;
            }
        }
        return result;
    }

    public static ISet<string> ReadToolNamesFromProgramText(IEnumerable<string> lines)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var line in lines)
        {
            var match = ToolRegex.Match(line);
            if (match.Success) result.Add(match.Groups[1].Value);
        }
        return result;
    }

    public static IReadOnlyDictionary<string, string> ReadToolFingerprints(IEnumerable<string> lines)
    {
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        string? currentName = null;
        var current = new List<string>();
        foreach (var line in lines)
        {
            var match = ToolRegex.Match(line);
            if (match.Success)
            {
                Flush();
                currentName = match.Groups[1].Value;
            }
            if (currentName != null) current.Add(line.Trim());
        }
        Flush();
        return result;

        void Flush()
        {
            if (currentName == null) return;
            result[currentName] = CanonicalJson.Sha256(new JValue(string.Join("\n", current)));
            currentName = null;
            current.Clear();
        }
    }

    private static string InferRisk(JObject? annotations)
    {
        if (annotations?.Value<bool?>("readOnlyHint") == true ||
            annotations?.Value<bool?>("read_only_hint") == true)
        {
            return "read_only";
        }
        if (annotations?.Value<bool?>("destructiveHint") == true ||
            annotations?.Value<bool?>("destructive_hint") == true)
        {
            return "destructive";
        }
        return "additive_or_stateful";
    }
}
