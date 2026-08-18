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
                InspectWorkerLiveness(jobDirectory, workers, windowMonitors);

                if (control.ForceCancel)
                {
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
            Dictionary<string, WorkerWindowMonitor> monitors)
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
                    if (!string.IsNullOrWhiteSpace(currentFile) && updated.HasValue &&
                        DateTime.UtcNow - updated.Value.ToUniversalTime() > TimeSpan.FromSeconds(60))
                    {
                        File.WriteAllText(Path.Combine(jobDirectory, "workers", pair.Key + ".watchdog"), "60-second sliding inactivity watchdog expired.");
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
                    var result = new FileJobItemResult
                    {
                        ItemId = item.ItemId,
                        Path = item.Path,
                        OutputPath = item.OutputPath,
                        State = "failed",
                        Error = workerError,
                        WorkerId = workerId,
                        WorkerPid = pid,
                        FinishedUtc = DateTime.UtcNow
                    };
                    FileJobManager.WriteJsonAtomic(Path.Combine(jobDirectory, "failed", item.ItemId + ".json"), result);
                    File.Delete(runningPath);
                }
                catch { }
            }
        }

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
