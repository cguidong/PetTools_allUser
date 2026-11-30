using OffWorkWidget.WinUI;
using Xunit;

namespace OffWorkWidget.Tests;

public sealed class WidgetGeometryAndTypographyTests
{
    [Fact]
    public void TypographyMetrics_AtNormalAndLargeScale_StayPixelIdenticalToReference()
    {
        var at100 = WidgetTypographyMetrics.Compute(effectiveScale: 1.0, physicalScale: 0.75, dpi: 1.0);
        var at125 = WidgetTypographyMetrics.Compute(effectiveScale: 1.25, physicalScale: 0.9375, dpi: 1.0);

        Assert.Equal(0.0, at100.SmallScaleT);
        Assert.Equal(0.0, at125.SmallScaleT);
        Assert.Equal(WidgetTypographyMetrics.SnapToDpi(18, 0.75, 1.0), at100.BodyVerticalMargin);
        Assert.Equal(WidgetTypographyMetrics.SnapToDpi(3, 0.75, 1.0), at100.CountdownTopMargin);
        Assert.Equal(WidgetTypographyMetrics.SnapToDpi(8, 0.75, 1.0), at100.CountdownBottomMargin);
        Assert.Equal(WidgetTypographyMetrics.SnapToDpi(7, 0.75, 1.0), at100.StatsVerticalPadding);
    }

    [Fact]
    public void TypographyMetrics_AtSmallScale_SmoothlyCompressesVerticalMarginsToPreventClipping()
    {
        var at50 = WidgetTypographyMetrics.Compute(effectiveScale: 0.5, physicalScale: 0.375, dpi: 1.0);
        Assert.Equal(1.0, at50.SmallScaleT);
        Assert.Equal(WidgetTypographyMetrics.SnapToDpi(10, 0.375, 1.0), at50.BodyVerticalMargin);
        Assert.Equal(WidgetTypographyMetrics.SnapToDpi(1, 0.375, 1.0), at50.CountdownTopMargin);
        Assert.Equal(WidgetTypographyMetrics.SnapToDpi(3, 0.375, 1.0), at50.CountdownBottomMargin);
        Assert.Equal(WidgetTypographyMetrics.SnapToDpi(4, 0.375, 1.0), at50.StatsVerticalPadding);
    }

    [Fact]
    public void RoundedRectHitTest_ExcludesOuterCornersAndIncludesInterior()
    {
        // 300x150 rounded rect with radius 30
        Assert.False(Win32WindowGeometry.IsOutsideRoundedRect(150, 75, 300, 150, 30));
        Assert.False(Win32WindowGeometry.IsOutsideRoundedRect(30, 0, 300, 150, 30));
        // Extreme top-left corner (1, 1) is outside radius-30 arc (dx=29, dy=29, 29^2+29^2 > 30^2)
        Assert.True(Win32WindowGeometry.IsOutsideRoundedRect(1, 1, 300, 150, 30));
        Assert.True(Win32WindowGeometry.IsOutsideRoundedRect(-1, 50, 300, 150, 30));
        Assert.True(Win32WindowGeometry.IsOutsideRoundedRect(300, 50, 300, 150, 30));
    }

    [Fact]
    public void ClampToWorkArea_KeepsWindowInsideMonitorBounds()
    {
        var (x1, y1) = Win32WindowGeometry.ClampToWorkArea(-100, -50, 300, 150, 0, 0, 1920, 1040);
        Assert.Equal((0, 0), (x1, y1));

        var (x2, y2) = Win32WindowGeometry.ClampToWorkArea(1800, 1000, 300, 150, 0, 0, 1920, 1040);
        Assert.Equal((1620, 890), (x2, y2));
    }

    [Fact]
    public void MapMonitorWallpaperPixel_HandlesPrimaryAndNegativeHeterogeneousSecondaryMonitors()
    {
        // Primary monitor (0,0, 2560x1440) matching decoded wallpaper 2560x1440 -> 1:1 exact
        Assert.Equal((1234, 567), Win32WindowGeometry.MapMonitorWallpaperPixel(1234, 567, 0, 0, 2560, 1440, 2560, 1440));

        // Secondary monitor to the left (-1920,0, 1920x1080) with 2560x1440 wallpaper -> maps smoothly
        Assert.Equal((0, 0), Win32WindowGeometry.MapMonitorWallpaperPixel(-1920, 0, -1920, 0, 1920, 1080, 2560, 1440));
        Assert.Equal((1280, 720), Win32WindowGeometry.MapMonitorWallpaperPixel(-960, 540, -1920, 0, 1920, 1080, 2560, 1440));
        Assert.Equal((2559, 1439), Win32WindowGeometry.MapMonitorWallpaperPixel(-1, 1079, -1920, 0, 1920, 1080, 2560, 1440));
    }
}
