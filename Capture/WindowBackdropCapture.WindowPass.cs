using System;
using System.Collections.Generic;
using System.Text;

namespace OffWorkWidget.WinUI;

internal static partial class WindowBackdropCapture
{
    private sealed class CapturePassContext
    {
        internal readonly IntPtr ExcludedHandle;
        internal readonly Rect Target;
        internal readonly int Width;
        internal readonly int Height;
        internal readonly byte[] Output;
        internal readonly byte[]? SliceBuffer;
        internal readonly bool PreservePendingScene;
        internal readonly bool AvoidBlockingSources;
        internal readonly bool AllowPendingFill;
        internal readonly bool AllowPrintFallback;
        internal readonly List<IntPtr> SourceWindows = new();
        internal readonly StringBuilder ClassBuffer = new(64);
        internal List<Rect> Uncovered;
        internal int Captured;
        internal int LiveSources;
        internal bool PassedSelf;
        internal bool HasTransparency;
        internal bool PendingRegion;
        internal bool UsedOcclusionFallback;
        internal bool? OccludedDarkHint;
        internal long PrintSnapshotTimestamp;

        internal CapturePassContext(IntPtr excludedHandle, Rect target, int width, int height,
            byte[] output, byte[]? sliceBuffer, bool preservePendingScene,
            bool avoidBlockingSources, bool allowPendingFill, bool allowPrintFallback)
        {
            ExcludedHandle = excludedHandle;
            Target = target;
            Width = width;
            Height = height;
            Output = output;
            SliceBuffer = sliceBuffer;
            PreservePendingScene = preservePendingScene;
            AvoidBlockingSources = avoidBlockingSources;
            AllowPendingFill = allowPendingFill;
            AllowPrintFallback = allowPrintFallback;
            Uncovered = new List<Rect> { target };
        }

        internal void MarkPending(string reason, IntPtr source)
        {
            ClassBuffer.Clear();
            if (GetClassName(source, ClassBuffer, ClassBuffer.Capacity) <= 0) ClassBuffer.Append("?");
            LastPendingReason = reason + ":" + ClassBuffer;
            LastPendingWindow = source;
            PendingRegion = true;
        }
    }

    private readonly struct WindowLayerInfo
    {
        internal readonly IntPtr Window;
        internal readonly Rect NativeHit;
        internal readonly Rect Bounds;
        internal readonly int BoundsW;
        internal readonly int BoundsH;
        internal readonly int ExStyle;
        internal readonly string ClassText;
        internal readonly bool KnownOverlay;

        internal WindowLayerInfo(IntPtr window, Rect nativeHit, Rect bounds, int exStyle, string classText, bool knownOverlay)
        {
            Window = window;
            NativeHit = nativeHit;
            Bounds = bounds;
            BoundsW = bounds.Right - bounds.Left;
            BoundsH = bounds.Bottom - bounds.Top;
            ExStyle = exStyle;
            ClassText = classText;
            KnownOverlay = knownOverlay;
        }
    }

    private static bool ProcessWindowLayer(IntPtr window, CapturePassContext ctx)
    {
        if (ctx.Uncovered.Count == 0 || ctx.Captured >= 12) return false;

        if (!ctx.PassedSelf)
        {
            if (window == ctx.ExcludedHandle) ctx.PassedSelf = true;
            return true;
        }

        // Other app windows, including settings, are valid backgrounds.
        // Only the widget itself starts the below-widget Z-order range.
        if (window == ctx.ExcludedHandle) return true;
        // Cheap native rect rejects most windows; only on-target ones pay
        // the DWM extended-frame round trip.
        if (!GetWindowRect(window, out Rect nativeHit) || !Intersect(ctx.Target, nativeHit, out Rect _)) return true;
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

        if (!OverlapsAny(ctx.Uncovered, bounds)) return true;

        int exStyle = GetWindowLong(window, -20);
        ctx.ClassBuffer.Clear();
        GetClassName(window, ctx.ClassBuffer, ctx.ClassBuffer.Capacity);
        string classText = ctx.ClassBuffer.ToString();
        int boundsW = bounds.Right - bounds.Left;
        int boundsH = bounds.Bottom - bounds.Top;
        bool knownOverlay = IsKnownCaptureOverlayWindow(window, width: boundsW, height: boundsH);
        if (OverlayFilterPolicy.ShouldSkipBeforeCapture(exStyle, classText, knownOverlay))
            return true;

        var layer = new WindowLayerInfo(window, nativeHit, bounds, exStyle, classText, knownOverlay);

        if (IsHungAppWindow(window))
        {
            ctx.MarkPending("hung", window);
            if (ctx.AllowPendingFill) return OccludeUncapturableWindow(ctx, layer, isBlackOverlay: false);
            return !ctx.PreservePendingScene;
        }

        bool requiresAlpha = OverlayFilterPolicy.RequiresAlphaFromStyle(exStyle, classText);
        bool blackOverlay = false;

        // GPU child surfaces need compositor capture even when their top-level
        // HWND has ordinary styles. Keep the shell overflow's existing mask.
        if (AllowBorderlessWgc && !IsTrayOverflowWindow(window) &&
            CompositorWindowCapture.TryGetFrame(window, ctx.Target.Left, ctx.Target.Top, ctx.Width, ctx.Height, out var frame) &&
            frame != null)
        {
            return ProcessWgcLayer(ctx, layer, frame, ref requiresAlpha, out blackOverlay);
        }

        if (OverlayFilterPolicy.IsShadowWindowClass(classText))
            return true;

        return ProcessPrintWindowFallbackLayer(ctx, layer, requiresAlpha, blackOverlay);
    }

    private static bool ProcessWgcLayer(CapturePassContext ctx, in WindowLayerInfo layer,
        CompositorWindowCapture.Frame frame, ref bool requiresAlpha, out bool blackOverlay)
    {
        using var frameLease = frame;
        IntPtr window = layer.Window;
        // WGC publishes premultiplied BGRA in an ArrayPool buffer whose length can exceed
        // the active frame; cache the SIMD 64-bit scan result lazily on the immutable Frame.
        int validPixelBytes = checked(frame.PixelWidth * frame.PixelHeight * 4);
        bool hasTransparentPixels = frame.HasTransparentPixels();
        bool layeredAlphaTransparent = IsLayeredAlphaTransparent(window, layer.ExStyle);
        bool solidOccludableApp = OverlayFilterPolicy.ShouldOccludeOnCaptureFailure(
            layer.ExStyle, layer.ClassText, layer.BoundsW, layer.BoundsH, layer.KnownOverlay, blackOverlay: false, layeredAlphaTransparent);
        bool solidNonLayered = OverlayFilterPolicy.ShouldForceOpaqueWgcComposition(
            layer.ExStyle, layer.ClassText, layer.BoundsW, layer.BoundsH, layer.KnownOverlay, layeredAlphaTransparent);
        bool forceOpaqueWgc = false;
        bool cornerOnlyTransparent = false;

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
                ctx.MarkPending("empty-wgc", window);
                blackOverlay = false;
                if (ctx.AllowPendingFill) return OccludeUncapturableWindow(ctx, layer, isBlackOverlay: false);
                return !ctx.PreservePendingScene;
            }
            if (solidNonLayered && hasNonOpaqueInteriorColor)
            {
                // Electron/Chromium/Qt/Skia solid non-layered window wrote real RGB with A=0/A<255; Windows DWM
                // displays non-layered windows 100% opaquely, so composite opaquely with A=255.
                forceOpaqueWgc = true;
            }
            else if (solidNonLayered)
            {
                // Only outer 10px rounded corners have A==0; preserve crisp Win11 corner alpha near edges,
                // while still allowing the 12px-inset DirectGPU VRAM fast path across the solid interior.
                requiresAlpha = true;
                cornerOnlyTransparent = true;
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
        bool floatingToolOverlay = OverlayFilterPolicy.IsBlackGpuOverlayWindow(layer.ExStyle, layer.BoundsW, layer.BoundsH, layer.KnownOverlay);
        blackOverlay = floatingToolOverlay && frame.IsBlackFrame();
        CompositorWindowCapture.MarkSourceVerifiedOpaque(window,
            GlassDirectGpuPolicy.CanVerifyOpaqueForDirectGpu(
                requiresAlpha, cornerOnlyTransparent, forceOpaqueWgc,
                CompositorWindowCapture.PresenterIgnoresAlpha,
                blackOverlay,
                OverlayFilterPolicy.IsFloatingToolOverlayCandidate(layer.ExStyle),
                layer.KnownOverlay));
        if (blackOverlay) return true;

        // A resized HWND can expose PrintWindow's stale black backing.
        // Wait for a matching compositor snapshot instead of stretching it.
        if (!TryGetCompositorBounds(window, frame.Width, frame.Height, out Rect frameBounds))
        {
            CompositorWindowCapture.RequestRefresh(window);
            ctx.MarkPending("bounds", window);
            if (ctx.AllowPendingFill) return OccludeUncapturableWindow(ctx, layer, isBlackOverlay: false);
            return !ctx.PreservePendingScene;
        }
        if (!IsWindowAvailable(window)) return true;

        var fullBounds = frameBounds;
        frameBounds = new Rect(frameBounds.Left + frame.PixelLeft, frameBounds.Top + frame.PixelTop,
            frameBounds.Left + frame.PixelLeft + frame.PixelWidth, frameBounds.Top + frame.PixelTop + frame.PixelHeight);
        if (Intersect(ctx.Target, fullBounds, out Rect needed))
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
                ctx.MarkPending("crop", window);
                if (ctx.AllowPendingFill) return OccludeUncapturableWindow(ctx, layer, isBlackOverlay: false, partialFrame: frame, partialBounds: frameBounds);
                return !ctx.PreservePendingScene;
            }
        }

        // Reuse the consistent nativeHit rect from the start of this window pass rather than
        // re-querying GetWindowRect mid-drag (which shifts nativeBounds away from frameBounds
        // and opens a transparent slit exposing lower-layer windows).
        Rect nativeBounds = layer.NativeHit;
        var compositorCoverage = new List<Rect>();
        AddScreenCoverage(ReadWindowCoverage(window, nativeBounds.Right - nativeBounds.Left,
            nativeBounds.Bottom - nativeBounds.Top, !requiresAlpha), nativeBounds, compositorCoverage);
        var opaqueHits = !requiresAlpha ? new List<Rect>() : null;
        bool sampledTone = false;

        foreach (Rect remaining in ctx.Uncovered)
            foreach (Rect visible in compositorCoverage)
                if (Intersect(remaining, visible, out Rect hit) && Intersect(hit, frameBounds, out Rect clipped))
                {
                    if (requiresAlpha)
                        CompositeTransparent(ctx.Output, ctx.Width, ctx.Target, frame.PixelsBGRA, frame.PixelWidth, frameBounds, clipped);
                    else if (ctx.HasTransparency || forceOpaqueWgc)
                        CompositeOpaque(ctx.Output, ctx.Width, ctx.Target, frame.PixelsBGRA, frame.PixelWidth, frameBounds, clipped);
                    else
                        for (int row = clipped.Top; row < clipped.Bottom; row++)
                        {
                            int srcOff = ((row - frameBounds.Top) * frame.PixelWidth + clipped.Left - frameBounds.Left) * 4;
                            int dstOff = ((row - ctx.Target.Top) * ctx.Width + clipped.Left - ctx.Target.Left) * 4;
                            int rowCopy = (clipped.Right - clipped.Left) * 4;
                            if (srcOff >= 0 && dstOff >= 0 && rowCopy > 0 &&
                                srcOff + rowCopy <= frame.PixelsBGRA.Length && dstOff + rowCopy <= ctx.Output.Length)
                                Buffer.BlockCopy(frame.PixelsBGRA, srcOff, ctx.Output, dstOff, rowCopy);
                        }
                    if (!sampledTone && !requiresAlpha)
                    {
                        RecordWindowSampleColor(window, frame.PixelsBGRA, frame.PixelWidth,
                            clipped.Left - frameBounds.Left, clipped.Top - frameBounds.Top,
                            clipped.Right - frameBounds.Left, clipped.Bottom - frameBounds.Top);
                        sampledTone = true;
                    }
                    opaqueHits?.Add(clipped);
                }

        ctx.HasTransparency |= requiresAlpha;
        ctx.LiveSources++;
        ctx.SourceWindows.Add(window);
        ctx.Captured++;
        if (opaqueHits == null)
            ctx.Uncovered = RemoveOpaqueCoverage(ctx.Output, ctx.Width, ctx.Target, ctx.Uncovered);
        else
            SubtractCoveredRects(ctx, opaqueHits);

        // Anti-penetration guard: if ANY solid foreground window (including WS_EX_LAYERED and
        // WS_EX_NOREDIRECTIONBITMAP apps) moved slightly mid-capture so an interior sliver inside
        // `bounds` remained uncovered by `frameBounds`/`compositorCoverage`, occlude it immediately
        // instead of letting lower Z-order layers bleed through (inset 12px when requiresAlpha so
        // Win11 rounded corners stay crisp).
        if (ctx.Uncovered.Count > 0 && solidOccludableApp)
        {
            int inset = requiresAlpha ? 12 : 0;
            var guardRect = (layer.BoundsW > inset * 2 && layer.BoundsH > inset * 2)
                ? new Rect(layer.Bounds.Left + inset, layer.Bounds.Top + inset, layer.Bounds.Right - inset, layer.Bounds.Bottom - inset)
                : layer.Bounds;
            if (OverlapsAny(ctx.Uncovered, guardRect))
                return OccludeUncapturableWindow(ctx, layer, isBlackOverlay: false);
        }
        return ctx.Uncovered.Count > 0;
    }

    private static bool ProcessPrintWindowFallbackLayer(CapturePassContext ctx, in WindowLayerInfo layer,
        bool requiresAlpha, bool blackOverlay)
    {
        IntPtr window = layer.Window;
        bool isFloatingTool = (layer.ExStyle & OverlayFilterPolicy.WsExToolWindow) != 0;
        bool clickThroughOrOverlay = OverlayFilterPolicy.IsClickThroughOrOverlay(layer.ExStyle, requiresAlpha, layer.KnownOverlay);
        bool noRedirection = OverlayFilterPolicy.HasNoRedirectionSurface(layer.ExStyle, layer.ClassText);
        // On Win11, PrintWindow(PW_RENDERFULLCONTENT) can capture modern Explorer / WinUI / Store
        // windows when WGC stalls; if a window returns pure black, anti-penetration occlusion handles it safely.
        bool canFallbackToPrintWindow = OverlayFilterPolicy.CanFallbackToPrintWindow(
            ctx.AllowPendingFill, ctx.AllowPrintFallback, blackOverlay, clickThroughOrOverlay,
            AllowBorderlessWgc, noRedirection);

        // Keep a still-valid scene during GPU warm-up; otherwise occlude real foreground windows
        // instead of penetrating to lower layers.
        if (blackOverlay && (requiresAlpha || ctx.AvoidBlockingSources)) return true;
        if (AllowBorderlessWgc && !blackOverlay && !clickThroughOrOverlay && !IsTrayOverflowWindow(window) && CompositorWindowCapture.IsStarting(window))
        {
            ctx.MarkPending("starting", window);
            if (!canFallbackToPrintWindow)
            {
                if (ctx.AllowPendingFill) return OccludeUncapturableWindow(ctx, layer, isBlackOverlay: blackOverlay);
                return !ctx.PreservePendingScene;
            }
        }

        // PrintWindow sends paint requests into the source browser/shell. Keep the last valid
        // glass scene during grace, then occlude solid windows instead of penetrating.
        if (AvoidBrowserPrintFallback(layer.ClassText, OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)))
        {
            ctx.MarkPending("browser", window);
            if (ctx.AllowPendingFill) return OccludeUncapturableWindow(ctx, layer, isBlackOverlay: blackOverlay);
            return !ctx.PreservePendingScene;
        }

        // PrintWindow flattens transparent screenshot/glass windows onto black.
        // Only ordinary foreground windows may fall back to PrintWindow after WGC warm-up times out.
        if (requiresAlpha)
        {
            if (!AllowBorderlessWgc)
            {
                if (noRedirection) return OccludeUncapturableWindow(ctx, layer, isBlackOverlay: blackOverlay);
            }
            else if (canFallbackToPrintWindow)
            {
                ctx.MarkPending("alpha", window);
            }
            else
            {
                ctx.MarkPending("alpha", window);
                if (ctx.AllowPendingFill) return OccludeUncapturableWindow(ctx, layer, isBlackOverlay: blackOverlay);
                return !ctx.PreservePendingScene;
            }
        }

        var trayCoverage = IsTrayOverflowWindow(window) ? new List<Rect>() : null;
        var windowCoverage = new List<Rect>();
        var pieces = new List<Rect>();
        foreach (Rect remaining in ctx.Uncovered)
            if (Intersect(remaining, layer.Bounds, out Rect hit)) pieces.Add(hit);

        if (pieces.Count == 0) return ctx.Uncovered.Count > 0;

        // PrintWindow is synchronous and can stall the source app (notably Qt) while it is moving behind the widget.
        // If we ALREADY hold a same-size WindowSnapshot in RAM, CaptureWindowSlice performs a pure 0.1ms memory
        // crop with zero synchronous PrintWindow call — never stall for 150ms every frame when cached!
        int nativeW = layer.NativeHit.Right - layer.NativeHit.Left;
        int nativeH = layer.NativeHit.Bottom - layer.NativeHit.Top;
        bool hasCachedSnapshot = ctx.AllowPrintFallback && HasCachedSnapshot(window, nativeW, nativeH);
        if (ctx.AvoidBlockingSources && AllowBorderlessWgc && !canFallbackToPrintWindow && !hasCachedSnapshot)
        {
            ctx.MarkPending("blocking", window);
            if (ctx.AllowPendingFill) return OccludeUncapturableWindow(ctx, layer, isBlackOverlay: blackOverlay);
            return !ctx.PreservePendingScene;
        }

        // On Win10Fallback (no WGC), refresh async PrintWindow snapshots faster during active motion/video
        // instead of hard-capping at 5-10 FPS (100-200ms).
        int refreshMs = !AllowBorderlessWgc
            ? (ctx.AvoidBlockingSources ? 48 : Math.Clamp(CompositorWindowCapture.TargetFrameIntervalMs * 2, 16, 48))
            : ((StoreEnvironment.IsPackaged || ctx.AvoidBlockingSources) ? 160 : 80);
        byte[]? slice = CaptureWindowSlice(window, layer.Bounds, ctx.Target, out long snapshotAt,
            ctx.SliceBuffer, trayCoverage, windowCoverage, minimumRefreshMilliseconds: refreshMs);
        if (slice != null && snapshotAt > 0)
            ctx.PrintSnapshotTimestamp = ctx.PrintSnapshotTimestamp == 0 ? snapshotAt : Math.Min(ctx.PrintSnapshotTimestamp, snapshotAt);
        // PrintWindow supplies BGR pixels, but its alpha byte is undefined.
        if (slice != null && Intersect(ctx.Target, layer.NativeHit, out var screenCrop) &&
            IsBlackCapture(slice, ctx.Width, new Rect(screenCrop.Left - ctx.Target.Left, screenCrop.Top - ctx.Target.Top,
                screenCrop.Right - ctx.Target.Left, screenCrop.Bottom - ctx.Target.Top), requireOpaque: false) &&
            OverlayFilterPolicy.ShouldSkipBlackPrintWindowCapture(blackOverlay, clickThroughOrOverlay, requiresAlpha, isFloatingTool))
        {
            // A solid WS_EX_LAYERED / WS_EX_NOREDIRECTIONBITMAP foreground app whose PrintWindow
            // returned pure black must NOT penetrate to lower layers AND must not re-paint that
            // just-cached pure-black PrintWindow buffer; skip cached snapshot and use adaptive tone.
            return OccludeUncapturableWindow(ctx, layer, isBlackOverlay: blackOverlay, skipCachedSnapshot: true);
        }

        if (slice != null && IsWindowAvailable(window))
        {
            ctx.SourceWindows.Add(window);
            pieces.Clear();
            foreach (Rect remaining in ctx.Uncovered)
                foreach (Rect visible in windowCoverage)
                    if (Intersect(remaining, visible, out Rect hit) && Intersect(hit, layer.Bounds, out Rect clipped))
                        pieces.Add(clipped);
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
                int pLeft = Math.Max(piece.Left, Math.Max(layer.Bounds.Left, ctx.Target.Left));
                int pRight = Math.Min(piece.Right, Math.Min(layer.Bounds.Right, ctx.Target.Right));
                int pTop = Math.Max(piece.Top, Math.Max(layer.Bounds.Top, ctx.Target.Top));
                int pBottom = Math.Min(piece.Bottom, Math.Min(layer.Bounds.Bottom, ctx.Target.Bottom));
                int pWidth = pRight - pLeft;
                if (pWidth <= 0 || pBottom <= pTop) continue;

                int count = pWidth * 4;
                for (int y = pTop; y < pBottom; y++)
                {
                    int offset = checked(((y - ctx.Target.Top) * ctx.Width + pLeft - ctx.Target.Left) * 4);
                    if (offset >= 0 && offset + count <= slice.Length && offset + count <= ctx.Output.Length)
                        CopyOpaqueRow(slice, ctx.Output, offset, count, ctx.HasTransparency);
                }
                if (!sampledPrintTone)
                {
                    RecordWindowSampleColor(window, slice, ctx.Width, pLeft - ctx.Target.Left, pTop - ctx.Target.Top, pRight - ctx.Target.Left, pBottom - ctx.Target.Top);
                    sampledPrintTone = true;
                }
            }
            ctx.Captured++;
            SubtractCoveredRects(ctx, pieces);

            // If a resized snapshot only covered part of a solid foreground window's new bounds,
            // occlude the newly expanded area so lower layers never bleed through.
            if (ctx.Uncovered.Count > 0 && trayCoverage == null && OverlapsAny(ctx.Uncovered, layer.Bounds))
                return OccludeUncapturableWindow(ctx, layer, isBlackOverlay: blackOverlay);
        }
        else if (slice == null && IsWindowAvailable(window))
        {
            // PrintWindow failed (e.g. UIPI elevated Admin window or circuit-breaker open):
            // occlude real solid foreground windows so lower layers NEVER bleed through.
            return OccludeUncapturableWindow(ctx, layer, isBlackOverlay: blackOverlay);
        }

        return ctx.Uncovered.Count > 0;
    }

    // Anti-penetration shield: when a real solid foreground application window cannot be
    // captured live (hung app, WGC warm-up/crop/bounds timeout, Win10 WS_EX_NOREDIRECTIONBITMAP,
    // UIPI elevated Admin window, or black PrintWindow on a GPU-composited WS_EX_LAYERED app),
    // NEVER skip past it to paint lower-layer windows ("穿透到下下层"). Instead:
    // 1) Reuse any overlapping real pixels from a partial WGC frame or cached snapshot of THIS window;
    // 2) Fill any remaining uncovered intersection inside this window's bounds with an adaptive
    //    light/dark solid backdrop and subtract it from `uncovered`.
    private static bool OccludeUncapturableWindow(CapturePassContext ctx, in WindowLayerInfo layer,
        bool isBlackOverlay, CompositorWindowCapture.Frame? partialFrame = null, Rect partialBounds = default,
        bool skipCachedSnapshot = false)
    {
        if (!OverlayFilterPolicy.ShouldOccludeOnCaptureFailure(
            layer.ExStyle, layer.ClassText, layer.BoundsW, layer.BoundsH, layer.KnownOverlay, isBlackOverlay,
            IsLayeredAlphaTransparent(layer.Window, layer.ExStyle)))
        {
            return true; // Genuine transparent/floating/click-through overlay: pass through cleanly.
        }

        bool paintedAny = false;
        // 1. Paint any overlapping real pixels from a partial WGC frame of THIS SAME window.
        if (partialFrame != null && partialBounds.Right > partialBounds.Left && partialBounds.Bottom > partialBounds.Top)
        {
            var partialHits = new List<Rect>();
            foreach (Rect remaining in ctx.Uncovered)
            {
                if (Intersect(remaining, layer.Bounds, out Rect bHit) && Intersect(bHit, partialBounds, out Rect clipped))
                {
                    if (ctx.HasTransparency)
                        CompositeOpaque(ctx.Output, ctx.Width, ctx.Target, partialFrame.PixelsBGRA, partialFrame.PixelWidth, partialBounds, clipped);
                    else
                        for (int row = clipped.Top; row < clipped.Bottom; row++)
                            Buffer.BlockCopy(partialFrame.PixelsBGRA, ((row - partialBounds.Top) * partialFrame.PixelWidth + clipped.Left - partialBounds.Left) * 4,
                                ctx.Output, ((row - ctx.Target.Top) * ctx.Width + clipped.Left - ctx.Target.Left) * 4, (clipped.Right - clipped.Left) * 4);
                    partialHits.Add(clipped);
                }
            }
            if (partialHits.Count > 0)
            {
                paintedAny = true;
                SubtractCoveredRects(ctx, partialHits);
            }
        }

        // 2. Try previously cached snapshot pixels of THIS SAME window (zero flicker on resize/busy).
        if (!skipCachedSnapshot && ctx.Uncovered.Count > 0 &&
            TryCopyCachedSnapshotRegion(layer.Window, layer.Bounds, ctx.Target, ctx.Output, ctx.Width, ctx.Uncovered, ctx.HasTransparency, out var cachedHits))
        {
            paintedAny = true;
            SubtractCoveredRects(ctx, cachedHits);
        }

        // 3. Occlude any still-uncovered intersection inside this solid foreground window's bounds
        //    with a clean adaptive light/dark tone so lower layers can NEVER penetrate through.
        if (ctx.Uncovered.Count > 0)
        {
            var solidHits = new List<Rect>();
            foreach (Rect remaining in ctx.Uncovered)
                if (Intersect(remaining, layer.Bounds, out Rect hit)) solidHits.Add(hit);
            if (solidHits.Count > 0)
            {
                GetWindowOcclusionBgra(layer.Window, layer.ClassText, out byte ob, out byte og, out byte orr);
                foreach (Rect hit in solidHits)
                    FillOpaqueRect(ctx.Output, ctx.Width, ctx.Target, hit, ob, og, orr, ctx.HasTransparency);
                ctx.UsedOcclusionFallback = true;
                if (!ctx.OccludedDarkHint.HasValue)
                    ctx.OccludedDarkHint = TryProbeWindowDarkMode(layer.Window, out bool winDark) ? winDark : PreferDarkOcclusion;
                paintedAny = true;
                SubtractCoveredRects(ctx, solidHits);
            }
        }

        if (paintedAny)
        {
            ctx.SourceWindows.Add(layer.Window);
            ctx.Captured++;
        }
        return ctx.Uncovered.Count > 0;
    }

    private static bool OverlapsAny(List<Rect> rects, Rect bounds)
    {
        foreach (Rect piece in rects)
            if (Intersect(piece, bounds, out Rect _)) return true;
        return false;
    }

    private static void SubtractCoveredRects(CapturePassContext ctx, List<Rect> coveredRects)
    {
        foreach (Rect covered in coveredRects)
        {
            var remaining = new List<Rect>();
            foreach (Rect piece in ctx.Uncovered) Subtract(piece, covered, remaining);
            ctx.Uncovered = remaining;
        }
    }
}
