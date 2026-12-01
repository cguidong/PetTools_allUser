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
}
