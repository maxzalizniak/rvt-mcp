using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Batch
{
    /// <summary>
    /// Minimal, UI-free host used only by Revit processes launched for an
    /// autonomous file job. It intentionally does not start discovery,
    /// transport, ribbon, toast, or history UI.
    /// </summary>
    public sealed class BatchWorkerHost
    {
        private static readonly object JsonWriteSync = new object();
        private readonly UIControlledApplication _controlled;
        private readonly CommandDispatcher _dispatcher;
        private readonly string _jobDirectory;
        private readonly string _workerId;
        private readonly FileJobDefinition _job;
        private bool _busy;
        private bool _exitPosted;
        private FileJobItemResult _currentResult;
        private PendingUiClose _pendingUiClose;
        private DateTime _lastProgressWriteUtc = DateTime.MinValue;

        public BatchWorkerHost(
            UIControlledApplication controlled,
            CommandDispatcher dispatcher,
            string jobDirectory,
            string workerId)
        {
            _controlled = controlled ?? throw new ArgumentNullException(nameof(controlled));
            _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
            _jobDirectory = jobDirectory ?? throw new ArgumentNullException(nameof(jobDirectory));
            _workerId = string.IsNullOrWhiteSpace(workerId) ? "worker" : workerId;
            _job = ReadJson<FileJobDefinition>(Path.Combine(_jobDirectory, "job.json"));
        }

        public void Start()
        {
            _controlled.Idling += OnIdling;
            _controlled.DialogBoxShowing += OnDialogBoxShowing;
            _controlled.ControlledApplication.ProgressChanged += OnProgressChanged;
            _controlled.ControlledApplication.FailuresProcessing += OnFailuresProcessing;
            _controlled.ControlledApplication.DocumentClosed += OnDocumentClosed;
            WriteWorkerState("ready", null);
        }

        public void Stop()
        {
            _controlled.Idling -= OnIdling;
            _controlled.DialogBoxShowing -= OnDialogBoxShowing;
            _controlled.ControlledApplication.ProgressChanged -= OnProgressChanged;
            _controlled.ControlledApplication.FailuresProcessing -= OnFailuresProcessing;
            _controlled.ControlledApplication.DocumentClosed -= OnDocumentClosed;
        }

        private void OnIdling(object sender, IdlingEventArgs args)
        {
            if (_busy || _exitPosted || _pendingUiClose != null)
                return;
            var application = sender as UIApplication;
            if (application == null)
                return;

            if (ShouldStop() || !TryClaimNext(out var item, out var runningPath))
            {
                PostExit(application);
                return;
            }

            _busy = true;
            try { ProcessItem(application, item, runningPath); }
            finally { _busy = false; }
        }

        private void ProcessItem(UIApplication application, FileJobItem item, string runningPath)
        {
            var started = DateTime.UtcNow;
            _currentResult = new FileJobItemResult
            {
                ItemId = item.ItemId,
                Path = item.Path,
                OutputPath = item.OutputPath,
                State = "running",
                WorkerId = _workerId,
                WorkerPid = Process.GetCurrentProcess().Id,
                StartedUtc = started
            };
            WriteWorkerState("opening", item.Path);
            Document document = null;
            FileStream targetLease = null;
            WorksharedCommitManifest commitManifest = null;
            var backupsBefore = FindNumberedBackups(item.Path);
            var useUi = false;
            var isWorkshared = false;

            try
            {
                BeginStage("validation");
                var basic = BasicFileInfo.Extract(item.Path);
                _currentResult.SourceVersion = basic.Format;
                isWorkshared = basic.IsWorkshared;
                if (isWorkshared && WorksharedCentralJobPolicy.ShouldReject(_job))
                {
                    PassStage("validation");
                    AddSkippedStage("tool resolution", "workshared model rejected by policy");
                    AddSkippedStage("compilation", "workshared model rejected by policy");
                    AddSkippedStage("I/O preflight", "workshared model rejected by policy");
                    AddSkippedStage("SaveAs canary", "workshared model rejected by policy");
                    Complete(item, runningPath, "skipped", "WORKSHARED_NOT_SUPPORTED", null);
                    return;
                }

                FileVersionDecision versionDecision;
                try { versionDecision = FileVersionPolicy.Decide(_job, basic.Format, isWorkshared); }
                catch (ArgumentException ex) { throw new BatchWorkerException("UNKNOWN_REVIT_VERSION", ex.Message); }
                _currentResult.UpgradeRequired = versionDecision.UpgradeRequired;
                _currentResult.VersionPolicy = versionDecision.EffectivePolicy;
                PassStage("validation");
                if (string.Equals(versionDecision.Action, "fail", StringComparison.OrdinalIgnoreCase))
                    throw new BatchWorkerException(
                        versionDecision.Reason,
                        "The source model is newer than the target Revit version.");
                if (string.Equals(versionDecision.Action, "skip", StringComparison.OrdinalIgnoreCase))
                {
                    Complete(item, runningPath, "skipped", versionDecision.Reason, null);
                    return;
                }

                BeginStage("tool resolution");
                var commands = _job.Steps.Select(step => ResolveCommand(step.Tool)).ToArray();
                var uiOnly = commands.Any(command =>
                    !(command is IRevitCommandCapabilities capabilities) ||
                    capabilities.DocumentMode == RevitCommandDocumentMode.ActiveUiDocument);
                if (string.Equals(_job.OpenMode, "background", StringComparison.OrdinalIgnoreCase) && uiOnly)
                    throw new BatchWorkerException("UI_DOCUMENT_REQUIRED", "At least one step requires an active UI document.");
                useUi = string.Equals(_job.OpenMode, "ui", StringComparison.OrdinalIgnoreCase) || uiOnly;
                PassStage("tool resolution");

                if (IsFullPreflight())
                {
                    BeginStage("compilation");
                    CompileDynamicSteps();
                    PassStage("compilation");
                }
                else
                    AddSkippedStage("compilation", "preflight_level=standard");

                if (IsFullPreflight() || isWorkshared)
                {
                    BeginStage("I/O preflight");
                    if (IsFullPreflight())
                        ValidateFileIo(item);
                    if (isWorkshared)
                        PrepareWorksharedItem(item, basic, out targetLease, out commitManifest);
                    PassStage("I/O preflight");
                }
                else
                    AddSkippedStage("I/O preflight", "preflight_level=standard");

                if (IsFullPreflight())
                {
                    BeginStage("SaveAs canary");
                    RunSaveAsCanary(application);
                    PassStage("SaveAs canary");
                }
                else
                    AddSkippedStage("SaveAs canary", "preflight_level=standard");

                BeginStage("open/upgrade");
                if (_job.AuditOnOpen || isWorkshared)
                {
                    var modelPath = ModelPathUtils.ConvertUserVisiblePathToModelPath(item.Path);
                    var openOptions = new OpenOptions { Audit = true };
                    openOptions.Audit = _job.AuditOnOpen;
                    if (isWorkshared)
                    {
                        openOptions.DetachFromCentralOption = DetachFromCentralOption.DetachAndPreserveWorksets;
                        openOptions.SetOpenWorksetsConfiguration(CreateWorksetConfiguration(_job.WorksetOpenMode));
                        UpdateManifest(commitManifest, "opening_detached");
                    }
                    document = useUi
                        ? application.OpenAndActivateDocument(modelPath, openOptions, false).Document
                        : application.Application.OpenDocumentFile(modelPath, openOptions);
                    if (isWorkshared)
                        UpdateManifest(commitManifest, "opened_detached");
                }
                else
                {
                    document = useUi
                        ? application.OpenAndActivateDocument(item.Path).Document
                        : application.Application.OpenDocumentFile(item.Path);
                }
                PassStage("open/upgrade");
                WriteWorkerState("executing", item.Path);
                BeginStage("steps");
                using (RevitCommandContext.UseDocument(document))
                {
                    for (var index = 0; index < _job.Steps.Count; index++)
                    {
                        var step = _job.Steps[index];
                        var command = commands[index];
                        var result = command.Execute(application, step.Params?.ToString(Formatting.None) ?? "{}");
                        if (result.IsDeferred)
                            throw new BatchWorkerException("DEFERRED_COMMAND_NOT_SUPPORTED", "Deferred commands cannot run in a background file worker.");
                        _currentResult.Steps.Add(JObject.FromObject(new
                        {
                            tool = step.Tool,
                            success = result.Success,
                            data = result.Data,
                            error = result.Error,
                            error_code = result.ErrorCode
                        }));
                        if (!result.Success)
                            throw new BatchWorkerException(result.ErrorCode ?? "STEP_FAILED", result.Error ?? "File job step failed.");
                    }
                }
                PassStage("steps");

                WriteWorkerState("saving", item.Path);
                BeginStage("save");
                if (isWorkshared)
                {
                    UpdateManifest(commitManifest, "steps_succeeded");
                    var saveOptions = new SaveAsOptions
                    {
                        OverwriteExistingFile = true,
                        Compact = true,
                        MaximumBackups = 1
                    };
                    var worksharingOptions = new WorksharingSaveAsOptions { SaveAsCentral = true };
                    saveOptions.SetWorksharingOptions(worksharingOptions);
                    EnsureSourceUnchanged(commitManifest);
                    UpdateManifest(commitManifest, "direct_save_started");
                    document.SaveAs(item.Path, saveOptions);
                    UpdateManifest(commitManifest, "saved_as_central");
                    WorksharingUtils.RelinquishOwnership(
                        document,
                        new RelinquishOptions(true),
                        new TransactWithCentralOptions());
                    UpdateManifest(commitManifest, "ownership_relinquished");
                }
                else if (string.Equals(_job.SaveMode, "in_place", StringComparison.OrdinalIgnoreCase))
                    document.Save();
                else if (string.Equals(_job.SaveMode, "copy", StringComparison.OrdinalIgnoreCase))
                    document.SaveAs(item.OutputPath, new SaveAsOptions { OverwriteExistingFile = true, Compact = true });
                PassStage("save");

                var resultPath = isWorkshared
                    ? item.Path
                    : string.Equals(_job.SaveMode, "copy", StringComparison.OrdinalIgnoreCase)
                    ? item.OutputPath
                    : item.Path;
                if (useUi)
                {
                    BeginStage("close");
                    QueueUiClose(application, item, runningPath, resultPath, backupsBefore,
                        "completed", null, null, isWorkshared, commitManifest, targetLease);
                    targetLease = null;
                    document = null;
                    return;
                }

                BeginStage("close");
                document.Close(false);
                document = null;
                PassStage("close");
                if (isWorkshared)
                    FinalizeWorksharedDirectSave(item, commitManifest);
                else
                    VerifySavedResultAndBackup(resultPath, backupsBefore);
                RunReopenVerification(application, resultPath, isWorkshared);
                Complete(item, runningPath, "completed", null, null);
            }
            catch (BatchWorkerException ex)
            {
                FailRunningStage(ex.Code, ex.Message);
                if (useUi && document != null)
                {
                    QueueUiClose(application, item, runningPath, null, backupsBefore,
                        FailureState(commitManifest), ex.Code, ex.Message, isWorkshared, commitManifest, targetLease);
                    targetLease = null;
                    document = null;
                }
                else
                    Complete(item, runningPath, FailureState(commitManifest), ex.Code, ex.Message);
            }
            catch (Exception ex)
            {
                FailRunningStage(ex.GetType().Name, ex.Message);
                if (useUi && document != null)
                {
                    QueueUiClose(application, item, runningPath, null, backupsBefore,
                        FailureState(commitManifest), ex.GetType().Name, ex.ToString(), isWorkshared, commitManifest, targetLease);
                    targetLease = null;
                    document = null;
                }
                else
                    Complete(item, runningPath, FailureState(commitManifest), ex.GetType().Name, ex.ToString());
            }
            finally
            {
                if (document != null)
                {
                    try { document.Close(false); }
                    catch { }
                }
                if (_pendingUiClose == null)
                {
                    targetLease?.Dispose();
                    _currentResult = null;
                }
            }
        }

        private void PrepareWorksharedItem(
            FileJobItem item,
            BasicFileInfo basic,
            out FileStream lease,
            out WorksharedCommitManifest manifest)
        {
            WorksharedCentralJobPolicy.EnsureSupportedLocalPath(item.Path);
            string sourceWorksharingKind;
            try { sourceWorksharingKind = WorksharedCentralJobPolicy.GetSourceWorksharingKind(basic.IsCentral, basic.IsLocal); }
            catch (InvalidOperationException ex) { throw new BatchWorkerException("WORKSHARED_LOCAL_OR_CENTRAL_REQUIRED", ex.Message); }
            if (basic.IsCentral && (string.IsNullOrWhiteSpace(basic.CentralPath) || !PathsEqual(basic.CentralPath, item.Path)))
                throw new BatchWorkerException("CENTRAL_PATH_MISMATCH", "BasicFileInfo central path does not match the input path.");

            if (_currentResult.UpgradeRequired && !_job.AllowVersionUpgrade)
                throw new BatchWorkerException("VERSION_UPGRADE_NOT_ALLOWED", "Set allow_version_upgrade=true to upgrade and replace this central model.");

            foreach (var artifact in new[] { item.BackupPath, item.ManifestPath })
                if (File.Exists(artifact))
                    throw new BatchWorkerException("ARTIFACT_COLLISION", "A workshared recovery artifact already exists: " + artifact);

            lease = null;
            manifest = null;
            FileStream acquiredLease;
            try { acquiredLease = WorksharedCentralJobPolicy.AcquireLease(item.Path); }
            catch (IOException ex) { throw new BatchWorkerException("TARGET_LEASE_UNAVAILABLE", ex.Message); }
            try
            {
                try { WorksharedCentralJobPolicy.ProbeExclusiveSourceAccess(item.Path); }
                catch (IOException ex) { throw new BatchWorkerException("SOURCE_IN_USE", ex.Message); }
                catch (UnauthorizedAccessException ex) { throw new BatchWorkerException("SOURCE_NOT_WRITABLE", ex.Message); }
                try { WorksharedCentralJobPolicy.EnsureCommitCapacity(item.Path); }
                catch (InvalidOperationException ex) { throw new BatchWorkerException("INSUFFICIENT_DISK_SPACE", ex.Message); }
                var sourceHash = WorksharedCentralJobPolicy.ComputeSha256(item.Path);
                manifest = new WorksharedCommitManifest
                {
                    JobId = _job.JobId,
                    ItemId = item.ItemId,
                    CommitId = item.CommitId,
                    SourcePath = item.Path,
                    SourceWorksharingKind = sourceWorksharingKind,
                    SourceCentralPath = basic.CentralPath,
                    BackupPath = item.BackupPath,
                    SourceHash = sourceHash
                };
                _currentResult.CommitId = item.CommitId;
                _currentResult.ManifestPath = item.ManifestPath;
                _currentResult.SourceHash = sourceHash;
                UpdateManifest(manifest, "prepared");

                File.Copy(item.Path, item.BackupPath, overwrite: false);
                using (var backup = new FileStream(item.BackupPath, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
                    backup.Flush(true);
                manifest.BackupHash = WorksharedCentralJobPolicy.ComputeSha256(item.BackupPath);
                if (!string.Equals(manifest.BackupHash, manifest.SourceHash, StringComparison.OrdinalIgnoreCase))
                    throw new BatchWorkerException("BACKUP_VERIFICATION_FAILED", "The verified backup does not match the original workshared model.");
                _currentResult.BackupCreated = item.BackupPath;
                UpdateManifest(manifest, "backup_verified");
                lease = acquiredLease;
                acquiredLease = null;
            }
            finally
            {
                acquiredLease?.Dispose();
            }
        }

        private bool IsFullPreflight() =>
            string.Equals(_job.PreflightLevel, "full", StringComparison.OrdinalIgnoreCase);

        private void CompileDynamicSteps()
        {
            foreach (var step in _job.Steps)
            {
                var name = (step.Tool ?? string.Empty).Trim();
                if (name.StartsWith("revit_", StringComparison.OrdinalIgnoreCase))
                    name = name.Substring("revit_".Length);
                if (!string.Equals(name, "send_code_to_revit", StringComparison.OrdinalIgnoreCase) &&
                    !string.Equals(name, "send_code", StringComparison.OrdinalIgnoreCase))
                    continue;
                var code = step.Params?.Value<string>("code");
                var compilation = DynamicScriptCompiler.Compile(code);
                if (!compilation.Success)
                    throw new BatchWorkerException("DYNAMIC_CODE_COMPILATION_FAILED", compilation.Error);
            }
        }

        private void ValidateFileIo(FileJobItem item)
        {
            if (!File.Exists(item.Path))
                throw new BatchWorkerException("INPUT_NOT_FOUND", "Input file does not exist.");
            try
            {
                using (var source = new FileStream(item.Path, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    if (source.Length <= 0)
                        throw new BatchWorkerException("INPUT_EMPTY", "Input file is empty.");
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new BatchWorkerException("INPUT_ACCESS_DENIED", ex.Message);
            }
            catch (IOException ex)
            {
                throw new BatchWorkerException("INPUT_UNREADABLE", ex.Message);
            }

            if (!string.Equals(_job.SaveMode, "copy", StringComparison.OrdinalIgnoreCase))
                return;
            if (PathsEqual(item.Path, item.OutputPath))
                throw new BatchWorkerException("OUTPUT_COLLIDES_WITH_INPUT", "Copy output path equals the input path.");
            var directory = Path.GetDirectoryName(item.OutputPath);
            if (string.IsNullOrWhiteSpace(directory))
                throw new BatchWorkerException("INVALID_OUTPUT_PATH", "Output directory is invalid.");
            Directory.CreateDirectory(directory);
            var probe = Path.Combine(directory, ".rvt-mcp-write-probe-" + Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(probe, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.WriteByte(0);
                    stream.Flush(true);
                }
            }
            catch (UnauthorizedAccessException ex)
            {
                throw new BatchWorkerException("OUTPUT_ACCESS_DENIED", ex.Message);
            }
            catch (IOException ex)
            {
                throw new BatchWorkerException("OUTPUT_UNWRITABLE", ex.Message);
            }
            finally
            {
                try { File.Delete(probe); } catch { }
            }

            var sourceSize = new FileInfo(item.Path).Length;
            var root = Path.GetPathRoot(Path.GetFullPath(directory));
            if (!string.IsNullOrWhiteSpace(root))
            {
                var available = new DriveInfo(root).AvailableFreeSpace;
                var required = Math.Max(sourceSize * 2, 100L * 1024 * 1024);
                if (available < required)
                    throw new BatchWorkerException("INSUFFICIENT_DISK_SPACE", "Output volume does not have enough free space for a safe copy.");
            }
        }

        private void RunSaveAsCanary(UIApplication application)
        {
            var directory = Path.Combine(_jobDirectory, "logs", "canary");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, _workerId + "-" + Guid.NewGuid().ToString("N") + ".rvt");
            Document canary = null;
            try
            {
                canary = application.Application.NewProjectDocument(UnitSystem.Metric);
                canary.SaveAs(path, new SaveAsOptions { OverwriteExistingFile = false, Compact = true });
                canary.Close(false);
                canary = null;
                var info = new FileInfo(path);
                if (!info.Exists || info.Length <= 0)
                    throw new BatchWorkerException("SAVEAS_CANARY_FAILED", "Canary SaveAs did not create a valid file.");
                BasicFileInfo.Extract(path);
            }
            catch (BatchWorkerException) { throw; }
            catch (Exception ex)
            {
                throw new BatchWorkerException("SAVEAS_CANARY_FAILED", ex.Message);
            }
            finally
            {
                if (canary != null)
                {
                    try { canary.Close(false); } catch { }
                }
                try { File.Delete(path); } catch { }
            }
        }

        private void RunReopenVerification(UIApplication application, string resultPath, bool isWorkshared)
        {
            if (!IsFullPreflight() || string.Equals(_job.SaveMode, "none", StringComparison.OrdinalIgnoreCase))
            {
                AddSkippedStage("reopen verification", IsFullPreflight() ? "save_mode=none" : "preflight_level=standard");
                return;
            }
            if (isWorkshared)
            {
                AddSkippedStage("reopen verification", "specialized central verification completed");
                return;
            }
            BeginStage("reopen verification");
            Document reopened = null;
            try
            {
                reopened = application.Application.OpenDocumentFile(resultPath);
                if (reopened == null)
                    throw new BatchWorkerException("REOPEN_VERIFICATION_FAILED", "Revit returned no document when reopening the saved result.");
                reopened.Close(false);
                reopened = null;
                PassStage("reopen verification");
            }
            catch (BatchWorkerException) { throw; }
            catch (Exception ex)
            {
                throw new BatchWorkerException("REOPEN_VERIFICATION_FAILED", ex.Message);
            }
            finally
            {
                if (reopened != null)
                {
                    try { reopened.Close(false); } catch { }
                }
            }
        }

        private void BeginStage(string name)
        {
            _currentResult.Stages.Add(new FileJobStageResult
            {
                Name = name,
                State = "running",
                StartedAt = DateTime.UtcNow
            });
        }

        private void PassStage(string name)
        {
            var stage = _currentResult?.Stages.LastOrDefault(value =>
                value.Name == name && value.State == "running");
            if (stage == null)
                return;
            stage.State = "passed";
            stage.FinishedAt = DateTime.UtcNow;
            stage.DurationMs = (long)(stage.FinishedAt.Value - stage.StartedAt.Value).TotalMilliseconds;
        }

        private void AddSkippedStage(string name, string reason)
        {
            var now = DateTime.UtcNow;
            _currentResult.Stages.Add(new FileJobStageResult
            {
                Name = name,
                State = "skipped",
                StartedAt = now,
                FinishedAt = now,
                Details = new JObject { ["reason"] = reason }
            });
        }

        private void FailRunningStage(string code, string message)
        {
            var stage = _currentResult?.Stages.LastOrDefault(value => value.State == "running");
            if (stage == null)
                return;
            stage.State = "failed";
            stage.ErrorCode = code;
            stage.Details = new JObject { ["message"] = message };
            stage.FinishedAt = DateTime.UtcNow;
            stage.DurationMs = (long)(stage.FinishedAt.Value - stage.StartedAt.Value).TotalMilliseconds;
        }

        private static WorksetConfiguration CreateWorksetConfiguration(string mode)
        {
            var option = string.Equals(mode, "close_all", StringComparison.OrdinalIgnoreCase)
                ? WorksetConfigurationOption.CloseAllWorksets
                : string.Equals(mode, "last_viewed", StringComparison.OrdinalIgnoreCase)
                    ? WorksetConfigurationOption.OpenLastViewed
                    : WorksetConfigurationOption.OpenAllWorksets;
            return new WorksetConfiguration(option);
        }

        private void FinalizeWorksharedDirectSave(FileJobItem item, WorksharedCommitManifest manifest)
        {
            VerifyWorksharedCentral(item.Path);
            VerifySavedResult(item.Path);
            manifest.ResultHash = WorksharedCentralJobPolicy.ComputeSha256(item.Path);
            _currentResult.ResultHash = manifest.ResultHash;
            UpdateManifest(manifest, "committed");
            UpdateManifest(manifest, "post_commit_verified");
        }

        private void VerifyWorksharedCentral(string path)
        {
            var basic = BasicFileInfo.Extract(path);
            if (!basic.IsWorkshared || !basic.IsCentral || string.IsNullOrWhiteSpace(basic.CentralPath) || !PathsEqual(basic.CentralPath, path))
                throw new BatchWorkerException("CENTRAL_VERIFICATION_FAILED", "Saved model is not a central model at the expected path.");
        }

        private static bool PathsEqual(string left, string right) =>
            string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);

        private static void EnsureSourceUnchanged(WorksharedCommitManifest manifest)
        {
            var current = WorksharedCentralJobPolicy.ComputeSha256(manifest.SourcePath);
            if (!string.Equals(current, manifest.SourceHash, StringComparison.OrdinalIgnoreCase))
                throw new BatchWorkerException("SOURCE_CHANGED_BEFORE_COMMIT", "The original workshared file changed during batch processing; replacement was cancelled.");
        }

        private void UpdateManifest(WorksharedCommitManifest manifest, string phase)
        {
            if (manifest == null)
                return;
            manifest.Phase = phase;
            manifest.UpdatedUtc = DateTime.UtcNow;
            _currentResult.LifecyclePhase = phase;
            WriteJsonAtomic(_currentResult.ManifestPath, manifest, durable: true);
            WriteJsonAtomic(Path.Combine(_jobDirectory, "manifests", manifest.ItemId + ".json"), manifest, durable: true);
        }

        private static string FailureState(WorksharedCommitManifest manifest) =>
            manifest != null && new[] { "direct_save_started", "saved_as_central", "ownership_relinquished", "committed", "post_commit_verified", "recovery_required" }
                .Contains(manifest.Phase, StringComparer.OrdinalIgnoreCase)
                ? "recovery_required"
                : "failed";

        private IRevitCommand ResolveCommand(string tool)
        {
            var name = (tool ?? string.Empty).Trim();
            if (name.StartsWith("revit_", StringComparison.OrdinalIgnoreCase))
                name = name.Substring("revit_".Length);
            var command = _dispatcher.GetCommand(name) ?? _dispatcher.GetBakedCommand(name);
            if (command == null)
                throw new BatchWorkerException("UNKNOWN_TOOL", "No existing Revit handler was found for tool '" + tool + "'.");
            return command;
        }

        private void VerifySavedResult(string path)
        {
            var info = new FileInfo(path);
            if (!info.Exists || info.Length <= 0)
                throw new BatchWorkerException("SAVE_VERIFICATION_FAILED", "Saved file does not exist or is empty.");
            var basic = BasicFileInfo.Extract(path);
            _currentResult.ResultVersion = basic.Format;
            _currentResult.ResultSize = info.Length;
            _currentResult.ResultWriteTimeUtc = info.LastWriteTimeUtc;
            int resultYear;
            int targetYear;
            try
            {
                resultYear = FileVersionPolicy.ParseYear(basic.Format);
                targetYear = FileVersionPolicy.ParseYear(_job.TargetVersion);
            }
            catch (ArgumentException ex)
            {
                throw new BatchWorkerException("UNKNOWN_REVIT_VERSION", ex.Message);
            }
            if (resultYear != targetYear)
                throw new BatchWorkerException("SAVE_VERSION_MISMATCH", "Saved file is not in target Revit version " + _job.TargetVersion + ".");
        }

        private void VerifySavedResultAndBackup(string resultPath, string[] backupsBefore)
        {
            if (string.Equals(_job.SaveMode, "none", StringComparison.OrdinalIgnoreCase))
                return;
            VerifySavedResult(resultPath);
            _currentResult.BackupCreated = FindNumberedBackups(resultPath)
                .Except(backupsBefore, StringComparer.OrdinalIgnoreCase)
                .OrderByDescending(path => File.GetLastWriteTimeUtc(path))
                .FirstOrDefault();
        }

        private void QueueUiClose(
            UIApplication application,
            FileJobItem item,
            string runningPath,
            string resultPath,
            string[] backupsBefore,
            string state,
            string reason,
            string error,
            bool isWorkshared,
            WorksharedCommitManifest commitManifest,
            FileStream targetLease)
        {
            _pendingUiClose = new PendingUiClose
            {
                Application = application,
                Item = item,
                RunningPath = runningPath,
                ResultPath = resultPath,
                BackupsBefore = backupsBefore,
                State = state,
                Reason = reason,
                Error = error,
                IsWorkshared = isWorkshared,
                CommitManifest = commitManifest,
                TargetLease = targetLease
            };
            WriteWorkerState("closing", item.Path);
            application.PostCommand(RevitCommandId.LookupPostableCommandId(PostableCommand.Close));
        }

        private void OnDocumentClosed(object sender, DocumentClosedEventArgs args)
        {
            var pending = _pendingUiClose;
            if (pending == null)
                return;
            try
            {
                if (pending.State == "completed")
                {
                    PassStage("close");
                    if (pending.IsWorkshared)
                        FinalizeWorksharedDirectSave(pending.Item, pending.CommitManifest);
                    else
                        VerifySavedResultAndBackup(pending.ResultPath, pending.BackupsBefore);
                    RunReopenVerification(pending.Application, pending.ResultPath, pending.IsWorkshared);
                }
                Complete(pending.Item, pending.RunningPath, pending.State, pending.Reason, pending.Error);
            }
            catch (Exception ex)
            {
                FailRunningStage(ex.GetType().Name, ex.Message);
                Complete(pending.Item, pending.RunningPath, FailureState(pending.CommitManifest), ex.GetType().Name, ex.ToString());
            }
            finally
            {
                pending.TargetLease?.Dispose();
                _pendingUiClose = null;
                _currentResult = null;
            }
        }

        private static string[] FindNumberedBackups(string sourcePath)
        {
            try
            {
                var directory = Path.GetDirectoryName(sourcePath);
                var stem = Path.GetFileNameWithoutExtension(sourcePath);
                return Directory.GetFiles(directory, stem + ".*.rvt")
                    .Where(path => System.Text.RegularExpressions.Regex.IsMatch(
                        Path.GetFileNameWithoutExtension(path), @"\.\d{4}$"))
                    .ToArray();
            }
            catch { return Array.Empty<string>(); }
        }

        private void Complete(FileJobItem item, string runningPath, string state, string reason, string error)
        {
            _currentResult.State = state;
            _currentResult.Reason = reason;
            _currentResult.Error = error;
            _currentResult.FinishedUtc = DateTime.UtcNow;
            var destinationState = state == "completed" ? "completed"
                : state == "skipped" ? "skipped"
                : state == "recovery_required" ? "recovery"
                : "failed";
            WriteJsonAtomic(Path.Combine(_jobDirectory, destinationState, item.ItemId + ".json"), _currentResult);
            try { File.Delete(runningPath); } catch { }
            WriteWorkerState("ready", null);
        }

        private bool TryClaimNext(out FileJobItem item, out string runningPath)
        {
            item = null;
            runningPath = null;
            foreach (var pendingPath in Directory.GetFiles(Path.Combine(_jobDirectory, "pending"), "*.json").OrderBy(path => path))
            {
                try
                {
                    var candidate = ReadJson<FileJobItem>(pendingPath);
                    runningPath = Path.Combine(_jobDirectory, "running", candidate.ItemId + "." + _workerId + ".json");
                    File.Move(pendingPath, runningPath);
                    item = candidate;
                    return true;
                }
                catch (IOException) { }
            }
            return false;
        }

        private bool ShouldStop()
        {
            if (File.Exists(Path.Combine(_jobDirectory, "workers", _workerId + ".stop")))
                return true;
            try { return ReadJson<FileJobControl>(Path.Combine(_jobDirectory, "control.json")).CancelRequested; }
            catch { return false; }
        }

        private void PostExit(UIApplication application)
        {
            _exitPosted = true;
            WriteWorkerState("stopping", null);
            application.PostCommand(RevitCommandId.LookupPostableCommandId(PostableCommand.ExitRevit));
        }

        private void OnDialogBoxShowing(object sender, DialogBoxShowingEventArgs args)
        {
            var result = 1;
            if (_pendingUiClose != null &&
                string.Equals(_job.SaveMode, "none", StringComparison.OrdinalIgnoreCase))
                result = 7;
            if (args is TaskDialogShowingEventArgs task)
            {
                if (task.DialogId == "TaskDialog_Missing_Third_Party_Updater")
                    result = 1001;
                else if (task.DialogId == "TaskDialog_Location_Position_Changed")
                    result = 1002;
            }
            var dismissed = args.OverrideResult(result);
            _currentResult?.Dialogs.Add(JObject.FromObject(new
            {
                utc = DateTime.UtcNow,
                dialog_id = args.DialogId,
                dialog_type = args.GetType().Name,
                result,
                dismissed,
                message = (args as TaskDialogShowingEventArgs)?.Message ??
                          (args as MessageBoxShowingEventArgs)?.Message
            }));
            WriteWorkerState(dismissed ? "dialog-dismissed" : "dialog-blocked", _currentResult?.Path);
        }

        private void OnProgressChanged(object sender, ProgressChangedEventArgs args)
        {
            var now = DateTime.UtcNow;
            if (now - _lastProgressWriteUtc < TimeSpan.FromSeconds(1))
                return;
            _lastProgressWriteUtc = now;
            WriteWorkerState("progress", _currentResult?.Path, new
            {
                caption = args.Caption,
                lower = args.LowerRange,
                upper = args.UpperRange,
                position = args.Position,
                stage = args.Stage.ToString()
            });
        }

        private void OnFailuresProcessing(object sender, FailuresProcessingEventArgs args)
        {
            try
            {
                var accessor = args.GetFailuresAccessor();
                var handlingOptions = accessor.GetFailureHandlingOptions();
                handlingOptions.SetForcedModalHandling(true);
                handlingOptions.SetClearAfterRollback(true);
                accessor.SetFailureHandlingOptions(handlingOptions);

                var processingResult = FailureProcessingResult.Continue;
                foreach (var message in accessor.GetFailureMessages())
                {
                    if (message.GetSeverity() == FailureSeverity.Warning)
                    {
                        accessor.DeleteWarning(message);
                        AppendFailureLog(message, "delete-warning", null);
                        continue;
                    }

                    if (message.GetSeverity() != FailureSeverity.Error || !message.HasResolutions())
                    {
                        AppendFailureLog(message, "rollback", null);
                        processingResult = FailureProcessingResult.ProceedWithRollBack;
                        continue;
                    }

                    foreach (var resolution in new[]
                    {
                        FailureResolutionType.UnlockConstraints,
                        FailureResolutionType.DetachElements,
                        FailureResolutionType.SkipElements
                    })
                    {
                        if (!message.HasResolutionOfType(resolution))
                            continue;
                        message.SetCurrentResolutionType(resolution);
                        break;
                    }

                    // Match RevitBatchProcessor: if none of the preferred resolution
                    // types applies, keep Revit's current/default resolution (often
                    // DeleteElements or DeleteType) and resolve with that.
                    var selectedResolution = message.GetCurrentResolutionType();
                    accessor.ResolveFailure(message);
                    AppendFailureLog(message, "resolve", selectedResolution.ToString());
                    processingResult = FailureProcessingResult.ProceedWithCommit;
                }
                args.SetProcessingResult(processingResult);
            }
            catch { }
        }

        private void AppendFailureLog(FailureMessageAccessor message, string action, string resolution)
        {
            try
            {
                var path = Path.Combine(_jobDirectory, "logs", _workerId + "-failures.jsonl");
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.AppendAllText(path, JsonConvert.SerializeObject(new
                {
                    utc = DateTime.UtcNow,
                    action,
                    resolution,
                    severity = message.GetSeverity().ToString(),
                    description = message.GetDescriptionText(),
                    failing_element_ids = message.GetFailingElementIds().Select(id => id.ToString()).ToArray()
                }) + Environment.NewLine);
            }
            catch { }
        }

        private void WriteWorkerState(string state, string path, object progress = null)
        {
            WriteJsonAtomic(Path.Combine(_jobDirectory, "workers", _workerId + ".json"), new
            {
                worker_id = _workerId,
                pid = Process.GetCurrentProcess().Id,
                state,
                item_id = _currentResult?.ItemId,
                current_file = path,
                updated_utc = DateTime.UtcNow,
                progress
            });
        }

        private static T ReadJson<T>(string path) =>
            JsonConvert.DeserializeObject<T>(File.ReadAllText(path));

        private static void WriteJsonAtomic(string path, object value, bool durable = false)
        {
            lock (JsonWriteSync)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                var bytes = Encoding.UTF8.GetBytes(JsonConvert.SerializeObject(value, Formatting.Indented));
                using (var stream = new FileStream(
                    temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                    4096, durable ? FileOptions.WriteThrough : FileOptions.None))
                {
                    stream.Write(bytes, 0, bytes.Length);
                    if (durable)
                        stream.Flush(true);
                }
                if (File.Exists(path))
                    File.Replace(temporary, path, null);
                else
                    File.Move(temporary, path);
            }
        }

        private sealed class BatchWorkerException : Exception
        {
            public string Code { get; }
            public BatchWorkerException(string code, string message) : base(message) { Code = code; }
        }

        private sealed class PendingUiClose
        {
            public UIApplication Application { get; set; }
            public FileJobItem Item { get; set; }
            public string RunningPath { get; set; }
            public string ResultPath { get; set; }
            public string[] BackupsBefore { get; set; }
            public string State { get; set; }
            public string Reason { get; set; }
            public string Error { get; set; }
            public bool IsWorkshared { get; set; }
            public WorksharedCommitManifest CommitManifest { get; set; }
            public FileStream TargetLease { get; set; }
        }
    }
}
