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
    private static string? cachedWallpaperPath;
    private static byte[]? wallpaperPixels;
    private static byte[]? wallpaperWpeSpare;
    private static int wallpaperWidth, wallpaperHeight;
    private static DateTime wallpaperLastModified;
    private static DateTime staticWallpaperCheckedAt;
    private static int wallpaperDecodeInFlight;
    private static readonly object wallpaperLock = new object();

    private static string? GetActiveWallpaperPath()
    {
        try
        {
            // 1. SPI_GETDESKWALLPAPER (current active wallpaper)
            var sb = new StringBuilder(1024);
            if (SystemParametersInfo(0x0073 /* SPI_GETDESKWALLPAPER */, (uint)sb.Capacity, sb, 0))
            {
                string p = sb.ToString();
                if (!string.IsNullOrWhiteSpace(p) && File.Exists(p)) return p;
            }

            // 2. Registry HKCU\Control Panel\Desktop\Wallpaper
            using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Control Panel\Desktop"))
            {
                string? p = key?.GetValue("Wallpaper") as string;
                if (!string.IsNullOrWhiteSpace(p) && File.Exists(p)) return p;
            }

            // 3. Fallback: TranscodedWallpaper
            string fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
            if (File.Exists(fallback)) return fallback;
        }
        catch { }
        return null;
    }

    private static IntPtr liveWallpaperHwnd = IntPtr.Zero;
    private static DateTime lastWpeCheck = DateTime.MinValue;
    private static IntPtr desktopHostHwnd = IntPtr.Zero;
    private static DateTime lastDesktopHostCheck = DateTime.MinValue;

    internal static IntPtr GetDesktopHostHandle()
    {
        if (desktopHostHwnd != IntPtr.Zero && IsWindow(desktopHostHwnd) && IsWindowVisible(desktopHostHwnd) &&
            FindWindowEx(desktopHostHwnd, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
            return desktopHostHwnd;

        if (DateTime.UtcNow - lastDesktopHostCheck < TimeSpan.FromSeconds(2))
            return desktopHostHwnd;
        lastDesktopHostCheck = DateTime.UtcNow;

        IntPtr progman = FindWindow("Progman", null);
        if (progman != IntPtr.Zero)
        {
            IntPtr shell = FindWindowEx(progman, IntPtr.Zero, "SHELLDLL_DefView", null);
            if (shell != IntPtr.Zero)
            {
                desktopHostHwnd = progman;
                return progman;
            }
        }

        IntPtr found = IntPtr.Zero;
        EnumWindows((hWnd, _) =>
        {
            var sb = new StringBuilder(32);
            if (GetClassName(hWnd, sb, sb.Capacity) > 0 && sb.ToString() == "WorkerW")
            {
                if (FindWindowEx(hWnd, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero)
                {
                    found = hWnd;
                    return false;
                }
            }
            return true;
        }, IntPtr.Zero);

        desktopHostHwnd = found != IntPtr.Zero ? found : progman;
        return desktopHostHwnd;
    }

    private static IntPtr GetLiveWallpaperHandle()
    {
        if (liveWallpaperHwnd != IntPtr.Zero && IsWindow(liveWallpaperHwnd) && IsWindowVisible(liveWallpaperHwnd))
            return liveWallpaperHwnd;

        if (DateTime.UtcNow - lastWpeCheck < TimeSpan.FromSeconds(2))
            return liveWallpaperHwnd;
        lastWpeCheck = DateTime.UtcNow;

        IntPtr found = IntPtr.Zero;

        // 1. Direct search on Progman
        IntPtr progman = FindWindow("Progman", null);
        if (progman != IntPtr.Zero)
        {
            EnumChildWindows(progman, (child, _) =>
            {
                var csb = new StringBuilder(64);
                if (GetClassName(child, csb, csb.Capacity) > 0)
                {
                    string ccls = csb.ToString();
                    if ((ccls.StartsWith("WPE") || ccls.Contains("Wallpaper") || ccls.Contains("Lively")) && IsWindowVisible(child))
                    {
                        found = child;
                        return false;
                    }
                }
                return true;
            }, IntPtr.Zero);
        }

        // 2. Fall back to EnumWindows for WorkerW / other hosts
        if (found == IntPtr.Zero)
        {
            EnumWindows((topWnd, _) =>
            {
                var sb = new StringBuilder(64);
                if (GetClassName(topWnd, sb, sb.Capacity) > 0)
                {
                    string cls = sb.ToString();
                    if (cls == "Progman" || cls == "WorkerW")
                    {
                        EnumChildWindows(topWnd, (child, _) =>
                        {
                            var csb = new StringBuilder(64);
                            if (GetClassName(child, csb, csb.Capacity) > 0)
                            {
                                string ccls = csb.ToString();
                                if ((ccls.StartsWith("WPE") || ccls.Contains("Wallpaper") || ccls.Contains("Lively")) && IsWindowVisible(child))
                                {
                                    found = child;
                                    return false;
                                }
                            }
                            return true;
                        }, IntPtr.Zero);
                    }
                }
                return found == IntPtr.Zero;
            }, IntPtr.Zero);
        }

        liveWallpaperHwnd = found;
        return found;
    }

    private static void EnsureWallpaperLoaded()
    {
        int screenW = GetSystemMetrics(0 /* SM_CXSCREEN */);
        int screenH = GetSystemMetrics(1 /* SM_CYSCREEN */);
        if (screenW <= 0) screenW = 1920;
        if (screenH <= 0) screenH = 1080;

        // 1. Check if Wallpaper Engine / live wallpaper window is active (capture OUTSIDE wallpaperLock using reusable spare buffer).
        IntPtr wpe = GetLiveWallpaperHandle();
        if (wpe != IntPtr.Zero)
        {
            byte[]? spareToUse = null;
            bool needRefresh;
            lock (wallpaperLock)
            {
                needRefresh = wallpaperPixels == null || cachedWallpaperPath != "WallpaperEngine" ||
                    (DateTime.UtcNow - wallpaperLastModified).TotalMilliseconds > 150;
                if (needRefresh)
                {
                    spareToUse = wallpaperWpeSpare;
                    wallpaperWpeSpare = null;
                }
            }
            if (!needRefresh) return;
            var rect = new Rect(0, 0, screenW, screenH);
            byte[]? wpeBits = CaptureWindow(wpe, rect, spareToUse);
            if (wpeBits != null && wpeBits.Length >= checked(screenW * screenH * 4) &&
                !IsBlackCapture(wpeBits, screenW, new Rect(0, 0, screenW, screenH), requireOpaque: false))
            {
                lock (wallpaperLock)
                {
                    if (wallpaperPixels != null && !ReferenceEquals(wallpaperPixels, wpeBits))
                        wallpaperWpeSpare = wallpaperPixels;
                    wallpaperPixels = wpeBits;
                    wallpaperWidth = screenW;
                    wallpaperHeight = screenH;
                    cachedWallpaperPath = "WallpaperEngine";
                    wallpaperLastModified = DateTime.UtcNow;
                }
                return;
            }
            if (spareToUse != null) lock (wallpaperLock) { wallpaperWpeSpare ??= spareToUse; }
        }

        // 2. Static system wallpaper: fast TTL check under lock; NEVER call .GetAwaiter().GetResult() inside wallpaperLock.
        lock (wallpaperLock)
        {
            if (wallpaperPixels != null && cachedWallpaperPath != null && cachedWallpaperPath != "WallpaperEngine" &&
                wallpaperWidth == screenW && wallpaperHeight == screenH &&
                (DateTime.UtcNow - staticWallpaperCheckedAt).TotalMilliseconds < 2500)
                return;
        }
        if (Interlocked.Exchange(ref wallpaperDecodeInFlight, 1) != 0) return;
        try
        {
            lock (wallpaperLock) { staticWallpaperCheckedAt = DateTime.UtcNow; }
            string? path = GetActiveWallpaperPath();
            if (string.IsNullOrEmpty(path) || !File.Exists(path))
            {
                lock (wallpaperLock)
                {
                    cachedWallpaperPath = null;
                    wallpaperPixels = null;
                    wallpaperWidth = wallpaperHeight = 0;
                    wallpaperLastModified = default;
                }
                return;
            }

            DateTime lastWrite = File.GetLastWriteTimeUtc(path);
            lock (wallpaperLock)
            {
                if (wallpaperPixels != null && path == cachedWallpaperPath && lastWrite == wallpaperLastModified &&
                    wallpaperWidth == screenW && wallpaperHeight == screenH)
                    return;
            }

            byte[] pixels;
            try { pixels = DecodeWallpaperAsync(path, screenW, screenH).GetAwaiter().GetResult(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException || ex is System.Runtime.InteropServices.COMException || ex is NotSupportedException)
            {
                string fallback = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), @"Microsoft\Windows\Themes\TranscodedWallpaper");
                if (string.Equals(path, fallback, StringComparison.OrdinalIgnoreCase) || !File.Exists(fallback)) throw;
                pixels = DecodeWallpaperAsync(fallback, screenW, screenH).GetAwaiter().GetResult();
                path = fallback;
                lastWrite = File.GetLastWriteTimeUtc(path);
            }
            lock (wallpaperLock)
            {
                wallpaperPixels = pixels;
                wallpaperWidth = screenW;
                wallpaperHeight = screenH;
                cachedWallpaperPath = path;
                wallpaperLastModified = lastWrite;
            }
        }
        catch
        {
            lock (wallpaperLock)
            {
                cachedWallpaperPath = null;
                wallpaperPixels = null;
                wallpaperWidth = wallpaperHeight = 0;
                wallpaperLastModified = default;
            }
        }
        finally
        {
            Volatile.Write(ref wallpaperDecodeInFlight, 0);
        }
    }

    // Windows Imaging Component codecs also handle extensionless TranscodedWallpaper files.
    // The caller runs on a capture worker; keep asynchronous decoding off the UI context.
    private static async Task<byte[]> DecodeWallpaperAsync(string path, int width, int height)
    {
        using var file = File.OpenRead(path);
        using var stream = file.AsRandomAccessStream();
        var decoder = await BitmapDecoder.CreateAsync(stream).AsTask().ConfigureAwait(false);
        var transform = new BitmapTransform
        {
            ScaledWidth = checked((uint)width),
            ScaledHeight = checked((uint)height),
            InterpolationMode = BitmapInterpolationMode.Linear
        };
        bool scaled = decoder.PixelWidth != width || decoder.PixelHeight != height;
        var provider = await decoder.GetPixelDataAsync(
            BitmapPixelFormat.Bgra8, scaled ? BitmapAlphaMode.Premultiplied : BitmapAlphaMode.Straight, transform,
            ExifOrientationMode.IgnoreExifOrientation, ColorManagementMode.DoNotColorManage)
            .AsTask().ConfigureAwait(false);
        byte[] pixels = provider.DetachPixelData();
        if (pixels.Length != checked(width * height * 4))
            throw new InvalidDataException("Unexpected wallpaper pixel dimensions.");
        // Match the old RGB surface: same-size files retain straight RGB; scaled images
        // composite transparency over the black target. Both publish opaque BGRA.
        for (int i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
        return pixels;
    }

    private static void FillUncoveredDesktop(CapturePassContext ctx)
    {
        if (ctx.Uncovered.Count == 0) return;

        IntPtr deskHost = GetDesktopHostHandle();
        byte[]? deskSlice = null;
        bool opaqueDesktopFrame = false;
        if (deskHost != IntPtr.Zero && GetWindowVisualBounds(deskHost, out Rect deskBounds))
        {
            deskSlice = CaptureDesktopSlice(deskHost, deskBounds, ctx.Target, ctx.SliceBuffer, out opaqueDesktopFrame);
        }

        // Valid opaque compositor frames may contain a black wallpaper or video.
        // The RGB heuristic is only for legacy shell screenshots with no reliable alpha.
        bool deskSliceHasWallpaper = HasDesktopContent(deskSlice, ctx.Width * ctx.Height, opaqueDesktopFrame);

        if (deskSlice != null && deskSliceHasWallpaper)
        {
            // Progman/WorkerW captured both wallpaper (live/static) AND desktop icons/files!
            foreach (Rect piece in ctx.Uncovered)
            {
                int pLeft = Math.Max(piece.Left, ctx.Target.Left);
                int pRight = Math.Min(piece.Right, ctx.Target.Right);
                int pTop = Math.Max(piece.Top, ctx.Target.Top);
                int pBottom = Math.Min(piece.Bottom, ctx.Target.Bottom);
                int pWidth = pRight - pLeft;
                if (pWidth <= 0 || pBottom <= pTop) continue;

                int count = pWidth * 4;
                for (int y = pTop; y < pBottom; y++)
                {
                    int offset = (y - ctx.Target.Top) * ctx.Width * 4 + (pLeft - ctx.Target.Left) * 4;
                    if (offset >= 0 && offset + count <= deskSlice.Length && offset + count <= ctx.Output.Length)
                        CopyOpaqueRow(deskSlice, ctx.Output, offset, count, ctx.HasTransparency);
                }
            }
            ctx.Captured++;
            ctx.Uncovered.Clear();
            return;
        }

        // Fallback path: EnsureWallpaperLoaded + overlay deskSlice icons (atomic snapshot read under lock)
        EnsureWallpaperLoaded();
        byte[]? wall;
        int wallW, wallH;
        lock (wallpaperLock)
        {
            wall = wallpaperPixels;
            wallW = wallpaperWidth;
            wallH = wallpaperHeight;
        }
        Rect monRect = default;
        bool hasMon = wall != null && TryGetMonitorRectAt(ctx.Target.Left + ctx.Width / 2, ctx.Target.Top + ctx.Height / 2, out monRect);
        int monLeft = hasMon ? monRect.Left : 0, monTop = hasMon ? monRect.Top : 0;
        int monW = hasMon ? monRect.Right - monRect.Left : 0, monH = hasMon ? monRect.Bottom - monRect.Top : 0;
        uint sysColor = GetSysColor(1 /* COLOR_DESKTOP */);
        byte fbB = (byte)((sysColor >> 16) & 0xFF), fbG = (byte)((sysColor >> 8) & 0xFF), fbR = (byte)(sysColor & 0xFF);
        bool hasValidWall = wall != null && wallW > 0 && wallH > 0 && wall.Length >= (long)wallW * wallH * 4;

        foreach (Rect piece in ctx.Uncovered)
        {
            int pLeft = Math.Max(piece.Left, ctx.Target.Left);
            int pRight = Math.Min(piece.Right, ctx.Target.Right);
            int pTop = Math.Max(piece.Top, ctx.Target.Top);
            int pBottom = Math.Min(piece.Bottom, ctx.Target.Bottom);
            int pWidth = pRight - pLeft;
            if (pWidth <= 0 || pBottom <= pTop) continue;

            // Precompute X mapping LUT once per piece instead of performing 2x 64-bit divisions per pixel.
            int[]? mapX = null;
            if (hasValidWall)
            {
                mapX = new int[pWidth];
                for (int i = 0; i < pWidth; i++)
                    mapX[i] = Win32WindowGeometry.MapMonitorWallpaperPixel(pLeft + i, pTop, monLeft, monTop, monW, monH, wallW, wallH).SrcX;
            }

            for (int y = pTop; y < pBottom; y++)
            {
                int dstY = y - ctx.Target.Top;
                if (dstY < 0 || dstY >= ctx.Height) continue;
                int srcRowBase = hasValidWall
                    ? Win32WindowGeometry.MapMonitorWallpaperPixel(pLeft, y, monLeft, monTop, monW, monH, wallW, wallH).SrcY * wallW
                    : 0;

                for (int xi = 0; xi < pWidth; xi++)
                {
                    int dstX = (pLeft + xi) - ctx.Target.Left;
                    if (dstX < 0 || dstX >= ctx.Width) continue;

                    int dstOffset = (dstY * ctx.Width + dstX) * 4;
                    if (dstOffset < 0 || dstOffset + 3 >= ctx.Output.Length) continue;

                    // 1. If deskSlice has an icon/text pixel, use it!
                    if (deskSlice != null && dstOffset + 3 < deskSlice.Length)
                    {
                        byte db = deskSlice[dstOffset];
                        byte dg = deskSlice[dstOffset + 1];
                        byte dr = deskSlice[dstOffset + 2];
                        if (db != 0 || dg != 0 || dr != 0)
                        {
                            WriteOpaque(ctx.Output, dstOffset, db, dg, dr, ctx.HasTransparency);
                            continue;
                        }
                    }

                    // 2. Fill background with wallpaper
                    if (hasValidWall && mapX != null)
                    {
                        int srcOffset = (srcRowBase + mapX[xi]) * 4;
                        if (srcOffset >= 0 && srcOffset + 3 < wall!.Length)
                        {
                            WriteOpaque(ctx.Output, dstOffset, wall[srcOffset], wall[srcOffset + 1], wall[srcOffset + 2], ctx.HasTransparency);
                            continue;
                        }
                    }

                    // 3. Fallback desktop color
                    WriteOpaque(ctx.Output, dstOffset, fbB, fbG, fbR, ctx.HasTransparency);
                }
            }
        }
        ctx.Captured++;
        ctx.Uncovered.Clear();
    }
}
