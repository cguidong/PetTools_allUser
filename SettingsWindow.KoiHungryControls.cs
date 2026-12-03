using System;
using System.Globalization;
using System.IO;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace OffWorkWidget.WinUI;

public sealed partial class SettingsWindow
{
    FrameworkElement BuildKoiHungryTimeControl(Action<string> showNotice)
    {
        var content = new StackPanel { Spacing = 0, Margin = new Thickness(0, 0, 0, 2) };
        var header = new Grid { Height = 34 };
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(72) });
        header.ColumnDefinitions.Add(new ColumnDefinition());
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(62) });
        header.Children.Add(new TextBlock
        {
            Text = "追鼠标时间", Foreground = subInkBrush, FontSize = 12,
            VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
        });

        content.Children.Add(header);

        var slider = new Slider
        {
            Minimum = 2, Maximum = 8, StepFrequency = 1, SmallChange = 1,
            Value = privacy.Koi3DHungryFollowHours, IsThumbToolTipEnabled = false,
            Height = 28, MinHeight = 0, HorizontalAlignment = HorizontalAlignment.Stretch,
            Margin = new Thickness(6, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center
        };
        AutomationProperties.SetName(slider, "追鼠标时间（小时）");
        var readout = CreateSliderReadout(slider, privacy.Koi3DHungryFollowHours, 2, 8, 1,
            hours => hours.ToString("0", CultureInfo.InvariantCulture) + " 小时", "追鼠标时间", integersOnly: true);
        Grid.SetColumn(readout.View, 2);
        header.Children.Add(readout.View);
        var track = new SolidColorBrush(Windows.UI.Color.FromArgb(40, 128, 128, 136));
        var thumb = new SolidColorBrush(Microsoft.UI.Colors.White);
        foreach (string suffix in new[] { "", "PointerOver", "Pressed" })
        {
            slider.Resources.SetResource("SliderTrackValueFill" + suffix, footerSaveBgBrush);
            slider.Resources.SetResource("SliderTrackFill" + suffix, track);
            slider.Resources.SetResource("SliderThumbBackground" + suffix, thumb);
        }
        Grid.SetColumn(slider, 1);
        header.Children.Add(slider);
        var statusText = new TextBlock
        {
            Text = "提前 1 小时跃水提醒", Foreground = subInkBrush, Opacity = 0.75, FontSize = 10.5,
            Margin = new Thickness(78, -1, 0, 4),
            MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis,
            IsTextScaleFactorEnabled = false
        };
        content.Children.Add(statusText);

        // Breeding-mode-only toggle: allow up to 6 colony fish to progressively join cursor following
        var multiFollowRow = new Grid { Margin = new Thickness(0, 6, 0, 4), MinHeight = 36 };
        multiFollowRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        multiFollowRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var multiFollowLabels = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 10, 0) };
        multiFollowLabels.Children.Add(new TextBlock
        {
            Text = "多鱼跟随", Foreground = subInkBrush, FontSize = 12,
            TextWrapping = TextWrapping.NoWrap, IsTextScaleFactorEnabled = false
        });
        multiFollowLabels.Children.Add(new TextBlock
        {
            Text = "久不喂食时依次多鱼出缸（最多 6 条）", Foreground = subInkBrush, Opacity = 0.75, FontSize = 10.5,
            MaxLines = 1, TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis,
            IsTextScaleFactorEnabled = false
        });
        multiFollowRow.Children.Add(multiFollowLabels);
        var multiFollowSwitch = CreateGreenSwitch(privacy.Koi3DMultiFishFollowEnabled);
        // Match hungrySwitch's right margin so both switches align cleanly and pressed knob never clips.
        multiFollowSwitch.Margin = new Thickness(0, 0, 10, 0);
        AutomationProperties.SetName(multiFollowSwitch, "多鱼跟随");
        Grid.SetColumn(multiFollowSwitch, 1);
        multiFollowRow.Children.Add(multiFollowSwitch);
        bool multiShown = privacy.Koi3DBreedingEnabled;
        var multiRevealHost = new Border
        {
            Child = multiFollowRow,
            Visibility = multiShown ? Visibility.Visible : Visibility.Collapsed,
            Opacity = multiShown ? 1 : 0,
            IsHitTestVisible = multiShown
        };
        var multiClip = new RectangleGeometry();
        var multiAnimClock = new System.Diagnostics.Stopwatch();
        bool multiAnimActive = false;
        double multiFromH = 0, multiTargetH = 0, multiCurH = 0, multiFromOp = multiShown ? 1 : 0;
        content.Children.Add(multiRevealHost);

        static string FormatSpan(TimeSpan span)
        {
            int totalMins = Math.Max(1, (int)Math.Round(span.TotalMinutes));
            int h = totalMins / 60;
            int m = totalMins % 60;
            if (h <= 0) return $"{m}分钟";
            return m == 0 ? $"{h}小时" : $"{h}小时{m}分";
        }

        string BuildStatusText(double followHours)
        {
            double reminderHours = Koi3DHungerPolicy.ReminderStartHours(followHours);
            DateTimeOffset lastFeed;
            try { lastFeed = privacy.Koi3DLastFeedUtc; }
            catch { return "提前1小时跃水提醒"; }
            if (lastFeed == DateTimeOffset.MinValue)
                return "尚未喂食 · 提前1小时跃水";
            var elapsed = DateTimeOffset.UtcNow - lastFeed;
            if (elapsed < TimeSpan.Zero) elapsed = TimeSpan.Zero;
            double elapsedHours = elapsed.TotalHours;
            if (elapsedHours >= followHours)
            {
                if (privacy.Koi3DBreedingEnabled && privacy.Koi3DMultiFishFollowEnabled)
                {
                    int fishCap = 1;
                    try { fishCap = Math.Clamp(privacy.GetKoi3DActiveColony().Length, 1, Koi3DHungerPolicy.MaxSimultaneousFollowFish); }
                    catch { }
                    int following = 0;
                    bool nextBreaching = false;
                    for (int s = 0; s < fishCap; s++)
                    {
                        var sm = Koi3DHungerPolicy.SlotModeAt(s, elapsedHours, followHours);
                        if (sm == Koi3DHungryMode.FollowCursor) following++;
                        else if (sm == Koi3DHungryMode.BreachJump) nextBreaching = true;
                    }
                    if (following >= fishCap && fishCap > 1)
                        return $"已出动 {following} 条鱼追鼠标讨食中";
                    if (nextBreaching && following < fishCap)
                        return $"{following} 条追鼠标中 · 第{following + 1}条跃水提醒";
                    if (following < fishCap)
                    {
                        double nextRemH = Koi3DHungerPolicy.SlotReminderStartHours(following, followHours) - elapsedHours;
                        if (nextRemH > 0)
                            return $"{following} 条追鼠标中 · {FormatSpan(TimeSpan.FromHours(nextRemH))}后第{following + 1}条跃水";
                    }
                }
                return $"{FormatSpan(elapsed)}未喂 · 追鼠标讨食中";
            }
            if (elapsedHours >= reminderHours)
            {
                var toFollow = TimeSpan.FromHours(followHours) - elapsed;
                return $"跃水提醒中 · {FormatSpan(toFollow)}后追鼠标";
            }
            var toReminder = TimeSpan.FromHours(reminderHours) - elapsed;
            string fedPrefix = elapsed.TotalMinutes < 1.0 ? "刚刚喂过" : $"{FormatSpan(elapsed)}前喂过";
            return $"{fedPrefix} · {FormatSpan(toReminder)}后跃水";
        }

        void Sync()
        {
            double hours = privacy.Koi3DHungryFollowHours;
            readout.Sync(hours);
            statusText.Text = BuildStatusText(hours);
            AutomationProperties.SetHelpText(slider,
                $"未投喂 {Koi3DHungerPolicy.ReminderStartHours(hours):0.#} 小时开始跃水提醒，之后每 3–5 分钟随机跃水；{hours:0.#} 小时跟随鼠标。靠近鱼缸暂停跃水。");
        }

        bool controlDisposed = false;
        void FinishMultiReveal()
        {
            if (multiAnimActive) { CompositionTarget.Rendering -= StepMultiReveal; multiAnimActive = false; }
            multiAnimClock.Stop();
            if (windowClosed || controlDisposed) return;
            multiRevealHost.Clip = null;
            multiRevealHost.Height = double.NaN;
            multiRevealHost.Opacity = multiShown ? 1 : 0;
            multiRevealHost.Visibility = multiShown ? Visibility.Visible : Visibility.Collapsed;
            multiRevealHost.IsHitTestVisible = multiShown;
            multiCurH = multiShown ? multiRevealHost.ActualHeight : 0;
        }
        void StepMultiReveal(object? s, object e)
        {
            if (windowClosed || controlDisposed) { FinishMultiReveal(); return; }
            double t = Math.Clamp(multiAnimClock.Elapsed.TotalMilliseconds / 180.0, 0, 1);
            double eased = 1 - Math.Pow(1 - t, 3);
            multiCurH = multiFromH + (multiTargetH - multiFromH) * eased;
            multiRevealHost.Height = Math.Max(0, multiCurH);
            multiRevealHost.Opacity = multiFromOp + ((multiShown ? 1.0 : 0.0) - multiFromOp) * eased;
            multiClip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, content.ActualWidth), Math.Max(0, multiCurH));
            multiRevealHost.Clip = multiClip;
            if (t >= 1) FinishMultiReveal();
        }
        void SetMultiRevealShown(bool show, bool animate)
        {
            if (windowClosed || controlDisposed) return;
            if (multiShown == show && !multiAnimActive) return;
            multiShown = show;
            if (!animate || !root.IsLoaded || !animationSettings.AnimationsEnabled) { FinishMultiReveal(); return; }
            multiFromH = multiAnimActive ? multiCurH : (multiRevealHost.Visibility == Visibility.Collapsed ? 0 : multiRevealHost.ActualHeight);
            multiFromOp = multiRevealHost.Opacity;
            if (show)
            {
                multiRevealHost.Visibility = Visibility.Visible;
                multiRevealHost.Height = double.NaN;
                multiRevealHost.Measure(new Windows.Foundation.Size(Math.Max(160, content.ActualWidth), double.PositiveInfinity));
                multiTargetH = Math.Max(1, multiRevealHost.DesiredSize.Height);
            }
            else
            {
                multiTargetH = 0;
            }
            multiRevealHost.IsHitTestVisible = show;
            multiRevealHost.Height = Math.Max(0, multiFromH);
            multiAnimClock.Restart();
            if (!multiAnimActive) { multiAnimActive = true; CompositionTarget.Rendering += StepMultiReveal; }
        }

        bool syncingMultiSwitch = false;
        void SyncMultiFollowToggle()
        {
            SetMultiRevealShown(privacy.Koi3DBreedingEnabled, animate: true);
            bool enabled = privacy.Koi3DMultiFishFollowEnabled;
            if (multiFollowSwitch.IsOn != enabled)
            {
                syncingMultiSwitch = true;
                try { multiFollowSwitch.IsOn = enabled; }
                finally { syncingMultiSwitch = false; }
            }
        }
        int multiSaveRev = 0;
        multiFollowSwitch.Toggled += async (_, __) =>
        {
            if (windowClosed || controlDisposed || syncingMultiSwitch) return;
            int rev = ++multiSaveRev;
            bool enabled = multiFollowSwitch.IsOn;
            try
            {
                try { await privacy.WriteAsync(writer => writer.SetKoi3DMultiFishFollowEnabled(enabled)); }
                catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex)) { if (!windowClosed) showNotice("保存失败，请稍后重试。"); }
                if (windowClosed || controlDisposed || rev != multiSaveRev) return;
                SyncMultiFollowToggle();
            }
            catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex)) { }
        };

        void RefreshStatus()
        {
            if (windowClosed || controlDisposed) return;
            try
            {
                statusText.Text = BuildStatusText(privacy.Koi3DHungryFollowHours);
                SyncMultiFollowToggle();
            }
            catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex)) { }
        }
        var statusTimer = DispatcherQueue.CreateTimer();
        statusTimer.Interval = TimeSpan.FromSeconds(30);
        statusTimer.Tick += (_, __) => RefreshStatus();
        statusTimer.Start();
        Action onParamsChanged = () => DispatcherQueue.TryEnqueue(RefreshStatus);
        privacy.EffectParametersChanged += onParamsChanged;
        Action refreshDelegate = RefreshStatus;
        refreshKoiHungryStatus = refreshDelegate;
        void CleanupStatus()
        {
            controlDisposed = true;
            if (multiAnimActive) { CompositionTarget.Rendering -= StepMultiReveal; multiAnimActive = false; }
            multiAnimClock.Stop();
            statusTimer.Stop();
            privacy.EffectParametersChanged -= onParamsChanged;
            if (ReferenceEquals(refreshKoiHungryStatus, refreshDelegate)) refreshKoiHungryStatus = null;
        }
        Windows.Foundation.TypedEventHandler<object, WindowEventArgs>? onWindowClosed = null;
        onWindowClosed = (_, __) => { CleanupStatus(); if (onWindowClosed != null) Closed -= onWindowClosed; };
        Closed += onWindowClosed;
        content.Unloaded += (_, __) => { CleanupStatus(); if (onWindowClosed != null) Closed -= onWindowClosed; };
        int saveRevision = 0;
        bool syncingSlider = false;
        slider.ValueChanged += async (_, __) =>
        {
            if (windowClosed || syncingSlider) return;
            int revision = ++saveRevision;
            double value = slider.Value;
            try
            {
                try { await privacy.WriteAsync(writer => writer.SetKoi3DHungryFollowHours(value)); }
                catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex)) { if (!windowClosed) showNotice("保存失败，请稍后重试。"); }
                if (windowClosed || revision != saveRevision) return;
                syncingSlider = true;
                try { slider.Value = privacy.Koi3DHungryFollowHours; Sync(); }
                finally { syncingSlider = false; }
            }
            catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex)) { if (!windowClosed) showNotice("保存失败，请稍后重试。"); }
        };
        Sync();
        return content;
    }
}
