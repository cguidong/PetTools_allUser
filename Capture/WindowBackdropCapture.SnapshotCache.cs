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

internal static partial class WindowBackdropCapture
{
    // Cache in window-local coordinates: moving a source window only changes its
    // screen origin, and never waits for its next synchronous PrintWindow call.
    private sealed class WindowSnapshot
    {
        internal int Width, Height;
        internal byte[] Pixels = Array.Empty<byte>();
        internal byte[]? Spare;
        internal Rect[] Coverage = Array.Empty<Rect>();
        internal long Updated, Used, PixelsUpdated;
        internal readonly object PrintLock = new object();
        internal bool Refreshing, ModeProbePending;
    }
    private static readonly object snapshotLock = new object();
    private static readonly Dictionary<IntPtr, WindowSnapshot> snapshots = new();
    private static readonly SourceCircuitBreaker printBreaker = new SourceCircuitBreaker(maxEntries: 64, baseCooldownMs: 2000, maxCooldownMs: 10000);
    // Enough for >=3 concurrent 4K windows so Win10Fallback never thrash-evicts overlapping 4K windows every frame.
    private const long SnapshotPixelBudget = 28_000_000;


    private static byte[]? CaptureDesktopSlice(IntPtr window, Rect bounds, Rect target, byte[]? reusable,
        out bool opaqueCompositor)
    {
        opaqueCompositor = false;
        int width = target.Right - target.Left, height = target.Bottom - target.Top;
        // Observe the shell without asking Explorer to repaint an entire monitor.
        // Retain the compatibility snapshot only as a bounded fallback.
        if (AllowBorderlessWgc && CompositorWindowCapture.TryGetFrame(window, target.Left, target.Top, width, height, out var frame) && frame != null)
        {
            using var lease = frame;
            if (TryGetCompositorBounds(window, frame.Width, frame.Height, out var origin))
            {
                var crop = new Rect(origin.Left + frame.PixelLeft, origin.Top + frame.PixelTop,
                    origin.Left + frame.PixelLeft + frame.PixelWidth, origin.Top + frame.PixelTop + frame.PixelHeight);
                if (Intersect(target, origin, out var needed) && needed.Left >= crop.Left && needed.Top >= crop.Top &&
                    needed.Right <= crop.Right && needed.Bottom <= crop.Bottom)
                {
                    int length = checked(width * height * 4);
                    byte[] slice = reusable?.Length == length ? reusable : new byte[length];
                    Array.Clear(slice);
                    for (int y = needed.Top; y < needed.Bottom; y++)
                        Buffer.BlockCopy(frame.PixelsBGRA, ((y - crop.Top) * frame.PixelWidth + needed.Left - crop.Left) * 4,
                            slice, ((y - target.Top) * width + needed.Left - target.Left) * 4, (needed.Right - needed.Left) * 4);
                    // The legacy desktop compositor expects opaque RGB. A transparent
                    // shell surface needs its compatibility snapshot to avoid black fringes.
                    bool opaque = true;
                    for (int y = needed.Top; opaque && y < needed.Bottom; y++)
                        for (int x = needed.Left; x < needed.Right; x++)
                            if (slice[((y - target.Top) * width + x - target.Left) * 4 + 3] != 255)
                            { opaque = false; break; }
                    if (opaque)
                    {
                        opaqueCompositor = needed.Left == target.Left && needed.Top == target.Top &&
                            needed.Right == target.Right && needed.Bottom == target.Bottom;
                        return slice;
                    }
                }
                else CompositorWindowCapture.RequestRefresh(window);
            }
        }
        return CaptureWindowSlice(window, bounds, target, out _, reusable, minimumRefreshMilliseconds: 1000);
    }

    private static bool HasCachedSnapshot(IntPtr window, int nativeWidth, int nativeHeight)
    {
        if (nativeWidth <= 0 || nativeHeight <= 0) return false;
        lock (snapshotLock)
        {
            return snapshots.TryGetValue(window, out var snap) &&
                snap.Width == nativeWidth && snap.Height == nativeHeight &&
                snap.Pixels.Length >= (long)nativeWidth * nativeHeight * 4;
        }
    }

    private static byte[]? CaptureWindowSlice(IntPtr window, Rect bounds, Rect target, out long snapshotAt, byte[]? reusable = null,
        List<Rect>? trayCoverage = null, List<Rect>? windowCoverage = null, int minimumRefreshMilliseconds = 100)
    {
        snapshotAt = 0;
        if (!IsWindowAvailable(window) || !GetWindowRect(window, out bounds)) return null;
        int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
        if (width <= 0 || height <= 0 || (long)width * height > SnapshotPixelBudget)
        {
            trayCoverage?.Add(bounds);
            AddScreenCoverage(GetWindowCoverage(window, width, height), bounds, windowCoverage);
            var uncached = CaptureWindowSliceUncached(window, bounds, target);
            if (uncached != null) snapshotAt = Environment.TickCount64;
            return uncached;
        }
        WindowSnapshot? snapshot;
        WindowSnapshot? resizedPrevious = null;
        long now = Environment.TickCount64;
        lock (snapshotLock)
        {
            var expired = new List<IntPtr>();
            foreach (var entry in snapshots)
                if (now - entry.Value.Used >= 10000 || !IsWindowAvailable(entry.Key)) expired.Add(entry.Key);
            foreach (var key in expired) snapshots.Remove(key);
            snapshots.TryGetValue(window, out snapshot);
            if (snapshot != null && (snapshot.Width != width || snapshot.Height != height))
            {
                // Retain the previous snapshot until a fresh capture succeeds so a failed/busy
                // capture during window resize never causes layer penetration to lower windows.
                resizedPrevious = snapshot;
                snapshot = null;
            }
        }
        if (snapshot == null)
        {
            byte[]? initial = CaptureShapedWindow(window, bounds, null, out Rect[] coverage);
            if (initial == null)
            {
                if (resizedPrevious == null) return null;
                snapshot = resizedPrevious;
            }
            else
            {
                long sampledAt = Environment.TickCount64;
                snapshot = new WindowSnapshot { Width = width, Height = height, Pixels = initial, Coverage = coverage,
                    Updated = sampledAt, PixelsUpdated = sampledAt, Used = now };
                lock (snapshotLock)
                {
                    snapshots.Remove(window);
                    long total = (long)width * height;
                    foreach (var item in snapshots.Values) total += (long)item.Width * item.Height;
                    while (snapshots.Count >= 4 || total > SnapshotPixelBudget)
                    {
                        IntPtr oldest = IntPtr.Zero;
                        long used = long.MaxValue;
                        foreach (var item in snapshots)
                            if (item.Value.Used < used) { used = item.Value.Used; oldest = item.Key; }
                        if (oldest == IntPtr.Zero) break;
                        var removed = snapshots[oldest];
                        total -= (long)removed.Width * removed.Height;
                        snapshots.Remove(oldest);
                    }
                    snapshots[window] = snapshot;
                }
            }
        }
        lock (snapshotLock)
        {
            snapshot.Used = now;
            // Request one early confirmation after a black/clear edge, then resume normal pacing.
            bool probe = snapshot.ModeProbePending && windowCoverage != null;
            int refreshAfter = probe ? Math.Min(20, minimumRefreshMilliseconds) : minimumRefreshMilliseconds;
            if (!snapshot.Refreshing && now - snapshot.Updated >= refreshAfter)
            {
                snapshot.Refreshing = true;
                if (probe) snapshot.ModeProbePending = false;
                var pending = snapshot;
                _ = Task.Run(() =>
                {
                    bool notifyModeProbe = false;
                    try
                    {
                        byte[]? fresh = null;
                        Rect[] coverage = Array.Empty<Rect>();
                        lock (pending.PrintLock)
                            if (IsWindowAvailable(window) && GetWindowRect(window, out Rect current) && current.Right - current.Left == width && current.Bottom - current.Top == height)
                                fresh = CaptureShapedWindow(window, current, pending.Spare, out coverage);
                        long sampledAt = Environment.TickCount64;
                        bool changed = false;
                        if (fresh != null && windowCoverage != null && pending.Width == width && pending.Height == height &&
                            Intersect(bounds, target, out var crop))
                        {
                            int x = crop.Left - bounds.Left, y = crop.Top - bounds.Top;
                            int w = crop.Right - crop.Left, h = crop.Bottom - crop.Top;
                            bool wasBlack = BlackBoxCutoutDetector.IsInteriorPureBlack(pending.Pixels, width, height, x, y, w, h, out _);
                            bool isBlack = BlackBoxCutoutDetector.IsInteriorPureBlack(fresh, width, height, x, y, w, h, out _);
                            changed = wasBlack != isBlack;
                        }
                        lock (snapshotLock)
                        {
                            if (fresh != null && IsWindowAvailable(window) && snapshots.TryGetValue(window, out var existing) && ReferenceEquals(existing, pending))
                            {
                                pending.Spare = pending.Pixels;
                                pending.Pixels = fresh;
                                pending.Coverage = coverage;
                                pending.PixelsUpdated = sampledAt;
                                pending.ModeProbePending |= changed;
                                notifyModeProbe = changed || probe;
                            }
                            pending.Updated = sampledAt;
                        }
                    }
                    catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex)) { }
                    finally { lock (snapshotLock) pending.Refreshing = false; }
                    if (notifyModeProbe) CompositorWindowCapture.NotifyContentChanged();
                });
            }
        }
        byte[] snapPixels;
        Rect[] snapCoverage;
        int snapW, snapH;
        lock (snapshotLock)
        {
            snapPixels = snapshot.Pixels;
            snapCoverage = snapshot.Coverage;
            snapshotAt = snapshot.PixelsUpdated;
            snapW = snapshot.Width;
            snapH = snapshot.Height;
        }
        // Compute GDI window coverage and tray pixel scan OUTSIDE snapshotLock.
        int targetW = target.Right - target.Left, targetH = target.Bottom - target.Top;
        int length = checked(targetW * targetH * 4);
        if (trayCoverage != null) GetTrayContentCoverage(snapPixels, bounds, trayCoverage);
        // Pair pixels with their captured shape; current expansion must not expose
        // old transparent backing before the refreshed snapshot arrives.
        AddScreenCoverage(IntersectCoverage(snapCoverage, GetWindowCoverage(window, width, height)), bounds, windowCoverage);
        byte[] slice = (reusable != null && reusable.Length >= length) ? reusable : new byte[length];
        if (ReferenceEquals(slice, reusable) &&
            (bounds.Left > target.Left || bounds.Top > target.Top || bounds.Right < target.Right || bounds.Bottom < target.Bottom))
            Array.Clear(slice, 0, length);
        int left = Math.Max(target.Left, bounds.Left);
        int right = Math.Min(target.Right, Math.Min(bounds.Right, bounds.Left + snapW));
        int top = Math.Max(target.Top, bounds.Top);
        int bottom = Math.Min(target.Bottom, Math.Min(bounds.Bottom, bounds.Top + snapH));
        if (right > left && top < bottom)
            for (int y = top; y < bottom; y++)
            {
                int srcOffset = ((y - bounds.Top) * snapW + left - bounds.Left) * 4;
                int dstOffset = ((y - target.Top) * targetW + left - target.Left) * 4;
                int copyBytes = (right - left) * 4;
                if (srcOffset >= 0 && srcOffset + copyBytes <= snapPixels.Length &&
                    dstOffset >= 0 && dstOffset + copyBytes <= slice.Length)
                    Buffer.BlockCopy(snapPixels, srcOffset, slice, dstOffset, copyBytes);
            }
        return slice;
    }

    // Attempts to copy any previously cached pixels of the SAME window into output without blocking.
    // Used by anti-penetration occlusion so a momentarily uncapturable/resizing foreground app keeps
    // its own real pixels instead of penetrating to lower Z-order layers.
    private static bool TryCopyCachedSnapshotRegion(IntPtr window, Rect bounds, Rect target,
        byte[] output, int outputWidth, List<Rect> uncovered, bool hasTransparency, out List<Rect> paintedPieces)
    {
        paintedPieces = new List<Rect>();
        lock (snapshotLock)
        {
            if (!snapshots.TryGetValue(window, out var snapshot) || snapshot.Width <= 0 || snapshot.Height <= 0 ||
                snapshot.Pixels.Length < (long)snapshot.Width * snapshot.Height * 4)
                return false;
            snapshot.Used = Environment.TickCount64;
            var snapRect = new Rect(bounds.Left, bounds.Top,
                Math.Min(bounds.Right, bounds.Left + snapshot.Width),
                Math.Min(bounds.Bottom, bounds.Top + snapshot.Height));
            foreach (Rect remaining in uncovered)
            {
                if (!Intersect(remaining, snapRect, out Rect hit)) continue;
                int pLeft = Math.Max(hit.Left, target.Left);
                int pRight = Math.Min(hit.Right, target.Right);
                int pTop = Math.Max(hit.Top, target.Top);
                int pBottom = Math.Min(hit.Bottom, target.Bottom);
                int pWidth = pRight - pLeft;
                if (pWidth <= 0 || pBottom <= pTop) continue;
                int count = pWidth * 4;
                for (int y = pTop; y < pBottom; y++)
                {
                    int srcOffset = ((y - bounds.Top) * snapshot.Width + pLeft - bounds.Left) * 4;
                    int dstOffset = ((y - target.Top) * outputWidth + pLeft - target.Left) * 4;
                    if (srcOffset >= 0 && srcOffset + count <= snapshot.Pixels.Length &&
                        dstOffset >= 0 && dstOffset + count <= output.Length)
                    {
                        CopyOpaqueRow(snapshot.Pixels, output, srcOffset, dstOffset, count, hasTransparency);
                    }
                }
                paintedPieces.Add(new Rect(pLeft, pTop, pRight, pBottom));
            }
            return paintedPieces.Count > 0;
        }
    }

    private static byte[]? CaptureShapedWindow(IntPtr window, Rect bounds, byte[]? reusable, out Rect[] coverage)
    {
        int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
        var before = GetWindowCoverage(window, width, height);
        var pixels = CaptureWindow(window, bounds, reusable);
        coverage = IntersectCoverage(before, GetWindowCoverage(window, width, height));
        return pixels;
    }

    private static Rect[] GetWindowCoverage(IntPtr window, int width, int height) =>
        ReadWindowCoverage(window, width, height, true);

    private static Rect[] ReadWindowCoverage(IntPtr window, int width, int height, bool trimGuard)
    {
        IntPtr region = CreateRectRgn(0, 0, 0, 0);
        if (region == IntPtr.Zero) return Array.Empty<Rect>();
        try
        {
            int kind = GetWindowRgn(window, region);
            if (kind == 0) return new[] { new Rect(0, 0, width, height) }; // No explicit region.
            if (kind == 1) return Array.Empty<Rect>(); // Empty region.
            // Our native clip has an antialiasing guard. Do not treat its unpainted
            // fringe as opaque when this window is another widget's background.
            long diameter = GetProp(window, "OffWorkWidget.GlassDiameterPx").ToInt64();
            if (trimGuard && diameter > 0 && diameter <= 4096 && GetRgnBox(region, out Rect box) > 1)
            {
                long guard = GetProp(window, "OffWorkWidget.GlassGuardPx").ToInt64();
                if (guard > 0 && guard <= 16)
                {
                    // The HWND region is deliberately larger than the painted card.
                    // Undo that padding before reconstructing its opaque coverage.
                    box.Left += (int)guard; box.Top += (int)guard;
                    box.Right -= (int)guard; box.Bottom -= (int)guard;
                }
                IntPtr painted = CreateRoundRectRgn(box.Left, box.Top, box.Right + 1, box.Bottom + 1, (int)diameter, (int)diameter);
                if (painted != IntPtr.Zero)
                {
                    try { if (CombineRgn(region, region, painted, 1 /* RGN_AND */) == 1) return Array.Empty<Rect>(); }
                    finally { DeleteObject(painted); }
                }
            }
            uint size = GetRegionData(region, 0, null);
            if (size < 32 || size > 4_000_000) return Array.Empty<Rect>();
            var data = new byte[size];
            if (GetRegionData(region, size, data) != size) return Array.Empty<Rect>();
            int header = BitConverter.ToInt32(data, 0), count = BitConverter.ToInt32(data, 8);
            if (header < 32 || count < 0 || (long)header + (long)count * 16 > data.Length) return Array.Empty<Rect>();
            var result = new List<Rect>();
            for (int i = 0; i < count; i++)
            {
                int offset = header + i * 16;
                var part = new Rect(BitConverter.ToInt32(data, offset), BitConverter.ToInt32(data, offset + 4),
                    BitConverter.ToInt32(data, offset + 8), BitConverter.ToInt32(data, offset + 12));
                if (Intersect(part, new Rect(0, 0, width, height), out Rect clipped)) result.Add(clipped);
            }
            return result.ToArray();
        }
        finally { DeleteObject(region); }
    }

    private static Rect[] IntersectCoverage(Rect[] left, Rect[] right)
    {
        var result = new List<Rect>();
        foreach (Rect a in left)
            foreach (Rect b in right)
                if (Intersect(a, b, out Rect hit)) result.Add(hit);
        return result.ToArray();
    }

    private static void AddScreenCoverage(Rect[] local, Rect bounds, List<Rect>? output)
    {
        if (output == null) return;
        foreach (Rect part in local)
            output.Add(new Rect(part.Left + bounds.Left, part.Top + bounds.Top, part.Right + bounds.Left, part.Bottom + bounds.Top));
    }

    private static byte[]? CaptureWindowSliceUncached(IntPtr window, Rect bounds, Rect target)
    {
        // PrintWindow includes the non-client frame. DWM visual bounds can exclude
        // invisible resize borders, so they must not be used as the bitmap origin.
        if (!IsWindowAvailable(window) || !GetWindowRect(window, out bounds)) return null;
        int targetW = target.Right - target.Left;
        int targetH = target.Bottom - target.Top;
        if (targetW <= 0 || targetH <= 0 || targetW > 4096 || targetH > 4096)
            return null;

        int sourceW = bounds.Right - bounds.Left;
        int sourceH = bounds.Bottom - bounds.Top;
        if (sourceW <= 0 || sourceH <= 0 || sourceW > 16384 || sourceH > 16384 || (long)sourceW * sourceH > 32_000_000)
            return null;

        int cropX = target.Left - bounds.Left;
        int cropY = target.Top - bounds.Top;
        if (cropX + targetW <= 0 || cropX >= sourceW || cropY + targetH <= 0 || cropY >= sourceH)
            return null;

        IntPtr dc = IntPtr.Zero, dib = IntPtr.Zero, previous = IntPtr.Zero;
        try
        {
            dc = CreateCompatibleDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) return null;
            var info = new BitmapInfo
            {
                Size = (uint)Marshal.SizeOf<BitmapInfo>(),
                Width = sourceW,
                Height = -sourceH, // Top-down
                Planes = 1,
                BitCount = 32
            };
            dib = CreateDIBSection(dc, ref info, 0, out IntPtr pixels, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero || pixels == IntPtr.Zero) return null;
            previous = SelectObject(dc, dib);
            if (previous == IntPtr.Zero || previous == new IntPtr(-1)) return null;

            if (!TryPrintWindowSafe(window, dc)) return null;

            var slice = new byte[checked(targetW * targetH * 4)];
            int validLeft = Math.Max(0, cropX);
            int validRight = Math.Min(sourceW, cropX + targetW);
            int validTop = Math.Max(0, cropY);
            int validBottom = Math.Min(sourceH, cropY + targetH);

            int copyW = validRight - validLeft;
            if (copyW > 0)
            {
                int copyBytes = copyW * 4;
                int dstStartX = validLeft - cropX;
                for (int y = validTop; y < validBottom; y++)
                {
                    int dstY = y - cropY;
                    IntPtr srcRow = IntPtr.Add(pixels, (y * sourceW + validLeft) * 4);
                    int dstOffset = (dstY * targetW + dstStartX) * 4;
                    Marshal.Copy(srcRow, slice, dstOffset, copyBytes);
                }
            }

            return slice;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (dc != IntPtr.Zero && previous != IntPtr.Zero && previous != new IntPtr(-1)) SelectObject(dc, previous);
            if (dib != IntPtr.Zero) DeleteObject(dib);
            if (dc != IntPtr.Zero) DeleteDC(dc);
        }
    }

    private static byte[]? CaptureWindow(IntPtr window, Rect bounds, byte[]? reusable = null)
    {
        int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
        if (width <= 0 || height <= 0 || width > 16384 || height > 16384 || (long)width * height > 24_000_000)
            return null;
        IntPtr dc = IntPtr.Zero, dib = IntPtr.Zero, previous = IntPtr.Zero;
        try
        {
            dc = CreateCompatibleDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) return null;
            var info = new BitmapInfo
            {
                Size = (uint)Marshal.SizeOf<BitmapInfo>(),
                Width = width,
                Height = -height,
                Planes = 1,
                BitCount = 32
            };
            dib = CreateDIBSection(dc, ref info, 0, out IntPtr pixels, IntPtr.Zero, 0);
            if (dib == IntPtr.Zero || pixels == IntPtr.Zero) return null;
            previous = SelectObject(dc, dib);
            if (previous == IntPtr.Zero || previous == new IntPtr(-1)) return null;
            if (!TryPrintWindowSafe(window, dc)) return null;
            int length = checked(width * height * 4);
            var bytes = reusable?.Length == length ? reusable : new byte[length];
            Marshal.Copy(pixels, bytes, 0, bytes.Length);
            return bytes;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (dc != IntPtr.Zero && previous != IntPtr.Zero && previous != new IntPtr(-1)) SelectObject(dc, previous);
            if (dib != IntPtr.Zero) DeleteObject(dib);
            if (dc != IntPtr.Zero) DeleteDC(dc);
        }
    }

}
