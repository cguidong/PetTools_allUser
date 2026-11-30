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
                previewPet?.Invoke(id);
            }
            petPreviewTimer.Tick += (_, __) => FlushPetPreview();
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
                    UpdateAppearanceSummary();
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
                catch (ArgumentException)
                {
                }
                bool centeredFits = anchorCenter + popupHeight / 2 <= footerTop - 4;
                petMenu.Placement = centeredFits
                    ? Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Left
                    : Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.LeftEdgeAlignedBottom;
                petMenu.ShowAt(petBtn);
            }
            petBtn.Click += (_, __) => { if (petMenu.IsOpen) petMenu.Hide(); else ShowPetMenu(); };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(petBtn, "桌面宠物");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(petBtn, "PetSelector");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(petBtn, "当前：" + PetName(petId));
            petSelector = petBtn;
        }

        Border BuildIdleTextRow()
        {
            var card = new Border();
            var panel = new StackPanel { Spacing = 0 };
            var header = new Grid { ColumnSpacing = 12 };
            header.ColumnDefinitions.Add(new ColumnDefinition());
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var labels = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            labels.Children.Add(new TextBlock
            {
                Text = "息屏淡隐", FontSize = 14, Foreground = inkBrush, TextWrapping = TextWrapping.Wrap
            });
            var summaryText = new TextBlock { FontSize = 12, Foreground = subInkBrush, TextTrimming = TextTrimming.CharacterEllipsis };
            labels.Children.Add(summaryText);
            Grid.SetColumn(labels, 0); header.Children.Add(labels);

            var dimSwitch = CreateGreenSwitch(idleTextDimEnabled);
            dimSwitch.VerticalAlignment = VerticalAlignment.Center;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(dimSwitch, "启用息屏文字淡隐");
            Grid.SetColumn(dimSwitch, 1); header.Children.Add(dimSwitch);
            panel.Children.Add(header);

            // Compact mode selector ([ 移开淡隐 | 完全隐藏 ]) with GPU sliding thumb + smooth reveal opacity bar
            var idleInnerStack = new StackPanel { Spacing = 0, Padding = new Thickness(12, 9, 12, 9) };
            var modeRow = new Grid { ColumnSpacing = 8 };
            modeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            modeRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            modeRow.Children.Add(new TextBlock
            {
                Text = "显示方式", FontSize = 12, Foreground = subInkBrush,
                VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
            });
            var modeTransparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            var modeCapsule = new Border
            {
                CornerRadius = new CornerRadius(9), Padding = new Thickness(2),
                Background = inputBackgroundBrush, BorderBrush = dividerBrush, BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center
            };
            var modeGrid = new Grid { ColumnSpacing = 2 };
            modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            modeGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var modeThumbSlide = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(200) };
            var modeThumb = new Border
            {
                CornerRadius = new CornerRadius(7),
                Background = restPresetSelectionBrush,
                BorderBrush = restPresetBorderBrush,
                BorderThickness = new Thickness(1),
                HorizontalAlignment = HorizontalAlignment.Left,
                IsHitTestVisible = false
            };
            Grid.SetColumn(modeThumb, 0);
            Grid.SetColumnSpan(modeThumb, 2);
            modeGrid.Children.Add(modeThumb);
            (Button Btn, TextBlock Label) MakeModeItem(string text)
            {
                var lbl = new TextBlock
                {
                    Text = text, FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.Normal,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    IsTextScaleFactorEnabled = false
                };
                var btn = new Button
                {
                    Content = lbl, Padding = new Thickness(9, 3.5, 9, 3.5), MinHeight = 0, MinWidth = 0,
                    Background = modeTransparent, BorderThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(7), HorizontalAlignment = HorizontalAlignment.Stretch
                };
                ApplySegmentHover(btn);
                return (btn, lbl);
            }
            var modeDim = MakeModeItem("移开淡隐");
            var modeHide = MakeModeItem("完全隐藏");
            Grid.SetColumn(modeDim.Btn, 0); modeGrid.Children.Add(modeDim.Btn);
            Grid.SetColumn(modeHide.Btn, 1); modeGrid.Children.Add(modeHide.Btn);
            void SyncModeThumb(bool animate)
            {
                double lw = modeDim.Btn.ActualWidth;
                double rw = modeHide.Btn.ActualWidth;
                if (lw <= 1 || rw <= 1) return;
                if (Math.Abs(lw - rw) > 0.5)
                {
                    double eqW = Math.Ceiling(Math.Max(lw, rw));
                    if (modeDim.Btn.MinWidth < eqW) modeDim.Btn.MinWidth = eqW;
                    if (modeHide.Btn.MinWidth < eqW) modeHide.Btn.MinWidth = eqW;
                }
                modeThumb.Width = hideAllText ? rw : lw;
                modeThumb.TranslationTransition = animate && animationSettings.AnimationsEnabled ? modeThumbSlide : null;
                float tx = hideAllText ? (float)(lw + 2.0) : 0f;
                modeThumb.Translation = new System.Numerics.Vector3(tx, 0f, 0f);
            }
            modeDim.Btn.SizeChanged += (_, __) => SyncModeThumb(animate: false);
            modeHide.Btn.SizeChanged += (_, __) => SyncModeThumb(animate: false);
            modeCapsule.Child = modeGrid;
            Grid.SetColumn(modeCapsule, 1); modeRow.Children.Add(modeCapsule);
            idleInnerStack.Children.Add(modeRow);

            var controlRow = new Grid { ColumnSpacing = 10, Margin = new Thickness(0, 8, 0, 0) };
            controlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            controlRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var controlRevealHost = new Border
            {
                Child = controlRow,
                Visibility = hideAllText ? Visibility.Collapsed : Visibility.Visible,
                Opacity = hideAllText ? 0 : 1,
                IsHitTestVisible = !hideAllText
            };
            var ctrlRevealClip = new RectangleGeometry();
            var ctrlRevealClock = new Stopwatch();
            bool ctrlShown = !hideAllText, ctrlAnimating = false;
            double ctrlH = 0, ctrlFrom = 0, ctrlTarget = 0, ctrlOpFrom = 0;
            void FinishCtrlReveal()
            {
                CompositionTarget.Rendering -= AnimateCtrlReveal;
                ctrlRevealClock.Stop(); ctrlAnimating = false; ctrlH = ctrlTarget;
                controlRevealHost.Height = double.NaN; controlRevealHost.Clip = null;
                controlRevealHost.Visibility = ctrlShown ? Visibility.Visible : Visibility.Collapsed;
                controlRevealHost.Opacity = ctrlShown ? 1 : 0;
                controlRevealHost.IsHitTestVisible = ctrlShown;
            }
            void AnimateCtrlReveal(object? sender, object args)
            {
                double p = animationSettings.AnimationsEnabled ? Math.Clamp(ctrlRevealClock.Elapsed.TotalMilliseconds / 210.0, 0, 1) : 1;
                double eased = p * p * (3.0 - 2.0 * p);
                ctrlH = ctrlFrom + (ctrlTarget - ctrlFrom) * eased;
                controlRevealHost.Height = Math.Max(0, ctrlH);
                controlRevealHost.Opacity = ctrlOpFrom + ((ctrlShown ? 1.0 : 0.0) - ctrlOpFrom) * eased;
                ctrlRevealClip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, idleInnerStack.ActualWidth), Math.Max(0, ctrlH));
                controlRevealHost.Clip = ctrlRevealClip;
                if (p >= 1) FinishCtrlReveal();
            }
            void SetCtrlReveal(bool show)
            {
                if (ctrlShown == show && !ctrlAnimating) return;
                ctrlShown = show;
                ctrlFrom = ctrlAnimating ? ctrlH : (controlRevealHost.Visibility == Visibility.Collapsed ? 0 : controlRevealHost.ActualHeight);
                ctrlOpFrom = controlRevealHost.Visibility == Visibility.Collapsed ? 0 : controlRevealHost.Opacity;
                controlRevealHost.IsHitTestVisible = show;
                if (show)
                {
                    controlRevealHost.Visibility = Visibility.Visible;
                    controlRevealHost.Height = double.NaN;
                    controlRow.Measure(new Windows.Foundation.Size(Math.Max(1, idleInnerStack.ActualWidth), double.PositiveInfinity));
                    ctrlTarget = Math.Max(34.0, controlRow.DesiredSize.Height);
                }
                else
                {
                    ctrlTarget = 0;
                }
                if (!root.IsLoaded || !animationSettings.AnimationsEnabled) { FinishCtrlReveal(); return; }
                controlRevealHost.Visibility = Visibility.Visible;
                ctrlRevealClock.Restart();
                if (!ctrlAnimating) { ctrlAnimating = true; CompositionTarget.Rendering += AnimateCtrlReveal; }
                AnimateCtrlReveal(null, null!);
            }
            Closed += (_, __) => { CompositionTarget.Rendering -= AnimateCtrlReveal; ctrlRevealClock.Stop(); };

            var pillTrack = new Grid
            {
                Height = 26, CornerRadius = new CornerRadius(13),
                Background = inputBackgroundBrush,
                BorderBrush = restPresetBorderBrush,
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center
            };
            var fillBar = new Border
            {
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Stretch,
                CornerRadius = new CornerRadius(12),
                Background = timeHoverBrush,
                IsHitTestVisible = false
            };
            var pillClip = new RectangleGeometry();
            pillTrack.Clip = pillClip;
            var iconOverlay = new Grid { Padding = new Thickness(9, 0, 9, 0), IsHitTestVisible = false };
            iconOverlay.Children.Add(new FontIcon
            {
                Glyph = "\uE708", FontSize = 11, Foreground = inkBrush, Opacity = 0.55,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Center
            });
            iconOverlay.Children.Add(new FontIcon
            {
                Glyph = "\uE706", FontSize = 11, Foreground = inkBrush, Opacity = 0.55,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
            });
            pillTrack.Children.Add(fillBar);
            pillTrack.Children.Add(iconOverlay);

            var transparentBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            bool editingReadout = false;
            var readoutBox = new TextBox
            {
                TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch, Height = 26, MinHeight = 0, MinWidth = 0,
                Padding = new Thickness(4, 1, 4, 1), BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(13), Background = transparentBrush,
                FontSize = 12, FontFamily = AppTypography.Numeric, FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                Foreground = inkBrush, SelectionHighlightColor = accentBlue, SelectionHighlightColorWhenNotFocused = accentBlue,
                IsSpellCheckEnabled = false, IsTextScaleFactorEnabled = false, UseSystemFocusVisuals = false
            };
            readoutBox.Resources.SetResource("TextControlBackground", transparentBrush);
            readoutBox.Resources.SetResource("TextControlBackgroundPointerOver", timeHoverBrush);
            readoutBox.Resources.SetResource("TextControlBackgroundFocused", selectionBackgroundBrush);
            readoutBox.Resources.SetResource("TextControlBorderBrush", transparentBrush);
            readoutBox.Resources.SetResource("TextControlBorderBrushPointerOver", transparentBrush);
            readoutBox.Resources.SetResource("TextControlBorderBrushFocused", accentBlue);
            readoutBox.Resources.SetResource("TextControlBorderThemeThickness", new Thickness(0));
            readoutBox.Resources.SetResource("TextControlBorderThemeThicknessFocused", new Thickness(1.25));
            readoutBox.Resources.SetResource("TextControlForeground", inkBrush);
            readoutBox.Resources.SetResource("TextControlForegroundPointerOver", inkBrush);
            readoutBox.Resources.SetResource("TextControlForegroundFocused", inkBrush);
            readoutBox.Loaded += (_, __) => HideTextBoxClearButton(readoutBox);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(readoutBox, "息屏文字不透明度百分比");

            var readoutBadge = new Border
            {
                Width = 58, Height = 26, CornerRadius = new CornerRadius(13),
                Background = timeHoverBrush, VerticalAlignment = VerticalAlignment.Center,
                Child = readoutBox
            };

            string FormatIdleLabel(int v) => v == 0 ? "全隐" : $"{v}%";
            void SyncIdleVisuals(bool emitPreview)
            {
                summaryText.Text = !idleTextDimEnabled
                    ? "移开鼠标保持文字常亮"
                    : (hideAllText
                        ? "始终隐藏全部文字，悬停不显示"
                        : (idleTextOpacity == 0
                            ? "移开鼠标隐藏文字，悬停恢复"
                            : (idleTextOpacity >= 100 ? "移开鼠标保持主文字常亮，悬停恢复" : $"移开鼠标淡隐至 {idleTextOpacity}%，悬停恢复")));
                modeDim.Label.Foreground = !hideAllText ? inkBrush : subInkBrush;
                modeHide.Label.Foreground = hideAllText ? inkBrush : subInkBrush;
                SyncModeThumb(animate: emitPreview);

                if (!editingReadout) readoutBox.Text = FormatIdleLabel(idleTextOpacity);
                double innerW = Math.Max(0, pillTrack.ActualWidth - 2);
                fillBar.Opacity = idleTextOpacity <= 0 ? 0.0 : (0.45 + 0.55 * (idleTextOpacity / 100.0));
                if (innerW > 1)
                {
                    pillClip.Rect = new Windows.Foundation.Rect(0, 0, pillTrack.ActualWidth, pillTrack.ActualHeight);
                    fillBar.Width = Math.Max(0, innerW * (idleTextOpacity / 100.0));
                }
                if (emitPreview)
                {
                    previewMinimalIdle?.Invoke(idleTextDimEnabled && idleMinimalMode);
                    previewIdleTextOpacity?.Invoke(!idleTextDimEnabled ? 100 : (hideAllText ? -1 : idleTextOpacity));
                }
            }

            void ApplyPointerOpacity(double localX)
            {
                double w = Math.Max(1, pillTrack.ActualWidth);
                int pct = Math.Clamp((int)Math.Round((localX / w) * 100.0), 0, 100);
                if (pct != idleTextOpacity)
                {
                    idleTextOpacity = pct;
                    SyncIdleVisuals(emitPreview: true);
                }
            }

            bool draggingPill = false;
            double? pendingPillX = null;
            bool pillFrameQueued = false;
            void FlushPendingPill(object? s, object a)
            {
                CompositionTarget.Rendering -= FlushPendingPill;
                pillFrameQueued = false;
                if (windowClosed) { pendingPillX = null; return; }
                if (pendingPillX is double x)
                {
                    pendingPillX = null;
                    ApplyPointerOpacity(x);
                }
            }
            void QueuePointerOpacity(double localX)
            {
                pendingPillX = localX;
                if (!pillFrameQueued)
                {
                    pillFrameQueued = true;
                    CompositionTarget.Rendering += FlushPendingPill;
                }
            }
            void EndPillDrag()
            {
                draggingPill = false;
                if (pillFrameQueued)
                {
                    CompositionTarget.Rendering -= FlushPendingPill;
                    pillFrameQueued = false;
                }
                if (!windowClosed && pendingPillX is double x)
                {
                    pendingPillX = null;
                    ApplyPointerOpacity(x);
                }
            }
            Closed += (_, __) => EndPillDrag();
            pillTrack.SizeChanged += (_, __) => SyncIdleVisuals(emitPreview: false);
            pillTrack.PointerPressed += (_, e) =>
            {
                draggingPill = true;
                pillTrack.CapturePointer(e.Pointer);
                ApplyPointerOpacity(e.GetCurrentPoint(pillTrack).Position.X);
                e.Handled = true;
            };
            pillTrack.PointerMoved += (_, e) =>
            {
                if (!draggingPill) return;
                QueuePointerOpacity(e.GetCurrentPoint(pillTrack).Position.X);
                e.Handled = true;
            };
            pillTrack.PointerReleased += (_, e) =>
            {
                if (!draggingPill) return;
                pillTrack.ReleasePointerCapture(e.Pointer);
                EndPillDrag();
                e.Handled = true;
            };
            pillTrack.PointerCaptureLost += (_, __) => EndPillDrag();
            pillTrack.PointerCanceled += (_, __) => EndPillDrag();

            void CommitReadoutInput()
            {
                editingReadout = false;
                string raw = (readoutBox.Text ?? "").Trim().Replace("%", "").Replace("％", "").Trim();
                if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed))
                {
                    idleTextOpacity = Math.Clamp(parsed, 0, 100);
                    SyncIdleVisuals(emitPreview: true);
                }
                else
                {
                    readoutBox.Text = FormatIdleLabel(idleTextOpacity);
                }
            }
            readoutBox.GotFocus += (_, __) =>
            {
                editingReadout = true;
                readoutBox.Text = idleTextOpacity.ToString(CultureInfo.InvariantCulture);
                readoutBox.SelectAll();
            };
            readoutBox.LostFocus += (_, __) => CommitReadoutInput();
            readoutBox.KeyDown += (_, e) =>
            {
                if (e.Key == Windows.System.VirtualKey.Enter)
                {
                    CommitReadoutInput();
                    dimSwitch.Focus(FocusState.Programmatic);
                    e.Handled = true;
                }
                else if (e.Key == Windows.System.VirtualKey.Escape)
                {
                    editingReadout = false;
                    readoutBox.Text = FormatIdleLabel(idleTextOpacity);
                    dimSwitch.Focus(FocusState.Programmatic);
                    e.Handled = true;
                }
            };

            Grid.SetColumn(pillTrack, 0); controlRow.Children.Add(pillTrack);
            Grid.SetColumn(readoutBadge, 1); controlRow.Children.Add(readoutBadge);
            idleInnerStack.Children.Add(controlRevealHost);

            var minimalRow = new Grid { Margin = new Thickness(0, 12, 0, 2), ColumnSpacing = 8 };
            minimalRow.ColumnDefinitions.Add(new ColumnDefinition());
            minimalRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var minimalLabels = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            minimalLabels.Children.Add(new TextBlock { Text = "简约息屏", FontSize = 12, Foreground = inkBrush });
            minimalLabels.Children.Add(new TextBlock
            {
                Text = "主文字居中，淡出桌宠与特效",
                FontSize = 11, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap
            });
            minimalRow.Children.Add(minimalLabels);
            var minimalSwitch = CreateGreenSwitch(idleMinimalMode);
            minimalSwitch.VerticalAlignment = VerticalAlignment.Center;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(minimalSwitch, "简约息屏，主文字居中并淡出桌宠与特效");
            minimalSwitch.Toggled += (_, __) =>
            {
                idleMinimalMode = minimalSwitch.IsOn;
                SyncIdleVisuals(emitPreview: true);
            };
            Grid.SetColumn(minimalSwitch, 1);
            minimalRow.Children.Add(minimalSwitch);
            idleInnerStack.Children.Add(minimalRow);

            modeDim.Btn.Click += (_, __) =>
            {
                if (!hideAllText) return;
                hideAllText = false;
                SetCtrlReveal(true);
                SyncIdleVisuals(emitPreview: true);
                UpdatePrefSummary();
            };
            modeHide.Btn.Click += (_, __) =>
            {
                if (hideAllText) return;
                hideAllText = true;
                SetCtrlReveal(false);
                SyncIdleVisuals(emitPreview: true);
                UpdatePrefSummary();
            };

            var detailsCard = new Border
            {
                CornerRadius = new CornerRadius(12),
                Background = inputBackgroundBrush,
                Margin = new Thickness(0, 10, 0, 0),
                Child = idleInnerStack
            };
            var detailsHost = new Border
            {
                Child = detailsCard,
                Visibility = idleTextDimEnabled ? Visibility.Visible : Visibility.Collapsed,
                Opacity = idleTextDimEnabled ? 1 : 0,
                IsHitTestVisible = idleTextDimEnabled
            };
            var idleRevealClip = new RectangleGeometry();
            var idleRevealClock = new Stopwatch();
            bool idleShown = idleTextDimEnabled, idleAnimating = false;
            double idleH = 0, idleFrom = 0, idleTarget = 0, idleOpFrom = 0;
            void FinishIdleReveal()
            {
                CompositionTarget.Rendering -= AnimateIdleReveal;
                idleRevealClock.Stop(); idleAnimating = false; idleH = idleTarget;
                detailsHost.Height = double.NaN; detailsHost.Clip = null;
                detailsHost.Visibility = idleShown ? Visibility.Visible : Visibility.Collapsed;
                detailsHost.Opacity = idleShown ? 1 : 0;
                detailsHost.IsHitTestVisible = idleShown;
                if (idleShown) SyncIdleVisuals(emitPreview: false);
            }
            void AnimateIdleReveal(object? sender, object args)
            {
                double p = animationSettings.AnimationsEnabled ? Math.Clamp(idleRevealClock.Elapsed.TotalMilliseconds / 220.0, 0, 1) : 1;
                double eased = p * p * (3.0 - 2.0 * p);
                idleH = idleFrom + (idleTarget - idleFrom) * eased;
                detailsHost.Height = Math.Max(0, idleH);
                detailsHost.Opacity = idleOpFrom + ((idleShown ? 1.0 : 0.0) - idleOpFrom) * eased;
                idleRevealClip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, panel.ActualWidth), Math.Max(0, idleH));
                detailsHost.Clip = idleRevealClip;
                if (p >= 1) FinishIdleReveal();
            }
            void SetIdleReveal(bool show)
            {
                if (idleShown == show && !idleAnimating) return;
                idleShown = show;
                idleFrom = idleAnimating ? idleH : (detailsHost.Visibility == Visibility.Collapsed ? 0 : detailsHost.ActualHeight);
                idleOpFrom = detailsHost.Visibility == Visibility.Collapsed ? 0 : detailsHost.Opacity;
                detailsHost.IsHitTestVisible = show;
                if (show)
                {
                    detailsHost.Visibility = Visibility.Visible;
                    detailsHost.Height = double.NaN;
                    detailsCard.Measure(new Windows.Foundation.Size(Math.Max(1, panel.ActualWidth), double.PositiveInfinity));
                    idleTarget = Math.Max(54.0, detailsCard.DesiredSize.Height);
                }
                else
                {
                    idleTarget = 0;
                }
                if (!root.IsLoaded || !animationSettings.AnimationsEnabled) { FinishIdleReveal(); return; }
                detailsHost.Visibility = Visibility.Visible;
                idleRevealClock.Restart();
                if (!idleAnimating) { idleAnimating = true; CompositionTarget.Rendering += AnimateIdleReveal; }
                AnimateIdleReveal(null, null!);
            }
            Closed += (_, __) => { CompositionTarget.Rendering -= AnimateIdleReveal; idleRevealClock.Stop(); };
            panel.Children.Add(detailsHost);

            bool syncingIdleDim = false;
            syncIdleTextDimFromExternal = (enabled, fallbackOpacity) =>
            {
                syncingIdleDim = true;
                try
                {
                    idleTextDimEnabled = enabled;
                    if (fallbackOpacity is int pct) idleTextOpacity = pct;
                    dimSwitch.IsOn = enabled;
                    SetIdleReveal(enabled);
                    SyncIdleVisuals(emitPreview: false);
                }
                finally { syncingIdleDim = false; }
            };
            dimSwitch.Toggled += (_, __) =>
            {
                if (syncingIdleDim) return;
                idleTextDimEnabled = dimSwitch.IsOn;
                if (idleTextDimEnabled && idleTextOpacity >= 100 && !idleMinimalMode && !hideAllText) idleTextOpacity = 50;
                SetIdleReveal(idleTextDimEnabled);
                SyncIdleVisuals(emitPreview: true);
                UpdatePrefSummary();
            };

            SyncIdleVisuals(emitPreview: false);
            card.Child = panel;
            return card;
        }

        Border BuildCustomGoalCard()
        {
            var card = CreateCardBorder(new Thickness(16, 14, 16, 14));
            var panel = new StackPanel { Spacing = 12 };

            var nameRow = new Grid { ColumnSpacing = 12 };
            nameRow.ColumnDefinitions.Add(new ColumnDefinition());
            nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            nameRow.Children.Add(new TextBlock { Text = "目标名称", FontSize = 13, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center });
            customGoalNameBox = new TextBox
            {
                Width = 176,
                PlaceholderText = "如：考研、考公、旅行",
                Text = current.CustomGoalName ?? "",
                MaxLength = 14,
                FontSize = 13,
                FontFamily = AppTypography.Ui,
                CornerRadius = new CornerRadius(9),
                Background = inputBackgroundBrush,
                Foreground = inkBrush,
                SelectionHighlightColor = accentBlue,
                SelectionHighlightColorWhenNotFocused = accentBlue,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(10, 6, 10, 6),
                VerticalAlignment = VerticalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            customGoalNameBox.Loaded += (_, __) => HideTextBoxClearButton(customGoalNameBox);
            var wrappedName = InputFocusShadow.Wrap(customGoalNameBox);
            Grid.SetColumn(wrappedName, 1); nameRow.Children.Add(wrappedName);
            panel.Children.Add(nameRow);

            panel.Children.Add(new Border { Height = 1, Background = dividerBrush });

            var dateRow = new Grid { ColumnSpacing = 12 };
            dateRow.ColumnDefinitions.Add(new ColumnDefinition());
            dateRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            dateRow.Children.Add(new TextBlock { Text = "目标日期", FontSize = 13, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center });
            var goalCompactCal = new Style { TargetType = typeof(CalendarView) };
            if (Application.Current.Resources.TryGetValue("DefaultCalendarViewStyle", out var goalDefaultCal) && goalDefaultCal is Style goalCalBase)
                goalCompactCal.BasedOn = goalCalBase;
            goalCompactCal.Setters.Add(new Setter(FrameworkElement.WidthProperty, 240d));
            goalCompactCal.Setters.Add(new Setter(FrameworkElement.HeightProperty, 292d));
            goalCompactCal.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 0d));
            goalCompactCal.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 0d));
            goalCompactCal.Setters.Add(new Setter(CalendarView.DayItemFontSizeProperty, 13d));
            goalCompactCal.Setters.Add(new Setter(CalendarView.MonthYearItemFontSizeProperty, 13d));
            goalCompactCal.Setters.Add(new Setter(CalendarView.DayItemMarginProperty, new Thickness(0)));
            var goalCompactDay = new Style { TargetType = typeof(CalendarViewDayItem) };
            if (Application.Current.Resources.TryGetValue(typeof(CalendarViewDayItem), out var goalDefaultDay) && goalDefaultDay is Style goalDayBase)
                goalCompactDay.BasedOn = goalDayBase;
            goalCompactDay.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 32d));
            goalCompactDay.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 32d));
            goalCompactDay.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0)));
            goalCompactDay.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
            goalCompactCal.Setters.Add(new Setter(CalendarView.CalendarViewDayItemStyleProperty, goalCompactDay));

            customGoalDatePicker = new CalendarDatePicker
            {
                Width = 176,
                Height = 36,
                MinWidth = 0,
                DateFormat = "{year.full}-{month.integer(2)}-{day.integer(2)}",
                PlaceholderText = "选择目标日期",
                FontSize = 13,
                FontFamily = AppTypography.Ui,
                Background = inputBackgroundBrush,
                Foreground = inkBrush,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(9),
                CalendarViewStyle = goalCompactCal,
                VerticalAlignment = VerticalAlignment.Center
            };
            customGoalDatePicker.Resources.SetResource("CalendarDatePickerBackgroundPointerOver", timeHoverBrush);
            customGoalDatePicker.Resources.SetResource("CalendarDatePickerBackgroundPressed", timePressedBrush);
            if (DateTime.TryParseExact((current.CustomGoalDate ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsedGoalDate))
                customGoalDatePicker.Date = new DateTimeOffset(parsedGoalDate);
            else
                customGoalDatePicker.Date = new DateTimeOffset(DateTime.Today.AddDays(30));
            Grid.SetColumn(customGoalDatePicker, 1); dateRow.Children.Add(customGoalDatePicker);
            panel.Children.Add(dateRow);

            panel.Children.Add(new TextBlock
            {
                Text = "原下班配置会保留，随时可切回",
                FontSize = 11.5,
                Foreground = subInkBrush,
                TextWrapping = TextWrapping.Wrap,
                Margin = new Thickness(0, 2, 0, 0)
            });

            void EmitCustomGoalPreview()
            {
                if (previewCustomGoal == null) return;
                string n = (customGoalNameBox.Text ?? "").Trim();
                string d = customGoalDatePicker.Date.HasValue
                    ? customGoalDatePicker.Date.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                    : "";
                string start = !string.IsNullOrWhiteSpace(current.CustomGoalStartDate)
                    ? current.CustomGoalStartDate
                    : DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                previewCustomGoal.Invoke((customGoalModeEnabled, n, d, start));
            }
            emitCustomGoalPreviewAction = EmitCustomGoalPreview;
            customGoalNameBox.TextChanged += (_, __) => EmitCustomGoalPreview();
            customGoalDatePicker.DateChanged += (_, __) => EmitCustomGoalPreview();

            card.Child = panel;
            return card;
        }

        void BuildDesktopLayoutCard()
        {
            // 3. 宠物与外观 (independent card)
            var appearanceBody = new StackPanel { Spacing = 14 };
            var petRow = new Grid();
            petRow.ColumnDefinitions.Add(new ColumnDefinition());
            petRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            petRow.Children.Add(new TextBlock { Text = "桌面宠物", FontSize = 13, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(petSelector, 1); petRow.Children.Add(petSelector);
            var petAndCompactGroup = new StackPanel { Spacing = 0 };
            petAndCompactGroup.Children.Add(petRow);
            appearanceBody.Children.Add(petAndCompactGroup);
            var segTransparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            Border MakeAppearanceSegment(string leftText, string rightText, bool initialLeft, Action<bool> onChanged)
            {
                bool isLeft = initialLeft;
                var capsule = new Border
                {
                    CornerRadius = new CornerRadius(9),
                    Padding = new Thickness(2),
                    Background = inputBackgroundBrush,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var rowPanel = new Grid { ColumnSpacing = 2 };
                rowPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                rowPanel.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

                var segThumbSlide = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(200) };
                var segThumb = new Border
                {
                    CornerRadius = new CornerRadius(7),
                    Background = restPresetSelectionBrush,
                    BorderBrush = restPresetBorderBrush,
                    BorderThickness = new Thickness(1),
                    HorizontalAlignment = HorizontalAlignment.Left,
                    IsHitTestVisible = false
                };
                Grid.SetColumn(segThumb, 0);
                Grid.SetColumnSpan(segThumb, 2);
                rowPanel.Children.Add(segThumb);

                (Button Btn, TextBlock Label) MakeSegItem(string text)
                {
                    var lbl = new TextBlock
                    {
                        Text = text, FontSize = 11.5, FontWeight = Microsoft.UI.Text.FontWeights.Normal,
                        HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                        IsTextScaleFactorEnabled = false
                    };
                    var btn = new Button
                    {
                        Content = lbl, Padding = new Thickness(10, 3.5, 10, 3.5), MinHeight = 0, MinWidth = 0,
                        Background = segTransparent, BorderThickness = new Thickness(0),
                        CornerRadius = new CornerRadius(7), HorizontalAlignment = HorizontalAlignment.Stretch
                    };
                    ApplySegmentHover(btn);
                    return (btn, lbl);
                }

                var left = MakeSegItem(leftText);
                var right = MakeSegItem(rightText);
                void SyncSeg(bool animate)
                {
                    left.Label.Foreground = isLeft ? inkBrush : subInkBrush;
                    right.Label.Foreground = !isLeft ? inkBrush : subInkBrush;
                    double lw = left.Btn.ActualWidth;
                    double rw = right.Btn.ActualWidth;
                    if (lw <= 1 || rw <= 1) return;
                    if (Math.Abs(lw - rw) > 0.5)
                    {
                        double eqW = Math.Ceiling(Math.Max(lw, rw));
                        if (left.Btn.MinWidth < eqW) left.Btn.MinWidth = eqW;
                        if (right.Btn.MinWidth < eqW) right.Btn.MinWidth = eqW;
                    }
                    double targetW = isLeft ? lw : rw;
                    double targetX = isLeft ? 0.0 : lw + 2.0;
                    segThumb.Width = targetW;
                    segThumb.TranslationTransition = animate && animationSettings.AnimationsEnabled ? segThumbSlide : null;
                    segThumb.Translation = new System.Numerics.Vector3((float)targetX, 0f, 0f);
                }
                left.Btn.SizeChanged += (_, __) => SyncSeg(animate: false);
                right.Btn.SizeChanged += (_, __) => SyncSeg(animate: false);
                SyncSeg(animate: false);
                left.Btn.Click += (_, __) => { if (isLeft) return; isLeft = true; SyncSeg(animate: true); onChanged(true); };
                right.Btn.Click += (_, __) => { if (!isLeft) return; isLeft = false; SyncSeg(animate: true); onChanged(false); };
                Grid.SetColumn(left.Btn, 0); rowPanel.Children.Add(left.Btn);
                Grid.SetColumn(right.Btn, 1); rowPanel.Children.Add(right.Btn);
                capsule.Child = rowPanel;
                return capsule;
            }

            var compactRow = new Grid();
            compactRow.ColumnDefinitions.Add(new ColumnDefinition());
            compactRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            compactRow.Children.Add(new TextBlock { Text = "卡片宽度", FontSize = 13, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center });
            var compactSeg = MakeAppearanceSegment("紧凑", "宽幅", compactCardWithoutPetValue, isCompact =>
            {
                compactCardWithoutPetValue = isCompact;
                if (petId == "none") previewCompactCardWithoutPet?.Invoke(isCompact);
            });
            Grid.SetColumn(compactSeg, 1); compactRow.Children.Add(compactSeg);

            var compactInner = new StackPanel { Spacing = 14, Padding = new Thickness(0, 14, 0, 0) };
            compactInner.Children.Add(new Border { Height = 1, Background = dividerBrush });
            compactInner.Children.Add(compactRow);

            bool compactShown = petId == "none";
            var compactRevealHost = new Border
            {
                Child = compactInner,
                Visibility = compactShown ? Visibility.Visible : Visibility.Collapsed,
                Opacity = compactShown ? 1 : 0,
                IsHitTestVisible = compactShown
            };
            var compactRevealClip = new RectangleGeometry();
            var compactRevealClock = new Stopwatch();
            bool compactRevealAnimating = false;
            double compactFromH = 0, compactTargetH = 0, compactCurH = 0, compactFromOp = compactShown ? 1 : 0;

            void FinishCompactReveal()
            {
                if (compactRevealAnimating)
                {
                    CompositionTarget.Rendering -= AnimateCompactReveal;
                    compactRevealAnimating = false;
                }
                compactRevealClock.Stop();
                compactRevealHost.Clip = null;
                compactRevealHost.Height = double.NaN;
                compactRevealHost.Opacity = compactShown ? 1 : 0;
                compactRevealHost.Visibility = compactShown ? Visibility.Visible : Visibility.Collapsed;
                compactRevealHost.IsHitTestVisible = compactShown;
                compactCurH = compactShown ? compactRevealHost.ActualHeight : 0;
            }
            void AnimateCompactReveal(object? s, object e)
            {
                double t = Math.Clamp(compactRevealClock.Elapsed.TotalMilliseconds / 240.0, 0, 1);
                double eased = 1 - Math.Pow(1 - t, 3);
                compactCurH = compactFromH + (compactTargetH - compactFromH) * eased;
                compactRevealHost.Height = Math.Max(0, compactCurH);
                compactRevealHost.Opacity = compactFromOp + ((compactShown ? 1.0 : 0.0) - compactFromOp) * eased;
                compactRevealClip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, appearanceBody.ActualWidth), Math.Max(0, compactCurH));
                compactRevealHost.Clip = compactRevealClip;
                if (t >= 1) FinishCompactReveal();
            }
            syncCompactCardReveal = (show, animate) =>
            {
                if (compactShown == show && !compactRevealAnimating) return;
                compactShown = show;
                compactFromH = compactRevealAnimating
                    ? compactCurH
                    : (compactRevealHost.Visibility == Visibility.Collapsed ? 0 : compactRevealHost.ActualHeight);
                compactFromOp = compactRevealHost.Visibility == Visibility.Collapsed ? 0 : compactRevealHost.Opacity;
                if (show)
                {
                    compactRevealHost.Visibility = Visibility.Visible;
                    compactRevealHost.Height = double.NaN;
                    double w = appearanceBody.ActualWidth > 1 ? appearanceBody.ActualWidth : 320;
                    compactInner.Measure(new Windows.Foundation.Size(w, double.PositiveInfinity));
                    compactTargetH = Math.Max(42.0, compactInner.DesiredSize.Height);
                }
                else
                {
                    compactTargetH = 0;
                }
                compactRevealHost.IsHitTestVisible = show;
                if (!animate || !root.IsLoaded || !animationSettings.AnimationsEnabled)
                {
                    FinishCompactReveal();
                    return;
                }
                compactRevealHost.Height = Math.Max(0, compactFromH);
                compactRevealClock.Restart();
                if (!compactRevealAnimating)
                {
                    compactRevealAnimating = true;
                    CompositionTarget.Rendering += AnimateCompactReveal;
                }
                AnimateCompactReveal(null, null!);
            };
            Closed += (_, __) =>
            {
                if (compactRevealAnimating) { CompositionTarget.Rendering -= AnimateCompactReveal; compactRevealAnimating = false; }
                compactRevealClock.Stop();
            };
            petAndCompactGroup.Children.Add(compactRevealHost);
            SyncCompactCardWithoutPetState(animate: false);

            appearanceBody.Children.Add(new Border { Height = 1, Background = dividerBrush });
            var statsCardRow = new Grid();
            statsCardRow.ColumnDefinitions.Add(new ColumnDefinition());
            statsCardRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            statsCardRow.Children.Add(new TextBlock { Text = "底部信息栏", FontSize = 13, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center });
            var statsSeg = MakeAppearanceSegment("薄雾", "透明", showStatsCardValue, showGlass =>
            {
                showStatsCardValue = showGlass;
                previewShowStatsCard?.Invoke(showGlass);
            });
            Grid.SetColumn(statsSeg, 1); statsCardRow.Children.Add(statsSeg);
            appearanceBody.Children.Add(statsCardRow);
            appearanceBody.Children.Add(new Border { Height = 1, Background = dividerBrush });
            appearanceBody.Children.Add(CreateScaleRuler());
            // Group 3: 宠物与外观 + 金币商城 (clean symmetric iOS inset-grouped card)
            var group2Stack = new StackPanel();

            appearanceSummaryText = new TextBlock { FontSize = 12, Foreground = subInkBrush, TextTrimming = TextTrimming.CharacterEllipsis, Height = 18 };
            group2Stack.Children.Add(new Border
            {
                Padding = new Thickness(16, 12, 16, 12),
                Child = CreateOptionsSection("宠物与外观", appearanceBody, null, appearanceSummaryText)
            });
            UpdateAppearanceSummary();
            group2Stack.Children.Add(new Border { Height = 1, Background = dividerBrush, Margin = new Thickness(16, 0, 16, 0) });

            shopSummaryText = new TextBlock { FontSize = 12, Foreground = subInkBrush, TextTrimming = TextTrimming.CharacterEllipsis, Height = 18 };
            var shopBody = new Border();
            void RefreshCollapsedShop()
            {
                if (!DispatcherQueue.HasThreadAccess) { DispatcherQueue.TryEnqueue(RefreshCollapsedShop); return; }
                if (windowClosed || shopBody.Child != null) return;
                try
                {
                    int selected = privacy.SelectedEffect;
                    var effect = Array.Find(effects, e => e.Id == selected) ?? effects[0];
                    shopSummaryText.Text = $"可用 {privacy.CoinBalance.ToString("N0", CultureInfo.InvariantCulture)} 金币 · {effect.Name}";
                }
                catch (IOException ex) { Debug.WriteLine("无法读取金币商城：" + ex.Message); }
            }
            void OpenShop()
            {
                if (shopBody.Child == null)
                {
                    shopBody.Child = BuildEffectShop();
                    privacy.BalanceChanged -= RefreshCollapsedShop;
                    UpdateStealthLinkages();
                }
                refreshEffectShop?.Invoke();
            }
            group2Stack.Children.Add(new Border
            {
                Padding = new Thickness(16, 12, 16, 12),
                Child = CreateOptionsSection("金币商城", shopBody, OpenShop, shopSummaryText)
            });
            RefreshCollapsedShop();
            privacy.BalanceChanged += RefreshCollapsedShop;
            Closed += (_, __) => privacy.BalanceChanged -= RefreshCollapsedShop;

            var group2Card = CreateCardBorder(new Thickness(0));
            group2Card.Child = group2Stack;
            form.Children.Add(new TextBlock { Text = "陪伴", FontSize = 11.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, CharacterSpacing = 25, Foreground = subInkBrush, Margin = new Thickness(8, 12, 0, 5) });
            form.Children.Add(group2Card);

            // Group 3: 使用偏好 & 关于 (system behavior)
            var group3Stack = new StackPanel();
            appearanceOptions = new StackPanel { Spacing = 0 };
            group3Stack.Children.Add(new Border { Padding = new Thickness(16, 12, 16, 12), Child = appearanceOptions });
            group3Stack.Children.Add(new Border { Height = 1, Background = dividerBrush, Margin = new Thickness(16, 0, 16, 0) });
            group3Stack.Children.Add(new Border { Padding = new Thickness(16, 12, 16, 12), Child = BuildAboutSection() });

            var group3Card = CreateCardBorder(new Thickness(0));
            group3Card.Margin = new Thickness(0);
            group3Card.Child = group3Stack;
            form.Children.Add(new TextBlock { Text = "系统", FontSize = 11.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, CharacterSpacing = 25, Foreground = subInkBrush, Margin = new Thickness(8, 12, 0, 5) });
            form.Children.Add(group3Card);
        }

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
                // Always open beside the selector; the footer-aware fallback made
                // the wheel cover the rows at 2K/high-DPI layouts.
                effectMenu.Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Left;
                effectMenu.ShowAt(selector);
            }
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
