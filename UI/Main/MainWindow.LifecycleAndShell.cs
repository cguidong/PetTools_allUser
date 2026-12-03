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
    long startupAmbientEffectEarliest = long.MaxValue;

    void BeginStartupReveal()
    {
        if (startupRevealStarted || disposed) return;
        startupRevealStarted = true;
        var wait = Stopwatch.StartNew();
        startupRevealTimer = DispatcherQueue.CreateTimer();
        startupRevealTimer.Interval = TimeSpan.FromMilliseconds(16);
        startupRevealTimer.Tick += (_, __) =>
        {
            if (disposed) { startupRevealTimer.Stop(); return; }
            // Give the first captured background a chance to arrive, without
            // leaving the widget invisible when capture isn't available.
            if (!desktopSource.IsReady && wait.ElapsedMilliseconds < 300) return;
            startupRevealTimer.Stop();
            if (settings.X == -1 && settings.Y == -1)
            {
                var area = DisplayArea.Primary.WorkArea;
                native.Move(new PointInt32(area.X + Math.Max(0, (area.Width - native.Size.Width) / 2),
                    area.Y + Math.Max(0, (area.Height - native.Size.Height) / 2)));
                UpdateRenderViewport();
                desktopSource.Capture();
            }
            else
            {
                RestorePositionForCurrentTopology();
                EnsureWidgetOnScreen();
            }
            RememberWindowPosition();
            Save();
            ClearTransparentHostBackground();
            // Build SettingsWindow lazily on first OpenSettings() instead of allocating a hidden
            // XAML island + Acrylic backdrop at startup for users who only view the desktop widget.
            startupMaskActive = false;
            SetLayeredWindowAttributes(hwnd, 0, 255, 2 /* LWA_ALPHA */);
            // Strip temporary startup WS_EX_LAYERED immediately while hostSurface.Opacity is still 0,
            // so TransparentTintBackdrop never conflicts with a stale WS_EX_LAYERED flag if DWM/Storyboard pauses.
            ApplyMouseClickThrough();
            UpdateRenderViewport();
            desktopSource.Capture();
            UpdatePetHoverMonitor();
            // Ensure XAML Island commits layout & non-zero opacity immediately so cold-start pointer hits never drop.
            if (hostSurface.Opacity < 0.02) hostSurface.Opacity = 0.02;
            surface.UpdateLayout();
            nextAmbientEffectAt = 0;
            DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
            {
                if (!disposed && !exiting) ShowAmbientShopEffect();
            });

            void FinishStartupReveal()
            {
                if (startupRevealCompleted || disposed) return;
                startupRevealCompleted = true;
                // Allow the just-revealed widget to accept input before constructing animation resources.
                startupAmbientEffectEarliest = elapsed.ElapsedMilliseconds + 500;
                nextAmbientEffectAt = Math.Min(nextAmbientEffectAt, startupAmbientEffectEarliest);
                startupRevealFallbackTimer?.Stop();
                startupRevealFallbackTimer = null;
                if (startupRevealStory != null)
                {
                    try { startupRevealStory.Stop(); } catch { }
                    startupRevealStory = null;
                }
                hostSurface.Opacity = 1;
                ApplyMouseClickThrough();
                UpdateHoverDragMonitor();
                Diag("startup-reveal-done");
                CheckShowJustUpdatedToast();
                CheckShowSafeModeToast();
                CheckShowFirstLaunchGuide();
            }

            if (!uiSettings.AnimationsEnabled || !HardwareCapabilityProbe.Current.HasHardwareGpu)
            {
                FinishStartupReveal();
                return;
            }
            var fade = new DoubleAnimation
            {
                From = 0.02, To = 1, Duration = new Duration(TimeSpan.FromMilliseconds(420)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(fade, hostSurface); Storyboard.SetTargetProperty(fade, "Opacity");
            var reveal = new Storyboard(); reveal.Children.Add(fade);
            startupRevealStory = reveal;
            reveal.Completed += (_, __) => FinishStartupReveal();
            // Safety deadline: if the display is asleep, headless, or in RDP reconnect when auto-starting,
            // XAML Storyboard.Completed can defer indefinitely; guarantee reveal finishes within 560ms.
            startupRevealFallbackTimer = DispatcherQueue.CreateTimer();
            startupRevealFallbackTimer.IsRepeating = false;
            startupRevealFallbackTimer.Interval = TimeSpan.FromMilliseconds(560);
            startupRevealFallbackTimer.Tick += (_, __) => FinishStartupReveal();
            startupRevealFallbackTimer.Start();
            reveal.Begin();
        };
        startupRevealTimer.Start();
    }

    void CheckShowFirstLaunchGuide()
    {
        if (smoke || disposed || exiting) return;
        if (settings.WelcomeHintDismissedVersion >= 4) return;
        ShowWelcomeGuide(markDismissedOnClose: true);
    }

    internal void ShowWelcomeGuide(bool markDismissedOnClose = false)
    {
        if (disposed || exiting) return;
        if (welcomeGuideWindow != null) { try { welcomeGuideWindow.Activate(); } catch { } return; }
        var theme = settings.AutomaticAppearance ? ElementTheme.Default : (settings.NightMode ? ElementTheme.Dark : ElementTheme.Light);
        var guide = new WelcomeGuideWindow(theme, () =>
        {
            welcomeGuideWindow = null;
            ClearAuxiliaryDragMask(AuxiliaryDragSource.WelcomeGuide);
            Diag("welcome-guide-close");
            if (markDismissedOnClose && !disposed && !exiting)
            {
                settings.WelcomeHintDismissed = true;
                settings.WelcomeHintDismissedVersion = 4;
                Save(false);
            }
        });
        guide.DragStateChanged += (dragging, draggedHwnd) =>
            SetAuxiliaryDrag(AuxiliaryDragSource.WelcomeGuide, dragging, draggedHwnd);
        welcomeGuideWindow = guide;
        Diag("welcome-guide-open");
        guide.Activate();
    }

    DispatcherQueueTimer? justUpdatedHideTimer, justUpdatedRemoveTimer;

    void CheckShowJustUpdatedToast()
    {
        if (disposed || exiting) return;
        string? ver = updateService?.ConsumeJustUpdatedVersion();
        if (string.IsNullOrEmpty(ver)) return;
        bool dark = surface.RequestedTheme == ElementTheme.Dark;
        var pillStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        pillStack.Children.Add(new FontIcon
        {
            Glyph = "\uE73E", FontSize = 10.5,
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            Foreground = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(255, 74, 222, 128) : Windows.UI.Color.FromArgb(255, 22, 138, 68)),
            VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
        });
        pillStack.Children.Add(new TextBlock
        {
            Text = $"已更新至 v{ver}", FontFamily = AppTypography.Ui, FontSize = 11.5,
            FontWeight = Microsoft.UI.Text.FontWeights.Normal,
            Foreground = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(240, 244, 245, 248) : Windows.UI.Color.FromArgb(235, 28, 30, 36)),
            VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
        });
        var pill = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 4, 11, 4),
            Margin = new Thickness(0, 10, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(215, 32, 34, 40) : Windows.UI.Color.FromArgb(228, 250, 251, 253)),
            BorderBrush = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(42, 255, 255, 255) : Windows.UI.Color.FromArgb(28, 0, 0, 0)),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
            Opacity = 0,
            OpacityTransition = uiSettings.AnimationsEnabled ? new ScalarTransition { Duration = TimeSpan.FromMilliseconds(260) } : null,
            Child = pillStack
        };
        surface.Children.Add(pill);
        DispatcherQueue.TryEnqueue(() => { if (!disposed && !exiting) pill.Opacity = 1; });
        justUpdatedHideTimer?.Stop();
        justUpdatedRemoveTimer?.Stop();
        justUpdatedHideTimer = DispatcherQueue.CreateTimer();
        justUpdatedHideTimer.Interval = TimeSpan.FromMilliseconds(3800);
        justUpdatedHideTimer.IsRepeating = false;
        justUpdatedHideTimer.Tick += (_, __) =>
        {
            justUpdatedHideTimer = null;
            if (disposed || exiting) return;
            pill.Opacity = 0;
            justUpdatedRemoveTimer?.Stop();
            justUpdatedRemoveTimer = DispatcherQueue.CreateTimer();
            justUpdatedRemoveTimer.Interval = TimeSpan.FromMilliseconds(320);
            justUpdatedRemoveTimer.IsRepeating = false;
            justUpdatedRemoveTimer.Tick += (_, __) =>
            {
                justUpdatedRemoveTimer = null;
                if (!disposed && !exiting) try { surface.Children.Remove(pill); } catch { }
            };
            justUpdatedRemoveTimer.Start();
        };
        justUpdatedHideTimer.Start();
    }

    DispatcherQueueTimer? safeModeToastHideTimer, safeModeToastRemoveTimer;
    DispatcherQueueTimer? clickThroughToastHideTimer, clickThroughToastRemoveTimer;
    Border? activeClickThroughToast;

    void DismissClickThroughHintToast()
    {
        clickThroughToastHideTimer?.Stop();
        clickThroughToastHideTimer = null;
        clickThroughToastRemoveTimer?.Stop();
        clickThroughToastRemoveTimer = null;
        if (activeClickThroughToast != null)
        {
            var prev = activeClickThroughToast;
            activeClickThroughToast = null;
            try { surface.Children.Remove(prev); } catch { }
        }
    }

    void ShowClickThroughHintToast()
    {
        if (disposed || exiting) return;
        clickThroughToastHideTimer?.Stop();
        clickThroughToastRemoveTimer?.Stop();
        if (activeClickThroughToast != null)
        {
            try { surface.Children.Remove(activeClickThroughToast); } catch { }
            activeClickThroughToast = null;
        }
        bool dark = surface.RequestedTheme == ElementTheme.Dark;
        var pill = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(0, 10, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(220, 32, 34, 40) : Windows.UI.Color.FromArgb(232, 250, 251, 253)),
            BorderBrush = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(44, 255, 255, 255) : Windows.UI.Color.FromArgb(28, 0, 0, 0)),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
            Opacity = 0,
            OpacityTransition = uiSettings.AnimationsEnabled ? new ScalarTransition { Duration = TimeSpan.FromMilliseconds(220) } : null,
            Child = new TextBlock
            {
                Text = "已开启穿透 · 悬停或托盘图标可恢复", FontFamily = AppTypography.Ui, FontSize = 11,
                FontWeight = Microsoft.UI.Text.FontWeights.Normal,
                Foreground = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(240, 244, 245, 248) : Windows.UI.Color.FromArgb(235, 28, 30, 36)),
                VerticalAlignment = VerticalAlignment.Center, TextWrapping = TextWrapping.NoWrap,
                IsTextScaleFactorEnabled = false
            }
        };
        activeClickThroughToast = pill;
        surface.Children.Add(pill);
        DispatcherQueue.TryEnqueue(() => { if (!disposed && !exiting && ReferenceEquals(activeClickThroughToast, pill)) pill.Opacity = 1; });
        clickThroughToastHideTimer = DispatcherQueue.CreateTimer();
        clickThroughToastHideTimer.Interval = TimeSpan.FromMilliseconds(3200);
        clickThroughToastHideTimer.IsRepeating = false;
        clickThroughToastHideTimer.Tick += (_, __) =>
        {
            clickThroughToastHideTimer = null;
            if (disposed || exiting || !ReferenceEquals(activeClickThroughToast, pill)) return;
            pill.Opacity = 0;
            clickThroughToastRemoveTimer = DispatcherQueue.CreateTimer();
            clickThroughToastRemoveTimer.Interval = TimeSpan.FromMilliseconds(260);
            clickThroughToastRemoveTimer.IsRepeating = false;
            clickThroughToastRemoveTimer.Tick += (_, __) =>
            {
                clickThroughToastRemoveTimer = null;
                if (!disposed && !exiting && ReferenceEquals(activeClickThroughToast, pill))
                {
                    try { surface.Children.Remove(pill); } catch { }
                    activeClickThroughToast = null;
                }
            };
            clickThroughToastRemoveTimer.Start();
        };
        clickThroughToastHideTimer.Start();
    }

    void CheckShowSafeModeToast()
    {
        if (disposed || exiting || !startupSafeModeActive) return;
        bool dark = surface.RequestedTheme == ElementTheme.Dark;
        var pillStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        pillStack.Children.Add(new TextBlock
        {
            Text = "已进入安全模式（临时关闭金币罐与特效）", FontFamily = AppTypography.Ui, FontSize = 11,
            FontWeight = Microsoft.UI.Text.FontWeights.Normal,
            Foreground = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(245, 253, 224, 71) : Windows.UI.Color.FromArgb(240, 161, 98, 7)),
            VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
        });
        var pill = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 4, 10, 4),
            Margin = new Thickness(0, 10, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(225, 32, 34, 40) : Windows.UI.Color.FromArgb(235, 254, 252, 232)),
            BorderBrush = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(60, 253, 224, 71) : Windows.UI.Color.FromArgb(48, 202, 138, 4)),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
            Opacity = 1,
            Child = pillStack
        };
        surface.Children.Add(pill);
        safeModeToastHideTimer?.Stop();
        safeModeToastRemoveTimer?.Stop();
        safeModeToastHideTimer = DispatcherQueue.CreateTimer();
        safeModeToastHideTimer.Interval = TimeSpan.FromMilliseconds(5500);
        safeModeToastHideTimer.IsRepeating = false;
        safeModeToastHideTimer.Tick += (_, __) =>
        {
            safeModeToastHideTimer = null;
            if (disposed || exiting) return;
            pill.Opacity = 0;
            safeModeToastRemoveTimer = DispatcherQueue.CreateTimer();
            safeModeToastRemoveTimer.Interval = TimeSpan.FromMilliseconds(260);
            safeModeToastRemoveTimer.IsRepeating = false;
            safeModeToastRemoveTimer.Tick += (_, __) =>
            {
                safeModeToastRemoveTimer = null;
                if (!disposed && !exiting) try { surface.Children.Remove(pill); } catch { }
            };
            safeModeToastRemoveTimer.Start();
        };
        safeModeToastHideTimer.Start();
    }

    string GetCurrentDisplayTopologyKey()
    {
        try
        {
            var areas = DisplayArea.FindAll();
            if (areas == null || areas.Count == 0) return "";
            var rects = new System.Collections.Generic.List<(int X, int Y, int Width, int Height)>(areas.Count);
            for (int i = 0; i < areas.Count; i++)
            {
                var b = areas[i].OuterBounds;
                rects.Add((b.X, b.Y, b.Width, b.Height));
            }
            return DisplayTopologyPositionPolicy.BuildTopologyKey(rects);
        }
        catch
        {
            return "";
        }
    }

    void RecordCurrentTopologyPosition(double x, double y)
    {
        if (x == -1 && y == -1) return;
        string key = GetCurrentDisplayTopologyKey();
        if (string.IsNullOrEmpty(key)) return;
        settings.DisplayPositions ??= new();
        DisplayTopologyPositionPolicy.UpsertPosition(settings.DisplayPositions, key, x, y);
    }

    void RestorePositionForCurrentTopology()
    {
        if (disposed || exiting || isDragging) return;
        string key = GetCurrentDisplayTopologyKey();
        if (string.IsNullOrEmpty(key)) return;
        if (!DisplayTopologyPositionPolicy.TryGetPosition(settings.DisplayPositions, key, out double savedX, out double savedY))
            return;
        int tx = (int)Math.Round(savedX);
        int ty = (int)Math.Round(savedY);
        var pos = native.Position;
        if (pos.X == tx && pos.Y == ty) return;
        native.Move(new PointInt32(tx, ty));
        settings.X = tx;
        settings.Y = ty;
    }

    void HideSalary() { if (exiting || disposed) return; salaryPrivacy.Hide(settings); Refresh(); }

    static IntPtr CreateContentRegion(int left, int top, int right, int bottom, int diameter, int guard)
    {
        IntPtr rounded = CreateRoundRectRgn(left - guard, top - guard, right + guard, bottom + guard,
            diameter + guard * 2, diameter + guard * 2);
        if (rounded == IntPtr.Zero) return IntPtr.Zero;
        // Keep the rounded AA guard inside the real XAML viewport. The parent
        // HWND has a spare top row that XAML never paints; exposing it shows a
        // white native edge even when the entire XAML tree is transparent.
        IntPtr content = CreateRectRgn(left, top, right, bottom);
        if (content == IntPtr.Zero) { DeleteObject(rounded); return IntPtr.Zero; }
        try
        {
            if (CombineRgn(rounded, rounded, content, 1 /* RGN_AND */) == 0)
            { DeleteObject(rounded); return IntPtr.Zero; }
            return rounded;
        }
        finally { DeleteObject(content); }
    }

    void TryRegisterSessionNotifications()
    {
        if (disposed) return;
        nextSessionRegistrationAttempt = elapsed.Elapsed.TotalSeconds + 5;
        sessionNotificationRegistered = WTSRegisterSessionNotification(hwnd, 0);
        if (displayPowerNotifyHandle == IntPtr.Zero && hwnd != IntPtr.Zero)
        {
            Guid consoleDisplayGuid = new("6FE69556-704A-47A0-8F24-C28D936FDA47"); // GUID_CONSOLE_DISPLAY_STATE
            displayPowerNotifyHandle = RegisterPowerSettingNotification(hwnd, ref consoleDisplayGuid, 0);
        }
    }

    void OnLayoutHitTest(object? sender, WinUIEx.Messaging.WindowMessageEventArgs args)
    {
        if ((!layoutHostActive && !scalePreviewHostActive) || args.Message.MessageId != 0x0084 /* WM_NCHITTEST */) return;
        long position = args.Message.LParam.ToInt64();
        double x = (short)(position & 0xffff) - (scalePreviewHostActive ? native.Position.X + scalePreviewInsetX : layoutCurrentX + layoutInsetX);
        double y = (short)((position >> 16) & 0xffff) - native.Position.Y - (scalePreviewHostActive ? scalePreviewInsetY : layoutInsetY);
        double width = Math.Max(1, scalePreviewHostActive ? scalePreviewWidth - scalePreviewInsetWidth : layoutCurrentWidth - layoutInsetWidth);
        double height = Math.Max(1, scalePreviewHostActive ? scalePreviewHeight - scalePreviewInsetHeight : layoutTargetHeight - layoutInsetHeight);
        double radius = Math.Min(36 * pixelScale, Math.Min(width, height) * .5);
        if (Win32WindowGeometry.IsOutsideRoundedRect(x, y, width, height, radius))
        {
            args.Result = new IntPtr(-1); // HTTRANSPARENT: spare animation host is not interactive.
            args.Handled = true;
        }
    }

    void EnsureWidgetOnScreen()
    {
        if (disposed || exiting || isDragging) return;
        var pos = native.Position;
        var size = native.Size;
        if (size.Width <= 0 || size.Height <= 0) return;
        var area = DisplayArea.GetFromPoint(new PointInt32(pos.X + size.Width / 2, pos.Y + size.Height / 2), DisplayAreaFallback.Nearest).WorkArea;
        var (x, y) = Win32WindowGeometry.ClampToWorkArea(pos.X, pos.Y, size.Width, size.Height, area.X, area.Y, area.Width, area.Height);
        if (x != pos.X || y != pos.Y)
        {
            native.Move(new PointInt32(x, y));
            settings.X = x;
            settings.Y = y;
            Save(false);
        }
    }

    DispatcherQueueTimer? dwmRecoveryTimer;
    long lastDwmFullRecoveryAt = -1000;
    long lastDisplayDeviceResetAt = -1000;

    void ReapplyDwmWindowAttributes()
    {
        if (disposed || exiting || hwnd == IntPtr.Zero) return;
        try
        {
            int noBorder = Win32Messages.DwmColorNone;
            int ncRenderingDisabled = Win32Messages.DwmNcrpDisabled;
            int doNotRound = Win32Messages.DwmWcpDoNotRound;
            DwmSetWindowAttribute(hwnd, Win32Messages.DwmwaBorderColor, ref noBorder, 4);
            DwmSetWindowAttribute(hwnd, Win32Messages.DwmwaWindowCornerPreference, ref doNotRound, 4);
            DwmSetWindowAttribute(hwnd, Win32Messages.DwmwaNcRenderingPolicy, ref ncRenderingDisabled, 4);
            var margins = new GlassMargins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            DwmExtendFrameIntoClientArea(hwnd, ref margins);
        }
        catch { }
    }

    void RecreateStatsGlassBrush()
    {
        statsGlass = GlassBackdrop.CloneBrush(statsGlass);
        if (EffectiveShowStatsCard && string.IsNullOrEmpty(LiquidGlassWinUI.LiquidGlassBrush.LastError))
            stats.Background = statsGlass;
    }

    void ReapplyDwmWindowTransparency(bool recreateGlassBrush)
    {
        if (disposed || exiting) return;
        ReapplyDwmWindowAttributes();
        glass.RecoverAfterGpuOrDwmReset(backdropCard, recreateBrush: recreateGlassBrush);
        // Always re-apply physical optical scale immediately after brush recreation, even if a drag or
        // layout transition skips UpdateRenderViewport(), so the new brush never drops to 1.0x refraction.
        glass.SynchronizeScale(PhysicalScale);
        if (recreateGlassBrush)
            RecreateStatsGlassBrush();
        surfaceClipBounds = null;
        if (!isDragging && !layoutTransitionActive && !petTransitionActive && !stealthTransitionActive)
            UpdateRenderViewport();
        else
            ClearTransparentHostBackground();
        UpdateAppearance();
    }

    void ScheduleDwmTransparencyRecovery(bool recreateGlassBrush)
    {
        if (disposed || exiting) return;
        long now = elapsed.ElapsedMilliseconds;
        // Always re-apply cheap DWM attributes immediately so the non-client border never turns black,
        // but coalesce heavy SystemBackdrop + LiquidGlassBrush rebuilds during rapid eGPU hotplug bursts
        // (NVIDIA reconnect often emits 5-10 WM_DISPLAYCHANGE/RenderingDeviceReplaced events in 200ms).
        if (now - lastDwmFullRecoveryAt >= 220)
        {
            lastDwmFullRecoveryAt = now;
            ReapplyDwmWindowTransparency(recreateGlassBrush);
        }
        else
        {
            ReapplyDwmWindowAttributes();
        }
        // eGPU hot-unplug often finishes migrating DWM from eGPU -> iGPU 200-350ms AFTER the initial
        // WM_DISPLAYCHANGE / RenderingDeviceReplaced event. Schedule one trailing recovery pass so
        // DWM transparency and LiquidGlassBrush never remain stuck with a black border ring.
        if (dwmRecoveryTimer == null)
        {
            dwmRecoveryTimer = DispatcherQueue.CreateTimer();
            dwmRecoveryTimer.IsRepeating = false;
            dwmRecoveryTimer.Tick += (_, __) =>
            {
                if (disposed || exiting) return;
                lastDwmFullRecoveryAt = elapsed.ElapsedMilliseconds;
                ReapplyDwmWindowTransparency(recreateGlassBrush: true);
                desktopSource.Capture();
            };
        }
        dwmRecoveryTimer.Stop();
        dwmRecoveryTimer.Interval = TimeSpan.FromMilliseconds(350);
        dwmRecoveryTimer.Start();
    }

    void OnSessionChanged(object? sender, WinUIEx.Messaging.WindowMessageEventArgs args)
    {
        if (args.Message.MessageId == Win32Messages.WmTimeChange)
        {
            TimeZoneInfo.ClearCachedData();
            DispatcherQueue.TryEnqueue(() => { if (!disposed && !exiting) Refresh(); });
            return;
        }
        if (args.Message.MessageId == Win32Messages.WmDisplayChange ||
            args.Message.MessageId == Win32Messages.WmDpiChanged ||
            args.Message.MessageId == Win32Messages.WmDwmCompositionChanged)
        {
            bool displayOrDwmChanged = args.Message.MessageId != Win32Messages.WmDpiChanged;
            bool resetDeviceNow = false;
            if (displayOrDwmChanged)
            {
                // On eGPU hot-unplug or DWM restart, discard the dead shared D3D11 device so WGC
                // and CompositionSwapChainPresenter re-bind cleanly onto the surviving GPU adapter.
                // Coalesce back-to-back display/DWM storm messages within 120ms to avoid reset thrashing.
                long nowMs = elapsed.ElapsedMilliseconds;
                if (nowMs - lastDisplayDeviceResetAt >= 120)
                {
                    lastDisplayDeviceResetAt = nowMs;
                    resetDeviceNow = true;
                    CompositorWindowCapture.ResetSharedDevice();
                    // Offload DXGI/GDI teardown & GPU probe off WndProc so display/eGPU hotplug never deadlocks UI.
                    _ = Task.Run(() =>
                    {
                        try { ScreenCaptureExperiment.Release(); } catch { }
                        try { HardwareCapabilityProbe.Refresh(); } catch { }
                    });
                }
            }
            DispatcherQueue.TryEnqueue(() =>
            {
                if (disposed || exiting) return;
                if (displayOrDwmChanged)
                {
                    if (resetDeviceNow) desktopSource.NotifyDisplayOrGpuReset();
                    ScheduleDwmTransparencyRecovery(recreateGlassBrush: true);
                }
                else
                {
                    desktopSource.NotifyDpiChanged();
                    ReapplyDwmWindowAttributes();
                }
                if (!isDragging && !layoutTransitionActive && !petTransitionActive && !stealthTransitionActive)
                {
                    ApplyWidgetSize();
                    surfaceClipBounds = null;
                    UpdateRenderViewport();
                }
                if (displayOrDwmChanged)
                {
                    RestorePositionForCurrentTopology();
                    EnsureWidgetOnScreen();
                }
            });
            return;
        }
        if (args.Message.MessageId == 0x0218 /* WM_POWERBROADCAST */)
        {
            long powerEvent = unchecked((long)args.Message.WParam);
            if (powerEvent == 4 /* PBT_APMSUSPEND */)
            {
                CompositorWindowCapture.ReleaseAll();
                _ = Task.Run(() => { try { ScreenCaptureExperiment.Release(); } catch { } });
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (disposed || exiting) return;
                    koi3DRenderer?.CancelBreachApproach();
                    koi3DRenderer?.SetHungryFishAway(false);
                    koi3DHungryWindow?.Suspend(); SuspendExtraHungryWindows();
                    SyncMusicMonitorSleepState(true);
                    desktopSource.Pause();
                });
            }
            else if (powerEvent is 7 /* PBT_APMRESUMESUSPEND */ or 18 /* PBT_APMRESUMEAUTOMATIC */)
            {
                CompositorWindowCapture.ReleaseAll();
                _ = Task.Run(() =>
                {
                    try { ScreenCaptureExperiment.Release(); } catch { }
                    try { HardwareCapabilityProbe.Refresh(); } catch { }
                });
                TimeZoneInfo.ClearCachedData();
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (disposed || exiting) return;
                    desktopSource.NotifyDpiChanged();
                    EnsureWidgetOnScreen();
                    UpdateWindowSleepState(force: true);
                    if (!windowSleepPaused && !minimalIdleActive) SyncMusicMonitorSleepState(false);
                    if (!windowSleepPaused && !koi3DPausedGlass && IsWindowVisible(hwnd)) desktopSource.Resume();
                    Refresh();
                });
            }
            else if (powerEvent == 10 /* PBT_APMPOWERSTATUSCHANGE */)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (!disposed && !exiting) UpdateWindowSleepState(force: true);
                });
            }
            else if (powerEvent == 0x8013 /* PBT_POWERSETTINGCHANGE */ && args.Message.LParam != IntPtr.Zero)
            {
                try
                {
                    var guid = Marshal.PtrToStructure<Guid>(args.Message.LParam);
                    if (guid == GuidConsoleDisplayState && Marshal.ReadInt32(args.Message.LParam, 16) >= 4)
                    {
                        bool nextOff = Marshal.ReadInt32(args.Message.LParam, 20) == 0;
                        if (nextOff != displayPowerOff)
                        {
                            displayPowerOff = nextOff;
                            Diag("display-power-off=" + nextOff);
                            DispatcherQueue.TryEnqueue(() =>
                            {
                                if (!disposed && !exiting) UpdateWindowSleepState(force: true);
                            });
                        }
                    }
                }
                catch { }
            }
            return;
        }
        if (args.Message.MessageId != 0x02B1) return;
        long change = unchecked((long)args.Message.WParam);
        Diag("session-change " + change);
        if (change is 1 or 2 or 3 or 4)
        {
            CompositorWindowCapture.ReleaseAll();
            _ = Task.Run(() =>
            {
                try { ScreenCaptureExperiment.Release(); } catch { }
                try { HardwareCapabilityProbe.Refresh(); } catch { }
            });
            DispatcherQueue.TryEnqueue(() =>
            {
                if (disposed || exiting) return;
                desktopSource.NotifyDpiChanged();
                if (change is 1 or 3) EnsureWidgetOnScreen();
            });
        }
        else if (change is 7 or 8)
        {
            activitySessionLocked = change == 7;
            UpdateActivityRegistration();
            DispatcherQueue.TryEnqueue(() =>
            {
                if (activitySessionLocked) { EndDrag(null); HideSalary(); }
                UpdateWindowSleepState(force: true);
            });
        }
    }

    void Diag(string note) => App.RecordEvent("widget " + note);

    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, System.Text.StringBuilder name, int count);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] static extern bool WTSRegisterSessionNotification(IntPtr window, uint flags);
    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] static extern bool WTSUnRegisterSessionNotification(IntPtr window);

    static readonly Guid GuidConsoleDisplayState = new("6FE69556-704A-47A0-8F24-C28D936FDA47");

    [DllImport("user32.dll", SetLastError = true)]
    static extern IntPtr RegisterPowerSettingNotification(IntPtr hRecipient, ref Guid PowerSettingGuid, uint Flags);

    [DllImport("user32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] static extern bool UnregisterPowerSettingNotification(IntPtr Handle);

    void OpenSettings()
    {
        if (exiting || disposed) return;
        GlassProfile.Event("settings-opening");
        settingsOpenRequested = true;
        PrepareSettingsWindow();
        if (settingsBuildTimer != null) settingsBuildTimer.Interval = TimeSpan.FromMilliseconds(16);
        if (settingsBuild == null) ShowPreparedSettings();
    }

    void SetAuxiliaryDrag(AuxiliaryDragSource source, bool active, IntPtr windowHandle = default)
    {
        if (disposed || exiting) return;
        if (!auxDragCoordinator.SetSourceState(source, active, windowHandle)) return;
        SyncAuxiliaryDragEffects();
    }

    void ClearAuxiliaryDragMask(AuxiliaryDragSource mask)
    {
        if (!auxDragCoordinator.ClearMask(mask)) return;
        if (disposed || exiting) return;
        SyncAuxiliaryDragEffects();
    }

    void SyncAuxiliaryDragEffects()
    {
        settingsWindowDragging = auxDragCoordinator.IsWindowDragActive;
        SetPetAnimationsDragPaused(isDragging || settingsWindowDragging || windowSleepPaused || minimalIdleActive);
        desktopSource.SetAuxiliaryWindowDrag(settingsWindowDragging, auxDragCoordinator.ActiveDraggedWindowHandle);
        koi3DHungryWindow?.SetUiDragging(auxDragCoordinator.IsAnyDragActive);
        SetExtraHungryWindowsUiDragging(auxDragCoordinator.IsAnyDragActive);
        UpdateActivityRegistration();
    }

    void PrepareSettingsWindow()
    {
        if (settingsWindow != null || exiting || disposed) return;
        var bridge = EnsureSettingsBridge();
        settingsWindow = new SettingsWindow(settings, privacy, bridge);
        settingsWindow.AuxiliaryDragStateChanged += (source, dragging, draggedHwnd) =>
            SetAuxiliaryDrag(source, dragging, draggedHwnd);
        settingsWindow.HiddenForReuse += () =>
        {
            settingsOpenRequested = false;
            settingsShown = false;
            ClearAuxiliaryDragMask(AuxiliaryDragSource.SettingsHeader | AuxiliaryDragSource.ReminderPreview |
                                   AuxiliaryDragSource.ScaleRuler | AuxiliaryDragSource.TimeWheel);
            UpdateActivityRegistration();
        };
        settingsWindow.Closed += (s, e) =>
        {
            settingsBuildTimer?.Stop();
            settingsBuild?.Dispose();
            settingsBuild = null;
            settingsWindow = null;
            settingsOpenRequested = false;
            settingsShown = false;
            ClearAuxiliaryDragMask(AuxiliaryDragSource.SettingsHeader | AuxiliaryDragSource.ReminderPreview |
                                   AuxiliaryDragSource.ScaleRuler | AuxiliaryDragSource.TimeWheel);
            UpdateActivityRegistration();
            if (disposed || exiting) return;
            bridge.CancelAllPreviews();
        };
        settingsBuild = settingsWindow.BuildContent();
        if (settingsBuildTimer == null)
        {
            settingsBuildTimer = DispatcherQueue.CreateTimer();
            settingsBuildTimer.Tick += (_, __) => AdvanceSettingsBuild();
        }
        settingsBuildTimer.Interval = TimeSpan.FromMilliseconds(settingsOpenRequested ? 16 : 55);
        settingsBuildTimer.Start();
    }

    void AdvanceSettingsBuild()
    {
        if (disposed || exiting || settingsWindow == null || settingsBuild == null)
        {
            settingsBuildTimer?.Stop();
            settingsBuild?.Dispose();
            settingsBuild = null;
            return;
        }
        // Defer background settings pre-build chunks while actively dragging the widget.
        if (isDragging && !settingsOpenRequested) return;
        try
        {
            if (settingsBuild.MoveNext()) return;
        }
        catch (Exception ex)
        {
            App.RecordFailure(ex);
            settingsBuildTimer?.Stop();
            var failedBuild = settingsBuild;
            settingsBuild = null;
            var failedWindow = settingsWindow;
            settingsWindow = null;
            settingsOpenRequested = false;
            settingsShown = false;
            try { failedBuild?.Dispose(); }
            catch (Exception cleanupError) { App.RecordFailure(cleanupError); }
            try { failedWindow?.ForceClose(); }
            catch (Exception cleanupError) { App.RecordFailure(cleanupError); }
            return;
        }
        settingsBuild.Dispose();
        settingsBuild = null;
        settingsBuildTimer?.Stop();
        GlassProfile.Event("settings-ready");
        if (settingsOpenRequested) ShowPreparedSettings();
    }

    void ShowPreparedSettings()
    {
        if (settingsWindow == null || exiting || disposed) return;
        settingsOpenRequested = false;
        if (!settingsShown)
        {
            settingsShown = true;
            settingsWindow.PrepareForReopen(settings.MouseClickThrough, settings.StealthClockMode, settings.IdleTextDimEnabled);
        }
        settingsWindow.BringToFront();
        settingsWindow.ReportNonFatalFailure(protectedFeatureMessage);
        GlassProfile.Event("settings-activated");
    }

    WinUIEx.Messaging.WindowMessageMonitor? renderEraseMonitor;
    IntPtr eraseRenderHandle;

    bool disposed;
    void DisposeResources()
    {
        if (disposed) return;
        try { EndDrag(null); } catch (Exception ex) { Debug.WriteLine(ex.Message); }
        disposed = true;
        petAnimationLoads.Cancel();
        petAnimationLoads.Dispose();
        activityInput?.Dispose();
        privacy.EffectUnlockedChanged -= RefreshActivityShopState;
        // Exit already drained queued activity writes before native teardown.
        coinBankTimer?.Stop();
        themeSyncTimer?.Stop();
        themeSyncTimer = null;
        appearancePreviewWakeTimer?.Stop();
        pointerLeaveIdleTimer?.Stop();
        minimalIdlePauseTimer?.Stop();
        hoverDragArmed = false;
        ResetHoverHold();
        UnregisterStealthHotkey();
        StopStealthTransition();
        StopPetTransition();
        HideHoverEffect();
        hoverDragTimer?.Stop();
        StopWatchingStartupPress();
        StopPausedDragRendering();
        dragReleaseTimer?.Stop();
        CloseCoinLayer();
        ClearAmbientShopEffects();
        petAnimationRevision++;
        petHoverTimer?.Stop(); CancelSlack(false); slackAnimation?.Dispose(); slackAnimation = null; petAnimation?.Dispose(); petAnimation = null;
        startWorkRevision++; startWorkActive = false;
        startWorkAnimation?.Dispose(); startWorkAnimation = null;
        coinPetActive = false;
        coinPetAnimation?.Dispose(); coinPetAnimation = null;
        reminderAnimationRevision++;
        reminderAnimation?.Dispose(); reminderAnimation = null;
        napRevision++; napActive = false; napPending = false;
        napAnimation?.Dispose(); napAnimation = null;
        popupSettleTimer?.Stop();
        nudgeReturnTimer?.Stop();
        shopEffectPreviewTimer?.Stop();
        settingsBuildTimer?.Stop();
        settingsBuild?.Dispose(); settingsBuild = null;
        try { welcomeGuideWindow?.Close(); } catch { } welcomeGuideWindow = null;
        koi3DHungryWindow?.Shutdown(); koi3DHungryWindow = null; ShutdownExtraHungryWindows();
        CloseReminderPopup();
        reminderPetActive = false; pendingReminders = reminderDue = 0;

        layoutTransitionActive = false; layoutTransitionClock.Stop(); CompositionTarget.Rendering -= AnimateLayoutTransition;
        statsDragStory?.Stop(); statsDragStory = null;
        statsPageStory?.Stop(); statsPageStory = null;
        statsDotHoverStory?.Stop(); statsDotHoverStory = null;
        statsDotStory?.Stop(); statsDotStory = null;
        timer?.Stop();
        dwmRecoveryTimer?.Stop();
        themeSyncTimer?.Stop();
        startupRevealTimer?.Stop();
        startupRevealFallbackTimer?.Stop(); startupRevealFallbackTimer = null;
        try { startupRevealStory?.Stop(); } catch { } startupRevealStory = null;
        scalePreviewSettleTimer?.Stop();
        scalePreviewThrottleTimer?.Stop();
        pendingScalePreview = null;
        walkTimer?.Stop();
        smokeTimer?.Stop();
        startupGuardHealthyTimer?.Stop(); startupGuardHealthyTimer = null;
        safeModeToastHideTimer?.Stop(); safeModeToastHideTimer = null;
        safeModeToastRemoveTimer?.Stop(); safeModeToastRemoveTimer = null;
        clickThroughToastHideTimer?.Stop(); clickThroughToastHideTimer = null;
        clickThroughToastRemoveTimer?.Stop(); clickThroughToastRemoveTimer = null;
        activeClickThroughToast = null;
        justUpdatedHideTimer?.Stop(); justUpdatedHideTimer = null;
        justUpdatedRemoveTimer?.Stop(); justUpdatedRemoveTimer = null;
        StartupCrashGuard.MarkHealthy(dataFolder);
        if (displayPowerNotifyHandle != IntPtr.Zero) { try { UnregisterPowerSettingNotification(displayPowerNotifyHandle); } catch { } displayPowerNotifyHandle = IntPtr.Zero; }
        if (sessionNotificationRegistered) { WTSUnRegisterSessionNotification(hwnd); sessionNotificationRegistered = false; }
        sessionMonitor?.Dispose();
        tray?.Dispose();
        widgetMenu?.Shutdown(); widgetMenu = null;
        installerExitWait?.Unregister(null);
        installerExit?.Dispose();
        activationWait?.Unregister(null);
        activation?.Dispose();
        // Keep the instance handle until process teardown so installers wait for all mapped files.
        desktopSource.Dispose();
        try { Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(surface).Clip = null; } catch { }
        try { surfaceGeometry?.Dispose(); } catch { } surfaceGeometry = null;
        renderEraseMonitor?.Dispose();
        statsAppearanceClock.Stop(); textAppearanceClock.Stop(); glassAppearanceClock.Stop();
        stats.Background = null;
        glass.Dispose();
        updateService?.Dispose();
        cycleStartTimer?.Stop();
        cycleTimer?.Stop();
        privacy.BalanceChanged -= UpdateCoinJarFill;
        privacy.EffectParametersChanged -= QueueAmbientPreview;
        privacy.Dispose();
        GlassProfile.Shutdown();
    }

}
