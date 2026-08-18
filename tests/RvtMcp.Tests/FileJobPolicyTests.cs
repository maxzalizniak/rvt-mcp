using System;
using System.IO;
using System.Linq;
using RvtMcp.Plugin;
using RvtMcp.Plugin.Batch;
using RvtMcp.Server;
using Xunit;

namespace RvtMcp.Tests
{
    public class FileJobPolicyTests
    {
        [Theory]
        [InlineData(@"C:\Models\Project.0001.rvt", true)]
        [InlineData(@"C:\Models\Project.0100.rvt", true)]
        [InlineData(@"C:\Models\Project.rvt", false)]
        [InlineData(@"C:\Models\Project.01.rvt", false)]
        public void Numbered_revit_backups_are_detected(string path, bool expected)
        {
            Assert.Equal(expected, FileJobManager.IsBackupPath(path));
        }

        [Fact]
        public void Folder_inputs_expand_only_rvt_files()
        {
            var directory = Path.Combine(Path.GetTempPath(), "rvt-mcp-file-job-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                File.WriteAllText(Path.Combine(directory, "A.rvt"), "test");
                File.WriteAllText(Path.Combine(directory, "B.txt"), "test");
                var paths = FileJobManager.ExpandInputs(new[] { directory }).ToArray();
                Assert.Single(paths);
                Assert.EndsWith("A.rvt", paths[0], StringComparison.OrdinalIgnoreCase);
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        [Fact]
        public void Batch_worker_limit_defaults_to_four_and_is_clamped()
        {
            Assert.Equal(4, new RvtMcpConfig().BatchMaxWorkersOrDefault);
            Assert.Equal(1, new RvtMcpConfig { BatchMaxWorkers = 0 }.BatchMaxWorkersOrDefault);
            Assert.Equal(16, new RvtMcpConfig { BatchMaxWorkers = 100 }.BatchMaxWorkersOrDefault);
        }

        [Fact]
        public void Worker_start_delay_defaults_to_ten_seconds()
        {
            Assert.Equal(10000, FileJobManager.DefaultWorkerStartDelayMs);
            Assert.Equal(10000, new FileJobDefinition().WorkerStartDelayMs);
            Assert.Equal(60, new FileJobDefinition().InactivityTimeoutSeconds);
        }

        [Theory]
        [InlineData(0)]
        [InlineData(60000)]
        [InlineData(600000)]
        public void Worker_start_delay_accepts_supported_bounds(int delayMs)
        {
            FileJobManager.ValidateWorkerStartDelay(delayMs);
        }

        [Theory]
        [InlineData(-1)]
        [InlineData(600001)]
        public void Worker_start_delay_rejects_values_outside_supported_bounds(int delayMs)
        {
            Assert.Throws<ArgumentOutOfRangeException>(() =>
                FileJobManager.ValidateWorkerStartDelay(delayMs));
        }

        [Fact]
        public void Win32_modal_button_policy_prefers_always_load_to_unknown_buttons()
        {
            Assert.True(WorkerWindowMonitor.ButtonPriority("Always Load") <
                        WorkerWindowMonitor.ButtonPriority("Custom Action"));
        }

        [Fact]
        public void Non_actionable_revit_windows_are_not_dialog_candidates()
        {
            Assert.False(WorkerWindowMonitor.IsDialogCandidate(
                "SECSplashWnd", hasOwner: true, enabledButtonCount: 1));
            Assert.False(WorkerWindowMonitor.IsDialogCandidate(
                "#32770", hasOwner: false, enabledButtonCount: 0));
            Assert.True(WorkerWindowMonitor.IsDialogCandidate(
                "#32770", hasOwner: false, enabledButtonCount: 1));
        }

        [Fact]
        public void Model_upgrade_cancel_button_is_treated_as_progress_not_a_modal_decision()
        {
            Assert.True(WorkerWindowMonitor.IsProgressWindow(
                "Model Upgrade", new[] { "Cancel Upgrade" }));
            Assert.False(WorkerWindowMonitor.IsProgressWindow(
                "Structural Analytical Model Upgrade", new[] { "Close" }));
        }

        [Fact]
        public void Typed_mcp_step_json_round_trips_tool_and_params()
        {
            using var document = System.Text.Json.JsonDocument.Parse(
                @"[{""tool"":""revit_analyze_model_statistics"",""params"":{""maxElements"":100000}}]");
            var elements = document.RootElement.EnumerateArray().ToArray();
            var json = System.Text.Json.JsonSerializer.Serialize(elements);
            var step = Assert.Single(FileJobManager.ParseSteps(json));
            Assert.Equal("revit_analyze_model_statistics", step.Tool);
            Assert.Equal(100000, step.Params.Value<int>("maxElements"));
        }

        [Fact]
        public void Batch_step_requires_a_non_empty_tool_name()
        {
            var error = Assert.Throws<ArgumentException>(() =>
                FileJobManager.ParseSteps(@"[{""name"":""revit_analyze_model_statistics"",""arguments"":{}}]"));

            Assert.Equal("steps[0].tool must be a non-empty string.", error.Message);
        }

        [Fact]
        public void Batch_step_rejects_non_object_params()
        {
            var error = Assert.Throws<ArgumentException>(() =>
                FileJobManager.ParseSteps(@"[{""tool"":""revit_analyze_model_statistics"",""params"":[]}]"));

            Assert.Equal("steps[0].params must be an object when provided.", error.Message);
        }

        [Fact]
        public void Batch_step_allows_omitted_params_as_an_empty_object()
        {
            var step = Assert.Single(FileJobManager.ParseSteps(
                @"[{""tool"":""revit_analyze_model_statistics""}]"));

            Assert.Empty(step.Params);
        }
    }
}
