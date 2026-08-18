using System;
using System.IO;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin.Batch;
using RvtMcp.Server;
using Xunit;

namespace RvtMcp.Tests
{
    public class FileJobWatchdogPolicyTests
    {
        [Fact]
        public void Legacy_job_definition_keeps_default_sixty_second_threshold()
        {
            var definition = JsonConvert.DeserializeObject<FileJobDefinition>("{}");

            Assert.Equal(60, definition.InactivityTimeoutSeconds);
        }

        [Theory]
        [InlineData(30)]
        [InlineData(60)]
        [InlineData(300)]
        public void Inactivity_threshold_accepts_supported_bounds(int seconds)
        {
            FileJobWatchdogPolicy.ValidateInactivityTimeout(seconds);
        }

        [Theory]
        [InlineData(29)]
        [InlineData(301)]
        public void Inactivity_threshold_rejects_values_outside_supported_bounds(int seconds)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                FileJobWatchdogPolicy.ValidateInactivityTimeout(seconds));
        }

        [Fact]
        public void Warning_starts_exactly_at_the_sixty_second_boundary()
        {
            var lastActivity = new DateTime(2026, 8, 18, 8, 0, 0, DateTimeKind.Utc);

            Assert.False(FileJobWatchdogPolicy.ShouldWarn(
                lastActivity.AddSeconds(59), lastActivity, 60));
            Assert.True(FileJobWatchdogPolicy.ShouldWarn(
                lastActivity.AddSeconds(60), lastActivity, 60));
        }

        [Fact]
        public void Default_grace_and_extension_have_fixed_absolute_deadlines()
        {
            var warningUtc = new DateTime(2026, 8, 18, 8, 1, 0, DateTimeKind.Utc);

            Assert.Equal(warningUtc.AddSeconds(60),
                FileJobWatchdogPolicy.DefaultHardDeadline(warningUtc));
            Assert.Equal(warningUtc.AddMinutes(30),
                FileJobWatchdogPolicy.MaxHardDeadline(warningUtc));
            Assert.Equal(warningUtc.AddMinutes(20),
                FileJobWatchdogPolicy.ExtendedHardDeadline(warningUtc, 1200));
        }

        [Theory]
        [InlineData(60)]
        [InlineData(1801)]
        public void Extension_rejects_invalid_bounds(int seconds)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                FileJobWatchdogPolicy.ValidateExtension(seconds));
        }

        [Fact]
        public void Activity_or_replacement_invalidates_only_the_matching_attempt_warning()
        {
            var lastActivity = new DateTime(2026, 8, 18, 8, 0, 0, DateTimeKind.Utc);
            var warning = Warning(lastActivity);

            Assert.False(FileJobWatchdogPolicy.HasActivityResumed(
                warning, "w-1", "item-1", lastActivity));
            Assert.True(FileJobWatchdogPolicy.HasActivityResumed(
                warning, "w-1", "item-1", lastActivity.AddSeconds(1)));
            Assert.True(FileJobWatchdogPolicy.HasActivityResumed(
                warning, "w-2", "item-1", lastActivity));
            Assert.True(FileJobWatchdogPolicy.HasActivityResumed(
                warning, "w-1", "item-2", lastActivity));
        }

        [Fact]
        public void Cancellation_and_stale_requests_are_rejected()
        {
            var warningUtc = new DateTime(2026, 8, 18, 8, 1, 0, DateTimeKind.Utc);
            var warning = Warning(warningUtc.AddMinutes(-1));
            warning.WarningUtc = warningUtc;
            warning.HardDeadlineUtc = warningUtc.AddSeconds(60);
            var request = new FileJobWatchdogExtensionRequest
            {
                RequestedUtc = warningUtc.AddSeconds(10),
                ExtensionSeconds = 1200
            };
            var requestedDeadline = warningUtc.AddSeconds(1200);

            Assert.Equal("job_cancelling", FileJobWatchdogPolicy.ExtensionRejection(
                warning, request, true, warningUtc.AddSeconds(11), requestedDeadline));

            request.RequestedUtc = warning.HardDeadlineUtc;
            Assert.Equal("request_after_hard_deadline", FileJobWatchdogPolicy.ExtensionRejection(
                warning, request, false, warningUtc.AddSeconds(61), requestedDeadline));

            warning.ResolvedUtc = warningUtc.AddSeconds(5);
            Assert.Equal("warning_inactive", FileJobWatchdogPolicy.ExtensionRejection(
                warning, request, false, warningUtc.AddSeconds(6), requestedDeadline));
        }

        [Fact]
        public void Extension_request_is_durable_and_identical_retry_is_idempotent()
        {
            var directory = CreateJobDirectory(out var warning);
            try
            {
                var requestedUtc = warning.WarningUtc.AddSeconds(10);
                var first = JObject.FromObject(FileJobManager.ExtendWatchdogInDirectory(
                    directory, "job-1", warning.WarningId, 1200, "Revit upgrade is still expected", requestedUtc));
                var second = JObject.FromObject(FileJobManager.ExtendWatchdogInDirectory(
                    directory, "job-1", warning.WarningId, 1200, "Revit upgrade is still expected", requestedUtc.AddSeconds(1)));

                Assert.False(first.Value<bool>("idempotent"));
                Assert.True(second.Value<bool>("idempotent"));
                var persisted = FileJobManager.ReadJson<FileJobWatchdogExtensionRequest>(
                    Path.Combine(directory, "watchdog-requests", warning.WarningId + ".json"));
                Assert.Equal(1200, persisted.ExtensionSeconds);
                Assert.Equal("Revit upgrade is still expected", persisted.Reason);
                Assert.Equal(requestedUtc, persisted.RequestedUtc);
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        [Fact]
        public void Different_second_extension_request_is_rejected()
        {
            var directory = CreateJobDirectory(out var warning);
            try
            {
                FileJobManager.ExtendWatchdogInDirectory(
                    directory, "job-1", warning.WarningId, 1200, "first", warning.WarningUtc.AddSeconds(10));

                Assert.Throws<InvalidOperationException>(() =>
                    FileJobManager.ExtendWatchdogInDirectory(
                        directory, "job-1", warning.WarningId, 1500, "second", warning.WarningUtc.AddSeconds(11)));
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        [Fact]
        public void Supervisor_accepts_persisted_runtime_extension_and_cancellation_invalidates_it()
        {
            var directory = CreateJobDirectory(out var warning);
            try
            {
                var requestedUtc = warning.WarningUtc.AddSeconds(10);
                FileJobManager.ExtendWatchdogInDirectory(
                    directory, "job-1", warning.WarningId, 1200, "upgrade is active", requestedUtc);

                BatchSupervisor.ProcessWatchdogRequests(
                    directory, new FileJobControl { DesiredWorkers = 1 }, requestedUtc.AddSeconds(1));
                var accepted = FileJobManager.ReadJson<FileJobWatchdogWarning>(
                    Path.Combine(directory, "watchdogs", warning.WarningId + ".json"));
                Assert.Equal("extended", accepted.State);
                Assert.Equal("accepted", accepted.ExtensionStatus);
                Assert.Equal(warning.WarningUtc.AddSeconds(1200), accepted.HardDeadlineUtc);
                Assert.Equal("upgrade is active", accepted.ExtensionReason);

                BatchSupervisor.ProcessWatchdogRequests(
                    directory,
                    new FileJobControl { DesiredWorkers = 1, CancelRequested = true },
                    requestedUtc.AddSeconds(2));
                var invalidated = FileJobManager.ReadJson<FileJobWatchdogWarning>(
                    Path.Combine(directory, "watchdogs", warning.WarningId + ".json"));
                Assert.Equal("warning", invalidated.State);
                Assert.Equal("invalidated", invalidated.ExtensionStatus);
                Assert.Equal("job_cancelling", invalidated.ExtensionError);
                Assert.Equal(warning.DefaultHardDeadlineUtc, invalidated.HardDeadlineUtc);
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        [Fact]
        public void File_job_status_exposes_persisted_policy_and_warning()
        {
            var directory = CreateJobDirectory(out var warning);
            try
            {
                foreach (var name in new[] { "pending", "completed", "failed", "skipped", "workers" })
                    Directory.CreateDirectory(Path.Combine(directory, name));
                FileJobManager.WriteJsonAtomic(Path.Combine(directory, "job.json"), new FileJobDefinition
                {
                    JobId = "job-1",
                    TargetVersion = "2025",
                    InactivityTimeoutSeconds = 90
                });

                var status = JObject.FromObject(FileJobManager.GetFromDirectory("job-1", directory));

                Assert.Equal(90, status.Value<int>("inactivity_timeout_seconds"));
                Assert.Equal(90, status["watchdog_policy"].Value<int>("inactivity_timeout_seconds"));
                Assert.Equal(60, status["watchdog_policy"].Value<int>("decision_grace_seconds"));
                Assert.Equal(1800, status["watchdog_policy"].Value<int>("max_extension_seconds"));
                var persistedWarning = Assert.Single((JArray)status["watchdog_warnings"]);
                Assert.Equal(warning.WarningId, persistedWarning.Value<string>("warning_id"));
                Assert.Equal("FILE_JOB_INACTIVITY_WARNING", persistedWarning.Value<string>("code"));
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        [Fact]
        public void Cancelling_or_terminal_job_cannot_request_an_extension()
        {
            var directory = CreateJobDirectory(out var warning);
            try
            {
                FileJobManager.WriteJsonAtomic(Path.Combine(directory, "control.json"), new FileJobControl
                {
                    DesiredWorkers = 1,
                    CancelRequested = true
                });
                Assert.Throws<InvalidOperationException>(() =>
                    FileJobManager.ExtendWatchdogInDirectory(
                        directory, "job-1", warning.WarningId, 1200, "cancelled", warning.WarningUtc.AddSeconds(10)));

                FileJobManager.WriteJsonAtomic(Path.Combine(directory, "control.json"), new FileJobControl
                {
                    DesiredWorkers = 1
                });
                File.Delete(Path.Combine(directory, "running", "item-1.w-1.json"));
                Assert.Throws<InvalidOperationException>(() =>
                    FileJobManager.ExtendWatchdogInDirectory(
                        directory, "job-1", warning.WarningId, 1200, "terminal", warning.WarningUtc.AddSeconds(10)));
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        private static string CreateJobDirectory(out FileJobWatchdogWarning warning)
        {
            var directory = Path.Combine(Path.GetTempPath(), "rvt-mcp-watchdog-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path.Combine(directory, "running"));
            Directory.CreateDirectory(Path.Combine(directory, "watchdogs"));
            Directory.CreateDirectory(Path.Combine(directory, "watchdog-requests"));
            FileJobManager.WriteJsonAtomic(Path.Combine(directory, "control.json"), new FileJobControl
            {
                DesiredWorkers = 1
            });
            FileJobManager.WriteJsonAtomic(Path.Combine(directory, "running", "item-1.w-1.json"), new FileJobItem
            {
                ItemId = "item-1",
                Path = @"C:\Models\A1.rvt"
            });
            var warningUtc = new DateTime(2026, 8, 18, 8, 1, 0, DateTimeKind.Utc);
            warning = Warning(warningUtc.AddMinutes(-1));
            warning.WarningId = Guid.NewGuid().ToString("N");
            warning.WarningUtc = warningUtc;
            warning.DefaultHardDeadlineUtc = warningUtc.AddSeconds(60);
            warning.MaxHardDeadlineUtc = warningUtc.AddMinutes(30);
            warning.HardDeadlineUtc = warningUtc.AddSeconds(60);
            FileJobManager.WriteJsonAtomic(
                Path.Combine(directory, "watchdogs", warning.WarningId + ".json"), warning);
            return directory;
        }

        private static FileJobWatchdogWarning Warning(DateTime lastActivityUtc) => new FileJobWatchdogWarning
        {
            WarningId = Guid.NewGuid().ToString("N"),
            WorkerId = "w-1",
            WorkerPid = 123,
            ItemId = "item-1",
            Path = @"C:\Models\A1.rvt",
            Phase = "opening",
            LastActivityUtc = lastActivityUtc,
            WarningUtc = lastActivityUtc.AddSeconds(60),
            InactivityTimeoutSeconds = 60,
            DefaultHardDeadlineUtc = lastActivityUtc.AddSeconds(120),
            MaxHardDeadlineUtc = lastActivityUtc.AddSeconds(1860),
            HardDeadlineUtc = lastActivityUtc.AddSeconds(120)
        };
    }
}
