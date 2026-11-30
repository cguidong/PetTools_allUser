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
                string n = (customGoalNameBox.Text ?? "").Trim();
                string d = customGoalDatePicker.Date.HasValue
                    ? customGoalDatePicker.Date.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
                    : "";
                string start = !string.IsNullOrWhiteSpace(current.CustomGoalStartDate)
                    ? current.CustomGoalStartDate
                    : DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                bridge.PreviewCustomGoal(new CustomGoalPreview(customGoalModeEnabled, n, d, start));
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
                if (petId == "none") bridge.PreviewCompactCardWithoutPet(isCompact);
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
                bridge.PreviewShowStatsCard(showGlass);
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


    }
}
