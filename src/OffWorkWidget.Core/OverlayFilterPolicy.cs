#nullable enable
using System;

namespace OffWorkWidget.WinUI;

/// <summary>
/// Pure, Win32-free classification and fallback policy for window backdrop capture.
/// Centralizes overlay-tool filtering, floating shadow skipping, pure-black GPU surface
/// detection, and PrintWindow fallback eligibility so changes can be unit-tested in isolation.
/// </summary>
internal static class OverlayFilterPolicy
{
    internal const int WsExTransparent = 0x00000020;
    internal const int WsExToolWindow = 0x00000080;
    internal const int WsExLayered = 0x00080000;
    internal const int WsExNoRedirectionBitmap = 0x00200000;
    internal const int WsExNoActivate = 0x08000000;

    internal static bool IsShadowWindowClass(string? className) =>
        !string.IsNullOrEmpty(className) &&
        (className.Equals("popupshadow", StringComparison.OrdinalIgnoreCase) ||
         className.Equals("SysShadow", StringComparison.OrdinalIgnoreCase));

    internal static bool IsTransparentOverlayClass(string? className) =>
        !string.IsNullOrEmpty(className) &&
        (className.Equals("CEF-OSC-WIDGET", StringComparison.OrdinalIgnoreCase) ||
         className.Equals("AMDDVROverlay", StringComparison.OrdinalIgnoreCase) ||
         className.Equals("RTSSOSD", StringComparison.OrdinalIgnoreCase) ||
         className.Equals("YouPanHungryKoi3DOverlay", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Identifies invisible/click-through system or driver overlay windows (e.g. shadow helpers,
    /// NVIDIA GeForce/App CEF-OSC-WIDGET overlay, click-through driver/remote overlays) that must
    /// be skipped BEFORE creating a WGC capture session or probing DirectGPU candidacy so they
    /// never trigger spurious starting:* stalls or break zero-readback VRAM capture.
    /// </summary>
    internal static bool ShouldSkipBeforeCapture(int exStyle, string? className, bool isKnownCaptureOverlay) =>
        IsShadowWindowClass(className) ||
        IsTransparentOverlayClass(className) ||
        (isKnownCaptureOverlay && (exStyle & WsExTransparent) != 0);

    internal static bool HasNoRedirectionSurface(int exStyle, string? className) =>
        (exStyle & WsExNoRedirectionBitmap) != 0 ||
        string.Equals(className, "WinUIDesktopWin32WindowClass", StringComparison.Ordinal);

    internal static bool RequiresAlphaFromStyle(int exStyle, string? className) =>
        (exStyle & (WsExLayered | WsExNoRedirectionBitmap)) != 0 ||
        string.Equals(className, "WinUIDesktopWin32WindowClass", StringComparison.Ordinal);

    internal static bool IsFloatingToolOverlayCandidate(int exStyle) =>
        (exStyle & (WsExToolWindow | WsExNoActivate | WsExLayered)) != 0;

    /// <summary>
    /// Identifies whether a pure-black WGC GPU frame should be skipped as a floating/transparent overlay.
    /// Real full-sized WS_EX_LAYERED application windows (e.g. WPS, Electron, WeChat, Feishu, Chrome)
    /// without tool/no-activate/click-through/known-overlay flags must NOT be skipped as floating balls,
    /// otherwise the glass penetrates straight through them to lower windows.
    /// </summary>
    internal static bool IsBlackGpuOverlayWindow(int exStyle, int width, int height, bool isKnownCaptureOverlay)
    {
        if (isKnownCaptureOverlay) return true;
        if ((exStyle & (WsExToolWindow | WsExNoActivate | WsExTransparent)) != 0) return true;
        if ((exStyle & WsExLayered) != 0 && (width < 320 || height < 240)) return true;
        return false;
    }

    /// <summary>
    /// Determines whether a window that failed live capture (WGC warm-up/crop/bounds timeout,
    /// Win10 WS_EX_NOREDIRECTIONBITMAP, UIPI elevated Admin window, hung app, or black PrintWindow
    /// on a GPU-rendered WS_EX_LAYERED app) represents a real solid foreground application window
    /// that MUST occlude lower Z-order layers rather than allowing glass to penetrate to lower layers.
    /// Genuine transparent overlays, click-through layers, shadows, watermarks, floating tool balls,
    /// and semi-transparent layered windows return false so lower layers continue to show through.
    /// </summary>
    internal static bool ShouldOccludeOnCaptureFailure(
        int exStyle,
        string? className,
        int width,
        int height,
        bool isKnownCaptureOverlay,
        bool blackOverlay,
        bool isLayeredAlphaTransparent)
    {
        if (width < 160 || height < 100) return false;
        if (isKnownCaptureOverlay || blackOverlay || isLayeredAlphaTransparent) return false;
        if (IsShadowWindowClass(className)) return false;
        if ((exStyle & (WsExTransparent | WsExToolWindow | WsExNoActivate)) != 0) return false;
        if (AvoidShellPrintFallback(className, windows11OrNewer: true)) return false;
        return true;
    }

    /// <summary>
    /// Determines whether an ordinary non-layered solid application window's WGC frame should
    /// have its interior treated as opaque (instead of letting spurious A=0/A&lt;255 GPU backbuffer
    /// alpha from Electron/Chromium/Qt/Skia punch holes down to lower windows).
    /// </summary>
    internal static bool ShouldForceOpaqueWgcComposition(
        int exStyle,
        string? className,
        int width,
        int height,
        bool isKnownCaptureOverlay,
        bool isLayeredAlphaTransparent)
    {
        if (width < 160 || height < 100) return false;
        if (isKnownCaptureOverlay || isLayeredAlphaTransparent) return false;
        if (IsShadowWindowClass(className)) return false;
        if ((exStyle & (WsExTransparent | WsExToolWindow | WsExNoActivate | WsExLayered | WsExNoRedirectionBitmap)) != 0)
            return false;
        if (string.Equals(className, "WinUIDesktopWin32WindowClass", StringComparison.Ordinal))
            return false;
        if (AvoidShellPrintFallback(className, windows11OrNewer: true))
            return false;
        return true;
    }

    /// <summary>
    /// Classifies a WGC capture buffer that reported alpha != 255 on a solid non-layered window:
    /// - Returns (hasZeroAlphaColor, isEmptyTransparent):
    ///   - isEmptyTransparent: >50% of sampled interior pixels are pure (0,0,0,0) (uninitialized/reset GPU surface);
    ///     must be occluded rather than penetrating to lower windows or painting a black hole.
    ///   - hasZeroAlphaColor: interior contains non-black RGB with A != 255 (Skia/ANGLE/GDI A=0 backbuffer);
    ///     must be composited opaquely (A=255) so lower windows never bleed through.
    /// </summary>
    internal static (bool HasNonOpaqueInteriorColor, bool IsEmptyTransparentInterior) InspectSolidWindowWgcAlpha(
        byte[] pixels,
        int pixelWidth,
        int pixelHeight,
        int validByteLength)
    {
        if (pixelWidth <= 0 || pixelHeight <= 0) return (false, false);
        int limit = validByteLength >= 0 ? Math.Min(validByteLength, pixels.Length) : pixels.Length;
        int insetX = pixelWidth > 32 ? 10 : 0;
        int insetY = pixelHeight > 32 ? 10 : 0;
        int left = insetX, right = pixelWidth - insetX;
        int top = insetY, bottom = pixelHeight - insetY;
        if (right <= left || bottom <= top) { left = 0; right = pixelWidth; top = 0; bottom = pixelHeight; }

        int stepX = Math.Max(1, (right - left) / 24);
        int stepY = Math.Max(1, (bottom - top) / 24);
        int sampled = 0, zeroEmpty = 0, nonOpaqueWithColor = 0, nonOpaqueAny = 0;
        for (int y = top; y < bottom; y += stepY)
        {
            int rowStart = y * pixelWidth * 4;
            for (int x = left; x < right; x += stepX)
            {
                int idx = rowStart + x * 4;
                if (idx + 3 >= limit) continue;
                sampled++;
                byte a = pixels[idx + 3];
                if (a != 255)
                {
                    nonOpaqueAny++;
                    if (pixels[idx] == 0 && pixels[idx + 1] == 0 && pixels[idx + 2] == 0 && a == 0)
                        zeroEmpty++;
                    else
                        nonOpaqueWithColor++;
                }
            }
        }
        if (sampled == 0) return (false, false);
        bool empty = zeroEmpty * 2 > sampled;
        bool hasInteriorColor = nonOpaqueWithColor > 0 || (nonOpaqueAny > 0 && !empty);
        return (hasInteriorColor, empty);
    }

    internal static bool IsClickThroughOrOverlay(int exStyle, bool requiresAlpha, bool isKnownCaptureOverlay) =>
        (exStyle & WsExTransparent) != 0 ||
        (((exStyle & WsExToolWindow) != 0) && requiresAlpha) ||
        isKnownCaptureOverlay;

    internal static bool IsKnownCaptureOverlayProcess(string? processName, int exStyle, bool includeOtherTools = true, int width = 0, int height = 0)
    {
        if (string.IsNullOrEmpty(processName)) return false;
        // Full-sized main windows of remote-desktop / download tools (Sunlogin, ToDesk, UUremote, Thunder)
        // are real opaque foreground windows and must NOT be skipped as transparent floating balls.
        // Only classify them as overlays when they carry overlay/tool styles or small floating-widget bounds
        // (or when caller omits bounds, e.g. remote-session detection).
        bool overlayStyledOrSmall = width <= 0 || height <= 0 ||
            (exStyle & (WsExToolWindow | WsExNoActivate | WsExTransparent)) != 0 ||
            width < 320 || height < 240;

        if (processName.Equals("AweSun", StringComparison.OrdinalIgnoreCase) ||
            processName.StartsWith("Sunlogin", StringComparison.OrdinalIgnoreCase))
            return overlayStyledOrSmall;

        if (!includeOtherTools) return false;

        if (processName.Equals("NVIDIA Overlay", StringComparison.OrdinalIgnoreCase) ||
            processName.Equals("NVIDIA Share", StringComparison.OrdinalIgnoreCase))
            return true;

        if (processName.StartsWith("UUremote", StringComparison.OrdinalIgnoreCase) ||
            processName.StartsWith("ToDesk", StringComparison.OrdinalIgnoreCase) ||
            processName.StartsWith("Thunder", StringComparison.OrdinalIgnoreCase) ||
            processName.StartsWith("Xunlei", StringComparison.OrdinalIgnoreCase))
            return overlayStyledOrSmall;

        return IsDriverOrGameOverlay(processName, exStyle);
    }

    internal static bool IsDriverOrGameOverlay(string processName, int exStyle)
    {
        // Keep real settings/app windows, including their legitimate black pages.
        const int overlayStyles = WsExToolWindow | WsExTransparent | WsExNoActivate;
        if ((exStyle & overlayStyles) == 0) return false;
        return processName.Equals("RadeonSoftware", StringComparison.OrdinalIgnoreCase) ||
            processName.Equals("AMDSoftware", StringComparison.OrdinalIgnoreCase) ||
            processName.Equals("ArcControlAssist", StringComparison.OrdinalIgnoreCase) ||
            processName.Equals("PresentMon", StringComparison.OrdinalIgnoreCase) ||
            processName.Equals("gameoverlayui", StringComparison.OrdinalIgnoreCase) ||
            processName.Equals("GameBar", StringComparison.OrdinalIgnoreCase) ||
            processName.Equals("RTSS", StringComparison.OrdinalIgnoreCase) ||
            processName.Equals("Discord", StringComparison.OrdinalIgnoreCase) ||
            processName.Equals("Overwolf", StringComparison.OrdinalIgnoreCase) ||
            processName.Equals("GamePP", StringComparison.OrdinalIgnoreCase);
    }

    internal static bool AvoidShellPrintFallback(string? className, bool windows11OrNewer) =>
        className is "ControlCenterWindow" or "Windows.UI.Core.CoreWindow" or "XamlExplorerHostIslandWindow" or "Shell_InputSwitchTopLevelWindow";

    /// <summary>
    /// Determines whether a window whose WGC frame is still warming up or unavailable may
    /// safely fall back to cached PrintWindow(PW_RENDERFULLCONTENT) after the grace period
    /// instead of being skipped (which would penetrate to lower windows or desktop icons).
    /// </summary>
    internal static bool CanFallbackToPrintWindow(
        bool allowPendingFill,
        bool allowPrintFallback,
        bool blackOverlay,
        bool clickThroughOrOverlay,
        bool allowBorderlessWgc,
        bool noRedirection) =>
        allowPendingFill && allowPrintFallback && !blackOverlay && !clickThroughOrOverlay &&
        (allowBorderlessWgc || !noRedirection);

    internal static bool ShouldSkipBlackPrintWindowCapture(
        bool blackOverlay,
        bool clickThroughOrOverlay,
        bool requiresAlpha,
        bool isFloatingTool) =>
        blackOverlay || clickThroughOrOverlay || requiresAlpha || isFloatingTool;

    internal static bool HasTransparentCapturePixels(byte[] pixels, int validByteLength = -1)
    {
        int limit = validByteLength >= 0 ? Math.Min(validByteLength, pixels.Length) : pixels.Length;
        const ulong alphaMask = 0xFF000000_FF000000UL;
        var span = pixels.AsSpan(0, limit);
        var pairs = System.Runtime.InteropServices.MemoryMarshal.Cast<byte, ulong>(span);
        for (int i = 0; i < pairs.Length; i++)
        {
            if ((pairs[i] & alphaMask) != alphaMask)
                return true;
        }
        int tailStart = pairs.Length * 8 + 3;
        for (int i = tailStart; i < limit; i += 4)
            if (pixels[i] != 255) return true;
        return false;
    }

    internal static bool IsBlackCapture(
        byte[] pixels,
        int stride,
        int left,
        int top,
        int right,
        int bottom,
        bool requireOpaque)
    {
        long pixelCount = (long)(right - left) * (bottom - top);
        if (pixelCount <= 0 || stride < right || left < 0 || top < 0 || (long)bottom * stride * 4 > pixels.Length)
            return false;
        long remainingNonBlack = pixelCount / 200;
        for (int y = top; y < bottom; y++)
        {
            int offset = (y * stride + left) * 4;
            for (int x = left; x < right; x++, offset += 4)
                if ((pixels[offset] != 0 || pixels[offset + 1] != 0 || pixels[offset + 2] != 0 ||
                    (requireOpaque && pixels[offset + 3] != 255)) && --remainingNonBlack < 0)
                    return false;
        }
        return true;
    }

    internal static bool HasDesktopContent(byte[]? pixels, int pixelCount, bool opaqueCompositor)
    {
        if (pixels == null || pixelCount <= 0 || (long)pixelCount * 4 > pixels.Length) return false;
        if (opaqueCompositor) return true;
        int blackPixels = 0;
        for (int i = 0; i < pixelCount * 4; i += 4)
            if (pixels[i] == 0 && pixels[i + 1] == 0 && pixels[i + 2] == 0) blackPixels++;
        return blackPixels * 2 < pixelCount;
    }
}
