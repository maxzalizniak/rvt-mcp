using System;
using System.Collections;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Input;
using System.Windows.Threading;
using Autodesk.Revit.DB;
using Autodesk.Revit.UI;

namespace RvtMcp.Plugin
{
    /// <summary>
    /// Bridges document lifecycle work out of an ExternalEvent. Revit does not allow
    /// OpenAndActivateDocument from an API event handler, and an active document cannot
    /// close itself. A manifest-only External Tools command performs those UI transitions.
    /// </summary>
    internal static class DocumentLifecycleCoordinator
    {
        internal const string BridgeDisplayName = "RvtMcp Document Lifecycle Bridge";
        private static readonly object Sync = new object();
        private static PendingOperation _pending;

        private sealed class PendingOperation
        {
            public string Id { get; set; }
            public string Action { get; set; }
            public string Path { get; set; }
            public Document Document { get; set; }
            public bool AwaitingClose { get; set; }
            public Stopwatch Stopwatch { get; set; }
            public TaskCompletionSource<CommandResult> Completion { get; set; }
            public Timer Timeout { get; set; }
        }

        internal static Task<CommandResult> QueueActivation(UIApplication app, string action, string path)
        {
            return Queue(app, action, path, null);
        }

        internal static Task<CommandResult> QueueClose(UIApplication app, Document document)
        {
            return Queue(app, "close", document?.PathName, document);
        }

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
                        "DOCUMENT_OPERATION_IN_PROGRESS"));

                operation = new PendingOperation
                {
                    Id = Guid.NewGuid().ToString("N"),
                    Action = action,
                    Path = path,
                    Document = document,
                    Stopwatch = Stopwatch.StartNew(),
                    Completion = new TaskCompletionSource<CommandResult>(TaskCreationOptions.RunContinuationsAsynchronously)
                };
                operation.Timeout = new Timer(_ => CompleteTimedOutOperation(operation.Id), null,
                    TimeSpan.FromSeconds(170), System.Threading.Timeout.InfiniteTimeSpan);
                _pending = operation;
            }

            try
            {
                ScheduleExternalToolsCommand(BridgeDisplayName, operation);
                return operation.Completion.Task;
            }
            catch (Exception ex)
            {
                Complete(operation, CommandResult.Fail(ex.Message, "BRIDGE_UNAVAILABLE"));
                return operation.Completion.Task;
            }
        }

        internal static void ExecuteBridge(UIApplication app)
        {
            PendingOperation operation;
            lock (Sync) operation = _pending;
            if (operation == null)
                return;

            try
            {
                if (operation.Action == "close")
                {
                    var closeCommand = RevitCommandId.LookupPostableCommandId(PostableCommand.Close);
                    if (closeCommand == null || !app.CanPostCommand(closeCommand))
                        throw new InvalidOperationException("Revit cannot post the Close command in its current state.");

                    operation.AwaitingClose = true;
                    app.PostCommand(closeCommand);
                    return;
                }

                var uidoc = app.OpenAndActivateDocument(operation.Path);
                Complete(operation, CommandResult.Ok(CreateResult(operation, uidoc?.Document)));
            }
            catch (Exception ex)
            {
                Complete(operation, CommandResult.Fail(ex.Message, "DOCUMENT_UI_TRANSITION_FAILED"));
            }
        }

        internal static void OnIdling(UIApplication app)
        {
            PendingOperation operation;
            lock (Sync) operation = _pending;
            if (operation == null || !operation.AwaitingClose)
                return;

            var active = app?.ActiveUIDocument?.Document;
            if (active != null &&
                (ReferenceEquals(active, operation.Document) || PathsEqual(active.PathName, operation.Path)))
                return;

            Complete(operation, CommandResult.Ok(new
            {
                operation_id = operation.Id,
                action = operation.Action,
                closed_path = operation.Path,
                active_document = active == null ? null : DocumentSnapshot(active),
                elapsed_ms = operation.Stopwatch.ElapsedMilliseconds
            }));
        }

        internal static void CancelPending(string reason)
        {
            PendingOperation operation;
            lock (Sync) operation = _pending;
            if (operation != null)
                Complete(operation, CommandResult.Fail(reason, "DOCUMENT_OPERATION_CANCELLED"));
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
            if (left == null || right == null)
                return false;

            if (!string.IsNullOrWhiteSpace(left.PathName) &&
                !string.IsNullOrWhiteSpace(right.PathName))
                return PathsEqual(left.PathName, right.PathName);

            return ReferenceEquals(left, right) ||
                   string.Equals(left.Title, right.Title, StringComparison.Ordinal);
        }

        private static void ScheduleExternalToolsCommand(string displayName, PendingOperation operation)
        {
            var componentManager = Type.GetType("Autodesk.Windows.ComponentManager, AdWindows");
            var ribbon = componentManager?
                .GetProperty("Ribbon", BindingFlags.Public | BindingFlags.Static)?
                .GetValue(null);
            var tabs = GetPropertyValue(ribbon, "Tabs") as IEnumerable;
            var commandItem = FindRibbonItem(tabs, displayName);
            if (commandItem == null)
                throw new InvalidOperationException(
                    $"External Tools command '{displayName}' was not found. Restart Revit after installing the updated .addin manifest.");

            var handler = GetPropertyValue(commandItem, "CommandHandler") as ICommand;
            if (handler == null)
                throw new InvalidOperationException($"External Tools command '{displayName}' has no executable command handler.");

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
                    Complete(operation, CommandResult.Fail(ex.Message, "BRIDGE_EXECUTION_FAILED"));
                }
            }), DispatcherPriority.ApplicationIdle);
        }

        private static object FindRibbonItem(IEnumerable items, string displayName)
        {
            if (items == null) return null;
            foreach (var item in items)
            {
                if (string.Equals(GetPropertyValue(item, "Text")?.ToString(), displayName, StringComparison.Ordinal))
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

        private static void CompleteTimedOutOperation(string operationId)
        {
            PendingOperation operation;
            lock (Sync)
                operation = _pending != null && _pending.Id == operationId ? _pending : null;
            if (operation != null)
                Complete(operation, CommandResult.Fail(
                    "The Revit document operation did not complete within 170 seconds.",
                    "DOCUMENT_OPERATION_TIMEOUT"));
        }

        private static void Complete(PendingOperation operation, CommandResult result)
        {
            lock (Sync)
            {
                if (!ReferenceEquals(_pending, operation)) return;
                _pending = null;
            }

            operation.Stopwatch.Stop();
            operation.Timeout?.Dispose();
            operation.Completion.TrySetResult(result);
        }

        internal static bool PathsEqual(string left, string right)
        {
            if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right))
                return false;
            try
            {
                return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return string.Equals(left, right, StringComparison.OrdinalIgnoreCase);
            }
        }
    }
}
