using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;

namespace RvtMcp.Plugin
{
    /// <summary>
    /// Serializes document UI transitions and correlates close completion with the
    /// official DocumentClosing/DocumentClosed event pair.
    /// </summary>
    internal static class DocumentLifecycleCoordinator
    {
        internal const string BridgeAddInId = "{D17C9B4A-4E8F-4E02-8E28-7A1C4F6047A2}";
        private static readonly object Sync = new object();
        private static PendingOperation _pending;

        private sealed class PendingOperation
        {
            internal string Id { get; set; }
            internal string Action { get; set; }
            internal string Path { get; set; }
            internal Document Document { get; set; }
            internal IDocumentLifecycleHostAdapter Host { get; set; }
            internal Stopwatch Stopwatch { get; set; }
            internal TaskCompletionSource<CommandResult> Completion { get; set; }
            internal Timer Timeout { get; set; }
            internal DocumentLifecycleWorkflow Workflow { get; } = new DocumentLifecycleWorkflow();
        }

        private sealed class RevitDocumentLifecycleHostAdapter : IDocumentLifecycleHostAdapter
        {
            private readonly UIApplication _app;

            internal RevitDocumentLifecycleHostAdapter(UIApplication app) { _app = app; }

            public void PostBridge()
            {
                var command = RevitCommandId.LookupCommandId(BridgeAddInId)
                    ?? RevitCommandId.LookupCommandId(BridgeAddInId.Trim('{', '}'));
                if (command == null || !_app.CanPostCommand(command))
                    throw new InvalidOperationException(
                        "The document lifecycle bridge command is unavailable. Restart Revit after installing the updated add-in manifest.");
                _app.PostCommand(command);
            }

            public void PostClose()
            {
                var command = RevitCommandId.LookupPostableCommandId(PostableCommand.Close);
                if (command == null || !_app.CanPostCommand(command))
                    throw new InvalidOperationException("Revit cannot post the Close command in its current state.");
                _app.PostCommand(command);
            }

            public object OpenAndActivate(string path) => _app.OpenAndActivateDocument(path);
        }

        internal static bool HasPendingOperation
        {
            get { lock (Sync) return _pending != null; }
        }

        internal static string PendingOperationId
        {
            get { lock (Sync) return _pending?.Id; }
        }

        internal static Task<CommandResult> QueueActivation(UIApplication app, string action, string path) =>
            Queue(app, action, path, null);

        internal static Task<CommandResult> QueueClose(UIApplication app, Document document) =>
            Queue(app, "close", document?.PathName, document);

        private static Task<CommandResult> Queue(UIApplication app, string action, string path, Document document)
        {
            if (app == null)
                return Task.FromResult(CommandResult.Fail("UIApplication is unavailable.", "REVIT_APP_UNAVAILABLE"));

            PendingOperation operation;
            lock (Sync)
            {
                if (_pending != null)
                    return Task.FromResult(CommandResult.Fail(
                        "Another document lifecycle operation is still running.",
                        "DOCUMENT_OPERATION_IN_PROGRESS",
                        new { operation_id = _pending.Id }));

                operation = new PendingOperation
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Action = action,
                    Path = path,
                    Document = document,
                    Host = new RevitDocumentLifecycleHostAdapter(app),
                    Stopwatch = Stopwatch.StartNew(),
                    Completion = new TaskCompletionSource<CommandResult>(TaskCreationOptions.RunContinuationsAsynchronously)
                };
                operation.Timeout = new Timer(_ => CompleteTimedOutOperation(operation.Id), null,
                    TimeSpan.FromSeconds(170), Timeout.InfiniteTimeSpan);
                _pending = operation;
            }

            try
            {
                if (!operation.Workflow.TryPostBridge(operation.Host))
                    throw new InvalidOperationException("The document lifecycle bridge was already posted.");
            }
            catch (Exception ex)
            {
                Complete(operation, CommandResult.Fail(ex.Message, "BRIDGE_UNAVAILABLE"), DocumentLifecycleState.Failed);
            }

            return operation.Completion.Task;
        }

        internal static void ExecuteBridge(UIApplication app)
        {
            PendingOperation operation;
            lock (Sync) operation = _pending;
            if (operation == null || !operation.Workflow.TryStartBridge())
                return;

            try
            {
                if (operation.Action == "close")
                {
                    if (!operation.Workflow.TryPostClose(operation.Host))
                        throw new InvalidOperationException("The Close command could not enter the awaiting-event state.");
                    return;
                }

                var uidoc = operation.Workflow.OpenAndActivate(operation.Host, operation.Path) as UIDocument;
                Complete(operation, CommandResult.Ok(CreateResult(operation, uidoc?.Document)), DocumentLifecycleState.Completed);
            }
            catch (Exception ex)
            {
                Complete(operation, CommandResult.Fail(ex.Message, "DOCUMENT_UI_TRANSITION_FAILED"), DocumentLifecycleState.Failed);
            }
        }

        internal static void OnDocumentClosing(object sender, DocumentClosingEventArgs e)
        {
            PendingOperation operation;
            lock (Sync) operation = _pending;
            if (operation == null || operation.Action != "close" ||
                operation.Workflow.State != DocumentLifecycleState.AwaitingRevitEvent)
                return;

            lock (Sync)
            {
                if (ReferenceEquals(_pending, operation))
                    operation.Workflow.ObserveClosing(e.DocumentId);
            }
        }

        internal static void OnDocumentClosed(object sender, DocumentClosedEventArgs e)
        {
            PendingOperation operation;
            lock (Sync) operation = _pending;
            if (operation == null || operation.Action != "close" ||
                !operation.Workflow.ObserveClosed(e.DocumentId))
                return;

            Complete(operation, CommandResult.Ok(new
            {
                operation_id = operation.Id,
                action = operation.Action,
                closed_path = operation.Path,
                completion_source = "document_closed_event",
                elapsed_ms = operation.Stopwatch.ElapsedMilliseconds
            }), DocumentLifecycleState.Completed);
        }

        internal static void OnIdling(UIApplication app)
        {
            PendingOperation operation;
            lock (Sync) operation = _pending;
            if (operation == null || operation.Action != "close" ||
                operation.Workflow.State != DocumentLifecycleState.AwaitingRevitEvent)
                return;

            if (!operation.Workflow.HasObservedClosing)
                return;

            var active = app?.ActiveUIDocument?.Document;
            if (active != null && IsSameDocument(active, operation.Document))
                return;

            // Reconciliation only: the application events are the primary proof. Wait at
            // least one second so DocumentClosed normally wins the race.
            if (operation.Stopwatch.Elapsed < TimeSpan.FromSeconds(1))
                return;

            Complete(operation, CommandResult.Ok(new
            {
                operation_id = operation.Id,
                action = operation.Action,
                closed_path = operation.Path,
                active_document = active == null ? null : DocumentSnapshot(active),
                completion_source = "idling_reconciliation",
                elapsed_ms = operation.Stopwatch.ElapsedMilliseconds
            }), DocumentLifecycleState.Completed);
        }

        internal static void CancelPending(string reason)
        {
            PendingOperation operation;
            lock (Sync) operation = _pending;
            if (operation != null)
                Complete(operation, CommandResult.Fail(reason, "DOCUMENT_OPERATION_CANCELLED",
                    new { operation_id = operation.Id }), DocumentLifecycleState.Failed);
        }

        internal static object DocumentSnapshot(Document document)
        {
            if (document == null) return null;
            return new
            {
                title = document.Title,
                path = document.PathName,
                is_modified = document.IsModified,
                is_read_only = document.IsReadOnly,
                is_workshared = document.IsWorkshared,
                is_family_document = document.IsFamilyDocument
            };
        }

        private static object CreateResult(PendingOperation operation, Document document) => new
        {
            operation_id = operation.Id,
            action = operation.Action,
            document = DocumentSnapshot(document),
            elapsed_ms = operation.Stopwatch.ElapsedMilliseconds
        };

        internal static bool IsSameDocument(Document left, Document right)
        {
            if (left == null || right == null) return false;
            if (!string.IsNullOrWhiteSpace(left.PathName) && !string.IsNullOrWhiteSpace(right.PathName))
                return PathsEqual(left.PathName, right.PathName);
            return ReferenceEquals(left, right) || string.Equals(left.Title, right.Title, StringComparison.Ordinal);
        }

        private static void CompleteTimedOutOperation(string operationId)
        {
            PendingOperation operation;
            lock (Sync) operation = _pending != null && _pending.Id == operationId ? _pending : null;
            if (operation == null) return;

            var posted = operation.Workflow.State == DocumentLifecycleState.BridgePosted ||
                         operation.Workflow.State == DocumentLifecycleState.BridgeStarted ||
                         operation.Workflow.State == DocumentLifecycleState.AwaitingRevitEvent;
            var code = posted ? "DOCUMENT_OPERATION_OUTCOME_UNKNOWN" : "DOCUMENT_OPERATION_TIMEOUT";
            var message = posted
                ? "The operation timed out after Revit accepted the command, so its final outcome is unknown. Call revit_list_documents before retrying."
                : "The Revit document operation did not start within 170 seconds.";
            Complete(operation, CommandResult.Fail(message, code, new
            {
                operation_id = operation.Id,
                recommendation = "Call revit_list_documents before retrying."
            }), posted ? DocumentLifecycleState.OutcomeUnknown : DocumentLifecycleState.Failed);
        }

        private static void Complete(PendingOperation operation, CommandResult result, DocumentLifecycleState finalState)
        {
            lock (Sync)
            {
                if (!ReferenceEquals(_pending, operation)) return;
                if (operation.Workflow.State != finalState)
                {
                    var transitioned = finalState == DocumentLifecycleState.Failed
                        ? operation.Workflow.MarkFailed()
                        : finalState == DocumentLifecycleState.OutcomeUnknown
                            ? operation.Workflow.MarkOutcomeUnknown()
                            : operation.Workflow.MarkCompleted();
                    if (!transitioned) return;
                }
                _pending = null;
            }

            operation.Stopwatch.Stop();
            operation.Timeout?.Dispose();
            operation.Completion.TrySetResult(result);
        }

        internal static bool PathsEqual(string left, string right)
        {
            if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
            try { return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase); }
            catch { return string.Equals(left, right, StringComparison.OrdinalIgnoreCase); }
        }
    }
}
