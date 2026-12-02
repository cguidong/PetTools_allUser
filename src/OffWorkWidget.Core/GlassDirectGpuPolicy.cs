using System;

namespace OffWorkWidget;

// Pure, WinUI-free eligibility and geometry math for the zero-readback VRAM-to-VRAM WGC fast path.
public static class GlassDirectGpuPolicy
{
    public static bool CanUseDirectGpuFastPath(
        bool allowBorderlessWgc,
        bool usingScreenCapture,
        bool isTrayOverflow,
        bool requiresAlpha,
        bool isFloatingToolOverlay,
        bool isKnownOverlay,
        bool verifiedOpaque)
    {
        return allowBorderlessWgc &&
               !usingScreenCapture &&
               !isTrayOverflow &&
               !requiresAlpha &&
               !isFloatingToolOverlay &&
               !isKnownOverlay &&
               verifiedOpaque;
    }

    public static bool RectContains(
        int outerLeft, int outerTop, int outerRight, int outerBottom,
        int innerLeft, int innerTop, int innerRight, int innerBottom)
    {
        return innerLeft >= outerLeft &&
               innerTop >= outerTop &&
               innerRight <= outerRight &&
               innerBottom <= outerBottom &&
               innerRight > innerLeft &&
               innerBottom > innerTop;
    }

    /// <summary>
    /// Checks whether the target rect stays strictly inside a window's opaque interior while
    /// avoiding only its four Win11 rounded-corner squares (rather than banning the entire 12px
    /// border strip, which previously disqualified edge-snapped widgets over maximized apps).
    /// Maximized windows have square corners (cornerInset = 0) and always qualify right up to the edge.
    /// </summary>
    public static bool IsInsideOpaqueCornerSafeBounds(
        int winLeft, int winTop, int winRight, int winBottom,
        int targetLeft, int targetTop, int targetRight, int targetBottom,
        bool isMaximized,
        int cornerInset = 12)
    {
        if (!RectContains(winLeft, winTop, winRight, winBottom, targetLeft, targetTop, targetRight, targetBottom))
            return false;
        if (isMaximized || cornerInset <= 0)
            return true;

        int inset = Math.Min(cornerInset, Math.Min((winRight - winLeft) / 2, (winBottom - winTop) / 2));
        bool nearLeft = targetLeft < winLeft + inset;
        bool nearRight = targetRight > winRight - inset;
        bool nearTop = targetTop < winTop + inset;
        bool nearBottom = targetBottom > winBottom - inset;

        // Reject ONLY if target intersects one of the four corner squares.
        return !((nearLeft && nearTop) || (nearRight && nearTop) || (nearLeft && nearBottom) || (nearRight && nearBottom));
    }

    /// <summary>
    /// Determines whether a solid non-layered WGC window whose GPU backbuffer writes valid RGB with A=0
    /// (Win32/GDI/Electron/Chromium/Qt/Skia) may use the zero-readback DirectGPU VRAM fast path.
    /// Safe ONLY when the presenter's CompositionDrawingSurface uses DirectXAlphaMode.Ignore (so DComp
    /// forces alpha=1.0 in VRAM); Premultiplied fallback MUST stay on the CPU alpha-forcing path.
    /// </summary>
    public static bool CanVerifyOpaqueForDirectGpu(
        bool requiresAlpha,
        bool cornerOnlyTransparent,
        bool forceOpaqueWgc,
        bool presenterIgnoresAlpha,
        bool blackOverlay,
        bool isFloatingToolOverlay,
        bool isKnownOverlay)
    {
        if (blackOverlay || isFloatingToolOverlay || isKnownOverlay) return false;
        if (forceOpaqueWgc && !presenterIgnoresAlpha) return false;
        return !requiresAlpha || cornerOnlyTransparent;
    }

    public static bool TryComputeSourceCrop(
        int frameOriginX, int frameOriginY, int surfaceWidth, int surfaceHeight,
        int targetLeft, int targetTop, int targetWidth, int targetHeight,
        out int srcX, out int srcY)
    {
        srcX = targetLeft - frameOriginX;
        srcY = targetTop - frameOriginY;
        return targetWidth > 0 &&
               targetHeight > 0 &&
               srcX >= 0 &&
               srcY >= 0 &&
               (long)srcX + targetWidth <= surfaceWidth &&
               (long)srcY + targetHeight <= surfaceHeight;
    }

    // A moving background window beneath a stationary widget keeps its WGC frame serial unchanged
    // while its crop offset (SrcX, SrcY) shifts every frame; all crop coordinates and layout stamp
    // must match before skipping a DirectGPU VRAM copy.
    public static bool IsDirectGpuFrameUnchanged(
        bool compareScene,
        bool previousIsDirectGpu,
        bool presenterSynced,
        int previousWidth, int previousHeight,
        int captureWidth, int captureHeight,
        bool sameSingleWindow,
        long previousSerial, long candidateSerial,
        int previousSrcX, int previousSrcY,
        int candidateSrcX, int candidateSrcY,
        ulong previousLayoutStamp, ulong candidateLayoutStamp)
    {
        return compareScene &&
               previousIsDirectGpu &&
               presenterSynced &&
               previousWidth == captureWidth &&
               previousHeight == captureHeight &&
               sameSingleWindow &&
               previousSerial == candidateSerial &&
               previousSrcX == candidateSrcX &&
               previousSrcY == candidateSrcY &&
               previousLayoutStamp == candidateLayoutStamp;
    }

    // DirectGPU must verify its first frame once for empty-surface safety, then throttle
    // CPU luminance readbacks to MetricsRefreshMilliseconds (or layout transitions) so
    // stationary 60-144Hz video/scroll never degrades into per-frame D3D11_MAP_READ stalls.
    public static bool ShouldReadbackDirectGpuMetrics(
        bool sampleMetricsRequested,
        bool isFirstDirectGpuFrame,
        bool metricsIntervalElapsed,
        bool layoutChanged)
    {
        if (isFirstDirectGpuFrame) return true;
        return sampleMetricsRequested && (metricsIntervalElapsed || layoutChanged);
    }
}
