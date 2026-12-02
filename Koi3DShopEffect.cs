using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using OffWorkWidget;
using Windows.Foundation;

namespace OffWorkWidget.WinUI;

public sealed partial class MainWindow
{
    const int Koi3DShopEffect = 23;
    const double Koi3DFrameInterval = 1d / 60;
    const int Koi3DRenderWidth = 768;
    const int Koi3DRenderHeight = 432;

    Koi3DAquariumRenderer? koi3DRenderer;
    Koi3DHungryFishWindow? koi3DHungryWindow;
    DateTimeOffset koi3DLastFeedUtcCached = DateTimeOffset.MinValue;
    long koi3DLastFeedCheckedAt;
    int koi3DFeedWritesPending;
    bool koi3DHungerEvaluationPending;
    int koi3DHungryVariant;
    float koi3DHungryScale = 0.85f;
    long koi3DHungryVariantCheckedAt;
    bool fullscreenAppActive;
    Image? koi3DImage;
    EffectParameters koi3DParameters;
    double koi3DLastFrame, koi3DNextFrame;
    bool koi3DPausedGlass;
    bool koi3DSuspendedForIdle;

    void SyncKoi3DGlassPause(int opacity)
    {
        bool shouldPause = opacity >= 100 && desktopSource.IsReady;
        if (shouldPause == koi3DPausedGlass) return;
        koi3DPausedGlass = shouldPause;
        if (shouldPause) desktopSource.Pause();
        else if (!windowSleepPaused) desktopSource.Resume();
    }

    int koi3DLastCheckedDay = DateTime.Today.DayOfYear;
    bool? koi3DLastCompactCard;
    int koi3DFedDayCache = -1;
    long koi3DLastManualFeedAt = -10000;
    const long Koi3DManualFeedCooldownMs = 1500;
    Microsoft.UI.Dispatching.DispatcherQueueTimer? koi3DClickTimer;
    double pendingKoiClickX, pendingKoiClickY;

    void CancelPendingKoi3DClick() => koi3DClickTimer?.Stop();

    void ScheduleKoi3DClick(double logicalX, double logicalY)
    {
        if (koi3DRenderer == null) return;
        if (elapsed.ElapsedMilliseconds - koi3DLastManualFeedAt < Koi3DManualFeedCooldownMs) return;
        pendingKoiClickX = logicalX;
        pendingKoiClickY = logicalY;
        if (koi3DClickTimer == null)
        {
            koi3DClickTimer = DispatcherQueue.CreateTimer();
            koi3DClickTimer.IsRepeating = false;
            koi3DClickTimer.Tick += (_, __) =>
            {
                if (disposed || exiting || isDragging) return;
                HandleKoi3DClick(pendingKoiClickX, pendingKoiClickY);
            };
        }
        // A second press within the system double-click interval opens settings and cancels feeding.
        koi3DClickTimer.Interval = TimeSpan.FromMilliseconds(GetDoubleClickTime());
        koi3DClickTimer.Stop();
        koi3DClickTimer.Start();
    }

    (double Scale, int Variant, int Gender)[] ApplyCompactColonyScale((double Scale, int Variant, int Gender)[] colony)
    {
        if (!UseCompactPetlessCard || colony.Length < 5) return colony;
        var scaled = new (double Scale, int Variant, int Gender)[colony.Length];
        for (int i = 0; i < colony.Length; i++)
            scaled[i] = (colony[i].Scale * 0.85, colony[i].Variant, colony[i].Gender);
        return scaled;
    }

    (double Scale, int Variant, int Gender)[] ResolveKoi3DColony()
    {
        bool unlockedLive = privacy.EffectUnlocked(Koi3DShopEffect) && !shopEffectPreview.HasValue;
        if (!unlockedLive) return new[] { (0.50, privacy.Koi3DSingleVariant, 0) };
        EvaluateKoiHungerInBackground();
        return ApplyCompactColonyScale(privacy.GetKoi3DActiveColony());
    }

    float Koi3DSingleFishFamiliarity =>
        !shopEffectPreview.HasValue && privacy.EffectUnlocked(Koi3DShopEffect) && !privacy.Koi3DBreedingEnabled
            ? privacy.Koi3DGrowthDays / (float)PrivacyStore.Koi3DMaxGrowthDays
            : 0f;

    void RefreshKoi3DRenderColony()
    {
        if (koi3DRenderer == null || disposed || exiting) return;
        bool compact = UseCompactPetlessCard;
        if (koi3DLastCompactCard == compact) return;
        koi3DLastCompactCard = compact;
        var colony = ResolveKoi3DColony();
        koi3DParameters = koi3DParameters with { Size = colony[0].Scale };
        koi3DRenderer.UpdateColony(colony, Koi3DSingleFishFamiliarity);
    }

    internal void TriggerKoi3DBirthCeremony(PrivacyStore.Koi3DBirthOutcome outcome, int highlightVariant)
    {
        if (disposed || exiting || koi3DRenderer == null || outcome == PrivacyStore.Koi3DBirthOutcome.None) return;
        var colony = ApplyCompactColonyScale(privacy.GetKoi3DActiveColony());
        koi3DParameters = koi3DParameters with { Size = colony[0].Scale };
        koi3DRenderer.StartBirthCeremony(outcome, highlightVariant, colony, Koi3DSingleFishFamiliarity);
    }

    internal void PingKoi3DFish(int index)
    {
        if (disposed || exiting || koi3DRenderer == null) return;
        koi3DRenderer.EnqueuePingFish(index);
    }

    static readonly WriteableBitmap?[] Koi3DVariantThumbCache = new WriteableBitmap?[6];

    internal static void PrewarmKoi3DThumbnailsAsync() => Koi3DAquariumRenderer.PrewarmStudioThumbnailsAsync();

    internal static WriteableBitmap CreateKoi3DVariantThumbnail(int variant)
    {
        int v = Math.Clamp(variant, 0, 5);
        if (Koi3DVariantThumbCache[v] is { } cached) return cached;
        var dispatcher = Microsoft.UI.Dispatching.DispatcherQueue.GetForCurrentThread()
            ?? throw new InvalidOperationException("Koi thumbnails require the UI thread.");
        var bmp = new WriteableBitmap(Koi3DAquariumRenderer.StudioThumbW, Koi3DAquariumRenderer.StudioThumbH);
        Koi3DVariantThumbCache[v] = bmp;
        // A background prewarm may hold the studio cache lock while building all
        // six previews. Return the shared placeholder immediately instead of
        // blocking settings layout on that lock or doing the render on the UI.
        _ = System.Threading.Tasks.Task.Run(() =>
        {
            try
            {
                byte[] pixels = Koi3DAquariumRenderer.GetStudioThumbnailBytes(v, out _, out _);
                dispatcher.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                {
                    try
                    {
                        using var stream = bmp.PixelBuffer.AsStream();
                        stream.Write(pixels, 0, pixels.Length);
                        bmp.Invalidate();
                    }
                    catch (Exception error) { App.RecordFailure(error); }
                });
            }
            catch (Exception error) { App.RecordFailure(error); }
        });
        return bmp;
    }

    void CheckKoi3DMidnightHunger()
    {
        if (koi3DRenderer == null) return;
        int today = DateTime.Today.DayOfYear;
        if (today == koi3DLastCheckedDay) return;
        koi3DLastCheckedDay = today;
        bool unlockedLive = privacy.EffectUnlocked(Koi3DShopEffect) && !shopEffectPreview.HasValue;
        if (!unlockedLive) return;
        EvaluateKoiHungerInBackground();
    }

    async void EvaluateKoiHungerInBackground()
    {
        if (koi3DHungerEvaluationPending || disposed || exiting) return;
        koi3DHungerEvaluationPending = true;
        try
        {
            var snapshot = CloneSettings(settings);
            bool changed = await privacy.WriteAsync(writer => writer.EvaluateKoi3DHunger(snapshot), PrivacyStore.Changes.None);
            if (changed && !disposed && !exiting && koi3DRenderer != null)
                koi3DRenderer.UpdateColony(ApplyCompactColonyScale(privacy.GetKoi3DActiveColony()), Koi3DSingleFishFamiliarity);
        }
        catch (Exception error) when (FeatureFaultBoundary.IsRecoverable(error)) { App.RecordFailure(error); }
        finally { koi3DHungerEvaluationPending = false; }
    }

    void StartKoi3DEffect(EffectParameters parameters, double width, double height)
    {
        koi3DLastCheckedDay = DateTime.Today.DayOfYear;
        koi3DLastCompactCard = UseCompactPetlessCard;
        koi3DFedDayCache = (privacy.EffectUnlocked(Koi3DShopEffect) && !shopEffectPreview.HasValue && privacy.Koi3DFedToday) ? koi3DLastCheckedDay : -1;
        if (koi3DRenderer != null && koi3DImage != null)
        {
            koi3DImage.Width = width;
            koi3DImage.Height = height;
            if (width > 32 && height > 32)
                koi3DRenderer.SetDisplayAspect((float)Math.Clamp(width / height, 0.85, 3.2));
            koi3DRenderer.SetWaterStyle(privacy.Koi3DWaterStyle);
            if (Math.Abs(koi3DImage.Opacity - 1.0) > 0.001) koi3DImage.Opacity = 1.0;
            if (!koi3DRenderer.IsBirthCeremonyActive)
            {
                var colonyUpd = ResolveKoi3DColony();
                koi3DParameters = parameters with { Count = 12, Speed = 1.0, Size = colonyUpd[0].Scale };
                koi3DRenderer.UpdateColony(colonyUpd, Koi3DSingleFishFamiliarity);
            }
            else
            {
                koi3DParameters = parameters with { Count = 12, Speed = 1.0, Size = koi3DParameters.Size };
            }
            SyncKoi3DGlassPause(koi3DParameters.Opacity);
            return;
        }
        var colony = ResolveKoi3DColony();
        koi3DParameters = parameters with { Count = 12, Speed = 1.0, Size = colony[0].Scale };

        int renderW = EffectiveScale <= 0.65 ? 448 : EffectiveScale <= 0.82 ? 576 : Koi3DRenderWidth;
        int renderH = EffectiveScale <= 0.65 ? 252 : EffectiveScale <= 0.82 ? 324 : Koi3DRenderHeight;
        koi3DRenderer = new Koi3DAquariumRenderer(renderW, renderH);
        if (width > 32 && height > 32)
            koi3DRenderer.SetDisplayAspect((float)Math.Clamp(width / height, 0.85, 3.2));
        koi3DRenderer.SetWaterStyle(privacy.Koi3DWaterStyle);
        koi3DRenderer.UpdateColony(colony, Koi3DSingleFishFamiliarity);
        koi3DImage = new Image
        {
            Width = width,
            Height = height,
            Stretch = Stretch.Fill,
            Source = koi3DRenderer.Bitmap,
            Opacity = 1.0,
            IsHitTestVisible = false
        };
        ambientEffects.Children.Insert(0, koi3DImage);

        SyncKoi3DGlassPause(parameters.Opacity);
        koi3DLastFrame = elapsed.Elapsed.TotalSeconds;
        koi3DNextFrame = koi3DLastFrame;
        koi3DRenderer.RequestFrame(0.016f, false, 0f, 0f, UsesDayEffectPalette(), koi3DParameters);
        CompositionTarget.Rendering += ProtectEffectFrame(AnimateKoi3DEffect);
    }

    void StopKoi3DEffect()
    {
        CancelPendingKoi3DClick();
        if (koi3DRenderer == null && koi3DImage == null) return;
        nextAmbientEffectAt = 0;
        CompositionTarget.Rendering -= ProtectEffectFrame(AnimateKoi3DEffect);
        if (koi3DImage != null)
        {
            ambientEffects.Children.Remove(koi3DImage);
            koi3DImage = null;
        }
        koi3DHungryWindow?.Shutdown();
        koi3DHungryWindow = null;
        koi3DRenderer?.Dispose();
        koi3DRenderer = null;
        nextAmbientEffectAt = 0;
        if (koi3DPausedGlass)
        {
            koi3DPausedGlass = false;
            if (!windowSleepPaused && !disposed && !exiting && IsWindowVisible(hwnd)) desktopSource.Resume();
        }
    }

    void HandleKoi3DClick(double logicalX, double logicalY)
    {
        var renderer = koi3DRenderer;
        if (renderer == null) return;
        long nowMs = elapsed.ElapsedMilliseconds;
        if (nowMs - koi3DLastManualFeedAt < Koi3DManualFeedCooldownMs) return;
        koi3DLastManualFeedAt = nowMs;
        double width = surface.Width / PhysicalScale;
        double height = surface.Height / PhysicalScale;
        if (width < 32 || height < 32) return;
        float nx = (float)Math.Clamp(logicalX / width, 0, 1);
        float ny = (float)Math.Clamp(logicalY / height, 0, 1);
        bool needDailyFeed = koi3DFedDayCache != DateTime.Today.DayOfYear &&
            !shopEffectPreview.HasValue && privacy.EffectUnlocked(Koi3DShopEffect);
        Action onFoodDropped = () =>
        {
            DispatcherQueue.TryEnqueue(() =>
            {
                if (disposed || exiting || koi3DRenderer != renderer || shopEffectPreview.HasValue) return;
                koi3DLastFeedUtcCached = DateTimeOffset.UtcNow;
                if (koi3DHungryWindow?.IsReturningToTank != true)
                {
                    renderer.CancelBreachApproach();
                    if (koi3DHungryWindow?.BeginReturnToTank() == true)
                        renderer.SetHungryFishAway(true);
                    else
                    {
                        renderer.SetHungryFishAway(false);
                        koi3DHungryWindow?.Shutdown();
                        koi3DHungryWindow = null;
                    }
                }
                QueueKoi3DFeed(renderer, needDailyFeed);
            });
        };
        renderer.EnqueueClick(nx, ny, onFoodDropped);
    }

    async void QueueKoi3DFeed(Koi3DAquariumRenderer renderer, bool needDailyFeed)
    {
        if (disposed || exiting || koi3DRenderer != renderer || shopEffectPreview.HasValue) return;
        koi3DFeedWritesPending++;
        try
        {
            var snapshot = CloneSettings(settings);
            int todayDay = DateTime.Today.DayOfYear;
            var result = await privacy.WriteAsync(writer =>
            {
                writer.RecordKoi3DFeedInteraction();
                bool born = false;
                bool recorded = needDailyFeed && writer.TryRecordKoi3DDailyFeed(out born, snapshot);
                return (Recorded: recorded, Born: born, LastFeed: writer.Koi3DLastFeedUtc);
            }, PrivacyStore.Changes.Parameters);
            if (disposed || exiting) return;
            koi3DLastFeedUtcCached = result.LastFeed;
            if (needDailyFeed) koi3DFedDayCache = todayDay;
            if (result.Recorded && koi3DRenderer == renderer)
            {
                var colony = ApplyCompactColonyScale(privacy.GetKoi3DActiveColony());
                koi3DParameters = koi3DParameters with { Size = colony[0].Scale };
                renderer.UpdateColony(colony, Koi3DSingleFishFamiliarity);
                renderer.EnqueueCelebration(result.Born);
            }
        }
        catch (Exception error) when (FeatureFaultBoundary.IsRecoverable(error)) { koi3DFedDayCache = -1; App.RecordFailure(error); }
        finally { koi3DFeedWritesPending--; }
    }

    void AnimateKoi3DEffect(object? sender, object args)
    {
        if (disposed || exiting || !uiSettings.AnimationsEnabled)
        {
            ClearAmbientShopEffects();
            return;
        }
        if (windowSleepPaused || minimalIdleActive || !IsWindowVisible(hwnd) || IsIconic(hwnd))
        {
            koi3DLastFrame = elapsed.Elapsed.TotalSeconds;
            if (!koi3DSuspendedForIdle)
            {
                koi3DSuspendedForIdle = true;
                koi3DRenderer?.CancelBreachApproach();
                koi3DRenderer?.SetHungryFishAway(false);
                koi3DHungryWindow?.Suspend();
            }
            return;
        }
        koi3DSuspendedForIdle = false;
        if (layoutTransitionActive || IsScalePreviewAnimating)
        {
            koi3DLastFrame = elapsed.Elapsed.TotalSeconds;
            return;
        }
        if (koi3DRenderer == null || koi3DImage == null) return;

        if (koi3DRenderer.HasFailed)
        {
            EffectSafety.Fail(new InvalidOperationException("锦鲤后台渲染异常，已暂停特效；原始异常已记录。"));
            return;
        }

        // Desktop capture can become ready after the first aquarium frame.
        // Never pause desktopSource mid-drag because desktopSource's Rendering tick drives drag motion.
        if (!isDragging && !koi3DPausedGlass && koi3DParameters.Opacity >= 100 && desktopSource.IsReady)
            SyncKoi3DGlassPause(koi3DParameters.Opacity);

        // Opaque water suspends the glass render callback that normally reveals the preview host.
        if (koi3DPausedGlass && scalePreviewRevealPending) UpdateScalePreviewBounds(rendering: true);

        double now = elapsed.Elapsed.TotalSeconds;
        bool activeDrag = isDragging && dragMoved;
        double frameInterval = GetAdaptiveEffectFrameInterval(isHeavySoftware3D: true, activeDrag, out int targetFps);
        bool readyForNextStep = now + GetAdaptiveEffectPacingTolerance(frameInterval) >= koi3DNextFrame;
        long frameWorkStart = StartAdaptiveEffectFrameSample();

        // Stagger the 1.27MB Koi3D WriteableBitmap upload when DesktopGlassSource just uploaded
        // a drag atlas in the same UI frame, and pause aquarium UI uploads during SettingsWindow /
        // ReminderPreview / WelcomeGuide dragging (matching Planet3D & MagmaRing3D) so the shared
        // UI thread stays 100% smooth for dragging while the dedicated-thread following koi keeps swimming.
        if ((!isDragging || !desktopSource.UploadedAtlasThisFrame) && !settingsWindowDragging)
            koi3DRenderer.TryPresentOnUiThread();

        if (!readyForNextStep) return;
        float dt = (float)EffectFrameRatePolicy.ComputeSafeDeltaTime(now - koi3DLastFrame, desktopSource?.ExactDisplayRefreshHz ?? 60.0, 0.05);
        koi3DLastFrame = now;
        koi3DNextFrame = Math.Max(koi3DNextFrame + frameInterval, now + frameInterval * 0.5);

        if (settingsWindowDragging)
        {
            UpdateKoi3DHungryOverlay();
            return;
        }

        double width = surface.Width / PhysicalScale;
        double height = surface.Height / PhysicalScale;
        if (width < 32 || height < 32) return;
        if (Math.Abs(koi3DImage.Width - width) > 0.5 || Math.Abs(koi3DImage.Height - height) > 0.5)
        {
            koi3DImage.Width = width;
            koi3DImage.Height = height;
        }
        koi3DRenderer.SetDisplayAspect((float)Math.Clamp(width / height, 0.85, 3.2));
        if (Math.Abs(koi3DImage.Opacity - 1.0) > 0.001) koi3DImage.Opacity = 1.0;

        Point pointer = default;
        bool hasPointer = !isDragging && TryGetHoverPoint(out pointer);
        float ndcX = 99f, ndcY = 99f;
        bool pointerInside = false;
        if (hasPointer)
        {
            double px = pointer.X / PhysicalScale;
            double py = pointer.Y / PhysicalScale;
            if (px >= 0 && px <= width && py >= 0 && py <= height)
            {
                pointerInside = true;
                ndcX = (float)(px / width * 2.0 - 1.0);
                ndcY = (float)(-(py / height * 2.0 - 1.0));
            }
        }

        if (ambientClick is Point clickPoint)
        {
            ambientClick = null;
            koi3DRenderer.EnqueueClick(
                (float)Math.Clamp(clickPoint.X / width, 0, 1),
                (float)Math.Clamp(clickPoint.Y / height, 0, 1));
        }

        koi3DRenderer.RequestFrame(dt, pointerInside, ndcX, ndcY, UsesDayEffectPalette(), koi3DParameters);
        UpdateKoi3DHungryOverlay();
        RecordAdaptiveEffectFrameCost(frameWorkStart, isHeavySoftware3D: true, targetFps, activeDrag);
    }

    void UpdateKoi3DHungryOverlay()
    {
        // Hungry interaction is independent of widget click-through; the overlay itself remains click-through.
        // Shut down completely when interaction is disabled or the effect is unavailable.
        bool hungryEnabled;
        try { hungryEnabled = !disposed && !exiting && !smoke && privacy.Koi3DHungryInteractionEnabled && privacy.EffectUnlocked(Koi3DShopEffect); }
        catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is InvalidOperationException)
        { return; }
        if (!hungryEnabled)
        {
            koi3DRenderer?.SetHungerAnticipation(0f);
            koi3DRenderer?.CancelBreachApproach();
            koi3DRenderer?.SetHungryFishAway(false);
            if (koi3DHungryWindow != null)
            {
                koi3DHungryWindow.Shutdown();
                koi3DHungryWindow = null;
            }
            return;
        }
        // Pause & hide cleanly during stealth mode, dragging, shop preview, or fullscreen games/videos.
        if (EffectiveStealthMode || isDragging || shopEffectPreview.HasValue || fullscreenAppActive)
        {
            koi3DRenderer?.CancelBreachApproach();
            koi3DRenderer?.SetHungryFishAway(false);
            koi3DHungryWindow?.Suspend();
            return;
        }
        long nowMs = elapsed.ElapsedMilliseconds;
        double followHours;
        try
        {
            if (koi3DFeedWritesPending == 0 && (koi3DLastFeedUtcCached == DateTimeOffset.MinValue || nowMs - koi3DLastFeedCheckedAt >= 1500))
            {
                koi3DLastFeedCheckedAt = nowMs;
                koi3DLastFeedUtcCached = privacy.Koi3DLastFeedUtc;
            }
            followHours = privacy.Koi3DHungryFollowHours;
        }
        catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is InvalidOperationException)
        { return; }
        double hungryHours = koi3DLastFeedUtcCached == DateTimeOffset.MinValue
            ? 0
            : Math.Max(0, (DateTimeOffset.UtcNow - koi3DLastFeedUtcCached).TotalHours);
        double reminderHours = Koi3DHungerPolicy.ReminderStartHours(followHours);
        float anticipation = koi3DLastFeedUtcCached == DateTimeOffset.MinValue || reminderHours <= 0
            ? 0f
            : (float)Math.Clamp((hungryHours - reminderHours * 0.5) / Math.Max(0.25, reminderHours * 0.5), 0.0, 1.0);
        koi3DRenderer?.SetHungerAnticipation(anticipation);
        var mode = Koi3DHungerPolicy.ModeAt(hungryHours, followHours);
        if (mode == Koi3DHungryMode.None || koi3DHungryWindow?.IsReturningToTank == true)
        {
            if (koi3DHungryWindow?.BeginReturnToTank() == true)
            {
                var returnPos = native.Position;
                var returnSize = native.Size;
                koi3DHungryWindow.Update(Koi3DHungryMode.None, koi3DHungryVariant, koi3DHungryScale,
                    new Windows.Graphics.RectInt32(returnPos.X, returnPos.Y, returnSize.Width, returnSize.Height),
                    UsesDayEffectPalette(), koi3DRenderer);
                return;
            }
            koi3DRenderer?.CancelBreachApproach();
            koi3DRenderer?.SetHungryFishAway(false);
            if (koi3DHungryWindow != null)
            {
                koi3DHungryWindow.Shutdown();
                koi3DHungryWindow = null;
            }
            return;
        }
        if (!settingsWindowDragging && nowMs - koi3DHungryVariantCheckedAt >= 1500)
        {
            koi3DHungryVariantCheckedAt = nowMs;
            try
            {
                var activeColony = ApplyCompactColonyScale(privacy.GetKoi3DActiveColony());
                if (activeColony.Length > 0)
                {
                    koi3DHungryVariant = activeColony[0].Variant;
                    koi3DHungryScale = (float)Math.Clamp(activeColony[0].Scale, 0.42, 1.65);
                }
                else
                {
                    koi3DHungryVariant = privacy.Koi3DSingleVariant;
                    koi3DHungryScale = (float)Math.Clamp(privacy.Koi3DGrowthScale, 0.42, 1.65);
                }
            }
            catch (Exception ex) when (ex is IOException || ex is ObjectDisposedException || ex is InvalidOperationException)
            { }
        }
        // Wait until shared koi textures finish baking on the background thread so
        // constructing the solo overlay never stalls on SharedTexLock.
        if (koi3DRenderer?.TexturesReady != true) return;
        koi3DRenderer.GetHungryFishAppearance(out koi3DHungryVariant, out koi3DHungryScale);
        // The interaction state owns exit/landing: hovering over the tank keeps the fish inside.
        if (koi3DHungryWindow == null)
        {
            koi3DHungryWindow = new Koi3DHungryFishWindow();
            koi3DHungryWindow.SetUiDragging(auxDragCoordinator.IsAnyDragActive);
        }
        var pos = native.Position;
        var size = native.Size;
        var rect = new Windows.Graphics.RectInt32(pos.X, pos.Y, size.Width, size.Height);
        int moveFps = Math.Clamp(desktopSource?.DisplayRefreshHz ?? 60, 60, 120);
        koi3DHungryWindow.Update(mode, koi3DHungryVariant, koi3DHungryScale, rect, UsesDayEffectPalette(), koi3DRenderer, moveFps);
    }
}
