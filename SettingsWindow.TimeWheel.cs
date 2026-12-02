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
        void ShowTimeWheel(Button anchor, TextBlock label, bool isStart, bool isDuration = false)
            => ShowTimeWheelCore(anchor, label, isStart, isDuration, null, 0);

        void ShowTimeWheelCore(Button anchor, TextBlock label, bool isStart, bool isDuration, Action<int>? applyMinutes, int initialMinutes, Action<TimeSpan>? applyTime = null, TimeSpan? initialTime = null)
        {
            var initial = initialTime ?? (applyMinutes != null ? TimeSpan.FromMinutes(initialMinutes) : isStart ? startTime : endTime);
            int hour = isDuration ? amountDurationSeconds / 60 : initial.Hours;
            int minute = isDuration ? amountDurationSeconds % 60 : initial.Minutes;
            bool dark = root.ActualTheme == ElementTheme.Dark;
            var background = WheelSurfaceColor(dark);
            var foreground = dark ? Windows.UI.Color.FromArgb(255, 238, 238, 242) : Windows.UI.Color.FromArgb(255, 28, 28, 30);
            bool compact = applyMinutes != null || isDuration;
            double wheelRowHeight = compact ? 32 : 36;
            double wheelHeight = compact ? 96 : 180;
            string anchorName = (Microsoft.UI.Xaml.Automation.AutomationProperties.GetName(anchor) ?? "").Split('，')[0].Trim();
            string normalHint = isDuration ? "显示时长 · 分:秒" : applyMinutes != null ? "提醒间隔 · 时:分" : (!string.IsNullOrEmpty(anchorName) ? anchorName : (isStart ? "上班时间" : "下班时间"));
            var wheelHint = new TextBlock { Text = normalHint, FontSize = 13, Foreground = subInkBrush, Margin = new Thickness(0, 0, 0, 8), TextWrapping = TextWrapping.Wrap, Visibility = normalHint.Length == 0 ? Visibility.Collapsed : Visibility.Visible };
            int hourCount = isDuration ? 61 : applyMinutes != null ? 13 : 24;
            if (isDuration) hour = Math.Clamp(hour, 0, hourCount - 1);
            int totalMinimum = applyMinutes != null ? 1 : 0;
            int totalMaximum = isDuration ? 3659 : applyMinutes != null ? 720 : 1439;
            bool usingInput = false, syncingInput = false;
            bool editedInput = false;
            Action hideEditors = () => { };
            Action<TextBox> hideEditor = _ => { };
            var selectedBackground = WheelSelectionBrush(dark);
            TextBox CreateSelectedInput(int value, int maximumLength, string name)
            {
                var input = new TextBox
                {
                    Text = value.ToString("00", CultureInfo.InvariantCulture), MaxLength = maximumLength,
                    Height = wheelRowHeight, MinHeight = 0, MinWidth = 0,
                    FontFamily = AppTypography.Ui,
                    FontSize = TimeWheelFontSize(compact) * TimeWheelSelectedScale,
                    TextAlignment = TextAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Stretch,
                    Margin = new Thickness(14, 0, 14, 0), Padding = new Thickness(0),
                    Background = selectedBackground, Foreground = new SolidColorBrush(foreground),
                    SelectionHighlightColor = selectedBackground,
                    SelectionHighlightColorWhenNotFocused = selectedBackground,
                    BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(wheelRowHeight / 2),
                    IsSpellCheckEnabled = false, IsTextPredictionEnabled = false, UseSystemFocusVisuals = false,
                    InputScope = new InputScope { Names = { new InputScopeName { NameValue = InputScopeNameValue.Number } } }
                };
                var transparentBorder = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                input.Resources.SetResource("TextControlBackgroundPointerOver", selectedBackground);
                input.Resources.SetResource("TextControlBackgroundFocused", selectedBackground);
                input.Resources.SetResource("TextControlBorderBrush", transparentBorder);
                input.Resources.SetResource("TextControlBorderBrushPointerOver", transparentBorder);
                input.Resources.SetResource("TextControlBorderBrushFocused", transparentBorder);
                input.Resources.SetResource("TextControlBorderThemeThickness", new Thickness(0));
                input.Resources.SetResource("TextControlBorderThemeThicknessFocused", new Thickness(0));
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(input, name);
                input.GotFocus += (_, __) => input.SelectAll();
                input.Loaded += (_, __) =>
                {
                    input.ApplyTemplate();
                    var pending = new Queue<DependencyObject>(); pending.Enqueue(input);
                    while (pending.Count > 0)
                    {
                        var node = pending.Dequeue();
                        if (node is ScrollViewer content && content.Name == "ContentElement")
                        {
                            content.VerticalAlignment = VerticalAlignment.Center;
                            content.VerticalScrollMode = ScrollMode.Disabled;
                            content.HorizontalScrollMode = ScrollMode.Disabled;
                            content.VerticalScrollBarVisibility = ScrollBarVisibility.Hidden;
                            content.HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden;
                            Grid.SetColumnSpan(content, 2);
                        }
                        if (node is FrameworkElement clear && clear.Name == "DeleteButton")
                        {
                            clear.Width = clear.MinWidth = clear.MaxWidth = 0;
                            clear.IsHitTestVisible = false;
                        }
                        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) pending.Enqueue(VisualTreeHelper.GetChild(node, i));
                    }
                };
                return input;
            }
            var firstInput = CreateSelectedInput(hour, 3, isDuration ? "分钟" : "小时");
            var secondInput = CreateSelectedInput(minute, 3, isDuration ? "秒" : "分钟");
            Button? confirm = null, cancel = null;
            bool TrySelection(out int first, out int second)
            {
                // An empty half means the wheel still shows a value; validate
                // what the user sees instead of an incomplete "10:" string.
                first = hour; second = minute;
                if (usingInput || editedInput)
                {
                    string fTxt = firstInput.Text ?? "", sTxt = secondInput.Text ?? "";
                    if (fTxt.Length > 0 && !TryComponent(fTxt, hourCount - 1, out first)) return false;
                    if (sTxt.Length > 0 && !TryComponent(sTxt, 59, out second)) return false;
                }
                int total = first * 60 + second;
                return total >= totalMinimum && total <= totalMaximum;
            }
            void SyncInputFromWheels()
            {
                syncingInput = true;
                try
                {
                    firstInput.Text = hour.ToString("00", CultureInfo.InvariantCulture);
                    secondInput.Text = minute.ToString("00", CultureInfo.InvariantCulture);
                }
                finally { syncingInput = false; }
            }
            void UpdateTimeSelection()
            {
                if (confirm == null) return;
                confirm.IsEnabled = TrySelection(out _, out _);
                wheelHint.Text = confirm.IsEnabled ? normalHint : isDuration ? "请输入分和秒，范围0至60:59" : applyMinutes != null ? "请输入小时和分钟，范围00:01至12:00" : "请输入小时和分钟，范围00:00至23:59";
                wheelHint.Visibility = wheelHint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            }
            Action stopSingleDigitCommit = () => { };
            void UseWheels(bool blurInputs = true)
            {
                bool wasEditing = usingInput || editedInput;
                stopSingleDigitCommit();
                usingInput = false; editedInput = false; hideEditors();
                if (wasEditing || !blurInputs) SyncInputFromWheels();
                UpdateTimeSelection();
                if (blurInputs && (firstInput.FocusState != FocusState.Unfocused || secondInput.FocusState != FocusState.Unfocused))
                    (confirm is { IsEnabled: true } ? confirm : cancel)?.Focus(FocusState.Programmatic);
            }
            var flyout = new Flyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom };
            var panel = new StackPanel { Width = compact ? 184 : 248, RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light };
            var wheels = new Grid { Height = wheelHeight, Background = new SolidColorBrush(background) };
            wheels.ColumnDefinitions.Add(new ColumnDefinition());
            wheels.ColumnDefinitions.Add(new ColumnDefinition());
            var selection = new Border
            {
                Height = wheelRowHeight, VerticalAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(compact ? 12 : 18),
                Background = selectedBackground,
                IsHitTestVisible = false
            };
            Grid.SetColumnSpan(selection, 2); wheels.Children.Add(selection);
            // Typing animates the wheels; ignore those programmatic callbacks so
            // they cannot overwrite the edited text. A real scroll after the guard
            // must exit edit mode and revalidate.
            var hours = CreateTimeWheel(hourCount, hour, foreground, value =>
            {
                usingInput = false;
                hour = value; UpdateTimeSelection();
            }, isDuration ? "分钟" : "小时", !isDuration && applyMinutes == null, wheelRowHeight, compact ? 3 : 5);
            var minutes = CreateTimeWheel(60, minute, foreground, value =>
            {
                usingInput = false;
                minute = value; UpdateTimeSelection();
            }, isDuration ? "秒" : "分钟", true, wheelRowHeight, compact ? 3 : 5);
            foreach (var host in new[] { hours.Host, minutes.Host })
            {
                host.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, __) => UseWheels()), true);
                host.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, __) => UseWheels()), true);
            }
            void EditSelection()
            {
                // TextChanged may be delivered after SyncInputFromWheels returns.
                // Do not mistake that deferred notification for a user's edit, but
                // always refresh validation: a corrected value can match the wheel
                // state and must re-enable 确定.
                if (syncingInput) return;
                usingInput = true;
                bool hourChanged = false, minuteChanged = false;
                // Keep the wheel/model in sync with each valid half even when the
                // combined time is below the minimum (for example 00:00).
                int maxFirst = hourCount - 1;
                string firstDigits = DigitsOnly(firstInput.Text ?? "");
                if (firstDigits.Length > 0 && int.TryParse(firstDigits, NumberStyles.None, CultureInfo.InvariantCulture, out int rawFirst))
                {
                    int clampedFirst = Math.Clamp(rawFirst, 0, maxFirst);
                    bool autoCompleteFirst = firstInput.FocusState != FocusState.Unfocused && firstDigits.Length == 1 && rawFirst * 10 > maxFirst;
                    if (rawFirst > maxFirst || autoCompleteFirst)
                    {
                        syncingInput = true;
                        firstInput.Text = clampedFirst.ToString("00", CultureInfo.InvariantCulture);
                        firstInput.SelectionStart = firstInput.Text.Length;
                        firstDigits = firstInput.Text;
                        syncingInput = false;
                    }
                    if (clampedFirst != hour) { hour = clampedFirst; hourChanged = true; }
                }
                string secondDigits = DigitsOnly(secondInput.Text ?? "");
                if (secondDigits.Length > 0 && int.TryParse(secondDigits, NumberStyles.None, CultureInfo.InvariantCulture, out int rawSecond))
                {
                    int maxSecond = (applyMinutes != null && hour >= maxFirst) ? 0 : 59;
                    int clampedSecond = Math.Clamp(rawSecond, 0, maxSecond);
                    bool autoCompleteSecond = secondInput.FocusState != FocusState.Unfocused && secondDigits.Length == 1 && rawSecond * 10 > maxSecond;
                    if (rawSecond > maxSecond || autoCompleteSecond)
                    {
                        syncingInput = true;
                        secondInput.Text = clampedSecond.ToString("00", CultureInfo.InvariantCulture);
                        secondInput.SelectionStart = secondInput.Text.Length;
                        secondDigits = secondInput.Text;
                        syncingInput = false;
                    }
                    if (clampedSecond != minute) { minute = clampedSecond; minuteChanged = true; }
                }
                if (applyMinutes != null && hour >= maxFirst && minute > 0)
                {
                    minute = 0; minuteChanged = true;
                    syncingInput = true;
                    secondInput.Text = "00";
                    secondDigits = "00";
                    syncingInput = false;
                    if (minutes.CurrentValue() != 0) minutes.ScrollTo(0, true);
                }
                if (hourChanged || minuteChanged) editedInput = true;
                if (firstInput.FocusState != FocusState.Unfocused && firstDigits.Length >= 2)
                {
                    hideEditor(firstInput);
                    if (hours.CurrentValue() != hour) hours.ScrollTo(hour, true);
                }
                if (secondInput.FocusState != FocusState.Unfocused && secondDigits.Length >= 2)
                {
                    hideEditor(secondInput);
                    if (minutes.CurrentValue() != minute) minutes.ScrollTo(minute, true);
                }
                UpdateTimeSelection();
            }
            void StepWheel(Action<int> stepAction, int step)
            {
                UseWheels(blurInputs: false);
                stepAction(step);
            }
            static string DigitsOnly(string text) => new string(text
                .Select(c => c >= '０' && c <= '９' ? (char)('0' + c - '０') : c)
                .Where(c => c >= '0' && c <= '9').ToArray());
            static bool TryComponent(string text, int maximum, out int value)
            {
                value = 0;
                string digits = DigitsOnly(text);
                return digits.Length > 0 && int.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out value) && value <= maximum;
            }
            TextBox? singleDigitCommitInput = null;
            var singleDigitCommitTimer = DispatcherQueue.CreateTimer();
            singleDigitCommitTimer.Interval = TimeSpan.FromMilliseconds(650);
            singleDigitCommitTimer.IsRepeating = false;
            singleDigitCommitTimer.Tick += (_, __) =>
            {
                var pending = singleDigitCommitInput;
                singleDigitCommitInput = null;
                if (pending == null || pending.FocusState == FocusState.Unfocused) return;
                string d = DigitsOnly(pending.Text);
                if (d.Length != 1) return;
                syncingInput = true;
                try { pending.Text = "0" + d; pending.SelectionStart = 2; }
                finally { syncingInput = false; }
                hideEditor(pending);
                if (pending == firstInput)
                {
                    if (hours.CurrentValue() != hour) hours.ScrollTo(hour, true);
                    if (secondInput.FocusState == FocusState.Unfocused) { secondInput.Focus(FocusState.Programmatic); secondInput.SelectAll(); }
                }
                else
                {
                    if (minutes.CurrentValue() != minute) minutes.ScrollTo(minute, true);
                }
            };
            stopSingleDigitCommit = () => { singleDigitCommitTimer.Stop(); singleDigitCommitInput = null; };
            flyout.Closed += (_, __) => stopSingleDigitCommit();
            void ConnectInput(TextBox input, Action<int> stepAction, Action<int> handleWheel)
            {
                bool cleaning = false;
                input.TextChanged += (_, __) =>
                {
                    if (syncingInput || cleaning) return;
                    string digits = DigitsOnly(input.Text);
                    // When already at 2 digits and a 3rd digit is typed (including via Chinese IME),
                    // start a fresh replacement with the newly typed digit.
                    if (digits.Length > 2)
                        digits = digits.Substring(digits.Length - 1);
                    if (digits != input.Text)
                    {
                        cleaning = true;
                        try { input.Text = digits; input.SelectionStart = digits.Length; }
                        finally { cleaning = false; }
                    }
                    if (digits.Length < 2 && input.FocusState != FocusState.Unfocused)
                        input.Opacity = 1;
                    if (input.FocusState != FocusState.Unfocused) EditSelection();
                    string currentDigits = DigitsOnly(input.Text);
                    if (currentDigits.Length == 1 && input.FocusState != FocusState.Unfocused)
                    {
                        singleDigitCommitInput = input;
                        singleDigitCommitTimer.Stop();
                        singleDigitCommitTimer.Start();
                    }
                    else if (singleDigitCommitInput == input)
                    {
                        singleDigitCommitTimer.Stop();
                        singleDigitCommitInput = null;
                    }
                    if (input == firstInput && currentDigits.Length == 2 && input.FocusState != FocusState.Unfocused &&
                        secondInput.FocusState == FocusState.Unfocused)
                    {
                        secondInput.Focus(FocusState.Programmatic);
                        secondInput.SelectAll();
                    }
                };
                input.LostFocus += (sender, args) =>
                {
                    if (singleDigitCommitInput == input) stopSingleDigitCommit();
                    hideEditor(input);
                    string d = DigitsOnly(input.Text);
                    if (d.Length == 1)
                    {
                        syncingInput = true;
                        try { input.Text = "0" + d; }
                        finally { syncingInput = false; }
                        if (input == firstInput) { if (hours.CurrentValue() != hour) hours.ScrollTo(hour, true); }
                        else { if (minutes.CurrentValue() != minute) minutes.ScrollTo(minute, true); }
                    }
                    // Do not sync both fields here: auto-advancing focus to minutes
                    // would overwrite the field being typed into and swallow a key.
                    usingInput = false;
                };
                input.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, args) =>
                {
                    var props = args.GetCurrentPoint(input).Properties;
                    if (props.IsHorizontalMouseWheel || props.MouseWheelDelta == 0) return;
                    UseWheels(blurInputs: true);
                    handleWheel(props.MouseWheelDelta);
                    args.Handled = true;
                }), true);
                input.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, args) =>
                {
                    int step = args.Key == Windows.System.VirtualKey.Up ? -1 : args.Key == Windows.System.VirtualKey.Down ? 1 : 0;
                    if (step == 0) return;
                    StepWheel(stepAction, step); args.Handled = true;
                }), true);
            }
            ConnectInput(firstInput, hours.Step, hours.HandleWheel); ConnectInput(secondInput, minutes.Step, minutes.HandleWheel);
            // WinUI draws selected text white even with a light selection brush.
            // Preserve the real selection for typing, while painting readable digits over it.
            Border MakeSelectionTextCover(TextBox input)
            {
                var text = new TextBlock
                {
                    FontFamily = input.FontFamily, FontSize = input.FontSize,
                    Foreground = new SolidColorBrush(foreground),
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                };
                var cover = new Border
                {
                    Height = wheelRowHeight, Margin = new Thickness(14, 0, 14, 0),
                    CornerRadius = new CornerRadius(wheelRowHeight / 2),
                    VerticalAlignment = VerticalAlignment.Center, Background = selectedBackground,
                    Child = text, IsHitTestVisible = false, Visibility = Visibility.Collapsed
                };
                void UpdateCover()
                {
                    text.Text = input.Text;
                    cover.Visibility = input.SelectionLength > 0 ? Visibility.Visible : Visibility.Collapsed;
                }
                input.SelectionChanged += (_, __) => UpdateCover();
                input.TextChanged += (_, __) => UpdateCover();
                UpdateCover();
                return cover;
            }
            var firstSelectionCover = MakeSelectionTextCover(firstInput);
            var secondSelectionCover = MakeSelectionTextCover(secondInput);
            // Reveal the moving labels during scrolling instead of jumping values.
            void ConnectWheelMotion(Grid wheelHost, TextBox input, Border cover)
            {
                void ShowEditor(bool visible)
                {
                    if (visible && !usingInput) SyncInputFromWheels();
                    input.Opacity = visible ? 1 : 0;
                    cover.Opacity = visible ? 1 : 0;
                    // Keep the transparent editor hit-testable so clicking the
                    // centered digit can still start direct numeric entry.
                    input.IsHitTestVisible = true;
                }
                ShowEditor(false);
                input.GotFocus += (_, __) => ShowEditor(true);
                input.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, __) =>
                {
                    ShowEditor(true);
                    // Every click starts a replacement instead of inserting at the
                    // old caret position.
                    input.DispatcherQueue.TryEnqueue(() => input.SelectAll());
                }), true);
                input.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, args) =>
                {
                    if (input == firstInput && (int)args.Key == 186 /* ;/: */)
                    {
                        // The separator is a focus move, not editable text.
                        secondInput.Focus(FocusState.Programmatic);
                        secondInput.SelectAll();
                        args.Handled = true;
                        return;
                    }
                    if ((args.Key >= Windows.System.VirtualKey.Number0 && args.Key <= Windows.System.VirtualKey.Number9) ||
                        (args.Key >= Windows.System.VirtualKey.NumberPad0 && args.Key <= Windows.System.VirtualKey.NumberPad9) ||
                        args.Key == Windows.System.VirtualKey.Back || args.Key == Windows.System.VirtualKey.Delete)
                    {
                        ShowEditor(true);
                    }
                }), true);
                wheelHost.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, __) => { if (!usingInput) ShowEditor(false); }), true);
                wheelHost.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, __) => { if (!usingInput) ShowEditor(false); }), true);
            }
            ConnectWheelMotion(hours.Host, firstInput, firstSelectionCover);
            ConnectWheelMotion(minutes.Host, secondInput, secondSelectionCover);
            hideEditor = input =>
            {
                input.Opacity = 0;
                (input == firstInput ? firstSelectionCover : secondSelectionCover).Opacity = 0;
            };
            hideEditors = () => { hideEditor(firstInput); hideEditor(secondInput); };
            wheels.Children.Add(hours.Host); Grid.SetColumn(minutes.Host, 1); wheels.Children.Add(minutes.Host);
            // Fade only the outer rows, keeping the center selection uninterrupted.
            double fadeHeight = (wheelHeight - wheelRowHeight) / 2;
            var transparent = Windows.UI.Color.FromArgb(0, background.R, background.G, background.B);
            Border MakeEdgeFade(bool top)
            {
                var fade = new LinearGradientBrush
                {
                    StartPoint = new Windows.Foundation.Point(0, 0),
                    EndPoint = new Windows.Foundation.Point(0, 1)
                };
                fade.GradientStops.Add(new GradientStop { Color = top ? background : transparent, Offset = 0 });
                fade.GradientStops.Add(new GradientStop { Color = top ? transparent : background, Offset = 1 });
                var edge = new Border
                {
                    Height = fadeHeight, VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom,
                    Background = fade, IsHitTestVisible = false
                };
                Grid.SetColumnSpan(edge, 2);
                return edge;
            }
            wheels.Children.Add(MakeEdgeFade(true)); wheels.Children.Add(MakeEdgeFade(false));
            var colon = new TextBlock { Text = ":", FontSize = compact ? 18 : 20, Foreground = new SolidColorBrush(foreground), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            // The selected digits themselves are the editors. Opaque backgrounds
            // mask the scroll labels below, so editing never doubles the glyphs.
            wheels.Children.Add(firstInput); Grid.SetColumn(secondInput, 1); wheels.Children.Add(secondInput);
            wheels.Children.Add(firstSelectionCover); Grid.SetColumn(secondSelectionCover, 1); wheels.Children.Add(secondSelectionCover);
            Grid.SetColumnSpan(colon, 2); wheels.Children.Add(colon);
            panel.Children.Add(wheelHint);
            panel.Children.Add(wheels);
            var actions = new Grid { Margin = new Thickness(0, 8, 0, 0), ColumnSpacing = 10 };
            actions.ColumnDefinitions.Add(new ColumnDefinition()); actions.ColumnDefinitions.Add(new ColumnDefinition());
            cancel = new Button { Content = "取消", MinHeight = 32, Padding = new Thickness(8, 4, 8, 4), FontSize = compact ? 13 : 14, VerticalContentAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(8), Background = footerActionBrush, Foreground = inkBrush, BorderThickness = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch, UseSystemFocusVisuals = false };
            cancel.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
            cancel.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
            cancel.Resources.SetResource("ButtonForegroundPointerOver", inkBrush);
            cancel.Resources.SetResource("ButtonForegroundPressed", inkBrush);
            confirm = new Button { Content = "确定", MinHeight = 32, Padding = new Thickness(8, 4, 8, 4), FontSize = compact ? 13 : 14, VerticalContentAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(8), Background = footerSaveBgBrush, Foreground = footerSaveFgBrush, BorderThickness = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch, UseSystemFocusVisuals = false };
            confirm.Resources.SetResource("ButtonBackgroundPointerOver", footerSaveHoverBrush);
            confirm.Resources.SetResource("ButtonBackgroundPressed", footerSavePressedBrush);
            confirm.Resources.SetResource("ButtonForegroundPointerOver", footerSaveFgBrush);
            confirm.Resources.SetResource("ButtonForegroundPressed", footerSaveFgBrush);
            cancel.Click += (_, __) => flyout.Hide();
            bool committed = false;
            void CommitSelection()
            {
                if (!usingInput && !editedInput)
                {
                    hour = hours.CurrentValue();
                    minute = minutes.CurrentValue();
                    SyncInputFromWheels();
                }
                if (committed || !TrySelection(out int selectedFirst, out int selectedSecond)) return;
                if (isDuration && !anchor.IsEnabled) return;
                committed = true;
                hour = selectedFirst; minute = selectedSecond;
                if (applyMinutes != null)
                {
                    int value = hour * 60 + minute;
                    if (value < 1 || value > 720) return;
                    applyMinutes(value);
                    label.Text = FormatReminderInterval(value);
                }
                else if (isDuration)
                {
                    if (!anchor.IsEnabled) return;
                    amountDurationSeconds = Math.Min(86400, hour * 60 + minute);
                    label.Text = FormatAmountDuration(amountDurationSeconds);
                }
                else
                {
                    var selected = new TimeSpan(hour, minute, 0);
                    if (applyTime != null) applyTime(selected);
                    else if (isStart) startTime = selected; else endTime = selected;
                    label.Text = FormatTime(selected);
                }
                MarkFormDirty();
                flyout.Hide();
            }
            confirm.Click += (_, __) => CommitSelection();
            panel.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, args) =>
            {
                if (args.Key == Windows.System.VirtualKey.Enter) { CommitSelection(); args.Handled = true; }
                else if (args.Key == Windows.System.VirtualKey.Escape) { flyout.Hide(); args.Handled = true; }
            }), true);
            UpdateTimeSelection();
            actions.Children.Add(confirm); Grid.SetColumn(cancel, 1); actions.Children.Add(cancel);
            panel.Children.Add(actions);
            InputFocusShadow.InstallBlankClickBlur(panel);
            flyout.Content = panel;
            var style = new Style(typeof(FlyoutPresenter));
            style.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(compact ? 8 : 10)));
            style.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(background)));
            style.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
            style.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(compact ? 14 : 18)));
            style.Setters.Add(new Setter(FrameworkElement.RequestedThemeProperty, panel.RequestedTheme));
            flyout.FlyoutPresenterStyle = style;
            flyout.Closed += (_, __) =>
            {
                hours.Stop();
                minutes.Stop();
                if (isDuration && amountDurationFlyout == flyout) amountDurationFlyout = null;
            };
            if (isDuration) amountDurationFlyout = flyout;
            try
            {
                var pt = anchor.TransformToVisual(root).TransformPoint(new Windows.Foundation.Point(anchor.ActualWidth / 2.0, anchor.ActualHeight / 2.0));
                double fw = compact ? 228.0 : 256.0;
                double fh = compact ? 178.0 : 266.0;
                double maxX = Math.Max(fw / 2.0 + 12.0, root.ActualWidth - fw / 2.0 - 12.0);
                double targetX = Math.Clamp(pt.X, fw / 2.0 + 12.0, maxX);
                double maxTop = Math.Max(54.0, root.ActualHeight - fh - 68.0);
                double targetTop = Math.Clamp(pt.Y - fh / 2.0, 54.0, maxTop);
                flyout.ShowAt(root, new Microsoft.UI.Xaml.Controls.Primitives.FlyoutShowOptions
                {
                    Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Bottom,
                    Position = new Windows.Foundation.Point(targetX, targetTop)
                });
            }
            catch
            {
                flyout.ShowAt(anchor);
            }
        }

        const double TimeWheelSelectedScale = 1.22;
        static double TimeWheelFontSize(bool compact) => compact ? 20 : 23;

        (Grid Host, Action<int, bool> ScrollTo, Action<int> Step, Action<int> HandleWheel, Func<int> CurrentValue, Action Stop) CreateTimeWheel(
            int count, int value, Windows.UI.Color foreground, Action<int> changed, string name,
            bool wrap = true, double rowHeight = 36, int visibleRows = 5)
        {
            double viewportHeight = rowHeight * visibleRows;
            double padding = (viewportHeight - rowHeight) / 2;
            int repeats = (wrap && count <= 60) ? 3 : 1;
            int centerBlock = repeats > 1 ? 1 : 0;
            int totalRows = count * repeats;
            var rowsTransform = new TranslateTransform();
            var rows = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Top,
                UseLayoutRounding = false,
                RenderTransform = rowsTransform
            };
            rows.Children.Add(new Border { Height = padding });
            var labels = new List<TextBlock>(totalRows);
            var labelScales = new List<CompositeTransform>(totalRows);
            var clipRect = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, 200, viewportHeight) };
            var host = new Grid
            {
                Height = viewportHeight,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Clip = clipRect,
                UseLayoutRounding = false
            };
            host.SizeChanged += (_, __) =>
                clipRect.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, host.ActualWidth), viewportHeight);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(host, name);

            double position = count * centerBlock + Math.Clamp(value, 0, count - 1);
            double goal = position, velocity = 0;
            bool springing = false, suppressNotify = false, dragging = false, movedDuringDrag = false;
            long lastTick = 0;
            int wheelDelta = 0, previousFirst = 0, previousLast = -1, lastNotifiedValue = Math.Clamp(value, 0, count - 1);
            uint dragPointerId = 0;
            double dragStartY = 0, dragStartPos = 0, lastDragY = 0;
            long lastDragTick = 0;
            double dragVelocity = 0;
            const double labelRestScale = 1;

            void RenderPosition(bool notify)
            {
                rowsTransform.Y = -position * rowHeight;
                int index = Math.Clamp((int)Math.Round(position), 0, totalRows - 1);
                int val = index % count;
                if (notify && !suppressNotify && val != lastNotifiedValue)
                {
                    lastNotifiedValue = val;
                    changed(val);
                }
                for (int i = previousFirst; i <= previousLast; i++)
                {
                    labels[i].Opacity = 0;
                    labelScales[i].ScaleX = labelScales[i].ScaleY = 1;
                }
                int first = Math.Max(0, (int)Math.Floor(position) - 3);
                int last = Math.Min(totalRows - 1, (int)Math.Ceiling(position) + 3);
                for (int i = first; i <= last; i++)
                {
                    double distance = Math.Abs(i - position);
                    labels[i].Opacity = WheelRowOpacity(distance);
                    double proximity = Math.Max(0, 1 - distance);
                    double eased = proximity * proximity * (3 - 2 * proximity);
                    labelScales[i].ScaleX = labelScales[i].ScaleY =
                        labelRestScale + (TimeWheelSelectedScale - labelRestScale) * eased;
                }
                previousFirst = first; previousLast = last;
            }

            void RecenterIfNeeded()
            {
                if (repeats <= 1) return;
                if (position < count * 0.75 || goal < count * 0.25)
                {
                    if (position + count < totalRows && goal + count < totalRows) { position += count; goal += count; }
                }
                else if (position >= count * (repeats - 0.75) || goal >= count * (repeats - 0.25))
                {
                    if (position - count >= 0 && goal - count >= 0) { position -= count; goal -= count; }
                }
            }

            void StopSpring()
            {
                if (!springing) return;
                springing = false;
                CompositionTarget.Rendering -= TickSpring;
            }

            void TickSpring(object? sender, object e)
            {
                if (!springing) return;
                if (windowClosed) { StopSpring(); return; }
                long now = Stopwatch.GetTimestamp();
                double dt = Math.Clamp((now - lastTick) / (double)Stopwatch.Frequency, 0.001, 0.05);
                lastTick = now;
                const double omega = 15.0;
                double offset = position - goal;
                double slope = velocity + omega * offset;
                double decay = Math.Exp(-omega * dt);
                position = goal + (offset + slope * dt) * decay;
                velocity = (velocity - omega * slope * dt) * decay;
                RecenterIfNeeded();
                if (!animationSettings.AnimationsEnabled || (Math.Abs(position - goal) < 0.002 && Math.Abs(velocity) < 0.02))
                {
                    position = Math.Round(goal);
                    goal = position;
                    velocity = 0;
                    if (repeats > 1)
                    {
                        int wrapped = ((int)position % count + count) % count;
                        position = goal = count * centerBlock + wrapped;
                    }
                    else position = goal = Math.Clamp(position, 0, totalRows - 1);
                    RenderPosition(true);
                    suppressNotify = false;
                    StopSpring();
                    return;
                }
                RenderPosition(true);
            }

            void StartSpring()
            {
                if (!animationSettings.AnimationsEnabled)
                {
                    position = Math.Round(goal);
                    if (repeats > 1)
                    {
                        int wrapped = ((int)position % count + count) % count;
                        position = goal = count * centerBlock + wrapped;
                    }
                    else position = goal = Math.Clamp(position, 0, totalRows - 1);
                    velocity = 0;
                    RenderPosition(true);
                    suppressNotify = false;
                    return;
                }
                if (springing) return;
                springing = true;
                lastTick = Stopwatch.GetTimestamp();
                CompositionTarget.Rendering += TickSpring;
            }

            void StepBy(int deltaRows)
            {
                if (deltaRows == 0) return;
                suppressNotify = false;
                RecenterIfNeeded();
                double nextGoal = Math.Round(springing ? goal : position) + deltaRows;
                goal = repeats > 1 ? Math.Clamp(nextGoal, 0, totalRows - 1) : Math.Clamp(nextGoal, 0, count - 1);
                StartSpring();
            }

            void ScrollToValue(int targetValue, bool animate)
            {
                int targetMod = Math.Clamp(targetValue, 0, count - 1);
                suppressNotify = true;
                lastNotifiedValue = targetMod;
                RecenterIfNeeded();
                if (repeats > 1)
                {
                    int currentMod = (((int)Math.Round(position)) % count + count) % count;
                    int diff = (targetMod - currentMod + count) % count;
                    if (diff > count / 2) diff -= count;
                    double targetPos = Math.Round(position) + diff;
                    if (targetPos < 0) { position += count; targetPos += count; }
                    else if (targetPos >= totalRows) { position -= count; targetPos -= count; }
                    goal = targetPos;
                }
                else goal = targetMod;
                if (!animate || !animationSettings.AnimationsEnabled)
                {
                    StopSpring();
                    position = repeats > 1 ? count * centerBlock + targetMod : targetMod;
                    goal = position;
                    velocity = 0;
                    RenderPosition(false);
                    suppressNotify = false;
                    return;
                }
                StartSpring();
            }

            for (int index = 0; index < totalRows; index++)
            {
                int selected = index;
                var labelScale = new CompositeTransform { ScaleX = 1, ScaleY = 1 };
                var text = new TextBlock
                {
                    Text = (index % count).ToString("00", CultureInfo.InvariantCulture),
                    FontSize = TimeWheelFontSize(visibleRows == 3), Foreground = new SolidColorBrush(foreground),
                    VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
                    FontFamily = AppTypography.Ui,
                    RenderTransform = labelScale, RenderTransformOrigin = new Windows.Foundation.Point(.5, .5),
                    Opacity = 0
                };
                labels.Add(text);
                var row = new Border { Height = rowHeight, Child = text, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
                row.Tapped += (_, __) =>
                {
                    if (movedDuringDrag) return;
                    suppressNotify = false;
                    goal = selected;
                    StartSpring();
                };
                labelScales.Add(labelScale);
                rows.Children.Add(row);
            }
            rows.Children.Add(new Border { Height = padding });
            host.Children.Add(rows);

            long lastWheelTick = 0;
            int wheelStreak = 0;
            void HandleWheelDelta(int delta)
            {
                if (delta == 0) return;
                long now = Stopwatch.GetTimestamp();
                double gapMs = lastWheelTick == 0 ? 999 : (now - lastWheelTick) * 1000.0 / Stopwatch.Frequency;
                if ((wheelDelta != 0 && Math.Sign(delta) != Math.Sign(wheelDelta)) || gapMs > 260)
                    wheelDelta = 0;
                wheelDelta += delta;
                int steps = wheelDelta / 120;
                wheelDelta %= 120;
                if (steps != 0)
                {
                    lastWheelTick = now;
                    int mult = 1;
                    if (count >= 40)
                    {
                        if (gapMs <= 115) wheelStreak = Math.Min(wheelStreak + 1, 8);
                        else if (gapMs <= 185) wheelStreak = Math.Max(wheelStreak, 1);
                        else wheelStreak = 0;
                        mult = wheelStreak >= 4 ? 5 : wheelStreak >= 2 ? 3 : 1;
                    }
                    StepBy(-steps * mult);
                }
            }
            host.PointerWheelChanged += (_, args) =>
            {
                var props = args.GetCurrentPoint(host).Properties;
                if (props.IsHorizontalMouseWheel || props.MouseWheelDelta == 0) return;
                HandleWheelDelta(props.MouseWheelDelta);
                args.Handled = true;
            };
            host.PointerPressed += (_, args) =>
            {
                var pt = args.GetCurrentPoint(host);
                if (!pt.Properties.IsLeftButtonPressed) return;
                StopSpring();
                suppressNotify = false;
                dragging = true;
                movedDuringDrag = false;
                dragPointerId = args.Pointer.PointerId;
                dragStartY = lastDragY = pt.Position.Y;
                dragStartPos = position;
                dragVelocity = 0;
                lastDragTick = Stopwatch.GetTimestamp();
                host.CapturePointer(args.Pointer);
                AuxiliaryDragStateChanged?.Invoke(AuxiliaryDragSource.TimeWheel, true, IntPtr.Zero);
            };
            host.PointerMoved += (_, args) =>
            {
                if (!dragging || args.Pointer.PointerId != dragPointerId) return;
                double y = args.GetCurrentPoint(host).Position.Y;
                if (Math.Abs(y - dragStartY) > 4) movedDuringDrag = true;
                long now = Stopwatch.GetTimestamp();
                double dt = Math.Max(0.004, (now - lastDragTick) / (double)Stopwatch.Frequency);
                dragVelocity = -(y - lastDragY) / rowHeight / dt;
                lastDragY = y;
                lastDragTick = now;
                double nextPos = dragStartPos - (y - dragStartY) / rowHeight;
                if (repeats > 1)
                {
                    position = Math.Clamp(nextPos, 0, totalRows - 1);
                    if (position < count * 0.5) { position += count; dragStartPos += count; }
                    else if (position >= count * (repeats - 0.5)) { position -= count; dragStartPos -= count; }
                }
                else position = Math.Clamp(nextPos, 0, count - 1);
                RenderPosition(true);
            };
            void EndDrag(Microsoft.UI.Xaml.Input.PointerRoutedEventArgs args)
            {
                if (!dragging || args.Pointer.PointerId != dragPointerId) return;
                dragging = false;
                AuxiliaryDragStateChanged?.Invoke(AuxiliaryDragSource.TimeWheel, false, IntPtr.Zero);
                host.ReleasePointerCapture(args.Pointer);
                if (movedDuringDrag)
                {
                    double maxVel = count >= 40 ? 34 : 18;
                    double glide = count >= 40 ? 0.14 : 0.08;
                    velocity = Math.Clamp(dragVelocity, -maxVel, maxVel);
                    double projected = position + velocity * glide;
                    goal = Math.Clamp(Math.Round(projected), 0, repeats > 1 ? totalRows - 1 : count - 1);
                    StartSpring();
                }
            }
            host.PointerReleased += (_, args) => EndDrag(args);
            host.PointerCanceled += (_, args) => EndDrag(args);
            host.PointerCaptureLost += (_, __) =>
            {
                if (!dragging) return;
                dragging = false;
                AuxiliaryDragStateChanged?.Invoke(AuxiliaryDragSource.TimeWheel, false, IntPtr.Zero);
            };
            host.Unloaded += (_, __) =>
            {
                if (dragging)
                {
                    dragging = false;
                    AuxiliaryDragStateChanged?.Invoke(AuxiliaryDragSource.TimeWheel, false, IntPtr.Zero);
                }
                StopSpring();
            };

            RenderPosition(false);
            int ReadCurrent() => (((int)Math.Round(springing ? goal : position)) % count + count) % count;
            return (host, ScrollToValue, StepBy, HandleWheelDelta, ReadCurrent, StopSpring);
        }
    }
}
