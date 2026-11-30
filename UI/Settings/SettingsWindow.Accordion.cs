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
        void BuildAccordionGroup()
        {
            var stack = new StackPanel();
            var restExtras = BuildRestContent();
            var headers = new[] {
                CreateAccordionHeader("薪资与隐私", out incomeChevron, () => ToggleAccordion(1), 0),
                CreateAccordionHeader("工作与休息", out restChevron, () => ToggleAccordion(2), 1),
                CreateAccordionHeader("健康提醒", out careChevron, () => ToggleAccordion(3), 2) };
            if (headers[2] is Button careHeaderBtn)
            {
                careHeaderBtn.Padding = new Thickness(0, 4, 0, 4);
                careHeaderBtn.Margin = new Thickness(0);
            }
            incomeContent = new Border { Child = new Border { Child = BuildIncomeContent(), Padding = new Thickness(16, 4, 16, 18) }, Visibility = Visibility.Collapsed };
            careContent = new Border { Child = new Border { Child = BuildCareContent(), Padding = new Thickness(0, 6, 0, 4) }, Visibility = Visibility.Collapsed };
            var careBody = new StackPanel(); careBody.Children.Add(headers[2]); careBody.Children.Add(careContent);
            accordionCards[2] = new Border { Child = careBody };

            var workAndRest = new StackPanel { Spacing = 14 };
            workAndRest.Children.Add(restPlanContent);
            workAndRest.Children.Add(workingHoursContent);
            workAndRest.Children.Add(new Border { Height = 1, Background = dividerBrush });
            workAndRest.Children.Add(accordionCards[2]);
            workAndRest.Children.Add(new Border { Height = 1, Background = dividerBrush });
            workAndRest.Children.Add(restExtras);
            restContent = new Border { Child = new Border { Child = workAndRest, Padding = new Thickness(16, 4, 16, 18) }, Visibility = Visibility.Collapsed };

            var wishCard = CreateCardBorder(new Thickness(0));
            wishCard.Child = BuildWishCard();
            wishCard.Margin = new Thickness(0, 10, 0, 0);
            wishGroupRow = wishCard;

            var workBody = new StackPanel(); workBody.Children.Add(headers[1]); workBody.Children.Add(restContent);
            accordionCards[1] = new Border { Child = workBody };
            var workCard = CreateCardBorder(new Thickness(0));
            workCard.Child = accordionCards[1];

            var incomeBody = new StackPanel(); incomeBody.Children.Add(headers[0]); incomeBody.Children.Add(incomeContent);
            accordionCards[0] = new Border { Child = incomeBody };
            var salaryCard = CreateCardBorder(new Thickness(0));
            salaryCard.Child = accordionCards[0];
            accordionProgress[1] = accordionStart[1] = accordionTarget[1] = 1;
            restContent.Visibility = Visibility.Visible;
            restChevron.RenderTransform = new RotateTransform { Angle = 90 };
            UpdateAccordionChrome();
            TextBlock SectionCaption(string text, bool first = false) => new TextBlock
            {
                Text = text, FontSize = 11.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                CharacterSpacing = 25, Foreground = subInkBrush,
                Margin = new Thickness(8, first ? 2 : 12, 0, 5)
            };
            customGoalModeEnabled = current.CustomGoalEnabled;

            // Top dual-mode switcher: 下班倒计时 | 目标倒计时
            var modeTrack = new Border
            {
                Background = inputBackgroundBrush,
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(3),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var modeHost = new Grid();
            var modeThumb = new Border
            {
                Background = restPresetSelectionBrush,
                BorderBrush = restPresetBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Stretch,
                IsHitTestVisible = false
            };
            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(modeThumb, true);
            double modeThumbTargetX = double.NaN;
            var modeCols = new Grid { ColumnSpacing = 3 };
            modeCols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            modeCols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Button MakeModeTab(string label, int col)
            {
                var btn = new Button
                {
                    Content = new TextBlock
                    {
                        Text = label, FontFamily = AppTypography.Ui, FontSize = 13,
                        FontWeight = Microsoft.UI.Text.FontWeights.Normal,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        IsTextScaleFactorEnabled = false
                    },
                    Height = 32, MinHeight = 0, MinWidth = 0,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    BorderThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(9),
                    UseSystemFocusVisuals = false
                };
                btn.Resources.SetResource("ButtonBackgroundPointerOver", new SolidColorBrush(Microsoft.UI.Colors.Transparent));
                btn.Resources.SetResource("ButtonBackgroundPressed", new SolidColorBrush(Microsoft.UI.Colors.Transparent));
                Grid.SetColumn(btn, col);
                modeCols.Children.Add(btn);
                return btn;
            }
            var workModeBtn = MakeModeTab("下班倒计时", 0);
            var goalModeBtn = MakeModeTab("目标倒计时", 1);
            var modeInput = new Grid
            {
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                ManipulationMode = ManipulationModes.None
            };
            modeHost.Children.Add(modeThumb);
            modeHost.Children.Add(modeCols);
            modeHost.Children.Add(modeInput);
            modeTrack.Child = modeHost;
            form.Children.Add(modeTrack);

            var sectionFade = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(220) };
            var sectionSlide = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(240) };
            workModeSection = new StackPanel();
            workModeSection.Children.Add(SectionCaption("作息", first: true));
            workModeSection.Children.Add(workCard);
            workModeSection.Children.Add(SectionCaption("薪资"));
            workModeSection.Children.Add(salaryCard);
            workModeSection.Children.Add(wishCard);
            form.Children.Add(workModeSection);

            goalModeSection = new StackPanel();
            goalModeSection.Children.Add(SectionCaption("目标", first: true));
            goalModeSection.Children.Add(BuildCustomGoalCard());
            form.Children.Add(goalModeSection);

            void RevealSection(StackPanel panel, bool show, bool animate)
            {
                if (!show)
                {
                    panel.OpacityTransition = null;
                    panel.TranslationTransition = null;
                    panel.Visibility = Visibility.Collapsed;
                    panel.Opacity = 0;
                    panel.Translation = System.Numerics.Vector3.Zero;
                    return;
                }
                if (!animate || !animationSettings.AnimationsEnabled)
                {
                    panel.OpacityTransition = null;
                    panel.TranslationTransition = null;
                    panel.Visibility = Visibility.Visible;
                    panel.Opacity = 1;
                    panel.Translation = System.Numerics.Vector3.Zero;
                    return;
                }
                panel.OpacityTransition = null;
                panel.TranslationTransition = null;
                panel.Opacity = 0;
                panel.Translation = new System.Numerics.Vector3(0f, 8f, 0f);
                panel.Visibility = Visibility.Visible;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (windowClosed || panel.Visibility != Visibility.Visible) return;
                    panel.OpacityTransition = sectionFade;
                    panel.TranslationTransition = sectionSlide;
                    panel.Opacity = 1;
                    panel.Translation = System.Numerics.Vector3.Zero;
                });
            }

            double lastModeHostWidth = double.NaN;
            void UpdateTopModeThumb(bool animate)
            {
                bool isGoal = customGoalModeEnabled;
                if (workModeBtn.Content is TextBlock wt) wt.Foreground = !isGoal ? inkBrush : subInkBrush;
                if (goalModeBtn.Content is TextBlock gt) gt.Foreground = isGoal ? inkBrush : subInkBrush;
                double w = modeHost.ActualWidth;
                if (w <= 10) return;
                lastModeHostWidth = w;
                double half = Math.Max(0, (w - 3) / 2.0);
                double targetX = isGoal ? (half + 3.0) : 0.0;
                bool initialized = !double.IsNaN(modeThumbTargetX);
                bool changed = !initialized || Math.Abs(targetX - modeThumbTargetX) > 0.1;
                modeThumb.Width = half;
                var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(modeThumb);
                if (!animate || !initialized || !root.IsLoaded || !animationSettings.AnimationsEnabled)
                {
                    visual.StopAnimation("Scale");
                    visual.Scale = System.Numerics.Vector3.One;
                    visual.StopAnimation("Translation.X");
                    visual.Properties.InsertVector3("Translation", new System.Numerics.Vector3((float)targetX, 0f, 0f));
                }
                else if (changed)
                {
                    var easing = visual.Compositor.CreateCubicBezierEasingFunction(
                        new System.Numerics.Vector2(.33f, 0f), new System.Numerics.Vector2(.67f, 1f));
                    var travel = visual.Compositor.CreateScalarKeyFrameAnimation();
                    travel.Duration = TimeSpan.FromMilliseconds(240);
                    travel.InsertExpressionKeyFrame(0f, "this.StartingValue");
                    travel.InsertKeyFrame(1f, (float)targetX, easing);
                    visual.StartAnimation("Translation.X", travel);
                    float h = (float)Math.Max(16, modeHost.ActualHeight > 0 ? modeHost.ActualHeight : 32);
                    visual.CenterPoint = new System.Numerics.Vector3((float)half / 2f, h / 2f, 0f);
                    var bounce = visual.Compositor.CreateVector3KeyFrameAnimation();
                    bounce.Duration = travel.Duration;
                    bounce.InsertExpressionKeyFrame(0f, "this.StartingValue");
                    // Match adjacent rest-preset single gentle compression (silky, zero double-jitter).
                    bounce.InsertKeyFrame(.25f, new System.Numerics.Vector3(.985f, .93f, 1f));
                    bounce.InsertKeyFrame(1f, System.Numerics.Vector3.One);
                    visual.StartAnimation("Scale", bounce);
                }
                modeThumbTargetX = targetX;
            }
            void SyncTopModeUi(bool animate)
            {
                bool isGoal = customGoalModeEnabled;
                UpdateTopModeThumb(animate);
                RevealSection(workModeSection, !isGoal, animate);
                RevealSection(goalModeSection, isGoal, animate);
            }
            void SelectTopMode(int choice)
            {
                bool nextGoal = choice == 1;
                if (customGoalModeEnabled == nextGoal) return;
                customGoalModeEnabled = nextGoal;
                SyncTopModeUi(animate: true);
                emitCustomGoalPreviewAction?.Invoke();
            }
            workModeBtn.Click += (_, __) => SelectTopMode(0);
            goalModeBtn.Click += (_, __) => SelectTopMode(1);

            uint? modePointer = null;
            Windows.Foundation.Point modePress = default;
            double modeScrollStart = 0;
            int modeAxis = 0, modePressedChoice = -1, modeLastSlideChoice = -1;
            int ModeChoiceAt(double x) => modeHost.ActualWidth > 0
                ? Math.Clamp((int)(x / modeHost.ActualWidth * 2), 0, 1) : -1;
            void SlideTopModeTo(double x)
            {
                int choice = ModeChoiceAt(x);
                if (choice >= 0 && choice != modeLastSlideChoice) { modeLastSlideChoice = choice; SelectTopMode(choice); }
            }
            modeInput.PointerPressed += (_, e) =>
            {
                var point = e.GetCurrentPoint(modeInput);
                if (modePointer.HasValue || (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse && !point.Properties.IsLeftButtonPressed)) return;
                if (!modeInput.CapturePointer(e.Pointer)) return;
                modePointer = e.Pointer.PointerId;
                modePress = e.GetCurrentPoint(windowSurface).Position;
                modeScrollStart = settingsScroll.VerticalOffset;
                modeAxis = 0;
                modeLastSlideChoice = -1;
                modePressedChoice = ModeChoiceAt(point.Position.X);
                if (modePressedChoice == 0) workModeBtn.Focus(FocusState.Pointer);
                else if (modePressedChoice == 1) goalModeBtn.Focus(FocusState.Pointer);
                e.Handled = true;
            };
            modeInput.PointerMoved += (_, e) =>
            {
                if (modePointer != e.Pointer.PointerId) return;
                var point = e.GetCurrentPoint(modeInput).Position;
                var gesturePoint = e.GetCurrentPoint(windowSurface).Position;
                double dx = gesturePoint.X - modePress.X, dy = gesturePoint.Y - modePress.Y;
                if (modeAxis == 0 && Math.Max(Math.Abs(dx), Math.Abs(dy)) > 6)
                    modeAxis = Math.Abs(dx) > Math.Abs(dy) ? 1 : 2;
                if (modeAxis == 1) SlideTopModeTo(point.X);
                else if (modeAxis == 2 && e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse)
                    settingsScroll.ChangeView(null, Math.Clamp(modeScrollStart - dy, 0, settingsScroll.ScrollableHeight), null, true);
                e.Handled = true;
            };
            modeInput.PointerReleased += (_, e) =>
            {
                if (modePointer != e.Pointer.PointerId) return;
                var point = e.GetCurrentPoint(modeInput).Position;
                if (modeAxis == 1) SlideTopModeTo(point.X);
                else if (modeAxis == 0 && point.X >= 0 && point.X <= modeInput.ActualWidth && point.Y >= 0 && point.Y <= modeInput.ActualHeight && ModeChoiceAt(point.X) == modePressedChoice)
                    SelectTopMode(modePressedChoice);
                modePointer = null;
                modeInput.ReleasePointerCapture(e.Pointer);
                e.Handled = true;
            };
            modeInput.PointerCanceled += (_, e) =>
            {
                if (modePointer != e.Pointer.PointerId) return;
                modePointer = null;
                modeInput.ReleasePointerCapture(e.Pointer);
                UpdateTopModeThumb(animate: false);
            };
            modeInput.PointerCaptureLost += (_, e) =>
            {
                if (modePointer == e.Pointer.PointerId) { modePointer = null; UpdateTopModeThumb(animate: false); }
            };

            modeHost.Loaded += (_, __) => UpdateTopModeThumb(animate: false);
            modeHost.SizeChanged += (_, __) =>
            {
                if (double.IsNaN(lastModeHostWidth) || Math.Abs(modeHost.ActualWidth - lastModeHostWidth) > 1.0)
                    UpdateTopModeThumb(animate: false);
            };
            SyncTopModeUi(animate: false);
        }
        readonly ShopEffectOption[] effects =
        {
            new(0, "默认", "preview-none.svg"), new(1, "星图连线", "preview-star.svg"),
            new(2, "星轨光环", "preview-orbit.svg"), new(3, "雪花飘落", "snow-crystal.png"),
            new(5, "落叶飘飘", "maple-red.png"), new(7, "樱花飞舞", "sakura-pink.png"),
            new(8, "萤火微光", "firefly-lime.png"), new(9, "极光流光", "aurora-wave.png"),
            new(10, "细雨微澜", "rain-drop.png"), new(11, "流星划夜", "preview-meteor-streak.png"),
            new(12, "流沙星河", "preview-stardust-river.svg"), new(13, "炽岩陨环", "preview-magma-ring.svg"),
            new(14, "鎏金碎箔", "gold-flake.png"), new(15, "赛博数雨", "preview-matrix.svg"),
            new(16, "游鱼水纹", "fish-koi-0.png"),
            new(17, "锦簇烟火", "preview-firework.svg"),
            new(19, "引力旋涡", "preview-vortex.svg"), new(20, "蝶舞花影", "butterfly.png"),
            new(21, "纸鹤乘风", "origami.png"), new(22, "棱镜光斑", "preview-prism.svg"),
            new(23, "工笔锦鲤", "preview-fish3d.svg"),
            new(24, "霓虹声浪", "preview-music-wave.svg"),
            new(25, "蔚蓝地球", "preview-earth3d.svg"),
            new(26, "静谧月球", "preview-moon3d.svg")
        };




        void ApplySegmentHover(Button button, Border? contentPill = null)
        {
            const string prefix = "Button";
            button.Resources.SetResource(prefix + "BackgroundPointerOver", timeHoverBrush);
            button.Resources.SetResource(prefix + "BackgroundPressed", timePressedBrush);
            button.Resources.SetResource(prefix + "ForegroundPointerOver", inkBrush);
            button.Resources.SetResource(prefix + "ForegroundPressed", inkBrush);
            if (contentPill == null) return;

            // Some segments draw selection on a Border inside the button. That
            // opaque content covers the template hover brush, so tint the same
            // surface and remember selection changes made while it is hovered.
            Brush? normal = contentPill.Background;
            bool hovering = false, pressed = false, applying = false;
            void Paint()
            {
                applying = true;
                try { contentPill.Background = button.IsEnabled && hovering ? (pressed ? timePressedBrush : timeHoverBrush) : normal; }
                finally { applying = false; }
            }
            contentPill.RegisterPropertyChangedCallback(Border.BackgroundProperty, (_, __) =>
            {
                if (applying) return;
                normal = contentPill.Background;
                Paint();
            });
            button.PointerEntered += (_, __) => { hovering = true; Paint(); };
            button.PointerExited += (_, __) => { hovering = pressed = false; Paint(); };
            button.PointerPressed += (_, __) => { pressed = true; Paint(); };
            button.PointerReleased += (_, __) => { pressed = false; Paint(); };
            button.PointerCaptureLost += (_, __) => { pressed = false; Paint(); };
            button.PointerCanceled += (_, __) => { hovering = pressed = false; Paint(); };
            button.RegisterPropertyChangedCallback(Control.IsEnabledProperty, (_, __) => Paint());
        }

        Border CreateChevronSurface(Button owner, Grid icon)
        {
            var surface = new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(12),
                Background = eyeGlassBrush, Child = icon
            };
            owner.PointerEntered += (_, __) => surface.Background = chipHoverBrush;
            owner.PointerExited += (_, __) => surface.Background = eyeGlassBrush;
            owner.Click += (_, __) => PopSpringElement(surface);
            return surface;
        }

        Action<bool, bool> CreateChevronAnimation(Grid icon)
        {
            var rotation = (RotateTransform)icon.RenderTransform;
            Storyboard? active = null;
            void SetOpen(bool open, bool animate)
            {
                double current = rotation.Angle;
                active?.Stop();
                active = null;
                double target = open ? 90 : 0;
                rotation.Angle = current;
                if (!animate || windowClosed || !animationSettings.AnimationsEnabled)
                {
                    rotation.Angle = target;
                    return;
                }
                var story = new Storyboard();
                var turn = new DoubleAnimation
                {
                    From = current, To = target, Duration = new Duration(TimeSpan.FromMilliseconds(220)),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                Storyboard.SetTarget(turn, rotation);
                Storyboard.SetTargetProperty(turn, "Angle");
                story.Children.Add(turn);
                story.Completed += (_, __) =>
                {
                    if (!ReferenceEquals(active, story)) return;
                    rotation.Angle = target;
                    story.Stop();
                    active = null;
                };
                active = story;
                story.Begin();
            }
            Closed += (_, __) => { active?.Stop(); active = null; };
            return SetOpen;
        }

        Grid CreateChevron(double angle = 0)
        {
            var icon = new Grid { Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Center, RenderTransformOrigin = new Windows.Foundation.Point(.5, .5), RenderTransform = new RotateTransform { Angle = angle }, IsHitTestVisible = false };
            icon.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
            {
                Width = 12, Height = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), "M4,2 L8,6 L4,10"),
                Stroke = subInkBrush, StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
            });
            return icon;
        }

        UIElement CreateAccordionHeader(string titleText, out Grid chevron, Action onToggle, int summaryIndex)
        {
            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(12, 12, 12, 12), Margin = new Thickness(4),
                CornerRadius = new CornerRadius(12)
            };
            var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            btn.Resources.SetResource("ButtonBackgroundPointerOver", transparent);
            btn.Resources.SetResource("ButtonBackgroundPressed", transparent);
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var title = new TextBlock { Text = titleText, FontSize = 14, LineHeight = 24, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center };
            chevron = CreateChevron();
            var chevronSurface = CreateChevronSurface(btn, chevron);

            var labels = new StackPanel { Spacing = 2 };
            labels.Children.Add(title);
            var summary = new TextBlock { FontSize = 12, Foreground = subInkBrush, TextTrimming = TextTrimming.CharacterEllipsis, Height = 18 };
            accordionSummaries[summaryIndex] = summary;
            labels.Children.Add(summary);
            Grid.SetColumn(labels, 0); grid.Children.Add(labels);
            Grid.SetColumn(chevronSurface, 1); grid.Children.Add(chevronSurface);
            btn.Content = grid;
            btn.Click += (_, __) => onToggle();
            return btn;
        }

        void EnsureAccordionExpanded(int index)
        {
            if (index == 2 ? !workSectionExpanded : expandedAccordion != index) ToggleAccordion(index);
        }

        void ToggleAccordion(int index)
        {
            if (index == 2) workSectionExpanded = !workSectionExpanded;
            else expandedAccordion = expandedAccordion == index ? 0 : index;
            for (int i = 0; i < 3; i++)
            {
                accordionStart[i] = accordionProgress[i];
                accordionTarget[i] = (i == 1 ? workSectionExpanded : expandedAccordion == i + 1) ? 1 : 0;
            }
            accordionClock.Restart();
            if (!animatingAccordion) { animatingAccordion = true; CompositionTarget.Rendering += AnimateAccordion; }
            AnimateAccordion(null, null!);
        }

        void UpdateAccordionChrome(bool markDirty = true)
        {
            if (accordionSummaries.All(summary => summary != null))
            {
                string mode = scheduleMode == "double" ? "双休" : scheduleMode == "single" ? "单休" : scheduleMode == "alternating" ? "大小周" : "自定义";
                if (markDirty) MarkFormDirty();
                accordionSummaries[1]!.Text = FormatTime(startTime).Replace(" ", "") + "–" + FormatTime(endTime).Replace(" ", "") + " · " + mode;
                accordionSummaries[0]!.Text = "金额保护 · 每月 " + payDay.Text + " 日发薪";
                var reminders = new List<string>();
                if (water.IsOn) reminders.Add("喝水 " + FormatReminderInterval(waterMinutes));
                if (walk.IsOn) reminders.Add("活动 " + FormatReminderInterval(walkMinutes));
                accordionSummaries[2]!.Text = reminders.Count == 0 ? "提醒已关闭" : string.Join(" · ", reminders);
            }
            for (int i = 0; i < 3; i++)
            {
                accordionCards[i].CornerRadius = new CornerRadius(18);
                accordionCards[i].Margin = new Thickness(0, 0, 0, 10);
                if (accordionSummaries[i] is TextBlock summary)
                {
                    summary.Height = 18 * (1 - accordionProgress[i]);
                    summary.Opacity = 1 - accordionProgress[i];
                }
            }
        }
        readonly RectangleGeometry[] accordionClips = { new(), new(), new() };
        readonly RotateTransform[] accordionRotates = { new(), new(), new() };
        void AnimateAccordion(object? sender, object args)
        {
            if (windowClosed) { CompositionTarget.Rendering -= AnimateAccordion; accordionClock.Stop(); animatingAccordion = false; return; }
            bool enabled = animationSettings.AnimationsEnabled;
            double position = enabled ? Math.Clamp(accordionClock.Elapsed.TotalMilliseconds / 260, 0, 1) : 1;
            double eased = position * position * (3 - 2 * position);
            var contents = new[] { incomeContent, restContent, careContent };
            var arrows = new[] { incomeChevron, restChevron, careChevron };
            for (int i = 0; i < 3; i++)
            {
                if (Math.Abs(accordionStart[i] - accordionTarget[i]) < 0.0001 && position < 1) continue;
                double progress = accordionStart[i] + (accordionTarget[i] - accordionStart[i]) * eased;
                accordionProgress[i] = progress;
                var content = contents[i]; var inner = (Border)content.Child;
                double width = Math.Max(1, form.ActualWidth - 32);
                ((FrameworkElement)inner.Child).Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
                double height = ((FrameworkElement)inner.Child).DesiredSize.Height + inner.Padding.Top + inner.Padding.Bottom;
                content.Visibility = progress > 0 || accordionTarget[i] > 0 ? Visibility.Visible : Visibility.Collapsed;
                inner.Height = height;
                content.Height = height * progress;
                content.Opacity = progress;
                accordionClips[i].Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, form.ActualWidth), height * progress);
                if (!ReferenceEquals(content.Clip, accordionClips[i])) content.Clip = accordionClips[i];
                arrows[i].RenderTransformOrigin = new Windows.Foundation.Point(.5, .5);
                accordionRotates[i].Angle = progress * 90;
                if (!ReferenceEquals(arrows[i].RenderTransform, accordionRotates[i])) arrows[i].RenderTransform = accordionRotates[i];
                if (position >= 1)
                {
                    content.Height = double.NaN; inner.Height = double.NaN; content.Clip = null;
                    content.Visibility = accordionTarget[i] > 0 ? Visibility.Visible : Visibility.Collapsed;
                }
            }
            UpdateAccordionChrome(markDirty: false);
            if (position >= 1) { CompositionTarget.Rendering -= AnimateAccordion; accordionClock.Stop(); animatingAccordion = false; }
        }

        void ToggleWishDetails(bool show)
        {
            if (wishDetailsHost == null) return;
            if (wishDetailsHost.XamlRoot == null)
            {
                wishDetailsProgress = wishDetailsTarget = wishDetailsStart = show ? 1 : 0;
                wishDetailsHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                return;
            }
            wishDetailsStart = wishDetailsProgress;
            wishDetailsTarget = show ? 1 : 0;
            wishDetailsHost.Visibility = Visibility.Visible;
            wishDetailsClock.Restart();
            if (!animatingWishDetails) { animatingWishDetails = true; CompositionTarget.Rendering += AnimateWishDetails; }
            AnimateWishDetails(null, null!);
        }

        void AnimateWishDetails(object? sender, object args)
        {
            bool enabled = animationSettings.AnimationsEnabled;
            double position = enabled ? Math.Clamp(wishDetailsClock.Elapsed.TotalMilliseconds / 260, 0, 1) : 1;
            double eased = position * position * (3 - 2 * position);
            double progress = wishDetailsStart + (wishDetailsTarget - wishDetailsStart) * eased;
            wishDetailsProgress = progress;
            double width = Math.Max(1, form.ActualWidth - 32);
            wishDetails.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
            double height = Math.Max(0, wishDetails.DesiredSize.Height) * progress;
            wishDetailsHost.Height = height;
            wishDetailsHost.Opacity = progress;
            wishDetailsHost.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, width, height) };
            if (position >= 1)
            {
                wishDetailsHost.Height = double.NaN; wishDetailsHost.Clip = null;
                wishDetailsHost.Opacity = 1;
                wishDetailsHost.Visibility = wishDetailsTarget > 0 ? Visibility.Visible : Visibility.Collapsed;
                CompositionTarget.Rendering -= AnimateWishDetails; wishDetailsClock.Stop(); animatingWishDetails = false;
            }
        }

        static string FormatReleaseNotes(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "包含功能改进与问题修复。";
            var lines = raw.Replace("\r\n", "\n").Split('\n');
            var cleaned = new List<string>(lines.Length);
            foreach (string rawLine in lines)
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line)) continue;
                while (line.StartsWith('#')) line = line.Substring(1).TrimStart();
                line = line.Replace("**", "").Replace("__", "").Replace("`", "");
                if (line.StartsWith("- ") || line.StartsWith("* "))
                    line = "• " + line.Substring(2).TrimStart();
                if (!string.IsNullOrEmpty(line)) cleaned.Add(line);
            }
            return cleaned.Count > 0 ? string.Join(Environment.NewLine, cleaned) : "包含功能改进与问题修复。";
        }



    }
}
