#nullable enable
using System;
using System.Linq;
using System.Threading.Tasks;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Server;
using Xunit;

namespace RvtMcp.Tests
{
    public class StructuredToolResultsTests
    {
        [Fact]
        public async Task Deserializes_typed_dto_and_keeps_nullable_member()
        {
            var result = await StructuredToolResultGateway.ExecuteAsync<SyntheticDto>(
                () => Task.FromResult(JObject.Parse("{\"value\":\"ready\",\"optional_note\":null}")));

            Assert.False(result.IsError);
            Assert.Equal("ready", result.StructuredContent?.GetProperty("value").GetString());
            Assert.Equal(System.Text.Json.JsonValueKind.Null,
                result.StructuredContent?.GetProperty("optional_note").ValueKind);
            AssertJsonEquivalent(Text(result), result.StructuredContent!.Value.GetRawText());
        }

        [Fact]
        public async Task Rejects_null_for_non_nullable_member()
        {
            var result = await StructuredToolResultGateway.ExecuteAsync<SyntheticDto>(
                () => Task.FromResult(JObject.Parse("{\"value\":null}")));

            AssertError(result, StructuredToolResultGateway.ContractInvalid);
        }

        [Fact]
        public async Task Preserves_plugin_error_code_without_structured_content()
        {
            var result = await StructuredToolResultGateway.ExecuteAsync<SyntheticDto>(
                () => Task.FromException<JObject>(new RevitToolExecutionException("PLUGIN_RULE_DENIED", "Denied by plugin.")));

            AssertError(result, "PLUGIN_RULE_DENIED");
            Assert.Equal("Denied by plugin.", JObject.Parse(Text(result)).Value<string>("message"));
        }

        [Theory]
        [InlineData("target", StructuredToolResultGateway.TargetUnavailable)]
        [InlineData("timeout", StructuredToolResultGateway.RequestTimeout)]
        [InlineData("tool", StructuredToolResultGateway.ToolFailed)]
        public async Task Maps_fallback_error_codes(string failure, string expected)
        {
            Exception exception = failure switch
            {
                "target" => new RevitTargetUnavailableException("No target."),
                "timeout" => new TimeoutException("Timed out."),
                _ => new InvalidOperationException("Failed.")
            };
            var result = await StructuredToolResultGateway.ExecuteAsync<SyntheticDto>(
                () => Task.FromException<JObject>(exception));

            AssertError(result, expected);
        }

        [Fact]
        public async Task Maps_invalid_json_shape_to_contract_error()
        {
            var result = await StructuredToolResultGateway.ExecuteAsync<SyntheticDto>(
                () => Task.FromResult(JObject.Parse("{\"value\":{\"nested\":42}}")));

            AssertError(result, StructuredToolResultGateway.ContractInvalid);
        }

        [Fact]
        public void Adapter_replaces_sdk_CallToolResult_schema_with_exact_dto_schema()
        {
            Func<Task<CallToolResult>> handler = () => Task.FromResult(new CallToolResult());
            var direct = McpServerTool.Create(handler, new McpServerToolCreateOptions
            {
                Name = "direct",
                UseStructuredContent = true
            });
            var adapted = StructuredToolAdapter.Create<SyntheticDto>(handler, new McpServerToolCreateOptions
            {
                Name = "adapted"
            });

            var directSchema = direct.ProtocolTool.OutputSchema?.GetRawText() ?? "null";
            var adaptedSchema = JObject.Parse(adapted.ProtocolTool.OutputSchema!.Value.GetRawText());
            Assert.DoesNotContain("optional_note", directSchema, StringComparison.Ordinal);
            Assert.True(JToken.DeepEquals(JObject.Parse(
                "{\"type\":\"object\",\"properties\":{\"value\":{\"type\":\"string\"},\"optional_note\":{\"type\":[\"string\",\"null\"]}},\"required\":[\"value\",\"optional_note\"]}"),
                adaptedSchema), adaptedSchema.ToString(Formatting.None));
        }

        private static void AssertError(CallToolResult result, string expectedCode)
        {
            Assert.True(result.IsError);
            Assert.Null(result.StructuredContent);
            var wire = JObject.Parse(System.Text.Json.JsonSerializer.Serialize(
                result, ModelContextProtocol.McpJsonUtilities.DefaultOptions));
            Assert.False(wire.ContainsKey("structuredContent"));
            var error = JObject.Parse(Text(result));
            Assert.Equal(new[] { "error_code", "message" }, error.Properties().Select(p => p.Name));
            Assert.Equal(expectedCode, error.Value<string>("error_code"));
        }

        private static string Text(CallToolResult result) =>
            Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

        private static void AssertJsonEquivalent(string left, string right) =>
            Assert.True(JToken.DeepEquals(JToken.Parse(left), JToken.Parse(right)), $"{left} != {right}");

        private sealed record SyntheticDto(
            [property: JsonProperty("value", Required = Required.Always)]
            [property: System.Text.Json.Serialization.JsonPropertyName("value")]
            string Value,
            [property: JsonProperty("optional_note")]
            [property: System.Text.Json.Serialization.JsonPropertyName("optional_note")]
            string? OptionalNote);
    }
}
