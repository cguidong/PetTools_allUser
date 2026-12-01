using System;
using System.Collections.Generic;
using System.Text;

namespace OffWorkWidget.WinUI;

internal static partial class WindowBackdropCapture
{
    // Zero-readback fast path probe: succeeds ONLY when the topmost visible window beneath the widget
    // is a verified-opaque WGC window whose solid coverage 100% contains the target capture rect.
    internal static bool TryAcquireDirectGpuCandidate(IntPtr excludedHandle, int targetX, int targetY, int width, int height,
        ulong? precomputedLayoutStamp, out DirectGpuCandidate candidate)
    {
        candidate = default;
        if (!AllowBorderlessWgc || ScreenCaptureExperiment.Enabled || ScreenCaptureExperiment.RemoteEnabled) return false;
        if (!CompositorWindowCapture.HasAnyVerifiedOpaqueSource) return false;
        if (width <= 0 || height <= 0 || (long)width * height > 8_000_000) return false;

        var target = new Rect(targetX, targetY, checked(targetX + width), checked(targetY + height));
        bool passedSelf = false;
        IntPtr firstWindow = IntPtr.Zero;
        bool abortedToDesktop = false;

        EnumWindows((window, _) =>
        {
            if (!passedSelf) { if (window == excludedHandle) passedSelf = true; return true; }
            if (window == excludedHandle) return true;
            if (!GetWindowRect(window, out Rect nativeHit) || !Intersect(target, nativeHit, out Rect _)) return true;
            if (!IsWindowAvailable(window)) return true;
            if (IsDesktopWindow(window))
            {
                if (IsDesktopShellHost(window)) { abortedToDesktop = true; return false; }
                return true;
            }
            if (!GetWindowVisualBounds(window, out Rect bounds) || !Intersect(target, bounds, out Rect _)) return true;
            int candExStyle = GetWindowLong(window, -20);
            var cls = new StringBuilder(64);
            GetClassName(window, cls, cls.Capacity);
            string candClass = cls.ToString();
            int candW = bounds.Right - bounds.Left;
            int candH = bounds.Bottom - bounds.Top;
            if (OverlayFilterPolicy.ShouldSkipBeforeCapture(candExStyle, candClass,
                IsKnownCaptureOverlayWindow(window, width: candW, height: candH)))
                return true;
            if (IsHungAppWindow(window)) { abortedToDesktop = true; return false; }
            firstWindow = window;
            return false;
        }, IntPtr.Zero);

        if (abortedToDesktop || firstWindow == IntPtr.Zero) return false;
        if (!CompositorWindowCapture.IsSourceVerifiedOpaque(firstWindow)) return false;

        // Inset 12px from visualBounds so Win11 8px rounded corners never bypass alpha compositing,
        // while the solid interior of Chrome/Edge/VS Code/Explorer/Win32 apps runs pure VRAM-to-VRAM.
        const int cornerGuardInset = 12;
        if (!GetWindowVisualBounds(firstWindow, out Rect visualBounds) ||
            !GlassDirectGpuPolicy.RectContains(
                visualBounds.Left + cornerGuardInset, visualBounds.Top + cornerGuardInset,
                visualBounds.Right - cornerGuardInset, visualBounds.Bottom - cornerGuardInset,
                target.Left, target.Top, target.Right, target.Bottom))
            return false;

        int firstW = visualBounds.Right - visualBounds.Left;
        int firstH = visualBounds.Bottom - visualBounds.Top;
        int exStyle = GetWindowLong(firstWindow, -20);
        var windowClass = new StringBuilder(64);
        GetClassName(firstWindow, windowClass, windowClass.Capacity);
        string classText = windowClass.ToString();
        bool requiresAlpha = OverlayFilterPolicy.RequiresAlphaFromStyle(exStyle, classText);
        if (!GlassDirectGpuPolicy.CanUseDirectGpuFastPath(
            AllowBorderlessWgc,
            ScreenCaptureExperiment.Enabled || ScreenCaptureExperiment.RemoteEnabled,
            IsTrayOverflowWindow(firstWindow),
            requiresAlpha,
            OverlayFilterPolicy.IsFloatingToolOverlayCandidate(exStyle),
            IsKnownCaptureOverlayWindow(firstWindow, width: firstW, height: firstH),
            CompositorWindowCapture.IsSourceVerifiedOpaque(firstWindow)))
            return false;

        if (!GetWindowRect(firstWindow, out Rect nativeBounds)) return false;
        var coverage = new List<Rect>();
        AddScreenCoverage(ReadWindowCoverage(firstWindow, nativeBounds.Right - nativeBounds.Left,
            nativeBounds.Bottom - nativeBounds.Top, true), nativeBounds, coverage);
        bool fullyCovered = false;
        foreach (Rect r in coverage)
        {
            if (GlassDirectGpuPolicy.RectContains(r.Left, r.Top, r.Right, r.Bottom,
                target.Left, target.Top, target.Right, target.Bottom))
            { fullyCovered = true; break; }
        }
        if (!fullyCovered) return false;

        if (!CompositorWindowCapture.TryAcquireDirectGpuFrame(firstWindow, out var lease, out long gpuSerial) || lease == null)
            return false;

        if (!TryGetCompositorBounds(firstWindow, lease.Width, lease.Height, out Rect compBounds) ||
            !GlassDirectGpuPolicy.TryComputeSourceCrop(compBounds.Left, compBounds.Top, lease.Width, lease.Height,
                targetX, targetY, width, height, out int srcX, out int srcY))
        {
            lease.Dispose();
            return false;
        }

        ulong layout = precomputedLayoutStamp ?? GetLayoutStamp(excludedHandle, targetX, targetY, width, height);
        candidate = new DirectGpuCandidate(firstWindow, lease, srcX, srcY, gpuSerial, layout);
        return true;
    }
}
