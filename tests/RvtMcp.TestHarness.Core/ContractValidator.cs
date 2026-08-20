using Newtonsoft.Json;

namespace RvtMcp.TestHarness.Core;

public sealed class ContractValidator
{
    public IReadOnlyList<ValidationIssue> ValidateAll(HarnessPaths paths)
    {
        var issues = new List<ValidationIssue>();
        var catalog = Load<ToolCatalogDocument>(paths.CatalogPath, issues);
        var recipes = LoadMany<FixtureRecipe>(paths.RecipeRoot, issues);
        var scenarios = LoadMany<ScenarioDefinition>(paths.ScenarioRoot, issues);

        if (catalog != null) ValidateCatalog(catalog, issues);
        ValidateRecipes(recipes, issues);
        ValidateScenarios(scenarios, recipes, catalog, issues);
        return issues;
    }

    private static void ValidateCatalog(ToolCatalogDocument catalog, List<ValidationIssue> issues)
    {
        var duplicates = catalog.Tools.GroupBy(tool => tool.Tool, StringComparer.Ordinal)
            .Where(group => group.Count() > 1);
        foreach (var duplicate in duplicates)
        {
            Add(issues, "CATALOG_DUPLICATE_TOOL", "catalog", duplicate.Key);
        }

        if (catalog.SourceToolCount != catalog.Tools.Count)
        {
            Add(issues, "CATALOG_COUNT_MISMATCH", "catalog.source_tool_count",
                $"expected {catalog.SourceToolCount}, found {catalog.Tools.Count}");
        }
        if (catalog.SourceWrapperCount != catalog.SourceToolCount + catalog.GatedTools.Count)
        {
            Add(issues, "CATALOG_WRAPPER_COUNT_MISMATCH", "catalog.source_wrapper_count",
                $"expected {catalog.SourceWrapperCount}, exposed {catalog.SourceToolCount}, gated {catalog.GatedTools.Count}");
        }

        foreach (var tool in catalog.Tools)
        {
            var path = $"catalog.tools[{tool.Tool}]";
            if (string.IsNullOrWhiteSpace(tool.Tool)) Add(issues, "TOOL_NAME_REQUIRED", path, "tool is required");
            if (string.IsNullOrWhiteSpace(tool.Toolset)) Add(issues, "TOOLSET_REQUIRED", path, "toolset is required");
            Check(HarnessValues.Profiles, tool.Profile, "PROFILE_INVALID", path, issues);
            Check(HarnessValues.ReviewStatuses, tool.ReviewStatus, "REVIEW_STATUS_INVALID", path, issues);
            Check(HarnessValues.TestStatuses, tool.TestStatus, "TEST_STATUS_INVALID", path, issues);
            Check(HarnessValues.Lifecycles, tool.Lifecycle, "LIFECYCLE_INVALID", path, issues);
            Check(HarnessValues.Provenances, tool.Provenance, "PROVENANCE_INVALID", path, issues);
            if (tool.Decision != null) Check(HarnessValues.Decisions, tool.Decision, "DECISION_INVALID", path, issues);
            if (tool.ReviewStatus is "decided" or "verified" && tool.Decision == null)
            {
                Add(issues, "DECISION_REQUIRED", path, "decided/verified tool requires decision");
            }
            if (tool.Lifecycle == "stable" && tool.ReviewStatus != "verified")
            {
                Add(issues, "STABLE_REQUIRES_VERIFIED", path, "stable tool must be verified");
            }
        }
    }

    private static void ValidateRecipes(IReadOnlyList<FixtureRecipe> recipes, List<ValidationIssue> issues)
    {
        foreach (var recipe in recipes)
        {
            var path = $"fixtures[{recipe.Id}]";
            if (string.IsNullOrWhiteSpace(recipe.Id)) Add(issues, "FIXTURE_ID_REQUIRED", path, "id is required");
            if (recipe.Kind is not ("generated" or "seeded")) Add(issues, "FIXTURE_KIND_INVALID", path, recipe.Kind);
            if (recipe.SupportedVersions.Count == 0) Add(issues, "FIXTURE_VERSIONS_REQUIRED", path, "supported_versions is empty");
        }
    }

    private static void ValidateScenarios(
        IReadOnlyList<ScenarioDefinition> scenarios,
        IReadOnlyList<FixtureRecipe> recipes,
        ToolCatalogDocument? catalog,
        List<ValidationIssue> issues)
    {
        var fixtureIds = recipes.Select(recipe => recipe.Id).ToHashSet(StringComparer.Ordinal);
        var tools = catalog?.Tools.Select(tool => tool.Tool).ToHashSet(StringComparer.Ordinal)
                    ?? new HashSet<string>(StringComparer.Ordinal);
        foreach (var scenario in scenarios)
        {
            var path = $"scenarios[{scenario.Id}]";
            if (string.IsNullOrWhiteSpace(scenario.Id)) Add(issues, "SCENARIO_ID_REQUIRED", path, "id is required");
            if (string.IsNullOrWhiteSpace(scenario.Tool)) Add(issues, "SCENARIO_TOOL_REQUIRED", path, "tool is required");
            Check(HarnessValues.Profiles, scenario.Profile, "SCENARIO_PROFILE_INVALID", path, issues);
            if (tools.Count > 0 && !tools.Contains(scenario.Tool)) Add(issues, "SCENARIO_TOOL_UNKNOWN", path, scenario.Tool);
            if (scenario.Profile != "contract" &&
                (string.IsNullOrWhiteSpace(scenario.FixtureId) || !fixtureIds.Contains(scenario.FixtureId)))
            {
                Add(issues, "SCENARIO_FIXTURE_UNKNOWN", path, scenario.FixtureId ?? "<null>");
            }
            if (scenario.Act == null) Add(issues, "SCENARIO_ACT_REQUIRED", path, "act is required");
            foreach (var assertion in scenario.Assertions)
            {
                Check(HarnessValues.AssertionTypes, assertion.Type, "ASSERTION_TYPE_INVALID", path, issues);
            }
        }
    }

    private static T? Load<T>(string path, List<ValidationIssue> issues)
    {
        if (!File.Exists(path))
        {
            Add(issues, "FILE_MISSING", path, "required file does not exist");
            return default;
        }
        try
        {
            return JsonConvert.DeserializeObject<T>(File.ReadAllText(path));
        }
        catch (Exception exception)
        {
            Add(issues, "JSON_INVALID", path, exception.Message);
            return default;
        }
    }

    private static IReadOnlyList<T> LoadMany<T>(string directory, List<ValidationIssue> issues)
    {
        if (!Directory.Exists(directory))
        {
            Add(issues, "DIRECTORY_MISSING", directory, "required directory does not exist");
            return Array.Empty<T>();
        }

        var result = new List<T>();
        foreach (var path in Directory.EnumerateFiles(directory, "*.json", SearchOption.AllDirectories))
        {
            var value = Load<T>(path, issues);
            if (value != null) result.Add(value);
        }
        return result;
    }

    private static void Check(ISet<string> allowed, string value, string code, string path, List<ValidationIssue> issues)
    {
        if (!allowed.Contains(value)) Add(issues, code, path, value);
    }

    private static void Add(List<ValidationIssue> issues, string code, string path, string message) =>
        issues.Add(new ValidationIssue { Code = code, Path = path, Message = message });
}
