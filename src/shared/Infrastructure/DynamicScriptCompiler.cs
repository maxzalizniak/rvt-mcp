using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace RvtMcp.Plugin
{
    public sealed class DynamicScriptCompileResult
    {
        public bool Success { get; set; }
        public string Source { get; set; }
        public string Error { get; set; }
        public string[] Diagnostics { get; set; } = new string[0];
        public byte[] AssemblyBytes { get; set; }
    }

    /// <summary>
    /// Single compiler path shared by live send_code execution and file-job preflight.
    /// Preflight compiles without loading or executing the generated assembly.
    /// </summary>
    public static class DynamicScriptCompiler
    {
        public static DynamicScriptCompileResult Compile(string code)
        {
            if (string.IsNullOrWhiteSpace(code))
                return Failure("code parameter is required.");

            var source = Wrap(code);
            try
            {
                var syntaxTree = CSharpSyntaxTree.ParseText(source);
                var references = AppDomain.CurrentDomain.GetAssemblies()
                    .Where(assembly => !assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location))
                    .GroupBy(assembly => assembly.GetName().Name)
                    .Select(group => group.OrderByDescending(assembly => assembly.GetName().Version).First())
                    .Select(assembly => MetadataReference.CreateFromFile(assembly.Location))
                    .Cast<MetadataReference>()
                    .ToArray();
                var compilation = CSharpCompilation.Create(
                    "McpDynamic_" + Guid.NewGuid().ToString("N").Substring(0, 8),
                    new[] { syntaxTree },
                    references,
                    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
                using (var stream = new MemoryStream())
                {
                    var emit = compilation.Emit(stream);
                    if (!emit.Success)
                    {
                        var diagnostics = emit.Diagnostics
                            .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error)
                            .Select(diagnostic => diagnostic.ToString())
                            .Take(5)
                            .ToArray();
                        return new DynamicScriptCompileResult
                        {
                            Success = false,
                            Source = source,
                            Error = "Compilation failed:\n" + string.Join("\n", diagnostics),
                            Diagnostics = diagnostics
                        };
                    }
                    return new DynamicScriptCompileResult
                    {
                        Success = true,
                        Source = source,
                        AssemblyBytes = stream.ToArray()
                    };
                }
            }
            catch (Exception exception)
            {
                return Failure("Compilation error: " + exception.Message, source, exception.GetType().Name + ": " + exception.Message);
            }
        }

        public static MethodInfo LoadRunMethod(DynamicScriptCompileResult compilation)
        {
            if (compilation == null || !compilation.Success || compilation.AssemblyBytes == null)
                throw new InvalidOperationException(compilation?.Error ?? "Dynamic script compilation failed.");
            var assembly = Assembly.Load(compilation.AssemblyBytes);
            var type = assembly.GetType("McpDynamicScript");
            if (type == null)
                throw new InvalidOperationException("Class 'McpDynamicScript' not found. Ensure your code defines this class with a static Run(UIApplication) method.");
            return type.GetMethod("Run", BindingFlags.Public | BindingFlags.Static)
                   ?? throw new InvalidOperationException("Method 'Run(UIApplication)' not found in McpDynamicScript.");
        }

        private static string Wrap(string code)
        {
            if (code.Contains("class ")) return code;
            return @"
using System;
using System.Linq;
using System.Collections.Generic;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using RvtMcp.Plugin;

public class McpDynamicScript
{
    public static object Run(UIApplication app)
    {
        var uidoc = app.ActiveUIDocument;
        var doc = RevitCommandContext.ResolveDocument(app);
        " + code + @"
    }
}";
        }

        private static DynamicScriptCompileResult Failure(string error, string source = null, params string[] diagnostics) =>
            new DynamicScriptCompileResult
            {
                Success = false,
                Source = source,
                Error = error,
                Diagnostics = diagnostics == null || diagnostics.Length == 0 ? new[] { error } : diagnostics
            };
    }
}
