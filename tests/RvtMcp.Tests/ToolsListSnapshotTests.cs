using System;
using System.ComponentModel;
using System.IO;
using System.Linq;
using System.Reflection;
using RvtMcp.Plugin;
using RvtMcp.Tests.Helpers;
using ModelContextProtocol.Server;
using Xunit;

namespace RvtMcp.Tests
{
    public class ToolsListSnapshotTests
    {
        private static readonly string GoldenPath = Path.Combine(
            Path.GetDirectoryName(typeof(ToolsListSnapshotTests).Assembly.Location)!,
            "..", "..", "..", "Golden", "tools-list.json");

        private static readonly string AdaptiveGoldenPath = Path.Combine(
            Path.GetDirectoryName(typeof(ToolsListSnapshotTests).Assembly.Location)!,
            "..", "..", "..", "Golden", "tools-list-adaptive-bake.json");

        private static readonly string StructuralGoldenPath = Path.Combine(
            Path.GetDirectoryName(typeof(ToolsListSnapshotTests).Assembly.Location)!,
            "..", "..", "..", "Golden", "tools-list-structural.json");

        [Fact]
        public void Tools_list_matches_golden_snapshot()
        {
            var captured = CaptureToolsList(AllToolsetsConfig(enableAdaptiveBake: false));

            var update = Environment.GetEnvironmentVariable("UPDATE_SNAPSHOTS") == "1";
            var goldenExists = File.Exists(GoldenPath);

            if (update || !goldenExists)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(GoldenPath)!);
                File.WriteAllText(GoldenPath, captured);
                if (!goldenExists)
                {
                    Console.Error.WriteLine(
                        $"[ToolsListSnapshot] Golden file bootstrapped at {GoldenPath}. " +
                        "Please commit it.");
                }
                return;
            }

            var expected = File.ReadAllText(GoldenPath);
            Assert.Equal(expected.ReplaceLineEndings("\n"), captured.ReplaceLineEndings("\n"));
        }

        [Fact]
        public void Adaptive_bake_tools_list_matches_golden_snapshot()
        {
            var captured = CaptureToolsList(new RvtMcpConfig
            {
                EnableAdaptiveBake = true,
                Toolsets = new System.Collections.Generic.List<string> { "all" }
            });

            var update = Environment.GetEnvironmentVariable("UPDATE_SNAPSHOTS") == "1";
            var goldenExists = File.Exists(AdaptiveGoldenPath);

            if (update || !goldenExists)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(AdaptiveGoldenPath)!);
                File.WriteAllText(AdaptiveGoldenPath, captured);
                if (!goldenExists)
                {
                    Console.Error.WriteLine(
                        $"[ToolsListSnapshot] Adaptive golden file bootstrapped at {AdaptiveGoldenPath}. " +
                        "Please commit it.");
                }
                return;
            }

            var expected = File.ReadAllText(AdaptiveGoldenPath);
            Assert.Equal(expected.ReplaceLineEndings("\n"), captured.ReplaceLineEndings("\n"));
        }

        [Fact]
        public void Structural_toolset_matches_golden_snapshot()
        {
            var captured = CaptureToolsList(new RvtMcpConfig
            {
                Toolsets = new System.Collections.Generic.List<string> { "structural" }
            });

            var update = Environment.GetEnvironmentVariable("UPDATE_SNAPSHOTS") == "1";
            var goldenExists = File.Exists(StructuralGoldenPath);

            if (update || !goldenExists)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(StructuralGoldenPath)!);
                File.WriteAllText(StructuralGoldenPath, captured);
                if (!goldenExists)
                {
                    Console.Error.WriteLine(
                        $"[ToolsListSnapshot] Structural golden file bootstrapped at {StructuralGoldenPath}. " +
                        "Please commit it.");
                }
                return;
            }

            var expected = File.ReadAllText(StructuralGoldenPath);
            Assert.Equal(expected.ReplaceLineEndings("\n"), captured.ReplaceLineEndings("\n"));
        }

        [Fact]
        public void Default_tools_snapshot_does_not_expose_adaptive_bake_suggestions()
        {
            var captured = CaptureToolsList(AllToolsetsConfig(enableAdaptiveBake: false));

            Assert.DoesNotContain("\"name\": \"revit_list_bake_suggestions\"", captured);
            Assert.DoesNotContain("\"name\": \"revit_accept_bake_suggestion\"", captured);
            Assert.DoesNotContain("\"name\": \"revit_dismiss_bake_suggestion\"", captured);
        }

        [Fact]
        public void Default_toolsets_expose_send_code_without_adaptive_bake()
        {
            var captured = CaptureToolsList(new RvtMcpConfig());

            Assert.Contains("\"name\": \"revit_send_code_to_revit\"", captured);
            Assert.Contains("\"name\": \"revit_list_baked_tools\"", captured);
            Assert.Contains("\"name\": \"revit_run_baked_tool\"", captured);
            Assert.DoesNotContain("\"name\": \"revit_list_bake_suggestions\"", captured);
            Assert.DoesNotContain("\"name\": \"revit_accept_bake_suggestion\"", captured);
            Assert.DoesNotContain("\"name\": \"revit_dismiss_bake_suggestion\"", captured);
        }

        [Fact]
        public void Adaptive_bake_snapshot_exposes_exactly_three_suggestion_handlers()
        {
            var captured = CaptureToolsList(new RvtMcpConfig
            {
                EnableAdaptiveBake = true,
                Toolsets = new System.Collections.Generic.List<string> { "all" }
            });

            Assert.Contains("\"name\": \"revit_list_bake_suggestions\"", captured);
            Assert.Contains("\"name\": \"revit_accept_bake_suggestion\"", captured);
            Assert.Contains("\"name\": \"revit_dismiss_bake_suggestion\"", captured);
            Assert.Equal(3, new[]
            {
                "\"name\": \"revit_list_bake_suggestions\"",
                "\"name\": \"revit_accept_bake_suggestion\"",
                "\"name\": \"revit_dismiss_bake_suggestion\""
            }.Count(captured.Contains));
            Assert.DoesNotContain("\"name\": \"revit_bake_tool\"", captured);
        }

        [Fact]
        public void Generated_tools_snapshot_does_not_include_removed_bake_tool()
        {
            var captured = CaptureToolsList(AllToolsetsConfig(enableAdaptiveBake: false));

            Assert.DoesNotContain("\"name\": \"revit_bake_tool\"", captured);
        }

        [Fact]
        public void Documents_toolset_exposes_lifecycle_and_job_tools()
        {
            var captured = CaptureToolsList(new RvtMcpConfig
            {
                Toolsets = new System.Collections.Generic.List<string> { "documents" }
            });
            var expected = new[]
            {
                "revit_list_documents", "revit_activate_document", "revit_create_project",
                "revit_open_document", "revit_save_document", "revit_close_document",
                "revit_start_file_job", "revit_start_file_batch", "revit_get_file_job",
                "revit_set_file_job_workers", "revit_extend_file_job_watchdog",
                "revit_cancel_file_job"
            };
            foreach (var name in expected) Assert.Contains($"\"name\": \"{name}\"", captured);
            Assert.Contains("\"tool_count\": 12", captured);
        }

        [Fact]
        public void Read_only_documents_toolset_exposes_only_list()
        {
            var captured = CaptureToolsList(new RvtMcpConfig
            {
                ReadOnly = true,
                Toolsets = new System.Collections.Generic.List<string> { "documents" }
            });
            Assert.Contains("\"tool_count\": 2", captured);
            Assert.Contains("\"name\": \"revit_list_documents\"", captured);
            Assert.Contains("\"name\": \"revit_get_file_job\"", captured);
            Assert.DoesNotContain("\"name\": \"revit_open_document\"", captured);
            Assert.DoesNotContain("\"name\": \"revit_save_document\"", captured);
            Assert.DoesNotContain("\"name\": \"revit_close_document\"", captured);
        }

        [Theory]
        [InlineData("CreateProject")]
        [InlineData("SaveDocument")]
        [InlineData("CloseDocument")]
        [InlineData("ExtendFileJobWatchdog")]
        public void File_replacing_or_closing_document_tools_are_destructive(string methodName)
        {
            var method = typeof(RvtMcp.Server.DocumentWriteTools).GetMethod(methodName)!;
            var attribute = method.GetCustomAttribute<McpServerToolAttribute>()!;
            Assert.True(attribute.Destructive);
        }

        private static string CaptureToolsList(RvtMcpConfig config)
        {
            // ToolsetFilter is a public type in Server — gives a stable handle to the
            // Server assembly without forcing `Program` to become public.
            var serverAssembly = typeof(RvtMcp.Server.ToolsetFilter).Assembly;
            var programType = serverAssembly.GetType("RvtMcp.Server.Program")!;
            var resolveToolTypes = programType.GetMethod("ResolveRegisteredToolTypes", BindingFlags.NonPublic | BindingFlags.Static)!;
            var enabled = RvtMcp.Server.ToolsetFilter.Resolve(config);

            var toolClasses = ((Type[])resolveToolTypes.Invoke(null, new object[] { enabled, config })!)
                .OrderBy(t => t.Name, StringComparer.Ordinal)
                .ToArray();

            var tools = toolClasses
                .SelectMany(cls => cls.GetMethods(BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance)
                    .Where(m => m.GetCustomAttribute<McpServerToolAttribute>() != null))
                .Select(ToToolMetadata)
                .ToArray();

            return SnapshotSerializer.Serialize(tools.Length, tools);
        }

        private static RvtMcpConfig AllToolsetsConfig(bool enableAdaptiveBake)
        {
            return new RvtMcpConfig
            {
                EnableAdaptiveBake = enableAdaptiveBake,
                Toolsets = new System.Collections.Generic.List<string> { "all" }
            };
        }

        private static object ToToolMetadata(MethodInfo method)
        {
            var toolAttr = method.GetCustomAttribute<McpServerToolAttribute>()!;
            var descAttr = method.GetCustomAttribute<DescriptionAttribute>();
            var description = descAttr?.Description ?? string.Empty;
            var name = toolAttr.Name ?? ToSnakeCase(method.Name);

            var parameters = method.GetParameters()
                .Select(p => new
                {
                    name = p.Name,
                    type = p.ParameterType.Name,
                    required = !p.HasDefaultValue,
                    description = p.GetCustomAttribute<DescriptionAttribute>()?.Description ?? string.Empty
                })
                .ToArray();

            return new
            {
                name,
                description_hash = SnapshotSerializer.HashDescription(description),
                inputSchema = new
                {
                    type = "object",
                    properties = parameters.ToDictionary(p => p.name!, p => new { type = p.type, description = p.description }),
                    required = parameters.Where(p => p.required).Select(p => p.name).ToArray()
                }
            };
        }

        private static string ToSnakeCase(string pascal)
        {
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < pascal.Length; i++)
            {
                if (i > 0 && char.IsUpper(pascal[i])) sb.Append('_');
                sb.Append(char.ToLowerInvariant(pascal[i]));
            }
            return sb.ToString();
        }
    }
}
