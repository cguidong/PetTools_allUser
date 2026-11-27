#nullable enable
using System;
using System.Runtime.InteropServices;
using Microsoft.UI;
using Microsoft.UI.Composition;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Input;
using Microsoft.UI.Xaml.Media;
using Windows.Graphics;
using Windows.UI;

namespace OffWorkWidget.WinUI;

/// <summary>
/// Clean, borderless rounded frosted-glass first-launch user guide window.
/// Uses the exact same transparent-host + composition-clipped acrylic contour as SettingsWindow
/// so there is never a Win32 white outer bezel or double border.
/// </summary>
internal sealed class WelcomeGuideWindow : Window
{
    const double WindowCornerRadius = 24;
    readonly Action? onDismissed;
    bool dismissedNotified;
    IntPtr hwnd;
    IntPtr frameRenderHandle;
    AppWindow? appWindow;
    WinUIEx.Messaging.WindowMessageMonitor? frameMonitor;
    WinUIEx.Messaging.WindowMessageMonitor? renderFrameMonitor;
    readonly Grid windowSurface = new();
    readonly Grid windowContent = new();
    readonly SystemBackdropElement frostedBackground = new() { CornerRadius = new CornerRadius(WindowCornerRadius), IsHitTestVisible = false };
    CompositionRoundedRectangleGeometry? windowGeometry;
    bool draggingWindow;
    Win32Point dragStartCursor;
    PointInt32 dragStartPos;
    PointInt32 lastDraggedPos;

    internal WelcomeGuideWindow(ElementTheme requestedTheme, Action? onDismissed = null)
    {
        this.onDismissed = onDismissed;
        Title = "欢迎使用「有盼」";
        ExtendsContentIntoTitleBar = true;

        bool isDark = requestedTheme == ElementTheme.Dark ||
            (requestedTheme == ElementTheme.Default && Application.Current.RequestedTheme == ApplicationTheme.Dark);

        SystemBackdrop = new WinUIEx.TransparentTintBackdrop(Color.FromArgb(0, 0, 0, 0));
        if (Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported())
        {
            try { frostedBackground.SystemBackdrop = new DesktopAcrylicBackdrop(); } catch { }
        }

        var outerSurfaceBg = new SolidColorBrush(isDark ? Color.FromArgb(218, 28, 30, 36) : Color.FromArgb(228, 246, 247, 251));
        var outerBorderBrush = new SolidColorBrush(isDark ? Color.FromArgb(46, 255, 255, 255) : Color.FromArgb(30, 0, 0, 0));
        var cardBg = new SolidColorBrush(isDark ? Color.FromArgb(185, 44, 46, 54) : Color.FromArgb(225, 255, 255, 255));
        var cardBorder = new SolidColorBrush(isDark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0));
        var badgeBg = new SolidColorBrush(isDark ? Color.FromArgb(42, 10, 132, 255) : Color.FromArgb(22, 0, 122, 255));
        var closeBg = new SolidColorBrush(isDark ? Color.FromArgb(24, 255, 255, 255) : Color.FromArgb(14, 0, 0, 0));
        var closeHover = new SolidColorBrush(isDark ? Color.FromArgb(44, 255, 255, 255) : Color.FromArgb(28, 0, 0, 0));
        var closePressed = new SolidColorBrush(isDark ? Color.FromArgb(62, 255, 255, 255) : Color.FromArgb(42, 0, 0, 0));
        var inkBrush = new SolidColorBrush(isDark ? Color.FromArgb(255, 244, 246, 250) : Color.FromArgb(255, 26, 28, 34));
        var subInkBrush = new SolidColorBrush(isDark ? Color.FromArgb(215, 198, 204, 214) : Color.FromArgb(215, 86, 92, 104));
        var accentBrush = new SolidColorBrush(isDark ? Color.FromArgb(255, 64, 156, 255) : Color.FromArgb(255, 0, 122, 255));
        var accentHover = new SolidColorBrush(isDark ? Color.FromArgb(255, 88, 170, 255) : Color.FromArgb(255, 0, 108, 230));
        var accentPressed = new SolidColorBrush(isDark ? Color.FromArgb(255, 48, 138, 235) : Color.FromArgb(255, 0, 94, 204));
        var whiteBrush = new SolidColorBrush(Colors.White);
        var dividerBrush = new SolidColorBrush(isDark ? Color.FromArgb(28, 255, 255, 255) : Color.FromArgb(18, 0, 0, 0));

        var root = new Grid
        {
            RequestedTheme = requestedTheme
        };
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        // Draggable custom header (borderless, matching SettingsWindow)
        var headerGrid = new Grid
        {
            Padding = new Thickness(22, 18, 16, 12),
            Background = new SolidColorBrush(Colors.Transparent)
        };
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        headerGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        var titleStack = new StackPanel { Spacing = 4 };
        titleStack.Children.Add(new TextBlock
        {
            Text = "欢迎来到「有盼」",
            FontFamily = AppTypography.Ui,
            FontSize = 19,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = inkBrush,
            IsTextScaleFactorEnabled = false
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = "把下班，设成期待——半分钟了解桌角藏着的好玩功能",
            FontFamily = AppTypography.Ui,
            FontSize = 12,
            Foreground = subInkBrush,
            TextWrapping = TextWrapping.Wrap,
            IsTextScaleFactorEnabled = false
        });
        headerGrid.Children.Add(titleStack);

        var closeBtn = new Button
        {
            Content = new FontIcon
            {
                Glyph = "\uE8BB", FontSize = 11, Foreground = subInkBrush,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                IsTextScaleFactorEnabled = false
            },
            Width = 28, Height = 28, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
            CornerRadius = new CornerRadius(14), BorderThickness = new Thickness(0),
            Background = closeBg, VerticalAlignment = VerticalAlignment.Top,
            UseSystemFocusVisuals = false
        };
        closeBtn.Resources.SetResource("ButtonBackgroundPointerOver", closeHover);
        closeBtn.Resources.SetResource("ButtonBackgroundPressed", closePressed);
        closeBtn.Click += (_, __) => Close();
        Grid.SetColumn(closeBtn, 1);
        headerGrid.Children.Add(closeBtn);

        void OnDragRenderTick(object? sender, object args)
        {
            if (!draggingWindow || hwnd == IntPtr.Zero || !GetCursorPos(out var pt)) return;
            int nx = dragStartPos.X + (pt.X - dragStartCursor.X);
            int ny = dragStartPos.Y + (pt.Y - dragStartCursor.Y);
            if (nx == lastDraggedPos.X && ny == lastDraggedPos.Y) return;
            lastDraggedPos = new PointInt32(nx, ny);
            SetWindowPos(hwnd, IntPtr.Zero, nx, ny, 0, 0, 0x0015 /* SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE */);
        }
        void StopGuideDrag(Pointer? ptr = null)
        {
            if (!draggingWindow) return;
            draggingWindow = false;
            CompositionTarget.Rendering -= OnDragRenderTick;
            if (ptr != null) headerGrid.ReleasePointerCapture(ptr);
        }
        headerGrid.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(headerGrid).Properties.IsLeftButtonPressed && appWindow != null && GetCursorPos(out var pt))
            {
                draggingWindow = headerGrid.CapturePointer(e.Pointer);
                if (draggingWindow)
                {
                    dragStartCursor = pt;
                    dragStartPos = appWindow.Position;
                    lastDraggedPos = dragStartPos;
                    CompositionTarget.Rendering += OnDragRenderTick;
                }
            }
        };
        headerGrid.PointerReleased += (_, e) => StopGuideDrag(e.Pointer);
        headerGrid.PointerCanceled += (_, e) => StopGuideDrag(e.Pointer);
        headerGrid.PointerCaptureLost += (_, __) => StopGuideDrag();

        Grid.SetRow(headerGrid, 0);
        root.Children.Add(headerGrid);

        // Scrollable Guide Cards
        var cards = new StackPanel
        {
            Spacing = 10,
            Padding = new Thickness(18, 2, 18, 14)
        };

        Border BuildCard(string glyph, string title, params (string Lead, string Body)[] bullets)
        {
            var stack = new StackPanel { Spacing = 7 };

            var head = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, VerticalAlignment = VerticalAlignment.Center };
            head.Children.Add(new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(7),
                Background = badgeBg,
                Child = new FontIcon
                {
                    Glyph = glyph, FontSize = 12.5, Foreground = accentBrush,
                    FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    IsTextScaleFactorEnabled = false
                }
            });
            head.Children.Add(new TextBlock
            {
                Text = title, FontFamily = AppTypography.Ui, FontSize = 13.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = inkBrush,
                VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
            });
            stack.Children.Add(head);

            foreach (var (lead, body) in bullets)
            {
                var line = new TextBlock
                {
                    FontFamily = AppTypography.Ui, FontSize = 12.5, LineHeight = 19,
                    Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap,
                    IsTextScaleFactorEnabled = false
                };
                line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = "• " });
                line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run
                {
                    Text = lead,
                    Foreground = inkBrush,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
                });
                line.Inlines.Add(new Microsoft.UI.Xaml.Documents.Run { Text = body });
                stack.Children.Add(line);
            }

            return new Border
            {
                Background = cardBg,
                BorderBrush = cardBorder,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(14, 11, 14, 11),
                Child = stack
            };
        }

        cards.Children.Add(BuildCard(
            "\uE7C9", "桌面上的小操作",
            ("拖动与贴边：", "按住挂件空白处可自由拖动，靠近屏幕边缘会自动轻轻吸附对齐（按住 Alt 可自由微调）。"),
            ("打开设置：", "双击挂件或右键菜单即可进入设置，支持浅色 / 深色 / 跟随系统。"),
            ("底栏翻页：", "底部信息栏可上下滑动（或点右侧圆点），切换今日心愿、假期和发薪日。")
        ));

        cards.Children.Add(BuildCard(
            "\uEB51", "陪你上班的桌宠与心愿",
            ("三位桌宠伙伴：", "内置狸花猫、熊猫、北极熊（也可隐藏只留极简小卡片），点一点会互动，久坐时还会弹出温柔的喝水与活动提醒。"),
            ("今日心愿与薪资：", "完成心愿打勾会放小烟花并奖励金币；开启薪资后可看实时跳动的今日收入，支持独立密码保护隐私。")
        ));

        cards.Children.Add(BuildCard(
            "\uE734", "攒金币，解锁 20 套桌面奇观",
            ("自动攒金币：", "日常打字、互动桌宠、完成心愿都会往金币罐里掉金币。"),
            ("3D 工笔锦鲤：", "点水面就能撒鱼食！支持单鱼养成与繁殖模式，每天喂食会长大，繁殖还有概率孵出隐藏款星尘鱼「琉璃金鲤」与「墨玉金龙」。"),
            ("3D 地球 / 月球 & 声浪：", "按住 Alt + 左键（或中键）可 360° 拨动星球，拖动挂件也会惯性旋转；开启霓虹声浪后，放音乐时音符会随节奏跳动。")
        ));

        cards.Children.Add(BuildCard(
            "\uE72E", "三个超实用的「摸鱼护身符」",
            ("秒切防窥时钟：", "随时按 Ctrl + Shift + H（或右键菜单），挂件瞬间变身极简小时钟，再按一次恢复。"),
            ("鼠标穿透：", "开启后点击挂件会直接透到下方软件，完全不挡办公；光标悬停片刻即可再次拖动。"),
            ("息屏淡隐：", "鼠标移开后文字自动变淡或藏起，专注工作不打扰，靠近自动亮起。")
        ));

        var scroll = new ScrollViewer
        {
            Content = cards,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);

        // Footer CTA
        var startBtn = new Button
        {
            Content = "知道了，开始使用",
            FontFamily = AppTypography.Ui,
            FontSize = 13.5,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Height = 38,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(11),
            BorderThickness = new Thickness(0),
            Background = accentBrush,
            Foreground = whiteBrush
        };
        startBtn.Resources.SetResource("ButtonBackgroundPointerOver", accentHover);
        startBtn.Resources.SetResource("ButtonBackgroundPressed", accentPressed);
        startBtn.Resources.SetResource("ButtonForegroundPointerOver", whiteBrush);
        startBtn.Resources.SetResource("ButtonForegroundPressed", whiteBrush);
        startBtn.Click += (_, __) => Close();

        var footer = new Border
        {
            BorderBrush = dividerBrush,
            BorderThickness = new Thickness(0, 1, 0, 0),
            Padding = new Thickness(18, 12, 18, 16),
            Child = startBtn
        };
        Grid.SetRow(footer, 2);
        root.Children.Add(footer);

        root.KeyDown += (_, ke) =>
        {
            if (ke.Key == Windows.System.VirtualKey.Escape)
            {
                ke.Handled = true;
                Close();
            }
        };

        var outerFrame = new Border
        {
            Background = outerSurfaceBg,
            BorderBrush = outerBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(WindowCornerRadius),
            Child = root
        };

        windowSurface.Children.Add(frostedBackground);
        windowContent.Children.Add(outerFrame);
        windowSurface.Children.Add(windowContent);
        windowSurface.SizeChanged += (_, __) => UpdateWindowContour();
        root.Loaded += (_, __) => UpdateWindowContour();

        Content = windowSurface;
        Closed += (_, __) =>
        {
            StopGuideDrag();
            renderFrameMonitor?.Dispose();
            frameMonitor?.Dispose();
            frostedBackground.SystemBackdrop = null;
            SystemBackdrop = null;
            try { Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(windowContent).Clip = null; } catch { }
            NotifyDismissed();
        };
        ConfigureWindow();
    }

    void NotifyDismissed()
    {
        if (dismissedNotified) return;
        dismissedNotified = true;
        onDismissed?.Invoke();
    }

    void ConfigureWindow()
    {
        hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        var windowId = Win32Interop.GetWindowIdFromWindow(hwnd);
        appWindow = AppWindow.GetFromWindowId(windowId);
        if (appWindow.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
            presenter.IsMinimizable = false;
            presenter.IsAlwaysOnTop = true;
        }
        SetTitleBar(null);
        // Strip Win32 caption/thickframe/maximize styles and disable DWM non-client border
        // so the transparent host never draws a white outer frame around the rounded acrylic card.
        int style = GetWindowLong(hwnd, -16);
        SetWindowLong(hwnd, -16, (style & ~(0x00C00000 | 0x00040000 | 0x00010000)) | unchecked((int)0x80000000));
        SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0037);
        int ncDisabled = 1, noRound = 1, noBorder = -2;
        try { DwmSetWindowAttribute(hwnd, 2 /* DWMWA_NCRENDERING_POLICY */, ref ncDisabled, sizeof(int)); } catch { }
        try { DwmSetWindowAttribute(hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref noRound, sizeof(int)); } catch { }
        try { DwmSetWindowAttribute(hwnd, 34 /* DWMWA_BORDER_COLOR */, ref noBorder, sizeof(int)); } catch { }

        frameMonitor = new WinUIEx.Messaging.WindowMessageMonitor(hwnd);
        frameMonitor.WindowMessageReceived += SuppressFrameBackground;
        appWindow.Changed += (_, args) => { if (args.DidSizeChange) UpdateWindowContour(); };

        double dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
        int w = (int)Math.Round(456 * dpi);
        int h = (int)Math.Round(604 * dpi);
        var area = DisplayArea.GetFromWindowId(windowId, DisplayAreaFallback.Primary).WorkArea;
        h = Math.Min(h, Math.Max(420, area.Height - 48));
        int x = area.X + (area.Width - w) / 2;
        int y = area.Y + (area.Height - h) / 2;
        appWindow.MoveAndResize(new RectInt32(x, y, w, h));
        UpdateWindowContour();
    }

    void UpdateWindowContour()
    {
        if (hwnd == IntPtr.Zero) return;
        SetWindowRgn(hwnd, IntPtr.Zero, false);
        double width = windowSurface.ActualWidth, height = windowSurface.ActualHeight;
        if ((width <= 0 || height <= 0) && GetClientRect(hwnd, out ClientRect bounds))
        {
            double dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
            width = (bounds.Right - bounds.Left) / dpi;
            height = (bounds.Bottom - bounds.Top) / dpi;
        }
        if (width > 0 && height > 0)
        {
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(windowContent);
            if (windowGeometry == null)
            {
                windowGeometry = visual.Compositor.CreateRoundedRectangleGeometry();
                visual.Clip = visual.Compositor.CreateGeometricClip(windowGeometry);
            }
            windowGeometry.Size = new System.Numerics.Vector2((float)width, (float)height);
            windowGeometry.CornerRadius = new System.Numerics.Vector2((float)WindowCornerRadius);
        }
        IntPtr render = FindWindowEx(hwnd, IntPtr.Zero, "Microsoft.UI.Content.DesktopChildSiteBridge", null);
        if (render != IntPtr.Zero && render != frameRenderHandle)
        {
            renderFrameMonitor?.Dispose();
            frameRenderHandle = render;
            renderFrameMonitor = new WinUIEx.Messaging.WindowMessageMonitor(render);
            renderFrameMonitor.WindowMessageReceived += SuppressFrameBackground;
        }
    }

    static void SuppressFrameBackground(object? sender, WinUIEx.Messaging.WindowMessageEventArgs args)
    {
        if (args.Message.MessageId != 0x0014 /* WM_ERASEBKGND */) return;
        args.Result = (IntPtr)1;
        args.Handled = true;
    }

    [StructLayout(LayoutKind.Sequential)] struct Win32Point { public int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct ClientRect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr hwnd);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Win32Point pt);
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd, out ClientRect rect);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int nIndex);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd, int nIndex, int dwNewLong);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr insertAfter, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr hwnd, IntPtr hrgn, bool redraw);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr childAfter, string? cls, string? title);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
}
