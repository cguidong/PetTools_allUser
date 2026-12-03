using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Serialization;
using Microsoft.UI;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Input;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Animation;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Foundation;
using Windows.Graphics;

namespace OffWorkWidget.WinUI;

public sealed partial class MainWindow
{
    void BuildCoinBank()
    {
        var jarImage = new Image
        {
            Width = 32, Height = 36, Stretch = Stretch.Uniform,
            IsHitTestVisible = false
        };
        jarImage.ImageFailed += (_, __) => { };
        try { jarImage.Source = new BitmapImage(new Uri("ms-appx:///assets/coin-jar.png")); }
        catch { }
        var jarLift = new TranslateTransform();
        var floatStory = new Storyboard();
        var lift = new DoubleAnimation
        {
            From = 0, To = -3.2, Duration = new Duration(TimeSpan.FromSeconds(2.8)),
            AutoReverse = true, RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        Storyboard.SetTarget(lift, jarLift); Storyboard.SetTargetProperty(lift, "Y");
        floatStory.Children.Add(lift);

        coinJarFillLayer = new Canvas
        {
            Width = 32, Height = 36, IsHitTestVisible = false,
            Clip = new RectangleGeometry { Rect = new Rect(9.5, 12.5, 14, 19) }
        };
        var jarFloat = new Grid { Width = 32, Height = 36 };
        jarFloat.RenderTransform = jarLift;
        jarFloat.Children.Add(jarImage);
        jarFloat.Children.Add(coinJarFillLayer);

        var jarHost = new Grid { Width = 32, Height = 36 };
        jarHost.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = 14, Height = 3, HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 1),
            Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(48, 20, 12, 6))
        });
        jarHost.Children.Add(jarFloat);

        // Defer ScalarTransition until after first visual-tree Load to avoid WinUI 3 E_UNEXPECTED (0x8000FFFF)
        // when ShowCoinJar=true triggers Opacity updates during MainWindow construction.
        coinJarVisualHost = new Viewbox
        {
            Width = 19, Height = 21, Stretch = Stretch.Uniform, Child = jarHost
        };
        coinBankButton.Content = coinJarVisualHost;
        coinBankButton.Padding = new Thickness(0); coinBankButton.MinWidth = coinBankButton.MinHeight = 0;
        coinBankButton.BorderThickness = new Thickness(0); coinBankButton.Background = new SolidColorBrush(Colors.Transparent);
        coinBankButton.IsTabStop = false;
        coinBankButton.UseSystemFocusVisuals = false;
        coinBankButton.FocusVisualPrimaryThickness = new Thickness(0);
        coinBankButton.FocusVisualSecondaryThickness = new Thickness(0);
        coinBankButton.Resources.SetResource("ButtonBackgroundPointerOver", new SolidColorBrush(Colors.Transparent));
        coinBankButton.Resources.SetResource("ButtonBackgroundPressed", new SolidColorBrush(Colors.Transparent));
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(coinBankButton, "查看可用金币");
        coinBankButton.DoubleTapped += (_, e) => e.Handled = true;
        coinBankButton.RenderTransform = coinJarPosition;
        coinBankBalance.Opacity = 0;
        coinBankButton.PointerEntered += (_, __) => { coinJarHovered = true; ShowCoinBankBalance(fromHover: true); };
        coinBankButton.PointerExited += (_, __) => { coinJarHovered = false; if (!coinJarClickPinned) HideCoinBankBalance(); };
        coinBankButton.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(CoinJarPointerPressed), true);
        coinBankButton.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(CoinJarPointerMoved), true);
        coinBankButton.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(CoinJarPointerReleased), true);
        coinBankButton.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(CoinJarPointerCaptureLost), true);
        coinBankButton.Click += (_, __) => { if (!coinJarMoved && !suppressCoinJarClick) ShowCoinBankBalance(fromHover: false); };
        surface.SizeChanged += (_, __) => ApplyCoinJarPosition();
        coinJarFloatStory = floatStory;
        coinBankButton.Loaded += (_, __) =>
        {
            if (startupSafeModeActive) return;
            if (uiSettings.AnimationsEnabled)
            {
                try
                {
                    if (coinJarVisualHost != null && coinJarVisualHost.OpacityTransition == null)
                        coinJarVisualHost.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(360) };
                    if (coinBankBalance.OpacityTransition == null)
                        coinBankBalance.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(180) };
                }
                catch { }
            }
            // Start the floating Storyboard asynchronously after the initial Loaded pass completes
            // and guard against WinUI 3 E_UNEXPECTED (0x8000FFFF) on packaged/Win10 startup.
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (disposed || exiting || !coinBankButton.IsLoaded) return;
                if (uiSettings.AnimationsEnabled)
                {
                    try
                    {
                        floatStory.Stop();
                        floatStory.Begin();
                    }
                    catch (Exception ex)
                    {
                        jarLift.Y = -1;
                        try { App.RecordEvent("coin-jar-float-fallback: " + ex.HResult.ToString("X8")); } catch { }
                    }
                }
                else
                {
                    try { floatStory.Stop(); } catch { }
                    jarLift.Y = -1;
                }
            });
        };
        coinBankButton.Unloaded += (_, __) =>
        {
            try { floatStory.Stop(); } catch { }
        };
        coinBankBalance.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(225, 35, 35, 40));
        coinBankBalance.CornerRadius = new CornerRadius(10);
        coinBankBalanceText.Foreground = new SolidColorBrush(Colors.White);
        coinBankBalance.Child = coinBankBalanceText;
        privacy.BalanceChanged += UpdateCoinJarFill;
        UpdateCoinJarFill();
        surface.Children.Add(coinBankBalance); surface.Children.Add(coinBankButton);
    }

    void ApplyCoinJarPosition()
    {
        if (surface.ActualWidth <= 0 || surface.ActualHeight <= 0)
        { coinJarPosition.X = coinJarPosition.Y = 0; PositionCoinBankBalance(); return; }
        double scale = PhysicalScale, inset = 12 * scale;
        if (settings.CoinJarX < 0 || settings.CoinJarY < 0)
        {
            coinJarPosition.X = 0;
            coinJarPosition.Y = Math.Min(34 * scale, Math.Max(0, surface.ActualHeight - coinBankButton.Height))
                - (surface.ActualHeight - coinBankButton.Height - 10 * scale);
            PositionCoinBankBalance(); return;
        }
        double maxX = Math.Max(inset, surface.ActualWidth - coinBankButton.Width - inset);
        double maxY = Math.Max(inset, surface.ActualHeight - coinBankButton.Height - inset);
        double x = inset + Math.Clamp(settings.CoinJarX, 0, 1) * (maxX - inset);
        double y = inset + Math.Clamp(settings.CoinJarY, 0, 1) * (maxY - inset);
        coinJarPosition.X = x - (surface.ActualWidth - coinBankButton.Width - 4 * scale);
        coinJarPosition.Y = y - (surface.ActualHeight - coinBankButton.Height - 10 * scale);
        PositionCoinBankBalance();
    }

    void CoinJarPointerPressed(object sender, PointerRoutedEventArgs e)
    {
        if (!e.GetCurrentPoint(coinBankButton).Properties.IsLeftButtonPressed) return;
        coinJarPointerDown = true; coinJarMoved = false; suppressCoinJarClick = false;
        coinJarPressPoint = e.GetCurrentPoint(surface).Position;
        coinJarPressPosition = new Point(coinJarPosition.X, coinJarPosition.Y);
        coinBankButton.CapturePointer(e.Pointer);
        e.Handled = true;
    }

    void CoinJarPointerMoved(object sender, PointerRoutedEventArgs e)
    {
        if (!coinJarPointerDown) return;
        Point point = e.GetCurrentPoint(surface).Position;
        double dx = point.X - coinJarPressPoint.X, dy = point.Y - coinJarPressPoint.Y;
        if (!coinJarMoved && dx * dx + dy * dy < 16 * PhysicalScale * PhysicalScale) { e.Handled = true; return; }
        coinJarMoved = true;
        suppressCoinJarClick = true;
        double inset = 12 * PhysicalScale;
        double maxX = Math.Max(inset, surface.ActualWidth - coinBankButton.Width - inset);
        double maxY = Math.Max(inset, surface.ActualHeight - coinBankButton.Height - inset);
        double baseX = surface.ActualWidth - coinBankButton.Width - 4 * PhysicalScale;
        double baseY = surface.ActualHeight - coinBankButton.Height - 10 * PhysicalScale;
        double x = Math.Clamp(baseX + coinJarPressPosition.X + dx, inset, maxX);
        double y = Math.Clamp(baseY + coinJarPressPosition.Y + dy, inset, maxY);
        settings.CoinJarX = maxX > inset ? (x - inset) / (maxX - inset) : 0;
        settings.CoinJarY = maxY > inset ? (y - inset) / (maxY - inset) : 0;
        ApplyCoinJarPosition();
        e.Handled = true;
    }

    void CoinJarPointerReleased(object sender, PointerRoutedEventArgs e)
    {
        if (!coinJarPointerDown) return;
        bool moved = coinJarMoved;
        coinJarPointerDown = false;
        coinBankButton.ReleasePointerCapture(e.Pointer);
        if (moved) Save();
        else
        {
            suppressCoinJarClick = true;
            ShowCoinBankBalance(fromHover: false);
        }
        DispatcherQueue.TryEnqueue(() => suppressCoinJarClick = false);
        e.Handled = true;
    }

    void CoinJarPointerCaptureLost(object sender, PointerRoutedEventArgs e)
    {
        if (!coinJarPointerDown) return;
        bool moved = coinJarMoved;
        coinJarPointerDown = false;
        if (moved) Save();
        DispatcherQueue.TryEnqueue(() => suppressCoinJarClick = false);
    }

    void UpdateCoinJarFill()
    {
        if (disposed || exiting) return;
        if (!DispatcherQueue.HasThreadAccess) { DispatcherQueue.TryEnqueue(UpdateCoinJarFill); return; }
        var layer = coinJarFillLayer;
        if (layer == null) return;
        int balance;
        try { balance = privacy.CoinBalance; }
        catch { return; }
        layer.Children.Clear();
        int level = balance <= 100 ? 1 : balance <= 500 ? 2 : balance < 1000 ? 3 : 4;
        if (balance <= 0) return;
        var fill = new LinearGradientBrush { StartPoint = new Point(.5, 0), EndPoint = new Point(.5, 1) };
        fill.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(255, 255, 230, 160), Offset = 0 });
        fill.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(255, 227, 166, 60), Offset = .6 });
        fill.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(255, 193, 122, 34), Offset = 1 });
        var face = new SolidColorBrush(Windows.UI.Color.FromArgb(140, 255, 217, 128));
        var edge = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 158, 102, 24));
        var glint = new SolidColorBrush(Windows.UI.Color.FromArgb(210, 255, 255, 244));
        layer.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse
        {
            Width = 15, Height = 3.4, Fill = new SolidColorBrush(Windows.UI.Color.FromArgb(38, 0, 0, 0))
        });
        Canvas.SetLeft(layer.Children[0], 8.8); Canvas.SetTop(layer.Children[0], 28.2);
        var rows = new (double Top, double[] Lefts, double Width, double Height)[]
        {
            (27.2, new[] { 9.4, 15.4 }, 6.8, 4.2),
            (23.2, new[] { 10.6, 16.6 }, 6.8, 4.2),
            (19.2, new[] { 9.2, 15.2 }, 6.8, 4.2),
            (15.2, new[] { 11.2, 16.8 }, 6.8, 4.2)
        };
        for (int row = 0; row < level && row < rows.Length; row++)
        {
            var (top, lefts, width, height) = rows[row];
            foreach (double left in lefts)
            {
                var coin = new Microsoft.UI.Xaml.Shapes.Ellipse
                {
                    Width = width, Height = height, Fill = fill, Stroke = edge, StrokeThickness = .5
                };
                Canvas.SetLeft(coin, left); Canvas.SetTop(coin, top); layer.Children.Add(coin);
                var core = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = width * .56, Height = height * .5, Fill = face };
                Canvas.SetLeft(core, left + width * .22); Canvas.SetTop(core, top + height * .24); layer.Children.Add(core);
                var shine = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 1.1, Height = .6, Fill = glint };
                Canvas.SetLeft(shine, left + width * .22); Canvas.SetTop(shine, top + .5); layer.Children.Add(shine);
            }
        }
        var sheen = new Border
        {
            Width = 2.2, Height = 13, CornerRadius = new CornerRadius(1),
            Background = new SolidColorBrush(Windows.UI.Color.FromArgb(64, 255, 255, 255))
        };
        Canvas.SetLeft(sheen, 8.3); Canvas.SetTop(sheen, 15.5); layer.Children.Add(sheen);
    }


    UIElement? coinJarVisualHost;
    Storyboard? coinJarFloatStory;
    bool coinJarHovered, coinJarClickPinned;

    void HideCoinBankBalance(bool immediate = false)
    {
        coinJarClickPinned = false;
        coinBankTimer?.Stop();
        if (immediate)
        {
            coinBankBalance.Opacity = 0;
            coinBankBalance.Visibility = Visibility.Collapsed;
        }
        else if (coinBankBalance.Visibility == Visibility.Visible)
        {
            coinBankBalance.Opacity = 0;
        }
    }

    void ShowCoinBankBalance(bool fromHover = false)
    {
        if (!fromHover && coinJarClickPinned && coinBankBalance.Visibility == Visibility.Visible && coinBankBalance.Opacity > 0.5)
        {
            HideCoinBankBalance();
            return;
        }
        try { coinBankBalanceText.Text = "可用金币  " + privacy.CoinBalance.ToString("N0", CultureInfo.InvariantCulture); }
        catch (IOException ex) { App.RecordEvent("coin balance read failed: " + ex.Message); return; }
        UpdateCoinJarFill();
        coinBankBalance.Visibility = Visibility.Visible;
        PositionCoinBankBalance();
        coinBankBalance.Opacity = 1;
        if (fromHover)
        {
            coinBankTimer?.Stop();
            return;
        }
        coinJarClickPinned = true;
        if (coinBankTimer == null)
        {
            coinBankTimer = DispatcherQueue.CreateTimer();
            coinBankTimer.Interval = TimeSpan.FromSeconds(4);
            coinBankTimer.IsRepeating = false;
            coinBankTimer.Tick += (_, __) =>
            {
                coinJarClickPinned = false;
                if (!coinJarHovered) coinBankBalance.Opacity = 0;
            };
        }
        coinBankTimer.Stop(); coinBankTimer.Start();
    }

    void PositionCoinBankBalance()
    {
        if (coinBankBalance.Visibility != Visibility.Visible || surface.ActualWidth <= 0 || surface.ActualHeight <= 0) return;
        coinBankBalance.Margin = new Thickness(0);
        coinBankBalance.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        double width = coinBankBalance.DesiredSize.Width, height = coinBankBalance.DesiredSize.Height;
        double scale = PhysicalScale, gap = 3 * scale, edge = 4 * scale;
        double jarX = surface.ActualWidth - coinBankButton.Width - 4 * scale + coinJarPosition.X;
        double jarY = surface.ActualHeight - coinBankButton.Height - 10 * scale + coinJarPosition.Y;
        double x = Math.Clamp(jarX + (coinBankButton.Width - width) / 2, edge, Math.Max(edge, surface.ActualWidth - width - edge));
        double y = jarY - height - gap;
        if (y < edge) y = jarY + coinBankButton.Height + gap;
        y = Math.Clamp(y, edge, Math.Max(edge, surface.ActualHeight - height - edge));
        coinBankBalance.Margin = new Thickness(x, y, 0, 0);
    }

    void PositionCoinLayer()
    {
        double scale = PhysicalScale;
        var origin = surface.TransformToVisual(hostSurface).TransformPoint(new Point(0, 0));
        coinOverlay.Width = surface.Width;
        coinOverlay.Height = surface.Height + CoinHeadroom * scale;
        coins.Width = surface.Width / scale;
        coins.Height = surface.Height / scale + CoinHeadroom;
        coinPopup.HorizontalOffset = origin.X;
        coinPopup.VerticalOffset = origin.Y - CoinHeadroom * scale;
    }

    void TrackCoinLayer(object? sender, object args)
    {
        if (disposed || !IsWindowVisible(hwnd) || IsIconic(hwnd)) { CloseCoinLayer(); return; }
        MakeCoinPopupClickThrough();
        PositionCoinLayer();
    }

    IntPtr coinPopupWindow;

    void MakeCoinPopupClickThrough()
    {
        // The overlay popup owns the cursor while coins are in the air and pins it
        // to the arrow; make it transparent and answer its WM_SETCURSOR.
        if (coinPopupWindow != IntPtr.Zero && IsWindow(coinPopupWindow) && IsWindowVisible(coinPopupWindow)) return;
        if (coinPopupWindow != IntPtr.Zero)
        {
            if (popupSubclass != null && IsWindow(coinPopupWindow))
                try { RemoveWindowSubclass(coinPopupWindow, popupSubclass, (UIntPtr)1); } catch { }
            coinPopupWindow = IntPtr.Zero;
        }
        {
            IntPtr found = IntPtr.Zero;
            IntPtr fallbackFound = IntPtr.Zero;
            EnumWindows((candidate, _) =>
            {
                uint pid;
                GetWindowThreadProcessId(candidate, out pid);
                if (pid != (uint)Environment.ProcessId || !IsWindowVisible(candidate)) return true;
                var name = new StringBuilder(64);
                GetClassName(candidate, name, name.Capacity);
                if (name.ToString() != "Microsoft.UI.Content.PopupWindowSiteBridge") return true;
                // Only match popups owned by MainWindow so we never hijack SettingsWindow flyouts/pickers.
                IntPtr owner = GetWindow(candidate, 4 /* GW_OWNER */);
                if (owner == hwnd)
                {
                    found = candidate;
                    return false;
                }
                if (settingsWindow == null && fallbackFound == IntPtr.Zero)
                    fallbackFound = candidate;
                return true;
            }, IntPtr.Zero);
            coinPopupWindow = found != IntPtr.Zero ? found : fallbackFound;
        }
        if (coinPopupWindow == IntPtr.Zero) return;
        int noBorder = -2, ncRenderingDisabled = 1, doNotRound = 1;
        DwmSetWindowAttribute(coinPopupWindow, 34, ref noBorder, 4); // DWMWA_BORDER_COLOR = NONE
        DwmSetWindowAttribute(coinPopupWindow, 33, ref doNotRound, 4); // DWMWA_WINDOW_CORNER_PREFERENCE = DONOTROUND
        DwmSetWindowAttribute(coinPopupWindow, 2, ref ncRenderingDisabled, 4); // DWMWA_NCRENDERING_POLICY = DISABLED (kills DWM drop shadow bleed)
        long style = GetWindowLongPtr(coinPopupWindow, -20 /* GWL_EXSTYLE */).ToInt64();
        long clickThrough = style | 0x00000020 /* WS_EX_TRANSPARENT */ | 0x08000000 /* WS_EX_NOACTIVATE */ | 0x00000080 /* WS_EX_TOOLWINDOW */;
        if (clickThrough != style) SetWindowLongPtr(coinPopupWindow, -20, new IntPtr(clickThrough));
        popupSubclass ??= (h, msg, wParam, lParam, id, data) =>
        {
            if (msg == 0x0082 /* WM_NCDESTROY */)
            {
                try { RemoveWindowSubclass(h, popupSubclass!, id); } catch { }
                if (coinPopupWindow == h) coinPopupWindow = IntPtr.Zero;
                return DefSubclassProcCursor(h, msg, wParam, lParam);
            }
            if (disposed || exiting) return DefSubclassProcCursor(h, msg, wParam, lParam);
            if (msg == 0x0084 /* WM_NCHITTEST */) return new IntPtr(-1); // HTTRANSPARENT
            if (msg == 0x0020 /* WM_SETCURSOR */ && (unchecked((long)lParam) & 0xFFFF) == 1 &&
                TryGetHoverPoint(out Point point) && IsCursorOverHandArea(point))
            {
                SetCursor(handCursor);
                return new IntPtr(1);
            }
            return DefSubclassProcCursor(h, msg, wParam, lParam);
        };
        SetWindowSubclass(coinPopupWindow, popupSubclass, (UIntPtr)1, UIntPtr.Zero);
    }

    SUBCLASSPROC? popupSubclass;


}
