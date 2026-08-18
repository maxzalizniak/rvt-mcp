using System;
using RvtMcp.Server;
using Xunit;

namespace RvtMcp.Tests
{
    public class BatchWorkerLaunchPolicyTests
    {
        [Fact]
        public void First_worker_starts_immediately_and_later_workers_wait_for_the_interval()
        {
            var state = new BatchWorkerLaunchState();
            var started = new DateTime(2026, 8, 18, 6, 0, 0, DateTimeKind.Utc);

            Assert.True(BatchWorkerLaunchPolicy.CanStart(state, started));
            BatchWorkerLaunchPolicy.RecordStart(state, started, 60000);

            Assert.False(BatchWorkerLaunchPolicy.CanStart(state, started.AddMilliseconds(59999)));
            Assert.True(BatchWorkerLaunchPolicy.CanStart(state, started.AddMilliseconds(60000)));
        }

        [Fact]
        public void Zero_delay_preserves_immediate_multi_worker_start_behavior()
        {
            var state = new BatchWorkerLaunchState();
            var started = new DateTime(2026, 8, 18, 6, 0, 0, DateTimeKind.Utc);

            BatchWorkerLaunchPolicy.RecordStart(state, started, 0);

            Assert.True(BatchWorkerLaunchPolicy.CanStart(state, started));
        }

        [Fact]
        public void Replacement_worker_uses_the_same_start_to_start_interval()
        {
            var state = new BatchWorkerLaunchState();
            var firstStart = new DateTime(2026, 8, 18, 6, 0, 0, DateTimeKind.Utc);
            BatchWorkerLaunchPolicy.RecordStart(state, firstStart, 60000);
            BatchWorkerLaunchPolicy.RecordStartupFailure(state, "exit code 1", firstStart.AddSeconds(20));

            Assert.False(BatchWorkerLaunchPolicy.CanStart(state, firstStart.AddSeconds(59)));
            Assert.True(BatchWorkerLaunchPolicy.CanStart(state, firstStart.AddSeconds(60)));
        }

        [Fact]
        public void Three_consecutive_unproductive_failures_open_the_startup_circuit()
        {
            var state = new BatchWorkerLaunchState();
            var now = new DateTime(2026, 8, 18, 6, 0, 0, DateTimeKind.Utc);

            BatchWorkerLaunchPolicy.RecordStartupFailure(state, "first", now);
            BatchWorkerLaunchPolicy.RecordStartupFailure(state, "second", now.AddMinutes(1));
            Assert.False(state.StartFailureLimitReached);

            BatchWorkerLaunchPolicy.RecordStartupFailure(state, "third", now.AddMinutes(2));

            Assert.True(state.StartFailureLimitReached);
            Assert.False(BatchWorkerLaunchPolicy.CanStart(state, now.AddHours(1)));
            Assert.Equal(3, state.ConsecutiveStartupFailures);
        }

        [Fact]
        public void Worker_claiming_its_first_file_resets_consecutive_startup_failures()
        {
            var state = new BatchWorkerLaunchState();
            var now = new DateTime(2026, 8, 18, 6, 0, 0, DateTimeKind.Utc);
            BatchWorkerLaunchPolicy.RecordStartupFailure(state, "first", now);
            BatchWorkerLaunchPolicy.RecordStartupFailure(state, "second", now.AddMinutes(1));

            BatchWorkerLaunchPolicy.RecordProductiveStart(state, now.AddMinutes(2));

            Assert.Equal(0, state.ConsecutiveStartupFailures);
            Assert.False(state.StartFailureLimitReached);
            Assert.Null(state.LastStartupFailure);
        }

    }
}
