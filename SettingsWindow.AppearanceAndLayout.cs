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
        void BuildPetSelector()
        {
            string[] ids = { "cow-cat", "panda", "polar-bear", "none" };
            if (Array.IndexOf(ids, petId) < 0)
            {
                petId = petId == "cat" || petId == "samoyed" || petId == "corgi" || petId == "red-panda" ? "cow-cat" : "polar-bear";
            }
            int count = ids.Length, repeats = 7, visibleRows = 3;
            double rowHeight = 64, viewportHeight = rowHeight * visibleRows;
            double padding = (viewportHeight - rowHeight) / 2;
            double IconShift(string id) => id == "polar-bear" ? -3 : 0;

            var petBtn = new Button
            {
                Padding = new Thickness(6, 4, 6, 4),
                CornerRadius = new CornerRadius(14),
                Background = inputBackgroundBrush,
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center
            };
            petBtn.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
            petBtn.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
            var petStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            var petThumbShift = new CompositeTransform { TranslateX = IconShift(petId) };
            petThumb = new Image
            {
                Width = 36, Height = 36, Source = petId == "none" ? null : PetImage(petId),
                Visibility = petId == "none" ? Visibility.Collapsed : Visibility.Visible,
                RenderTransform = petThumbShift, RenderTransformOrigin = new Windows.Foundation.Point(.5, .5)
            };
            UIElement CreateNoPetIcon(double size)
            {
                var box = new Grid { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                box.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = size * 0.62, Height = size * 0.62, Stroke = subInkBrush, StrokeThickness = 1.7 });
                box.Children.Add(new Microsoft.UI.Xaml.Shapes.Line { X1 = size * 0.28, Y1 = size * 0.72, X2 = size * 0.72, Y2 = size * 0.28, Stroke = subInkBrush, StrokeThickness = 1.7, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
                return box;
            }
            var petNoneText = new Border
            {
                Width = 36, Height = 36, Child = CreateNoPetIcon(32),
                Visibility = petId == "none" ? Visibility.Visible : Visibility.Collapsed
            };
            var petArrow = CreateChevron(90);
            petArrow.Width = petArrow.Height = 16;
            petStack.Children.Add(petThumb); petStack.Children.Add(petNoneText); petStack.Children.Add(petArrow);
            petBtn.Content = petStack;

            const double petIconRestScale = 1, petIconSelectedScale = SelectedIconScale;
            var petImages = new Dictionary<string, BitmapImage>();
            foreach (string id in ids) if (id != "none") petImages[id] = PetImage(id);

            var wheelRowsTransform = new TranslateTransform();
            var wheelRows = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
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
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(wheelViewer, "桌面宠物选择");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(wheelViewer, "PetWheel");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(wheelViewer, "上下滚动选择宠物，点击宠物或设置页空白处完成选择");
            Action<int>? finishRow = null;
            for (int index = 0; index < count * repeats; index++)
            {
                int wheelIndex = index;
                string id = ids[index % count];
                var iconScale = new CompositeTransform
                {
                    ScaleX = 1, ScaleY = 1,
                    TranslateX = IconShift(id)
                };
                UIElement rowVisual = id == "none"
                    ? new Border
                    {
                        Width = 38, Height = 44, Child = CreateNoPetIcon(34),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        RenderTransform = iconScale,
                        RenderTransformOrigin = new Windows.Foundation.Point(.5, .5)
                    }
                    : new Image
                    {
                        Source = petImages[id], Width = 38, Height = 44,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        RenderTransform = iconScale,
                        RenderTransformOrigin = new Windows.Foundation.Point(.5, .5)
                    };
                var row = new Border { Height = rowHeight, Child = rowVisual, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Opacity = 0 };
                row.Tapped += (_, __) => finishRow?.Invoke(wheelIndex);
                rowBorders.Add(row); wheelRows.Children.Add(row);
                rowScales.Add(iconScale);
            }
            wheelRows.Children.Add(new Border { Height = padding });

            bool wheelOpen = false, wheelSpringing = false;
            double wheelSpringPos = count * 3, wheelSpringVel = 0, wheelSpringGoal = count * 3;
            long wheelSpringLast = 0;
            int previousFirst = 0, previousLast = -1, petWheelDelta = 0;
            var wheelHost = new Grid
            {
                Height = viewportHeight,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent)
            };
            var selection = new Border
            {
                Height = rowHeight, VerticalAlignment = VerticalAlignment.Center,
                CornerRadius = new CornerRadius(18), IsHitTestVisible = false
            };
            string? pendingPetPreview = null;
            var petPreviewTimer = DispatcherQueue.CreateTimer();
            petPreviewTimer.Interval = TimeSpan.FromMilliseconds(95);
            petPreviewTimer.IsRepeating = false;

            wheelHost.Children.Add(selection);
            wheelHost.Children.Add(wheelViewer);
            wheelHost.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, args) =>
            {
                var props = args.GetCurrentPoint(wheelViewer).Properties;
                if (props.IsHorizontalMouseWheel || props.MouseWheelDelta == 0) return;
                petWheelDelta += props.MouseWheelDelta;
                int steps = petWheelDelta / 120;
                petWheelDelta %= 120;
                if (steps != 0) StepWheel(-steps);
                args.Handled = true;
            }), true);
            void FlushPetPreview()
            {
                petPreviewTimer.Stop();
                if (windowClosed || pendingPetPreview == null) return;
                string id = pendingPetPreview;
                pendingPetPreview = null;
                SyncCompactCardWithoutPetState();
                bridge.PreviewPet(id);
            }
            petPreviewTimer.Tick += (_, __) => FlushPetPreview();
            HiddenForReuse += () => { petPreviewTimer.Stop(); pendingPetPreview = null; };
            Closed += (_, __) => petPreviewTimer.Stop();

            void ApplyPet(string id, bool immediate = false)
            {
                if (id != petId)
                {
                    petId = id;
                    bool isNone = id == "none";
                    petThumb.Visibility = isNone ? Visibility.Collapsed : Visibility.Visible;
                    petNoneText.Visibility = isNone ? Visibility.Visible : Visibility.Collapsed;
                    if (!isNone) petThumb.Source = petImages[id];
                    UpdateAppearanceSummary(markDirty: true);
                    syncIdleEmptyWarning?.Invoke();
                    petThumbShift.TranslateX = IconShift(id);
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(petBtn, "当前：" + PetName(id));
                    pendingPetPreview = id;
                }
                if (immediate) FlushPetPreview();
                else if (pendingPetPreview != null) petPreviewTimer.Start();
            }
            void UpdateWheelSelection(bool applySelection = true, bool immediate = false)
            {
                double position = wheelSpringPos;
                wheelRowsTransform.Y = -position * rowHeight;
                int index = Math.Clamp((int)Math.Round(position), 0, count * repeats - 1);
                if (applySelection && wheelOpen) ApplyPet(ids[index % count], immediate);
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
                        petIconRestScale + (petIconSelectedScale - petIconRestScale) * eased;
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
                    UpdateWheelSelection(applySelection: true, immediate: true);
                    return;
                }
                UpdateWheelSelection();
            }

            var panel = new StackPanel { Width = 108 };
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

            var petMenu = new Flyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Left };
            var menuSurface = new Border
            {
                CornerRadius = new CornerRadius(18), Padding = new Thickness(5),
                Child = flyoutRoot
            };
            petMenu.Content = menuSurface;
            var menuStyle = new Style(typeof(FlyoutPresenter));
            menuStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
            menuStyle.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(18)));
            menuStyle.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Microsoft.UI.Colors.Transparent)));
            menuStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
            petMenu.FlyoutPresenterStyle = menuStyle;
            finishRow = wheelIndex =>
            {
                ApplyPet(ids[wheelIndex % count], immediate: true);
                petMenu.Hide();
            };

            bool petKeyboardOpen = false;
            petMenu.Opening += (_, __) =>
            {
                wheelOpen = false;
                petKeyboardOpen = petBtn.FocusState == FocusState.Keyboard;
                panel.RequestedTheme = root.ActualTheme;
                bool dark = root.ActualTheme == ElementTheme.Dark;
                menuSurface.Background = new SolidColorBrush(WheelSurfaceColor(dark));
                selection.Background = WheelSelectionBrush(dark);
            };
            petMenu.Closing += (_, __) =>
            {
                wheelOpen = false; petWheelDelta = 0;
                FlushPetPreview();
                if (wheelSpringing)
                {
                    wheelSpringing = false;
                    CompositionTarget.Rendering -= AnimateWheelSpring;
                }
            };
            petMenu.Opened += (_, __) =>
            {
                wheelOpen = true;
                PositionWheel(count * 3 + Math.Max(0, Array.IndexOf(ids, petId)));
                focusSink.Focus(petKeyboardOpen ? FocusState.Keyboard : FocusState.Pointer);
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
                    petMenu.Hide();
                    args.Handled = true;
                }
            };
            void ShowPetMenu()
            {
                if (windowClosed || petBtn.XamlRoot == null) return;
                // Prefer a vertically centered flyout to the left of the selector;
                // if that would cross the fixed footer, align its bottom instead.
                double popupHeight = viewportHeight + menuSurface.Padding.Top + menuSurface.Padding.Bottom;
                double anchorCenter = 0, footerTop = root.ActualHeight;
                try
                {
                    var origin = petBtn.TransformToVisual(root).TransformPoint(default);
                    anchorCenter = origin.Y + petBtn.ActualHeight / 2;
                    if (footerBar != null)
                        footerTop = footerBar.TransformToVisual(root).TransformPoint(default).Y;
                }
                catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex))
                {
                }
                bool centeredFits = anchorCenter + popupHeight / 2 <= footerTop - 4;
                petMenu.Placement = centeredFits
                    ? Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Left
                    : Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.LeftEdgeAlignedBottom;
                petMenu.ShowAt(petBtn);
            }
            HiddenForReuse += () =>
            {
                wheelOpen = false;
                if (wheelSpringing)
                {
                    wheelSpringing = false;
                    CompositionTarget.Rendering -= AnimateWheelSpring;
                }
                try { if (petMenu.IsOpen) petMenu.Hide(); } catch { }
            };
            Closed += (_, __) =>
            {
                wheelOpen = false;
                if (wheelSpringing)
                {
                    wheelSpringing = false;
                    CompositionTarget.Rendering -= AnimateWheelSpring;
                }
                try { if (petMenu.IsOpen) petMenu.Hide(); } catch { }
            };
            petBtn.Click += (_, __) => { if (petMenu.IsOpen) petMenu.Hide(); else ShowPetMenu(); };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(petBtn, "桌面宠物");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(petBtn, "PetSelector");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(petBtn, "当前：" + PetName(petId));
            petSelector = petBtn;
        }

    }
}
