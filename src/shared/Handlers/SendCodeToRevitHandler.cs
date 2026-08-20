using System;
using System.Reflection;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public class SendCodeToRevitHandler : IRevitCommand, IRevitCommandCapabilities
    {
        public string Name => "send_code_to_revit";
        public string Description => "Send C# code to Revit to compile and execute dynamically";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""code"":{""type"":""string"",""description"":""C# code to compile and execute in Revit""}},""required"":[""code""]}";
        public RevitCommandDocumentMode DocumentMode => RevitCommandDocumentMode.Either;

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var request = JObject.Parse(paramsJson);
            var code = request.Value<string>("code");

            if (string.IsNullOrWhiteSpace(code))
                return Fail("code parameter is required.");

            try
            {
                var compilation = DynamicScriptCompiler.Compile(code);
                if (!compilation.Success)
                {
                    return Fail(compilation.Error);
                }
                var method = DynamicScriptCompiler.LoadRunMethod(compilation);
                var output = method.Invoke(null, new object[] { app });
                // Live wire returns raw output so the agent can read structured JSON.
                return CommandResult.Ok(new { executed = true, result = output });
            }
            catch (TargetInvocationException ex)
            {
                return Fail($"Runtime error: {ex.InnerException?.Message ?? ex.Message}");
            }
            catch (Exception ex)
            {
                return Fail($"Error: {ex.Message}");
            }
        }

        private static CommandResult Fail(string error)
        {
            return CommandResult.Fail(McpResponsePrivacy.RedactErrorForResponse(error));
        }
    }
}
