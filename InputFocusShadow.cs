using Microsoft.UI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;

namespace OffWorkWidget.WinUI;

internal static class InputFocusShadow
{
    static Windows.UI.Color IdleBorderColor(bool dark) =>
        dark ? Windows.UI.Color.FromArgb(34, 255, 255, 255) : Windows.UI.Color.FromArgb(26, 0, 0, 0);

    static Windows.UI.Color FocusBorderColor(bool dark) =>
        dark ? Windows.UI.Color.FromArgb(255, 10, 132, 255) : Windows.UI.Color.FromArgb(255, 0, 122, 255);

    internal static Grid Wrap(Control input)
    {
        input.UseSystemFocusVisuals = false;
        var transparent = new SolidColorBrush(Colors.Transparent);
        foreach (string state in new[] { "", "PointerOver", "Focused", "Disabled" })
            input.Resources.SetResource("TextControlBorderBrush" + state, transparent);
        input.Resources.SetResource("TextControlBorderThemeThickness", new Thickness(0));
        input.Resources.SetResource("TextControlBorderThemeThicknessFocused", new Thickness(0));

        var ringBrush = new SolidColorBrush();
        var focusRing = new Border
        {
            IsHitTestVisible = false,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            VerticalAlignment = VerticalAlignment.Stretch,
            CornerRadius = input.CornerRadius,
            BorderBrush = ringBrush,
            BorderThickness = new Thickness(1)
        };

        var host = new Grid();
        host.Children.Add(input);
        host.Children.Add(focusRing);

        void UpdateRing(bool focused)
        {
            bool dark = input.ActualTheme == ElementTheme.Dark;
            focusRing.CornerRadius = input.CornerRadius;
            focusRing.BorderThickness = focused ? new Thickness(1.5) : new Thickness(1);
            ringBrush.Color = focused ? FocusBorderColor(dark) : IdleBorderColor(dark);
        }

        UpdateRing(false);
        input.GotFocus += (_, __) => UpdateRing(true);
        input.LostFocus += (_, __) => UpdateRing(false);
        input.Loaded += (_, __) => UpdateRing(input.FocusState != FocusState.Unfocused);
        input.ActualThemeChanged += (_, __) => UpdateRing(input.FocusState != FocusState.Unfocused);
        host.Unloaded += (_, __) => UpdateRing(false);
        return host;
    }

    internal static void InstallBlankClickBlur(Panel container)
    {
        if (container.Background == null) container.Background = new SolidColorBrush(Colors.Transparent);
        var sink = new Button
        {
            Width = 1,
            Height = 1,
            MinWidth = 0,
            MinHeight = 0,
            Padding = new Thickness(0),
            BorderThickness = new Thickness(0),
            Background = new SolidColorBrush(Colors.Transparent),
            Opacity = 0,
            IsHitTestVisible = false,
            IsTabStop = false,
            UseSystemFocusVisuals = false,
            HorizontalAlignment = HorizontalAlignment.Left,
            VerticalAlignment = VerticalAlignment.Top
        };
        sink.LostFocus += (_, __) => sink.IsTabStop = false;
        if (container is Grid)
        {
            Grid.SetRow(sink, 0);
            Grid.SetColumn(sink, 0);
        }
        container.Children.Insert(0, sink);

        container.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler((_, args) =>
        {
            if (container.XamlRoot == null) return;
            var focused = FocusManager.GetFocusedElement(container.XamlRoot) as DependencyObject;
            if (!IsTextInputOrDescendant(focused)) return;
            if (IsTextInputOrDescendant(args.OriginalSource as DependencyObject)) return;

            // Defer focus shift out of PointerPressed so WinUI never re-enters focus/layout
            // while pointer routing or an active effect/overlay is unwinding.
            container.DispatcherQueue?.TryEnqueue(() =>
            {
                if (container.XamlRoot == null || sink.XamlRoot == null) return;
                var current = FocusManager.GetFocusedElement(container.XamlRoot) as DependencyObject;
                if (!ReferenceEquals(current, focused)) return;
                sink.IsTabStop = true;
                try { sink.Focus(FocusState.Programmatic); }
                catch { sink.IsTabStop = false; }
            });
        }), true);
    }

    static bool IsTextInputOrDescendant(DependencyObject? element)
    {
        while (element != null)
        {
            if (element is TextBox or PasswordBox) return true;
            element = VisualTreeHelper.GetParent(element);
        }
        return false;
    }
}
