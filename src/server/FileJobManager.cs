using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin;
using RvtMcp.Plugin.Batch;

namespace RvtMcp.Server
{
    internal static class FileJobManager
    {
        internal const int DefaultWorkerStartDelayMs = 10000;
        internal const int MaxWorkerStartDelayMs = 600000;

        internal static string JobsRoot =>
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "RvtMcp", "jobs");

        internal static object Start(
            IEnumerable<string> inputs,
            string targetVersion,
            string versionPolicy,
            string stepsJson,
            int workerCount,
            string openMode,
            string saveMode,
            bool auditOnOpen,
            string outputDirectory,
            int workerStartDelayMs,
            int inactivityTimeoutSeconds,
            int maxWorkers,
            string worksharedMode,
            string worksharedSaveMode,
            string worksetOpenMode,
            bool allowVersionUpgrade,
            string preflightLevel)
        {
            ValidateModes(targetVersion, versionPolicy, openMode, saveMode, worksharedMode, worksharedSaveMode, worksetOpenMode);
            ValidatePreflightLevel(preflightLevel);
            if (workerCount < 1 || workerCount > maxWorkers)
                throw new ArgumentOutOfRangeException(nameof(workerCount), $"worker_count must be between 1 and {maxWorkers}.");
            ValidateWorkerStartDelay(workerStartDelayMs);
            FileJobWatchdogPolicy.ValidateInactivityTimeout(inactivityTimeoutSeconds);
            var steps = ParseSteps(stepsJson);

            var paths = ExpandInputs(inputs).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            if (paths.Count == 0)
                throw new InvalidOperationException("No eligible .rvt files were found.");

            var jobId = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N").Substring(0, 8);
            var jobDirectory = GetJobDirectory(jobId);
            foreach (var name in new[]
            {
                "pending", "running", "completed", "failed", "skipped", "workers", "logs",
                "watchdogs", "watchdog-requests", "recovery", "manifests"
            })
                Directory.CreateDirectory(Path.Combine(jobDirectory, name));

            var definition = new FileJobDefinition
            {
                SchemaVersion = FileVersionPolicy.CurrentSchemaVersion,
                JobId = jobId,
                TargetVersion = targetVersion,
                VersionPolicy = versionPolicy,
                OpenMode = openMode,
                SaveMode = saveMode,
                AuditOnOpen = auditOnOpen,
                PreflightLevel = string.IsNullOrWhiteSpace(preflightLevel) ? "standard" : preflightLevel.ToLowerInvariant(),
                OutputDirectory = string.IsNullOrWhiteSpace(outputDirectory) ? null : Path.GetFullPath(outputDirectory),
                CreatedUtc = DateTime.UtcNow,
                InitialWorkerCount = workerCount,
                WorkerStartDelayMs = workerStartDelayMs,
                InactivityTimeoutSeconds = inactivityTimeoutSeconds,
                WorksharedMode = worksharedMode,
                WorksharedSaveMode = worksharedSaveMode,
                WorksetOpenMode = worksetOpenMode,
                AllowVersionUpgrade = allowVersionUpgrade,
                Steps = steps
            };
            WriteJsonAtomic(Path.Combine(jobDirectory, "job.json"), definition);
            WriteJsonAtomic(Path.Combine(jobDirectory, "control.json"), new FileJobControl
            {
                DesiredWorkers = workerCount,
                UpdatedUtc = DateTime.UtcNow
            });

            var skipped = 0;
            var queued = 0;
            foreach (var path in paths)
            {
                var itemId = queued.ToString("D6") + "-" + Guid.NewGuid().ToString("N").Substring(0, 6);
                var item = new FileJobItem
                {
                    ItemId = itemId,
                    Path = path,
                    OutputPath = ResolveOutputPath(path, definition),
                    QueuedUtc = DateTime.UtcNow
                };
                WorksharedCentralJobPolicy.PopulateArtifactPaths(item);

                if (IsBackupPath(path))
                {
                    skipped++;
                    WriteJsonAtomic(Path.Combine(jobDirectory, "skipped", itemId + ".json"), new FileJobItemResult
                    {
                        ItemId = itemId,
                        Path = path,
                        State = "skipped",
                        Reason = "BACKUP_FILE",
                        FinishedUtc = DateTime.UtcNow
                    });
                    continue;
                }

                WriteJsonAtomic(Path.Combine(jobDirectory, "pending", itemId + ".json"), item);
                queued++;
            }

            if (queued == 0)
                return new { job_id = jobId, state = "completed", queued, skipped, job_directory = jobDirectory };

            var supervisor = StartSupervisor(jobDirectory);
            File.WriteAllText(Path.Combine(jobDirectory, "supervisor.pid"), supervisor.Id.ToString());
            return new
            {
                job_id = jobId,
                state = "queued",
                queued,
                skipped,
                worker_count = workerCount,
                worker_start_delay_ms = workerStartDelayMs,
                inactivity_timeout_seconds = inactivityTimeoutSeconds,
                supervisor_pid = supervisor.Id,
                job_directory = jobDirectory
            };
        }

        internal static object Get(string jobId)
        {
            var directory = RequireJobDirectory(jobId);
            return GetFromDirectory(jobId, directory);
        }

        internal static object GetFromDirectory(string jobId, string directory)
        {
            var definition = ReadJson<FileJobDefinition>(Path.Combine(directory, "job.json"));
            var control = ReadJson<FileJobControl>(Path.Combine(directory, "control.json"));
            var workers = GetJsonFilePaths(Path.Combine(directory, "workers"))
                .Select(path => TryReadJObject(path)).Where(value => value != null).ToArray();
            var supervisor = TryReadJObject(Path.Combine(directory, "supervisor.json"));
            var watchdogs = ReadJsonObjects(Path.Combine(directory, "watchdogs"))
                .OrderBy(value => value.Value<DateTime?>("resolved_utc").HasValue ? 1 : 0)
                .ThenByDescending(value => value.Value<DateTime?>("warning_utc") ?? DateTime.MinValue)
                .ToArray();
            var counts = new Dictionary<string, int>();
            foreach (var state in new[] { "pending", "running", "completed", "failed", "skipped", "recovery" })
                counts[state] = GetJsonFilePaths(Path.Combine(directory, state)).Length;
            var total = counts.Values.Sum();
            var finished = counts["completed"] + counts["failed"] + counts["skipped"] + counts["recovery"];
            var stateName = control.CancelRequested && counts["running"] == 0 ? "cancelled"
                : counts["recovery"] > 0 && counts["pending"] == 0 && counts["running"] == 0 ? "attention_required"
                : finished == total && counts["pending"] == 0 && counts["running"] == 0 ? "completed"
                : counts["running"] > 0 ? "running" : "queued";
            var results = new[] { "completed", "failed", "skipped", "recovery" }
                .SelectMany(state => GetJsonFilePaths(Path.Combine(directory, state)))
                .OrderBy(path => path)
                .Select(TryReadJObject).Where(value => value != null).ToArray();
            return new
            {
                job_id = definition.JobId,
                state = stateName,
                target_version = definition.TargetVersion,
                version_policy = definition.VersionPolicy ?? "legacy",
                desired_workers = control.DesiredWorkers,
                worker_start_delay_ms = definition.WorkerStartDelayMs,
                inactivity_timeout_seconds = definition.InactivityTimeoutSeconds,
                watchdog_policy = new
                {
                    inactivity_timeout_seconds = definition.InactivityTimeoutSeconds,
                    decision_grace_seconds = FileJobWatchdogPolicy.DecisionGraceSeconds,
                    max_extension_seconds = FileJobWatchdogPolicy.MaxExtensionSeconds
                },
                watchdog_warnings = watchdogs,
                workshared_mode = definition.WorksharedMode,
                workshared_save_mode = definition.WorksharedSaveMode,
                cancel_requested = control.CancelRequested,
                counts,
                progress_percent = total == 0 ? 100 : (int)Math.Round(finished * 100d / total),
                workers,
                supervisor,
                results,
                job_directory = directory
            };
        }

        internal static object SetWorkers(string jobId, int workerCount, int maxWorkers)
        {
            if (workerCount < 1 || workerCount > maxWorkers)
                throw new ArgumentOutOfRangeException(nameof(workerCount), $"worker_count must be between 1 and {maxWorkers}.");
            var directory = RequireJobDirectory(jobId);
            var controlPath = Path.Combine(directory, "control.json");
            var control = ReadJson<FileJobControl>(controlPath);
            if (control.CancelRequested)
                throw new InvalidOperationException("The job is already cancelling.");
            control.DesiredWorkers = workerCount;
            control.UpdatedUtc = DateTime.UtcNow;
            WriteJsonAtomic(controlPath, control);
            return new { job_id = jobId, desired_workers = workerCount };
        }

        internal static object Cancel(string jobId, bool force)
        {
            var directory = RequireJobDirectory(jobId);
            var controlPath = Path.Combine(directory, "control.json");
            var control = ReadJson<FileJobControl>(controlPath);
            control.CancelRequested = true;
            control.ForceCancel = force;
            control.UpdatedUtc = DateTime.UtcNow;
            WriteJsonAtomic(controlPath, control);
            return new { job_id = jobId, cancel_requested = true, force };
        }

        internal static object ExtendWatchdog(
            string jobId,
            string warningId,
            int extensionSeconds,
            string reason)
        {
            var directory = RequireJobDirectory(jobId);
            return ExtendWatchdogInDirectory(
                directory, jobId, warningId, extensionSeconds, reason, DateTime.UtcNow);
        }

        internal static object ExtendWatchdogInDirectory(
            string directory,
            string jobId,
            string warningId,
            int extensionSeconds,
            string reason,
            DateTime requestedUtc)
        {
            var control = ReadJson<FileJobControl>(Path.Combine(directory, "control.json"));
            if (control.CancelRequested)
                throw new InvalidOperationException("The job is already cancelling.");
            if (!Directory.Exists(Path.Combine(directory, "running")) ||
                Directory.GetFiles(Path.Combine(directory, "running"), "*.json").Length == 0)
                throw new InvalidOperationException("The job has no running file attempt.");
            return RequestWatchdogExtension(
                directory, jobId, warningId, extensionSeconds, reason, requestedUtc);
        }

        internal static object RequestWatchdogExtension(
            string jobDirectory,
            string jobId,
            string warningId,
            int extensionSeconds,
            string reason,
            DateTime requestedUtc)
        {
            FileJobWatchdogPolicy.ValidateExtension(extensionSeconds);
            if (string.IsNullOrWhiteSpace(reason))
                throw new ArgumentException("reason must be a non-empty string.", nameof(reason));
            reason = reason.Trim();
            if (reason.Length > 500)
                throw new ArgumentOutOfRangeException(nameof(reason), "reason must not exceed 500 characters.");
            if (!Guid.TryParseExact(warningId, "N", out _))
                throw new ArgumentException("Invalid warning_id.", nameof(warningId));

            var warningPath = Path.Combine(jobDirectory, "watchdogs", warningId + ".json");
            if (!File.Exists(warningPath))
                throw new FileNotFoundException("Watchdog warning was not found.", warningPath);
            var warning = ReadJson<FileJobWatchdogWarning>(warningPath);
            if (warning.ResolvedUtc.HasValue ||
                string.Equals(warning.State, "expired", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("The watchdog warning is no longer active.");
            if (requestedUtc >= warning.HardDeadlineUtc)
                throw new InvalidOperationException("The watchdog hard deadline has already elapsed.");

            var requestedDeadline = FileJobWatchdogPolicy.ExtendedHardDeadline(
                warning.WarningUtc, extensionSeconds);
            if (requestedDeadline <= warning.HardDeadlineUtc)
                throw new ArgumentOutOfRangeException(
                    nameof(extensionSeconds),
                    "extension_seconds must move the current hard deadline later.");

            var request = new FileJobWatchdogExtensionRequest
            {
                JobId = jobId,
                WarningId = warningId,
                ExtensionSeconds = extensionSeconds,
                Reason = reason,
                RequestedUtc = requestedUtc
            };
            var requestPath = Path.Combine(jobDirectory, "watchdog-requests", warningId + ".json");
            if (File.Exists(requestPath))
                return ExistingExtensionResult(requestPath, request, requestedDeadline);

            try
            {
                WriteJsonNewAtomic(requestPath, request);
            }
            catch (IOException) when (File.Exists(requestPath))
            {
                return ExistingExtensionResult(requestPath, request, requestedDeadline);
            }

            return new
            {
                job_id = jobId,
                warning_id = warningId,
                state = "extension_requested",
                extension_seconds = extensionSeconds,
                requested_hard_deadline_utc = requestedDeadline,
                reason,
                idempotent = false
            };
        }

        internal static T ReadJson<T>(string path) =>
            JsonConvert.DeserializeObject<T>(File.ReadAllText(path));

        internal static void WriteJsonAtomic(string path, object value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temporary, JsonConvert.SerializeObject(value, Formatting.Indented));
            if (File.Exists(path))
                File.Replace(temporary, path, null);
            else
                File.Move(temporary, path);
        }

        internal static void WriteJsonNewAtomic(string path, object value)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(temporary, JsonConvert.SerializeObject(value, Formatting.Indented));
            try { File.Move(temporary, path); }
            catch
            {
                try { File.Delete(temporary); } catch { }
                throw;
            }
        }

        internal static List<FileJobStep> ParseSteps(string stepsJson)
        {
            if (string.IsNullOrWhiteSpace(stepsJson))
                return new List<FileJobStep>();
            var array = JArray.Parse(stepsJson);
            var result = new List<FileJobStep>();
            for (var index = 0; index < array.Count; index++)
            {
                if (!(array[index] is JObject step))
                    throw new ArgumentException($"steps[{index}] must be an object.");

                var tool = step.Value<string>("tool");
                if (string.IsNullOrWhiteSpace(tool))
                    throw new ArgumentException($"steps[{index}].tool must be a non-empty string.");

                var paramsToken = step["params"];
                if (paramsToken != null && paramsToken.Type != JTokenType.Null && !(paramsToken is JObject))
                    throw new ArgumentException($"steps[{index}].params must be an object when provided.");

                result.Add(new FileJobStep
                {
                    Tool = tool,
                    Params = paramsToken as JObject ?? new JObject()
                });
            }
            return result;
        }

        internal static IEnumerable<string> ExpandInputs(IEnumerable<string> inputs)
        {
            foreach (var raw in inputs ?? Array.Empty<string>())
            {
                if (string.IsNullOrWhiteSpace(raw))
                    continue;
                var path = Path.GetFullPath(raw);
                if (File.Exists(path) && string.Equals(Path.GetExtension(path), ".rvt", StringComparison.OrdinalIgnoreCase))
                    yield return path;
                else if (Directory.Exists(path))
                    foreach (var file in Directory.EnumerateFiles(path, "*.rvt", SearchOption.AllDirectories))
                        yield return Path.GetFullPath(file);
                else
                    throw new FileNotFoundException("Input file or directory was not found.", path);
            }
        }

        internal static bool IsBackupPath(string path)
        {
            var name = Path.GetFileName(path);
            if (name.EndsWith(".bak", StringComparison.OrdinalIgnoreCase))
                return true;
            var stem = Path.GetFileNameWithoutExtension(name);
            return System.Text.RegularExpressions.Regex.IsMatch(stem, @"\.\d{4}$") ||
                System.Text.RegularExpressions.Regex.IsMatch(
                    stem,
                    @"\.rvt-mcp-(stage|backup|rollback)\.[0-9a-f]{32}$",
                    System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        }

        internal static void ValidateWorkerStartDelay(int workerStartDelayMs)
        {
            if (workerStartDelayMs < 0 || workerStartDelayMs > MaxWorkerStartDelayMs)
                throw new ArgumentOutOfRangeException(
                    nameof(workerStartDelayMs),
                    $"worker_start_delay_ms must be between 0 and {MaxWorkerStartDelayMs}.");
        }

        private static string ResolveOutputPath(string source, FileJobDefinition definition)
        {
            if (!string.Equals(definition.SaveMode, "copy", StringComparison.OrdinalIgnoreCase))
                return null;
            if (string.IsNullOrWhiteSpace(definition.OutputDirectory))
                throw new InvalidOperationException("output_directory is required when save_mode=copy.");
            Directory.CreateDirectory(definition.OutputDirectory);
            return Path.Combine(definition.OutputDirectory, Path.GetFileName(source));
        }

        private static void ValidateModes(
            string targetVersion,
            string versionPolicy,
            string openMode,
            string saveMode,
            string worksharedMode,
            string worksharedSaveMode,
            string worksetOpenMode)
        {
            if (!int.TryParse(targetVersion, out var year) || year < 2022 || year > 2027)
                throw new ArgumentException("target_version must be 2022 through 2027.");
            FileVersionPolicy.Validate(versionPolicy);
            if (!new[] { "auto", "background", "ui" }.Contains(openMode, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException("open_mode must be auto, background, or ui.");
            if (!new[] { "none", "in_place", "copy" }.Contains(saveMode, StringComparer.OrdinalIgnoreCase))
                throw new ArgumentException("save_mode must be none, in_place, or copy.");
            WorksharedCentralJobPolicy.ValidateModes(worksharedMode, worksharedSaveMode, worksetOpenMode);
        }

        private static void ValidatePreflightLevel(string value)
        {
            var normalized = string.IsNullOrWhiteSpace(value) ? "standard" : value.ToLowerInvariant();
            if (normalized != "standard" && normalized != "full")
                throw new ArgumentException("preflight_level must be 'standard' or 'full'.");
        }

        private static Process StartSupervisor(string jobDirectory)
        {
            var executable = Environment.ProcessPath;
            ProcessStartInfo info;
            if (string.Equals(Path.GetFileNameWithoutExtension(executable), "dotnet", StringComparison.OrdinalIgnoreCase))
            {
                var assembly = Path.Combine(AppContext.BaseDirectory, "RvtMcp.Server.dll");
                info = new ProcessStartInfo(executable, $"\"{assembly}\" --batch-supervisor \"{jobDirectory}\"");
            }
            else
            {
                info = new ProcessStartInfo(executable, $"--batch-supervisor \"{jobDirectory}\"");
            }
            info.UseShellExecute = false;
            info.CreateNoWindow = true;
            return Process.Start(info) ?? throw new InvalidOperationException("Could not start the batch supervisor.");
        }

        private static string GetJobDirectory(string jobId) => Path.Combine(JobsRoot, jobId);

        private static string RequireJobDirectory(string jobId)
        {
            if (string.IsNullOrWhiteSpace(jobId) || jobId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new ArgumentException("Invalid job_id.");
            var path = GetJobDirectory(jobId);
            if (!Directory.Exists(path))
                throw new DirectoryNotFoundException("File job was not found: " + jobId);
            return path;
        }

        private static JObject TryReadJObject(string path)
        {
            try { return JObject.Parse(File.ReadAllText(path)); }
            catch { return null; }
        }

        private static JObject[] ReadJsonObjects(string directory)
        {
            if (!Directory.Exists(directory))
                return Array.Empty<JObject>();
            return Directory.GetFiles(directory, "*.json")
                .OrderBy(path => path)
                .Select(TryReadJObject)
                .Where(value => value != null)
                .ToArray();
        }

        private static string[] GetJsonFilePaths(string directory) =>
            Directory.Exists(directory) ? Directory.GetFiles(directory, "*.json") : Array.Empty<string>();

        private static object ExistingExtensionResult(
            string requestPath,
            FileJobWatchdogExtensionRequest requested,
            DateTime requestedDeadline)
        {
            var existing = ReadJson<FileJobWatchdogExtensionRequest>(requestPath);
            if (existing.ExtensionSeconds != requested.ExtensionSeconds ||
                !string.Equals(existing.Reason, requested.Reason, StringComparison.Ordinal) ||
                !string.Equals(existing.JobId, requested.JobId, StringComparison.Ordinal) ||
                !string.Equals(existing.WarningId, requested.WarningId, StringComparison.Ordinal))
                throw new InvalidOperationException("This warning already has a different extension request.");

            return new
            {
                job_id = requested.JobId,
                warning_id = requested.WarningId,
                state = "extension_requested",
                extension_seconds = requested.ExtensionSeconds,
                requested_hard_deadline_utc = requestedDeadline,
                reason = requested.Reason,
                idempotent = true
            };
        }
    }
}
