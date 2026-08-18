using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;

namespace RvtMcp.Plugin.Batch
{
    public static class WorksharedCentralJobPolicy
    {
        public const int CurrentSchemaVersion = 2;
        public const string DefaultMode = "detach_preserve_worksets";
        public const string DefaultSaveMode = "replace_original_central";

        public static bool ShouldReject(FileJobDefinition job) =>
            job == null || job.SchemaVersion < CurrentSchemaVersion ||
            string.Equals(job.WorksharedMode, "reject", StringComparison.OrdinalIgnoreCase);

        public static void ValidateModes(string mode, string saveMode, string worksetOpenMode)
        {
            if (!new[] { "detach_preserve_worksets", "reject" }.Contains(mode, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException("workshared_mode must be detach_preserve_worksets or reject.");
            if (!string.Equals(saveMode, DefaultSaveMode, StringComparison.OrdinalIgnoreCase))
                throw new ArgumentException("workshared_save_mode must be replace_original_central.");
            if (!new[] { "open_all", "close_all", "last_viewed" }.Contains(worksetOpenMode, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException("workset_open_mode must be open_all, close_all, or last_viewed.");
        }

        public static string GetSourceWorksharingKind(bool isCentral, bool isLocal)
        {
            if (isCentral)
                return "central";
            if (isLocal)
                return "local";
            throw new InvalidOperationException(
                "WORKSHARED_LOCAL_OR_CENTRAL_REQUIRED: the workshared input is neither a central model nor a local model.");
        }

        public static void EnsureSupportedLocalPath(string path)
        {
            var fullPath = Path.GetFullPath(path ?? string.Empty);
            if (!Path.IsPathRooted(fullPath) || fullPath.StartsWith(@"\\", StringComparison.Ordinal))
                throw new InvalidOperationException("UNSUPPORTED_STORAGE: workshared replacement requires a local fixed-volume path.");
            var root = Path.GetPathRoot(fullPath);
            var drive = new DriveInfo(root);
            if (drive.DriveType != DriveType.Fixed)
                throw new InvalidOperationException("UNSUPPORTED_STORAGE: workshared replacement requires a local fixed volume.");

            if (File.Exists(fullPath) && (File.GetAttributes(fullPath) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidOperationException("UNSUPPORTED_STORAGE: reparse-point files are not supported for central replacement.");

            var current = new DirectoryInfo(Path.GetDirectoryName(fullPath));
            while (current != null)
            {
                if ((current.Attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidOperationException("UNSUPPORTED_STORAGE: reparse-point paths are not supported for central replacement.");
                current = current.Parent;
            }
        }

        public static void PopulateArtifactPaths(FileJobItem item)
        {
            var directory = Path.GetDirectoryName(item.Path);
            var stem = Path.GetFileNameWithoutExtension(item.Path);
            item.CommitId = string.IsNullOrWhiteSpace(item.CommitId) ? Guid.NewGuid().ToString("N") : item.CommitId;
            item.BackupPath = Path.Combine(directory, stem + ".rvt-mcp-backup." + item.CommitId + ".rvt");
            item.ManifestPath = Path.Combine(directory, "." + stem + ".rvt-mcp-manifest." + item.CommitId + ".json");
        }

        public static string GetLeasePath(string sourcePath) =>
            Path.Combine(Path.GetDirectoryName(sourcePath), "." + Path.GetFileName(sourcePath) + ".rvt-mcp.lock");

        public static FileStream AcquireLease(string sourcePath) => new FileStream(
            GetLeasePath(sourcePath), FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None,
            1, FileOptions.DeleteOnClose | FileOptions.WriteThrough);

        public static void ProbeExclusiveSourceAccess(string sourcePath)
        {
            using var stream = new FileStream(
                sourcePath, FileMode.Open, FileAccess.ReadWrite, FileShare.None,
                1, FileOptions.WriteThrough);
            stream.Flush(true);
        }

        public static void EnsureCommitCapacity(string sourcePath)
        {
            var sourceLength = new FileInfo(sourcePath).Length;
            var drive = new DriveInfo(Path.GetPathRoot(Path.GetFullPath(sourcePath)));
            // Immutable backup + Revit save working space, with growth allowance
            // and a small fixed margin for journals/Revit sidecars.
            var required = checked((long)Math.Ceiling(sourceLength * 2.5d) + 256L * 1024L * 1024L);
            if (drive.AvailableFreeSpace < required)
                throw new InvalidOperationException(
                    $"INSUFFICIENT_DISK_SPACE: {required} bytes required, {drive.AvailableFreeSpace} available.");
        }

        public static string ComputeSha256(string path)
        {
            using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var hash = SHA256.Create();
            return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", string.Empty);
        }

        public static string Classify(WorksharedCommitManifest manifest)
        {
            if (manifest == null)
                return "manifest_missing";
            var sourceHash = TryHash(manifest.SourcePath);
            var backupHash = TryHash(manifest.BackupPath);

            if (Same(sourceHash, manifest.ResultHash) && Same(backupHash, manifest.SourceHash))
                return "committed";
            if (Same(sourceHash, manifest.SourceHash) && Same(backupHash, manifest.SourceHash))
                return "not_committed";
            return "ambiguous";
        }

        private static string TryHash(string path)
        {
            try { return string.IsNullOrWhiteSpace(path) || !File.Exists(path) ? null : ComputeSha256(path); }
            catch { return null; }
        }

        private static bool Same(string left, string right) =>
            !string.IsNullOrWhiteSpace(left) &&
            string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
    }
}
