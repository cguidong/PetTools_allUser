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
        FrameworkElement BuildCareContent()
        {
            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition());
            water = CreateGreenSwitch(current.WaterReminder); walk = CreateGreenSwitch(current.WalkReminder);
            waterMinutes = Math.Clamp(current.WaterMinutes, 1, 720);
            walkMinutes = Math.Clamp(current.WalkMinutes, 1, 720);
            waterIntervalButton = CreateReminderIntervalButton(true);
            walkIntervalButton = CreateReminderIntervalButton(false);
            var switches = new[] { water, walk }; var inputs = new[] { waterIntervalButton, walkIntervalButton };
            var titles = new[] { "提醒喝水", "活动一下" };
            for (int i = 0; i < 2; i++)
            {
                var column = new StackPanel { Spacing = 8 };
                var row = new Grid(); row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new TextBlock { Text = titles[i], FontSize = 13, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center });
                Grid.SetColumn(switches[i], 1); row.Children.Add(switches[i]); column.Children.Add(row);
                column.Children.Add(new TextBlock { Text = "提醒间隔", FontSize = 13, Foreground = subInkBrush }); column.Children.Add(inputs[i]);
                Grid.SetColumn(column, i); grid.Children.Add(column);
            }
            var panel = new StackPanel { Spacing = 12 };
            panel.Children.Add(grid);
            panel.Children.Add(new TextBlock { Text = "提醒方式", FontSize = 13, Foreground = inkBrush });
            var modes = new Grid { ColumnSpacing = 2 };
            var modeButtons = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton[2];
            reminderPopup = current.ReminderPopup;
            for (int i = 0; i < modeButtons.Length; i++)
            {
                bool popup = i == 1;
                var button = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton
                {
                    Content = popup ? "弹窗提醒" : "挂件内提醒", IsChecked = popup == reminderPopup,
                    HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 32, MinWidth = 0,
                    FontSize = 13, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0),
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Foreground = inkBrush
                };
                foreach (string state in new[] { "", "PointerOver", "Pressed" })
                {
                    button.Resources.SetResource("ToggleButtonBackgroundChecked" + state,
                        state == "PointerOver" ? timeHoverBrush : state == "Pressed" ? timePressedBrush : restPresetSelectionBrush);
                    button.Resources.SetResource("ToggleButtonForegroundChecked" + state, inkBrush);
                }
                button.Click += (_, __) =>
                {
                    button.IsChecked = true;
                    if (reminderPopup == popup) return;
                    reminderPopup = popup;
                    MarkFormDirty();
                    modeButtons[popup ? 0 : 1].IsChecked = false;
                    UpdatePopupOptionsReveal(popup);
                };
                button.Resources.SetResource("ToggleButtonBackgroundPointerOver", timeHoverBrush);
                button.Resources.SetResource("ToggleButtonBackgroundPressed", timePressedBrush);
                modeButtons[i] = button;
                modes.ColumnDefinitions.Add(new ColumnDefinition());
                Grid.SetColumn(button, i);
                modes.Children.Add(button);
            }
            panel.Children.Add(new Border { Child = modes, Padding = new Thickness(3),
                CornerRadius = new CornerRadius(10), Background = inputBackgroundBrush });
            var popupOptions = new StackPanel { Spacing = 10, Margin = new Thickness(0, 6, 0, 2) };
            reminderPosition = current.ReminderPosition;
            reminderX = current.ReminderX;
            reminderY = current.ReminderY;
            var positionSummary = new TextBlock { FontSize = 12, Foreground = subInkBrush };
            bool IsCenteredPosition()
            {
                if (reminderPosition == "center") return true;
                if (reminderPosition != "custom") return false;
                var area = DisplayArea.GetFromPoint(new PointInt32(reminderX, reminderY), DisplayAreaFallback.Primary).WorkArea;
                double dpi = Math.Max(96, GetDpiForWindow(hwnd)) / 96d;
                double dipWidth = double.IsFinite(current.ReminderWidth) ? Math.Clamp(current.ReminderWidth, 280, 800) : 360;
                double dipHeight = double.IsFinite(current.ReminderHeight) ? Math.Clamp(current.ReminderHeight, 190, 600) : 205;
                int width = Math.Min(area.Width, (int)Math.Ceiling(dipWidth * dpi));
                int height = Math.Min(area.Height, (int)Math.Ceiling(dipHeight * dpi));
                return Math.Abs(reminderX - (area.X + (area.Width - width) / 2)) <= 2 &&
                    Math.Abs(reminderY - (area.Y + (area.Height - height) / 2)) <= 2;
            }
            void RefreshPositionSummary()
            {
                int index = Array.IndexOf(ReminderPositions, reminderPosition);
                string[] names = { "右下角", "左下角", "右上角", "左上角", "屏幕居中" };
                positionSummary.Text = "当前位置：" + (IsCenteredPosition() ? "屏幕居中" : index >= 0 ? names[index] : "自定义");
            }
            RefreshPositionSummary();
            var positionCard = new StackPanel { Spacing = 6 };
            positionCard.Children.Add(new TextBlock { Text = "弹窗位置", FontSize = 13, Foreground = inkBrush });
            positionCard.Children.Add(positionSummary);
            var dragIcon = new Grid { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center };
            dragIcon.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
            {
                // Two overlapping window frames with a pointer tail, matching the
                // settings icon language instead of a generic move cross.
                Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry),
                    "M8.6,1.8 L16.2,1.8 A2.2,2.2 0 0 1 18.4,4 L18.4,10.1 A2.2,2.2 0 0 1 16.2,12.3 L12.2,12.3 " +
                    "M3.4,8.7 L9.1,8.7 A1.8,1.8 0 0 1 10.9,10.5 L10.9,15.1 A1.8,1.8 0 0 1 9.1,16.9 L4.3,16.9 L1.3,18.7 L2.3,15.7 A1.8,1.8 0 0 1 1.7,14.2 L1.7,10.5 A1.8,1.8 0 0 1 3.4,8.7 Z"),
                Stroke = accentBlue, StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
            });
            dragIcon.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 2.6, Height = 2.6, Fill = accentBlue,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(13.9, 3.6, 0, 0)
            });
            var positionButton = new Button
            {
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        dragIcon,
                        new TextBlock { Text = "调整位置", FontSize = 13, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center }
                    }
                },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center, Height = 42,
                CornerRadius = new CornerRadius(12), Background = inputBackgroundBrush,
                BorderBrush = dividerBrush, BorderThickness = new Thickness(1), Foreground = inkBrush
            };
            positionButton.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
            positionButton.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(positionButton, "调整位置");
            positionButton.Click += (_, __) => ShowPositionPreview(RefreshPositionSummary);
            positionCard.Children.Add(positionButton);
            popupOptions.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(18), Background = inputBackgroundBrush,
                BorderBrush = dividerBrush, BorderThickness = new Thickness(1),
                Padding = new Thickness(16, 12, 16, 12), Child = positionCard
            });
            popupOptions.Visibility = reminderPopup ? Visibility.Visible : Visibility.Collapsed;
            // A switch between 挂件内提醒 and 弹窗提醒 grows/collapses the position
            // card instead of snapping the section height.
            popupOptionsPanel = popupOptions;
            popupOptionsReveal = new Border
            {
                Child = popupOptions,
                Visibility = popupOptions.Visibility,
                Opacity = popupOptions.Visibility == Visibility.Visible ? 1 : 0,
                IsHitTestVisible = popupOptions.Visibility == Visibility.Visible
            };
            panel.Children.Add(popupOptionsReveal);
            return panel;
        }

        void UpdatePopupOptionsReveal(bool visible)
        {
            if (popupOptionsReveal == null) return;
            // A collapsed child measures to zero; keep it visible so the card can
            // be measured and faded out instead of flashing an empty slot.
            popupOptionsPanel.Visibility = Visibility.Visible;
            double contentWidth = Math.Max(1, popupOptionsReveal.ActualWidth > 0 ? popupOptionsReveal.ActualWidth :
                popupOptionsPanel.ActualWidth > 0 ? popupOptionsPanel.ActualWidth : form.ActualWidth - 32);
            popupOptionsPanel.Measure(new Windows.Foundation.Size(contentWidth, double.PositiveInfinity));
            double targetHeight = popupOptionsPanel.DesiredSize.Height;
            double height = visible ? targetHeight : 0;
            double currentHeight = animatingPopupOptions ? popupOptionsHeight :
                popupOptionsReveal.Visibility == Visibility.Collapsed ? 0 : popupOptionsReveal.ActualHeight;
            popupOptionsStartHeight = currentHeight; popupOptionsTargetHeight = height;
            popupOptionsStartOpacity = popupOptionsReveal.Opacity; popupOptionsTargetOpacity = visible ? 1 : 0;
            popupOptionsDuration = visible ? 260 : 300;
            popupOptionsElapsed = 0;
            popupOptionsLastTick = 0;
            popupOptionsReveal.IsHitTestVisible = visible;
            if (!root.IsLoaded || !animationSettings.AnimationsEnabled ||
                (Math.Abs(height - currentHeight) < .5 && Math.Abs(popupOptionsTargetOpacity - popupOptionsReveal.Opacity) < .01))
            { FinishPopupOptionsReveal(); return; }
            popupOptionsReveal.Visibility = Visibility.Visible;
            popupOptionsClock.Restart();
            if (!animatingPopupOptions) { animatingPopupOptions = true; CompositionTarget.Rendering += AnimatePopupOptionsReveal; }
            AnimatePopupOptionsReveal(null, null!);
        }

        void AnimatePopupOptionsReveal(object? sender, object args)
        {
            if (windowClosed) { CompositionTarget.Rendering -= AnimatePopupOptionsReveal; animatingPopupOptions = false; popupOptionsClock.Stop(); return; }
            double now = popupOptionsClock.Elapsed.TotalMilliseconds;
            // Cap per-frame step at 50ms so 150ms flyout close stalls don't jump the card,
            // while 24-30Hz displays still play at real-time speed.
            double delta = popupOptionsLastTick == 0 ? 0 : Math.Min(50, Math.Max(0, now - popupOptionsLastTick));
            popupOptionsLastTick = now;
            popupOptionsElapsed += delta;
            double position = animationSettings.AnimationsEnabled ? Math.Clamp(popupOptionsElapsed / popupOptionsDuration, 0, 1) : 1;
            double eased = position * position * (3 - 2 * position);
            popupOptionsHeight = popupOptionsStartHeight + (popupOptionsTargetHeight - popupOptionsStartHeight) * eased;
            double opacity = popupOptionsStartOpacity + (popupOptionsTargetOpacity - popupOptionsStartOpacity) * eased;
            popupOptionsReveal.Height = popupOptionsHeight;
            popupOptionsReveal.Opacity = opacity;
            // The parent StackPanel reserves 12px of spacing as soon as the card
            // becomes visible; cancel it proportionally to opacity so both expand and collapse stay seamless.
            popupOptionsReveal.Margin = new Thickness(0, -12 * (1 - opacity), 0, 0);
            // Keep the caption gap proportional so the first millimetres of the
            // reveal do not jump by the full top margin.
            popupOptionsPanel.Margin = new Thickness(0, 6 * opacity, 0, 2 * opacity);
            double width = Math.Max(1, popupOptionsReveal.ActualWidth > 0 ? popupOptionsReveal.ActualWidth : popupOptionsPanel.ActualWidth);
            popupOptionsClip.Rect = new Windows.Foundation.Rect(0, 0, width, Math.Max(0, popupOptionsHeight));
            popupOptionsReveal.Clip = popupOptionsClip;
            if (position >= 1) FinishPopupOptionsReveal();
        }

        void FinishPopupOptionsReveal()
        {
            CompositionTarget.Rendering -= AnimatePopupOptionsReveal; animatingPopupOptions = false; popupOptionsClock.Stop();
            bool show = popupOptionsTargetOpacity > 0;
            popupOptionsReveal.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            popupOptionsPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            popupOptionsReveal.Height = double.NaN;
            popupOptionsReveal.Opacity = show ? 1 : 0;
            popupOptionsReveal.Clip = null;
            popupOptionsReveal.IsHitTestVisible = show;
            popupOptionsReveal.Margin = new Thickness(0);
            popupOptionsPanel.Margin = new Thickness(0, 6, 0, 2);
        }

        static string FormatReminderInterval(int minutes)
            => minutes < 60 ? $"{minutes}分钟" : minutes % 60 == 0 ? $"{minutes / 60}小时" : $"{minutes / 60}小时{minutes % 60}分";

        Button CreateReminderIntervalButton(bool isWater)
        {
            var label = new TextBlock { Text = FormatReminderInterval(isWater ? waterMinutes : walkMinutes), FontSize = 14, Foreground = inkBrush };
            var button = new Button
            {
                Content = label, Height = 32, CornerRadius = new CornerRadius(8),
                Background = inputBackgroundBrush, BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center
            };
            button.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
            button.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, (isWater ? "喝水" : "活动") + "提醒间隔，小时和分钟");
            UiTypography.Preserve(button);
            ToolTipService.SetToolTip(button, "滚轮或输入（1分–12小时）");
            button.Click += (_, __) => ShowTimeWheelCore(button, label, false, false,
                value => { if (isWater) waterMinutes = value; else walkMinutes = value; },
                isWater ? waterMinutes : walkMinutes);
            return button;
        }

        internal void RefreshMouseClickThrough(bool enabled)
        {
            RunWithoutDirtyTracking(() =>
            {
                current.MouseClickThrough = enabled;
                if (mouseClickThrough != null) mouseClickThrough.IsOn = enabled;
                UpdateHoverDragAvailability();
            });
        }

        internal void RefreshStealthClockMode(bool enabled)
        {
            RunWithoutDirtyTracking(() =>
            {
                current.StealthClockMode = enabled;
                syncingStealthClock = true;
                try
                {
                    if (stealthClock != null) stealthClock.IsOn = enabled;
                }
                finally { syncingStealthClock = false; }
                UpdatePrefSummary();
                UpdateStealthLinkages();
            });
        }

        internal void RefreshIdleTextDim(bool enabled, int? fallbackOpacity = null)
        {
            RunWithoutDirtyTracking(() =>
            {
                current.IdleTextDimEnabled = enabled;
                idleTextDimEnabled = enabled;
                if (fallbackOpacity is int pct)
                {
                    current.IdleTextOpacity = pct;
                    idleTextOpacity = pct;
                }
                syncIdleTextDimFromExternal?.Invoke(enabled, fallbackOpacity);
                UpdatePrefSummary();
            });
        }

        void UpdateHoverDragAvailability()
        {
            bool enabled = mouseClickThrough?.IsOn == true;
            if (hoverDragRow is null) return;
            hoverOptionsRevealAction?.Invoke(enabled);
        }


    }
}
