using OffWorkWidget;
using Xunit;

namespace OffWorkWidget.Tests;

public sealed class GlassDragPrefetchPolicyTests
{
    [Fact]
    public void ComputeMovingMarginPx_ReturnsExpectedTiers()
    {
        Assert.Equal(GlassDragPrefetchPolicy.DefaultMovingMarginPx,
            GlassDragPrefetchPolicy.ComputeMovingMarginPx(dxgiWin10: false, gdiWin10Fallback: false));
        Assert.Equal(GlassDragPrefetchPolicy.DxgiWin10MovingMarginPx,
            GlassDragPrefetchPolicy.ComputeMovingMarginPx(dxgiWin10: true, gdiWin10Fallback: false));
        Assert.Equal(GlassDragPrefetchPolicy.GdiWin10MovingMarginPx,
            GlassDragPrefetchPolicy.ComputeMovingMarginPx(dxgiWin10: false, gdiWin10Fallback: true));
    }

    [Fact]
    public void ComputeEdgeGuardPx_ScalesWithSpeedAndClampsSafely()
    {
        Assert.Equal(GlassDragPrefetchPolicy.MinEdgeGuardPx,
            GlassDragPrefetchPolicy.ComputeEdgeGuardPx(0, 224));
        Assert.Equal(GlassDragPrefetchPolicy.MinEdgeGuardPx,
            GlassDragPrefetchPolicy.ComputeEdgeGuardPx(double.NaN, 224));
        Assert.Equal(112, GlassDragPrefetchPolicy.ComputeEdgeGuardPx(1500, 224));
        Assert.Equal(GlassDragPrefetchPolicy.MaxEdgeGuardPx,
            GlassDragPrefetchPolicy.ComputeEdgeGuardPx(5000, 224));
        Assert.Equal(112, GlassDragPrefetchPolicy.ComputeEdgeGuardPx(5000, 144));
    }

    [Fact]
    public void IsComfortablyInside_HonorsScreenEdgesAndGuardDistance()
    {
        // Card inside atlas with >= 80px margin on all sides
        Assert.True(GlassDragPrefetchPolicy.IsComfortablyInside(
            x: 200, y: 200, width: 250, height: 140,
            atlasX: 100, atlasY: 100, atlasWidth: 460, atlasHeight: 340,
            screenLeft: 0, screenTop: 0, screenRight: 1920, screenBottom: 1080,
            guardPx: 80));

        // Card within 50px of right atlas edge -> triggers prefetch
        Assert.False(GlassDragPrefetchPolicy.IsComfortablyInside(
            x: 260, y: 200, width: 250, height: 140,
            atlasX: 100, atlasY: 100, atlasWidth: 460, atlasHeight: 340,
            screenLeft: 0, screenTop: 0, screenRight: 1920, screenBottom: 1080,
            guardPx: 80));

        // Atlas already pinned to left screen boundary -> no useless prefetch needed on left edge
        Assert.True(GlassDragPrefetchPolicy.IsComfortablyInside(
            x: 10, y: 200, width: 250, height: 140,
            atlasX: 0, atlasY: 100, atlasWidth: 460, atlasHeight: 340,
            screenLeft: 0, screenTop: 0, screenRight: 1920, screenBottom: 1080,
            guardPx: 80));
    }

    [Fact]
    public void StepCriticallyDampedSpring_ConvergesSmoothlyWithoutOvershoot()
    {
        double value = -55.0;
        double velocity = 0.0;
        const double target = -41.0;

        for (int frame = 0; frame < 144; frame++)
        {
            double prev = value;
            (value, velocity) = GlassDragPrefetchPolicy.StepCriticallyDampedSpring(
                value, velocity, target, omega: 16.0, dt: 1.0 / 144.0, settleEpsilon: 0.02);
            Assert.True(value >= prev - 1e-9, "Critically damped spring must move monotonically toward target.");
            Assert.True(value <= target + 1e-9, "Critically damped spring must never overshoot target.");
        }

        Assert.Equal(target, value);
        Assert.Equal(0.0, velocity);
    }
}
