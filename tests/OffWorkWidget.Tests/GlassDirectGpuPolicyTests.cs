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

    [Fact]
    public void IsDirectGpuFrameUnchanged_DetectsBackgroundWindowSlideEvenWhenSerialUnchanged()
    {
        // Exact match -> unchanged
        Assert.True(GlassDirectGpuPolicy.IsDirectGpuFrameUnchanged(
            compareScene: true, previousIsDirectGpu: true, presenterSynced: true,
            previousWidth: 420, previousHeight: 238, captureWidth: 420, captureHeight: 238,
            sameSingleWindow: true,
            previousSerial: 42, candidateSerial: 42,
            previousSrcX: 200, previousSrcY: 120,
            candidateSrcX: 200, candidateSrcY: 120,
            previousLayoutStamp: 1001UL, candidateLayoutStamp: 1001UL));

        // Background window slid horizontally under stationary widget (serial unchanged, SrcX shifted 12px) -> MUST re-copy!
        Assert.False(GlassDirectGpuPolicy.IsDirectGpuFrameUnchanged(
            compareScene: true, previousIsDirectGpu: true, presenterSynced: true,
            previousWidth: 420, previousHeight: 238, captureWidth: 420, captureHeight: 238,
            sameSingleWindow: true,
            previousSerial: 42, candidateSerial: 42,
            previousSrcX: 200, previousSrcY: 120,
            candidateSrcX: 188, candidateSrcY: 120,
            previousLayoutStamp: 1001UL, candidateLayoutStamp: 1002UL));

        // Vertical slide -> MUST re-copy!
        Assert.False(GlassDirectGpuPolicy.IsDirectGpuFrameUnchanged(
            compareScene: true, previousIsDirectGpu: true, presenterSynced: true,
            previousWidth: 420, previousHeight: 238, captureWidth: 420, captureHeight: 238,
            sameSingleWindow: true,
            previousSerial: 42, candidateSerial: 42,
            previousSrcX: 200, previousSrcY: 120,
            candidateSrcX: 200, candidateSrcY: 115,
            previousLayoutStamp: 1001UL, candidateLayoutStamp: 1001UL));
    }

    [Fact]
    public void ShouldReadbackDirectGpuMetrics_ThrottlesStationaryVideoWhileVerifyingFirstAndLayoutChanges()
    {
        // First DirectGPU frame always verifies once even if SampleMetrics is false
        Assert.True(GlassDirectGpuPolicy.ShouldReadbackDirectGpuMetrics(
            sampleMetricsRequested: false, isFirstDirectGpuFrame: true,
            metricsIntervalElapsed: false, layoutChanged: false));

        // Stationary video/scroll frame within 200ms metrics interval -> skip D3D11_MAP_READ stall
        Assert.False(GlassDirectGpuPolicy.ShouldReadbackDirectGpuMetrics(
            sampleMetricsRequested: true, isFirstDirectGpuFrame: false,
            metricsIntervalElapsed: false, layoutChanged: false));

        // Interval elapsed -> allow throttled metrics readback
        Assert.True(GlassDirectGpuPolicy.ShouldReadbackDirectGpuMetrics(
            sampleMetricsRequested: true, isFirstDirectGpuFrame: false,
            metricsIntervalElapsed: true, layoutChanged: false));

        // Layout changed (window switch) -> sample immediately when requested
        Assert.True(GlassDirectGpuPolicy.ShouldReadbackDirectGpuMetrics(
            sampleMetricsRequested: true, isFirstDirectGpuFrame: false,
            metricsIntervalElapsed: false, layoutChanged: true));

        // Fast drag (SampleMetrics=false) on subsequent frame -> never read back
        Assert.False(GlassDirectGpuPolicy.ShouldReadbackDirectGpuMetrics(
            sampleMetricsRequested: false, isFirstDirectGpuFrame: false,
            metricsIntervalElapsed: true, layoutChanged: true));
    }

    [Fact]
    public void IsInsideOpaqueCornerSafeBounds_AllowsMaximizedAndEdges_RejectsOnlyFourCorners()
    {
        // Maximized window has square corners -> right up to top-left (0,0) is safe
        Assert.True(GlassDirectGpuPolicy.IsInsideOpaqueCornerSafeBounds(
            0, 0, 1920, 1080, 0, 0, 400, 220, isMaximized: true, cornerInset: 12));

        // Non-maximized window: flush along top edge (away from corners) is safe!
        Assert.True(GlassDirectGpuPolicy.IsInsideOpaqueCornerSafeBounds(
            100, 100, 1500, 900, 400, 100, 800, 320, isMaximized: false, cornerInset: 12));

        // Non-maximized window: flush along right edge (middle Y) is safe!
        Assert.True(GlassDirectGpuPolicy.IsInsideOpaqueCornerSafeBounds(
            100, 100, 1500, 900, 1100, 300, 1500, 520, isMaximized: false, cornerInset: 12));

        // Non-maximized window: intersecting top-left rounded corner square MUST be rejected
        Assert.False(GlassDirectGpuPolicy.IsInsideOpaqueCornerSafeBounds(
            100, 100, 1500, 900, 104, 104, 504, 324, isMaximized: false, cornerInset: 12));

        // Non-maximized window: intersecting bottom-right rounded corner square MUST be rejected
        Assert.False(GlassDirectGpuPolicy.IsInsideOpaqueCornerSafeBounds(
            100, 100, 1500, 900, 1100, 684, 1496, 896, isMaximized: false, cornerInset: 12));
    }

    [Fact]
    public void CanVerifyOpaqueForDirectGpu_AllowsForceOpaqueWgcOnlyWhenPresenterIgnoresAlpha()
    {
        // Win32/Electron/Chromium solid window writing RGB with A=0 (forceOpaqueWgc=true):
        // Safe for VRAM DirectGPU ONLY when CompositionDrawingSurface uses DirectXAlphaMode.Ignore
        Assert.True(GlassDirectGpuPolicy.CanVerifyOpaqueForDirectGpu(
            requiresAlpha: false, cornerOnlyTransparent: false, forceOpaqueWgc: true,
            presenterIgnoresAlpha: true, blackOverlay: false, isFloatingToolOverlay: false, isKnownOverlay: false));

        // Premultiplied fallback surface MUST reject forceOpaqueWgc from DirectGPU to prevent black/white flash
        Assert.False(GlassDirectGpuPolicy.CanVerifyOpaqueForDirectGpu(
            requiresAlpha: false, cornerOnlyTransparent: false, forceOpaqueWgc: true,
            presenterIgnoresAlpha: false, blackOverlay: false, isFloatingToolOverlay: false, isKnownOverlay: false));

        // Rounded corner-only transparency qualifies when not an overlay
        Assert.True(GlassDirectGpuPolicy.CanVerifyOpaqueForDirectGpu(
            requiresAlpha: true, cornerOnlyTransparent: true, forceOpaqueWgc: false,
            presenterIgnoresAlpha: true, blackOverlay: false, isFloatingToolOverlay: false, isKnownOverlay: false));

        // Overlays never qualify
        Assert.False(GlassDirectGpuPolicy.CanVerifyOpaqueForDirectGpu(
            requiresAlpha: false, cornerOnlyTransparent: false, forceOpaqueWgc: false,
            presenterIgnoresAlpha: true, blackOverlay: true, isFloatingToolOverlay: false, isKnownOverlay: false));
    }
}
