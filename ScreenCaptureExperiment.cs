#nullable enable
using System;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Threading;

namespace OffWorkWidget.WinUI;

// Fast screen capture path used on Windows 10 (19041-19045) and remote-desktop fallback.
// Excluding the widget from capture via WDA_EXCLUDEFROMCAPTURE is the caller's responsibility.
internal static class ScreenCaptureExperiment
{
    internal static readonly bool IsWin10 = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) && !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000);
    internal static readonly bool ForceTest = Environment.GetEnvironmentVariable("OFFWORKWIDGET_SCREEN_CAPTURE_TEST") == "1";
    internal static volatile bool Win10RemoteVisible;
    // Desktop duplication requires excluding our HWND to avoid sampling ourselves.
    // Store users must be able to screenshot the widget on both Windows 10 and 11.
    internal static bool PreferScreenCapture => IsWin10 && !StoreEnvironment.IsPackaged;
    internal static bool Enabled => (ForceTest || PreferScreenCapture) && !Win10RemoteVisible;
    internal static readonly object RemoteGate = new();
    internal static volatile bool RemoteEnabled;
    internal static bool AffinityReady;

    private const int Srccopy = 0x00CC0020;
    private const int SmXVirtualScreen = 76, SmYVirtualScreen = 77, SmCxVirtualScreen = 78, SmCyVirtualScreen = 79;
    private const long LiveHoldMilliseconds = 650;

    private static readonly object dibGate = new();
    private static IntPtr cachedMemoryDc, cachedBitmap, cachedPrevious, cachedBits;
    private static int cachedWidth, cachedHeight;
    private static ulong lastContentHash;
    private static int lastHashX = int.MinValue, lastHashY = int.MinValue, lastHashW, lastHashH;
    private static long liveUntilTick;

    internal static bool IsLiveActive => DxgiDesktopCapture.IsLiveActive || Environment.TickCount64 < Volatile.Read(ref liveUntilTick);
    internal static void Release() { DxgiDesktopCapture.Release(); lock (dibGate) ReleaseDibLocked(); }

    internal static byte[] Capture(int x, int y, int width, int height, byte[]? buffer = null)
        => Capture(x, y, width, height, out _, buffer);

    internal static unsafe byte[] Capture(int x, int y, int width, int height, out bool liveUpdates, byte[]? buffer = null)
    {
        if (width <= 0 || height <= 0) throw new ArgumentOutOfRangeException(nameof(width), "Capture dimensions must be positive.");
        int size = checked(checked(width * height) * 4);
        if (buffer == null || buffer.Length != size) buffer = new byte[size];

        // Windows 10 GPU fast path: DXGI Desktop Duplication (~1ms GPU crop, zero DWM/GDI stall).
        // Seamlessly falls back to cached-DIB GDI below on UAC, lock screen, or multi-monitor boundary spanning.
        if (Enabled && DxgiDesktopCapture.TryCapture(x, y, width, height, buffer, out liveUpdates))
            return buffer;

        long vLeft = GetSystemMetrics(SmXVirtualScreen);
        long vTop = GetSystemMetrics(SmYVirtualScreen);
        long vRight = vLeft + GetSystemMetrics(SmCxVirtualScreen);
        long vBottom = vTop + GetSystemMetrics(SmCyVirtualScreen);

        long left = Math.Max((long)x, vLeft);
        long top = Math.Max((long)y, vTop);
        long right = Math.Min((long)x + width, vRight);
        long bottom = Math.Min((long)y + height, vBottom);
        if (right <= left || bottom <= top)
        {
            Array.Clear(buffer, 0, size);
            fixed (byte* p = buffer)
            {
                ulong* u = (ulong*)p;
                int pairs = size >> 3;
                for (int i = 0; i < pairs; i++) u[i] = 0xFF000000FF000000UL;
                if ((size & 7) != 0) p[size - 1] = 255;
            }
            liveUpdates = false;
            return buffer;
        }

        bool fullCover = left == x && top == y && right == (long)x + width && bottom == (long)y + height;

        lock (dibGate)
        {
            IntPtr screen = GetDC(IntPtr.Zero);
            if (screen == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
            try
            {
                EnsureDib(screen, width, height);
                if (!fullCover)
                {
                    // Clear only when partially straddling outside the virtual desktop
                    new Span<byte>((void*)cachedBits, size).Clear();
                }

                if (!BitBlt(cachedMemoryDc, checked((int)(left - x)), checked((int)(top - y)),
                    checked((int)(right - left)), checked((int)(bottom - top)),
                    screen, checked((int)left), checked((int)top), Srccopy))
                {
                    ReleaseDibLocked();
                    throw new Win32Exception(Marshal.GetLastWin32Error());
                }

                // Single-pass 64-bit copy + alpha=255 (2 pixels per iteration, ~10x faster than Marshal.Copy + byte loop)
                fixed (byte* dstBytes = buffer)
                {
                    ulong* src = (ulong*)cachedBits;
                    ulong* dst = (ulong*)dstBytes;
                    int pairs = size >> 3;
                    const ulong alphaMask = 0xFF000000FF000000UL;
                    for (int i = 0; i < pairs; i++)
                        dst[i] = src[i] | alphaMask;
                    if ((size & 7) != 0)
                    {
                        uint* srcTail = (uint*)(src + pairs);
                        uint* dstTail = (uint*)(dst + pairs);
                        *dstTail = *srcTail | 0xFF000000U;
                    }

                    // Ultra-fast 32-point stride hash to detect video playback or app switching behind the widget
                    ulong hash = 14695981039346656037UL;
                    int step = Math.Max(1, pairs / 32);
                    for (int i = 0; i < pairs; i += step)
                    {
                        hash ^= dst[i];
                        hash *= 1099511628211UL;
                    }
                    bool sameRegion = x == lastHashX && y == lastHashY && width == lastHashW && height == lastHashH;
                    bool changed = !sameRegion || hash != lastContentHash;
                    lastContentHash = hash;
                    lastHashX = x; lastHashY = y; lastHashW = width; lastHashH = height;

                    long now = Environment.TickCount64;
                    if (changed && sameRegion)
                        Volatile.Write(ref liveUntilTick, now + LiveHoldMilliseconds);
                    liveUpdates = now < Volatile.Read(ref liveUntilTick);
                }
                return buffer;
            }
            finally
            {
                ReleaseDC(IntPtr.Zero, screen);
            }
        }
    }

    private static void EnsureDib(IntPtr screen, int width, int height)
    {
        if (cachedMemoryDc != IntPtr.Zero && cachedBitmap != IntPtr.Zero && cachedBits != IntPtr.Zero &&
            cachedWidth == width && cachedHeight == height)
            return;

        ReleaseDibLocked();
        IntPtr memory = CreateCompatibleDC(screen);
        if (memory == IntPtr.Zero) throw new Win32Exception(Marshal.GetLastWin32Error());
        var info = new BitmapInfo
        {
            Header = new BitmapInfoHeader
            {
                Size = (uint)Marshal.SizeOf<BitmapInfoHeader>(),
                Width = width,
                Height = -height,
                Planes = 1,
                BitCount = 32
            }
        };
        IntPtr bitmap = CreateDIBSection(screen, ref info, 0, out IntPtr bits, IntPtr.Zero, 0);
        if (bitmap == IntPtr.Zero || bits == IntPtr.Zero)
        {
            DeleteDC(memory);
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        IntPtr previous = SelectObject(memory, bitmap);
        if (previous == IntPtr.Zero || previous == new IntPtr(-1))
        {
            DeleteObject(bitmap);
            DeleteDC(memory);
            throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        cachedMemoryDc = memory;
        cachedBitmap = bitmap;
        cachedPrevious = previous;
        cachedBits = bits;
        cachedWidth = width;
        cachedHeight = height;
    }

    private static void ReleaseDibLocked()
    {
        if (cachedMemoryDc != IntPtr.Zero && cachedPrevious != IntPtr.Zero && cachedPrevious != new IntPtr(-1))
            SelectObject(cachedMemoryDc, cachedPrevious);
        if (cachedBitmap != IntPtr.Zero) DeleteObject(cachedBitmap);
        if (cachedMemoryDc != IntPtr.Zero) DeleteDC(cachedMemoryDc);
        cachedMemoryDc = cachedBitmap = cachedPrevious = cachedBits = IntPtr.Zero;
        cachedWidth = cachedHeight = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfoHeader
    {
        internal uint Size; internal int Width, Height; internal ushort Planes, BitCount;
        internal uint Compression, SizeImage; internal int XPelsPerMeter, YPelsPerMeter; internal uint ClrUsed, ClrImportant;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo { internal BitmapInfoHeader Header; internal uint Colors; }
    [DllImport("user32.dll", SetLastError = true)] private static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll", SetLastError = true)] private static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int index);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage, out IntPtr bits, IntPtr section, uint offset);
    [DllImport("gdi32.dll", SetLastError = true)] private static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
    [DllImport("gdi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool BitBlt(IntPtr dst, int x, int y, int w, int h, IntPtr src, int sx, int sy, int rop);
    [DllImport("gdi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteObject(IntPtr obj);
    [DllImport("gdi32.dll", SetLastError = true)] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool DeleteDC(IntPtr dc);
}
