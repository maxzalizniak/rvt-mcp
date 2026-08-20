using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;

namespace RvtMcp.Server
{
    internal static class WindowsUserEnvironment
    {
        private const uint TokenQuery = 0x0008;

        internal static int ApplyTo(ProcessStartInfo startInfo)
        {
            if (startInfo == null) throw new ArgumentNullException(nameof(startInfo));
            if (startInfo.UseShellExecute)
                throw new InvalidOperationException("A custom Revit environment requires UseShellExecute=false.");

            var environment = CreateForCurrentUser();
            startInfo.Environment.Clear();
            foreach (var pair in environment)
                startInfo.Environment[pair.Key] = pair.Value;
            return environment.Count;
        }

        internal static IReadOnlyDictionary<string, string> CreateForCurrentUser()
        {
            if (!OperatingSystem.IsWindows())
                throw new PlatformNotSupportedException("Revit process environment is available only on Windows.");

            if (!OpenProcessToken(GetCurrentProcess(), TokenQuery, out var token))
                throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not open the current Windows process token.");

            IntPtr block = IntPtr.Zero;
            try
            {
                if (!CreateEnvironmentBlock(out block, token, false))
                    throw new Win32Exception(Marshal.GetLastWin32Error(), "Could not create the Windows user environment block.");
                var environment = ParseEnvironmentBlock(block);
                AddWindowsKnownVariables(environment);
                return environment;
            }
            finally
            {
                if (block != IntPtr.Zero)
                    DestroyEnvironmentBlock(block);
                CloseHandle(token);
            }
        }

        private static Dictionary<string, string> ParseEnvironmentBlock(IntPtr block)
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var cursor = block;
            while (true)
            {
                var entry = Marshal.PtrToStringUni(cursor);
                if (string.IsNullOrEmpty(entry))
                    break;

                cursor = IntPtr.Add(cursor, (entry.Length + 1) * sizeof(char));
                var separator = entry.IndexOf('=');
                if (separator <= 0)
                    continue;
                result[entry.Substring(0, separator)] = entry.Substring(separator + 1);
            }

            if (result.Count == 0)
                throw new InvalidOperationException("Windows returned an empty user environment block.");
            return result;
        }

        private static void AddWindowsKnownVariables(IDictionary<string, string> environment)
        {
            Set(environment, "APPDATA", Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData));
            Set(environment, "LOCALAPPDATA", Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData));
            Set(environment, "USERPROFILE", Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));
            Set(environment, "PROGRAMDATA", Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
            Set(environment, "ALLUSERSPROFILE", Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData));
            Set(environment, "PROGRAMFILES", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles));
            Set(environment, "PROGRAMFILES(X86)", Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86));
            Set(environment, "CommonProgramFiles", Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFiles));
            Set(environment, "CommonProgramFiles(x86)", Environment.GetFolderPath(Environment.SpecialFolder.CommonProgramFilesX86));
            Set(environment, "COMPUTERNAME", Environment.MachineName);
            Set(environment, "USERNAME", Environment.UserName);
            Set(environment, "USERDOMAIN", Environment.UserDomainName);
            Set(environment, "SYSTEMROOT", Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            Set(environment, "windir", Environment.GetFolderPath(Environment.SpecialFolder.Windows));
            var temp = ResolveTempDirectory(environment);
            Set(environment, "TEMP", temp);
            Set(environment, "TMP", temp);
            Set(environment, "NUMBER_OF_PROCESSORS", Environment.ProcessorCount.ToString());
            Set(environment, "OS", "Windows_NT");

            var userProfile = environment["USERPROFILE"];
            var root = Path.GetPathRoot(userProfile);
            if (!string.IsNullOrWhiteSpace(root))
            {
                Set(environment, "HOMEDRIVE", root.TrimEnd(Path.DirectorySeparatorChar));
                Set(environment, "HOMEPATH", userProfile.Substring(root.Length - 1));
            }
        }

        private static void Set(IDictionary<string, string> environment, string name, string value)
        {
            if (!string.IsNullOrWhiteSpace(value))
                environment[name] = value;
        }

        private static string ResolveTempDirectory(IDictionary<string, string> environment)
        {
            if (environment.TryGetValue("TEMP", out var existing) && !string.IsNullOrWhiteSpace(existing))
                return existing.TrimEnd(Path.DirectorySeparatorChar);
            var local = environment.TryGetValue("LOCALAPPDATA", out var localAppData)
                ? localAppData
                : Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(local, "Temp").TrimEnd(Path.DirectorySeparatorChar);
        }

        [DllImport("kernel32.dll")]
        private static extern IntPtr GetCurrentProcess();

        [DllImport("advapi32.dll", SetLastError = true)]
        private static extern bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

        [DllImport("userenv.dll", SetLastError = true)]
        private static extern bool CreateEnvironmentBlock(out IntPtr environment, IntPtr token, bool inherit);

        [DllImport("userenv.dll")]
        private static extern bool DestroyEnvironmentBlock(IntPtr environment);

        [DllImport("kernel32.dll")]
        private static extern bool CloseHandle(IntPtr handle);
    }
}
