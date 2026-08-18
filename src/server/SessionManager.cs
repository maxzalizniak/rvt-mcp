using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace RvtMcp.Server
{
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

        internal static async Task<DiscoveredRevit> EnsureSessionAsync(
            string version, string role, bool reuseExisting, TimeSpan timeout)
        {
            ValidateVersion(version);
            role = NormalizeRole(role);

            var existing = AuthToken.ListAvailable()
                .Where(d => d.Year == version && d.Role == role)
                .ToArray();
            if (reuseExisting && existing.Length == 1) return existing[0];
            if (reuseExisting && existing.Length > 1)
                throw new InvalidOperationException(
                    "Multiple Revit instances match this request. Call revit_list_available_targets and choose target_id.");

            var exe = ResolveRevitExe(version);
            var before = new HashSet<int>(AuthToken.ListAvailable().Select(d => d.Pid));
            var startInfo = new ProcessStartInfo(exe)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(exe)
            };
            WindowsUserEnvironment.ApplyTo(startInfo);
            startInfo.Environment["RVT_MCP_SESSION_ROLE"] = role;
            var process = Process.Start(startInfo)
                ?? throw new InvalidOperationException("Revit process could not be started.");

            var deadline = DateTime.UtcNow + timeout;
            while (DateTime.UtcNow < deadline)
            {
                await Task.Delay(1000).ConfigureAwait(false);
                var found = AuthToken.ListAvailable().FirstOrDefault(d =>
                    d.Year == version && d.Pid == process.Id && !before.Contains(d.Pid));
                if (found != null) return found;
                if (process.HasExited)
                    throw new InvalidOperationException("Revit exited before the rvt-mcp add-in advertised a target.");
            }

            throw new TimeoutException(
                "Revit started but the rvt-mcp add-in did not advertise a target within " + timeout.TotalSeconds + " seconds.");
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
