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
    }

    internal bool SynchronizeVisualFrame() => RenderLatest();

    internal bool AtlasCovers(int x, int y, int width, int height)
        => atlas != null && WindowBackdropCapture.FrameCovers(atlas, x, y, width, height);

    bool RenderLatest()
    {
        if (disposed || frozen || paused || !IsActive || atlas == null || !IsWindowVisible(handle) || IsIconic(handle)) return false;
        long renderStarted = GlassProfile.Timestamp();
        double uploadMs = 0;
        SynchronizeGeometry();
        if (!TryGetRenderBounds(out int x, out int y, out int w, out int h)) return false;
        if (followMovingHost) ObserveWindowMotion(x, y);
        int offsetX = x - atlasX, offsetY = y - atlasY;
        if (offsetX < 0 || offsetY < 0 || offsetX + w > atlas.Width || offsetY + h > atlas.Height)
        {
            // Keep the last complete frame until the new screen region arrives.
            // Clearing here exposes the black shader input with stale dark text.
            Capture();
            return false;
        }
        if (displayedVersion == atlasVersion && displayedX == x && displayedY == y &&
            displayedWidth == w && displayedHeight == h &&
            (visualDrag ? uploadedVersion == atlasVersion : bitmap?.PixelWidth == w && bitmap.PixelHeight == h) &&
            sourceBrush.ImageSource != null) return false;
        if (visualDrag)
        {
            if (atlasBitmap == null || atlasBitmap.PixelWidth < atlas.Width || atlasBitmap.PixelHeight < atlas.Height)
            {
                atlasStream?.Dispose();
                int fullMargin = ScreenCaptureExperiment.Enabled ? Win10DxgiMovingMargin : MovingCaptureMargin;
                int screenW = Math.Max(atlas.Width, GetSystemMetrics(78));
                int screenH = Math.Max(atlas.Height, GetSystemMetrics(79));
                int targetW = Math.Min(screenW, w + fullMargin * 2);
                int targetH = Math.Min(screenH, h + fullMargin * 2);
                int allocW = Math.Max(Math.Max(atlas.Width, targetW), atlasBitmap?.PixelWidth ?? 0);
                int allocH = Math.Max(Math.Max(atlas.Height, targetH), atlasBitmap?.PixelHeight ?? 0);
                atlasBitmap = new WriteableBitmap(allocW, allocH);
                atlasStream = atlasBitmap.PixelBuffer.AsStream();
                uploadedVersion = 0;
            }
            atlasStream ??= atlasBitmap.PixelBuffer.AsStream();
            if (uploadedVersion != atlasVersion)
            {
                long uploadStarted = GlassProfile.Timestamp();
                if (atlasBitmap.PixelWidth == atlas.Width && atlasBitmap.PixelHeight == atlas.Height)
                {
                    atlasStream.Position = 0;
                    atlasStream.Write(atlas.PixelsBGRA, 0, atlas.PixelsBGRA.Length);
                }
                else
                {
                    int srcStride = atlas.Width * 4;
                    int dstStride = atlasBitmap.PixelWidth * 4;
                    int totalBytes = dstStride * atlas.Height;
                    if (atlasRowPackBuffer == null || atlasRowPackBuffer.Length < totalBytes)
                        atlasRowPackBuffer = new byte[totalBytes];
                    for (int row = 0; row < atlas.Height; row++)
                        Buffer.BlockCopy(atlas.PixelsBGRA, row * srcStride, atlasRowPackBuffer, row * dstStride, srcStride);
                    atlasStream.Position = 0;
                    atlasStream.Write(atlasRowPackBuffer, 0, totalBytes);
                }
                atlasBitmap.Invalidate();
                UploadedAtlasThisFrame = true;
                uploadedVersion = atlasVersion;
                uploadMs = GlassProfile.Ms(uploadStarted);
            }
            sourceBrush.Stretch = Stretch.None;
            sourceBrush.AlignmentX = AlignmentX.Left;
            sourceBrush.AlignmentY = AlignmentY.Top;
            sourceBrush.Transform = samplingTransform;
            if (sourceBrush.ImageSource != atlasBitmap) sourceBrush.ImageSource = atlasBitmap;
            double pixelRatio = 96.0 / Math.Max(96u, cachedDpi);
            // Reuse the uploaded scene while moving: only its screen-anchored
            // sampling transform changes until a fresh background frame arrives.
            samplingTransform.Matrix = new Matrix(pixelRatio, 0, 0, pixelRatio, -offsetX * pixelRatio, -offsetY * pixelRatio);
        }
        else
        {
            if (bitmap == null || bitmap.PixelWidth != w || bitmap.PixelHeight != h)
            {
                bitmapStream?.Dispose();
                bitmap = new WriteableBitmap(w, h);
                bitmapStream = bitmap.PixelBuffer.AsStream();
            }
            bitmapStream ??= bitmap.PixelBuffer.AsStream();
            long uploadStarted = GlassProfile.Timestamp();
            int sourceStride = atlas.Width * 4;
            int sourceOffset = (offsetY * atlas.Width + offsetX) * 4;
            var stream = bitmapStream;
            stream.Position = 0;
            if (w == atlas.Width)
                stream.Write(atlas.PixelsBGRA, sourceOffset, sourceStride * h);
            else
            {
                int rowBytes = w * 4;
                int totalBytes = rowBytes * h;
                if (stationaryUploadBuffer == null || stationaryUploadBuffer.Length != totalBytes)
                    stationaryUploadBuffer = new byte[totalBytes];
                for (int row = 0; row < h; row++)
                    Buffer.BlockCopy(atlas.PixelsBGRA, sourceOffset + row * sourceStride, stationaryUploadBuffer, row * rowBytes, rowBytes);
                stream.Write(stationaryUploadBuffer, 0, totalBytes);
            }
            bitmap.Invalidate();
            uploadMs = GlassProfile.Ms(uploadStarted);
            sourceBrush.Transform = null;
            sourceBrush.Stretch = Stretch.Fill;
            if (sourceBrush.ImageSource != bitmap) sourceBrush.ImageSource = bitmap;
        }
        displayedX = x; displayedY = y; displayedWidth = w; displayedHeight = h; displayedVersion = atlasVersion;
        FrameCount++;
        long appearanceStarted = GlassProfile.Timestamp();
        if (FrameCount <= 2 || (!visualDrag && MotionClock >= backgroundMotionUntil))
            FrameUpdated?.Invoke();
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
        if ((visualDrag || retainedVisualBounds) && !followMovingHost)
        {
            x = visualBounds.Left; y = visualBounds.Top;
            width = visualBounds.Right - x; height = visualBounds.Bottom - y;
            return width > 0 && height > 0;
        }
        return TryGetHostRenderBounds(out x, out y, out width, out height);
    }

    Metrics? ComputeMetrics(byte[] pixels, int frameWidth, int frameHeight, int frameX, int frameY,
        int cardX, int cardY, int cardWidth, int cardHeight, AnalysisRegions regions)
    {
        if (cardWidth <= 0 || cardHeight <= 0 || frameWidth <= 0 || frameHeight <= 0 ||
            pixels.Length < (long)frameWidth * frameHeight * 4) return null;
        int left = cardX - frameX, top = cardY - frameY;
        if (left < 0 || top < 0 || left + cardWidth > frameWidth || top + cardHeight > frameHeight) return null;
        double light = 0, textLight = 0;
        int samples = 0, textSamples = 0;
        int textBoundary = (int)(cardWidth * .55);
        for (int row = 0; row < cardHeight; row += 4)
        for (int column = 0; column < cardWidth; column += 4)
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
                for (int row = 0; row < regionH; row += 4)
                for (int column = 0; column < regionW; column += 4)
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
                const int stride = 4;
                int sampledRows = 0, sampledCols = (regionW + stride - 1) / stride;
                var colAccum = new double[sampledCols];
                for (int row = 0; row < regionH; row += stride)
                {
                    sampledRows++;
                    double rowLight = 0;
                    int colIdx = 0;
                    for (int column = 0; column < regionW; column += stride, colIdx++)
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
