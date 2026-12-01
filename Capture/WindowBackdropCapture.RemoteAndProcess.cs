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
    internal static bool HasActiveRemoteControlSession()
    {
        // 1. Windows Remote Desktop (RDP) session
        if (GetSystemMetrics(0x1000 /* SM_REMOTESESSION */) != 0) return true;
        // 2. Visible Sunlogin (向日葵) or ToDesk remote-control floating widget/bar
        bool found = false;
        var cls = new StringBuilder(64);
        var title = new StringBuilder(64);
        EnumWindows((hWnd, _) =>
        {
            if (!IsWindowVisible(hWnd) || IsIconic(hWnd)) return true;
            if (!GetWindowRect(hWnd, out Rect r) || r.Right - r.Left < 16 || r.Bottom - r.Top < 16) return true;
            cls.Clear();
            if (GetClassName(hWnd, cls, cls.Capacity) > 0)
            {
                string c = cls.ToString();
                if (c.StartsWith("ORAY_", StringComparison.OrdinalIgnoreCase) ||
                    ((c.Equals("FlutterMultiWindow", StringComparison.Ordinal) ||
                      c.Equals("FLUTTER_RUNNER_WIN32_WINDOW", StringComparison.Ordinal)) && IsSunloginWindow(hWnd)))
                {
                    found = true;
                    return false;
                }
            }
            title.Clear();
            if (GetWindowText(hWnd, title, title.Capacity) > 0)
            {
                string t = title.ToString();
                if (t.Contains("向日葵远程", StringComparison.Ordinal) ||
                    t.Contains("正在被远控", StringComparison.Ordinal) ||
                    t.Contains("ToDesk", StringComparison.OrdinalIgnoreCase) ||
                    t.Contains("UU远程", StringComparison.OrdinalIgnoreCase) ||
                    t.Contains("UUremote", StringComparison.OrdinalIgnoreCase))
                {
                    found = true;
                    return false;
                }
            }
            string? procName = TryGetWindowProcessName(hWnd);
            if (!string.IsNullOrEmpty(procName) &&
                (procName.StartsWith("UUremote", StringComparison.OrdinalIgnoreCase) ||
                 procName.StartsWith("ToDesk", StringComparison.OrdinalIgnoreCase)))
            {
                found = true;
                return false;
            }
            return true;
        }, IntPtr.Zero);
        return found;
    }

    internal static bool IsSunloginWindow(IntPtr window)
        => IsKnownCaptureOverlayWindow(window, includeOtherTools: false);

    private static readonly object procNameCacheLock = new();
    private static readonly Dictionary<uint, (string? Name, long ExpiresAt)> procNameCache = new();

    private static string? TryGetWindowProcessName(IntPtr window)
    {
        if (GetWindowThreadProcessId(window, out uint pid) == 0 || pid == 0) return null;
        long now = Environment.TickCount64;
        lock (procNameCacheLock)
        {
            if (procNameCache.TryGetValue(pid, out var entry) && now < entry.ExpiresAt)
                return entry.Name;
        }
        string? resolved = null;
        IntPtr hProc = OpenProcess(0x1000 /* PROCESS_QUERY_LIMITED_INFORMATION */, false, pid);
        if (hProc != IntPtr.Zero)
        {
            try
            {
                var sb = new StringBuilder(260);
                int cap = sb.Capacity;
                if (QueryFullProcessImageNameW(hProc, 0, sb, ref cap) && cap > 0)
                    resolved = Path.GetFileNameWithoutExtension(sb.ToString());
            }
            finally { CloseHandle(hProc); }
        }
        // Never fall back to Process.GetProcessById here: on elevated/anti-cheat windows it
        // triggers synchronous full-system process snapshots (NtQuerySystemInformation).
        lock (procNameCacheLock)
        {
            if (procNameCache.Count > 256) procNameCache.Clear();
            procNameCache[pid] = (resolved, now + (resolved != null ? 30_000 : 5_000));
        }
        return resolved;
    }

    private static bool IsKnownCaptureOverlayWindow(IntPtr window, bool includeOtherTools = true, int width = 0, int height = 0) =>
        OverlayFilterPolicy.IsKnownCaptureOverlayProcess(
            TryGetWindowProcessName(window), GetWindowLong(window, -20), includeOtherTools, width, height);

    internal static bool HasTransparentCapturePixels(byte[] pixels, int validByteLength = -1) =>
        OverlayFilterPolicy.HasTransparentCapturePixels(pixels, validByteLength);

    internal static bool IsDriverOrGameOverlay(string processName, int exStyle) =>
        OverlayFilterPolicy.IsDriverOrGameOverlay(processName, exStyle);

    private static bool IsBlackCapture(byte[] pixels, int stride, Rect crop, bool requireOpaque) =>
        OverlayFilterPolicy.IsBlackCapture(pixels, stride, crop.Left, crop.Top, crop.Right, crop.Bottom, requireOpaque);

    internal static bool HasDesktopContent(byte[]? pixels, int pixelCount, bool opaqueCompositor) =>
        OverlayFilterPolicy.HasDesktopContent(pixels, pixelCount, opaqueCompositor);


}
