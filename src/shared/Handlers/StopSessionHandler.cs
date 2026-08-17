using System.Linq;
using Autodesk.Revit.UI;
using Newtonsoft.Json.Linq;

namespace RvtMcp.Plugin.Handlers
{
    public sealed class StopSessionHandler : IRevitCommand
    {
        public string Name => "stop_session";
        public string Description => "Stop this exact Revit session after checking modified documents";
        public string ParametersSchema => @"{""type"":""object"",""properties"":{""save_modified"":{""type"":""boolean""}}}";

        public CommandResult Execute(UIApplication app, string paramsJson)
        {
            var saveModified = JObject.Parse(paramsJson).Value<bool?>("save_modified") == true;
            var documents = app.Application.Documents.Cast<Autodesk.Revit.DB.Document>()
                .Where(d => !d.IsLinked).ToArray();
            var modified = documents.Where(d => d.IsModified).ToArray();
            if (modified.Length > 0 && !saveModified)
                return CommandResult.Fail(
                    "The session has modified documents. Pass save_modified=true or close/reset them first.",
                    "MODIFIED_DOCUMENTS_OPEN",
                    new { documents = modified.Select(d => d.Title).ToArray() });

            foreach (var document in modified)
            {
                if (string.IsNullOrWhiteSpace(document.PathName))
                    return CommandResult.Fail(
                        "An unsaved modified document prevents session shutdown.",
                        "UNSAVED_DOCUMENT_OPEN",
                        new { document = document.Title });
                document.Save();
            }

            var exit = RevitCommandId.LookupPostableCommandId(PostableCommand.ExitRevit);
            if (exit == null || !app.CanPostCommand(exit))
                return CommandResult.Fail("Revit cannot post Exit in its current state.", "EXIT_UNAVAILABLE");
            app.PostCommand(exit);
            return CommandResult.Ok(new { action = "stop_session", exit_posted = true, target_id = AuthToken.TargetId });
        }
    }
}
