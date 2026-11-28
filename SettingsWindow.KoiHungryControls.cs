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
            slider.Resources.SetResource("SliderTrackValueFill" + suffix, accentBlue);
            slider.Resources.SetResource("SliderTrackFill" + suffix, track);
            slider.Resources.SetResource("SliderThumbBackground" + suffix, thumb);
        }
        Grid.SetColumn(slider, 1);
        header.Children.Add(slider);
        content.Children.Add(new TextBlock
        {
            Text = "提前 1 小时跃水提醒", Foreground = subInkBrush, Opacity = 0.7, FontSize = 10.5,
            Margin = new Thickness(78, -1, 0, 4),
            MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis,
            IsTextScaleFactorEnabled = false
        });

        void Sync()
        {
            double hours = privacy.Koi3DHungryFollowHours;
            readout.Sync(hours);
            AutomationProperties.SetHelpText(slider,
                $"未投喂 {Koi3DHungerPolicy.ReminderStartHours(hours):0.#} 小时开始跃水提醒，之后每 3–5 分钟随机跃水；{hours:0.#} 小时跟随鼠标。靠近鱼缸暂停跃水。");
        }
        int saveRevision = 0;
        bool syncingSlider = false;
        slider.ValueChanged += async (_, __) =>
        {
            if (windowClosed || syncingSlider) return;
            int revision = ++saveRevision;
            double value = slider.Value;
            try { await privacy.WriteAsync(writer => writer.SetKoi3DHungryFollowHours(value)); }
            catch (IOException) { showNotice("保存失败，请稍后重试。"); }
            if (windowClosed || revision != saveRevision) return;
            syncingSlider = true;
            try { slider.Value = privacy.Koi3DHungryFollowHours; Sync(); }
            finally { syncingSlider = false; }
        };
        Sync();
        return content;
    }
}
