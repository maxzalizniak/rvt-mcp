using System.Diagnostics;
using System.IO.Compression;
using Newtonsoft.Json.Linq;

namespace RvtMcp.TestHarness.Core;

public sealed class SeedReleaseService
{
    private readonly HarnessPaths _paths;

    public SeedReleaseService(HarnessPaths paths) => _paths = paths;

    public async Task<FixtureImportResult> DownloadAndImportAsync(string fixtureId, int revitYear, CancellationToken cancellationToken = default)
    {
        if (!File.Exists(_paths.ReleaseManifestPath))
            throw new InvalidOperationException("SEED_RELEASE_MANIFEST_NOT_FOUND");
        var manifest = JObject.Parse(File.ReadAllText(_paths.ReleaseManifestPath));
        var entry = (manifest["seeds"] as JArray)?.OfType<JObject>().SingleOrDefault(item =>
            item.Value<string>("fixture_id") == fixtureId && item.Value<int?>("revit_year") == revitYear);
        if (entry == null) throw new InvalidOperationException("SEED_RELEASE_ENTRY_NOT_FOUND");
        var repository = manifest.Value<string>("repository") ?? throw new InvalidOperationException("SEED_RELEASE_REPOSITORY_REQUIRED");
        var tag = entry.Value<string>("release_tag") ?? throw new InvalidOperationException("SEED_RELEASE_TAG_REQUIRED");
        var asset = entry.Value<string>("asset") ?? throw new InvalidOperationException("SEED_RELEASE_ASSET_REQUIRED");
        var downloadRoot = Path.Combine(_paths.ArtifactRoot, "seed-download", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(downloadRoot);

        await RunGhAsync(new[] { "auth", "status" }, _paths.RepositoryRoot, cancellationToken);
        await RunGhAsync(new[] { "release", "download", tag, "--repo", repository, "--pattern", asset, "--dir", downloadRoot }, _paths.RepositoryRoot, cancellationToken);
        var assetPath = Path.Combine(downloadRoot, asset);
        if (!File.Exists(assetPath)) throw new InvalidOperationException("SEED_RELEASE_ASSET_NOT_DOWNLOADED");
        if (entry.Value<string>("sha256") is { Length: > 0 } expected &&
            !string.Equals(CanonicalJson.Sha256File(assetPath), expected, StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("SEED_RELEASE_ASSET_HASH_MISMATCH");
        var extracted = Path.Combine(downloadRoot, "extracted");
        ZipFile.ExtractToDirectory(assetPath, extracted);
        return new FixtureStore(_paths).ImportSeeds(extracted);
    }

    private static async Task RunGhAsync(IEnumerable<string> arguments, string workingDirectory, CancellationToken cancellationToken)
    {
        var info = new ProcessStartInfo("gh")
        {
            WorkingDirectory = workingDirectory,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        foreach (var argument in arguments) info.ArgumentList.Add(argument);
        using var process = Process.Start(info) ?? throw new InvalidOperationException("GH_START_FAILED");
        var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        var output = await stdout;
        var error = await stderr;
        if (process.ExitCode != 0)
            throw new InvalidOperationException("GH_COMMAND_FAILED:" + Sanitize(output + Environment.NewLine + error));
    }

    private static string Sanitize(string value)
    {
        // gh does not normally print credentials; keep only bounded diagnostic text
        // and redact common authorization/token shapes defensively.
        var text = value.Length > 2000 ? value[..2000] : value;
        text = System.Text.RegularExpressions.Regex.Replace(text, @"(?i)(token|authorization)\s*[:=]\s*\S+", "$1=[REDACTED]");
        text = System.Text.RegularExpressions.Regex.Replace(text, @"gh[pousr]_[A-Za-z0-9_]+", "[REDACTED]");
        return text.Trim();
    }
}
