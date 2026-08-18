using System.Diagnostics;
using RvtMcp.Server;
using Xunit;

namespace RvtMcp.Tests
{
    public class WindowsUserEnvironmentTests
    {
        [Fact]
        public void ApplyTo_replaces_sanitized_parent_environment_with_windows_user_environment()
        {
            var startInfo = new ProcessStartInfo("unused.exe") { UseShellExecute = false };
            startInfo.Environment.Clear();
            startInfo.Environment["CODEX_TEST_SECRET"] = "must-not-propagate";

            var count = WindowsUserEnvironment.ApplyTo(startInfo);

            Assert.True(count >= 20);
            Assert.False(startInfo.Environment.ContainsKey("CODEX_TEST_SECRET"));
            Assert.False(string.IsNullOrWhiteSpace(startInfo.Environment["USERPROFILE"]));
            Assert.False(string.IsNullOrWhiteSpace(startInfo.Environment["LOCALAPPDATA"]));
            Assert.False(string.IsNullOrWhiteSpace(startInfo.Environment["COMPUTERNAME"]));
            Assert.False(string.IsNullOrWhiteSpace(startInfo.Environment["CommonProgramFiles"]));
        }
    }
}
