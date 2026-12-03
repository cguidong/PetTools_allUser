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

        Grid CreateScrollSurface()
        {
            // Keep text on XAML's native DPI-aware rendering path.
            var host = new Grid(); host.Children.Add(settingsScroll);
            var rail = new Canvas
            {
                Width = 12, Margin = new Thickness(0, 2, 2, 8), HorizontalAlignment = HorizontalAlignment.Right,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Opacity = 0
            };
            var thumb = new Border { Width = 3, CornerRadius = new CornerRadius(3), Background = subInkBrush };
            rail.Children.Add(thumb); host.Children.Add(rail);
            bool dragging = false;
            double dragY = 0, dragOffset = 0;
            void UpdateRail()
            {
                if (windowClosed) return;
                double height = Math.Max(0, host.ActualHeight - rail.Margin.Top - rail.Margin.Bottom);
                bool needed = settingsScroll.ScrollableHeight > 1 && height > 0;
                rail.Visibility = needed ? Visibility.Visible : Visibility.Collapsed;
                if (!needed) return;
                thumb.Height = Math.Min(height, Math.Max(28, height * settingsScroll.ViewportHeight / Math.Max(1, settingsScroll.ExtentHeight)));
                Canvas.SetLeft(thumb, (rail.Width - thumb.Width) / 2);
                Canvas.SetTop(thumb, (height - thumb.Height) * settingsScroll.VerticalOffset / settingsScroll.ScrollableHeight);
            }
            scrollRailTimer = DispatcherQueue.CreateTimer(); scrollRailTimer.Interval = TimeSpan.FromMilliseconds(1200);
            scrollRailTimer.Tick += (_, __) => { scrollRailTimer.Stop(); if (!windowClosed && !dragging) rail.Opacity = 0; };
            void Reveal()
            {
                if (windowClosed) return;
                UpdateRail(); rail.Opacity = dragging ? .85 : .55;
                scrollRailTimer.Stop(); if (!dragging) scrollRailTimer.Start();
            }
            void EndDrag()
            {
                if (!dragging) return;
                dragging = false; rail.ReleasePointerCaptures(); Reveal();
            }
            long lastPointerRevealAt = 0;
            settingsScroll.ViewChanged += (_, __) => Reveal();
            settingsScroll.SizeChanged += (_, __) => UpdateRail();
            rail.SizeChanged += (_, __) => UpdateRail();
            host.PointerMoved += (_, __) =>
            {
                long now = Environment.TickCount64;
                if (now - lastPointerRevealAt < 120) return;
                lastPointerRevealAt = now;
                Reveal();
            };
            host.PointerExited += (_, __) => { if (!windowClosed && !dragging) scrollRailTimer.Start(); };
            rail.PointerPressed += (_, e) =>
            {
                var point = e.GetCurrentPoint(rail);
                if (!point.Properties.IsLeftButtonPressed && e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse) return;
                double travel = rail.ActualHeight - thumb.Height;
                if (travel <= 0 || settingsScroll.ScrollableHeight <= 0) return;
                double top = Canvas.GetTop(thumb);
                dragOffset = point.Position.Y >= top && point.Position.Y <= top + thumb.Height
                    ? settingsScroll.VerticalOffset
                    : Math.Clamp((point.Position.Y - thumb.Height / 2) / travel, 0, 1) * settingsScroll.ScrollableHeight;
                dragY = point.Position.Y; dragging = true; rail.CapturePointer(e.Pointer);
                settingsScroll.ChangeView(null, dragOffset, null, true); Reveal(); e.Handled = true;
            };
            rail.PointerMoved += (_, e) =>
            {
                if (!dragging) return;
                double travel = rail.ActualHeight - thumb.Height;
                if (travel > 0) settingsScroll.ChangeView(null, Math.Clamp(dragOffset + (e.GetCurrentPoint(rail).Position.Y - dragY) / travel * settingsScroll.ScrollableHeight, 0, settingsScroll.ScrollableHeight), null, true);
                e.Handled = true;
            };
            rail.PointerReleased += (_, __) => EndDrag();
            rail.PointerCanceled += (_, __) => EndDrag();
            rail.PointerCaptureLost += (_, __) => EndDrag();
            rail.PointerWheelChanged += (_, e) =>
            {
                settingsScroll.ChangeView(null, Math.Clamp(settingsScroll.VerticalOffset - e.GetCurrentPoint(rail).Properties.MouseWheelDelta * .5, 0, settingsScroll.ScrollableHeight), null, false);
                Reveal(); e.Handled = true;
            };
            return host;
        }

        void BuildHeader()
        {
            var header = new Grid { Height = 40, Padding = new Thickness(16, 4, 16, 0), Background = headerBackgroundBrush };
            compactTitle = new TextBlock { Text = Title, FontSize = 24, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = inkBrush, HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false, IsTextScaleFactorEnabled = false, VerticalAlignment = VerticalAlignment.Center, Opacity = 1 };
            header.Children.Add(compactTitle);
            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(compactTitle, true);
            var titleVisual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(compactTitle);
            titleVisual.Properties.InsertVector3("Translation", new System.Numerics.Vector3(0, 40, 0));
            compactTitle.SizeChanged += (_, __) => titleVisual.CenterPoint = new System.Numerics.Vector3(0, (float)compactTitle.ActualHeight / 2, 0);
            var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            void ChooseAppearance(Button button, AppearanceMode mode)
            {
                // The click plays the pop right away; the selection-change pop
                // below covers switches applied later (fade or pending mode).
                appearancePopGuardUntil = Environment.TickCount64 + 260;
                PopSpringElement(button);
                ChangeAppearance(mode);
            }
            var updateIconHost = new Grid { Width = 30, Height = 30 };
            var updateGeo = new PathGeometry();
            // Top half bold circular arc + arrowhead (split-ring refresh/update icon)
            var topArc = new PathFigure { StartPoint = new Windows.Foundation.Point(3.4, 5.2), IsClosed = false };
            topArc.Segments.Add(new ArcSegment { Point = new Windows.Foundation.Point(13.2, 6.2), Size = new Windows.Foundation.Size(5.6, 5.6), SweepDirection = SweepDirection.Clockwise, IsLargeArc = false });
            updateGeo.Figures.Add(topArc);
            var topArrow = new PathFigure { StartPoint = new Windows.Foundation.Point(13.6, 3.3), IsClosed = false };
            topArrow.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(13.2, 6.2) });
            topArrow.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(10.4, 5.8) });
            updateGeo.Figures.Add(topArrow);
            // Bottom half bold circular arc + arrowhead (exact 180-degree twin)
            var botArc = new PathFigure { StartPoint = new Windows.Foundation.Point(12.6, 10.8), IsClosed = false };
            botArc.Segments.Add(new ArcSegment { Point = new Windows.Foundation.Point(2.8, 9.8), Size = new Windows.Foundation.Size(5.6, 5.6), SweepDirection = SweepDirection.Clockwise, IsLargeArc = false });
            updateGeo.Figures.Add(botArc);
            var botArrow = new PathFigure { StartPoint = new Windows.Foundation.Point(2.4, 12.7), IsClosed = false };
            botArrow.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(2.8, 9.8) });
            botArrow.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(5.6, 10.2) });
            updateGeo.Figures.Add(botArrow);

            headerUpdateRotate = new RotateTransform { CenterX = 8, CenterY = 8, Angle = 0 };
            var updateVectorIcon = new Microsoft.UI.Xaml.Shapes.Path
            {
                Width = 16, Height = 16, Data = updateGeo,
                Stroke = accentBlue, StrokeThickness = 2.1,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                RenderTransform = headerUpdateRotate, IsHitTestVisible = false
            };
            var spinAnim = new DoubleAnimation
            {
                From = 0, To = 360, Duration = new Duration(TimeSpan.FromMilliseconds(1100)),
                RepeatBehavior = RepeatBehavior.Forever
            };
            headerUpdateSpin = new Storyboard();
            Storyboard.SetTarget(spinAnim, headerUpdateRotate);
            Storyboard.SetTargetProperty(spinAnim, "Angle");
            headerUpdateSpin.Children.Add(spinAnim);
            Closed += (_, __) => { headerUpdateSpinning = false; try { headerUpdateSpin?.Stop(); } catch { } };
            updateIconHost.Children.Add(updateVectorIcon);
            headerUpdateDot = new Border
            {
                Width = 6, Height = 6, CornerRadius = new CornerRadius(3),
                Background = updateBadgeDotBrush,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 4, 4, 0), IsHitTestVisible = false
            };
            updateIconHost.Children.Add(headerUpdateDot);
            headerUpdateButton = new Button
            {
                Width = 30, Height = 30, Padding = new Thickness(0),
                CornerRadius = new CornerRadius(15), BorderThickness = new Thickness(0),
                Background = updateHeaderBgBrush, UseSystemFocusVisuals = false,
                Content = updateIconHost,
                Visibility = Visibility.Collapsed
            };
            headerUpdateButton.Resources.SetResource("ButtonBackgroundPointerOver", updateHeaderHoverBrush);
            headerUpdateButton.Resources.SetResource("ButtonBackgroundPressed", updateHeaderPressedBrush);
            headerUpdateButton.Click += (_, __) =>
            {
                if (updateService == null) return;
                PopSpringElement(headerUpdateButton);
                expandAboutSection?.Invoke();
                DispatcherQueue.TryEnqueue(() =>
                {
                    try { settingsScroll?.ChangeView(null, settingsScroll.ScrollableHeight + 360, null, false); } catch { }
                });
                if (updateService.GetSnapshot().CanStartUpdate)
                    _ = updateService.StartUpdateAsync();
            };
            ToolTipService.SetToolTip(headerUpdateButton, "发现新版本，点击立即更新");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(headerUpdateButton, "立即更新");
            autoAppearanceButton = CreateHeaderIconButton("\uE7F4", "自适应：跟随系统日间/夜间", () => ChooseAppearance(autoAppearanceButton, AppearanceMode.Automatic));
            dayAppearanceButton = CreateHeaderIconButton("\uE706", "日间模式", () => ChooseAppearance(dayAppearanceButton, AppearanceMode.Day));
            nightAppearanceButton = CreateHeaderIconButton("\uE708", "夜间模式", () => ChooseAppearance(nightAppearanceButton, AppearanceMode.Night));
            var closeBtn = CreateHeaderIconButton("\uE711", "关闭设置", () => CloseSettings());
            right.Children.Add(headerUpdateButton); right.Children.Add(autoAppearanceButton); right.Children.Add(dayAppearanceButton); right.Children.Add(nightAppearanceButton); right.Children.Add(closeBtn);
            header.Children.Add(right);
            // Non-modal VSync header drag: avoids Win32 SC_MOVE modal loop so shared UI-thread
            // MainWindow 2D/3D effects keep rendering smoothly while dragging SettingsWindow.
            bool headerDragging = false;
            bool headerDragMoved = false;
            ScreenPoint headerDragStart = default;
            PointInt32 headerWindowStart = default, headerLastPos = default;
            RectInt32 headerDragArea = default;
            RectInt32 headerDragOuter = default;
            int headerDragWinWidth = 344;
            EventHandler<object>? headerDragTick = null;
            void StopHeaderDrag(bool fromRenderTick = false, bool sampleFinalPosition = false)
            {
                if (!headerDragging) return;
                headerDragging = false;
                if (headerDragTick != null) CompositionTarget.Rendering -= headerDragTick;
                // A press and release can both land between Rendering callbacks.
                if (sampleFinalPosition && !windowClosed && GetCursorPos(out var finalPoint))
                    MoveHeaderToCursor(finalPoint);
                headerDragMoved = false;
                // The VSync callback can observe mouse-up before PointerReleased arrives.
                // Releasing capture or invoking UI-mutating drag listeners synchronously while
                // WinUI is rendering can trigger CXcpDispatcher::CheckReentrancy fail-fast.
                if (fromRenderTick && !windowClosed)
                {
                    try
                    {
                        DispatcherQueue.TryEnqueue(() =>
                        {
                            if (!headerDragging)
                                AuxiliaryDragStateChanged?.Invoke(AuxiliaryDragSource.SettingsHeader, false, IntPtr.Zero);
                            if (windowClosed || headerDragging) return;
                            try { header.ReleasePointerCaptures(); }
                            catch (Exception error) when (FeatureFaultBoundary.IsRecoverable(error))
                            { App.RecordFailure(error); }
                        });
                    }
                    catch
                    {
                        AuxiliaryDragStateChanged?.Invoke(AuxiliaryDragSource.SettingsHeader, false, IntPtr.Zero);
                    }
                    return;
                }
                AuxiliaryDragStateChanged?.Invoke(AuxiliaryDragSource.SettingsHeader, false, IntPtr.Zero);
                if (!windowClosed)
                    try
                    {
                        DispatcherQueue.TryEnqueue(() =>
                        {
                            if (windowClosed || headerDragging) return;
                            try { header.ReleasePointerCaptures(); }
                            catch (Exception error) when (FeatureFaultBoundary.IsRecoverable(error))
                            { App.RecordFailure(error); }
                        });
                    }
                    catch { }
            }
            void MoveHeaderToCursor(ScreenPoint pt)
            {
                int dx = pt.X - headerDragStart.X;
                int dy = pt.Y - headerDragStart.Y;
                if (!headerDragMoved)
                {
                    if (Math.Abs(dx) < 4 && Math.Abs(dy) < 4) return;
                    headerDragMoved = true;
                }
                // Include the taskbar so crossing it does not trigger a WinRT monitor query on each tick.
                if (headerDragOuter.Width <= 0 || pt.X < headerDragOuter.X || pt.X >= headerDragOuter.X + headerDragOuter.Width ||
                    pt.Y < headerDragOuter.Y || pt.Y >= headerDragOuter.Y + headerDragOuter.Height)
                {
                    var da = DisplayArea.GetFromPoint(new PointInt32(pt.X, pt.Y), DisplayAreaFallback.Nearest);
                    headerDragArea = da.WorkArea;
                    headerDragOuter = da.OuterBounds;
                    headerDragWinWidth = Math.Max(120, native.Size.Width);
                }
                int minX = headerDragArea.X - headerDragWinWidth + 80;
                int maxX = headerDragArea.X + headerDragArea.Width - 80;
                int maxY = headerDragArea.Y + headerDragArea.Height - 48;
                int nx = Math.Clamp(headerWindowStart.X + dx, minX, Math.Max(minX, maxX));
                int ny = Math.Clamp(headerWindowStart.Y + dy, headerDragArea.Y, Math.Max(headerDragArea.Y, maxY));
                if (nx != headerLastPos.X || ny != headerLastPos.Y)
                {
                    headerLastPos = new PointInt32(nx, ny);
                    SetWindowPos(hwnd, IntPtr.Zero, nx, ny, 0, 0, 0x0015 /* SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE */);
                }
            }
            headerDragTick = (_, __) =>
            {
                if (windowClosed || !headerDragging) { StopHeaderDrag(fromRenderTick: true); return; }
                if (!MainWindow.IsPrimaryMouseButtonDown())
                {
                    StopHeaderDrag(fromRenderTick: true, sampleFinalPosition: true);
                    return;
                }
                if (GetCursorPos(out var pt)) MoveHeaderToCursor(pt);
            };
            header.PointerPressed += (_, e) =>
            {
                if (windowClosed || !e.GetCurrentPoint(header).Properties.IsLeftButtonPressed) return;
                for (var src = e.OriginalSource as DependencyObject; src != null && src != header; src = VisualTreeHelper.GetParent(src))
                    if (src is Button) return;
                if (!GetCursorPos(out headerDragStart)) return;
                headerWindowStart = headerLastPos = native.Position;
                headerDragWinWidth = Math.Max(120, native.Size.Width);
                var da = DisplayArea.GetFromPoint(new PointInt32(headerDragStart.X, headerDragStart.Y), DisplayAreaFallback.Nearest);
                headerDragArea = da.WorkArea;
                headerDragOuter = da.OuterBounds;
                headerDragMoved = false;
                try { header.CapturePointer(e.Pointer); } catch { }
                if (!headerDragging)
                {
                    headerDragging = true;
                    AuxiliaryDragStateChanged?.Invoke(AuxiliaryDragSource.SettingsHeader, true, hwnd);
                    CompositionTarget.Rendering += headerDragTick;
                }
                e.Handled = true;
            };
            header.PointerReleased += (_, __) => StopHeaderDrag(sampleFinalPosition: true);
            header.PointerCanceled += (_, __) => StopHeaderDrag();
            header.PointerCaptureLost += (_, __) =>
            {
                if (headerDragging && !MainWindow.IsPrimaryMouseButtonDown()) StopHeaderDrag(sampleFinalPosition: true);
            };
            Activated += (_, a) => { if (a.WindowActivationState == WindowActivationState.Deactivated) StopHeaderDrag(); };
            HiddenForReuse += () => StopHeaderDrag();
            Closed += (_, __) => StopHeaderDrag();

            toolbar = new Border { Child = header, BorderBrush = dividerBrush };
            Canvas.SetZIndex(toolbar, 2);
            Grid.SetRow(toolbar, 0); root.Children.Add(toolbar);
        }


        void BindTitleTransition()
        {
            titleCompactProgress = titleCompactTarget = TitleCompactTarget();
            titleCompactVelocity = 0;
            ApplyTitleProgress(titleCompactProgress);
            settingsScroll.ViewChanged += (_, __) => UpdateTitleSpringTarget();
            settingsScroll.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (windowClosed) return;
                titleCompactProgress = titleCompactTarget = TitleCompactTarget();
                titleCompactVelocity = 0;
                ApplyTitleProgress(titleCompactProgress);
            });
        }

        double TitleCompactTarget() => settingsScroll == null ? 0 : Math.Clamp(settingsScroll.VerticalOffset / 56d, 0, 1);

        void UpdateTitleSpringTarget()
        {
            if (windowClosed) return;
            double next = TitleCompactTarget();
            titleCompactTarget = next;
            if (!animationSettings.AnimationsEnabled)
            {
                CompositionTarget.Rendering -= AnimateTitleSpring;
                titleSpringRunning = false;
                titleCompactProgress = next;
                titleCompactVelocity = 0;
                ApplyTitleProgress(next);
                return;
            }
            StartTitleSpring();
        }

        void StartTitleSpring()
        {
            if (windowClosed || titleSpringRunning) return;
            titleSpringRunning = true;
            titleSpringLastTick = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += AnimateTitleSpring;
        }

        void AnimateTitleSpring(object? sender, object args)
        {
            if (windowClosed)
            {
                CompositionTarget.Rendering -= AnimateTitleSpring;
                titleSpringRunning = false;
                return;
            }
            long now = Stopwatch.GetTimestamp();
            double dt = (now - titleSpringLastTick) / (double)Stopwatch.Frequency;
            titleSpringLastTick = now;
            dt = Math.Clamp(dt, .001, .032);
            int steps = Math.Max(1, (int)Math.Ceiling(dt / .008));
            double step = dt / steps;
            const double stiffness = 240;
            const double damping = 18;
            for (int i = 0; i < steps; i++)
            {
                double acceleration = stiffness * (titleCompactTarget - titleCompactProgress) - damping * titleCompactVelocity;
                titleCompactVelocity += acceleration * step;
                titleCompactProgress += titleCompactVelocity * step;
            }
            if (Math.Abs(titleCompactTarget - titleCompactProgress) < .001 && Math.Abs(titleCompactVelocity) < .01)
            {
                titleCompactProgress = titleCompactTarget;
                titleCompactVelocity = 0;
                ApplyTitleProgress(titleCompactProgress);
                CompositionTarget.Rendering -= AnimateTitleSpring;
                titleSpringRunning = false;
                return;
            }
            ApplyTitleProgress(titleCompactProgress);
        }

        void ApplyTitleProgress(double progress)
        {
            // Both ends settle with the same gentle bounce: the expanded end dips
            // down, the compact end lifts slightly. Cap the size overshoot so the
            // text never balloons or looks like it is being squashed.
            double display = Math.Clamp(progress, -.12, 1.10);
            double scaleProgress = Math.Clamp(progress, -.03, 1.04);
            var visual = compactTitleVisual ??= Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(compactTitle);
            float scale = (float)(1 - scaleProgress / 3);
            visual.Scale = new System.Numerics.Vector3(scale, scale, 1);
            visual.Properties.InsertVector3("Translation", new System.Numerics.Vector3(0, (float)(40 * (1 - display)), 0));
        }

        void UpdateScrollChrome()
        {
            compactTitle.Opacity = 1;
            UpdateHeaderTransition();
            if (backToTop == null) return;
            // Any scroll reveals the arrow at full size; the bounce comes from the
            // animation, not from tracking the scroll offset.
            double target = settingsScroll.VerticalOffset > 4 ? 1 : 0;
            if (!animationSettings.AnimationsEnabled)
            {
                footerChromeProgress = footerChromeStart = footerChromeTarget = target;
                ApplyFooterChrome(target);
                return;
            }
            if (target == footerChromeTarget) return;
            footerChromeStart = footerChromeProgress;
            footerChromeTarget = target;
            footerChromeClock.Restart();
            if (!animatingFooterChrome) { animatingFooterChrome = true; CompositionTarget.Rendering += AnimateFooterChrome; }
            AnimateFooterChrome(null, null!);
        }

        static double EaseOutBack(double t)
        {
            const double c1 = 1.70158, c3 = c1 + 1;
            double u = t - 1;
            return 1 + c3 * u * u * u + c1 * u * u;
        }

        void AnimateFooterChrome(object? sender, object args)
        {
            if (windowClosed)
            {
                CompositionTarget.Rendering -= AnimateFooterChrome;
                footerChromeClock.Stop();
                animatingFooterChrome = false;
                return;
            }
            double position = Math.Clamp(footerChromeClock.Elapsed.TotalMilliseconds / 300, 0, 1);
            double eased = EaseOutBack(position);
            footerChromeProgress = footerChromeStart + (footerChromeTarget - footerChromeStart) * eased;
            ApplyFooterChrome(footerChromeProgress);
            if (position >= 1)
            {
                footerChromeProgress = footerChromeTarget;
                ApplyFooterChrome(footerChromeProgress);
                CompositionTarget.Rendering -= AnimateFooterChrome;
                footerChromeClock.Stop();
                animatingFooterChrome = false;
            }
        }

        void ApplyFooterChrome(double value)
        {
            if (backToTop == null || footerCancel == null) return;
            double visible = Math.Clamp(value, 0, 1);
            double rightMargin = Math.Max(0, 46 * value);
            if (Math.Abs(rightMargin - lastFooterCancelMargin) >= 0.25)
            {
                lastFooterCancelMargin = rightMargin;
                footerCancel.Margin = new Thickness(0, 0, rightMargin, 0);
            }
            footerArrowScale.ScaleX = footerArrowScale.ScaleY = Math.Max(0, value);
            backToTop.Opacity = visible;
            bool on = visible > 0;
            backToTop.IsEnabled = on;
            backToTop.IsHitTestVisible = on;
            backToTop.IsTabStop = on;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(backToTop,
                on ? Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Content : Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        }

        void UpdateHeaderTransition()
        {
            double progress = Math.Clamp((settingsScroll?.VerticalOffset ?? 0) / 24, 0, 1);
            headerFadeLayer.Opacity = progress;
            headerBackgroundBrush.Opacity = progress;
        }

        Button CreateHeaderIconButton(string glyph, string tooltip, Action onClick)
        {
            var btn = new Button
            {
                Width = 30, Height = 30,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(15),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                UseSystemFocusVisuals = false,
                Content = new FontIcon { Glyph = glyph, FontSize = 16, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Foreground = subInkBrush }
            };
            btn.Click += (_, __) => onClick();
            ToolTipService.SetToolTip(btn, tooltip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn, tooltip);
            return btn;
        }

        void PopSpringElement(FrameworkElement? element)
        {
            if (element == null || windowClosed || !animationSettings.AnimationsEnabled) return;
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(element);
            visual.CenterPoint = new System.Numerics.Vector3((float)element.ActualWidth / 2, (float)element.ActualHeight / 2, 0);
            var spring = visual.Compositor.CreateSpringVector3Animation();
            spring.DampingRatio = .32f;
            spring.Period = TimeSpan.FromMilliseconds(220);
            spring.InitialValue = new System.Numerics.Vector3(1.18f, 1.18f, 1);
            spring.FinalValue = new System.Numerics.Vector3(1, 1, 1);
            visual.StartAnimation("Scale", spring);
        }

        void PopSoftPill(FrameworkElement? element)
        {
            if (element == null || windowClosed || !animationSettings.AnimationsEnabled) return;
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(element);
            visual.CenterPoint = new System.Numerics.Vector3((float)element.ActualWidth / 2, (float)element.ActualHeight / 2, 0);
            var spring = visual.Compositor.CreateSpringVector3Animation();
            spring.DampingRatio = .62f;
            spring.Period = TimeSpan.FromMilliseconds(130);
            spring.InitialValue = new System.Numerics.Vector3(1.06f, 1.06f, 1);
            spring.FinalValue = new System.Numerics.Vector3(1, 1, 1);
            visual.StartAnimation("Scale", spring);
        }


        void BuildFooter()
        {
            var footer = new Border
            {
                Background = footerBackgroundBrush,
                BorderBrush = dividerBrush,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(16, 10, 16, 16)
            };
            footerBar = footer;
            var panel = new StackPanel { Spacing = 8 };
            panel.Children.Add(error);

            var actions = new Grid { ColumnSpacing = 10 };
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var save = new Button
            {
                Content = "保存",
                FontSize = 13.5, Padding = new Thickness(12, 0, 12, 0),
                Height = 36, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(0),
                Background = footerSaveBgBrush, Foreground = footerSaveFgBrush,
                FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            save.Resources.SetResource("ButtonBackgroundPointerOver", footerSaveHoverBrush);
            save.Resources.SetResource("ButtonBackgroundPressed", footerSavePressedBrush);
            save.Resources.SetResource("ButtonForegroundPointerOver", footerSaveFgBrush);
            save.Resources.SetResource("ButtonForegroundPressed", footerSaveFgBrush);
            footerSave = save;
            save.Click += Save;
            Grid.SetColumn(save, 0); actions.Children.Add(save);

            var cancel = new Button
            {
                Content = "取消", FontSize = 13.5, Padding = new Thickness(12, 0, 12, 0),
                Height = 36, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(0),
                Background = footerActionBrush, Foreground = inkBrush,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            cancel.Resources.SetResource("ButtonBackgroundPointerOver", selectionBackgroundBrush);
            cancel.Resources.SetResource("ButtonBackgroundPressed", selectionBackgroundBrush);
            cancel.Resources.SetResource("ButtonForegroundPointerOver", inkBrush);
            cancel.Resources.SetResource("ButtonForegroundPressed", inkBrush);
            footerCancel = cancel;
            cancel.Click += (_, __) => CloseSettings();
            Grid.SetColumn(cancel, 1); actions.Children.Add(cancel);

            backToTop = CreateHeaderIconButton("\uE74A", "回到顶部", () => settingsScroll.ChangeView(null, 0, null, false));
            backToTop.Width = backToTop.Height = 36; backToTop.CornerRadius = new CornerRadius(18);
            backToTop.VerticalAlignment = VerticalAlignment.Center;
            backToTop.HorizontalAlignment = HorizontalAlignment.Right;
            backToTop.RenderTransformOrigin = new Windows.Foundation.Point(1, .5);
            backToTop.RenderTransform = footerArrowScale;
            backToTop.BorderThickness = new Thickness(0);
            backToTop.Background = footerActionBrush;
            backToTop.Resources.SetResource("ButtonBackgroundPointerOver", selectionBackgroundBrush);
            backToTop.Resources.SetResource("ButtonBackgroundPressed", selectionBackgroundBrush);
            backToTop.Opacity = 0; backToTop.IsEnabled = false; backToTop.IsHitTestVisible = false; backToTop.IsTabStop = false;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(backToTop, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            Grid.SetColumn(backToTop, 1); actions.Children.Add(backToTop);
            panel.Children.Add(actions);
            footer.Child = panel;
            footerFade.StartPoint = new Windows.Foundation.Point(0, 0); footerFade.EndPoint = new Windows.Foundation.Point(0, 1);
            footerFade.GradientStops.Add(new GradientStop { Offset = 0 }); footerFade.GradientStops.Add(new GradientStop { Offset = 1 });
            var fade = new Border { Height = 12, VerticalAlignment = VerticalAlignment.Bottom, Background = footerFade, IsHitTestVisible = false };
            Grid.SetRow(fade, 1); root.Children.Add(fade);
            Grid.SetRow(footer, 2); root.Children.Add(footer);
        }


    }
}
