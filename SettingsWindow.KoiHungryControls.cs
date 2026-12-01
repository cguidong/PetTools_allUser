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
            if (IsStealthModeActive)
                return "防窥模式下已暂停讨食";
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
                return $"{FormatSpan(elapsed)}未喂 · 追鼠标讨食中";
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
        void RefreshStatus()
        {
            if (windowClosed || controlDisposed) return;
            try { statusText.Text = BuildStatusText(privacy.Koi3DHungryFollowHours); }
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
