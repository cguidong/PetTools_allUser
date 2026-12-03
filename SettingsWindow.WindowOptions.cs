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
        void ShowPositionPreview(Action onSaved)
        {
            if (positionPreview != null) { positionPreview.Activate(); return; }
            var preview = new Window { Title = "设置弹窗位置" };
            positionPreview = preview;
            IntPtr handle = WinRT.Interop.WindowNative.GetWindowHandle(preview);
            var appWindow = AppWindow.GetFromWindowId(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(handle));
            if (appWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.SetBorderAndTitleBar(false, false);
                presenter.IsResizable = false; presenter.IsMaximizable = false; presenter.IsMinimizable = false;
                presenter.IsAlwaysOnTop = true;
            }
            preview.ExtendsContentIntoTitleBar = true;
            preview.SetTitleBar(null);
            int style = GetWindowLong(handle, -16);
            SetWindowLong(handle, -16, (style & ~(0x00C00000 | 0x00040000 | 0x00020000 | 0x00010000)) | unchecked((int)0x80000000));
            SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0, 0x0037);
            int round = 1, noBorder = -2, ncDisabled = 1;
            DwmSetWindowAttribute(handle, 2, ref ncDisabled, 4);
            DwmSetWindowAttribute(handle, 33, ref round, 4);
            DwmSetWindowAttribute(handle, 34, ref noBorder, 4);
            var previewMargins = new DwmMargins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            try { DwmExtendFrameIntoClientArea(handle, ref previewMargins); } catch { }

            var area = reminderPosition == "custom"
                ? DisplayArea.GetFromPoint(new PointInt32(reminderX, reminderY), DisplayAreaFallback.Primary).WorkArea
                : DisplayArea.GetFromWindowId(native.Id, DisplayAreaFallback.Primary).WorkArea;
            double dpi = Math.Max(96, GetDpiForWindow(hwnd)) / 96d;
            double width = double.IsFinite(current.ReminderWidth) ? Math.Clamp(current.ReminderWidth, 280, 800) : 360;
            double height = double.IsFinite(current.ReminderHeight) ? Math.Clamp(current.ReminderHeight, 190, 600) : 205;
            var bounds = MainWindow.GetReminderBounds(area, reminderPosition, width, height, dpi);
            if (reminderPosition == "custom")
            {
                bounds.X = Math.Clamp(reminderX, area.X, area.X + area.Width - bounds.Width);
                bounds.Y = Math.Clamp(reminderY, area.Y, area.Y + area.Height - bounds.Height);
            }
            appWindow.MoveAndResize(bounds);

            const double corner = 24;
            var shell = new Grid { RequestedTheme = root.ActualTheme };
            shell.Resources.SetResource("ContentControlThemeFontFamily", AppTypography.Ui);
            var previewTextStyle = new Style(typeof(TextBlock));
            previewTextStyle.Setters.Add(new Setter(TextBlock.FontFamilyProperty, AppTypography.Ui));
            shell.Resources.SetResource(typeof(TextBlock), previewTextStyle);
            bool previewDark = root.ActualTheme == ElementTheme.Dark;
            DesktopAcrylicBackdrop? previewAcrylic = ActiveAcrylicBackdrop.CreateSafeAcrylic();
            var frosted = new SystemBackdropElement
            {
                CornerRadius = new CornerRadius(corner), IsHitTestVisible = false,
                RequestedTheme = previewDark ? ElementTheme.Dark : ElementTheme.Light,
                SystemBackdrop = previewAcrylic
            };
            var opaqueFallbackTint = new SolidColorBrush(previewDark ? Windows.UI.Color.FromArgb(248, 30, 30, 34) : Windows.UI.Color.FromArgb(250, 246, 246, 249));
            var tint = new Border
            {
                CornerRadius = new CornerRadius(corner),
                Background = previewAcrylic != null ? (Brush)glassTintBrush : opaqueFallbackTint,
                IsHitTestVisible = false
            };
            bool previewClosed = false;
            var sheen = new Border
            {
                CornerRadius = new CornerRadius(corner - 1), Background = glassSheenBrush,
                Height = 132, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false
            };
            var rim = new Border
            {
                CornerRadius = new CornerRadius(corner), BorderThickness = new Thickness(1),
                BorderBrush = glassRimBrush, IsHitTestVisible = false
            };
            var content = new Grid { Margin = new Thickness(10), Padding = new Thickness(16, 13, 16, 13) };
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var heading = new StackPanel { Spacing = 3 };
            heading.Children.Add(new TextBlock { Text = "设置弹窗位置", FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = inkBrush });
            heading.Children.Add(new TextBlock { Text = "拖动窗口到想要的位置", FontSize = 12, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap });
            content.Children.Add(heading);
            var coordinate = new TextBlock { FontSize = 12, Foreground = subInkBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(coordinate, 1); content.Children.Add(coordinate);
            var actions = new Grid { ColumnSpacing = 8 };
            for (int i = 0; i < 3; i++) actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Button MakeButton(string label, bool primary)
            {
                var button = new Button
                {
                    Content = label, Height = 34, HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center, Padding = new Thickness(2, 0, 2, 0),
                    CornerRadius = new CornerRadius(10), FontSize = 13,
                    FontWeight = primary ? Microsoft.UI.Text.FontWeights.Medium : Microsoft.UI.Text.FontWeights.Normal,
                    BorderThickness = primary ? new Thickness(0) : new Thickness(1),
                    BorderBrush = dividerBrush,
                    Background = primary ? footerSaveBgBrush : inputBackgroundBrush,
                    Foreground = primary ? footerSaveFgBrush : inkBrush
                };
                if (primary)
                {
                    button.Resources.SetResource("ButtonBackgroundPointerOver", footerSaveHoverBrush);
                    button.Resources.SetResource("ButtonBackgroundPressed", footerSavePressedBrush);
                    button.Resources.SetResource("ButtonForegroundPointerOver", footerSaveFgBrush);
                    button.Resources.SetResource("ButtonForegroundPressed", footerSaveFgBrush);
                }
                else
                {
                    button.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
                    button.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
                    button.Resources.SetResource("ButtonForegroundPointerOver", inkBrush);
                    button.Resources.SetResource("ButtonForegroundPressed", inkBrush);
                }
                return button;
            }
            var center = MakeButton("屏幕居中", false);
            var cancel = MakeButton("取消", false);
            var save = MakeButton("保存位置", true);
            Grid.SetColumn(cancel, 1); Grid.SetColumn(save, 2);
            actions.Children.Add(center); actions.Children.Add(cancel); actions.Children.Add(save);
            Grid.SetRow(actions, 2); content.Children.Add(actions);
            var card = new Border
            {
                Margin = new Thickness(10), CornerRadius = new CornerRadius(16),
                Background = cardBackgroundBrush, Child = content
            };
            shell.Children.Add(frosted); shell.Children.Add(tint); shell.Children.Add(sheen);
            shell.Children.Add(card); shell.Children.Add(rim);
            UiTypography.Apply(shell, root.ActualTheme == ElementTheme.Dark);
            preview.SystemBackdrop = new WinUIEx.TransparentTintBackdrop(Windows.UI.Color.FromArgb(0, 0, 0, 0));
            preview.Content = shell;

            Microsoft.UI.Composition.CompositionRoundedRectangleGeometry? geometry = null;
            WinUIEx.Messaging.WindowMessageMonitor? frameMonitor = new WinUIEx.Messaging.WindowMessageMonitor(handle);
            WinUIEx.Messaging.WindowMessageMonitor? renderMonitor = null;
            IntPtr renderHandle = IntPtr.Zero;
            frameMonitor.WindowMessageReceived += SuppressFrameBackground;
            bool resizing = false;
            bool previewDragging = false;
            long lastPreviewTextAt = 0;
            void UpdateContour()
            {
                if (previewClosed) return;
                // A composition clip keeps antialiased corners; a window region
                // only keeps whole pixels and leaves stair steps.
                double w = shell.ActualWidth, h = shell.ActualHeight;
                if ((w <= 0 || h <= 0) && GetClientRect(handle, out ClientRect client))
                {
                    double scale = Math.Max(96, GetDpiForWindow(handle)) / 96d;
                    w = (client.Right - client.Left) / scale; h = (client.Bottom - client.Top) / scale;
                }
                if (w > 0 && h > 0)
                {
                    try
                    {
                        var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(shell);
                        if (geometry == null)
                        {
                            geometry = visual.Compositor.CreateRoundedRectangleGeometry();
                            visual.Clip = visual.Compositor.CreateGeometricClip(geometry);
                        }
                        geometry.Size = new System.Numerics.Vector2((float)w, (float)h);
                        geometry.CornerRadius = new System.Numerics.Vector2((float)corner);
                    }
                    catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex)) { }
                }
                IntPtr render = FindWindowEx(handle, IntPtr.Zero, "Microsoft.UI.Content.DesktopChildSiteBridge", null);
                if (render != IntPtr.Zero && render != renderHandle)
                {
                    renderMonitor?.Dispose(); renderHandle = render;
                    renderMonitor = new WinUIEx.Messaging.WindowMessageMonitor(render);
                    renderMonitor.WindowMessageReceived += SuppressFrameBackground;
                }
            }
            shell.Loaded += (_, __) => UpdateContour();
            shell.SizeChanged += (_, __) => UpdateContour();
            bool IsPreviewCentered()
            {
                var work = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
                var pos = appWindow.Position;
                var size = appWindow.Size;
                return Math.Abs(pos.X - (work.X + (work.Width - size.Width) / 2)) <= 2 &&
                    Math.Abs(pos.Y - (work.Y + (work.Height - size.Height) / 2)) <= 2;
            }
            void RefreshPreview()
            {
                if (previewClosed) return;
                var p = appWindow.Position;
                coordinate.Text = IsPreviewCentered() ? "当前位置：屏幕居中" : $"当前位置：{p.X}，{p.Y}";
            }
            void SyncPreviewSizeAndText()
            {
                if (!resizing)
                {
                    var work = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
                    double scale = Math.Max(96, GetDpiForWindow(handle)) / 96d;
                    int w = Math.Min(work.Width, (int)Math.Ceiling(width * scale));
                    int h = Math.Min(work.Height, (int)Math.Ceiling(height * scale));
                    if (appWindow.Size.Width != w || appWindow.Size.Height != h)
                    {
                        resizing = true; appWindow.Resize(new SizeInt32(w, h)); resizing = false;
                    }
                }
                RefreshPreview();
            }
            appWindow.Changed += (_, e) =>
            {
                if (previewClosed) return;
                if (!e.DidPositionChange && !e.DidSizeChange) return;
                if (previewDragging && !e.DidSizeChange)
                {
                    long now = Environment.TickCount64;
                    if (now - lastPreviewTextAt >= 100)
                    {
                        lastPreviewTextAt = now;
                        var p = appWindow.Position;
                        coordinate.Text = $"当前位置：{p.X}，{p.Y}";
                    }
                    return;
                }
                SyncPreviewSizeAndText();
            };
            ScreenPoint dragStart = default;
            PointInt32 windowStart = default, lastPreviewPos = default;
            EventHandler<object>? previewDragTick = null;
            void StopPreviewDrag(bool syncUi = true, bool fromRenderTick = false)
            {
                if (!previewDragging) return;
                previewDragging = false;
                if (previewDragTick != null) CompositionTarget.Rendering -= previewDragTick;
                if (fromRenderTick && !previewClosed)
                {
                    try
                    {
                        preview.DispatcherQueue.TryEnqueue(() =>
                        {
                            if (!previewDragging)
                                AuxiliaryDragStateChanged?.Invoke(AuxiliaryDragSource.ReminderPreview, false, IntPtr.Zero);
                            if (!previewClosed && !previewDragging)
                            {
                                try { shell.ReleasePointerCaptures(); } catch { }
                                if (syncUi) SyncPreviewSizeAndText();
                            }
                        });
                    }
                    catch
                    {
                        AuxiliaryDragStateChanged?.Invoke(AuxiliaryDragSource.ReminderPreview, false, IntPtr.Zero);
                    }
                    return;
                }
                AuxiliaryDragStateChanged?.Invoke(AuxiliaryDragSource.ReminderPreview, false, IntPtr.Zero);
                if (!previewClosed)
                    try { preview.DispatcherQueue.TryEnqueue(() => { if (!previewClosed && !previewDragging) try { shell.ReleasePointerCaptures(); } catch { } }); } catch { }
                if (syncUi && !previewClosed) SyncPreviewSizeAndText();
            }
            previewDragTick = (_, __) =>
            {
                if (!previewDragging || previewClosed) { StopPreviewDrag(syncUi: false, fromRenderTick: true); return; }
                if (!MainWindow.IsPrimaryMouseButtonDown()) { StopPreviewDrag(fromRenderTick: true); return; }
                if (GetCursorPos(out var point))
                {
                    int nx = windowStart.X + point.X - dragStart.X;
                    int ny = windowStart.Y + point.Y - dragStart.Y;
                    if (nx != lastPreviewPos.X || ny != lastPreviewPos.Y)
                    {
                        lastPreviewPos = new PointInt32(nx, ny);
                        SetWindowPos(handle, IntPtr.Zero, nx, ny, 0, 0, 0x0015 /* SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE */);
                    }
                }
            };
            shell.PointerPressed += (_, e) =>
            {
                if (previewClosed || !e.GetCurrentPoint(shell).Properties.IsLeftButtonPressed) return;
                for (var source = e.OriginalSource as DependencyObject; source != null && source != shell; source = VisualTreeHelper.GetParent(source))
                    if (source is Button) return;
                if (!GetCursorPos(out dragStart)) return;
                try { shell.CapturePointer(e.Pointer); } catch { }
                windowStart = lastPreviewPos = appWindow.Position;
                if (!previewDragging)
                {
                    previewDragging = true;
                    AuxiliaryDragStateChanged?.Invoke(AuxiliaryDragSource.ReminderPreview, true, handle);
                    CompositionTarget.Rendering += previewDragTick;
                }
                e.Handled = true;
            };
            shell.PointerReleased += (_, __) => StopPreviewDrag();
            shell.PointerCanceled += (_, __) => StopPreviewDrag();
            shell.PointerCaptureLost += (_, __) =>
            {
                if (previewDragging && !MainWindow.IsPrimaryMouseButtonDown()) StopPreviewDrag();
            };
            preview.Activated += (_, a) => { if (a.WindowActivationState == WindowActivationState.Deactivated) StopPreviewDrag(); };
            center.Click += (_, __) =>
            {
                var work = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
                var size = appWindow.Size;
                appWindow.Move(new PointInt32(work.X + (work.Width - size.Width) / 2, work.Y + (work.Height - size.Height) / 2));
            };
            cancel.Click += (_, __) => preview.Close();
            save.Click += (_, __) =>
            {
                var work = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
                var pos = appWindow.Position; var size = appWindow.Size;
                bool centered = IsPreviewCentered();
                reminderX = Math.Clamp(pos.X, work.X, work.X + work.Width - Math.Min(size.Width, work.Width));
                reminderY = Math.Clamp(pos.Y, work.Y, work.Y + work.Height - Math.Min(size.Height, work.Height));
                reminderPosition = centered ? "center" : "custom";
                MarkFormDirty();
                onSaved(); preview.Close();
            };
            preview.Closed += (_, __) =>
            {
                previewClosed = true;
                StopPreviewDrag(syncUi: false);
                if (renderMonitor != null) { renderMonitor.WindowMessageReceived -= SuppressFrameBackground; renderMonitor.Dispose(); }
                frameMonitor.WindowMessageReceived -= SuppressFrameBackground;
                frameMonitor.Dispose();
                try { frosted.SystemBackdrop = null; } catch { }
                try { preview.SystemBackdrop = null; } catch { }
                try { Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(shell).Clip = null; } catch { }
                var geo = geometry;
                geometry = null;
                try { geo?.Dispose(); } catch { }
                try { preview.Content = null; } catch { }
                if (positionPreview == preview) positionPreview = null;
            };
            preview.Activate(); UpdateContour(); RefreshPreview();
        }

        void BuildWindowOptionsCard()
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var title = new TextBlock { Text = "始终置顶", FontSize = 14, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center };
            topmost = CreateGreenSwitch(current.Topmost);
            Grid.SetColumn(title, 0); row.Children.Add(title);
            Grid.SetColumn(topmost, 1); row.Children.Add(topmost);
            var behavior = new StackPanel { Spacing = 14 };
            behavior.Children.Add(row);
            behavior.Children.Add(new Border { Height = 1, Background = dividerBrush });
            var throughRow = new Grid { ColumnSpacing = 12 };
            throughRow.ColumnDefinitions.Add(new ColumnDefinition());
            throughRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var throughLabels = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            throughLabels.Children.Add(new TextBlock { Text = "鼠标穿透", FontSize = 14, Foreground = inkBrush, TextWrapping = TextWrapping.Wrap });
            throughLabels.Children.Add(new TextBlock { Text = "点击可操作下层窗口", FontSize = 12, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap });
            mouseClickThrough = CreateGreenSwitch(current.MouseClickThrough);
            mouseClickThrough.VerticalAlignment = VerticalAlignment.Center;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(mouseClickThrough, "鼠标穿透");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(mouseClickThrough, "开启后点击穿透到桌面；悬停可临时拖动挂件");
            throughRow.Children.Add(throughLabels);
            Grid.SetColumn(mouseClickThrough, 1); throughRow.Children.Add(mouseClickThrough);
            behavior.Children.Add(throughRow);

            hoverDragRow = new Grid { ColumnSpacing = 12 };
            hoverDragRow.ColumnDefinitions.Add(new ColumnDefinition());
            hoverDragRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var hoverLabels = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            hoverLabels.Children.Add(new TextBlock { Text = "悬停拖动", FontSize = 14, Foreground = inkBrush, TextWrapping = TextWrapping.Wrap });
            int initialDragSeconds = Math.Clamp(current.HoverDragSeconds, 1, 3);
            var hoverDragHint = new TextBlock { Text = $"悬停 {initialDragSeconds} 秒后可拖动", FontSize = 12, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap };
            hoverLabels.Children.Add(hoverDragHint);
            hoverDragSeconds = new ComboBox
            {
                Height = 34, Width = 92, MinWidth = 0, FontSize = 13, Background = inputBackgroundBrush,
                Foreground = inkBrush, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
            };
            for (int seconds = 1; seconds <= 3; seconds++) hoverDragSeconds.Items.Add(seconds + " 秒");
            hoverDragSeconds.SelectedIndex = initialDragSeconds - 1;
            hoverDragSeconds.SelectionChanged += (_, __) =>
            {
                int seconds = hoverDragSeconds.SelectedIndex + 1;
                if (seconds >= 1) hoverDragHint.Text = $"悬停 {seconds} 秒后可拖动";
                MarkFormDirty();
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(hoverDragSeconds, "鼠标穿透悬停拖动时长");
            ToolTipService.SetToolTip(hoverDragSeconds, "穿透时悬停此时长可拖动");
            hoverDragRow.Children.Add(hoverLabels);
            Grid.SetColumn(hoverDragSeconds, 1); hoverDragRow.Children.Add(hoverDragSeconds);

            var hoverOptions = new StackPanel { Spacing = 14 };
            hoverOptions.Children.Add(hoverDragRow);
            hoverOptions.Children.Add(BuildHoverEffectSelector());

            // These two rows only exist while click-through is on; they reveal
            // with an eased height/opacity transition.
            var hoverReveal = new Border { Child = hoverOptions, Visibility = Visibility.Collapsed };
            var hoverClip = new RectangleGeometry();
            var hoverClock = new Stopwatch();
            bool hoverShown = !current.MouseClickThrough, hoverAnimating = false;
            double hoverHeight = 0, hoverFrom = 0, hoverTarget = 0, hoverOpacityFrom = 0;
            void FinishHoverReveal()
            {
                CompositionTarget.Rendering -= AnimateHoverReveal;
                hoverClock.Stop(); hoverAnimating = false; hoverHeight = hoverTarget;
                hoverReveal.Height = double.NaN; hoverOptions.Height = double.NaN;
                hoverReveal.Clip = null;
                hoverReveal.Visibility = hoverShown ? Visibility.Visible : Visibility.Collapsed;
                hoverReveal.Opacity = hoverShown ? 1 : 0;
                hoverReveal.IsHitTestVisible = hoverShown;
            }
            void AnimateHoverReveal(object? sender, object args)
            {
                if (windowClosed) { FinishHoverReveal(); return; }
                double progress = animationSettings.AnimationsEnabled ? Math.Clamp(hoverClock.Elapsed.TotalMilliseconds / 220, 0, 1) : 1;
                double eased = progress * progress * (3 - 2 * progress);
                hoverHeight = hoverFrom + (hoverTarget - hoverFrom) * eased;
                hoverReveal.Height = hoverHeight;
                hoverReveal.Opacity = hoverOpacityFrom + ((hoverShown ? 1 : 0) - hoverOpacityFrom) * eased;
                hoverClip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, behavior.ActualWidth), Math.Max(0, hoverHeight));
                hoverReveal.Clip = hoverClip;
                if (progress >= 1) FinishHoverReveal();
            }
            void SetHoverOptionsVisible(bool show)
            {
                if (hoverShown == show && !hoverAnimating) return;
                hoverShown = show;
                hoverFrom = hoverAnimating ? hoverHeight : hoverReveal.Visibility == Visibility.Collapsed ? 0 : hoverReveal.ActualHeight;
                hoverOptions.Height = double.NaN;
                hoverOptions.Measure(new Windows.Foundation.Size(Math.Max(1, behavior.ActualWidth), double.PositiveInfinity));
                double natural = hoverOptions.DesiredSize.Height;
                hoverTarget = show ? natural : 0;
                hoverOpacityFrom = hoverReveal.Visibility == Visibility.Collapsed ? 0 : hoverReveal.Opacity;
                hoverReveal.IsHitTestVisible = show;
                if (!root.IsLoaded || !animationSettings.AnimationsEnabled) { FinishHoverReveal(); return; }
                hoverOptions.Height = natural;
                hoverReveal.Visibility = Visibility.Visible;
                hoverClock.Restart();
                if (!hoverAnimating) { hoverAnimating = true; CompositionTarget.Rendering += AnimateHoverReveal; }
                AnimateHoverReveal(null, null!);
            }
            hoverOptionsRevealAction = SetHoverOptionsVisible;
            behavior.Children.Add(hoverReveal);
            Closed += (_, __) => { CompositionTarget.Rendering -= AnimateHoverReveal; hoverClock.Stop(); };
            mouseClickThrough.Toggled += (_, __) => UpdateHoverDragAvailability();
            UpdateHoverDragAvailability();
            behavior.Children.Add(new Border { Height = 1, Background = dividerBrush });
            var stealthRow = new Grid { ColumnSpacing = 12 };
            stealthRow.ColumnDefinitions.Add(new ColumnDefinition());
            stealthRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var stealthLabels = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            stealthLabels.Children.Add(new TextBlock { Text = "防窥时钟", FontSize = 14, Foreground = inkBrush, TextWrapping = TextWrapping.Wrap });
            stealthClockSubtitle = new TextBlock { Text = "伪装为极简桌面时钟", FontSize = 12, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap };
            stealthLabels.Children.Add(stealthClockSubtitle);
            stealthClock = CreateGreenSwitch(current.StealthClockMode);
            stealthClock.VerticalAlignment = VerticalAlignment.Center;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(stealthClock, "防窥时钟");
            stealthRow.Children.Add(stealthLabels);
            Grid.SetColumn(stealthClock, 1); stealthRow.Children.Add(stealthClock);
            behavior.Children.Add(BuildIdleTextRow());
            behavior.Children.Add(new Border { Height = 1, Background = dividerBrush });
            behavior.Children.Add(stealthRow);
            var stealthKeyRow = new Grid { ColumnSpacing = 12 };
            stealthKeyRow.ColumnDefinitions.Add(new ColumnDefinition());
            stealthKeyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var stealthKeyLabels = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            stealthKeyLabels.Children.Add(new TextBlock { Text = "防窥快捷键", FontSize = 13, Foreground = inkBrush, TextWrapping = TextWrapping.Wrap });
            var stealthKeyHint = new TextBlock { Text = "全局一键切换防窥", FontSize = 12, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap };
            stealthKeyLabels.Children.Add(stealthKeyHint);
            stealthHotkeyValue = current.StealthHotkey ?? "Ctrl+Shift+H";
            bool stealthHotkeyConflict = false;
            static string FormatHotkeyLabel(string raw) => string.IsNullOrWhiteSpace(raw) ? "未设置" : raw.Replace("+", " + ");
            bool IsHotkeyAvailable(string spec)
            {
                if (string.IsNullOrWhiteSpace(spec)) return true;
                if (string.Equals(spec, current.StealthHotkey ?? "", StringComparison.OrdinalIgnoreCase)) return true;
                if (!MainWindow.TryParseHotkey(spec, out uint mods, out uint vk)) return false;
                if (RegisterHotKey(hwnd, 0x5951, mods | 0x4000u, vk))
                {
                    UnregisterHotKey(hwnd, 0x5951);
                    return true;
                }
                return false;
            }
            stealthHotkeyButton = new Button
            {
                MinWidth = 128,
                Height = 32,
                Padding = new Thickness(12, 0, 12, 0),
                CornerRadius = new CornerRadius(9),
                FontSize = 12.5,
                FontFamily = AppTypography.Ui,
                Background = inputBackgroundBrush,
                Foreground = inkBrush,
                BorderBrush = dividerBrush,
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Content = FormatHotkeyLabel(stealthHotkeyValue)
            };
            stealthHotkeyButton.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
            stealthHotkeyButton.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
            void UpdateHotkeyButtonVisual()
            {
                stealthHotkeyButton.Content = recordingStealthHotkey ? "按下快捷键…" : FormatHotkeyLabel(stealthHotkeyValue);
                stealthHotkeyButton.BorderBrush = recordingStealthHotkey ? accentBlue : (stealthHotkeyConflict ? updateErrorInkBrush : dividerBrush);
                stealthHotkeyButton.BorderThickness = new Thickness(recordingStealthHotkey || stealthHotkeyConflict ? 1.5 : 1);
                stealthHotkeyButton.Foreground = recordingStealthHotkey ? accentBlue : (stealthHotkeyConflict ? updateErrorInkBrush : (string.IsNullOrWhiteSpace(stealthHotkeyValue) ? subInkBrush : inkBrush));
                stealthKeyHint.Text = stealthHotkeyConflict ? "已被其他软件占用，请换一个" : "全局一键切换防窥";
                stealthKeyHint.Foreground = stealthHotkeyConflict ? updateErrorInkBrush : subInkBrush;
            }
            UpdateHotkeyButtonVisual();
            stealthHotkeyButton.Click += (_, __) =>
            {
                recordingStealthHotkey = !recordingStealthHotkey;
                UpdateHotkeyButtonVisual();
                if (recordingStealthHotkey) stealthHotkeyButton.Focus(FocusState.Programmatic);
            };
            stealthHotkeyButton.LostFocus += (_, __) =>
            {
                if (!recordingStealthHotkey) return;
                recordingStealthHotkey = false;
                UpdateHotkeyButtonVisual();
            };
            stealthHotkeyButton.PreviewKeyDown += (_, e) =>
            {
                if (!recordingStealthHotkey) return;
                var key = e.Key;
                if (key == Windows.System.VirtualKey.Escape)
                {
                    e.Handled = true;
                    recordingStealthHotkey = false;
                    UpdateHotkeyButtonVisual();
                    return;
                }
                if (key == Windows.System.VirtualKey.Back || key == Windows.System.VirtualKey.Delete)
                {
                    e.Handled = true;
                    stealthHotkeyValue = "";
                    MarkFormDirty();
                    stealthHotkeyConflict = false;
                    recordingStealthHotkey = false;
                    UpdateHotkeyButtonVisual();
                    return;
                }
                if (key == Windows.System.VirtualKey.Control || key == Windows.System.VirtualKey.LeftControl || key == Windows.System.VirtualKey.RightControl ||
                    key == Windows.System.VirtualKey.Shift || key == Windows.System.VirtualKey.LeftShift || key == Windows.System.VirtualKey.RightShift ||
                    key == Windows.System.VirtualKey.Menu || key == Windows.System.VirtualKey.LeftMenu || key == Windows.System.VirtualKey.RightMenu ||
                    key == Windows.System.VirtualKey.LeftWindows || key == Windows.System.VirtualKey.RightWindows)
                {
                    e.Handled = true;
                    return;
                }
                var mods = new List<string>(3);
                if (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) mods.Add("Ctrl");
                if (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Menu).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) mods.Add("Alt");
                if (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) mods.Add("Shift");
                string? mainKey = null;
                if (key >= Windows.System.VirtualKey.A && key <= Windows.System.VirtualKey.Z && mods.Count > 0)
                    mainKey = ((char)('A' + (key - Windows.System.VirtualKey.A))).ToString();
                else if (key >= Windows.System.VirtualKey.Number0 && key <= Windows.System.VirtualKey.Number9 && mods.Count > 0)
                    mainKey = ((char)('0' + (key - Windows.System.VirtualKey.Number0))).ToString();
                else if (key == Windows.System.VirtualKey.Space)
                {
                    e.Handled = true;
                    if (mods.Count > 0) mainKey = "Space";
                    else { stealthKeyHint.Text = "空格需搭配 Ctrl / Alt / Shift 使用"; stealthKeyHint.Foreground = updateErrorInkBrush; return; }
                }
                else if (key >= Windows.System.VirtualKey.F1 && key <= Windows.System.VirtualKey.F12)
                    mainKey = "F" + ((int)(key - Windows.System.VirtualKey.F1) + 1);
                if (mainKey != null)
                {
                    e.Handled = true;
                    mods.Add(mainKey);
                    string candidate = string.Join("+", mods);
                    stealthHotkeyConflict = !IsHotkeyAvailable(candidate);
                    if (!stealthHotkeyConflict) { stealthHotkeyValue = candidate; MarkFormDirty(); }
                    recordingStealthHotkey = false;
                    UpdateHotkeyButtonVisual();
                }
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(stealthHotkeyButton, "防窥快捷键");
            ToolTipService.SetToolTip(stealthHotkeyButton, "点击录入，Backspace 清空");
            stealthKeyRow.Children.Add(stealthKeyLabels);
            Grid.SetColumn(stealthHotkeyButton, 1); stealthKeyRow.Children.Add(stealthHotkeyButton);
            behavior.Children.Add(stealthKeyRow);
            if (ScreenCaptureExperiment.IsWin10 && !StoreEnvironment.IsPackaged)
            {
                behavior.Children.Add(new Border { Height = 1, Background = dividerBrush });
                var captureRow = new Grid { ColumnSpacing = 12 };
                captureRow.ColumnDefinitions.Add(new ColumnDefinition());
                captureRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var captureLabels = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
                captureLabels.Children.Add(new TextBlock { Text = "允许截图 / 录屏", FontSize = 14, Foreground = inkBrush, TextWrapping = TextWrapping.Wrap });
                captureLabels.Children.Add(new TextBlock { Text = "截图与录屏可见桌角组件", FontSize = 12, Foreground = subInkBrush, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis });
                allowScreenCapture = CreateGreenSwitch(current.AllowScreenCapture);
                allowScreenCapture.VerticalAlignment = VerticalAlignment.Center;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(allowScreenCapture, "允许截图或录屏");
                captureRow.Children.Add(captureLabels);
                Grid.SetColumn(allowScreenCapture, 1); captureRow.Children.Add(allowScreenCapture);
                behavior.Children.Add(captureRow);
            }
            behavior.Children.Add(new Border { Height = 1, Background = dividerBrush });
            behavior.Children.Add(BuildStartupRow());
            prefSummaryText = new TextBlock { FontSize = 12, Foreground = subInkBrush, TextTrimming = TextTrimming.CharacterEllipsis, Height = 18 };
            topmost.Toggled += (_, __) => UpdatePrefSummary();
            mouseClickThrough.Toggled += (_, __) => UpdatePrefSummary();
            if (allowScreenCapture != null) allowScreenCapture.Toggled += (_, __) => UpdatePrefSummary();
            stealthClock.Toggled += (_, __) =>
            {
                UpdatePrefSummary();
                UpdateStealthLinkages();
                if (!syncingStealthClock) bridge.PreviewStealthMode(stealthClock.IsOn);
            };
            startup.Toggled += (_, __) => UpdatePrefSummary();
            UpdatePrefSummary();
            UpdateStealthLinkages();
            appearanceOptions.Children.Add(CreateOptionsSection("使用偏好", behavior, null, prefSummaryText));
        }

        FrameworkElement CreateOptionsSection(string title, FrameworkElement content, Action? onOpen = null, TextBlock? subtitle = null, FrameworkElement? headerAction = null, Action<Action>? registerEnsureOpen = null, bool scrollToBottomOnOpen = false, Action<TextBlock>? onTitleCreated = null)
        {
            var section = new StackPanel();
            var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            var header = new Button
            {
                Background = transparent, BorderThickness = new Thickness(0),
                Padding = new Thickness(0), MinHeight = subtitle != null ? 44 : 34, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            header.Resources.SetResource("ButtonBackgroundPointerOver", transparent);
            header.Resources.SetResource("ButtonBackgroundPressed", transparent);
            var heading = new Grid();
            heading.ColumnDefinitions.Add(new ColumnDefinition());
            if (headerAction == null)
                heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            if (subtitle != null)
            {
                var labels = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                var titleBlock = new TextBlock
                {
                    Text = title, FontSize = 14, LineHeight = 24, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = inkBrush
                };
                onTitleCreated?.Invoke(titleBlock);
                labels.Children.Add(titleBlock);
                labels.Children.Add(subtitle);
                heading.Children.Add(labels);
            }
            else
            {
                var titleBlock = new TextBlock
                {
                    Text = title, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center
                };
                onTitleCreated?.Invoke(titleBlock);
                heading.Children.Add(titleBlock);
            }
            var arrow = CreateChevron();
            var rotation = (RotateTransform)arrow.RenderTransform;
            FrameworkElement headerContainer;
            Button? arrowButton = null;
            if (headerAction == null)
            {
                var arrowSurface = CreateChevronSurface(header, arrow);
                Grid.SetColumn(arrowSurface, 1); heading.Children.Add(arrowSurface);
                header.Content = heading;
                headerContainer = header;
            }
            else
            {
                header.Content = heading;
                headerAction.Visibility = Visibility.Collapsed;
                headerAction.VerticalAlignment = VerticalAlignment.Center;
                arrowButton = new Button
                {
                    Background = transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0),
                    MinWidth = 0, MinHeight = 0, VerticalAlignment = VerticalAlignment.Center
                };
                arrowButton.Resources.SetResource("ButtonBackgroundPointerOver", transparent);
                arrowButton.Resources.SetResource("ButtonBackgroundPressed", transparent);
                var arrowSurface = CreateChevronSurface(arrowButton, arrow);
                bool headerHovered = false, arrowHovered = false;
                void SyncArrowHover() => arrowSurface.Background = (headerHovered || arrowHovered) ? chipHoverBrush : eyeGlassBrush;
                header.PointerEntered += (_, __) => { headerHovered = true; SyncArrowHover(); };
                header.PointerExited += (_, __) => { headerHovered = false; SyncArrowHover(); };
                arrowButton.PointerEntered += (_, __) => { arrowHovered = true; SyncArrowHover(); };
                arrowButton.PointerExited += (_, __) => { arrowHovered = false; SyncArrowHover(); };
                header.Click += (_, __) => PopSpringElement(arrowSurface);
                arrowButton.Content = arrowSurface;
                var bar = new Grid { ColumnSpacing = 8 };
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                bar.Children.Add(header);
                Grid.SetColumn(headerAction, 1); bar.Children.Add(headerAction);
                Grid.SetColumn(arrowButton, 2); bar.Children.Add(arrowButton);
                headerContainer = bar;
            }
            var reveal = new Border { Child = content, Padding = new Thickness(0, 8, 0, 4), Visibility = Visibility.Collapsed };
            var clip = new RectangleGeometry();
            var clock = new Stopwatch();
            bool open = false, animating = false;
            double height = 0, from = 0, target = 0, fromOpacity = 0, fromAngle = 0;
            void Finish()
            {
                CompositionTarget.Rendering -= Animate;
                clock.Stop(); animating = false; height = target;
                reveal.Height = double.NaN; content.Height = double.NaN; reveal.Clip = null;
                reveal.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                reveal.Opacity = open ? 1 : 0; rotation.Angle = open ? 90 : 0;
                if (headerAction != null) headerAction.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                if (open && scrollToBottomOnOpen)
                    DispatcherQueue.TryEnqueue(() => { try { settingsScroll?.ChangeView(null, settingsScroll.ScrollableHeight, null, true); } catch { } });
            }
            void Animate(object? sender, object args)
            {
                if (windowClosed) { Finish(); return; }
                const double duration = 220.0;
                double p = animationSettings.AnimationsEnabled ? Math.Clamp(clock.Elapsed.TotalMilliseconds / duration, 0, 1) : 1;
                double eased = p * p * (3.0 - 2.0 * p);
                height = from + (target - from) * eased;
                reveal.Height = Math.Max(0, height);
                reveal.Opacity = fromOpacity + ((open ? 1.0 : 0.0) - fromOpacity) * eased;
                rotation.Angle = fromAngle + ((open ? 90.0 : 0.0) - fromAngle) * eased;
                clip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, section.ActualWidth), Math.Max(0, height));
                reveal.Clip = clip;
                if (open && scrollToBottomOnOpen && settingsScroll != null && settingsScroll.ScrollableHeight > 0)
                    settingsScroll.ChangeView(null, settingsScroll.ScrollableHeight, null, true);
                if (p >= 1) Finish();
            }
            void Toggle()
            {
                open = !open;
                if (open) onOpen?.Invoke();
                if (headerAction != null) headerAction.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                from = animating ? height : (reveal.Visibility == Visibility.Collapsed ? 0 : reveal.ActualHeight);
                fromOpacity = reveal.Visibility == Visibility.Collapsed ? 0 : reveal.Opacity;
                fromAngle = rotation.Angle;
                reveal.IsHitTestVisible = open;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(header, title + (open ? "，收起" : "，展开"));
                if (open)
                {
                    content.Height = double.NaN;
                    content.Measure(new Windows.Foundation.Size(Math.Max(1, section.ActualWidth), double.PositiveInfinity));
                    double natural = content.DesiredSize.Height;
                    target = natural + reveal.Padding.Top + reveal.Padding.Bottom;
                    if (!animationSettings.AnimationsEnabled) { Finish(); return; }
                    content.Height = natural;
                    reveal.Visibility = Visibility.Visible;
                }
                else
                {
                    target = 0;
                    if (!animationSettings.AnimationsEnabled || from <= 0.5) { Finish(); return; }
                    reveal.Visibility = Visibility.Visible;
                }
                clock.Restart();
                if (!animating) { animating = true; CompositionTarget.Rendering += Animate; }
                Animate(null, null!);
            }
            registerEnsureOpen?.Invoke(() => { if (!open) Toggle(); });
            header.Click += (_, __) => Toggle();
            if (arrowButton != null) arrowButton.Click += (_, __) => Toggle();
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(header, title + "，展开");
            Closed += (_, __) => { CompositionTarget.Rendering -= Animate; clock.Stop(); };
            section.Children.Add(headerContainer); section.Children.Add(reveal);
            return section;
        }
        Grid BuildStartupRow()
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var labels = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            labels.Children.Add(new TextBlock { Text = "开机启动", FontSize = 14, Foreground = inkBrush, TextWrapping = TextWrapping.Wrap });
            var hint = new TextBlock { Text = "登录后自动显示挂件", FontSize = 12, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap };
            labels.Children.Add(hint);
            bool canRead = !StoreEnvironment.IsPackaged;
            if (!StoreEnvironment.IsPackaged)
            {
                try { startupInitiallyEnabled = StartupRegistration.IsEnabled(); }
                catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                { canRead = false; hint.Text = "无法读取启动项，请检查系统权限后重试。"; }
            }
            startup = CreateGreenSwitch(startupInitiallyEnabled);
            startup.IsEnabled = canRead;
            if (StoreEnvironment.IsPackaged)
            {
                _ = LoadPackagedStartupStateAsync(hint);
            }
            startup.VerticalAlignment = VerticalAlignment.Center;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(startup, "开机启动");
            row.Children.Add(labels);
            Grid.SetColumn(startup, 1); row.Children.Add(startup);
            return row;
        }

        async Task LoadPackagedStartupStateAsync(TextBlock hint)
        {
            try
            {
                bool enabled = await StartupRegistration.IsEnabledAsync();
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (windowClosed || startup == null) return;
                    RunWithoutDirtyTracking(() =>
                    {
                        startupInitiallyEnabled = enabled;
                        startup.IsOn = enabled;
                        startup.IsEnabled = true;
                    });
                });
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            {
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (windowClosed || startup == null) return;
                    startup.IsEnabled = false;
                    hint.Text = "无法读取启动项，请检查系统权限后重试。";
                });
            }
        }
    }
}
