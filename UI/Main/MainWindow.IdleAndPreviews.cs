using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Serialization;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics;

namespace OffWorkWidget.WinUI;

public sealed partial class MainWindow
{
    int? previewIdleTextOpacity => presentation.PreviewIdleTextOpacity;
    bool appearancePreviewWakeActive { get => presentation.AppearancePreviewWakeActive; set => presentation.AppearancePreviewWakeActive = value; }
    DispatcherTimer? appearancePreviewWakeTimer;

    bool EffectiveHideAllText => presentation.GetEffectiveHideAllText(settings);
    int EffectiveIdleTextOpacity => presentation.GetEffectiveIdleTextOpacity(settings);
    bool IsTextAlwaysHidden => presentation.IsTextAlwaysHidden(settings);
    bool IsTextAwake => presentation.IsTextAwake(settings, cardPointerInside);
    bool IsIdleSlimCountdown => presentation.IsIdleSlimCountdown(settings, cardPointerInside);

    void ApplyCountdownWeight(bool animate = true)
    {
        if (countdown == null || surface == null || countdownStream == null) return;
        bool dark = surface.RequestedTheme == ElementTheme.Dark;
        UiTypography.SetWeight(countdown, Microsoft.UI.Text.FontWeights.Medium, dark);
        bool slim = IsIdleSlimCountdown;
        var dur = TimeSpan.FromMilliseconds(animate && uiSettings.AnimationsEnabled && !disposed && !exiting ? 130 : 0);
        countdownStream.SetSlimMode(slim, dark, dur);
    }

    void SetCardPointerInside(bool inside, bool immediate = false)
    {
        if (disposed || exiting) return;
        if (inside)
        {
            pointerLeaveIdleTimer?.Stop();
            if (!cardPointerInside)
            {
                cardPointerInside = true;
                UpdateTextIdleOpacity();
            }
            return;
        }
        bool shouldDwell = !immediate && (settings.IdleTextDimEnabled || presentation.PreviewMinimalIdleActive == true) && uiSettings.AnimationsEnabled;
        if (!shouldDwell)
        {
            pointerLeaveIdleTimer?.Stop();
            if (cardPointerInside)
            {
                cardPointerInside = false;
                UpdateTextIdleOpacity();
            }
            return;
        }
        if (!cardPointerInside) return;
        if (pointerLeaveIdleTimer == null)
        {
            pointerLeaveIdleTimer = DispatcherQueue.CreateTimer();
            pointerLeaveIdleTimer.Interval = TimeSpan.FromMilliseconds(220);
            pointerLeaveIdleTimer.IsRepeating = false;
            pointerLeaveIdleTimer.Tick += (_, __) =>
            {
                pointerLeaveIdleTimer.Stop();
                if (disposed || exiting || !cardPointerInside) return;
                if (IsCursorOverWidget()) return;
                cardPointerInside = false;
                UpdateTextIdleOpacity();
            };
        }
        if (!pointerLeaveIdleTimer.IsRunning) pointerLeaveIdleTimer.Start();
    }

    void ApplyMinimalIdleWorkPause(bool pause)
    {
        if (disposed || exiting) return;
        bool pauseWork = windowSleepPaused || pause;
        PauseAmbientStoriesForDrag(pauseWork || settingsWindowDragging);
        if (!isDragging && !settingsWindowDragging) SetPetAnimationsDragPaused(pauseWork);
        SyncMusicMonitorSleepState(pauseWork);
    }

    void TriggerAppearancePreviewWake(int durationMs = 2400)
    {
        if (disposed || exiting) return;
        appearancePreviewWakeActive = true;
        if (appearancePreviewWakeTimer == null)
        {
            appearancePreviewWakeTimer = new DispatcherTimer();
            appearancePreviewWakeTimer.Tick += (_, __) =>
            {
                appearancePreviewWakeTimer.Stop();
                if (!appearancePreviewWakeActive) return;
                appearancePreviewWakeActive = false;
                UpdateTextIdleOpacity();
            };
        }
        appearancePreviewWakeTimer.Stop();
        appearancePreviewWakeTimer.Interval = TimeSpan.FromMilliseconds(durationMs);
        appearancePreviewWakeTimer.Start();
        UpdateTextIdleOpacity();
    }

    void ClearAppearancePreviewWake()
    {
        appearancePreviewWakeTimer?.Stop();
        pointerLeaveIdleTimer?.Stop();
        minimalIdlePauseTimer?.Stop();
        appearancePreviewWakeActive = false;
    }

    void SetIdleBreathActive(bool active)
    {
        if (countdownBreathHost == null || idleBreathRunning == active) return;
        idleBreathRunning = active;
        try
        {
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(countdownBreathHost);
            if (!active)
            {
                visual.StopAnimation("Opacity");
                visual.Opacity = 1f;
                return;
            }
            var compositor = visual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(
                new System.Numerics.Vector2(0.45f, 0f),
                new System.Numerics.Vector2(0.55f, 1f));
            var anim = compositor.CreateScalarKeyFrameAnimation();
            anim.InsertKeyFrame(0f, 1f);
            anim.InsertKeyFrame(0.5f, 0.78f, ease);
            anim.InsertKeyFrame(1f, 1f, ease);
            anim.Duration = TimeSpan.FromMilliseconds(4500);
            anim.IterationBehavior = Microsoft.UI.Composition.AnimationIterationBehavior.Forever;
            visual.StartAnimation("Opacity", anim);
        }
        catch { idleBreathRunning = false; }
    }

    void UpdateTextIdleOpacity()
    {
        if (textLayer == null) return;
        UpdateMinimalIdlePresentation();
        bool alwaysHide = IsTextAlwaysHidden;
        textLayer.IsHitTestVisible = !alwaysHide;
        if (alwaysHide)
        {
            SetIdleBreathActive(false);
            if (!uiSettings.AnimationsEnabled)
            {
                if (countdownStream.OpacityTransition != null) countdownStream.OpacityTransition = null;
                if (captionStream.OpacityTransition != null) captionStream.OpacityTransition = null;
                if (stats.OpacityTransition != null) stats.OpacityTransition = null;
                if (textLayer.ScaleTransition != null) textLayer.ScaleTransition = null;
            }
            if (countdownStream.Opacity > 0.001) countdownStream.Opacity = 0;
            if (captionStream.Opacity > 0.001) captionStream.Opacity = 0;
            if (stats.Opacity > 0.001) stats.Opacity = 0;
            if (MathF.Abs(textLayer.Scale.X - 1.0f) > 0.001f)
                textLayer.Scale = new System.Numerics.Vector3(1f, 1f, 1f);
            if (EffectiveShowCoinJar)
            {
                if (coinJarVisualHost != null) coinJarVisualHost.Opacity = 0;
                coinBankButton.IsHitTestVisible = false;
                HideCoinBankBalance();
            }
            return;
        }
        int idlePct = EffectiveIdleTextOpacity;
        bool awake = IsTextAwake;
        // Asymmetric transitions: snappy wake (220-240ms) on hover, soft settle (360-460ms) into idle.
        bool animOn = uiSettings.AnimationsEnabled;
        var mainDur = TimeSpan.FromMilliseconds(awake ? 240 : 460);
        var subDur = TimeSpan.FromMilliseconds(awake ? 220 : 340);
        if (!animOn)
        {
            if (countdownStream.OpacityTransition != null) countdownStream.OpacityTransition = null;
            if (captionStream.OpacityTransition != null) captionStream.OpacityTransition = null;
            if (stats.OpacityTransition != null) stats.OpacityTransition = null;
            if (textLayer.ScaleTransition != null) textLayer.ScaleTransition = null;
        }
        else
        {
            if (countdownStream.OpacityTransition == null || countdownStream.OpacityTransition.Duration != mainDur)
                countdownStream.OpacityTransition = new ScalarTransition { Duration = mainDur };
            if (captionStream.OpacityTransition == null || captionStream.OpacityTransition.Duration != subDur)
                captionStream.OpacityTransition = new ScalarTransition { Duration = subDur };
            if (stats.OpacityTransition == null || stats.OpacityTransition.Duration != subDur)
                stats.OpacityTransition = new ScalarTransition { Duration = subDur };
            if (textLayer.ScaleTransition == null || textLayer.ScaleTransition.Duration != mainDur)
                textLayer.ScaleTransition = new Vector3Transition { Duration = mainDur };
        }
        double mainOp = awake ? 1.0 : idlePct / 100.0;
        double subOp = awake ? 1.0 : 0.0;
        if (Math.Abs(countdownStream.Opacity - mainOp) > 0.001) countdownStream.Opacity = mainOp;
        if (Math.Abs(captionStream.Opacity - subOp) > 0.001) captionStream.Opacity = subOp;
        if (Math.Abs(stats.Opacity - subOp) > 0.001) stats.Opacity = subOp;
        ApplyCountdownWeight();
        textLayer.CenterPoint = new System.Numerics.Vector3((float)(textLayer.ActualWidth * 0.5), (float)(textLayer.ActualHeight * 0.5), 0f);
        bool minimalIdle = presentation.IsMinimalIdle(settings, cardPointerInside);
        float targetScale = awake || minimalIdle ? 1.0f : 0.94f;
        if (MathF.Abs(textLayer.Scale.X - targetScale) > 0.001f)
            textLayer.Scale = new System.Numerics.Vector3(targetScale, targetScale, 1f);
        SetIdleBreathActive(!awake && !minimalIdle && idlePct > 0 && uiSettings.AnimationsEnabled);
        if (EffectiveShowCoinJar)
        {
            if (coinJarVisualHost != null)
            {
                if (!animOn || !coinBankButton.IsLoaded)
                {
                    if (coinJarVisualHost.OpacityTransition != null) coinJarVisualHost.OpacityTransition = null;
                }
                else if (coinJarVisualHost.OpacityTransition == null || coinJarVisualHost.OpacityTransition.Duration != subDur)
                {
                    try { coinJarVisualHost.OpacityTransition = new ScalarTransition { Duration = subDur }; } catch { }
                }
                coinJarVisualHost.Opacity = awake ? 1 : 0;
            }
            coinBankButton.IsHitTestVisible = awake;
            if (!awake) HideCoinBankBalance();
        }
    }

    bool minimalIdleVisualActive;
    bool minimalIdleActive;

    void UpdateMinimalIdlePresentation()
    {
        if (textLayer == null) return;
        bool minimal = presentation.IsMinimalIdle(settings, cardPointerInside);
        if (minimal != minimalIdleVisualActive)
        {
            minimalIdleVisualActive = minimal;
            if (minimal)
            {
                // Let 3D Koi, pets & effects stay alive while fading out, then pause once fully invisible.
                if (uiSettings.AnimationsEnabled)
                {
                    if (minimalIdlePauseTimer == null)
                    {
                        minimalIdlePauseTimer = DispatcherQueue.CreateTimer();
                        minimalIdlePauseTimer.Interval = TimeSpan.FromMilliseconds(420);
                        minimalIdlePauseTimer.IsRepeating = false;
                        minimalIdlePauseTimer.Tick += (_, __) =>
                        {
                            minimalIdlePauseTimer.Stop();
                            if (!disposed && !exiting && minimalIdleVisualActive)
                            {
                                minimalIdleActive = true;
                                ApplyMinimalIdleWorkPause(true);
                            }
                        };
                    }
                    minimalIdlePauseTimer.Stop();
                    minimalIdlePauseTimer.Start();
                }
                else
                {
                    minimalIdlePauseTimer?.Stop();
                    minimalIdleActive = true;
                    ApplyMinimalIdleWorkPause(true);
                }
            }
            else
            {
                // Cancel pending pause and resume background stories on the next low-priority tick
                // so Frame 0 of the wake translation/fade never hitches.
                minimalIdlePauseTimer?.Stop();
                if (minimalIdleActive)
                {
                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                    {
                        if (!disposed && !exiting && !minimalIdleVisualActive)
                        {
                            minimalIdleActive = false;
                            ApplyMinimalIdleWorkPause(false);
                        }
                    });
                }
            }
        }
        bool animEnabled = uiSettings.AnimationsEnabled;
        var translateDuration = TimeSpan.FromMilliseconds(minimal ? 460 : 240);
        var fadeDuration = TimeSpan.FromMilliseconds(minimal ? 360 : 240);
        void Fade(UIElement? element)
        {
            if (element == null) return;
            if (!animEnabled)
            {
                if (element.OpacityTransition != null) element.OpacityTransition = null;
            }
            else if (element.OpacityTransition == null || element.OpacityTransition.Duration != fadeDuration)
            {
                element.OpacityTransition = new ScalarTransition { Duration = fadeDuration };
            }
            element.Opacity = minimal ? 0 : 1;
        }
        Fade(idlePetHost);
        if (idlePetHost != null) idlePetHost.IsHitTestVisible = !minimal;
        Fade(idleEffectsHost);
        Fade(waterPetOverlay);

        // ActualOffset is the layout position, independent of an in-flight Translation.
        // This lets rapid pointer reversals and repeated refreshes keep the same target.
        var target = System.Numerics.Vector3.Zero;
        if (minimal && countdownBreathHost != null && card.ActualWidth > 0 && card.ActualHeight > 0)
        {
            float x = (float)(countdown.ActualWidth / 2);
            float y = (float)(countdown.ActualHeight / 2);
            FrameworkElement? node = countdown;
            while (node != null && node != card)
            {
                x += node.ActualOffset.X;
                y += node.ActualOffset.Y;
                node = VisualTreeHelper.GetParent(node) as FrameworkElement;
            }
            if (node == card)
                target = new System.Numerics.Vector3((float)(card.ActualWidth / 2) - x, (float)(card.ActualHeight / 2) - y, 0);
        }
        if (!animEnabled)
        {
            if (textLayer.TranslationTransition != null) textLayer.TranslationTransition = null;
        }
        else if (textLayer.TranslationTransition == null || textLayer.TranslationTransition.Duration != translateDuration)
        {
            textLayer.TranslationTransition = new Vector3Transition { Duration = translateDuration };
        }
        if (System.Numerics.Vector3.DistanceSquared(textLayer.Translation, target) > 0.001f)
            textLayer.Translation = target;
    }

    void PreviewIdleTextOpacity(int? opacity)
    {
        if (disposed || exiting) return;
        ClearAppearancePreviewWake();
        presentation.SetPreviewIdleTextOpacity(opacity);
        UpdateTextIdleOpacity();
    }

    void PreviewMinimalIdle(bool? active)
    {
        if (disposed || exiting) return;
        ClearAppearancePreviewWake();
        presentation.PreviewMinimalIdleActive = active;
        UpdateTextIdleOpacity();
    }

    void PreviewCustomGoal(CustomGoalPreview? preview)
    {
        if (disposed || exiting) return;
        previewCustomGoal = preview;
        UpdateStatsPager();
        Refresh();
    }

    void PreviewWishes(WishesPreview? preview)
    {
        if (disposed || exiting) return;
        previewWishes = preview;
        UpdateStatsPager();
        if (preview is { Enabled: true } && statsWishMode && statsPageIndex == 0 && statsAvailablePages > 1)
            ShowStatsPage(1, animate: true);
    }
    bool UseCompactPetlessCard => presentation.UseCompactPetlessCard(settings);
    double WidgetLogicalWidth => presentation.GetWidgetLogicalWidth(settings, shownWidgetWidth);
    double WidgetLogicalHeight => 190;

    bool? previewShowCoinJar { get => presentation.PreviewShowCoinJar; set => presentation.PreviewShowCoinJar = value; }
    bool EffectiveShowCoinJar => !startupSafeModeActive && presentation.GetEffectiveShowCoinJar(settings);

    void PreviewShowCoinJar(bool? show)
    {
        if (disposed || exiting) return;
        previewShowCoinJar = show;
        if (show == true) TriggerAppearancePreviewWake();
        else if (!show.HasValue) ClearAppearancePreviewWake();
        UpdateCoinJarVisibility();
        UpdateTextIdleOpacity();
    }

    void UpdateCoinJarVisibility()
    {
        bool showJar = EffectiveShowCoinJar;
        coinBankButton.Visibility = showJar ? Visibility.Visible : Visibility.Collapsed;
        if (!showJar)
        {
            if (coinJarVisualHost != null) coinJarVisualHost.Opacity = 0;
            coinBankButton.IsHitTestVisible = false;
            HideCoinBankBalance(immediate: true);
            return;
        }
        bool jarVisible = IsTextAwake;
        if (coinJarVisualHost != null) coinJarVisualHost.Opacity = jarVisible ? 1 : 0;
        coinBankButton.IsHitTestVisible = jarVisible;
        if (!jarVisible) HideCoinBankBalance();
    }

    void ApplySettings(bool reloadPet = true)
    {
        settings.Calendar = calendar;
        settings.PetId = NormalizePet(settings.PetId);
        settings.IdleTextOpacity = Math.Clamp(settings.IdleTextOpacity, 0, 100);
        UpdateTextIdleOpacity();
        UpdateCoinJarVisibility();
        if (!settings.MouseClickThrough) hoverDragArmed = false;
        ApplyWidgetSize();
        ApplyMouseClickThrough();
        desktopSource?.ApplyAllowScreenCapture(settings.AllowScreenCapture);
        ApplyStealthHotkey();
        UpdateHoverDragMonitor();
        CloseReminderPopup();
        pendingReminders = reminderDue = 0;
        reminderUntil = DateTime.MinValue;
        walkTimer?.Stop();
        if (reloadPet) LoadPet();
        reminders.Reset(); Refresh();
    }

}
