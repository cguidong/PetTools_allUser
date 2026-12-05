using System;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;

namespace OffWorkWidget.WinUI;

internal sealed partial class DesktopGlassSource
{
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
            // Reuse the uploaded pixels inside the atlas. Once outside it, launch immediately when idle
            // instead of waiting an extra display interval while clamped to the old atlas edge.
            if (!AtlasCovers(x, y, w, h))
            {
                if (!inFlight || MotionClock - captureStartedAt > 350) RequestFrame();
                return;
            }
            if (ElapsedMsSince(lastCaptureStamp) >= PacedMotionIntervalMs) RequestFrame();
            return;
        }
        double baseIdle = ScreenCaptureExperiment.Enabled && DxgiDesktopCapture.IsActive ? 33.0 : CaptureInterval;
        double idleInterval = visualDrag || preparingWindowMove ||
            (ScreenCaptureExperiment.Enabled && ScreenCaptureExperiment.IsLiveActive) ? PacedMotionIntervalMs : baseIdle;
        if (ElapsedMsSince(lastCaptureStamp) >= idleInterval) RequestFrame();
    }

    async void RequestFrame()
    {
        try
        {
            if (!TryHandleInFlightOrAbandon()) return;
            if (disposed || frozen || paused || !IsActive || !IsWindowVisible(handle) || IsIconic(handle)) return;
            if (!TryBuildCaptureRequest(out var req)) return;

            inFlight = true;
            captureStartedAt = MotionClock;
            long gcPauseBefore = GlassProfile.Enabled ? (long)GC.GetTotalPauseDuration().TotalMilliseconds : 0;
            bool retryLatestBounds = false;
            Interlocked.Increment(ref activeCaptureWorkers);
            try
            {
                var captured = await Task.Run(() =>
                {
                    try { return ExecuteCaptureWorker(req); }
                    finally { Interlocked.Decrement(ref activeCaptureWorkers); }
                });
                ApplyCapturedPass(req, captured, gcPauseBefore, out retryLatestBounds);
            }
            catch (Exception ex)
            {
                if (!disposed) LastError = ex.GetType().Name;
            }
            finally
            {
                ScheduleFollowUpPass(req, retryLatestBounds);
            }
        }
        catch (Exception ex)
        {
            inFlight = false;
            if (!disposed) LastError = ex.GetType().Name;
        }
    }

    bool TryHandleInFlightOrAbandon()
    {
        // Cap total concurrent workers (including abandoned blocked passes) to prevent ThreadPool starvation
        // if a hung GDI/DXGI/PrintWindow call stalls multiple passes in a row.
        if (Volatile.Read(ref activeCaptureWorkers) >= 3)
        {
            Volatile.Write(ref backgroundFrameWanted, 1);
            return false;
        }
        // While a moving window is under the card, chain sampling passes with no
        // idle gap: the timer cadence is only a floor, not the update rate.
        if (!inFlight) return true;

        long stuck = MotionClock - captureStartedAt;
        int stuckLimit = followMovingHost ? 350 : StuckCaptureMilliseconds;
        if (stuck <= stuckLimit)
        {
            Volatile.Write(ref backgroundFrameWanted, 1);
            return false;
        }

        // PrintWindow is a synchronous cross-process message: one hung source
        // window can block the worker forever and freeze the glass on an old
        // scene. Abandon that pass and stop using blocking sources for a while.
        Interlocked.Increment(ref captureGeneration);
        inFlight = false;
        // Detach reusable worker buffers so a still-running abandoned pass can never alias
        // or overwrite the new pass's pixel/metrics buffers concurrently.
        spareScenePixels = null;
        sceneScratchPixels = null;
        directMetricsBuffer = null;
        blockingCooldownUntil = MotionClock + blockingCooldown;
        // Retrying a hung source every second would pile up blocked workers.
        blockingCooldown = Math.Min(300000, blockingCooldown * 2);
        Volatile.Write(ref backgroundFrameWanted, 0);
        try { App.RecordEvent("glass capture abandoned after " + stuck + "ms"); } catch { }
        if (HasUnavailableSource()) hasCapturedSceneStamp = false;
        return true;
    }

    bool TryBuildCaptureRequest(out CapturePassRequest req)
    {
        req = null!;
        UpdateRemoteBackdrop(triggerCapture: false);
        bool droppedUnavailable = HasUnavailableSource();
        Volatile.Write(ref backgroundFrameWanted, 0);
        int pass = Interlocked.Increment(ref captureGeneration);
        if (!TryGetRenderBounds(out int x, out int y, out int w, out int h)) return false;

        long now = MotionClock;
        SampleDragSpeed(x, y);
        // A static, complete atlas only needs geometry probing every 32ms. Moving
        // the sampling transform still happens every render, without a worker task.
        bool dxgiWin10 = ScreenCaptureExperiment.Enabled && DxgiDesktopCapture.IsActive;
        bool gdiWin10Fallback = ScreenCaptureExperiment.Enabled && !DxgiDesktopCapture.IsActive;
        int movingMargin = GlassDragPrefetchPolicy.ComputeMovingMarginPx(dxgiWin10, gdiWin10Fallback);
        int edgeGuard = GlassDragPrefetchPolicy.ComputeEdgeGuardPx(dragSpeed, movingMargin);
        int screenLeft = GetSystemMetrics(76), screenTop = GetSystemMetrics(77);
        int screenRight = screenLeft + GetSystemMetrics(78), screenBottom = screenTop + GetSystemMetrics(79);
        bool usingScreenCapture = ScreenCaptureExperiment.Enabled || ScreenCaptureExperiment.RemoteEnabled;

        if (usingScreenCapture)
        {
            // During active drag on Win10, reuse the uploaded atlas at full native Hz via GPU transform
            // until the card approaches the velocity-scaled prefetch runway or live refresh window elapses.
            if (!GlassModeConfirmationPending && followMovingHost && atlas != null &&
                !atlas.PendingRegion && AtlasCovers(x, y, w, h))
            {
                bool comfortablyInside = GlassDragPrefetchPolicy.IsComfortablyInside(
                    x, y, w, h, atlasX, atlasY, atlas.Width, atlas.Height,
                    screenLeft, screenTop, screenRight, screenBottom, edgeGuard);
                int dragReuseMs = ScreenCaptureExperiment.IsLiveActive ? (dxgiWin10 ? 33 : 80) : 250;
                if (comfortablyInside && Volatile.Read(ref windowMotionDirty) == 0 &&
                    MotionClock - lastCaptureAt < dragReuseMs)
                    return false;
            }
        }
        else if (!GlassModeConfirmationPending && followMovingHost && hasCapturedSceneStamp && atlas != null && !atlas.PendingRegion &&
            AtlasCovers(x, y, w, h) && Volatile.Read(ref windowMotionDirty) == 0 &&
            now >= Volatile.Read(ref layoutBurstUntil) &&
            CompositorWindowCapture.Revision == capturedContentRevision)
        {
            bool comfortablyInside = GlassDragPrefetchPolicy.IsComfortablyInside(
                x, y, w, h, atlasX, atlasY, atlas.Width, atlas.Height,
                screenLeft, screenTop, screenRight, screenBottom, edgeGuard);
            if (comfortablyInside &&
                MotionClock - lastCaptureAt < (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? 160 : 250))
                return false;
        }
        if (preparingWindowMove && !followMovingHost &&
            MotionClock - lastCaptureAt < motionInterval) return false;

        if (followMovingHost) ObserveWindowMotion(x, y);
        int margin = followMovingHost || preparingWindowMove ? movingMargin : visualDrag ? CaptureMargin : 0;
        var (leadX, leadY) = followMovingHost
            ? GlassDragPrefetchPolicy.ComputeVelocityLeadPx(dragVelXPx, dragVelYPx, motionDirectionX, motionDirectionY, movingMargin)
            : (0, 0);

        // On multi-monitor Win10 DXGI, clamp the drag prefetch margin to the card's own monitor whenever the card
        // itself sits wholly on one monitor, eliminating 256<->144px DXGI teardown ping-pong near monitor seams.
        int clampLeft = screenLeft, clampTop = screenTop, clampRight = screenRight, clampBottom = screenBottom;
        if (dxgiWin10 && followMovingHost)
        {
            IntPtr mon = MonitorFromWindow(handle, 2 /* MONITOR_DEFAULTTONEAREST */);
            if (mon != IntPtr.Zero)
            {
                var mi = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
                if (GetMonitorInfoW(mon, ref mi) &&
                    x >= mi.Monitor.Left && y >= mi.Monitor.Top &&
                    x + w <= mi.Monitor.Right && y + h <= mi.Monitor.Bottom)
                {
                    clampLeft = mi.Monitor.Left; clampTop = mi.Monitor.Top;
                    clampRight = mi.Monitor.Right; clampBottom = mi.Monitor.Bottom;
                }
            }
        }

        int left = Math.Min(x, Math.Max(clampLeft, x + leadX - margin));
        int top = Math.Min(y, Math.Max(clampTop, y + leadY - margin));
        int right = Math.Max(x + w, Math.Min(clampRight, x + w + leadX + margin));
        int bottom = Math.Max(y + h, Math.Min(clampBottom, y + h + leadY + margin));
        if (right <= left || bottom <= top) return false;

        // Keep the scene screen-anchored ONLY while the card stays comfortably inside the velocity-scaled
        // edgeGuard (matching the reuse check above so fast flings never cancel their own early prefetch!).
        if (followMovingHost && atlas != null &&
            GlassDragPrefetchPolicy.CanKeepAnchoredDragAtlas(
                x, y, w, h, atlasX, atlasY, atlas.Width, atlas.Height,
                clampLeft, clampTop, clampRight, clampBottom, edgeGuard))
        {
            left = atlasX; top = atlasY;
            right = left + atlas.Width; bottom = top + atlas.Height;
        }

        int motionPad = followMovingHost || visualDrag ? 0 : 48;
        motionBounds = new Win32Rect { Left = left - motionPad, Top = top - motionPad, Right = right + motionPad, Bottom = bottom + motionPad };
        bool motionHint = Interlocked.Exchange(ref windowMotionDirty, 0) != 0;
        lastPassStart = now;
        lastPassStamp = Stopwatch.GetTimestamp();
        if (motionHint) GlassProfile.Event("window-motion-consumed");

        // Keep immutable published pixels separate from the reusable worker buffers.
        var outputBuffer = spareScenePixels;
        var scratchBuffer = sceneScratchPixels;
        var metricsBuffer = directMetricsBuffer;
        spareScenePixels = null;
        sceneScratchPixels = null;
        directMetricsBuffer = null;

        bool movingScene = followMovingHost;
        bool inBlockingCooldown = MotionClock < blockingCooldownUntil;
        bool stageFullAtlasOnWorker = visualDrag || movingScene;
        var activePresenter = presenter;
        bool atlasMissingCard = !AtlasCovers(x, y, w, h);
        int pendingGraceMs = (visualDrag && atlasMissingCard) ? DragPendingFillAfterMilliseconds : PendingFillAfterMilliseconds;
        if (!visualDrag && pendingReason?.StartsWith("empty-wgc:", StringComparison.Ordinal) == true)
            pendingGraceMs = 80;
        int metricsIntervalMs = visualDrag ? DragMetricsRefreshMilliseconds : MetricsRefreshMilliseconds;
        bool metricsElapsed = lastMetricsAt == 0 || MotionClock - lastMetricsAt >= metricsIntervalMs;

        req = new CapturePassRequest
        {
            Pass = pass,
            PreviousAtlasPassId = atlasPassId,
            Left = left,
            Top = top,
            Right = right,
            Bottom = bottom,
            CardX = x,
            CardY = y,
            CardWidth = w,
            CardHeight = h,
            PreviousAtlasX = atlasX,
            PreviousAtlasY = atlasY,
            WorkerMinBackingW = stageFullAtlasOnWorker ? Math.Min(Math.Max(right - left, screenRight - screenLeft), w + movingMargin * 2) : w,
            WorkerMinBackingH = stageFullAtlasOnWorker ? Math.Min(Math.Max(bottom - top, screenBottom - screenTop), h + movingMargin * 2) : h,
            DroppedUnavailable = droppedUnavailable,
            MotionHint = motionHint,
            CompareScene = left == atlasX && top == atlasY,
            MovingScene = movingScene,
            InBlockingCooldown = inBlockingCooldown,
            AvoidBlockingSources = movingScene || preparingWindowMove || MotionClock < backgroundLayoutUntil || inBlockingCooldown,
            CapturedStamp = hasCapturedSceneStamp && !GlassModeConfirmationPending,
            PreviousLayout = capturedLayoutStamp,
            PreviousContent = capturedContentRevision,
            StartingContentRevision = CompositorWindowCapture.Revision,
            RecentlyCaptured = MotionClock - lastCaptureAt < CaptureInterval,
            PendingGraceExpired = pendingSince != 0 && MotionClock - pendingSince >= pendingGraceMs,
            AtlasMissingCard = atlasMissingCard,
            SampleMetrics = (!movingScene && MotionClock >= backgroundMotionUntil) || metricsElapsed,
            MetricsIntervalElapsed = metricsElapsed,
            PresenterSynced = activePresenter is { HasPublishedSurface: true } && uploadedVersion == atlasVersion && stagedVersion == 0,
            StageFullAtlasOnWorker = stageFullAtlasOnWorker,
            Previous = atlas,
            OutputBuffer = outputBuffer,
            ScratchBuffer = scratchBuffer,
            MetricsBuffer = metricsBuffer,
            Regions = Volatile.Read(ref analysisRegions),
            ActivePresenter = activePresenter
        };
        return true;
    }

    void ApplyCapturedPass(CapturePassRequest req, CapturePassResult captured, long gcPauseBefore, out bool retryLatestBounds)
    {
        retryLatestBounds = false;
        // An abandoned pass must never publish: its scene is older than the pass that replaced it.
        if (req.Pass != captureGeneration) return;
        directMetricsBuffer = captured.MetricsBuf;
        if (disposed || frozen || paused || !IsActive)
        {
            RecycleWorkerBuffers(captured.Output, captured.Scratch);
            return;
        }
        if (!TryGetRenderBounds(out int latestX, out int latestY, out int latestWidth, out int latestHeight))
        {
            RecycleWorkerBuffers(captured.Output, captured.Scratch);
            return;
        }
        if (followMovingHost && captured.Frame.Success && captured.Frame.PendingRegion &&
            AtlasCovers(latestX, latestY, latestWidth, latestHeight))
        {
            // A stationary capture may have started just before the first move; only discard
            // if the existing complete atlas still covers the card's live position.
            spareScenePixels = captured.Frame.PixelsBGRA.Length > 0 ? captured.Frame.PixelsBGRA : captured.Output;
            sceneScratchPixels = captured.Scratch;
            retryLatestBounds = true;
            return;
        }

        bool movedDuringCapture = latestX != req.CardX || latestY != req.CardY ||
            latestWidth != req.CardWidth || latestHeight != req.CardHeight;
        // Validate against the live position even if the pointer was released while awaiting capture.
        // This must precede metrics, backoff, and the unchanged-scene early return.
        if ((captured.Frame.Success && !WindowBackdropCapture.FrameCovers(captured.Frame,
                latestX, latestY, latestWidth, latestHeight)) ||
            (!captured.Frame.Success && movedDuringCapture))
        {
            if (!captured.Frame.Success && captured.Frame.PendingRegion) MarkPending("hold");
            spareScenePixels = (!captured.Skipped && captured.Frame.Success && captured.Frame.PixelsBGRA.Length > 0)
                ? captured.Frame.PixelsBGRA
                : captured.Output;
            sceneScratchPixels = captured.Scratch;
            retryLatestBounds = true;
            return;
        }

        // Avoid running pixel luminance scans synchronously on the UI thread during high-Hz drag.
        // IMPORTANT: Do NOT write `metrics` yet! Only commit `metrics` after pixels are verified
        // presented on screen so text ink can never flip ahead of a failed/skipped present.
        var currentAnalysis = captured.Analysis;
        bool metricsChanged = currentAnalysis != null && currentAnalysis.Differs(Volatile.Read(ref metrics));
        GlassProfile.Capture(captured.ComposeMs, captured.MetricsMs, captured.LayoutMs, captured.Probed,
            captured.Pending, captured.Unchanged, captured.Skipped, captured.Frame.CapturedWindows);
        if (GlassProfile.Enabled && (captured.ComposeMs > 20 || captured.LayoutMs > 20))
        {
            long gcPause = (long)GC.GetTotalPauseDuration().TotalMilliseconds - gcPauseBefore;
            GlassProfile.Event($"capture-slow compose={captured.ComposeMs:F0} layout={captured.LayoutMs:F0} gc={gcPause} windows={captured.Frame.CapturedWindows} pending={captured.Pending}");
        }

        if (captured.BlackBoxCutout)
        {
            RecycleWorkerBuffers(captured.Output, captured.Scratch);
            retryLatestBounds = HandleWin10BlackBoxCutout();
            return;
        }
        if (!captured.Skipped && captured.Frame.Success)
            win10BlackBoxRetryCount = 0;

        if (captured.Skipped)
        {
            RecycleWorkerBuffers(captured.Output, captured.Scratch);
            if (currentAnalysis != null)
            {
                lastMetricsAt = MotionClock;
                Volatile.Write(ref metrics, currentAnalysis);
                if (metricsChanged) MetricsUpdated?.Invoke();
            }
            return;
        }

        lastCaptureAt = MotionClock;
        lastCaptureStamp = Stopwatch.GetTimestamp();
        var frame = captured.Frame;
        if (disposed || frozen || !IsActive)
        {
            RecycleWorkerBuffers(captured.Output, captured.Scratch);
            return;
        }
        if (!frame.Success)
        {
            // Recycle reusable worker buffers even on PendingRegion / torn-scene retries so
            // ultra-fast dragging never churns hundreds of MBs of transient LOH arrays.
            RecycleWorkerBuffers(captured.Output, captured.Scratch);
            HandleFailedCaptureFrame(frame);
            return;
        }

        UpdatePendingState(frame);
        bool enteredTransparentMode = ConfirmGlassMode(captured.UsedOcclusionFallback, frame.PendingRegion, frame.PrintSnapshotTimestamp);
        lastCaptureCompletedUtc = DateTime.UtcNow;
        blockingCooldown = BlockingCooldownMilliseconds;
        lastPublishAt = MotionClock;

        // Static captures often contain the same compositor snapshot. Recycle
        // the unconsumed result or old scene without reuploading unchanged pixels.
        var previous = req.Previous;
        if (previous != null && previous.PixelsBGRA.Length > 0) spareScenePixels = previous.PixelsBGRA;
        sceneScratchPixels = captured.Scratch;

        // Moving does not invalidate this snapshot: each pixel has a screen position.
        atlas = frame; // Adopt current source/layout metadata even when pixels are identical.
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
            atlasX = req.Left; atlasY = req.Top;
            atlasVersion++;
            atlasPassId = req.Pass;
            if (captured.StagedOnWorker && (req.StageFullAtlasOnWorker || !movedDuringCapture))
            {
                stagedVersion = atlasVersion;
                stagedIsFullAtlas = req.StageFullAtlasOnWorker;
            }
            else
            {
                stagedVersion = 0;
            }
        }
        capturedContentRevision = captured.SceneContent;
        if (followMovingHost)
        {
            capturedLayoutStamp = captured.SceneLayout;
            hasCapturedSceneStamp = !frame.PendingRegion;
        }
        else hasCapturedSceneStamp = false;
        CapturedWindows = frame.CapturedWindows;

        SyncIdleCaptureCadence(frame);
        LastError = null;

        // During active drag (visualDrag), let the live VSync OnRendering tick (immediately after
        // SetWindowPos) present the newly adopted atlas in phase so UploadedAtlasThisFrame stays synced
        // with effects and we never issue out-of-phase DComp commits between VSync ticks.
        // Stationary captures publish right away on UI continuation for minimum background-crossing latency.
        if (!captured.Unchanged || req.DroppedUnavailable || uploadedVersion != atlasVersion)
        {
            if (visualDrag && rendering)
            {
                if (currentAnalysis != null)
                {
                    lastMetricsAt = MotionClock;
                    Volatile.Write(ref metrics, currentAnalysis);
                    if (metricsChanged)
                    {
                        lastAppearanceAtlasVersion = atlasVersion;
                        MetricsUpdated?.Invoke();
                    }
                }
            }
            else
            {
                bool rendered = RenderLatest(currentAnalysis);
                if (rendered && metricsChanged && (visualDrag || MotionClock < backgroundMotionUntil))
                {
                    lastAppearanceAtlasVersion = atlasVersion;
                    MetricsUpdated?.Invoke();
                }
            }
        }
        else if (currentAnalysis != null && presenter is { HasPublishedSurface: true } && uploadedVersion == atlasVersion)
        {
            lastMetricsAt = MotionClock;
            Volatile.Write(ref metrics, currentAnalysis);
            if (metricsChanged)
            {
                lastAppearanceAtlasVersion = atlasVersion;
                MetricsUpdated?.Invoke();
            }
        }
        if (enteredTransparentMode)
        {
            FrameUpdated?.Invoke();
            App.RecordEvent("glass-mode=pure-transparent-fallback");
        }
        if (glassRestoreConfirmed &&
            (displayedX != latestX || displayedY != latestY || displayedWidth != latestWidth ||
             displayedHeight != latestHeight || !TryFinishGlassRestore())) WakeRendering();
    }

    bool ConfirmGlassMode(bool occluded, bool pendingRegion, long snapshotAt)
    {
        // A contrary or incomplete sample cancels the candidate. Waiting a short
        // elapsed time makes confirmation independent of the capture/display rate.
        if (occluded == usingOcclusionFallback || (!occluded && pendingRegion))
        {
            ResetGlassModeConfirmation();
            return false;
        }
        if (glassRestoreConfirmed) return false;
        long now = MotionClock;
        if (glassModeCandidateSince < 0)
        {
            glassModeCandidateSince = now;
            glassModeCandidateSnapshot = snapshotAt;
        }
        // Multiple crops from the same PrintWindow bitmap are still one observation.
        if ((!occluded || IsReady) && snapshotAt > 0 && snapshotAt <= glassModeCandidateSnapshot) return false;
        if (!occluded)
        {
            glassRestoreConfirmed = now - glassModeCandidateSince >= GlassRestoreStableMilliseconds;
            return false;
        }
        if (IsReady && now - glassModeCandidateSince < GlassEnterStableMilliseconds) return false;
        ResetGlassModeConfirmation();
        usingOcclusionFallback = true;
        return true;
    }

    void ResetGlassModeConfirmation()
    {
        glassModeCandidateSince = -1;
        glassModeCandidateSnapshot = 0;
        glassRestoreConfirmed = false;
    }

    bool TryFinishGlassRestore()
    {
        // Never uncover the last occlusion texture while a clean frame is still queued.
        if (!glassRestoreConfirmed || LastError != null || uploadedVersion != atlasVersion ||
            uploadedIsFullAtlas != visualDrag || displayedX == int.MinValue ||
            presenter?.HasPublishedSurface != true) return false;
        ResetGlassModeConfirmation();
        usingOcclusionFallback = false;
        FrameUpdated?.Invoke();
        App.RecordEvent("glass-mode=liquid-glass-restored");
        return true;
    }

    void HandleFailedCaptureFrame(WindowBackdropCapture.Frame frame)
    {
        ResetGlassModeConfirmation();
        if (!frame.PendingRegion)
        {
            bool wasReady = LastError == null;
            LastError = frame.Error;
            // Notify MainWindow so it can immediately switch to glassFallback on GPU device loss / black capture.
            if (wasReady) FrameUpdated?.Invoke();
            return;
        }
        MarkPending("hold");
        pendingStreak++;
        backgroundMotionUntil = Math.Max(backgroundMotionUntil, MotionClock + BackgroundMotionHoldMs);
        WakeRendering();
        if (pendingStreak == 50)
        {
            try { App.RecordEvent("glass pending x50 (holding previous scene) reason=" + (pendingReason ?? "-")); } catch { }
        }
    }

    void UpdatePendingState(WindowBackdropCapture.Frame frame)
    {
        if (frame.PendingRegion)
        {
            MarkPending("fallback");
            if (!pendingFillLogged)
            {
                pendingFillLogged = true;
                try { App.RecordEvent("glass pending fill reason=" + (pendingReason ?? "-")); } catch { }
            }
            pendingStreak++;
            if (pendingReason != null &&
                ((pendingReason.StartsWith("empty-wgc:", StringComparison.Ordinal) && pendingStreak >= 2) ||
                 (pendingReason.StartsWith("starting:", StringComparison.Ordinal) && pendingSince != 0 && MotionClock - pendingSince >= 1500)))
            {
                TryPromoteWin11AutoDxgi(WindowBackdropCapture.LastPendingWindow, pendingReason);
            }
            return;
        }
        if (pendingSince != 0 && (pendingHoldLogged || pendingFillLogged))
        {
            try { App.RecordEvent("glass pending resolved after " + (MotionClock - pendingSince) + "ms reason=" + (pendingReason ?? "-")); } catch { }
        }
        pendingSince = 0;
        pendingReason = null;
        pendingHoldLogged = false;
        pendingFillLogged = false;
        pendingStreak = 0;
    }

    void SyncIdleCaptureCadence(WindowBackdropCapture.Frame frame)
    {
        if (followMovingHost || visualDrag || preparingWindowMove) return;

        bool win10Live = ScreenCaptureExperiment.Enabled && (frame.LiveUpdates || ScreenCaptureExperiment.IsLiveActive);
        SyncWin10TimerPrecision(followMovingHost || win10Live);
        if (win10Live)
        {
            WakeRendering();
        }
        else if (!rendering)
        {
            var interval = TimeSpan.FromMilliseconds(ScreenCaptureExperiment.Enabled
                ? (DxgiDesktopCapture.IsActive ? 33 : CaptureInterval)
                : IdleWindowCaptureInterval(frame.LiveUpdates));
            if (timer.Interval != interval) timer.Interval = interval;
        }
    }

    void ScheduleFollowUpPass(CapturePassRequest req, bool retryLatestBounds)
    {
        if (req.Pass != captureGeneration) return;

        inFlight = false;
        if (retryLatestBounds && !disposed && !frozen && !paused && IsActive)
        {
            if (visualDrag && rendering)
            {
                // Let the live VSync OnRendering tick consume the updated bounds in phase with SetWindowPos
                // instead of spinning an unthrottled UI-thread capture loop during rapid drag.
                Volatile.Write(ref backgroundFrameWanted, 1);
            }
            else
            {
                surface.DispatcherQueue.TryEnqueue(RequestFrame);
            }
            return;
        }
        if (disposed || frozen || paused || !IsActive) return;
        if (GlassModeConfirmationPending && timer.Interval.TotalMilliseconds > GlassModeProbeInterval)
            timer.Interval = TimeSpan.FromMilliseconds(GlassModeProbeInterval);
        if (Volatile.Read(ref backgroundFrameWanted) == 0) return;

        bool needsFollowUp =
            (followMovingHost && (!TryGetRenderBounds(out int cx, out int cy, out int cw, out int ch) || !AtlasCovers(cx, cy, cw, ch))) ||
            (!visualDrag && (MotionClock < backgroundMotionUntil || Volatile.Read(ref windowMotionDirty) != 0 ||
            CompositorWindowCapture.Revision != capturedContentRevision || CompositorWindowCapture.Revision != req.StartingContentRevision ||
            ScreenCaptureExperiment.Enabled));
        if (!needsFollowUp) return;

        if (ElapsedMsSince(lastPassStamp) >= PacedMotionIntervalMs)
        {
            surface.DispatcherQueue.TryEnqueue(DispatcherQueuePriority.High, RequestFrame);
        }
        else
        {
            // Fast <motionInterval capture finished while a newer window/content change arrived:
            // never drop backgroundFrameWanted; keep rendering awake and timer hot so the very next
            // tick consumes the pending scene cleanly.
            backgroundMotionUntil = Math.Max(backgroundMotionUntil, MotionClock + Math.Max(motionInterval * 4, 80));
            WakeRendering();
            if ((int)timer.Interval.TotalMilliseconds > motionInterval)
                timer.Interval = TimeSpan.FromMilliseconds(motionInterval);
        }
    }

    void RecycleWorkerBuffers(byte[]? output, byte[]? scratch)
    {
        if (!ReferenceEquals(output, atlas?.PixelsBGRA)) spareScenePixels = output;
        sceneScratchPixels = scratch;
    }
}
