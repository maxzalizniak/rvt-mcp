using System;
using Newtonsoft.Json.Linq;
using RvtMcp.Server;
using Xunit;

namespace RvtMcp.Tests
{
    public class GatewayRequestProgressTests
    {
        [Fact]
        public void Awaiting_user_decision_pauses_gateway_inactivity_timeout()
        {
            var started = new DateTime(2026, 8, 17, 8, 0, 0, DateTimeKind.Utc);
            var pending = new ToolGateway.PendingGatewayRequest(started);
            pending.ObserveProgress(new JObject
            {
                ["last_activity_utc"] = started.AddSeconds(5),
                ["awaiting_user_decision"] = true,
                ["dialog_id"] = "Dialog_Unknown"
            }, started.AddSeconds(5));

            Assert.True(pending.AwaitingUserDecision);
            Assert.False(pending.HasExpired(
                started.AddHours(1), TimeSpan.FromSeconds(60), activityAware: true));
        }

        [Fact]
        public void Resumed_progress_restarts_gateway_inactivity_timeout()
        {
            var started = new DateTime(2026, 8, 17, 8, 0, 0, DateTimeKind.Utc);
            var pending = new ToolGateway.PendingGatewayRequest(started);
            pending.ObserveProgress(new JObject
            {
                ["last_activity_utc"] = started.AddMinutes(10),
                ["awaiting_user_decision"] = false
            }, started.AddMinutes(10));

            Assert.False(pending.AwaitingUserDecision);
            Assert.False(pending.HasExpired(
                started.AddMinutes(10).AddSeconds(59), TimeSpan.FromSeconds(60), activityAware: true));
            Assert.True(pending.HasExpired(
                started.AddMinutes(11), TimeSpan.FromSeconds(60), activityAware: true));
        }
    }
}
