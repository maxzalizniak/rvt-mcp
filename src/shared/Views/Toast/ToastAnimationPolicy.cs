using System;

namespace RvtMcp.Plugin.Views.Toast
{
    internal static class ToastAnimationPolicy
    {
        internal static bool IsFinite(double value) => !double.IsNaN(value) && !double.IsInfinity(value);

        internal static double ResolveOrigin(double current, double target) =>
            IsFinite(current) ? current : target;
    }
}
