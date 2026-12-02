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
        FrameworkElement CreateScaleRuler()
        {
            var header = new Grid();
            scaleLabel = new TextBlock { Text = "挂件大小", FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.Normal, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center };
            var transparentScale = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            scaleReadout = new TextBox
            {
                TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch, Height = 26, MinHeight = 0, MinWidth = 0,
                Padding = new Thickness(4, 1, 4, 1), BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(13), Background = transparentScale,
                FontSize = 12.5, FontFamily = AppTypography.Numeric, FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                Foreground = inkBrush, SelectionHighlightColor = accentBlue, SelectionHighlightColorWhenNotFocused = accentBlue,
                IsSpellCheckEnabled = false, IsTextScaleFactorEnabled = false, UseSystemFocusVisuals = false
            };
            scaleReadout.Resources.SetResource("TextControlBackground", transparentScale);
            scaleReadout.Resources.SetResource("TextControlBackgroundPointerOver", timeHoverBrush);
            scaleReadout.Resources.SetResource("TextControlBackgroundFocused", selectionBackgroundBrush);
            scaleReadout.Resources.SetResource("TextControlBorderBrush", transparentScale);
            scaleReadout.Resources.SetResource("TextControlBorderBrushPointerOver", transparentScale);
            scaleReadout.Resources.SetResource("TextControlBorderBrushFocused", accentBlue);
            scaleReadout.Resources.SetResource("TextControlBorderThemeThickness", new Thickness(0));
            scaleReadout.Resources.SetResource("TextControlBorderThemeThicknessFocused", new Thickness(1.25));
            scaleReadout.Loaded += (_, __) => HideTextBoxClearButton(scaleReadout);
            scaleReadout.Resources.SetResource("TextControlForeground", inkBrush);
            scaleReadout.Resources.SetResource("TextControlForegroundPointerOver", inkBrush);
            scaleReadout.Resources.SetResource("TextControlForegroundFocused", inkBrush);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(scaleReadout, "挂件大小倍数");
            void CommitScaleInput()
            {
                editingScaleReadout = false;
                string raw = (scaleReadout.Text ?? "").Trim().Replace("×", "").Replace("x", "").Replace("X", "").Trim();
                if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed) && double.IsFinite(parsed))
                {
                    double clamped = Math.Clamp(parsed, .5, 1.5);
                    double snapped = Math.Round(clamped * 50.0) / 50.0;
                    scale.Value = snapped;
                }
                scaleReadout.Text = scale.Value.ToString("0.0#", CultureInfo.InvariantCulture) + "×";
            }
            scaleReadout.GotFocus += (_, __) =>
            {
                editingScaleReadout = true;
                scaleReadout.Text = scale.Value.ToString("0.0#", CultureInfo.InvariantCulture);
                scaleReadout.SelectAll();
            };
            scaleReadout.LostFocus += (_, __) => CommitScaleInput();
            scaleReadout.KeyDown += (_, e) =>
            {
                if (e.Key == Windows.System.VirtualKey.Enter)
                {
                    CommitScaleInput();
                    scale.Focus(FocusState.Programmatic);
                    e.Handled = true;
                }
                else if (e.Key == Windows.System.VirtualKey.Escape)
                {
                    editingScaleReadout = false;
                    scaleReadout.Text = scale.Value.ToString("0.0#", CultureInfo.InvariantCulture) + "×";
                    scale.Focus(FocusState.Programmatic);
                    e.Handled = true;
                }
            };
            header.Children.Add(scaleLabel);
            var band = new Grid { Height = 58 };
            scaleRuler = new Canvas { IsHitTestVisible = false };
            for (int i = 0; i <= 50; i++)
            {
                var tick = new Border
                {
                    Width = 1.25,
                    Height = 20,
                    CornerRadius = new CornerRadius(1),
                    Background = subInkBrush,
                    RenderTransformOrigin = new Windows.Foundation.Point(0.5, 1.0),
                    RenderTransform = new ScaleTransform { ScaleX = 0.72, ScaleY = 0.25 }
                };
                scaleTicks.Add(tick); scaleRuler.Children.Add(tick);
            }
            scaleIndicator = new Border { Width = 2, Height = 24, CornerRadius = new CornerRadius(1), Background = inkBrush, IsHitTestVisible = false };
            scaleRuler.Children.Add(scaleIndicator);
            var badgeCanvas = new Canvas();
            scaleReadoutBadge = new Border
            {
                Width = 58, Height = 26, CornerRadius = new CornerRadius(13),
                Background = inputBackgroundBrush, Child = scaleReadout
            };
            badgeCanvas.Children.Add(scaleReadoutBadge);
            scale = new Slider
            {
                Minimum = .5, Maximum = 1.5, StepFrequency = .02, SmallChange = .02, LargeChange = .5,
                Value = Math.Clamp(current.Scale, .5, 1.5), Height = 34, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 0, 0, 0), Padding = new Thickness(0),
                IsThumbToolTipEnabled = false, UseSystemFocusVisuals = false, Opacity = .001
            };
            // Keep the native keyboard/accessibility range. A separate pointer
            // surface delays edits until tap release or a locked horizontal drag.
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(scale, "桌面布局大小");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(scale, "范围0.5至1.5倍，每格0.02倍；横向拖动或点击刻度调整，左右方向键微调；滚轮和纵向拖动滚动页面。");
            scale.ValueChanged += (_, __) =>
            {
                if (settingScaleFromPointer) return;
                scaleDragValue = null;
                MarkFormDirty();
                UpdateScaleRuler();
                bridge.PreviewScale(scale.Value);
            };
            scaleInput = new Grid
            {
                Height = 30, VerticalAlignment = VerticalAlignment.Top,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                ManipulationMode = ManipulationModes.None
            };
            scaleInput.PointerPressed += OnScalePointerPressed;
            scaleInput.PointerMoved += OnScalePointerMoved;
            scaleInput.PointerReleased += OnScalePointerReleased;
            scaleInput.PointerCanceled += (_, __) => CancelScaleGesture();
            scaleInput.PointerCaptureLost += (_, __) => CancelScaleGesture();
            // No wheel handler here: wheel events bubble to the page ScrollViewer.
            band.Children.Add(scaleRuler); band.Children.Add(scale); band.Children.Add(scaleInput); band.Children.Add(badgeCanvas);
            var body = new StackPanel { Spacing = 6 }; body.Children.Add(header); body.Children.Add(band);
            var frame = new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), CornerRadius = new CornerRadius(8), Padding = new Thickness(0), BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Child = body };
            band.SizeChanged += (_, __) => UpdateScaleRuler();
            UpdateScaleRuler();
            return frame;
        }

        void OnScalePointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (scalePointerId.HasValue || !e.GetCurrentPoint(scaleInput).Properties.IsLeftButtonPressed) return;
            scale.Focus(FocusState.Pointer);
            if (!scaleInput.CapturePointer(e.Pointer)) return;
            scalePointerId = e.Pointer.PointerId;
            scaleGestureStart = e.GetCurrentPoint(windowSurface).Position;
            scaleGestureStartX = e.GetCurrentPoint(scaleInput).Position.X;
            scaleGestureScrollStart = settingsScroll.VerticalOffset;
            scaleGestureDirection = ScaleGestureDirection.Pending;
            scaleGestureMoved = false;
            e.Handled = true;
        }

        void UpdateScaleGesture(Windows.Foundation.Point position)
        {
            double dx = position.X - scaleGestureStart.X, dy = position.Y - scaleGestureStart.Y;
            double ax = Math.Abs(dx), ay = Math.Abs(dy);
            if (Math.Max(ax, ay) >= 8) scaleGestureMoved = true;
            if (scaleGestureDirection == ScaleGestureDirection.Pending && scaleGestureMoved)
            {
                if (ax >= 8 && ax > ay * 1.25)
                {
                    scaleGestureDirection = ScaleGestureDirection.Horizontal;
                    AuxiliaryDragStateChanged?.Invoke(AuxiliaryDragSource.ScaleRuler, true, IntPtr.Zero);
                }
                else if (ay >= 8 && ay > ax * 1.25) scaleGestureDirection = ScaleGestureDirection.Vertical;
            }
            if (scaleGestureDirection == ScaleGestureDirection.Horizontal)
                QueueScaleFromPosition(scaleGestureStartX + dx);
            else if (scaleGestureDirection == ScaleGestureDirection.Vertical)
                settingsScroll.ChangeView(null, scaleGestureScrollStart - dy, null, true);
        }

        void QueueScaleFromPosition(double x)
        {
            pendingScaleX = x;
            if (scalePositionQueued) return;
            scalePositionQueued = true;
            CompositionTarget.Rendering += ApplyPendingScalePosition;
        }

        void ApplyPendingScalePosition(object? sender, object args)
        {
            CompositionTarget.Rendering -= ApplyPendingScalePosition;
            scalePositionQueued = false;
            double? x = pendingScaleX;
            pendingScaleX = null;
            if (windowClosed) return;
            if (x.HasValue) SetScaleFromPosition(x.Value);
        }

        void CancelScaleGesture()
        {
            scalePointerId = null;
            pendingScaleX = null;
            scalePositionQueued = false;
            scaleGestureDirection = ScaleGestureDirection.Pending;
            CompositionTarget.Rendering -= ApplyPendingScalePosition;
            AuxiliaryDragStateChanged?.Invoke(AuxiliaryDragSource.ScaleRuler, false, IntPtr.Zero);
            FinishScaleDrag();
        }

        void FinishScaleDrag()
        {
            if (!scaleDragValue.HasValue) return;
            scaleDragValue = null;
            if (windowClosed) return;
            UpdateScaleRuler();
            bridge.PreviewScale(scale.Value);
        }

        void SetScaleFromPosition(double x)
        {
            double span = scaleInput.ActualWidth - 24;
            if (span <= 0) return;
            double value = scale.Minimum + Math.Clamp((x - 12) / span, 0, 1) * (scale.Maximum - scale.Minimum);
            // Render the latest pointer position continuously; only the stored draft snaps.
            scaleDragValue = value;
            settingScaleFromPointer = true;
            try
            {
                scale.Value = Math.Clamp(Math.Round(value / scale.StepFrequency, MidpointRounding.AwayFromZero) * scale.StepFrequency,
                    scale.Minimum, scale.Maximum);
            }
            finally { settingScaleFromPointer = false; }
            MarkFormDirty();
            UpdateScaleRuler();
            bridge.PreviewScale(value);
        }

        void OnScalePointerMoved(object sender, PointerRoutedEventArgs e)
        {
            if (scalePointerId != e.Pointer.PointerId) return;
            UpdateScaleGesture(e.GetCurrentPoint(windowSurface).Position);
            e.Handled = true;
        }

        void OnScalePointerReleased(object sender, PointerRoutedEventArgs e)
        {
            if (scalePointerId != e.Pointer.PointerId) return;
            UpdateScaleGesture(e.GetCurrentPoint(windowSurface).Position);
            ApplyPendingScalePosition(null, null!);
            if (!scaleGestureMoved) SetScaleFromPosition(e.GetCurrentPoint(scaleInput).Position.X);
            FinishScaleDrag();
            scalePointerId = null;
            scaleGestureDirection = ScaleGestureDirection.Pending;
            AuxiliaryDragStateChanged?.Invoke(AuxiliaryDragSource.ScaleRuler, false, IntPtr.Zero);
            scaleInput.ReleasePointerCapture(e.Pointer);
            e.Handled = true;
        }

        void UpdateScaleRuler()
        {
            if (scale == null || scaleRuler == null) return;
            if (!editingScaleReadout) scaleReadout.Text = scale.Value.ToString("0.0#", CultureInfo.InvariantCulture) + "×"; UpdateAppearanceSummary();
            double width = scaleRuler.ActualWidth;
            if (width <= 24) return;
            bool relayout = Math.Abs(width - lastScaleRulerWidth) > 0.5;
            if (relayout) lastScaleRulerWidth = width;
            double selected = ((scaleDragValue ?? scale.Value) - .5) / .02;
            for (int i = 0; i < scaleTicks.Count; i++)
            {
                bool major = i % 25 == 0, medium = i % 5 == 0;
                double distance = i - selected;
                double proximity = Math.Max(0, 1 - Math.Abs(distance) / 4);
                proximity = proximity * proximity * (3 - 2 * proximity);
                var tick = scaleTicks[i];
                double targetH = Math.Max(major ? 12 : medium ? 7 : 5, 5 + 15 * proximity);
                double targetW = Math.Max(major ? 1.2 : .9, .9 + .35 * proximity);
                if (relayout)
                {
                    tick.Visibility = Visibility.Visible;
                    Canvas.SetLeft(tick, 12 + (width - 24) * i / 50 - 0.625);
                    Canvas.SetTop(tick, 4);
                }
                if (tick.RenderTransform is ScaleTransform st)
                {
                    st.ScaleX = targetW / 1.25;
                    st.ScaleY = targetH / 20.0;
                }
                tick.Opacity = Math.Max(major ? .5 : medium ? .34 : .22, .22 + .38 * proximity);
            }
            double selectedX = 12 + (width - 24) * selected / 50;
            Canvas.SetLeft(scaleIndicator, selectedX - scaleIndicator.Width / 2);
            Canvas.SetTop(scaleIndicator, 0);
            Canvas.SetLeft(scaleReadoutBadge, Math.Clamp(selectedX - 29, 0, Math.Max(0, width - 58)));
            Canvas.SetTop(scaleReadoutBadge, 30);
        }


    }
}
