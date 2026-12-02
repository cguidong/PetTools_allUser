using System;
using System.Collections.Generic;
using System.Globalization;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics;

namespace OffWorkWidget.WinUI
{
    public sealed partial class SettingsWindow
    {
        void CloseSettings(bool forceDestroy = false)
        {
            if (windowClosed) return;
            if (forceDestroy || allowRealClose || formHasUnsavedChanges || salaryAuthorized || privacyPromptOpen || savingSettings || backupBusy)
            {
                allowRealClose = true;
                // Hide the composed frame before Closed disconnects its backdrop and rounded clip.
                try { native.Hide(); } catch { }
                Close();
                return;
            }
            HideForReuse();
        }

        void HideForReuse()
        {
            if (windowClosed) return;
            formDirtyReady = false;
            try { positionPreview?.Close(); } catch { }
            try { amountDurationFlyout?.Hide(); } catch { }
            scrollRailTimer?.Stop();
            pendingAppearanceMode = null;
            FinishThemeFade();
            CancelScaleGesture(); scaleInput?.ReleasePointerCaptures();
            recordingStealthHotkey = false;
            raisedForActivation = false;
            if (salaryAuthorized) LockSalaryEditor();
            bridge.CancelAllPreviews();
            try { settingsScroll?.ChangeView(null, 0, null, true); } catch { }
            try { native.Hide(); } catch { }
            HiddenForReuse?.Invoke();
        }

        internal void ForceClose()
        {
            allowRealClose = true;
            if (windowClosed) return;
            try { native.Hide(); } catch { }
            try { Close(); } catch { }
        }

        internal void PrepareForReopen(bool clickThrough, bool stealth, bool idleDim)
        {
            if (windowClosed) return;
            RunWithoutDirtyTracking(() =>
            {
                RefreshMouseClickThrough(clickThrough);
                RefreshStealthClockMode(stealth);
                RefreshIdleTextDim(idleDim);
                RefreshSalaryLayoutButton();
                PruneExpiredAdjustments();
                refreshEffectShop?.Invoke();
                PositionWindow();
            });
        }

        static IntPtr sharedSmallIconHandle;
        static IntPtr sharedBigIconHandle;
        static bool sharedIconsLoaded;

        static void ApplySharedWindowIcon(IntPtr windowHwnd)
        {
            if (!sharedIconsLoaded)
            {
                sharedIconsLoaded = true;
                string icon = Path.Combine(AppContext.BaseDirectory, "assets", "app-icon.ico");
                if (File.Exists(icon))
                {
                    sharedSmallIconHandle = LoadImageW(IntPtr.Zero, icon, 1 /* IMAGE_ICON */, 16, 16, 0x0010 /* LR_LOADFROMFILE */);
                    sharedBigIconHandle = LoadImageW(IntPtr.Zero, icon, 1 /* IMAGE_ICON */, 32, 32, 0x0010 /* LR_LOADFROMFILE */);
                }
            }
            const uint WM_SETICON = 0x0080;
            if (sharedSmallIconHandle != IntPtr.Zero) SendMessageW(windowHwnd, WM_SETICON, IntPtr.Zero, sharedSmallIconHandle);
            if (sharedBigIconHandle != IntPtr.Zero) SendMessageW(windowHwnd, WM_SETICON, (IntPtr)1, sharedBigIconHandle);
        }

        void PositionWindow()
        {
            ApplySharedWindowIcon(hwnd);
            var area = DisplayArea.GetFromWindowId(native.Id, DisplayAreaFallback.Primary).WorkArea;
            double dpi = Math.Max(96, GetDpiForWindow(hwnd)) / 96d;
            int width = Math.Min((int)Math.Round(344 * dpi), area.Width);
            int height = Math.Min((int)Math.Round(580 * dpi), area.Height);
            native.Resize(new SizeInt32(width, height));
            native.Move(new PointInt32(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2));
            UpdateWindowContour();
        }

        void UpdateWindowContour()
        {
            if (windowClosed) return;
            // A composition clip has fractional-alpha edges; a native window
            // region only keeps or discards complete pixels and creates stair steps.
            SetWindowRgn(hwnd, IntPtr.Zero, false);
            double width = windowSurface.ActualWidth, height = windowSurface.ActualHeight;
            // Establish the contour before the first XAML layout is presented.
            if ((width <= 0 || height <= 0) && GetClientRect(hwnd, out ClientRect bounds))
            {
                double dpi = Math.Max(96, GetDpiForWindow(hwnd)) / 96d;
                width = (bounds.Right - bounds.Left) / dpi;
                height = (bounds.Bottom - bounds.Top) / dpi;
            }
            if (width > 0 && height > 0)
            {
                var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(windowContent);
                if (windowGeometry == null)
                {
                    // Keep the tinted content and footer inside the acrylic outline.
                    windowGeometry = visual.Compositor.CreateRoundedRectangleGeometry();
                    visual.Clip = visual.Compositor.CreateGeometricClip(windowGeometry);
                }
                windowGeometry.Size = new System.Numerics.Vector2((float)width, (float)height);
                windowGeometry.CornerRadius = new System.Numerics.Vector2((float)WindowCornerRadius);
            }
            IntPtr render = FindWindowEx(hwnd, IntPtr.Zero, "Microsoft.UI.Content.DesktopChildSiteBridge", null);
            if (render != IntPtr.Zero && render != frameRenderHandle)
            {
                renderFrameMonitor?.Dispose(); frameRenderHandle = render;
                renderFrameMonitor = new WinUIEx.Messaging.WindowMessageMonitor(render);
                renderFrameMonitor.WindowMessageReceived += SuppressFrameBackground;
            }
        }

        void SuppressFrameBackground(object? sender, WinUIEx.Messaging.WindowMessageEventArgs args)
        {
            if (args.Message.MessageId == 0x0010 /* WM_CLOSE */ && args.Message.Hwnd == hwnd)
            {
                if (!allowRealClose && !windowClosed && !formHasUnsavedChanges && !salaryAuthorized && !privacyPromptOpen && !savingSettings && !backupBusy)
                {
                    args.Result = IntPtr.Zero;
                    args.Handled = true;
                    DispatcherQueue.TryEnqueue(HideForReuse);
                }
                return;
            }
            if ((args.Message.MessageId == 0x007E /* WM_DISPLAYCHANGE */ || args.Message.MessageId == 0x031E /* WM_DWMCOMPOSITIONCHANGED */) &&
                args.Message.Hwnd == hwnd)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (windowClosed) return;
                    try
                    {
                        int round = 1, noBorder = -2, ncDisabled = 1;
                        DwmSetWindowAttribute(hwnd, 2, ref ncDisabled, 4);
                        DwmSetWindowAttribute(hwnd, 33, ref round, 4);
                        DwmSetWindowAttribute(hwnd, 34, ref noBorder, 4);
                        var margins = new DwmMargins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
                        DwmExtendFrameIntoClientArea(hwnd, ref margins);
                    }
                    catch { }
                    SyncSettingsBackdrop(recreateIfLost: true);
                    ApplyThemeBrushes();
                    UpdateWindowContour();
                });
                return;
            }
            // Keep the pixels outside the rounded clip fully transparent instead
            // of letting the default erase paint them.
            if (args.Message.MessageId != 0x0014) return;
            args.Result = (IntPtr)1; args.Handled = true;
        }

        void ChangeAppearance(AppearanceMode mode)
        {
            // Complete the click/pointer dispatch before updating theme resources.
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () =>
            {
                if (windowClosed || (!themeReady && !root.IsLoaded)) return;
                if (themeFadeActive && Environment.TickCount64 - themeFadeStartedAt > 700)
                    FinishThemeFade();
                if (themeFadeActive || autoThemeCaptureActive || manualThemeCaptureActive)
                {
                    pendingAppearanceMode = mode;
                    return;
                }
                bool targetAutomatic = mode == AppearanceMode.Automatic;
                bool targetNight = mode == AppearanceMode.Night;
                if (automatic == targetAutomatic && (targetAutomatic || night == targetNight)) return;
                MarkFormDirty();
                // Snapshot the outgoing theme before RequestedTheme swaps every
                // built-in brush, then fade the snapshot over the new theme.
                manualThemeCaptureActive = true;
                try
                {
                    var snapshot = await CaptureThemeSnapshotAsync();
                    if (windowClosed) return;
                    automatic = targetAutomatic;
                    night = targetNight;
                    ShowThemeFade(snapshot);
                    ApplyTheme();
                    StartThemeFadeAnimation();
                }
                catch
                {
                    if (!windowClosed)
                    {
                        try
                        {
                            automatic = targetAutomatic;
                            night = targetNight;
                            FinishThemeFade();
                            ApplyTheme();
                        }
                        catch { }
                    }
                }
                finally
                {
                    manualThemeCaptureActive = false;
                    try { ConsumePendingAppearance(); } catch { }
                }
            });
        }

        void ConsumePendingAppearance()
        {
            if (windowClosed || themeFadeActive || autoThemeCaptureActive || manualThemeCaptureActive) return;
            var pending = pendingAppearanceMode;
            pendingAppearanceMode = null;
            if (pending.HasValue) ChangeAppearance(pending.Value);
        }

        async void OnActualThemeChanged()
        {
            if (windowClosed || !themeReady || !automatic) return;
            // RequestedTheme changes raise this event on a later turn. Those
            // self-induced events keep the brushes in step but must not start
            // another fade, or automatic mode would toggle in a loop.
            if (Environment.TickCount64 < ignoreThemeEventUntil)
            {
                ApplyThemeBrushes();
                return;
            }
            if (!animationSettings.AnimationsEnabled || autoThemeCaptureActive || manualThemeCaptureActive || !IsWindowVisible(hwnd))
            {
                ApplyThemeBrushes();
                return;
            }
            // Rebuild the outgoing theme for one snapshot. Setting RequestedTheme
            // on this turn keeps the new theme from painting before the fade.
            autoThemeCaptureActive = true;
            try
            {
                var outgoing = root.ActualTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
                ignoreThemeEventUntil = Environment.TickCount64 + ThemeEventGuardMs;
                root.RequestedTheme = outgoing;
                windowSurface.RequestedTheme = outgoing;
                var snapshot = await CaptureThemeSnapshotAsync();
                if (windowClosed || !automatic) return;
                ignoreThemeEventUntil = Environment.TickCount64 + ThemeEventGuardMs;
                root.RequestedTheme = ElementTheme.Default;
                windowSurface.RequestedTheme = ElementTheme.Default;
                ShowThemeFade(snapshot);
                ApplyThemeBrushes();
                StartThemeFadeAnimation();
            }
            catch (Exception error)
            {
                App.RecordFailure(error);
                if (!windowClosed)
                {
                    try
                    {
                        root.RequestedTheme = ElementTheme.Default;
                        windowSurface.RequestedTheme = ElementTheme.Default;
                        FinishThemeFade();
                    }
                    catch { }
                }
            }
            finally
            {
                autoThemeCaptureActive = false;
                try { ConsumePendingAppearance(); } catch { }
            }
        }

        void SyncSettingsBackdrop(bool recreateIfLost = false)
        {
            if (windowClosed) return;
            bool allowHardware = ActiveAcrylicBackdrop.CanUseHardwareAcrylic();
            frostedBackground.RequestedTheme = root.ActualTheme;
            if (!allowHardware)
            {
                if (settingsAcrylic != null || frostedBackground.SystemBackdrop != null)
                {
                    settingsAcrylic = null;
                    try { frostedBackground.SystemBackdrop = null; } catch { }
                }
                return;
            }
            if (recreateIfLost && frostedBackground.SystemBackdrop == null)
            {
                settingsAcrylic = null;
            }
            if (settingsAcrylic == null)
            {
                try
                {
                    var acrylic = ActiveAcrylicBackdrop.CreateSafeAcrylic();
                    settingsAcrylic = acrylic;
                    frostedBackground.SystemBackdrop = acrylic;
                }
                catch
                {
                    settingsAcrylic = null;
                    try { frostedBackground.SystemBackdrop = null; } catch { }
                }
            }
        }

        void ApplyTheme()
        {
            var requested = automatic ? ElementTheme.Default : night ? ElementTheme.Dark : ElementTheme.Light;
            ignoreThemeEventUntil = Environment.TickCount64 + ThemeEventGuardMs;
            root.RequestedTheme = requested;
            windowSurface.RequestedTheme = requested;
            SyncSettingsBackdrop();
            // Keep the backdrop target alive while pointer input is being dispatched.
            // When hardware acrylic is disconnected (WARP/no-GPU/RDP/Win10 fallback),
            // ApplyThemeBrushes paints an opaque surface so no black transparent box appears.
            ApplyThemeBrushes();
        }

        async Task<RenderTargetBitmap?> CaptureThemeSnapshotAsync()
        {
            try
            {
                if (!IsWindowVisible(hwnd) || !root.IsLoaded || root.ActualWidth <= 0 || root.ActualHeight <= 0) return null;
                var bitmap = new RenderTargetBitmap();
                Task renderTask = bitmap.RenderAsync(root).AsTask();
                Task completed = await Task.WhenAny(renderTask, Task.Delay(400));
                if (completed != renderTask) return null;
                await renderTask;
                return bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0 ? bitmap : null;
            }
            catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex))
            {
                return null;
            }
        }

        void ShowThemeFade(RenderTargetBitmap? snapshot)
        {
            themeFadeStoryboard?.Stop();
            themeFadeStoryboard = null;
            themeFadeActive = false;
            if (snapshot == null || !animationSettings.AnimationsEnabled)
            {
                themeFadeImage.Source = null;
                themeFadeLayer.Opacity = 0;
                themeFadeLayer.Visibility = Visibility.Collapsed;
                return;
            }
            themeFadeImage.Source = snapshot;
            themeFadeLayer.Opacity = 1;
            themeFadeLayer.Visibility = Visibility.Visible;
            themeFadeActive = true;
            themeFadeStartedAt = Environment.TickCount64;
        }

        void StartThemeFadeAnimation()
        {
            if (!themeFadeActive) return;
            if (!animationSettings.AnimationsEnabled) { FinishThemeFade(); return; }
            var fade = new DoubleAnimation
            {
                From = 1,
                To = 0,
                Duration = new Duration(TimeSpan.FromMilliseconds(320)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(fade, themeFadeLayer);
            Storyboard.SetTargetProperty(fade, "Opacity");
            var storyboard = new Storyboard();
            storyboard.Children.Add(fade);
            storyboard.Completed += (_, __) => { if (ReferenceEquals(themeFadeStoryboard, storyboard)) FinishThemeFade(); };
            themeFadeStoryboard = storyboard;
            storyboard.Begin();
        }

        void FinishThemeFade()
        {
            try { themeFadeStoryboard?.Stop(); } catch { }
            themeFadeStoryboard = null;
            themeFadeActive = false;
            themeFadeImage.Source = null;
            themeFadeLayer.Opacity = 0;
            themeFadeLayer.Visibility = Visibility.Collapsed;
            ConsumePendingAppearance();
        }

        void ApplyThemeBrushes()
        {
            bool dark = root.ActualTheme == ElementTheme.Dark;
            frostedBackground.RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light;
            UiTypography.Apply(root, dark);
            cornerMaterial.Color = dark ? Windows.UI.Color.FromArgb(233, 45, 45, 45) : Windows.UI.Color.FromArgb(226, 245, 245, 245);
            // All appearance modes share the same glass surface; when hardware acrylic is
            // absent or disconnected (no-GPU WARP / RDP / Win10 fallback / TDR), fall back
            // to an opaque tint so the TransparentTintBackdrop host never renders black.
            bool hasAcrylic = settingsAcrylic != null && frostedBackground.SystemBackdrop != null;
            pageBackgroundBrush.Color = hasAcrylic
                ? (dark ? Windows.UI.Color.FromArgb(0, 40, 40, 44) : Windows.UI.Color.FromArgb(0, 255, 255, 255))
                : (dark ? Windows.UI.Color.FromArgb(248, 30, 30, 34) : Windows.UI.Color.FromArgb(250, 246, 246, 249));
            root.Background = pageBackgroundBrush;
            footerActionBrush.Color = dark ? Windows.UI.Color.FromArgb(255, 58, 58, 60) : Windows.UI.Color.FromArgb(255, 229, 229, 234);
            footerSaveBgBrush.Color = dark ? Windows.UI.Color.FromArgb(255, 242, 242, 247) : Windows.UI.Color.FromArgb(255, 24, 24, 27);
            footerSaveHoverBrush.Color = dark ? Windows.UI.Color.FromArgb(255, 226, 226, 232) : Windows.UI.Color.FromArgb(255, 42, 42, 46);
            footerSavePressedBrush.Color = dark ? Windows.UI.Color.FromArgb(255, 206, 206, 214) : Windows.UI.Color.FromArgb(255, 58, 58, 64);
            footerSaveFgBrush.Color = dark ? Windows.UI.Color.FromArgb(255, 24, 24, 27) : Windows.UI.Color.FromArgb(255, 255, 255, 255);
            footerBackgroundBrush.Color = dark ? Windows.UI.Color.FromArgb(190, 28, 28, 30) : Windows.UI.Color.FromArgb(210, 242, 242, 247);
            if (footerFade.GradientStops.Count == 2)
            {
                var c = footerBackgroundBrush.Color;
                footerFade.GradientStops[0].Color = Windows.UI.Color.FromArgb(0, c.R, c.G, c.B);
                footerFade.GradientStops[1].Color = c;
            }
            if (headerFade.GradientStops.Count == 4)
            {
                var c = footerBackgroundBrush.Color;
                double[] strengths = { 1, .8, .28, 0 };
                for (int i = 0; i < strengths.Length; i++)
                    headerFade.GradientStops[i].Color = Windows.UI.Color.FromArgb((byte)Math.Round(c.A * strengths[i]), c.R, c.G, c.B);
            }
            headerBackgroundBrush.Color = footerBackgroundBrush.Color;
            UpdateHeaderTransition();
            if (eyeGlassBrush.GradientStops.Count == 0)
            {
                eyeGlassBrush.Center = new Windows.Foundation.Point(.5, .5);
                eyeGlassBrush.GradientOrigin = new Windows.Foundation.Point(.5, .5);
                eyeGlassBrush.RadiusX = .5;
                eyeGlassBrush.RadiusY = .5;
                foreach (double offset in new[] { 0, .45, .7, .88, 1 })
                    eyeGlassBrush.GradientStops.Add(new GradientStop { Offset = offset });
            }
            // Neutral ink-toned fill with a long fade and no rim, so the chip
            // has no visible edge against the card.
            byte chipTone = dark ? (byte)242 : (byte)28;
            eyeGlassBrush.GradientStops[0].Color = Windows.UI.Color.FromArgb(dark ? (byte)18 : (byte)10, chipTone, chipTone, chipTone);
            eyeGlassBrush.GradientStops[1].Color = Windows.UI.Color.FromArgb(dark ? (byte)16 : (byte)9, chipTone, chipTone, chipTone);
            eyeGlassBrush.GradientStops[2].Color = Windows.UI.Color.FromArgb(dark ? (byte)12 : (byte)7, chipTone, chipTone, chipTone);
            eyeGlassBrush.GradientStops[3].Color = Windows.UI.Color.FromArgb(dark ? (byte)5 : (byte)3, chipTone, chipTone, chipTone);
            eyeGlassBrush.GradientStops[4].Color = Windows.UI.Color.FromArgb(0, chipTone, chipTone, chipTone);
            if (chipHoverBrush.GradientStops.Count == 0)
            {
                chipHoverBrush.Center = new Windows.Foundation.Point(.5, .5);
                chipHoverBrush.GradientOrigin = new Windows.Foundation.Point(.5, .5);
                chipHoverBrush.RadiusX = .5;
                chipHoverBrush.RadiusY = .5;
                foreach (double offset in new[] { 0, .7, .88, 1 })
                    chipHoverBrush.GradientStops.Add(new GradientStop { Offset = offset });
            }
            chipHoverBrush.GradientStops[0].Color = Windows.UI.Color.FromArgb(dark ? (byte)42 : (byte)26, chipTone, chipTone, chipTone);
            chipHoverBrush.GradientStops[1].Color = Windows.UI.Color.FromArgb(dark ? (byte)36 : (byte)22, chipTone, chipTone, chipTone);
            chipHoverBrush.GradientStops[2].Color = Windows.UI.Color.FromArgb(dark ? (byte)18 : (byte)11, chipTone, chipTone, chipTone);
            chipHoverBrush.GradientStops[3].Color = Windows.UI.Color.FromArgb(0, chipTone, chipTone, chipTone);
            if (autoAppearanceButton != null)
            {
                // Crisp uniform translucent circle fill + fine rim (matching the clean flat glass style).
                appearanceSelectionBrush.Color = dark
                    ? Windows.UI.Color.FromArgb(38, 255, 255, 255)
                    : Windows.UI.Color.FromArgb(215, 255, 255, 255);
                appearanceSelectionRimBrush.Color = dark
                    ? Windows.UI.Color.FromArgb(48, 255, 255, 255)
                    : Windows.UI.Color.FromArgb(32, 0, 0, 0);
                void StyleAppearance(Button button, bool selected)
                {
                    button.Background = selected ? appearanceSelectionBrush : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                    button.BorderBrush = selected ? appearanceSelectionRimBrush : null;
                    button.BorderThickness = selected ? new Thickness(1) : new Thickness(0);
                    button.Foreground = selected ? accentBlue : inkBrush;
                }
                StyleAppearance(autoAppearanceButton, automatic);
                StyleAppearance(dayAppearanceButton, !automatic && !dark);
                StyleAppearance(nightAppearanceButton, !automatic && dark);
                var selected = automatic ? autoAppearanceButton : dark ? nightAppearanceButton : dayAppearanceButton;
                if (appearanceSelectionReady && selected != lastSelectedAppearanceButton &&
                    Environment.TickCount64 >= appearancePopGuardUntil)
                    PopSpringElement(selected);
                lastSelectedAppearanceButton = selected;
                appearanceSelectionReady = true;
            }
            inkBrush.Color = dark ? Windows.UI.Color.FromArgb(255, 242, 242, 247) : Windows.UI.Color.FromArgb(255, 28, 28, 30);
            subInkBrush.Color = dark ? Windows.UI.Color.FromArgb(255, 174, 174, 182) : Windows.UI.Color.FromArgb(255, 107, 107, 116);
            cardBackgroundBrush.Color = dark
                ? Windows.UI.Color.FromArgb(28, 255, 255, 255)
                : Windows.UI.Color.FromArgb(82, 255, 255, 255);
            selectionBackgroundBrush.Color = dark
                ? Windows.UI.Color.FromArgb(70, 255, 255, 255)
                : Windows.UI.Color.FromArgb(210, 255, 255, 255);
            restPresetSelectionBrush.Color = dark
                ? Windows.UI.Color.FromArgb(255, 92, 98, 108)
                : Windows.UI.Color.FromArgb(255, 227, 228, 231);
            restPresetBorderBrush.Color = dark
                ? Windows.UI.Color.FromArgb(115, 148, 154, 166)
                : Windows.UI.Color.FromArgb(112, 196, 198, 202);
            inputBackgroundBrush.Color = dark
                ? Windows.UI.Color.FromArgb(20, 255, 255, 255)
                : Windows.UI.Color.FromArgb(175, 255, 255, 255);
            timeHoverBrush.Color = dark
                ? Windows.UI.Color.FromArgb(50, 255, 255, 255)
                : Windows.UI.Color.FromArgb(255, 210, 215, 227);
            timePressedBrush.Color = dark
                ? Windows.UI.Color.FromArgb(70, 255, 255, 255)
                : Windows.UI.Color.FromArgb(255, 200, 206, 221);
            dividerBrush.Color = dark
                ? Windows.UI.Color.FromArgb(110, 80, 80, 88)
                : Windows.UI.Color.FromArgb(100, 204, 207, 215);
            accentBlue.Color = dark
                ? Windows.UI.Color.FromArgb(255, 10, 132, 255)
                : Windows.UI.Color.FromArgb(255, 0, 122, 255);
            updateHeaderBgBrush.Color = dark
                ? Windows.UI.Color.FromArgb(44, 10, 132, 255)
                : Windows.UI.Color.FromArgb(24, 0, 122, 255);
            updateHeaderHoverBrush.Color = dark
                ? Windows.UI.Color.FromArgb(68, 10, 132, 255)
                : Windows.UI.Color.FromArgb(44, 0, 122, 255);
            updateHeaderPressedBrush.Color = dark
                ? Windows.UI.Color.FromArgb(92, 10, 132, 255)
                : Windows.UI.Color.FromArgb(66, 0, 122, 255);
            updateBadgeDotBrush.Color = dark
                ? Windows.UI.Color.FromArgb(255, 255, 69, 58)
                : Windows.UI.Color.FromArgb(255, 255, 59, 48);
            updateErrorInkBrush.Color = dark
                ? Windows.UI.Color.FromArgb(255, 255, 105, 97)
                : Windows.UI.Color.FromArgb(255, 217, 48, 37);
            updateErrorBgBrush.Color = dark
                ? Windows.UI.Color.FromArgb(40, 255, 69, 58)
                : Windows.UI.Color.FromArgb(22, 217, 48, 37);
            updateBtnHoverBrush.Color = dark
                ? Windows.UI.Color.FromArgb(255, 41, 151, 255)
                : Windows.UI.Color.FromArgb(255, 0, 110, 235);
            updateBtnPressedBrush.Color = dark
                ? Windows.UI.Color.FromArgb(255, 0, 113, 227)
                : Windows.UI.Color.FromArgb(255, 0, 96, 210);
            glassTintBrush.Color = dark
                ? Windows.UI.Color.FromArgb(84, 4, 8, 14)
                : Windows.UI.Color.FromArgb(34, 92, 104, 120);
            if (glassSheenBrush.GradientStops.Count == 3)
            {
                byte top = (byte)(dark ? 8 : 82);
                byte mid = (byte)(dark ? 2 : 24);
                glassSheenBrush.GradientStops[0].Color = Windows.UI.Color.FromArgb(top, 255, 255, 255);
                glassSheenBrush.GradientStops[1].Color = Windows.UI.Color.FromArgb(mid, 255, 255, 255);
                glassSheenBrush.GradientStops[2].Color = Windows.UI.Color.FromArgb(0, 255, 255, 255);
            }
            if (glassRimBrush.GradientStops.Count == 0)
            {
                foreach (double offset in new[] { 0d, .55, 1d })
                    glassRimBrush.GradientStops.Add(new GradientStop { Offset = offset });
            }
            // Light falls from above: bright top edge fading to almost nothing
            // at the bottom, so the outline no longer reads as a hard ring.
            glassRimBrush.GradientStops[0].Color = Windows.UI.Color.FromArgb(dark ? (byte)24 : (byte)58, 255, 255, 255);
            glassRimBrush.GradientStops[1].Color = Windows.UI.Color.FromArgb(dark ? (byte)10 : (byte)24, 255, 255, 255);
            glassRimBrush.GradientStops[2].Color = Windows.UI.Color.FromArgb(dark ? (byte)2 : (byte)6, 255, 255, 255);

            foreach (var card in cardBorders)
            {
                card.Background = cardBackgroundBrush;
            }
        }


        static Windows.UI.Color WheelSurfaceColor(bool dark) =>
            dark ? Windows.UI.Color.FromArgb(255, 44, 44, 46) : Microsoft.UI.Colors.White;

        static SolidColorBrush WheelSelectionBrush(bool dark) => new SolidColorBrush(
            dark ? Windows.UI.Color.FromArgb(255, 58, 58, 60) : Windows.UI.Color.FromArgb(255, 239, 240, 244));

        static double WheelRowOpacity(double distance) => Math.Max(.2, 1 - distance * .3);

    }
}
