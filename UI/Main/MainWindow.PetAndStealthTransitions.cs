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
    void PreviewScale(double value)
    {
        if (disposed || exiting || !double.IsFinite(value)) return;
        double clamped = Math.Clamp(value, .5, 1.5);
        pendingScalePreview = clamped;
        long nowMs = elapsed.ElapsedMilliseconds;
        // 16ms leading + trailing coalescing throttle: instant response on first tick, max ~60Hz relayout on 165-200Hz sliders.
        if (nowMs - lastScalePreviewAppliedMs >= 16)
        {
            scalePreviewThrottleTimer?.Stop();
            ApplyPreviewScaleCore(clamped);
            return;
        }
        if (scalePreviewThrottleTimer == null)
        {
            scalePreviewThrottleTimer = DispatcherQueue.CreateTimer();
            scalePreviewThrottleTimer.Interval = TimeSpan.FromMilliseconds(16);
            scalePreviewThrottleTimer.Tick += (_, __) =>
            {
                scalePreviewThrottleTimer.Stop();
                if (disposed || exiting || !pendingScalePreview.HasValue) return;
                ApplyPreviewScaleCore(pendingScalePreview.Value);
            };
        }
        if (!scalePreviewThrottleTimer.IsRunning) scalePreviewThrottleTimer.Start();
    }

    void ApplyPreviewScaleCore(double value)
    {
        if (disposed || exiting) return;
        pendingScalePreview = null;
        lastScalePreviewAppliedMs = elapsed.ElapsedMilliseconds;
        long applyStarted = GlassProfile.Timestamp();
        if (layoutTransitionActive) CompleteLayoutTransition();
        StopPetTransition();
        StopStealthTransition();
        if (!scalePreviewHostActive) BeginScalePreviewHost();
        else if (scalePreviewSettled && desktopSource.TryGetRenderBounds(out int x, out int y, out int width, out int height))
        {
            scalePreviewSettled = false;
            desktopSource.BeginVisualDrag(x, y, width, height, renderImmediately: false);
        }
        previewScale = value;
        long stageStarted = GlassProfile.Timestamp();
        ApplyWidgetSize();
        double sizeMs = GlassProfile.Ms(stageStarted);
        stageStarted = GlassProfile.Timestamp();
        Refresh();
        if (GlassProfile.Enabled)
            GlassProfile.Event($"scale-apply total={GlassProfile.Ms(applyStarted):F2} size={sizeMs:F2} refresh={GlassProfile.Ms(stageStarted):F2} value={previewScale:F3}");
        // The settings page can remain open for hours after using the ruler.
        // Stop high-frequency capture after input settles, while retaining the host
        // until preview closes so the next jump cannot expose new native backing.
        if (scalePreviewSettleTimer == null)
        {
            scalePreviewSettleTimer = DispatcherQueue.CreateTimer();
            scalePreviewSettleTimer.Interval = TimeSpan.FromMilliseconds(250);
            scalePreviewSettleTimer.Tick += (_, __) =>
            {
                scalePreviewSettleTimer.Stop();
                if (disposed || exiting || !scalePreviewHostActive) return;
                desktopSource.EndVisualDrag(keepBounds: true);
                scalePreviewSettled = true;
                GlassProfile.Event("scale-preview-settled");
            };
        }
        scalePreviewSettleTimer.Stop(); scalePreviewSettleTimer.Start();
    }

    void StopPetTransition()
    {
        transitionCoordinator.Complete(WidgetHostTransitionKind.PetSwitch);
        if (!petTransitionActive) return;
        petTransitionActive = false;
        petTransUseShift = false;
        petTransClock.Stop();
        CompositionTarget.Rendering -= AnimatePetTransition;
    }

    void AnimatePetTransition(object? sender, object args)
    {
        if (disposed || exiting || !petTransitionActive) { StopPetTransition(); return; }
        double scale = PhysicalScale;
        double dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
        double t = uiSettings.AnimationsEnabled ? Math.Clamp(petTransClock.Elapsed.TotalMilliseconds / 240.0, 0, 1) : 1;
        // Cubic ease-out for silky Apple-style settle
        double eased = 1 - Math.Pow(1 - t, 3);
        double curW = petTransStartW + (petTransTargetW - petTransStartW) * eased;
        double curCol = petTransStartCol + (petTransTargetCol - petTransStartCol) * eased;
        double curOp = petTransStartOpacity + (petTransTargetOpacity - petTransStartOpacity) * eased;
        int curX = petTransUseShift ? (int)Math.Round(petTransStartX + (petTransTargetX - petTransStartX) * eased) : native.Position.X;

        surface.Width = curW * scale;
        card.Width = curW * scale;
        if (card.Child is Grid body)
        {
            double rightPad = (20 + (6 - 20) * (curCol / Math.Max(1, 132 * scale))) * scale;
            double leftPad = 20 * scale;
            body.Margin = new Thickness(leftPad, 18 * scale, rightPad, 18 * scale);
            body.ColumnDefinitions[1].Width = new GridLength(Math.Max(0, curCol));
        }
        pet.Opacity = Math.Clamp(curOp, 0, 1);
        int winW = (int)Math.Ceiling(curW * dpi * scale);
        int winH = (int)Math.Ceiling(WidgetLogicalHeight * dpi * scale);
        if (petTransUseShift && curX != native.Position.X)
        {
            SetWindowPos(hwnd, IntPtr.Zero, curX, native.Position.Y, 0, 0, 0x0015 /* SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE */);
        }
        if (scalePreviewHostActive)
        {
            UpdateScalePreviewViewport(winW, winH);
        }

        if (t >= 1)
        {
            bool shifted = petTransUseShift;
            int finalX = petTransTargetX;
            StopPetTransition();
            if (shifted) settings.X = finalX;
            bool keepPreviewHost = settingsShown && scalePreviewHostActive;
            if (!keepPreviewHost)
            {
                if (!previewScale.HasValue && scalePreviewHostActive) EndScalePreviewHost();
                ApplyWidgetSize();
            }
            else
            {
                surface.Width = WidgetLogicalWidth * scale;
                card.Width = WidgetLogicalWidth * scale;
                ApplyTypography();
            }
            if (!(IsRichPet(EffectivePetId) && napActive)) LoadPet();
            RefreshKoi3DRenderColony();
            Refresh();
            if (scalePreviewHostActive)
            {
                desktopSource.EndVisualDrag(keepBounds: true);
                scalePreviewSettled = true;
            }
        }
    }

    void StopStealthTransition()
    {
        transitionCoordinator.Complete(WidgetHostTransitionKind.StealthSwitch);
        if (!stealthTransitionActive) return;
        stealthTransitionActive = false;
        stealthTransClock.Stop();
        CompositionTarget.Rendering -= AnimateStealthTransition;
    }

    void AnimateStealthTransition(object? sender, object args)
    {
        if (disposed || exiting || !stealthTransitionActive) { StopStealthTransition(); return; }
        double scale = PhysicalScale;
        double dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
        if (stealthTransWaitingBackdrop)
        {
            int targetWpx = (int)Math.Ceiling(stealthTransTargetW * dpi * scale);
            int targetHpx = (int)Math.Ceiling(WidgetLogicalHeight * dpi * scale);
            bool covered = !desktopSource.TryGetHostRenderBounds(out int sx, out int sy, out _, out _) ||
                desktopSource.AtlasCovers(sx, sy, Math.Max(1, targetWpx - scalePreviewInsetWidth), Math.Max(1, targetHpx - scalePreviewInsetHeight));
            if (!covered && stealthTransClock.Elapsed.TotalMilliseconds < 110.0)
            {
                desktopSource.Capture();
                return;
            }
            stealthTransWaitingBackdrop = false;
            stealthTransClock.Restart();
        }
        double t = uiSettings.AnimationsEnabled ? Math.Clamp(stealthTransClock.Elapsed.TotalMilliseconds / 240.0, 0, 1) : 1;
        double eased = 1 - Math.Pow(1 - t, 3);
        double curW = stealthTransStartW + (stealthTransTargetW - stealthTransStartW) * eased;
        surface.Width = curW * scale;
        card.Width = curW * scale;
        int winW = (int)Math.Ceiling(curW * dpi * scale);
        int winH = (int)Math.Ceiling(WidgetLogicalHeight * dpi * scale);
        if (scalePreviewHostActive) UpdateScalePreviewViewport(winW, winH);
        if (t >= 1)
        {
            StopStealthTransition();
            if (!previewScale.HasValue && scalePreviewHostActive)
                EndScalePreviewHost();
            ApplyWidgetSize();
            Refresh();
            if (scalePreviewHostActive)
            {
                desktopSource.EndVisualDrag(keepBounds: true);
                scalePreviewSettled = true;
            }
        }
    }

    void RunStealthTransition(double prevW, bool wakeForSwitch = true)
    {
        if (isDragging) EndDrag(null);
        if (layoutTransitionActive) CompleteLayoutTransition();
        StopPetTransition();
        StopStealthTransition();
        if (EffectiveStealthMode) { if (statsPageIndex != 0) statsPageIndex = 0; CloseReminderPopup(); }
        bool followIdlePointer = settings.IdleTextDimEnabled || presentation.PreviewMinimalIdleActive == true;
        if (wakeForSwitch && !followIdlePointer) TriggerAppearancePreviewWake(3000);
        else
        {
            ClearAppearancePreviewWake();
            pointerLeaveIdleTimer?.Stop();
            cardPointerInside = IsCursorOverWidget();
            UpdateTextIdleOpacity();
        }
        UpdateCoinJarVisibility();
        UpdateStatsPager();
        Refresh();
        double targetW = WidgetLogicalWidth;
        if (Math.Abs(prevW - targetW) > 0.5 && uiSettings.AnimationsEnabled)
        {
            if (!scalePreviewHostActive) BeginScalePreviewHost();
            else if (scalePreviewSettled && desktopSource.TryGetRenderBounds(out int x, out int y, out int w, out int h))
            {
                scalePreviewSettled = false;
                desktopSource.BeginVisualDrag(x, y, w, h, renderImmediately: false);
            }
            stealthTransStartW = prevW;
            stealthTransTargetW = targetW;
            if (stealthTransTargetW > stealthTransStartW && desktopSource.TryGetHostRenderBounds(out int sx, out int sy, out _, out _))
            {
                double sDpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
                int targetWpx = (int)Math.Ceiling(stealthTransTargetW * sDpi * PhysicalScale);
                int targetHpx = (int)Math.Ceiling(WidgetLogicalHeight * sDpi * PhysicalScale);
                desktopSource.UpdateVisualBounds(sx, sy, Math.Max(1, targetWpx - scalePreviewInsetWidth), Math.Max(1, targetHpx - scalePreviewInsetHeight));
                desktopSource.Capture();
            }
            stealthTransWaitingBackdrop = stealthTransTargetW > stealthTransStartW;
            transitionCoordinator.Begin(WidgetHostTransitionKind.StealthSwitch, StopStealthTransition);
            stealthTransitionActive = true;
            stealthTransClock.Restart();
            CompositionTarget.Rendering += AnimateStealthTransition;
            if (!stealthTransWaitingBackdrop) AnimateStealthTransition(null, null!);
        }
        else if (Math.Abs(prevW - targetW) > 0.5)
        {
            ApplyWidgetSize();
            Refresh();
        }
    }

    void PreviewStealthMode(bool? enabled)
    {
        if (disposed || exiting) return;
        bool prev = EffectiveStealthMode;
        double prevW = WidgetLogicalWidth;
        previewStealthMode = enabled;
        bool next = EffectiveStealthMode;
        if (prev == next) return;
        RunStealthTransition(prevW, wakeForSwitch: enabled.HasValue);
    }

    void PreviewCompactCardWithoutPet(bool? compact)
    {
        if (disposed || exiting) return;
        bool previous = UseCompactPetlessCard;
        double prevW = petTransitionActive ? card.Width / Math.Max(0.01, PhysicalScale) : WidgetLogicalWidth;
        previewCompactCardWithoutPet = compact;
        if (compact.HasValue) TriggerAppearancePreviewWake();
        else { ClearAppearancePreviewWake(); UpdateTextIdleOpacity(); }
        if (previous == UseCompactPetlessCard) return;

        double targetW = WidgetLogicalWidth;
        if (Math.Abs(prevW - targetW) > 0.5 && uiSettings.AnimationsEnabled)
        {
            if (layoutTransitionActive) CompleteLayoutTransition();
            StopStealthTransition();
            StopPetTransition();
            double scale = PhysicalScale;
            if (!scalePreviewHostActive) BeginScalePreviewHost();
            else if (scalePreviewSettled && desktopSource.TryGetRenderBounds(out int x, out int y, out int w, out int h))
            {
                scalePreviewSettled = false;
                desktopSource.BeginVisualDrag(x, y, w, h, renderImmediately: false);
            }
            petTransStartW = prevW;
            petTransTargetW = targetW;
            double pDpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
            int startWpx = (int)Math.Ceiling(petTransStartW * pDpi * scale);
            int targetWpx = (int)Math.Ceiling(petTransTargetW * pDpi * scale);
            int targetHpx = (int)Math.Ceiling(WidgetLogicalHeight * pDpi * scale);
            petTransStartX = native.Position.X;
            var petArea = DisplayArea.GetFromPoint(new PointInt32(petTransStartX + startWpx / 2, native.Position.Y + targetHpx / 2), DisplayAreaFallback.Nearest).WorkArea;
            petTransTargetX = Math.Clamp(petTransStartX, petArea.X, Math.Max(petArea.X, petArea.X + petArea.Width - targetWpx));
            petTransUseShift = petTransTargetX < petTransStartX;
            if (petTransTargetW > petTransStartW && desktopSource.TryGetHostRenderBounds(out int px, out int py, out _, out _))
            {
                int capX = petTransUseShift ? petTransTargetX + scalePreviewInsetX : px;
                desktopSource.UpdateVisualBounds(capX, py, Math.Max(1, targetWpx - scalePreviewInsetWidth), Math.Max(1, targetHpx - scalePreviewInsetHeight));
                desktopSource.Capture();
            }
            petTransStartCol = 0;
            petTransTargetCol = 0;
            petTransStartOpacity = 0;
            petTransTargetOpacity = 0;
            caption.HorizontalAlignment = HorizontalAlignment.Center;
            countdown.HorizontalAlignment = HorizontalAlignment.Center;
            stats.Margin = new Thickness(0);
            transitionCoordinator.Begin(WidgetHostTransitionKind.PetSwitch, StopPetTransition);
            petTransitionActive = true;
            petTransClock.Restart();
            CompositionTarget.Rendering += AnimatePetTransition;
            AnimatePetTransition(null, null!);
        }
        else
        {
            ApplyWidgetSize();
            Refresh();
        }
    }

    void PreviewShowStatsCard(bool? show)
    {
        if (disposed || exiting) return;
        bool previous = EffectiveShowStatsCard;
        previewShowStatsCard = show;
        if (show.HasValue) TriggerAppearancePreviewWake();
        else { ClearAppearancePreviewWake(); UpdateTextIdleOpacity(); }
        if (previous == EffectiveShowStatsCard) return;
        UpdateAppearance();
    }

    void PreviewPet(string? id)
    {
        if (disposed || exiting) return;
        string? normalized = id == null ? null : NormalizePet(id);
        string prevPet = EffectivePetId;
        bool wasHidden = prevPet == "none";
        // Reverse a running transition from its visible frame, including the pet column.
        double prevW = petTransitionActive ? surface.Width / PhysicalScale : WidgetLogicalWidth;
        double prevCol = petTransitionActive && card.Child is Grid body
            ? body.ColumnDefinitions[1].Width.Value : (wasHidden ? 0 : 132 * PhysicalScale);
        double prevOpacity = petTransitionActive ? pet.Opacity : (wasHidden ? 0 : 1);
        previewPetId = normalized;
        string nextPet = EffectivePetId;
        if (prevPet == nextPet) return;
        bool nextHidden = nextPet == "none";

        // Fast wheel scroll from none -> polar-bear -> panda/cow-cat while width transition is still animating:
        // swap the pet sprite in-place without aborting the transition or tearing down the oversized preview host.
        if (petTransitionActive && wasHidden == nextHidden && !nextHidden)
        {
            bool polar = nextPet == "polar-bear";
            pet.Source = new BitmapImage(new Uri("ms-appx:///assets/" + (polar ? "polar-bear-idle" : nextPet) + ".png"));
            return;
        }

        if (layoutTransitionActive) CompleteLayoutTransition();
        StopStealthTransition();
        StopPetTransition();

        if (wasHidden != nextHidden && uiSettings.AnimationsEnabled)
        {
            double scale = PhysicalScale;
            if (!scalePreviewHostActive) BeginScalePreviewHost();
            else if (scalePreviewSettled && desktopSource.TryGetRenderBounds(out int x, out int y, out int w, out int h))
            {
                scalePreviewSettled = false;
                desktopSource.BeginVisualDrag(x, y, w, h, renderImmediately: false);
            }
            if (!nextHidden)
            {
                pet.Width = 132 * scale;
                pet.Height = 150 * scale;
                pet.Visibility = Visibility.Visible;
                bool polar = nextPet == "polar-bear";
                bool polarNapNow = false;
                if (polar)
                {
                    try { polarNapNow = Logic.NapWindow(DateTime.Now, settings).HasValue; }
                    catch (FormatException) { polarNapNow = false; }
                }
                if (polarNapNow)
                {
                    // Start sleeping pose immediately so rest/after-work hours never flash the office bear.
                    pet.Source = null;
                    UpdateNap(DateTime.Now);
                }
                else
                {
                    pet.Source = new BitmapImage(new Uri("ms-appx:///assets/" + (polar ? "polar-bear-idle" : nextPet) + ".png"));
                }
                pet.Opacity = 0;
            }
            petTransStartW = prevW;
            petTransTargetW = WidgetLogicalWidth;
            double pDpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
            int startWpx = (int)Math.Ceiling(petTransStartW * pDpi * scale);
            int targetWpx = (int)Math.Ceiling(petTransTargetW * pDpi * scale);
            int targetHpx = (int)Math.Ceiling(WidgetLogicalHeight * pDpi * scale);
            petTransStartX = native.Position.X;
            var petArea = DisplayArea.GetFromPoint(new PointInt32(petTransStartX + startWpx / 2, native.Position.Y + targetHpx / 2), DisplayAreaFallback.Nearest).WorkArea;
            petTransTargetX = Math.Clamp(petTransStartX, petArea.X, Math.Max(petArea.X, petArea.X + petArea.Width - targetWpx));
            petTransUseShift = petTransTargetX < petTransStartX;
            if (petTransTargetW > petTransStartW && desktopSource.TryGetHostRenderBounds(out int px, out int py, out _, out _))
            {
                int capX = petTransUseShift ? petTransTargetX + scalePreviewInsetX : px;
                desktopSource.UpdateVisualBounds(capX, py, Math.Max(1, targetWpx - scalePreviewInsetWidth), Math.Max(1, targetHpx - scalePreviewInsetHeight));
                desktopSource.Capture();
            }
            petTransStartCol = prevCol;
            petTransTargetCol = nextHidden ? 0 : 132 * scale;
            petTransStartOpacity = prevOpacity;
            petTransTargetOpacity = nextHidden ? 0 : 1;
            caption.HorizontalAlignment = HorizontalAlignment.Center;
            countdown.HorizontalAlignment = HorizontalAlignment.Center;
            stats.Margin = new Thickness(0);
            transitionCoordinator.Begin(WidgetHostTransitionKind.PetSwitch, StopPetTransition);
            petTransitionActive = true;
            petTransClock.Restart();
            CompositionTarget.Rendering += AnimatePetTransition;
            AnimatePetTransition(null, null!);
        }
        else
        {
            // Pet-to-pet switch (e.g., polar-bear <-> cow-cat <-> panda) keeps the exact same widget size.
            // Skip ApplyWidgetSize() so we never trigger a redundant native.Resize / DWM black flash.
            if (wasHidden != nextHidden || Math.Abs(prevW - WidgetLogicalWidth) > 0.5)
                ApplyWidgetSize();
            LoadPet();
            Refresh();
            if (!nextHidden && uiSettings.AnimationsEnabled)
            {
                petPreviewFadeStory?.Stop();
                pet.Opacity = 1;
                var fade = new DoubleAnimation { From = 0.2, To = 1, Duration = TimeSpan.FromMilliseconds(180), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop };
                var sb = new Storyboard { FillBehavior = FillBehavior.Stop };
                Storyboard.SetTarget(fade, pet);
                Storyboard.SetTargetProperty(fade, "Opacity");
                sb.Children.Add(fade);
                sb.Completed += (_, __) => { try { sb.Stop(); } catch { } if (ReferenceEquals(petPreviewFadeStory, sb)) petPreviewFadeStory = null; };
                petPreviewFadeStory = sb;
                sb.Begin();
            }
        }
    }

    Storyboard? petPreviewFadeStory;

    void ApplyWidgetSize()
    {
        if (layoutHostActive) FinishLayoutHost();
        StopStealthTransition();
        StopPetTransition();
        if (!previewScale.HasValue) EndScalePreviewHost();
        layoutTransitionActive = false; layoutTransitionClock.Stop(); CompositionTarget.Rendering -= AnimateLayoutTransition;
        if (!statsWishMode) salaryArea.Opacity = 1;
        shownWidgetWidth = 368; // Re-measure at the current scale instead of retaining a wider preview.
        double scale = PhysicalScale;
        surface.Width = WidgetLogicalWidth; surface.Height = WidgetLogicalHeight;
        card.Width = WidgetLogicalWidth * scale; card.Height = WidgetLogicalHeight * scale;
        card.RenderTransformOrigin = new Point(0, 0);
        card.RenderTransform = null;
        ApplyTypography();
        card.HorizontalAlignment = HorizontalAlignment.Left; card.VerticalAlignment = VerticalAlignment.Top;
        contentScale.ScaleX = contentScale.ScaleY = scale;
        ambientEffectScale.ScaleX = ambientEffectScale.ScaleY = scale;
        glass.Brush.BlurAmount = 0;
        surface.HorizontalAlignment = HorizontalAlignment.Left; surface.VerticalAlignment = VerticalAlignment.Top;
        pixelScale = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0 * scale;
        int winW = (int)Math.Ceiling(WidgetLogicalWidth * pixelScale);
        int winH = (int)Math.Ceiling(WidgetLogicalHeight * pixelScale);
        // Resolve the target XAML geometry before resizing the native surface.
        // A native resize can present before the next XAML layout/render pass.
        double dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
        if (scalePreviewHostActive)
            UpdateScalePreviewViewport(winW, winH);
        else
        {
            int insetW = 0, insetH = 0;
            if (desktopSource.TryGetHostRenderBounds(out _, out _, out int previousW, out int previousH))
            {
                insetW = Math.Max(0, native.Size.Width - previousW);
                insetH = Math.Max(0, native.Size.Height - previousH);
            }
            int renderW = Math.Max(1, winW - insetW);
            int renderH = Math.Max(1, winH - insetH);
            bool nativeSizeChanged = native.Size.Width != winW || native.Size.Height != winH;
            if (nativeSizeChanged)
            {
                EnsureRenderEraseMonitor();
                SetRenderGeometry(renderW, renderH, dpi, scale);
                native.Resize(new SizeInt32(winW, winH));
                ClearTransparentHostBackground();
                UpdateRenderViewport();
            }
            else if (Math.Abs(surface.Width - renderW / dpi) > 0.5 || Math.Abs(surface.Height - renderH / dpi) > 0.5)
            {
                SetRenderGeometry(renderW, renderH, dpi, scale);
                UpdateRenderViewport();
            }
        }
        if (native.Presenter is OverlappedPresenter presenter) presenter.IsAlwaysOnTop = settings.Topmost;
        int posX = (int)settings.X;
        int posY = (int)settings.Y;
        bool hasPosition = posX != -1 || posY != -1;
        var area = hasPosition
            ? DisplayArea.GetFromPoint(new PointInt32(posX + winW / 2, posY + winH / 2), DisplayAreaFallback.Nearest).WorkArea
            : DisplayArea.GetFromWindowId(native.Id, DisplayAreaFallback.Primary).WorkArea;
        if (posX == -1 && posY == -1)
        {
            posX = area.X + Math.Max(0, (area.Width - winW) / 2);
            posY = area.Y + Math.Max(0, (area.Height - winH) / 2);
        }
        else
        {
            // Clamp to screen work area to prevent disappearing off-screen
            posX = Math.Clamp(posX, area.X, Math.Max(area.X, area.X + area.Width - winW));
            posY = Math.Clamp(posY, area.Y, Math.Max(area.Y, area.Y + area.Height - winH));
        }
        if (native.Position.X != posX || native.Position.Y != posY)
            native.Move(new PointInt32(posX, posY));
        RefreshKoi3DRenderColony();
    }

}
