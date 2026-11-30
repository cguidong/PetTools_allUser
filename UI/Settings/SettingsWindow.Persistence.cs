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
        Border CreateCardBorder(Thickness? padding = null)
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(16),
                Background = cardBackgroundBrush,
                Padding = padding ?? new Thickness(16),
                Margin = new Thickness(0, 0, 0, 10)
            };
            cardBorders.Add(card);
            return card;
        }

        static void HideTextBoxClearButton(TextBox box)
        {
            box.ApplyTemplate();
            var pending = new Queue<DependencyObject>(); pending.Enqueue(box);
            while (pending.Count > 0)
            {
                var node = pending.Dequeue();
                if (node is FrameworkElement clear && clear.Name == "DeleteButton")
                {
                    clear.Width = clear.MinWidth = clear.MaxWidth = 0;
                    clear.IsHitTestVisible = false;
                }
                else if (node is FrameworkElement content && (content.Name == "ContentElement" || content.Name == "PlaceholderTextContentPresenter"))
                {
                    content.VerticalAlignment = VerticalAlignment.Center;
                }
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) pending.Enqueue(VisualTreeHelper.GetChild(node, i));
            }
        }

        TextBox CreateInputBox(string text, bool isReadOnly = false)
        {
            var transparentBorder = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            var box = new TextBox
            {
                Text = text,
                IsReadOnly = isReadOnly,
                MinHeight = 38,
                FontSize = 14, FontFamily = AppTypography.Ui,
                CornerRadius = new CornerRadius(9),
                Background = inputBackgroundBrush, Foreground = inkBrush,
                SelectionHighlightColor = accentBlue, SelectionHighlightColorWhenNotFocused = accentBlue,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(10, 6, 10, 6),
                VerticalContentAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                UseSystemFocusVisuals = false
            };
            box.Resources.SetResource("TextControlBackgroundFocused", selectionBackgroundBrush);
            box.Resources.SetResource("TextControlBackgroundPointerOver", timeHoverBrush);
            foreach (string state in new[] { "", "PointerOver", "Focused", "Disabled" })
                box.Resources.SetResource("TextControlBorderBrush" + state, transparentBorder);
            box.Resources.SetResource("TextControlBorderThemeThickness", new Thickness(0));
            box.Resources.SetResource("TextControlBorderThemeThicknessFocused", new Thickness(0));
            void CenterContent()
            {
                box.ApplyTemplate();
                var pending = new Queue<DependencyObject>(); pending.Enqueue(box);
                while (pending.Count > 0)
                {
                    var node = pending.Dequeue();
                    if (node is ScrollViewer viewer && viewer.Name == "ContentElement")
                    { viewer.VerticalAlignment = VerticalAlignment.Center; break; }
                    for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) pending.Enqueue(VisualTreeHelper.GetChild(node, i));
                }
            }
            void FitHeight()
            {
                var probe = new TextBlock { Text = "Ag国", FontSize = box.FontSize, FontFamily = box.FontFamily, FontWeight = box.FontWeight };
                probe.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                box.MinHeight = Math.Max(38, Math.Ceiling(probe.DesiredSize.Height + box.Padding.Top + box.Padding.Bottom + 2));
            }
            box.Loaded += (_, __) => { FitHeight(); CenterContent(); };
            box.RegisterPropertyChangedCallback(Control.FontSizeProperty, (_, __) => FitHeight());
            box.RegisterPropertyChangedCallback(Control.FontFamilyProperty, (_, __) => FitHeight());
            FitHeight();
            return box;
        }

        ToggleSwitch CreateGreenSwitch(bool isOn) => SettingsSwitchStyle.Create(isOn);


        bool savingSettings;
        async void Save(object sender, RoutedEventArgs args)
        {
            if (savingSettings || windowClosed) return;
            savingSettings = true;
            try
            {
            error.Visibility = Visibility.Collapsed;
            if (!ReconcilePrivacyAfterDialog()) return;

            if (endTime <= startTime)
            {
                EnsureAccordionExpanded(2);
                error.Text = "下班时间须晚于上班时间。"; error.Visibility = Visibility.Visible; return;
            }
            if (dayTimeEnabled && dayTimeEnd <= dayTimeStart)
            {
                dayTimeExpanded = true; RefreshDayTimeEditor(); EnsureAccordionExpanded(2);
                error.Text = "所选星期的下班时间须晚于上班时间。"; error.Visibility = Visibility.Visible; return;
            }
            if (lunchEnd <= lunchStart)
            {
                EnsureAccordionExpanded(2);
                error.Text = "午休结束时间须晚于开始时间。"; error.Visibility = Visibility.Visible; return;
            }

            decimal salaryValue = current.Salary;
            string salaryInput = salaryAuthorized ? salary.Text : salaryDraft ?? string.Empty;
            if ((salaryAuthorized || salaryDraft != null) && (!decimal.TryParse(salaryInput, NumberStyles.Number, CultureInfo.InvariantCulture, out salaryValue) || salaryValue < 0 || salaryValue > 100000000))
            {
                error.Text = "月薪须为 0–100000000 的数值。"; error.Visibility = Visibility.Visible;
                EnsureAccordionExpanded(1);
                return;
            }

            if (!decimal.TryParse(workDays.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal work) || work <= 0 || work > 31)
            {
                error.Text = "计薪天数须大于 0 且不超过 31。"; error.Visibility = Visibility.Visible;
                EnsureAccordionExpanded(1);
                return;
            }

            if (!int.TryParse(payDay.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pay) || pay < 1 || pay > 31)
            {
                error.Text = "发薪日须为 1–31 的整数。"; error.Visibility = Visibility.Visible;
                EnsureAccordionExpanded(1);
                return;
            }

            var wishItems = new List<OffWorkWidget.WishEntry>();
            for (int i = 0; i < wishRows.Count; i++)
            {
                var row = wishRows[i];
                string rowName = row.Name.Text.Trim();
                string targetText = row.Target.Text.Trim();
                string savedText = row.Saved.Text.Trim();
                if (rowName.Length == 0 && targetText.Length == 0 && savedText.Length == 0) continue;
                if (rowName.Length == 0)
                {
                    error.Text = $"请填写第 {i + 1} 个心愿的名称。"; error.Visibility = Visibility.Visible;
                    return;
                }
                if (rowName.Length > 8)
                {
                    error.Text = $"第 {i + 1} 个心愿名称最多 8 个字。"; error.Visibility = Visibility.Visible;
                    return;
                }
                if (!decimal.TryParse(targetText, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal rowTarget) || rowTarget <= 0 || rowTarget > 100000000)
                {
                    error.Text = $"第 {i + 1} 个心愿的目标金额须大于 0 且不超过 100000000 元。"; error.Visibility = Visibility.Visible;
                    return;
                }
                if (!decimal.TryParse(savedText, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal rowSaved) || rowSaved < 0 || rowSaved > 100000000)
                {
                    error.Text = $"第 {i + 1} 个心愿的已攒金额须在 0 到 100000000 元之间。"; error.Visibility = Visibility.Visible;
                    return;
                }
                wishItems.Add(new OffWorkWidget.WishEntry { Id = row.Id, Name = rowName, Target = rowTarget, Saved = rowSaved });
            }

            double size = scale.Value;
            if (!double.IsFinite(size) || size < 0.5 || size > 1.5)
            {
                error.Text = "桌面布局大小范围为 0.5–1.5 倍。"; error.Visibility = Visibility.Visible;
                return;
            }

            int seconds = amountDurationSeconds;

            int waterVal = waterMinutes;
            if (waterVal < 1 || waterVal > 720)
            {
                error.Text = "喝水提醒间隔须为 1–720 分钟的整数。"; error.Visibility = Visibility.Visible;
                EnsureAccordionExpanded(3);
                return;
            }

            int walkVal = walkMinutes;
            if (walkVal < 1 || walkVal > 720)
            {
                error.Text = "活动提醒间隔须为 1–720 分钟的整数。"; error.Visibility = Visibility.Visible;
                EnsureAccordionExpanded(3);
                return;
            }

            double popupWidth = double.IsFinite(current.ReminderWidth) ? Math.Clamp(current.ReminderWidth, 280, 800) : 360;
            double popupHeight = double.IsFinite(current.ReminderHeight) ? Math.Clamp(current.ReminderHeight, 190, 600) : 205;

            RememberSchedule();
            string wishStartDate = current.WishStartDate;
            if (wishEnabled.IsOn && string.IsNullOrWhiteSpace(wishStartDate))
                wishStartDate = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var next = new OffWorkWidget.Settings
            {
                Start = startTime.ToString(@"hh\:mm", CultureInfo.InvariantCulture),
                End = endTime.ToString(@"hh\:mm", CultureInfo.InvariantCulture),
                LunchEnabled = true,
                LunchStart = lunchStart.ToString(@"hh\:mm", CultureInfo.InvariantCulture),
                LunchEnd = lunchEnd.ToString(@"hh\:mm", CultureInfo.InvariantCulture),
                WorkScheduleMode = scheduleMode,
                WorkSchedules = workSchedules.Select(p => new OffWorkWidget.WorkScheduleProfile { Mode = p.Mode, Start = p.Start, End = p.End, SaturdayEnabled = p.SaturdayEnabled, SaturdayStart = p.SaturdayStart, SaturdayEnd = p.SaturdayEnd, DayTimes = (p.DayTimes ?? new List<OffWorkWidget.DayWorkTime>()).Select(d => new OffWorkWidget.DayWorkTime { Day = d.Day, Enabled = d.Enabled, Start = d.Start, End = d.End }).ToList() }).ToList(),
                Salary = salaryValue,
                WorkDays = work,
                PayDay = pay,
                Scale = size,
                ScaleReferenceVersion = current.ScaleReferenceVersion,
                AutomaticAppearance = automatic,
                NightMode = night,
                PetId = petId,
                CompactCardWithoutPet = compactCardWithoutPetValue,
                ShowStatsCard = showStatsCardValue,
                IdleTextDimEnabled = idleTextDimEnabled,
                IdleMinimalMode = idleMinimalMode,
                HideAllText = hideAllText,
                IdleTextOpacity = idleTextOpacity,
                HideAmount = current.HideAmount,
                ShowSalaryLayout = current.ShowSalaryLayout,
                ShowCoinJar = showCoinJar?.IsOn ?? current.ShowCoinJar,
                CoinJarX = current.CoinJarX,
                CoinJarY = current.CoinJarY,
                AmountVisibleSeconds = seconds,
                UseChinaHolidays = holidays.IsOn,
                Calendar = current.Calendar,
                RestDays = weekdays.Select((day, index) => day.IsChecked == true ? (1 << index) : 0).Sum(),
                SingleRestDays = singleRestDays,
                DoubleRestDays = doubleRestDays,
                AlternatingWeekends = alternatingWeekends,
                DoubleRestWeekStart = doubleRestWeekStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                DateAdjustments = adjustments.Select(a => new OffWorkWidget.DateAdjustment { Date = a.Date, IsWorkday = a.IsWorkday }).ToList(),
                WishEnabled = wishEnabled.IsOn,
                Wishes = wishItems,
                WishAllocation = (wishAllocation.SelectedItem as ComboBoxItem)?.Tag as string ?? "sequential",
                WishStartDate = wishStartDate,
                WishName = wishItems.Count > 0 ? wishItems[0].Name : "",
                WishTarget = wishItems.Count > 0 ? wishItems[0].Target : 0,
                WishSaved = wishItems.Count > 0 ? wishItems[0].Saved : 0,
                WaterReminder = water.IsOn,
                WalkReminder = walk.IsOn,
                ReminderPopup = reminderPopup,
                ReminderPosition = reminderPosition,
                ReminderX = reminderX,
                ReminderY = reminderY,
                ReminderWidth = popupWidth,
                ReminderHeight = popupHeight,
                WaterMinutes = waterVal,
                WalkMinutes = walkVal,
                Topmost = topmost.IsOn,
                MouseClickThrough = mouseClickThrough.IsOn,
                StealthClockMode = stealthClock.IsOn,
                StealthHotkey = stealthHotkeyValue,
                WelcomeHintDismissed = current.WelcomeHintDismissed,
                WelcomeHintDismissedVersion = current.WelcomeHintDismissedVersion,
                CustomGoalEnabled = customGoalModeEnabled,
                CustomGoalName = (customGoalNameBox?.Text ?? "").Trim(),
                CustomGoalDate = customGoalDatePicker?.Date is DateTimeOffset gd ? gd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "",
                CustomGoalStartDate = customGoalModeEnabled
                    ? (string.Equals(current.CustomGoalDate, customGoalDatePicker?.Date is DateTimeOffset gd2 ? gd2.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(current.CustomGoalStartDate)
                        ? current.CustomGoalStartDate
                        : DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                    : (current.CustomGoalStartDate ?? ""),
                HoverDragSeconds = Math.Clamp(hoverDragSeconds.SelectedIndex + 1, 1, 3),
                HoverEffect = hoverEffect,
                X = current.X,
                Y = current.Y
            };

            try
            {
                OffWorkWidget.Logic.Validate(next);
                if (next.Salary != current.Salary)
                    await privacy.WriteAsync(writer => writer.SaveSalary(next.Salary), OffWorkWidget.PrivacyStore.Changes.None);
                if (windowClosed) return;
                bridge.SaveSettings(next);
                if (startup.IsEnabled && startup.IsOn != startupInitiallyEnabled)
                {
                    bool desiredStartup = startup.IsOn;
                    try
                    {
                        await StartupRegistration.SetEnabledAsync(desiredStartup);
                        if (windowClosed) return;
                        startupInitiallyEnabled = desiredStartup;
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                    {
                        if (!windowClosed)
                        {
                            error.Text = "其他设置已保存，但开机启动设置失败：" + ex.Message;
                            error.Visibility = Visibility.Visible;
                        }
                        return;
                    }
                }
                if (!windowClosed) CloseSettings();
            }
            catch (Exception ex)
            {
                if (!windowClosed)
                {
                    error.Text = "未保存：" + ex.Message;
                    error.Visibility = Visibility.Visible;
                }
            }
            }
            finally
            {
                savingSettings = false;
            }
        }

        static BitmapImage PetImage(string id) => new BitmapImage(new Uri("ms-appx:///assets/" + (id == "polar-bear" ? "polar-bear-idle" : id) + ".png"));
        static string PetName(string id) => id switch { "none" => "无桌宠", "panda" => "熊猫", "polar-bear" => "北极熊", _ => "狸花猫" };


        internal void BringToFront()
        {
            if (windowClosed) return;
            if (IsIconic(hwnd)) ShowWindow(hwnd, 9); // SW_RESTORE
            try { native.Show(); } catch { }
            Activate();
            raisedForActivation = true;
            SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, 0x0003); // HWND_TOPMOST, no resize or move
            SetForegroundWindow(hwnd);
            UpdateWindowContour();
        }


    }
}
