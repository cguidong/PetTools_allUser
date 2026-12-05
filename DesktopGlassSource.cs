using System;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace OffWorkWidget.WinUI;

// Captures only underlying windows. The widget remains visible to screenshots.
internal sealed partial class DesktopGlassSource : IDisposable
{
    readonly IntPtr handle;
    readonly Grid surface;
    // The parent composition clip supplies the single antialiased outer contour.
    readonly Border image = new Border { IsHitTestVisible = false };
    long nextOverlayCheck;
    IGlassPresenter? presenter;
    readonly DispatcherQueueTimer timer;
    readonly DispatcherQueue dispatcher;
    bool visualDrag, followMovingHost, preparingWindowMove, retainedVisualBounds;
    bool auxWindowDragging;
    IntPtr auxDraggedHwnd;
    Win32Rect visualBounds;
    bool hasDirectDragPos;
    int directDragX, directDragY, directDragW, directDragH;
    int uploadedVersion;
    bool uploadedIsFullAtlas;
    int stagedVersion;
    bool stagedIsFullAtlas;
    int atlasPassId;
    int lastAppearanceAtlasVersion;
    int motionX, motionY, motionDirectionX, motionDirectionY;
    int displayedWidth, displayedHeight;
    IntPtr renderWindowHandle;
    byte[]? spareScenePixels, sceneScratchPixels, directMetricsBuffer;
    long lastSourceAvailabilityCheck, lastUnavailableCheckAt, fastDragHoldUntil;
    bool fastDragLatched;
    uint cachedDpi = 96;
    internal Action? BeforeRender;
    internal Func<bool>? NeedsAnimation;
    bool rendering;
    internal bool IsRendering => rendering;
    internal void WakeRendering()
    {
        if (rendering || paused || disposed || !IsActive) return;
        CompositionTarget.Rendering += OnRendering;
        rendering = true;
    }
    void RestRendering()
    {
        if (!rendering) return;
        CompositionTarget.Rendering -= OnRendering;
        rendering = false;
        SyncWin10TimerPrecision(false);
    }
    bool disposed, frozen, inFlight, paused, layoutProbeInFlight;
    WindowBackdropCapture.Frame? atlas;
    int atlasX, atlasY, atlasVersion, displayedVersion, displayedX = int.MinValue, displayedY;
    AnalysisRegions analysisRegions = AnalysisRegions.Empty;
    Metrics metrics = Metrics.None;
    long lastCaptureAt, lastPassStart;
    long lastCaptureStamp, lastPassStamp;
    long captureStartedAt, blockingCooldownUntil;
    long blockingCooldown = BlockingCooldownMilliseconds;
    long lastMetricsAt, lastPublishAt, lastStallLogAt;
    int captureGeneration, pendingStreak, activeCaptureWorkers;
    int hardwareReprobeFailures;
    bool usingOcclusionFallback;
    long glassModeCandidateSince = -1;
    long glassModeCandidateSnapshot;
    bool glassRestoreConfirmed;

    const int GlassModeProbeInterval = 20;
    const int GlassEnterStableMilliseconds = 18;
    const int GlassRestoreStableMilliseconds = 24;
    bool GlassModeConfirmationPending => glassModeCandidateSince >= 0 && !glassRestoreConfirmed;
    int IdleWindowCaptureInterval(bool live) => GlassModeConfirmationPending ? GlassModeProbeInterval
        : usingOcclusionFallback || !live ? CaptureInterval : LiveIdleInterval;
    long pendingSince;
    string? pendingReason;
    bool pendingHoldLogged;
    bool pendingFillLogged;
    // A pending window must not freeze the whole glass for seconds. After this
    // grace period the capture fills the missing area from lower layers instead.
    const int PendingFillAfterMilliseconds = 150;
    const int DragPendingFillAfterMilliseconds = 36;
    // A pass blocked longer than this is treated as stuck and replaced.
    const int StuckCaptureMilliseconds = 1500;
    const int BlockingCooldownMilliseconds = 30000;
    const int MetricsRefreshMilliseconds = 200;
    const int DragMetricsRefreshMilliseconds = 66;
    const int HardwareReprobeCooldownMilliseconds = 15000;
    long presenterDegradedAt;
    DateTime lastCaptureCompletedUtc;
    long lastRenderAt, lastRenderingTick;
    long lastLayoutProbe, backgroundMotionUntil, backgroundLayoutUntil;
    ulong layoutStamp;
    long contentRevision;
    ulong capturedLayoutStamp;
    long capturedContentRevision;
    bool hasCapturedSceneStamp;
    bool hasLayoutStamp;
    int backgroundFrameKick, backgroundFrameWanted;
    long lastSceneProbeAt;
    long layoutBurstUntil;
    long lastRefreshProbe;
    ulong lastSceneProbeLayout;
    const int MovingLayoutProbeInterval = 32;
    const int LayoutBurstMilliseconds = 180;
    const int CaptureMargin = 256;
    const int CaptureInterval = 50;
    const int LiveIdleInterval = 250;
    const int BackgroundMotionHoldMs = 360;
    const int StateChangeMotionHoldMs = 650;
    const int IdleLayoutProbeInterval = 450;
    // Motion sampling follows the monitor's exact refresh rate (1-360Hz).
    int motionInterval = 16;
    double exactFramePeriodMs = 16.667;
    double PacedMotionIntervalMs => Math.Max(2.0, exactFramePeriodMs * 0.80);
    static double ElapsedMsSince(long stamp) => stamp == 0 ? 1e9 : (Stopwatch.GetTimestamp() - stamp) * 1000.0 / Stopwatch.Frequency;
    const int MovingCaptureMargin = GlassDragPrefetchPolicy.DefaultMovingMarginPx;
    const int FastDragSpeed = 1400;
    const int Win10DxgiMovingMargin = GlassDragPrefetchPolicy.DxgiWin10MovingMarginPx;
    bool win10HighResTimerActive;
    int remoteCheckInFlight;

    void SyncWin10TimerPrecision(bool wantHighRes)
    {
        // Scope 1ms OS timer resolution during active drag/motion on BOTH Win10 and Win11 so
        // Win11 WGC Task.Delay(8/16) is not quantized to 15.625-31.25ms on 60-200Hz displays.
        if (wantHighRes == win10HighResTimerActive) return;
        win10HighResTimerActive = wantHighRes;
        if (wantHighRes) timeBeginPeriod(1);
        else timeEndPeriod(1);
    }
    // A window moving under the stationary widget is latency-sensitive; sample
    // at the display cadence for a short burst instead of the idle 100 ms cadence.
    int BackgroundMotionInterval => motionInterval;
    double dragSpeed;
    double dragVelXPx, dragVelYPx;
    long dragSampleAt;
    IntPtr lastDragMonitor;
    int dragSampleX, dragSampleY;
    int windowMotionDirty;
    Win32Rect motionBounds;
    WinEventProc? windowEventProc;
    readonly IntPtr[] windowEventHooks = new IntPtr[5];
    // High-resolution monotonic time without requesting a global timer period.
    static long MotionClock => (long)(Stopwatch.GetTimestamp() * (1000.0 / Stopwatch.Frequency));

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

    // Query the actual monitor hosting this window (plus DWM composition timing) so 1-360Hz
    // multi-monitor, RDP, and VM setups match their true cadence without hitting the Win32
    // dmDisplayFrequency == 1 sentinel bug.
    int DisplayRefreshInterval()
    {
        int win32Hz = 0;
        try
        {
            IntPtr mon = MonitorFromWindow(handle, 2 /* MONITOR_DEFAULTTONEAREST */);
            if (mon != IntPtr.Zero)
            {
                var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
                if (GetMonitorInfoW(mon, ref info) && !string.IsNullOrEmpty(info.DeviceName))
                {
                    var dm = new DevMode { Size = (short)Marshal.SizeOf<DevMode>() };
                    if (EnumDisplaySettingsW(info.DeviceName, -1 /* ENUM_CURRENT_SETTINGS */, ref dm) && dm.DisplayFrequency >= 2)
                        win32Hz = dm.DisplayFrequency;
                }
            }
        }
        catch { }
        if (win32Hz < 2 || win32Hz > 500)
        {
            IntPtr dc = GetDC(IntPtr.Zero);
            try { int dcHz = dc == IntPtr.Zero ? 0 : GetDeviceCaps(dc, 116 /* VREFRESH */); if (dcHz >= 2) win32Hz = dcHz; }
            finally { if (dc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, dc); }
        }
        double dwmHz = 0;
        try
        {
            var timing = new DwmTimingInfo { cbSize = (uint)Marshal.SizeOf<DwmTimingInfo>() };
            if (DwmGetCompositionTimingInfo(IntPtr.Zero, ref timing) == 0 &&
                timing.rateCompose.uiDenominator > 0 && timing.rateCompose.uiNumerator > 0)
            {
                double rate = (double)timing.rateCompose.uiNumerator / timing.rateCompose.uiDenominator;
                if (double.IsFinite(rate) && rate >= 2.0 && rate <= 500.0)
                    dwmHz = rate;
            }
        }
        catch { }

        // Prefer per-monitor Win32 Hz on multi-monitor mixed-Hz setups when valid; fall back to DWM exact Hz on RDP/VM.
        double resolvedHz = win32Hz >= 2
            ? EffectFrameRatePolicy.NormalizeDisplayRefreshHz(win32Hz, 0)
            : EffectFrameRatePolicy.NormalizeDisplayRefreshHz(0, dwmHz);
        // If monitor Hz matches DWM's integer rate (e.g. 59.94 vs 60, 143.98 vs 144), adopt DWM's exact fractional rate.
        if (win32Hz >= 2 && dwmHz >= 2.0 && Math.Abs(dwmHz - win32Hz) <= 1.5)
            resolvedHz = dwmHz;

        ExactDisplayRefreshHz = resolvedHz;
        DisplayRefreshHz = Math.Clamp((int)Math.Round(resolvedHz), 2, 360);
        exactFramePeriodMs = 1000.0 / resolvedHz;
        return Math.Clamp((int)Math.Floor(exactFramePeriodMs), 3, 100);
    }

    internal int DisplayRefreshHz { get; private set; } = 60;
    internal double ExactDisplayRefreshHz { get; private set; } = 60.0;

    void RefreshDisplayMetrics()
    {
        motionInterval = DisplayRefreshInterval();
        CompositorWindowCapture.TargetFrameIntervalMs = motionInterval;
        uint dpi = GetDpiForWindow(handle);
        if (dpi >= 96) cachedDpi = dpi;
    }
    internal string? LastError { get; private set; }
    internal Action? FrameUpdated;
    internal Action? MetricsUpdated;
    internal Action? GpuDeviceRecovered;
    internal bool IsActive { get; private set; }
    internal bool IsBackgroundMoving => MotionClock < backgroundMotionUntil;
    internal bool DragPending { get; set; }
    internal bool UploadedAtlasThisFrame { get; private set; }
    internal void NotifyDpiChanged() => RefreshDisplayMetrics();

    bool TryReupgradeHardwarePresenter()
    {
        if (disposed || presenter is not WriteableBitmapGlassPresenter oldFallback) return false;
        var upgraded = CompositionSwapChainPresenter.TryCreate(image);
        if (upgraded == null)
        {
            hardwareReprobeFailures++;
            presenterDegradedAt = MotionClock;
            return false;
        }
        oldFallback.Dispose();
        upgraded.DeviceLostDetected += OnPresenterDeviceLost;
        presenter = upgraded;
        presenterDegradedAt = 0;
        hardwareReprobeFailures = 0;
        uploadedVersion = 0;
        stagedVersion = 0;
        displayedX = int.MinValue;
        hasCapturedSceneStamp = false;
        SynchronizeGeometry();
        try { App.RecordEvent("glass-presenter-reupgraded=d3d11-composition-surface"); } catch { }
        return true;
    }

    internal void NotifyDisplayOrGpuReset()
    {
        ResetGlassModeConfirmation();
        if (disposed) return;
        hardwareReprobeFailures = 0;
        RefreshDisplayMetrics();
        if (presenter is CompositionSwapChainPresenter swapPresenter)
            swapPresenter.MarkDeviceLostForDisplayReset();
        else if (presenter is WriteableBitmapGlassPresenter)
            TryReupgradeHardwarePresenter();
        uploadedVersion = 0;
        stagedVersion = 0;
        displayedX = int.MinValue;
        hasCapturedSceneStamp = false;
        if (IsActive && !paused && !frozen)
        {
            WakeRendering();
            RequestFrame();
        }
    }

    void OnPresenterDeviceLost()
    {
        if (disposed) return;
        dispatcher.TryEnqueue(DispatcherQueuePriority.High, () =>
        {
            if (disposed) return;
            uploadedVersion = 0;
            stagedVersion = 0;
            displayedX = int.MinValue;
            hasCapturedSceneStamp = false;
            GpuDeviceRecovered?.Invoke();
            if (IsActive && !paused && !frozen)
            {
                WakeRendering();
                RequestFrame();
            }
        });
    }
    internal double Luminance => Volatile.Read(ref metrics).Luminance;
    internal double TextLuminance => Volatile.Read(ref metrics).TextLuminance;
    internal double? TextRegionLuminance => Volatile.Read(ref metrics).TextRegionLuminance;
    internal bool? StatsDark => Volatile.Read(ref metrics).StatsDark;
    internal bool IsReady => IsActive && presenter?.HasPublishedSurface == true && LastError == null;
    internal bool IsRecovering => IsActive && LastError == null && FrameCount > 0 &&
        presenter is CompositionSwapChainPresenter { HasPublishedSurface: false, IsPermanentlyFailed: false };
    internal bool IsUsingOcclusionFallback => usingOcclusionFallback;
    internal void SetCaptureVisualHidden(bool hidden)
    {
        double targetOpacity = hidden ? 0.0 : 1.0;
        if (Math.Abs(image.Opacity - targetOpacity) > 0.001)
            image.Opacity = targetOpacity;
    }
    internal int FrameCount { get; private set; }
    internal int CapturedWindows { get; private set; }

    sealed class AnalysisRegions
    {
        internal static readonly AnalysisRegions Empty = new(0, 0, 0, 0, 0, 0, 0, 0);
        internal readonly int TextX, TextY, TextW, TextH, StatsX, StatsY, StatsW, StatsH;
        internal AnalysisRegions(int textX, int textY, int textW, int textH,
            int statsX, int statsY, int statsW, int statsH)
        {
            TextX = textX; TextY = textY; TextW = textW; TextH = textH;
            StatsX = statsX; StatsY = statsY; StatsW = statsW; StatsH = statsH;
        }
        internal bool HasText => TextW > 0 && TextH > 0;
        internal bool HasStats => StatsW > 0 && StatsH > 0;
    }

    sealed class Metrics
    {
        internal static readonly Metrics None = new(.5, .5, null, null);
        internal readonly double Luminance;
        internal readonly double TextLuminance;
        internal readonly double? TextRegionLuminance;
        internal readonly bool? StatsDark;
        internal Metrics(double luminance, double textLuminance, double? textRegionLuminance, bool? statsDark)
        { Luminance = luminance; TextLuminance = textLuminance; TextRegionLuminance = textRegionLuminance; StatsDark = statsDark; }
        internal bool Differs(Metrics other) =>
            Math.Abs(Luminance - other.Luminance) > .001 ||
            Math.Abs(TextLuminance - other.TextLuminance) > .001 ||
            NullableDiff(TextRegionLuminance, other.TextRegionLuminance) ||
            StatsDark != other.StatsDark;
        static bool NullableDiff(double? left, double? right) =>
            left.HasValue != right.HasValue || (left is double a && right is double b && Math.Abs(a - b) > .001);
    }

    internal void SetAnalysisRegions(int textX, int textY, int textW, int textH,
        int statsX, int statsY, int statsW, int statsH)
        => Volatile.Write(ref analysisRegions, new AnalysisRegions(textX, textY, textW, textH, statsX, statsY, statsW, statsH));

    internal void FreezeForPreview() { frozen = true; timer.Stop(); }

    int pauseEpoch;
    int win10BlackBoxRetryCount;

    internal void Pause()
    {
        if (paused) return;
        paused = true;
        int myEpoch = Interlocked.Increment(ref pauseEpoch);
        Interlocked.Increment(ref captureGeneration);
        inFlight = false;
        pendingSince = 0;
        pendingReason = null;
        pendingHoldLogged = false;
        pendingFillLogged = false;
        pendingStreak = 0;
        ResetGlassModeConfirmation();
        SyncWin10TimerPrecision(false);
        timer.Stop();
        RestRendering();
        CompositorWindowCapture.HostMoving = false;
        CompositorWindowCapture.ReleaseAll();
        // Offload DXGI/GDI teardown off the UI thread so Pause() never blocks on worker capture locks,
        // guarded by pauseEpoch so a quick Resume() is never torn down by a stale Pause() task.
        _ = Task.Run(() =>
        {
            if (Volatile.Read(ref pauseEpoch) != myEpoch) return;
            try { ScreenCaptureExperiment.Release(); } catch { }
        });
        stagedVersion = 0;
        uploadedVersion = 0;
        presenter?.TrimBuffers();
    }

    internal void Resume()
    {
        if (disposed || frozen || !IsActive || !paused) return;
        Interlocked.Increment(ref pauseEpoch);
        paused = false;
        lastPublishAt = MotionClock;
        pendingSince = 0;
        pendingReason = null;
        pendingHoldLogged = false;
        pendingFillLogged = false;
        pendingStreak = 0;
        hasCapturedSceneStamp = false;
        ReapplyCaptureAffinity(forceCycle: true);
        WakeRendering();
        timer.Start();
        RequestFrame();
    }

    internal void ApplyAllowScreenCapture(bool allow)
    {
        if (ScreenCaptureExperiment.UserAllowScreenCapture == allow) return;
        ScreenCaptureExperiment.UserAllowScreenCapture = allow;
        if (disposed || handle == IntPtr.Zero) return;
        lock (ScreenCaptureExperiment.RemoteGate)
        {
            if (allow)
            {
                ScreenCaptureExperiment.RemoteEnabled = false;
                ScreenCaptureExperiment.AffinityReady = false;
                SetWindowDisplayAffinity(handle, 0);
                SyncWin10TimerPrecision(false);
            }
        }
        if (allow)
        {
            _ = Task.Run(() => { try { ScreenCaptureExperiment.Release(); } catch { } });
        }
        else
        {
            ReapplyCaptureAffinity(forceCycle: false);
        }
        hasCapturedSceneStamp = false;
        if (IsActive && !paused && !inFlight) Capture();
    }

    internal void ReapplyCaptureAffinity(bool forceCycle = false)
    {
        if (disposed || handle == IntPtr.Zero) return;
        lock (ScreenCaptureExperiment.RemoteGate)
        {
            if (ScreenCaptureExperiment.Enabled)
            {
                if (forceCycle) SetWindowDisplayAffinity(handle, 0);
                bool ok = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) &&
                    SetWindowDisplayAffinity(handle, 0x11);
                ScreenCaptureExperiment.AffinityReady = ok;
                if (forceCycle) ScreenCaptureExperiment.InvalidateCache();
                if (!ok)
                {
                    SetWindowDisplayAffinity(handle, 0);
                    ScreenCaptureExperiment.Win10RemoteVisible = true;
                    try { App.RecordEvent("win10-affinity-fallback"); } catch { }
                }
            }
            else if (ScreenCaptureExperiment.RemoteEnabled)
            {
                if (forceCycle) SetWindowDisplayAffinity(handle, 0);
                SetWindowDisplayAffinity(handle, 0x11);
            }
            else
            {
                SetWindowDisplayAffinity(handle, 0);
            }
        }
    }

    internal bool HandleWin10BlackBoxCutout()
    {
        if (disposed || !ScreenCaptureExperiment.Enabled) return false;
        if (win10BlackBoxRetryCount == 0)
        {
            win10BlackBoxRetryCount = 1;
            try { App.RecordEvent("win10-blackbox-detected retry-affinity"); } catch { }
            ReapplyCaptureAffinity(forceCycle: true);
            hasCapturedSceneStamp = false;
            // Give DWM ~50ms (2-3 VSyncs) to commit refreshed WDA_EXCLUDEFROMCAPTURE before re-sampling.
            _ = Task.Delay(50).ContinueWith(_ =>
            {
                if (disposed || paused || !IsActive) return;
                dispatcher.TryEnqueue(() =>
                {
                    if (!disposed && !paused && IsActive) RequestFrame();
                });
            });
            return false;
        }
        lock (ScreenCaptureExperiment.RemoteGate)
        {
            ScreenCaptureExperiment.Win10BlackBoxDetected = true;
            ScreenCaptureExperiment.AffinityReady = false;
            SetWindowDisplayAffinity(handle, 0);
            SyncWin10TimerPrecision(false);
        }
        _ = Task.Run(() => { try { ScreenCaptureExperiment.Release(); } catch { } });
        try { App.RecordEvent("win10-blackbox-cutout-fallback"); } catch { }
        hasCapturedSceneStamp = false;
        LastError = null;
        return true;
    }

    internal DesktopGlassSource(Window window, Grid surface, Border card)
    {
        handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
        this.surface = surface;
        // The opt-in experiment excludes the widget from screen capture. Normal runs remain visible.
        if (ScreenCaptureExperiment.PreferScreenCapture && !ScreenCaptureExperiment.ForceTest && !ScreenCaptureExperiment.Win10BlackBoxDetected)
            // Start with per-window capture until the background probe resolves the remote session.
            ScreenCaptureExperiment.Win10RemoteVisible = true;
        if (ScreenCaptureExperiment.Enabled)
        {
            ScreenCaptureExperiment.AffinityReady = OperatingSystem.IsWindowsVersionAtLeast(10, 0, 19041) &&
                SetWindowDisplayAffinity(handle, 0x11);
            if (GlassProfile.Enabled) GlassProfile.Event("screen-capture-test affinity=" + ScreenCaptureExperiment.AffinityReady);
            if (!ScreenCaptureExperiment.AffinityReady)
            {
                // Automatically degrade to per-window sampling instead of leaving a permanently black glass backdrop.
                ScreenCaptureExperiment.Win10RemoteVisible = true;
                try { App.RecordEvent("win10-affinity-fallback"); } catch { }
            }
        }
        else SetWindowDisplayAffinity(handle, 0);
        dispatcher = window.DispatcherQueue;
        timer = dispatcher.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(CaptureInterval);
        timer.Tick += (_, __) =>
        {
            // Rendering samples every drag frame. Keep the timer as a fallback
            // if rendering stops, instead of running a second drag capture loop.
            int minimumInterval = followMovingHost && rendering ? CaptureInterval : motionInterval;
            if (MotionClock - lastPassStart >= minimumInterval) RequestFrame();
        };
        card.Loaded += (_, __) => Start();
        if (card.IsLoaded) Start();
    }

    IntPtr autoDxgiWindow;
    long nextAutoDxgiPromoteAt;
    static readonly string[] RemoteOverlayClasses =
    {
        "ORAY_FLUTTER_VIEW_CONTAINER",
        "FlutterMultiWindow",
        "FLUTTER_RUNNER_WIN32_WINDOW"
    };

    internal void UpdateRemoteBackdrop(bool triggerCapture = true)
    {
        if (disposed || !IsActive || Environment.TickCount64 < nextOverlayCheck) return;
        if (ScreenCaptureExperiment.UserAllowScreenCapture || (StoreEnvironment.IsPackaged && !ScreenCaptureExperiment.ForceTest)) return;
        // On Windows 10: automatically switch to borderless visible mode while Sunlogin/ToDesk/RDP is active,
        // and switch back to ultra-fast GPU DXGI when remote control disconnects.
        // Probe off the UI thread so EnumWindows/process queries never hitch the UI message pump.
        if (ScreenCaptureExperiment.PreferScreenCapture && !ScreenCaptureExperiment.ForceTest && !ScreenCaptureExperiment.Win10BlackBoxDetected)
        {
            nextOverlayCheck = Environment.TickCount64 + 600;
            if (Interlocked.Exchange(ref remoteCheckInFlight, 1) != 0) return;
            _ = Task.Run(() =>
            {
                bool remoteNow = false;
                try { remoteNow = WindowBackdropCapture.HasActiveRemoteControlSession(); }
                catch { remoteNow = true; }
                if (!dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
                {
                    Volatile.Write(ref remoteCheckInFlight, 0);
                    if (disposed || !IsActive || !ScreenCaptureExperiment.PreferScreenCapture || ScreenCaptureExperiment.Win10BlackBoxDetected) return;
                    if (remoteNow == ScreenCaptureExperiment.Win10RemoteVisible) return;
                    lock (ScreenCaptureExperiment.RemoteGate)
                    {
                        if (remoteNow)
                        {
                            SetWindowDisplayAffinity(handle, 0);
                            ScreenCaptureExperiment.Win10RemoteVisible = true;
                            ScreenCaptureExperiment.AffinityReady = false;
                            SyncWin10TimerPrecision(false);
                        }
                        else
                        {
                            if (!SetWindowDisplayAffinity(handle, 0x11)) return;
                            ScreenCaptureExperiment.Win10RemoteVisible = false;
                            ScreenCaptureExperiment.AffinityReady = true;
                        }
                    }
                    try { App.RecordEvent("win10-remote-visible=" + remoteNow); } catch { }
                    hasCapturedSceneStamp = false;
                    if (triggerCapture && !inFlight && !paused)
                        Capture();
                })) Volatile.Write(ref remoteCheckInFlight, 0);
            });
            return;
        }
        if (ScreenCaptureExperiment.Enabled || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        nextOverlayCheck = Environment.TickCount64 + 250;
        if (!GetWindowRect(handle, out var w)) return;
        bool active = false;
        if (autoDxgiWindow != IntPtr.Zero)
        {
            if (WindowBackdropCapture.IsWindowAvailable(autoDxgiWindow) && GetWindowRect(autoDxgiWindow, out var ar) &&
                ar.Left < w.Right && w.Left < ar.Right && ar.Top < w.Bottom && w.Top < ar.Bottom)
            {
                active = true;
            }
            else
            {
                autoDxgiWindow = IntPtr.Zero;
            }
        }
        if (!active)
        foreach (string cls in RemoteOverlayClasses)
        {
            IntPtr overlay = IntPtr.Zero;
            bool requireSunloginCheck = cls.StartsWith("Flutter", StringComparison.OrdinalIgnoreCase);
            while ((overlay = FindWindowEx(IntPtr.Zero, overlay, cls, null)) != IntPtr.Zero)
            {
                if (!WindowBackdropCapture.IsWindowAvailable(overlay) || !GetWindowRect(overlay, out var r)) continue;
                if (requireSunloginCheck && !WindowBackdropCapture.IsSunloginWindow(overlay)) continue;
                if (r.Left < w.Right && w.Left < r.Right && r.Top < w.Bottom && w.Top < r.Bottom)
                {
                    active = true;
                    break;
                }
            }
            if (active) break;
        }
        if (active == ScreenCaptureExperiment.RemoteEnabled) return;
        lock (ScreenCaptureExperiment.RemoteGate)
        {
            if (!SetWindowDisplayAffinity(handle, active ? 0x11u : 0u)) return;
            ScreenCaptureExperiment.RemoteEnabled = active;
        }
        hasCapturedSceneStamp = false;
        if (triggerCapture && !inFlight) Capture();
    }

    internal void TryPromoteWin11AutoDxgi(IntPtr culpritWindow, string? reason)
    {
        if (disposed || !IsActive || StoreEnvironment.IsPackaged || ScreenCaptureExperiment.UserAllowScreenCapture ||
            ScreenCaptureExperiment.Enabled || ScreenCaptureExperiment.RemoteEnabled) return;
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        if (culpritWindow == IntPtr.Zero || culpritWindow == handle) return;
        long now = Environment.TickCount64;
        if (now < nextAutoDxgiPromoteAt) return;
        nextAutoDxgiPromoteAt = now + 500;
        if (!WindowBackdropCapture.IsWindowAvailable(culpritWindow) || !GetWindowRect(handle, out var w) || !GetWindowRect(culpritWindow, out var r)) return;
        if (!(r.Left < w.Right && w.Left < r.Right && r.Top < w.Bottom && w.Top < r.Bottom)) return;
        lock (ScreenCaptureExperiment.RemoteGate)
        {
            if (ScreenCaptureExperiment.RemoteEnabled) return;
            if (!SetWindowDisplayAffinity(handle, 0x11u)) return;
            ScreenCaptureExperiment.RemoteEnabled = true;
            autoDxgiWindow = culpritWindow;
        }
        try { App.RecordEvent("win11-auto-dxgi-promote reason=" + (reason ?? "-")); } catch { }
        hasCapturedSceneStamp = false;
        if (!inFlight && !paused) Capture();
    }

    internal void Start()
    {
        if (disposed || IsActive) return;
        RefreshDisplayMetrics();
        surface.Children.Insert(0, image);
        var swapPresenter = CompositionSwapChainPresenter.TryCreate(image);
        if (swapPresenter == null)
        {
            presenter = new WriteableBitmapGlassPresenter();
            presenter.Attach(image);
            try { App.RecordEvent("glass-presenter=writeablebitmap-fallback"); } catch { }
        }
        else
        {
            swapPresenter.DeviceLostDetected += OnPresenterDeviceLost;
            presenter = swapPresenter;
            if (GlassProfile.Enabled) GlassProfile.Event("glass-presenter=d3d11-composition-surface");
        }
        SynchronizeGeometry();
        IsActive = true;
        lastPublishAt = MotionClock;
        WakeRendering();
        StartWindowEvents();
        CompositorWindowCapture.ContentChanged += OnContentChanged;
        RequestFrame();
        timer.Start();
        if (StoreEnvironment.IsPackaged && OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000))
            _ = AuthorizeStoreBorderlessWgcAsync();
    }

    async Task AuthorizeStoreBorderlessWgcAsync()
    {
        bool allowed = await CompositorWindowCapture.RequestBorderlessAccessAsync().ConfigureAwait(false);
        WindowBackdropCapture.SetStoreBorderlessWgcAuthorized(allowed);
        try { App.RecordEvent("store-borderless-wgc=" + allowed); } catch { }
        if (allowed && !disposed)
        {
            dispatcher.TryEnqueue(() =>
            {
                if (disposed || paused || !IsActive) return;
                hasCapturedSceneStamp = false;
                RequestFrame();
            });
        }
    }

    void OnRendering(object? sender, object args)
    {
        // A remote-session or display change can invalidate composition state;
        // never let that exception escape into the XAML loop and kill the app.
        try
        {
            UploadedAtlasThisFrame = false;
            if (GlassProfile.Enabled)
            {
                GlassProfile.Pacing(lastRenderingTick == 0 ? 0 : GlassProfile.Ms(lastRenderingTick), followMovingHost,
                    paused || frozen || !IsWindowVisible(handle) || IsIconic(handle), inFlight, layoutProbeInFlight);
                lastRenderingTick = GlassProfile.Timestamp();
            }
            BeforeRender?.Invoke();
            bool needsStationaryPresent = atlas != null && !visualDrag &&
                (uploadedVersion != atlasVersion || uploadedIsFullAtlas != visualDrag || presenter?.HasPublishedSurface != true);
            if (needsStationaryPresent)
                RenderLatest();
            bool win10LiveNow = ScreenCaptureExperiment.Enabled && ScreenCaptureExperiment.IsLiveActive;
            if (!visualDrag && !preparingWindowMove && !followMovingHost && !DragPending && !win10LiveNow &&
                !inFlight && Volatile.Read(ref backgroundFrameWanted) == 0 && Volatile.Read(ref windowMotionDirty) == 0 &&
                (atlas == null || (uploadedVersion == atlasVersion && uploadedIsFullAtlas == visualDrag && presenter?.HasPublishedSurface == true)) &&
                pendingSince == 0 && !GlassModeConfirmationPending &&
                MotionClock >= backgroundMotionUntil && NeedsAnimation?.Invoke() != true)
            {
                if (atlas != null && lastAppearanceAtlasVersion != atlasVersion)
                {
                    lastAppearanceAtlasVersion = atlasVersion;
                    FrameUpdated?.Invoke();
                }
                if (!frozen)
                {
                    int restMs = ScreenCaptureExperiment.Enabled
                        ? CaptureInterval
                        : IdleWindowCaptureInterval(atlas?.LiveUpdates == true);
                    timer.Interval = TimeSpan.FromMilliseconds(restMs);
                }
                RestRendering();
                return;
            }
            // Throttle through Capture; requesting a frame every render (144 Hz)
            // was the main source of fast-drag stutter.
            if (followMovingHost || (win10LiveNow && !visualDrag)) Capture();
            else if (visualDrag && !AtlasCovers(visualBounds.Left, visualBounds.Top,
                Math.Max(1, visualBounds.Right - visualBounds.Left),
                Math.Max(1, visualBounds.Bottom - visualBounds.Top))) Capture();
            else UpdateBackgroundMotion();
            if (visualDrag) RenderLatest();
            // A stationary widget that has not published for several seconds is
            // holding a stale scene; leave a trace for the next bug report.
            long now = MotionClock;
            if (!followMovingHost && !visualDrag && now - lastPublishAt > 5000 && now - lastStallLogAt > 60000)
            {
                lastStallLogAt = now;
                try
                {
                    App.RecordEvent("glass stalled " + (now - lastPublishAt) + "ms pending=" + pendingStreak +
                        " inFlight=" + inFlight + " error=" + (LastError ?? "-"));
                }
                catch { }
            }
        }
        catch (Exception ex) { NoteFailure("render", ex); }
    }

    void MarkPending(string phase)
    {
        if (pendingSince == 0)
        {
            pendingSince = MotionClock;
            pendingReason = WindowBackdropCapture.LastPendingReason;
        }
        // Only record hold events that persist beyond a brief DirectGPU->CPU handoff (>=3 frames or >=60ms)
        // so normal 3-6ms edge transitions do not spam lifecycle.log while genuine stalls stay visible.
        if (phase == "hold")
        {
            if (!pendingHoldLogged && (pendingStreak >= 2 || MotionClock - pendingSince >= 60))
            {
                pendingHoldLogged = true;
                try { App.RecordEvent("glass pending hold reason=" + (pendingReason ?? "-")); } catch { }
            }
            return;
        }
        if (!pendingHoldLogged)
        {
            pendingHoldLogged = true;
            try { App.RecordEvent("glass pending " + phase + " reason=" + (pendingReason ?? "-")); } catch { }
        }
    }

    long lastFailureLogAt;
    void NoteFailure(string site, Exception error)    {
        long now = MotionClock;
        if (now - lastFailureLogAt < 5000) return;
        lastFailureLogAt = now;
        try { App.RecordEvent("glass-error " + site + " " + error.GetType().Name + ": " + error.Message); } catch { }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        SyncWin10TimerPrecision(false);
        _ = Task.Run(() => { try { ScreenCaptureExperiment.Release(); } catch { } });
        IsActive = false;
        timer.Stop();
        CompositionTarget.Rendering -= OnRendering;
        CompositorWindowCapture.ContentChanged -= OnContentChanged;
        for (int i = 0; i < windowEventHooks.Length; i++)
        {
            if (windowEventHooks[i] != IntPtr.Zero) UnhookWinEvent(windowEventHooks[i]);
            windowEventHooks[i] = IntPtr.Zero;
        }
        windowEventProc = null;
        Interlocked.Exchange(ref windowMotionDirty, 0);
        atlas = null;
        presenter?.Dispose();
        presenter = null;
        BeforeRender = null;
        FrameUpdated = MetricsUpdated = GpuDeviceRecovered = null;
        metrics = Metrics.None;
        spareScenePixels = sceneScratchPixels = directMetricsBuffer = null;
        surface.Children.Remove(image);
        CompositorWindowCapture.ReleaseAll();
    }

    delegate void WinEventProc(IntPtr hook, uint kind, IntPtr window, int objectId, int childId, uint thread, uint at);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module, WinEventProc callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr window, uint command);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out Win32Rect bounds);
    [StructLayout(LayoutKind.Sequential)] struct Win32Rect { internal int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct Win32Point { internal int X, Y; }
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint flags);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MonitorInfoEx { internal int Size; internal Win32Rect Monitor, Work; internal uint Flags; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] internal string DeviceName; }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfoW(IntPtr monitor, ref MonitorInfoEx info);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct DevMode
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] internal string DeviceName;
        internal short SpecVersion, DriverVersion, Size, DriverExtra;
        internal int Fields, PosX, PosY, Orientation, FixedOutput;
        internal short Color, Duplex, YResolution, TTOption, Collate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] internal string FormName;
        internal short LogPixels;
        internal int BitsPerPel, PelsWidth, PelsHeight, DisplayFlags, DisplayFrequency;
        internal int IcmMethod, IcmIntent, MediaType, DitherType, Reserved1, Reserved2, PanningWidth, PanningHeight;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool EnumDisplaySettingsW(string deviceName, int modeNum, ref DevMode devMode);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr window);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr window, IntPtr dc);
    [DllImport("gdi32.dll")] static extern int GetDeviceCaps(IntPtr dc, int index);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr window, out Win32Rect rect);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr window, ref Win32Point point);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr handle);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr handle);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr handle);
    [DllImport("user32.dll")] static extern bool SetWindowDisplayAffinity(IntPtr handle, uint affinity);

    [DllImport("winmm.dll")] static extern uint timeBeginPeriod(uint uPeriod);
    [DllImport("winmm.dll")] static extern uint timeEndPeriod(uint uPeriod);

    [StructLayout(LayoutKind.Sequential)] struct UnsignedRatio { internal uint uiNumerator, uiDenominator; }
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    struct DwmTimingInfo
    {
        internal uint cbSize, rateRefreshNum, rateRefreshDen;
        internal ulong qpcRefreshPeriod;
        internal UnsignedRatio rateCompose;
        // Exact DWM_TIMING_INFO size (Pack=1): 4 + 8 + 8 + 8 + 264 = 292 bytes.
        internal unsafe fixed byte rest[264];
    }
    [DllImport("dwmapi.dll")] static extern int DwmGetCompositionTimingInfo(IntPtr hwnd, ref DwmTimingInfo timingInfo);
}
