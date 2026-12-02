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
            if (Volatile.Read(ref disposed)) return;
            Exception? failedEx = null;
            bool notifyDirectGpu = false;
            bool clearRetry = false;
            bool launchReader = false;
            Direct3D11CaptureFrame? next = null;
            GpuFrameLease? gpuLease = null;
            GpuFrameLease? prevGpu = null;
            Frame? oldCpu = null;
            try
            {
                // Acquire WGC frame OUTSIDE lock (sync) so we never invert lock order with WGC's internal pool lock.
                next = sender.TryGetNextFrame();
                if (next == null) return;
                gpuLease = new GpuFrameLease(next);
                next = null; // owned by gpuLease

                lock (sync)
                {
                    if (disposed)
                    {
                        prevGpu = gpuLease;
                        gpuLease = null;
                    }
                    else
                    {
                        if (!firstFrameLogged)
                        {
                            firstFrameLogged = true;
                            clearRetry = true;
                            if (GlassProfile.Enabled) GlassProfile.Event("source-first " + ClassName(Handle) + " " + (Environment.TickCount64 - createdAt));
                        }
                        prevGpu = Interlocked.Exchange(ref latestGpu, gpuLease);
                        gpuLease = null;
                        Interlocked.Increment(ref gpuFrameSerial);
                        long now = Environment.TickCount64;
                        if (VerifiedOpaque && now < Volatile.Read(ref directGpuUntil))
                        {
                            // Invalidate any older CPU mirror so transitioning back from DirectGPU to multi-window
                            // CPU composition never flashes a minutes-old stale frame.
                            oldCpu = latest;
                            if (oldCpu != null)
                            {
                                Interlocked.Add(ref cachedPixels, -oldCpu.PixelCount);
                                Volatile.Write(ref latest, null);
                            }
                            // Zero-readback VRAM fast path: skip CPU staging Map() entirely and signal immediately.
                            Volatile.Write(ref contentActiveUntil, now + 600);
                            notifyDirectGpu = true;
                        }
                        else if (!inFlight)
                        {
                            inFlight = true;
                            launchReader = true;
                        }
                    }
                }
            }
            catch (Exception ex) { failedEx = ex; }
            finally
            {
                // Always dispose released WGC frames OUTSIDE lock (sync).
                try { next?.Dispose(); } catch { }
                try { gpuLease?.Dispose(); } catch { }
                try { prevGpu?.Dispose(); } catch { }
                try { oldCpu?.Dispose(); } catch { }
            }
            if (launchReader) _ = Task.Run(ReadFramesAsync);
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
            Interlocked.Increment(ref activeSharedDeviceUsers);
            try
            {
                while (true)
                {
                    bool fast = Environment.TickCount64 < Volatile.Read(ref contentActiveUntil) || HostMoving;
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
                    // When fast (active motion/video/drag), target ~75% of native frame period so VSync arrival
                    // jitter never beats against Task.Delay to halve 60-240Hz throughput; slow (<60Hz) panels
                    // respect TargetFrameIntervalMs up to 100ms cleanly.
                    int targetMs = Math.Clamp(TargetFrameIntervalMs, 4, 100);
                    double intervalMs = refreshRequested
                        ? 0
                        : (fast ? (SupportsMinUpdateInterval && !cropDisabled ? targetMs * 0.65 : targetMs * 0.78)
                                : Math.Max(FrameIntervalMilliseconds, targetMs));
                    // Use Stopwatch (sub-ms monotonic clock) instead of Environment.TickCount64 (15.625ms OS tick)
                    // so 120Hz/144Hz/165Hz/200Hz/240Hz displays never suffer 15ms quantization stalls.
                    double elapsedMs = lastReadStamp == 0
                        ? intervalMs
                        : (Stopwatch.GetTimestamp() - lastReadStamp) * 1000.0 / Stopwatch.Frequency;
                    int delay = intervalMs <= 0 ? 0 : (int)Math.Floor(intervalMs - elapsedMs);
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
                            // Drag crop margin (384px) MUST exceed DesktopGlassSource's 256px look-ahead atlas margin
                            // so dragging across Chrome/Taskbar never loops on 'crop:*' pending holds (100-752ms).
                            int cropMargin = HostMoving ? 384 : 320;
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
                                            Volatile.Write(ref contentActiveUntil, Environment.TickCount64 + 600);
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
            catch (Exception ex) { Fail(ex, deferRelease: true); }
            finally
            {
                Interlocked.Decrement(ref activeSharedDeviceUsers);
                bool relaunch = false;
                bool needRelease = false;
                lock (sync)
                {
                    inFlight = false;
                    if (disposed) needRelease = true;
                    else if (latestGpu != null && (regionRefresh || !ReferenceEquals(latestGpu, lastCpuReadGpu)))
                    { inFlight = true; relaunch = true; }
                }
                if (needRelease) ReleaseResources();
                else if (relaunch) _ = Task.Run(ReadFramesAsync);
            }
        }

        void SetCaptureRate(bool fast)
        {
            // When fast (active motion/video/DirectGPU), set MinUpdateInterval = 0 so WGC delivers
            // every true DWM VSync frame with zero beat-frequency drop on 60-240Hz panels (and 0 CPU while static).
            int targetMs = fast ? 0 : Math.Clamp(TargetFrameIntervalMs, FrameIntervalMilliseconds, 100);
            GraphicsCaptureSession? localSession;
            lock (sync)
            {
                if (disposed || session == null || appliedIntervalMs == targetMs) return;
                localSession = session;
                appliedIntervalMs = targetMs;
            }
            // Invoke WinRT MinUpdateInterval OUTSIDE lock (sync) to eliminate AB/BA deadlock with FrameArrived.
            LimitCaptureRate(localSession, targetMs);
        }

        void DisableCrop(Exception error)
        {
            Volatile.Write(ref lastError, "GPU crop fallback: " + error.Message);
            cropDisabled = true; crop?.Dispose(); crop = null;
            SetCaptureRate(false);
        }
    }
}
