using System;
using System.Globalization;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Automation;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace OffWorkWidget.WinUI;

public sealed partial class SettingsWindow
{
    (TextBox View, Action<double> Sync) CreateSliderReadout(Slider slider, double initial, double min, double max,
        double step, Func<double, string> format, string name, bool integersOnly = false)
    {
        var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
        var box = new TextBox
        {
            Text = format(initial), Foreground = inkBrush, FontSize = 12,
            FontFamily = AppTypography.Numeric, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            TextAlignment = TextAlignment.Right, HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            Height = 28, MinHeight = 0, MinWidth = 0,
            Padding = new Thickness(6, 2, 6, 2), CornerRadius = new CornerRadius(8),
            BorderThickness = new Thickness(0), Background = transparent,
            SelectionHighlightColor = accentBlue, SelectionHighlightColorWhenNotFocused = accentBlue,
            IsSpellCheckEnabled = false, IsTextScaleFactorEnabled = false, UseSystemFocusVisuals = false
        };
        box.Resources.SetResource("TextControlBackground", transparent);
        box.Resources.SetResource("TextControlBackgroundPointerOver", timeHoverBrush);
        box.Resources.SetResource("TextControlBackgroundFocused", selectionBackgroundBrush);
        box.Resources.SetResource("TextControlBorderBrush", transparent);
        box.Resources.SetResource("TextControlBorderBrushPointerOver", transparent);
        box.Resources.SetResource("TextControlBorderBrushFocused", accentBlue);
        box.Resources.SetResource("TextControlBorderThemeThickness", new Thickness(0));
        box.Resources.SetResource("TextControlBorderThemeThicknessFocused", new Thickness(1.25));
        foreach (string suffix in new[] { "", "PointerOver", "Focused" })
            box.Resources.SetResource("TextControlForeground" + suffix, inkBrush);
        box.Loaded += (_, __) => HideTextBoxClearButton(box);
        AutomationProperties.SetName(box, name + "数值");

        bool editing = false;
        double current = initial;
        if (integersOnly)
            box.BeforeTextChanging += (_, args) =>
            {
                if (!editing) return;
                foreach (char character in args.NewText)
                    if (character < '0' || character > '9') { args.Cancel = true; break; }
            };
        void Sync(double number)
        {
            current = number;
            if (!editing) box.Text = format(number);
        }
        void Commit()
        {
            editing = false;
            box.TextAlignment = TextAlignment.Right;
            string raw = (box.Text ?? "").Trim().Replace("×", "").Replace("x", "").Replace("X", "")
                .Replace("%", "").Replace("无风", "0").Replace("小时", "").Replace("h", "").Replace("H", "");
            bool left = raw.Contains("左");
            raw = raw.Replace("左", "").Replace("右", "").Trim();
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double number) && double.IsFinite(number))
            {
                if (left && number > 0) number = -number;
                current = Math.Round(Math.Round(Math.Clamp(number, min, max) / step) * step, 1);
                slider.Value = current;
            }
            box.Text = format(current);
        }
        box.GotFocus += (_, __) =>
        {
            editing = true;
            box.TextAlignment = TextAlignment.Center;
            box.Text = step >= 1 ? Math.Round(current).ToString("0", CultureInfo.InvariantCulture)
                : current.ToString("0.0", CultureInfo.InvariantCulture);
            box.SelectAll();
        };
        box.LostFocus += (_, __) => Commit();
        box.KeyDown += (_, e) =>
        {
            if (e.Key == Windows.System.VirtualKey.Enter)
            {
                Commit();
                slider.Focus(FocusState.Programmatic);
                e.Handled = true;
            }
            else if (e.Key == Windows.System.VirtualKey.Escape)
            {
                editing = false;
                box.TextAlignment = TextAlignment.Right;
                box.Text = format(current);
                slider.Focus(FocusState.Programmatic);
                e.Handled = true;
            }
        };
        return (box, Sync);
    }
}
