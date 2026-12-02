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
        FrameworkElement BuildHoverEffectSelector()
        {
            string[] ids = { OffWorkWidget.HoverEffects.Halo, OffWorkWidget.HoverEffects.Aurora, OffWorkWidget.HoverEffects.Orbit };
            int count = ids.Length, repeats = 7, visibleRows = 3;
            double rowHeight = 44, viewportHeight = rowHeight * visibleRows;
            double padding = (viewportHeight - rowHeight) / 2;

            FrameworkElement Icon(string id, double size)
            {
                var host = new Grid { Width = size, Height = size, IsHitTestVisible = false };
                switch (OffWorkWidget.HoverEffects.Normalize(id))
                {
                    case OffWorkWidget.HoverEffects.Halo:
                        var glow = new RadialGradientBrush
                        {
                            Center = new Windows.Foundation.Point(.5, .5),
                            GradientOrigin = new Windows.Foundation.Point(.5, .5),
                            RadiusX = .5, RadiusY = .5
                        };
                        glow.GradientStops.Add(new GradientStop { Offset = 0, Color = Windows.UI.Color.FromArgb(230, accentBlue.Color.R, accentBlue.Color.G, accentBlue.Color.B) });
                        glow.GradientStops.Add(new GradientStop { Offset = .55, Color = Windows.UI.Color.FromArgb(80, accentBlue.Color.R, accentBlue.Color.G, accentBlue.Color.B) });
                        glow.GradientStops.Add(new GradientStop { Offset = 1, Color = Windows.UI.Color.FromArgb(0, accentBlue.Color.R, accentBlue.Color.G, accentBlue.Color.B) });
                        host.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = size * .86, Height = size * .86, Fill = glow, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
                        host.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = size * .22, Height = size * .22, Fill = inkBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
                        break;
                    case OffWorkWidget.HoverEffects.Aurora:
                        var aurora = new Canvas { Width = size, Height = size };
                        var auroraBlue = new RadialGradientBrush
                        {
                            Center = new Windows.Foundation.Point(.5, .5),
                            GradientOrigin = new Windows.Foundation.Point(.45, .45),
                            RadiusX = .5, RadiusY = .5
                        };
                        auroraBlue.GradientStops.Add(new GradientStop { Offset = 0, Color = Windows.UI.Color.FromArgb(225, accentBlue.Color.R, accentBlue.Color.G, accentBlue.Color.B) });
                        auroraBlue.GradientStops.Add(new GradientStop { Offset = .6, Color = Windows.UI.Color.FromArgb(70, accentBlue.Color.R, accentBlue.Color.G, accentBlue.Color.B) });
                        auroraBlue.GradientStops.Add(new GradientStop { Offset = 1, Color = Windows.UI.Color.FromArgb(0, accentBlue.Color.R, accentBlue.Color.G, accentBlue.Color.B) });
                        var auroraWarm = new RadialGradientBrush
                        {
                            Center = new Windows.Foundation.Point(.5, .5),
                            GradientOrigin = new Windows.Foundation.Point(.5, .5),
                            RadiusX = .5, RadiusY = .5
                        };
                        auroraWarm.GradientStops.Add(new GradientStop { Offset = 0, Color = Windows.UI.Color.FromArgb(200, 255, 217, 168) });
                        auroraWarm.GradientStops.Add(new GradientStop { Offset = .6, Color = Windows.UI.Color.FromArgb(55, 255, 217, 168) });
                        auroraWarm.GradientStops.Add(new GradientStop { Offset = 1, Color = Windows.UI.Color.FromArgb(0, 255, 217, 168) });
                        var auroraBlueDot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = size * .86, Height = size * .86, Fill = auroraBlue };
                        Canvas.SetLeft(auroraBlueDot, size * .02); Canvas.SetTop(auroraBlueDot, size * .02);
                        var auroraWarmDot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = size * .58, Height = size * .58, Fill = auroraWarm };
                        Canvas.SetLeft(auroraWarmDot, size * .38); Canvas.SetTop(auroraWarmDot, size * .38);
                        aurora.Children.Add(auroraBlueDot); aurora.Children.Add(auroraWarmDot);
                        host.Children.Add(aurora);
                        break;
                    case OffWorkWidget.HoverEffects.Orbit:
                        var orbit = new Canvas { Width = size, Height = size };
                        var orbitRing = new Microsoft.UI.Xaml.Shapes.Ellipse
                        {
                            Width = size * .74, Height = size * .74, Stroke = accentBlue,
                            StrokeThickness = Math.Max(1, size * .07)
                        };
                        Canvas.SetLeft(orbitRing, size * .13); Canvas.SetTop(orbitRing, size * .13);
                        var orbitDot = new Microsoft.UI.Xaml.Shapes.Ellipse
                        {
                            Width = size * .18, Height = size * .18, Fill = inkBrush
                        };
                        Canvas.SetLeft(orbitDot, size * .67); Canvas.SetTop(orbitDot, size * .1);
                        orbit.Children.Add(orbitRing); orbit.Children.Add(orbitDot);
                        host.Children.Add(orbit);
                        break;
                }
                return host;
            }

            var iconHost = new Grid { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center };
            iconHost.Children.Add(Icon(hoverEffect, 20));
            var effectName = new TextBlock { Text = OffWorkWidget.HoverEffects.DisplayName(hoverEffect), FontSize = 13, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false };
            var arrow = CreateChevron(90); arrow.Width = arrow.Height = 14;
            var selectorContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            selectorContent.Children.Add(iconHost); selectorContent.Children.Add(effectName); selectorContent.Children.Add(arrow);
            var selector = new Button
            {
                Content = selectorContent,
                Width = 92, MinWidth = 0, Height = 34,
                Padding = new Thickness(6, 0, 6, 0),
                CornerRadius = new CornerRadius(8),
                Background = inputBackgroundBrush,
                BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Right,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            selector.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
            selector.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(selector, "悬停特效");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(selector, "HoverEffectSelector");

            var wheelRowsTransform = new TranslateTransform();
            var wheelRows = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Top,
                UseLayoutRounding = false,
                RenderTransform = wheelRowsTransform
            };
            wheelRows.Children.Add(new Border { Height = padding });
            var rowBorders = new List<Border>();
            var rowScales = new List<CompositeTransform>();
            var wheelClip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, 120, viewportHeight) };
            var wheelViewer = new Grid
            {
                Height = viewportHeight,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Clip = wheelClip,
                UseLayoutRounding = false
            };
            wheelViewer.Children.Add(wheelRows);
            wheelViewer.SizeChanged += (_, __) =>
                wheelClip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, wheelViewer.ActualWidth), viewportHeight);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(wheelViewer, "悬停特效选择");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(wheelViewer, "HoverEffectWheel");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(wheelViewer, "上下滚动选择悬停特效，点击或关闭完成选择");
            Action<int>? finishRow = null;
            const double hoverIconRestScale = 1, hoverIconSelectedScale = 1.32;
            for (int index = 0; index < count * repeats; index++)
            {
                int wheelIndex = index;
                string id = ids[index % count];
                var rowScale = new CompositeTransform { ScaleX = 1, ScaleY = 1 };
                var icon = Icon(id, 26);
                icon.RenderTransform = rowScale;
                icon.RenderTransformOrigin = new Windows.Foundation.Point(.5, .5);
                var row = new Border { Height = rowHeight, Child = icon, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Opacity = 0 };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, OffWorkWidget.HoverEffects.DisplayName(id));
                row.Tapped += (_, __) => finishRow?.Invoke(wheelIndex);
                rowBorders.Add(row); rowScales.Add(rowScale); wheelRows.Children.Add(row);
            }
            wheelRows.Children.Add(new Border { Height = padding });

            var wheelHost = new Grid { Height = viewportHeight, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            var selection = new Border
            {
                Height = rowHeight, VerticalAlignment = VerticalAlignment.Center,
                CornerRadius = new CornerRadius(18), IsHitTestVisible = false
            };
            wheelHost.Children.Add(selection);
            wheelHost.Children.Add(wheelViewer);

            bool wheelOpen = false, wheelSpringing = false;
            double wheelSpringPos = count * 3, wheelSpringVel = 0, wheelSpringGoal = count * 3;
            long wheelSpringLast = 0;
            int previousFirst = 0, previousLast = -1, hoverWheelDelta = 0;
            void ApplyEffect(string id)
            {
                string next = OffWorkWidget.HoverEffects.Normalize(id);
                if (next == hoverEffect) return;
                hoverEffect = next;
                MarkFormDirty();
                iconHost.Children.Clear();
                iconHost.Children.Add(Icon(hoverEffect, 20));
                effectName.Text = OffWorkWidget.HoverEffects.DisplayName(hoverEffect);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(selector, "当前：" + OffWorkWidget.HoverEffects.DisplayName(hoverEffect));
            }
            void UpdateWheelSelection(bool applySelection = true)
            {
                double position = wheelSpringPos;
                wheelRowsTransform.Y = -position * rowHeight;
                int index = Math.Clamp((int)Math.Round(position), 0, count * repeats - 1);
                if (applySelection && wheelOpen) ApplyEffect(ids[index % count]);
                for (int i = previousFirst; i <= previousLast; i++)
                {
                    rowBorders[i].Opacity = 0;
                    rowScales[i].ScaleX = rowScales[i].ScaleY = 1;
                }
                int first = Math.Max(0, (int)Math.Floor(position) - 3);
                int last = Math.Min(rowBorders.Count - 1, (int)Math.Ceiling(position) + 3);
                for (int i = first; i <= last; i++)
                {
                    double distance = Math.Abs(i - position);
                    rowBorders[i].Opacity = WheelRowOpacity(distance);
                    double proximity = Math.Max(0, 1 - distance);
                    double eased = proximity * proximity * (3 - 2 * proximity);
                    rowScales[i].ScaleX = rowScales[i].ScaleY =
                        hoverIconRestScale + (hoverIconSelectedScale - hoverIconRestScale) * eased;
                }
                previousFirst = first; previousLast = last;
            }
            void PositionWheel(int index)
            {
                wheelSpringPos = wheelSpringGoal = index;
                wheelSpringVel = 0;
                UpdateWheelSelection(false);
            }
            void StepWheel(int direction)
            {
                if (wheelSpringPos < count) { wheelSpringPos += count * 2; wheelSpringGoal += count * 2; }
                else if (wheelSpringPos >= count * (repeats - 1)) { wheelSpringPos -= count * 2; wheelSpringGoal -= count * 2; }
                wheelSpringGoal = Math.Clamp(Math.Round(wheelSpringGoal) + direction, 0, count * repeats - 1);
                if (!animationSettings.AnimationsEnabled)
                {
                    wheelSpringPos = wheelSpringGoal = count * 3 + ((int)wheelSpringGoal % count + count) % count;
                    UpdateWheelSelection();
                    return;
                }
                if (!wheelSpringing)
                {
                    wheelSpringing = true;
                    wheelSpringLast = Stopwatch.GetTimestamp();
                    CompositionTarget.Rendering += AnimateWheelSpring;
                }
            }
            void AnimateWheelSpring(object? sender, object e)
            {
                if (!wheelSpringing) return;
                if (windowClosed || !wheelOpen)
                {
                    wheelSpringing = false;
                    CompositionTarget.Rendering -= AnimateWheelSpring;
                    return;
                }
                long now = Stopwatch.GetTimestamp();
                double dt = Math.Clamp((now - wheelSpringLast) / (double)Stopwatch.Frequency, 0.001, 0.05);
                wheelSpringLast = now;
                const double omega = 15;
                double offset = wheelSpringPos - wheelSpringGoal;
                double slope = wheelSpringVel + omega * offset;
                double decay = Math.Exp(-omega * dt);
                wheelSpringPos = wheelSpringGoal + (offset + slope * dt) * decay;
                wheelSpringVel = (wheelSpringVel - omega * slope * dt) * decay;
                if (Math.Abs(wheelSpringGoal - wheelSpringPos) < .002 && Math.Abs(wheelSpringVel) < .02)
                {
                    wheelSpringPos = Math.Round(wheelSpringGoal);
                    wheelSpringVel = 0; wheelSpringing = false;
                    CompositionTarget.Rendering -= AnimateWheelSpring;
                    int settled = (int)wheelSpringPos;
                    if (settled < count || settled >= count * (repeats - 1))
                        wheelSpringPos = wheelSpringGoal = count * 3 + (settled % count + count) % count;
                    UpdateWheelSelection();
                    return;
                }
                UpdateWheelSelection();
            }
            wheelHost.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, args) =>
            {
                var props = args.GetCurrentPoint(wheelViewer).Properties;
                if (props.IsHorizontalMouseWheel || props.MouseWheelDelta == 0) return;
                hoverWheelDelta += props.MouseWheelDelta;
                int steps = hoverWheelDelta / 120;
                hoverWheelDelta %= 120;
                if (steps != 0) StepWheel(-steps);
                args.Handled = true;
            }), true);

            var panel = new StackPanel { Width = 104 };
            panel.Children.Add(wheelHost);
            var focusSink = new Button
            {
                Width = 1, Height = 1, Opacity = 0, IsTabStop = true,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0), Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(focusSink,
                Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            var flyoutRoot = new Grid();
            flyoutRoot.Children.Add(panel);
            flyoutRoot.Children.Add(focusSink);

            var effectMenu = new Flyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Left };
            var menuSurface = new Border
            {
                CornerRadius = new CornerRadius(18), Padding = new Thickness(6), Child = flyoutRoot
            };
            effectMenu.Content = menuSurface;
            var menuStyle = new Style(typeof(FlyoutPresenter));
            menuStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
            menuStyle.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(18)));
            menuStyle.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Microsoft.UI.Colors.Transparent)));
            menuStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
            effectMenu.FlyoutPresenterStyle = menuStyle;
            finishRow = wheelIndex =>
            {
                ApplyEffect(ids[wheelIndex % count]);
                effectMenu.Hide();
            };

            bool keyboardOpen = false;
            effectMenu.Opening += (_, __) =>
            {
                wheelOpen = false;
                keyboardOpen = selector.FocusState == FocusState.Keyboard;
                panel.RequestedTheme = root.ActualTheme;
                bool dark = root.ActualTheme == ElementTheme.Dark;
                menuSurface.Background = new SolidColorBrush(WheelSurfaceColor(dark));
                selection.Background = WheelSelectionBrush(dark);
            };
            effectMenu.Closing += (_, __) =>
            {
                wheelOpen = false; hoverWheelDelta = 0;
                if (wheelSpringing)
                {
                    wheelSpringing = false;
                    CompositionTarget.Rendering -= AnimateWheelSpring;
                }
            };
            effectMenu.Opened += (_, __) =>
            {
                wheelOpen = true;
                PositionWheel(count * 3 + Math.Max(0, Array.IndexOf(ids, hoverEffect)));
                focusSink.Focus(keyboardOpen ? FocusState.Keyboard : FocusState.Pointer);
            };
            focusSink.KeyDown += (_, args) =>
            {
                int step = args.Key == Windows.System.VirtualKey.Up ? -1
                    : args.Key == Windows.System.VirtualKey.Down ? 1 : 0;
                if (step != 0)
                {
                    StepWheel(step);
                    args.Handled = true;
                }
                else if (args.Key == Windows.System.VirtualKey.Escape)
                {
                    effectMenu.Hide();
                    args.Handled = true;
                }
            };

            void ShowEffectMenu()
            {
                if (windowClosed || selector.XamlRoot == null) return;
                // Always open beside the selector; the footer-aware fallback made
                // the wheel cover the rows at 2K/high-DPI layouts.
                effectMenu.Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Left;
                effectMenu.ShowAt(selector);
            }
            HiddenForReuse += () =>
            {
                wheelOpen = false;
                if (wheelSpringing)
                {
                    wheelSpringing = false;
                    CompositionTarget.Rendering -= AnimateWheelSpring;
                }
                try { if (effectMenu.IsOpen) effectMenu.Hide(); } catch { }
            };
            Closed += (_, __) =>
            {
                wheelOpen = false;
                if (wheelSpringing)
                {
                    wheelSpringing = false;
                    CompositionTarget.Rendering -= AnimateWheelSpring;
                }
                try { if (effectMenu.IsOpen) effectMenu.Hide(); } catch { }
            };
            selector.Click += (_, __) => { if (effectMenu.IsOpen) effectMenu.Hide(); else ShowEffectMenu(); };
            ApplyEffect(hoverEffect);

            var selectorRow = new Grid { ColumnSpacing = 12 };
            selectorRow.ColumnDefinitions.Add(new ColumnDefinition());
            selectorRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var labels = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            labels.Children.Add(new TextBlock { Text = "悬停特效", FontSize = 14, Foreground = inkBrush, TextWrapping = TextWrapping.Wrap });
            labels.Children.Add(new TextBlock { Text = "悬停光标样式", FontSize = 12, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap });
            selectorRow.Children.Add(labels);
            Grid.SetColumn(selector, 1); selectorRow.Children.Add(selector);
            return selectorRow;
        }

    }
}
