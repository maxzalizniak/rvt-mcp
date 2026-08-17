using System;
using System.IO;
using RvtMcp.Plugin;
using Xunit;

namespace RvtMcp.Tests
{
    public class DocumentLifecyclePolicyTests
    {
        private static DocumentPathValidationResult Validate(
            string path, bool mustExist = false, DriveType driveType = DriveType.Fixed, bool exists = true) =>
            DocumentLifecyclePathPolicy.Validate(path, ".rvt", mustExist, _ => driveType, _ => exists);

        [Fact]
        public void Canonical_absolute_fixed_drive_path_is_accepted()
        {
            var result = Validate(@"C:\Models\Project.rvt");
            Assert.True(result.IsValid);
            Assert.Equal(@"C:\Models\Project.rvt", result.FullPath);
        }

        [Theory]
        [InlineData(@"\\server\share\Project.rvt", "NETWORK_PATH_NOT_SUPPORTED")]
        [InlineData("//server/share/Project.rvt", "NETWORK_PATH_NOT_SUPPORTED")]
        [InlineData(@"C:\Models\..\Project.rvt", "PATH_TRAVERSAL_NOT_SUPPORTED")]
        [InlineData(@"%TEMP%\Project.rvt", "ENVIRONMENT_PATH_NOT_SUPPORTED")]
        [InlineData(@"$env:TEMP\Project.rvt", "ENVIRONMENT_PATH_NOT_SUPPORTED")]
        [InlineData(@"C:\Models\Project.rfa", "INVALID_FILE_EXTENSION")]
        [InlineData(" C:\\Models\\Project.rvt", "PATH_NOT_CANONICAL")]
        public void Unsafe_or_wrong_kind_paths_are_rejected(string path, string errorCode)
        {
            var result = Validate(path);
            Assert.False(result.IsValid);
            Assert.Equal(errorCode, result.ErrorCode);
        }

        [Fact]
        public void Mapped_network_drive_is_accepted()
        {
            var result = Validate(@"Z:\Models\Project.rvt", driveType: DriveType.Network);
            Assert.True(result.IsValid);
            Assert.Equal(@"Z:\Models\Project.rvt", result.FullPath);
        }

        [Fact]
        public void Missing_input_file_is_rejected()
        {
            var result = Validate(@"C:\Models\Missing.rvt", mustExist: true, exists: false);
            Assert.False(result.IsValid);
            Assert.Equal("FILE_NOT_FOUND", result.ErrorCode);
        }

        [Fact]
        public void Workshared_file_policy_is_rejected()
        {
            Assert.Equal("Workshared documents are not supported in v1.",
                DocumentWorksharingPolicy.GetRejection(true));
            Assert.Null(DocumentWorksharingPolicy.GetRejection(false));
        }

        [Theory]
        [InlineData(null, null, 0)]
        [InlineData(@"C:\Models\A.rvt", null, 0)]
        [InlineData(@"C:\Models\A.rvt", @"c:\models\A.rvt", 0)]
        [InlineData(@"C:\Models\A.rvt", @"C:\Models\B.rvt", 1)]
        public void Save_policy_selects_in_place_or_save_as(string currentPath, string outputPath, int expected)
        {
            Assert.Equal((DocumentSaveMode)expected, DocumentSavePolicy.Resolve(currentPath, outputPath));
        }

        [Fact]
        public void State_machine_accepts_open_success_path()
        {
            var state = new DocumentLifecycleStateMachine();
            Assert.True(state.TryTransition(DocumentLifecycleState.BridgePosted));
            Assert.True(state.TryTransition(DocumentLifecycleState.BridgeStarted));
            Assert.True(state.TryTransition(DocumentLifecycleState.Completed));
            Assert.Equal(DocumentLifecycleState.Completed, state.State);
        }

        [Fact]
        public void State_machine_accepts_close_event_path()
        {
            var state = new DocumentLifecycleStateMachine();
            Assert.True(state.TryTransition(DocumentLifecycleState.BridgePosted));
            Assert.True(state.TryTransition(DocumentLifecycleState.BridgeStarted));
            Assert.True(state.TryTransition(DocumentLifecycleState.AwaitingRevitEvent));
            Assert.True(state.TryTransition(DocumentLifecycleState.Completed));
        }

        [Fact]
        public void State_machine_rejects_late_completion_after_outcome_unknown()
        {
            var state = new DocumentLifecycleStateMachine();
            state.TryTransition(DocumentLifecycleState.BridgePosted);
            Assert.True(state.TryTransition(DocumentLifecycleState.OutcomeUnknown));
            Assert.False(state.TryTransition(DocumentLifecycleState.Completed));
        }

        [Fact]
        public void State_machine_rejects_out_of_order_transition()
        {
            var state = new DocumentLifecycleStateMachine();
            Assert.False(state.TryTransition(DocumentLifecycleState.Completed));
            Assert.Equal(DocumentLifecycleState.Queued, state.State);
        }

        [Fact]
        public void Close_events_are_correlated_by_document_id()
        {
            var correlation = new DocumentCloseEventCorrelation();
            Assert.True(correlation.TryBegin(42));
            Assert.False(correlation.MatchesClosed(41));
            Assert.True(correlation.MatchesClosed(42));
            Assert.False(correlation.TryBegin(99));
        }

        [Fact]
        public void Known_analytical_upgrade_notice_is_dismissed_only_during_open()
        {
            var dialogId = DocumentLifecycleDialogPolicy.AnalyticalViewsUpgradeDialogId;

            Assert.True(DocumentLifecycleDialogPolicy.ShouldDismiss("open", dialogId));
            Assert.False(DocumentLifecycleDialogPolicy.ShouldDismiss("save", dialogId));
            Assert.False(DocumentLifecycleDialogPolicy.ShouldDismiss("open", "TaskDialog_Save_File"));
            Assert.False(DocumentLifecycleDialogPolicy.ShouldDismiss("open", null));
        }

        [Fact]
        public void Document_warnings_dialog_uses_ok_only_during_open()
        {
            Assert.True(DocumentLifecycleDialogPolicy.TryGetOverrideResult(
                "open", DocumentLifecycleDialogPolicy.DocumentWarningsDialogId, 8, out var result));
            Assert.Equal(DocumentLifecycleDialogPolicy.WindowsOkResult, result);
            Assert.False(DocumentLifecycleDialogPolicy.TryGetOverrideResult(
                "save", DocumentLifecycleDialogPolicy.DocumentWarningsDialogId, 8, out _));
        }

        [Fact]
        public void Analytical_notice_preserves_task_dialog_close_result()
        {
            Assert.True(DocumentLifecycleDialogPolicy.TryGetOverrideResult(
                "open", DocumentLifecycleDialogPolicy.AnalyticalViewsUpgradeDialogId, 42, out var result));
            Assert.Equal(42, result);
        }
    }
}
