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
        bool ok = PrintWindow(window, dc, 2) || PrintWindow(window, dc, 0);
        if (ok) printBreaker.RecordSuccess(window);
        return ok;
    }

    private static bool IsLayeredAlphaTransparent(IntPtr window, int exStyle)
    {
        if ((exStyle & OverlayFilterPolicy.WsExLayered) == 0) return false;
        if (!GetLayeredWindowAttributes(window, out _, out byte alpha, out uint flags)) return false;
        return ((flags & 0x1 /* LWA_COLORKEY */) != 0) ||
               ((flags & 0x2 /* LWA_ALPHA */) != 0 && alpha < 220);
    }

    // Adaptive solid occlusion surface when a real solid foreground app cannot be captured (e.g. elevated
    // Admin window under UIPI or Win10 WS_EX_NOREDIRECTIONBITMAP): matches the window's immersive dark/light
    // mode instead of penetrating to lower layers or flashing a pure black hole.
    private static void GetWindowOcclusionBgra(IntPtr window, out byte b, out byte g, out byte r)
    {
        bool dark = false;
        if ((DwmGetWindowAttribute(window, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, out int darkVal, 4) == 0 ||
             DwmGetWindowAttribute(window, 19 /* DWMWA_USE_IMMERSIVE_DARK_MODE_BEFORE_20H1 */, out darkVal, 4) == 0) &&
            darkVal != 0)
        {
            dark = true;
        }
        else if (SystemTheme.IsDark())
        {
            // Many Electron / Chromium / custom-chrome dark apps leave DWMWA_USE_IMMERSIVE_DARK_MODE unset (0);
            // follow Windows system theme instead of flashing bright white over a dark desktop.
            dark = true;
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
