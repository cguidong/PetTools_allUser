using System;
using System.Collections.Generic;
using System.Buffers;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using Windows.Graphics.Imaging;
using WinRT;

namespace OffWorkWidget.WinUI;

// Alpha-preserving capture for transparent underlying windows. Never requests capture consent.
internal static class CompositorWindowCapture
{
    internal sealed class Frame : IDisposable
    {
        int references = 1;
        readonly bool pooled;
        internal int Width { get; }
        internal int Height { get; }
        internal int PixelLeft { get; }
        internal int PixelTop { get; }
        internal int PixelWidth { get; }
        internal int PixelHeight { get; }
        internal long PixelCount => (long)PixelWidth * PixelHeight;
        // Premultiplied BGRA8. Consumers must treat this published snapshot as read-only.
        internal byte[] PixelsBGRA { get; }
        internal DateTime CaptureStartedUtc { get; }
        internal DateTime CapturedAtUtc { get; }
        internal Frame(int width, int height, byte[] pixels, DateTime started)
            : this(width, height, pixels, started, 0, 0, width, height) { }
        internal Frame(int width, int height, byte[] pixels, DateTime started, int left, int top, int pixelWidth, int pixelHeight, bool pooled = false)
        { Width = width; Height = height; PixelsBGRA = pixels; CaptureStartedUtc = started; CapturedAtUtc = DateTime.UtcNow;
            PixelLeft = left; PixelTop = top; PixelWidth = pixelWidth; PixelHeight = pixelHeight; this.pooled = pooled; }
        internal bool Retain()
        {
            int old;
            do { old = Volatile.Read(ref references); if (old == 0) return false; }
            while (Interlocked.CompareExchange(ref references, old + 1, old) != old);
            return true;
        }
        // Each successful TryGetFrame acquisition releases one reader reference.
        public void Dispose()
        { if (Interlocked.Decrement(ref references) == 0 && pooled) ArrayPool<byte>.Shared.Return(PixelsBGRA); }
    }

    internal sealed class GpuFrameLease : IDisposable
    {
        int references = 1;
        readonly Direct3D11CaptureFrame frame;
        internal IDirect3DSurface Surface { get; }
        internal int Width { get; }
        internal int Height { get; }
        internal GpuFrameLease(Direct3D11CaptureFrame frame)
        {
            this.frame = frame;
            Surface = frame.Surface;
            var size = frame.ContentSize;
            Width = size.Width;
            Height = size.Height;
        }
        internal bool Retain()
        {
            int old;
            do { old = Volatile.Read(ref references); if (old == 0) return false; }
            while (Interlocked.CompareExchange(ref references, old + 1, old) != old);
            return true;
        }
        public void Dispose()
        {
            if (Interlocked.Decrement(ref references) == 0)
            {
                try { frame.Dispose(); } catch { }
            }
        }
    }

    sealed class Region
    {
        internal readonly int X, Y, Width, Height;
        internal Region(int x, int y, int width, int height) { X = x; Y = y; Width = width; Height = height; }
    }

    const long PixelBudget = 16_000_000;
    static readonly object gate = new object();
    static readonly object sharedDeviceLock = new object();
    static IDirect3DDevice? sharedCaptureDevice;
    static int sharedDeviceGeneration;
    internal static int SharedDeviceGeneration => Volatile.Read(ref sharedDeviceGeneration);
    static readonly Dictionary<IntPtr, Source> sources = new Dictionary<IntPtr, Source>();
    static readonly Dictionary<IntPtr, (long Until, int Failures)> retryAfter = new Dictionary<IntPtr, (long Until, int Failures)>();
    // Diagnostic IDs are process-local and do not expose native window handles.
    static readonly Dictionary<IntPtr, long> diagnosticWindows = new Dictionary<IntPtr, long>();
    static long nextDiagnosticWindow, nextDiagnosticSource;
    // The compositor only delivers frames when content changes, so an uncapped
    // source costs nothing while static and delivers the first change on the next
    // display frame instead of waiting for a throttle window.
    const int FrameIntervalMilliseconds = 16, FastFrameIntervalMilliseconds = 8, FailureRetryMilliseconds = 5000, TransientRetryMilliseconds = 150, DisposedRetryMilliseconds = 250;
    internal static volatile bool HostMoving;
    // Tracks the active monitor's native frame period (e.g. 6ms at 144Hz, 4ms at 240Hz) so
    // live background video/scrolling & drag recrops stay locked to the display's real refresh rate.
    internal static volatile int TargetFrameIntervalMs = FastFrameIntervalMilliseconds;
    static readonly Timer reaper = new Timer(_ => Reap(), null, 1000, 1000);
    static long cachedPixels;
    static string? lastError;
    static long revision;

    static bool PixelsEqualFast(ReadOnlySpan<byte> a, ReadOnlySpan<byte> b)
    {
        if (a.Length != b.Length) return false;
        int len = a.Length;
        if (len >= 96)
        {
            int step = (len / 24) & ~3;
            if (step >= 4)
            {
                for (int i = 0; i <= len - 4; i += step)
                    if (a[i] != b[i] || a[i + 1] != b[i + 1] || a[i + 2] != b[i + 2] || a[i + 3] != b[i + 3]) return false;
            }
        }
        return a.SequenceEqual(b);
    }
    internal static long Revision => Interlocked.Read(ref revision);
    internal static event Action? ContentChanged;
    internal static string? LastError => Volatile.Read(ref lastError);

    // First use starts capture on a worker and returns immediately, without waiting for a frame.
    internal static bool TryGetFrame(IntPtr hwnd, out Frame? frame)
        => TryGetFrame(hwnd, null, out frame);

    internal static bool TryGetFrame(IntPtr hwnd, int x, int y, int width, int height, out Frame? frame)
        => TryGetFrame(hwnd, new Region(x, y, width, height), out frame);

    static Source? GetOrCreateSource(IntPtr hwnd)
    {
        if (hwnd == IntPtr.Zero || !WindowBackdropCapture.IsWindowAvailable(hwnd)) return null;
        lock (gate)
        {
            if (retryAfter.TryGetValue(hwnd, out var retry))
            {
                if (Environment.TickCount64 < retry.Until) return null;
            }
            if (sources.TryGetValue(hwnd, out var expired) && expired.IsExpired)
            { sources.Remove(hwnd); _ = Task.Run(() => expired.Dispose("expired-on-access")); }
            if (!sources.TryGetValue(hwnd, out var source))
            {
                if (sources.Count >= 8)
                {
                    Source? oldest = null;
                    foreach (var candidate in sources.Values)
                        if (oldest == null || candidate.LastUse < oldest.LastUse) oldest = candidate;
                    // Do not evict sources still being visited in the same sampling pass.
                    if (oldest == null || Environment.TickCount64 - oldest.LastUse < 100) return null;
                    sources.Remove(oldest.Handle);
                    _ = Task.Run(() => oldest.Dispose("capacity-eviction"));
                }
                source = new Source(hwnd);
                sources.Add(hwnd, source);
                _ = Task.Run(source.Initialize);
            }
            return source;
        }
    }

    static bool TryGetFrame(IntPtr hwnd, Region? region, out Frame? frame)
    {
        frame = null;
        var source = GetOrCreateSource(hwnd);
        if (source == null) return false;
        source.Touch(region, directGpu: false);
        frame = source.Latest;
        return frame != null;
    }

    internal static bool IsSourceVerifiedOpaque(IntPtr hwnd)
    {
        lock (gate) return sources.TryGetValue(hwnd, out var source) && source.VerifiedOpaque;
    }

    internal static void MarkSourceVerifiedOpaque(IntPtr hwnd, bool verifiedOpaque)
    {
        lock (gate)
        {
            if (sources.TryGetValue(hwnd, out var source))
                source.VerifiedOpaque = verifiedOpaque;
        }
    }

    internal static bool TryAcquireDirectGpuFrame(IntPtr hwnd, out GpuFrameLease? lease, out long gpuSerial)
    {
        lease = null;
        gpuSerial = 0;
        var source = GetOrCreateSource(hwnd);
        if (source == null || !source.VerifiedOpaque) return false;
        source.Touch(null, directGpu: true);
        return source.TryRetainLatestGpu(out lease, out gpuSerial);
    }

    // A newly starting GPU source has not failed. Do not synchronously repaint
    // its owner window just because the first compositor frame is still pending.
    internal static bool IsStarting(IntPtr hwnd)
    {
        lock (gate) return sources.TryGetValue(hwnd, out var source) && source.IsStarting;
    }

    internal static void ReleaseAll()
    {
        Source[] removed;
        lock (gate) { removed = new List<Source>(sources.Values).ToArray(); sources.Clear(); retryAfter.Clear(); }
        foreach (var source in removed) _ = Task.Run(() => source.Dispose("release-all"));
    }

    internal static void Reset() => ReleaseAll();

    internal static void RequestRefresh(IntPtr hwnd)
    {
        Source? source;
        lock (gate) sources.TryGetValue(hwnd, out source);
        source?.RequestRefresh();
    }

    static void Reap()
    {
        var removed = new List<Source>();
        lock (gate)
        {
            foreach (var pair in sources)
                if (pair.Value.IsExpired || !WindowBackdropCapture.IsWindowAvailable(pair.Key)) removed.Add(pair.Value);
            foreach (var source in removed) sources.Remove(source.Handle);
        }
        foreach (var source in removed) source.Dispose(source.IsExpired ? "reaper-expired" : "window-unavailable");
    }

    static bool Reserve(long delta)
    {
        while (true)
        {
            long old = Interlocked.Read(ref cachedPixels), next = old + delta;
            if (next > PixelBudget) return false;
            if (Interlocked.CompareExchange(ref cachedPixels, next, old) == old) return true;
        }
    }

    sealed class Source : IDisposable
    {
        readonly object sync = new object();
        readonly long diagnosticSource, diagnosticWindow;
        readonly DateTime started = DateTime.UtcNow;
        readonly long createdAt = Environment.TickCount64;
        long lastUse = Environment.TickCount64, lastRead, lastSizeCheck;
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
        bool cropDisabled, fastCapture;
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
            set => Volatile.Write(ref verifiedOpaque, value ? 1 : 0);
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
                if (!Volatile.Read(ref fastCapture) && Interlocked.CompareExchange(ref rateChangeScheduled, 1, 0) == 0)
                    _ = Task.Run(() =>
                    {
                        try { lock (sync) SetCaptureRate(true); }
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
                    lock (sync)
                    {
                        if (!disposed && latestGpu != null && !ReferenceEquals(latestGpu, lastCpuReadGpu))
                        {
                            Volatile.Write(ref cpuFallbackStartedAt, now);
                            if (!inFlight)
                            {
                                inFlight = true;
                                _ = Task.Run(ReadFramesAsync);
                            }
                        }
                    }
                }
                if (Volatile.Read(ref fastCapture) && now >= Volatile.Read(ref contentActiveUntil) &&
                    Interlocked.CompareExchange(ref rateChangeScheduled, 1, 0) == 0)
                    _ = Task.Run(() =>
                    {
                        try
                        {
                            lock (sync)
                                if (Environment.TickCount64 >= contentActiveUntil && Environment.TickCount64 >= Volatile.Read(ref directGpuUntil)) SetCaptureRate(false);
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
                lock (sync)
                {
                    if (disposed || pool == null) return;
                    int width = bounds.Right - bounds.Left - widthInset, height = bounds.Bottom - bounds.Top - heightInset;
                    if (width <= 0 || height <= 0 || (long)width * height > PixelBudget || (width == poolWidth && height == poolHeight)) return;
                    // Some layered windows keep an old-size capture item after resizing. Recreate the
                    // source instead of scaling that stale frame into the new native bounds.
                    Trace("size-change old=" + poolWidth + "x" + poolHeight + " new=" + width + "x" + height);
                    Volatile.Write(ref closed, true);
                    Dispose("size-change");
                }
            }
            catch (Exception ex) { Fail(ex); }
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
            try
            {
                if (!IsWindow(Handle) || !GraphicsCaptureSession.IsSupported()) throw new NotSupportedException("Window compositor capture is unavailable.");
                bool createdOwnedDevice = false;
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
                LimitCaptureRate(newSession);
                // Windows 10 19041/19045 supports WGC but not this newer border property.
                // Retain its system-default capture border; never request permission here.
                if (Windows.Foundation.Metadata.ApiInformation.IsPropertyPresent(
                    "Windows.Graphics.Capture.GraphicsCaptureSession", "IsBorderRequired"))
                {
                    var border = newSession.As<IGraphicsCaptureSession3>();
                    try { border.IsBorderRequired = false; }
                    catch (Exception ex) when (ex is UnauthorizedAccessException || ex is COMException) { }
                    finally { if (Marshal.IsComObject(border)) Marshal.ReleaseComObject(border); }
                }
                lock (sync)
                {
                    if (disposed) return;
                    device = newDevice; newDevice = null;
                    ownsDevice = createdOwnedDevice;
                    item = newItem; newItem = null;
                    pool = newPool; newPool = null;
                    session = newSession; newSession = null;
                    poolWidth = item.Size.Width; poolHeight = item.Size.Height;
                    if (GetWindowRect(Handle, out var bounds))
                    { widthInset = bounds.Right - bounds.Left - poolWidth; heightInset = bounds.Bottom - bounds.Top - poolHeight; }
                    item.Closed += ItemClosed;
                    pool.FrameArrived += FrameArrived;
                    session.StartCapture();
                    Trace("started");
                }
                if (GlassProfile.Enabled) GlassProfile.Event("source-start " + ClassName(Handle));
            }
            catch (Exception ex) { Fail(ex); }
            finally
            {
                // A window can close while its capture session is being created.
                // Each WinRT wrapper may already have been closed by that transition.
                try { newSession?.Dispose(); } catch (ObjectDisposedException) { }
                try { newPool?.Dispose(); } catch (ObjectDisposedException) { }
                if (newDevice != null && !ReferenceEquals(newDevice, Volatile.Read(ref sharedCaptureDevice)))
                    try { newDevice.Dispose(); } catch (ObjectDisposedException) { }
                try { if (newItem != null) ((IWinRTObject)newItem).NativeObject.Dispose(); } catch (ObjectDisposedException) { }
            }
        }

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
                    int delay = interval <= 0 ? 0 : (int)Math.Max(0, interval - (Environment.TickCount64 - lastRead));
                    if (delay > 0) await Task.Delay(delay);
                    lock (sync)
                    {
                        if (disposed) return;
                        var cur = Volatile.Read(ref latestGpu);
                        if (cur == null || (!regionRefresh && ReferenceEquals(cur, lastCpuReadGpu)) || !cur.Retain()) return;
                        gpuSnapshot = cur;
                        lastCpuReadGpu = cur;
                        regionRefresh = false;
                        lastRead = Environment.TickCount64;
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
                            // Keep a generous stationary margin (96px) so fast background window drags
                            // stay inside the cropped WGC frame without 150ms freezes/wallpaper flashes,
                            // and cap moving margin at 128px since DesktopGlassSource already pads 160px.
                            int cropMargin = HostMoving ? 128 : 96;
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
        public void Dispose() => Dispose("unspecified");
        internal void Dispose(string reason, bool deferRelease = false)
        {
            Action? releaseAction = null;
            lock (sync)
            {
                if (disposed) return;
                disposed = true;
                Trace("stop reason=" + reason);
                lastCpuReadGpu = null;
                var oldGpu = Interlocked.Exchange(ref latestGpu, null);
                oldGpu?.Dispose();
                if (latest != null) { Interlocked.Add(ref cachedPixels, -latest.PixelCount); latest.Dispose(); latest = null; }
                if (!inFlight) releaseAction = DetachResourcesLocked();
            }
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
            var releaseAction = DetachResourcesLocked();
            if (releaseAction != null)
                _ = ThreadPool.QueueUserWorkItem(_ => releaseAction());
        }
    }

    static void LimitCaptureRate(GraphicsCaptureSession capture, int milliseconds = FrameIntervalMilliseconds)
    {
        if (!Windows.Foundation.Metadata.ApiInformation.IsPropertyPresent(
            "Windows.Graphics.Capture.GraphicsCaptureSession", "MinUpdateInterval")) return;
        try
        {
            var timing = capture.As<IGraphicsCaptureSession5>();
            try { timing.MinUpdateInterval = TimeSpan.FromMilliseconds(milliseconds).Ticks; }
            finally { if (Marshal.IsComObject(timing)) Marshal.ReleaseComObject(timing); }
        }
        catch (Exception error) when (error is COMException || error is UnauthorizedAccessException || error is InvalidCastException || error is NotImplementedException)
        { /* Older capture implementations retain the CPU readback limit. */ }
    }
    static bool IsDeviceLost(Exception error)
    {
        for (Exception? current = error; current != null; current = current.InnerException)
        {
            uint hr = unchecked((uint)current.HResult);
            if (hr is 0x887A0005u /* DXGI_ERROR_DEVICE_REMOVED */
                or 0x887A0006u /* DXGI_ERROR_DEVICE_HUNG */
                or 0x887A0007u /* DXGI_ERROR_DEVICE_RESET */)
                return true;
        }
        return false;
    }

    internal static void ResetSharedDevice()
    {
        IDirect3DDevice? stale;
        lock (sharedDeviceLock)
        {
            stale = sharedCaptureDevice;
            sharedCaptureDevice = null;
            Interlocked.Increment(ref sharedDeviceGeneration);
        }
        // Release all active capture sources BEFORE disposing the shared D3D11 device so
        // in-flight ReadFramesAsync workers never dereference a disposed native device.
        ReleaseAll();
        if (stale != null)
        {
            if (GlassProfile.Enabled) GlassProfile.Event("shared-d3d-reset");
            _ = Task.Run(async () =>
            {
                try { await Task.Delay(250).ConfigureAwait(false); stale.Dispose(); }
                catch { }
            });
        }
    }

    // Returns an AddRef'd native ID3D11Device* backed by the shared WGC capture device so
    // CompositionSurfaceGlassPresenter can perform same-device VRAM-to-VRAM CopySubresourceRegion.
    internal static IntPtr AcquireSharedD3D11DeviceAddRef(out int generation)
    {
        lock (sharedDeviceLock)
        {
            var dev = sharedCaptureDevice;
            if (dev == null)
            {
                try { sharedCaptureDevice = dev = CreateDevice(); }
                catch { generation = Volatile.Read(ref sharedDeviceGeneration); return IntPtr.Zero; }
            }
            generation = Volatile.Read(ref sharedDeviceGeneration);
            try
            {
                var access = dev.As<IDirect3DDxgiInterfaceAccess>();
                try
                {
                    var iid = new Guid("db6f6ddb-ac77-4e88-8253-819df9bbf140"); // IID_ID3D11Device
                    if (access.GetInterface(ref iid, out IntPtr nativeDev) >= 0 && nativeDev != IntPtr.Zero)
                        return nativeDev;
                }
                finally { if (Marshal.IsComObject(access)) Marshal.ReleaseComObject(access); }
            }
            catch { }
            return IntPtr.Zero;
        }
    }

    static IDirect3DDevice? GetOrCreateSharedDevice()
    {
        var existing = Volatile.Read(ref sharedCaptureDevice);
        if (existing != null) return existing;
        lock (sharedDeviceLock)
        {
            if (sharedCaptureDevice != null) return sharedCaptureDevice;
            try { sharedCaptureDevice = CreateDevice(); return sharedCaptureDevice; }
            catch { return null; }
        }
    }

    static unsafe IDirect3DDevice CreateDevice()
    {
        IntPtr native = IntPtr.Zero, context = IntPtr.Zero, dxgi = IntPtr.Zero, wrapped = IntPtr.Zero, multithread = IntPtr.Zero;
        try
        {
            int hr = D3D11CreateDevice(IntPtr.Zero, 1 /* HARDWARE */, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out native, out _, out context);
            if (hr < 0)
            {
                if (context != IntPtr.Zero) { Marshal.Release(context); context = IntPtr.Zero; }
                if (native != IntPtr.Zero) { Marshal.Release(native); native = IntPtr.Zero; }
                hr = D3D11CreateDevice(IntPtr.Zero, 5 /* WARP */, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out native, out _, out context);
            }
            Marshal.ThrowExceptionForHR(hr);
            var mtIid = new Guid("9b7e4e00-342c-4106-a19f-4f2704f689f0");
            if (Marshal.QueryInterface(context, ref mtIid, out multithread) >= 0 && multithread != IntPtr.Zero)
            {
                IntPtr slot = ((IntPtr*)*(IntPtr*)multithread)[5];
                ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)slot)(multithread, 1);
            }
            var iid = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(native, ref iid, out dxgi));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out wrapped));
            return MarshalInterface<IDirect3DDevice>.FromAbi(wrapped);
        }
        finally
        {
            if (multithread != IntPtr.Zero) Marshal.Release(multithread);
            if (wrapped != IntPtr.Zero) Marshal.Release(wrapped);
            if (dxgi != IntPtr.Zero) Marshal.Release(dxgi);
            if (context != IntPtr.Zero) Marshal.Release(context);
            if (native != IntPtr.Zero) Marshal.Release(native);
        }
    }

    internal static async Task<bool> RequestBorderlessAccessAsync()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return false;
        try
        {
            if (!Windows.Foundation.Metadata.ApiInformation.IsTypePresent("Windows.Graphics.Capture.GraphicsCaptureAccess"))
                return false;
            var op = CreateBorderlessAccessOperation();
            if (op == null) return false;
            var status = await op;
            return status == Windows.Security.Authorization.AppCapabilityAccess.AppCapabilityAccessStatus.Allowed;
        }
        catch
        {
            return false;
        }
    }

    static unsafe Windows.Foundation.IAsyncOperation<Windows.Security.Authorization.AppCapabilityAccess.AppCapabilityAccessStatus>? CreateBorderlessAccessOperation()
    {
        IntPtr name = IntPtr.Zero, factory = IntPtr.Zero, opPtr = IntPtr.Zero;
        try
        {
            const string className = "Windows.Graphics.Capture.GraphicsCaptureAccess";
            if (WindowsCreateString(className, (uint)className.Length, out name) < 0 || name == IntPtr.Zero) return null;
            var iid = new Guid("743ED370-06EC-5040-A58A-901F0F757095"); // IGraphicsCaptureAccessStatics
            if (RoGetActivationFactory(name, ref iid, out factory) < 0 || factory == IntPtr.Zero) return null;
            IntPtr slot = ((IntPtr*)*(IntPtr*)factory)[6]; // RequestAccessAsync(GraphicsCaptureAccessKind, IAsyncOperation**)
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, int, out IntPtr, int>)slot)(factory, 0 /* Borderless */, out opPtr);
            if (hr < 0 || opPtr == IntPtr.Zero) return null;
            return MarshalInterface<Windows.Foundation.IAsyncOperation<Windows.Security.Authorization.AppCapabilityAccess.AppCapabilityAccessStatus>>.FromAbi(opPtr);
        }
        finally
        {
            if (opPtr != IntPtr.Zero) Marshal.Release(opPtr);
            if (factory != IntPtr.Zero) Marshal.Release(factory);
            if (name != IntPtr.Zero) WindowsDeleteString(name);
        }
    }

    static GraphicsCaptureItem CreateItem(IntPtr hwnd)
    {
        IntPtr name = IntPtr.Zero, factory = IntPtr.Zero, result = IntPtr.Zero;
        IGraphicsCaptureItemInterop? interop = null;
        try
        {
            const string className = "Windows.Graphics.Capture.GraphicsCaptureItem";
            Marshal.ThrowExceptionForHR(WindowsCreateString(className, (uint)className.Length, out name));
            var iid = new Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(name, ref iid, out factory));
            interop = (IGraphicsCaptureItemInterop)Marshal.GetObjectForIUnknown(factory);
            var itemId = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
            interop.CreateForWindow(hwnd, ref itemId, out result);
            return MarshalInterface<GraphicsCaptureItem>.FromAbi(result);
        }
        finally
        {
            if (result != IntPtr.Zero) Marshal.Release(result);
            if (interop != null && Marshal.IsComObject(interop)) Marshal.ReleaseComObject(interop);
            if (factory != IntPtr.Zero) Marshal.Release(factory);
            if (name != IntPtr.Zero) WindowsDeleteString(name);
        }
    }

    [ComImport, Guid("67c0ea62-1f85-5061-925a-239be0ac09cb"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IGraphicsCaptureSession5
    {
        void GetIids(out uint count, out IntPtr values);
        void GetRuntimeClassName(out IntPtr value);
        void GetTrustLevel(out int value);
        long MinUpdateInterval { get; set; }
    }
    [ComImport, Guid("f2cdd966-22ae-5ea1-9596-3a289344c3be"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IGraphicsCaptureSession3
    {
        void GetIids(out uint count, out IntPtr values);
        void GetRuntimeClassName(out IntPtr value);
        void GetTrustLevel(out int value);
        bool IsBorderRequired { [return: MarshalAs(UnmanagedType.U1)] get; [param: MarshalAs(UnmanagedType.U1)] set; }
    }
    [ComImport, Guid("a9b3d012-3df2-4ee3-b8d1-8695f457d3c1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDirect3DDxgiInterfaceAccess
    {
        [PreserveSig] int GetInterface(ref Guid iid, out IntPtr result);
    }
    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IGraphicsCaptureItemInterop
    {
        void CreateForWindow(IntPtr hwnd, ref Guid iid, out IntPtr result);
        void CreateForMonitor(IntPtr monitor, ref Guid iid, out IntPtr result);
    }
    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder text, int count);
    static string ClassName(IntPtr hwnd)
    {
        var text = new StringBuilder(128);
        GetClassName(hwnd, text, text.Capacity);
        return text.ToString();
    }
    [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(IntPtr adapter, uint driver, IntPtr software, uint flags, IntPtr levels, uint levelCount, uint sdk, out IntPtr device, out uint chosen, out IntPtr context);
    [DllImport("d3d11.dll")] static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgi, out IntPtr device);
    [DllImport("combase.dll")] static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string text, uint length, out IntPtr value);
    [DllImport("combase.dll")] static extern int WindowsDeleteString(IntPtr value);
    [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr name, ref Guid iid, out IntPtr factory);
}
