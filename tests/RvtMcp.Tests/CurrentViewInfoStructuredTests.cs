#nullable enable
using System.Linq;
using System.Threading.Tasks;
using Newtonsoft.Json.Linq;
using RvtMcp.Plugin.Handlers;
using RvtMcp.Server;
using Xunit;

namespace RvtMcp.Tests
{
    public class CurrentViewInfoStructuredTests
    {
        private const string FullPayload =
            "{\"viewId\":1952,\"viewUniqueId\":\"fixture-view-uid\",\"viewName\":\"Harness Plan\",\"viewType\":\"EngineeringPlan\",\"levelName\":\"Harness Level 0\",\"levelId\":1951,\"scale\":100,\"detailLevel\":\"Coarse\",\"displayStyle\":\"HLR\",\"documentTitle\":\"minimal-project\",\"documentPath\":\"C:/must-not-leak.rvt\"}";

        [Fact]
        public async Task Deserializes_typed_contract_and_drops_non_contract_members()
        {
            var result = await StructuredToolResultGateway.ExecuteAsync<CurrentViewInfoResult>(
                () => Task.FromResult(JObject.Parse(FullPayload)));

            Assert.False(result.IsError);
            var structured = JObject.Parse(result.StructuredContent!.Value.GetRawText());
            Assert.Equal(new[]
            {
                "viewId", "viewUniqueId", "viewName", "viewType", "levelName",
                "levelId", "scale", "detailLevel", "displayStyle", "documentTitle"
            }, structured.Properties().Select(property => property.Name));
            Assert.False(structured.ContainsKey("documentPath"));
            Assert.Equal("EngineeringPlan", structured.Value<string>("viewType"));
        }

        [Fact]
        public async Task Accepts_null_level_identity_for_level_less_view()
        {
            var payload = JObject.Parse(FullPayload);
            payload["levelName"] = null;
            payload["levelId"] = null;

            var result = await StructuredToolResultGateway.ExecuteAsync<CurrentViewInfoResult>(
                () => Task.FromResult(payload));

            Assert.False(result.IsError);
            var structured = JObject.Parse(result.StructuredContent!.Value.GetRawText());
            Assert.Equal(JTokenType.Null, structured["levelName"]!.Type);
            Assert.Equal(JTokenType.Null, structured["levelId"]!.Type);
        }

        [Theory]
        [InlineData("documentTitle")]
        [InlineData("levelName")]
        [InlineData("levelId")]
        public async Task Rejects_missing_required_contract_member(string member)
        {
            var payload = JObject.Parse(FullPayload);
            payload.Remove(member);

            var result = await StructuredToolResultGateway.ExecuteAsync<CurrentViewInfoResult>(
                () => Task.FromResult(payload));

            Assert.True(result.IsError);
            Assert.Null(result.StructuredContent);
            Assert.Equal(StructuredToolResultGateway.ContractInvalid,
                JObject.Parse(Text(result)).Value<string>("error_code"));
        }

        [Fact]
        public async Task Maps_handler_error_without_structured_content()
        {
            var result = await StructuredToolResultGateway.ExecuteAsync<CurrentViewInfoResult>(
                () => Task.FromException<JObject>(new RevitToolExecutionException(
                    GetCurrentViewErrorCodes.NoActiveView, "No active view.")));

            Assert.True(result.IsError);
            Assert.Null(result.StructuredContent);
            Assert.Equal(GetCurrentViewErrorCodes.NoActiveView,
                JObject.Parse(Text(result)).Value<string>("error_code"));
        }

        [Fact]
        public void Handler_error_codes_are_stable()
        {
            Assert.Equal("NO_DOCUMENT_OPEN", GetCurrentViewErrorCodes.NoDocumentOpen);
            Assert.Equal("NO_ACTIVE_VIEW", GetCurrentViewErrorCodes.NoActiveView);
        }

        private static string Text(ModelContextProtocol.Protocol.CallToolResult result) =>
            Assert.IsType<ModelContextProtocol.Protocol.TextContentBlock>(Assert.Single(result.Content)).Text;
    }
}
