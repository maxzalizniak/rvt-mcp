using System;
using Newtonsoft.Json;

namespace RvtMcp.Server
{
    internal sealed class BatchWorkerLaunchState
    {
        [JsonProperty("last_worker_start_utc")]
        public DateTime? LastWorkerStartUtc { get; set; }

        [JsonProperty("next_worker_start_utc")]
        public DateTime? NextWorkerStartUtc { get; set; }

        [JsonProperty("consecutive_startup_failures")]
        public int ConsecutiveStartupFailures { get; set; }

        [JsonProperty("startup_failure_limit")]
        public int StartupFailureLimit { get; set; } = 3;

        [JsonProperty("start_failure_limit_reached")]
        public bool StartFailureLimitReached { get; set; }

        [JsonProperty("last_startup_failure")]
        public string LastStartupFailure { get; set; }

        [JsonProperty("updated_utc")]
        public DateTime UpdatedUtc { get; set; }
    }

    internal static class BatchWorkerLaunchPolicy
    {
        internal const int MaxConsecutiveStartupFailures = 3;

        internal static bool CanStart(BatchWorkerLaunchState state, DateTime utcNow) =>
            !state.StartFailureLimitReached &&
            (!state.NextWorkerStartUtc.HasValue || utcNow >= state.NextWorkerStartUtc.Value);

        internal static void RecordStart(BatchWorkerLaunchState state, DateTime utcNow, int delayMs)
        {
            state.LastWorkerStartUtc = utcNow;
            state.NextWorkerStartUtc = utcNow.AddMilliseconds(delayMs);
            state.UpdatedUtc = utcNow;
        }

        internal static void RecordProductiveStart(BatchWorkerLaunchState state, DateTime utcNow)
        {
            state.ConsecutiveStartupFailures = 0;
            state.StartFailureLimitReached = false;
            state.LastStartupFailure = null;
            state.UpdatedUtc = utcNow;
        }

        internal static void RecordStartupFailure(BatchWorkerLaunchState state, string failure, DateTime utcNow)
        {
            state.ConsecutiveStartupFailures++;
            state.StartFailureLimitReached =
                state.ConsecutiveStartupFailures >= MaxConsecutiveStartupFailures;
            state.LastStartupFailure = failure;
            state.UpdatedUtc = utcNow;
        }
    }
}
