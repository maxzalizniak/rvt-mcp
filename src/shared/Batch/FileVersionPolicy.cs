using System;
using System.Linq;

namespace RvtMcp.Plugin.Batch
{
    public sealed class FileVersionDecision
    {
        public string Action { get; set; }
        public string Reason { get; set; }
        public int SourceYear { get; set; }
        public int TargetYear { get; set; }
        public bool UpgradeRequired { get; set; }
        public string EffectivePolicy { get; set; }
    }

    public static class FileVersionPolicy
    {
        public const int CurrentSchemaVersion = 3;
        public const string DefaultPolicy = "same_or_older";

        public static void Validate(string policy)
        {
            if (!new[] { "same_or_older", "upgrade_only", "same_version_only" }
                .Contains(policy, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException(
                    "version_policy must be same_or_older, upgrade_only, or same_version_only.");
        }

        public static string Resolve(FileJobDefinition job, bool isWorkshared)
        {
            if (job == null)
                throw new ArgumentNullException(nameof(job));
            if (!string.IsNullOrWhiteSpace(job.VersionPolicy))
            {
                Validate(job.VersionPolicy);
                return job.VersionPolicy.ToLowerInvariant();
            }

            // Preserve durable behavior when an unfinished schema-v1/v2 job is
            // read by a newer worker. Schema v2 already processed workshared
            // target-version files, while non-workshared files were skipped.
            if (job.SchemaVersion >= CurrentSchemaVersion ||
                job.SchemaVersion >= WorksharedCentralJobPolicy.CurrentSchemaVersion && isWorkshared)
                return DefaultPolicy;
            return "upgrade_only";
        }

        public static FileVersionDecision Decide(
            FileJobDefinition job,
            string sourceFormat,
            bool isWorkshared)
        {
            var sourceYear = ParseYear(sourceFormat);
            var targetYear = ParseYear(job?.TargetVersion);
            var policy = Resolve(job, isWorkshared);
            var upgradeRequired = sourceYear < targetYear;

            if (sourceYear > targetYear)
                return Decision("fail", "SOURCE_VERSION_NEWER_THAN_TARGET");
            if (string.Equals(policy, "upgrade_only", StringComparison.OrdinalIgnoreCase) && !upgradeRequired)
                return Decision(
                    "skip",
                    string.IsNullOrWhiteSpace(job.VersionPolicy) ? "TARGET_VERSION" : "VERSION_POLICY_EXCLUDED");
            if (string.Equals(policy, "same_version_only", StringComparison.OrdinalIgnoreCase) && upgradeRequired)
                return Decision("skip", "VERSION_POLICY_EXCLUDED");
            return Decision("process", null);

            FileVersionDecision Decision(string action, string reason) => new FileVersionDecision
            {
                Action = action,
                Reason = reason,
                SourceYear = sourceYear,
                TargetYear = targetYear,
                UpgradeRequired = upgradeRequired,
                EffectivePolicy = policy
            };
        }

        public static int ParseYear(string value)
        {
            var digits = new string((value ?? string.Empty).Where(char.IsDigit).ToArray());
            if (digits.Length >= 4 && int.TryParse(digits.Substring(0, 4), out var year))
                return year;
            throw new ArgumentException("Could not determine the Revit file version.");
        }
    }
}
