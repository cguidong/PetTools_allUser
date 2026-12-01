using OffWorkWidget;
using Xunit;

namespace OffWorkWidget.Tests;

public sealed class GlassDirectGpuPolicyTests
{
    [Fact]
    public void CanUseDirectGpuFastPath_AllowsOnlyVerifiedOpaqueWgcWindows()
    {
        Assert.True(GlassDirectGpuPolicy.CanUseDirectGpuFastPath(
            allowBorderlessWgc: true,
            usingScreenCapture: false,
            isTrayOverflow: false,
            requiresAlpha: false,
            isFloatingToolOverlay: false,
            isKnownOverlay: false,
            verifiedOpaque: true));

        // Unverified first frame must fall through to alpha/black validation first
        Assert.False(GlassDirectGpuPolicy.CanUseDirectGpuFastPath(true, false, false, false, false, false, false));
        // Transparent/layered window must never bypass alpha compositing
        Assert.False(GlassDirectGpuPolicy.CanUseDirectGpuFastPath(true, false, false, true, false, false, true));
        // Floating tool overlay (e.g. Thunder/speed ball) must never take direct GPU path
        Assert.False(GlassDirectGpuPolicy.CanUseDirectGpuFastPath(true, false, false, false, true, false, true));
        // Win10 screen capture mode uses DXGI path instead
        Assert.False(GlassDirectGpuPolicy.CanUseDirectGpuFastPath(true, true, false, false, false, false, true));
    }

    [Fact]
    public void TryComputeSourceCrop_ValidatesBoundsStrictly()
    {
        Assert.True(GlassDirectGpuPolicy.TryComputeSourceCrop(
            frameOriginX: 100, frameOriginY: 50, surfaceWidth: 1200, surfaceHeight: 800,
            targetLeft: 300, targetTop: 200, targetWidth: 500, targetHeight: 400,
            out int srcX, out int srcY));
        Assert.Equal(200, srcX);
        Assert.Equal(150, srcY);

        // Out of right edge -> rejected
        Assert.False(GlassDirectGpuPolicy.TryComputeSourceCrop(
            frameOriginX: 100, frameOriginY: 50, surfaceWidth: 1200, surfaceHeight: 800,
            targetLeft: 900, targetTop: 200, targetWidth: 500, targetHeight: 400,
            out _, out _));

        // Negative origin -> rejected
        Assert.False(GlassDirectGpuPolicy.TryComputeSourceCrop(
            frameOriginX: 100, frameOriginY: 50, surfaceWidth: 1200, surfaceHeight: 800,
            targetLeft: 90, targetTop: 200, targetWidth: 500, targetHeight: 400,
            out _, out _));
    }
}
