using System;
using System.IO;
using System.Linq;
using Autodesk.Revit.ApplicationServices;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    internal static class DocumentLifecycleRevitValidation
    {
        internal static string RejectWorkshared(string path, out string errorCode)
        {
            try
            {
                var rejection = DocumentWorksharingPolicy.GetRejection(BasicFileInfo.Extract(path).IsWorkshared);
                if (rejection != null)
                {
                    errorCode = "WORKSHARED_NOT_SUPPORTED";
                    return rejection;
                }
                errorCode = null;
                return null;
            }
            catch (Exception ex)
            {
                errorCode = "FILE_INSPECTION_FAILED";
                return "Revit could not inspect the file: " + ex.Message;
            }
        }
    }

    public sealed class ListDocumentsHandler : IRevitCommand
    {
        public string Name => "list_documents";
        public string Description => "List documents currently open in this Revit process.";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{},""additionalProperties"":false}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var active = app.ActiveUIDocument?.Document;
            var documents = app.Application.Documents.Cast<Document>().Select(document => new
            {
                title = document.Title,
                path = document.PathName,
                is_active = DocumentLifecycleCoordinator.IsSameDocument(document, active),
                is_modified = document.IsModified,
                is_read_only = document.IsReadOnly,
                is_workshared = document.IsWorkshared,
                is_family_document = document.IsFamilyDocument
            }).ToArray();
            return CommandResult.Ok(new { count = documents.Length, documents });
        }
    }

    public sealed class ActivateDocumentHandler : IRevitCommand
    {
        public string Name => "activate_document";
        public string Description => "Activate an already open local non-workshared Revit project.";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""path"":{""type"":""string""},""title"":{""type"":""string""}},""additionalProperties"":false}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var request = JObject.Parse(paramsJson);
            var path = request.Value<string>("path");
            var title = request.Value<string>("title")?.Trim();
            var hasPath = !string.IsNullOrWhiteSpace(path);
            var hasTitle = !string.IsNullOrWhiteSpace(title);

            if (hasPath == hasTitle)
                return CommandResult.Fail("Provide exactly one document identifier: path or title.", "INVALID_DOCUMENT_IDENTIFIER");

            if (hasPath)
            {
                var validation = DocumentLifecyclePathPolicy.Validate(path, ".rvt", true);
                if (!validation.IsValid) return CommandResult.Fail(validation.Error, validation.ErrorCode);
                path = validation.FullPath;
            }

            var matches = app.Application.Documents.Cast<Document>()
                .Where(document => hasPath
                    ? DocumentLifecycleCoordinator.PathsEqual(document.PathName, path)
                    : string.Equals(document.Title, title, StringComparison.OrdinalIgnoreCase))
                .ToArray();

            if (matches.Length == 0)
                return CommandResult.Fail("The requested document is not open in this Revit process.", "DOCUMENT_NOT_OPEN");
            if (matches.Length > 1)
                return CommandResult.Fail("More than one open document has that title; identify the document by path.", "DOCUMENT_TITLE_AMBIGUOUS");

            var target = matches[0];
            if (target.IsLinked)
                return CommandResult.Fail("Linked documents cannot be activated in the Revit UI.", "LINKED_DOCUMENT_NOT_SUPPORTED");
            if (target.IsFamilyDocument)
                return CommandResult.Fail("Family documents are not supported by this project tool.", "FAMILY_DOCUMENT_NOT_SUPPORTED");
            if (target.IsWorkshared)
                return CommandResult.Fail("Workshared documents are not supported in v1.", "WORKSHARED_NOT_SUPPORTED");
            if (string.IsNullOrWhiteSpace(target.PathName))
                return CommandResult.Fail("Unsaved documents cannot be activated by the lifecycle bridge in v1.", "UNSAVED_DOCUMENT_NOT_SUPPORTED");
            var targetPathValidation = DocumentLifecyclePathPolicy.Validate(target.PathName, ".rvt", true);
            if (!targetPathValidation.IsValid)
                return CommandResult.Fail(targetPathValidation.Error, targetPathValidation.ErrorCode);

            var active = app.ActiveUIDocument?.Document;
            if (DocumentLifecycleCoordinator.IsSameDocument(active, target))
                return CommandResult.Ok(new { action = "activate", already_active = true, document = DocumentLifecycleCoordinator.DocumentSnapshot(target) });

            return CommandResult.Defer(DocumentLifecycleCoordinator.QueueActivation(app, "activate", targetPathValidation.FullPath));
        }
    }

    public sealed class CreateProjectHandler : IRevitCommand
    {
        public string Name => "create_project";
        public string Description => "Create, save, and activate a local non-workshared Revit project.";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""template_path"":{""type"":""string""},""unit_system"":{""type"":""string"",""enum"": [""metric"",""imperial""]},""output_path"":{""type"":""string""},""overwrite"":{""type"":""boolean""}},""additionalProperties"":false}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            Document document = null;
            try
            {
                var request = JObject.Parse(paramsJson);
                var templatePath = request.Value<string>("template_path");
                var outputPath = request.Value<string>("output_path");
                var overwrite = request.Value<bool?>("overwrite") ?? false;
                var units = request.Value<string>("unit_system") ?? "metric";

                if (!string.IsNullOrWhiteSpace(templatePath))
                {
                    var templateValidation = DocumentLifecyclePathPolicy.Validate(templatePath, ".rte", true);
                    if (!templateValidation.IsValid)
                        return CommandResult.Fail(templateValidation.Error, templateValidation.ErrorCode);
                    templatePath = templateValidation.FullPath;
                    var templateError = DocumentLifecycleRevitValidation.RejectWorkshared(templatePath, out var templateErrorCode);
                    if (templateError != null) return CommandResult.Fail(templateError, templateErrorCode);
                }

                if (string.IsNullOrWhiteSpace(outputPath))
                {
                    var directory = Path.Combine(Path.GetTempPath(), "RvtMcp", "Tests", Guid.NewGuid().ToString("N"));
                    outputPath = Path.Combine(directory, "RvtMcp-Test.rvt");
                }

                var outputValidation = DocumentLifecyclePathPolicy.Validate(outputPath, ".rvt", false);
                if (!outputValidation.IsValid)
                    return CommandResult.Fail(outputValidation.Error, outputValidation.ErrorCode);
                outputPath = outputValidation.FullPath;
                if (File.Exists(outputPath) && !overwrite)
                    return CommandResult.Fail("The output file already exists; set overwrite=true to replace it.", "OUTPUT_EXISTS");

                var parent = Path.GetDirectoryName(outputPath);
                if (string.IsNullOrWhiteSpace(parent))
                    return CommandResult.Fail("The output directory is invalid.", "INVALID_OUTPUT_PATH");
                Directory.CreateDirectory(parent);

                document = string.IsNullOrWhiteSpace(templatePath)
                    ? app.Application.NewProjectDocument(string.Equals(units, "imperial", StringComparison.OrdinalIgnoreCase)
                        ? UnitSystem.Imperial
                        : UnitSystem.Metric)
                    : app.Application.NewProjectDocument(templatePath);

                document.SaveAs(outputPath, new SaveAsOptions { OverwriteExistingFile = overwrite, Compact = true });
                if (!document.Close(false))
                    return CommandResult.Fail("Revit did not close the background document after saving it.", "BACKGROUND_CLOSE_FAILED");
                document = null;
                return CommandResult.Defer(AttachCreatePartialResult(
                    DocumentLifecycleCoordinator.QueueActivation(app, "create", outputPath), outputPath));
            }
            catch (Exception ex)
            {
                try { document?.Close(false); } catch { }
                return CommandResult.Fail(ex.Message, "CREATE_PROJECT_FAILED");
            }
        }

        private static async System.Threading.Tasks.Task<CommandResult> AttachCreatePartialResult(
            System.Threading.Tasks.Task<CommandResult> activationTask, string outputPath)
        {
            var result = await activationTask.ConfigureAwait(false);
            if (result.Success) return result;
            result.Data = new
            {
                output_path = outputPath,
                file_created = true,
                activation_completed = false,
                operation = result.Data
            };
            return result;
        }
    }

    public sealed class OpenDocumentHandler : IRevitCommand
    {
        public string Name => "open_document";
        public string Description => "Open and activate a local non-workshared Revit project.";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""path"":{""type"":""string""}},""required"": [""path""],""additionalProperties"":false}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var path = JObject.Parse(paramsJson).Value<string>("path");
            var validation = DocumentLifecyclePathPolicy.Validate(path, ".rvt", true);
            if (!validation.IsValid) return CommandResult.Fail(validation.Error, validation.ErrorCode);
            path = validation.FullPath;
            var error = DocumentLifecycleRevitValidation.RejectWorkshared(path, out var errorCode);
            if (error != null) return CommandResult.Fail(error, errorCode);

            var active = app.ActiveUIDocument?.Document;
            if (active != null && DocumentLifecycleCoordinator.PathsEqual(active.PathName, path))
                return CommandResult.Ok(new { action = "open", already_active = true, document = DocumentLifecycleCoordinator.DocumentSnapshot(active) });

            return CommandResult.Defer(DocumentLifecycleCoordinator.QueueActivation(app, "open", path));
        }
    }

    public sealed class SaveDocumentHandler : IRevitCommand
    {
        public string Name => "save_document";
        public string Description => "Save the active local non-workshared Revit project.";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""output_path"":{""type"":""string""},""overwrite"":{""type"":""boolean""},""compact"":{""type"":""boolean""}},""additionalProperties"":false}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var document = app.ActiveUIDocument?.Document;
            if (document == null) return CommandResult.Fail("There is no active document.", "NO_ACTIVE_DOCUMENT");
            if (document.IsWorkshared) return CommandResult.Fail("Workshared documents are not supported in v1.", "WORKSHARED_NOT_SUPPORTED");
            if (document.IsFamilyDocument) return CommandResult.Fail("Family documents are not supported by this project tool.", "FAMILY_DOCUMENT_NOT_SUPPORTED");

            var request = JObject.Parse(paramsJson);
            var outputPath = request.Value<string>("output_path");
            var overwrite = request.Value<bool?>("overwrite") ?? false;
            var compact = request.Value<bool?>("compact") ?? true;
            try
            {
                string normalizedOutputPath = null;
                if (!string.IsNullOrWhiteSpace(outputPath))
                {
                    var validation = DocumentLifecyclePathPolicy.Validate(outputPath, ".rvt", false);
                    if (!validation.IsValid) return CommandResult.Fail(validation.Error, validation.ErrorCode);
                    normalizedOutputPath = validation.FullPath;
                }

                var saveMode = DocumentSavePolicy.Resolve(document.PathName, normalizedOutputPath);
                if (saveMode == DocumentSaveMode.SaveInPlace)
                {
                    if (string.IsNullOrWhiteSpace(document.PathName))
                        return CommandResult.Fail("The document has no path; provide output_path.", "OUTPUT_PATH_REQUIRED");
                    var currentValidation = DocumentLifecyclePathPolicy.Validate(document.PathName, ".rvt", false);
                    if (!currentValidation.IsValid)
                        return CommandResult.Fail(currentValidation.Error, currentValidation.ErrorCode);
                    document.Save(new SaveOptions { Compact = compact });
                }
                else
                {
                    if (File.Exists(normalizedOutputPath) && !overwrite)
                        return CommandResult.Fail("The output file already exists; set overwrite=true to replace it.", "OUTPUT_EXISTS");
                    var parent = Path.GetDirectoryName(normalizedOutputPath);
                    if (string.IsNullOrWhiteSpace(parent))
                        return CommandResult.Fail("The output directory is invalid.", "INVALID_OUTPUT_PATH");
                    Directory.CreateDirectory(parent);
                    document.SaveAs(normalizedOutputPath, new SaveAsOptions { OverwriteExistingFile = overwrite, Compact = compact });
                }
                return CommandResult.Ok(new
                {
                    action = "save",
                    document = DocumentLifecycleCoordinator.DocumentSnapshot(document),
                    progress = DocumentLifecycleCoordinator.CurrentTransportProgressSnapshot()
                });
            }
            catch (Exception ex)
            {
                return CommandResult.Fail(ex.Message, "SAVE_DOCUMENT_FAILED");
            }
        }
    }

    public sealed class CloseDocumentHandler : IRevitCommand
    {
        public string Name => "close_document";
        public string Description => "Safely close the active local non-workshared Revit project.";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""save"":{""type"":""boolean""},""discard_changes"":{""type"":""boolean""}},""additionalProperties"":false}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var document = app.ActiveUIDocument?.Document;
            if (document == null) return CommandResult.Fail("There is no active document.", "NO_ACTIVE_DOCUMENT");
            if (document.IsWorkshared) return CommandResult.Fail("Workshared documents are not supported in v1.", "WORKSHARED_NOT_SUPPORTED");
            if (document.IsFamilyDocument) return CommandResult.Fail("Family documents are not supported by this project tool.", "FAMILY_DOCUMENT_NOT_SUPPORTED");
            if (string.IsNullOrWhiteSpace(document.PathName))
                return CommandResult.Fail("The document has no path. Use save_document with output_path before closing it.", "OUTPUT_PATH_REQUIRED");
            var pathValidation = DocumentLifecyclePathPolicy.Validate(document.PathName, ".rvt", false);
            if (!pathValidation.IsValid) return CommandResult.Fail(pathValidation.Error, pathValidation.ErrorCode);

            var save = JObject.Parse(paramsJson).Value<bool?>("save") ?? true;
            var discardChanges = JObject.Parse(paramsJson).Value<bool?>("discard_changes") == true;
            if (save && discardChanges)
                return CommandResult.Fail("save and discard_changes cannot both be true.", "INVALID_CLOSE_POLICY");
            if (document.IsModified && !save && !discardChanges)
                return CommandResult.Fail("The document has unsaved changes. Pass save=true or explicitly pass discard_changes=true for an approved test copy.", "UNSAVED_CHANGES");
            if (save && document.IsModified)
            {
                try { document.Save(); }
                catch (Exception ex) { return CommandResult.Fail(ex.Message, "SAVE_BEFORE_CLOSE_FAILED"); }
            }

            return CommandResult.Defer(DocumentLifecycleCoordinator.QueueClose(app, document, discardChanges));
        }
    }
}
