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
    Windows.Foundation.TypedEventHandler<AppWindow, AppWindowChangedEventArgs>? appWindowChangedHandler;
    WinUIEx.Messaging.WindowMessageMonitor? frameMonitor;
    WinUIEx.Messaging.WindowMessageMonitor? renderFrameMonitor;
    readonly Grid windowSurface = new();
    readonly Grid windowContent = new();
    readonly SystemBackdropElement frostedBackground = new() { CornerRadius = new CornerRadius(WindowCornerRadius), IsHitTestVisible = false };
    CompositionRoundedRectangleGeometry? windowGeometry;
    bool draggingWindow;
    bool guideClosed;
    Win32Point dragStartCursor;
    PointInt32 dragStartPos;
    PointInt32 lastDraggedPos;
    RectInt32 dragWorkArea;
    RectInt32 dragOuterBounds;
    int dragWinWidth = 420;
    internal event Action<bool, IntPtr>? DragStateChanged;

    internal WelcomeGuideWindow(ElementTheme requestedTheme, Action? onDismissed = null)
    {
        this.onDismissed = onDismissed;
        Title = "欢迎使用「有盼」";
        ExtendsContentIntoTitleBar = true;

        bool isDark = requestedTheme == ElementTheme.Dark ||
            (requestedTheme == ElementTheme.Default && Application.Current.RequestedTheme == ApplicationTheme.Dark);

        SystemBackdrop = new WinUIEx.TransparentTintBackdrop(Color.FromArgb(0, 0, 0, 0));
        var safeAcrylic = ActiveAcrylicBackdrop.CreateSafeAcrylic();
        frostedBackground.RequestedTheme = isDark ? ElementTheme.Dark : ElementTheme.Light;
        frostedBackground.SystemBackdrop = safeAcrylic;
        bool hasAcrylic = safeAcrylic != null;

        var outerSurfaceBg = new SolidColorBrush(hasAcrylic
            ? (isDark ? Color.FromArgb(232, 28, 29, 34) : Color.FromArgb(236, 247, 247, 245))
            : (isDark ? Color.FromArgb(248, 28, 29, 34) : Color.FromArgb(250, 247, 247, 245)));
        var outerBorderBrush = new SolidColorBrush(isDark ? Color.FromArgb(38, 255, 255, 255) : Color.FromArgb(26, 0, 0, 0));
        var cardBg = new SolidColorBrush(isDark ? Color.FromArgb(198, 42, 43, 50) : Color.FromArgb(232, 255, 255, 255));
        var cardBorder = new SolidColorBrush(isDark ? Color.FromArgb(22, 255, 255, 255) : Color.FromArgb(16, 0, 0, 0));
        var keycapBg = new SolidColorBrush(isDark ? Color.FromArgb(22, 255, 255, 255) : Color.FromArgb(255, 248, 248, 247));
        var keycapBorder = new SolidColorBrush(isDark ? Color.FromArgb(42, 255, 255, 255) : Color.FromArgb(30, 0, 0, 0));
        var closeBg = new SolidColorBrush(isDark ? Color.FromArgb(22, 255, 255, 255) : Color.FromArgb(13, 0, 0, 0));
        var closeHover = new SolidColorBrush(isDark ? Color.FromArgb(42, 255, 255, 255) : Color.FromArgb(26, 0, 0, 0));
        var closePressed = new SolidColorBrush(isDark ? Color.FromArgb(60, 255, 255, 255) : Color.FromArgb(40, 0, 0, 0));
        var inkBrush = new SolidColorBrush(isDark ? Color.FromArgb(255, 244, 244, 246) : Color.FromArgb(255, 24, 24, 27));
        var subInkBrush = new SolidColorBrush(isDark ? Color.FromArgb(225, 176, 179, 188) : Color.FromArgb(230, 99, 99, 105));
        var muteInkBrush = new SolidColorBrush(isDark ? Color.FromArgb(215, 127, 131, 143) : Color.FromArgb(220, 142, 142, 147));
        var ctaBg = new SolidColorBrush(isDark ? Color.FromArgb(255, 244, 244, 246) : Color.FromArgb(255, 24, 24, 27));
        var ctaHover = new SolidColorBrush(isDark ? Color.FromArgb(255, 255, 255, 255) : Color.FromArgb(255, 44, 44, 48));
        var ctaPressed = new SolidColorBrush(isDark ? Color.FromArgb(255, 220, 220, 224) : Color.FromArgb(255, 9, 9, 11));
        var ctaFg = new SolidColorBrush(isDark ? Color.FromArgb(255, 20, 20, 22) : Colors.White);
        var dividerBrush = new SolidColorBrush(isDark ? Color.FromArgb(22, 255, 255, 255) : Color.FromArgb(17, 0, 0, 0));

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

        var titleStack = new StackPanel { Spacing = 5 };
        titleStack.Children.Add(new TextBlock
        {
            Text = "有盼 · 上手小抄",
            FontFamily = AppTypography.Ui,
            FontSize = 18,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
            Foreground = inkBrush,
            IsTextScaleFactorEnabled = false
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = "挂在桌角，陪你等到下班。先记住这几个顺手的操作：",
            FontFamily = AppTypography.Ui,
            FontSize = 12.5,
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
            if (guideClosed || !draggingWindow || hwnd == IntPtr.Zero || appWindow == null) { StopGuideDrag(fromRenderTick: true); return; }
            if (!MainWindow.IsPrimaryMouseButtonDown()) { StopGuideDrag(fromRenderTick: true); return; }
            if (!GetCursorPos(out var pt)) return;
            int nx = dragStartPos.X + (pt.X - dragStartCursor.X);
            int ny = dragStartPos.Y + (pt.Y - dragStartCursor.Y);
            // Only re-query WinRT DisplayArea when crossing monitor bounds, not on every 100-200Hz VSync tick.
            if (dragOuterBounds.Width <= 0 || pt.X < dragOuterBounds.X || pt.X >= dragOuterBounds.X + dragOuterBounds.Width ||
                pt.Y < dragOuterBounds.Y || pt.Y >= dragOuterBounds.Y + dragOuterBounds.Height)
            {
                var da = DisplayArea.GetFromPoint(new PointInt32(pt.X, pt.Y), DisplayAreaFallback.Nearest);
                dragWorkArea = da.WorkArea;
                dragOuterBounds = da.OuterBounds;
                dragWinWidth = Math.Max(120, appWindow.Size.Width);
            }
            nx = Math.Clamp(nx, dragWorkArea.X - Math.Max(0, dragWinWidth - 120), dragWorkArea.X + dragWorkArea.Width - 120);
            ny = Math.Clamp(ny, dragWorkArea.Y, Math.Max(dragWorkArea.Y, dragWorkArea.Y + dragWorkArea.Height - 72));
            if (nx == lastDraggedPos.X && ny == lastDraggedPos.Y) return;
            lastDraggedPos = new PointInt32(nx, ny);
            SetWindowPos(hwnd, IntPtr.Zero, nx, ny, 0, 0, 0x0015 /* SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE */);
        }
        void StopGuideDrag(bool fromRenderTick = false)
        {
            if (!draggingWindow) return;
            draggingWindow = false;
            CompositionTarget.Rendering -= OnDragRenderTick;
            if (fromRenderTick && !guideClosed)
            {
                // Defer cross-window drag notification & pointer capture release until after
                // CompositionTarget.Rendering unwinds to prevent CXcpDispatcher::CheckReentrancy fail-fast.
                DispatcherQueue.TryEnqueue(() =>
                {
                    DragStateChanged?.Invoke(false, IntPtr.Zero);
                    if (guideClosed || draggingWindow) return;
                    try { headerGrid.ReleasePointerCaptures(); } catch { }
                });
            }
            else
            {
                DragStateChanged?.Invoke(false, IntPtr.Zero);
                if (!guideClosed)
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (guideClosed || draggingWindow) return;
                        try { headerGrid.ReleasePointerCaptures(); } catch { }
                    });
            }
        }
        headerGrid.PointerPressed += (_, e) =>
        {
            if (guideClosed || !e.GetCurrentPoint(headerGrid).Properties.IsLeftButtonPressed || appWindow == null) return;
            if (!GetCursorPos(out var pt)) return;
            var da = DisplayArea.GetFromPoint(new PointInt32(pt.X, pt.Y), DisplayAreaFallback.Nearest);
            dragWorkArea = da.WorkArea;
            dragOuterBounds = da.OuterBounds;
            dragWinWidth = Math.Max(120, appWindow.Size.Width);
            try { headerGrid.CapturePointer(e.Pointer); } catch { }
            if (!draggingWindow)
            {
                draggingWindow = true;
                dragStartCursor = pt;
                dragStartPos = appWindow.Position;
                lastDraggedPos = dragStartPos;
                DragStateChanged?.Invoke(true, hwnd);
                CompositionTarget.Rendering += OnDragRenderTick;
            }
            e.Handled = true;
        };
        headerGrid.PointerReleased += (_, __) => StopGuideDrag();
        headerGrid.PointerCanceled += (_, __) => StopGuideDrag();
        headerGrid.PointerCaptureLost += (_, __) =>
        {
            if (draggingWindow && !MainWindow.IsPrimaryMouseButtonDown()) StopGuideDrag();
        };
        Activated += (_, a) => { if (a.WindowActivationState == WindowActivationState.Deactivated) StopGuideDrag(); };
        Closed += (_, __) => { guideClosed = true; StopGuideDrag(); };

        Grid.SetRow(headerGrid, 0);
        root.Children.Add(headerGrid);

        // Scrollable minimal gallery-style guide sheets
        var cards = new StackPanel
        {
            Spacing = 14,
            Padding = new Thickness(20, 0, 20, 14)
        };

        TextBlock BuildSectionLabel(string text) => new()
        {
            Text = text,
            FontFamily = AppTypography.Ui,
            FontSize = 11.5,
            FontWeight = Microsoft.UI.Text.FontWeights.Medium,
            Foreground = muteInkBrush,
            Margin = new Thickness(4, 0, 4, 6),
            IsTextScaleFactorEnabled = false
        };

        Border BuildKeycap(string text) => new()
        {
            Background = keycapBg,
            BorderBrush = keycapBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            MinWidth = 22,
            Height = 22,
            Padding = new Thickness(6.5, 0, 6.5, 0),
            Child = new TextBlock
            {
                Text = text,
                FontFamily = AppTypography.Numeric,
                FontSize = 11,
                FontWeight = Microsoft.UI.Text.FontWeights.Normal,
                Foreground = inkBrush,
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Center,
                IsTextScaleFactorEnabled = false
            }
        };

        FrameworkElement BuildShortcutRow(string desc, params string[] keys)
        {
            var row = new Grid
            {
                ColumnSpacing = 12,
                Padding = new Thickness(0, 8, 0, 8)
            };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            row.Children.Add(new TextBlock
            {
                Text = desc,
                FontFamily = AppTypography.Ui,
                FontSize = 12.5,
                Foreground = inkBrush,
                VerticalAlignment = VerticalAlignment.Center,
                TextWrapping = TextWrapping.Wrap,
                IsTextScaleFactorEnabled = false
            });

            var capStack = new StackPanel
            {
                Orientation = Orientation.Horizontal,
                Spacing = 4,
                VerticalAlignment = VerticalAlignment.Center
            };
            for (int i = 0; i < keys.Length; i++)
            {
                if (i > 0)
                {
                    capStack.Children.Add(new TextBlock
                    {
                        Text = "+",
                        FontFamily = AppTypography.Ui,
                        FontSize = 10.5,
                        Foreground = muteInkBrush,
                        VerticalAlignment = VerticalAlignment.Center,
                        IsTextScaleFactorEnabled = false
                    });
                }
                capStack.Children.Add(BuildKeycap(keys[i]));
            }
            Grid.SetColumn(capStack, 1);
            row.Children.Add(capStack);
            return row;
        }

        // Section 1: Shortcut Keycap Sheet
        var shortcutSec = new StackPanel();
        shortcutSec.Children.Add(BuildSectionLabel("顺手快捷键"));
        var shortcutList = new StackPanel();
        var shortcuts = new (string Desc, string[] Keys)[]
        {
            ("打开设置（右键也行）", new[] { "双击挂件" }),
            ("老板走近，一秒变时钟", new[] { "Ctrl", "Shift", "H" }),
            ("取消吸边，自由微调", new[] { "Alt", "拖动" }),
            ("拨着转 3D 地球和月球", new[] { "Alt", "左键" })
        };
        for (int i = 0; i < shortcuts.Length; i++)
        {
            if (i > 0) shortcutList.Children.Add(new Border { Height = 1, Background = dividerBrush, IsHitTestVisible = false });
            shortcutList.Children.Add(BuildShortcutRow(shortcuts[i].Desc, shortcuts[i].Keys));
        }
        shortcutSec.Children.Add(new Border
        {
            Background = cardBg,
            BorderBrush = cardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 2, 14, 2),
            Child = shortcutList
        });
        cards.Children.Add(shortcutSec);

        // Section 2: Natural Human-Written Notes Sheet
        var noteSec = new StackPanel();
        noteSec.Children.Add(BuildSectionLabel("几个藏着的小心思"));
        var noteList = new StackPanel();
        var notes = new (string Head, string Body)[]
        {
            ("底栏可以上下滑", "翻一翻就能看今日心愿、法定调休和距发薪日，薪资支持密码锁。"),
            ("点水面就能喂锦鲤", "平时打字攒金币免费解锁 20 套动效；锦鲤傍晚会透暖金光，繁殖有隐藏款。"),
            ("息屏淡隐 & 鼠标穿透", "忙起来像块安静的玻璃，不挡下面点东西，鼠标凑近再亮起。"),
            ("打游戏自动躲进托盘", "全屏玩游戏或看视频时自动藏起来暂停渲染，切回桌面秒恢复。")
        };
        for (int i = 0; i < notes.Length; i++)
        {
            if (i > 0) noteList.Children.Add(new Border { Height = 1, Background = dividerBrush, IsHitTestVisible = false });
            var noteItem = new StackPanel { Spacing = 2, Padding = new Thickness(0, 8, 0, 8) };
            noteItem.Children.Add(new TextBlock
            {
                Text = notes[i].Head,
                FontFamily = AppTypography.Ui,
                FontSize = 13,
                FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                Foreground = inkBrush,
                IsTextScaleFactorEnabled = false
            });
            noteItem.Children.Add(new TextBlock
            {
                Text = notes[i].Body,
                FontFamily = AppTypography.Ui,
                FontSize = 12,
                LineHeight = 18,
                Foreground = subInkBrush,
                TextWrapping = TextWrapping.Wrap,
                IsTextScaleFactorEnabled = false
            });
            noteList.Children.Add(noteItem);
        }
        noteSec.Children.Add(new Border
        {
            Background = cardBg,
            BorderBrush = cardBorder,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(14, 2, 14, 2),
            Child = noteList
        });
        cards.Children.Add(noteSec);

        var scroll = new ScrollViewer
        {
            Content = cards,
            VerticalScrollBarVisibility = ScrollBarVisibility.Hidden,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        Grid.SetRow(scroll, 1);
        root.Children.Add(scroll);

        // Footer CTA + quiet free-software footnote
        var startBtn = new Button
        {
            Content = "开始使用",
            FontFamily = AppTypography.Ui,
            FontSize = 13,
            FontWeight = Microsoft.UI.Text.FontWeights.Medium,
            Height = 38,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            CornerRadius = new CornerRadius(11),
            BorderThickness = new Thickness(0),
            Background = ctaBg,
            Foreground = ctaFg
        };
        startBtn.Resources.SetResource("ButtonBackgroundPointerOver", ctaHover);
        startBtn.Resources.SetResource("ButtonBackgroundPressed", ctaPressed);
        startBtn.Resources.SetResource("ButtonForegroundPointerOver", ctaFg);
        startBtn.Resources.SetResource("ButtonForegroundPressed", ctaFg);
        startBtn.Click += (_, __) => Close();

        var footerStack = new StackPanel { Spacing = 8 };
        footerStack.Children.Add(startBtn);
        footerStack.Children.Add(new TextBlock
        {
            Text = "个人免费小工具 · 如为付费购得，请及时申请退款",
            FontFamily = AppTypography.Ui,
            FontSize = 11,
            Foreground = muteInkBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            IsTextScaleFactorEnabled = false
        });

        var footer = new Border
        {
            Padding = new Thickness(20, 10, 20, 16),
            Child = footerStack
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

        UiTypography.Apply(windowSurface, isDark);
        bool cleanedUp = false;
        void CleanupVisualsBeforeDestroy()
        {
            if (cleanedUp) return;
            cleanedUp = true;
            guideClosed = true;
            NotifyDismissed();
            StopGuideDrag();
            if (appWindow != null && appWindowChangedHandler != null)
            {
                try { appWindow.Changed -= appWindowChangedHandler; } catch { }
                appWindowChangedHandler = null;
            }
            if (renderFrameMonitor != null)
            {
                try { renderFrameMonitor.WindowMessageReceived -= SuppressFrameBackground; } catch { }
                try { renderFrameMonitor.Dispose(); } catch { }
                renderFrameMonitor = null;
            }
            if (frameMonitor != null)
            {
                try { frameMonitor.WindowMessageReceived -= SuppressFrameBackground; } catch { }
                try { frameMonitor.Dispose(); } catch { }
                frameMonitor = null;
            }
            try { frostedBackground.SystemBackdrop = null; } catch { }
            try { SystemBackdrop = null; } catch { }
            try { Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(windowContent).Clip = null; } catch { }
            var geo = windowGeometry;
            windowGeometry = null;
            try { geo?.Dispose(); } catch { }
        }
        Content = windowSurface;
        Closed += (_, __) =>
        {
            hwnd = IntPtr.Zero;
            CleanupVisualsBeforeDestroy();
        };
        ConfigureWindow();
        if (appWindow != null)
        {
            appWindow.Closing += (_, __) => CleanupVisualsBeforeDestroy();
        }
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
        var margins = new DwmMargins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        try { DwmExtendFrameIntoClientArea(hwnd, ref margins); } catch { }

        frameMonitor = new WinUIEx.Messaging.WindowMessageMonitor(hwnd);
        frameMonitor.WindowMessageReceived += SuppressFrameBackground;
        appWindowChangedHandler = (_, args) => { if (!guideClosed && args.DidSizeChange) UpdateWindowContour(); };
        appWindow.Changed += appWindowChangedHandler;

        double dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
        int w = (int)Math.Round(480 * dpi);
        int h = (int)Math.Round(676 * dpi);
        var area = DisplayArea.GetFromWindowId(windowId, DisplayAreaFallback.Primary).WorkArea;
        w = Math.Min(w, Math.Max(320, area.Width - 32));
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
    [StructLayout(LayoutKind.Sequential)] struct DwmMargins { public int Left, Right, Top, Bottom; }
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);
    [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref DwmMargins margins);
}
