using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Imaging;

namespace OffWorkWidget.WinUI;

// Call on a worker thread: PrintWindow is synchronous and depends on the source app.
// Captures windows below the widget, and seamless desktop wallpaper for uncovered areas.
internal static partial class WindowBackdropCapture
{

    internal sealed class Frame
    {
        internal int Width { get; init; }
        internal int Height { get; init; }
        internal byte[] PixelsBGRA { get; init; } = Array.Empty<byte>();
        internal int CapturedWindows { get; init; }
        internal string? Error { get; init; }
        internal bool PendingRegion { get; init; }
        internal bool LiveUpdates { get; init; }
        internal int ScreenX { get; init; }
        internal int ScreenY { get; init; }
        internal ulong LayoutStamp { get; init; }
        internal IntPtr[] SourceWindows { get; init; } = Array.Empty<IntPtr>();
        internal bool IsDirectGpu { get; init; }
        internal long DirectGpuSerial { get; init; }
        internal bool Success => Error == null && (PixelsBGRA.Length != 0 || IsDirectGpu);
    }

    internal readonly struct DirectGpuCandidate : IDisposable
    {
        internal readonly IntPtr Window;
        internal readonly CompositorWindowCapture.GpuFrameLease Lease;
        internal readonly int SrcX, SrcY;
        internal readonly long GpuSerial;
        internal readonly ulong LayoutStamp;
        internal DirectGpuCandidate(IntPtr window, CompositorWindowCapture.GpuFrameLease lease,
            int srcX, int srcY, long gpuSerial, ulong layoutStamp)
        {
            Window = window; Lease = lease; SrcX = srcX; SrcY = srcY;
            GpuSerial = gpuSerial; LayoutStamp = layoutStamp;
        }
        public void Dispose() => Lease?.Dispose();
    }

    // Zero-readback fast path probe: succeeds ONLY when the topmost visible window beneath the widget
    // is a verified-opaque WGC window whose solid coverage 100% contains the target capture rect.
    internal static bool TryAcquireDirectGpuCandidate(IntPtr excludedHandle, int targetX, int targetY, int width, int height,
        ulong? precomputedLayoutStamp, out DirectGpuCandidate candidate)
    {
        candidate = default;
        if (!AllowBorderlessWgc || ScreenCaptureExperiment.Enabled || ScreenCaptureExperiment.RemoteEnabled) return false;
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
            if (IsHungAppWindow(window)) { abortedToDesktop = true; return false; }
            var cls = new StringBuilder(64);
            GetClassName(window, cls, cls.Capacity);
            if (OverlayFilterPolicy.IsShadowWindowClass(cls.ToString())) return true;
            firstWindow = window;
            return false;
        }, IntPtr.Zero);

        if (abortedToDesktop || firstWindow == IntPtr.Zero) return false;

        if (!GetWindowVisualBounds(firstWindow, out Rect visualBounds) ||
            !GlassDirectGpuPolicy.RectContains(visualBounds.Left, visualBounds.Top, visualBounds.Right, visualBounds.Bottom,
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

    // Geometry-only probe: no PrintWindow, graphics device creation or pixel readback.
    internal static ulong GetLayoutStamp(IntPtr excludedHandle, int x, int y, int width, int height)
        => GetLayoutStamp(excludedHandle, x, y, width, height, out _);

    internal static ulong GetLayoutStamp(IntPtr excludedHandle, int x, int y, int width, int height, out ulong order)
    {
        ulong stamp = 14695981039346656037UL;
        ulong stack = stamp;
        bool passedSelf = false;
        var target = new Rect(x, y, x + width, y + height);
        void Mix(long value) { unchecked { stamp = (stamp ^ (ulong)value) * 1099511628211UL; } }
        EnumWindows((window, _) =>
        {
            if (!passedSelf) { if (window == excludedHandle) passedSelf = true; return true; }
            if (!IsWindowVisible(window) || IsIconic(window)) return true;
            // Reject off-target windows with the cheap screen rect before asking DWM;
            // the extended-frame query is a synchronous cross-process call.
            if (!GetWindowRect(window, out Rect native) || !Intersect(target, native, out Rect _)) return true;
            if (IsDesktopWindow(window))
            {
                // During Show Desktop (Win+D), Windows raises the desktop host (WorkerW/Progman
                // owning SHELLDLL_DefView) above windows that stay unminimized (e.g. apps with
                // open modal dialogs such as SSMS). Stop here so windows behind the desktop
                // are neither hashed nor sampled.
                if (!IsCloaked(window) && IsDesktopShellHost(window)) return false;
                return true;
            }
            if (IsCloaked(window) || !GetWindowVisualBounds(window, out Rect bounds) || !Intersect(target, bounds, out Rect overlap)) return true;
            Mix(window.ToInt64());
            unchecked { stack = (stack ^ (ulong)window.ToInt64()) * 1099511628211UL; }
            Mix(bounds.Left); Mix(bounds.Top); Mix(bounds.Right); Mix(bounds.Bottom);
            return true;
        }, IntPtr.Zero);
        order = stack;
        return stamp;
    }

    // A pending replacement must not keep pixels from a source that left the desktop.
    internal static bool CanReuseFrame(Frame frame) => Array.TrueForAll(frame.SourceWindows, IsWindowAvailable);

    // Even a desktop-only snapshot becomes stale when a window enters its screen region.
    internal static bool CanReuseFrame(Frame frame, IntPtr excludedHandle, int x, int y, int width, int height) =>
        !frame.PendingRegion && frame.ScreenX == x && frame.ScreenY == y &&
        frame.Width == width && frame.Height == height && CanReuseFrame(frame) &&
        frame.LayoutStamp == GetLayoutStamp(excludedHandle, x, y, width, height);

    internal static bool FrameCovers(Frame frame, int x, int y, int width, int height) =>
        frame.Success && width > 0 && height > 0 && x >= frame.ScreenX && y >= frame.ScreenY &&
        (long)x + width <= (long)frame.ScreenX + frame.Width &&
        (long)y + height <= (long)frame.ScreenY + frame.Height;

    internal static bool IsWindowAvailable(IntPtr window) =>
        IsWindow(window) && IsWindowVisible(window) && !IsIconic(window) && !IsCloaked(window);

    // On Windows 10, do not ask Chromium to repaint while its GPU capture is unavailable.
    // The previous complete scene is retained until a compositor frame is ready.
    // Store packages require explicit Borderless capture consent via GraphicsCaptureAccess.RequestAccessAsync;
    // keep WGC disabled until Allowed is returned so a yellow border is never shown.
    private static volatile bool storeBorderlessWgcAuthorized;
    private static readonly bool disableWgcForTest = Environment.GetEnvironmentVariable("OFFWORKWIDGET_DISABLE_WGC") == "1";
    internal static bool AllowBorderlessWgc =>
        !disableWgcForTest &&
        OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) &&
        (!StoreEnvironment.IsPackaged || storeBorderlessWgcAuthorized);

    internal static void SetStoreBorderlessWgcAuthorized(bool authorized)
        => storeBorderlessWgcAuthorized = authorized;

    internal static bool AvoidBrowserPrintFallback(string className, bool windows11OrNewer) =>
        OverlayFilterPolicy.AvoidShellPrintFallback(className, windows11OrNewer);

    // Diagnostic: the window/reason that kept the last frame incomplete.
    internal static string? LastPendingReason;

    internal static Frame CaptureAt(IntPtr excludedHandle, int targetX, int targetY, int width, int height,
        byte[]? reusableOutput = null, byte[]? sliceBuffer = null, bool preservePendingScene = true,
        bool avoidBlockingSources = false, bool allowPendingFill = false,
        ulong? precomputedLayoutStamp = null, ulong? precomputedSceneOrder = null,
        bool allowPrintFallback = true)
    {
        // Capture underlying windows individually so the widget can remain visible
        // to remote desktop and screenshots without sampling itself.
        int captured = 0;
        try
        {
            if (Thread.CurrentThread.GetApartmentState() == ApartmentState.STA)
                return Failed("背景采样必须在工作线程执行。", width, height, captured);
            if (width <= 0 || height <= 0 || (long)width * height > 8_000_000)
                return Failed("组件尺寸超出采样范围。", width, height, captured);
            if (ScreenCaptureExperiment.Enabled || ScreenCaptureExperiment.RemoteEnabled)
            {
                byte[]? pixels = null;
                bool liveUpdates = false;
                lock (ScreenCaptureExperiment.RemoteGate)
                {
                    if (ScreenCaptureExperiment.Enabled && !ScreenCaptureExperiment.AffinityReady)
                        return Failed("实验采样无法排除挂件，已停止采样。", width, height, captured);
                    if (ScreenCaptureExperiment.Enabled || ScreenCaptureExperiment.RemoteEnabled)
                        pixels = ScreenCaptureExperiment.Capture(targetX, targetY, width, height, out liveUpdates, reusableOutput);
                }
                if (pixels != null)
                    return new Frame { Width = width, Height = height, PixelsBGRA = pixels,
                        CapturedWindows = 1, ScreenX = targetX, ScreenY = targetY,
                        LiveUpdates = liveUpdates,
                        LayoutStamp = precomputedLayoutStamp ?? 0 };
            }
            var target = new Rect(targetX, targetY, checked(targetX + width), checked(targetY + height));
            ulong sceneOrder;
            ulong sceneLayout;
            if (precomputedLayoutStamp.HasValue && precomputedSceneOrder.HasValue)
            {
                sceneLayout = precomputedLayoutStamp.Value;
                sceneOrder = precomputedSceneOrder.Value;
            }
            else
            {
                sceneLayout = GetLayoutStamp(excludedHandle, targetX, targetY, width, height, out sceneOrder);
            }
            var uncovered = new List<Rect> { target };
            var sourceWindows = new List<IntPtr>();
            int liveSources = 0;
            int outputLength = checked(width * height * 4);
            var output = reusableOutput?.Length == outputLength ? reusableOutput : new byte[outputLength];
            if (ReferenceEquals(output, reusableOutput)) Array.Clear(output);
            if (ReferenceEquals(output, sliceBuffer)) sliceBuffer = null;
            bool passedSelf = false, hasTransparency = false, pendingRegion = false;
            LastPendingReason = null;
            void MarkPending(string reason, IntPtr source)
            {
                var text = new StringBuilder(64);
                if (GetClassName(source, text, text.Capacity) <= 0) text.Append("?");
                LastPendingReason = reason + ":" + text;
                pendingRegion = true;
            }

            EnumWindows((window, _) =>
            {
                if (uncovered.Count == 0 || captured >= 12) return false;

                if (!passedSelf)
                {
                    if (window == excludedHandle)
                    {
                        passedSelf = true;
                    }
                    return true;
                }

                // Other app windows, including settings, are valid backgrounds.
                // Only the widget itself starts the below-widget Z-order range.
                if (window == excludedHandle) return true;
                // Cheap native rect rejects most windows; only on-target ones pay
                // the DWM extended-frame round trip.
                if (!GetWindowRect(window, out Rect nativeHit) || !Intersect(target, nativeHit, out Rect _)) return true;
                if (!IsWindowAvailable(window)) return true;
                if (IsDesktopWindow(window))
                {
                    // Stop once we reach the visible desktop shell host so windows tucked behind
                    // the desktop by Show Desktop (e.g. SSMS with a modal Connect dialog) never bleed through.
                    if (IsDesktopShellHost(window))
                    {
                        desktopHostHwnd = window;
                        return false;
                    }
                    return true;
                }
                if (!GetWindowVisualBounds(window, out Rect bounds)) return true;

                // Check if bounds intersects any piece in uncovered
                bool overlaps = false;
                foreach (Rect piece in uncovered)
                {
                    if (Intersect(piece, bounds, out Rect _)) { overlaps = true; break; }
                }
                if (!overlaps) return true;

                int exStyle = GetWindowLong(window, -20);
                var windowClass = new StringBuilder(64);
                GetClassName(window, windowClass, windowClass.Capacity);
                string classText = windowClass.ToString();
                int boundsW = bounds.Right - bounds.Left;
                int boundsH = bounds.Bottom - bounds.Top;
                bool knownOverlay = IsKnownCaptureOverlayWindow(window, width: boundsW, height: boundsH);

                // Anti-penetration shield: when a real solid foreground application window cannot be
                // captured live (hung app, WGC warm-up/crop/bounds timeout, Win10 WS_EX_NOREDIRECTIONBITMAP,
                // UIPI elevated Admin window, or black PrintWindow on a GPU-composited WS_EX_LAYERED app),
                // NEVER skip past it to paint lower-layer windows ("穿透到下下层"). Instead:
                // 1) Reuse any overlapping real pixels from a partial WGC frame or cached snapshot of THIS window;
                // 2) Fill any remaining uncovered intersection inside this window's bounds with an adaptive
                //    light/dark solid backdrop and subtract it from `uncovered`.
                bool OccludeUncapturableWindow(bool isBlackOverlay, CompositorWindowCapture.Frame? partialFrame = null, Rect partialBounds = default, bool skipCachedSnapshot = false)
                {
                    if (!OverlayFilterPolicy.ShouldOccludeOnCaptureFailure(
                        exStyle, classText, boundsW, boundsH, knownOverlay, isBlackOverlay,
                        IsLayeredAlphaTransparent(window, exStyle)))
                    {
                        return true; // Genuine transparent/floating/click-through overlay: pass through cleanly.
                    }

                    bool paintedAny = false;
                    // 1. Paint any overlapping real pixels from a partial WGC frame of THIS SAME window.
                    if (partialFrame != null && partialBounds.Right > partialBounds.Left && partialBounds.Bottom > partialBounds.Top)
                    {
                        var partialHits = new List<Rect>();
                        foreach (Rect remaining in uncovered)
                        {
                            if (Intersect(remaining, bounds, out Rect bHit) && Intersect(bHit, partialBounds, out Rect clipped))
                            {
                                if (hasTransparency)
                                    CompositeOpaque(output, width, target, partialFrame.PixelsBGRA, partialFrame.PixelWidth, partialBounds, clipped);
                                else
                                    for (int row = clipped.Top; row < clipped.Bottom; row++)
                                        Buffer.BlockCopy(partialFrame.PixelsBGRA, ((row - partialBounds.Top) * partialFrame.PixelWidth + clipped.Left - partialBounds.Left) * 4,
                                            output, ((row - target.Top) * width + clipped.Left - target.Left) * 4, (clipped.Right - clipped.Left) * 4);
                                partialHits.Add(clipped);
                            }
                        }
                        if (partialHits.Count > 0)
                        {
                            paintedAny = true;
                            foreach (Rect covered in partialHits)
                            {
                                var rem = new List<Rect>();
                                foreach (Rect piece in uncovered) Subtract(piece, covered, rem);
                                uncovered = rem;
                            }
                        }
                    }

                    // 2. Try previously cached snapshot pixels of THIS SAME window (zero flicker on resize/busy).
                    if (!skipCachedSnapshot && uncovered.Count > 0 && TryCopyCachedSnapshotRegion(window, bounds, target, output, width, uncovered, hasTransparency, out var cachedHits))
                    {
                        paintedAny = true;
                        foreach (Rect covered in cachedHits)
                        {
                            var rem = new List<Rect>();
                            foreach (Rect piece in uncovered) Subtract(piece, covered, rem);
                            uncovered = rem;
                        }
                    }

                    // 3. Occlude any still-uncovered intersection inside this solid foreground window's bounds
                    //    with a clean adaptive light/dark tone so lower layers can NEVER penetrate through.
                    if (uncovered.Count > 0)
                    {
                        var solidHits = new List<Rect>();
                        foreach (Rect remaining in uncovered)
                            if (Intersect(remaining, bounds, out Rect hit)) solidHits.Add(hit);
                        if (solidHits.Count > 0)
                        {
                            GetWindowOcclusionBgra(window, classText, out byte ob, out byte og, out byte orr);
                            foreach (Rect hit in solidHits)
                                FillOpaqueRect(output, width, target, hit, ob, og, orr, hasTransparency);
                            paintedAny = true;
                            foreach (Rect covered in solidHits)
                            {
                                var rem = new List<Rect>();
                                foreach (Rect piece in uncovered) Subtract(piece, covered, rem);
                                uncovered = rem;
                            }
                        }
                    }

                    if (paintedAny)
                    {
                        sourceWindows.Add(window);
                        captured++;
                    }
                    return uncovered.Count > 0;
                }

                if (IsHungAppWindow(window))
                {
                    MarkPending("hung", window);
                    if (allowPendingFill) return OccludeUncapturableWindow(isBlackOverlay: false);
                    return !preservePendingScene;
                }

                bool requiresAlpha = OverlayFilterPolicy.RequiresAlphaFromStyle(exStyle, classText);
                bool blackOverlay = false;
                // GPU child surfaces need compositor capture even when their top-level
                // HWND has ordinary styles. Keep the shell overflow's existing mask.
                if (AllowBorderlessWgc && !IsTrayOverflowWindow(window) && CompositorWindowCapture.TryGetFrame(window, target.Left, target.Top,
                    width, height, out var frame) && frame != null)
                {
                    using var frameLease = frame;
                    // WGC publishes premultiplied BGRA in an ArrayPool buffer whose length can exceed
                    // the active frame; only inspect valid pixel bytes so zero/stale tail never forces alpha.
                    int validPixelBytes = checked(frame.PixelWidth * frame.PixelHeight * 4);
                    bool hasTransparentPixels = OverlayFilterPolicy.HasTransparentCapturePixels(frame.PixelsBGRA, validPixelBytes);
                    bool layeredAlphaTransparent = IsLayeredAlphaTransparent(window, exStyle);
                    bool solidOccludableApp = OverlayFilterPolicy.ShouldOccludeOnCaptureFailure(
                        exStyle, classText, boundsW, boundsH, knownOverlay, blackOverlay: false, layeredAlphaTransparent);
                    bool solidNonLayered = OverlayFilterPolicy.ShouldForceOpaqueWgcComposition(
                        exStyle, classText, boundsW, boundsH, knownOverlay, layeredAlphaTransparent);
                    bool forceOpaqueWgc = false;
                    if (hasTransparentPixels && solidOccludableApp)
                    {
                        var (hasNonOpaqueInteriorColor, isEmptyTransparentInterior) =
                            OverlayFilterPolicy.InspectSolidWindowWgcAlpha(frame.PixelsBGRA, frame.PixelWidth, frame.PixelHeight, validPixelBytes);
                        if (isEmptyTransparentInterior)
                        {
                            // Uninitialized/all-zero (0,0,0,0) WGC surface on ANY solid foreground app (non-layered,
                            // full-size WS_EX_LAYERED Electron/WeChat/WPS, or WS_EX_NOREDIRECTIONBITMAP WinUI/UWP/Explorer):
                            // NEVER let it punch a transparent hole down to lower layers!
                            CompositorWindowCapture.RequestRefresh(window);
                            MarkPending("empty-wgc", window);
                            if (allowPendingFill) return OccludeUncapturableWindow(isBlackOverlay: false);
                            return !preservePendingScene;
                        }
                        if (solidNonLayered && hasNonOpaqueInteriorColor)
                        {
                            // Electron/Chromium/Qt/Skia solid non-layered window wrote real RGB with A=0/A<255; Windows DWM
                            // displays non-layered windows 100% opaquely, so composite opaquely with A=255.
                            forceOpaqueWgc = true;
                        }
                        else if (solidNonLayered)
                        {
                            // Only outer 10px rounded corners have A==0; preserve crisp Win11 corner alpha.
                            requiresAlpha = true;
                        }
                        else
                        {
                            requiresAlpha = true;
                        }
                    }
                    else if (hasTransparentPixels)
                    {
                        requiresAlpha = true;
                    }
                    // Overlay tools and floating widgets (e.g. Thunder/迅雷 floating ball, speed balls) can expose
                    // an empty pure-black GPU surface even when visually transparent. Full-sized WS_EX_LAYERED
                    // application windows are NOT floating balls and must never be skipped as black overlays.
                    bool floatingToolOverlay = OverlayFilterPolicy.IsBlackGpuOverlayWindow(exStyle, boundsW, boundsH, knownOverlay);
                    blackOverlay = floatingToolOverlay &&
                        OverlayFilterPolicy.IsBlackCapture(frame.PixelsBGRA, frame.PixelWidth,
                            0, 0, frame.PixelWidth, frame.PixelHeight, requireOpaque: false);
                    CompositorWindowCapture.MarkSourceVerifiedOpaque(window, !requiresAlpha && !forceOpaqueWgc && !blackOverlay && !OverlayFilterPolicy.IsFloatingToolOverlayCandidate(exStyle) && !knownOverlay);
                    if (blackOverlay) return true;
                    {
                        // A resized HWND can expose PrintWindow's stale black backing.
                        // Wait for a matching compositor snapshot instead of stretching it.
                        if (!TryGetCompositorBounds(window, frame.Width, frame.Height, out Rect frameBounds))
                        {
                            CompositorWindowCapture.RequestRefresh(window);
                            MarkPending("bounds", window);
                            if (allowPendingFill) return OccludeUncapturableWindow(isBlackOverlay: false);
                            return !preservePendingScene;
                        }
                        if (!IsWindowAvailable(window)) return true;
                        var fullBounds = frameBounds;
                        frameBounds = new Rect(frameBounds.Left + frame.PixelLeft, frameBounds.Top + frame.PixelTop,
                            frameBounds.Left + frame.PixelLeft + frame.PixelWidth, frameBounds.Top + frame.PixelTop + frame.PixelHeight);
                        if (Intersect(target, fullBounds, out Rect needed))
                        {
                            // Recrop well before the 256px read-ahead is exhausted, while this frame
                            // can still be displayed. Ignore edges already at the window limit.
                            const int lookAhead = 128;
                            if (needed.Left - lookAhead < frameBounds.Left && fullBounds.Left < frameBounds.Left ||
                                needed.Top - lookAhead < frameBounds.Top && fullBounds.Top < frameBounds.Top ||
                                needed.Right + lookAhead > frameBounds.Right && fullBounds.Right > frameBounds.Right ||
                                needed.Bottom + lookAhead > frameBounds.Bottom && fullBounds.Bottom > frameBounds.Bottom)
                                CompositorWindowCapture.RequestRefresh(window);
                            if (needed.Left < frameBounds.Left || needed.Top < frameBounds.Top ||
                                needed.Right > frameBounds.Right || needed.Bottom > frameBounds.Bottom)
                            {
                                MarkPending("crop", window);
                                if (allowPendingFill) return OccludeUncapturableWindow(isBlackOverlay: false, partialFrame: frame, partialBounds: frameBounds);
                                return !preservePendingScene;
                            }
                        }
                        // Reuse the consistent nativeHit rect from the start of this window pass rather than
                        // re-querying GetWindowRect mid-drag (which shifts nativeBounds away from frameBounds
                        // and opens a transparent slit exposing lower-layer windows).
                        Rect nativeBounds = nativeHit;
                        var compositorCoverage = new List<Rect>();
                        // A compositor snapshot can predate a native region shrink.
                        // Transparent sources retain their antialiasing guard and alpha.
                        AddScreenCoverage(ReadWindowCoverage(window, nativeBounds.Right - nativeBounds.Left,
                            nativeBounds.Bottom - nativeBounds.Top, !requiresAlpha), nativeBounds, compositorCoverage);
                        var opaqueHits = !requiresAlpha ? new List<Rect>() : null;
                        bool sampledTone = false;
                        foreach (Rect remaining in uncovered)
                            foreach (Rect visible in compositorCoverage)
                                if (Intersect(remaining, visible, out Rect hit) && Intersect(hit, frameBounds, out Rect clipped))
                                {
                                    if (requiresAlpha)
                                        CompositeTransparent(output, width, target, frame.PixelsBGRA, frame.PixelWidth, frameBounds, clipped);
                                    else if (hasTransparency || forceOpaqueWgc)
                                        CompositeOpaque(output, width, target, frame.PixelsBGRA, frame.PixelWidth, frameBounds, clipped);
                                    else
                                        for (int row = clipped.Top; row < clipped.Bottom; row++)
                                            Buffer.BlockCopy(frame.PixelsBGRA, ((row - frameBounds.Top) * frame.PixelWidth + clipped.Left - frameBounds.Left) * 4,
                                                output, ((row - target.Top) * width + clipped.Left - target.Left) * 4, (clipped.Right - clipped.Left) * 4);
                                    if (!sampledTone && !requiresAlpha)
                                    {
                                        RecordWindowSampleColor(window, frame.PixelsBGRA, frame.PixelWidth,
                                            clipped.Left - frameBounds.Left, clipped.Top - frameBounds.Top,
                                            clipped.Right - frameBounds.Left, clipped.Bottom - frameBounds.Top);
                                        sampledTone = true;
                                    }
                                    opaqueHits?.Add(clipped);
                                }
                        hasTransparency |= requiresAlpha;
                        liveSources++;
                        sourceWindows.Add(window);
                        captured++;
                        if (opaqueHits == null) uncovered = RemoveOpaqueCoverage(output, width, target, uncovered);
                        else foreach (Rect covered in opaqueHits)
                        {
                            var remaining = new List<Rect>();
                            foreach (Rect piece in uncovered) Subtract(piece, covered, remaining);
                            uncovered = remaining;
                        }
                        // Anti-penetration guard: if ANY solid foreground window (including WS_EX_LAYERED and
                        // WS_EX_NOREDIRECTIONBITMAP apps) moved slightly mid-capture so an interior sliver inside
                        // `bounds` remained uncovered by `frameBounds`/`compositorCoverage`, occlude it immediately
                        // instead of letting lower Z-order layers bleed through (inset 12px when requiresAlpha so
                        // Win11 rounded corners stay crisp).
                        if (uncovered.Count > 0 && solidOccludableApp)
                        {
                            int inset = requiresAlpha ? 12 : 0;
                            var guardRect = (boundsW > inset * 2 && boundsH > inset * 2)
                                ? new Rect(bounds.Left + inset, bounds.Top + inset, bounds.Right - inset, bounds.Bottom - inset)
                                : bounds;
                            bool stillOverlapsInterior = false;
                            foreach (Rect piece in uncovered)
                                if (Intersect(piece, guardRect, out Rect _)) { stillOverlapsInterior = true; break; }
                            if (stillOverlapsInterior)
                                return OccludeUncapturableWindow(isBlackOverlay: false);
                        }
                        return uncovered.Count > 0;
                    }
                }
                if (OverlayFilterPolicy.IsShadowWindowClass(classText))
                    return true;
                bool isFloatingTool = (exStyle & OverlayFilterPolicy.WsExToolWindow) != 0;
                bool clickThroughOrOverlay = OverlayFilterPolicy.IsClickThroughOrOverlay(
                    exStyle, requiresAlpha, knownOverlay);
                bool noRedirection = OverlayFilterPolicy.HasNoRedirectionSurface(exStyle, classText);
                // On Win11, PrintWindow(PW_RENDERFULLCONTENT) can capture modern Explorer / WinUI / Store
                // windows when WGC stalls; if a window returns pure black, anti-penetration occlusion handles it safely.
                bool canFallbackToPrintWindow = OverlayFilterPolicy.CanFallbackToPrintWindow(
                    allowPendingFill, allowPrintFallback, blackOverlay, clickThroughOrOverlay,
                    AllowBorderlessWgc, noRedirection);

                // Keep a still-valid scene during GPU warm-up; otherwise occlude real foreground windows
                // instead of penetrating to lower layers.
                if (blackOverlay && (requiresAlpha || avoidBlockingSources)) return true;
                if (AllowBorderlessWgc && !blackOverlay && !IsTrayOverflowWindow(window) && CompositorWindowCapture.IsStarting(window))
                {
                    MarkPending("starting", window);
                    // After the brief 150ms warm-up grace window, let real foreground app windows fall through
                    // to cached PrintWindow instead of skipping them and penetrating to desktop icons / lower windows.
                    if (canFallbackToPrintWindow)
                    {
                        // Fall through to AvoidBrowserPrintFallback / CaptureWindowSlice below.
                    }
                    else
                    {
                        if (allowPendingFill) return OccludeUncapturableWindow(isBlackOverlay: blackOverlay);
                        return !preservePendingScene;
                    }
                }
                // PrintWindow sends paint requests into the source browser/shell. Keep the last valid
                // glass scene during grace, then occlude solid windows instead of penetrating.
                if (AvoidBrowserPrintFallback(classText, OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)))
                {
                    MarkPending("browser", window);
                    if (allowPendingFill) return OccludeUncapturableWindow(isBlackOverlay: blackOverlay);
                    return !preservePendingScene;
                }

                // PrintWindow flattens transparent screenshot/glass windows onto black.
                // Only ordinary foreground windows may fall back to PrintWindow after WGC warm-up times out.
                if (requiresAlpha)
                {
                    if (!AllowBorderlessWgc)
                    {
                        if (noRedirection) return OccludeUncapturableWindow(isBlackOverlay: blackOverlay); // Win10/Store without WGC: occlude solid app instead of penetrating!
                        // ConsoleWindowClass / ordinary WS_EX_LAYERED windows can use cached PrintWindow slice
                    }
                    else if (canFallbackToPrintWindow)
                    {
                        // Ordinary WS_EX_LAYERED foreground windows (e.g. Electron / Chromium) whose WGC
                        // did not deliver a frame within the grace window: fall through to cached PrintWindow
                        // instead of penetrating through them to desktop icons or lower windows.
                        MarkPending("alpha", window);
                    }
                    else
                    {
                        // An unavailable GPU source is not uncovered desktop wallpaper.
                        MarkPending("alpha", window);
                        if (allowPendingFill) return OccludeUncapturableWindow(isBlackOverlay: blackOverlay);
                        return !preservePendingScene;
                    }
                }

                var trayCoverage = IsTrayOverflowWindow(window) ? new List<Rect>() : null;
                var windowCoverage = new List<Rect>();
                var pieces = new List<Rect>();
                foreach (Rect remaining in uncovered)
                {
                    if (Intersect(remaining, bounds, out Rect hit)) pieces.Add(hit);
                }

                if (pieces.Count != 0)
                {
                    // PrintWindow is synchronous and can stall the source app (notably
                    // Qt) while it is moving behind the widget. Hold the previous
                    // complete scene during the initial grace window; once expired, fall back
                    // to cached PrintWindow or occlude real foreground windows instead of penetrating.
                    if (avoidBlockingSources && AllowBorderlessWgc && !canFallbackToPrintWindow)
                    {
                        MarkPending("blocking", window);
                        if (allowPendingFill) return OccludeUncapturableWindow(isBlackOverlay: blackOverlay);
                        return !preservePendingScene;
                    }
                    byte[]? slice = CaptureWindowSlice(window, bounds, target, sliceBuffer, trayCoverage, windowCoverage,
                        minimumRefreshMilliseconds: (StoreEnvironment.IsPackaged || avoidBlockingSources) ? 200 : 100);
                    // PrintWindow supplies BGR pixels, but its alpha byte is undefined.
                    if (slice != null && Intersect(target, nativeHit, out var screenCrop) &&
                        IsBlackCapture(slice, width, new Rect(screenCrop.Left - target.Left, screenCrop.Top - target.Top,
                            screenCrop.Right - target.Left, screenCrop.Bottom - target.Top), requireOpaque: false) &&
                        OverlayFilterPolicy.ShouldSkipBlackPrintWindowCapture(blackOverlay, clickThroughOrOverlay, requiresAlpha, isFloatingTool))
                    {
                        // A solid WS_EX_LAYERED / WS_EX_NOREDIRECTIONBITMAP foreground app whose PrintWindow
                        // returned pure black must NOT penetrate to lower layers AND must not re-paint that
                        // just-cached pure-black PrintWindow buffer; skip cached snapshot and use adaptive tone.
                        return OccludeUncapturableWindow(isBlackOverlay: blackOverlay, skipCachedSnapshot: true);
                    }
                    if (slice != null && IsWindowAvailable(window))
                    {
                        sourceWindows.Add(window);
                        pieces.Clear();
                        foreach (Rect remaining in uncovered)
                            foreach (Rect visible in windowCoverage)
                                if (Intersect(remaining, visible, out Rect hit) && Intersect(hit, bounds, out Rect clipped)) pieces.Add(clipped);
                        if (trayCoverage != null)
                        {
                            var trayPieces = new List<Rect>();
                            foreach (Rect piece in pieces)
                                foreach (Rect visible in trayCoverage)
                                    if (Intersect(piece, visible, out Rect hit)) trayPieces.Add(hit);
                            pieces = trayPieces;
                        }
                        bool sampledPrintTone = false;
                        foreach (Rect piece in pieces)
                        {
                            int pLeft = Math.Max(piece.Left, Math.Max(bounds.Left, target.Left));
                            int pRight = Math.Min(piece.Right, Math.Min(bounds.Right, target.Right));
                            int pTop = Math.Max(piece.Top, Math.Max(bounds.Top, target.Top));
                            int pBottom = Math.Min(piece.Bottom, Math.Min(bounds.Bottom, target.Bottom));
                            int pWidth = pRight - pLeft;
                            if (pWidth <= 0 || pBottom <= pTop) continue;

                            int count = pWidth * 4;
                            for (int y = pTop; y < pBottom; y++)
                            {
                                int offset = checked(((y - target.Top) * width + pLeft - target.Left) * 4);
                                if (offset >= 0 && offset + count <= slice.Length && offset + count <= output.Length)
                                {
                                    CopyOpaqueRow(slice, output, offset, count, hasTransparency);
                                }
                            }
                            if (!sampledPrintTone)
                            {
                                RecordWindowSampleColor(window, slice, width, pLeft - target.Left, pTop - target.Top, pRight - target.Left, pBottom - target.Top);
                                sampledPrintTone = true;
                            }
                        }
                        captured++;
                        foreach (Rect covered in pieces)
                        {
                            var remainingPieces = new List<Rect>();
                            foreach (Rect remaining in uncovered) Subtract(remaining, covered, remainingPieces);
                            uncovered = remainingPieces;
                        }
                        // If a resized snapshot only covered part of a solid foreground window's new bounds,
                        // occlude the newly expanded area so lower layers never bleed through.
                        if (uncovered.Count > 0 && trayCoverage == null)
                        {
                            bool stillOverlapsBounds = false;
                            foreach (Rect rem in uncovered)
                                if (Intersect(rem, bounds, out Rect _)) { stillOverlapsBounds = true; break; }
                            if (stillOverlapsBounds)
                                return OccludeUncapturableWindow(isBlackOverlay: blackOverlay);
                        }
                    }
                    else if (slice == null && IsWindowAvailable(window))
                    {
                        // PrintWindow failed (e.g. UIPI elevated Admin window or circuit-breaker open):
                        // occlude real solid foreground windows so lower layers NEVER bleed through.
                        return OccludeUncapturableWindow(isBlackOverlay: blackOverlay);
                    }
                }

                return uncovered.Count > 0;
            }, IntPtr.Zero);

            // A window under the widget that is still warming up is not uncovered
            // desktop wallpaper. Publish a pending frame and let the glass hold the
            // last complete layer instead of flashing a lower layer during fast drags.
            // After a short grace period the caller asks for lower layers so the glass
            // cannot freeze for seconds behind an uncapturable overlay window.
            if (pendingRegion && !allowPendingFill)
                return new Frame { Error = "等待背景裁剪更新。", PendingRegion = true };

            // Fill any uncovered regions with the actual desktop wallpaper and icons
            if (uncovered.Count != 0)
            {
                IntPtr deskHost = GetDesktopHostHandle();
                byte[]? deskSlice = null;
                bool opaqueDesktopFrame = false;
                if (deskHost != IntPtr.Zero && GetWindowVisualBounds(deskHost, out Rect deskBounds))
                {
                    deskSlice = CaptureDesktopSlice(deskHost, deskBounds, target, sliceBuffer, out opaqueDesktopFrame);
                }

                // Valid opaque compositor frames may contain a black wallpaper or video.
                // The RGB heuristic is only for legacy shell screenshots with no reliable alpha.
                bool deskSliceHasWallpaper = HasDesktopContent(deskSlice, width * height, opaqueDesktopFrame);

                if (deskSlice != null && deskSliceHasWallpaper)
                {
                    // Progman/WorkerW captured both wallpaper (live/static) AND desktop icons/files!
                    foreach (Rect piece in uncovered)
                    {
                        int pLeft = Math.Max(piece.Left, target.Left);
                        int pRight = Math.Min(piece.Right, target.Right);
                        int pTop = Math.Max(piece.Top, target.Top);
                        int pBottom = Math.Min(piece.Bottom, target.Bottom);
                        int pWidth = pRight - pLeft;
                        if (pWidth <= 0 || pBottom <= pTop) continue;

                        int count = pWidth * 4;
                        for (int y = pTop; y < pBottom; y++)
                        {
                            int offset = (y - target.Top) * width * 4 + (pLeft - target.Left) * 4;
                            if (offset >= 0 && offset + count <= deskSlice.Length && offset + count <= output.Length)
                            {
                                CopyOpaqueRow(deskSlice, output, offset, count, hasTransparency);
                            }
                        }
                    }
                    captured++;
                    uncovered.Clear();
                }
                else
                {
                    // Fallback path: EnsureWallpaperLoaded + overlay deskSlice icons
                    EnsureWallpaperLoaded();
                    byte[]? wall = wallpaperPixels;
                    int wallW = wallpaperWidth, wallH = wallpaperHeight;
                    Rect monRect = default;
                    bool hasMon = wall != null && TryGetMonitorRectAt(target.Left + width / 2, target.Top + height / 2, out monRect);
                    int monLeft = hasMon ? monRect.Left : 0, monTop = hasMon ? monRect.Top : 0;
                    int monW = hasMon ? monRect.Right - monRect.Left : 0, monH = hasMon ? monRect.Bottom - monRect.Top : 0;
                    uint sysColor = GetSysColor(1 /* COLOR_DESKTOP */);
                    byte fbB = (byte)((sysColor >> 16) & 0xFF), fbG = (byte)((sysColor >> 8) & 0xFF), fbR = (byte)(sysColor & 0xFF);

                    foreach (Rect piece in uncovered)
                    {
                        int pLeft = Math.Max(piece.Left, target.Left);
                        int pRight = Math.Min(piece.Right, target.Right);
                        int pTop = Math.Max(piece.Top, target.Top);
                        int pBottom = Math.Min(piece.Bottom, target.Bottom);
                        int pWidth = pRight - pLeft;
                        if (pWidth <= 0 || pBottom <= pTop) continue;

                        for (int y = pTop; y < pBottom; y++)
                        {
                            int dstY = y - target.Top;
                            if (dstY < 0 || dstY >= height) continue;

                            for (int x = pLeft; x < pRight; x++)
                            {
                                int dstX = x - target.Left;
                                if (dstX < 0 || dstX >= width) continue;

                                int dstOffset = (dstY * width + dstX) * 4;
                                if (dstOffset < 0 || dstOffset + 3 >= output.Length) continue;

                                // 1. If deskSlice has an icon/text pixel, use it!
                                if (deskSlice != null && dstOffset + 3 < deskSlice.Length)
                                {
                                    byte db = deskSlice[dstOffset];
                                    byte dg = deskSlice[dstOffset + 1];
                                    byte dr = deskSlice[dstOffset + 2];
                                    if (db != 0 || dg != 0 || dr != 0)
                                    {
                                        WriteOpaque(output, dstOffset, db, dg, dr, hasTransparency);
                                        continue;
                                    }
                                }

                                // 2. Fill background with wallpaper
                                if (wall != null && wallW > 0 && wallH > 0)
                                {
                                    var (srcX, srcY) = Win32WindowGeometry.MapMonitorWallpaperPixel(x, y, monLeft, monTop, monW, monH, wallW, wallH);
                                    int srcOffset = (srcY * wallW + srcX) * 4;
                                    if (srcOffset >= 0 && srcOffset + 3 < wall.Length)
                                    {
                                        WriteOpaque(output, dstOffset, wall[srcOffset], wall[srcOffset + 1], wall[srcOffset + 2], hasTransparency);
                                        continue;
                                    }
                                }

                                // 3. Fallback desktop color
                                WriteOpaque(output, dstOffset, fbB, fbG, fbR, hasTransparency);
                            }
                        }
                    }
                    captured++;
                    uncovered.Clear();
                }
            }

            for (int index = 3; index < output.Length; index += 4) output[index] = 255;

            // Skip the redundant geometry consistency check ONLY while dragging the widget itself;
            // when the widget is stationary and background windows are being rapidly dragged/switched,
            // verify Z-order/geometry did not shift mid-capture so torn multi-layer frames are never published.
            if (!CompositorWindowCapture.HostMoving && (captured >= 2 || pendingRegion || captured != liveSources))
            {
                ulong latestLayout = GetLayoutStamp(excludedHandle, targetX, targetY, width, height, out ulong latestOrder);
                if (sceneOrder != latestOrder || sceneLayout != latestLayout)
                    return new Frame { Error = "背景窗口位置已变化。", PendingRegion = true };
            }

            // Card and text-region analysis is performed by DesktopGlassSource on the capture worker.
            return new Frame
            {
                Width = width,
                Height = height,
                PixelsBGRA = output,
                CapturedWindows = captured,
                LiveUpdates = !pendingRegion && captured > 0 && captured == liveSources,
                SourceWindows = sourceWindows.ToArray(),
                ScreenX = targetX, ScreenY = targetY, LayoutStamp = sceneLayout,
                PendingRegion = pendingRegion
            };
        }
        catch (Exception exception)
        {
            return Failed("背景材质采样失败：" + exception.Message, width, height, captured);
        }
    }

    internal static bool TryGetCaptureOrigin(IntPtr window, int width, int height, out int x, out int y)
    {
        bool matched = TryGetCompositorBounds(window, width, height, out Rect bounds);
        x = bounds.Left; y = bounds.Top;
        return matched;
    }

    internal static bool TryGetCompositorBounds(IntPtr window, int width, int height, out Rect bounds)
    {
        if (GetWindowVisualBounds(window, out bounds) && bounds.Right - bounds.Left == width && bounds.Bottom - bounds.Top == height)
            return true;
        return GetWindowRect(window, out bounds) && bounds.Right - bounds.Left == width && bounds.Bottom - bounds.Top == height;
    }

    private static void CompositeOpaque(byte[] output, int outputWidth, Rect target, byte[] source, int sourceWidth, Rect sourceBounds, Rect hit)
    {
        for (int y = hit.Top; y < hit.Bottom; y++)
        for (int x = hit.Left; x < hit.Right; x++)
        {
            int from = ((y - sourceBounds.Top) * sourceWidth + x - sourceBounds.Left) * 4;
            int to = ((y - target.Top) * outputWidth + x - target.Left) * 4;
            WriteOpaque(output, to, source[from], source[from + 1], source[from + 2], true);
        }
    }

    private static void CompositeTransparent(byte[] output, int outputWidth, Rect target, byte[] source, int sourceWidth, Rect sourceBounds, Rect hit)
    {
        for (int y = hit.Top; y < hit.Bottom; y++)
        for (int x = hit.Left; x < hit.Right; x++)
        {
            int from = ((y - sourceBounds.Top) * sourceWidth + x - sourceBounds.Left) * 4;
            int to = ((y - target.Top) * outputWidth + x - target.Left) * 4;
            int remaining = 255 - output[to + 3];
            if (remaining == 0 || source[from + 3] == 0) continue;
            if (remaining == 255)
            {
                output[to] = source[from]; output[to + 1] = source[from + 1];
                output[to + 2] = source[from + 2]; output[to + 3] = source[from + 3];
                continue;
            }
            // Captured RGB is already premultiplied. Accumulate front to back.
            for (int c = 0; c < 4; c++)
                output[to + c] = (byte)Math.Min(255, output[to + c] + (source[from + c] * remaining + 127) / 255);
        }
    }

    private static List<Rect> RemoveOpaqueCoverage(byte[] pixels, int width, Rect target, List<Rect> uncovered)
    {
        var result = new List<Rect>();
        foreach (Rect piece in uncovered)
        {
            var strips = new List<Rect>();
            var previous = new Dictionary<(int, int), int>();
            var current = new Dictionary<(int, int), int>();
            bool complex = false;
            for (int y = piece.Top; y < piece.Bottom && !complex; y++)
            {
                current.Clear();
                int x = piece.Left;
                while (x < piece.Right)
                {
                    while (x < piece.Right && pixels[((y - target.Top) * width + x - target.Left) * 4 + 3] == 255) x++;
                    int left = x;
                    while (x < piece.Right && pixels[((y - target.Top) * width + x - target.Left) * 4 + 3] != 255) x++;
                    if (left == x) continue;
                    var key = (left, x);
                    if (previous.TryGetValue(key, out int index))
                    {
                        Rect strip = strips[index]; strip.Bottom = y + 1; strips[index] = strip;
                        current[key] = index;
                    }
                    else
                    {
                        current[key] = strips.Count;
                        strips.Add(new Rect(left, y, x, y + 1));
                        // Unusual alpha masks must not create unbounded region bookkeeping.
                        if (strips.Count > 512) { complex = true; break; }
                    }
                }
                (previous, current) = (current, previous);
            }
            if (complex) result.Add(piece);
            else result.AddRange(strips);
        }
        return result;
    }

    private static void CopyOpaqueRow(byte[] source, byte[] output, int offset, int count, bool blend)
        => CopyOpaqueRow(source, output, offset, offset, count, blend);

    private static void CopyOpaqueRow(byte[] source, byte[] output, int srcOffset, int dstOffset, int count, bool blend)
    {
        if (!blend)
        {
            Buffer.BlockCopy(source, srcOffset, output, dstOffset, count);
            for (int i = dstOffset + 3; i < dstOffset + count; i += 4) output[i] = 255;
            return;
        }
        for (int i = 0; i < count; i += 4)
            WriteOpaque(output, dstOffset + i, source[srcOffset + i], source[srcOffset + i + 1], source[srcOffset + i + 2], true);
    }

    private static void FillOpaqueRect(byte[] output, int outputWidth, Rect target, Rect rect, byte blue, byte green, byte red, bool blend)
    {
        int left = Math.Max(rect.Left, target.Left);
        int right = Math.Min(rect.Right, target.Right);
        int top = Math.Max(rect.Top, target.Top);
        int bottom = Math.Min(rect.Bottom, target.Bottom);
        if (right <= left || bottom <= top) return;
        for (int y = top; y < bottom; y++)
        {
            int rowStart = ((y - target.Top) * outputWidth + left - target.Left) * 4;
            int rowEnd = rowStart + (right - left) * 4;
            if (rowStart < 0 || rowEnd > output.Length) continue;
            for (int i = rowStart; i < rowEnd; i += 4)
                WriteOpaque(output, i, blue, green, red, blend);
        }
    }

    private static void WriteOpaque(byte[] output, int offset, byte blue, byte green, byte red, bool blend)
    {
        int remaining = blend ? 255 - output[offset + 3] : 255;
        if (remaining == 255) { output[offset] = blue; output[offset + 1] = green; output[offset + 2] = red; }
        else if (remaining != 0)
        {
            output[offset] = (byte)Math.Min(255, output[offset] + (blue * remaining + 127) / 255);
            output[offset + 1] = (byte)Math.Min(255, output[offset + 1] + (green * remaining + 127) / 255);
            output[offset + 2] = (byte)Math.Min(255, output[offset + 2] + (red * remaining + 127) / 255);
        }
        output[offset + 3] = 255;
    }

    private static Frame Failed(string message, int width, int height, int count) =>
        new Frame { Width = width, Height = height, CapturedWindows = count, Error = message };

    internal static bool IsDesktopWindow(IntPtr hWnd)
    {
        var sb = new StringBuilder(64);
        if (GetClassName(hWnd, sb, sb.Capacity) > 0)
        {
            string name = sb.ToString();
            if (name == "Progman" || name == "WorkerW")
                return true;
        }
        return false;
    }

    internal static bool IsDesktopShellHost(IntPtr hWnd) =>
        FindWindowEx(hWnd, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero;

    internal static bool IsTrayOverflowWindow(IntPtr window)
    {
        var name = new StringBuilder(64);
        return GetClassName(window, name, name.Capacity) > 0 &&
            name.ToString() == "TopLevelWindowForOverflowXamlIsland";
    }

    private static void GetTrayContentCoverage(byte[] pixels, Rect bounds, List<Rect> coverage)
    {
        int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
        if (width <= 0 || height <= 0 || pixels.Length != (long)width * height * 4)
        { coverage.Add(bounds); return; }
        var rows = new List<Rect>();
        int nonBlack = 0, firstRow = -1, lastRow = -1, minX = width, maxX = 0;
        for (int y = 0; y < height; y++)
        {
            int left = width, right = -1;
            for (int x = 0; x < width; x++)
            {
                int index = (y * width + x) * 4;
                if (pixels[index] == 0 && pixels[index + 1] == 0 && pixels[index + 2] == 0) continue;
                if (left == width) left = x;
                right = x; nonBlack++;
            }
            if (right < left) continue;
            if (firstRow < 0) firstRow = y;
            lastRow = y; minX = Math.Min(minX, left); maxX = Math.Max(maxX, right + 1);
            rows.Add(new Rect(bounds.Left + left, bounds.Top + y, bounds.Left + right + 1, bounds.Top + y + 1));
        }
        int contentWidth = maxX - minX, contentHeight = lastRow - firstRow + 1;
        // Restrict this correction to a continuous, mostly painted tray panel.
        // Sparse icons, all-black/high-contrast captures and ordinary windows
        // must never have their legitimate black pixels treated as transparent.
        if (firstRow < 0 || rows.Count != contentHeight || contentWidth < width / 2 ||
            contentHeight < height / 2 || nonBlack < (long)contentWidth * contentHeight * .65)
        { coverage.Add(bounds); return; }
        foreach (Rect row in rows)
            if (row.Right - row.Left < contentWidth / 2)
            { coverage.Add(bounds); return; }
        foreach (Rect row in rows)
        {
            if (coverage.Count > 0)
            {
                Rect previous = coverage[coverage.Count - 1];
                if (previous.Left == row.Left && previous.Right == row.Right && previous.Bottom == row.Top)
                { previous.Bottom = row.Bottom; coverage[coverage.Count - 1] = previous; continue; }
            }
            coverage.Add(row);
        }
    }

    internal static bool GetWindowVisualBounds(IntPtr window, out Rect bounds)
    {
        if (DwmGetWindowAttribute(window, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out bounds, Marshal.SizeOf<Rect>()) == 0)
        {
            if (bounds.Right > bounds.Left && bounds.Bottom > bounds.Top)
                return true;
        }
        return GetWindowRect(window, out bounds);
    }

    private static bool IsCloaked(IntPtr window)
    {
        return DwmGetWindowAttribute(window, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0;
    }


    internal static bool Intersect(Rect left, Rect right, out Rect result)
    {
        result = new Rect(Math.Max(left.Left, right.Left), Math.Max(left.Top, right.Top),
            Math.Min(left.Right, right.Right), Math.Min(left.Bottom, right.Bottom));
        return result.Right > result.Left && result.Bottom > result.Top;
    }

    internal static void Subtract(Rect source, Rect cover, List<Rect> destination)
    {
        if (!Intersect(source, cover, out Rect hit)) { destination.Add(source); return; }
        if (source.Top < hit.Top) destination.Add(new Rect(source.Left, source.Top, source.Right, hit.Top));
        if (hit.Bottom < source.Bottom) destination.Add(new Rect(source.Left, hit.Bottom, source.Right, source.Bottom));
        if (source.Left < hit.Left) destination.Add(new Rect(source.Left, hit.Top, hit.Left, hit.Bottom));
        if (hit.Right < source.Right) destination.Add(new Rect(hit.Right, hit.Top, source.Right, hit.Bottom));
    }

}
