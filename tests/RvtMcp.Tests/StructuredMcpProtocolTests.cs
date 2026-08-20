#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using ModelContextProtocol.Client;
using ModelContextProtocol.Protocol;
using Newtonsoft.Json.Linq;
using RvtMcp.Server;
using Xunit;

namespace RvtMcp.Tests
{
    public class StructuredMcpProtocolTests
    {
        [Fact]
        public async Task Synthetic_stdio_tool_obeys_structured_result_protocol_contract()
        {
            await using var client = await StartFixtureAsync();
            var tool = Assert.Single(await client.ListToolsAsync(), item => item.Name == "synthetic_structured_result");
            var schema = JObject.Parse(tool.ProtocolTool.OutputSchema!.Value.GetRawText());
            Assert.True(JToken.DeepEquals(JObject.Parse(
                "{\"type\":\"object\",\"properties\":{\"value\":{\"type\":\"string\"},\"optional_note\":{\"type\":[\"string\",\"null\"]}},\"required\":[\"value\",\"optional_note\"]}"),
                schema), schema.ToString());

            var success = await client.CallToolAsync(tool.Name, new Dictionary<string, object?> { ["mode"] = "success" });
            Assert.False(success.IsError);
            Assert.NotNull(success.StructuredContent);
            AssertJsonEquivalent(Text(success), success.StructuredContent!.Value.GetRawText());

            var failure = await client.CallToolAsync(tool.Name, new Dictionary<string, object?> { ["mode"] = "plugin_error" });
            Assert.True(failure.IsError);
            Assert.Null(failure.StructuredContent);
            var error = JObject.Parse(Text(failure));
            Assert.Equal("SYNTHETIC_PLUGIN_FAILURE", error.Value<string>("error_code"));
            Assert.Equal(new[] { "error_code", "message" }, error.Properties().Select(p => p.Name));
        }

        [Fact]
        public async Task Current_view_tool_exposes_exact_schema_and_consistent_success_and_failure_results()
        {
            await using var client = await StartFixtureAsync();
            var tool = Assert.Single(await client.ListToolsAsync(), item => item.Name == CurrentViewTools.ToolName);

            Assert.Equal(CurrentViewTools.ToolTitle, tool.ProtocolTool.Title);
            Assert.Equal(CurrentViewTools.ToolDescription, tool.Description);
            Assert.True(tool.ProtocolTool.Annotations?.ReadOnlyHint);
            Assert.True(tool.ProtocolTool.Annotations?.IdempotentHint);
            Assert.False(tool.ProtocolTool.Annotations?.OpenWorldHint);

            var inputSchema = JObject.Parse(tool.ProtocolTool.InputSchema.GetRawText());
            Assert.True(JToken.DeepEquals(JObject.Parse("{\"type\":\"object\",\"properties\":{}}"), inputSchema), inputSchema.ToString());

            var outputSchema = JObject.Parse(tool.ProtocolTool.OutputSchema!.Value.GetRawText());
            Assert.True(JToken.DeepEquals(ExpectedCurrentViewSchema(), outputSchema), outputSchema.ToString());

            var success = await client.CallToolAsync(tool.Name, new Dictionary<string, object?>());
            Assert.False(success.IsError);
            Assert.NotNull(success.StructuredContent);
            AssertJsonEquivalent(Text(success), success.StructuredContent!.Value.GetRawText());
            Assert.Equal(ExpectedCurrentViewSchema()["properties"]!.Children<JProperty>().Select(p => p.Name),
                JObject.Parse(Text(success)).Properties().Select(p => p.Name));

            var failure = await client.CallToolAsync(tool.Name, new Dictionary<string, object?>());
            Assert.True(failure.IsError);
            Assert.Null(failure.StructuredContent);
            var error = JObject.Parse(Text(failure));
            Assert.Equal("NO_DOCUMENT_OPEN", error.Value<string>("error_code"));
            Assert.Equal("No document is open.", error.Value<string>("message"));
            Assert.Equal(new[] { "error_code", "message" }, error.Properties().Select(p => p.Name));
        }

        private static async Task<McpClient> StartFixtureAsync()
        {
            var configuration = AppContext.BaseDirectory.Contains($"{Path.DirectorySeparatorChar}Release{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                ? "Release"
                : "Debug";
            var testsDirectory = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", ".."));
            var fixture = Path.Combine(testsDirectory, "RvtMcp.StructuredProtocolFixture", "bin", configuration, "net8.0", "RvtMcp.StructuredProtocolFixture.dll");
            Assert.True(File.Exists(fixture), $"Protocol fixture was not built: {fixture}");
            var transport = new StdioClientTransport(new StdioClientTransportOptions
            {
                Name = "structured-result-tests",
                Command = "dotnet",
                Arguments = new[] { fixture },
                WorkingDirectory = testsDirectory
            });
            return await McpClient.CreateAsync(transport);
        }

        private static string Text(CallToolResult result) =>
            Assert.IsType<TextContentBlock>(Assert.Single(result.Content)).Text;

        private static void AssertJsonEquivalent(string left, string right) =>
            Assert.True(JToken.DeepEquals(JToken.Parse(left), JToken.Parse(right)), $"{left} != {right}");

        internal static JObject ExpectedCurrentViewSchema() => JObject.Parse(
            "{\"type\":\"object\",\"properties\":{" +
            "\"viewId\":{\"type\":\"integer\"}," +
            "\"viewUniqueId\":{\"type\":\"string\"}," +
            "\"viewName\":{\"type\":\"string\"}," +
            "\"viewType\":{\"type\":\"string\"}," +
            "\"levelName\":{\"type\":[\"string\",\"null\"]}," +
            "\"levelId\":{\"type\":[\"integer\",\"null\"]}," +
            "\"scale\":{\"type\":\"integer\"}," +
            "\"detailLevel\":{\"type\":\"string\"}," +
            "\"displayStyle\":{\"type\":\"string\"}," +
            "\"documentTitle\":{\"type\":\"string\"}}," +
            "\"required\":[\"viewId\",\"viewUniqueId\",\"viewName\",\"viewType\",\"levelName\",\"levelId\",\"scale\",\"detailLevel\",\"displayStyle\",\"documentTitle\"]}");
    }
}
