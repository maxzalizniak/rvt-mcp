using System;
using Newtonsoft.Json;

namespace RvtMcp.Server
{
    internal static class FileJobWatchdogPolicy
    {
        internal const int DefaultInactivityTimeoutSeconds = 60;
        internal const int MinInactivityTimeoutSeconds = 30;
        internal const int MaxInactivityTimeoutSeconds = 300;
        internal const int DecisionGraceSeconds = 60;
        internal const int MinExtensionSeconds = DecisionGraceSeconds + 1;
        internal const int MaxExtensionSeconds = 1800;

        internal static void ValidateInactivityTimeout(int seconds)
        {
            if (seconds < MinInactivityTimeoutSeconds || seconds > MaxInactivityTimeoutSeconds)
                throw new ArgumentOutOfRangeException(
                    nameof(seconds),
                    $"inactivity_timeout_seconds must be between {MinInactivityTimeoutSeconds} and {MaxInactivityTimeoutSeconds}.");
        }

        internal static void ValidateExtension(int seconds)
        {
            if (seconds < MinExtensionSeconds || seconds > MaxExtensionSeconds)
                throw new ArgumentOutOfRangeException(
                    nameof(seconds),
                    $"extension_seconds must be between {MinExtensionSeconds} and {MaxExtensionSeconds}.");
        }

        internal static bool ShouldWarn(DateTime nowUtc, DateTime lastActivityUtc, int inactivityTimeoutSeconds) =>
            nowUtc - lastActivityUtc >= TimeSpan.FromSeconds(inactivityTimeoutSeconds);

        internal static DateTime DefaultHardDeadline(DateTime warningUtc) =>
            warningUtc.AddSeconds(DecisionGraceSeconds);

        internal static DateTime MaxHardDeadline(DateTime warningUtc) =>
            warningUtc.AddSeconds(MaxExtensionSeconds);

        internal static DateTime ExtendedHardDeadline(DateTime warningUtc, int extensionSeconds)
        {
            ValidateExtension(extensionSeconds);
            return warningUtc.AddSeconds(extensionSeconds);
        }

        internal static bool HasActivityResumed(
            FileJobWatchdogWarning warning,
            string workerId,
            string itemId,
            DateTime lastActivityUtc) =>
            !string.Equals(warning.WorkerId, workerId, StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(warning.ItemId, itemId, StringComparison.OrdinalIgnoreCase) ||
            lastActivityUtc > warning.LastActivityUtc;

        internal static bool HasExpired(DateTime nowUtc, DateTime hardDeadlineUtc) =>
            nowUtc >= hardDeadlineUtc;

        internal static string ExtensionRejection(
            FileJobWatchdogWarning warning,
            FileJobWatchdogExtensionRequest request,
            bool cancelRequested,
            DateTime nowUtc,
            DateTime requestedDeadline)
        {
            if (cancelRequested)
                return "job_cancelling";
            if (warning.ResolvedUtc.HasValue ||
                string.Equals(warning.State, "expired", StringComparison.OrdinalIgnoreCase))
                return "warning_inactive";
            if (request.RequestedUtc >= warning.HardDeadlineUtc)
                return "request_after_hard_deadline";
            if (requestedDeadline <= warning.HardDeadlineUtc)
                return "deadline_not_extended";
            if (requestedDeadline <= nowUtc)
                return "requested_deadline_elapsed";
            return null;
        }
    }

    internal sealed class FileJobWatchdogWarning
    {
        [JsonProperty("warning_id")]
        public string WarningId { get; set; }
        [JsonProperty("code")]
        public string Code { get; set; } = "FILE_JOB_INACTIVITY_WARNING";
        [JsonProperty("state")]
        public string State { get; set; } = "warning";
        [JsonProperty("worker_id")]
        public string WorkerId { get; set; }
        [JsonProperty("worker_pid")]
        public int WorkerPid { get; set; }
        [JsonProperty("item_id")]
        public string ItemId { get; set; }
        [JsonProperty("path")]
        public string Path { get; set; }
        [JsonProperty("phase")]
        public string Phase { get; set; }
        [JsonProperty("last_activity_utc")]
        public DateTime LastActivityUtc { get; set; }
        [JsonProperty("warning_utc")]
        public DateTime WarningUtc { get; set; }
        [JsonProperty("inactivity_timeout_seconds")]
        public int InactivityTimeoutSeconds { get; set; }
        [JsonProperty("default_hard_deadline_utc")]
        public DateTime DefaultHardDeadlineUtc { get; set; }
        [JsonProperty("max_hard_deadline_utc")]
        public DateTime MaxHardDeadlineUtc { get; set; }
        [JsonProperty("hard_deadline_utc")]
        public DateTime HardDeadlineUtc { get; set; }
        [JsonProperty("extension_seconds")]
        public int? ExtensionSeconds { get; set; }
        [JsonProperty("extension_reason")]
        public string ExtensionReason { get; set; }
        [JsonProperty("extension_requested_utc")]
        public DateTime? ExtensionRequestedUtc { get; set; }
        [JsonProperty("extension_status")]
        public string ExtensionStatus { get; set; }
        [JsonProperty("extension_error")]
        public string ExtensionError { get; set; }
        [JsonProperty("resolved_utc")]
        public DateTime? ResolvedUtc { get; set; }
        [JsonProperty("resolution")]
        public string Resolution { get; set; }
    }

    internal sealed class FileJobWatchdogExtensionRequest
    {
        [JsonProperty("job_id")]
        public string JobId { get; set; }
        [JsonProperty("warning_id")]
        public string WarningId { get; set; }
        [JsonProperty("extension_seconds")]
        public int ExtensionSeconds { get; set; }
        [JsonProperty("reason")]
        public string Reason { get; set; }
        [JsonProperty("requested_utc")]
        public DateTime RequestedUtc { get; set; }
    }
}
