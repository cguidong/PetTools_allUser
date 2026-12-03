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

internal sealed partial class DesktopGlassSource
{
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

    internal void SetAuxiliaryWindowDrag(bool dragging, IntPtr draggedHwnd)
    {
        bool wasDragging = auxWindowDragging;
        auxWindowDragging = dragging;
        auxDraggedHwnd = dragging ? draggedHwnd : IntPtr.Zero;
        if (wasDragging && !dragging && !disposed && !frozen && !paused && IsActive)
        {
            if (Volatile.Read(ref windowMotionDirty) != 0 || Volatile.Read(ref backgroundFrameWanted) != 0)
            {
                WakeRendering();
                RequestFrame();
            }
        }
    }

    bool IsWindowAboveHost(IntPtr window)
    {
        if (window == IntPtr.Zero || handle == IntPtr.Zero) return false;
        int inspected = 0;
        for (IntPtr above = GetWindow(handle, 3 /* GW_HWNDPREV */);
             above != IntPtr.Zero && inspected++ < 64;
             above = GetWindow(above, 3))
        {
            if (above == window) return true;
        }
        return false;
    }

    void OnWindowEventCore(uint kind, IntPtr window, int objectId, int childId)
    {
        if (disposed || frozen || paused || !IsActive || window == IntPtr.Zero || window == handle ||
            window == Koi3DHungryFishWindow.ActiveOverlayHandle ||
            objectId != 0 || childId != 0 || !IsWindowVisible(handle) || IsIconic(handle)) return;
        // A hidden/minimized/destroyed source can have invalid or offscreen bounds.
        // Keep its removal event even when it no longer intersects the current card.
        bool knownSource = atlas != null && Array.IndexOf(atlas.SourceWindows, window) >= 0;
        // While dragging our own SettingsWindow / ReminderPreview / WelcomeGuide above MainWindow,
        // it cannot be behind the widget's glass; ignore its high-frequency move events completely.
        if (auxWindowDragging && window == auxDraggedHwnd && !knownSource && IsWindowAboveHost(window)) return;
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
        // Coalesce bursty WinEvent storms (Alt-Tab / taskbar click / maximize often emit 4-8 hooks in <10ms)
        // onto a single high-priority dispatcher turn instead of synchronously running RequestFrame inside the hook.
        if (auxWindowDragging)
        {
            double auxPaceMs = Math.Max(66.0, PacedMotionIntervalMs);
            if (!inFlight && ElapsedMsSince(lastPassStamp) >= auxPaceMs) KickBackgroundFrame();
        }
        else if (!inFlight)
        {
            double minWindowSwitchPaceMs = Math.Max(24.0, PacedMotionIntervalMs);
            if (ElapsedMsSince(lastPassStamp) >= minWindowSwitchPaceMs)
            {
                KickBackgroundFrame();
            }
            else if ((int)timer.Interval.TotalMilliseconds > motionInterval)
            {
                timer.Interval = TimeSpan.FromMilliseconds(motionInterval);
            }
        }
    }

    void KickBackgroundFrame()
    {
        if (disposed || frozen || paused || !IsActive) return;
        if (Interlocked.Exchange(ref backgroundFrameKick, 1) != 0) return;
        var priority = auxWindowDragging ? DispatcherQueuePriority.Low : DispatcherQueuePriority.High;
        dispatcher.TryEnqueue(priority, () =>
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
            if (!inFlight && ElapsedMsSince(lastPassStamp) >= PacedMotionIntervalMs) RequestFrame();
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
                // Avoid cross-process DwmGetWindowAttribute(IsCloaked) synchronously on UI thread;
                // fast local check catches close/hide/minimize immediately and worker checks cloaking.
                if (!WindowBackdropCapture.IsWindowLocallyAvailable(src))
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
            if (ElapsedMsSince(lastPassStamp) >= PacedMotionIntervalMs) RequestFrame();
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

    internal void PrepareWindowMove()
    {
        if (disposed || frozen || paused || !IsActive || visualDrag || followMovingHost || preparingWindowMove) return;
        preparingWindowMove = true;
        WakeRendering();
        if (!inFlight) RequestFrame();
    }

    internal void BeginWindowMove()
    {
        if (!TryGetHostRenderBounds(out int x, out int y, out int width, out int height)) return;
        bool hasPrewarmedWideAtlas = preparingWindowMove && atlas != null && !atlas.PendingRegion &&
            atlas.Width > width && atlas.Height > height && AtlasCovers(x, y, width, height);
        int prevUploadedVersion = uploadedVersion;
        bool prevUploadedFull = uploadedIsFullAtlas;
        preparingWindowMove = false;
        // OnRendering publishes once after the native window has moved.
        BeginVisualDrag(x, y, width, height, renderImmediately: false);
        if (hasPrewarmedWideAtlas && prevUploadedVersion == atlasVersion && prevUploadedFull)
        {
            uploadedVersion = prevUploadedVersion;
            uploadedIsFullAtlas = true;
        }
        // Keep native drag sizing unchanged; sample the live child-window origin.
        RefreshDisplayMetrics();
        fastDragLatched = false; fastDragHoldUntil = 0;
        followMovingHost = true;
        hasDirectDragPos = true;
        directDragX = x; directDragY = y; directDragW = width; directDragH = height;
        CompositorWindowCapture.HostMoving = true;
        SyncWin10TimerPrecision(true);
        motionX = x; motionY = y; motionDirectionX = motionDirectionY = 0;
        Capture();
    }

    // Receives exact physical render origin immediately after SetWindowPos so
    // CompositionSurfaceBrush.TransformMatrix commits on the exact same frame without ClientToScreen lag.
    internal void NotifyHostDragPosition(int renderX, int renderY)
    {
        if (!followMovingHost || disposed) return;
        hasDirectDragPos = true;
        directDragX = renderX;
        directDragY = renderY;
    }

    internal void EndWindowMove()
    {
        preparingWindowMove = false;
        hasDirectDragPos = false;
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
        dragSpeed = 0; dragVelXPx = 0; dragVelYPx = 0; dragSampleAt = 0;
        Volatile.Write(ref lastSceneProbeAt, 0);
        Volatile.Write(ref layoutBurstUntil, 0);
        timer.Interval = TimeSpan.FromMilliseconds(CaptureInterval);
        followMovingHost = false;
        hasDirectDragPos = false;
        CompositorWindowCapture.HostMoving = false;
        SyncWin10TimerPrecision(ScreenCaptureExperiment.IsLiveActive);
        displayedX = int.MinValue;
        // Publish a complete normal crop in this UI turn; if a DirectGPU drag atlas needs
        // stationary restaging, request a fresh pass immediately instead of waiting 50ms.
        if (!RenderLatest() && atlas is { IsDirectGpu: true } && !inFlight)
        {
            hasCapturedSceneStamp = false;
            WakeRendering();
            RequestFrame();
        }
    }

    // A scene whose source window was minimized/hidden must not stay on screen
    // while a replacement frame is pending; use fast local check on UI thread (no DWM RPC stall).
    bool HasUnavailableSource() => atlas != null && !WindowBackdropCapture.CanReuseFrameLocally(atlas);

    bool FastDrag => followMovingHost && fastDragLatched;

    long lastDragMonitorCheckAt;

    void SampleDragSpeed(int x, int y)
    {
        if (!followMovingHost) return;
        long stamp = Stopwatch.GetTimestamp();
        long now = MotionClock;
        if (now - lastDragMonitorCheckAt >= 100)
        {
            lastDragMonitorCheckAt = now;
            IntPtr mon = MonitorFromWindow(handle, 2 /* MONITOR_DEFAULTTONEAREST */);
            if (mon != IntPtr.Zero && mon != lastDragMonitor)
            {
                lastDragMonitor = mon;
                RefreshDisplayMetrics();
            }
        }
        if (dragSampleAt != 0)
        {
            double seconds = (stamp - dragSampleAt) / (double)Stopwatch.Frequency;
            if (seconds < 0.002) return;
            double instantVx = (x - dragSampleX) / seconds;
            double instantVy = (y - dragSampleY) / seconds;
            double instant = Math.Abs(instantVx) + Math.Abs(instantVy);
            double alpha = 1.0 - Math.Exp(-Math.Min(0.1, seconds) * 36.0);
            dragSpeed = dragSpeed * (1.0 - alpha) + instant * alpha;
            dragVelXPx = dragVelXPx * (1.0 - alpha) + instantVx * alpha;
            dragVelYPx = dragVelYPx * (1.0 - alpha) + instantVy * alpha;
            if (dragSpeed > FastDragSpeed) { fastDragLatched = true; fastDragHoldUntil = now + 450; }
            else if (fastDragLatched && now >= fastDragHoldUntil && dragSpeed < 850) fastDragLatched = false;
        }
        dragSampleAt = stamp; dragSampleX = x; dragSampleY = y;
    }

    // Motion samples a screen-anchored scene without waiting for the source app.

}
