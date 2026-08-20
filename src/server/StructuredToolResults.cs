#nullable enable
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Threading.Tasks;
using ModelContextProtocol.Protocol;
using ModelContextProtocol.Server;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Server
{
    internal sealed class RevitTargetUnavailableException : InvalidOperationException
    {
        internal RevitTargetUnavailableException(string message) : base(message) { }
    }

    internal sealed class RevitToolExecutionException : InvalidOperationException
    {
        internal RevitToolExecutionException(string? errorCode, string message) : base(message)
        {
            ErrorCode = string.IsNullOrWhiteSpace(errorCode) ? null : errorCode;
        }

        internal string? ErrorCode { get; }
    }

    /// <summary>
    /// Converts the Revit JSON boundary into a typed MCP result. The same canonical JSON
    /// is used for structuredContent and the legacy text fallback.
    /// </summary>
    internal static class StructuredToolResultGateway
    {
        internal const string TargetUnavailable = "REVIT_TARGET_UNAVAILABLE";
        internal const string RequestTimeout = "REVIT_REQUEST_TIMEOUT";
        internal const string ToolFailed = "REVIT_TOOL_FAILED";
        internal const string ContractInvalid = "REVIT_RESPONSE_CONTRACT_INVALID";

        internal static async Task<CallToolResult> ExecuteAsync<T>(Func<Task<JObject>> send)
        {
            if (send == null) throw new ArgumentNullException(nameof(send));

            try
            {
                var payload = await send().ConfigureAwait(false);
                var dto = payload.ToObject<T>(JsonSerializer.Create(new JsonSerializerSettings
                {
                    MissingMemberHandling = MissingMemberHandling.Ignore
                }));

                ValidateNullability(dto, typeof(T), typeof(T).Name);
                var json = JsonConvert.SerializeObject(dto, Formatting.None);
                return Success(json);
            }
            catch (RevitToolExecutionException ex)
            {
                return Error(ex.ErrorCode ?? ToolFailed, ex.Message);
            }
            catch (RevitTargetUnavailableException ex)
            {
                return Error(TargetUnavailable, ex.Message);
            }
            catch (TimeoutException ex)
            {
                return Error(RequestTimeout, ex.Message);
            }
            catch (JsonException)
            {
                return Error(ContractInvalid, "Revit response does not match the expected tool contract.");
            }
            catch (StructuredContractException)
            {
                return Error(ContractInvalid, "Revit response does not match the expected tool contract.");
            }
            catch (Exception ex)
            {
                return Error(ToolFailed, ex.Message);
            }
        }

        private static CallToolResult Success(string json)
        {
            using var document = System.Text.Json.JsonDocument.Parse(json);
            return new CallToolResult
            {
                Content = new List<ContentBlock> { new TextContentBlock { Text = json } },
                StructuredContent = document.RootElement.Clone(),
                IsError = false
            };
        }

        private static CallToolResult Error(string errorCode, string message)
        {
            var json = new JObject
            {
                ["error_code"] = errorCode,
                ["message"] = message
            }.ToString(Formatting.None);

            return new CallToolResult
            {
                Content = new List<ContentBlock> { new TextContentBlock { Text = json } },
                StructuredContent = null,
                IsError = true
            };
        }

        private static void ValidateNullability(object? value, Type declaredType, string path)
        {
            if (value == null) throw new StructuredContractException(path);
            if (declaredType == typeof(string) || declaredType.IsValueType) return;

            var context = new NullabilityInfoContext();
            foreach (var property in declaredType.GetProperties(BindingFlags.Instance | BindingFlags.Public))
            {
                if (!property.CanRead || property.GetIndexParameters().Length != 0) continue;
                var propertyValue = property.GetValue(value);
                var nullability = context.Create(property);
                if (propertyValue == null && nullability.ReadState == NullabilityState.NotNull)
                    throw new StructuredContractException(path + "." + property.Name);
            }
        }

        private sealed class StructuredContractException : Exception
        {
            internal StructuredContractException(string path) : base(path) { }
        }
    }

    /// <summary>
    /// ModelContextProtocol 1.1.0 derives outputSchema from CallToolResult when a tool
    /// needs explicit success/error control. Build the schema from T instead, then keep
    /// the SDK-created tool for invocation and input binding.
    /// </summary>
    internal static class StructuredToolAdapter
    {
        internal static McpServerTool Create<T>(Delegate handler, McpServerToolCreateOptions? options = null)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            options ??= new McpServerToolCreateOptions();
            options.UseStructuredContent = true;

            var tool = McpServerTool.Create(handler, options);
            var schemaProbe = McpServerTool.Create(
                (Func<T?>)(() => default),
                new McpServerToolCreateOptions
                {
                    Name = options.Name,
                    UseStructuredContent = true,
                    SerializerOptions = options.SerializerOptions,
                    SchemaCreateOptions = options.SchemaCreateOptions
                });

            tool.ProtocolTool.OutputSchema = schemaProbe.ProtocolTool.OutputSchema?.Clone();
            return tool;
        }
    }
}
