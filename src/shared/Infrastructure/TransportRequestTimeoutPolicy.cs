using System;
using System.Collections.Generic;

namespace RvtMcp.Plugin
{
    internal static class TransportRequestTimeoutPolicy
    {
        internal const int DefaultSeconds = 60;
        // Outer transport grace is longer than the coordinator's 60-second
        // inactivity watchdog so its structured stall result wins.
        internal const int DocumentLifecycleSeconds = 75;
        internal const int MaximumSeconds = 3600;
        private static readonly HashSet<string> DocumentLifecycleCommands =
            new HashSet<string>(StringComparer.Ordinal)
            {
                "activate_document",
                "create_project",
                "open_document",
                "save_document",
                "close_document"
            };

        internal static int Resolve(string command, int? requestedSeconds)
        {
            if (!requestedSeconds.HasValue)
                return DocumentLifecycleCommands.Contains(command ?? string.Empty)
                    ? DocumentLifecycleSeconds
                    : DefaultSeconds;
            return Math.Max(1, Math.Min(requestedSeconds.Value, MaximumSeconds));
        }

        internal static bool IsDocumentLifecycleCommand(string command) =>
            DocumentLifecycleCommands.Contains(command ?? string.Empty);
    }
}
