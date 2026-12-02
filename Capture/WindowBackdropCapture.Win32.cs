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
    [StructLayout(LayoutKind.Sequential)] internal struct Rect
    {
        internal int Left, Top, Right, Bottom;
        internal Rect(int left, int top, int right, int bottom) { Left = left; Top = top; Right = right; Bottom = bottom; }
    }
    [StructLayout(LayoutKind.Sequential)] private struct BitmapInfo
    {
        internal uint Size; internal int Width, Height; internal ushort Planes, BitCount;
        internal uint Compression, SizeImage; internal int XPelsPerMeter, YPelsPerMeter; internal uint ClrUsed, ClrImportant;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetProp(IntPtr window, string name);
    [DllImport("gdi32.dll")] private static extern int GetRgnBox(IntPtr region, out Rect bounds);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRoundRectRgn(int left, int top, int right, int bottom, int ellipseWidth, int ellipseHeight);
    [DllImport("gdi32.dll")] private static extern int CombineRgn(IntPtr destination, IntPtr first, IntPtr second, int mode);
    [DllImport("user32.dll")] private static extern int GetWindowLong(IntPtr window, int index);
    [DllImport("user32.dll")] private static extern int GetWindowRgn(IntPtr window, IntPtr region);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateRectRgn(int left, int top, int right, int bottom);
    [DllImport("gdi32.dll")] private static extern uint GetRegionData(IntPtr region, uint size, [Out] byte[]? data);
    [DllImport("user32.dll")] private static extern bool GetWindowRect(IntPtr window, out Rect rect);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsZoomed(IntPtr window);
    [DllImport("user32.dll")] private static extern bool IsHungAppWindow(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Auto)] private static extern int GetWindowText(IntPtr hWnd, StringBuilder lpString, int nMaxCount);
    [DllImport("user32.dll", CharSet = CharSet.Auto)] private static extern int GetClassName(IntPtr hWnd, StringBuilder lpClassName, int nMaxCount);
    private static bool TryPrintWindowSafe(IntPtr window, IntPtr dc)
    {
        long now = Environment.TickCount64;
        if (printBreaker.IsOpen(window, now)) return false;
        if (SendMessageTimeoutW(window, 0 /* WM_NULL */, IntPtr.Zero, IntPtr.Zero, 0x0002 /* SMTO_ABORTIFHUNG */, 50, out _) == IntPtr.Zero)
        {
            // UIPI ERROR_ACCESS_DENIED (5) on elevated Admin windows or hung windows: trip breaker immediately
            // so subsequent frames skip the cross-process probe in 0ms and fall into anti-penetration occlusion.
            printBreaker.RecordFailure(window, now);
            return false;
        }
        long t0 = Stopwatch.GetTimestamp();
        bool ok = PrintWindow(window, dc, 2);
        double firstMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
        if (!ok && firstMs < 80.0)
            ok = PrintWindow(window, dc, 0);
        double totalMs = (Stopwatch.GetTimestamp() - t0) * 1000.0 / Stopwatch.Frequency;
        if (ok && totalMs <= 120.0)
        {
            printBreaker.RecordSuccess(window);
        }
        else if (!ok || totalMs > 120.0)
        {
            // Trip breaker on persistent PrintWindow failure or >120ms stall so slow Chromium/Qt/DRM windows
            // never cause repeated worker freezes or ThreadPool pileups.
            printBreaker.RecordFailure(window, Environment.TickCount64);
        }
        return ok;
    }

    private static bool IsLayeredAlphaTransparent(IntPtr window, int exStyle)
    {
        if ((exStyle & OverlayFilterPolicy.WsExLayered) == 0) return false;
        if (!GetLayeredWindowAttributes(window, out _, out byte alpha, out uint flags)) return false;
        return ((flags & 0x1 /* LWA_COLORKEY */) != 0) ||
               ((flags & 0x2 /* LWA_ALPHA */) != 0 && alpha < 220);
    }

    private static readonly object windowToneCacheLock = new();
    private static readonly Dictionary<IntPtr, (byte B, byte G, byte R, long Tick)> windowToneCache = new();

    private static void RecordWindowSampleColor(IntPtr window, byte[] pixels, int stridePixels, int left, int top, int right, int bottom)
    {
        if (window == IntPtr.Zero || pixels == null || stridePixels <= 0 || right <= left || bottom <= top) return;
        int stepX = Math.Max(1, (right - left) / 8);
        int stepY = Math.Max(1, (bottom - top) / 8);
        long sumB = 0, sumG = 0, sumR = 0;
        int count = 0;
        for (int y = top; y < bottom; y += stepY)
        {
            int row = y * stridePixels * 4;
            for (int x = left; x < right; x += stepX)
            {
                int idx = row + x * 4;
                if (idx < 0 || idx + 3 >= pixels.Length) continue;
                sumB += pixels[idx];
                sumG += pixels[idx + 1];
                sumR += pixels[idx + 2];
                count++;
            }
        }
        if (count <= 0) return;
        byte avgB = (byte)(sumB / count), avgG = (byte)(sumG / count), avgR = (byte)(sumR / count);
        long now = Environment.TickCount64;
        lock (windowToneCacheLock)
        {
            if (windowToneCache.Count >= 64 && !windowToneCache.ContainsKey(window))
            {
                IntPtr oldest = IntPtr.Zero;
                long oldestTick = long.MaxValue;
                foreach (var kv in windowToneCache)
                    if (kv.Value.Tick < oldestTick) { oldestTick = kv.Value.Tick; oldest = kv.Key; }
                if (oldest != IntPtr.Zero) windowToneCache.Remove(oldest);
            }
            windowToneCache[window] = (avgB, avgG, avgR, now);
        }
    }

    // Adaptive solid occlusion surface when a real solid foreground app cannot be captured (e.g. elevated
    // Admin window under UIPI, Win10 WS_EX_NOREDIRECTIONBITMAP, or mid-drag WGC crop lag):
    // 1) Prefer the last real sampled average RGB of THIS SAME HWND so light apps on a dark OS (and dark
    //    Electron apps on a light OS) keep their true color with zero flash;
    // 2) Otherwise check DWMWA_USE_IMMERSIVE_DARK_MODE and only fall back to SystemTheme for Chrome/Electron
    //    apps that omit DWM dark mode or when the DWM query fails.
    private static void GetWindowOcclusionBgra(IntPtr window, string? className, out byte b, out byte g, out byte r)
    {
        long now = Environment.TickCount64;
        lock (windowToneCacheLock)
        {
            if (windowToneCache.TryGetValue(window, out var cached) && now - cached.Tick < 60_000)
            {
                b = cached.B; g = cached.G; r = cached.R;
                return;
            }
        }

        bool dark = false;
        int hr = DwmGetWindowAttribute(window, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, out int darkVal, 4);
        if (hr != 0)
            hr = DwmGetWindowAttribute(window, 19 /* DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 */, out darkVal, 4);

        if (hr == 0 && darkVal != 0)
        {
            dark = true;
        }
        else if (hr != 0 || string.Equals(className, "Chrome_WidgetWin_1", StringComparison.Ordinal))
        {
            dark = SystemTheme.IsDark();
        }
        if (dark)
        {
            r = 36; g = 38; b = 43; // Soft dark surface (#24262B)
        }
        else
        {
            r = 243; g = 245; b = 248; // Soft light surface (#F3F5F8)
        }
    }

    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr dc, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern IntPtr SendMessageTimeoutW(IntPtr hWnd, uint msg, IntPtr wParam, IntPtr lParam, uint fuFlags, uint uTimeout, out IntPtr lpdwResult);
    [DllImport("user32.dll")] private static extern bool GetLayeredWindowAttributes(IntPtr hwnd, out uint crKey, out byte bAlpha, out uint dwFlags);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern IntPtr OpenProcess(uint desiredAccess, bool inheritHandle, uint processId);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern bool QueryFullProcessImageNameW(IntPtr hProcess, int flags, StringBuilder exeName, ref int size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool CloseHandle(IntPtr hObject);
    [DllImport("user32.dll")] private static extern uint GetSysColor(int nIndex);
    [DllImport("user32.dll")] private static extern int GetSystemMetrics(int nIndex);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] private static extern bool SystemParametersInfo(uint uAction, uint uParam, StringBuilder lpvParam, uint fuWinIni);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out Rect value, int size);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern IntPtr CreateDIBSection(IntPtr dc, ref BitmapInfo info, uint usage, out IntPtr pixels, IntPtr section, uint offset);
    [DllImport("gdi32.dll")] private static extern IntPtr SelectObject(IntPtr dc, IntPtr value);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(IntPtr value);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(IntPtr dc);
    [DllImport("gdi32.dll")] private static extern bool SetWindowOrgEx(IntPtr hdc, int x, int y, IntPtr prev);
    [DllImport("user32.dll")] private static extern bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern bool EnumChildWindows(IntPtr hWnd, EnumWindowsProc lpEnumFunc, IntPtr lParam);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll")] private static extern bool IsWindow(IntPtr hWnd);
    [DllImport("user32.dll", CharSet = CharSet.Auto)] private static extern IntPtr FindWindow(string? lpClassName, string? lpWindowName);
    [DllImport("user32.dll", CharSet = CharSet.Auto)] private static extern IntPtr FindWindowEx(IntPtr hwndParent, IntPtr hwndChildAfter, string? lpszClass, string? lpszWindow);
    [StructLayout(LayoutKind.Sequential)] private struct Win32Point { internal int X, Y; }
    [StructLayout(LayoutKind.Sequential)] private struct MonitorInfo
    {
        internal int Size;
        internal Rect MonitorRect;
        internal Rect WorkRect;
        internal uint Flags;
    }
    [DllImport("user32.dll")] private static extern IntPtr MonitorFromPoint(Win32Point pt, uint flags);
    [DllImport("user32.dll")] private static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfo info);
    private static bool TryGetMonitorRectAt(int x, int y, out Rect monitorRect)
    {
        monitorRect = default;
        IntPtr mon = MonitorFromPoint(new Win32Point { X = x, Y = y }, 2 /* MONITOR_DEFAULTTONEAREST */);
        if (mon == IntPtr.Zero) return false;
        var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(mon, ref info)) return false;
        monitorRect = info.MonitorRect;
        return monitorRect.Right > monitorRect.Left && monitorRect.Bottom > monitorRect.Top;
    }
    private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

}
