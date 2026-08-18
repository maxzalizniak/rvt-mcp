using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin.Batch;

namespace RvtMcp.Server
{
    internal static class BatchSupervisor
    {
        internal static async Task<int> RunAsync(string jobDirectory, CancellationToken cancellationToken)
        {
            if (!Directory.Exists(jobDirectory))
                return 2;

            var definition = FileJobManager.ReadJson<FileJobDefinition>(Path.Combine(jobDirectory, "job.json"));
            var workers = new Dictionary<string, Process>(StringComparer.OrdinalIgnoreCase);
            var stopping = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var productiveWorkers = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var windowMonitors = new Dictionary<string, WorkerWindowMonitor>(StringComparer.OrdinalIgnoreCase);
            var supervisorStatePath = Path.Combine(jobDirectory, "supervisor.json");
            var launchState = File.Exists(supervisorStatePath)
                ? FileJobManager.ReadJson<BatchWorkerLaunchState>(supervisorStatePath)
                : new BatchWorkerLaunchState();

            while (!cancellationToken.IsCancellationRequested)
            {
                var control = FileJobManager.ReadJson<FileJobControl>(Path.Combine(jobDirectory, "control.json"));
                if (ObserveProductiveWorkers(jobDirectory, workers.Keys, productiveWorkers, launchState))
                    FileJobManager.WriteJsonAtomic(supervisorStatePath, launchState);
                if (ReapExitedWorkers(jobDirectory, workers, stopping, productiveWorkers, windowMonitors, launchState))
                    FileJobManager.WriteJsonAtomic(supervisorStatePath, launchState);
                ProcessWatchdogRequests(jobDirectory, control, DateTime.UtcNow);
                InspectWorkerLiveness(jobDirectory, workers, windowMonitors, definition);

                if (control.ForceCancel)
                {
                    ResolveAllActiveWatchdogs(jobDirectory, "force_cancelled", DateTime.UtcNow);
                    foreach (var process in workers.Values)
                        TryKill(process);
                    MovePendingToSkipped(jobDirectory, "FORCE_CANCELLED");
                    return 0;
                }

                var activeWorkers = workers.Where(pair => !pair.Value.HasExited).ToList();
                if (control.CancelRequested)
                {
                    MovePendingToSkipped(jobDirectory, "CANCELLED");
                    foreach (var worker in activeWorkers)
                        RequestStop(jobDirectory, worker.Key, stopping);
                }
                else
                {
                    var excess = activeWorkers.Count - control.DesiredWorkers;
                    foreach (var worker in activeWorkers.OrderByDescending(pair => pair.Key).Take(Math.Max(0, excess)))
                        RequestStop(jobDirectory, worker.Key, stopping);

                    var pendingCount = Directory.GetFiles(Path.Combine(jobDirectory, "pending"), "*.json").Length;
                    var needed = Math.Min(Math.Max(0, control.DesiredWorkers - activeWorkers.Count), pendingCount);
                    for (var index = 0; index < needed; index++)
                    {
                        var now = DateTime.UtcNow;
                        if (!BatchWorkerLaunchPolicy.CanStart(launchState, now))
                            break;

                        var workerId = "w-" + Guid.NewGuid().ToString("N").Substring(0, 8);
                        BatchWorkerLaunchPolicy.RecordStart(launchState, now, definition.WorkerStartDelayMs);
                        FileJobManager.WriteJsonAtomic(supervisorStatePath, launchState);
                        try
                        {
                            workers[workerId] = StartRevitWorker(definition.TargetVersion, jobDirectory, workerId);
                            windowMonitors[workerId] = new WorkerWindowMonitor();
                        }
                        catch (Exception ex)
                        {
                            var failure = ex.GetType().Name + ": " + ex.Message;
                            FileJobManager.WriteJsonAtomic(Path.Combine(jobDirectory, "workers", workerId + ".json"), new
                            {
                                worker_id = workerId,
                                state = "launch_failed",
                                error = failure,
                                finished_utc = DateTime.UtcNow
                            });
                            BatchWorkerLaunchPolicy.RecordStartupFailure(launchState, failure, DateTime.UtcNow);
                            FileJobManager.WriteJsonAtomic(supervisorStatePath, launchState);
                        }
                    }

                    if (launchState.StartFailureLimitReached &&
                        workers.Values.All(process => process.HasExited))
                    {
                        FailPendingItems(
                            jobDirectory,
                            "WORKER_START_FAILURE_LIMIT",
                            $"No batch worker claimed a file after {launchState.ConsecutiveStartupFailures} consecutive startup failures. Last failure: {launchState.LastStartupFailure}");
                        return 0;
                    }
                }

                var pending = Directory.GetFiles(Path.Combine(jobDirectory, "pending"), "*.json").Length;
                var running = Directory.GetFiles(Path.Combine(jobDirectory, "running"), "*.json").Length;
                if (pending == 0 && running == 0)
                {
                    foreach (var worker in workers.Where(pair => !pair.Value.HasExited))
                        RequestStop(jobDirectory, worker.Key, stopping);
                    if (workers.Values.All(process => process.HasExited))
                        return 0;
                }

                await Task.Delay(1000, cancellationToken).ConfigureAwait(false);
            }
            return 0;
        }

        private static Process StartRevitWorker(string year, string jobDirectory, string workerId)
        {
            var executable = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                "Autodesk",
                "Revit " + year,
                "Revit.exe");
            if (!File.Exists(executable))
                throw new FileNotFoundException("Revit executable was not found for batch worker.", executable);

            var info = new ProcessStartInfo(executable)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(executable)
            };
            WindowsUserEnvironment.ApplyTo(info);
            info.Environment["RVT_MCP_BATCH_JOB_DIR"] = jobDirectory;
            info.Environment["RVT_MCP_BATCH_WORKER_ID"] = workerId;
            info.Environment["RVT_MCP_SESSION_ROLE"] = "batch";
            var process = Process.Start(info) ?? throw new InvalidOperationException("Could not start Revit batch worker.");
            FileJobManager.WriteJsonAtomic(Path.Combine(jobDirectory, "workers", workerId + ".json"), new
            {
                worker_id = workerId,
                pid = process.Id,
                state = "starting",
                started_utc = DateTime.UtcNow
            });
            return process;
        }

        private static bool ReapExitedWorkers(
            string jobDirectory,
            Dictionary<string, Process> workers,
            HashSet<string> stopping,
            HashSet<string> productiveWorkers,
            Dictionary<string, WorkerWindowMonitor> windowMonitors,
            BatchWorkerLaunchState launchState)
        {
            var stateChanged = false;
            foreach (var pair in workers.Where(pair => pair.Value.HasExited).ToList())
            {
                var stoppedBySupervisor = stopping.Contains(pair.Key);
                var claimedWork = productiveWorkers.Contains(pair.Key);
                var exitCode = pair.Value.ExitCode;
                ResolveActiveWatchdogsForWorker(jobDirectory, pair.Key, "worker_exited", DateTime.UtcNow);
                MarkStrandedItemsFailed(jobDirectory, pair.Key, pair.Value.Id, exitCode);
                FileJobManager.WriteJsonAtomic(Path.Combine(jobDirectory, "workers", pair.Key + ".json"), new
                {
                    worker_id = pair.Key,
                    pid = pair.Value.Id,
                    state = "exited",
                    exit_code = exitCode,
                    finished_utc = DateTime.UtcNow
                });
                pair.Value.Dispose();
                workers.Remove(pair.Key);
                stopping.Remove(pair.Key);
                productiveWorkers.Remove(pair.Key);
                windowMonitors.Remove(pair.Key);
                var pendingWorkRemains = Directory.GetFiles(
                    Path.Combine(jobDirectory, "pending"), "*.json").Length > 0;
                if (!stoppedBySupervisor && !claimedWork && pendingWorkRemains)
                {
                    BatchWorkerLaunchPolicy.RecordStartupFailure(
                        launchState,
                        "Worker " + pair.Key + " exited before claiming a file with code " + exitCode + ".",
                        DateTime.UtcNow);
                    stateChanged = true;
                }
            }
            return stateChanged;
        }

        private static bool ObserveProductiveWorkers(
            string jobDirectory,
            IEnumerable<string> workerIds,
            HashSet<string> productiveWorkers,
            BatchWorkerLaunchState launchState)
        {
            var stateChanged = false;
            foreach (var workerId in workerIds)
            {
                if (productiveWorkers.Contains(workerId))
                    continue;
                try
                {
                    var status = JObject.Parse(File.ReadAllText(
                        Path.Combine(jobDirectory, "workers", workerId + ".json")));
                    if (string.IsNullOrWhiteSpace(status.Value<string>("current_file")))
                        continue;
                    productiveWorkers.Add(workerId);
                    BatchWorkerLaunchPolicy.RecordProductiveStart(launchState, DateTime.UtcNow);
                    stateChanged = true;
                }
                catch { }
            }
            return stateChanged;
        }

        private static void InspectWorkerLiveness(
            string jobDirectory,
            Dictionary<string, Process> workers,
            Dictionary<string, WorkerWindowMonitor> monitors,
            FileJobDefinition definition)
        {
            foreach (var pair in workers.Where(pair => !pair.Value.HasExited).ToList())
            {
                if (!monitors.TryGetValue(pair.Key, out var monitor))
                    monitors[pair.Key] = monitor = new WorkerWindowMonitor();
                if (!monitor.Inspect(pair.Value.Id, Path.Combine(jobDirectory, "logs", pair.Key + "-dialogs.jsonl"), out var stuckDialog))
                {
                    File.WriteAllText(Path.Combine(jobDirectory, "workers", pair.Key + ".modal-stuck"), stuckDialog ?? "Unknown modal window");
                    TryKill(pair.Value);
                    continue;
                }

                var statusPath = Path.Combine(jobDirectory, "workers", pair.Key + ".json");
                try
                {
                    var status = JObject.Parse(File.ReadAllText(statusPath));
                    var currentFile = status.Value<string>("current_file");
                    var updated = status.Value<DateTime?>("updated_utc");
                    var itemId = status.Value<string>("item_id") ?? FindRunningItemId(jobDirectory, pair.Key);
                    var phase = status.Value<string>("state");
                    var now = DateTime.UtcNow;
                    var warning = FindActiveWatchdog(jobDirectory, pair.Key);

                    if (warning != null &&
                        (string.IsNullOrWhiteSpace(currentFile) || !updated.HasValue ||
                         FileJobWatchdogPolicy.HasActivityResumed(
                             warning, pair.Key, itemId, updated.Value.ToUniversalTime())))
                    {
                        ResolveWarning(jobDirectory, warning, "activity_resumed", now);
                        warning = null;
                    }

                    if (string.IsNullOrWhiteSpace(currentFile) || !updated.HasValue || string.IsNullOrWhiteSpace(itemId))
                        continue;

                    if (warning == null && FileJobWatchdogPolicy.ShouldWarn(
                        now,
                        updated.Value.ToUniversalTime(),
                        definition.InactivityTimeoutSeconds))
                    {
                        warning = CreateWarning(
                            jobDirectory,
                            pair.Key,
                            pair.Value.Id,
                            itemId,
                            currentFile,
                            phase,
                            updated.Value.ToUniversalTime(),
                            now,
                            definition.InactivityTimeoutSeconds);
                    }

                    if (warning != null && FileJobWatchdogPolicy.HasExpired(now, warning.HardDeadlineUtc))
                    {
                        warning.State = "expired";
                        warning.Resolution = "hard_deadline_expired";
                        warning.ResolvedUtc = now;
                        WriteWarning(jobDirectory, warning);
                        File.WriteAllText(
                            Path.Combine(jobDirectory, "workers", pair.Key + ".watchdog"),
                            $"Inactivity watchdog hard deadline expired for warning {warning.WarningId} at {warning.HardDeadlineUtc:O}.");
                        TryKill(pair.Value);
                    }
                }
                catch { }
            }
        }

        private static void MarkStrandedItemsFailed(string jobDirectory, string workerId, int pid, int exitCode)
        {
            foreach (var runningPath in Directory.GetFiles(Path.Combine(jobDirectory, "running"), "*." + workerId + ".json"))
            {
                try
                {
                    var item = JsonConvert.DeserializeObject<FileJobItem>(File.ReadAllText(runningPath));
                    var modalMarker = Path.Combine(jobDirectory, "workers", workerId + ".modal-stuck");
                    var watchdogMarker = Path.Combine(jobDirectory, "workers", workerId + ".watchdog");
                    var workerError = File.Exists(modalMarker)
                        ? "A modal window could not be dismissed: " + File.ReadAllText(modalMarker)
                        : File.Exists(watchdogMarker)
                            ? File.ReadAllText(watchdogMarker)
                            : "Worker process exited unexpectedly with code " + exitCode + ".";
                    WorksharedCommitManifest manifest = null;
                    try
                    {
                        var manifestPath = !string.IsNullOrWhiteSpace(item.ManifestPath) && File.Exists(item.ManifestPath)
                            ? item.ManifestPath
                            : Path.Combine(jobDirectory, "manifests", item.ItemId + ".json");
                        if (File.Exists(manifestPath))
                            manifest = JsonConvert.DeserializeObject<WorksharedCommitManifest>(File.ReadAllText(manifestPath));
                    }
                    catch { }
                    var postCommit = manifest != null && new[] { "direct_save_started", "saved_as_central", "ownership_relinquished", "committed", "post_commit_verified", "recovery_required" }
                        .Contains(manifest.Phase, StringComparer.OrdinalIgnoreCase);
                    var classification = postCommit ? WorksharedCentralJobPolicy.Classify(manifest) : null;
                    var recoveredCommit = string.Equals(classification, "committed", StringComparison.OrdinalIgnoreCase);
                    var resultState = recoveredCommit ? "completed" : postCommit ? "recovery_required" : "failed";
                    var result = new FileJobItemResult
                    {
                        ItemId = item.ItemId,
                        Path = item.Path,
                        OutputPath = item.OutputPath,
                        State = resultState,
                        Reason = recoveredCommit ? "RECOVERED_POST_COMMIT_CRASH"
                            : postCommit ? "COMMIT_RECOVERY_REQUIRED"
                            : File.Exists(watchdogMarker) ? "INACTIVITY_WATCHDOG_EXPIRED"
                            : null,
                        Error = workerError,
                        WorkerId = workerId,
                        WorkerPid = pid,
                        FinishedUtc = DateTime.UtcNow,
                        CommitId = item.CommitId,
                        ManifestPath = item.ManifestPath,
                        SourceHash = manifest?.SourceHash,
                        ResultHash = manifest?.ResultHash,
                        BackupCreated = item.BackupPath,
                        LifecyclePhase = recoveredCommit ? "committed_recovered" : manifest?.Phase
                    };
                    var destination = recoveredCommit ? "completed" : postCommit ? "recovery" : "failed";
                    Directory.CreateDirectory(Path.Combine(jobDirectory, destination));
                    FileJobManager.WriteJsonAtomic(Path.Combine(jobDirectory, destination, item.ItemId + ".json"), result);
                    File.Delete(runningPath);
                }
                catch { }
            }
        }

        internal static void ProcessWatchdogRequests(
            string jobDirectory,
            FileJobControl control,
            DateTime nowUtc)
        {
            var requestDirectory = Path.Combine(jobDirectory, "watchdog-requests");
            if (!Directory.Exists(requestDirectory))
                return;

            foreach (var requestPath in Directory.GetFiles(requestDirectory, "*.json"))
            {
                try
                {
                    var request = FileJobManager.ReadJson<FileJobWatchdogExtensionRequest>(requestPath);
                    var warningPath = Path.Combine(jobDirectory, "watchdogs", request.WarningId + ".json");
                    if (!File.Exists(warningPath))
                        continue;
                    var warning = FileJobManager.ReadJson<FileJobWatchdogWarning>(warningPath);
                    if (control.CancelRequested &&
                        string.Equals(warning.ExtensionStatus, "accepted", StringComparison.OrdinalIgnoreCase) &&
                        !warning.ResolvedUtc.HasValue)
                    {
                        warning.State = "warning";
                        warning.HardDeadlineUtc = warning.DefaultHardDeadlineUtc;
                        warning.ExtensionStatus = "invalidated";
                        warning.ExtensionError = "job_cancelling";
                        WriteWarning(jobDirectory, warning);
                        continue;
                    }
                    if (!string.IsNullOrWhiteSpace(warning.ExtensionStatus))
                        continue;

                    warning.ExtensionRequestedUtc = request.RequestedUtc;
                    warning.ExtensionSeconds = request.ExtensionSeconds;
                    warning.ExtensionReason = request.Reason;
                    var requestedDeadline = FileJobWatchdogPolicy.ExtendedHardDeadline(
                        warning.WarningUtc, request.ExtensionSeconds);
                    var rejection = FileJobWatchdogPolicy.ExtensionRejection(
                        warning, request, control.CancelRequested, nowUtc, requestedDeadline);

                    if (rejection == null)
                    {
                        warning.State = "extended";
                        warning.HardDeadlineUtc = requestedDeadline;
                        warning.ExtensionStatus = "accepted";
                    }
                    else
                    {
                        warning.ExtensionStatus = "rejected";
                        warning.ExtensionError = rejection;
                    }
                    WriteWarning(jobDirectory, warning);
                }
                catch { }
            }
        }

        private static FileJobWatchdogWarning CreateWarning(
            string jobDirectory,
            string workerId,
            int workerPid,
            string itemId,
            string path,
            string phase,
            DateTime lastActivityUtc,
            DateTime warningUtc,
            int inactivityTimeoutSeconds)
        {
            var warning = new FileJobWatchdogWarning
            {
                WarningId = Guid.NewGuid().ToString("N"),
                WorkerId = workerId,
                WorkerPid = workerPid,
                ItemId = itemId,
                Path = path,
                Phase = phase,
                LastActivityUtc = lastActivityUtc,
                WarningUtc = warningUtc,
                InactivityTimeoutSeconds = inactivityTimeoutSeconds,
                DefaultHardDeadlineUtc = FileJobWatchdogPolicy.DefaultHardDeadline(warningUtc),
                MaxHardDeadlineUtc = FileJobWatchdogPolicy.MaxHardDeadline(warningUtc),
                HardDeadlineUtc = FileJobWatchdogPolicy.DefaultHardDeadline(warningUtc)
            };
            WriteWarning(jobDirectory, warning);
            return warning;
        }

        private static FileJobWatchdogWarning FindActiveWatchdog(string jobDirectory, string workerId)
        {
            var directory = Path.Combine(jobDirectory, "watchdogs");
            if (!Directory.Exists(directory))
                return null;
            return Directory.GetFiles(directory, "*.json")
                .Select(path =>
                {
                    try { return FileJobManager.ReadJson<FileJobWatchdogWarning>(path); }
                    catch { return null; }
                })
                .Where(warning => warning != null &&
                                  !warning.ResolvedUtc.HasValue &&
                                  !string.Equals(warning.State, "expired", StringComparison.OrdinalIgnoreCase) &&
                                  string.Equals(warning.WorkerId, workerId, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(warning => warning.WarningUtc)
                .FirstOrDefault();
        }

        private static string FindRunningItemId(string jobDirectory, string workerId)
        {
            var path = Directory.GetFiles(Path.Combine(jobDirectory, "running"), "*." + workerId + ".json")
                .FirstOrDefault();
            if (path == null)
                return null;
            try { return FileJobManager.ReadJson<FileJobItem>(path).ItemId; }
            catch { return null; }
        }

        private static void ResolveActiveWatchdogsForWorker(
            string jobDirectory,
            string workerId,
            string resolution,
            DateTime nowUtc)
        {
            var warning = FindActiveWatchdog(jobDirectory, workerId);
            if (warning != null)
                ResolveWarning(jobDirectory, warning, resolution, nowUtc);
        }

        private static void ResolveAllActiveWatchdogs(string jobDirectory, string resolution, DateTime nowUtc)
        {
            var directory = Path.Combine(jobDirectory, "watchdogs");
            if (!Directory.Exists(directory))
                return;
            foreach (var path in Directory.GetFiles(directory, "*.json"))
            {
                try
                {
                    var warning = FileJobManager.ReadJson<FileJobWatchdogWarning>(path);
                    if (!warning.ResolvedUtc.HasValue &&
                        !string.Equals(warning.State, "expired", StringComparison.OrdinalIgnoreCase))
                        ResolveWarning(jobDirectory, warning, resolution, nowUtc);
                }
                catch { }
            }
        }

        private static void ResolveWarning(
            string jobDirectory,
            FileJobWatchdogWarning warning,
            string resolution,
            DateTime nowUtc)
        {
            warning.State = "resolved";
            warning.Resolution = resolution;
            warning.ResolvedUtc = nowUtc;
            WriteWarning(jobDirectory, warning);
        }

        private static void WriteWarning(string jobDirectory, FileJobWatchdogWarning warning) =>
            FileJobManager.WriteJsonAtomic(
                Path.Combine(jobDirectory, "watchdogs", warning.WarningId + ".json"), warning);

        private static void RequestStop(string jobDirectory, string workerId, HashSet<string> stopping)
        {
            if (!stopping.Add(workerId))
                return;
            File.WriteAllText(Path.Combine(jobDirectory, "workers", workerId + ".stop"), DateTime.UtcNow.ToString("O"));
        }

        private static void MovePendingToSkipped(string jobDirectory, string reason)
        {
            foreach (var pendingPath in Directory.GetFiles(Path.Combine(jobDirectory, "pending"), "*.json"))
            {
                try
                {
                    var item = JsonConvert.DeserializeObject<FileJobItem>(File.ReadAllText(pendingPath));
                    var claimed = Path.Combine(jobDirectory, "running", item.ItemId + ".cancel.json");
                    File.Move(pendingPath, claimed);
                    FileJobManager.WriteJsonAtomic(Path.Combine(jobDirectory, "skipped", item.ItemId + ".json"), new FileJobItemResult
                    {
                        ItemId = item.ItemId,
                        Path = item.Path,
                        OutputPath = item.OutputPath,
                        State = "skipped",
                        Reason = reason,
                        FinishedUtc = DateTime.UtcNow
                    });
                    File.Delete(claimed);
                }
                catch (IOException) { }
            }
        }

        private static void FailPendingItems(string jobDirectory, string reason, string error)
        {
            foreach (var pendingPath in Directory.GetFiles(Path.Combine(jobDirectory, "pending"), "*.json"))
            {
                try
                {
                    var item = JsonConvert.DeserializeObject<FileJobItem>(File.ReadAllText(pendingPath));
                    var claimed = Path.Combine(jobDirectory, "running", item.ItemId + ".startup-failed.json");
                    File.Move(pendingPath, claimed);
                    FileJobManager.WriteJsonAtomic(Path.Combine(jobDirectory, "failed", item.ItemId + ".json"), new FileJobItemResult
                    {
                        ItemId = item.ItemId,
                        Path = item.Path,
                        OutputPath = item.OutputPath,
                        State = "failed",
                        Reason = reason,
                        Error = error,
                        FinishedUtc = DateTime.UtcNow
                    });
                    File.Delete(claimed);
                }
                catch (IOException) { }
            }
        }

        private static void TryKill(Process process)
        {
            try
            {
                if (!process.HasExited)
                    process.Kill(entireProcessTree: true);
            }
            catch { }
        }
    }
}
