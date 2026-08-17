using System;

namespace RvtMcp.Plugin
{
    /// <summary>
    /// Defines the deliberately small allowlist of informational dialogs that
    /// may be dismissed while MCP owns a document lifecycle operation.
    /// </summary>
    internal static class DocumentLifecycleDialogPolicy
    {
        internal const string AnalyticalViewsUpgradeDialogId =
            "TaskDialog_Views_Related_To_Analytical_Changed";
        internal const string DocumentWarningsDialogId = "Dialog_Revit_DocWarnDialog";
        internal const int WindowsOkResult = 1;
        internal const int WindowsNoResult = 7;

        internal static bool ShouldDismiss(string action, string dialogId) =>
            TryGetOverrideResult(action, dialogId, 0, out _);

        internal static bool TryGetOverrideResult(
            string action,
            string dialogId,
            int taskDialogCloseResult,
            out int overrideResult)
        {
            overrideResult = 0;
            if (string.Equals(action, "close_discard", StringComparison.Ordinal))
            {
                overrideResult = WindowsNoResult;
                return true;
            }
            if (!string.Equals(action, "open", StringComparison.Ordinal)) return false;

            if (string.Equals(dialogId, AnalyticalViewsUpgradeDialogId, StringComparison.Ordinal))
            {
                overrideResult = taskDialogCloseResult;
                return true;
            }

            if (string.Equals(dialogId, DocumentWarningsDialogId, StringComparison.Ordinal))
            {
                overrideResult = WindowsOkResult;
                return true;
            }

            return false;
        }
    }
}
