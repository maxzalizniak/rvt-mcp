using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;
using RvtMcp.Server;

var builder = Host.CreateApplicationBuilder();
builder.Logging.ClearProviders();
builder.Services
    .AddMcpServer(options => options.ServerInfo = new ModelContextProtocol.Protocol.Implementation
    {
        Name = "rvt-mcp-structured-protocol-fixture",
        Version = "1.0.0"
    })
    .WithStdioServerTransport()
    .WithTools(new[]
    {
        StructuredToolAdapter.Create<SyntheticResult>(
            (Func<string, Task<ModelContextProtocol.Protocol.CallToolResult>>)Run,
            new McpServerToolCreateOptions
            {
                Name = "synthetic_structured_result",
                Description = "Synthetic structured-result contract fixture.",
                ReadOnly = true,
                Idempotent = true
            })
    });

await builder.Build().RunAsync();

static Task<ModelContextProtocol.Protocol.CallToolResult> Run(string mode = "success") =>
    StructuredToolResultGateway.ExecuteAsync<SyntheticResult>(() => mode switch
    {
        "success" => Task.FromResult(JObject.Parse("{\"value\":\"ready\",\"optional_note\":null}")),
        "plugin_error" => Task.FromException<JObject>(
            new RevitToolExecutionException("SYNTHETIC_PLUGIN_FAILURE", "Synthetic plugin failure.")),
        _ => Task.FromException<JObject>(new InvalidOperationException("Synthetic tool failure."))
    });

internal sealed record SyntheticResult(
    [property: JsonProperty("value", Required = Required.Always)]
    [property: System.Text.Json.Serialization.JsonPropertyName("value")]
    string Value,
    [property: JsonProperty("optional_note")]
    [property: System.Text.Json.Serialization.JsonPropertyName("optional_note")]
    string? OptionalNote);
