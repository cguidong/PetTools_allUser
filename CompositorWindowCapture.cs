using System;
using System.Buffers;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX.Direct3D11;

namespace OffWorkWidget.WinUI;

// Alpha-preserving capture for transparent underlying windows. Never requests capture consent.
internal static partial class CompositorWindowCapture
{
    internal sealed class Frame : IDisposable
    {
        int references = 1;
        readonly bool pooled;
        int cachedHasTransparent = -1;
        int cachedIsBlack = -1;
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

        internal bool HasTransparentPixels()
        {
            int state = Volatile.Read(ref cachedHasTransparent);
            if (state >= 0) return state != 0;
            int validBytes = checked(PixelWidth * PixelHeight * 4);
            bool hasAlpha = OverlayFilterPolicy.HasTransparentCapturePixels(PixelsBGRA, validBytes);
            Volatile.Write(ref cachedHasTransparent, hasAlpha ? 1 : 0);
            return hasAlpha;
        }

        internal bool IsBlackFrame()
        {
            int state = Volatile.Read(ref cachedIsBlack);
            if (state >= 0) return state != 0;
            bool black = OverlayFilterPolicy.IsBlackCapture(PixelsBGRA, PixelWidth, 0, 0, PixelWidth, PixelHeight, requireOpaque: false);
            Volatile.Write(ref cachedIsBlack, black ? 1 : 0);
            return black;
        }

        internal Frame(int width, int height, byte[] pixels, DateTime started)
            : this(width, height, pixels, started, 0, 0, width, height) { }

        internal Frame(int width, int height, byte[] pixels, DateTime started, int left, int top, int pixelWidth, int pixelHeight, bool pooled = false)
        {
            Width = width; Height = height; PixelsBGRA = pixels; CaptureStartedUtc = started; CapturedAtUtc = DateTime.UtcNow;
            PixelLeft = left; PixelTop = top; PixelWidth = pixelWidth; PixelHeight = pixelHeight; this.pooled = pooled;
        }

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

    const long PixelBudget = 32_000_000;
    static readonly object gate = new object();
    static readonly object sharedDeviceLock = new object();
    static IDirect3DDevice? sharedCaptureDevice;
    static int sharedDeviceGeneration;
    internal static int SharedDeviceGeneration => Volatile.Read(ref sharedDeviceGeneration);
    internal static volatile bool PresenterIgnoresAlpha;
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
    static int verifiedOpaqueCount;
    static string? lastError;
    static long revision;

    internal static bool HasAnyVerifiedOpaqueSource => Volatile.Read(ref verifiedOpaqueCount) > 0;
    internal static long Revision => Interlocked.Read(ref revision);
    internal static event Action? ContentChanged;
    internal static string? LastError => Volatile.Read(ref lastError);

    internal static void NotifyContentChanged()
    {
        Interlocked.Increment(ref revision);
        ContentChanged?.Invoke();
    }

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
        KeyValuePair<IntPtr, Source>[] snapshot;
        lock (gate)
        {
            if (sources.Count == 0) return;
            snapshot = new KeyValuePair<IntPtr, Source>[sources.Count];
            ((ICollection<KeyValuePair<IntPtr, Source>>)sources).CopyTo(snapshot, 0);
        }
        var toRemove = new List<(IntPtr Handle, Source Source, bool Expired)>();
        foreach (var pair in snapshot)
        {
            bool expired = pair.Value.IsExpired;
            if (expired || !WindowBackdropCapture.IsWindowAvailable(pair.Key))
                toRemove.Add((pair.Key, pair.Value, expired));
        }
        if (toRemove.Count == 0) return;
        var disposedList = new List<(Source Source, bool Expired)>();
        lock (gate)
        {
            foreach (var item in toRemove)
            {
                if (sources.TryGetValue(item.Handle, out var current) && ReferenceEquals(current, item.Source))
                {
                    sources.Remove(item.Handle);
                    disposedList.Add((item.Source, item.Expired));
                }
            }
        }
        foreach (var item in disposedList)
            item.Source.Dispose(item.Expired ? "reaper-expired" : "window-unavailable", deferRelease: true);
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
}
