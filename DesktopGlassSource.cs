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
internal sealed class DesktopGlassSource : IDisposable
{
    readonly IntPtr handle;
    readonly Grid surface;
    // The parent composition clip supplies the single antialiased outer contour.
    readonly Border image = new Border { IsHitTestVisible = false };
    long nextOverlayCheck;
    readonly ImageBrush sourceBrush = new ImageBrush { Stretch = Stretch.Fill };
    readonly MatrixTransform samplingTransform = new MatrixTransform();
    readonly DispatcherQueueTimer timer;
    readonly DispatcherQueue dispatcher;
    WriteableBitmap? bitmap, atlasBitmap;
    Stream? bitmapStream, atlasStream;
    bool visualDrag, followMovingHost, preparingWindowMove, retainedVisualBounds;
    Win32Rect visualBounds;
    int uploadedVersion;
    int motionX, motionY, motionDirectionX, motionDirectionY;
    int displayedWidth, displayedHeight;
    IntPtr renderWindowHandle;
    byte[]? spareScenePixels, sceneScratchPixels, stationaryUploadBuffer;
    long lastSourceAvailabilityCheck, lastUnavailableCheckAt, fastDragHoldUntil;
    bool fastDragLatched;
    uint cachedDpi = 96;
    internal Action? BeforeRender;
    internal Func<bool>? NeedsAnimation;
    bool rendering;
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
    long captureStartedAt, blockingCooldownUntil;
    long blockingCooldown = BlockingCooldownMilliseconds;
    long lastMetricsAt, lastPublishAt, lastStallLogAt;
    int captureGeneration, pendingStreak;
    long pendingSince;
    string? pendingReason;
    bool pendingFillLogged;
    // A pending window must not freeze the whole glass for seconds. After this
    // grace period the capture fills the missing area from lower layers instead.
    const int PendingFillAfterMilliseconds = 150;
    // A pass blocked longer than this is treated as stuck and replaced.
    const int StuckCaptureMilliseconds = 1500;
    const int BlockingCooldownMilliseconds = 30000;
    const int MetricsRefreshMilliseconds = 200;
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
    // Motion sampling follows the monitor's refresh rate; slower displays keep a
    // 17ms floor so the worker is never asked for more than the compositor shows.
    int motionInterval = 16;
    const int MovingCaptureMargin = 160;
    const int FastDragSpeed = 1400, FastMovingCaptureMargin = 240;
    const int Win10DxgiMovingMargin = 192, Win10DxgiFastMargin = 256;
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
    long dragSampleAt;
    IntPtr lastDragMonitor;
    byte[]? atlasRowPackBuffer;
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

    // Query the actual monitor hosting this window so 1-200+ Hz multi-monitor setups match their native cadence.
    int DisplayRefreshInterval()
    {
        int hz = 0;
        try
        {
            IntPtr mon = MonitorFromWindow(handle, 2 /* MONITOR_DEFAULTTONEAREST */);
            if (mon != IntPtr.Zero)
            {
                var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
                if (GetMonitorInfoW(mon, ref info) && !string.IsNullOrEmpty(info.DeviceName))
                {
                    var dm = new DevMode { Size = (short)Marshal.SizeOf<DevMode>() };
                    if (EnumDisplaySettingsW(info.DeviceName, -1 /* ENUM_CURRENT_SETTINGS */, ref dm) && dm.DisplayFrequency >= 1)
                        hz = dm.DisplayFrequency;
                }
            }
        }
        catch { }
        if (hz < 1 || hz > 500)
        {
            IntPtr dc = GetDC(IntPtr.Zero);
            try { hz = dc == IntPtr.Zero ? 60 : GetDeviceCaps(dc, 116 /* VREFRESH */); }
            finally { if (dc != IntPtr.Zero) ReleaseDC(IntPtr.Zero, dc); }
        }
        if (hz < 1 || hz > 500) hz = 60;
        // Supports 1-240 Hz cleanly: 200Hz->5ms, 165Hz->6ms, 144Hz->6ms, 120Hz->8ms, 60Hz->16ms, <=30Hz->33ms.
        return Math.Clamp((int)Math.Floor(1000.0 / hz), 4, 1000);
    }

    void RefreshDisplayMetrics()
    {
        motionInterval = DisplayRefreshInterval();
        uint dpi = GetDpiForWindow(handle);
        if (dpi >= 96) cachedDpi = dpi;
    }
    internal string? LastError { get; private set; }
    internal Action? FrameUpdated;
    internal Action? MetricsUpdated;
    internal bool IsActive { get; private set; }
    internal bool DragPending { get; set; }
    internal bool UploadedAtlasThisFrame { get; private set; }
    internal void NotifyDpiChanged() => RefreshDisplayMetrics();
    internal double Luminance => Volatile.Read(ref metrics).Luminance;
    internal double TextLuminance => Volatile.Read(ref metrics).TextLuminance;
    internal double? TextRegionLuminance => Volatile.Read(ref metrics).TextRegionLuminance;
    internal bool? StatsDark => Volatile.Read(ref metrics).StatsDark;
    internal bool IsReady => IsActive && sourceBrush.ImageSource != null && LastError == null;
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

    internal void Pause()
    {
        if (paused) return;
        paused = true;
        SyncWin10TimerPrecision(false);
        timer.Stop();
        RestRendering();
        CompositorWindowCapture.HostMoving = false;
        CompositorWindowCapture.ReleaseAll();
        ScreenCaptureExperiment.Release();
    }

    internal void Resume()
    {
        if (disposed || frozen || !IsActive || !paused) return;
        paused = false;
        WakeRendering();
        timer.Start();
        RequestFrame();
    }

    internal DesktopGlassSource(Window window, Grid surface, Border card)
    {
        handle = WinRT.Interop.WindowNative.GetWindowHandle(window);
        this.surface = surface;
        // The opt-in experiment excludes the widget from screen capture. Normal runs remain visible.
        if (ScreenCaptureExperiment.PreferScreenCapture && !ScreenCaptureExperiment.ForceTest)
            ScreenCaptureExperiment.Win10RemoteVisible = WindowBackdropCapture.HasActiveRemoteControlSession();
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

    static readonly string[] RemoteOverlayClasses = { "ORAY_FLUTTER_VIEW_CONTAINER" };

    internal void UpdateRemoteBackdrop(bool triggerCapture = true)
    {
        if (disposed || !IsActive || Environment.TickCount64 < nextOverlayCheck) return;
        // Packaged apps use per-window sampling; do not hide the widget from
        // screenshots when a remote-control overlay appears on Windows 11 either.
        if (StoreEnvironment.IsPackaged && !ScreenCaptureExperiment.ForceTest) return;
        // On Windows 10: automatically switch to borderless visible mode while Sunlogin/ToDesk/RDP is active,
        // and switch back to ultra-fast GPU DXGI when remote control disconnects.
        // Probe off the UI thread so EnumWindows/process queries never hitch the UI message pump.
        if (ScreenCaptureExperiment.PreferScreenCapture && !ScreenCaptureExperiment.ForceTest)
        {
            nextOverlayCheck = Environment.TickCount64 + 600;
            if (Interlocked.Exchange(ref remoteCheckInFlight, 1) != 0) return;
            _ = Task.Run(() =>
            {
                bool remoteNow = false;
                try { remoteNow = WindowBackdropCapture.HasActiveRemoteControlSession(); }
                catch { }
                finally { Volatile.Write(ref remoteCheckInFlight, 0); }
                if (disposed) return;
                dispatcher.TryEnqueue(DispatcherQueuePriority.Low, () =>
                {
                    if (disposed || !IsActive) return;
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
                });
            });
            return;
        }
        if (ScreenCaptureExperiment.Enabled || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return;
        nextOverlayCheck = Environment.TickCount64 + 250;
        if (!GetWindowRect(handle, out var w)) return;
        bool active = false;
        foreach (string cls in RemoteOverlayClasses)
        {
            IntPtr overlay = IntPtr.Zero;
            while ((overlay = FindWindowEx(IntPtr.Zero, overlay, cls, null)) != IntPtr.Zero)
            {
                if (!WindowBackdropCapture.IsWindowAvailable(overlay) || !GetWindowRect(overlay, out var r)) continue;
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

    internal void Start()
    {
        if (disposed || IsActive) return;
        RefreshDisplayMetrics();
        image.Background = sourceBrush;
        surface.Children.Insert(0, image);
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
            bool win10LiveNow = ScreenCaptureExperiment.Enabled && ScreenCaptureExperiment.IsLiveActive;
            if (!visualDrag && !preparingWindowMove && !followMovingHost && !DragPending && !win10LiveNow &&
                MotionClock >= backgroundMotionUntil && NeedsAnimation?.Invoke() != true)
            {
                if (!frozen)
                {
                    int restMs = ScreenCaptureExperiment.Enabled
                        ? CaptureInterval
                        : (atlas?.LiveUpdates == true ? LiveIdleInterval : CaptureInterval);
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
        if (pendingSince != 0) return;
        pendingSince = MotionClock;
        pendingReason = WindowBackdropCapture.LastPendingReason;
        try { App.RecordEvent("glass pending " + phase + " reason=" + (pendingReason ?? "-")); } catch { }
    }

    long lastFailureLogAt;
    void NoteFailure(string site, Exception error)    {
        long now = MotionClock;
        if (now - lastFailureLogAt < 5000) return;
        lastFailureLogAt = now;
        try { App.RecordEvent("glass-error " + site + " " + error.GetType().Name + ": " + error.Message); } catch { }
    }

    void StartWindowEvents()
    {
        windowEventProc = OnWindowEvent;
        // Out-of-context callbacks run on this UI thread and only mark relevant motion.
        // No screen capture, application messages, or dispatcher work is done in the hook.
        windowEventHooks[0] = SetWinEventHook(3, 3, IntPtr.Zero, windowEventProc, 0, 0, 0);
        windowEventHooks[1] = SetWinEventHook(0x16, 0x17, IntPtr.Zero, windowEventProc, 0, 0, 0);
        windowEventHooks[2] = SetWinEventHook(0x8001, 0x8003, IntPtr.Zero, windowEventProc, 0, 0, 0);
        windowEventHooks[3] = SetWinEventHook(0x800B, 0x800B, IntPtr.Zero, windowEventProc, 0, 0, 0);
        windowEventHooks[4] = SetWinEventHook(0x8017, 0x8018, IntPtr.Zero, windowEventProc, 0, 0, 0);
        if (GlassProfile.Enabled)
            GlassProfile.Event("window-motion-hooks " + Array.FindAll(windowEventHooks, h => h != IntPtr.Zero).Length);
    }

    void OnWindowEvent(IntPtr hook, uint kind, IntPtr window, int objectId, int childId, uint thread, uint at)
    {
        try { OnWindowEventCore(kind, window, objectId, childId); }
        catch (Exception ex) { NoteFailure("hook", ex); }
    }

    void OnWindowEventCore(uint kind, IntPtr window, int objectId, int childId)
    {
        if (disposed || frozen || paused || !IsActive || window == IntPtr.Zero || window == handle ||
            objectId != 0 || childId != 0 || !IsWindowVisible(handle) || IsIconic(handle)) return;
        // A hidden/minimized/destroyed source can have invalid or offscreen bounds.
        // Keep its removal event even when it no longer intersects the current card.
        bool knownSource = atlas != null && Array.IndexOf(atlas.SourceWindows, window) >= 0;
        // Foreground transitions (e.g. clicking Show Desktop on the taskbar) can raise the
        // desktop host above unminimized modal-dialog apps even when the focused taskbar window
        // does not overlap the widget; always let foreground changes re-check the scene.
        bool foregroundShift = kind == 3 && (atlas != null && atlas.SourceWindows.Length > 0 || WindowBackdropCapture.IsDesktopWindow(window));
        if (!knownSource && !foregroundShift)
        {
            if (GetAncestor(window, 2 /* GA_ROOT */) != window || !GetWindowRect(window, out Win32Rect bounds) ||
                bounds.Right <= motionBounds.Left || bounds.Left >= motionBounds.Right ||
                bounds.Bottom <= motionBounds.Top || bounds.Top >= motionBounds.Bottom) return;
        }
        if (kind is 3 or 0x16 or 0x17 or 0x8001 or 0x8002 or 0x8003) Volatile.Write(ref nextOverlayCheck, 0);
        Interlocked.Exchange(ref windowMotionDirty, 1);
        // Start the next sampling pass from the event instead of waiting for the
        // render tick; a moving window is already one frame late when it lands.
        bool stateTransition = kind is 3 or 0x16 or 0x17 or 0x8001 or 0x8002 or 0x8003 or 0x8017 or 0x8018;
        if (stateTransition) hasCapturedSceneStamp = false;
        int holdMs = Math.Max(stateTransition ? StateChangeMotionHoldMs : BackgroundMotionHoldMs, motionInterval * 2);
        backgroundMotionUntil = MotionClock + holdMs;
        backgroundLayoutUntil = backgroundMotionUntil;
        SyncWin10TimerPrecision(true);
        WakeRendering();
        // Always mark a pending frame so an in-flight pass chains immediately on completion with zero idle gap.
        Volatile.Write(ref backgroundFrameWanted, 1);
        if (!inFlight || MotionClock - lastPassStart >= motionInterval) KickBackgroundFrame();
    }

    void KickBackgroundFrame()
    {
        if (disposed || frozen || paused || !IsActive) return;
        if (Interlocked.Exchange(ref backgroundFrameKick, 1) != 0) return;
        dispatcher.TryEnqueue(DispatcherQueuePriority.High, () =>
        {
            Volatile.Write(ref backgroundFrameKick, 0);
            try { RequestFrame(); } catch (Exception ex) { NoteFailure("kick", ex); }
        });
    }

    int contentNotificationQueued;
    void OnContentChanged()
    {
        // The capture worker only signals. Read UI state on its owning dispatcher.
        if (Interlocked.Exchange(ref contentNotificationQueued, 1) != 0) return;
        if (!dispatcher.TryEnqueue(DispatcherQueuePriority.High, () =>
        {
            Volatile.Write(ref contentNotificationQueued, 0);
            if (disposed || paused || frozen || !IsActive || visualDrag || preparingWindowMove) return;
            long revision = CompositorWindowCapture.Revision;
            if (revision == contentRevision) return;
            contentRevision = revision;
            long now = MotionClock;
            backgroundMotionUntil = now + Math.Max(BackgroundMotionHoldMs, motionInterval * 2);
            backgroundLayoutUntil = Math.Max(backgroundLayoutUntil, backgroundMotionUntil);
            SyncWin10TimerPrecision(true);
            Volatile.Write(ref backgroundFrameWanted, 1);
            WakeRendering();
            if (!inFlight && now - lastPassStart >= motionInterval) RequestFrame();
        })) Volatile.Write(ref contentNotificationQueued, 0);
    }

    async void UpdateBackgroundMotion()
    {
        try
        {
        if (disposed || frozen || paused || !IsActive || visualDrag || preparingWindowMove ||
            !IsWindowVisible(handle) || IsIconic(handle)) return;
        long now = MotionClock;
        // Even when idle, verify that previously captured source windows are still
        // visible/unminimized and run a low-frequency layout stamp probe so any missed
        // minimize/hide/cloak animation never leaves a stale ghost backdrop behind.
        bool sourceDisappeared = false;
        var activeSources = atlas?.SourceWindows;
        if (activeSources != null && activeSources.Length > 0 && now - lastSourceAvailabilityCheck >= 120)
        {
            lastSourceAvailabilityCheck = now;
            foreach (IntPtr src in activeSources)
            {
                if (!WindowBackdropCapture.IsWindowAvailable(src))
                {
                    sourceDisappeared = true;
                    break;
                }
            }
        }
        if (sourceDisappeared)
        {
            hasCapturedSceneStamp = false;
            backgroundMotionUntil = now + BackgroundMotionHoldMs;
            backgroundLayoutUntil = backgroundMotionUntil;
            WakeRendering();
            RequestFrame();
        }
        else if (now >= backgroundMotionUntil && atlas != null && !atlas.PendingRegion &&
            Volatile.Read(ref windowMotionDirty) == 0 && CompositorWindowCapture.Revision == contentRevision)
        {
            int idle = ScreenCaptureExperiment.Enabled
                ? (atlas.LiveUpdates || ScreenCaptureExperiment.IsLiveActive ? motionInterval : CaptureInterval)
                : (atlas.LiveUpdates ? LiveIdleInterval : CaptureInterval);
            if ((int)timer.Interval.TotalMilliseconds != idle) timer.Interval = TimeSpan.FromMilliseconds(idle);
            if (inFlight || layoutProbeInFlight || now - lastLayoutProbe < IdleLayoutProbeInterval) return;
        }
        if (now - lastRefreshProbe > 2000)
        {
            lastRefreshProbe = now;
            RefreshDisplayMetrics();
        }
        if (!TryGetRenderBounds(out int x, out int y, out int width, out int height)) return;
        motionBounds = new Win32Rect { Left = x - 48, Top = y - 48, Right = x + width + 48, Bottom = y + height + 48 };
        long nextContent = CompositorWindowCapture.Revision;
        if (Volatile.Read(ref windowMotionDirty) != 0)
        {
            backgroundMotionUntil = now + BackgroundMotionHoldMs;
            backgroundLayoutUntil = now + BackgroundMotionHoldMs;
        }
        if (nextContent != contentRevision)
        {
            contentRevision = nextContent;
            backgroundMotionUntil = now + BackgroundMotionHoldMs;
        }
        // Publish new content without waiting for a separate layout-probe round trip.
        // RequestFrame has its own single-worker guard and validates the live geometry.
        if (now < backgroundMotionUntil)
        {
            if ((int)timer.Interval.TotalMilliseconds != BackgroundMotionInterval)
                timer.Interval = TimeSpan.FromMilliseconds(BackgroundMotionInterval);
            if (now - lastPassStart >= motionInterval) RequestFrame();
        }
        else
        {
            int idleInterval = atlas?.LiveUpdates == true ? LiveIdleInterval : CaptureInterval;
            if ((int)timer.Interval.TotalMilliseconds != idleInterval)
                timer.Interval = TimeSpan.FromMilliseconds(idleInterval);
        }
        int interval = now < backgroundMotionUntil ? 120 : 50;
        // An active capture already probes and stamps the same scene. Only run
        // the fallback layout probe when no recent capture just covered it.
        if (inFlight || layoutProbeInFlight || now - lastLayoutProbe < interval ||
            (now < backgroundMotionUntil && now - lastCaptureAt < 80)) return;
        lastLayoutProbe = now;
        layoutProbeInFlight = true;
        try
        {
            ulong next = await Task.Run(() => WindowBackdropCapture.GetLayoutStamp(handle, x - 48, y - 48, width + 96, height + 96));
            if (disposed || frozen || paused || visualDrag || preparingWindowMove) return;
            now = MotionClock;
            if (hasLayoutStamp && next != layoutStamp)
            {
                backgroundMotionUntil = now + BackgroundMotionHoldMs;
                backgroundLayoutUntil = now + BackgroundMotionHoldMs;
                WakeRendering();
                RequestFrame();
            }
            layoutStamp = next;
            hasLayoutStamp = true;
        }
        catch (Exception ex) { if (!disposed) LastError = ex.GetType().Name; }
        finally { layoutProbeInFlight = false; }
        }
        catch (Exception ex)
        {
            if (!disposed) LastError = ex.GetType().Name;
            layoutProbeInFlight = false;
        }
    }

    internal void BeginVisualDrag(int x, int y, int width, int height, bool renderImmediately = true)
    {
        WakeRendering();
        visualDrag = true; retainedVisualBounds = false;
        dragSpeed = 0; dragSampleAt = 0;
        // A drag must not reuse the pre-drag scene stamps: the window under the
        // new position may have been minimized or covered since the last frame.
        hasCapturedSceneStamp = false;
        capturedContentRevision = -1;
        Volatile.Write(ref lastSceneProbeAt, 0);
        Volatile.Write(ref layoutBurstUntil, 0);
        timer.Interval = TimeSpan.FromMilliseconds(motionInterval);
        followMovingHost = false;
        UpdateVisualBounds(x, y, width, height);
        uploadedVersion = 0;
        displayedX = int.MinValue;
        if (renderImmediately) RenderLatest();
    }

    internal void BeginWindowMove()
    {
        if (!TryGetHostRenderBounds(out int x, out int y, out int width, out int height)) return;
        // OnRendering publishes once after the native window has moved.
        BeginVisualDrag(x, y, width, height, renderImmediately: false);
        // Keep native drag sizing unchanged; sample the live child-window origin.
        RefreshDisplayMetrics();
        fastDragLatched = false; fastDragHoldUntil = 0;
        followMovingHost = true;
        CompositorWindowCapture.HostMoving = true;
        SyncWin10TimerPrecision(true);
        motionX = x; motionY = y; motionDirectionX = motionDirectionY = 0;
        Capture();
    }

    internal void EndWindowMove()
    {
        preparingWindowMove = false;
        // Keep moderate-sized scene buffers reusable across drags to avoid repeated LOH allocations and Gen2 GC pauses.
        if (spareScenePixels != null && spareScenePixels.Length > 8 * 1024 * 1024) spareScenePixels = null;
        if (sceneScratchPixels != null && sceneScratchPixels.Length > 8 * 1024 * 1024) sceneScratchPixels = null;
        if (followMovingHost) EndVisualDrag();
    }

    void ObserveWindowMotion(int x, int y)
    {
        ObserveAxisMotion(x, ref motionX, ref motionDirectionX);
        ObserveAxisMotion(y, ref motionY, ref motionDirectionY);
    }

    static void ObserveAxisMotion(int value, ref int extreme, ref int direction)
    {
        int delta = value - extreme;
        if (delta == 0) return;
        if (Math.Sign(delta) == direction) extreme = value;
        else if (Math.Abs(delta) >= 16)
        {
            // Ignore small hand jitter before reversing the prefetch direction.
            extreme = value;
            direction = Math.Sign(delta);
        }
    }

    internal void UpdateVisualBounds(int x, int y, int width, int height)
    {
        visualBounds = new Win32Rect { Left = x, Top = y, Right = x + width, Bottom = y + height };
    }

    internal void EndVisualDrag(bool keepBounds = false)
    {
        visualDrag = false; retainedVisualBounds = keepBounds;
        dragSpeed = 0; dragSampleAt = 0;
        Volatile.Write(ref lastSceneProbeAt, 0);
        Volatile.Write(ref layoutBurstUntil, 0);
        timer.Interval = TimeSpan.FromMilliseconds(CaptureInterval);
        followMovingHost = false;
        CompositorWindowCapture.HostMoving = false;
        SyncWin10TimerPrecision(ScreenCaptureExperiment.IsLiveActive);
        displayedX = int.MinValue;
        // Publish a complete normal crop in this UI turn; retain the old image
        // and transform when a new screen region has not arrived yet.
        RenderLatest();
    }

    // A scene whose source window was minimized/hidden must not stay on screen
    // while a replacement frame is pending; clearing it reveals the live tint.
    bool HasUnavailableSource() => atlas != null && !WindowBackdropCapture.CanReuseFrame(atlas);

    bool FastDrag => followMovingHost && fastDragLatched;

    void SampleDragSpeed(int x, int y)
    {
        if (!followMovingHost) return;
        IntPtr mon = MonitorFromWindow(handle, 2 /* MONITOR_DEFAULTTONEAREST */);
        if (mon != IntPtr.Zero && mon != lastDragMonitor)
        {
            lastDragMonitor = mon;
            RefreshDisplayMetrics();
        }
        long stamp = Stopwatch.GetTimestamp();
        long now = MotionClock;
        if (dragSampleAt != 0)
        {
            double seconds = (stamp - dragSampleAt) / (double)Stopwatch.Frequency;
            if (seconds < 0.002) return;
            double instant = (Math.Abs(x - dragSampleX) + Math.Abs(y - dragSampleY)) / seconds;
            double alpha = 1.0 - Math.Exp(-Math.Min(0.1, seconds) * 36.0);
            dragSpeed = dragSpeed * (1.0 - alpha) + instant * alpha;
            if (dragSpeed > FastDragSpeed) { fastDragLatched = true; fastDragHoldUntil = now + 450; }
            else if (fastDragLatched && now >= fastDragHoldUntil && dragSpeed < 850) fastDragLatched = false;
        }
        dragSampleAt = stamp; dragSampleX = x; dragSampleY = y;
    }

    // Motion samples a screen-anchored scene without waiting for the source app.
    internal void Capture()
    {
        long nowCheck = MotionClock;
        if (nowCheck - lastUnavailableCheckAt >= 120)
        {
            lastUnavailableCheckAt = nowCheck;
            if (HasUnavailableSource())
            {
                hasCapturedSceneStamp = false;
                Volatile.Write(ref backgroundFrameWanted, 1);
            }
        }
        if (followMovingHost)
        {
            if (!TryGetRenderBounds(out int x, out int y, out int w, out int h)) return;
            SampleDragSpeed(x, y);
            // Reuse the uploaded pixels inside the atlas. Once outside it, avoid
            // waiting an extra refresh interval after the previous capture finished.
            long lastSample = AtlasCovers(x, y, w, h) ? lastCaptureAt : lastPassStart;
            if (MotionClock - lastSample >= motionInterval) RequestFrame();
            return;
        }
        int idleInterval = visualDrag || preparingWindowMove ||
            (ScreenCaptureExperiment.Enabled && ScreenCaptureExperiment.IsLiveActive) ? motionInterval : CaptureInterval;
        if (MotionClock - lastCaptureAt >= idleInterval) RequestFrame();
    }

    async void RequestFrame()
    {
        try
        {
        // While a moving window is under the card, chain sampling passes with no
        // idle gap: the timer cadence is only a floor, not the update rate.
        if (inFlight)
        {
            long stuck = MotionClock - captureStartedAt;
            int stuckLimit = followMovingHost ? 350 : StuckCaptureMilliseconds;
            if (stuck <= stuckLimit)
            {
                Volatile.Write(ref backgroundFrameWanted, 1);
                return;
            }
            // PrintWindow is a synchronous cross-process message: one hung source
            // window can block the worker forever and freeze the glass on an old
            // scene. Abandon that pass and stop using blocking sources for a while.
            captureGeneration++;
            inFlight = false;
            blockingCooldownUntil = MotionClock + blockingCooldown;
            // Retrying a hung source every second would pile up blocked workers.
            blockingCooldown = Math.Min(300000, blockingCooldown * 2);
            Volatile.Write(ref backgroundFrameWanted, 0);
            try { App.RecordEvent("glass capture abandoned after " + stuck + "ms"); } catch { }
            if (HasUnavailableSource()) hasCapturedSceneStamp = false;
        }
        if (disposed || frozen || paused || !IsActive || !IsWindowVisible(handle) || IsIconic(handle)) return;
        UpdateRemoteBackdrop(triggerCapture: false);
        bool droppedUnavailable = HasUnavailableSource();
        Volatile.Write(ref backgroundFrameWanted, 0);
        int pass = ++captureGeneration;
        if (!TryGetRenderBounds(out int x, out int y, out int w, out int h)) return;
        long now = MotionClock;
        SampleDragSpeed(x, y);
        // A static, complete atlas only needs geometry probing every 32ms. Moving
        // the sampling transform still happens every render, without a worker task.
        bool usingScreenCapture = ScreenCaptureExperiment.Enabled || ScreenCaptureExperiment.RemoteEnabled;
        if (usingScreenCapture)
        {
            // During active drag on Win10, reuse the uploaded atlas at full 1-144Hz via GPU matrix transform
            // without stalling the UI thread on repeated multi-MB WriteableBitmap uploads, until the card
            // approaches the atlas edge (40px guard) or a live video refresh window (120ms) elapses.
            if (followMovingHost && atlas != null && !atlas.PendingRegion && AtlasCovers(x, y, w, h))
            {
                bool comfortablyInside =
                    (x >= atlasX + 40 || atlasX <= GetSystemMetrics(76)) &&
                    (y >= atlasY + 40 || atlasY <= GetSystemMetrics(77)) &&
                    (x + w <= atlasX + atlas.Width - 40 || atlasX + atlas.Width >= GetSystemMetrics(76) + GetSystemMetrics(78)) &&
                    (y + h <= atlasY + atlas.Height - 40 || atlasY + atlas.Height >= GetSystemMetrics(77) + GetSystemMetrics(79));
                int dragReuseMs = ScreenCaptureExperiment.IsLiveActive ? 120 : 250;
                if (comfortablyInside && Volatile.Read(ref windowMotionDirty) == 0 &&
                    MotionClock - lastCaptureAt < dragReuseMs)
                    return;
            }
        }
        else if (followMovingHost && hasCapturedSceneStamp && atlas != null && !atlas.PendingRegion &&
            AtlasCovers(x, y, w, h) && Volatile.Read(ref windowMotionDirty) == 0 &&
            now >= Volatile.Read(ref layoutBurstUntil) &&
            CompositorWindowCapture.Revision == capturedContentRevision)
        {
            // Keep a 40px edge-guard prefetch on Win11 (matching Win10) so fast drags start
            // capturing the next atlas BEFORE hitting the boundary and stalling.
            bool comfortablyInside =
                (x >= atlasX + 40 || atlasX <= GetSystemMetrics(76)) &&
                (y >= atlasY + 40 || atlasY <= GetSystemMetrics(77)) &&
                (x + w <= atlasX + atlas.Width - 40 || atlasX + atlas.Width >= GetSystemMetrics(76) + GetSystemMetrics(78)) &&
                (y + h <= atlasY + atlas.Height - 40 || atlasY + atlas.Height >= GetSystemMetrics(77) + GetSystemMetrics(79));
            if (comfortablyInside &&
                MotionClock - lastCaptureAt < (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? 160 : 250))
                return;
        }
        if (preparingWindowMove && !followMovingHost &&
            MotionClock - lastCaptureAt < motionInterval) return;
        if (followMovingHost) ObserveWindowMotion(x, y);
        // Use a symmetric, hysteresis-stabilized margin tier so atlas dimensions stay constant across turns (zero mid-drag WriteableBitmap thrash).
        bool dxgiWin10 = ScreenCaptureExperiment.Enabled && DxgiDesktopCapture.IsActive;
        bool gdiWin10Fallback = ScreenCaptureExperiment.Enabled && !DxgiDesktopCapture.IsActive;
        // Keep drag atlas margin constant across direction reversals to prevent repeated LOH WriteableBitmap reallocations & Gen2 GC pauses.
        int movingMargin = gdiWin10Fallback
            ? 128
            : (dxgiWin10 ? Win10DxgiMovingMargin : MovingCaptureMargin);
        int margin = followMovingHost || preparingWindowMove ? movingMargin : visualDrag ? CaptureMargin : 0;
        int marginX = margin;
        int marginY = margin;
        int leadX = followMovingHost ? motionDirectionX * (movingMargin / 2) : 0;
        int leadY = followMovingHost ? motionDirectionY * (movingMargin / 2) : 0;
        int screenLeft = GetSystemMetrics(76), screenTop = GetSystemMetrics(77);
        int screenRight = screenLeft + GetSystemMetrics(78), screenBottom = screenTop + GetSystemMetrics(79);
        int left = Math.Min(x, Math.Max(screenLeft, x + leadX - marginX));
        int top = Math.Min(y, Math.Max(screenTop, y + leadY - marginY));
        int right = Math.Max(x + w, Math.Min(screenRight, x + w + leadX + marginX));
        int bottom = Math.Max(y + h, Math.Min(screenBottom, y + h + leadY + marginY));
        int probeX = Math.Clamp(x + leadX, screenLeft, Math.Max(screenLeft, screenRight - w));
        int probeY = Math.Clamp(y + leadY, screenTop, Math.Max(screenTop, screenBottom - h));
        if (right <= left || bottom <= top) return;
        // Keep the scene screen-anchored while there is room to move inside it.
        // Recentring every capture changes every pixel even on a static desktop.
        if (followMovingHost && atlas != null && x >= atlasX && y >= atlasY &&
            x + w <= atlasX + atlas.Width && y + h <= atlasY + atlas.Height &&
            (probeX >= atlasX + 32 || atlasX <= screenLeft) &&
            (probeY >= atlasY + 32 || atlasY <= screenTop) &&
            (probeX + w <= atlasX + atlas.Width - 32 || atlasX + atlas.Width >= screenRight) &&
            (probeY + h <= atlasY + atlas.Height - 32 || atlasY + atlas.Height >= screenBottom))
        {
            left = atlasX; top = atlasY;
            right = left + atlas.Width; bottom = top + atlas.Height;
        }
        motionBounds = new Win32Rect { Left = left, Top = top, Right = right, Bottom = bottom };
        bool motionHint = Interlocked.Exchange(ref windowMotionDirty, 0) != 0;
        lastPassStart = now;
        if (motionHint) GlassProfile.Event("window-motion-consumed");
        var previous = atlas;
        // Keep immutable published pixels separate from the reusable worker buffers.
        var outputBuffer = spareScenePixels;
        var scratchBuffer = sceneScratchPixels;
        bool compareScene = left == atlasX && top == atlasY;
        ulong sceneLayout = 0;
        long sceneContent = 0;
        bool movingScene = followMovingHost;
        bool inBlockingCooldown = MotionClock < blockingCooldownUntil;
        bool avoidBlockingSources = movingScene || preparingWindowMove ||
            MotionClock < backgroundLayoutUntil || inBlockingCooldown;
        bool capturedStamp = hasCapturedSceneStamp;
        ulong previousLayout = capturedLayoutStamp;
        long previousContent = capturedContentRevision;
        bool recentlyCaptured = MotionClock - lastCaptureAt < CaptureInterval;
        bool pendingGraceExpired = pendingSince != 0 && MotionClock - pendingSince >= PendingFillAfterMilliseconds;
        bool atlasMissingCard = !AtlasCovers(x, y, w, h);
        int cardX = x, cardY = y, cardWidth = w, cardHeight = h;
        var regions = Volatile.Read(ref analysisRegions);
        bool sampleMetrics = !FastDrag && ((!movingScene && MotionClock >= backgroundMotionUntil) ||
            MotionClock - lastMetricsAt >= MetricsRefreshMilliseconds);
        int previousAtlasX = atlasX, previousAtlasY = atlasY;
        long startingContentRevision = CompositorWindowCapture.Revision;
        inFlight = true;
        captureStartedAt = MotionClock;
        long gcPauseBefore = GlassProfile.Enabled ? (long)GC.GetTotalPauseDuration().TotalMilliseconds : 0;
        bool retryLatestBounds = false;
        try
        {
            var captured = await Task.Run(() =>
            {
                long composeStarted = GlassProfile.Timestamp();
                double layoutMs = 0;
                bool layoutProbed = false;
                ulong? precomputedOrder = null;
                sceneContent = CompositorWindowCapture.Revision;
                if (movingScene && !ScreenCaptureExperiment.Enabled && !ScreenCaptureExperiment.RemoteEnabled)
                {
                    long probeNow = MotionClock;
                    int probeInterval = probeNow < Volatile.Read(ref layoutBurstUntil) ? 0 : MovingLayoutProbeInterval;
                    layoutProbed = motionHint || probeNow - Volatile.Read(ref lastSceneProbeAt) >= probeInterval;
                    if (layoutProbed)
                    {
                        ulong previousProbeLayout = lastSceneProbeLayout;
                        long layoutStarted = GlassProfile.Timestamp();
                        sceneLayout = WindowBackdropCapture.GetLayoutStamp(handle, left, top, right - left, bottom - top, out ulong probedOrder);
                        precomputedOrder = probedOrder;
                        layoutMs = GlassProfile.Ms(layoutStarted);
                        Volatile.Write(ref lastSceneProbeAt, probeNow);
                        lastSceneProbeLayout = sceneLayout;
                        if (sceneLayout != previousProbeLayout) Volatile.Write(ref layoutBurstUntil, probeNow + LayoutBurstMilliseconds);
                    }
                    else sceneLayout = lastSceneProbeLayout;
                    sceneContent = CompositorWindowCapture.Revision;
                    // Only transform the existing texture when its screen-anchored scene is unchanged.
                    if (capturedStamp && compareScene && previous != null && !previous.PendingRegion &&
                        previous.Width == right - left && previous.Height == bottom - top &&
                        sceneLayout == previousLayout && sceneContent == previousContent && recentlyCaptured)
                    {
                        double skippedCompose = GlassProfile.Ms(composeStarted);
                        long skippedMetricsStarted = GlassProfile.Timestamp();
                        var skippedMetrics = sampleMetrics ? ComputeMetrics(previous.PixelsBGRA, previous.Width, previous.Height,
                            previousAtlasX, previousAtlasY, cardX, cardY, cardWidth, cardHeight, regions) : null;
                        return (Frame: previous, Unchanged: true, Scratch: scratchBuffer, Skipped: true,
                            ComposeMs: skippedCompose, Pending: false, LayoutMs: layoutMs, Probed: layoutProbed,
                            Analysis: skippedMetrics, MetricsMs: GlassProfile.Ms(skippedMetricsStarted));
                    }
                }
                int byteCount = checked((right - left) * (bottom - top) * 4);
                var scratch = scratchBuffer?.Length != byteCount ? new byte[byteCount] : scratchBuffer;
                // A look-ahead crop can change while the displayed card is still covered by the
                // previous complete texture. Hold it during GPU warm-up instead of flashing lower layers.
                var fresh = WindowBackdropCapture.CaptureAt(handle, left, top, right - left, bottom - top,
                    outputBuffer, scratch, preservePendingScene: true, avoidBlockingSources: avoidBlockingSources,
                    // During a drag, hold the last complete texture while it still covers the card.
                    // Once the card has moved past the old atlas and warm-up exceeds the grace window,
                    // allow pending fallback so slower Win11 GPUs do not freeze the glass for the whole drag.
                    allowPendingFill: droppedUnavailable || (pendingGraceExpired && (!movingScene || atlasMissingCard)),
                    allowPrintFallback: !inBlockingCooldown,
                    precomputedLayoutStamp: layoutProbed ? sceneLayout : null,
                    precomputedSceneOrder: precomputedOrder);
                double composeMs = GlassProfile.Ms(composeStarted);
                long metricsStarted = GlassProfile.Timestamp();
                // Adaptive ink metrics are not worth a full pixel sweep on every
                // moving frame; the frame after settling refreshes them.
                // Adaptive ink must not starve while a live wallpaper or video keeps
                // the burst open: still refresh it a few times per second.
                var analysis = fresh.Success && sampleMetrics
                    ? ComputeMetrics(fresh.PixelsBGRA, fresh.Width, fresh.Height, left, top,
                        cardX, cardY, cardWidth, cardHeight, regions)
                    : null;
                double metricsMs = GlassProfile.Ms(metricsStarted);
                bool unchanged = compareScene && fresh.Success && previous != null &&
                    fresh.Width == previous.Width && fresh.Height == previous.Height &&
                    PixelsEqualFast(fresh.PixelsBGRA, previous.PixelsBGRA);
                return (Frame: fresh, Unchanged: unchanged, Scratch: scratch, Skipped: false,
                    ComposeMs: composeMs, Pending: fresh.PendingRegion, LayoutMs: layoutMs, Probed: layoutProbed,
                    Analysis: analysis, MetricsMs: metricsMs);
            });
            // An abandoned pass must never publish: its scene is older than the
            // pass that replaced it.
            if (pass != captureGeneration) return;
            if (disposed || frozen || paused || !IsActive) return;
            if (!TryGetRenderBounds(out int latestX, out int latestY, out int latestWidth, out int latestHeight)) return;
            if (followMovingHost && captured.Frame.Success && captured.Frame.PendingRegion &&
                AtlasCovers(latestX, latestY, latestWidth, latestHeight))
            {
                // A stationary capture may have started just before the first move; only discard
                // if the existing complete atlas still covers the card's live position.
                spareScenePixels = captured.Frame.PixelsBGRA;
                sceneScratchPixels = captured.Scratch;
                retryLatestBounds = true;
                return;
            }
            bool movedDuringCapture = latestX != cardX || latestY != cardY ||
                latestWidth != cardWidth || latestHeight != cardHeight;
            // Validate against the live position even if the pointer was released while awaiting capture.
            // This must precede metrics, backoff, and the unchanged-scene early return.
            if ((captured.Frame.Success && !WindowBackdropCapture.FrameCovers(captured.Frame,
                    latestX, latestY, latestWidth, latestHeight)) ||
                (!captured.Frame.Success && movedDuringCapture))
            {
                if (!captured.Frame.Success && captured.Frame.PendingRegion) MarkPending("hold");
                if (!captured.Skipped && captured.Frame.Success) spareScenePixels = captured.Frame.PixelsBGRA;
                sceneScratchPixels = captured.Scratch;
                retryLatestBounds = true;
                return;
            }
            // Avoid running pixel luminance scans synchronously on the UI thread during high-Hz drag.
            var currentAnalysis = movedDuringCapture && FastDrag ? null : captured.Analysis;
            bool metricsChanged = false;
            if (currentAnalysis != null)
            {
                lastMetricsAt = MotionClock;
                var previousMetrics = Volatile.Read(ref metrics);
                metricsChanged = currentAnalysis.Differs(previousMetrics);
                Volatile.Write(ref metrics, currentAnalysis);
            }
            GlassProfile.Capture(captured.ComposeMs, captured.MetricsMs, captured.LayoutMs, captured.Probed,
                captured.Pending, captured.Unchanged, captured.Skipped, captured.Frame.CapturedWindows);
            if (GlassProfile.Enabled && (captured.ComposeMs > 20 || captured.LayoutMs > 20))
            {
                long gcPause = (long)GC.GetTotalPauseDuration().TotalMilliseconds - gcPauseBefore;
                GlassProfile.Event($"capture-slow compose={captured.ComposeMs:F0} layout={captured.LayoutMs:F0} gc={gcPause} windows={captured.Frame.CapturedWindows} pending={captured.Pending}");
            }
            if (captured.Skipped)
            {
                if (metricsChanged) MetricsUpdated?.Invoke();
                return;
            }
            lastCaptureAt = MotionClock;
            var frame = captured.Frame;
            if (disposed || frozen || !IsActive) return;
            if (!frame.Success)
            {
                if (!frame.PendingRegion)
                {
                    bool wasReady = LastError == null;
                    LastError = frame.Error;
                    // Notify MainWindow so it can immediately switch to glassFallback on GPU device loss / black capture.
                    if (wasReady) FrameUpdated?.Invoke();
                }
                else
                {
                    MarkPending("hold");
                    pendingStreak++;
                    if (pendingStreak == 50)
                    {
                        try { App.RecordEvent("glass pending x50 (holding previous scene) reason=" + (pendingReason ?? "-")); } catch { }
                    }
                }
                return;
            }
            if (frame.PendingRegion)
            {
                MarkPending("fallback");
                if (!pendingFillLogged)
                {
                    pendingFillLogged = true;
                    try { App.RecordEvent("glass pending fill reason=" + (pendingReason ?? "-")); } catch { }
                }
                pendingStreak++;
            }
            else
            {
                if (pendingSince != 0)
                {
                    try { App.RecordEvent("glass pending resolved after " + (MotionClock - pendingSince) + "ms reason=" + (pendingReason ?? "-")); } catch { }
                }
                pendingSince = 0;
                pendingReason = null;
                pendingFillLogged = false;
                pendingStreak = 0;
            }
            lastCaptureCompletedUtc = DateTime.UtcNow;
            blockingCooldown = BlockingCooldownMilliseconds;
            lastPublishAt = MotionClock;
            // Static captures often contain the same compositor snapshot. Recycle
            // the unconsumed result or old scene without reuploading unchanged pixels.
            spareScenePixels = previous?.PixelsBGRA;
            sceneScratchPixels = captured.Scratch;
            // Moving does not invalidate this snapshot: each pixel has a screen position.
            atlas = frame; // Adopt current source/layout metadata even when pixels are identical.
            // Geometry-only movement can leave GPU pixels and Revision unchanged.
            // Reuse capture metadata to sustain motion without a duplicate probe.
            if (!followMovingHost && !visualDrag && previous != null &&
                frame.ScreenX == previous.ScreenX && frame.ScreenY == previous.ScreenY &&
                frame.Width == previous.Width && frame.Height == previous.Height &&
                frame.LayoutStamp != previous.LayoutStamp)
            {
                backgroundMotionUntil = MotionClock + BackgroundMotionHoldMs;
                backgroundLayoutUntil = backgroundMotionUntil;
            }
            if (!captured.Unchanged)
            {
                atlasX = left; atlasY = top;
                atlasVersion++;
            }
            capturedContentRevision = sceneContent;
            if (followMovingHost)
            {
                capturedLayoutStamp = sceneLayout;
                hasCapturedSceneStamp = !frame.PendingRegion;
            }
            else hasCapturedSceneStamp = false;
            CapturedWindows = frame.CapturedWindows;
            if (!followMovingHost && !visualDrag && !preparingWindowMove)
            {
                bool win10Live = ScreenCaptureExperiment.Enabled && (frame.LiveUpdates || ScreenCaptureExperiment.IsLiveActive);
                SyncWin10TimerPrecision(followMovingHost || win10Live);
                if (win10Live)
                {
                    WakeRendering();
                }
                else if (!rendering)
                {
                    var interval = TimeSpan.FromMilliseconds(ScreenCaptureExperiment.Enabled
                        ? CaptureInterval
                        : (frame.LiveUpdates ? LiveIdleInterval : CaptureInterval));
                    if (timer.Interval != interval) timer.Interval = interval;
                }
            }
            LastError = null;
            // The UI continuation can publish before the next render tick; do not hold a ready frame.
            if (!captured.Unchanged || droppedUnavailable)
            {
                RenderLatest();
                if (metricsChanged && (visualDrag || MotionClock < backgroundMotionUntil)) MetricsUpdated?.Invoke();
            }
            else if (metricsChanged) MetricsUpdated?.Invoke();
        }
        catch (Exception ex)
        {
            if (!disposed) LastError = ex.GetType().Name;
        }
        finally
        {
            if (pass == captureGeneration)
            {
                inFlight = false;
                if (retryLatestBounds && !disposed && !frozen && !paused && IsActive)
                    surface.DispatcherQueue.TryEnqueue(RequestFrame);
                else if (Volatile.Read(ref backgroundFrameWanted) != 0 &&
                    ((followMovingHost && (!TryGetRenderBounds(out int cx, out int cy, out int cw, out int ch) || !AtlasCovers(cx, cy, cw, ch))) ||
                    (!visualDrag && MotionClock < backgroundMotionUntil &&
                    (ScreenCaptureExperiment.Enabled || Volatile.Read(ref windowMotionDirty) != 0 || CompositorWindowCapture.Revision != capturedContentRevision || CompositorWindowCapture.Revision != startingContentRevision))) &&
                    !disposed && !frozen && !paused && IsActive &&
                    MotionClock - lastPassStart >= motionInterval)
                    surface.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.High, RequestFrame);
            }
        }
        }
        catch (Exception ex)
        {
            inFlight = false;
            if (!disposed) LastError = ex.GetType().Name;
        }
    }

    internal void SynchronizeGeometry()
    {
        if (!image.Width.Equals(surface.Width)) image.Width = surface.Width;
        if (!image.Height.Equals(surface.Height)) image.Height = surface.Height;
    }

    internal bool SynchronizeVisualFrame() => RenderLatest();

    internal bool AtlasCovers(int x, int y, int width, int height)
        => atlas != null && WindowBackdropCapture.FrameCovers(atlas, x, y, width, height);

    bool RenderLatest()
    {
        if (disposed || frozen || paused || !IsActive || atlas == null || !IsWindowVisible(handle) || IsIconic(handle)) return false;
        long renderStarted = GlassProfile.Timestamp();
        double uploadMs = 0;
        SynchronizeGeometry();
        if (!TryGetRenderBounds(out int x, out int y, out int w, out int h)) return false;
        if (followMovingHost) ObserveWindowMotion(x, y);
        int offsetX = x - atlasX, offsetY = y - atlasY;
        if (offsetX < 0 || offsetY < 0 || offsetX + w > atlas.Width || offsetY + h > atlas.Height)
        {
            // Keep the last complete frame until the new screen region arrives.
            // Clearing here exposes the black shader input with stale dark text.
            Capture();
            return false;
        }
        if (displayedVersion == atlasVersion && displayedX == x && displayedY == y &&
            displayedWidth == w && displayedHeight == h &&
            (visualDrag ? uploadedVersion == atlasVersion : bitmap?.PixelWidth == w && bitmap.PixelHeight == h) &&
            sourceBrush.ImageSource != null) return false;
        if (visualDrag)
        {
            if (atlasBitmap == null || atlasBitmap.PixelWidth < atlas.Width || atlasBitmap.PixelHeight < atlas.Height)
            {
                atlasStream?.Dispose();
                int fullMargin = ScreenCaptureExperiment.Enabled ? Win10DxgiMovingMargin : MovingCaptureMargin;
                int screenW = Math.Max(atlas.Width, GetSystemMetrics(78));
                int screenH = Math.Max(atlas.Height, GetSystemMetrics(79));
                int targetW = Math.Min(screenW, w + fullMargin * 2);
                int targetH = Math.Min(screenH, h + fullMargin * 2);
                int allocW = Math.Max(Math.Max(atlas.Width, targetW), atlasBitmap?.PixelWidth ?? 0);
                int allocH = Math.Max(Math.Max(atlas.Height, targetH), atlasBitmap?.PixelHeight ?? 0);
                atlasBitmap = new WriteableBitmap(allocW, allocH);
                atlasStream = atlasBitmap.PixelBuffer.AsStream();
                uploadedVersion = 0;
            }
            atlasStream ??= atlasBitmap.PixelBuffer.AsStream();
            if (uploadedVersion != atlasVersion)
            {
                long uploadStarted = GlassProfile.Timestamp();
                if (atlasBitmap.PixelWidth == atlas.Width && atlasBitmap.PixelHeight == atlas.Height)
                {
                    atlasStream.Position = 0;
                    atlasStream.Write(atlas.PixelsBGRA, 0, atlas.PixelsBGRA.Length);
                }
                else
                {
                    int srcStride = atlas.Width * 4;
                    int dstStride = atlasBitmap.PixelWidth * 4;
                    int totalBytes = dstStride * atlas.Height;
                    if (atlasRowPackBuffer == null || atlasRowPackBuffer.Length < totalBytes)
                        atlasRowPackBuffer = new byte[totalBytes];
                    for (int row = 0; row < atlas.Height; row++)
                        Buffer.BlockCopy(atlas.PixelsBGRA, row * srcStride, atlasRowPackBuffer, row * dstStride, srcStride);
                    atlasStream.Position = 0;
                    atlasStream.Write(atlasRowPackBuffer, 0, totalBytes);
                }
                atlasBitmap.Invalidate();
                UploadedAtlasThisFrame = true;
                uploadedVersion = atlasVersion;
                uploadMs = GlassProfile.Ms(uploadStarted);
            }
            sourceBrush.Stretch = Stretch.None;
            sourceBrush.AlignmentX = AlignmentX.Left;
            sourceBrush.AlignmentY = AlignmentY.Top;
            sourceBrush.Transform = samplingTransform;
            if (sourceBrush.ImageSource != atlasBitmap) sourceBrush.ImageSource = atlasBitmap;
            double pixelRatio = 96.0 / Math.Max(96u, cachedDpi);
            // Reuse the uploaded scene while moving: only its screen-anchored
            // sampling transform changes until a fresh background frame arrives.
            samplingTransform.Matrix = new Matrix(pixelRatio, 0, 0, pixelRatio, -offsetX * pixelRatio, -offsetY * pixelRatio);
        }
        else
        {
            if (bitmap == null || bitmap.PixelWidth != w || bitmap.PixelHeight != h)
            {
                bitmapStream?.Dispose();
                bitmap = new WriteableBitmap(w, h);
                bitmapStream = bitmap.PixelBuffer.AsStream();
            }
            bitmapStream ??= bitmap.PixelBuffer.AsStream();
            long uploadStarted = GlassProfile.Timestamp();
            int sourceStride = atlas.Width * 4;
            int sourceOffset = (offsetY * atlas.Width + offsetX) * 4;
            var stream = bitmapStream;
            stream.Position = 0;
            if (w == atlas.Width)
                stream.Write(atlas.PixelsBGRA, sourceOffset, sourceStride * h);
            else
            {
                int rowBytes = w * 4;
                int totalBytes = rowBytes * h;
                if (stationaryUploadBuffer == null || stationaryUploadBuffer.Length != totalBytes)
                    stationaryUploadBuffer = new byte[totalBytes];
                for (int row = 0; row < h; row++)
                    Buffer.BlockCopy(atlas.PixelsBGRA, sourceOffset + row * sourceStride, stationaryUploadBuffer, row * rowBytes, rowBytes);
                stream.Write(stationaryUploadBuffer, 0, totalBytes);
            }
            bitmap.Invalidate();
            uploadMs = GlassProfile.Ms(uploadStarted);
            sourceBrush.Transform = null;
            sourceBrush.Stretch = Stretch.Fill;
            if (sourceBrush.ImageSource != bitmap) sourceBrush.ImageSource = bitmap;
        }
        displayedX = x; displayedY = y; displayedWidth = w; displayedHeight = h; displayedVersion = atlasVersion;
        FrameCount++;
        long appearanceStarted = GlassProfile.Timestamp();
        if (FrameCount <= 2 || (!visualDrag && MotionClock >= backgroundMotionUntil))
            FrameUpdated?.Invoke();
        double appearanceMs = GlassProfile.Ms(appearanceStarted);
        double intervalMs = lastRenderAt == 0 ? 0 : GlassProfile.Ms(lastRenderAt);
        lastRenderAt = GlassProfile.Timestamp();
        double captureToRenderMs = lastCaptureCompletedUtc == default ? 0 : (DateTime.UtcNow - lastCaptureCompletedUtc).TotalMilliseconds;
        GlassProfile.Render(GlassProfile.Ms(renderStarted), uploadMs, appearanceMs, intervalMs, captureToRenderMs,
            visualDrag, true, visualDrag ? (long)atlas.Width * atlas.Height : (long)w * h, atlasVersion);
        return true;
    }

    internal bool TryGetRenderBounds(out int x, out int y, out int width, out int height)
    {
        if ((visualDrag || retainedVisualBounds) && !followMovingHost)
        {
            x = visualBounds.Left; y = visualBounds.Top;
            width = visualBounds.Right - x; height = visualBounds.Bottom - y;
            return width > 0 && height > 0;
        }
        return TryGetHostRenderBounds(out x, out y, out width, out height);
    }

    Metrics? ComputeMetrics(byte[] pixels, int frameWidth, int frameHeight, int frameX, int frameY,
        int cardX, int cardY, int cardWidth, int cardHeight, AnalysisRegions regions)
    {
        if (cardWidth <= 0 || cardHeight <= 0 || frameWidth <= 0 || frameHeight <= 0 ||
            pixels.Length < (long)frameWidth * frameHeight * 4) return null;
        int left = cardX - frameX, top = cardY - frameY;
        if (left < 0 || top < 0 || left + cardWidth > frameWidth || top + cardHeight > frameHeight) return null;
        double light = 0, textLight = 0;
        int samples = 0, textSamples = 0;
        int textBoundary = (int)(cardWidth * .55);
        for (int row = 0; row < cardHeight; row += 4)
        for (int column = 0; column < cardWidth; column += 4)
        {
            int index = ((top + row) * frameWidth + left + column) * 4;
            double value = (pixels[index] * .0722 + pixels[index + 1] * .7152 + pixels[index + 2] * .2126) / 255;
            light += value; samples++;
            if (column <= textBoundary) { textLight += value; textSamples++; }
        }
        double luminance = samples == 0 ? .5 : light / samples;
        double textLuminance = textSamples == 0 ? .5 : textLight / textSamples;

        double? textRegionLuminance = null;
        if (regions.HasText)
        {
            int regionX = left + regions.TextX, regionY = top + regions.TextY;
            int regionW = regions.TextW, regionH = regions.TextH;
            if (regionX >= 0 && regionY >= 0 && regionX + regionW <= frameWidth && regionY + regionH <= frameHeight)
            {
                double regionLight = 0;
                int regionSamples = 0;
                for (int row = 0; row < regionH; row += 4)
                for (int column = 0; column < regionW; column += 4)
                {
                    int index = ((regionY + row) * frameWidth + regionX + column) * 4;
                    regionLight += (pixels[index] * .0722 + pixels[index + 1] * .7152 + pixels[index + 2] * .2126) / 255;
                    regionSamples++;
                }
                if (regionSamples != 0) textRegionLuminance = regionLight / regionSamples;
            }
        }

        bool? statsDark = null;
        if (regions.HasStats)
        {
            int regionX = left + regions.StatsX, regionY = top + regions.StatsY;
            int regionW = regions.StatsW, regionH = regions.StatsH;
            if (regionX >= 0 && regionY >= 0 && regionX + regionW <= frameWidth && regionY + regionH <= frameHeight)
            {
                bool allDark = true, allLight = true;
                // Every row AND column must agree; a thin opposite-colour strip still holds the current tone.
                // Use a local column accumulator so abandoned/overlapping worker threads never race on instance state.
                const int stride = 4;
                int sampledRows = 0, sampledCols = (regionW + stride - 1) / stride;
                var colAccum = new double[sampledCols];
                for (int row = 0; row < regionH; row += stride)
                {
                    sampledRows++;
                    double rowLight = 0;
                    int colIdx = 0;
                    for (int column = 0; column < regionW; column += stride, colIdx++)
                    {
                        int index = ((regionY + row) * frameWidth + regionX + column) * 4;
                        double value = (pixels[index] * .0722 + pixels[index + 1] * .7152 + pixels[index + 2] * .2126) / 255;
                        rowLight += value; colAccum[colIdx] += value;
                    }
                    allDark &= rowLight / sampledCols < .52;
                    allLight &= rowLight / sampledCols > .60;
                    if (!allDark && !allLight) return new Metrics(luminance, textLuminance, textRegionLuminance, null);
                }
                for (int colIdx = 0; colIdx < sampledCols; colIdx++)
                {
                    allDark &= colAccum[colIdx] / Math.Max(1, sampledRows) < .52;
                    allLight &= colAccum[colIdx] / Math.Max(1, sampledRows) > .60;
                    if (!allDark && !allLight) return new Metrics(luminance, textLuminance, textRegionLuminance, null);
                }
                statsDark = allDark;
            }
        }
        return new Metrics(luminance, textLuminance, textRegionLuminance, statsDark);
    }

    internal bool TryGetHostRenderBounds(out int x, out int y, out int width, out int height)
    {
        // WinUI keeps a one-pixel inset above this XAML child even in a borderless HWND.
        IntPtr renderWindow = renderWindowHandle;
        if (renderWindow == IntPtr.Zero || !IsWindow(renderWindow))
        {
            IntPtr child = FindWindowEx(handle, IntPtr.Zero, "Microsoft.UI.Content.DesktopChildSiteBridge", null);
            renderWindowHandle = child;
            renderWindow = child != IntPtr.Zero ? child : handle;
        }
        x = y = width = height = 0;
        var origin = new Win32Point();
        if (!GetClientRect(renderWindow, out Win32Rect client) || !ClientToScreen(renderWindow, ref origin)) return false;
        x = origin.X; y = origin.Y;
        width = client.Right - client.Left; height = client.Bottom - client.Top;
        return width > 0 && height > 0;
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string? title);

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
        bitmapStream?.Dispose(); atlasStream?.Dispose();
        bitmapStream = atlasStream = null;
        bitmap = atlasBitmap = null;
        BeforeRender = null;
        FrameUpdated = MetricsUpdated = null;
        metrics = Metrics.None;
        spareScenePixels = sceneScratchPixels = stationaryUploadBuffer = atlasRowPackBuffer = null;
        surface.Children.Remove(image);
        sourceBrush.ImageSource = null;
        CompositorWindowCapture.ReleaseAll();
    }

    delegate void WinEventProc(IntPtr hook, uint kind, IntPtr window, int objectId, int childId, uint thread, uint at);
    [DllImport("user32.dll")] static extern IntPtr SetWinEventHook(uint first, uint last, IntPtr module, WinEventProc callback, uint process, uint thread, uint flags);
    [DllImport("user32.dll")] static extern bool UnhookWinEvent(IntPtr hook);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr window, uint flags);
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
}
