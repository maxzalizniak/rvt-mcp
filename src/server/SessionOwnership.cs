using System;
using RvtMcp.Shared.Security;

namespace RvtMcp.Server
{
    internal static class SessionOwnership
    {
        internal static SessionOwnerIdentityValue Current => SessionOwnerIdentity.Resolve();

        internal static string Classify(DiscoveredRevit target)
        {
            return Classify(target, Current.OwnerId);
        }

        internal static string Classify(DiscoveredRevit target, string currentOwnerId)
        {
            if (target == null || !string.Equals(target.Role, "test", StringComparison.OrdinalIgnoreCase))
                return "unowned";
            if (string.IsNullOrWhiteSpace(target.OwnerId)) return "unowned";
            return !string.IsNullOrWhiteSpace(currentOwnerId) && string.Equals(target.OwnerId, currentOwnerId, StringComparison.OrdinalIgnoreCase)
                ? "self"
                : "other";
        }

        internal static bool CanAccess(DiscoveredRevit target)
        {
            return AccessError(target) == null;
        }

        internal static string AccessError(DiscoveredRevit target)
        {
            return AccessError(target, Current.OwnerId);
        }

        internal static string AccessError(DiscoveredRevit target, string currentOwnerId)
        {
            if (target == null || !string.Equals(target.Role, "test", StringComparison.OrdinalIgnoreCase))
                return null;
            if (string.IsNullOrWhiteSpace(currentOwnerId))
                return "TEST_SESSION_OWNER_REQUIRED: Set RVT_MCP_SESSION_OWNER or run from a Codex task with CODEX_THREAD_ID.";
            if (string.IsNullOrWhiteSpace(target.OwnerId))
                return "TEST_TARGET_OWNER_UNKNOWN: Legacy unowned test targets cannot be selected automatically; close this Revit manually.";
            if (!string.Equals(target.OwnerId, currentOwnerId, StringComparison.OrdinalIgnoreCase))
                return "TARGET_OWNED_BY_ANOTHER_TASK: This test Revit belongs to another task.";
            return null;
        }

        internal static void EnsureCanAccess(DiscoveredRevit target)
        {
            var error = AccessError(target);
            if (error != null) throw new InvalidOperationException(error);
        }
    }
}
