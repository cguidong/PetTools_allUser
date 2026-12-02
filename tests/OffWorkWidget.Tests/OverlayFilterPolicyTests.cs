using OffWorkWidget.WinUI;
using Xunit;

namespace OffWorkWidget.Tests;

public sealed class OverlayFilterPolicyTests
{
    [Theory]
    [InlineData("popupshadow", true)]
    [InlineData("PopupShadow", true)]
    [InlineData("SysShadow", true)]
    [InlineData("CabinetWClass", false)]
    [InlineData("Chrome_WidgetWin_1", false)]
    public void ShadowWindowClasses_AreSkippedImmediately(string className, bool expected)
    {
        Assert.Equal(expected, OverlayFilterPolicy.IsShadowWindowClass(className));
    }

    [Theory]
    [InlineData("Thunder", 0, true)]
    [InlineData("ThunderPlatform", 0, true)]
    [InlineData("XunleiMini", 0, true)]
    [InlineData("NVIDIA Overlay", 0, true)]
    [InlineData("NVIDIA Share", 0, true)]
    [InlineData("SunloginClient", 0, true)]
    [InlineData("AweSun", 0, true)]
    [InlineData("ToDesk_Session", 0, true)]
    [InlineData("UUremote", 0, true)]
    [InlineData("explorer", 0, false)]
    [InlineData("msedge", 0, false)]
    public void KnownCaptureOverlayProcesses_AreFiltered(string procName, int exStyle, bool expected)
    {
        Assert.Equal(expected, OverlayFilterPolicy.IsKnownCaptureOverlayProcess(procName, exStyle));
    }

    [Fact]
    public void DriverOrGameOverlay_OnlyFiltersOverlayStyledWindows_NotMainAppWindows()
    {
        Assert.False(OverlayFilterPolicy.IsDriverOrGameOverlay("Discord", exStyle: 0));
        Assert.True(OverlayFilterPolicy.IsDriverOrGameOverlay("Discord", OverlayFilterPolicy.WsExToolWindow));
        Assert.True(OverlayFilterPolicy.IsDriverOrGameOverlay("RTSS", OverlayFilterPolicy.WsExNoActivate));
        Assert.False(OverlayFilterPolicy.IsDriverOrGameOverlay("RadeonSoftware", OverlayFilterPolicy.WsExLayered));
        Assert.True(OverlayFilterPolicy.IsDriverOrGameOverlay("RadeonSoftware", OverlayFilterPolicy.WsExTransparent));
    }

    [Fact]
    public void FloatingToolBlackOverlayCandidate_IncludesLayeredToolAndNoActivate()
    {
        Assert.True(OverlayFilterPolicy.IsFloatingToolOverlayCandidate(OverlayFilterPolicy.WsExLayered));
        Assert.True(OverlayFilterPolicy.IsFloatingToolOverlayCandidate(OverlayFilterPolicy.WsExToolWindow));
        Assert.True(OverlayFilterPolicy.IsFloatingToolOverlayCandidate(OverlayFilterPolicy.WsExNoActivate));
        // Ordinary opaque top-level window (e.g. Notepad/dark terminal) is NOT flagged as black overlay candidate
        Assert.False(OverlayFilterPolicy.IsFloatingToolOverlayCandidate(0));
    }

    [Fact]
    public void PrintWindowFallback_AllowsWin11ForegroundWindows_BlocksOverlaysAndCooldown()
    {
        // Win11 Explorer / WinUI (WS_EX_NOREDIRECTIONBITMAP) after 150ms WGC timeout: fallback allowed
        Assert.True(OverlayFilterPolicy.CanFallbackToPrintWindow(
            allowPendingFill: true,
            allowPrintFallback: true,
            blackOverlay: false,
            clickThroughOrOverlay: false,
            allowBorderlessWgc: true,
            noRedirection: true));

        // Blocking cooldown (slow/hung app): PrintWindow fallback must be gated off to prevent hangs
        Assert.False(OverlayFilterPolicy.CanFallbackToPrintWindow(
            allowPendingFill: true,
            allowPrintFallback: false,
            blackOverlay: false,
            clickThroughOrOverlay: false,
            allowBorderlessWgc: true,
            noRedirection: false));

        // Win10 noRedirection window (no WGC): cannot fall back to PrintWindow
        Assert.False(OverlayFilterPolicy.CanFallbackToPrintWindow(
            allowPendingFill: true,
            allowPrintFallback: true,
            blackOverlay: false,
            clickThroughOrOverlay: false,
            allowBorderlessWgc: false,
            noRedirection: true));

        // Floating overlay (Thunder / transparent toolwindow): never falls back to PrintWindow
        Assert.False(OverlayFilterPolicy.CanFallbackToPrintWindow(
            allowPendingFill: true,
            allowPrintFallback: true,
            blackOverlay: false,
            clickThroughOrOverlay: true,
            allowBorderlessWgc: true,
            noRedirection: false));
    }

    [Fact]
    public void HasTransparentCapturePixels_IgnoresStaleArrayPoolTailBytes()
    {
        // 4 opaque pixels (16 valid bytes) + 16 zeroed tail bytes from ArrayPool
        var buf = new byte[32];
        for (int i = 0; i < 16; i += 4)
        {
            buf[i] = 10; buf[i + 1] = 20; buf[i + 2] = 30; buf[i + 3] = 255;
        }
        // Without validByteLength it would falsely see alpha=0 in tail
        Assert.True(OverlayFilterPolicy.HasTransparentCapturePixels(buf));
        // With validByteLength=16 it sees strictly opaque frame
        Assert.False(OverlayFilterPolicy.HasTransparentCapturePixels(buf, validByteLength: 16));
    }

    [Fact]
    public void IsBlackCapture_DetectsPureBlackSurfaceAndRejectsNonBlackContent()
    {
        // 20x20 = 400 pixels, all RGB(0,0,0), alpha=255
        var black = new byte[20 * 20 * 4];
        for (int i = 3; i < black.Length; i += 4) black[i] = 255;

        Assert.True(OverlayFilterPolicy.IsBlackCapture(black, stride: 20, 0, 0, 20, 20, requireOpaque: false));
        Assert.True(OverlayFilterPolicy.IsBlackCapture(black, stride: 20, 0, 0, 20, 20, requireOpaque: true));

        // Paint 5 non-black pixels (> 400/200 = 2 tolerance) -> not black
        for (int p = 0; p < 5; p++) black[p * 4] = 40;
        Assert.False(OverlayFilterPolicy.IsBlackCapture(black, stride: 20, 0, 0, 20, 20, requireOpaque: false));
    }

    [Fact]
    public void ShouldSkipBlackPrintWindowCapture_ProtectsOrdinaryDarkWindows()
    {
        // Ordinary dark window (e.g. VS Code / dark terminal) with no overlay/alpha/tool flags: keep it
        Assert.False(OverlayFilterPolicy.ShouldSkipBlackPrintWindowCapture(
            blackOverlay: false, clickThroughOrOverlay: false, requiresAlpha: false, isFloatingTool: false));

        // Flattened WS_EX_LAYERED or toolwindow returning pure black from PrintWindow: skip it
        Assert.True(OverlayFilterPolicy.ShouldSkipBlackPrintWindowCapture(
            blackOverlay: false, clickThroughOrOverlay: false, requiresAlpha: true, isFloatingTool: false));
        Assert.True(OverlayFilterPolicy.ShouldSkipBlackPrintWindowCapture(
            blackOverlay: false, clickThroughOrOverlay: false, requiresAlpha: false, isFloatingTool: true));
    }

    [Fact]
    public void IsBlackGpuOverlayWindow_ProtectsLargeLayeredApps_WhileSkippingFloatingBallsAndOverlays()
    {
        // Full-sized WS_EX_LAYERED modern app (WPS / Electron / Feishu / Chrome / WeChat) is NOT a floating ball
        Assert.False(OverlayFilterPolicy.IsBlackGpuOverlayWindow(
            exStyle: OverlayFilterPolicy.WsExLayered, width: 1280, height: 800, isKnownCaptureOverlay: false));

        // Small WS_EX_LAYERED floating ball / speed widget IS skipped when pure black
        Assert.True(OverlayFilterPolicy.IsBlackGpuOverlayWindow(
            exStyle: OverlayFilterPolicy.WsExLayered, width: 88, height: 88, isKnownCaptureOverlay: false));

        // ToolWindow / NoActivate / Click-through / Known overlay (Thunder/NVIDIA/ToDesk) IS skipped
        Assert.True(OverlayFilterPolicy.IsBlackGpuOverlayWindow(
            exStyle: OverlayFilterPolicy.WsExToolWindow, width: 1200, height: 800, isKnownCaptureOverlay: false));
        Assert.True(OverlayFilterPolicy.IsBlackGpuOverlayWindow(
            exStyle: OverlayFilterPolicy.WsExTransparent, width: 1920, height: 1080, isKnownCaptureOverlay: false));
        Assert.True(OverlayFilterPolicy.IsBlackGpuOverlayWindow(
            exStyle: 0, width: 1920, height: 1080, isKnownCaptureOverlay: true));
    }

    [Fact]
    public void ShouldOccludeOnCaptureFailure_BlocksPenetrationForSolidApps_AllowsOverlaysAndWatermarks()
    {
        // Solid foreground app (WPS / Electron / Edge / Elevated Admin / WinUI) MUST occlude lower layers (Excel)
        Assert.True(OverlayFilterPolicy.ShouldOccludeOnCaptureFailure(
            exStyle: OverlayFilterPolicy.WsExLayered, className: "Chrome_WidgetWin_1",
            width: 1200, height: 800, isKnownCaptureOverlay: false, blackOverlay: false, isLayeredAlphaTransparent: false));
        Assert.True(OverlayFilterPolicy.ShouldOccludeOnCaptureFailure(
            exStyle: OverlayFilterPolicy.WsExNoRedirectionBitmap, className: "WinUIDesktopWin32WindowClass",
            width: 1024, height: 700, isKnownCaptureOverlay: false, blackOverlay: false, isLayeredAlphaTransparent: false));
        Assert.True(OverlayFilterPolicy.ShouldOccludeOnCaptureFailure(
            exStyle: 0, className: "ApplicationFrameWindow",
            width: 900, height: 600, isKnownCaptureOverlay: false, blackOverlay: false, isLayeredAlphaTransparent: false));

        // Activate Windows watermark / click-through / toolwindow / no-activate / floating ball MUST pass through
        Assert.False(OverlayFilterPolicy.ShouldOccludeOnCaptureFailure(
            exStyle: OverlayFilterPolicy.WsExTransparent | OverlayFilterPolicy.WsExToolWindow | OverlayFilterPolicy.WsExNoActivate,
            className: "Watermark", width: 400, height: 120, isKnownCaptureOverlay: false, blackOverlay: false, isLayeredAlphaTransparent: false));
        Assert.False(OverlayFilterPolicy.ShouldOccludeOnCaptureFailure(
            exStyle: OverlayFilterPolicy.WsExLayered, className: "FloatingBall",
            width: 96, height: 96, isKnownCaptureOverlay: false, blackOverlay: false, isLayeredAlphaTransparent: false));
        Assert.False(OverlayFilterPolicy.ShouldOccludeOnCaptureFailure(
            exStyle: OverlayFilterPolicy.WsExLayered, className: "SemiTransparentApp",
            width: 800, height: 600, isKnownCaptureOverlay: false, blackOverlay: false, isLayeredAlphaTransparent: true));
        Assert.False(OverlayFilterPolicy.ShouldOccludeOnCaptureFailure(
            exStyle: 0, className: "SysShadow",
            width: 800, height: 600, isKnownCaptureOverlay: false, blackOverlay: false, isLayeredAlphaTransparent: false));
        Assert.False(OverlayFilterPolicy.ShouldOccludeOnCaptureFailure(
            exStyle: 0, className: "ThunderWnd",
            width: 800, height: 600, isKnownCaptureOverlay: true, blackOverlay: false, isLayeredAlphaTransparent: false));
    }

    [Fact]
    public void KnownCaptureOverlayProcess_ProtectsLargeMainRemoteAndDownloadWindows_SkipsFloatingBalls()
    {
        // Full-sized Sunlogin / ToDesk / Thunder main windows are real opaque apps, NOT transparent overlays
        Assert.False(OverlayFilterPolicy.IsKnownCaptureOverlayProcess("SunloginClient", exStyle: 0, includeOtherTools: true, width: 1440, height: 900));
        Assert.False(OverlayFilterPolicy.IsKnownCaptureOverlayProcess("AweSun", exStyle: 0, includeOtherTools: true, width: 1280, height: 720));
        Assert.False(OverlayFilterPolicy.IsKnownCaptureOverlayProcess("ToDesk", exStyle: 0, includeOtherTools: true, width: 1280, height: 720));
        Assert.False(OverlayFilterPolicy.IsKnownCaptureOverlayProcess("Thunder", exStyle: 0, includeOtherTools: true, width: 1024, height: 680));

        // Small floating balls or tool/no-activate/transparent overlays of those same processes ARE skipped
        Assert.True(OverlayFilterPolicy.IsKnownCaptureOverlayProcess("SunloginClient", exStyle: OverlayFilterPolicy.WsExLayered, includeOtherTools: true, width: 64, height: 140));
        Assert.True(OverlayFilterPolicy.IsKnownCaptureOverlayProcess("SunloginClient", exStyle: OverlayFilterPolicy.WsExToolWindow, includeOtherTools: true, width: 1200, height: 800));
        Assert.True(OverlayFilterPolicy.IsKnownCaptureOverlayProcess("Thunder", exStyle: OverlayFilterPolicy.WsExLayered, includeOtherTools: true, width: 88, height: 88));
        Assert.True(OverlayFilterPolicy.IsKnownCaptureOverlayProcess("NVIDIA Overlay", exStyle: 0, includeOtherTools: true, width: 1920, height: 1080));
    }

    [Fact]
    public void ShouldForceOpaqueWgcComposition_OnlyTargetsSolidNonLayeredApps()
    {
        // Ordinary Electron / Chromium / Qt / Win32 solid windows
        Assert.True(OverlayFilterPolicy.ShouldForceOpaqueWgcComposition(
            exStyle: 0, className: "Chrome_WidgetWin_1", width: 1440, height: 900,
            isKnownCaptureOverlay: false, isLayeredAlphaTransparent: false));

        // Layered / NoRedirection / WinUI / Tool / Transparent / Overlay windows keep normal alpha rules
        Assert.False(OverlayFilterPolicy.ShouldForceOpaqueWgcComposition(
            exStyle: OverlayFilterPolicy.WsExLayered, className: "Chrome_WidgetWin_1", width: 1440, height: 900,
            isKnownCaptureOverlay: false, isLayeredAlphaTransparent: false));
        Assert.False(OverlayFilterPolicy.ShouldForceOpaqueWgcComposition(
            exStyle: OverlayFilterPolicy.WsExNoRedirectionBitmap, className: "WinUIDesktopWin32WindowClass", width: 1000, height: 700,
            isKnownCaptureOverlay: false, isLayeredAlphaTransparent: false));
        Assert.False(OverlayFilterPolicy.ShouldForceOpaqueWgcComposition(
            exStyle: OverlayFilterPolicy.WsExToolWindow, className: "Chrome_WidgetWin_1", width: 1000, height: 700,
            isKnownCaptureOverlay: false, isLayeredAlphaTransparent: false));
        Assert.False(OverlayFilterPolicy.ShouldForceOpaqueWgcComposition(
            exStyle: 0, className: "Chrome_WidgetWin_1", width: 1000, height: 700,
            isKnownCaptureOverlay: true, isLayeredAlphaTransparent: false));
    }

    [Fact]
    public void InspectSolidWindowWgcAlpha_DistinguishesEmptyGpuSurface_ZeroAlphaColor_AndRoundedCorners()
    {
        const int w = 64, h = 64;
        // 1. All-zero (0,0,0,0) uninitialized WGC frame -> empty transparent interior (must occlude)
        var emptyBuf = new byte[w * h * 4];
        var rEmpty = OverlayFilterPolicy.InspectSolidWindowWgcAlpha(emptyBuf, w, h, emptyBuf.Length);
        Assert.True(rEmpty.IsEmptyTransparentInterior);

        // 2. Real dark/light RGB with A=0 (Electron/Skia backbuffer quirk) -> force opaque
        var zeroAlphaColor = new byte[w * h * 4];
        for (int i = 0; i < zeroAlphaColor.Length; i += 4)
        {
            zeroAlphaColor[i] = 24; zeroAlphaColor[i + 1] = 24; zeroAlphaColor[i + 2] = 24; zeroAlphaColor[i + 3] = 0;
        }
        var rColor = OverlayFilterPolicy.InspectSolidWindowWgcAlpha(zeroAlphaColor, w, h, zeroAlphaColor.Length);
        Assert.False(rColor.IsEmptyTransparentInterior);
        Assert.True(rColor.HasNonOpaqueInteriorColor);

        // 3. Solid opaque interior (A=255) with transparent 8px outer corners -> preserve rounded corners
        var roundedCorners = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++)
            {
                bool corner = (x < 8 && y < 8) || (x >= w - 8 && y < 8) || (x < 8 && y >= h - 8) || (x >= w - 8 && y >= h - 8);
                int idx = (y * w + x) * 4;
                roundedCorners[idx] = 240; roundedCorners[idx + 1] = 240; roundedCorners[idx + 2] = 240;
                roundedCorners[idx + 3] = corner ? (byte)0 : (byte)255;
            }
        var rCorners = OverlayFilterPolicy.InspectSolidWindowWgcAlpha(roundedCorners, w, h, roundedCorners.Length);
        Assert.False(rCorners.IsEmptyTransparentInterior);
        Assert.False(rCorners.HasNonOpaqueInteriorColor);
    }

    [Fact]
    public void ShouldSkipBeforeCapture_SkipsNvidiaCefOverlayShadowsAndClickThroughKnownOverlays()
    {
        // NVIDIA Overlay (CEF-OSC-WIDGET) and shadow windows must be skipped BEFORE creating a WGC session
        Assert.True(OverlayFilterPolicy.IsTransparentOverlayClass("CEF-OSC-WIDGET"));
        Assert.True(OverlayFilterPolicy.IsTransparentOverlayClass("cef-osc-widget"));
        Assert.True(OverlayFilterPolicy.IsTransparentOverlayClass("AMDDVROverlay"));
        Assert.True(OverlayFilterPolicy.IsTransparentOverlayClass("RTSSOSD"));
        Assert.True(OverlayFilterPolicy.IsTransparentOverlayClass("YouPanHungryKoi3DOverlay"));
        Assert.False(OverlayFilterPolicy.IsTransparentOverlayClass("Chrome_WidgetWin_1"));

        Assert.True(OverlayFilterPolicy.ShouldSkipBeforeCapture(exStyle: 0, className: "CEF-OSC-WIDGET", isKnownCaptureOverlay: false));
        Assert.True(OverlayFilterPolicy.ShouldSkipBeforeCapture(exStyle: 0, className: "YouPanHungryKoi3DOverlay", isKnownCaptureOverlay: false));
        Assert.True(OverlayFilterPolicy.ShouldSkipBeforeCapture(exStyle: 0, className: "SysShadow", isKnownCaptureOverlay: false));
        Assert.True(OverlayFilterPolicy.ShouldSkipBeforeCapture(
            exStyle: OverlayFilterPolicy.WsExTransparent | OverlayFilterPolicy.WsExLayered,
            className: "Chrome_WidgetWin_1",
            isKnownCaptureOverlay: true));

        // Real foreground apps (including Electron/Antigravity) and visible non-click-through windows must NOT be skipped
        Assert.False(OverlayFilterPolicy.ShouldSkipBeforeCapture(exStyle: 0, className: "Chrome_WidgetWin_1", isKnownCaptureOverlay: false));
        Assert.False(OverlayFilterPolicy.ShouldSkipBeforeCapture(
            exStyle: OverlayFilterPolicy.WsExLayered | OverlayFilterPolicy.WsExToolWindow,
            className: "ThunderFloatingBall",
            isKnownCaptureOverlay: true));
    }

    [Fact]
    public void HasTransparentCapturePixels_VectorizedScanHandlesAllAlignmentsAndSingleTransparentPixel()
    {
        // Test odd pixel count (17 pixels = 68 bytes: 8 ulongs + 1 trailing pixel)
        var buf = new byte[17 * 4];
        for (int p = 0; p < 17; p++)
        {
            buf[p * 4 + 0] = (byte)(p * 7);
            buf[p * 4 + 1] = (byte)(p * 11);
            buf[p * 4 + 2] = (byte)(p * 13);
            buf[p * 4 + 3] = 255;
        }
        Assert.False(OverlayFilterPolicy.HasTransparentCapturePixels(buf, buf.Length));

        // Flip every single pixel position (both 64-bit word lanes and trailing odd pixel) to alpha < 255
        for (int p = 0; p < 17; p++)
        {
            buf[p * 4 + 3] = 254;
            Assert.True(OverlayFilterPolicy.HasTransparentCapturePixels(buf, buf.Length));
            buf[p * 4 + 3] = 255;
        }
    }
}
