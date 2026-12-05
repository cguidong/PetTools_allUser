using System;
using System.Threading;

namespace OffWorkWidget.WinUI;

internal sealed partial class DesktopGlassSource
{
    sealed class CapturePassRequest
    {
        internal int Pass;
        internal int PreviousAtlasPassId;
        internal int Left, Top, Right, Bottom;
        internal int CardX, CardY, CardWidth, CardHeight;
        internal int PreviousAtlasX, PreviousAtlasY;
        internal int WorkerMinBackingW, WorkerMinBackingH;
        internal bool DroppedUnavailable;
        internal bool MotionHint;
        internal bool CompareScene;
        internal bool MovingScene;
        internal bool InBlockingCooldown;
        internal bool AvoidBlockingSources;
        internal bool CapturedStamp;
        internal ulong PreviousLayout;
        internal long PreviousContent;
        internal long StartingContentRevision;
        internal bool RecentlyCaptured;
        internal bool PendingGraceExpired;
        internal bool AtlasMissingCard;
        internal bool SampleMetrics;
        internal bool MetricsIntervalElapsed;
        internal bool PresenterSynced;
        internal bool StageFullAtlasOnWorker;
        internal WindowBackdropCapture.Frame? Previous;
        internal byte[]? OutputBuffer;
        internal byte[]? ScratchBuffer;
        internal byte[]? MetricsBuffer;
        internal AnalysisRegions Regions = AnalysisRegions.Empty;
        internal IGlassPresenter? ActivePresenter;
    }

    sealed class CapturePassResult
    {
        internal WindowBackdropCapture.Frame Frame = null!;
        internal bool Unchanged;
        internal byte[]? Output;
        internal byte[]? Scratch;
        internal byte[]? MetricsBuf;
        internal bool Skipped;
        internal double ComposeMs;
        internal bool Pending;
        internal double LayoutMs;
        internal bool Probed;
        internal Metrics? Analysis;
        internal double MetricsMs;
        internal bool StagedOnWorker;
        internal ulong SceneLayout;
        internal long SceneContent;
        internal bool BlackBoxCutout;
        internal bool UsedOcclusionFallback;
    }

    CapturePassResult ExecuteCaptureWorker(CapturePassRequest req)
    {
        long composeStarted = GlassProfile.Timestamp();
        double layoutMs = 0;
        bool layoutProbed = false;
        ulong sceneLayout = 0;
        ulong? precomputedOrder = null;
        long sceneContent = CompositorWindowCapture.Revision;
        var metricsBuffer = req.MetricsBuffer;

        if (req.MovingScene && !ScreenCaptureExperiment.Enabled && !ScreenCaptureExperiment.RemoteEnabled)
        {
            var skipped = TryRunMovingReusePass(req, composeStarted, ref metricsBuffer,
                out sceneLayout, out precomputedOrder, out layoutMs, out layoutProbed, out sceneContent);
            if (skipped != null) return skipped;
        }

        int captureW = req.Right - req.Left;
        int captureH = req.Bottom - req.Top;

        // Zero-readback VRAM-to-VRAM WGC fast path: when a single verified-opaque WGC window
        // 100% covers the target capture region, copy directly in VRAM with ZERO CPU pixel touching!
        var gpuResult = TryRunDirectGpuPass(req, captureW, captureH, composeStarted, layoutMs, ref layoutProbed,
            ref sceneLayout, ref precomputedOrder, sceneContent, ref metricsBuffer);
        if (gpuResult != null) return gpuResult;

        return RunCpuCapturePass(req, captureW, captureH, composeStarted, layoutMs, layoutProbed,
            sceneLayout, precomputedOrder, sceneContent, metricsBuffer);
    }

    CapturePassResult? TryRunMovingReusePass(CapturePassRequest req, long composeStarted, ref byte[]? metricsBuffer,
        out ulong sceneLayout, out ulong? precomputedOrder, out double layoutMs, out bool layoutProbed, out long sceneContent)
    {
        layoutMs = 0;
        precomputedOrder = null;
        long probeNow = MotionClock;
        int probeInterval = probeNow < Volatile.Read(ref layoutBurstUntil) ? 0 : Math.Min(MovingLayoutProbeInterval, Math.Max(8, motionInterval));
        layoutProbed = req.MotionHint || probeNow - Volatile.Read(ref lastSceneProbeAt) >= probeInterval;
        if (layoutProbed)
        {
            ulong previousProbeLayout = lastSceneProbeLayout;
            long layoutStarted = GlassProfile.Timestamp();
            sceneLayout = WindowBackdropCapture.GetLayoutStamp(handle, req.Left, req.Top,
                req.Right - req.Left, req.Bottom - req.Top, out ulong probedOrder);
            precomputedOrder = probedOrder;
            layoutMs = GlassProfile.Ms(layoutStarted);
            Volatile.Write(ref lastSceneProbeAt, probeNow);
            lastSceneProbeLayout = sceneLayout;
            if (sceneLayout != previousProbeLayout) Volatile.Write(ref layoutBurstUntil, probeNow + LayoutBurstMilliseconds);
        }
        else
        {
            sceneLayout = lastSceneProbeLayout;
        }
        sceneContent = CompositorWindowCapture.Revision;

        // Only transform the existing texture when its screen-anchored scene is unchanged.
        var previous = req.Previous;
        if (!(req.CapturedStamp && req.CompareScene && previous != null && !previous.PendingRegion &&
              previous.Width == req.Right - req.Left && previous.Height == req.Bottom - req.Top &&
              sceneLayout == req.PreviousLayout && sceneContent == req.PreviousContent && req.RecentlyCaptured))
        {
            return null;
        }

        double skippedCompose = GlassProfile.Ms(composeStarted);
        long skippedMetricsStarted = GlassProfile.Timestamp();
        Metrics? skippedMetrics = null;
        if (req.SampleMetrics)
        {
            if (!previous.IsDirectGpu)
            {
                skippedMetrics = ComputeMetrics(previous.PixelsBGRA, previous.Width, previous.Height,
                    req.PreviousAtlasX, req.PreviousAtlasY, req.CardX, req.CardY, req.CardWidth, req.CardHeight, req.Regions);
            }
            else if (req.MetricsIntervalElapsed && req.ActivePresenter != null &&
                req.ActivePresenter.TryReadStagedRegion(req.CardX - req.PreviousAtlasX, req.CardY - req.PreviousAtlasY,
                    req.CardWidth, req.CardHeight, ref metricsBuffer, req.PreviousAtlasPassId) &&
                metricsBuffer != null)
            {
                skippedMetrics = ComputeMetrics(metricsBuffer, req.CardWidth, req.CardHeight,
                    req.CardX, req.CardY, req.CardX, req.CardY, req.CardWidth, req.CardHeight, req.Regions);
            }
        }
        return new CapturePassResult
        {
            Frame = previous,
            Unchanged = true,
            Output = req.OutputBuffer,
            Scratch = req.ScratchBuffer,
            MetricsBuf = metricsBuffer,
            Skipped = true,
            ComposeMs = skippedCompose,
            Pending = false,
            LayoutMs = layoutMs,
            Probed = layoutProbed,
            Analysis = skippedMetrics,
            MetricsMs = GlassProfile.Ms(skippedMetricsStarted),
            StagedOnWorker = false,
            SceneLayout = sceneLayout,
            SceneContent = sceneContent
        };
    }

    CapturePassResult? TryRunDirectGpuPass(CapturePassRequest req, int captureW, int captureH,
        long composeStarted, double layoutMs, ref bool layoutProbed, ref ulong sceneLayout,
        ref ulong? precomputedOrder, long sceneContent, ref byte[]? metricsBuffer)
    {
        var activePresenter = req.ActivePresenter;
        if (activePresenter is not { CanStageOffUiThread: true }) return null;
        if (!WindowBackdropCapture.TryAcquireDirectGpuCandidate(handle, req.Left, req.Top, captureW, captureH,
            layoutProbed ? sceneLayout : null, out var gpuCandidate, out ulong probedStamp, out ulong probedOrder))
        {
            if (!layoutProbed && probedStamp != 0)
            {
                sceneLayout = probedStamp;
                precomputedOrder = probedOrder;
                layoutProbed = true;
            }
            return null;
        }
        if (!layoutProbed && probedStamp != 0)
        {
            sceneLayout = probedStamp;
            precomputedOrder = probedOrder;
            layoutProbed = true;
        }

        using (gpuCandidate)
        {
            var previous = req.Previous;
            bool gpuUnchanged = GlassDirectGpuPolicy.IsDirectGpuFrameUnchanged(
                req.CompareScene,
                previous is { IsDirectGpu: true },
                req.PresenterSynced,
                previous?.Width ?? 0,
                previous?.Height ?? 0,
                captureW,
                captureH,
                previous != null && previous.SourceWindows.Length == 1 && previous.SourceWindows[0] == gpuCandidate.Window,
                previous?.DirectGpuSerial ?? 0,
                gpuCandidate.GpuSerial,
                previous?.DirectGpuSrcX ?? int.MinValue,
                previous?.DirectGpuSrcY ?? int.MinValue,
                gpuCandidate.SrcX,
                gpuCandidate.SrcY,
                previous?.LayoutStamp ?? 0,
                gpuCandidate.LayoutStamp);
            bool gpuStaged = false;
            bool gpuOk = gpuUnchanged;

            if (!gpuUnchanged && req.Pass == Volatile.Read(ref captureGeneration))
            {
                if (req.StageFullAtlasOnWorker)
                {
                    gpuStaged = activePresenter.StageGpuSurface(gpuCandidate.Lease.Surface,
                        gpuCandidate.SrcX, gpuCandidate.SrcY, captureW, captureH,
                        req.WorkerMinBackingW, req.WorkerMinBackingH, req.Pass);
                }
                else if (req.CardX >= req.Left && req.CardY >= req.Top &&
                    req.CardX + req.CardWidth <= req.Left + captureW && req.CardY + req.CardHeight <= req.Top + captureH)
                {
                    gpuStaged = activePresenter.StageGpuSurface(gpuCandidate.Lease.Surface,
                        gpuCandidate.SrcX + (req.CardX - req.Left), gpuCandidate.SrcY + (req.CardY - req.Top),
                        req.CardWidth, req.CardHeight, req.WorkerMinBackingW, req.WorkerMinBackingH, req.Pass);
                }
                gpuOk = gpuStaged;
            }
            if (!gpuOk) return null;

            if (GlassProfile.Enabled && gpuStaged) GlassProfile.Event("direct-gpu-copy");
            double gpuComposeMs = GlassProfile.Ms(composeStarted);
            long gpuMetricsStarted = GlassProfile.Timestamp();
            Metrics? gpuAnalysis = null;
            bool directGpuLayoutChanged = previous == null || !previous.IsDirectGpu ||
                previous.LayoutStamp != gpuCandidate.LayoutStamp ||
                previous.SourceWindows.Length != 1 || previous.SourceWindows[0] != gpuCandidate.Window;
            bool verifyDirectGpuContent = GlassDirectGpuPolicy.ShouldReadbackDirectGpuMetrics(
                req.SampleMetrics,
                gpuStaged && req.Previous is not { IsDirectGpu: true },
                req.MetricsIntervalElapsed,
                directGpuLayoutChanged);
            if (verifyDirectGpuContent)
            {
                int readX = req.StageFullAtlasOnWorker ? req.CardX - req.Left : 0;
                int readY = req.StageFullAtlasOnWorker ? req.CardY - req.Top : 0;
                int readExpectedPass = gpuStaged ? req.Pass : req.PreviousAtlasPassId;
                if (activePresenter.TryReadStagedRegion(readX, readY, req.CardWidth, req.CardHeight, ref metricsBuffer, readExpectedPass) &&
                    metricsBuffer != null)
                {
                    int validBytes = checked(req.CardWidth * req.CardHeight * 4);
                    var (_, isEmptyTransparentInterior) =
                        OverlayFilterPolicy.InspectSolidWindowWgcAlpha(metricsBuffer, req.CardWidth, req.CardHeight, validBytes);
                    if (isEmptyTransparentInterior)
                    {
                        // Guard against Chromium/Electron/NVIDIA GPU-process resets emitting an all-zero
                        // (0,0,0,0) WGC surface over DirectGPU: revoke VerifiedOpaque and fall back to CPU WGC
                        // so anti-penetration/empty-wgc occlusion handles it instead of painting pure black.
                        CompositorWindowCapture.MarkSourceVerifiedOpaque(gpuCandidate.Window, false);
                        CompositorWindowCapture.RequestRefresh(gpuCandidate.Window);
                        return null;
                    }
                    if (req.SampleMetrics)
                    {
                        gpuAnalysis = ComputeMetrics(metricsBuffer, req.CardWidth, req.CardHeight,
                            req.CardX, req.CardY, req.CardX, req.CardY, req.CardWidth, req.CardHeight, req.Regions);
                    }
                }
            }
            var gpuFrame = new WindowBackdropCapture.Frame
            {
                Width = captureW,
                Height = captureH,
                PixelsBGRA = Array.Empty<byte>(),
                CapturedWindows = 1,
                ScreenX = req.Left,
                ScreenY = req.Top,
                LiveUpdates = true,
                LayoutStamp = gpuCandidate.LayoutStamp,
                SourceWindows = new[] { gpuCandidate.Window },
                IsDirectGpu = true,
                DirectGpuSerial = gpuCandidate.GpuSerial,
                DirectGpuSrcX = gpuCandidate.SrcX,
                DirectGpuSrcY = gpuCandidate.SrcY
            };
            return new CapturePassResult
            {
                Frame = gpuFrame,
                Unchanged = gpuUnchanged,
                Output = req.OutputBuffer,
                Scratch = req.ScratchBuffer,
                MetricsBuf = metricsBuffer,
                Skipped = false,
                ComposeMs = gpuComposeMs,
                Pending = false,
                LayoutMs = layoutMs,
                Probed = layoutProbed,
                Analysis = gpuAnalysis,
                MetricsMs = GlassProfile.Ms(gpuMetricsStarted),
                StagedOnWorker = gpuStaged,
                SceneLayout = sceneLayout,
                SceneContent = sceneContent
            };
        }
    }

    CapturePassResult RunCpuCapturePass(CapturePassRequest req, int captureW, int captureH,
        long composeStarted, double layoutMs, bool layoutProbed, ulong sceneLayout, ulong? precomputedOrder,
        long sceneContent, byte[]? metricsBuffer)
    {
        int byteCount = checked(captureW * captureH * 4);
        // Reuse oversized pooled buffers (when <= 2x needed) to eliminate edge-drag LOH churn.
        var reusableOut = (req.OutputBuffer != null && req.OutputBuffer.Length >= byteCount && req.OutputBuffer.Length <= byteCount * 2)
            ? req.OutputBuffer : new byte[byteCount];
        var scratch = (req.ScratchBuffer != null && req.ScratchBuffer.Length >= byteCount && req.ScratchBuffer.Length <= byteCount * 2)
            ? req.ScratchBuffer : new byte[byteCount];
        // A look-ahead crop can change while the displayed card is still covered by the
        // previous complete texture. Hold it during GPU warm-up instead of flashing lower layers.
        var fresh = WindowBackdropCapture.CaptureAt(handle, req.Left, req.Top, captureW, captureH,
            reusableOut, scratch, preservePendingScene: true, avoidBlockingSources: req.AvoidBlockingSources,
            // During a drag, hold the last complete texture while it still covers the card.
            // Once the card has moved past the old atlas and warm-up exceeds the grace window,
            // allow pending fallback so slower Win11 GPUs do not freeze the glass for the whole drag.
            allowPendingFill: req.DroppedUnavailable || (req.PendingGraceExpired && (!req.MovingScene || req.AtlasMissingCard)),
            allowPrintFallback: !req.InBlockingCooldown,
            precomputedLayoutStamp: layoutProbed ? sceneLayout : null,
            precomputedSceneOrder: precomputedOrder);
        double composeMs = GlassProfile.Ms(composeStarted);
        long metricsStarted = GlassProfile.Timestamp();
        // Adaptive ink metrics are not worth a full pixel sweep on every moving frame,
        // and must not starve while a live wallpaper or video keeps the burst open.
        var analysis = fresh.Success && req.SampleMetrics
            ? ComputeMetrics(fresh.PixelsBGRA, fresh.Width, fresh.Height, req.Left, req.Top,
                req.CardX, req.CardY, req.CardWidth, req.CardHeight, req.Regions)
            : null;
        double metricsMs = GlassProfile.Ms(metricsStarted);

        bool blackBoxCutout = false;
        if (ScreenCaptureExperiment.Enabled && fresh.Success && !fresh.IsDirectGpu && fresh.PixelsBGRA.Length >= byteCount)
        {
            int cardOffX = req.CardX - req.Left;
            int cardOffY = req.CardY - req.Top;
            if (BlackBoxCutoutDetector.IsInteriorPureBlack(
                    fresh.PixelsBGRA, fresh.Width, fresh.Height,
                    cardOffX, cardOffY, req.CardWidth, req.CardHeight, out double interiorBlackRatio))
            {
                double outerNonBlackRatio = BlackBoxCutoutDetector.MeasureOuterRingNonBlackRatio(
                    fresh.PixelsBGRA, fresh.Width, fresh.Height,
                    cardOffX, cardOffY, req.CardWidth, req.CardHeight);
                if (outerNonBlackRatio < 0)
                {
                    outerNonBlackRatio = ScreenCaptureExperiment.ProbeOuterRingNonBlackRatio(
                        req.CardX, req.CardY, req.CardWidth, req.CardHeight);
                }
                blackBoxCutout = BlackBoxCutoutDetector.IsBlackBoxCutout(interiorBlackRatio, outerNonBlackRatio);
            }
        }

        // Unified Win10 & Win11 anti-dead-black guard (covers DRM hardware-protected video,
        // Win10 PrintWindow/hardware-accelerated black frames, remote virtual displays, and Store WGC blocks):
        // whenever >= 99.5% of the card interior is dead pure black, trigger 100% DWM transparent fallback.
        bool? deadBlackDarkHint = null;
        if (!blackBoxCutout && fresh.Success && !fresh.IsDirectGpu && fresh.PixelsBGRA.Length >= byteCount)
        {
            int cardOffX = req.CardX - req.Left;
            int cardOffY = req.CardY - req.Top;
            if (BlackBoxCutoutDetector.IsInteriorPureBlack(
                    fresh.PixelsBGRA, fresh.Width, fresh.Height,
                    cardOffX, cardOffY, req.CardWidth, req.CardHeight, out double deadBlackRatio) &&
                deadBlackRatio >= 0.995)
            {
                bool preferDark = fresh.OccludedDarkHint ??
                    (fresh.SourceWindows.Length == 1 && WindowBackdropCapture.TryProbeWindowDarkMode(fresh.SourceWindows[0], out bool windowDark)
                        ? windowDark : WindowBackdropCapture.PreferDarkOcclusion);
                deadBlackDarkHint = preferDark;
                byte r = preferDark ? (byte)48 : (byte)243;
                byte g = preferDark ? (byte)52 : (byte)245;
                byte b = preferDark ? (byte)60 : (byte)248;
                byte[] buf = fresh.PixelsBGRA;
                for (int i = 0; i + 3 < byteCount; i += 4)
                {
                    buf[i] = b;
                    buf[i + 1] = g;
                    buf[i + 2] = r;
                    buf[i + 3] = 255;
                }
            }
        }
        bool usedOcclusionFallback = fresh.UsedOcclusionFallback || deadBlackDarkHint.HasValue;
        if (usedOcclusionFallback)
        {
            bool darkScene = deadBlackDarkHint ?? fresh.OccludedDarkHint ?? WindowBackdropCapture.PreferDarkOcclusion;
            double syntheticLum = darkScene ? 0.14 : 0.88;
            analysis = new Metrics(syntheticLum, syntheticLum, syntheticLum, darkScene);
        }

        var previous = req.Previous;
        bool unchanged = !blackBoxCutout && req.CompareScene && fresh.Success && previous != null && !previous.IsDirectGpu &&
            fresh.LayoutStamp == previous.LayoutStamp &&
            fresh.Width == previous.Width && fresh.Height == previous.Height &&
            fresh.PixelsBGRA.Length >= byteCount && previous.PixelsBGRA.Length >= byteCount &&
            PixelsEqualFast(fresh.PixelsBGRA.AsSpan(0, byteCount), previous.PixelsBGRA.AsSpan(0, byteCount));
        bool stagedOnWorker = false;
        if (!blackBoxCutout && fresh.Success && !unchanged && req.ActivePresenter is { CanStageOffUiThread: true } &&
            req.Pass == Volatile.Read(ref captureGeneration))
        {
            // Upload directly to the D3D11 backing texture OFF the UI thread.
            // Pass-id gating inside CompositionSwapChainPresenter ensures an abandoned older pass
            // can never overwrite a newer pass's staged pixels during rapid black/white switching.
            if (req.StageFullAtlasOnWorker)
            {
                stagedOnWorker = req.ActivePresenter.StagePixels(fresh.PixelsBGRA, fresh.Width, fresh.Height,
                    0, 0, fresh.Width, fresh.Height, req.WorkerMinBackingW, req.WorkerMinBackingH, req.Pass);
            }
            else if (req.CardX >= req.Left && req.CardY >= req.Top &&
                req.CardX + req.CardWidth <= req.Left + fresh.Width && req.CardY + req.CardHeight <= req.Top + fresh.Height)
            {
                stagedOnWorker = req.ActivePresenter.StagePixels(fresh.PixelsBGRA, fresh.Width, fresh.Height,
                    req.CardX - req.Left, req.CardY - req.Top, req.CardWidth, req.CardHeight,
                    req.WorkerMinBackingW, req.WorkerMinBackingH, req.Pass);
            }
        }
        return new CapturePassResult
        {
            Frame = fresh,
            Unchanged = unchanged,
            Output = reusableOut,
            Scratch = scratch,
            MetricsBuf = metricsBuffer,
            Skipped = false,
            ComposeMs = composeMs,
            Pending = fresh.PendingRegion,
            LayoutMs = layoutMs,
            Probed = layoutProbed,
            Analysis = analysis,
            MetricsMs = metricsMs,
            StagedOnWorker = stagedOnWorker,
            SceneLayout = sceneLayout,
            SceneContent = sceneContent,
            BlackBoxCutout = blackBoxCutout,
            UsedOcclusionFallback = usedOcclusionFallback
        };
    }
}
