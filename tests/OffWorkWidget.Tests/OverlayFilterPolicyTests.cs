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
}
