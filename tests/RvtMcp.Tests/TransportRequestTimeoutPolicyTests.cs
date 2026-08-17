using RvtMcp.Plugin;
using Xunit;

namespace RvtMcp.Tests
{
    public class TransportRequestTimeoutPolicyTests
    {
        [Fact]
        public void Missing_timeout_uses_default()
        {
            Assert.Equal(60, TransportRequestTimeoutPolicy.Resolve("get_current_view_info", null));
        }

        [Theory]
        [InlineData("activate_document")]
        [InlineData("create_project")]
        [InlineData("open_document")]
        [InlineData("save_document")]
        [InlineData("close_document")]
        public void Legacy_lifecycle_request_without_metadata_uses_extended_timeout(string command)
        {
            Assert.Equal(75, TransportRequestTimeoutPolicy.Resolve(command, null));
            Assert.True(TransportRequestTimeoutPolicy.IsDocumentLifecycleCommand(command));
        }

        [Theory]
        [InlineData(-10, 1)]
        [InlineData(0, 1)]
        [InlineData(60, 60)]
        [InlineData(180, 180)]
        [InlineData(75, 75)]
        [InlineData(900, 900)]
        [InlineData(7200, 3600)]
        public void Requested_timeout_is_bounded(int requested, int expected)
        {
            Assert.Equal(expected, TransportRequestTimeoutPolicy.Resolve("open_document", requested));
        }

        [Fact]
        public void Ordinary_command_is_not_activity_aware()
        {
            Assert.False(TransportRequestTimeoutPolicy.IsDocumentLifecycleCommand("get_current_view_info"));
        }
    }
}
