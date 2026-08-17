using System;
using System.IO;
using System.Linq;

namespace RvtMcp.Plugin
{
    internal sealed class DocumentPathValidationResult
    {
        private DocumentPathValidationResult(bool isValid, string fullPath, string error, string errorCode)
        {
            IsValid = isValid;
            FullPath = fullPath;
            Error = error;
            ErrorCode = errorCode;
        }

        internal bool IsValid { get; }
        internal string FullPath { get; }
        internal string Error { get; }
        internal string ErrorCode { get; }

        internal static DocumentPathValidationResult Valid(string fullPath) =>
            new DocumentPathValidationResult(true, fullPath, null, null);

        internal static DocumentPathValidationResult Invalid(string error, string errorCode) =>
            new DocumentPathValidationResult(false, null, error, errorCode);
    }

    internal static class DocumentLifecyclePathPolicy
    {
        internal static DocumentPathValidationResult Validate(
            string path,
            string requiredExtension,
            bool mustExist,
            Func<string, DriveType> driveTypeResolver = null,
            Func<string, bool> fileExists = null)
        {
            if (string.IsNullOrWhiteSpace(path))
                return DocumentPathValidationResult.Invalid("A path is required.", "PATH_REQUIRED");
            if (!string.Equals(path, path.Trim(), StringComparison.Ordinal))
                return DocumentPathValidationResult.Invalid("The path must not contain leading or trailing whitespace.", "PATH_NOT_CANONICAL");
            if (ContainsEnvironmentPlaceholder(path))
                return DocumentPathValidationResult.Invalid("Environment-variable placeholders are not supported; provide the resolved absolute path.", "ENVIRONMENT_PATH_NOT_SUPPORTED");
            if (path.StartsWith(@"\\", StringComparison.Ordinal) || path.StartsWith("//", StringComparison.Ordinal))
                return DocumentPathValidationResult.Invalid("Network paths are not supported in v1.", "NETWORK_PATH_NOT_SUPPORTED");
            if (ContainsParentTraversal(path))
                return DocumentPathValidationResult.Invalid("Parent path segments ('..') are not allowed.", "PATH_TRAVERSAL_NOT_SUPPORTED");
            string fullPath;
            try
            {
                if (!Path.IsPathRooted(path))
                    return DocumentPathValidationResult.Invalid("The path must be absolute.", "PATH_NOT_ABSOLUTE");
                if (!string.Equals(Path.GetExtension(path), requiredExtension, StringComparison.OrdinalIgnoreCase))
                    return DocumentPathValidationResult.Invalid($"The path must use the {requiredExtension} extension.", "INVALID_FILE_EXTENSION");
                fullPath = Path.GetFullPath(path);
            }
            catch (Exception ex) when (ex is ArgumentException || ex is NotSupportedException ||
                                           ex is PathTooLongException || ex is System.Security.SecurityException)
            {
                return DocumentPathValidationResult.Invalid("The path is invalid: " + ex.Message, "INVALID_PATH");
            }

            if (!string.Equals(NormalizeSeparators(path), NormalizeSeparators(fullPath), StringComparison.OrdinalIgnoreCase))
                return DocumentPathValidationResult.Invalid("The path must be canonical and absolute; remove relative segments and redundant separators.", "PATH_NOT_CANONICAL");

            try
            {
                var root = Path.GetPathRoot(fullPath);
                if (string.IsNullOrWhiteSpace(root))
                    return DocumentPathValidationResult.Invalid("The path does not have a valid local drive root.", "INVALID_DRIVE_ROOT");
                var driveType = (driveTypeResolver ?? ResolveDriveType)(root);
                if (driveType != DriveType.Fixed && driveType != DriveType.Network)
                    return DocumentPathValidationResult.Invalid("Only fixed or mapped network-drive paths are supported in v1.", "DRIVE_TYPE_NOT_SUPPORTED");
            }
            catch (Exception ex) when (ex is ArgumentException || ex is IOException ||
                                           ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                return DocumentPathValidationResult.Invalid("The drive could not be inspected: " + ex.Message, "DRIVE_INSPECTION_FAILED");
            }

            try
            {
                if (mustExist && !(fileExists ?? File.Exists)(fullPath))
                    return DocumentPathValidationResult.Invalid("The file does not exist.", "FILE_NOT_FOUND");
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException ||
                                           ex is System.Security.SecurityException)
            {
                return DocumentPathValidationResult.Invalid("The file could not be inspected: " + ex.Message, "FILE_INSPECTION_FAILED");
            }

            return DocumentPathValidationResult.Valid(fullPath);
        }

        private static DriveType ResolveDriveType(string root) => new DriveInfo(root).DriveType;

        private static bool ContainsEnvironmentPlaceholder(string path) =>
            path.IndexOf('%') >= 0 ||
            path.IndexOf("$env:", StringComparison.OrdinalIgnoreCase) >= 0 ||
            path.IndexOf("${", StringComparison.Ordinal) >= 0;

        private static bool ContainsParentTraversal(string path) =>
            path.Split(new[] { '\\', '/' }, StringSplitOptions.None).Any(segment => segment == "..");

        private static string NormalizeSeparators(string path) => path.Replace('/', '\\');
    }

    internal enum DocumentSaveMode
    {
        SaveInPlace,
        SaveAs
    }

    internal static class DocumentSavePolicy
    {
        internal static DocumentSaveMode Resolve(string currentPath, string outputPath)
        {
            if (string.IsNullOrWhiteSpace(outputPath))
                return DocumentSaveMode.SaveInPlace;
            return PathsEqual(currentPath, outputPath)
                ? DocumentSaveMode.SaveInPlace
                : DocumentSaveMode.SaveAs;
        }

        private static bool PathsEqual(string left, string right)
        {
            if (string.IsNullOrWhiteSpace(left) || string.IsNullOrWhiteSpace(right)) return false;
            try
            {
                return string.Equals(Path.GetFullPath(left), Path.GetFullPath(right), StringComparison.OrdinalIgnoreCase);
            }
            catch
            {
                return false;
            }
        }
    }

    internal static class DocumentWorksharingPolicy
    {
        internal static string GetRejection(bool isWorkshared) =>
            isWorkshared ? "Workshared documents are not supported in v1." : null;
    }

    internal enum DocumentLifecycleState
    {
        Queued,
        BridgePosted,
        BridgeStarted,
        AwaitingRevitEvent,
        Completed,
        Failed,
        OutcomeUnknown
    }

    internal sealed class DocumentLifecycleStateMachine
    {
        internal DocumentLifecycleState State { get; private set; } = DocumentLifecycleState.Queued;

        internal bool TryTransition(DocumentLifecycleState next)
        {
            if (!IsAllowed(State, next)) return false;
            State = next;
            return true;
        }

        private static bool IsAllowed(DocumentLifecycleState current, DocumentLifecycleState next)
        {
            if (next == DocumentLifecycleState.Failed)
                return current != DocumentLifecycleState.Completed && current != DocumentLifecycleState.OutcomeUnknown;
            if (next == DocumentLifecycleState.OutcomeUnknown)
                return current == DocumentLifecycleState.BridgePosted ||
                       current == DocumentLifecycleState.BridgeStarted ||
                       current == DocumentLifecycleState.AwaitingRevitEvent;

            switch (current)
            {
                case DocumentLifecycleState.Queued: return next == DocumentLifecycleState.BridgePosted;
                case DocumentLifecycleState.BridgePosted: return next == DocumentLifecycleState.BridgeStarted;
                case DocumentLifecycleState.BridgeStarted:
                    return next == DocumentLifecycleState.AwaitingRevitEvent || next == DocumentLifecycleState.Completed;
                case DocumentLifecycleState.AwaitingRevitEvent: return next == DocumentLifecycleState.Completed;
                default: return false;
            }
        }
    }

    internal sealed class DocumentCloseEventCorrelation
    {
        internal int? DocumentId { get; private set; }

        internal bool TryBegin(int documentId)
        {
            if (DocumentId.HasValue) return DocumentId.Value == documentId;
            DocumentId = documentId;
            return true;
        }

        internal bool MatchesClosed(int documentId) => DocumentId.HasValue && DocumentId.Value == documentId;
    }

    internal interface IDocumentLifecycleHostAdapter
    {
        void PostBridge();
        void PostClose();
        object OpenAndActivate(string path);
    }

    internal sealed class DocumentLifecycleWorkflow
    {
        private readonly object _sync = new object();
        internal DocumentLifecycleStateMachine StateMachine { get; } = new DocumentLifecycleStateMachine();
        internal DocumentCloseEventCorrelation CloseCorrelation { get; } = new DocumentCloseEventCorrelation();

        internal DocumentLifecycleState State { get { lock (_sync) return StateMachine.State; } }
        internal bool HasObservedClosing { get { lock (_sync) return CloseCorrelation.DocumentId.HasValue; } }
        internal bool IsActive => State != DocumentLifecycleState.Completed &&
                                  State != DocumentLifecycleState.Failed &&
                                  State != DocumentLifecycleState.OutcomeUnknown;

        internal bool TryPostBridge(IDocumentLifecycleHostAdapter host)
        {
            lock (_sync) if (StateMachine.State != DocumentLifecycleState.Queued) return false;
            host.PostBridge();
            lock (_sync) return StateMachine.TryTransition(DocumentLifecycleState.BridgePosted);
        }

        internal bool TryStartBridge()
        {
            lock (_sync) return StateMachine.TryTransition(DocumentLifecycleState.BridgeStarted);
        }

        internal bool TryPostClose(IDocumentLifecycleHostAdapter host)
        {
            lock (_sync) if (StateMachine.State != DocumentLifecycleState.BridgeStarted) return false;
            host.PostClose();
            lock (_sync) return StateMachine.TryTransition(DocumentLifecycleState.AwaitingRevitEvent);
        }

        internal object OpenAndActivate(IDocumentLifecycleHostAdapter host, string path)
        {
            lock (_sync)
                if (StateMachine.State != DocumentLifecycleState.BridgeStarted)
                    throw new InvalidOperationException("The bridge has not started.");
            var result = host.OpenAndActivate(path);
            lock (_sync)
                if (!StateMachine.TryTransition(DocumentLifecycleState.Completed))
                    throw new InvalidOperationException("The open/activate operation could not be completed.");
            return result;
        }

        internal bool ObserveClosing(int documentId)
        {
            lock (_sync)
                return StateMachine.State == DocumentLifecycleState.AwaitingRevitEvent && CloseCorrelation.TryBegin(documentId);
        }

        internal bool ObserveClosed(int documentId)
        {
            lock (_sync)
                return StateMachine.State == DocumentLifecycleState.AwaitingRevitEvent &&
                       CloseCorrelation.MatchesClosed(documentId) &&
                       StateMachine.TryTransition(DocumentLifecycleState.Completed);
        }

        internal bool MarkCompleted() { lock (_sync) return StateMachine.TryTransition(DocumentLifecycleState.Completed); }
        internal bool MarkFailed() { lock (_sync) return StateMachine.TryTransition(DocumentLifecycleState.Failed); }
        internal bool MarkOutcomeUnknown() { lock (_sync) return StateMachine.TryTransition(DocumentLifecycleState.OutcomeUnknown); }
    }
}
