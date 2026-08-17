using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using Newtonsoft.Json;

namespace RvtMcp.Server
{
    /// <summary>
    /// PID-scoped Win32 fallback for dialogs that Revit does not surface through
    /// DialogBoxShowing. This is handle/text automation, not pixel-based Computer Use.
    /// </summary>
    internal sealed class WorkerWindowMonitor
    {
        private const uint BmClick = 0x00F5;
        private const uint GwOwner = 4;
        private readonly Dictionary<IntPtr, DateTime> _firstSeen = new Dictionary<IntPtr, DateTime>();

        internal bool Inspect(int pid, string logPath, out string stuckDialog)
        {
            stuckDialog = null;
            var now = DateTime.UtcNow;
            var open = new HashSet<IntPtr>();
            foreach (var window in EnumerateTopLevelWindows(pid))
            {
                if (!IsWindowVisible(window))
                    continue;
                var className = GetClassName(window);
                var owner = GetWindow(window, GwOwner);

                var buttons = EnumerateChildWindows(window)
                    .Where(child => string.Equals(GetClassName(child), "Button", StringComparison.OrdinalIgnoreCase)
                                    && IsWindowVisible(child) && IsWindowEnabled(child))
                    .Select(child => new { Handle = child, Text = GetWindowText(child) })
                    .ToList();
                var windowTitle = GetWindowText(window);
                if (IsProgressWindow(windowTitle, buttons.Select(button => button.Text)))
                    continue;
                if (!IsDialogCandidate(className, owner != IntPtr.Zero, buttons.Count))
                    continue;

                open.Add(window);
                if (!_firstSeen.ContainsKey(window))
                    _firstSeen[window] = now;
                var selected = buttons
                    .OrderBy(button => ButtonPriority(button.Text))
                    .FirstOrDefault();
                if (selected != null)
                {
                    PostMessage(selected.Handle, BmClick, IntPtr.Zero, IntPtr.Zero);
                    AppendLog(logPath, new
                    {
                        utc = now,
                        pid,
                        window = windowTitle,
                        window_class = className,
                        button = selected.Text,
                        action = "BM_CLICK"
                    });
                }

                if (now - _firstSeen[window] > TimeSpan.FromSeconds(10))
                {
                    stuckDialog = windowTitle;
                    return false;
                }
            }

            foreach (var handle in _firstSeen.Keys.Where(handle => !open.Contains(handle)).ToList())
                _firstSeen.Remove(handle);
            return true;
        }

        internal static int ButtonPriority(string text)
        {
            var normalized = (text ?? string.Empty).Replace("&", string.Empty).Trim().ToLowerInvariant();
            var priorities = new[]
            {
                "always load", "завжди завантажувати", "continue", "продовжити",
                "ok", "close", "закрити", "no", "ні", "cancel", "скасувати"
            };
            for (var index = 0; index < priorities.Length; index++)
                if (normalized == priorities[index] || normalized.Contains(priorities[index]))
                    return index;
            return 100;
        }

        internal static bool IsDialogCandidate(string className, bool hasOwner, int enabledButtonCount)
        {
            if (string.Equals(className, "SECSplashWnd", StringComparison.OrdinalIgnoreCase))
                return false;
            // Revit also uses the standard dialog class for non-interactive progress
            // windows such as "Model Upgrade".  Treat only actionable windows as
            // modal candidates; a genuinely stalled buttonless operation is handled
            // by the sliding inactivity watchdog instead.
            return enabledButtonCount > 0 &&
                   (string.Equals(className, "#32770", StringComparison.OrdinalIgnoreCase) || hasOwner);
        }

        internal static bool IsProgressWindow(string title, IEnumerable<string> buttonTexts)
        {
            var normalizedTitle = (title ?? string.Empty).Trim().ToLowerInvariant();
            if (normalizedTitle != "model upgrade")
                return false;

            return (buttonTexts ?? Enumerable.Empty<string>()).Any(text =>
                (text ?? string.Empty).Replace("&", string.Empty).Trim()
                    .StartsWith("Cancel Upgrade", StringComparison.OrdinalIgnoreCase));
        }

        private static void AppendLog(string path, object value)
        {
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.AppendAllText(path, JsonConvert.SerializeObject(value) + Environment.NewLine);
            }
            catch { }
        }

        private static IEnumerable<IntPtr> EnumerateTopLevelWindows(int pid)
        {
            var result = new List<IntPtr>();
            EnumWindows((handle, _) =>
            {
                GetWindowThreadProcessId(handle, out var windowPid);
                if (windowPid == pid)
                    result.Add(handle);
                return true;
            }, IntPtr.Zero);
            return result;
        }

        private static IEnumerable<IntPtr> EnumerateChildWindows(IntPtr parent)
        {
            var result = new List<IntPtr>();
            EnumChildWindows(parent, (handle, _) =>
            {
                result.Add(handle);
                return true;
            }, IntPtr.Zero);
            return result;
        }

        private static string GetWindowText(IntPtr handle)
        {
            var length = GetWindowTextLength(handle);
            var builder = new StringBuilder(Math.Max(1, length + 1));
            GetWindowText(handle, builder, builder.Capacity);
            return builder.ToString();
        }

        private static string GetClassName(IntPtr handle)
        {
            var builder = new StringBuilder(256);
            GetClassName(handle, builder, builder.Capacity);
            return builder.ToString();
        }

        private delegate bool EnumWindowsProc(IntPtr handle, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc callback, IntPtr parameter);
        [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr parent, EnumWindowsProc callback, IntPtr parameter);
        [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr handle, out int processId);
        [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr handle);
        [DllImport("user32.dll")] private static extern bool IsWindowEnabled(IntPtr handle);
        [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr handle, uint command);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowText(IntPtr handle, StringBuilder text, int maximum);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetWindowTextLength(IntPtr handle);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern int GetClassName(IntPtr handle, StringBuilder className, int maximum);
        [DllImport("user32.dll")] private static extern bool PostMessage(IntPtr handle, uint message, IntPtr wParam, IntPtr lParam);
    }
}
