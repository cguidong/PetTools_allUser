using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace OffWorkWidget.WinUI;

internal static partial class CompositorWindowCapture
{
    sealed partial class Source : IDisposable
    {
        readonly object sync = new object();
        readonly long diagnosticSource, diagnosticWindow;
        readonly DateTime started = DateTime.UtcNow;
        readonly long createdAt = Environment.TickCount64;
        long lastUse = Environment.TickCount64, lastReadStamp, lastSizeCheck;
        int poolWidth, poolHeight, widthInset, heightInset;
        bool disposed, inFlight, closed, firstFrameLogged, surfaceMismatchLogged, ownsDevice;
        Frame? latest;
        GpuFrameLease? latestGpu;
        long gpuFrameSerial;
        long directGpuUntil;
        long cpuFallbackStartedAt;
        int verifiedOpaque;
        Region? requestedRegion;
        NativeCaptureCrop? crop;
        bool cropDisabled;
        int appliedIntervalMs = -1;
        long contentActiveUntil;
        bool regionRefresh;
        int rateChangeScheduled;
        GpuFrameLease? lastCpuReadGpu;
        IDirect3DDevice? device;
        GraphicsCaptureItem? item;
        Direct3D11CaptureFramePool? pool;
        GraphicsCaptureSession? session;

        internal IntPtr Handle { get; }
        internal long LastUse => Interlocked.Read(ref lastUse);
        internal bool VerifiedOpaque
        {
            get => Volatile.Read(ref verifiedOpaque) != 0;
            set
            {
                int next = value ? 1 : 0;
                int prev = Interlocked.Exchange(ref verifiedOpaque, next);
                if (prev != next)
                    Interlocked.Add(ref verifiedOpaqueCount, next == 1 ? 1 : -1);
            }
        }

        internal bool IsStarting => !Volatile.Read(ref disposed) && !Volatile.Read(ref closed) &&
            (Environment.TickCount64 - createdAt < 500 ||
             (Volatile.Read(ref latest) == null && Environment.TickCount64 - Volatile.Read(ref cpuFallbackStartedAt) < 150));

        internal bool IsExpired => Volatile.Read(ref closed) || Environment.TickCount64 - Interlocked.Read(ref lastUse) >= 30000;

        internal Frame? Latest
        {
            get
            {
                while (!Volatile.Read(ref disposed))
                {
                    var frame = Volatile.Read(ref latest);
                    if (frame == null) return null;
                    if (frame.Retain()) return frame;
                }
                return null;
            }
        }

        internal Source(IntPtr hwnd)
        {
            Handle = hwnd;
            if (GlassProfile.Enabled)
            {
                diagnosticSource = Interlocked.Increment(ref nextDiagnosticSource);
                // The caller owns gate. Limit diagnostic-only bookkeeping.
                if (!diagnosticWindows.TryGetValue(hwnd, out diagnosticWindow))
                {
                    if (diagnosticWindows.Count >= 4096) diagnosticWindows.Clear();
                    diagnosticWindow = ++nextDiagnosticWindow;
                    diagnosticWindows[hwnd] = diagnosticWindow;
                }
                Trace("create");
            }
        }

        void Trace(string action)
        {
            if (GlassProfile.Enabled)
                GlassProfile.Event("capture-session " + action + " sid=" + diagnosticSource + " wid=" + diagnosticWindow + " class=" + ClassName(Handle));
        }

        internal void Touch(Region? region, bool directGpu = false)
        {
            long now = Environment.TickCount64;
            if (directGpu)
            {
                Volatile.Write(ref directGpuUntil, now + 1000);
                if (Volatile.Read(ref appliedIntervalMs) != 0 && Interlocked.CompareExchange(ref rateChangeScheduled, 1, 0) == 0)
                    _ = Task.Run(() =>
                    {
                        try { SetCaptureRate(true); }
                        finally { Volatile.Write(ref rateChangeScheduled, 0); }
                    });
            }
            else
            {
                Volatile.Write(ref requestedRegion, region);
                bool wasDirect = now < Volatile.Read(ref directGpuUntil);
                if (wasDirect) Volatile.Write(ref directGpuUntil, 0);
                if (wasDirect)
                {
                    bool launchReader = false;
                    lock (sync)
                    {
                        if (!disposed && latestGpu != null && !ReferenceEquals(latestGpu, lastCpuReadGpu))
                        {
                            Volatile.Write(ref cpuFallbackStartedAt, now);
                            // Bypass the throttle on DirectGPU -> CPU edge-crossing handoff so the
                            // CPU cropped frame arrives in <1ms with zero visible stutter.
                            regionRefresh = true;
                            if (!inFlight)
                            {
                                inFlight = true;
                                launchReader = true;
                            }
                        }
                    }
                    if (launchReader) _ = Task.Run(ReadFramesAsync);
                }
                int desiredIdleMs = Math.Clamp(TargetFrameIntervalMs, FrameIntervalMilliseconds, 100);
                if (Volatile.Read(ref appliedIntervalMs) != desiredIdleMs &&
                    now >= Volatile.Read(ref contentActiveUntil) &&
                    Interlocked.CompareExchange(ref rateChangeScheduled, 1, 0) == 0)
                    _ = Task.Run(() =>
                    {
                        try
                        {
                            if (Environment.TickCount64 >= Volatile.Read(ref contentActiveUntil) &&
                                Environment.TickCount64 >= Volatile.Read(ref directGpuUntil))
                                SetCaptureRate(false);
                        }
                        finally { Volatile.Write(ref rateChangeScheduled, 0); }
                    });
            }
            Interlocked.Exchange(ref lastUse, now);
            long previous = Interlocked.Read(ref lastSizeCheck);
            if (now - previous >= 100 && Interlocked.CompareExchange(ref lastSizeCheck, now, previous) == previous)
                _ = Task.Run(CheckSize);
        }

        internal bool TryRetainLatestGpu(out GpuFrameLease? lease, out long serial)
        {
            lease = null;
            serial = 0;
            lock (sync)
            {
                if (disposed || latestGpu == null) return false;
                if (!latestGpu.Retain()) return false;
                lease = latestGpu;
                serial = Interlocked.Read(ref gpuFrameSerial);
                return true;
            }
        }

        void CheckSize()
        {
            try
            {
                if (!GetWindowRect(Handle, out var bounds)) return;
                bool sizeChanged = false;
                lock (sync)
                {
                    if (disposed || pool == null) return;
                    int width = bounds.Right - bounds.Left - widthInset, height = bounds.Bottom - bounds.Top - heightInset;
                    if (width <= 0 || height <= 0 || (long)width * height > PixelBudget || (width == poolWidth && height == poolHeight)) return;
                    // Some layered windows keep an old-size capture item after resizing. Recreate the
                    // source instead of scaling that stale frame into the new native bounds.
                    Trace("size-change old=" + poolWidth + "x" + poolHeight + " new=" + width + "x" + height);
                    Volatile.Write(ref closed, true);
                    sizeChanged = true;
                }
                // Dispose OUTSIDE lock (sync) with deferred WinRT release to prevent AB/BA deadlock
                // with WGC's FrameArrived callback waiting on lock (sync).
                if (sizeChanged) Dispose("size-change", deferRelease: true);
            }
            catch (Exception ex) { Fail(ex, deferRelease: true); }
        }

        void Fail(Exception error, bool deferRelease = false)
        {
            // A denied/unsupported source must not recreate D3D devices every sampling tick.
            lock (gate)
            {
                if (sources.TryGetValue(Handle, out var current) && ReferenceEquals(current, this))
                {
                    if (retryAfter.Count >= 128 && !retryAfter.ContainsKey(Handle))
                    {
                        IntPtr oldest = IntPtr.Zero; long expiry = long.MaxValue;
                        foreach (var entry in retryAfter)
                            if (entry.Value.Until < expiry) { oldest = entry.Key; expiry = entry.Value.Until; }
                        if (oldest != IntPtr.Zero) retryAfter.Remove(oldest);
                    }
                    int priorFailures = retryAfter.TryGetValue(Handle, out var prev) ? prev.Failures : 0;
                    int nextFailures = priorFailures + 1;
                    int backoffMs;
                    if (error is ObjectDisposedException)
                    {
                        backoffMs = DisposedRetryMilliseconds;
                    }
                    else if ((error is InvalidOperationException or ArgumentException) && WindowBackdropCapture.IsWindowAvailable(Handle))
                    {
                        // Fast 150ms first retry for newly-opened/restored windows whose DWM size is transiently 0x0,
                        // then exponential backoff (150 -> 400 -> 1200 -> 5000ms) so permanently uncapturable HWNDs
                        // never churn WGC sessions.
                        backoffMs = nextFailures switch
                        {
                            1 => TransientRetryMilliseconds,
                            2 => 400,
                            3 => 1200,
                            _ => FailureRetryMilliseconds
                        };
                    }
                    else
                    {
                        backoffMs = FailureRetryMilliseconds;
                    }
                    retryAfter[Handle] = (Environment.TickCount64 + backoffMs, nextFailures);
                }
            }
            Volatile.Write(ref closed, true);
            Volatile.Write(ref lastError, error.Message);
            if (GlassProfile.Enabled) GlassProfile.Event("source-fail " + ClassName(Handle) + " " + error.GetType().Name + " " + error.Message);
            if (IsDeviceLost(error)) ResetSharedDevice();
            Dispose("failure-" + error.GetType().Name, deferRelease);
        }

        internal void RequestRefresh()
        {
            lock (sync)
            {
                if (disposed) return;
                regionRefresh = true;
                if (inFlight || latestGpu == null) return;
                inFlight = true;
            }
            _ = Task.Run(ReadFramesAsync);
        }

        internal void Initialize()
        {
            IDirect3DDevice? newDevice = null;
            GraphicsCaptureItem? newItem = null;
            Direct3D11CaptureFramePool? newPool = null;
            GraphicsCaptureSession? newSession = null;
            bool createdOwnedDevice = false;
            Interlocked.Increment(ref activeSharedDeviceUsers);
            try
            {
                if (!IsWindow(Handle) || !GraphicsCaptureSession.IsSupported()) throw new NotSupportedException("Window compositor capture is unavailable.");
                var sharedDev = GetOrCreateSharedDevice();
                if (sharedDev != null)
                {
                    newDevice = sharedDev;
                }
                else
                {
                    newDevice = CreateDevice();
                    createdOwnedDevice = true;
                }
                newItem = CreateItem(Handle);
                if (newItem.Size.Width <= 0 || newItem.Size.Height <= 0 || (long)newItem.Size.Width * newItem.Size.Height > PixelBudget)
                    throw new InvalidOperationException($"Window capture size invalid: {newItem.Size.Width}x{newItem.Size.Height}.");
                // Four buffers allow holding latestGpu in VRAM while producer & reader overlap with zero stall.
                newPool = Direct3D11CaptureFramePool.CreateFreeThreaded(newDevice, DirectXPixelFormat.B8G8R8A8UIntNormalized, 4, newItem.Size);
                newSession = newPool.CreateCaptureSession(newItem);
                // The cursor flag only exists from Windows 10 2004 onward.
                if (Windows.Foundation.Metadata.ApiInformation.IsPropertyPresent(
                    "Windows.Graphics.Capture.GraphicsCaptureSession", "IsCursorCaptureEnabled"))
                {
#pragma warning disable CA1416
                    newSession.IsCursorCaptureEnabled = false;
#pragma warning restore CA1416
                }
                int initInterval = Math.Clamp(TargetFrameIntervalMs, FrameIntervalMilliseconds, 100);
                LimitCaptureRate(newSession, initInterval);
                // Windows 10 19041/19045 supports WGC but not this newer border property.
                // Retain its system-default capture border; never request permission here.
                TryDisableCaptureBorder(newSession);
                GraphicsCaptureSession? sessionToStart = null;
                lock (sync)
                {
                    if (disposed) return;
                    device = newDevice; newDevice = null;
                    ownsDevice = createdOwnedDevice;
                    item = newItem; newItem = null;
                    pool = newPool; newPool = null;
                    session = newSession; sessionToStart = newSession; newSession = null;
                    appliedIntervalMs = initInterval;
                    poolWidth = item.Size.Width; poolHeight = item.Size.Height;
                    if (GetWindowRect(Handle, out var bounds))
                    { widthInset = bounds.Right - bounds.Left - poolWidth; heightInset = bounds.Bottom - bounds.Top - poolHeight; }
                    item.Closed += ItemClosed;
                    pool.FrameArrived += FrameArrived;
                }
                // Start WGC capture OUTSIDE lock (sync) so synchronous/immediate FrameArrived delivery
                // can never deadlock against this thread.
                if (sessionToStart != null && !Volatile.Read(ref disposed))
                {
                    sessionToStart.StartCapture();
                    Trace("started");
                }
                if (GlassProfile.Enabled) GlassProfile.Event("source-start " + ClassName(Handle));
            }
            catch (Exception ex) { Fail(ex, deferRelease: true); }
            finally
            {
                // A window can close while its capture session is being created.
                // Each WinRT wrapper may already have been closed by that transition.
                try { newSession?.Dispose(); } catch (ObjectDisposedException) { }
                try { newPool?.Dispose(); } catch (ObjectDisposedException) { }
                // NEVER dispose sharedCaptureDevice here (even if ResetSharedDevice swapped the static ref mid-init).
                if (newDevice != null && createdOwnedDevice)
                    try { newDevice.Dispose(); } catch (ObjectDisposedException) { }
                try { if (newItem != null) ((IWinRTObject)newItem).NativeObject.Dispose(); } catch (ObjectDisposedException) { }
                Interlocked.Decrement(ref activeSharedDeviceUsers);
            }
        }

        public void Dispose() => Dispose("unspecified");

        internal void Dispose(string reason, bool deferRelease = false)
        {
            Action? releaseAction = null;
            GpuFrameLease? oldGpu = null;
            Frame? oldLatest = null;
            lock (sync)
            {
                if (disposed) return;
                disposed = true;
                VerifiedOpaque = false;
                Trace("stop reason=" + reason);
                lastCpuReadGpu = null;
                oldGpu = Interlocked.Exchange(ref latestGpu, null);
                oldLatest = latest;
                if (oldLatest != null) { Interlocked.Add(ref cachedPixels, -oldLatest.PixelCount); latest = null; }
                if (!inFlight) releaseAction = DetachResourcesLocked();
            }
            // Dispose GPU frame leases and WinRT capture pool OUTSIDE lock (sync) to prevent lock inversion.
            oldGpu?.Dispose();
            oldLatest?.Dispose();
            if (releaseAction != null)
            {
                if (deferRelease) _ = ThreadPool.QueueUserWorkItem(_ => releaseAction());
                else releaseAction();
            }
        }

        Action? DetachResourcesLocked()
        {
            var localItem = item;
            var localPool = pool;
            var localSession = session;
            var localCrop = crop;
            var localDevice = ownsDevice ? device : null;
            session = null; pool = null; device = null; item = null; crop = null;
            if (localItem == null && localPool == null && localSession == null && localCrop == null && localDevice == null)
                return null;
            return () =>
            {
                if (localItem != null) { try { localItem.Closed -= ItemClosed; } catch { } }
                if (localPool != null) { try { localPool.FrameArrived -= FrameArrived; } catch { } }
                if (localSession != null) Trace("session-close");
                try { localSession?.Dispose(); } catch { }
                try { localPool?.Dispose(); } catch { }
                try { localCrop?.Dispose(); } catch { }
                try { localDevice?.Dispose(); } catch { }
                if (localItem != null) { try { ((IWinRTObject)localItem).NativeObject.Dispose(); } catch { } }
            };
        }

        void ReleaseResources()
        {
            Action? releaseAction;
            lock (sync) { releaseAction = DetachResourcesLocked(); }
            if (releaseAction != null)
                _ = ThreadPool.QueueUserWorkItem(_ => releaseAction());
        }
    }
}
