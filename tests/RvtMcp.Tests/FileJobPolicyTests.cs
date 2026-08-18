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

        [Theory]
        [InlineData(@"C:\Models\Central.rvt-mcp-stage.0123456789abcdef0123456789abcdef.rvt")]
        [InlineData(@"C:\Models\Central.rvt-mcp-backup.0123456789abcdef0123456789abcdef.rvt")]
        [InlineData(@"C:\Models\Central.rvt-mcp-rollback.0123456789abcdef0123456789abcdef.rvt")]
        public void Workshared_recovery_artifacts_are_never_requeued(string path)
        {
            Assert.True(FileJobManager.IsBackupPath(path));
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

        [Fact]
        public void Legacy_jobs_keep_rejecting_workshared_files()
        {
            Assert.True(WorksharedCentralJobPolicy.ShouldReject(new FileJobDefinition()));
        }

        [Fact]
        public void New_jobs_default_to_detach_and_same_path_replacement()
        {
            var job = new FileJobDefinition
            {
                SchemaVersion = WorksharedCentralJobPolicy.CurrentSchemaVersion,
                WorksharedMode = WorksharedCentralJobPolicy.DefaultMode,
                WorksharedSaveMode = WorksharedCentralJobPolicy.DefaultSaveMode
            };

            Assert.False(WorksharedCentralJobPolicy.ShouldReject(job));
            Assert.Equal("detach_preserve_worksets", job.WorksharedMode);
            Assert.Equal("replace_original_central", job.WorksharedSaveMode);
        }

        [Theory]
        [InlineData("StartFileJob")]
        [InlineData("StartFileBatch")]
        public void Public_file_job_tools_default_to_same_path_central_processing(string methodName)
        {
            var parameters = typeof(DocumentWriteTools).GetMethod(methodName).GetParameters();

            Assert.Equal("detach_preserve_worksets", parameters.Single(p => p.Name == "workshared_mode").DefaultValue);
            Assert.Equal("replace_original_central", parameters.Single(p => p.Name == "workshared_save_mode").DefaultValue);
            Assert.Equal("open_all", parameters.Single(p => p.Name == "workset_open_mode").DefaultValue);
            Assert.Equal(false, parameters.Single(p => p.Name == "allow_version_upgrade").DefaultValue);
            Assert.Equal("same_or_older", parameters.Single(p => p.Name == "version_policy").DefaultValue);
        }

        [Theory]
        [InlineData("same_or_older")]
        [InlineData("upgrade_only")]
        [InlineData("same_version_only")]
        public void Version_policy_accepts_the_supported_values(string policy)
        {
            FileVersionPolicy.Validate(policy);
        }

        [Fact]
        public void Same_or_older_processes_a_target_version_file_without_upgrade()
        {
            var decision = FileVersionPolicy.Decide(NewVersionJob("same_or_older"), "Revit 2025", false);

            Assert.Equal("process", decision.Action);
            Assert.False(decision.UpgradeRequired);
            Assert.Equal("same_or_older", decision.EffectivePolicy);
        }

        [Fact]
        public void Same_or_older_processes_an_older_file_and_marks_upgrade_required()
        {
            var decision = FileVersionPolicy.Decide(NewVersionJob("same_or_older"), "Autodesk Revit 2024", false);

            Assert.Equal("process", decision.Action);
            Assert.True(decision.UpgradeRequired);
        }

        [Theory]
        [InlineData("upgrade_only", "Revit 2025")]
        [InlineData("same_version_only", "Revit 2024")]
        public void Explicit_version_filters_report_a_controlled_skip(string policy, string sourceFormat)
        {
            var decision = FileVersionPolicy.Decide(NewVersionJob(policy), sourceFormat, false);

            Assert.Equal("skip", decision.Action);
            Assert.Equal("VERSION_POLICY_EXCLUDED", decision.Reason);
        }

        [Fact]
        public void A_newer_source_fails_before_open_for_every_policy()
        {
            var decision = FileVersionPolicy.Decide(NewVersionJob("same_or_older"), "Revit 2026", false);

            Assert.Equal("fail", decision.Action);
            Assert.Equal("SOURCE_VERSION_NEWER_THAN_TARGET", decision.Reason);
        }

        [Fact]
        public void Legacy_non_workshared_jobs_keep_the_target_version_skip()
        {
            var legacy = new FileJobDefinition { SchemaVersion = 2, TargetVersion = "2025" };
            var decision = FileVersionPolicy.Decide(legacy, "Revit 2025", false);

            Assert.Equal("skip", decision.Action);
            Assert.Equal("TARGET_VERSION", decision.Reason);
            Assert.Equal("upgrade_only", decision.EffectivePolicy);
        }

        [Fact]
        public void Schema_two_workshared_jobs_keep_processing_target_version_files()
        {
            var legacy = new FileJobDefinition { SchemaVersion = 2, TargetVersion = "2025" };
            var decision = FileVersionPolicy.Decide(legacy, "Revit 2025", true);

            Assert.Equal("process", decision.Action);
            Assert.Equal("same_or_older", decision.EffectivePolicy);
        }

        [Fact]
        public void Explicit_reject_remains_available_for_new_jobs()
        {
            var job = new FileJobDefinition
            {
                SchemaVersion = WorksharedCentralJobPolicy.CurrentSchemaVersion,
                WorksharedMode = "reject"
            };

            Assert.True(WorksharedCentralJobPolicy.ShouldReject(job));
        }

        [Theory]
        [InlineData(true, false, "central")]
        [InlineData(false, true, "local")]
        [InlineData(true, true, "central")]
        public void Workshared_central_and_local_inputs_are_supported(
            bool isCentral,
            bool isLocal,
            string expectedKind)
        {
            Assert.Equal(expectedKind,
                WorksharedCentralJobPolicy.GetSourceWorksharingKind(isCentral, isLocal));
        }

        [Fact]
        public void Detached_or_unknown_workshared_input_is_rejected()
        {
            var error = Assert.Throws<InvalidOperationException>(() =>
                WorksharedCentralJobPolicy.GetSourceWorksharingKind(false, false));

            Assert.Contains("WORKSHARED_LOCAL_OR_CENTRAL_REQUIRED", error.Message);
        }

        [Theory]
        [InlineData("detach_preserve_worksets", "replace_original_central", "open_all")]
        [InlineData("reject", "replace_original_central", "close_all")]
        [InlineData("detach_preserve_worksets", "replace_original_central", "last_viewed")]
        public void Workshared_modes_accept_the_supported_matrix(string mode, string saveMode, string worksetMode)
        {
            WorksharedCentralJobPolicy.ValidateModes(mode, saveMode, worksetMode);
        }

        [Fact]
        public void Workshared_mode_rejects_direct_or_legacy_save_modes()
        {
            Assert.Throws<ArgumentException>(() =>
                WorksharedCentralJobPolicy.ValidateModes("detach_preserve_worksets", "in_place", "open_all"));
        }

        [Fact]
        public void Artifact_paths_are_stable_and_sibling_to_the_source()
        {
            var item = new FileJobItem
            {
                Path = Path.Combine(Path.GetTempPath(), "Central.rvt"),
                CommitId = "commit123"
            };

            WorksharedCentralJobPolicy.PopulateArtifactPaths(item);

            Assert.EndsWith("Central.rvt-mcp-backup.commit123.rvt", item.BackupPath);
            Assert.EndsWith(".Central.rvt-mcp-manifest.commit123.json", item.ManifestPath);
        }

        [Fact]
        public void Recovery_classifier_recognizes_a_committed_direct_save_after_worker_crash()
        {
            WithRecoveryFiles((directory, source, backup) =>
            {
                File.WriteAllText(source, "result");
                File.WriteAllText(backup, "original");
                var manifest = new WorksharedCommitManifest
                {
                    SourcePath = source,
                    BackupPath = backup,
                    SourceHash = HashText(directory, "original"),
                    ResultHash = HashText(directory, "result")
                };

                Assert.Equal("committed", WorksharedCentralJobPolicy.Classify(manifest));
            });
        }

        [Fact]
        public void Recovery_classifier_recognizes_a_not_committed_direct_save()
        {
            WithRecoveryFiles((directory, source, backup) =>
            {
                File.WriteAllText(source, "original");
                File.WriteAllText(backup, "original");
                var manifest = new WorksharedCommitManifest
                {
                    SourcePath = source,
                    BackupPath = backup,
                    SourceHash = HashText(directory, "original")
                };

                Assert.Equal("not_committed", WorksharedCentralJobPolicy.Classify(manifest));
            });
        }

        [Fact]
        public void Unc_storage_is_rejected_before_revit_opens()
        {
            Assert.Throws<InvalidOperationException>(() =>
                WorksharedCentralJobPolicy.EnsureSupportedLocalPath(@"\\server\models\Central.rvt"));
        }

        [Fact]
        public void Exclusive_source_probe_rejects_a_locked_target()
        {
            var path = Path.Combine(Path.GetTempPath(), "rvt-mcp-lock-" + Guid.NewGuid().ToString("N") + ".rvt");
            File.WriteAllText(path, "central");
            try
            {
                using var locked = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None);
                Assert.Throws<IOException>(() => WorksharedCentralJobPolicy.ProbeExclusiveSourceAccess(path));
            }
            finally
            {
                File.Delete(path);
            }
        }

        private static void WithRecoveryFiles(Action<string, string, string> test)
        {
            var directory = Path.Combine(Path.GetTempPath(), "rvt-mcp-recovery-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(directory);
            try
            {
                test(
                    directory,
                    Path.Combine(directory, "source.rvt"),
                    Path.Combine(directory, "backup.rvt"));
            }
            finally
            {
                Directory.Delete(directory, recursive: true);
            }
        }

        private static FileJobDefinition NewVersionJob(string versionPolicy) => new FileJobDefinition
        {
            SchemaVersion = FileVersionPolicy.CurrentSchemaVersion,
            TargetVersion = "2025",
            VersionPolicy = versionPolicy
        };

        private static string HashText(string directory, string text)
        {
            var path = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".txt");
            File.WriteAllText(path, text);
            try { return WorksharedCentralJobPolicy.ComputeSha256(path); }
            finally { File.Delete(path); }
        }
    }
}
