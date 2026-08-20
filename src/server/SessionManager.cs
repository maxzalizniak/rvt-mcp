using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace RvtMcp.Server
{
    internal sealed class SessionEnsureResult
    {
        public DiscoveredRevit Target { get; set; }
        public bool Reused { get; set; }
        public bool Started => !Reused;
    }

    internal sealed class HostResourceSnapshot
    {
        public int LogicalProcessors { get; set; }
        public double TotalRamGb { get; set; }
        public double AvailableRamGb { get; set; }
        public object[] Disks { get; set; }
        public object[] RevitProcesses { get; set; }
    }

    internal static class SessionManager
    {
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Auto)]
        private sealed class MemoryStatus
        {
            public uint Length = (uint)Marshal.SizeOf<MemoryStatus>();
            public uint MemoryLoad;
            public ulong TotalPhysical;
            public ulong AvailablePhysical;
            public ulong TotalPageFile;
            public ulong AvailablePageFile;
            public ulong TotalVirtual;
            public ulong AvailableVirtual;
            public ulong AvailableExtendedVirtual;
        }

        [DllImport("kernel32.dll", CharSet = CharSet.Auto, SetLastError = true)]
        private static extern bool GlobalMemoryStatusEx([In, Out] MemoryStatus buffer);

        internal static HostResourceSnapshot GetHostResources()
        {
            var memory = new MemoryStatus();
            if (!GlobalMemoryStatusEx(memory))
                throw new InvalidOperationException("Windows memory information is unavailable.");

            var disks = DriveInfo.GetDrives()
                .Where(d => d.IsReady)
                .Select(d => (object)new
                {
                    name = d.Name,
                    drive_type = d.DriveType.ToString(),
                    total_gb = Math.Round(d.TotalSize / 1024d / 1024d / 1024d, 1),
                    free_gb = Math.Round(d.AvailableFreeSpace / 1024d / 1024d / 1024d, 1)
                }).ToArray();

            var revit = Process.GetProcessesByName("Revit")
                .Select(p =>
                {
                    try
                    {
                        return (object)new
                        {
                            pid = p.Id,
                            working_set_gb = Math.Round(p.WorkingSet64 / 1024d / 1024d / 1024d, 2),
                            private_memory_gb = Math.Round(p.PrivateMemorySize64 / 1024d / 1024d / 1024d, 2),
                            started_utc = p.StartTime.ToUniversalTime()
                        };
                    }
                    catch
                    {
                        return (object)new { pid = p.Id };
                    }
                    finally { p.Dispose(); }
                }).ToArray();

            return new HostResourceSnapshot
            {
                LogicalProcessors = Environment.ProcessorCount,
                TotalRamGb = Math.Round(memory.TotalPhysical / 1024d / 1024d / 1024d, 1),
                AvailableRamGb = Math.Round(memory.AvailablePhysical / 1024d / 1024d / 1024d, 1),
                Disks = disks,
                RevitProcesses = revit
            };
        }

        internal static async Task<SessionEnsureResult> EnsureSessionAsync(
            string version, string role, bool reuseExisting, TimeSpan timeout)
        {
            ValidateVersion(version);
            role = NormalizeRole(role);
            var owner = SessionOwnership.Current;
            if (role == "test" && !owner.IsAvailable)
                throw new InvalidOperationException(
                    "TEST_SESSION_OWNER_REQUIRED: Set RVT_MCP_SESSION_OWNER or run from a Codex task with CODEX_THREAD_ID.");

            var existing = AuthToken.ListAvailable()
                .Where(d => d.Year == version && d.Role == role)
                .Where(d => role != "test" || string.Equals(d.OwnerId, owner.OwnerId, StringComparison.OrdinalIgnoreCase))
                .ToArray();
            if (reuseExisting && existing.Length == 1)
                return new SessionEnsureResult { Target = existing[0], Reused = true };
            if (reuseExisting && existing.Length > 1)
                throw new InvalidOperationException(
                    "Multiple Revit instances match this request. Call revit_list_available_targets and choose target_id.");
            if (!reuseExisting && role == "test" && existing.Length > 0)
                throw new InvalidOperationException(
                    "TEST_SESSION_ALREADY_EXISTS: This task already owns a test Revit for the requested year.");

            var exe = ResolveRevitExe(version);
            var before = new HashSet<int>(AuthToken.ListAvailable().Select(d => d.Pid));
            Process process = null;
            if (role == "test")
            {
                await StartDetachedTestRevitAsync(exe, owner.OwnerId).ConfigureAwait(false);
            }
            else
            {
                var startInfo = CreateRevitStartInfo(exe, role, null);
                process = Process.Start(startInfo)
                    ?? throw new InvalidOperationException("Revit process could not be started.");
            }

            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(1000).ConfigureAwait(false);
                var found = AuthToken.ListAvailable().FirstOrDefault(d =>
                    d.Year == version && d.Role == role && !before.Contains(d.Pid) &&
                    (process == null || d.Pid == process.Id) &&
                    (role != "test" || string.Equals(d.OwnerId, owner.OwnerId, StringComparison.OrdinalIgnoreCase)));
                if (found != null) return new SessionEnsureResult { Target = found, Reused = false };
                if (process != null && process.HasExited)
                    throw new InvalidOperationException("Revit exited before the rvt-mcp add-in advertised a target.");
            }

            throw new TimeoutException(
                "Revit started but the rvt-mcp add-in did not advertise a target within " + timeout.TotalSeconds + " seconds.");
        }

        private static ProcessStartInfo CreateRevitStartInfo(string exe, string role, string ownerId)
        {
            var startInfo = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(exe)
            };
            WindowsUserEnvironment.ApplyTo(startInfo);
            startInfo.Environment["RVT_MCP_SESSION_ROLE"] = role;
            if (!string.IsNullOrWhiteSpace(ownerId))
                startInfo.Environment["RVT_MCP_SESSION_OWNER_ID"] = ownerId;
            return startInfo;
        }

        private static async Task StartDetachedTestRevitAsync(string exe, string ownerId)
        {
            // The MCP stdio transport terminates the server process tree on disposal. A short-lived
            // cmd launcher breaks that tree before the harness client exits, while preserving the
            // task owner environment for the Revit process it starts.
            var command = Environment.GetEnvironmentVariable("ComSpec")
                ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "cmd.exe");
            var startInfo = new ProcessStartInfo(command)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = Path.GetDirectoryName(exe)
            };
            startInfo.ArgumentList.Add("/d");
            startInfo.ArgumentList.Add("/s");
            startInfo.ArgumentList.Add("/c");
            startInfo.ArgumentList.Add("start");
            startInfo.ArgumentList.Add(string.Empty);
            startInfo.ArgumentList.Add(exe);
            WindowsUserEnvironment.ApplyTo(startInfo);
            startInfo.Environment["RVT_MCP_SESSION_ROLE"] = "test";
            startInfo.Environment["RVT_MCP_SESSION_OWNER_ID"] = ownerId;

            using var launcher = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Detached Revit launcher could not be started.");
            await launcher.WaitForExitAsync().ConfigureAwait(false);
            if (launcher.ExitCode != 0)
                throw new InvalidOperationException("Detached Revit launcher exited with code " + launcher.ExitCode + ".");
        }

        internal static string ResolveRevitExe(string version)
        {
            ValidateVersion(version);
            var candidates = new List<string>
            {
                Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    "Autodesk", "Revit " + version, "Revit.exe")
            };
            var programFilesX86 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86);
            if (!string.IsNullOrWhiteSpace(programFilesX86))
                candidates.Add(Path.Combine(programFilesX86, "Autodesk", "Revit " + version, "Revit.exe"));

            var found = candidates.FirstOrDefault(File.Exists);
            if (found == null)
                throw new FileNotFoundException("Autodesk Revit " + version + " is not installed in a supported location.");
            return found;
        }

        private static void ValidateVersion(string version)
        {
            if (Array.IndexOf(AuthToken.AllVersions, version) < 0)
                throw new ArgumentException("version must be one of: " + string.Join(", ", AuthToken.AllVersions));
        }

        private static string NormalizeRole(string role)
        {
            if (string.IsNullOrWhiteSpace(role)) return "interactive";
            if (role.Equals("interactive", StringComparison.OrdinalIgnoreCase)) return "interactive";
            if (role.Equals("test", StringComparison.OrdinalIgnoreCase)) return "test";
            throw new ArgumentException("role must be 'interactive' or 'test'.");
        }
    }
}
