namespace RvtMcp.TestHarness.Core;

public sealed class HarnessPaths
{
    public HarnessPaths(string repositoryRoot)
    {
        RepositoryRoot = Path.GetFullPath(repositoryRoot);
    }

    public string RepositoryRoot { get; }
    public string DefinitionsRoot => Path.Combine(RepositoryRoot, "tests", "TestHarness");
    public string CatalogPath => Path.Combine(DefinitionsRoot, "catalog", "tools.json");
    public string ScenarioRoot => Path.Combine(DefinitionsRoot, "scenarios");
    public string RecipeRoot => Path.Combine(DefinitionsRoot, "fixtures", "recipes");
    public string ReleaseManifestPath => Path.Combine(DefinitionsRoot, "fixtures", "release-manifest.json");
    public string SchemaRoot => Path.Combine(DefinitionsRoot, "schemas");
    public string ProgramSourcePath => Path.Combine(RepositoryRoot, "src", "server", "Program.cs");
    public string GoldenToolsPath => Path.Combine(RepositoryRoot, "tests", "RvtMcp.Tests", "Golden", "tools-list.json");
    public string FixtureRoot => Path.Combine(RepositoryRoot, ".zbt-dev", "models", "fixtures");
    public string SeedInboxRoot => Path.Combine(RepositoryRoot, ".zbt-dev", "models", "seed-inbox");
    public string RunRoot => Path.Combine(RepositoryRoot, ".zbt-dev", "runs");
    public string ArtifactRoot => Path.Combine(RepositoryRoot, ".zbt-dev", "artifacts");
    public string ReviewRoot => Path.Combine(RepositoryRoot, ".zbt-dev", "docs", "tool-review");

    public static HarnessPaths Discover(string? startDirectory = null)
    {
        var current = new DirectoryInfo(Path.GetFullPath(startDirectory ?? Environment.CurrentDirectory));
        while (current != null)
        {
            if (File.Exists(Path.Combine(current.FullName, "src", "RvtMcp.sln")) &&
                File.Exists(Path.Combine(current.FullName, "AGENTS.md")))
            {
                return new HarnessPaths(current.FullName);
            }
            current = current.Parent;
        }

        throw new InvalidOperationException("HARNESS_REPOSITORY_ROOT_NOT_FOUND");
    }
}
