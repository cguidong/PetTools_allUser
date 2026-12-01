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
        }
        if (disposed || frozen || paused || !IsActive || !IsWindowVisible(handle) || IsIconic(handle)) return;
        UpdateRemoteBackdrop(triggerCapture: false);
        bool droppedUnavailable = HasUnavailableSource();
        Volatile.Write(ref backgroundFrameWanted, 0);
        int pass = Interlocked.Increment(ref captureGeneration);
        if (!TryGetRenderBounds(out int x, out int y, out int w, out int h)) return;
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
            if (followMovingHost && atlas != null && !atlas.PendingRegion && AtlasCovers(x, y, w, h))
            {
                bool comfortablyInside = GlassDragPrefetchPolicy.IsComfortablyInside(
                    x, y, w, h, atlasX, atlasY, atlas.Width, atlas.Height,
                    screenLeft, screenTop, screenRight, screenBottom, edgeGuard);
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
            bool comfortablyInside = GlassDragPrefetchPolicy.IsComfortablyInside(
                x, y, w, h, atlasX, atlasY, atlas.Width, atlas.Height,
                screenLeft, screenTop, screenRight, screenBottom, edgeGuard);
            if (comfortablyInside &&
                MotionClock - lastCaptureAt < (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000) ? 160 : 250))
                return;
        }
        if (preparingWindowMove && !followMovingHost &&
            MotionClock - lastCaptureAt < motionInterval) return;
        if (followMovingHost) ObserveWindowMotion(x, y);
        int margin = followMovingHost || preparingWindowMove ? movingMargin : visualDrag ? CaptureMargin : 0;
        int marginX = margin;
        int marginY = margin;
        int leadX = followMovingHost ? motionDirectionX * (movingMargin / 2) : 0;
        int leadY = followMovingHost ? motionDirectionY * (movingMargin / 2) : 0;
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
        var metricsBuffer = directMetricsBuffer;
        spareScenePixels = null;
        sceneScratchPixels = null;
        directMetricsBuffer = null;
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
        var activePresenter = presenter;
        bool presenterSynced = activePresenter is { HasPublishedSurface: true } && uploadedVersion == atlasVersion && stagedVersion == 0;
        bool stageFullAtlasOnWorker = visualDrag || movingScene;
        int workerMinBackingW = stageFullAtlasOnWorker ? Math.Min(Math.Max(right - left, screenRight - screenLeft), cardWidth + movingMargin * 2) : cardWidth;
        int workerMinBackingH = stageFullAtlasOnWorker ? Math.Min(Math.Max(bottom - top, screenBottom - screenTop), cardHeight + movingMargin * 2) : cardHeight;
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
                        Metrics? skippedMetrics = null;
                        if (sampleMetrics)
                        {
                            if (!previous.IsDirectGpu)
                            {
                                skippedMetrics = ComputeMetrics(previous.PixelsBGRA, previous.Width, previous.Height,
                                    previousAtlasX, previousAtlasY, cardX, cardY, cardWidth, cardHeight, regions);
                            }
                            else if (activePresenter != null &&
                                activePresenter.TryReadStagedRegion(cardX - previousAtlasX, cardY - previousAtlasY, cardWidth, cardHeight, ref metricsBuffer, atlasPassId) &&
                                metricsBuffer != null)
                            {
                                skippedMetrics = ComputeMetrics(metricsBuffer, cardWidth, cardHeight,
                                    cardX, cardY, cardX, cardY, cardWidth, cardHeight, regions);
                            }
                        }
                        return (Frame: previous, Unchanged: true, Output: outputBuffer, Scratch: scratchBuffer, MetricsBuf: metricsBuffer, Skipped: true,
                            ComposeMs: skippedCompose, Pending: false, LayoutMs: layoutMs, Probed: layoutProbed,
                            Analysis: skippedMetrics, MetricsMs: GlassProfile.Ms(skippedMetricsStarted), StagedOnWorker: false);
                    }
                }
                int captureW = right - left;
                int captureH = bottom - top;
                // Zero-readback VRAM-to-VRAM WGC fast path: when a single verified-opaque WGC window
                // 100% covers the target capture region, copy directly in VRAM with ZERO CPU pixel touching!
                if (activePresenter is { CanStageOffUiThread: true } &&
                    WindowBackdropCapture.TryAcquireDirectGpuCandidate(handle, left, top, captureW, captureH,
                        layoutProbed ? sceneLayout : null, out var gpuCandidate))
                {
                    using (gpuCandidate)
                    {
                        bool gpuUnchanged = compareScene && previous is { IsDirectGpu: true } &&
                            presenterSynced &&
                            previous.Width == captureW && previous.Height == captureH &&
                            previous.SourceWindows.Length == 1 && previous.SourceWindows[0] == gpuCandidate.Window &&
                            previous.DirectGpuSerial == gpuCandidate.GpuSerial;
                        bool gpuStaged = false;
                        bool gpuOk = gpuUnchanged;
                        if (!gpuUnchanged && pass == Volatile.Read(ref captureGeneration))
                        {
                            if (stageFullAtlasOnWorker)
                            {
                                gpuStaged = activePresenter.StageGpuSurface(gpuCandidate.Lease.Surface,
                                    gpuCandidate.SrcX, gpuCandidate.SrcY, captureW, captureH,
                                    workerMinBackingW, workerMinBackingH, pass);
                            }
                            else if (cardX >= left && cardY >= top && cardX + cardWidth <= left + captureW && cardY + cardHeight <= top + captureH)
                            {
                                gpuStaged = activePresenter.StageGpuSurface(gpuCandidate.Lease.Surface,
                                    gpuCandidate.SrcX + (cardX - left), gpuCandidate.SrcY + (cardY - top),
                                    cardWidth, cardHeight, workerMinBackingW, workerMinBackingH, pass);
                            }
                            gpuOk = gpuStaged;
                        }
                        if (gpuOk)
                        {
                            if (GlassProfile.Enabled && gpuStaged) GlassProfile.Event("direct-gpu-copy");
                            double gpuComposeMs = GlassProfile.Ms(composeStarted);
                            long gpuMetricsStarted = GlassProfile.Timestamp();
                            Metrics? gpuAnalysis = null;
                            if (sampleMetrics)
                            {
                                int readX = stageFullAtlasOnWorker ? cardX - left : 0;
                                int readY = stageFullAtlasOnWorker ? cardY - top : 0;
                                int readExpectedPass = gpuStaged ? pass : atlasPassId;
                                if (activePresenter.TryReadStagedRegion(readX, readY, cardWidth, cardHeight, ref metricsBuffer, readExpectedPass) &&
                                    metricsBuffer != null)
                                {
                                    gpuAnalysis = ComputeMetrics(metricsBuffer, cardWidth, cardHeight,
                                        cardX, cardY, cardX, cardY, cardWidth, cardHeight, regions);
                                }
                            }
                            var gpuFrame = new WindowBackdropCapture.Frame
                            {
                                Width = captureW,
                                Height = captureH,
                                PixelsBGRA = Array.Empty<byte>(),
                                CapturedWindows = 1,
                                ScreenX = left,
                                ScreenY = top,
                                LiveUpdates = true,
                                LayoutStamp = gpuCandidate.LayoutStamp,
                                SourceWindows = new[] { gpuCandidate.Window },
                                IsDirectGpu = true,
                                DirectGpuSerial = gpuCandidate.GpuSerial
                            };
                            return (Frame: gpuFrame, Unchanged: gpuUnchanged, Output: outputBuffer, Scratch: scratchBuffer, MetricsBuf: metricsBuffer, Skipped: false,
                                ComposeMs: gpuComposeMs, Pending: false, LayoutMs: layoutMs, Probed: layoutProbed,
                                Analysis: gpuAnalysis, MetricsMs: GlassProfile.Ms(gpuMetricsStarted), StagedOnWorker: gpuStaged);
                        }
                    }
                }
                int byteCount = checked(captureW * captureH * 4);
                var reusableOut = outputBuffer?.Length == byteCount ? outputBuffer : new byte[byteCount];
                var scratch = scratchBuffer?.Length != byteCount ? new byte[byteCount] : scratchBuffer;
                // A look-ahead crop can change while the displayed card is still covered by the
                // previous complete texture. Hold it during GPU warm-up instead of flashing lower layers.
                var fresh = WindowBackdropCapture.CaptureAt(handle, left, top, captureW, captureH,
                    reusableOut, scratch, preservePendingScene: true, avoidBlockingSources: avoidBlockingSources,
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
                bool unchanged = compareScene && fresh.Success && previous != null && !previous.IsDirectGpu &&
                    fresh.Width == previous.Width && fresh.Height == previous.Height &&
                    PixelsEqualFast(fresh.PixelsBGRA, previous.PixelsBGRA);
                bool stagedOnWorker = false;
                if (fresh.Success && !unchanged && activePresenter is { CanStageOffUiThread: true } &&
                    pass == Volatile.Read(ref captureGeneration))
                {
                    // Upload directly to the D3D11 backing texture OFF the UI thread.
                    // Pass-id gating inside CompositionSwapChainPresenter ensures an abandoned older pass
                    // can never overwrite a newer pass's staged pixels during rapid black/white switching.
                    if (stageFullAtlasOnWorker)
                    {
                        stagedOnWorker = activePresenter.StagePixels(fresh.PixelsBGRA, fresh.Width, fresh.Height,
                            0, 0, fresh.Width, fresh.Height, workerMinBackingW, workerMinBackingH, pass);
                    }
                    else if (cardX >= left && cardY >= top && cardX + cardWidth <= left + fresh.Width && cardY + cardHeight <= top + fresh.Height)
                    {
                        stagedOnWorker = activePresenter.StagePixels(fresh.PixelsBGRA, fresh.Width, fresh.Height,
                            cardX - left, cardY - top, cardWidth, cardHeight, workerMinBackingW, workerMinBackingH, pass);
                    }
                }
                return (Frame: fresh, Unchanged: unchanged, Output: reusableOut, Scratch: scratch, MetricsBuf: metricsBuffer, Skipped: false,
                    ComposeMs: composeMs, Pending: fresh.PendingRegion, LayoutMs: layoutMs, Probed: layoutProbed,
                    Analysis: analysis, MetricsMs: metricsMs, StagedOnWorker: stagedOnWorker);
            });
            // An abandoned pass must never publish: its scene is older than the
            // pass that replaced it.
            if (pass != captureGeneration) return;
            directMetricsBuffer = captured.MetricsBuf;
            if (disposed || frozen || paused || !IsActive)
            {
                if (!ReferenceEquals(captured.Output, atlas?.PixelsBGRA)) spareScenePixels = captured.Output;
                sceneScratchPixels = captured.Scratch;
                return;
            }
            if (!TryGetRenderBounds(out int latestX, out int latestY, out int latestWidth, out int latestHeight))
            {
                if (!ReferenceEquals(captured.Output, atlas?.PixelsBGRA)) spareScenePixels = captured.Output;
                sceneScratchPixels = captured.Scratch;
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
            bool movedDuringCapture = latestX != cardX || latestY != cardY ||
                latestWidth != cardWidth || latestHeight != cardHeight;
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
            var currentAnalysis = movedDuringCapture && FastDrag ? null : captured.Analysis;
            bool metricsChanged = currentAnalysis != null && currentAnalysis.Differs(Volatile.Read(ref metrics));
            GlassProfile.Capture(captured.ComposeMs, captured.MetricsMs, captured.LayoutMs, captured.Probed,
                captured.Pending, captured.Unchanged, captured.Skipped, captured.Frame.CapturedWindows);
            if (GlassProfile.Enabled && (captured.ComposeMs > 20 || captured.LayoutMs > 20))
            {
                long gcPause = (long)GC.GetTotalPauseDuration().TotalMilliseconds - gcPauseBefore;
                GlassProfile.Event($"capture-slow compose={captured.ComposeMs:F0} layout={captured.LayoutMs:F0} gc={gcPause} windows={captured.Frame.CapturedWindows} pending={captured.Pending}");
            }
            if (captured.Skipped)
            {
                if (!ReferenceEquals(captured.Output, atlas?.PixelsBGRA)) spareScenePixels = captured.Output;
                sceneScratchPixels = captured.Scratch;
                if (currentAnalysis != null)
                {
                    lastMetricsAt = MotionClock;
                    Volatile.Write(ref metrics, currentAnalysis);
                    if (metricsChanged) MetricsUpdated?.Invoke();
                }
                return;
            }
            lastCaptureAt = MotionClock;
            var frame = captured.Frame;
            if (disposed || frozen || !IsActive)
            {
                if (!ReferenceEquals(captured.Output, atlas?.PixelsBGRA)) spareScenePixels = captured.Output;
                sceneScratchPixels = captured.Scratch;
                return;
            }
            if (!frame.Success)
            {
                // Recycle reusable worker buffers even on PendingRegion / torn-scene retries so
                // ultra-fast dragging never churns hundreds of MBs of transient LOH arrays.
                if (!ReferenceEquals(captured.Output, atlas?.PixelsBGRA)) spareScenePixels = captured.Output;
                sceneScratchPixels = captured.Scratch;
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
                    backgroundMotionUntil = Math.Max(backgroundMotionUntil, MotionClock + BackgroundMotionHoldMs);
                    WakeRendering();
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
            if (previous != null && previous.PixelsBGRA.Length > 0) spareScenePixels = previous.PixelsBGRA;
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
                atlasPassId = pass;
                if (captured.StagedOnWorker && (stageFullAtlasOnWorker || !movedDuringCapture))
                {
                    stagedVersion = atlasVersion;
                    stagedIsFullAtlas = stageFullAtlasOnWorker;
                }
                else
                {
                    stagedVersion = 0;
                }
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
            // Metrics are committed atomically inside RenderLatest() ONLY when Commit() succeeds.
            if (!captured.Unchanged || droppedUnavailable || uploadedVersion != atlasVersion)
            {
                bool rendered = RenderLatest(currentAnalysis);
                if (rendered && metricsChanged && (visualDrag || MotionClock < backgroundMotionUntil))
                {
                    lastAppearanceAtlasVersion = atlasVersion;
                    MetricsUpdated?.Invoke();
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
                    (!visualDrag && (MotionClock < backgroundMotionUntil || Volatile.Read(ref windowMotionDirty) != 0 ||
                    CompositorWindowCapture.Revision != capturedContentRevision || CompositorWindowCapture.Revision != startingContentRevision ||
                    ScreenCaptureExperiment.Enabled))) &&
                    !disposed && !frozen && !paused && IsActive)
                {
                    if (MotionClock - lastPassStart >= motionInterval)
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
            }
        }
        }
        catch (Exception ex)
        {
            inFlight = false;
            if (!disposed) LastError = ex.GetType().Name;
        }
    }


}
