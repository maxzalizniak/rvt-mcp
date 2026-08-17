using System;
using RvtMcp.Plugin;
using Xunit;

namespace RvtMcp.Tests
{
    public class DocumentLifecycleProgressTests
    {
        [Theory]
        [InlineData(0, 100, 25, 25d)]
        [InlineData(10, 20, 15, 50d)]
        [InlineData(0, 100, -5, 0d)]
        [InlineData(0, 100, 120, 100d)]
        public void Percentage_is_normalized(int lower, int upper, int position, double expected)
        {
            Assert.Equal(expected, DocumentLifecycleProgressTracker.CalculatePercent(lower, upper, position));
        }

        [Fact]
        public void Invalid_range_has_no_percentage()
        {
            Assert.Null(DocumentLifecycleProgressTracker.CalculatePercent(5, 5, 5));
        }

        [Fact]
        public void Update_advances_sequence_and_activity_time()
        {
            var started = new DateTime(2026, 8, 17, 8, 0, 0, DateTimeKind.Utc);
            var updated = started.AddMinutes(4);
            var tracker = new DocumentLifecycleProgressTracker("op", "open", started);

            tracker.Update("Upgrading", 0, 200, 50, "PositionChanged", updated);
            var snapshot = tracker.Snapshot();

            Assert.Equal(1, snapshot.Sequence);
            Assert.Equal(updated, snapshot.LastActivityUtc);
            Assert.Equal(25d, snapshot.Percent);
            Assert.Equal("Upgrading", snapshot.Caption);
            Assert.Equal((long)TimeSpan.FromMinutes(4).TotalMilliseconds, snapshot.MaxSilenceMilliseconds);
        }

        [Fact]
        public void Unknown_dialog_pauses_inactivity_with_diagnostic_metadata()
        {
            var started = new DateTime(2026, 8, 17, 8, 0, 0, DateTimeKind.Utc);
            var requested = started.AddSeconds(10);
            var tracker = new DocumentLifecycleProgressTracker("op", "open", started);

            tracker.AwaitUserDecision(
                "Dialog_Unknown", "TaskDialogShowingEventArgs", "Choose an option", requested);
            var snapshot = tracker.Snapshot();

            Assert.True(snapshot.AwaitingUserDecision);
            Assert.Equal("AwaitingUserDecision", snapshot.Stage);
            Assert.Equal("Dialog_Unknown", snapshot.DialogId);
            Assert.Equal("TaskDialogShowingEventArgs", snapshot.DialogType);
            Assert.Equal("Choose an option", snapshot.DialogMessage);
            Assert.Equal(requested, snapshot.UserDecisionRequestedUtc);
            Assert.False(DocumentLifecycleInactivityPolicy.HasExpired(
                snapshot, started.AddHours(1), TimeSpan.FromSeconds(60)));
        }

        [Fact]
        public void Next_revit_progress_resumes_timeout_without_counting_user_wait_as_silence()
        {
            var started = new DateTime(2026, 8, 17, 8, 0, 0, DateTimeKind.Utc);
            var tracker = new DocumentLifecycleProgressTracker("op", "open", started);
            tracker.Update("Upgrade", 0, 100, 1, "PositionChanged", started.AddSeconds(5));
            tracker.AwaitUserDecision(
                "Dialog_Unknown", "DialogBoxShowingEventArgs", null, started.AddSeconds(10));

            var resumed = started.AddMinutes(10);
            tracker.Update("Upgrade", 0, 100, 2, "PositionChanged", resumed);
            var snapshot = tracker.Snapshot();

            Assert.False(snapshot.AwaitingUserDecision);
            Assert.Null(snapshot.DialogId);
            Assert.Equal(resumed, snapshot.LastActivityUtc);
            Assert.Equal(5000, snapshot.MaxSilenceMilliseconds);
            Assert.False(DocumentLifecycleInactivityPolicy.HasExpired(
                snapshot, resumed.AddSeconds(59), TimeSpan.FromSeconds(60)));
            Assert.True(DocumentLifecycleInactivityPolicy.HasExpired(
                snapshot, resumed.AddSeconds(60), TimeSpan.FromSeconds(60)));
        }
    }
}
