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
        FrameworkElement BuildShopEffectSelector(ShopEffectOption[] effects, int selectedIndex, Action<int> choose)
        {
            const double rowHeight = 36;
            int count = effects.Length;
            int Wrap(int index) => (index % count + count) % count;
            const double viewportHeight = rowHeight * 3;
            var thumbnail = new Image { Width = 32, Height = 26, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
            var name = new TextBlock { FontSize = 13, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center };
            var arrow = CreateChevron();
            var animateSelectorChevron = CreateChevronAnimation(arrow);
            var selectorContent = new Grid { ColumnSpacing = 6 };
            selectorContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            selectorContent.ColumnDefinitions.Add(new ColumnDefinition());
            selectorContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            selectorContent.Children.Add(thumbnail);
            Grid.SetColumn(name, 1); selectorContent.Children.Add(name);
            var selectorTransparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            var selector = new Button
            {
                Height = 36, MinWidth = 0, Padding = new Thickness(2, 0, 2, 0), CornerRadius = new CornerRadius(8),
                Background = selectorTransparent, BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = selectorContent
            };
            selector.Resources.SetResource("ButtonBackgroundPointerOver", selectorTransparent);
            selector.Resources.SetResource("ButtonBackgroundPressed", selectorTransparent);
            var selectorArrowSurface = CreateChevronSurface(selector, arrow);
            Grid.SetColumn(selectorArrowSurface, 2); selectorContent.Children.Add(selectorArrowSurface);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(selector, "选择背景特效");

            var wheelRowsTransform = new TranslateTransform();
            var wheelRows = new StackPanel
            {
                Padding = new Thickness(0, rowHeight, 0, rowHeight),
                VerticalAlignment = VerticalAlignment.Top,
                UseLayoutRounding = false,
                RenderTransform = wheelRowsTransform
            };
            var viewerClip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, 320, viewportHeight) };
            var viewerHost = new Grid
            {
                Height = viewportHeight,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Clip = viewerClip,
                UseLayoutRounding = false
            };
            viewerHost.Children.Add(wheelRows);
            viewerHost.SizeChanged += (_, __) =>
                viewerClip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, viewerHost.ActualWidth), viewportHeight);
            var viewer = new ContentControl
            {
                Height = viewportHeight,
                IsTabStop = true,
                UseSystemFocusVisuals = false,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch,
                UseLayoutRounding = false,
                Content = viewerHost
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(viewer, "背景特效滚轮");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(viewer, "滚动或使用上下方向键选择特效，点击或按回车关闭");
            var selectionBand = new Border
            {
                Height = rowHeight, CornerRadius = new CornerRadius(rowHeight / 2), IsHitTestVisible = false,
                VerticalAlignment = VerticalAlignment.Center
            };
            var wheelContent = new Grid();
            wheelContent.Children.Add(selectionBand);
            wheelContent.Children.Add(viewer);
            var surfaceScale = new CompositeTransform();
            var surface = new Border
            {
                Height = viewportHeight + 8, Padding = new Thickness(4, 4, 4, 4),
                CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(0),
                Shadow = new ThemeShadow(), Translation = new System.Numerics.Vector3(0, 0, 24),
                RenderTransform = surfaceScale, RenderTransformOrigin = new Windows.Foundation.Point(.5, .5),
                Child = wheelContent
            };
            Storyboard? surfaceOpenStory = null;
            var overlay = new Canvas { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            overlay.Children.Add(surface);
            Canvas.SetZIndex(overlay, 100);
            bool positioningOverlay = false;
            void PositionOverlay()
            {
                if (windowClosed || positioningOverlay || selector.XamlRoot == null || windowContent.XamlRoot == null) return;
                positioningOverlay = true;
                try
                {
                    var at = selector.TransformToVisual(windowContent).TransformPoint(new Windows.Foundation.Point());
                    double targetWidth = Math.Max(184, selector.ActualWidth);
                    double targetLeft = at.X;
                    double targetTop = at.Y + (selector.ActualHeight - surface.Height) / 2;
                    if (double.IsNaN(surface.Width) || Math.Abs(surface.Width - targetWidth) > 0.5)
                        surface.Width = targetWidth;
                    double currentLeft = Canvas.GetLeft(surface);
                    if (double.IsNaN(currentLeft) || Math.Abs(currentLeft - targetLeft) > 0.5)
                        Canvas.SetLeft(surface, targetLeft);
                    double currentTop = Canvas.GetTop(surface);
                    if (double.IsNaN(currentTop) || Math.Abs(currentTop - targetTop) > 0.5)
                        Canvas.SetTop(surface, targetTop);
                }
                catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex))
                { }
                finally { positioningOverlay = false; }
            }

            var rowButtons = new List<Button>(effects.Length);
            var iconTransforms = new List<ScaleTransform>(effects.Length);
            var rowLockBadges = new List<(int EffectId, FrameworkElement Badge)>(effects.Length * 3);
            bool ready = false, springing = false;
            int overlaySessionId = 0;
            bool overlayLayoutHooked = false;
            double position = selectedIndex, goal = selectedIndex, velocity = 0;
            long lastTick = 0;
            int wheelDelta = 0, previousFirst = 0, previousLast = -1;

            void ShowSelection()
            {
                thumbnail.Source = effects[selectedIndex].Thumbnail;
                name.Text = effects[selectedIndex].Name;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(selector, name.Text);
            }
            ShowSelection();

            int committedIndex = selectedIndex;
            var commitTimer = DispatcherQueue.CreateTimer();
            commitTimer.IsRepeating = false;
            void ScheduleCommit(bool immediate = false)
            {
                commitTimer.Stop();
                if (windowClosed || selectedIndex == committedIndex) return;
                commitTimer.Interval = TimeSpan.FromMilliseconds(immediate ? 1 : 110);
                commitTimer.Start();
            }
            void CommitSelection()
            {
                commitTimer.Stop();
                if (windowClosed || selectedIndex == committedIndex) return;
                // Rendering must only move the wheel. Rebuilding parameter controls (and
                // switching renderers) inside Rendering can re-enter WinUI layout/input.
                // Wait for the wheel to settle and commit on a separate dispatcher turn.
                if (springing) { ScheduleCommit(); return; }
                committedIndex = selectedIndex;
                choose(selectedIndex);
            }
            commitTimer.Tick += (_, __) => CommitSelection();
            HiddenForReuse += () => commitTimer.Stop();
            Closed += (_, __) => commitTimer.Stop();

            void SelectIndex(int index, bool immediate = false)
            {
                if (index == selectedIndex)
                {
                    if (immediate) ScheduleCommit(immediate: true);
                    return;
                }
                selectedIndex = index;
                ShowSelection();
                ScheduleCommit(immediate);
            }

            void UpdateWheel(double offset)
            {
                wheelRowsTransform.Y = -offset * rowHeight;
                for (int index = previousFirst; index <= previousLast; index++)
                {
                    rowButtons[index].Opacity = 0;
                    iconTransforms[index].ScaleX = iconTransforms[index].ScaleY = 1;
                }
                int first = Math.Max(0, (int)Math.Floor(offset) - 3);
                int last = Math.Min(rowButtons.Count - 1, (int)Math.Ceiling(offset) + 3);
                for (int index = first; index <= last; index++)
                {
                    double distance = Math.Abs(index - offset);
                    rowButtons[index].Opacity = WheelRowOpacity(distance);
                    double proximity = Math.Max(0, 1 - distance);
                    double scale = 1 + (SelectedIconScale - 1) * proximity * proximity * (3 - 2 * proximity);
                    iconTransforms[index].ScaleX = iconTransforms[index].ScaleY = scale;
                }
                previousFirst = first; previousLast = last;
                SelectIndex(Wrap((int)Math.Round(offset, MidpointRounding.AwayFromZero)));
            }

            void StopMotion(bool commit = true)
            {
                if (springing)
                {
                    springing = false;
                    CompositionTarget.Rendering -= MoveWheel;
                }
                velocity = 0;
                if (commit && !windowClosed) ScheduleCommit(immediate: true);
                else commitTimer.Stop();
            }

            void RecenterShop()
            {
                if (position < count * 0.5) { position += count; goal += count; }
                else if (position >= count * 2.5) { position -= count; goal -= count; }
            }

            void MoveWheel(object? sender, object args)
            {
                if (!springing) return;
                if (windowClosed || !ready) { StopMotion(); return; }
                long now = Stopwatch.GetTimestamp();
                double dt = Math.Clamp((now - lastTick) / (double)Stopwatch.Frequency, 0.001, 0.05);
                lastTick = now;
                const double rate = 16;
                double offset = position - goal, slope = velocity + rate * offset;
                double decay = Math.Exp(-rate * dt);
                position = goal + (offset + slope * dt) * decay;
                velocity = (velocity - rate * slope * dt) * decay;
                RecenterShop();
                if (!animationSettings.AnimationsEnabled || (Math.Abs(position - goal) < .002 && Math.Abs(velocity) < .02))
                {
                    position = goal = count + Wrap((int)Math.Round(goal));
                    UpdateWheel(position);
                    StopMotion();
                    return;
                }
                UpdateWheel(position);
            }

            void MoveTo(int index)
            {
                RecenterShop();
                goal = Math.Clamp(index, 0, count * 3 - 1);
                if (!animationSettings.AnimationsEnabled)
                {
                    position = goal = count + Wrap((int)goal);
                    UpdateWheel(position);
                    return;
                }
                if (springing) return;
                if (Math.Abs(position - goal) < .002)
                {
                    position = goal = count + Wrap(index);
                    UpdateWheel(position);
                    return;
                }
                springing = true;
                lastTick = Stopwatch.GetTimestamp();
                CompositionTarget.Rendering += MoveWheel;
            }

            void OnWheel(object sender, PointerRoutedEventArgs e)
            {
                if (e.Handled || !ready) return;
                var wheel = e.GetCurrentPoint(viewer).Properties;
                if (wheel.IsHorizontalMouseWheel) return;
                e.Handled = true;
                wheelDelta += wheel.MouseWheelDelta;
                int steps = wheelDelta / 120;
                wheelDelta %= 120;
                if (steps != 0) MoveTo((springing ? (int)Math.Round(goal) : (int)Math.Round(position)) - steps);
            }

            // The fixed center band supplies the wheel's only row background.
            var wheelRowTemplate = (ControlTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load("""
                <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="Button">
                    <ContentPresenter Background="Transparent" Content="{TemplateBinding Content}"
                                      Padding="{TemplateBinding Padding}"
                                      HorizontalContentAlignment="{TemplateBinding HorizontalContentAlignment}"
                                      VerticalContentAlignment="Center" />
                </ControlTemplate>
                """);
            for (int index = 0; index < count * 3; index++)
            {
                int rowIndex = Wrap(index);
                var scale = new ScaleTransform();
                var image = new Image
                {
                    Source = effects[rowIndex].Thumbnail, Width = 25, Height = 20, Stretch = Stretch.Uniform,
                    RenderTransform = scale, RenderTransformOrigin = new Windows.Foundation.Point(.5, .5),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                };
                var icon = new Grid { Width = 36, Height = 30 };
                icon.Children.Add(image);
                var content = new Grid { ColumnSpacing = 4 };
                content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                content.ColumnDefinitions.Add(new ColumnDefinition());
                content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                content.Children.Add(icon);
                var rowTitle = new TextBlock
                {
                    Text = effects[rowIndex].Name, FontSize = 13, Foreground = inkBrush,
                    VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
                };
                Grid.SetColumn(rowTitle, 1);
                content.Children.Add(rowTitle);
                var lockBadge = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(4, 0, 8, 0), Opacity = .65,
                    Visibility = privacy.EffectUnlocked(effects[rowIndex].Id) ? Visibility.Collapsed : Visibility.Visible
                };
                lockBadge.Children.Add(new FontIcon { Glyph = "\uE72E", FontSize = 10, Foreground = subInkBrush, VerticalAlignment = VerticalAlignment.Center });
                if (effects[rowIndex].Id > 0)
                    lockBadge.Children.Add(new TextBlock
                    {
                        Text = OffWorkWidget.PrivacyStore.EffectPrice(effects[rowIndex].Id).ToString(CultureInfo.InvariantCulture),
                        FontSize = 11, Foreground = subInkBrush, VerticalAlignment = VerticalAlignment.Center
                    });
                Grid.SetColumn(lockBadge, 2);
                content.Children.Add(lockBadge);
                rowLockBadges.Add((effects[rowIndex].Id, lockBadge));
                var item = new Button
                {
                    Height = rowHeight, Template = wheelRowTemplate, HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(3, 0, 0, 0), IsTabStop = false,
                    Opacity = 0, Content = content
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, effects[rowIndex].Name);
                item.Click += (_, __) => { SelectIndex(rowIndex); CloseOverlay(); };
                item.PointerWheelChanged += OnWheel;
                rowButtons.Add(item);
                iconTransforms.Add(scale);
                wheelRows.Children.Add(item);
            }

            viewer.PointerWheelChanged += OnWheel;
            viewer.KeyDown += (_, args) =>
            {
                int step = args.Key == Windows.System.VirtualKey.Up ? -1 : args.Key == Windows.System.VirtualKey.Down ? 1 : 0;
                if (step != 0)
                {
                    MoveTo((springing ? (int)Math.Round(goal) : (int)Math.Round(position)) + step);
                    args.Handled = true;
                }
                else if (args.Key is Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Escape)
                {
                    CloseOverlay();
                    args.Handled = true;
                }
            };

            void OnOverlayLayoutUpdated(object? s, object e)
            {
                if (ready && !windowClosed) PositionOverlay();
            }
            void DetachOverlayLayout()
            {
                if (!overlayLayoutHooked) return;
                overlayLayoutHooked = false;
                overlay.LayoutUpdated -= OnOverlayLayoutUpdated;
            }
            void CloseOverlay()
            {
                if (!ready && overlay.Visibility == Visibility.Collapsed) return;
                int closingSession = ++overlaySessionId;
                ready = false;
                DetachOverlayLayout();
                surfaceOpenStory?.Stop();
                surfaceOpenStory = null;
                animateSelectorChevron(false, true);
                wheelDelta = 0;
                StopMotion(commit: !windowClosed);
                overlay.IsHitTestVisible = false;
                overlay.Visibility = Visibility.Collapsed;
                // Defer visual-tree removal & programmatic focus outside PointerPressed / Click
                // so WinUI never unwinds input or focus over a synchronously detached OriginalSource.
                if (windowClosed)
                {
                    windowContent.Children.Remove(overlay);
                    return;
                }
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (overlaySessionId != closingSession) return;
                    windowContent.Children.Remove(overlay);
                    if (!windowClosed && selector.XamlRoot != null)
                    {
                        try { selector.Focus(FocusState.Programmatic); }
                        catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex)) { }
                    }
                });
            }
            overlay.PointerPressed += (_, args) =>
            {
                if (ReferenceEquals(args.OriginalSource, overlay)) { args.Handled = true; CloseOverlay(); }
            };
            selector.Click += (_, __) =>
            {
                if (windowClosed || ready) return;
                int openSession = ++overlaySessionId;
                animateSelectorChevron(true, true);
                bool dark = root.ActualTheme == ElementTheme.Dark;
                surface.Background = new SolidColorBrush(WheelSurfaceColor(dark));
                surface.BorderBrush = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(46, 255, 255, 255) : Windows.UI.Color.FromArgb(30, 0, 0, 0));
                selectionBand.Background = WheelSelectionBrush(dark);
                surface.RequestedTheme = root.ActualTheme;
                foreach (var entry in rowLockBadges)
                    entry.Badge.Visibility = privacy.EffectUnlocked(entry.EffectId) ? Visibility.Collapsed : Visibility.Visible;
                overlay.Visibility = Visibility.Visible;
                overlay.IsHitTestVisible = true;
                if (!windowContent.Children.Contains(overlay))
                    windowContent.Children.Add(overlay);
                PositionOverlay();
                if (!overlayLayoutHooked)
                {
                    overlayLayoutHooked = true;
                    overlay.LayoutUpdated += OnOverlayLayoutUpdated;
                }
                position = goal = count + selectedIndex;
                UpdateWheel(position);
                ready = true;
                surfaceOpenStory?.Stop();
                if (animationSettings.AnimationsEnabled)
                {
                    surface.Opacity = 0;
                    surfaceScale.ScaleX = surfaceScale.ScaleY = .94;
                    var story = new Storyboard();
                    var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                    var dur = new Duration(TimeSpan.FromMilliseconds(160));
                    var fade = new DoubleAnimation { From = 0, To = 1, Duration = dur, EasingFunction = ease };
                    var sx = new DoubleAnimation { From = .94, To = 1, Duration = dur, EasingFunction = ease };
                    var sy = new DoubleAnimation { From = .94, To = 1, Duration = dur, EasingFunction = ease };
                    Storyboard.SetTarget(fade, surface); Storyboard.SetTargetProperty(fade, "Opacity");
                    Storyboard.SetTarget(sx, surfaceScale); Storyboard.SetTargetProperty(sx, "ScaleX");
                    Storyboard.SetTarget(sy, surfaceScale); Storyboard.SetTargetProperty(sy, "ScaleY");
                    story.Children.Add(fade); story.Children.Add(sx); story.Children.Add(sy);
                    surfaceOpenStory = story;
                    story.Begin();
                }
                else
                {
                    surface.Opacity = 1;
                    surfaceScale.ScaleX = surfaceScale.ScaleY = 1;
                }
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (windowClosed || !ready || overlaySessionId != openSession || viewer.XamlRoot == null) return;
                    PositionOverlay();
                    try { viewer.Focus(FocusState.Programmatic); }
                    catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex)) { }
                });
            };
            HiddenForReuse += CloseOverlay;
            Closed += (_, __) =>
            {
                ready = false;
                overlaySessionId++;
                DetachOverlayLayout();
                surfaceOpenStory?.Stop();
                surfaceOpenStory = null;
                StopMotion(commit: false);
            };
            return selector;
        }

    }
}
