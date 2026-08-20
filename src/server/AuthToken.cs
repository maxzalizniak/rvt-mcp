using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Server
{
    /// <summary>
    /// Snapshot of a Revit plugin advertising itself via a discovery file in
    /// %LOCALAPPDATA%\RvtMcp\revit-YYYY.json.
    /// </summary>
    internal sealed class DiscoveredRevit
    {
        public int SchemaVersion { get; set; }
        public string TargetId { get; set; }
        public string Year { get; set; }              // "2022".."2027"
        public string Role { get; set; }              // "interactive" | "test"
        public string OwnerId { get; set; }
        public DateTime? StartedUtc { get; set; }
        public string Transport { get; set; }         // "tcp" | "pipe"
        public int Port { get; set; }                  // populated when Transport == "tcp"
        public string PipeName { get; set; }           // populated when Transport == "pipe"
        public string AuthToken { get; set; }
        public int Pid { get; set; }
        public string DiscoveryFilePath { get; set; }
    }

    internal static class AuthToken
    {
        /// <summary>
        /// Pinned Revit target. May be a 4-digit year for backwards compatibility
        /// or an instance-aware target id (for example "2025:12340").
        /// </summary>
        public static string Target { get; set; }

        /// <summary>All valid --target values (4-digit calendar years).</summary>
        public static readonly string[] AllVersions = { "2022", "2023", "2024", "2025", "2026", "2027" };

        // Auto-detect preference: Named Pipe (R25+) first because it's faster on modern
        // Windows than loopback TCP. Within each family, newest year first.
        private static readonly string[] PipePriority = { "2027", "2026", "2025" };
        private static readonly string[] TcpPriority  = { "2024", "2023", "2022" };

        public static string DiscoveryDir()
        {
            return Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "RvtMcp");
        }

        public static string DiscoveryFileName(string year)
        {
            return "revit-" + year + ".json";
        }

        public static string InstanceDiscoveryFileName(string year, int pid)
        {
            return "revit-" + year + "-" + pid + ".json";
        }

        /// <summary>
        /// Returns every alive Revit plugin advertising itself on this machine.
        /// Used by the revit_list_available_targets MCP tool.
        /// </summary>
        public static IReadOnlyList<DiscoveredRevit> ListAvailable()
        {
            var results = new List<DiscoveredRevit>();
            var dir = DiscoveryDir();
            if (!Directory.Exists(dir)) return results;

            var byTarget = new Dictionary<string, DiscoveredRevit>(StringComparer.OrdinalIgnoreCase);
            foreach (var path in Directory.GetFiles(dir, "revit-*.json"))
            {
                if (!TryParseDiscovery(path, out var d)) continue;
                if (Array.IndexOf(AllVersions, d.Year) < 0) continue;
                var key = d.TargetId ?? (d.Year + ":" + d.Pid);
                if (!byTarget.TryGetValue(key, out var existing) ||
                    IsInstanceFile(path, d.Year, d.Pid) && !IsInstanceFile(existing.DiscoveryFilePath, existing.Year, existing.Pid))
                    byTarget[key] = d;
            }
            results.AddRange(byTarget.Values
                .OrderByDescending(d => d.Year, StringComparer.Ordinal)
                .ThenBy(d => d.Pid));
            return results;
        }

        public static bool TryReadTcp(out int port, out string token, out string version, out string targetId)
        {
            port = 0;
            token = null;
            version = null;
            targetId = null;

            foreach (var d in ResolveCandidates("tcp", TcpPriority))
            {
                port = d.Port;
                token = d.AuthToken;
                version = d.Year;
                targetId = d.TargetId;
                return true;
            }
            return false;
        }

        public static bool TryReadPipe(out string pipeName, out string token, out string version, out string targetId)
        {
            pipeName = null;
            token = null;
            version = null;
            targetId = null;

            foreach (var d in ResolveCandidates("pipe", PipePriority))
            {
                pipeName = d.PipeName;
                token = d.AuthToken;
                version = d.Year;
                targetId = d.TargetId;
                return true;
            }
            return false;
        }

        /// <summary>
        /// Delete leftover v0.4-and-earlier discovery files (portR22.txt, pipeR25.txt, …)
        /// from the discovery dir so they don't confuse troubleshooting after upgrade.
        /// Called once at server startup.
        /// </summary>
        public static void CleanupLegacyDiscoveryFiles()
        {
            var dir = DiscoveryDir();
            if (!Directory.Exists(dir)) return;
            try
            {
                foreach (var pattern in new[] { "portR*.txt", "pipeR*.txt" })
                {
                    foreach (var file in Directory.GetFiles(dir, pattern))
                    {
                        try { File.Delete(file); }
                        catch { /* best-effort */ }
                    }
                }
            }
            catch { /* best-effort */ }
        }

        public static bool IsValidTargetSelector(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return false;
            if (Array.IndexOf(AllVersions, value) >= 0) return true;
            return ListAvailable().Any(d => string.Equals(d.TargetId, value, StringComparison.OrdinalIgnoreCase));
        }

        public static DiscoveredRevit FindByTargetId(string targetId)
        {
            return ListAvailable().FirstOrDefault(d =>
                string.Equals(d.TargetId, targetId, StringComparison.OrdinalIgnoreCase));
        }

        private static IEnumerable<DiscoveredRevit> ResolveCandidates(string transport, string[] autoPriority)
        {
            var available = ListAvailable()
                .Where(d => string.Equals(d.Transport, transport, StringComparison.OrdinalIgnoreCase))
                .Where(SessionOwnership.CanAccess)
                .ToList();

            if (!string.IsNullOrWhiteSpace(Target))
            {
                var exact = available.Where(d =>
                    string.Equals(d.TargetId, Target, StringComparison.OrdinalIgnoreCase)).ToList();
                if (exact.Count > 0) return exact;

                var byYear = available.Where(d => string.Equals(d.Year, Target, StringComparison.Ordinal)).ToList();
                return byYear.Count == 1 ? byYear : Array.Empty<DiscoveredRevit>();
            }

            foreach (var year in autoPriority)
            {
                var byYear = available.Where(d => string.Equals(d.Year, year, StringComparison.Ordinal)).ToList();
                if (byYear.Count == 1) return byYear;
                if (byYear.Count > 1) return Array.Empty<DiscoveredRevit>();
            }
            return Array.Empty<DiscoveredRevit>();
        }

        internal static bool TryParseDiscovery(string path, out DiscoveredRevit result)
        {
            result = null;
            try
            {
                var raw = File.ReadAllText(path);
                if (string.IsNullOrWhiteSpace(raw)) return false;
                var obj = JObject.Parse(raw);

                var d = new DiscoveredRevit
                {
                    SchemaVersion = obj.Value<int?>("schema_version") ?? 1,
                    TargetId = obj.Value<string>("target_id"),
                    Year      = obj.Value<string>("revit_year"),
                    Role      = obj.Value<string>("role") ?? "interactive",
                    OwnerId   = obj.Value<string>("owner_id"),
                    StartedUtc = obj.Value<DateTime?>("started_utc")?.ToUniversalTime(),
                    Transport = (obj.Value<string>("transport") ?? string.Empty).ToLowerInvariant(),
                    Port      = obj.Value<int?>("port") ?? 0,
                    PipeName  = obj.Value<string>("pipe_name"),
                    AuthToken = obj.Value<string>("auth_token"),
                    Pid       = obj.Value<int?>("pid") ?? 0,
                    DiscoveryFilePath = path
                };

                if (string.IsNullOrEmpty(d.Year) || string.IsNullOrEmpty(d.AuthToken))
                    return false;
                if (string.IsNullOrWhiteSpace(d.TargetId))
                    d.TargetId = d.Year + ":" + d.Pid;
                if (d.Transport != "tcp" && d.Transport != "pipe")
                    return false;
                if (d.Transport == "tcp" && d.Port <= 0)
                    return false;
                if (d.Transport == "pipe" && string.IsNullOrEmpty(d.PipeName))
                    return false;

                if (!IsOwnerAlive(d.Pid, path)) return false;

                result = d;
                return true;
            }
            catch
            {
                return false;
            }
        }

        private static bool IsInstanceFile(string path, string year, int pid)
        {
            return string.Equals(Path.GetFileName(path), InstanceDiscoveryFileName(year, pid),
                StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// PID liveness check: if the Revit process that wrote this discovery file is gone,
        /// the file is orphaned (Revit crashed without OnShutdown firing) — delete it so we
        /// don't burn a 5-second connect waiting on a ghost. PID 0 means legacy file with no
        /// PID, which we accept.
        /// </summary>
        private static bool IsOwnerAlive(int pid, string discoveryFilePath)
        {
            if (pid <= 0) return true;

            bool alive;
            try
            {
                using (var p = Process.GetProcessById(pid))
                {
                    alive = !p.HasExited;
                }
            }
            catch (ArgumentException)
            {
                alive = false;
            }
            catch
            {
                return true; // access denied — don't delete a file we can't verify
            }

            if (!alive)
            {
                try { File.Delete(discoveryFilePath); } catch { }
            }
            return alive;
        }
    }
}
