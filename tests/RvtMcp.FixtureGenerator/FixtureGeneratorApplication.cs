using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace RvtMcp.FixtureGenerator
{
    public sealed class FixtureGeneratorApplication : IExternalApplication
    {
        private UIControlledApplication _controlled;
        private bool _handled;

        public Result OnStartup(UIControlledApplication application)
        {
            _controlled = application;
            application.Idling += OnIdling;
            return Result.Succeeded;
        }

        public Result OnShutdown(UIControlledApplication application)
        {
            application.Idling -= OnIdling;
            return Result.Succeeded;
        }

        private void OnIdling(object sender, IdlingEventArgs args)
        {
            if (_handled) return;
            _handled = true;
            _controlled.Idling -= OnIdling;
            var uiApplication = sender as UIApplication;
            if (uiApplication == null) return;
            Process(uiApplication);
            uiApplication.PostCommand(RevitCommandId.LookupPostableCommandId(PostableCommand.ExitRevit));
        }

        private static void Process(UIApplication uiApplication)
        {
            var requestPath = Environment.GetEnvironmentVariable("RVT_MCP_FIXTURE_REQUEST");
            if (string.IsNullOrWhiteSpace(requestPath) || !File.Exists(requestPath)) return;
            var request = JsonConvert.DeserializeObject<GeneratorRequest>(File.ReadAllText(requestPath));
            var items = new JArray();
            var overallSuccess = true;
            Directory.CreateDirectory(Path.GetDirectoryName(request.ResultPath));
            try
            {
                foreach (var recipePath in request.RecipePaths)
                {
                    try
                    {
                        var recipe = JObject.Parse(File.ReadAllText(recipePath));
                        items.Add(BuildFixture(uiApplication, request, recipe));
                    }
                    catch (Exception exception)
                    {
                        overallSuccess = false;
                        items.Add(new JObject
                        {
                            ["recipe_path"] = recipePath,
                            ["success"] = false,
                            ["error_code"] = "FIXTURE_GENERATION_FAILED",
                            ["error"] = exception.ToString()
                        });
                        Log(request, "ERROR " + recipePath + " " + exception);
                    }
                }
            }
            catch (Exception exception)
            {
                overallSuccess = false;
                Log(request, "FATAL " + exception);
            }
            finally
            {
                WriteJson(request.ResultPath, new JObject
                {
                    ["schema_version"] = 1,
                    ["request_id"] = request.RequestId,
                    ["success"] = overallSuccess,
                    ["finished_utc"] = DateTime.UtcNow,
                    ["items"] = items
                });
            }
        }

        private static JObject BuildFixture(UIApplication uiApplication, GeneratorRequest request, JObject recipe)
        {
            var fixtureId = recipe.Value<string>("id") ?? throw new InvalidDataException("Recipe id is required.");
            var kind = recipe.Value<string>("kind");
            if (!string.Equals(kind, "generated", StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Only generated recipes can be built by the fixture generator.");
            var builder = (JObject)recipe["builder"];
            var documentKind = builder?.Value<string>("document_kind") ?? "project";
            var application = uiApplication.Application;
            var locale = application.Language.ToString();
            var build = application.VersionBuild;
            var cacheKey = CacheKey(recipe, request.RevitYear, build, locale, request.BuilderVersion);
            var targetDirectory = Path.Combine(request.OutputDirectory, fixtureId, request.RevitYear.ToString(), cacheKey);
            Directory.CreateDirectory(targetDirectory);
            var defaultName = string.Equals(documentKind, "family", StringComparison.OrdinalIgnoreCase)
                ? fixtureId + ".rfa"
                : fixtureId + ".rvt";
            var fileName = builder?.Value<string>("file_name") ?? defaultName;
            var modelPath = Path.Combine(targetDirectory, fileName);
            var manifestPath = Path.Combine(targetDirectory, "manifest.json");

            Document document = null;
            Document reopened = null;
            try
            {
                document = string.Equals(documentKind, "family", StringComparison.OrdinalIgnoreCase)
                    ? application.NewFamilyDocument(ResolveFamilyTemplate(builder, request.RevitYear))
                    : application.NewProjectDocument(string.Equals(recipe.Value<string>("unit_system"), "imperial", StringComparison.OrdinalIgnoreCase)
                        ? UnitSystem.Imperial
                        : UnitSystem.Metric);
                if (!document.IsFamilyDocument)
                    ConfigureProject(document, builder);
                document.SaveAs(modelPath, new SaveAsOptions { OverwriteExistingFile = true, Compact = true });
                document.Close(false);
                document = null;

                reopened = application.OpenDocumentFile(modelPath);
                var inventory = Inventory(reopened, builder);
                ValidateInventory(recipe["expected_inventory"] as JObject, inventory);
                reopened.Close(false);
                reopened = null;

                var info = new FileInfo(modelPath);
                var manifest = new JObject
                {
                    ["schema_version"] = 1,
                    ["id"] = fixtureId,
                    ["recipe_version"] = recipe.Value<int?>("recipe_version") ?? 1,
                    ["revit_year"] = request.RevitYear,
                    ["revit_build"] = build,
                    ["locale"] = locale,
                    ["builder_version"] = request.BuilderVersion,
                    ["created_utc"] = DateTime.UtcNow,
                    ["sha256"] = Sha256File(modelPath),
                    ["size"] = info.Length,
                    ["inventory"] = inventory,
                    ["dependency_hashes"] = new JObject()
                };
                WriteJson(manifestPath, manifest);
                Log(request, "PASS " + fixtureId + " " + modelPath);
                return new JObject
                {
                    ["fixture_id"] = fixtureId,
                    ["success"] = true,
                    ["model_path"] = modelPath,
                    ["manifest_path"] = manifestPath,
                    ["sha256"] = manifest["sha256"],
                    ["inventory"] = inventory
                };
            }
            finally
            {
                if (reopened != null) { try { reopened.Close(false); } catch { } }
                if (document != null) { try { document.Close(false); } catch { } }
            }
        }

        private static void ConfigureProject(Document document, JObject builder)
        {
            var requestedLevels = builder?["levels"] as JArray;
            if (requestedLevels == null || requestedLevels.Count == 0) return;
            using (var transaction = new Transaction(document, "Create rvt-mcp fixture"))
            {
                transaction.Start();
                var levels = new FilteredElementCollector(document).OfClass(typeof(Level)).Cast<Level>()
                    .OrderBy(level => level.Elevation).ToList();
                for (var index = 0; index < requestedLevels.Count; index++)
                {
                    var definition = (JObject)requestedLevels[index];
                    var elevation = (definition.Value<double?>("elevation_mm") ?? 0) / 304.8;
                    var level = index < levels.Count ? levels[index] : Level.Create(document, elevation);
                    level.Elevation = elevation;
                    level.Name = definition.Value<string>("name") ?? "Harness Level " + index;
                }
                var desiredViewNames = new HashSet<string>(
                    (builder?["views"] as JArray ?? new JArray()).Select(view => view.Value<string>("name")).Where(name => !string.IsNullOrWhiteSpace(name)),
                    StringComparer.OrdinalIgnoreCase);
                var existingViews = new FilteredElementCollector(document).OfClass(typeof(View)).Cast<View>().Where(view => !view.IsTemplate).ToList();
                var planName = desiredViewNames.FirstOrDefault(name => name.IndexOf("Plan", StringComparison.OrdinalIgnoreCase) >= 0);
                if (planName != null)
                {
                    var plan = existingViews.OfType<ViewPlan>().FirstOrDefault();
                    if (plan != null) plan.Name = planName;
                }
                var threeDName = desiredViewNames.FirstOrDefault(name => name.IndexOf("3D", StringComparison.OrdinalIgnoreCase) >= 0);
                if (threeDName != null)
                {
                    var threeD = existingViews.OfType<View3D>().FirstOrDefault(view => !view.IsTemplate);
                    if (threeD == null)
                    {
                        var viewType = new FilteredElementCollector(document).OfClass(typeof(ViewFamilyType)).Cast<ViewFamilyType>()
                            .First(type => type.ViewFamily == ViewFamily.ThreeDimensional);
                        threeD = View3D.CreateIsometric(document, viewType.Id);
                    }
                    threeD.Name = threeDName;
                }
                transaction.Commit();
            }
        }

        private static JObject Inventory(Document document, JObject builder)
        {
            var levels = new FilteredElementCollector(document).OfClass(typeof(Level)).Cast<Level>().ToArray();
            var views = new FilteredElementCollector(document).OfClass(typeof(View)).Cast<View>()
                .Where(view => !view.IsTemplate).Select(view => view.Name).OrderBy(name => name).ToArray();
            return new JObject
            {
                ["document_kind"] = document.IsFamilyDocument ? "family" : "project",
                ["levels"] = levels.Length,
                ["level_names"] = new JArray(levels.Select(level => level.Name)),
                ["named_views"] = new JArray(views)
            };
        }

        private static void ValidateInventory(JObject expected, JObject actual)
        {
            if (expected == null) return;
            var kind = expected.Value<string>("document_kind");
            if (kind != null && !string.Equals(kind, actual.Value<string>("document_kind"), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("Fixture document kind does not match expected inventory.");
            var levels = expected.Value<int?>("levels");
            if (levels.HasValue && actual.Value<int>("levels") != levels.Value)
                throw new InvalidDataException("Fixture level count does not match expected inventory.");
            var minimum = expected.Value<int?>("levels_min");
            if (minimum.HasValue && actual.Value<int>("levels") < minimum.Value)
                throw new InvalidDataException("Fixture has fewer levels than expected.");
            var names = expected["named_views"] as JArray;
            if (names != null)
            {
                var actualNames = new HashSet<string>(((JArray)actual["named_views"]).Values<string>(), StringComparer.OrdinalIgnoreCase);
                foreach (var name in names.Values<string>())
                    if (!actualNames.Contains(name))
                        throw new InvalidDataException("Expected view was not found after reopen: " + name);
            }
        }

        private static string ResolveFamilyTemplate(JObject builder, int year)
        {
            var explicitPath = builder?.Value<string>("template_path");
            if (!string.IsNullOrWhiteSpace(explicitPath) && File.Exists(explicitPath)) return explicitPath;
            var root = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "Autodesk", "RVT " + year, "Family Templates");
            if (!Directory.Exists(root)) throw new FileNotFoundException("Revit family template directory was not found.", root);
            var candidate = Directory.EnumerateFiles(root, "*.rft", SearchOption.AllDirectories)
                .FirstOrDefault(path =>
                    Path.GetFileName(path).IndexOf("Generic Model", StringComparison.OrdinalIgnoreCase) >= 0);
            if (candidate == null)
                throw new FileNotFoundException("A Generic Model family template was not found. Set builder.template_path explicitly.");
            return candidate;
        }

        private static string CacheKey(JObject recipe, int year, string build, string locale, string builderVersion)
        {
            return Sha256Text(Canonical(new JObject
            {
                ["recipe"] = recipe.DeepClone(),
                ["revit_year"] = year,
                ["revit_build"] = build,
                ["locale"] = locale,
                ["builder_version"] = builderVersion,
                ["dependency_hashes"] = new JObject()
            }).ToString(Formatting.None));
        }

        private static JToken Canonical(JToken token)
        {
            var obj = token as JObject;
            if (obj != null)
            {
                var result = new JObject();
                foreach (var property in obj.Properties().OrderBy(property => property.Name, StringComparer.Ordinal))
                    result[property.Name] = Canonical(property.Value);
                return result;
            }
            var array = token as JArray;
            return array == null ? token.DeepClone() : new JArray(array.Select(Canonical));
        }

        private static string Sha256File(string path)
        {
            using (var algorithm = SHA256.Create())
            using (var stream = File.OpenRead(path))
                return Hex(algorithm.ComputeHash(stream));
        }

        private static string Sha256Text(string value)
        {
            using (var algorithm = SHA256.Create())
                return Hex(algorithm.ComputeHash(Encoding.UTF8.GetBytes(value)));
        }

        private static string Hex(byte[] bytes) =>
            string.Concat(bytes.Select(value => value.ToString("x2")));

        private static void WriteJson(string path, JToken token)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, token.ToString(Formatting.Indented), new UTF8Encoding(false));
        }

        private static void Log(GeneratorRequest request, string message)
        {
            if (string.IsNullOrWhiteSpace(request.LogPath)) return;
            Directory.CreateDirectory(Path.GetDirectoryName(request.LogPath));
            File.AppendAllText(request.LogPath, DateTime.UtcNow.ToString("o") + " " + message + Environment.NewLine);
        }
    }
}
