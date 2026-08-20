using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RvtMcp.TestHarness.Core;

public sealed class FixtureStore
{
    private readonly HarnessPaths _paths;

    public FixtureStore(HarnessPaths paths)
    {
        _paths = paths;
    }

    public FixtureRecipe LoadRecipe(string fixtureId)
    {
        var path = Path.Combine(_paths.RecipeRoot, fixtureId + ".json");
        if (!File.Exists(path)) throw new InvalidOperationException($"FIXTURE_RECIPE_NOT_FOUND:{fixtureId}");
        return JsonConvert.DeserializeObject<FixtureRecipe>(File.ReadAllText(path))
               ?? throw new InvalidOperationException($"FIXTURE_RECIPE_INVALID:{fixtureId}");
    }

    public string ComputeCacheKey(
        FixtureRecipe recipe,
        int revitYear,
        string revitBuild,
        string locale,
        string builderVersion,
        IReadOnlyDictionary<string, string>? dependencyHashes = null)
    {
        var token = JObject.FromObject(new
        {
            recipe,
            revit_year = revitYear,
            revit_build = revitBuild,
            locale,
            builder_version = builderVersion,
            dependency_hashes = dependencyHashes ?? new Dictionary<string, string>()
        });
        return CanonicalJson.Sha256(token);
    }

    public FixtureResolution Resolve(string fixtureId, int revitYear)
    {
        var yearRoots = new[]
        {
            Path.Combine(_paths.FixtureRoot, fixtureId, revitYear.ToString()),
            Path.Combine(_paths.SeedInboxRoot, fixtureId, revitYear.ToString())
        };
        if (!yearRoots.Any(Directory.Exists))
        {
            return FixtureResolution.Missing(fixtureId, revitYear, "FIXTURE_CACHE_MISSING");
        }

        foreach (var manifestPath in yearRoots.Where(Directory.Exists)
                     .SelectMany(root => Directory.EnumerateFiles(root, "manifest.json", SearchOption.AllDirectories)))
        {
            FixtureManifest? manifest;
            try
            {
                manifest = JsonConvert.DeserializeObject<FixtureManifest>(File.ReadAllText(manifestPath));
            }
            catch
            {
                continue;
            }
            if (manifest == null || manifest.Id != fixtureId || manifest.RevitYear != revitYear) continue;

            var modelPath = Directory.EnumerateFiles(Path.GetDirectoryName(manifestPath)!, "*", SearchOption.TopDirectoryOnly)
                .FirstOrDefault(path => path.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase) ||
                                        path.EndsWith(".rfa", StringComparison.OrdinalIgnoreCase));
            if (modelPath == null) continue;
            var info = new FileInfo(modelPath);
            if (info.Length != manifest.Size) continue;
            var hash = CanonicalJson.Sha256File(modelPath);
            if (!string.Equals(hash, manifest.Sha256, StringComparison.OrdinalIgnoreCase)) continue;
            return FixtureResolution.Found(fixtureId, revitYear, modelPath, manifestPath, manifest);
        }

        return FixtureResolution.Missing(fixtureId, revitYear, "FIXTURE_CACHE_INVALID");
    }

    public WorkCopy CreateWorkCopy(FixtureResolution fixture, string runDirectory)
    {
        if (!fixture.Exists || fixture.ModelPath == null || fixture.Manifest == null)
        {
            throw new InvalidOperationException("FIXTURE_NOT_RESOLVED");
        }

        var workRoot = Path.Combine(runDirectory, "work");
        Directory.CreateDirectory(workRoot);
        var target = Path.Combine(workRoot, Path.GetFileName(fixture.ModelPath));
        File.Copy(fixture.ModelPath, target, overwrite: false);
        return new WorkCopy
        {
            BaselinePath = fixture.ModelPath,
            BaselineHash = fixture.Manifest.Sha256,
            Path = target
        };
    }

    public FixtureImportResult ImportSeeds(string sourceDirectory)
    {
        if (!Directory.Exists(sourceDirectory))
        {
            throw new DirectoryNotFoundException(sourceDirectory);
        }

        Directory.CreateDirectory(_paths.SeedInboxRoot);
        var result = new FixtureImportResult();
        foreach (var manifestPath in Directory.EnumerateFiles(sourceDirectory, "manifest.json", SearchOption.AllDirectories))
        {
            try
            {
                var manifest = JsonConvert.DeserializeObject<FixtureManifest>(File.ReadAllText(manifestPath))
                               ?? throw new InvalidDataException("manifest is empty");
                var recipe = LoadRecipe(manifest.Id);
                if (recipe.Kind != "seeded") throw new InvalidDataException("recipe is not seeded");
                if (!recipe.SupportedVersions.Contains(manifest.RevitYear)) throw new InvalidDataException("Revit year is not supported by recipe");
                if (!System.Text.RegularExpressions.Regex.IsMatch(manifest.Sha256 ?? string.Empty, "^[a-fA-F0-9]{64}$"))
                    throw new InvalidDataException("sha256 format is invalid");
                if (string.IsNullOrWhiteSpace(manifest.RevitBuild)) throw new InvalidDataException("Revit build is missing");
                var modelPath = Directory.EnumerateFiles(Path.GetDirectoryName(manifestPath)!, "*", SearchOption.TopDirectoryOnly)
                    .FirstOrDefault(path => path.EndsWith(".rvt", StringComparison.OrdinalIgnoreCase) ||
                                            path.EndsWith(".rfa", StringComparison.OrdinalIgnoreCase))
                    ?? throw new InvalidDataException("model file is missing");
                ValidateSeedInventory(recipe, manifest, modelPath);
                var info = new FileInfo(modelPath);
                if (info.Length != manifest.Size) throw new InvalidDataException("size mismatch");
                if (!string.Equals(CanonicalJson.Sha256File(modelPath), manifest.Sha256, StringComparison.OrdinalIgnoreCase))
                {
                    throw new InvalidDataException("sha256 mismatch");
                }

                var manifestHash = manifest.Sha256 ?? throw new InvalidDataException("sha256 is missing");
                var targetRoot = Path.Combine(_paths.SeedInboxRoot, manifest.Id, manifest.RevitYear.ToString(), manifestHash[..12]);
                Directory.CreateDirectory(targetRoot);
                var targetModel = Path.Combine(targetRoot, Path.GetFileName(modelPath));
                var targetManifest = Path.Combine(targetRoot, "manifest.json");
                if (!File.Exists(targetModel)) File.Copy(modelPath, targetModel, overwrite: false);
                if (!File.Exists(targetManifest)) File.Copy(manifestPath, targetManifest, overwrite: false);
                result.Imported.Add(new JObject
                {
                    ["fixture_id"] = manifest.Id,
                    ["revit_year"] = manifest.RevitYear,
                    ["sha256"] = manifest.Sha256,
                    ["path"] = targetRoot
                });
            }
            catch (Exception exception)
            {
                result.Rejected.Add(new JObject
                {
                    ["manifest"] = manifestPath,
                    ["error"] = exception.Message
                });
            }
        }
        return result;
    }

    private static void ValidateSeedInventory(FixtureRecipe recipe, FixtureManifest manifest, string modelPath)
    {
        var kind = manifest.Inventory.Value<string>("document_kind");
        var extension = Path.GetExtension(modelPath);
        if (kind == "project" && !extension.Equals(".rvt", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("project inventory requires an .rvt file");
        if (kind == "family" && !extension.Equals(".rfa", StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("family inventory requires an .rfa file");
        var expectedKind = recipe.ExpectedInventory.Value<string>("document_kind");
        if (!string.IsNullOrWhiteSpace(expectedKind) && !string.Equals(expectedKind, kind, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("document kind does not match recipe inventory");
        var expectedLevels = recipe.ExpectedInventory.Value<int?>("levels");
        if (expectedLevels.HasValue && manifest.Inventory.Value<int?>("levels") != expectedLevels)
            throw new InvalidDataException("level count does not match recipe inventory");
        var minimumLevels = recipe.ExpectedInventory.Value<int?>("levels_min");
        if (minimumLevels.HasValue && (manifest.Inventory.Value<int?>("levels") ?? 0) < minimumLevels)
            throw new InvalidDataException("level count is below recipe minimum");
        var sentinel = recipe.ExpectedInventory.Value<string>("sentinel");
        if (!string.IsNullOrWhiteSpace(sentinel) && manifest.Inventory.Value<string>("sentinel") != sentinel)
            throw new InvalidDataException("fixture sentinel does not match recipe");
        if (recipe.ExpectedInventory["named_views"] is JArray expectedViews)
        {
            var actual = (manifest.Inventory["named_views"] as JArray)?.Values<string>()
                             .Where(value => value != null).Select(value => value!)
                             .ToHashSet(StringComparer.OrdinalIgnoreCase)
                         ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (expectedViews.Values<string>().Where(view => view != null).Any(view => !actual.Contains(view!)))
                throw new InvalidDataException("named view inventory does not match recipe");
        }
    }
}

public sealed class FixtureResolution
{
    public string FixtureId { get; init; } = string.Empty;
    public int RevitYear { get; init; }
    public bool Exists { get; init; }
    public string? ErrorCode { get; init; }
    public string? ModelPath { get; init; }
    public string? ManifestPath { get; init; }
    public FixtureManifest? Manifest { get; init; }

    public static FixtureResolution Found(string fixtureId, int revitYear, string modelPath, string manifestPath, FixtureManifest manifest) =>
        new() { FixtureId = fixtureId, RevitYear = revitYear, Exists = true, ModelPath = modelPath, ManifestPath = manifestPath, Manifest = manifest };

    public static FixtureResolution Missing(string fixtureId, int revitYear, string errorCode) =>
        new() { FixtureId = fixtureId, RevitYear = revitYear, Exists = false, ErrorCode = errorCode };
}

public sealed class WorkCopy
{
    public string BaselinePath { get; init; } = string.Empty;
    public string BaselineHash { get; init; } = string.Empty;
    public string Path { get; init; } = string.Empty;
}

public sealed class FixtureImportResult
{
    public List<JObject> Imported { get; } = new();
    public List<JObject> Rejected { get; } = new();
}
