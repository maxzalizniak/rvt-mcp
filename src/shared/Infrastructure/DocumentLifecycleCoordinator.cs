using System;
using System.Collections;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.DB.Events;
using Autodesk.Revit.UI;
using Autodesk.Revit.UI.Events;

namespace RvtMcp.Plugin
{
    /// <summary>
    /// Serializes document UI transitions and correlates close completion with the
    /// official DocumentClosing/DocumentClosed event pair.
    /// </summary>
    internal static class DocumentLifecycleCoordinator
    {
        internal const string BridgeDisplayName = "RvtMcp Document Lifecycle Bridge";
        internal static readonly TimeSpan InactivityTimeout = TimeSpan.FromSeconds(60);
        private static readonly TimeSpan WatchdogInterval = TimeSpan.FromSeconds(5);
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
            internal DocumentLifecycleProgressTracker Progress { get; set; }
            internal List<LifecycleDialogObservation> Dialogs { get; } = new List<LifecycleDialogObservation>();
            internal DocumentLifecycleWorkflow Workflow { get; } = new DocumentLifecycleWorkflow();
        }

        private sealed class LifecycleDialogObservation
        {
            internal string DialogId { get; set; }
            internal string DialogType { get; set; }
            internal string Message { get; set; }
            internal bool Dismissed { get; set; }
            internal bool RequiredUserDecision { get; set; }
        }

        private sealed class RevitDocumentLifecycleHostAdapter : IDocumentLifecycleHostAdapter
        {
            private readonly UIApplication _app;
            private readonly string _operationId;

            internal RevitDocumentLifecycleHostAdapter(UIApplication app, string operationId)
            {
                _app = app;
                _operationId = operationId;
            }

            public void PostBridge()
            {
                var componentManager = Type.GetType("Autodesk.Windows.ComponentManager, AdWindows");
                var ribbon = componentManager?
                    .GetProperty("Ribbon", BindingFlags.Public | BindingFlags.Static)?
                    .GetValue(null);
                var tabs = GetPropertyValue(ribbon, "Tabs") as IEnumerable;
                var commandItem = FindRibbonItem(tabs, BridgeDisplayName);
                if (commandItem == null)
                    throw new InvalidOperationException(
                        $"External Tools command '{BridgeDisplayName}' was not found. Restart Revit after installing the updated add-in manifest.");

                var handler = GetPropertyValue(commandItem, "CommandHandler") as ICommand;
                if (handler == null)
                    throw new InvalidOperationException(
                        $"External Tools command '{BridgeDisplayName}' has no executable command handler.");

                var dispatcher = System.Windows.Application.Current?.Dispatcher
                    ?? Dispatcher.CurrentDispatcher;
                dispatcher.BeginInvoke(new Action(() =>
                {
                    try
                    {
                        handler.Execute(commandItem);
                    }
                    catch (Exception ex)
                    {
                        App.DebugLog("Document lifecycle bridge execution failed: " + ex);
                        FailPendingBridge(_operationId, ex);
                    }
                }), DispatcherPriority.ApplicationIdle);
            }

            public void PostClose()
            {
                var command = RevitCommandId.LookupPostableCommandId(PostableCommand.Close);
                if (command == null || !_app.CanPostCommand(command))
                    throw new InvalidOperationException("Revit cannot post the Close command in its current state.");
                _app.PostCommand(command);
            }

            public object OpenAndActivate(string path) => _app.OpenAndActivateDocument(path);

            private static object FindRibbonItem(IEnumerable items, string displayName)
            {
                if (items == null) return null;
                foreach (var item in items)
                {
                    if (string.Equals(GetPropertyValue(item, "Text")?.ToString(), displayName,
                            StringComparison.Ordinal))
                        return item;

                    foreach (var propertyName in new[] { "Panels", "Source", "Items" })
                    {
                        var child = GetPropertyValue(item, propertyName);
                        if (child is IEnumerable children)
                        {
                            var found = FindRibbonItem(children, displayName);
                            if (found != null) return found;
                        }
                        else if (child != null)
                        {
                            var found = FindRibbonItem(new[] { child }, displayName);
                            if (found != null) return found;
                        }
                    }
                }
                return null;
            }

            private static object GetPropertyValue(object instance, string name)
            {
                if (instance == null) return null;
                var property = instance.GetType().GetProperties()
                    .FirstOrDefault(candidate => candidate.Name == name && candidate.GetIndexParameters().Length == 0);
                try { return property?.GetValue(instance); }
                catch { return null; }
            }
        }

        internal static bool HasPendingOperation
        {
            get { lock (Sync) return _pending != null; }
        }

        internal static string PendingOperationId
        {
            get { lock (Sync) return _pending?.Id; }
        }

        internal static DocumentLifecycleProgressSnapshot GetProgressSnapshot()
        {
            lock (Sync) return _pending?.Progress?.Snapshot();
        }

        internal static Task<CommandResult> QueueActivation(UIApplication app, string action, string path) =>
            Queue(app, action, path, null);

        internal static Task<CommandResult> QueueClose(UIApplication app, Document document, bool discardChanges = false) =>
            Queue(app, discardChanges ? "close_discard" : "close", document?.PathName, document);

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
                    Stopwatch = Stopwatch.StartNew(),
                    Completion = new TaskCompletionSource<CommandResult>(TaskCreationOptions.RunContinuationsAsynchronously)
                };
                operation.Progress = new DocumentLifecycleProgressTracker(operation.Id, action, DateTime.UtcNow);
                operation.Host = new RevitDocumentLifecycleHostAdapter(app, operation.Id);
                operation.Timeout = new Timer(_ => CheckForStalledOperation(operation.Id), null,
                    WatchdogInterval, WatchdogInterval);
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

            operation.Progress.Touch("BridgeStarted", DateTime.UtcNow);

            try
            {
                if (operation.Action == "close" || operation.Action == "close_discard")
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
            if (operation == null || (operation.Action != "close" && operation.Action != "close_discard") ||
                operation.Workflow.State != DocumentLifecycleState.AwaitingRevitEvent)
                return;

            lock (Sync)
            {
                if (ReferenceEquals(_pending, operation))
                    operation.Workflow.ObserveClosing(e.DocumentId);
            }
        }

        internal static void OnDialogBoxShowing(object sender, DialogBoxShowingEventArgs e)
        {
            PendingOperation operation;
            lock (Sync) operation = _pending;
            var transportProgress = DocumentLifecycleTransportActivity.Snapshot();
            if ((operation == null && transportProgress == null) || e == null)
                return;

            var operationId = operation?.Id ?? transportProgress.OperationId;
            var action = operation?.Action ?? transportProgress.Action;
            var dialogId = e.DialogId;
            var shouldDismiss = DocumentLifecycleDialogPolicy.TryGetOverrideResult(
                action,
                dialogId,
                (int)TaskDialogResult.Close,
                out var overrideResult);
            var dismissed = shouldDismiss && e.OverrideResult(overrideResult);
            var observedUtc = DateTime.UtcNow;
            var dialogType = e.GetType().Name;
            var dialogMessage = GetDialogMessage(e);
            var awaitingUserDecision = !dismissed;

            if (awaitingUserDecision)
            {
                operation?.Progress.AwaitUserDecision(
                    dialogId, dialogType, dialogMessage, observedUtc);
                DocumentLifecycleTransportActivity.AwaitUserDecision(
                    dialogId, dialogType, dialogMessage, observedUtc);
            }
            else
            {
                operation?.Progress.Touch("DialogAutoDismissed", observedUtc);
                DocumentLifecycleTransportActivity.Touch("DialogAutoDismissed", observedUtc);
            }

            if (operation != null)
            {
                lock (Sync)
                {
                    if (ReferenceEquals(_pending, operation))
                    {
                        operation.Dialogs.Add(new LifecycleDialogObservation
                        {
                            DialogId = dialogId,
                            DialogType = dialogType,
                            Message = dialogMessage,
                            Dismissed = dismissed,
                            RequiredUserDecision = awaitingUserDecision
                        });
                    }
                }
            }

            App.DebugLog($"Document lifecycle dialog: operation={operationId}, action={action}, " +
                         $"dialog_id={dialogId ?? "<empty>"}, type={e.GetType().Name}, " +
                         $"dismissed={dismissed}, awaiting_user_decision={awaitingUserDecision}");
        }

        private static string GetDialogMessage(DialogBoxShowingEventArgs e)
        {
            if (e is TaskDialogShowingEventArgs taskDialog)
                return taskDialog.Message;
            if (e is MessageBoxShowingEventArgs messageBox)
                return messageBox.Message;
            return null;
        }

        internal static void OnProgressChanged(object sender, ProgressChangedEventArgs e)
        {
            if (e == null) return;

            try
            {
                DocumentLifecycleTransportActivity.Observe(
                    e.Caption, e.LowerRange, e.UpperRange, e.Position, e.Stage.ToString(), DateTime.UtcNow);
            }
            catch (Exception ex)
            {
                App.DebugLog("Document lifecycle transport progress observation failed: " + ex.Message);
            }

            PendingOperation operation;
            lock (Sync) operation = _pending;
            if (operation == null)
                return;

            try
            {
                operation.Progress.Update(
                    e.Caption,
                    e.LowerRange,
                    e.UpperRange,
                    e.Position,
                    e.Stage.ToString(),
                    DateTime.UtcNow);

                if (e.Stage == ProgressStage.Started || e.Stage == ProgressStage.Finished ||
                    e.Stage == ProgressStage.CaptionChanged)
                {
                    var snapshot = operation.Progress.Snapshot();
                    App.DebugLog($"Document lifecycle progress: operation={operation.Id}, action={operation.Action}, " +
                                 $"stage={snapshot.Stage}, position={snapshot.Position}, range={snapshot.LowerRange}-{snapshot.UpperRange}, " +
                                 $"percent={snapshot.Percent?.ToString() ?? "<unknown>"}, caption={snapshot.Caption ?? "<empty>"}");
                }
            }
            catch (Exception ex)
            {
                App.DebugLog("Document lifecycle progress observation failed: " + ex.Message);
            }
        }

        internal static void OnDocumentClosed(object sender, DocumentClosedEventArgs e)
        {
            PendingOperation operation;
            lock (Sync) operation = _pending;
            if (operation == null || (operation.Action != "close" && operation.Action != "close_discard") ||
                !operation.Workflow.ObserveClosed(e.DocumentId))
                return;

            Complete(operation, CommandResult.Ok(new
            {
                operation_id = operation.Id,
                action = operation.Action,
                closed_path = operation.Path,
                completion_source = "document_closed_event",
                progress = ProgressSnapshot(operation),
                elapsed_ms = operation.Stopwatch.ElapsedMilliseconds
            }), DocumentLifecycleState.Completed);
        }

        internal static void OnIdling(UIApplication app)
        {
            PendingOperation operation;
            lock (Sync) operation = _pending;
            if (operation == null || (operation.Action != "close" && operation.Action != "close_discard") ||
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
                progress = ProgressSnapshot(operation),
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

        private static void FailPendingBridge(string operationId, Exception exception)
        {
            PendingOperation operation;
            lock (Sync)
                operation = _pending != null && _pending.Id == operationId ? _pending : null;
            if (operation == null) return;
            Complete(operation, CommandResult.Fail(
                "The document lifecycle bridge failed to execute: " + exception.Message,
                "BRIDGE_EXECUTION_FAILED",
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
            dialogs = DialogSnapshots(operation),
            progress = ProgressSnapshot(operation),
            elapsed_ms = operation.Stopwatch.ElapsedMilliseconds
        };

        private static object ProgressSnapshot(PendingOperation operation)
        {
            var progress = operation?.Progress?.Snapshot();
            if (progress == null) return null;
            return new
            {
                operation_id = progress.OperationId,
                action = progress.Action,
                caption = progress.Caption,
                lower_range = progress.LowerRange,
                upper_range = progress.UpperRange,
                position = progress.Position,
                percent = progress.Percent,
                stage = progress.Stage,
                sequence = progress.Sequence,
                last_activity_utc = progress.LastActivityUtc,
                max_silence_ms = progress.MaxSilenceMilliseconds,
                awaiting_user_decision = progress.AwaitingUserDecision,
                dialog_id = progress.DialogId,
                dialog_type = progress.DialogType,
                dialog_message = progress.DialogMessage,
                user_decision_requested_utc = progress.UserDecisionRequestedUtc
            };
        }

        internal static object CurrentTransportProgressSnapshot()
        {
            var progress = DocumentLifecycleTransportActivity.Snapshot();
            if (progress == null) return null;
            return new
            {
                operation_id = progress.OperationId,
                action = progress.Action,
                caption = progress.Caption,
                lower_range = progress.LowerRange,
                upper_range = progress.UpperRange,
                position = progress.Position,
                percent = progress.Percent,
                stage = progress.Stage,
                sequence = progress.Sequence,
                last_activity_utc = progress.LastActivityUtc,
                max_silence_ms = progress.MaxSilenceMilliseconds,
                awaiting_user_decision = progress.AwaitingUserDecision,
                dialog_id = progress.DialogId,
                dialog_type = progress.DialogType,
                dialog_message = progress.DialogMessage,
                user_decision_requested_utc = progress.UserDecisionRequestedUtc
            };
        }

        private static object[] DialogSnapshots(PendingOperation operation)
        {
            lock (Sync)
                return operation.Dialogs.Select(dialog => (object)new
                {
                    dialog_id = dialog.DialogId,
                    dialog_type = dialog.DialogType,
                    message = dialog.Message,
                    dismissed = dialog.Dismissed,
                    required_user_decision = dialog.RequiredUserDecision
                }).ToArray();
        }

        internal static bool IsSameDocument(Document left, Document right)
        {
            if (left == null || right == null) return false;
            if (!string.IsNullOrWhiteSpace(left.PathName) && !string.IsNullOrWhiteSpace(right.PathName))
                return PathsEqual(left.PathName, right.PathName);
            return ReferenceEquals(left, right) || string.Equals(left.Title, right.Title, StringComparison.Ordinal);
        }

        private static void CheckForStalledOperation(string operationId)
        {
            PendingOperation operation;
            lock (Sync) operation = _pending != null && _pending.Id == operationId ? _pending : null;
            if (operation == null) return;

            var progress = operation.Progress.Snapshot();
            var inactiveFor = DateTime.UtcNow - progress.LastActivityUtc;
            if (!DocumentLifecycleInactivityPolicy.HasExpired(
                    progress, DateTime.UtcNow, InactivityTimeout)) return;

            var posted = operation.Workflow.State == DocumentLifecycleState.BridgePosted ||
                         operation.Workflow.State == DocumentLifecycleState.BridgeStarted ||
                         operation.Workflow.State == DocumentLifecycleState.AwaitingRevitEvent;
            var code = posted ? "DOCUMENT_OPERATION_OUTCOME_UNKNOWN" : "DOCUMENT_OPERATION_STALLED";
            var message = posted
                ? $"Revit reported no lifecycle activity for {InactivityTimeout.TotalSeconds:0} seconds after accepting the command, so its final outcome is unknown. Call revit_list_documents before retrying."
                : $"The Revit document operation reported no activity for {InactivityTimeout.TotalSeconds:0} seconds.";
            Complete(operation, CommandResult.Fail(message, code, new
            {
                operation_id = operation.Id,
                dialogs = DialogSnapshots(operation),
                progress = ProgressSnapshot(operation),
                inactive_seconds = (long)inactiveFor.TotalSeconds,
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
