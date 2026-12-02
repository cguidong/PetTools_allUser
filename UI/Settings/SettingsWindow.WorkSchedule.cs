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
        void BuildWorkingHoursContent()
        {
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = "默认工作时间", FontSize = 13, Foreground = inkBrush, Margin = new Thickness(0, 0, 0, 4) });
            panel.Children.Add(new TextBlock { Text = "工作日默认使用此时间。", FontSize = 12, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var startCol = new StackPanel { Spacing = 4 };
            startCol.Children.Add(new TextBlock { Text = "上班", FontSize = 12, LineHeight = 20, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, Foreground = subInkBrush });
            startTimeDisplay = new TextBlock { Text = FormatTime(startTime), FontFamily = AppTypography.Numeric, FontSize = 17, IsTextScaleFactorEnabled = false, VerticalAlignment = VerticalAlignment.Center, FontWeight = Microsoft.UI.Text.FontWeights.Medium, Foreground = inkBrush, HorizontalAlignment = HorizontalAlignment.Center };
            var startBtn = CreateTimeButton(startTimeDisplay, true);
            startCol.Children.Add(startBtn);
            Grid.SetColumn(startCol, 0); grid.Children.Add(startCol);

            var endCol = new StackPanel { Spacing = 4 };
            endCol.Children.Add(new TextBlock { Text = "下班", FontSize = 12, LineHeight = 20, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, Foreground = subInkBrush });
            endTimeDisplay = new TextBlock { Text = FormatTime(endTime), FontFamily = AppTypography.Numeric, FontSize = 17, IsTextScaleFactorEnabled = false, VerticalAlignment = VerticalAlignment.Center, FontWeight = Microsoft.UI.Text.FontWeights.Medium, Foreground = inkBrush, HorizontalAlignment = HorizontalAlignment.Center };
            var endBtn = CreateTimeButton(endTimeDisplay, false);
            endCol.Children.Add(endBtn);
            Grid.SetColumn(endCol, 1); grid.Children.Add(endCol);

            panel.Children.Add(grid);
            var lunchSection = new StackPanel { Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
            lunchSection.Children.Add(new Border { Height = 1, Background = dividerBrush, Margin = new Thickness(0, 0, 0, 4), IsHitTestVisible = false });
            lunchSection.Children.Add(new TextBlock { Text = "午休", FontSize = 13, Foreground = inkBrush });
            var lunchTimes = new Grid { ColumnSpacing = 12 };
            lunchTimes.ColumnDefinitions.Add(new ColumnDefinition()); lunchTimes.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < 2; i++)
            {
                bool first = i == 0;
                var column = new StackPanel { Spacing = 4 };
                column.Children.Add(new TextBlock { Text = first ? "开始" : "结束", FontSize = 12, Foreground = subInkBrush });
                var display = new TextBlock { Text = FormatTime(first ? lunchStart : lunchEnd), FontFamily = AppTypography.Numeric, FontSize = 17, IsTextScaleFactorEnabled = false, FontWeight = Microsoft.UI.Text.FontWeights.Medium, Foreground = inkBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                var button = new Button { Height = 36, CornerRadius = new CornerRadius(8), Background = inputBackgroundBrush, BorderThickness = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Content = display };
                button.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush); button.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, first ? "午休开始时间" : "午休结束时间");
                UiTypography.Preserve(button);
                button.Click += (_, __) => ShowTimeWheelCore(button, display, false, false, null, 0,
                    value => { if (first) lunchStart = value; else lunchEnd = value; }, first ? lunchStart : lunchEnd);
                column.Children.Add(button); Grid.SetColumn(column, i); lunchTimes.Children.Add(column);
            }
            lunchSection.Children.Add(lunchTimes);
            panel.Children.Add(lunchSection);
            dayTimeSection = new StackPanel { Spacing = 8, Margin = new Thickness(0, 4, 0, 0), VerticalAlignment = VerticalAlignment.Top };
            dayTimeSection.Children.Add(new Border { Height = 1, Background = dividerBrush, Margin = new Thickness(0, 6, 0, 4), IsHitTestVisible = false });
            var dayHeader = new Grid { ColumnSpacing = 8 };
            dayHeader.ColumnDefinitions.Add(new ColumnDefinition()); dayHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); dayHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            dayHeader.Children.Add(new TextBlock { Text = "按星期单独设置", FontSize = 13, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center });
            dayTimeSummary = new TextBlock { FontSize = 12, Foreground = subInkBrush, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(dayTimeSummary, 1); dayHeader.Children.Add(dayTimeSummary);
            dayTimeChevron = CreateChevron();
            var dayHeaderButton = new Button { Content = dayHeader, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(0), MinHeight = 32, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            var dayArrowSurface = CreateChevronSurface(dayHeaderButton, dayTimeChevron);
            Grid.SetColumn(dayArrowSurface, 2); dayHeader.Children.Add(dayArrowSurface);
            dayHeaderButton.Resources.SetResource("ButtonBackgroundPointerOver", dayHeaderButton.Background);
            dayHeaderButton.Resources.SetResource("ButtonBackgroundPressed", dayHeaderButton.Background);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(dayHeaderButton, "按星期设置时段，展开或收起");
            dayHeaderButton.Click += (_, __) => { dayTimeExpanded = !dayTimeExpanded; RefreshDayTimeEditor(); };
            dayTimeSection.Children.Add(dayHeaderButton);
            dayTimeEditor = new StackPanel();
            dayTimeDayBar = new Grid { ColumnSpacing = 5, Margin = new Thickness(0, 0, 0, 10) };
            dayTimeEditor.Children.Add(dayTimeDayBar);
            var dayRow = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 0, 0, 8) };
            dayRow.ColumnDefinitions.Add(new ColumnDefinition()); dayRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            dayTimeSwitchLabel = new TextBlock { Text = "使用单独时间", FontSize = 13, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center };
            dayRow.Children.Add(dayTimeSwitchLabel);
            dayTimeSwitch = CreateGreenSwitch(dayTimeEnabled);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(dayTimeSwitch, "所选星期使用单独时间，关闭后使用默认工作时间");
            dayTimeSwitch.Toggled += (_, __) => { if (loadingSchedule) return; dayTimeEnabled = dayTimeSwitch.IsOn; RememberDayTime(); RefreshDayTimeEditor(); };
            Grid.SetColumn(dayTimeSwitch, 1); dayRow.Children.Add(dayTimeSwitch); dayTimeEditor.Children.Add(dayRow);
            dayTimeTimes = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 0, 0, 8) };
            dayTimeTimes.ColumnDefinitions.Add(new ColumnDefinition()); dayTimeTimes.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < 2; i++)
            {
                bool first = i == 0;
                var column = new StackPanel { Spacing = 4 };
                var timeLabel = new TextBlock { FontSize = 12, Foreground = subInkBrush };
                if (first) dayTimeStartLabel = timeLabel; else dayTimeEndLabel = timeLabel;
                column.Children.Add(timeLabel);
                var display = new TextBlock { FontFamily = AppTypography.Numeric, FontSize = 17, IsTextScaleFactorEnabled = false, FontWeight = Microsoft.UI.Text.FontWeights.Medium, Foreground = inkBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                if (first) dayTimeStartDisplay = display; else dayTimeEndDisplay = display;
                var button = new Button { Height = 36, CornerRadius = new CornerRadius(8), Background = inputBackgroundBrush, BorderThickness = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Content = display };
                button.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush); button.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, first ? "所选星期上班时间" : "所选星期下班时间");
                UiTypography.Preserve(button);
                button.Click += (_, __) => ShowTimeWheelCore(button, display, false, false, null, 0,
                    value => { if (first) dayTimeStart = value; else dayTimeEnd = value; RememberDayTime(); }, first ? dayTimeStart : dayTimeEnd);
                column.Children.Add(button); Grid.SetColumn(column, i); dayTimeTimes.Children.Add(column);
            }
            dayTimeTimesReveal = new Border { Child = dayTimeTimes, Visibility = Visibility.Collapsed };
            dayTimeEditor.Children.Add(dayTimeTimesReveal);
            dayTimeEditor.Children.Add(new TextBlock { Text = "开启后，这一天使用单独时间。", FontSize = 12, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap });
            dayTimeSection.Children.Add(dayTimeEditor);
            dayTimeReveal = new Border { Child = dayTimeSection, Visibility = Visibility.Collapsed, Opacity = 0 };
            panel.Children.Add(dayTimeReveal);
            RefreshScheduleEditor();
            workingHoursContent = panel;
        }

        void RememberSchedule()
        {
            if (scheduleMode.Length == 0) return;
            RememberDayTime();
            var profile = workSchedules.FirstOrDefault(p => p.Mode == scheduleMode);
            if (profile == null) { profile = new OffWorkWidget.WorkScheduleProfile { Mode = scheduleMode }; workSchedules.Add(profile); }
            profile.Start = startTime.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
            profile.End = endTime.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
            profile.SaturdayEnabled = false;
            profile.DayTimes = dayTimes.Select(d => new OffWorkWidget.DayWorkTime { Day = d.Day, Enabled = d.Enabled, Start = d.Start, End = d.End }).ToList();
        }

        void RememberDayTime()
        {
            var day = dayTimes.FirstOrDefault(d => d.Day == editingDay);
            if (day == null)
            {
                if (!dayTimeEnabled) return;
                day = new OffWorkWidget.DayWorkTime { Day = editingDay }; dayTimes.Add(day);
            }
            day.Enabled = dayTimeEnabled;
            day.Start = dayTimeStart.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
            day.End = dayTimeEnd.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
        }

        void LoadDayTime()
        {
            var day = dayTimes.FirstOrDefault(d => d.Day == editingDay);
            dayTimeEnabled = day?.Enabled == true;
            dayTimeStart = TimeSpan.TryParseExact(day?.Start, @"hh\:mm", CultureInfo.InvariantCulture, out TimeSpan savedStart) ? savedStart : startTime;
            dayTimeEnd = TimeSpan.TryParseExact(day?.End, @"hh\:mm", CultureInfo.InvariantCulture, out TimeSpan savedEnd) ? savedEnd : endTime;
        }

        bool CanSetDayTime(int day)
        {
            int restMask = scheduleMode == "alternating" ? AlternatingWeekMask()
                : weekdays.Count == 7 ? weekdays.Select((d, i) => d.IsChecked == true ? 1 << i : 0).Sum() : current.RestDays;
            return (restMask & (1 << day)) == 0;
        }

        void RefreshDayTimeEditor()
        {
            if (dayTimeSection == null || dayTimeTimes == null) return;
            if (scheduleMode == "double") { UpdateDayTimeReveal(false); return; }
            var available = Enumerable.Range(0, 7).Where(CanSetDayTime).OrderBy(d => (d + 6) % 7).ToList();
            if (scheduleMode != "double" && available.Count > 0 && !CanSetDayTime(editingDay))
            { RememberDayTime(); editingDay = available.OrderBy(d => (d + 6) % 7).First(); LoadDayTime(); }
            bool selectable = available.Count > 0 && CanSetDayTime(editingDay);
            dayTimeTimesReveal.IsHitTestVisible = selectable && dayTimeEnabled;
            int count = dayTimes.Count(d => d.Enabled && CanSetDayTime(d.Day));
            dayTimeSummary.Text = available.Count == 0 ? "无每周工作日" : count == 0 ? "按需设置" : count + " 天已设置";
            loadingSchedule = true;
            try
            {
                if (!dayTimeDayButtons.Select(b => b.Day).SequenceEqual(available))
                {
                    dayTimeDayBar.Children.Clear();
                    dayTimeDayBar.ColumnDefinitions.Clear();
                    dayTimeDayButtons.Clear();
                    string[] shortNames = { "周日", "周一", "周二", "周三", "周四", "周五", "周六" };
                    for (int idx = 0; idx < available.Count; idx++)
                    {
                        int day = available[idx];
                        dayTimeDayBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        var lbl = new TextBlock
                        {
                            Text = shortNames[day],
                            FontSize = 12,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        var dot = new Microsoft.UI.Xaml.Shapes.Ellipse
                        {
                            Width = 4, Height = 4,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Bottom,
                            Margin = new Thickness(0, 0, 0, 3.5),
                            CenterPoint = new System.Numerics.Vector3(2f, 2f, 0f),
                            Opacity = 0,
                            Scale = new System.Numerics.Vector3(0.25f, 0.25f, 1f),
                            IsHitTestVisible = false
                        };
                        var pillContent = new Grid
                        {
                            Height = 30,
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        pillContent.Children.Add(lbl);
                        pillContent.Children.Add(dot);
                        var dayBtn = new Button
                        {
                            Content = pillContent,
                            Height = 32,
                            MinWidth = 0,
                            Padding = new Thickness(0),
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                            HorizontalContentAlignment = HorizontalAlignment.Stretch,
                            VerticalContentAlignment = VerticalAlignment.Center,
                            CornerRadius = new CornerRadius(8),
                            BorderThickness = new Thickness(0)
                        };
                        dayBtn.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
                        dayBtn.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
                        dayBtn.Click += (_, __) => { if (loadingSchedule) return; PopSoftPill(dayBtn); RememberDayTime(); editingDay = day; LoadDayTime(); RefreshDayTimeEditor(); };
                        Grid.SetColumn(dayBtn, idx);
                        dayTimeDayBar.Children.Add(dayBtn);
                        dayTimeDayButtons.Add((day, dayBtn, lbl, dot));
                    }
                }
                var transparentBorder = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                bool animateDot = root.IsLoaded && animationSettings.AnimationsEnabled;
                var dotOpacityDuration = TimeSpan.FromMilliseconds(animateDot ? 200 : 0);
                var dotMotionDuration = TimeSpan.FromMilliseconds(animateDot ? 220 : 0);
                foreach (var (day, btn, lbl, dot) in dayTimeDayButtons)
                {
                    bool isSel = selectable && day == editingDay;
                    bool hasCustom = dayTimes.Any(d => d.Day == day && d.Enabled);
                    btn.Background = isSel ? restPresetSelectionBrush : inputBackgroundBrush;
                    btn.BorderThickness = new Thickness(1);
                    btn.BorderBrush = isSel ? restPresetBorderBrush : transparentBorder;
                    btn.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
                    btn.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
                    btn.Resources.SetResource("ButtonBorderBrushPointerOver", isSel ? restPresetBorderBrush : transparentBorder);
                    btn.Resources.SetResource("ButtonBorderBrushPressed", isSel ? restPresetBorderBrush : transparentBorder);
                    lbl.Foreground = inkBrush;
                    lbl.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
                    if (!animateDot)
                    {
                        if (lbl.TranslationTransition != null) lbl.TranslationTransition = null;
                    }
                    else if (lbl.TranslationTransition == null || lbl.TranslationTransition.Duration != dotMotionDuration)
                        lbl.TranslationTransition = new Vector3Transition { Duration = dotMotionDuration };
                    var targetLabelOffset = hasCustom ? new System.Numerics.Vector3(0f, -3f, 0f) : System.Numerics.Vector3.Zero;
                    if (System.Numerics.Vector3.DistanceSquared(lbl.Translation, targetLabelOffset) > 0.001f)
                        lbl.Translation = targetLabelOffset;
                    dot.Fill = accentBlue;
                    if (!animateDot)
                    {
                        if (dot.OpacityTransition != null) dot.OpacityTransition = null;
                        if (dot.ScaleTransition != null) dot.ScaleTransition = null;
                    }
                    else
                    {
                        if (dot.OpacityTransition == null || dot.OpacityTransition.Duration != dotOpacityDuration)
                            dot.OpacityTransition = new ScalarTransition { Duration = dotOpacityDuration };
                        if (dot.ScaleTransition == null || dot.ScaleTransition.Duration != dotMotionDuration)
                            dot.ScaleTransition = new Vector3Transition { Duration = dotMotionDuration };
                    }
                    double targetDotOpacity = hasCustom ? 1.0 : 0.0;
                    if (Math.Abs(dot.Opacity - targetDotOpacity) > 0.001)
                        dot.Opacity = targetDotOpacity;
                    var targetDotScale = hasCustom ? System.Numerics.Vector3.One : new System.Numerics.Vector3(0.25f, 0.25f, 1f);
                    if (System.Numerics.Vector3.DistanceSquared(dot.Scale, targetDotScale) > 0.001f)
                        dot.Scale = targetDotScale;
                }
                dayTimeSwitch.IsEnabled = selectable; dayTimeSwitch.IsOn = selectable && dayTimeEnabled;
            }
            finally { loadingSchedule = false; }
            string name = new[] { "周日", "周一", "周二", "周三", "周四", "周五", "周六" }[editingDay];
            dayTimeSwitchLabel.Text = name + "使用单独时间";
            dayTimeStartLabel.Text = name + "上班"; dayTimeEndLabel.Text = name + "下班";
            dayTimeStartDisplay.Text = FormatTime(dayTimeStart); dayTimeEndDisplay.Text = FormatTime(dayTimeEnd);
            UpdateDayTimeReveal(true);
        }

        void UpdateDayTimeReveal(bool visible)
        {
            if (dayTimeReveal == null) return;
            double contentWidth = Math.Max(1, dayTimeSection.ActualWidth > 0 ? dayTimeSection.ActualWidth : form.ActualWidth - 32);
            double previousTimesFrom = dayTimeTimesFrom, previousTimesOpacity = dayTimeTimesOpacityFrom;
            dayTimeTimesFrom = dayTimeTimesReveal.Visibility == Visibility.Collapsed ? 0
                : double.IsNaN(dayTimeTimesReveal.Height) ? dayTimeTimesReveal.ActualHeight : dayTimeTimesReveal.Height;
            dayTimeTimesOpacityFrom = dayTimeTimesReveal.Visibility == Visibility.Collapsed ? 0 : dayTimeTimesReveal.Opacity;
            dayTimeTimes.Measure(new Windows.Foundation.Size(contentWidth, double.PositiveInfinity));
            dayTimeTimesTo = CanSetDayTime(editingDay) && dayTimeEnabled ? dayTimeTimes.DesiredSize.Height : 0;
            dayTimeTimesReveal.Visibility = Visibility.Visible;
            dayTimeTimesReveal.Height = dayTimeTimesTo;
            double fullHeight = double.IsNaN(dayTimeSection.Height) ? dayTimeSection.ActualHeight : dayTimeSection.Height;
            if (visible)
            {
                if (dayTimeEditor.Visibility == Visibility.Collapsed) dayTimeEditor.Opacity = 0;
                dayTimeEditor.Visibility = Visibility.Visible;
                dayTimeSection.Height = double.NaN;
                dayTimeSection.Measure(new Windows.Foundation.Size(contentWidth, double.PositiveInfinity));
                fullHeight = dayTimeSection.DesiredSize.Height;
            }
            dayTimeTimesReveal.Height = dayTimeTimesFrom;
            double headerHeight = ((FrameworkElement)dayTimeSection.Children[0]).DesiredSize.Height
                + ((FrameworkElement)dayTimeSection.Children[1]).DesiredSize.Height + dayTimeSection.Spacing
                + dayTimeSection.Margin.Top + dayTimeSection.Margin.Bottom;
            double height = visible ? dayTimeExpanded ? fullHeight : headerHeight : 0, opacity = visible ? 1 : 0;
            double editorOpacity = visible && dayTimeExpanded ? 1 : 0;
            dayTimeEditor.IsHitTestVisible = editorOpacity > 0;
            double angle = dayTimeExpanded ? 90 : 0;
            if (animatingDayTimeReveal && Math.Abs(height - dayTimeRevealTargetHeight) < .5 && opacity == dayTimeRevealTargetOpacity && angle == dayTimeArrowTarget && editorOpacity == dayTimeEditorTargetOpacity && Math.Abs(dayTimeTimesTo - dayTimeTimesFrom) < .5)
            {
                dayTimeTimesFrom = previousTimesFrom; dayTimeTimesOpacityFrom = previousTimesOpacity;
                dayTimeSection.Height = Math.Max(0, fullHeight - dayTimeSection.Margin.Top - dayTimeSection.Margin.Bottom);
                return;
            }
            double currentHeight = animatingDayTimeReveal ? dayTimeRevealHeight : dayTimeReveal.Visibility == Visibility.Collapsed ? 0 : dayTimeReveal.ActualHeight;
            dayTimeRevealStartHeight = currentHeight; dayTimeRevealTargetHeight = height;
            dayTimeRevealStartOpacity = dayTimeReveal.Opacity; dayTimeRevealTargetOpacity = opacity;
            dayTimeEditorStartOpacity = dayTimeEditor.Opacity; dayTimeEditorTargetOpacity = editorOpacity;
            dayTimeArrowStart = (dayTimeChevron.RenderTransform as RotateTransform)?.Angle ?? 0; dayTimeArrowTarget = angle;
            dayTimeReveal.IsHitTestVisible = visible;
            if (!root.IsLoaded || !animationSettings.AnimationsEnabled || (Math.Abs(height - currentHeight) < .5 && Math.Abs(opacity - dayTimeReveal.Opacity) < .01 && Math.Abs(editorOpacity - dayTimeEditor.Opacity) < .01 && Math.Abs(dayTimeTimesTo - dayTimeTimesFrom) < .5))
            { FinishDayTimeReveal(); return; }
            dayTimeSection.Height = Math.Max(0, fullHeight - dayTimeSection.Margin.Top - dayTimeSection.Margin.Bottom);
            dayTimeReveal.Visibility = Visibility.Visible;
            dayTimeRevealClock.Restart();
            if (!animatingDayTimeReveal) { animatingDayTimeReveal = true; CompositionTarget.Rendering += AnimateDayTimeReveal; }
            AnimateDayTimeReveal(null, null!);
        }

        void AnimateDayTimeReveal(object? sender, object args)
        {
            if (windowClosed) { FinishDayTimeReveal(); return; }
            double position = animationSettings.AnimationsEnabled ? Math.Clamp(dayTimeRevealClock.Elapsed.TotalMilliseconds / 260, 0, 1) : 1;
            double inv = 1 - position;
            double eased = 1 - inv * inv * inv;
            dayTimeRevealHeight = dayTimeRevealStartHeight + (dayTimeRevealTargetHeight - dayTimeRevealStartHeight) * eased;
            double opacity = dayTimeRevealStartOpacity + (dayTimeRevealTargetOpacity - dayTimeRevealStartOpacity) * eased;
            dayTimeReveal.Height = dayTimeRevealHeight; dayTimeReveal.Opacity = opacity;
            dayTimeEditor.Opacity = dayTimeEditorStartOpacity + (dayTimeEditorTargetOpacity - dayTimeEditorStartOpacity) * eased;
            double timesHeight = dayTimeTimesFrom + (dayTimeTimesTo - dayTimeTimesFrom) * eased;
            dayTimeTimesReveal.Height = timesHeight;
            dayTimeTimesReveal.Opacity = dayTimeTimesOpacityFrom + ((dayTimeTimesTo > 0 ? 1 : 0) - dayTimeTimesOpacityFrom) * eased;
            dayTimeTimesClip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, dayTimeSection.ActualWidth), Math.Max(0, timesHeight));
            dayTimeTimesReveal.Clip = dayTimeTimesClip;
            dayTimeReveal.Margin = new Thickness(0, 10 * opacity, 0, 0);
            dayTimeRevealClip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, form.ActualWidth - 32), Math.Max(0, dayTimeRevealHeight));
            dayTimeReveal.Clip = dayTimeRevealClip;
            if (dayTimeChevron.RenderTransform is RotateTransform rt)
                rt.Angle = dayTimeArrowStart + (dayTimeArrowTarget - dayTimeArrowStart) * eased;
            else
                dayTimeChevron.RenderTransform = new RotateTransform { Angle = dayTimeArrowStart + (dayTimeArrowTarget - dayTimeArrowStart) * eased };
            if (position >= 1) FinishDayTimeReveal();
        }

        void FinishDayTimeReveal()
        {
            CompositionTarget.Rendering -= AnimateDayTimeReveal; animatingDayTimeReveal = false; dayTimeRevealClock.Stop();
            if (windowClosed) return;
            dayTimeReveal.Visibility = dayTimeRevealTargetOpacity > 0 ? Visibility.Visible : Visibility.Collapsed;
            dayTimeReveal.Opacity = dayTimeRevealTargetOpacity; dayTimeReveal.Height = double.NaN;
            dayTimeReveal.Margin = new Thickness(0, 10 * dayTimeRevealTargetOpacity, 0, 0); dayTimeReveal.Clip = null; dayTimeSection.Height = double.NaN;
            dayTimeTimesReveal.Visibility = dayTimeTimesTo > 0 ? Visibility.Visible : Visibility.Collapsed;
            dayTimeTimesReveal.Height = double.NaN; dayTimeTimesReveal.Clip = null;
            dayTimeTimesReveal.Opacity = dayTimeTimesTo > 0 ? 1 : 0;
            dayTimeEditor.Opacity = dayTimeEditorTargetOpacity;
            dayTimeEditor.Visibility = dayTimeEditorTargetOpacity > 0 ? Visibility.Visible : Visibility.Collapsed;
            if (dayTimeChevron.RenderTransform is RotateTransform rt) rt.Angle = dayTimeArrowTarget;
            else dayTimeChevron.RenderTransform = new RotateTransform { Angle = dayTimeArrowTarget };
        }

        void LoadSchedule(string mode)
        {
            scheduleMode = mode;
            var profile = workSchedules.FirstOrDefault(p => p.Mode == mode);
            dayTimes.Clear();
            if (profile != null)
            {
                startTime = OffWorkWidget.Logic.Time(profile.Start); endTime = OffWorkWidget.Logic.Time(profile.End);
                for (int day = 0; day < 7; day++)
                {
                    var value = OffWorkWidget.Logic.DayTime(profile, day);
                    if (value != null) dayTimes.Add(new OffWorkWidget.DayWorkTime { Day = value.Day, Enabled = value.Enabled, Start = value.Start, End = value.End });
                }
            }
            dayTimeExpanded = mode != "double";
            LoadDayTime();
        }

        void SwitchScheduleMode(string mode)
        {
            if (scheduleMode == mode) return;
            MarkFormDirty();
            RememberSchedule(); RunWithoutDirtyTracking(() => LoadSchedule(mode));
        }

        void RefreshScheduleEditor()
        {
            if (dayTimeTimes == null) return;
            startTimeDisplay.Text = FormatTime(startTime); endTimeDisplay.Text = FormatTime(endTime);
            RefreshDayTimeEditor();
        }

        Button CreateTimeButton(TextBlock label, bool isStart)
        {
            var btn = new Button
            {
                Height = 36,
                CornerRadius = new CornerRadius(8),
                Background = inputBackgroundBrush,
                BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Content = label
            };

            btn.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
            btn.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
            UiTypography.Preserve(btn);

            btn.Click += (_, __) =>
            {
                ShowTimeWheel(btn, label, isStart);
            };
            return btn;
        }

        static string FormatAmountDuration(int seconds) => $"{seconds / 60:00} : {seconds % 60:00}";


        static string FormatTime(TimeSpan t) => $"{t.Hours:00} : {t.Minutes:00}";


        int AlternatingWeekMask() => OffWorkWidget.Logic.RestDaysForWeek(DateTime.Today,
            new OffWorkWidget.Settings { AlternatingWeekends = true, DoubleRestWeekStart = doubleRestWeekStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });

        void SetWeek(int mask, bool alternating = false)
        {
            int count = OffWorkWidget.Logic.RestDayCount(mask);
            if (!alternating && count == 1) singleRestDays = mask;
            if (!alternating && count == 2) doubleRestDays = mask;
            SwitchScheduleMode(alternating ? "alternating" : count == 2 ? "double" : count == 1 ? "single" : "custom");
            dayTimeExpanded = scheduleMode != "double";
            alternatingWeekends = alternating;
            settingRestPreset = true;
            try { for (int i = 0; i < weekdays.Count; i++) weekdays[i].IsChecked = (mask & (1 << i)) != 0; }
            finally { settingRestPreset = false; }
            customRestPreset = false;
            UpdateRestPresets();
        }

        void UpdateRestPresetIndicator(int choice, bool animate = true)
        {
            if (restPresetIndicator == null || restPresetTrack == null || choice < 0 || choice >= restPresetButtons.Count) return;
            var button = restPresetButtons[choice];
            if (button.ActualWidth <= 0) return;
            double x = button.TransformToVisual(restPresetTrack).TransformPoint(default).X;
            bool initialized = !double.IsNaN(restPresetTargetX);
            bool changed = !initialized || Math.Abs(x - restPresetTargetX) > .1;
            restPresetIndicator.Width = button.ActualWidth;
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(restPresetIndicator);
            if (!animate || !initialized || !root.IsLoaded || !animationSettings.AnimationsEnabled)
            {
                visual.StopAnimation("Scale");
                visual.Scale = System.Numerics.Vector3.One;
                visual.StopAnimation("Translation.X");
                visual.Properties.InsertVector3("Translation", new System.Numerics.Vector3((float)x, 0, 0));
            }
            else if (changed)
            {
                var easing = visual.Compositor.CreateCubicBezierEasingFunction(new System.Numerics.Vector2(.33f, 0), new System.Numerics.Vector2(.67f, 1));
                var travel = visual.Compositor.CreateScalarKeyFrameAnimation();
                travel.Duration = TimeSpan.FromMilliseconds(240);
                travel.InsertExpressionKeyFrame(0, "this.StartingValue");
                travel.InsertKeyFrame(1, (float)x, easing);
                visual.StartAnimation("Translation.X", travel);
                // Squash inward around the centre; never grow beyond the segment.
                visual.CenterPoint = new System.Numerics.Vector3((float)button.ActualWidth / 2, (float)button.ActualHeight / 2, 0);
                var bounce = visual.Compositor.CreateVector3KeyFrameAnimation();
                bounce.Duration = travel.Duration;
                bounce.InsertExpressionKeyFrame(0, "this.StartingValue");
                if (Math.Abs(x - restPresetTargetX) <= button.ActualWidth * 1.5)
                {
                    // Short moves need only a gentle single compression.
                    bounce.InsertKeyFrame(.25f, new System.Numerics.Vector3(.985f, .93f, 1));
                }
                else
                {
                    bounce.InsertKeyFrame(.15f, new System.Numerics.Vector3(.93f, .78f, 1));
                    bounce.InsertKeyFrame(.62f, System.Numerics.Vector3.One);
                    bounce.InsertKeyFrame(.8f, new System.Numerics.Vector3(.96f, .9f, 1));
                }
                bounce.InsertKeyFrame(1, System.Numerics.Vector3.One);
                visual.StartAnimation("Scale", bounce);
            }
            restPresetTargetX = x;
        }
        void UpdateRestPresets()
        {
            if (weekdays.Count != 7 || restPresetButtons.Count != 4) return;
            int mask = weekdays.Select((day, index) => day.IsChecked == true ? 1 << index : 0).Sum();
            int count = OffWorkWidget.Logic.RestDayCount(mask);
            int choice = alternatingWeekends ? 2 : customRestPreset ? 3 : count == 2 ? 0 : count == 1 ? 1 : 3;
            restWeekHint.Text = alternatingWeekends ? "选中的是本周休息日。" : "选择休息日";
            for (int i = 0; i < restPresetButtons.Count; i++)
            {
                var preset = restPresetButtons[i]; bool selected = i == choice;
                preset.IsChecked = selected;
                preset.Foreground = inkBrush;
            }
            UpdateRestPresetIndicator(choice);
            UpdateAlternatingWeekReveal(alternatingWeekends);
            RefreshScheduleEditor();
        }

        void UpdateAlternatingWeekReveal(bool show)
        {
            if (alternatingWeekReveal == null || alternatingWeekShown == show) return;
            alternatingWeekShown = show;
            if (!root.IsLoaded || !animationSettings.AnimationsEnabled)
            {
                FinishAlternatingWeekReveal(show);
                return;
            }
            double width = Math.Max(1, form.ActualWidth - 32);
            alternatingWeekRow.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
            restRowNaturalHeight = Math.Max(1, alternatingWeekRow.DesiredSize.Height);
            double fromHeight = animatingRestRow ? restRowHeight
                : alternatingWeekReveal.Visibility == Visibility.Visible ? alternatingWeekReveal.ActualHeight : 0;
            restRowFromHeight = Math.Clamp(fromHeight, 0, restRowNaturalHeight);
            restRowToHeight = show ? restRowNaturalHeight : 0;
            restRowFromOpacity = animatingRestRow
                ? alternatingWeekReveal.Opacity
                : alternatingWeekReveal.Visibility == Visibility.Visible ? alternatingWeekReveal.Opacity : 0;
            restRowToOpacity = show ? 1 : 0;
            alternatingWeekReveal.Visibility = Visibility.Visible;
            alternatingWeekReveal.Height = restRowFromHeight;
            alternatingWeekReveal.Opacity = restRowFromOpacity;
            alternatingWeekReveal.Margin = new Thickness(0, 0, 0, 10 * restRowFromHeight / restRowNaturalHeight);
            alternatingWeekReveal.IsHitTestVisible = show;
            restRowClip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, form.ActualWidth), restRowFromHeight);
            alternatingWeekReveal.Clip = restRowClip;
            restRowClock.Restart();
            if (!animatingRestRow) { animatingRestRow = true; CompositionTarget.Rendering += AnimateAlternatingWeekReveal; }
            AnimateAlternatingWeekReveal(null, null!);
        }

        void AnimateAlternatingWeekReveal(object? sender, object args)
        {
            if (windowClosed) { CompositionTarget.Rendering -= AnimateAlternatingWeekReveal; animatingRestRow = false; restRowClock.Stop(); return; }
            double position = animationSettings.AnimationsEnabled ? Math.Clamp(restRowClock.Elapsed.TotalMilliseconds / 260, 0, 1) : 1;
            double remaining = 1 - position;
            double eased = 1 - remaining * remaining * remaining;
            restRowHeight = restRowFromHeight + (restRowToHeight - restRowFromHeight) * eased;
            alternatingWeekReveal.Height = restRowHeight;
            alternatingWeekReveal.Opacity = restRowFromOpacity + (restRowToOpacity - restRowFromOpacity) * eased;
            alternatingWeekReveal.Margin = new Thickness(0, 0, 0, 10 * restRowHeight / restRowNaturalHeight);
            restRowClip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, form.ActualWidth), Math.Max(0, restRowHeight));
            if (position >= 1) FinishAlternatingWeekReveal(restRowToHeight > 0);
        }

        void FinishAlternatingWeekReveal(bool show)
        {
            CompositionTarget.Rendering -= AnimateAlternatingWeekReveal;
            animatingRestRow = false; restRowClock.Stop(); alternatingWeekShown = show;
            alternatingWeekReveal.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            alternatingWeekReveal.Height = show ? double.NaN : 0;
            alternatingWeekReveal.Opacity = show ? 1 : 0;
            alternatingWeekReveal.Margin = new Thickness(0, 0, 0, show ? 10 : 0);
            alternatingWeekReveal.Clip = null;
            alternatingWeekReveal.IsHitTestVisible = show;
            restWeekHint.Opacity = 1;
        }

        internal void PruneExpiredAdjustments()
        {
            RenderAdjustments();
        }

        void RenderAdjustments()
        {
            // Past make-up days have already taken effect; remove them instead
            // of leaving stale rows for the user to clean up by hand.
            string todayKey = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string keepFromKey = DateTime.Today.AddDays(-20).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            adjustments.RemoveAll(a => string.CompareOrdinal(a.Date, keepFromKey) < 0);
            adjustmentRows.Children.Clear();
            var ordered = adjustments.Where(a => string.CompareOrdinal(a.Date, todayKey) >= 0).OrderBy(a => a.Date, StringComparer.Ordinal).ToList();
            adjustmentSummary.Text = ordered.Count == 0 ? "按需设置" : $"{ordered.Count} 天已调整";
            for (int i = 0; i < ordered.Count;)
            {
                if (!DateTime.TryParseExact(ordered[i].Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime first))
                {
                    i++;
                    continue;
                }
                int j = i; DateTime last = first;
                while (j + 1 < ordered.Count && ordered[j + 1].IsWorkday == ordered[i].IsWorkday &&
                       DateTime.TryParseExact(ordered[j + 1].Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime nextDay) &&
                       nextDay == last.AddDays(1)) { j++; last = last.AddDays(1); }
                string low = ordered[i].Date, high = ordered[j].Date;
                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var txt = new TextBlock { Text = low + (low == high ? "" : " 至 " + high) + (ordered[i].IsWorkday ? "  上班" : "  休息"), FontSize = 13, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center };
                row.ColumnSpacing = 10;
                txt.TextWrapping = TextWrapping.Wrap;
                var del = new Button
                {
                    Content = "撤销安排", Height = 30, MinWidth = 0, FontSize = 12,
                    Padding = new Thickness(10, 2, 10, 2), CornerRadius = new CornerRadius(8),
                    BorderThickness = new Thickness(0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    Foreground = subInkBrush, VerticalAlignment = VerticalAlignment.Center
                };
                del.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
                del.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
                del.Resources.SetResource("ButtonForegroundPointerOver", inkBrush);
                del.Resources.SetResource("ButtonForegroundPressed", inkBrush);
                ToolTipService.SetToolTip(del, "删除此条调休");
                del.Click += (_, __) => { adjustments.RemoveAll(a => string.CompareOrdinal(a.Date, low) >= 0 && string.CompareOrdinal(a.Date, high) <= 0); MarkFormDirty(); RenderAdjustments(); };
                Grid.SetColumn(txt, 0); row.Children.Add(txt);
                Grid.SetColumn(del, 1); row.Children.Add(del);
                adjustmentRows.Children.Add(row);
                i = j + 1;
            }
            refreshAdjustmentReveal?.Invoke();
        }


    }
}
