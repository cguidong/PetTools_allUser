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
    sealed class ShopEffectOption
    {
        public int Id { get; }
        public string Name { get; }
        readonly string asset;
        ImageSource? thumbnail;
        public ImageSource Thumbnail => thumbnail ??= LoadThumbnail();
        ImageSource LoadThumbnail()
        {
            var uri = new Uri("ms-appx:///assets/shop-effects/" + asset);
            return asset.EndsWith(".svg", StringComparison.Ordinal) ? new SvgImageSource(uri) : new BitmapImage(uri);
        }

        public ShopEffectOption(int id, string name, string asset)
        {
            Id = id;
            Name = name;
            this.asset = asset;
        }
    }

    public sealed partial class SettingsWindow : Window
    {
        readonly OffWorkWidget.Settings current;
        readonly OffWorkWidget.PrivacyStore privacy;
        readonly IWidgetSettingsBridge bridge;

        internal const float SelectedIconScale = 1.32f;
        const double WindowCornerRadius = 36;
        readonly Grid windowSurface = new Grid();
        readonly Grid windowContent = new Grid();
        readonly SolidColorBrush cornerMaterial = new SolidColorBrush();
        readonly SystemBackdropElement frostedBackground = new SystemBackdropElement { CornerRadius = new CornerRadius(WindowCornerRadius + 4), IsHitTestVisible = false };
        DesktopAcrylicBackdrop? settingsAcrylic;
        readonly LinearGradientBrush glassRimBrush = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(0, 1) };
        readonly Border glassTint = new Border { IsHitTestVisible = false };
        readonly SolidColorBrush glassTintBrush = new SolidColorBrush();
        readonly Border glassSheen = new Border { IsHitTestVisible = false, VerticalAlignment = VerticalAlignment.Top, Height = 220 };
        readonly LinearGradientBrush glassSheenBrush = new LinearGradientBrush { StartPoint = new Windows.Foundation.Point(0, 0), EndPoint = new Windows.Foundation.Point(0, 1) };
        Microsoft.UI.Composition.CompositionRoundedRectangleGeometry? windowGeometry;
        readonly Grid root = new Grid();
        readonly StackPanel form = new StackPanel { Spacing = 0 };
        readonly TextBlock error = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = new SolidColorBrush(Microsoft.UI.Colors.IndianRed), Visibility = Visibility.Collapsed, Margin = new Thickness(0, 0, 0, 6) };
        readonly List<OffWorkWidget.DateAdjustment> adjustments;
        readonly List<Microsoft.UI.Xaml.Controls.Primitives.ToggleButton> weekdays = new List<Microsoft.UI.Xaml.Controls.Primitives.ToggleButton>();
        readonly List<Microsoft.UI.Xaml.Controls.Primitives.ToggleButton> restPresetButtons = new();
        Border? restPresetIndicator;
        Grid? restPresetTrack;
        double restPresetTargetX = double.NaN;
        bool customRestPreset, settingRestPreset;
        int singleRestDays = 1, doubleRestDays = 65;
        bool alternatingWeekends;
        DateTime doubleRestWeekStart;
        Grid alternatingWeekRow = null!;
        Border alternatingWeekReveal = null!;
        TextBlock restWeekHint = null!;
        readonly Stopwatch restRowClock = new Stopwatch();
        readonly RectangleGeometry restRowClip = new RectangleGeometry();
        bool animatingRestRow, alternatingWeekShown;
        double restRowHeight, restRowFromHeight, restRowToHeight, restRowFromOpacity, restRowToOpacity, restRowNaturalHeight;
        readonly List<Border> cardBorders = new List<Border>();
        readonly StackPanel adjustmentRows = new StackPanel { Spacing = 4 };
        TextBlock adjustmentSummary = null!;
        Microsoft.UI.Dispatching.DispatcherQueueTimer? scrollRailTimer;

        bool windowClosed;
        bool raisedForActivation;
        TimeSpan startTime, endTime;
        TimeSpan lunchStart, lunchEnd;
        TimeSpan dayTimeStart, dayTimeEnd;
        bool dayTimeEnabled, loadingSchedule;
        string scheduleMode = "";
        readonly List<OffWorkWidget.WorkScheduleProfile> workSchedules = new();
        TextBlock dayTimeStartDisplay = null!, dayTimeEndDisplay = null!;
        ToggleSwitch dayTimeSwitch = null!;
        Grid dayTimeTimes = null!;
        readonly List<OffWorkWidget.DayWorkTime> dayTimes = new();
        int editingDay = 6;
        bool dayTimeExpanded;
        StackPanel dayTimeSection = null!, dayTimeEditor = null!;
        Border dayTimeReveal = null!, dayTimeTimesReveal = null!;
        readonly RectangleGeometry dayTimeTimesClip = new RectangleGeometry();
        double dayTimeTimesFrom, dayTimeTimesTo, dayTimeTimesOpacityFrom;
        readonly RectangleGeometry dayTimeRevealClip = new RectangleGeometry();
        readonly Stopwatch dayTimeRevealClock = new Stopwatch();
        bool animatingDayTimeReveal;
        double dayTimeRevealHeight, dayTimeRevealStartHeight, dayTimeRevealTargetHeight;
        double dayTimeRevealStartOpacity, dayTimeRevealTargetOpacity, dayTimeArrowStart, dayTimeArrowTarget;
        double dayTimeEditorStartOpacity, dayTimeEditorTargetOpacity;
        Border popupOptionsReveal = null!;
        StackPanel popupOptionsPanel = null!;
        readonly RectangleGeometry popupOptionsClip = new RectangleGeometry();
        readonly Stopwatch popupOptionsClock = new Stopwatch();
        bool animatingPopupOptions;
        double popupOptionsHeight, popupOptionsStartHeight, popupOptionsTargetHeight;
        // Hiding runs longer than revealing: the reminder-mode flyout is still
        // fading over the card for the first ~170ms of the collapse.
        double popupOptionsDuration = 260;
        double popupOptionsElapsed, popupOptionsLastTick;
        double popupOptionsStartOpacity, popupOptionsTargetOpacity;
        Grid dayTimeDayBar = null!;
        TextBlock dayTimeSwitchLabel = null!;
        readonly List<(int Day, Button Btn, TextBlock Label, Microsoft.UI.Xaml.Shapes.Ellipse Dot)> dayTimeDayButtons = new();
        TextBlock dayTimeSummary = null!, dayTimeStartLabel = null!, dayTimeEndLabel = null!;
        Grid dayTimeChevron = null!;
        TextBlock startTimeDisplay = null!, endTimeDisplay = null!;
        TextBox salary = null!, workDays = null!, payDay = null!;
        ToggleSwitch wishEnabled = null!;
        StackPanel wishRowsHost = null!;
        Button wishAdd = null!;
        TextBlock wishCount = null!;
        ComboBox wishAllocation = null!;
        readonly List<WishRowEditor> wishRows = new();
        readonly HashSet<string> achievedWishKeys = new();
        sealed class WishRowEditor
        {
            internal string Id = "";
            internal FrameworkElement Card = null!;
            internal TextBox Name = null!, Target = null!, Saved = null!;
            internal Button Delete = null!;
            internal TextBlock? Status;
        }
        static string WishKey(OffWorkWidget.WishEntry wish) =>
            wish.Name + "|" + wish.Target.ToString(CultureInfo.InvariantCulture);
        int waterMinutes, walkMinutes;
        bool reminderPopup;
        string reminderPosition = "center";
        int reminderX, reminderY;
        Window? positionPreview;
        static readonly string[] ReminderPositions = { "bottom-right", "bottom-left", "top-right", "top-left", "center" };
        Button waterIntervalButton = null!, walkIntervalButton = null!;
        Button amountDurationButton = null!;
        TextBlock amountDurationDisplay = null!;
        int amountDurationSeconds;
        Flyout? amountDurationFlyout;
        Slider scale = null!;
        Canvas scaleRuler = null!;
        Grid scaleInput = null!;
        enum ScaleGestureDirection { Pending, Horizontal, Vertical }
        ScaleGestureDirection scaleGestureDirection;
        uint? scalePointerId;
        Windows.Foundation.Point scaleGestureStart;
        double scaleGestureStartX, scaleGestureScrollStart;
        bool scaleGestureMoved, scalePositionQueued;
        double? pendingScaleX;
        TextBox scaleReadout = null!;
        bool editingScaleReadout;
        readonly List<Border> scaleTicks = new List<Border>();
        Border scaleIndicator = null!, scaleReadoutBadge = null!;
        double? scaleDragValue;
        bool settingScaleFromPointer;
        ToggleSwitch holidays = null!, water = null!, walk = null!, topmost = null!;
        ToggleSwitch startup = null!, mouseClickThrough = null!, stealthClock = null!, showCoinJar = null!;
        ToggleSwitch? allowScreenCapture;
        Button stealthHotkeyButton = null!;
        string stealthHotkeyValue = "Ctrl+Shift+H";
        bool recordingStealthHotkey;
        bool syncingStealthClock;
        TextBlock? salaryStealthHint, coinJarStealthHint, stealthClockSubtitle;
        CustomGoalSection customGoalSection = null!;
        StackPanel? workModeSection, goalModeSection;
        ComboBox hoverDragSeconds = null!;
        Grid hoverDragRow = null!;
        Action<bool>? hoverOptionsRevealAction;
        bool startupInitiallyEnabled;
        TextBlock holidayStatus = null!, passwordStatus = null!, scaleLabel = null!;
        Action? refreshAdjustmentReveal;
        Action? refreshEffectShop;
        Action? refreshKoiHungryStatus;
        Image petThumb = null!;
        Border incomeContent = null!, restContent = null!, careContent = null!;
        Grid incomeChevron = null!, restChevron = null!, careChevron = null!;
        FontIcon salaryVisibilityIcon = null!;
        ToggleSwitch salaryLayoutSwitch = null!;

        ScrollViewer settingsScroll = null!;
        Border? wishGroupRow;
        TextBlock? appearanceSummaryText, shopSummaryText, prefSummaryText;
        void SyncCompactCardWithoutPetState(bool animate = true)
        {
            syncCompactCardReveal?.Invoke(petId == "none", animate);
        }

        void UpdateAppearanceSummary(bool markDirty = false)
        {
            if (markDirty) MarkFormDirty();
            if (appearanceSummaryText == null) return;
            string petLabel = PetName(petId);
            double s = scale?.Value ?? current.Scale;
            appearanceSummaryText.Text = $"{petLabel} · {s.ToString("0.0#", CultureInfo.InvariantCulture)}×";
        }
        void UpdatePrefSummary(bool markDirty = false)
        {
            if (markDirty) MarkFormDirty();
            if (prefSummaryText == null) return;
            var items = new List<string>();
            if (topmost?.IsOn == true) items.Add("置顶");
            if (mouseClickThrough?.IsOn == true) items.Add("鼠标穿透");
            if (allowScreenCapture?.IsOn == true) items.Add("允许截图");
            if (stealthClock?.IsOn == true) items.Add("防窥中");
            if (idleTextDimEnabled) items.Add(hideAllText ? "纯享摆件" : (idleMinimalMode ? "极简专注" : "息屏淡隐"));
            if (startup?.IsOn == true) items.Add("开机自启");
            prefSummaryText.Text = items.Count > 0 ? string.Join(" · ", items) : "标准窗口行为";
        }
        TextBlock compactTitle = null!;
        Microsoft.UI.Composition.Visual? compactTitleVisual;
        double lastFooterCancelMargin = -1;
        double lastScaleRulerWidth = -1;
        double titleCompactProgress, titleCompactVelocity, titleCompactTarget;
        bool titleSpringRunning;
        long titleSpringLastTick;
        Border toolbar = null!;
        Button autoAppearanceButton = null!, dayAppearanceButton = null!, nightAppearanceButton = null!, backToTop = null!, footerCancel = null!;
        Button? footerSave;
        bool formDirtyReady, formHasUnsavedChanges, allowRealClose, suppressDirtyTracking, backupBusy;
        internal event Action? HiddenForReuse;
        internal event Action<AuxiliaryDragSource, bool, IntPtr>? AuxiliaryDragStateChanged;
        void MarkFormDirty() { if (!formDirtyReady || suppressDirtyTracking || formHasUnsavedChanges) return; formHasUnsavedChanges = true; if (footerSave != null) footerSave.Opacity = 1.0; }
        void RunWithoutDirtyTracking(Action action)
        {
            bool prev = suppressDirtyTracking;
            suppressDirtyTracking = true;
            try { action(); }
            finally { suppressDirtyTracking = prev; }
        }
        Button? headerUpdateButton;
        Border? headerUpdateDot;
        Storyboard? headerUpdateSpin;
        RotateTransform? headerUpdateRotate;
        bool headerUpdateSpinning;
        Action? expandAboutSection;
        Button? lastSelectedAppearanceButton;
        bool appearanceSelectionReady;
        long appearancePopGuardUntil;
        readonly ScaleTransform footerArrowScale = new ScaleTransform { ScaleX = 0, ScaleY = 0 };
        readonly Stopwatch footerChromeClock = new Stopwatch();
        bool animatingFooterChrome;
        double footerChromeProgress, footerChromeStart, footerChromeTarget;
        readonly SolidColorBrush pageBackgroundBrush = new SolidColorBrush();
        readonly SolidColorBrush headerBackgroundBrush = new SolidColorBrush { Opacity = 0 };
        readonly SolidColorBrush footerBackgroundBrush = new SolidColorBrush();
        readonly SolidColorBrush footerActionBrush = new SolidColorBrush();
        readonly SolidColorBrush footerSaveBgBrush = new SolidColorBrush();
        readonly SolidColorBrush footerSaveHoverBrush = new SolidColorBrush();
        readonly SolidColorBrush footerSavePressedBrush = new SolidColorBrush();
        readonly SolidColorBrush footerSaveFgBrush = new SolidColorBrush();
        Border? footerBar;
        readonly LinearGradientBrush footerFade = new LinearGradientBrush();
        readonly LinearGradientBrush headerFade = new LinearGradientBrush();
        readonly Border headerFadeLayer = new Border { Height = 24, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Opacity = 0 };
        readonly Border themeFadeLayer = new Border { IsHitTestVisible = false, Visibility = Visibility.Collapsed, Opacity = 0 };
        readonly Image themeFadeImage = new Image { Stretch = Stretch.Fill };
        const int ThemeEventGuardMs = 250;
        Storyboard? themeFadeStoryboard;
        long ignoreThemeEventUntil;
        bool themeReady, themeFadeActive, autoThemeCaptureActive, manualThemeCaptureActive;
        long themeFadeStartedAt;
        enum AppearanceMode { Automatic, Day, Night }
        AppearanceMode? pendingAppearanceMode;
        readonly Border[] accordionCards = new Border[3];
        readonly TextBlock?[] accordionSummaries = new TextBlock?[3];
        StackPanel workingHoursContent = null!, restPlanContent = null!, appearanceOptions = null!;
        Button petSelector = null!;
        readonly double[] accordionProgress = new double[3], accordionStart = new double[3], accordionTarget = new double[3];
        readonly Stopwatch accordionClock = new Stopwatch();
        readonly Stopwatch wishDetailsClock = new Stopwatch();
        readonly Windows.UI.ViewManagement.UISettings animationSettings = new Windows.UI.ViewManagement.UISettings();
        Border wishDetailsHost = null!;
        StackPanel wishDetails = null!;
        TextBlock wishSummary = null!;
        bool animatingAccordion, animatingWishDetails;
        double wishDetailsProgress, wishDetailsStart, wishDetailsTarget;
        int expandedAccordion;
        bool workSectionExpanded = true;
        bool salaryAuthorized, automatic, night, privacyPromptOpen;
        string? salaryDraft;
        string petId;
        bool compactCardWithoutPetValue;
        bool showStatsCardValue;
        Action<bool, bool>? syncCompactCardReveal;
        string hoverEffect;
        decimal observedSalary;
        IntPtr hwnd;
        readonly AppWindow native;
        readonly WinUIEx.Messaging.WindowMessageMonitor frameMonitor;
        WinUIEx.Messaging.WindowMessageMonitor? renderFrameMonitor;
        IntPtr frameRenderHandle;

        readonly SettingsThemePalette palette = new SettingsThemePalette();
        SolidColorBrush inkBrush => palette.Ink;
        SolidColorBrush subInkBrush => palette.SubInk;
        SolidColorBrush cardBackgroundBrush => palette.CardBackground;
        SolidColorBrush inputBackgroundBrush => palette.InputBackground;
        SolidColorBrush selectionBackgroundBrush => palette.SelectionBackground;
        SolidColorBrush appearanceSelectionBrush => palette.AppearanceSelection;
        SolidColorBrush appearanceSelectionRimBrush => palette.AppearanceSelectionRim;
        RadialGradientBrush eyeGlassBrush => palette.EyeGlass;
        RadialGradientBrush chipHoverBrush => palette.ChipHover;
        SolidColorBrush restPresetSelectionBrush => palette.RestPresetSelection;
        SolidColorBrush restPresetBorderBrush => palette.RestPresetBorder;
        SolidColorBrush timeHoverBrush => palette.TimeHover;
        SolidColorBrush timePressedBrush => palette.TimePressed;
        SolidColorBrush dividerBrush => palette.Divider;
        SolidColorBrush accentBlue => palette.AccentBlue;
        SolidColorBrush updateHeaderBgBrush => palette.UpdateHeaderBg;
        SolidColorBrush updateHeaderHoverBrush => palette.UpdateHeaderHover;
        SolidColorBrush updateHeaderPressedBrush => palette.UpdateHeaderPressed;
        SolidColorBrush updateBadgeDotBrush => palette.UpdateBadgeDot;
        SolidColorBrush updateErrorInkBrush => palette.UpdateErrorInk;
        SolidColorBrush updateErrorBgBrush => palette.UpdateErrorBg;
        SolidColorBrush updateBtnHoverBrush => palette.UpdateBtnHover;
        SolidColorBrush updateBtnPressedBrush => palette.UpdateBtnPressed;

        bool idleTextDimEnabled;
        Action<bool, int?>? syncIdleTextDimFromExternal;
        Action? syncIdleEmptyWarning;
        bool idleMinimalMode;
        bool hideAllText;
        int idleTextOpacity;
        AppUpdateService? updateService => bridge.UpdateService;

        internal SettingsWindow(OffWorkWidget.Settings current, OffWorkWidget.PrivacyStore privacy, IWidgetSettingsBridge bridge)
        {
            this.current = current;
            this.privacy = privacy;
            this.bridge = bridge;
            idleTextDimEnabled = current.IdleTextDimEnabled;
            idleMinimalMode = current.IdleMinimalMode;
            hideAllText = current.HideAllText;
            idleTextOpacity = Math.Clamp(current.IdleTextOpacity, 0, 100);
            compactCardWithoutPetValue = current.CompactCardWithoutPet;
            showStatsCardValue = current.ShowStatsCard;
            automatic = current.AutomaticAppearance;
            night = current.NightMode; petId = current.PetId; hoverEffect = OffWorkWidget.HoverEffects.Normalize(current.HoverEffect); observedSalary = current.Salary;
            alternatingWeekends = current.AlternatingWeekends;
            doubleRestWeekStart = DateTime.TryParseExact(current.DoubleRestWeekStart, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime anchor)
                ? OffWorkWidget.Logic.WeekStart(anchor) : OffWorkWidget.Logic.WeekStart(DateTime.Today);
            string keepFromKey = DateTime.Today.AddDays(-20).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            adjustments = (current.DateAdjustments ?? new List<OffWorkWidget.DateAdjustment>())
                .Where(a => a != null && string.CompareOrdinal(a.Date, keepFromKey) >= 0)
                .Select(a => new OffWorkWidget.DateAdjustment { Date = a.Date, IsWorkday = a.IsWorkday }).ToList();

            startTime = OffWorkWidget.Logic.Time(current.Start);
            endTime = OffWorkWidget.Logic.Time(current.End);
            lunchStart = OffWorkWidget.Logic.Time(current.LunchStart);
            lunchEnd = OffWorkWidget.Logic.Time(current.LunchEnd);
            foreach (var profile in current.WorkSchedules ?? new List<OffWorkWidget.WorkScheduleProfile>())
                workSchedules.Add(new OffWorkWidget.WorkScheduleProfile { Mode = profile.Mode, Start = profile.Start, End = profile.End, SaturdayEnabled = profile.SaturdayEnabled, SaturdayStart = profile.SaturdayStart, SaturdayEnd = profile.SaturdayEnd, DayTimes = (profile.DayTimes ?? new List<OffWorkWidget.DayWorkTime>()).Select(d => new OffWorkWidget.DayWorkTime { Day = d.Day, Enabled = d.Enabled, Start = d.Start, End = d.End }).ToList() });
            customRestPreset = current.WorkScheduleMode == "custom";
            singleRestDays = current.SingleRestDays; doubleRestDays = current.DoubleRestDays;
            if (!current.AlternatingWeekends)
            {
                if (OffWorkWidget.Logic.RestDayCount(current.RestDays) == 1) singleRestDays = current.RestDays;
                if (OffWorkWidget.Logic.RestDayCount(current.RestDays) == 2) doubleRestDays = current.RestDays;
            }
            LoadSchedule(OffWorkWidget.Logic.ScheduleMode(current));

            Title = "把期待，留在桌角";
            hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
            Activated += (_, args) =>
            {
                if (args.WindowActivationState == WindowActivationState.Deactivated && raisedForActivation)
                {
                    raisedForActivation = false;
                    SetWindowPos(hwnd, new IntPtr(-2), 0, 0, 0, 0, 0x0013); // HWND_NOTOPMOST, no activation or resize
                }
            };
            var id = Microsoft.UI.Win32Interop.GetWindowIdFromWindow(hwnd);
            native = AppWindow.GetFromWindowId(id);
            if (native.Presenter is OverlappedPresenter presenter)
            {
                presenter.SetBorderAndTitleBar(false, false);
                presenter.IsResizable = false;
                presenter.IsMaximizable = false;
                presenter.IsMinimizable = true;
            }
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(null);
            int style = GetWindowLong(hwnd, -16);
            // Keep WS_MINIMIZEBOX (0x00020000) & WS_SYSMENU (0x00080000) so clicking the Windows taskbar icon minimizes/restores SettingsWindow.
            SetWindowLong(hwnd, -16, (style & ~(0x00C00000 | 0x00040000 | 0x00010000)) | unchecked((int)0x80000000) | 0x00020000 | 0x00080000);
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0037);
            int round = 1, noBorder = -2, ncDisabled = 1;
            DwmSetWindowAttribute(hwnd, 2, ref ncDisabled, 4);
            DwmSetWindowAttribute(hwnd, 33, ref round, 4);
            DwmSetWindowAttribute(hwnd, 34, ref noBorder, 4);
            var margins = new DwmMargins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
            try { DwmExtendFrameIntoClientArea(hwnd, ref margins); } catch { }
            frameMonitor = new WinUIEx.Messaging.WindowMessageMonitor(hwnd);
            frameMonitor.WindowMessageReceived += SuppressFrameBackground;
            root.Loaded += (_, __) => UpdateWindowContour();
            Windows.Foundation.TypedEventHandler<AppWindow, AppWindowChangedEventArgs> onNativeChanged = (_, args) =>
            {
                if (!windowClosed && args.DidSizeChange) UpdateWindowContour();
            };
            native.Changed += onNativeChanged;
            Windows.Foundation.TypedEventHandler<AppWindow, AppWindowClosingEventArgs> onNativeClosing = (_, args) =>
            {
                if (allowRealClose || windowClosed || formHasUnsavedChanges || salaryAuthorized || privacyPromptOpen || savingSettings || backupBusy)
                    return;
                args.Cancel = true;
                HideForReuse();
            };
            native.Closing += onNativeClosing;

            root.Resources.SetResource("ContentControlThemeFontFamily", AppTypography.Ui);
            var textStyle = new Style(typeof(TextBlock));
            textStyle.Setters.Add(new Setter(TextBlock.FontFamilyProperty, AppTypography.Ui));
            root.Resources.SetResource(typeof(TextBlock), textStyle);

            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.ActualThemeChanged += (_, __) => OnActualThemeChanged();
            SystemBackdrop = new WinUIEx.TransparentTintBackdrop(Windows.UI.Color.FromArgb(0, 0, 0, 0));
            themeFadeLayer.Child = themeFadeImage;
            glassTint.Background = glassTintBrush;
            glassSheen.Background = glassSheenBrush;
            glassSheenBrush.GradientStops.Add(new GradientStop { Offset = 0 });
            glassSheenBrush.GradientStops.Add(new GradientStop { Offset = .55 });
            glassSheenBrush.GradientStops.Add(new GradientStop { Offset = 1 });
            windowSurface.Children.Add(frostedBackground);
            // Only the curved sections need fractional pixel coverage. Leave the
            // straight perimeter to the same acrylic and content as the interior.
            for (int i = 0; i < 4; i++)
            {
                bool left = i % 2 == 0, top = i < 2;
                const double r = WindowCornerRadius;
                windowSurface.Children.Add(new Border
                {
                    Width = r, Height = r, IsHitTestVisible = false,
                    HorizontalAlignment = left ? HorizontalAlignment.Left : HorizontalAlignment.Right,
                    VerticalAlignment = top ? VerticalAlignment.Top : VerticalAlignment.Bottom,
                    CornerRadius = new CornerRadius(left && top ? r : 0, !left && top ? r : 0,
                        !left && !top ? r : 0, left && !top ? r : 0),
                    BorderThickness = new Thickness(left ? 2 : 0, top ? 2 : 0, left ? 0 : 2, top ? 0 : 2),
                    BorderBrush = cornerMaterial
                });
            }
            windowContent.Children.Add(glassTint); windowContent.Children.Add(glassSheen);
            windowContent.Children.Add(root); windowContent.Children.Add(themeFadeLayer);
            windowSurface.Children.Add(windowContent);
            windowSurface.SizeChanged += (_, __) => UpdateWindowContour();
            InputFocusShadow.InstallBlankClickBlur(root);
            Content = windowSurface;

            Closed += (_, __) =>
            {
                windowClosed = true;
                positionPreview?.Close();
                scrollRailTimer?.Stop();
                pendingAppearanceMode = null;
                themeFadeStoryboard?.Stop(); themeFadeStoryboard = null;
                themeFadeActive = false; themeFadeImage.Source = null;
                CancelScaleGesture(); scaleInput?.ReleasePointerCaptures();
                CompositionTarget.Rendering -= AnimateAccordion; animatingAccordion = false;
                CompositionTarget.Rendering -= AnimateDayTimeReveal; animatingDayTimeReveal = false; dayTimeRevealClock.Stop();
                CompositionTarget.Rendering -= AnimatePopupOptionsReveal; animatingPopupOptions = false; popupOptionsClock.Stop();
                CompositionTarget.Rendering -= AnimateAlternatingWeekReveal; animatingRestRow = false; restRowClock.Stop();
                CompositionTarget.Rendering -= AnimateTitleSpring; titleSpringRunning = false;
                CompositionTarget.Rendering -= AnimateFooterChrome; animatingFooterChrome = false; footerChromeClock.Stop();
                CompositionTarget.Rendering -= AnimateWishDetails; animatingWishDetails = false; wishDetailsClock.Stop();
                native.Changed -= onNativeChanged;
                native.Closing -= onNativeClosing;
                if (renderFrameMonitor != null)
                {
                    renderFrameMonitor.WindowMessageReceived -= SuppressFrameBackground;
                    renderFrameMonitor.Dispose();
                    renderFrameMonitor = null;
                }
                frameMonitor.WindowMessageReceived -= SuppressFrameBackground;
                frameMonitor.Dispose();
                settingsAcrylic = null;
                try { frostedBackground.SystemBackdrop = null; } catch { }
                try { SystemBackdrop = null; } catch { }
                try { Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(windowContent).Clip = null; } catch { }
                var geo = windowGeometry;
                windowGeometry = null;
                try { geo?.Dispose(); } catch { }
                try { Content = null; } catch { }
            };
        }

        internal IEnumerator<object?> BuildContent()
        {
            ApplyTheme();
            BuildHeader();
            yield return null;

            settingsScroll = new ScrollViewer { Content = form, VerticalScrollBarVisibility = ScrollBarVisibility.Hidden, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
            settingsScroll.ViewChanged += (_, __) => UpdateScrollChrome();
            form.Margin = new Thickness(16, 0, 16, 5);
            form.Children.Add(new Border { Height = 56, IsHitTestVisible = false });
            settingsScroll.Loaded += (_, __) => BindTitleTransition();
            var scrollSurface = CreateScrollSurface();
            Grid.SetRow(scrollSurface, 1); root.Children.Add(scrollSurface);
            yield return null;
            BuildPetSelector();
            yield return null;

            BuildWorkingHoursContent();
            yield return null;
            BuildAccordionGroup();
            yield return null;
            BuildDesktopLayoutCard();
            yield return null;
            BuildWindowOptionsCard();
            yield return null;

            BuildFooter();
            yield return null;
            headerFade.StartPoint = new Windows.Foundation.Point(0, 0); headerFade.EndPoint = new Windows.Foundation.Point(0, 1);
            foreach (double offset in new[] { 0d, .28, .68, 1d }) headerFade.GradientStops.Add(new GradientStop { Offset = offset });
            headerFadeLayer.Background = headerFade;
            Grid.SetRow(headerFadeLayer, 1); root.Children.Add(headerFadeLayer);
            PositionWindow();
            ApplyThemeBrushes();
            root.Loaded += (_, __) => themeReady = true;
            yield return null;

            // Resolve first layout while the HWND is still hidden.
            if (GetClientRect(hwnd, out ClientRect bounds))
            {
                double dpi = Math.Max(96, GetDpiForWindow(hwnd)) / 96d;
                var size = new Windows.Foundation.Size((bounds.Right - bounds.Left) / dpi, (bounds.Bottom - bounds.Top) / dpi);
                windowSurface.Measure(size);
                windowSurface.Arrange(new Windows.Foundation.Rect(0, 0, size.Width, size.Height));
            }
        }



    }
}
