using System;
using System.Buffers;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Capture;
using Windows.Graphics.Imaging;

namespace OffWorkWidget.WinUI;

internal static partial class CompositorWindowCapture
{
    sealed partial class Source
    {
        void ItemClosed(GraphicsCaptureItem sender, object args)
        { Volatile.Write(ref closed, true); Dispose("item-closed", deferRelease: true); }

        void FrameArrived(Direct3D11CaptureFramePool sender, object args)
        {
            Exception? failedEx = null;
            bool notifyDirectGpu = false;
            bool clearRetry = false;
            lock (sync)
            {
                if (disposed) return;
                if (!firstFrameLogged)
                {
                    firstFrameLogged = true;
                    clearRetry = true;
                    if (GlassProfile.Enabled) GlassProfile.Event("source-first " + ClassName(Handle) + " " + (Environment.TickCount64 - createdAt));
                }
                try
                {
                    var next = sender.TryGetNextFrame();
                    if (next == null) return;
                    var gpuLease = new GpuFrameLease(next);
                    var prevGpu = Interlocked.Exchange(ref latestGpu, gpuLease);
                    prevGpu?.Dispose();
                    Interlocked.Increment(ref gpuFrameSerial);
                    long now = Environment.TickCount64;
                    if (VerifiedOpaque && now < Volatile.Read(ref directGpuUntil))
                    {
                        // Invalidate any older CPU mirror so transitioning back from DirectGPU to multi-window
                        // CPU composition never flashes a minutes-old stale frame.
                        var oldCpu = latest;
                        if (oldCpu != null)
                        {
                            Interlocked.Add(ref cachedPixels, -oldCpu.PixelCount);
                            Volatile.Write(ref latest, null);
                            oldCpu.Dispose();
                        }
                        // Zero-readback VRAM fast path: skip CPU staging Map() entirely and signal immediately.
                        contentActiveUntil = now + 600;
                        notifyDirectGpu = true;
                    }
                    else if (!inFlight)
                    {
                        inFlight = true;
                        _ = Task.Run(ReadFramesAsync);
                    }
                }
                catch (Exception ex) { failedEx = ex; }
            }
            if (clearRetry)
            {
                lock (gate) { retryAfter.Remove(Handle); }
            }
            if (notifyDirectGpu)
            {
                Interlocked.Increment(ref revision);
                ContentChanged?.Invoke();
            }
            if (failedEx != null) Fail(failedEx, deferRelease: true);
        }

        async Task ReadFramesAsync()
        {
            try
            {
                while (true)
                {
                    bool fast = !cropDisabled && crop != null && Environment.TickCount64 < contentActiveUntil;
                    SetCaptureRate(fast);
                    bool refreshRequested;
                    GpuFrameLease? gpuSnapshot = null;
                    lock (sync)
                    {
                        if (disposed) return;
                        var curCheck = Volatile.Read(ref latestGpu);
                        if (curCheck == null) return;
                        if (!regionRefresh && ReferenceEquals(curCheck, lastCpuReadGpu)) return;
                        refreshRequested = regionRefresh;
                    }
                    int nativeFast = Math.Clamp(TargetFrameIntervalMs, 4, FrameIntervalMilliseconds);
                    int interval = refreshRequested ? 0 : (fast ? nativeFast : FrameIntervalMilliseconds);
                    // Use Stopwatch (sub-ms monotonic clock) instead of Environment.TickCount64 (15.625ms OS tick)
                    // so 120Hz/144Hz/165Hz/240Hz displays never suffer 15ms quantization stalls during video/scroll/drag.
                    double elapsedMs = lastReadStamp == 0
                        ? interval
                        : (Stopwatch.GetTimestamp() - lastReadStamp) * 1000.0 / Stopwatch.Frequency;
                    int delay = interval <= 0 ? 0 : (int)Math.Ceiling(interval - elapsedMs);
                    if (delay >= 2) await Task.Delay(delay);
                    lock (sync)
                    {
                        if (disposed) return;
                        var cur = Volatile.Read(ref latestGpu);
                        if (cur == null || (!regionRefresh && ReferenceEquals(cur, lastCpuReadGpu)) || !cur.Retain()) return;
                        gpuSnapshot = cur;
                        lastCpuReadGpu = cur;
                        regionRefresh = false;
                        lastReadStamp = Stopwatch.GetTimestamp();
                    }
                    using (gpuSnapshot)
                    {
                        var size = new Windows.Graphics.SizeInt32 { Width = gpuSnapshot.Width, Height = gpuSnapshot.Height };
                        if (size.Width <= 0 || size.Height <= 0 || (long)size.Width * size.Height > PixelBudget) continue;
                        var surface = gpuSnapshot.Surface;
                        var original = surface.Description;
                        // A frame-pool surface can differ from ContentSize, especially during
                        // resizing. Preserve the session and use only the valid intersection.
                        int validWidth = Math.Min(original.Width, size.Width), validHeight = Math.Min(original.Height, size.Height);
                        if (validWidth <= 0 || validHeight <= 0) continue;
                        if (!surfaceMismatchLogged && (original.Width != size.Width || original.Height != size.Height))
                        {
                            surfaceMismatchLogged = true;
                            Trace("surface-size content=" + size.Width + "x" + size.Height + " surface=" + original.Width + "x" + original.Height);
                        }
                        int left = 0, top = 0, pixelWidth = validWidth, pixelHeight = validHeight;
                        bool cropped = false;
                        var region = Volatile.Read(ref requestedRegion);
                        if (!cropDisabled && region != null &&
                            WindowBackdropCapture.TryGetCaptureOrigin(Handle, size.Width, size.Height, out int originX, out int originY))
                        {
                            // Stationary crop margin must be at least 2x WindowBackdropCapture's 128px lookAhead
                            // so idle windows never trigger spurious recrops and fast background windows crossing
                            // a stationary widget never exhaust the WGC runway mid-drag.
                            int cropMargin = HostMoving ? 192 : 256;
                            pixelWidth = Math.Min(validWidth, region.Width + cropMargin * 2);
                            pixelHeight = Math.Min(validHeight, region.Height + cropMargin * 2);
                            left = Math.Clamp(region.X - originX - cropMargin, 0, validWidth - pixelWidth);
                            top = Math.Clamp(region.Y - originY - cropMargin, 0, validHeight - pixelHeight);
                            try
                            {
                                crop ??= new NativeCaptureCrop(device!);
                                crop.Copy(surface, left, top, pixelWidth, pixelHeight);
                                cropped = true;
                            }
                            catch (Exception error)
                            {
                                DisableCrop(error);
                                left = top = 0; pixelWidth = validWidth; pixelHeight = validHeight;
                            }
                        }
                        int width = pixelWidth, height = pixelHeight;
                        long count = (long)width * height;
                        if (count <= 0 || count > PixelBudget) continue;
                        byte[] pixels = ArrayPool<byte>.Shared.Rent(checked((int)(count * 4)));
                        bool published = false;
                        try
                        {
                            if (cropped)
                            {
                                try { crop!.ReadPixels(pixels); }
                                catch (Exception error)
                                {
                                    DisableCrop(error); cropped = false;
                                    left = top = 0; width = validWidth; height = validHeight;
                                    count = (long)width * height;
                                    var fullPixels = ArrayPool<byte>.Shared.Rent(checked((int)(count * 4)));
                                    ArrayPool<byte>.Shared.Return(pixels); pixels = fullPixels;
                                }
                            }
                            if (!cropped)
                            {
                                using var bitmap = await SoftwareBitmap.CreateCopyFromSurfaceAsync(surface, BitmapAlphaMode.Premultiplied);
                                if (bitmap.PixelWidth < width || bitmap.PixelHeight < height) continue;
                                NativeCaptureCrop.CopyPixels(bitmap, pixels, width, height);
                            }
                            // An evicted source releases its pixel reservation on a worker.
                            // Retain a static source's only frame while that release completes.
                            for (int retry = 0; retry < 20; retry++)
                            {
                                lock (sync)
                                {
                                    if (disposed) return;
                                    var previousFrame = latest;
                                    long previous = previousFrame?.PixelCount ?? 0;
                                    if (Reserve(count - previous))
                                    {
                                        bool changed = previousFrame == null || previousFrame.Width != size.Width || previousFrame.Height != size.Height ||
                                            previousFrame.PixelLeft != left || previousFrame.PixelTop != top || previousFrame.PixelWidth != width ||
                                            previousFrame.PixelHeight != height || !PixelsEqualFast(pixels.AsSpan(0, (int)(count * 4)), previousFrame.PixelsBGRA.AsSpan(0, (int)(count * 4)));
                                        Volatile.Write(ref latest, new Frame(size.Width, size.Height, pixels, started, left, top, width, height, true));
                                        published = true;
                                        previousFrame?.Dispose();
                                        if (changed)
                                        {
                                            if (cropped) contentActiveUntil = Environment.TickCount64 + 600;
                                            Interlocked.Increment(ref revision);
                                            ContentChanged?.Invoke();
                                        }
                                        break;
                                    }
                                }
                                await Task.Delay(100);
                            }
                        }
                        finally { if (!published) ArrayPool<byte>.Shared.Return(pixels); }
                    }
                }
            }
            catch (Exception ex) { Fail(ex); }
            finally
            {
                lock (sync)
                {
                    inFlight = false;
                    if (disposed) ReleaseResources();
                    else if (latestGpu != null && (regionRefresh || !ReferenceEquals(latestGpu, lastCpuReadGpu)))
                    { inFlight = true; _ = Task.Run(ReadFramesAsync); }
                }
            }
        }

        void SetCaptureRate(bool fast)
        {
            lock (sync)
            {
                if (disposed || session == null || fastCapture == fast) return;
                int fastMs = Math.Clamp(TargetFrameIntervalMs, 4, FrameIntervalMilliseconds);
                LimitCaptureRate(session, fast ? fastMs : FrameIntervalMilliseconds);
                Volatile.Write(ref fastCapture, fast);
            }
        }

        void DisableCrop(Exception error)
        {
            Volatile.Write(ref lastError, "GPU crop fallback: " + error.Message);
            cropDisabled = true; crop?.Dispose(); crop = null;
            SetCaptureRate(false);
        }
    }
}
