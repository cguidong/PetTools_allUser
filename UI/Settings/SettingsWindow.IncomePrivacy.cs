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
        FrameworkElement BuildIncomeContent()
        {
            var panel = new StackPanel { Spacing = 10 };

            var grid = new Grid { ColumnSpacing = 12, RowSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            for (int i = 0; i < 3; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var salaryHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            salaryHeader.Children.Add(new TextBlock { Text = "月薪（元）", FontSize = 14, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center });

            var eyeBtn = new Button
            {
                Width = 24, Height = 24, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
                Background = eyeGlassBrush, Foreground = subInkBrush,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(12),
                VerticalAlignment = VerticalAlignment.Center
            };
            salaryVisibilityIcon = new FontIcon
            {
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14, IsTextScaleFactorEnabled = false,
                Glyph = salaryAuthorized ? "\uE890" : "\uED1A", Foreground = subInkBrush
            };
            eyeBtn.Content = salaryVisibilityIcon;
            eyeBtn.Resources.SetResource("ButtonBackgroundPointerOver", chipHoverBrush);
            eyeBtn.Resources.SetResource("ButtonBackgroundPressed", chipHoverBrush);
            eyeBtn.Resources.SetResource("ButtonForegroundPointerOver", inkBrush);
            eyeBtn.Resources.SetResource("ButtonForegroundPressed", inkBrush);
            eyeBtn.Click += async (_, __) =>
            {
                try
                {
                    if (windowClosed) return;
                    PopSpringElement(eyeBtn);
                    if (salaryAuthorized)
                    {
                        salaryDraft = salary.Text;
                        LockSalaryEditor(false);
                    }
                    else await RequestUnlockSalary();
                }
                catch { }
            };
            salaryHeader.Children.Add(eyeBtn);
            grid.Children.Add(salaryHeader);

            salary = CreateInputBox("****", true);
            salary.GotFocus += async (_, __) => { try { if (!windowClosed && !salaryAuthorized) await RequestUnlockSalary(); } catch { } };
            salary.LostFocus += (_, __) =>
            {
                if (windowClosed || !salaryAuthorized || privacyPromptOpen) return;
                if (root.XamlRoot != null && ReferenceEquals(Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root.XamlRoot), eyeBtn)) return;
                salaryDraft = salary.Text;
                LockSalaryEditor(clearDraft: false);
            };
            static bool IsDescendantOf(object? source, DependencyObject ancestor)
            {
                var cur = source as DependencyObject;
                while (cur != null)
                {
                    if (ReferenceEquals(cur, ancestor)) return true;
                    cur = VisualTreeHelper.GetParent(cur);
                }
                return false;
            }
            PointerEventHandler onRootPointerPressedForSalary = (_, e) =>
            {
                if (windowClosed || !salaryAuthorized || privacyPromptOpen) return;
                if (IsDescendantOf(e.OriginalSource, salary) || IsDescendantOf(e.OriginalSource, eyeBtn)) return;
                salaryDraft = salary.Text;
                LockSalaryEditor(clearDraft: false);
                if (salary.FocusState != FocusState.Unfocused)
                {
                    // Defer focus clearing out of PointerPressed so we never synchronously
                    // mutate IsEnabled/Focus inside WinUI's pointer routing pass.
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (windowClosed || salaryAuthorized || privacyPromptOpen) return;
                        if (salary.FocusState != FocusState.Unfocused && salary.XamlRoot != null)
                        {
                            salary.IsEnabled = false;
                            salary.IsEnabled = true;
                        }
                    });
                }
            };
            root.AddHandler(UIElement.PointerPressedEvent, onRootPointerPressedForSalary, true);
            Closed += (_, __) => root.RemoveHandler(UIElement.PointerPressedEvent, onRootPointerPressedForSalary);
            salary.Width = 136;
            salary.TextChanged += (_, __) => MarkFormDirty();
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(salary, "月薪，元");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(eyeBtn, "显示或隐藏月薪");
            var salaryEditor = InputFocusShadow.Wrap(salary);
            Grid.SetColumn(salaryEditor, 1); grid.Children.Add(salaryEditor);

            var daysLabel = new TextBlock { Text = "计薪天数", FontSize = 14, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center };
            workDays = CreateInputBox(current.WorkDays.ToString(CultureInfo.InvariantCulture));
            workDays.Width = 136;
            workDays.TextChanged += (_, __) => MarkFormDirty();
            ToolTipService.SetToolTip(workDays, "计薪天数，支持小数");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(workDays, "每月计薪天数");
            Grid.SetRow(daysLabel, 1); grid.Children.Add(daysLabel);
            var daysEditor = InputFocusShadow.Wrap(workDays);
            Grid.SetRow(daysEditor, 1); Grid.SetColumn(daysEditor, 1); grid.Children.Add(daysEditor);

            var payLabel = new TextBlock { Text = "每月发薪日", FontSize = 14, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center };
            payDay = CreateInputBox(current.PayDay.ToString(CultureInfo.InvariantCulture));
            payDay.Width = 136; payDay.PlaceholderText = "1–31";
            payDay.TextChanged += (_, __) => MarkFormDirty();
            ToolTipService.SetToolTip(payDay, "发薪日 1–31");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(payDay, "每月发薪日，1至31");
            Grid.SetRow(payLabel, 2); grid.Children.Add(payLabel);
            var paydayEditor = InputFocusShadow.Wrap(payDay);
            Grid.SetRow(paydayEditor, 2); Grid.SetColumn(paydayEditor, 1); grid.Children.Add(paydayEditor);

            panel.Children.Add(grid);

            panel.Children.Add(new Border { Height = 1, Background = dividerBrush, Margin = new Thickness(0, 6, 0, 4) });

            panel.Children.Add(new TextBlock { Text = "隐私保护", FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = subInkBrush, Margin = new Thickness(0, 2, 0, 2) });

            var layoutRow = new Grid { ColumnSpacing = 12 };
            layoutRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            layoutRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var salaryLayoutLabels = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            salaryLayoutLabels.Children.Add(new TextBlock { Text = "显示薪资", FontSize = 14, Foreground = inkBrush });
            salaryStealthHint = new TextBlock { Text = "防窥模式下暂停显示", FontSize = 11, Foreground = subInkBrush, Visibility = Visibility.Collapsed };
            salaryLayoutLabels.Children.Add(salaryStealthHint);
            layoutRow.Children.Add(salaryLayoutLabels);
            salaryLayoutSwitch = CreateGreenSwitch(current.ShowSalaryLayout);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(salaryLayoutSwitch, "显示薪资布局");
            salaryLayoutSwitch.Toggled += (_, __) =>
            {
                if (salaryLayoutSwitch.IsOn != current.ShowSalaryLayout) ToggleSalaryLayout();
            };
            Grid.SetColumn(salaryLayoutSwitch, 1); layoutRow.Children.Add(salaryLayoutSwitch);
            panel.Children.Add(layoutRow);
            ToolTipService.SetToolTip(salaryLayoutSwitch, "在挂件中显示今日已赚");

            var durationRow = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 2, 0, 0) };
            durationRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            durationRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            durationRow.Children.Add(new TextBlock { Text = "显示时长", FontSize = 14, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center });
            amountDurationSeconds = Math.Clamp(current.AmountVisibleSeconds, 0, 86400);
            amountDurationDisplay = new TextBlock
            {
                Text = FormatAmountDuration(amountDurationSeconds), Foreground = inkBrush, FontSize = 16,
                TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            amountDurationButton = new Button
            {
                Content = amountDurationDisplay, Width = 136, Height = 36, CornerRadius = new CornerRadius(8),
                Background = inputBackgroundBrush, BorderThickness = new Thickness(0), Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(amountDurationButton, "金额显示时长，分钟和秒");
            UiTypography.Preserve(amountDurationButton);
            amountDurationButton.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
            amountDurationButton.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
            amountDurationButton.Click += (_, __) => ShowTimeWheel(amountDurationButton, amountDurationDisplay, false, true);
            RefreshSalaryLayoutButton();
            Grid.SetColumn(amountDurationButton, 1); durationRow.Children.Add(amountDurationButton);
            panel.Children.Add(durationRow);
            panel.Children.Add(new TextBlock { Text = "00:00 常显；到时仅隐藏金额", FontSize = 12, Foreground = subInkBrush });

            var passwordRow = new Grid { Margin = new Thickness(0, 6, 0, 0), ColumnSpacing = 12 };
            passwordRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            passwordRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            passwordRow.Children.Add(new TextBlock { Text = "金额密码", FontSize = 14, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center });
            passwordStatus = new TextBlock { Text = privacy.HasPassword ? "已设置" : "未设置", FontSize = 12, Foreground = subInkBrush, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(passwordStatus, 1); passwordRow.Children.Add(passwordStatus);
            panel.Children.Add(passwordRow);

            var pwdBtns = new Grid { ColumnSpacing = 10 };
            pwdBtns.ColumnDefinitions.Add(new ColumnDefinition());
            pwdBtns.ColumnDefinitions.Add(new ColumnDefinition());
            var changePwd = new Button
            {
                Content = "管理密码", FontSize = 13, MinWidth = 0, Height = 34, CornerRadius = new CornerRadius(8),
                Background = inputBackgroundBrush, Foreground = inkBrush, BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(12, 4, 12, 4)
            };
            changePwd.Click += async (_, __) =>
            {
                if (privacyPromptOpen || windowClosed) return;
                privacyPromptOpen = true;
                try
                {
                    bool changed = await PrivacyPrompts.ChangeAsync(root.XamlRoot, privacy, root.ActualTheme);
                    if (!windowClosed && !changed) LockSalaryEditor();
                }
                catch (Exception ex)
                {
                    if (!windowClosed) { error.Text = ex.Message; error.Visibility = Visibility.Visible; }
                }
                finally
                {
                    if (!windowClosed) ReconcilePrivacyAfterDialog();
                    privacyPromptOpen = false;
                }
            };
            pwdBtns.Children.Add(changePwd);

            var forgotPwd = new Button
            {
                Content = "忘记密码", FontSize = 13, MinWidth = 0, Height = 34, CornerRadius = new CornerRadius(8),
                Background = inputBackgroundBrush, Foreground = inkBrush, BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(12, 4, 12, 4)
            };
            foreach (var action in new[] { changePwd, forgotPwd })
            {
                action.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
                action.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
                action.Resources.SetResource("ButtonForegroundPointerOver", inkBrush);
                action.Resources.SetResource("ButtonForegroundPressed", inkBrush);
            }
            forgotPwd.Click += async (_, __) =>
            {
                if (privacyPromptOpen || windowClosed) return;
                privacyPromptOpen = true;
                try
                {
                    if (await PrivacyPrompts.ResetAsync(root.XamlRoot, privacy, root.ActualTheme) && !windowClosed)
                    {
                        current.Salary = privacy.LoadSalary();
                        bridge.HideSalary();
                        LockSalaryEditor();
                    }
                }
                catch (Exception ex)
                {
                    if (!windowClosed) { error.Text = ex.Message; error.Visibility = Visibility.Visible; }
                }
                finally
                {
                    if (!windowClosed) ReconcilePrivacyAfterDialog();
                    privacyPromptOpen = false;
                }
            };
            Grid.SetColumn(forgotPwd, 1); pwdBtns.Children.Add(forgotPwd);
            panel.Children.Add(pwdBtns);

            return panel;
        }

        bool IsStealthModeActive => stealthClock?.IsOn ?? current.StealthClockMode;

        void UpdateStealthLinkages()
        {
            bool stealth = IsStealthModeActive;
            RefreshSalaryLayoutButton();
            if (showCoinJar != null)
            {
                showCoinJar.IsEnabled = !stealth;
            }
            if (coinJarStealthHint != null)
                coinJarStealthHint.Visibility = stealth ? Visibility.Visible : Visibility.Collapsed;
            if (stealthClockSubtitle != null)
            {
                stealthClockSubtitle.Text = stealth ? "已暂隐薪资、心愿与金币罐" : "伪装为极简桌面时钟";
                stealthClockSubtitle.Foreground = stealth ? accentBlue : subInkBrush;
            }
            refreshKoiHungryStatus?.Invoke();
        }

        internal void RefreshSalaryLayoutButton()
        {
            RunWithoutDirtyTracking(() =>
            {
                bool stealth = IsStealthModeActive;
                if (salaryLayoutSwitch != null)
                {
                    if (salaryLayoutSwitch.IsOn != current.ShowSalaryLayout)
                        salaryLayoutSwitch.IsOn = current.ShowSalaryLayout;
                    salaryLayoutSwitch.IsEnabled = !stealth;
                }
                if (salaryStealthHint != null)
                    salaryStealthHint.Visibility = stealth ? Visibility.Visible : Visibility.Collapsed;
                if (amountDurationButton != null)
                {
                    bool disableDuration = !current.ShowSalaryLayout || stealth;
                    amountDurationButton.IsEnabled = !disableDuration;
                    amountDurationDisplay.Opacity = disableDuration ? .45 : 1;
                    if (disableDuration) amountDurationFlyout?.Hide();
                }
            });
        }

        void ToggleSalaryLayout()
        {
            if (IsStealthModeActive) { RefreshSalaryLayoutButton(); return; }
            salaryLayoutSwitch.IsEnabled = false;
            try
            {
                bridge.ToggleSalaryLayout();
                if (!current.ShowSalaryLayout) LockSalaryEditor();
            }
            catch (Exception ex)
            {
                error.Text = "无法切换薪资布局：" + ex.Message; error.Visibility = Visibility.Visible;
            }
            finally
            {
                ReconcilePrivacyAfterDialog();
                RefreshSalaryLayoutButton();
            }
        }

        async Task RequestUnlockSalary()
        {
            if (salaryAuthorized || privacyPromptOpen) return;
            privacyPromptOpen = true;
            try
            {
                bool unlocked = await PrivacyPrompts.UnlockAsync(root.XamlRoot, privacy, root.ActualTheme);
                if (ReconcilePrivacyAfterDialog() && unlocked)
                {
                    salaryAuthorized = true;
                    salary.IsReadOnly = false;
                    salary.Text = salaryDraft ?? privacy.LoadSalary().ToString(CultureInfo.InvariantCulture);
                    salaryVisibilityIcon.Glyph = "\uE890";
                    salary.Focus(FocusState.Programmatic);
                }
                else if (!unlocked)
                {
                    LockSalaryEditor();
                }
            }
            catch (Exception ex)
            {
                if (!windowClosed) { error.Text = "无法读取薪资：" + ex.Message; error.Visibility = Visibility.Visible; }
            }
            finally
            {
                if (!windowClosed) ReconcilePrivacyAfterDialog();
                privacyPromptOpen = false;
            }
        }


        void LockSalaryEditor(bool clearDraft = true)
        {
            if (clearDraft) salaryDraft = null;
            salaryAuthorized = false;
            salary.IsReadOnly = true;
            salary.Text = "****";
            if (salaryVisibilityIcon != null) salaryVisibilityIcon.Glyph = "\uED1A";
        }

        bool ReconcilePrivacyAfterDialog()
        {
            try
            {
                if (passwordStatus != null) passwordStatus.Text = privacy.HasPassword ? "已设置" : "未设置";
                decimal saved = privacy.LoadSalary();
                if (saved != current.Salary || saved != observedSalary)
                {
                    current.Salary = saved; observedSalary = saved;
                    LockSalaryEditor(); bridge.HideSalary();
                }
                return true;
            }
            catch (Exception ex)
            {
                LockSalaryEditor(); bridge.HideSalary();
                error.Text = "无法读取薪资，请重新打开设置：" + ex.Message;
                error.Visibility = Visibility.Visible;
                return false;
            }
        }

        internal void ReportNonFatalFailure(string? message)
        {
            if (windowClosed || string.IsNullOrEmpty(message)) return;
            error.Text = message;
            error.Visibility = Visibility.Visible;
        }


    }
}
