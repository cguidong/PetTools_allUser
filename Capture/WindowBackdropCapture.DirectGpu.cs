using System;
using System.Collections.Generic;
using System.Text;

namespace OffWorkWidget.WinUI;

internal static partial class WindowBackdropCapture
{
    // Zero-readback fast path probe: succeeds ONLY when the topmost visible window beneath the widget
    // is a verified-opaque WGC window whose solid coverage 100% contains the target capture rect.
    internal static bool TryAcquireDirectGpuCandidate(IntPtr excludedHandle, int targetX, int targetY, int width, int height,
        ulong? precomputedLayoutStamp, out DirectGpuCandidate candidate,
        out ulong computedLayoutStamp, out ulong computedSceneOrder)
    {
        candidate = default;
        computedLayoutStamp = precomputedLayoutStamp ?? 0;
        computedSceneOrder = 0;
        if (!AllowBorderlessWgc || ScreenCaptureExperiment.Enabled || ScreenCaptureExperiment.RemoteEnabled) return false;
        if (!CompositorWindowCapture.HasAnyVerifiedOpaqueSource) return false;
        if (width <= 0 || height <= 0 || (long)width * height > 8_000_000) return false;

        var target = new Rect(targetX, targetY, checked(targetX + width), checked(targetY + height));
        bool computeStamp = !precomputedLayoutStamp.HasValue;
        ulong stamp = 14695981039346656037UL;
        ulong stack = stamp;
        void Mix(long value) { unchecked { stamp = (stamp ^ (ulong)value) * 1099511628211UL; } }

        bool passedSelf = false;
        IntPtr firstWindow = IntPtr.Zero;
        int firstExStyle = 0;
        string firstClass = string.Empty;
        bool abortedToDesktop = false;
        var clsBuf = new StringBuilder(64);

        EnumWindows((window, _) =>
        {
            if (!passedSelf) { if (window == excludedHandle) passedSelf = true; return true; }
            if (window == excludedHandle) return true;
            if (!GetWindowRect(window, out Rect nativeHit) || !Intersect(target, nativeHit, out Rect _)) return true;
            if (!IsWindowAvailable(window)) return true;
            if (IsDesktopWindow(window))
            {
                if (IsDesktopShellHost(window))
                {
                    if (firstWindow == IntPtr.Zero) abortedToDesktop = true;
                    return false;
                }
                return true;
            }
            if (!GetWindowVisualBounds(window, out Rect bounds) || !Intersect(target, bounds, out Rect _)) return true;
            if (computeStamp)
            {
                Mix(window.ToInt64());
                unchecked { stack = (stack ^ (ulong)window.ToInt64()) * 1099511628211UL; }
                Mix(bounds.Left); Mix(bounds.Top); Mix(bounds.Right); Mix(bounds.Bottom);
            }
            if (firstWindow != IntPtr.Zero || abortedToDesktop)
                return computeStamp;

            int candExStyle = GetWindowLong(window, -20);
            clsBuf.Clear();
            GetClassName(window, clsBuf, clsBuf.Capacity);
            string candClass = clsBuf.ToString();
            int candW = bounds.Right - bounds.Left;
            int candH = bounds.Bottom - bounds.Top;
            if (OverlayFilterPolicy.ShouldSkipBeforeCapture(candExStyle, candClass,
                IsKnownCaptureOverlayWindow(window, width: candW, height: candH)))
                return true;
            if (IsHungAppWindow(window))
            {
                abortedToDesktop = true;
                return computeStamp;
            }
            firstWindow = window;
            firstExStyle = candExStyle;
            firstClass = candClass;
            return computeStamp;
        }, IntPtr.Zero);

        if (computeStamp)
        {
            computedLayoutStamp = stamp;
            computedSceneOrder = stack;
        }

        if (abortedToDesktop || firstWindow == IntPtr.Zero) return false;
        if (!CompositorWindowCapture.IsSourceVerifiedOpaque(firstWindow)) return false;

        // Maximized windows have square corners (cornerInset = 0) so edge-snapped widgets over maximized
        // browsers/IDEs/videos stay on pure VRAM-to-VRAM DirectGPU; non-maximized windows guard only
        // their four 12x12 Win11 rounded-corner squares rather than banning the entire border strip.
        if (!GetWindowVisualBounds(firstWindow, out Rect visualBounds) ||
            !GlassDirectGpuPolicy.IsInsideOpaqueCornerSafeBounds(
                visualBounds.Left, visualBounds.Top, visualBounds.Right, visualBounds.Bottom,
                target.Left, target.Top, target.Right, target.Bottom,
                isMaximized: IsZoomed(firstWindow), cornerInset: 12))
            return false;

        int firstW = visualBounds.Right - visualBounds.Left;
        int firstH = visualBounds.Bottom - visualBounds.Top;
        bool requiresAlpha = OverlayFilterPolicy.RequiresAlphaFromStyle(firstExStyle, firstClass);
        if (!GlassDirectGpuPolicy.CanUseDirectGpuFastPath(
            AllowBorderlessWgc,
            ScreenCaptureExperiment.Enabled || ScreenCaptureExperiment.RemoteEnabled,
            IsTrayOverflowWindow(firstWindow),
            requiresAlpha,
            OverlayFilterPolicy.IsFloatingToolOverlayCandidate(firstExStyle),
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

        ulong layout = precomputedLayoutStamp ?? computedLayoutStamp;
        candidate = new DirectGpuCandidate(firstWindow, lease, srcX, srcY, gpuSerial, layout);
        return true;
    }
}
