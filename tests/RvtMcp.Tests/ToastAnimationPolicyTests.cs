using RvtMcp.Plugin.Views.Toast;
using Xunit;

namespace RvtMcp.Tests
{
    public class ToastAnimationPolicyTests
    {
        [Fact]
        public void ResolveOrigin_replaces_nan_with_finite_target()
        {
            Assert.Equal(42d, ToastAnimationPolicy.ResolveOrigin(double.NaN, 42d));
            Assert.True(ToastAnimationPolicy.IsFinite(ToastAnimationPolicy.ResolveOrigin(double.NaN, 42d)));
        }

        [Fact]
        public void ResolveOrigin_preserves_existing_finite_position()
        {
            Assert.Equal(10d, ToastAnimationPolicy.ResolveOrigin(10d, 42d));
            Assert.False(ToastAnimationPolicy.IsFinite(double.PositiveInfinity));
        }
    }
}
