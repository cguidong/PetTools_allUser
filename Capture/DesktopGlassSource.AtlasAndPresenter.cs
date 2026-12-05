using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace OffWorkWidget.WinUI;

internal sealed partial class DesktopGlassSource
{
    internal void SynchronizeGeometry()
    {
        if (!image.Width.Equals(surface.Width)) image.Width = surface.Width;
        if (!image.Height.Equals(surface.Height)) image.Height = surface.Height;
        presenter?.UpdateHostSize(surface.Width, surface.Height);
    }

    internal bool SynchronizeVisualFrame() => RenderLatest();

    internal bool AtlasCovers(int x, int y, int width, int height)
        => atlas != null && WindowBackdropCapture.FrameCovers(atlas, x, y, width, height);

    bool RenderLatest(Metrics? pendingMetrics = null)
    {
        if (disposed || frozen || paused || !IsActive || atlas == null || presenter == null || !IsWindowVisible(handle) || IsIconic(handle)) return false;
        if (presenter is WriteableBitmapGlassPresenter && presenterDegradedAt > 0 && hardwareReprobeFailures < 3 &&
            MotionClock - presenterDegradedAt >= HardwareReprobeCooldownMilliseconds * (1L << Math.Min(hardwareReprobeFailures, 3)))
        {
            TryReupgradeHardwarePresenter();
        }
        long renderStarted = GlassProfile.Timestamp();
        double uploadMs = 0;
        SynchronizeGeometry();
        if (!TryGetRenderBounds(out int x, out int y, out int w, out int h)) return false;
        if (followMovingHost) ObserveWindowMotion(x, y);
        int offsetX = x - atlasX, offsetY = y - atlasY;
        bool outOfAtlas = offsetX < 0 || offsetY < 0 || offsetX + w > atlas.Width || offsetY + h > atlas.Height;
        if (outOfAtlas)
        {
            // Trigger immediate recapture for the new region. During active drag, if the atlas is at least
            // card-sized, clamp (offsetX, offsetY) to the nearest valid edge so the un-clamped axis keeps
            // gliding smoothly at full display Hz instead of freezing both axes until the worker returns.
            Capture();
            if (!visualDrag || !presenter.HasPublishedSurface || atlas.Width < w || atlas.Height < h)
                return false;
            offsetX = Math.Clamp(offsetX, 0, atlas.Width - w);
            offsetY = Math.Clamp(offsetY, 0, atlas.Height - h);
        }
        bool needsPresent = !presenter.HasPublishedSurface ||
            uploadedVersion != atlasVersion ||
            uploadedIsFullAtlas != visualDrag ||
            (!visualDrag && (displayedX != x || displayedY != y || displayedWidth != w || displayedHeight != h));
        if (!needsPresent && displayedVersion == atlasVersion && displayedX == x && displayedY == y &&
            displayedWidth == w && displayedHeight == h) return false;

        long commitStarted = GlassProfile.Timestamp();
        bool workerStagedExact = needsPresent && presenter.CanStageOffUiThread &&
            stagedVersion == atlasVersion && stagedIsFullAtlas == visualDrag &&
            (visualDrag || (displayedX == x && displayedY == y && displayedWidth == w && displayedHeight == h) || (offsetX == 0 && offsetY == 0 && w == atlas.Width && h == atlas.Height));
        if (needsPresent && !workerStagedExact && presenter.CanStageOffUiThread)
        {
            if (atlas.IsDirectGpu || atlas.PixelsBGRA.Length == 0)
            {
                // Direct-GPU frame has no CPU mirror; request an immediate VRAM restage while holding the current frame.
                hasCapturedSceneStamp = false;
                Capture();
                return false;
            }
            // Transitioning between stationary/drag or shifted crop on an already-captured atlas:
            // stage directly into the GPU texture before the atomic BeginDraw/EndDraw.
            bool staged;
            if (visualDrag)
            {
                int fullMargin = ScreenCaptureExperiment.Enabled ? Win10DxgiMovingMargin : MovingCaptureMargin;
                int screenW = Math.Max(atlas.Width, GetSystemMetrics(78));
                int screenH = Math.Max(atlas.Height, GetSystemMetrics(79));
                int targetW = Math.Min(screenW, w + fullMargin * 2);
                int targetH = Math.Min(screenH, h + fullMargin * 2);
                staged = presenter.StagePixels(atlas.PixelsBGRA, atlas.Width, atlas.Height, 0, 0, atlas.Width, atlas.Height, targetW, targetH, atlasPassId);
            }
            else
            {
                staged = presenter.StagePixels(atlas.PixelsBGRA, atlas.Width, atlas.Height, offsetX, offsetY, w, h, w, h, atlasPassId);
            }
            if (!staged) return false;
        }

        bool committed = presenter.Commit(offsetX, offsetY, cachedDpi, w, h,
            presentStagedFrame: needsPresent, visualDrag: visualDrag,
            fallbackPixels: atlas.PixelsBGRA, fallbackSourceWidth: atlas.Width, fallbackSourceHeight: atlas.Height,
            expectedPassId: atlasPassId);
        if (!committed)
        {
            // Only permanently degrade to WriteableBitmap when hardware recovery is exhausted,
            // never on a single transient Commit failure while an eGPU is still re-enumerating.
            if (presenter is CompositionSwapChainPresenter swapPresenter && swapPresenter.IsPermanentlyFailed)
            {
                swapPresenter.DeviceLostDetected -= OnPresenterDeviceLost;
                presenter.Dispose();
                presenter = new WriteableBitmapGlassPresenter();
                presenter.Attach(image);
                presenterDegradedAt = MotionClock;
                uploadedVersion = 0;
                stagedVersion = 0;
                try { App.RecordEvent("glass-presenter-degraded=writeablebitmap"); } catch { }
                if (!atlas.IsDirectGpu && atlas.PixelsBGRA.Length > 0)
                {
                    committed = presenter.Commit(offsetX, offsetY, cachedDpi, w, h,
                        presentStagedFrame: true, visualDrag: visualDrag,
                        fallbackPixels: atlas.PixelsBGRA, fallbackSourceWidth: atlas.Width, fallbackSourceHeight: atlas.Height,
                        expectedPassId: atlasPassId);
                }
            }
            if (!committed)
            {
                // Device recovered, pass raced, or degraded on a direct-GPU frame: trigger immediate recapture.
                uploadedVersion = 0;
                stagedVersion = 0;
                hasCapturedSceneStamp = false;
                Capture();
                return false;
            }
        }
        if (needsPresent && presenter.LastCommitPresentedStaged)
        {
            uploadMs = GlassProfile.Ms(commitStarted);
            UploadedAtlasThisFrame = visualDrag;
            uploadedVersion = atlasVersion;
            uploadedIsFullAtlas = visualDrag;
            stagedVersion = 0;
        }
        bool dragMetricsTriggered = false;
        if (pendingMetrics != null)
        {
            lastMetricsAt = MotionClock;
            Volatile.Write(ref metrics, pendingMetrics);
        }
        else if (visualDrag && !outOfAtlas && MotionClock - lastMetricsAt >= DragMetricsRefreshMilliseconds)
        {
            if (!atlas.IsDirectGpu && atlas.PixelsBGRA.Length > 0)
            {
                // Fast stride-8 scan (~1,500 pixels, <0.03ms) directly against the resident drag atlas so text ink
                // adapts in real time while sliding across dark/light windows without waiting for a new capture pass.
                var dragAnalysis = ComputeMetrics(atlas.PixelsBGRA, atlas.Width, atlas.Height,
                    atlasX, atlasY, x, y, w, h, Volatile.Read(ref analysisRegions), stride: 8);
                if (dragAnalysis != null)
                {
                    lastMetricsAt = MotionClock;
                    var prevMetrics = Volatile.Read(ref metrics);
                    Volatile.Write(ref metrics, dragAnalysis);
                    dragMetricsTriggered = dragAnalysis.Differs(prevMetrics);
                }
            }
            else if (atlas.IsDirectGpu && !inFlight)
            {
                // DirectGPU drag over a single maximized window: kick off a throttled async worker pass
                // so text ink still adapts every 66ms without blocking the UI thread.
                Capture();
            }
        }
        displayedX = outOfAtlas ? int.MinValue : x; displayedY = y; displayedWidth = w; displayedHeight = h; displayedVersion = atlasVersion;
        FrameCount++;
        long appearanceStarted = GlassProfile.Timestamp();
        if (TryFinishGlassRestore())
        {
            lastAppearanceAtlasVersion = atlasVersion;
        }
        else if (FrameCount <= 2 || (!visualDrag && MotionClock >= backgroundMotionUntil))
        {
            lastAppearanceAtlasVersion = atlasVersion;
            FrameUpdated?.Invoke();
        }
        else if (dragMetricsTriggered)
        {
            MetricsUpdated?.Invoke();
        }
        double appearanceMs = GlassProfile.Ms(appearanceStarted);
        double intervalMs = lastRenderAt == 0 ? 0 : GlassProfile.Ms(lastRenderAt);
        lastRenderAt = GlassProfile.Timestamp();
        double captureToRenderMs = lastCaptureCompletedUtc == default ? 0 : (DateTime.UtcNow - lastCaptureCompletedUtc).TotalMilliseconds;
        GlassProfile.Render(GlassProfile.Ms(renderStarted), uploadMs, appearanceMs, intervalMs, captureToRenderMs,
            visualDrag, true, visualDrag ? (long)atlas.Width * atlas.Height : (long)w * h, atlasVersion);
        return true;
    }

    internal bool TryGetRenderBounds(out int x, out int y, out int width, out int height)
    {
        if (followMovingHost && hasDirectDragPos && directDragW > 0 && directDragH > 0)
        {
            x = directDragX; y = directDragY;
            width = directDragW; height = directDragH;
            return true;
        }
        if ((visualDrag || retainedVisualBounds) && !followMovingHost)
        {
            x = visualBounds.Left; y = visualBounds.Top;
            width = visualBounds.Right - x; height = visualBounds.Bottom - y;
            return width > 0 && height > 0;
        }
        return TryGetHostRenderBounds(out x, out y, out width, out height);
    }

    Metrics? ComputeMetrics(byte[] pixels, int frameWidth, int frameHeight, int frameX, int frameY,
        int cardX, int cardY, int cardWidth, int cardHeight, AnalysisRegions regions, int stride = 4)
    {
        if (cardWidth <= 0 || cardHeight <= 0 || frameWidth <= 0 || frameHeight <= 0 ||
            pixels.Length < (long)frameWidth * frameHeight * 4) return null;
        int step = Math.Max(4, stride);
        int left = cardX - frameX, top = cardY - frameY;
        if (left < 0 || top < 0 || left + cardWidth > frameWidth || top + cardHeight > frameHeight) return null;
        double light = 0, textLight = 0;
        int samples = 0, textSamples = 0;
        int textBoundary = (int)(cardWidth * .55);
        for (int row = 0; row < cardHeight; row += step)
        for (int column = 0; column < cardWidth; column += step)
        {
            int index = ((top + row) * frameWidth + left + column) * 4;
            double value = (pixels[index] * .0722 + pixels[index + 1] * .7152 + pixels[index + 2] * .2126) / 255;
            light += value; samples++;
            if (column <= textBoundary) { textLight += value; textSamples++; }
        }
        double luminance = samples == 0 ? .5 : light / samples;
        double textLuminance = textSamples == 0 ? .5 : textLight / textSamples;

        double? textRegionLuminance = null;
        if (regions.HasText)
        {
            int regionX = left + regions.TextX, regionY = top + regions.TextY;
            int regionW = regions.TextW, regionH = regions.TextH;
            if (regionX >= 0 && regionY >= 0 && regionX + regionW <= frameWidth && regionY + regionH <= frameHeight)
            {
                double regionLight = 0;
                int regionSamples = 0;
                for (int row = 0; row < regionH; row += step)
                for (int column = 0; column < regionW; column += step)
                {
                    int index = ((regionY + row) * frameWidth + regionX + column) * 4;
                    regionLight += (pixels[index] * .0722 + pixels[index + 1] * .7152 + pixels[index + 2] * .2126) / 255;
                    regionSamples++;
                }
                if (regionSamples != 0) textRegionLuminance = regionLight / regionSamples;
            }
        }

        bool? statsDark = null;
        if (regions.HasStats)
        {
            int regionX = left + regions.StatsX, regionY = top + regions.StatsY;
            int regionW = regions.StatsW, regionH = regions.StatsH;
            if (regionX >= 0 && regionY >= 0 && regionX + regionW <= frameWidth && regionY + regionH <= frameHeight)
            {
                bool allDark = true, allLight = true;
                // Every row AND column must agree; a thin opposite-colour strip still holds the current tone.
                // Use a local column accumulator so abandoned/overlapping worker threads never race on instance state.
                int sampledRows = 0, sampledCols = (regionW + step - 1) / step;
                var colAccum = new double[sampledCols];
                for (int row = 0; row < regionH; row += step)
                {
                    sampledRows++;
                    double rowLight = 0;
                    int colIdx = 0;
                    for (int column = 0; column < regionW; column += step, colIdx++)
                    {
                        int index = ((regionY + row) * frameWidth + regionX + column) * 4;
                        double value = (pixels[index] * .0722 + pixels[index + 1] * .7152 + pixels[index + 2] * .2126) / 255;
                        rowLight += value; colAccum[colIdx] += value;
                    }
                    allDark &= rowLight / sampledCols < .52;
                    allLight &= rowLight / sampledCols > .60;
                    if (!allDark && !allLight) return new Metrics(luminance, textLuminance, textRegionLuminance, null);
                }
                for (int colIdx = 0; colIdx < sampledCols; colIdx++)
                {
                    allDark &= colAccum[colIdx] / Math.Max(1, sampledRows) < .52;
                    allLight &= colAccum[colIdx] / Math.Max(1, sampledRows) > .60;
                    if (!allDark && !allLight) return new Metrics(luminance, textLuminance, textRegionLuminance, null);
                }
                statsDark = allDark;
            }
        }
        return new Metrics(luminance, textLuminance, textRegionLuminance, statsDark);
    }

    internal bool TryGetHostRenderBounds(out int x, out int y, out int width, out int height)
    {
        // WinUI keeps a one-pixel inset above this XAML child even in a borderless HWND.
        IntPtr renderWindow = renderWindowHandle;
        if (renderWindow == IntPtr.Zero || !IsWindow(renderWindow))
        {
            IntPtr child = FindWindowEx(handle, IntPtr.Zero, "Microsoft.UI.Content.DesktopChildSiteBridge", null);
            renderWindowHandle = child;
            renderWindow = child != IntPtr.Zero ? child : handle;
        }
        x = y = width = height = 0;
        var origin = new Win32Point();
        if (!GetClientRect(renderWindow, out Win32Rect client) || !ClientToScreen(renderWindow, ref origin)) return false;
        x = origin.X; y = origin.Y;
        width = client.Right - client.Left; height = client.Bottom - client.Top;
        return width > 0 && height > 0;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string? title);


}
