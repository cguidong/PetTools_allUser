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

    public sealed class SettingsWindow : Window
    {
        readonly OffWorkWidget.Settings current;
        readonly OffWorkWidget.PrivacyStore privacy;
        readonly Action toggleSalaryLayout;
        readonly Action hideSalary;
        readonly Action<OffWorkWidget.Settings> saveSettings;
        readonly Action<double>? previewScale;

        internal const float SelectedIconScale = 1.32f;
        const double WindowCornerRadius = 36;
        readonly Grid windowSurface = new Grid();
        readonly Grid windowContent = new Grid();
        readonly SolidColorBrush cornerMaterial = new SolidColorBrush();
        readonly SystemBackdropElement frostedBackground = new SystemBackdropElement { CornerRadius = new CornerRadius(WindowCornerRadius + 4), IsHitTestVisible = false };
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
        Button stealthHotkeyButton = null!;
        string stealthHotkeyValue = "Ctrl+Shift+H";
        bool recordingStealthHotkey;
        bool syncingStealthClock;
        TextBlock? salaryStealthHint, coinJarStealthHint, stealthClockSubtitle;
        ToggleSwitch customGoalSwitch = null!;
        TextBox customGoalNameBox = null!;
        CalendarDatePicker customGoalDatePicker = null!;
        TextBlock customGoalSummary = null!;
        Border customGoalDetailsHost = null!;
        bool welcomeHintDismissed;
        ComboBox hoverDragSeconds = null!;
        Grid hoverDragRow = null!;
        Action<bool>? hoverOptionsRevealAction;
        bool startupInitiallyEnabled;
        TextBlock holidayStatus = null!, passwordStatus = null!, scaleLabel = null!;
        Action? refreshAdjustmentReveal;
        Action? refreshEffectShop;
        Image petThumb = null!;
        Border incomeContent = null!, restContent = null!, careContent = null!;
        Grid incomeChevron = null!, restChevron = null!, careChevron = null!;
        FontIcon salaryVisibilityIcon = null!;
        ToggleSwitch salaryLayoutSwitch = null!;

        ScrollViewer settingsScroll = null!;
        Border? wishGroupRow;
        TextBlock? appearanceSummaryText, shopSummaryText, prefSummaryText;
        void SyncCompactCardWithoutPetState()
        {
            bool petless = petId == "none";
            if (compactCardWithoutPet != null) compactCardWithoutPet.IsEnabled = petless;
            if (compactCardLabels != null) compactCardLabels.Opacity = petless ? 1.0 : 0.45;
            if (compactCardSubtitle != null)
                compactCardSubtitle.Text = petless ? "关闭后保持原长度" : "仅无桌宠时生效";
        }

        void UpdateAppearanceSummary()
        {
            if (appearanceSummaryText == null) return;
            string petLabel = petId == "none" ? "无桌宠" : petId == "panda" ? "大熊猫" : petId == "cow-cat" ? "奶牛猫" : "北极熊";
            double s = scale?.Value ?? current.Scale;
            appearanceSummaryText.Text = $"{petLabel} · {s.ToString("0.0#", CultureInfo.InvariantCulture)}×";
        }
        void UpdatePrefSummary()
        {
            if (prefSummaryText == null) return;
            var items = new List<string>();
            if (topmost?.IsOn == true) items.Add("置顶");
            if (mouseClickThrough?.IsOn == true) items.Add("鼠标穿透");
            if (stealthClock?.IsOn == true) items.Add("防窥中");
            if (startup?.IsOn == true) items.Add("开机自启");
            prefSummaryText.Text = items.Count > 0 ? string.Join(" · ", items) : "标准窗口行为";
        }
        TextBlock compactTitle = null!;
        double titleCompactProgress, titleCompactVelocity, titleCompactTarget;
        bool titleSpringRunning;
        long titleSpringLastTick;
        Border toolbar = null!;
        Button autoAppearanceButton = null!, dayAppearanceButton = null!, nightAppearanceButton = null!, backToTop = null!, footerCancel = null!;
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
        ToggleSwitch compactCardWithoutPet = null!;
        StackPanel? compactCardLabels;
        TextBlock? compactCardSubtitle;
        ToggleSwitch showStatsCardSwitch = null!;
        string hoverEffect;
        decimal observedSalary;
        IntPtr hwnd;
        readonly AppWindow native;
        readonly WinUIEx.Messaging.WindowMessageMonitor frameMonitor;
        WinUIEx.Messaging.WindowMessageMonitor? renderFrameMonitor;
        IntPtr frameRenderHandle;

        readonly SolidColorBrush inkBrush = new SolidColorBrush();
        readonly SolidColorBrush subInkBrush = new SolidColorBrush();
        readonly SolidColorBrush cardBackgroundBrush = new SolidColorBrush();
        readonly SolidColorBrush inputBackgroundBrush = new SolidColorBrush();
        readonly SolidColorBrush selectionBackgroundBrush = new SolidColorBrush();
        readonly SolidColorBrush appearanceSelectionBrush = new SolidColorBrush();
        readonly SolidColorBrush appearanceSelectionRimBrush = new SolidColorBrush();
        readonly RadialGradientBrush eyeGlassBrush = new RadialGradientBrush();
        readonly RadialGradientBrush chipHoverBrush = new RadialGradientBrush();
        readonly SolidColorBrush restPresetSelectionBrush = new SolidColorBrush();
        readonly SolidColorBrush restPresetBorderBrush = new SolidColorBrush();
        readonly SolidColorBrush timeHoverBrush = new SolidColorBrush();
        readonly SolidColorBrush timePressedBrush = new SolidColorBrush();
        readonly SolidColorBrush dividerBrush = new SolidColorBrush();
        readonly SolidColorBrush accentBlue = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 122, 255));
        readonly SolidColorBrush updateHeaderBgBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(24, 0, 122, 255));
        readonly SolidColorBrush updateHeaderHoverBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(44, 0, 122, 255));
        readonly SolidColorBrush updateHeaderPressedBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(66, 0, 122, 255));
        readonly SolidColorBrush updateBadgeDotBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 59, 48));
        readonly SolidColorBrush updateErrorInkBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 217, 48, 37));
        readonly SolidColorBrush updateErrorBgBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(22, 217, 48, 37));
        readonly SolidColorBrush updateBtnHoverBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 110, 235));
        readonly SolidColorBrush updateBtnPressedBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 96, 210));

        readonly Action<int?> previewShopEffect;
        readonly Action<string?>? previewPet;
        readonly Action<bool?>? previewCompactCardWithoutPet;
        readonly Action<bool?>? previewShowStatsCard;
        readonly Action<bool?>? previewStealth;
        readonly Action? onDismissWelcomeHint;
        readonly AppUpdateService? updateService;

        public SettingsWindow(OffWorkWidget.Settings current, OffWorkWidget.PrivacyStore privacy,
            Action toggleSalaryLayout, Action hideSalary,
            Action<OffWorkWidget.Settings> saveSettings, Action<int?> previewShopEffect, Action<double>? previewScale = null,
            AppUpdateService? updateService = null, Action<string?>? previewPet = null, Action<bool?>? previewStealth = null,
            Action? onDismissWelcomeHint = null, Action<bool?>? previewCompactCardWithoutPet = null,
            Action<bool?>? previewShowStatsCard = null)
        {
            this.current = current; this.privacy = privacy; this.toggleSalaryLayout = toggleSalaryLayout;
            this.hideSalary = hideSalary; this.saveSettings = saveSettings; this.previewScale = previewScale;
            this.previewShopEffect = previewShopEffect;
            this.updateService = updateService;
            this.previewPet = previewPet;
            this.previewCompactCardWithoutPet = previewCompactCardWithoutPet;
            this.previewShowStatsCard = previewShowStatsCard;
            this.previewStealth = previewStealth;
            this.onDismissWelcomeHint = onDismissWelcomeHint;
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

            Title = "把下班，设成期待";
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
            }
            ExtendsContentIntoTitleBar = true;
            SetTitleBar(null);
            int style = GetWindowLong(hwnd, -16);
            SetWindowLong(hwnd, -16, (style & ~(0x00C00000 | 0x00040000 | 0x00020000 | 0x00010000)) | unchecked((int)0x80000000));
            SetWindowPos(hwnd, IntPtr.Zero, 0, 0, 0, 0, 0x0037);
            int round = 1, noBorder = -2, ncDisabled = 1;
            DwmSetWindowAttribute(hwnd, 2, ref ncDisabled, 4);
            DwmSetWindowAttribute(hwnd, 33, ref round, 4);
            DwmSetWindowAttribute(hwnd, 34, ref noBorder, 4);
            frameMonitor = new WinUIEx.Messaging.WindowMessageMonitor(hwnd);
            frameMonitor.WindowMessageReceived += SuppressFrameBackground;
            root.Loaded += (_, __) => UpdateWindowContour();
            native.Changed += (_, args) => { if (args.DidSizeChange) UpdateWindowContour(); };

            root.Resources["ContentControlThemeFontFamily"] = AppTypography.Ui;
            var textStyle = new Style(typeof(TextBlock));
            textStyle.Setters.Add(new Setter(TextBlock.FontFamilyProperty, AppTypography.Ui));
            root.Resources[typeof(TextBlock)] = textStyle;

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
                positionPreview?.Close();
                windowClosed = true; scrollRailTimer?.Stop();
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
                renderFrameMonitor?.Dispose(); frameMonitor.Dispose();
                frostedBackground.SystemBackdrop = null; SystemBackdrop = null;
                Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(windowContent).Clip = null;
                windowGeometry?.Dispose();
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

        void CloseSettings()
        {
            // Hide the composed frame before Closed disconnects its backdrop and rounded clip.
            native.Hide();
            Close();
        }

        void PositionWindow()
        {
            string icon = Path.Combine(AppContext.BaseDirectory, "assets", "app-icon.ico");
            if (File.Exists(icon)) native.SetIcon(icon);
            var area = DisplayArea.GetFromWindowId(native.Id, DisplayAreaFallback.Primary).WorkArea;
            double dpi = Math.Max(96, GetDpiForWindow(hwnd)) / 96d;
            int width = Math.Min((int)Math.Round(344 * dpi), area.Width);
            int height = Math.Min((int)Math.Round(580 * dpi), area.Height);
            native.Resize(new SizeInt32(width, height));
            native.Move(new PointInt32(area.X + (area.Width - width) / 2, area.Y + (area.Height - height) / 2));
            UpdateWindowContour();
        }

        void UpdateWindowContour()
        {
            // A composition clip has fractional-alpha edges; a native window
            // region only keeps or discards complete pixels and creates stair steps.
            SetWindowRgn(hwnd, IntPtr.Zero, false);
            double width = windowSurface.ActualWidth, height = windowSurface.ActualHeight;
            // Establish the contour before the first XAML layout is presented.
            if ((width <= 0 || height <= 0) && GetClientRect(hwnd, out ClientRect bounds))
            {
                double dpi = Math.Max(96, GetDpiForWindow(hwnd)) / 96d;
                width = (bounds.Right - bounds.Left) / dpi;
                height = (bounds.Bottom - bounds.Top) / dpi;
            }
            if (width > 0 && height > 0)
            {
                var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(windowContent);
                if (windowGeometry == null)
                {
                    // Keep the tinted content and footer inside the acrylic outline.
                    windowGeometry = visual.Compositor.CreateRoundedRectangleGeometry();
                    visual.Clip = visual.Compositor.CreateGeometricClip(windowGeometry);
                }
                windowGeometry.Size = new System.Numerics.Vector2((float)width, (float)height);
                windowGeometry.CornerRadius = new System.Numerics.Vector2((float)WindowCornerRadius);
            }
            IntPtr render = FindWindowEx(hwnd, IntPtr.Zero, "Microsoft.UI.Content.DesktopChildSiteBridge", null);
            if (render != IntPtr.Zero && render != frameRenderHandle)
            {
                renderFrameMonitor?.Dispose(); frameRenderHandle = render;
                renderFrameMonitor = new WinUIEx.Messaging.WindowMessageMonitor(render);
                renderFrameMonitor.WindowMessageReceived += SuppressFrameBackground;
            }
        }

        void SuppressFrameBackground(object? sender, WinUIEx.Messaging.WindowMessageEventArgs args)
        {
            // Keep the pixels outside the rounded clip fully transparent instead
            // of letting the default erase paint them.
            if (args.Message.MessageId != 0x0014) return;
            args.Result = (IntPtr)1; args.Handled = true;
        }

        void ChangeAppearance(AppearanceMode mode)
        {
            // Complete the click/pointer dispatch before updating theme resources.
            DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, async () =>
            {
                if (windowClosed || (!themeReady && !root.IsLoaded)) return;
                if (themeFadeActive && Environment.TickCount64 - themeFadeStartedAt > 700)
                    FinishThemeFade();
                if (themeFadeActive || autoThemeCaptureActive || manualThemeCaptureActive)
                {
                    pendingAppearanceMode = mode;
                    return;
                }
                bool targetAutomatic = mode == AppearanceMode.Automatic;
                bool targetNight = mode == AppearanceMode.Night;
                if (automatic == targetAutomatic && (targetAutomatic || night == targetNight)) return;
                // Snapshot the outgoing theme before RequestedTheme swaps every
                // built-in brush, then fade the snapshot over the new theme.
                manualThemeCaptureActive = true;
                try
                {
                    var snapshot = await CaptureThemeSnapshotAsync();
                    if (windowClosed) return;
                    automatic = targetAutomatic;
                    night = targetNight;
                    ShowThemeFade(snapshot);
                    ApplyTheme();
                    StartThemeFadeAnimation();
                }
                catch
                {
                    if (!windowClosed)
                    {
                        automatic = targetAutomatic;
                        night = targetNight;
                        FinishThemeFade();
                        ApplyTheme();
                    }
                }
                finally
                {
                    manualThemeCaptureActive = false;
                    ConsumePendingAppearance();
                }
            });
        }

        void ConsumePendingAppearance()
        {
            if (windowClosed || themeFadeActive || autoThemeCaptureActive || manualThemeCaptureActive) return;
            var pending = pendingAppearanceMode;
            pendingAppearanceMode = null;
            if (pending.HasValue) ChangeAppearance(pending.Value);
        }

        async void OnActualThemeChanged()
        {
            if (windowClosed || !themeReady || !automatic) return;
            // RequestedTheme changes raise this event on a later turn. Those
            // self-induced events keep the brushes in step but must not start
            // another fade, or automatic mode would toggle in a loop.
            if (Environment.TickCount64 < ignoreThemeEventUntil)
            {
                ApplyThemeBrushes();
                return;
            }
            if (!animationSettings.AnimationsEnabled || autoThemeCaptureActive || manualThemeCaptureActive)
            {
                ApplyThemeBrushes();
                return;
            }
            // Rebuild the outgoing theme for one snapshot. Setting RequestedTheme
            // on this turn keeps the new theme from painting before the fade.
            autoThemeCaptureActive = true;
            try
            {
                var outgoing = root.ActualTheme == ElementTheme.Dark ? ElementTheme.Light : ElementTheme.Dark;
                ignoreThemeEventUntil = Environment.TickCount64 + ThemeEventGuardMs;
                root.RequestedTheme = outgoing;
                windowSurface.RequestedTheme = outgoing;
                var snapshot = await CaptureThemeSnapshotAsync();
                if (windowClosed || !automatic) return;
                ignoreThemeEventUntil = Environment.TickCount64 + ThemeEventGuardMs;
                root.RequestedTheme = ElementTheme.Default;
                windowSurface.RequestedTheme = ElementTheme.Default;
                ShowThemeFade(snapshot);
                ApplyThemeBrushes();
                StartThemeFadeAnimation();
            }
            finally
            {
                autoThemeCaptureActive = false;
                ConsumePendingAppearance();
            }
        }

        void ApplyTheme()
        {
            var requested = automatic ? ElementTheme.Default : night ? ElementTheme.Dark : ElementTheme.Light;
            ignoreThemeEventUntil = Environment.TickCount64 + ThemeEventGuardMs;
            root.RequestedTheme = requested;
            windowSurface.RequestedTheme = requested;
            if (frostedBackground.SystemBackdrop == null && Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported())
            {
                try { frostedBackground.SystemBackdrop = new DesktopAcrylicBackdrop(); }
                catch { }
            }
            // Keep the backdrop target alive while pointer input is being dispatched.
            // Manual themes cover it with their opaque page brush.
            ApplyThemeBrushes();
        }

        async Task<RenderTargetBitmap?> CaptureThemeSnapshotAsync()
        {
            try
            {
                if (!root.IsLoaded || root.ActualWidth <= 0 || root.ActualHeight <= 0) return null;
                var bitmap = new RenderTargetBitmap();
                await bitmap.RenderAsync(root);
                return bitmap.PixelWidth > 0 && bitmap.PixelHeight > 0 ? bitmap : null;
            }
            catch (Exception ex) when (ex is COMException || ex is InvalidOperationException || ex is ArgumentException)
            {
                return null;
            }
        }

        void ShowThemeFade(RenderTargetBitmap? snapshot)
        {
            themeFadeStoryboard?.Stop();
            themeFadeStoryboard = null;
            themeFadeActive = false;
            if (snapshot == null || !animationSettings.AnimationsEnabled)
            {
                themeFadeImage.Source = null;
                themeFadeLayer.Opacity = 0;
                themeFadeLayer.Visibility = Visibility.Collapsed;
                return;
            }
            themeFadeImage.Source = snapshot;
            themeFadeLayer.Opacity = 1;
            themeFadeLayer.Visibility = Visibility.Visible;
            themeFadeActive = true;
            themeFadeStartedAt = Environment.TickCount64;
        }

        void StartThemeFadeAnimation()
        {
            if (!themeFadeActive) return;
            if (!animationSettings.AnimationsEnabled) { FinishThemeFade(); return; }
            var fade = new DoubleAnimation
            {
                From = 1,
                To = 0,
                Duration = new Duration(TimeSpan.FromMilliseconds(320)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(fade, themeFadeLayer);
            Storyboard.SetTargetProperty(fade, "Opacity");
            var storyboard = new Storyboard();
            storyboard.Children.Add(fade);
            storyboard.Completed += (_, __) => { if (ReferenceEquals(themeFadeStoryboard, storyboard)) FinishThemeFade(); };
            themeFadeStoryboard = storyboard;
            storyboard.Begin();
        }

        void FinishThemeFade()
        {
            themeFadeStoryboard = null;
            themeFadeActive = false;
            themeFadeImage.Source = null;
            themeFadeLayer.Opacity = 0;
            themeFadeLayer.Visibility = Visibility.Collapsed;
            ConsumePendingAppearance();
        }

        void ApplyThemeBrushes()
        {
            bool dark = root.ActualTheme == ElementTheme.Dark;
            UiTypography.Apply(root, dark);
            cornerMaterial.Color = dark ? Windows.UI.Color.FromArgb(233, 45, 45, 45) : Windows.UI.Color.FromArgb(226, 245, 245, 245);
            // All appearance modes share the same glass surface; the mode only
            // forces the light/dark palette, so manual day/night match automatic.
            bool hasAcrylic = frostedBackground.SystemBackdrop != null;
            pageBackgroundBrush.Color = hasAcrylic
                ? (dark ? Windows.UI.Color.FromArgb(0, 40, 40, 44) : Windows.UI.Color.FromArgb(0, 255, 255, 255))
                : (dark ? Windows.UI.Color.FromArgb(246, 32, 32, 36) : Windows.UI.Color.FromArgb(248, 244, 244, 248));
            root.Background = pageBackgroundBrush;
            footerActionBrush.Color = dark ? Windows.UI.Color.FromArgb(255, 58, 58, 60) : Windows.UI.Color.FromArgb(255, 229, 229, 234);
            footerBackgroundBrush.Color = dark ? Windows.UI.Color.FromArgb(190, 28, 28, 30) : Windows.UI.Color.FromArgb(210, 242, 242, 247);
            if (footerFade.GradientStops.Count == 2)
            {
                var c = footerBackgroundBrush.Color;
                footerFade.GradientStops[0].Color = Windows.UI.Color.FromArgb(0, c.R, c.G, c.B);
                footerFade.GradientStops[1].Color = c;
            }
            if (headerFade.GradientStops.Count == 4)
            {
                var c = footerBackgroundBrush.Color;
                double[] strengths = { 1, .8, .28, 0 };
                for (int i = 0; i < strengths.Length; i++)
                    headerFade.GradientStops[i].Color = Windows.UI.Color.FromArgb((byte)Math.Round(c.A * strengths[i]), c.R, c.G, c.B);
            }
            headerBackgroundBrush.Color = footerBackgroundBrush.Color;
            UpdateHeaderTransition();
            if (eyeGlassBrush.GradientStops.Count == 0)
            {
                eyeGlassBrush.Center = new Windows.Foundation.Point(.5, .5);
                eyeGlassBrush.GradientOrigin = new Windows.Foundation.Point(.5, .5);
                eyeGlassBrush.RadiusX = .5;
                eyeGlassBrush.RadiusY = .5;
                foreach (double offset in new[] { 0, .45, .7, .88, 1 })
                    eyeGlassBrush.GradientStops.Add(new GradientStop { Offset = offset });
            }
            // Neutral ink-toned fill with a long fade and no rim, so the chip
            // has no visible edge against the card.
            byte chipTone = dark ? (byte)242 : (byte)28;
            eyeGlassBrush.GradientStops[0].Color = Windows.UI.Color.FromArgb(dark ? (byte)18 : (byte)10, chipTone, chipTone, chipTone);
            eyeGlassBrush.GradientStops[1].Color = Windows.UI.Color.FromArgb(dark ? (byte)16 : (byte)9, chipTone, chipTone, chipTone);
            eyeGlassBrush.GradientStops[2].Color = Windows.UI.Color.FromArgb(dark ? (byte)12 : (byte)7, chipTone, chipTone, chipTone);
            eyeGlassBrush.GradientStops[3].Color = Windows.UI.Color.FromArgb(dark ? (byte)5 : (byte)3, chipTone, chipTone, chipTone);
            eyeGlassBrush.GradientStops[4].Color = Windows.UI.Color.FromArgb(0, chipTone, chipTone, chipTone);
            if (chipHoverBrush.GradientStops.Count == 0)
            {
                chipHoverBrush.Center = new Windows.Foundation.Point(.5, .5);
                chipHoverBrush.GradientOrigin = new Windows.Foundation.Point(.5, .5);
                chipHoverBrush.RadiusX = .5;
                chipHoverBrush.RadiusY = .5;
                foreach (double offset in new[] { 0, .7, .88, 1 })
                    chipHoverBrush.GradientStops.Add(new GradientStop { Offset = offset });
            }
            chipHoverBrush.GradientStops[0].Color = Windows.UI.Color.FromArgb(dark ? (byte)42 : (byte)26, chipTone, chipTone, chipTone);
            chipHoverBrush.GradientStops[1].Color = Windows.UI.Color.FromArgb(dark ? (byte)36 : (byte)22, chipTone, chipTone, chipTone);
            chipHoverBrush.GradientStops[2].Color = Windows.UI.Color.FromArgb(dark ? (byte)18 : (byte)11, chipTone, chipTone, chipTone);
            chipHoverBrush.GradientStops[3].Color = Windows.UI.Color.FromArgb(0, chipTone, chipTone, chipTone);
            if (autoAppearanceButton != null)
            {
                // Crisp uniform translucent circle fill + fine rim (matching the clean flat glass style).
                appearanceSelectionBrush.Color = dark
                    ? Windows.UI.Color.FromArgb(38, 255, 255, 255)
                    : Windows.UI.Color.FromArgb(215, 255, 255, 255);
                appearanceSelectionRimBrush.Color = dark
                    ? Windows.UI.Color.FromArgb(48, 255, 255, 255)
                    : Windows.UI.Color.FromArgb(32, 0, 0, 0);
                void StyleAppearance(Button button, bool selected)
                {
                    button.Background = selected ? appearanceSelectionBrush : new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                    button.BorderBrush = selected ? appearanceSelectionRimBrush : null;
                    button.BorderThickness = selected ? new Thickness(1) : new Thickness(0);
                    button.Foreground = selected ? accentBlue : inkBrush;
                }
                StyleAppearance(autoAppearanceButton, automatic);
                StyleAppearance(dayAppearanceButton, !automatic && !dark);
                StyleAppearance(nightAppearanceButton, !automatic && dark);
                var selected = automatic ? autoAppearanceButton : dark ? nightAppearanceButton : dayAppearanceButton;
                if (appearanceSelectionReady && selected != lastSelectedAppearanceButton &&
                    Environment.TickCount64 >= appearancePopGuardUntil)
                    PopSpringElement(selected);
                lastSelectedAppearanceButton = selected;
                appearanceSelectionReady = true;
            }
            inkBrush.Color = dark ? Windows.UI.Color.FromArgb(255, 242, 242, 247) : Windows.UI.Color.FromArgb(255, 28, 28, 30);
            subInkBrush.Color = dark ? Windows.UI.Color.FromArgb(255, 174, 174, 182) : Windows.UI.Color.FromArgb(255, 107, 107, 116);
            cardBackgroundBrush.Color = dark
                ? Windows.UI.Color.FromArgb(28, 255, 255, 255)
                : Windows.UI.Color.FromArgb(82, 255, 255, 255);
            selectionBackgroundBrush.Color = dark
                ? Windows.UI.Color.FromArgb(70, 255, 255, 255)
                : Windows.UI.Color.FromArgb(210, 255, 255, 255);
            restPresetSelectionBrush.Color = dark
                ? Windows.UI.Color.FromArgb(255, 96, 100, 107)
                : Windows.UI.Color.FromArgb(255, 227, 228, 231);
            restPresetBorderBrush.Color = dark
                ? Windows.UI.Color.FromArgb(100, 120, 123, 130)
                : Windows.UI.Color.FromArgb(112, 196, 198, 202);
            inputBackgroundBrush.Color = dark
                ? Windows.UI.Color.FromArgb(36, 255, 255, 255)
                : Windows.UI.Color.FromArgb(175, 255, 255, 255);
            timeHoverBrush.Color = dark
                ? Windows.UI.Color.FromArgb(50, 255, 255, 255)
                : Windows.UI.Color.FromArgb(255, 210, 215, 227);
            timePressedBrush.Color = dark
                ? Windows.UI.Color.FromArgb(70, 255, 255, 255)
                : Windows.UI.Color.FromArgb(255, 200, 206, 221);
            dividerBrush.Color = dark
                ? Windows.UI.Color.FromArgb(110, 80, 80, 88)
                : Windows.UI.Color.FromArgb(100, 204, 207, 215);
            accentBlue.Color = dark
                ? Windows.UI.Color.FromArgb(255, 10, 132, 255)
                : Windows.UI.Color.FromArgb(255, 0, 122, 255);
            updateHeaderBgBrush.Color = dark
                ? Windows.UI.Color.FromArgb(44, 10, 132, 255)
                : Windows.UI.Color.FromArgb(24, 0, 122, 255);
            updateHeaderHoverBrush.Color = dark
                ? Windows.UI.Color.FromArgb(68, 10, 132, 255)
                : Windows.UI.Color.FromArgb(44, 0, 122, 255);
            updateHeaderPressedBrush.Color = dark
                ? Windows.UI.Color.FromArgb(92, 10, 132, 255)
                : Windows.UI.Color.FromArgb(66, 0, 122, 255);
            updateBadgeDotBrush.Color = dark
                ? Windows.UI.Color.FromArgb(255, 255, 69, 58)
                : Windows.UI.Color.FromArgb(255, 255, 59, 48);
            updateErrorInkBrush.Color = dark
                ? Windows.UI.Color.FromArgb(255, 255, 105, 97)
                : Windows.UI.Color.FromArgb(255, 217, 48, 37);
            updateErrorBgBrush.Color = dark
                ? Windows.UI.Color.FromArgb(40, 255, 69, 58)
                : Windows.UI.Color.FromArgb(22, 217, 48, 37);
            updateBtnHoverBrush.Color = dark
                ? Windows.UI.Color.FromArgb(255, 41, 151, 255)
                : Windows.UI.Color.FromArgb(255, 0, 110, 235);
            updateBtnPressedBrush.Color = dark
                ? Windows.UI.Color.FromArgb(255, 0, 113, 227)
                : Windows.UI.Color.FromArgb(255, 0, 96, 210);
            glassTintBrush.Color = dark
                ? Windows.UI.Color.FromArgb(84, 4, 8, 14)
                : Windows.UI.Color.FromArgb(34, 92, 104, 120);
            if (glassSheenBrush.GradientStops.Count == 3)
            {
                byte top = (byte)(dark ? 8 : 82);
                byte mid = (byte)(dark ? 2 : 24);
                glassSheenBrush.GradientStops[0].Color = Windows.UI.Color.FromArgb(top, 255, 255, 255);
                glassSheenBrush.GradientStops[1].Color = Windows.UI.Color.FromArgb(mid, 255, 255, 255);
                glassSheenBrush.GradientStops[2].Color = Windows.UI.Color.FromArgb(0, 255, 255, 255);
            }
            if (glassRimBrush.GradientStops.Count == 0)
            {
                foreach (double offset in new[] { 0d, .55, 1d })
                    glassRimBrush.GradientStops.Add(new GradientStop { Offset = offset });
            }
            // Light falls from above: bright top edge fading to almost nothing
            // at the bottom, so the outline no longer reads as a hard ring.
            glassRimBrush.GradientStops[0].Color = Windows.UI.Color.FromArgb(dark ? (byte)24 : (byte)58, 255, 255, 255);
            glassRimBrush.GradientStops[1].Color = Windows.UI.Color.FromArgb(dark ? (byte)10 : (byte)24, 255, 255, 255);
            glassRimBrush.GradientStops[2].Color = Windows.UI.Color.FromArgb(dark ? (byte)2 : (byte)6, 255, 255, 255);

            foreach (var card in cardBorders)
            {
                card.Background = cardBackgroundBrush;
            }
        }


        static Windows.UI.Color WheelSurfaceColor(bool dark) =>
            dark ? Windows.UI.Color.FromArgb(255, 44, 44, 46) : Microsoft.UI.Colors.White;

        static SolidColorBrush WheelSelectionBrush(bool dark) => new SolidColorBrush(
            dark ? Windows.UI.Color.FromArgb(255, 58, 58, 60) : Windows.UI.Color.FromArgb(255, 239, 240, 244));

        static double WheelRowOpacity(double distance) => Math.Max(.2, 1 - distance * .3);

        Grid CreateScrollSurface()
        {
            // Keep text on XAML's native DPI-aware rendering path.
            var host = new Grid(); host.Children.Add(settingsScroll);
            var rail = new Canvas
            {
                Width = 12, Margin = new Thickness(0, 2, 2, 8), HorizontalAlignment = HorizontalAlignment.Right,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Opacity = 0
            };
            var thumb = new Border { Width = 3, CornerRadius = new CornerRadius(3), Background = subInkBrush };
            rail.Children.Add(thumb); host.Children.Add(rail);
            bool dragging = false;
            double dragY = 0, dragOffset = 0;
            void UpdateRail()
            {
                if (windowClosed) return;
                double height = Math.Max(0, host.ActualHeight - rail.Margin.Top - rail.Margin.Bottom);
                bool needed = settingsScroll.ScrollableHeight > 1 && height > 0;
                rail.Visibility = needed ? Visibility.Visible : Visibility.Collapsed;
                if (!needed) return;
                thumb.Height = Math.Min(height, Math.Max(28, height * settingsScroll.ViewportHeight / Math.Max(1, settingsScroll.ExtentHeight)));
                Canvas.SetLeft(thumb, (rail.Width - thumb.Width) / 2);
                Canvas.SetTop(thumb, (height - thumb.Height) * settingsScroll.VerticalOffset / settingsScroll.ScrollableHeight);
            }
            scrollRailTimer = DispatcherQueue.CreateTimer(); scrollRailTimer.Interval = TimeSpan.FromMilliseconds(1200);
            scrollRailTimer.Tick += (_, __) => { scrollRailTimer.Stop(); if (!windowClosed && !dragging) rail.Opacity = 0; };
            void Reveal()
            {
                if (windowClosed) return;
                UpdateRail(); rail.Opacity = dragging ? .85 : .55;
                scrollRailTimer.Stop(); if (!dragging) scrollRailTimer.Start();
            }
            void EndDrag()
            {
                if (!dragging) return;
                dragging = false; rail.ReleasePointerCaptures(); Reveal();
            }
            settingsScroll.ViewChanged += (_, __) => Reveal();
            settingsScroll.SizeChanged += (_, __) => UpdateRail();
            rail.SizeChanged += (_, __) => UpdateRail();
            host.PointerMoved += (_, __) => Reveal();
            host.PointerExited += (_, __) => { if (!windowClosed && !dragging) scrollRailTimer.Start(); };
            rail.PointerPressed += (_, e) =>
            {
                var point = e.GetCurrentPoint(rail);
                if (!point.Properties.IsLeftButtonPressed && e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse) return;
                double travel = rail.ActualHeight - thumb.Height;
                if (travel <= 0 || settingsScroll.ScrollableHeight <= 0) return;
                double top = Canvas.GetTop(thumb);
                dragOffset = point.Position.Y >= top && point.Position.Y <= top + thumb.Height
                    ? settingsScroll.VerticalOffset
                    : Math.Clamp((point.Position.Y - thumb.Height / 2) / travel, 0, 1) * settingsScroll.ScrollableHeight;
                dragY = point.Position.Y; dragging = true; rail.CapturePointer(e.Pointer);
                settingsScroll.ChangeView(null, dragOffset, null, true); Reveal(); e.Handled = true;
            };
            rail.PointerMoved += (_, e) =>
            {
                if (!dragging) return;
                double travel = rail.ActualHeight - thumb.Height;
                if (travel > 0) settingsScroll.ChangeView(null, Math.Clamp(dragOffset + (e.GetCurrentPoint(rail).Position.Y - dragY) / travel * settingsScroll.ScrollableHeight, 0, settingsScroll.ScrollableHeight), null, true);
                e.Handled = true;
            };
            rail.PointerReleased += (_, __) => EndDrag();
            rail.PointerCanceled += (_, __) => EndDrag();
            rail.PointerCaptureLost += (_, __) => EndDrag();
            rail.PointerWheelChanged += (_, e) =>
            {
                settingsScroll.ChangeView(null, Math.Clamp(settingsScroll.VerticalOffset - e.GetCurrentPoint(rail).Properties.MouseWheelDelta * .5, 0, settingsScroll.ScrollableHeight), null, false);
                Reveal(); e.Handled = true;
            };
            return host;
        }

        void BuildHeader()
        {
            var header = new Grid { Height = 40, Padding = new Thickness(16, 4, 16, 0), Background = headerBackgroundBrush };
            compactTitle = new TextBlock { Text = Title, FontSize = 24, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = inkBrush, HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false, IsTextScaleFactorEnabled = false, VerticalAlignment = VerticalAlignment.Center, Opacity = 1 };
            header.Children.Add(compactTitle);
            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(compactTitle, true);
            var titleVisual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(compactTitle);
            titleVisual.Properties.InsertVector3("Translation", new System.Numerics.Vector3(0, 40, 0));
            compactTitle.SizeChanged += (_, __) => titleVisual.CenterPoint = new System.Numerics.Vector3(0, (float)compactTitle.ActualHeight / 2, 0);
            var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 2, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            void ChooseAppearance(Button button, AppearanceMode mode)
            {
                // The click plays the pop right away; the selection-change pop
                // below covers switches applied later (fade or pending mode).
                appearancePopGuardUntil = Environment.TickCount64 + 260;
                PopSpringElement(button);
                ChangeAppearance(mode);
            }
            var updateIconHost = new Grid { Width = 30, Height = 30 };
            var updateGeo = new PathGeometry();
            // Top half bold circular arc + arrowhead (split-ring refresh/update icon)
            var topArc = new PathFigure { StartPoint = new Windows.Foundation.Point(3.4, 5.2), IsClosed = false };
            topArc.Segments.Add(new ArcSegment { Point = new Windows.Foundation.Point(13.2, 6.2), Size = new Windows.Foundation.Size(5.6, 5.6), SweepDirection = SweepDirection.Clockwise, IsLargeArc = false });
            updateGeo.Figures.Add(topArc);
            var topArrow = new PathFigure { StartPoint = new Windows.Foundation.Point(13.6, 3.3), IsClosed = false };
            topArrow.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(13.2, 6.2) });
            topArrow.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(10.4, 5.8) });
            updateGeo.Figures.Add(topArrow);
            // Bottom half bold circular arc + arrowhead (exact 180-degree twin)
            var botArc = new PathFigure { StartPoint = new Windows.Foundation.Point(12.6, 10.8), IsClosed = false };
            botArc.Segments.Add(new ArcSegment { Point = new Windows.Foundation.Point(2.8, 9.8), Size = new Windows.Foundation.Size(5.6, 5.6), SweepDirection = SweepDirection.Clockwise, IsLargeArc = false });
            updateGeo.Figures.Add(botArc);
            var botArrow = new PathFigure { StartPoint = new Windows.Foundation.Point(2.4, 12.7), IsClosed = false };
            botArrow.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(2.8, 9.8) });
            botArrow.Segments.Add(new LineSegment { Point = new Windows.Foundation.Point(5.6, 10.2) });
            updateGeo.Figures.Add(botArrow);

            headerUpdateRotate = new RotateTransform { CenterX = 8, CenterY = 8, Angle = 0 };
            var updateVectorIcon = new Microsoft.UI.Xaml.Shapes.Path
            {
                Width = 16, Height = 16, Data = updateGeo,
                Stroke = accentBlue, StrokeThickness = 2.1,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                RenderTransform = headerUpdateRotate, IsHitTestVisible = false
            };
            var spinAnim = new DoubleAnimation
            {
                From = 0, To = 360, Duration = new Duration(TimeSpan.FromMilliseconds(1100)),
                RepeatBehavior = RepeatBehavior.Forever
            };
            headerUpdateSpin = new Storyboard();
            Storyboard.SetTarget(spinAnim, headerUpdateRotate);
            Storyboard.SetTargetProperty(spinAnim, "Angle");
            headerUpdateSpin.Children.Add(spinAnim);
            Closed += (_, __) => { headerUpdateSpinning = false; try { headerUpdateSpin?.Stop(); } catch { } };
            updateIconHost.Children.Add(updateVectorIcon);
            headerUpdateDot = new Border
            {
                Width = 6, Height = 6, CornerRadius = new CornerRadius(3),
                Background = updateBadgeDotBrush,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 4, 4, 0), IsHitTestVisible = false
            };
            updateIconHost.Children.Add(headerUpdateDot);
            headerUpdateButton = new Button
            {
                Width = 30, Height = 30, Padding = new Thickness(0),
                CornerRadius = new CornerRadius(15), BorderThickness = new Thickness(0),
                Background = updateHeaderBgBrush,
                Content = updateIconHost,
                Visibility = Visibility.Collapsed
            };
            headerUpdateButton.Resources["ButtonBackgroundPointerOver"] = updateHeaderHoverBrush;
            headerUpdateButton.Resources["ButtonBackgroundPressed"] = updateHeaderPressedBrush;
            headerUpdateButton.Click += (_, __) =>
            {
                if (updateService == null) return;
                PopSpringElement(headerUpdateButton);
                expandAboutSection?.Invoke();
                DispatcherQueue.TryEnqueue(() =>
                {
                    try { settingsScroll?.ChangeView(null, settingsScroll.ScrollableHeight + 360, null, false); } catch { }
                });
                if (updateService.GetSnapshot().CanStartUpdate)
                    _ = updateService.StartUpdateAsync();
            };
            ToolTipService.SetToolTip(headerUpdateButton, "发现新版本，点击立即更新");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(headerUpdateButton, "立即更新");
            autoAppearanceButton = CreateHeaderIconButton("\uE7F4", "自适应：跟随系统日间/夜间", () => ChooseAppearance(autoAppearanceButton, AppearanceMode.Automatic));
            dayAppearanceButton = CreateHeaderIconButton("\uE706", "日间模式", () => ChooseAppearance(dayAppearanceButton, AppearanceMode.Day));
            nightAppearanceButton = CreateHeaderIconButton("\uE708", "夜间模式", () => ChooseAppearance(nightAppearanceButton, AppearanceMode.Night));
            var closeBtn = CreateHeaderIconButton("\uE711", "关闭设置", () => CloseSettings());
            right.Children.Add(headerUpdateButton); right.Children.Add(autoAppearanceButton); right.Children.Add(dayAppearanceButton); right.Children.Add(nightAppearanceButton); right.Children.Add(closeBtn);
            header.Children.Add(right);
            SetTitleBar(header);
            void UpdateDragRegion()
            {
                if (windowClosed || root.XamlRoot == null || header.ActualHeight <= 0 || right.ActualWidth <= 0) return;
                double dpi = root.XamlRoot.RasterizationScale;
                var origin = header.TransformToVisual(root).TransformPoint(default);
                var buttons = right.TransformToVisual(root).TransformPoint(default);
                // Windows handles caption dragging; the header buttons remain client input.
                native.TitleBar.SetDragRectangles(new[] { new RectInt32(
                    (int)Math.Ceiling(origin.X * dpi), (int)Math.Ceiling(origin.Y * dpi),
                    Math.Max(0, (int)Math.Floor((buttons.X - origin.X) * dpi)),
                    (int)Math.Floor(header.ActualHeight * dpi)) });
                Microsoft.UI.Input.InputNonClientPointerSource.GetForWindowId(native.Id).SetRegionRects(
                    Microsoft.UI.Input.NonClientRegionKind.Passthrough, new[] { new RectInt32(
                        (int)Math.Floor(buttons.X * dpi), (int)Math.Floor(buttons.Y * dpi),
                        (int)Math.Ceiling((buttons.X + right.ActualWidth) * dpi) - (int)Math.Floor(buttons.X * dpi),
                        (int)Math.Ceiling((buttons.Y + right.ActualHeight) * dpi) - (int)Math.Floor(buttons.Y * dpi)) });
            }
            header.SizeChanged += (_, __) => UpdateDragRegion();
            right.SizeChanged += (_, __) => UpdateDragRegion();
            XamlRoot? dragRoot = null;
            void OnDragRootChanged(XamlRoot sender, XamlRootChangedEventArgs args) => UpdateDragRegion();
            header.Loaded += (_, __) =>
            {
                if (dragRoot != null) dragRoot.Changed -= OnDragRootChanged;
                dragRoot = root.XamlRoot;
                dragRoot.Changed += OnDragRootChanged;
                UpdateDragRegion();
            };
            header.Unloaded += (_, __) =>
            {
                if (dragRoot != null) dragRoot.Changed -= OnDragRootChanged;
                dragRoot = null;
            };

            toolbar = new Border { Child = header, BorderBrush = dividerBrush };
            Canvas.SetZIndex(toolbar, 2);
            Grid.SetRow(toolbar, 0); root.Children.Add(toolbar);
        }

        void BuildPetSelector()
        {
            string[] ids = { "cow-cat", "panda", "polar-bear", "none" };
            if (Array.IndexOf(ids, petId) < 0)
            {
                petId = petId == "cat" || petId == "samoyed" || petId == "corgi" || petId == "red-panda" ? "cow-cat" : "polar-bear";
            }
            int count = ids.Length, repeats = 7, visibleRows = 3;
            double rowHeight = 64, viewportHeight = rowHeight * visibleRows;
            double padding = (viewportHeight - rowHeight) / 2;
            double IconShift(string id) => id == "polar-bear" ? -3 : 0;

            var petBtn = new Button
            {
                Padding = new Thickness(6, 4, 6, 4),
                CornerRadius = new CornerRadius(14),
                Background = inputBackgroundBrush,
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center
            };
            petBtn.Resources["ButtonBackgroundPointerOver"] = inputBackgroundBrush;
            petBtn.Resources["ButtonBackgroundPressed"] = inputBackgroundBrush;
            var petStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 3, VerticalAlignment = VerticalAlignment.Center };
            var petThumbShift = new CompositeTransform { TranslateX = IconShift(petId) };
            petThumb = new Image
            {
                Width = 36, Height = 36, Source = petId == "none" ? null : PetImage(petId),
                Visibility = petId == "none" ? Visibility.Collapsed : Visibility.Visible,
                RenderTransform = petThumbShift, RenderTransformOrigin = new Windows.Foundation.Point(.5, .5)
            };
            UIElement CreateNoPetIcon(double size)
            {
                var box = new Grid { Width = size, Height = size, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                box.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = size * 0.62, Height = size * 0.62, Stroke = subInkBrush, StrokeThickness = 1.7 });
                box.Children.Add(new Microsoft.UI.Xaml.Shapes.Line { X1 = size * 0.28, Y1 = size * 0.72, X2 = size * 0.72, Y2 = size * 0.28, Stroke = subInkBrush, StrokeThickness = 1.7, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round });
                return box;
            }
            var petNoneText = new Border
            {
                Width = 36, Height = 36, Child = CreateNoPetIcon(32),
                Visibility = petId == "none" ? Visibility.Visible : Visibility.Collapsed
            };
            var petArrow = CreateChevron(90);
            petArrow.Width = petArrow.Height = 16;
            petStack.Children.Add(petThumb); petStack.Children.Add(petNoneText); petStack.Children.Add(petArrow);
            petBtn.Content = petStack;

            const double petIconRestScale = 1, petIconSelectedScale = SelectedIconScale;
            var petImages = new Dictionary<string, BitmapImage>();
            foreach (string id in ids) if (id != "none") petImages[id] = PetImage(id);

            var wheelRowsTransform = new TranslateTransform();
            var wheelRows = new StackPanel
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                VerticalAlignment = VerticalAlignment.Top,
                UseLayoutRounding = false,
                RenderTransform = wheelRowsTransform
            };
            wheelRows.Children.Add(new Border { Height = padding });
            var rowBorders = new List<Border>();
            var rowScales = new List<CompositeTransform>();
            var wheelClip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, 120, viewportHeight) };
            var wheelViewer = new Grid
            {
                Height = viewportHeight,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Clip = wheelClip,
                UseLayoutRounding = false
            };
            wheelViewer.Children.Add(wheelRows);
            wheelViewer.SizeChanged += (_, __) =>
                wheelClip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, wheelViewer.ActualWidth), viewportHeight);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(wheelViewer, "桌面宠物选择");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(wheelViewer, "PetWheel");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(wheelViewer, "上下滚动选择宠物，点击宠物或设置页空白处完成选择");
            Action<int>? finishRow = null;
            for (int index = 0; index < count * repeats; index++)
            {
                int wheelIndex = index;
                string id = ids[index % count];
                var iconScale = new CompositeTransform
                {
                    ScaleX = 1, ScaleY = 1,
                    TranslateX = IconShift(id)
                };
                UIElement rowVisual = id == "none"
                    ? new Border
                    {
                        Width = 38, Height = 44, Child = CreateNoPetIcon(34),
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        RenderTransform = iconScale,
                        RenderTransformOrigin = new Windows.Foundation.Point(.5, .5)
                    }
                    : new Image
                    {
                        Source = petImages[id], Width = 38, Height = 44,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        RenderTransform = iconScale,
                        RenderTransformOrigin = new Windows.Foundation.Point(.5, .5)
                    };
                var row = new Border { Height = rowHeight, Child = rowVisual, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Opacity = 0 };
                row.Tapped += (_, __) => finishRow?.Invoke(wheelIndex);
                rowBorders.Add(row); wheelRows.Children.Add(row);
                rowScales.Add(iconScale);
            }
            wheelRows.Children.Add(new Border { Height = padding });

            bool wheelOpen = false, wheelSpringing = false;
            double wheelSpringPos = count * 3, wheelSpringVel = 0, wheelSpringGoal = count * 3;
            long wheelSpringLast = 0;
            int previousFirst = 0, previousLast = -1, petWheelDelta = 0;
            var wheelHost = new Grid
            {
                Height = viewportHeight,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent)
            };
            var selection = new Border
            {
                Height = rowHeight, VerticalAlignment = VerticalAlignment.Center,
                CornerRadius = new CornerRadius(18), IsHitTestVisible = false
            };
            wheelHost.Children.Add(selection);
            wheelHost.Children.Add(wheelViewer);
            wheelHost.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, args) =>
            {
                var props = args.GetCurrentPoint(wheelViewer).Properties;
                if (props.IsHorizontalMouseWheel || props.MouseWheelDelta == 0) return;
                petWheelDelta += props.MouseWheelDelta;
                int steps = petWheelDelta / 120;
                petWheelDelta %= 120;
                if (steps != 0) StepWheel(-steps);
                args.Handled = true;
            }), true);

            void ApplyPet(string id)
            {
                if (id == petId) return;
                petId = id;
                bool isNone = id == "none";
                petThumb.Visibility = isNone ? Visibility.Collapsed : Visibility.Visible;
                petNoneText.Visibility = isNone ? Visibility.Visible : Visibility.Collapsed;
                if (!isNone) petThumb.Source = petImages[id];
                UpdateAppearanceSummary();
                SyncCompactCardWithoutPetState();
                petThumbShift.TranslateX = IconShift(id);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(petBtn, "当前：" + PetName(id));
                previewPet?.Invoke(id);
            }
            void UpdateWheelSelection(bool applySelection = true)
            {
                double position = wheelSpringPos;
                wheelRowsTransform.Y = -position * rowHeight;
                int index = Math.Clamp((int)Math.Round(position), 0, count * repeats - 1);
                if (applySelection && wheelOpen) ApplyPet(ids[index % count]);
                for (int i = previousFirst; i <= previousLast; i++)
                {
                    rowBorders[i].Opacity = 0;
                    rowScales[i].ScaleX = rowScales[i].ScaleY = 1;
                }
                int first = Math.Max(0, (int)Math.Floor(position) - 3);
                int last = Math.Min(rowBorders.Count - 1, (int)Math.Ceiling(position) + 3);
                for (int i = first; i <= last; i++)
                {
                    double distance = Math.Abs(i - position);
                    rowBorders[i].Opacity = WheelRowOpacity(distance);
                    double proximity = Math.Max(0, 1 - distance);
                    double eased = proximity * proximity * (3 - 2 * proximity);
                    rowScales[i].ScaleX = rowScales[i].ScaleY =
                        petIconRestScale + (petIconSelectedScale - petIconRestScale) * eased;
                }
                previousFirst = first; previousLast = last;
            }
            void PositionWheel(int index)
            {
                wheelSpringPos = wheelSpringGoal = index;
                wheelSpringVel = 0;
                UpdateWheelSelection(false);
            }
            void StepWheel(int direction)
            {
                if (wheelSpringPos < count) { wheelSpringPos += count * 2; wheelSpringGoal += count * 2; }
                else if (wheelSpringPos >= count * (repeats - 1)) { wheelSpringPos -= count * 2; wheelSpringGoal -= count * 2; }
                wheelSpringGoal = Math.Clamp(Math.Round(wheelSpringGoal) + direction, 0, count * repeats - 1);
                if (!animationSettings.AnimationsEnabled)
                {
                    wheelSpringPos = wheelSpringGoal = count * 3 + ((int)wheelSpringGoal % count + count) % count;
                    UpdateWheelSelection();
                    return;
                }
                if (!wheelSpringing)
                {
                    wheelSpringing = true;
                    wheelSpringLast = Stopwatch.GetTimestamp();
                    CompositionTarget.Rendering += AnimateWheelSpring;
                }
            }
            void AnimateWheelSpring(object? sender, object e)
            {
                if (!wheelSpringing) return;
                if (windowClosed || !wheelOpen)
                {
                    wheelSpringing = false;
                    CompositionTarget.Rendering -= AnimateWheelSpring;
                    return;
                }
                long now = Stopwatch.GetTimestamp();
                double dt = Math.Clamp((now - wheelSpringLast) / (double)Stopwatch.Frequency, 0.001, 0.05);
                wheelSpringLast = now;
                const double omega = 15;
                double offset = wheelSpringPos - wheelSpringGoal;
                double slope = wheelSpringVel + omega * offset;
                double decay = Math.Exp(-omega * dt);
                wheelSpringPos = wheelSpringGoal + (offset + slope * dt) * decay;
                wheelSpringVel = (wheelSpringVel - omega * slope * dt) * decay;
                if (Math.Abs(wheelSpringGoal - wheelSpringPos) < .002 && Math.Abs(wheelSpringVel) < .02)
                {
                    wheelSpringPos = Math.Round(wheelSpringGoal);
                    wheelSpringVel = 0; wheelSpringing = false;
                    CompositionTarget.Rendering -= AnimateWheelSpring;
                    int settled = (int)wheelSpringPos;
                    if (settled < count || settled >= count * (repeats - 1))
                        wheelSpringPos = wheelSpringGoal = count * 3 + (settled % count + count) % count;
                    UpdateWheelSelection();
                    return;
                }
                UpdateWheelSelection();
            }

            var panel = new StackPanel { Width = 108 };
            panel.Children.Add(wheelHost);
            var focusSink = new Button
            {
                Width = 1, Height = 1, Opacity = 0, IsTabStop = true,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0), Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(focusSink,
                Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            var flyoutRoot = new Grid();
            flyoutRoot.Children.Add(panel);
            flyoutRoot.Children.Add(focusSink);

            var petMenu = new Flyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Left };
            var menuSurface = new Border
            {
                CornerRadius = new CornerRadius(18), Padding = new Thickness(5),
                Child = flyoutRoot
            };
            petMenu.Content = menuSurface;
            var menuStyle = new Style(typeof(FlyoutPresenter));
            menuStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
            menuStyle.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(18)));
            menuStyle.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Microsoft.UI.Colors.Transparent)));
            menuStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
            petMenu.FlyoutPresenterStyle = menuStyle;
            finishRow = wheelIndex =>
            {
                ApplyPet(ids[wheelIndex % count]);
                petMenu.Hide();
            };

            bool petKeyboardOpen = false;
            petMenu.Opening += (_, __) =>
            {
                wheelOpen = false;
                petKeyboardOpen = petBtn.FocusState == FocusState.Keyboard;
                panel.RequestedTheme = root.ActualTheme;
                bool dark = root.ActualTheme == ElementTheme.Dark;
                menuSurface.Background = new SolidColorBrush(WheelSurfaceColor(dark));
                selection.Background = WheelSelectionBrush(dark);
            };
            petMenu.Closing += (_, __) =>
            {
                wheelOpen = false; petWheelDelta = 0;
                if (wheelSpringing)
                {
                    wheelSpringing = false;
                    CompositionTarget.Rendering -= AnimateWheelSpring;
                }
            };
            petMenu.Opened += (_, __) =>
            {
                wheelOpen = true;
                PositionWheel(count * 3 + Math.Max(0, Array.IndexOf(ids, petId)));
                focusSink.Focus(petKeyboardOpen ? FocusState.Keyboard : FocusState.Pointer);
            };
            focusSink.KeyDown += (_, args) =>
            {
                int step = args.Key == Windows.System.VirtualKey.Up ? -1
                    : args.Key == Windows.System.VirtualKey.Down ? 1 : 0;
                if (step != 0)
                {
                    StepWheel(step);
                    args.Handled = true;
                }
                else if (args.Key == Windows.System.VirtualKey.Escape)
                {
                    petMenu.Hide();
                    args.Handled = true;
                }
            };
            void ShowPetMenu()
            {
                // Prefer a vertically centered flyout to the left of the selector;
                // if that would cross the fixed footer, align its bottom instead.
                double popupHeight = viewportHeight + menuSurface.Padding.Top + menuSurface.Padding.Bottom;
                double anchorCenter = 0, footerTop = root.ActualHeight;
                try
                {
                    var origin = petBtn.TransformToVisual(root).TransformPoint(default);
                    anchorCenter = origin.Y + petBtn.ActualHeight / 2;
                    if (footerBar != null)
                        footerTop = footerBar.TransformToVisual(root).TransformPoint(default).Y;
                }
                catch (ArgumentException)
                {
                }
                bool centeredFits = anchorCenter + popupHeight / 2 <= footerTop - 4;
                petMenu.Placement = centeredFits
                    ? Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Left
                    : Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.LeftEdgeAlignedBottom;
                petMenu.ShowAt(petBtn);
            }
            petBtn.Click += (_, __) => { if (petMenu.IsOpen) petMenu.Hide(); else ShowPetMenu(); };
            ToolTipService.SetToolTip(petBtn, "切换桌面宠物");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(petBtn, "桌面宠物");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(petBtn, "PetSelector");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(petBtn, "当前：" + PetName(petId));
            petSelector = petBtn;
        }

        void BindTitleTransition()
        {
            titleCompactProgress = titleCompactTarget = TitleCompactTarget();
            titleCompactVelocity = 0;
            ApplyTitleProgress(titleCompactProgress);
            settingsScroll.ViewChanged += (_, __) => UpdateTitleSpringTarget();
            settingsScroll.DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
            {
                if (windowClosed) return;
                titleCompactProgress = titleCompactTarget = TitleCompactTarget();
                titleCompactVelocity = 0;
                ApplyTitleProgress(titleCompactProgress);
            });
        }

        double TitleCompactTarget() => settingsScroll == null ? 0 : Math.Clamp(settingsScroll.VerticalOffset / 56d, 0, 1);

        void UpdateTitleSpringTarget()
        {
            if (windowClosed) return;
            double next = TitleCompactTarget();
            titleCompactTarget = next;
            if (!animationSettings.AnimationsEnabled)
            {
                CompositionTarget.Rendering -= AnimateTitleSpring;
                titleSpringRunning = false;
                titleCompactProgress = next;
                titleCompactVelocity = 0;
                ApplyTitleProgress(next);
                return;
            }
            StartTitleSpring();
        }

        void StartTitleSpring()
        {
            if (windowClosed || titleSpringRunning) return;
            titleSpringRunning = true;
            titleSpringLastTick = Stopwatch.GetTimestamp();
            CompositionTarget.Rendering += AnimateTitleSpring;
        }

        void AnimateTitleSpring(object? sender, object args)
        {
            if (windowClosed)
            {
                CompositionTarget.Rendering -= AnimateTitleSpring;
                titleSpringRunning = false;
                return;
            }
            long now = Stopwatch.GetTimestamp();
            double dt = (now - titleSpringLastTick) / (double)Stopwatch.Frequency;
            titleSpringLastTick = now;
            dt = Math.Clamp(dt, .001, .032);
            int steps = Math.Max(1, (int)Math.Ceiling(dt / .008));
            double step = dt / steps;
            const double stiffness = 240;
            const double damping = 18;
            for (int i = 0; i < steps; i++)
            {
                double acceleration = stiffness * (titleCompactTarget - titleCompactProgress) - damping * titleCompactVelocity;
                titleCompactVelocity += acceleration * step;
                titleCompactProgress += titleCompactVelocity * step;
            }
            if (Math.Abs(titleCompactTarget - titleCompactProgress) < .001 && Math.Abs(titleCompactVelocity) < .01)
            {
                titleCompactProgress = titleCompactTarget;
                titleCompactVelocity = 0;
                ApplyTitleProgress(titleCompactProgress);
                CompositionTarget.Rendering -= AnimateTitleSpring;
                titleSpringRunning = false;
                return;
            }
            ApplyTitleProgress(titleCompactProgress);
        }

        void ApplyTitleProgress(double progress)
        {
            // Both ends settle with the same gentle bounce: the expanded end dips
            // down, the compact end lifts slightly. Cap the size overshoot so the
            // text never balloons or looks like it is being squashed.
            double display = Math.Clamp(progress, -.12, 1.10);
            double scaleProgress = Math.Clamp(progress, -.03, 1.04);
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(compactTitle);
            float scale = (float)(1 - scaleProgress / 3);
            visual.Scale = new System.Numerics.Vector3(scale, scale, 1);
            visual.Properties.InsertVector3("Translation", new System.Numerics.Vector3(0, (float)(40 * (1 - display)), 0));
        }

        void UpdateScrollChrome()
        {
            compactTitle.Opacity = 1;
            UpdateHeaderTransition();
            if (backToTop == null) return;
            // Any scroll reveals the arrow at full size; the bounce comes from the
            // animation, not from tracking the scroll offset.
            double target = settingsScroll.VerticalOffset > 4 ? 1 : 0;
            if (!animationSettings.AnimationsEnabled)
            {
                footerChromeProgress = footerChromeStart = footerChromeTarget = target;
                ApplyFooterChrome(target);
                return;
            }
            if (target == footerChromeTarget) return;
            footerChromeStart = footerChromeProgress;
            footerChromeTarget = target;
            footerChromeClock.Restart();
            if (!animatingFooterChrome) { animatingFooterChrome = true; CompositionTarget.Rendering += AnimateFooterChrome; }
            AnimateFooterChrome(null, null!);
        }

        static double EaseOutBack(double t)
        {
            const double c1 = 1.70158, c3 = c1 + 1;
            double u = t - 1;
            return 1 + c3 * u * u * u + c1 * u * u;
        }

        void AnimateFooterChrome(object? sender, object args)
        {
            double position = Math.Clamp(footerChromeClock.Elapsed.TotalMilliseconds / 300, 0, 1);
            double eased = EaseOutBack(position);
            footerChromeProgress = footerChromeStart + (footerChromeTarget - footerChromeStart) * eased;
            ApplyFooterChrome(footerChromeProgress);
            if (position >= 1)
            {
                footerChromeProgress = footerChromeTarget;
                ApplyFooterChrome(footerChromeProgress);
                CompositionTarget.Rendering -= AnimateFooterChrome;
                footerChromeClock.Stop();
                animatingFooterChrome = false;
            }
        }

        void ApplyFooterChrome(double value)
        {
            if (backToTop == null || footerCancel == null) return;
            double visible = Math.Clamp(value, 0, 1);
            footerCancel.Margin = new Thickness(0, 0, Math.Max(0, 46 * value), 0);
            footerArrowScale.ScaleX = footerArrowScale.ScaleY = Math.Max(0, value);
            backToTop.Opacity = visible;
            bool on = visible > 0;
            backToTop.IsEnabled = on;
            backToTop.IsHitTestVisible = on;
            backToTop.IsTabStop = on;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(backToTop,
                on ? Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Content : Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
        }

        void UpdateHeaderTransition()
        {
            double progress = Math.Clamp((settingsScroll?.VerticalOffset ?? 0) / 24, 0, 1);
            headerFadeLayer.Opacity = progress;
            headerBackgroundBrush.Opacity = progress;
        }

        Button CreateHeaderIconButton(string glyph, string tooltip, Action onClick)
        {
            var btn = new Button
            {
                Width = 30, Height = 30,
                Padding = new Thickness(0),
                CornerRadius = new CornerRadius(15),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Content = new FontIcon { Glyph = glyph, FontSize = 16, FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Foreground = subInkBrush }
            };
            btn.Click += (_, __) => onClick();
            ToolTipService.SetToolTip(btn, tooltip);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn, tooltip);
            return btn;
        }

        void PopSpringElement(FrameworkElement? element)
        {
            if (element == null || windowClosed || !animationSettings.AnimationsEnabled) return;
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(element);
            visual.CenterPoint = new System.Numerics.Vector3((float)element.ActualWidth / 2, (float)element.ActualHeight / 2, 0);
            var spring = visual.Compositor.CreateSpringVector3Animation();
            spring.DampingRatio = .32f;
            spring.Period = TimeSpan.FromMilliseconds(220);
            spring.InitialValue = new System.Numerics.Vector3(1.18f, 1.18f, 1);
            spring.FinalValue = new System.Numerics.Vector3(1, 1, 1);
            visual.StartAnimation("Scale", spring);
        }

        void BuildWorkingHoursContent()
        {
            var panel = new StackPanel();
            panel.Children.Add(new TextBlock { Text = "默认工作时间", FontSize = 13, Foreground = inkBrush, Margin = new Thickness(0, 0, 0, 4) });
            panel.Children.Add(new TextBlock { Text = "工作日默认使用此时间。", FontSize = 12, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 8) });
            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var startCol = new StackPanel { Spacing = 4 };
            startCol.Children.Add(new TextBlock { Text = "上班", FontSize = 12, LineHeight = 20, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, Foreground = subInkBrush });
            startTimeDisplay = new TextBlock { Text = FormatTime(startTime), FontFamily = AppTypography.Numeric, FontSize = 17, IsTextScaleFactorEnabled = false, VerticalAlignment = VerticalAlignment.Center, FontWeight = Microsoft.UI.Text.FontWeights.Medium, Foreground = inkBrush, HorizontalAlignment = HorizontalAlignment.Center };
            var startBtn = CreateTimeButton(startTimeDisplay, true);
            startCol.Children.Add(startBtn);
            Grid.SetColumn(startCol, 0); grid.Children.Add(startCol);

            var endCol = new StackPanel { Spacing = 4 };
            endCol.Children.Add(new TextBlock { Text = "下班", FontSize = 12, LineHeight = 20, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, Foreground = subInkBrush });
            endTimeDisplay = new TextBlock { Text = FormatTime(endTime), FontFamily = AppTypography.Numeric, FontSize = 17, IsTextScaleFactorEnabled = false, VerticalAlignment = VerticalAlignment.Center, FontWeight = Microsoft.UI.Text.FontWeights.Medium, Foreground = inkBrush, HorizontalAlignment = HorizontalAlignment.Center };
            var endBtn = CreateTimeButton(endTimeDisplay, false);
            endCol.Children.Add(endBtn);
            Grid.SetColumn(endCol, 1); grid.Children.Add(endCol);

            panel.Children.Add(grid);
            var lunchSection = new StackPanel { Spacing = 8, Margin = new Thickness(0, 12, 0, 0) };
            lunchSection.Children.Add(new Border { Height = 1, Background = dividerBrush, Margin = new Thickness(0, 0, 0, 4), IsHitTestVisible = false });
            lunchSection.Children.Add(new TextBlock { Text = "午休", FontSize = 13, Foreground = inkBrush });
            var lunchTimes = new Grid { ColumnSpacing = 12 };
            lunchTimes.ColumnDefinitions.Add(new ColumnDefinition()); lunchTimes.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < 2; i++)
            {
                bool first = i == 0;
                var column = new StackPanel { Spacing = 4 };
                column.Children.Add(new TextBlock { Text = first ? "开始" : "结束", FontSize = 12, Foreground = subInkBrush });
                var display = new TextBlock { Text = FormatTime(first ? lunchStart : lunchEnd), FontFamily = AppTypography.Numeric, FontSize = 17, IsTextScaleFactorEnabled = false, FontWeight = Microsoft.UI.Text.FontWeights.Medium, Foreground = inkBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                var button = new Button { Height = 36, CornerRadius = new CornerRadius(8), Background = inputBackgroundBrush, BorderThickness = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Content = display };
                button.Resources["ButtonBackgroundPointerOver"] = timeHoverBrush; button.Resources["ButtonBackgroundPressed"] = timePressedBrush;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, first ? "午休开始时间" : "午休结束时间");
                UiTypography.Preserve(button);
                button.Click += (_, __) => ShowTimeWheelCore(button, display, false, false, null, 0,
                    value => { if (first) lunchStart = value; else lunchEnd = value; }, first ? lunchStart : lunchEnd);
                column.Children.Add(button); Grid.SetColumn(column, i); lunchTimes.Children.Add(column);
            }
            lunchSection.Children.Add(lunchTimes);
            panel.Children.Add(lunchSection);
            dayTimeSection = new StackPanel { Spacing = 8, Margin = new Thickness(0, 4, 0, 0), VerticalAlignment = VerticalAlignment.Top };
            dayTimeSection.Children.Add(new Border { Height = 1, Background = dividerBrush, Margin = new Thickness(0, 6, 0, 4), IsHitTestVisible = false });
            var dayHeader = new Grid { ColumnSpacing = 8 };
            dayHeader.ColumnDefinitions.Add(new ColumnDefinition()); dayHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); dayHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            dayHeader.Children.Add(new TextBlock { Text = "按星期单独设置", FontSize = 13, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center });
            dayTimeSummary = new TextBlock { FontSize = 12, Foreground = subInkBrush, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(dayTimeSummary, 1); dayHeader.Children.Add(dayTimeSummary);
            dayTimeChevron = CreateChevron();
            var dayHeaderButton = new Button { Content = dayHeader, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0), Padding = new Thickness(0), MinHeight = 32, HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch };
            var dayArrowSurface = CreateChevronSurface(dayHeaderButton, dayTimeChevron);
            Grid.SetColumn(dayArrowSurface, 2); dayHeader.Children.Add(dayArrowSurface);
            dayHeaderButton.Resources["ButtonBackgroundPointerOver"] = dayHeaderButton.Background;
            dayHeaderButton.Resources["ButtonBackgroundPressed"] = dayHeaderButton.Background;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(dayHeaderButton, "按星期设置时段，展开或收起");
            dayHeaderButton.Click += (_, __) => { dayTimeExpanded = !dayTimeExpanded; RefreshDayTimeEditor(); };
            dayTimeSection.Children.Add(dayHeaderButton);
            dayTimeEditor = new StackPanel();
            dayTimeDayBar = new Grid { ColumnSpacing = 5, Margin = new Thickness(0, 0, 0, 10) };
            dayTimeEditor.Children.Add(dayTimeDayBar);
            var dayRow = new Grid { ColumnSpacing = 8, Margin = new Thickness(0, 0, 0, 8) };
            dayRow.ColumnDefinitions.Add(new ColumnDefinition()); dayRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            dayTimeSwitchLabel = new TextBlock { Text = "使用单独时间", FontSize = 13, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center };
            dayRow.Children.Add(dayTimeSwitchLabel);
            dayTimeSwitch = CreateGreenSwitch(dayTimeEnabled);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(dayTimeSwitch, "所选星期使用单独时间，关闭后使用默认工作时间");
            dayTimeSwitch.Toggled += (_, __) => { if (loadingSchedule) return; dayTimeEnabled = dayTimeSwitch.IsOn; RememberDayTime(); RefreshDayTimeEditor(); };
            Grid.SetColumn(dayTimeSwitch, 1); dayRow.Children.Add(dayTimeSwitch); dayTimeEditor.Children.Add(dayRow);
            dayTimeTimes = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 0, 0, 8) };
            dayTimeTimes.ColumnDefinitions.Add(new ColumnDefinition()); dayTimeTimes.ColumnDefinitions.Add(new ColumnDefinition());
            for (int i = 0; i < 2; i++)
            {
                bool first = i == 0;
                var column = new StackPanel { Spacing = 4 };
                var timeLabel = new TextBlock { FontSize = 12, Foreground = subInkBrush };
                if (first) dayTimeStartLabel = timeLabel; else dayTimeEndLabel = timeLabel;
                column.Children.Add(timeLabel);
                var display = new TextBlock { FontFamily = AppTypography.Numeric, FontSize = 17, IsTextScaleFactorEnabled = false, FontWeight = Microsoft.UI.Text.FontWeights.Medium, Foreground = inkBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                if (first) dayTimeStartDisplay = display; else dayTimeEndDisplay = display;
                var button = new Button { Height = 36, CornerRadius = new CornerRadius(8), Background = inputBackgroundBrush, BorderThickness = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center, Content = display };
                button.Resources["ButtonBackgroundPointerOver"] = timeHoverBrush; button.Resources["ButtonBackgroundPressed"] = timePressedBrush;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, first ? "所选星期上班时间" : "所选星期下班时间");
                UiTypography.Preserve(button);
                button.Click += (_, __) => ShowTimeWheelCore(button, display, false, false, null, 0,
                    value => { if (first) dayTimeStart = value; else dayTimeEnd = value; RememberDayTime(); }, first ? dayTimeStart : dayTimeEnd);
                column.Children.Add(button); Grid.SetColumn(column, i); dayTimeTimes.Children.Add(column);
            }
            dayTimeTimesReveal = new Border { Child = dayTimeTimes, Visibility = Visibility.Collapsed };
            dayTimeEditor.Children.Add(dayTimeTimesReveal);
            dayTimeEditor.Children.Add(new TextBlock { Text = "开启后，这一天使用单独时间。", FontSize = 12, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap });
            dayTimeSection.Children.Add(dayTimeEditor);
            dayTimeReveal = new Border { Child = dayTimeSection, Visibility = Visibility.Collapsed, Opacity = 0 };
            panel.Children.Add(dayTimeReveal);
            RefreshScheduleEditor();
            workingHoursContent = panel;
        }

        void RememberSchedule()
        {
            if (scheduleMode.Length == 0) return;
            RememberDayTime();
            var profile = workSchedules.FirstOrDefault(p => p.Mode == scheduleMode);
            if (profile == null) { profile = new OffWorkWidget.WorkScheduleProfile { Mode = scheduleMode }; workSchedules.Add(profile); }
            profile.Start = startTime.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
            profile.End = endTime.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
            profile.SaturdayEnabled = false;
            profile.DayTimes = dayTimes.Select(d => new OffWorkWidget.DayWorkTime { Day = d.Day, Enabled = d.Enabled, Start = d.Start, End = d.End }).ToList();
        }

        void RememberDayTime()
        {
            var day = dayTimes.FirstOrDefault(d => d.Day == editingDay);
            if (day == null)
            {
                if (!dayTimeEnabled) return;
                day = new OffWorkWidget.DayWorkTime { Day = editingDay }; dayTimes.Add(day);
            }
            day.Enabled = dayTimeEnabled;
            day.Start = dayTimeStart.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
            day.End = dayTimeEnd.ToString(@"hh\:mm", CultureInfo.InvariantCulture);
        }

        void LoadDayTime()
        {
            var day = dayTimes.FirstOrDefault(d => d.Day == editingDay);
            dayTimeEnabled = day?.Enabled == true;
            dayTimeStart = TimeSpan.TryParseExact(day?.Start, @"hh\:mm", CultureInfo.InvariantCulture, out TimeSpan savedStart) ? savedStart : startTime;
            dayTimeEnd = TimeSpan.TryParseExact(day?.End, @"hh\:mm", CultureInfo.InvariantCulture, out TimeSpan savedEnd) ? savedEnd : endTime;
        }

        bool CanSetDayTime(int day)
        {
            int restMask = scheduleMode == "alternating" ? AlternatingWeekMask()
                : weekdays.Count == 7 ? weekdays.Select((d, i) => d.IsChecked == true ? 1 << i : 0).Sum() : current.RestDays;
            return (restMask & (1 << day)) == 0;
        }

        void RefreshDayTimeEditor()
        {
            if (dayTimeSection == null || dayTimeTimes == null) return;
            if (scheduleMode == "double") { UpdateDayTimeReveal(false); return; }
            var available = Enumerable.Range(0, 7).Where(CanSetDayTime).OrderBy(d => (d + 6) % 7).ToList();
            if (scheduleMode != "double" && available.Count > 0 && !CanSetDayTime(editingDay))
            { RememberDayTime(); editingDay = available.OrderBy(d => (d + 6) % 7).First(); LoadDayTime(); }
            bool selectable = available.Count > 0 && CanSetDayTime(editingDay);
            dayTimeTimesReveal.IsHitTestVisible = selectable && dayTimeEnabled;
            int count = dayTimes.Count(d => d.Enabled && CanSetDayTime(d.Day));
            dayTimeSummary.Text = available.Count == 0 ? "无每周工作日" : count == 0 ? "按需设置" : count + " 天已设置";
            loadingSchedule = true;
            try
            {
                if (!dayTimeDayButtons.Select(b => b.Day).SequenceEqual(available))
                {
                    dayTimeDayBar.Children.Clear();
                    dayTimeDayBar.ColumnDefinitions.Clear();
                    dayTimeDayButtons.Clear();
                    string[] shortNames = { "周日", "周一", "周二", "周三", "周四", "周五", "周六" };
                    for (int idx = 0; idx < available.Count; idx++)
                    {
                        int day = available[idx];
                        dayTimeDayBar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                        var lbl = new TextBlock
                        {
                            Text = shortNames[day],
                            FontSize = 12,
                            HorizontalAlignment = HorizontalAlignment.Center
                        };
                        var dot = new Microsoft.UI.Xaml.Shapes.Ellipse
                        {
                            Width = 4, Height = 4,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            Visibility = Visibility.Collapsed
                        };
                        var pillContent = new StackPanel { Spacing = 2, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
                        pillContent.Children.Add(lbl);
                        pillContent.Children.Add(dot);
                        var dayBtn = new Button
                        {
                            Content = pillContent,
                            Height = 32,
                            MinWidth = 0,
                            Padding = new Thickness(0),
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                            CornerRadius = new CornerRadius(8),
                            BorderThickness = new Thickness(0)
                        };
                        dayBtn.Resources["ButtonBackgroundPointerOver"] = timeHoverBrush;
                        dayBtn.Resources["ButtonBackgroundPressed"] = timePressedBrush;
                        dayBtn.Click += (_, __) => { if (loadingSchedule) return; RememberDayTime(); editingDay = day; LoadDayTime(); RefreshDayTimeEditor(); };
                        Grid.SetColumn(dayBtn, idx);
                        dayTimeDayBar.Children.Add(dayBtn);
                        dayTimeDayButtons.Add((day, dayBtn, lbl, dot));
                    }
                }
                var transparentBorder = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                foreach (var (day, btn, lbl, dot) in dayTimeDayButtons)
                {
                    bool isSel = selectable && day == editingDay;
                    bool hasCustom = dayTimes.Any(d => d.Day == day && d.Enabled);
                    btn.Background = isSel ? restPresetSelectionBrush : inputBackgroundBrush;
                    btn.BorderThickness = new Thickness(1);
                    btn.BorderBrush = isSel ? restPresetBorderBrush : transparentBorder;
                    btn.Resources["ButtonBackgroundPointerOver"] = isSel ? restPresetSelectionBrush : timeHoverBrush;
                    btn.Resources["ButtonBackgroundPressed"] = isSel ? restPresetSelectionBrush : timePressedBrush;
                    btn.Resources["ButtonBorderBrushPointerOver"] = isSel ? restPresetBorderBrush : transparentBorder;
                    btn.Resources["ButtonBorderBrushPressed"] = isSel ? restPresetBorderBrush : transparentBorder;
                    lbl.Foreground = inkBrush;
                    lbl.FontWeight = isSel ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
                    dot.Visibility = hasCustom ? Visibility.Visible : Visibility.Collapsed;
                    dot.Fill = accentBlue;
                }
                dayTimeSwitch.IsEnabled = selectable; dayTimeSwitch.IsOn = selectable && dayTimeEnabled;
            }
            finally { loadingSchedule = false; }
            string name = new[] { "周日", "周一", "周二", "周三", "周四", "周五", "周六" }[editingDay];
            dayTimeSwitchLabel.Text = name + "使用单独时间";
            dayTimeStartLabel.Text = name + "上班"; dayTimeEndLabel.Text = name + "下班";
            dayTimeStartDisplay.Text = FormatTime(dayTimeStart); dayTimeEndDisplay.Text = FormatTime(dayTimeEnd);
            UpdateDayTimeReveal(true);
        }

        void UpdateDayTimeReveal(bool visible)
        {
            if (dayTimeReveal == null) return;
            double contentWidth = Math.Max(1, dayTimeSection.ActualWidth > 0 ? dayTimeSection.ActualWidth : form.ActualWidth - 32);
            double previousTimesFrom = dayTimeTimesFrom, previousTimesOpacity = dayTimeTimesOpacityFrom;
            dayTimeTimesFrom = dayTimeTimesReveal.Visibility == Visibility.Collapsed ? 0
                : double.IsNaN(dayTimeTimesReveal.Height) ? dayTimeTimesReveal.ActualHeight : dayTimeTimesReveal.Height;
            dayTimeTimesOpacityFrom = dayTimeTimesReveal.Visibility == Visibility.Collapsed ? 0 : dayTimeTimesReveal.Opacity;
            dayTimeTimes.Measure(new Windows.Foundation.Size(contentWidth, double.PositiveInfinity));
            dayTimeTimesTo = CanSetDayTime(editingDay) && dayTimeEnabled ? dayTimeTimes.DesiredSize.Height : 0;
            dayTimeTimesReveal.Visibility = Visibility.Visible;
            dayTimeTimesReveal.Height = dayTimeTimesTo;
            double fullHeight = double.IsNaN(dayTimeSection.Height) ? dayTimeSection.ActualHeight : dayTimeSection.Height;
            if (visible)
            {
                if (dayTimeEditor.Visibility == Visibility.Collapsed) dayTimeEditor.Opacity = 0;
                dayTimeEditor.Visibility = Visibility.Visible;
                dayTimeSection.Height = double.NaN;
                dayTimeSection.Measure(new Windows.Foundation.Size(contentWidth, double.PositiveInfinity));
                fullHeight = dayTimeSection.DesiredSize.Height;
            }
            double headerHeight = ((FrameworkElement)dayTimeSection.Children[0]).DesiredSize.Height
                + ((FrameworkElement)dayTimeSection.Children[1]).DesiredSize.Height + dayTimeSection.Spacing
                + dayTimeSection.Margin.Top + dayTimeSection.Margin.Bottom;
            double height = visible ? dayTimeExpanded ? fullHeight : headerHeight : 0, opacity = visible ? 1 : 0;
            double editorOpacity = visible && dayTimeExpanded ? 1 : 0;
            dayTimeEditor.IsHitTestVisible = editorOpacity > 0;
            double angle = dayTimeExpanded ? 90 : 0;
            if (animatingDayTimeReveal && Math.Abs(height - dayTimeRevealTargetHeight) < .5 && opacity == dayTimeRevealTargetOpacity && angle == dayTimeArrowTarget && editorOpacity == dayTimeEditorTargetOpacity)
            {
                dayTimeTimesReveal.Height = dayTimeTimesFrom;
                dayTimeTimesFrom = previousTimesFrom; dayTimeTimesOpacityFrom = previousTimesOpacity;
                dayTimeSection.Height = Math.Max(0, fullHeight - dayTimeSection.Margin.Top - dayTimeSection.Margin.Bottom);
                return;
            }
            double currentHeight = animatingDayTimeReveal ? dayTimeRevealHeight : dayTimeReveal.Visibility == Visibility.Collapsed ? 0 : dayTimeReveal.ActualHeight;
            dayTimeRevealStartHeight = currentHeight; dayTimeRevealTargetHeight = height;
            dayTimeRevealStartOpacity = dayTimeReveal.Opacity; dayTimeRevealTargetOpacity = opacity;
            dayTimeEditorStartOpacity = dayTimeEditor.Opacity; dayTimeEditorTargetOpacity = editorOpacity;
            dayTimeArrowStart = (dayTimeChevron.RenderTransform as RotateTransform)?.Angle ?? 0; dayTimeArrowTarget = angle;
            dayTimeReveal.IsHitTestVisible = visible;
            if (!root.IsLoaded || !animationSettings.AnimationsEnabled || (Math.Abs(height - currentHeight) < .5 && Math.Abs(opacity - dayTimeReveal.Opacity) < .01 && Math.Abs(editorOpacity - dayTimeEditor.Opacity) < .01))
            { FinishDayTimeReveal(); return; }
            dayTimeSection.Height = Math.Max(0, fullHeight - dayTimeSection.Margin.Top - dayTimeSection.Margin.Bottom);
            dayTimeReveal.Visibility = Visibility.Visible;
            dayTimeRevealClock.Restart();
            if (!animatingDayTimeReveal) { animatingDayTimeReveal = true; CompositionTarget.Rendering += AnimateDayTimeReveal; }
            AnimateDayTimeReveal(null, null!);
        }

        void AnimateDayTimeReveal(object? sender, object args)
        {
            double position = animationSettings.AnimationsEnabled ? Math.Clamp(dayTimeRevealClock.Elapsed.TotalMilliseconds / 300, 0, 1) : 1;
            double eased = position * position * (3 - 2 * position);
            dayTimeRevealHeight = dayTimeRevealStartHeight + (dayTimeRevealTargetHeight - dayTimeRevealStartHeight) * eased;
            double opacity = dayTimeRevealStartOpacity + (dayTimeRevealTargetOpacity - dayTimeRevealStartOpacity) * eased;
            dayTimeReveal.Height = dayTimeRevealHeight; dayTimeReveal.Opacity = opacity;
            dayTimeEditor.Opacity = dayTimeEditorStartOpacity + (dayTimeEditorTargetOpacity - dayTimeEditorStartOpacity) * eased;
            double timesHeight = dayTimeTimesFrom + (dayTimeTimesTo - dayTimeTimesFrom) * eased;
            dayTimeTimesReveal.Height = timesHeight;
            dayTimeTimesReveal.Opacity = dayTimeTimesOpacityFrom + ((dayTimeTimesTo > 0 ? 1 : 0) - dayTimeTimesOpacityFrom) * eased;
            dayTimeTimesClip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, dayTimeSection.ActualWidth), Math.Max(0, timesHeight));
            dayTimeTimesReveal.Clip = dayTimeTimesClip;
            dayTimeReveal.Margin = new Thickness(0, 10 * opacity, 0, 0);
            dayTimeRevealClip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, form.ActualWidth - 32), Math.Max(0, dayTimeRevealHeight));
            dayTimeReveal.Clip = dayTimeRevealClip;
            dayTimeChevron.RenderTransform = new RotateTransform { Angle = dayTimeArrowStart + (dayTimeArrowTarget - dayTimeArrowStart) * eased };
            if (position >= 1) FinishDayTimeReveal();
        }

        void FinishDayTimeReveal()
        {
            CompositionTarget.Rendering -= AnimateDayTimeReveal; animatingDayTimeReveal = false; dayTimeRevealClock.Stop();
            dayTimeReveal.Visibility = dayTimeRevealTargetOpacity > 0 ? Visibility.Visible : Visibility.Collapsed;
            dayTimeReveal.Opacity = dayTimeRevealTargetOpacity; dayTimeReveal.Height = double.NaN;
            dayTimeReveal.Margin = new Thickness(0, 10 * dayTimeRevealTargetOpacity, 0, 0); dayTimeReveal.Clip = null; dayTimeSection.Height = double.NaN;
            dayTimeTimesReveal.Visibility = dayTimeTimesTo > 0 ? Visibility.Visible : Visibility.Collapsed;
            dayTimeTimesReveal.Height = double.NaN; dayTimeTimesReveal.Clip = null;
            dayTimeTimesReveal.Opacity = dayTimeTimesTo > 0 ? 1 : 0;
            dayTimeEditor.Opacity = dayTimeEditorTargetOpacity;
            dayTimeEditor.Visibility = dayTimeEditorTargetOpacity > 0 ? Visibility.Visible : Visibility.Collapsed;
            dayTimeChevron.RenderTransform = new RotateTransform { Angle = dayTimeArrowTarget };
        }

        void LoadSchedule(string mode)
        {
            scheduleMode = mode;
            var profile = workSchedules.FirstOrDefault(p => p.Mode == mode);
            dayTimes.Clear();
            if (profile != null)
            {
                startTime = OffWorkWidget.Logic.Time(profile.Start); endTime = OffWorkWidget.Logic.Time(profile.End);
                for (int day = 0; day < 7; day++)
                {
                    var value = OffWorkWidget.Logic.DayTime(profile, day);
                    if (value != null) dayTimes.Add(new OffWorkWidget.DayWorkTime { Day = value.Day, Enabled = value.Enabled, Start = value.Start, End = value.End });
                }
            }
            dayTimeExpanded = mode != "double";
            LoadDayTime();
        }

        void SwitchScheduleMode(string mode)
        {
            if (scheduleMode == mode) return;
            RememberSchedule(); LoadSchedule(mode);
        }

        void RefreshScheduleEditor()
        {
            if (dayTimeTimes == null) return;
            startTimeDisplay.Text = FormatTime(startTime); endTimeDisplay.Text = FormatTime(endTime);
            RefreshDayTimeEditor();
        }

        Button CreateTimeButton(TextBlock label, bool isStart)
        {
            var btn = new Button
            {
                Height = 36,
                CornerRadius = new CornerRadius(8),
                Background = inputBackgroundBrush,
                BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Content = label
            };

            btn.Resources["ButtonBackgroundPointerOver"] = timeHoverBrush;
            btn.Resources["ButtonBackgroundPressed"] = timePressedBrush;
            UiTypography.Preserve(btn);

            btn.Click += (_, __) =>
            {
                ShowTimeWheel(btn, label, isStart);
            };
            return btn;
        }

        static string FormatAmountDuration(int seconds) => $"{seconds / 60:00} : {seconds % 60:00}";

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
            string normalHint = isDuration ? "显示时长 · 分:秒" : applyMinutes != null ? "提醒间隔 · 时:分" : "";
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
                input.Resources["TextControlBackgroundPointerOver"] = selectedBackground;
                input.Resources["TextControlBackgroundFocused"] = selectedBackground;
                input.Resources["TextControlBorderBrush"] = transparentBorder;
                input.Resources["TextControlBorderBrushPointerOver"] = transparentBorder;
                input.Resources["TextControlBorderBrushFocused"] = transparentBorder;
                input.Resources["TextControlBorderThemeThickness"] = new Thickness(0);
                input.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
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
                        { content.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumnSpan(content, 2); }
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
            Button? confirm = null;
            bool TrySelection(out int first, out int second)
            {
                // An empty half means the wheel still shows a value; validate
                // what the user sees instead of an incomplete "10:" string.
                first = hour; second = minute;
                string fTxt = firstInput.Text ?? "", sTxt = secondInput.Text ?? "";
                if (fTxt.Length > 0 && !TryComponent(fTxt, hourCount - 1, out first)) return false;
                if (sTxt.Length > 0 && !TryComponent(sTxt, 59, out second)) return false;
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
                wheelHint.Text = confirm.IsEnabled ? normalHint : isDuration ? "请输入分和秒，范围0至1440:00" : applyMinutes != null ? "请输入小时和分钟，范围00:01至12:00" : "请输入小时和分钟，范围00:00至23:59";
                wheelHint.Visibility = wheelHint.Text.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            }
            Action stopSingleDigitCommit = () => { };
            void UseWheels()
            {
                stopSingleDigitCommit();
                usingInput = false; editedInput = false; hideEditors();
                SyncInputFromWheels(); UpdateTimeSelection();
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
                hour = value; SyncInputFromWheels(); UpdateTimeSelection();
            }, isDuration ? "分钟" : "小时", !isDuration && applyMinutes == null, wheelRowHeight, compact ? 3 : 5);
            var minutes = CreateTimeWheel(60, minute, foreground, value =>
            {
                usingInput = false;
                minute = value; SyncInputFromWheels(); UpdateTimeSelection();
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
                UseWheels();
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
            void ConnectInput(TextBox input, Action<int> stepAction)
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
                    int delta = args.GetCurrentPoint(input).Properties.MouseWheelDelta;
                    if (delta == 0) return;
                    StepWheel(stepAction, delta > 0 ? -1 : 1);
                    args.Handled = true;
                }), true);
                input.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler((_, args) =>
                {
                    int step = args.Key == Windows.System.VirtualKey.Up ? -1 : args.Key == Windows.System.VirtualKey.Down ? 1 : 0;
                    if (step == 0) return;
                    StepWheel(stepAction, step); args.Handled = true;
                }), true);
            }
            ConnectInput(firstInput, hours.Step); ConnectInput(secondInput, minutes.Step);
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
            var cancel = new Button { Content = "取消", MinHeight = 32, Padding = new Thickness(8, 4, 8, 4), FontSize = compact ? 13 : 14, VerticalContentAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(8), Background = footerActionBrush, Foreground = inkBrush, BorderThickness = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch };
            cancel.Resources["ButtonBackgroundPointerOver"] = timeHoverBrush;
            cancel.Resources["ButtonBackgroundPressed"] = timePressedBrush;
            cancel.Resources["ButtonForegroundPointerOver"] = inkBrush;
            cancel.Resources["ButtonForegroundPressed"] = inkBrush;
            confirm = new Button { Content = "确定", MinHeight = 32, Padding = new Thickness(8, 4, 8, 4), FontSize = compact ? 13 : 14, VerticalContentAlignment = VerticalAlignment.Center, CornerRadius = new CornerRadius(8), Background = accentBlue, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), BorderThickness = new Thickness(0), HorizontalAlignment = HorizontalAlignment.Stretch };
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
            flyout.ShowAt(anchor);
        }

        const double TimeWheelSelectedScale = 1.22;
        static double TimeWheelFontSize(bool compact) => compact ? 20 : 23;

        (Grid Host, Action<int, bool> ScrollTo, Action<int> Step, Func<int> CurrentValue, Action Stop) CreateTimeWheel(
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
                    labels[i].Opacity = .2;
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
                if (position < count * 0.5) { position += count; goal += count; }
                else if (position >= count * (repeats - 0.5)) { position -= count; goal -= count; }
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
                    Opacity = .2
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

            host.PointerWheelChanged += (_, args) =>
            {
                var props = args.GetCurrentPoint(host).Properties;
                if (props.IsHorizontalMouseWheel || props.MouseWheelDelta == 0) return;
                wheelDelta += props.MouseWheelDelta;
                int steps = wheelDelta / 120;
                wheelDelta %= 120;
                if (steps != 0) StepBy(-steps);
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
                host.ReleasePointerCapture(args.Pointer);
                if (movedDuringDrag)
                {
                    velocity = Math.Clamp(dragVelocity, -18, 18);
                    double projected = position + velocity * 0.08;
                    goal = Math.Clamp(Math.Round(projected), 0, repeats > 1 ? totalRows - 1 : count - 1);
                    StartSpring();
                }
            }
            host.PointerReleased += (_, args) => EndDrag(args);
            host.PointerCanceled += (_, args) => EndDrag(args);
            host.Unloaded += (_, __) => StopSpring();

            RenderPosition(false);
            int ReadCurrent() => (((int)Math.Round(springing ? goal : position)) % count + count) % count;
            return (host, ScrollToValue, StepBy, ReadCurrent, StopSpring);
        }

        static string FormatTime(TimeSpan t) => $"{t.Hours:00} : {t.Minutes:00}";

        void BuildAccordionGroup()
        {
            var stack = new StackPanel();
            var restExtras = BuildRestContent();
            var headers = new[] {
                CreateAccordionHeader("薪资与隐私", out incomeChevron, () => ToggleAccordion(1), 0),
                CreateAccordionHeader("工作与休息", out restChevron, () => ToggleAccordion(2), 1),
                CreateAccordionHeader("健康提醒", out careChevron, () => ToggleAccordion(3), 2) };
            if (headers[2] is Button careHeaderBtn)
            {
                careHeaderBtn.Padding = new Thickness(0, 4, 0, 4);
                careHeaderBtn.Margin = new Thickness(0);
            }
            incomeContent = new Border { Child = new Border { Child = BuildIncomeContent(), Padding = new Thickness(16, 4, 16, 18) }, Visibility = Visibility.Collapsed };
            careContent = new Border { Child = new Border { Child = BuildCareContent(), Padding = new Thickness(0, 6, 0, 4) }, Visibility = Visibility.Collapsed };
            var careBody = new StackPanel(); careBody.Children.Add(headers[2]); careBody.Children.Add(careContent);
            accordionCards[2] = new Border { Child = careBody };

            var workAndRest = new StackPanel { Spacing = 14 };
            workAndRest.Children.Add(restPlanContent);
            workAndRest.Children.Add(workingHoursContent);
            workAndRest.Children.Add(new Border { Height = 1, Background = dividerBrush });
            workAndRest.Children.Add(accordionCards[2]);
            workAndRest.Children.Add(new Border { Height = 1, Background = dividerBrush });
            workAndRest.Children.Add(restExtras);
            restContent = new Border { Child = new Border { Child = workAndRest, Padding = new Thickness(16, 4, 16, 18) }, Visibility = Visibility.Collapsed };

            var wishCard = BuildWishCard();
            wishCard.Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            wishCard.BorderThickness = new Thickness(0);
            wishCard.CornerRadius = new CornerRadius(0);
            wishCard.Margin = new Thickness(0);
            wishGroupRow = wishCard;

            var workBody = new StackPanel(); workBody.Children.Add(headers[1]); workBody.Children.Add(restContent);
            accordionCards[1] = new Border { Child = workBody };
            var workCard = CreateCardBorder(new Thickness(0));
            workCard.Child = accordionCards[1];

            var incomeBody = new StackPanel(); incomeBody.Children.Add(headers[0]); incomeBody.Children.Add(incomeContent);
            accordionCards[0] = new Border { Child = incomeBody };
            var salaryCard = CreateCardBorder(new Thickness(0));
            salaryCard.Child = accordionCards[0];
            accordionProgress[1] = accordionStart[1] = accordionTarget[1] = 1;
            restContent.Visibility = Visibility.Visible;
            restChevron.RenderTransform = new RotateTransform { Angle = 90 };
            UpdateAccordionChrome();
            TextBlock SectionCaption(string text, bool first = false) => new TextBlock
            {
                Text = text, FontSize = 11.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                CharacterSpacing = 25, Foreground = subInkBrush,
                Margin = new Thickness(8, first ? 2 : 12, 0, 5)
            };
            welcomeHintDismissed = current.WelcomeHintDismissedVersion >= 2;
            if (!welcomeHintDismissed)
            {
                var tipBody = new StackPanel { Spacing = 5 };
                var tipHeader = new Grid();
                tipHeader.ColumnDefinitions.Add(new ColumnDefinition());
                tipHeader.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                tipHeader.Children.Add(new TextBlock { Text = "快速上手", FontSize = 13.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center });
                var dismissBtn = new Button
                {
                    Content = "知道了", Height = 24, MinWidth = 0, Padding = new Thickness(10, 0, 10, 0),
                    CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(0),
                    Background = inputBackgroundBrush, Foreground = subInkBrush, FontSize = 11.5
                };
                Grid.SetColumn(dismissBtn, 1); tipHeader.Children.Add(dismissBtn);
                tipBody.Children.Add(tipHeader);
                foreach (string line in new[]
                {
                    "· 双击挂件打开设置，右键可切防窥或穿透",
                    "· 按 Ctrl + Shift + H 一键切换防窥时钟",
                    "· 攒金币可在「金币商城」解锁 20 套特效"
                })
                    tipBody.Children.Add(new TextBlock
                    {
                        Text = line, FontSize = 11.5, Foreground = subInkBrush,
                        TextWrapping = TextWrapping.NoWrap, TextTrimming = TextTrimming.CharacterEllipsis
                    });
                var tipTransform = new CompositeTransform();
                var tipCard = new Border
                {
                    CornerRadius = new CornerRadius(14),
                    Padding = new Thickness(14, 10, 14, 10),
                    Margin = new Thickness(0, 0, 0, 6),
                    Background = updateHeaderBgBrush,
                    BorderBrush = updateHeaderHoverBrush,
                    BorderThickness = new Thickness(1),
                    RenderTransformOrigin = new Windows.Foundation.Point(0.5, 0.3),
                    RenderTransform = tipTransform,
                    Child = tipBody
                };
                var tipClip = new RectangleGeometry();
                var tipHost = new Border
                {
                    Child = tipCard,
                    VerticalAlignment = VerticalAlignment.Top,
                    Clip = tipClip
                };
                tipHost.SizeChanged += (_, __) =>
                {
                    if (double.IsNaN(tipHost.Height))
                        tipClip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, tipHost.ActualWidth), Math.Max(1, tipHost.ActualHeight));
                };
                var dismissClock = new Stopwatch();
                bool dismissingTip = false;
                double dismissStartH = 0;
                var bounceTargets = new List<(UIElement Element, TranslateTransform Transform)>();
                EventHandler<object>? dismissTick = null;
                void FinishDismissTip()
                {
                    if (dismissTick != null) CompositionTarget.Rendering -= dismissTick;
                    dismissClock.Stop();
                    dismissingTip = false;
                    tipHost.Visibility = Visibility.Collapsed;
                    foreach (var item in bounceTargets) item.Element.RenderTransform = null;
                    bounceTargets.Clear();
                }
                dismissTick = (_, __) =>
                {
                    if (windowClosed || !dismissingTip) { FinishDismissTip(); return; }
                    double ms = dismissClock.Elapsed.TotalMilliseconds;
                    // Phase 1 (0..200ms): smooth shrink & fade of the tip card
                    double p1 = Math.Clamp(ms / 200.0, 0, 1);
                    double e1 = p1 * p1 * (3 - 2 * p1);
                    tipTransform.ScaleX = 1.0 - 0.07 * e1;
                    tipTransform.ScaleY = 1.0 - 0.14 * e1;
                    tipTransform.TranslateY = -6.0 * e1;
                    tipCard.Opacity = 1.0 - e1;

                    // Phase 2 (30..270ms): smooth height collapse pulling lower cards up
                    double p2 = Math.Clamp((ms - 30.0) / 240.0, 0, 1);
                    double e2 = 1.0 - Math.Pow(1.0 - p2, 3);
                    double curH = Math.Max(0, dismissStartH * (1.0 - e2));
                    tipHost.Height = curH;
                    tipClip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, tipHost.ActualWidth), curH);

                    // Phase 3 (150..470ms): tactile Q-bounce spring overshoot on cards below
                    double u = Math.Clamp((ms - 150.0) / 320.0, 0, 1);
                    double bounceY = u > 0 && u < 1 ? -9.0 * Math.Exp(-4.6 * u) * Math.Sin(u * Math.PI * 1.9) : 0;
                    foreach (var item in bounceTargets) item.Transform.Y = bounceY;

                    if (ms >= 470.0) FinishDismissTip();
                };
                Closed += (_, __) => FinishDismissTip();
                dismissBtn.Click += (_, __) =>
                {
                    if (dismissingTip) return;
                    welcomeHintDismissed = true;
                    current.WelcomeHintDismissed = true;
                    current.WelcomeHintDismissedVersion = 2;
                    onDismissWelcomeHint?.Invoke();
                    dismissBtn.IsEnabled = false;
                    if (!animationSettings.AnimationsEnabled || tipHost.ActualHeight <= 1)
                    {
                        tipHost.Visibility = Visibility.Collapsed;
                        return;
                    }
                    dismissStartH = tipHost.ActualHeight;
                    tipHost.Height = dismissStartH;
                    bounceTargets.Clear();
                    int idx = form.Children.IndexOf(tipHost);
                    if (idx >= 0)
                    {
                        for (int k = idx + 1; k < form.Children.Count; k++)
                        {
                            var child = form.Children[k];
                            var tr = new TranslateTransform();
                            child.RenderTransform = tr;
                            bounceTargets.Add((child, tr));
                        }
                    }
                    dismissingTip = true;
                    dismissClock.Restart();
                    CompositionTarget.Rendering += dismissTick;
                };
                form.Children.Add(tipHost);
            }
            form.Children.Add(SectionCaption("作息", first: welcomeHintDismissed));
            form.Children.Add(workCard);
            form.Children.Add(SectionCaption("薪资"));
            form.Children.Add(salaryCard);
        }
        readonly ShopEffectOption[] effects =
        {
            new(0, "默认", "preview-none.svg"), new(1, "星图连线", "preview-star.svg"),
            new(2, "星轨光环", "preview-orbit.svg"), new(3, "雪花飘落", "snow-crystal.png"),
            new(5, "落叶飘飘", "maple-red.png"), new(7, "樱花飞舞", "sakura-pink.png"),
            new(8, "萤火微光", "firefly-lime.png"), new(9, "极光流光", "aurora-wave.png"),
            new(10, "细雨微澜", "rain-drop.png"), new(11, "流星划夜", "preview-meteor-streak.png"),
            new(12, "流沙星河", "preview-stardust-river.svg"), new(13, "炽岩陨环", "preview-magma-ring.svg"),
            new(14, "鎏金碎箔", "gold-flake.png"), new(15, "赛博数雨", "preview-matrix.svg"),
            new(16, "游鱼水纹", "fish-koi-0.png"),
            new(17, "锦簇烟火", "preview-firework.svg"),
            new(19, "引力旋涡", "preview-vortex.svg"), new(20, "蝶舞花影", "butterfly.png"),
            new(21, "纸鹤乘风", "origami.png"), new(22, "棱镜光斑", "preview-prism.svg"),
            new(23, "工笔锦鲤", "preview-fish3d.svg"),
            new(24, "霓虹声浪", "preview-music-wave.svg"),
            new(25, "蔚蓝地球", "preview-earth3d.svg"),
            new(26, "静谧月球", "preview-moon3d.svg")
        };

        FrameworkElement BuildEffectShop()
        {
            var details = new StackPanel { Spacing = 6 };
            var coinJarRow = new Grid { Margin = new Thickness(0, 0, 0, 6) };
            coinJarRow.ColumnDefinitions.Add(new ColumnDefinition());
            coinJarRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var coinJarLabels = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            coinJarLabels.Children.Add(new TextBlock { Text = "显示金币罐", FontSize = 13, Foreground = inkBrush });
            coinJarStealthHint = new TextBlock { Text = "防窥模式下暂隐", FontSize = 11, Foreground = subInkBrush, Visibility = Visibility.Collapsed };
            coinJarLabels.Children.Add(coinJarStealthHint);
            coinJarRow.Children.Add(coinJarLabels);
            showCoinJar = CreateGreenSwitch(current.ShowCoinJar);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(showCoinJar, "显示金币罐");
            Grid.SetColumn(showCoinJar, 1); coinJarRow.Children.Add(showCoinJar);
            details.Children.Add(coinJarRow);

            var balance = new TextBlock { FontSize = 12, Foreground = subInkBrush };
            var activeLabel = new TextBlock { FontSize = 12, Foreground = subInkBrush, HorizontalAlignment = HorizontalAlignment.Right };
            var notice = new TextBlock { FontSize = 12, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            void SetNotice(string message)
            {
                notice.Text = message;
                notice.Visibility = message.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
            }
            var parameterPanel = new StackPanel { Spacing = 0 };
            Action? resetCurrentEffect = null;
            var resetPillContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            resetPillContent.Children.Add(new FontIcon
            {
                Glyph = "\uE72C", FontSize = 10.5,
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
                Foreground = subInkBrush, VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
            });
            resetPillContent.Children.Add(new TextBlock
            {
                Text = "恢复默认", FontSize = 11.5, Foreground = subInkBrush,
                VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
            });
            var resetPill = new Button
            {
                Content = resetPillContent, Height = 24, MinWidth = 0, Padding = new Thickness(9, 0, 10, 0),
                CornerRadius = new CornerRadius(12), BorderThickness = new Thickness(0),
                Background = inputBackgroundBrush, VerticalAlignment = VerticalAlignment.Center
            };
            resetPill.Resources["ButtonBackgroundPointerOver"] = timeHoverBrush;
            resetPill.Resources["ButtonBackgroundPressed"] = timePressedBrush;
            resetPill.Click += (_, __) => { PopSpringElement(resetPill); resetCurrentEffect?.Invoke(); };
            var parameterSection = CreateOptionsSection("实时参数微调", parameterPanel, null, null, resetPill);
            var parameterBody = new Border { Child = parameterSection, Padding = new Thickness(0, 0, 0, 6), VerticalAlignment = VerticalAlignment.Top };
            var parameterHost = new Grid { Height = 0, Opacity = 0 };
            parameterHost.Children.Add(parameterBody);
            var parameterClip = new RectangleGeometry();
            var revealClock = new Stopwatch();
            bool? showParameters = null;
            double revealHeight = 0, velocity = 0, fullHeight = 0;
            void FinishParameterMotion()
            {
                CompositionTarget.Rendering -= MoveParameters;
                revealClock.Reset();
                velocity = 0;
                bool visible = showParameters == true;
                parameterHost.Height = visible ? double.NaN : 0;
                parameterHost.Opacity = visible ? 1 : 0;
                parameterBody.Visibility = visible ? Visibility.Visible : Visibility.Collapsed;
                parameterHost.Clip = null;
            }
            void MoveParameters(object? sender, object args)
            {
                double dt = revealClock.Elapsed.TotalSeconds;
                revealClock.Restart();
                double target = showParameters == true ? fullHeight : 0;
                // Exact critically damped spring step, including velocity when the target reverses.
                const double rate = 23;
                double offset = revealHeight - target, slope = velocity + rate * offset;
                double decay = Math.Exp(-rate * dt);
                revealHeight = target + (offset + slope * dt) * decay;
                velocity = (velocity - rate * slope * dt) * decay;
                parameterHost.Height = Math.Max(0, revealHeight);
                parameterHost.Opacity = Math.Clamp(revealHeight / Math.Max(1, fullHeight), 0, 1);
                parameterClip.Rect = new Windows.Foundation.Rect(0, 0, parameterHost.ActualWidth, parameterHost.Height);
                parameterHost.Clip = parameterClip;
                if (!animationSettings.AnimationsEnabled || (Math.Abs(offset) < .15 && Math.Abs(velocity) < 3))
                    FinishParameterMotion();
            }
            void ShowParameters(bool visible)
            {
                if (showParameters == visible)
                {
                    if (visible && revealClock.IsRunning && parameterHost.ActualWidth > 0)
                    {
                        parameterBody.Measure(new Windows.Foundation.Size(parameterHost.ActualWidth, double.PositiveInfinity));
                        fullHeight = parameterBody.DesiredSize.Height;
                    }
                    return;
                }
                bool animate = showParameters.HasValue && parameterHost.ActualWidth > 0 && animationSettings.AnimationsEnabled;
                showParameters = visible;
                parameterHost.IsHitTestVisible = visible;
                if (!animate) { FinishParameterMotion(); return; }
                if (!revealClock.IsRunning) revealHeight = parameterHost.ActualHeight;
                parameterBody.Visibility = Visibility.Visible;
                parameterBody.Measure(new Windows.Foundation.Size(parameterHost.ActualWidth, double.PositiveInfinity));
                fullHeight = parameterBody.DesiredSize.Height;
                parameterHost.Height = revealHeight;
                if (!revealClock.IsRunning)
                {
                    revealClock.Start();
                    CompositionTarget.Rendering += MoveParameters;
                }
            }
            Closed += (_, __) => { CompositionTarget.Rendering -= MoveParameters; revealClock.Reset(); };
            int displayedEffect = -1;
            Action? syncKoiGrowthRow = null;
            void RefreshParameters(int effect)
            {
                if (effect == displayedEffect) return;
                displayedEffect = effect;
                syncKoiGrowthRow = null;
                parameterPanel.Children.Clear();
                if (effect == 0 || !privacy.EffectUnlocked(effect)) return;
                var value = privacy.GetEffectParameters(effect);
                var paramStack = new StackPanel { Spacing = 0 };
                var trackInactive = new SolidColorBrush(Windows.UI.Color.FromArgb(46, 128, 128, 136));
                var thumbWhite = new SolidColorBrush(Microsoft.UI.Colors.White);
                int rowCount = 0;
                void AddSlider(string label, double min, double max, double step, double initial, Func<double, string> format,
                    Func<OffWorkWidget.EffectParameters, double, OffWorkWidget.EffectParameters> update)
                {
                    if (rowCount++ > 0)
                        paramStack.Children.Add(new Border { Height = 1, Background = dividerBrush, Opacity = 0.55, IsHitTestVisible = false });
                    var row = new Grid { Height = 36 };
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(48) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(56) });
                    row.Children.Add(new TextBlock
                    {
                        Text = label, Foreground = subInkBrush, FontSize = 12,
                        VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
                    });
                    var slider = new Slider
                    {
                        Minimum = min, Maximum = max, StepFrequency = step, SmallChange = step,
                        Value = initial, IsThumbToolTipEnabled = false,
                        VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0)
                    };
                    slider.Resources["SliderTrackValueFill"] = accentBlue;
                    slider.Resources["SliderTrackValueFillPointerOver"] = accentBlue;
                    slider.Resources["SliderTrackValueFillPressed"] = accentBlue;
                    slider.Resources["SliderTrackFill"] = trackInactive;
                    slider.Resources["SliderTrackFillPointerOver"] = trackInactive;
                    slider.Resources["SliderTrackFillPressed"] = trackInactive;
                    slider.Resources["SliderThumbBackground"] = thumbWhite;
                    slider.Resources["SliderThumbBackgroundPointerOver"] = thumbWhite;
                    slider.Resources["SliderThumbBackgroundPressed"] = thumbWhite;
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(slider, label);
                    Grid.SetColumn(slider, 1);
                    row.Children.Add(slider);
                    var transparentReadout = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                    var readout = new TextBox
                    {
                        Text = format(initial), Foreground = inkBrush, FontSize = 12,
                        FontFamily = AppTypography.Numeric, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        TextAlignment = TextAlignment.Right, HorizontalAlignment = HorizontalAlignment.Stretch,
                        VerticalAlignment = VerticalAlignment.Center, Height = 26, MinHeight = 0, MinWidth = 0,
                        Padding = new Thickness(5, 2, 5, 2), CornerRadius = new CornerRadius(7),
                        BorderThickness = new Thickness(0), Background = transparentReadout,
                        IsSpellCheckEnabled = false, IsTextScaleFactorEnabled = false, UseSystemFocusVisuals = false
                    };
                    readout.Resources["TextControlBackground"] = transparentReadout;
                    readout.Resources["TextControlBackgroundPointerOver"] = timeHoverBrush;
                    readout.Resources["TextControlBackgroundFocused"] = selectionBackgroundBrush;
                    readout.Resources["TextControlBorderBrush"] = transparentReadout;
                    readout.Resources["TextControlBorderBrushPointerOver"] = transparentReadout;
                    readout.Resources["TextControlBorderBrushFocused"] = accentBlue;
                    readout.Resources["TextControlBorderThemeThickness"] = new Thickness(0);
                    readout.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(1.25);
                    readout.Loaded += (_, __) => HideTextBoxClearButton(readout);
                    readout.Resources["TextControlForeground"] = inkBrush;
                    readout.Resources["TextControlForegroundPointerOver"] = inkBrush;
                    readout.Resources["TextControlForegroundFocused"] = inkBrush;
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(readout, label + "数值");
                    bool editingReadout = false;
                    double currentVal = initial;
                    void CommitReadout()
                    {
                        editingReadout = false;
                        string raw = (readout.Text ?? "").Trim().Replace("×", "").Replace("x", "").Replace("X", "").Replace("%", "").Replace("无风", "0");
                        bool leftDir = raw.Contains("左");
                        raw = raw.Replace("左", "").Replace("右", "").Trim();
                        if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
                        {
                            if (leftDir && parsed > 0) parsed = -parsed;
                            double clamped = Math.Clamp(parsed, min, max);
                            double snapped = Math.Round(Math.Round(clamped / step) * step, 1);
                            currentVal = snapped;
                            slider.Value = snapped;
                            readout.Text = format(snapped);
                        }
                        else
                        {
                            readout.Text = format(currentVal);
                        }
                    }
                    readout.GotFocus += (_, __) =>
                    {
                        editingReadout = true;
                        readout.Text = step >= 1
                            ? Math.Round(currentVal).ToString("0", CultureInfo.InvariantCulture)
                            : currentVal.ToString("0.0", CultureInfo.InvariantCulture);
                        readout.SelectAll();
                    };
                    readout.LostFocus += (_, __) => CommitReadout();
                    readout.KeyDown += (_, e) =>
                    {
                        if (e.Key == Windows.System.VirtualKey.Enter)
                        {
                            CommitReadout();
                            slider.Focus(FocusState.Programmatic);
                            e.Handled = true;
                        }
                        else if (e.Key == Windows.System.VirtualKey.Escape)
                        {
                            editingReadout = false;
                            readout.Text = format(currentVal);
                            slider.Focus(FocusState.Programmatic);
                            e.Handled = true;
                        }
                    };
                    Grid.SetColumn(readout, 2);
                    row.Children.Add(readout);
                    paramStack.Children.Add(row);
                    slider.ValueChanged += (_, args) =>
                    {
                        if (displayedEffect != effect) return;
                        double next = Math.Round(args.NewValue, 1);
                        currentVal = next;
                        var changed = update(value, next);
                        if (value == changed)
                        {
                            if (!editingReadout) readout.Text = format(next);
                            return;
                        }
                        try
                        {
                            privacy.SetEffectParameters(effect, changed);
                            value = changed;
                            if (!editingReadout) readout.Text = format(next);
                        }
                        catch (IOException)
                        {
                            SetNotice("保存失败，请稍后重试。");
                            currentVal = args.OldValue;
                            slider.Value = args.OldValue;
                            if (!editingReadout) readout.Text = format(args.OldValue);
                        }
                    };
                }
                if (effect == 25)
                {
                    rowCount++;
                    var qRow = new Grid { Height = 38 };
                    qRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
                    qRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    qRow.Children.Add(new TextBlock
                    {
                        Text = "贴图画质", Foreground = subInkBrush, FontSize = 12,
                        VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
                    });
                    var capsule = new Border
                    {
                        Height = 26, CornerRadius = new CornerRadius(13), Padding = new Thickness(2),
                        Background = inputBackgroundBrush, HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    var segGrid = new Grid { ColumnSpacing = 2 };
                    segGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    segGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var transparentBg = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                    var whiteFg = new SolidColorBrush(Microsoft.UI.Colors.White);
                    Button MakeQualityBtn(string text)
                    {
                        var btn = new Button
                        {
                            Content = text, Height = 22, MinHeight = 0, MinWidth = 64,
                            Padding = new Thickness(10, 0, 10, 0), CornerRadius = new CornerRadius(11),
                            BorderThickness = new Thickness(0), FontSize = 11.5,
                            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        btn.Resources["ButtonBackgroundPointerOver"] = timeHoverBrush;
                        btn.Resources["ButtonBackgroundPressed"] = timePressedBrush;
                        return btn;
                    }
                    var btn2k = MakeQualityBtn("2K 标准");
                    var btn4k = MakeQualityBtn("4K 超清");
                    Grid.SetColumn(btn2k, 0);
                    Grid.SetColumn(btn4k, 1);
                    segGrid.Children.Add(btn2k);
                    segGrid.Children.Add(btn4k);
                    capsule.Child = segGrid;
                    Grid.SetColumn(capsule, 1);
                    qRow.Children.Add(capsule);
                    paramStack.Children.Add(qRow);

                    void SyncQualityCapsule(int q)
                    {
                        bool is4k = q == 1;
                        btn2k.Background = is4k ? transparentBg : accentBlue;
                        btn2k.Foreground = is4k ? subInkBrush : whiteFg;
                        btn2k.Resources["ButtonBackgroundPointerOver"] = is4k ? timeHoverBrush : accentBlue;
                        btn2k.Resources["ButtonBackgroundPressed"] = is4k ? timePressedBrush : accentBlue;
                        btn2k.Resources["ButtonForegroundPointerOver"] = is4k ? inkBrush : whiteFg;
                        btn2k.Resources["ButtonForegroundPressed"] = is4k ? inkBrush : whiteFg;

                        btn4k.Background = is4k ? accentBlue : transparentBg;
                        btn4k.Foreground = is4k ? whiteFg : subInkBrush;
                        btn4k.Resources["ButtonBackgroundPointerOver"] = is4k ? accentBlue : timeHoverBrush;
                        btn4k.Resources["ButtonBackgroundPressed"] = is4k ? accentBlue : timePressedBrush;
                        btn4k.Resources["ButtonForegroundPointerOver"] = is4k ? whiteFg : inkBrush;
                        btn4k.Resources["ButtonForegroundPressed"] = is4k ? whiteFg : inkBrush;
                    }
                    SyncQualityCapsule(privacy.EarthTextureQuality);
                    btn2k.Click += (_, __) =>
                    {
                        PopSpringElement(btn2k);
                        try { privacy.SetEarthTextureQuality(0); SyncQualityCapsule(0); }
                        catch (IOException) { SetNotice("保存失败，请稍后重试。"); }
                    };
                    btn4k.Click += (_, __) =>
                    {
                        PopSpringElement(btn4k);
                        try { privacy.SetEarthTextureQuality(1); SyncQualityCapsule(1); }
                        catch (IOException) { SetNotice("保存失败，请稍后重试。"); }
                    };

                    if (rowCount++ > 0)
                        paramStack.Children.Add(new Border { Height = 1, Background = dividerBrush, Opacity = 0.55, IsHitTestVisible = false });
                    var solarRow = new Grid { Height = 38 };
                    solarRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
                    solarRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    solarRow.Children.Add(new TextBlock
                    {
                        Text = "昼夜模式", Foreground = subInkBrush, FontSize = 12,
                        VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
                    });
                    var solarCapsule = new Border
                    {
                        Height = 26, CornerRadius = new CornerRadius(13), Padding = new Thickness(2),
                        Background = inputBackgroundBrush, HorizontalAlignment = HorizontalAlignment.Right,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    var solarGrid = new Grid { ColumnSpacing = 2 };
                    solarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    solarGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var btnClassic = MakeQualityBtn("经典自转");
                    var btnRealSolar = MakeQualityBtn("实时太阳");
                    Grid.SetColumn(btnClassic, 0);
                    Grid.SetColumn(btnRealSolar, 1);
                    solarGrid.Children.Add(btnClassic);
                    solarGrid.Children.Add(btnRealSolar);
                    solarCapsule.Child = solarGrid;
                    Grid.SetColumn(solarCapsule, 1);
                    solarRow.Children.Add(solarCapsule);
                    paramStack.Children.Add(solarRow);

                    void SyncSolarCapsule(bool realSolar)
                    {
                        btnClassic.Background = realSolar ? transparentBg : accentBlue;
                        btnClassic.Foreground = realSolar ? subInkBrush : whiteFg;
                        btnClassic.Resources["ButtonBackgroundPointerOver"] = realSolar ? timeHoverBrush : accentBlue;
                        btnClassic.Resources["ButtonBackgroundPressed"] = realSolar ? timePressedBrush : accentBlue;
                        btnClassic.Resources["ButtonForegroundPointerOver"] = realSolar ? inkBrush : whiteFg;
                        btnClassic.Resources["ButtonForegroundPressed"] = realSolar ? inkBrush : whiteFg;

                        btnRealSolar.Background = realSolar ? accentBlue : transparentBg;
                        btnRealSolar.Foreground = realSolar ? whiteFg : subInkBrush;
                        btnRealSolar.Resources["ButtonBackgroundPointerOver"] = realSolar ? accentBlue : timeHoverBrush;
                        btnRealSolar.Resources["ButtonBackgroundPressed"] = realSolar ? accentBlue : timePressedBrush;
                        btnRealSolar.Resources["ButtonForegroundPointerOver"] = realSolar ? whiteFg : inkBrush;
                        btnRealSolar.Resources["ButtonForegroundPressed"] = realSolar ? whiteFg : inkBrush;
                    }
                    SyncSolarCapsule(privacy.EarthRealSolarSync);
                    btnClassic.Click += (_, __) =>
                    {
                        PopSpringElement(btnClassic);
                        try { privacy.SetEarthRealSolarSync(false); SyncSolarCapsule(false); }
                        catch (IOException) { SetNotice("保存失败，请稍后重试。"); }
                    };
                    btnRealSolar.Click += (_, __) =>
                    {
                        PopSpringElement(btnRealSolar);
                        try { privacy.SetEarthRealSolarSync(true); SyncSolarCapsule(true); }
                        catch (IOException) { SetNotice("保存失败，请稍后重试。"); }
                    };
                }
                if (effect is not (9 or 25 or 26) && !(effect == 23 && privacy.Koi3DBreedingEnabled))
                {
                    var (minCount, maxCount) = OffWorkWidget.EffectParameters.GetCountRange(effect);
                    AddSlider("数量", minCount, maxCount, 1, Math.Clamp(value.Count, minCount, maxCount), v => v.ToString("0", CultureInfo.InvariantCulture), (p, n) => p with { Count = (int)n });
                }
                AddSlider("速度", .3, 2.2, .1, value.Speed, v => v.ToString("0.0", CultureInfo.InvariantCulture) + "×", (p, n) => p with { Speed = n });
                if (effect == 23)
                {
                    if (rowCount++ > 0)
                        paramStack.Children.Add(new Border { Height = 1, Background = dividerBrush, Opacity = 0.55, IsHitTestVisible = false });
                    var breedRow = new Grid { Height = 36 };
                    breedRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
                    breedRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    breedRow.Children.Add(new TextBlock
                    {
                        Text = "繁殖模式", Foreground = subInkBrush, FontSize = 12,
                        VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
                    });
                    var breedCapsule = new Border
                    {
                        CornerRadius = new CornerRadius(9), Padding = new Thickness(2),
                        Background = trackInactive, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
                    };
                    var breedGrid = new Grid { ColumnSpacing = 2 };
                    breedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    breedGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                    var transparentBg = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                    var whiteFg = new SolidColorBrush(Microsoft.UI.Colors.White);
                    Button MakeBreedSeg(string label) => new Button
                    {
                        Content = label, FontSize = 11, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        Padding = new Thickness(9, 3, 9, 3), MinHeight = 24, MinWidth = 0,
                        CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(0),
                        Background = transparentBg, Foreground = subInkBrush
                    };
                    var btnSingle = MakeBreedSeg("单鱼养成");
                    var btnBreed = MakeBreedSeg("繁殖模式");
                    Grid.SetColumn(btnSingle, 0);
                    Grid.SetColumn(btnBreed, 1);
                    breedGrid.Children.Add(btnSingle);
                    breedGrid.Children.Add(btnBreed);
                    breedCapsule.Child = breedGrid;
                    Grid.SetColumn(breedCapsule, 1);
                    breedRow.Children.Add(breedCapsule);
                    paramStack.Children.Add(breedRow);

                    paramStack.Children.Add(new Border { Height = 1, Background = dividerBrush, Opacity = 0.55, IsHitTestVisible = false });
                    var growthRow = new Grid { Height = 36 };
                    growthRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
                    growthRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    growthRow.Children.Add(new TextBlock
                    {
                        Text = "成长进度", Foreground = subInkBrush, FontSize = 12,
                        VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
                    });
                    var growthInfo = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
                    var growthValueText = new TextBlock
                    {
                        Foreground = inkBrush, FontSize = 12,
                        FontFamily = AppTypography.Numeric, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
                    };
                    var growthTagText = new TextBlock
                    {
                        FontSize = 10.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                        IsTextScaleFactorEnabled = false
                    };
                    var growthTagBorder = new Border
                    {
                        CornerRadius = new CornerRadius(9), Padding = new Thickness(7, 2, 7, 2),
                        Child = growthTagText
                    };
                    var breedEventText = new TextBlock
                    {
                        Foreground = subInkBrush, FontSize = 11, Margin = new Thickness(0, 0, 0, 6),
                        HorizontalAlignment = HorizontalAlignment.Right, IsTextScaleFactorEnabled = false,
                        Visibility = Visibility.Collapsed
                    };
                    void SyncBreedCapsule(bool breeding)
                    {
                        btnSingle.Background = breeding ? transparentBg : accentBlue;
                        btnSingle.Foreground = breeding ? subInkBrush : whiteFg;
                        btnSingle.Resources["ButtonBackgroundPointerOver"] = breeding ? timeHoverBrush : accentBlue;
                        btnSingle.Resources["ButtonBackgroundPressed"] = breeding ? timePressedBrush : accentBlue;
                        btnSingle.Resources["ButtonForegroundPointerOver"] = breeding ? inkBrush : whiteFg;
                        btnSingle.Resources["ButtonForegroundPressed"] = breeding ? inkBrush : whiteFg;

                        btnBreed.Background = breeding ? accentBlue : transparentBg;
                        btnBreed.Foreground = breeding ? whiteFg : subInkBrush;
                        btnBreed.Resources["ButtonBackgroundPointerOver"] = breeding ? accentBlue : timeHoverBrush;
                        btnBreed.Resources["ButtonBackgroundPressed"] = breeding ? accentBlue : timePressedBrush;
                        btnBreed.Resources["ButtonForegroundPointerOver"] = breeding ? whiteFg : inkBrush;
                        btnBreed.Resources["ButtonForegroundPressed"] = breeding ? whiteFg : inkBrush;
                    }
                    var variantRow = new Grid { Height = 36 };
                    variantRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(60) });
                    variantRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                    variantRow.Children.Add(new TextBlock
                    {
                        Text = "锦鲤花色", Foreground = subInkBrush, FontSize = 12,
                        VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
                    });
                    var variantCapsule = new Border
                    {
                        CornerRadius = new CornerRadius(9), Padding = new Thickness(3, 2, 3, 2),
                        Background = trackInactive, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
                    };
                    var variantPanel = new StackPanel
                    {
                        Orientation = Orientation.Horizontal, Spacing = 3,
                        VerticalAlignment = VerticalAlignment.Center
                    };
                    LinearGradientBrush MakeKoiSwatch(Windows.UI.Color c1, Windows.UI.Color c2)
                    {
                        var g = new LinearGradientBrush
                        {
                            StartPoint = new Windows.Foundation.Point(0.15, 0.1),
                            EndPoint = new Windows.Foundation.Point(0.85, 0.9)
                        };
                        g.GradientStops.Add(new GradientStop { Color = c1, Offset = 0.0 });
                        g.GradientStops.Add(new GradientStop { Color = c2, Offset = 1.0 });
                        return g;
                    }
                    var variantBrushes = new Brush[]
                    {
                        MakeKoiSwatch(Windows.UI.Color.FromArgb(255, 250, 245, 242), Windows.UI.Color.FromArgb(255, 228, 72, 48)),   // 0 经典红白
                        MakeKoiSwatch(Windows.UI.Color.FromArgb(255, 255, 232, 138), Windows.UI.Color.FromArgb(255, 224, 152, 22)),  // 1 招财鎏金
                        MakeKoiSwatch(Windows.UI.Color.FromArgb(255, 218, 224, 232), Windows.UI.Color.FromArgb(255, 36, 44, 56)),    // 2 水墨昭和
                        MakeKoiSwatch(Windows.UI.Color.FromArgb(255, 224, 242, 254), Windows.UI.Color.FromArgb(255, 86, 154, 196)),  // 3 冰瓷青鲤
                        MakeKoiSwatch(Windows.UI.Color.FromArgb(255, 243, 226, 255), Windows.UI.Color.FromArgb(255, 162, 92, 206)),  // 4 紫霞琉璃
                        MakeKoiSwatch(Windows.UI.Color.FromArgb(255, 212, 170, 74),  Windows.UI.Color.FromArgb(255, 22, 30, 36))     // 5 墨玉龙鲤
                    };
                    var variantPillBg = new SolidColorBrush(Windows.UI.Color.FromArgb(220, 255, 255, 255));
                    var variantRings = new Border[6];
                    var variantBtns = new Button[6];
                    var variantLocks = new FontIcon[6];
                    void SyncVariantDots(int selectedVariant)
                    {
                        for (int vi = 0; vi < 6; vi++)
                        {
                            bool unlocked = vi < 4 || privacy.IsKoi3DRareUnlocked(vi);
                            bool active = vi == selectedVariant;
                            variantBtns[vi].IsEnabled = unlocked;
                            variantLocks[vi].Visibility = unlocked ? Visibility.Collapsed : Visibility.Visible;
                            variantRings[vi].Background = active ? variantPillBg : transparentBg;
                            variantRings[vi].BorderBrush = active ? accentBlue : transparentBg;
                            variantRings[vi].Opacity = !unlocked ? 0.38 : (active ? 1.0 : 0.85);
                            string name = OffWorkWidget.PrivacyStore.Koi3DVariantName(vi);
                            ToolTipService.SetToolTip(variantBtns[vi], unlocked
                                ? (vi >= 4 ? $"{name} · 隐藏款" : name)
                                : $"{name} · 繁殖概率解锁");
                        }
                    }
                    for (int vi = 0; vi < 6; vi++)
                    {
                        int capturedVariant = vi;
                        var dotGrid = new Grid { Width = 14, Height = 14 };
                        dotGrid.Children.Add(new Border
                        {
                            CornerRadius = new CornerRadius(7),
                            Background = variantBrushes[vi],
                            BorderThickness = new Thickness(0.8),
                            BorderBrush = vi >= 4
                                ? new SolidColorBrush(Windows.UI.Color.FromArgb(180, 245, 196, 81))
                                : new SolidColorBrush(Windows.UI.Color.FromArgb(45, 0, 0, 0))
                        });
                        var lockIcon = new FontIcon
                        {
                            Glyph = "\uE72E", FontSize = 7,
                            Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                            Visibility = Visibility.Collapsed
                        };
                        variantLocks[vi] = lockIcon;
                        dotGrid.Children.Add(lockIcon);
                        var ring = new Border
                        {
                            Width = 22, Height = 22, CornerRadius = new CornerRadius(7),
                            BorderThickness = new Thickness(1.2), Padding = new Thickness(2),
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center,
                            Child = dotGrid
                        };
                        variantRings[vi] = ring;
                        var dotBtn = new Button
                        {
                            Content = ring, Padding = new Thickness(0), MinWidth = 0, MinHeight = 0,
                            Background = transparentBg, BorderThickness = new Thickness(0),
                            CornerRadius = new CornerRadius(7)
                        };
                        dotBtn.Resources["ButtonBackgroundPointerOver"] = transparentBg;
                        dotBtn.Resources["ButtonBackgroundPressed"] = transparentBg;
                        variantBtns[vi] = dotBtn;
                        dotBtn.Click += (_, __) =>
                        {
                            PopSpringElement(dotBtn);
                            try { privacy.SetKoi3DSingleVariant(capturedVariant); SyncVariantDots(capturedVariant); syncKoiGrowthRow?.Invoke(); }
                            catch (IOException) { SetNotice("保存失败，请稍后重试。"); }
                        };
                        if (vi == 4)
                        {
                            variantPanel.Children.Add(new Border
                            {
                                Width = 1, Height = 12,
                                Margin = new Thickness(2, 0, 2, 0),
                                Background = dividerBrush,
                                Opacity = 0.85,
                                VerticalAlignment = VerticalAlignment.Center
                            });
                        }
                        variantPanel.Children.Add(dotBtn);
                    }
                    variantCapsule.Child = variantPanel;
                    Grid.SetColumn(variantCapsule, 1);
                    variantRow.Children.Add(variantCapsule);

                    syncKoiGrowthRow = () =>
                    {
                        bool breeding = privacy.Koi3DBreedingEnabled;
                        SyncBreedCapsule(breeding);
                        variantRow.Visibility = breeding ? Visibility.Collapsed : Visibility.Visible;
                        if (breeding)
                        {
                            var summary = privacy.GetKoi3DBreedingSummary();
                            growthValueText.Text = $"{summary.FishCount}条 · 产崽{summary.CycleFeedDays}/{summary.CycleTargetDays} · {summary.PrimaryScale:0.00}×";
                            growthTagText.Text = summary.FedToday ? "今日已喂" : "点鱼喂食";
                            growthTagBorder.Background = summary.FedToday ? accentBlue : timeHoverBrush;
                            growthTagText.Foreground = summary.FedToday ? whiteFg : subInkBrush;
                            breedEventText.Text = summary.LastEvent;
                            breedEventText.Visibility = string.IsNullOrEmpty(summary.LastEvent) ? Visibility.Collapsed : Visibility.Visible;
                            ToolTipService.SetToolTip(growthRow, string.IsNullOrEmpty(summary.DetailTooltip) ? null : summary.DetailTooltip);
                        }
                        else
                        {
                            int days = privacy.Koi3DGrowthDays;
                            double scale = privacy.Koi3DGrowthScale;
                            int v = privacy.Koi3DSingleVariant;
                            string stage = OffWorkWidget.PrivacyStore.Koi3DSingleStageName(days);
                            string vName = OffWorkWidget.PrivacyStore.Koi3DVariantName(v);
                            SyncVariantDots(v);
                            bool highlighted = days >= OffWorkWidget.PrivacyStore.Koi3DMaxGrowthDays || privacy.Koi3DFedToday;
                            growthValueText.Text = $"{stage} · {days}/30 · {scale:0.00}×";
                            growthTagText.Text = days >= OffWorkWidget.PrivacyStore.Koi3DMaxGrowthDays ? "已满级" : privacy.Koi3DFedToday ? "今日已喂" : "点鱼喂食";
                            growthTagBorder.Background = highlighted ? accentBlue : timeHoverBrush;
                            growthTagText.Foreground = highlighted ? whiteFg : subInkBrush;
                            breedEventText.Visibility = Visibility.Collapsed;
                            ToolTipService.SetToolTip(growthRow, $"{vName} · {stage} · {days}/30天 ({scale:0.00}×)");
                        }
                    };
                    syncKoiGrowthRow();
                    btnSingle.Click += (_, __) =>
                    {
                        PopSpringElement(btnSingle);
                        try { privacy.SetKoi3DBreedingEnabled(false); displayedEffect = -1; RefreshParameters(effect); }
                        catch (IOException) { SetNotice("保存失败，请稍后重试。"); }
                    };
                    btnBreed.Click += (_, __) =>
                    {
                        PopSpringElement(btnBreed);
                        try { privacy.SetKoi3DBreedingEnabled(true); displayedEffect = -1; RefreshParameters(effect); }
                        catch (IOException) { SetNotice("保存失败，请稍后重试。"); }
                    };
                    growthInfo.Children.Add(growthValueText);
                    growthInfo.Children.Add(growthTagBorder);
                    Grid.SetColumn(growthInfo, 1);
                    growthRow.Children.Add(growthInfo);
                    paramStack.Children.Add(variantRow);
                    paramStack.Children.Add(growthRow);
                    paramStack.Children.Add(breedEventText);
                }
                if (effect is not (9 or 23))
                    AddSlider("大小", .5, 1.8, .1, value.Size, v => v.ToString("0.0", CultureInfo.InvariantCulture) + "×", (p, n) => p with { Size = n });
                AddSlider("透明度", 20, 100, 1, value.Opacity, v => v.ToString("0", CultureInfo.InvariantCulture) + "%", (p, n) => p with { Opacity = (int)n });
                if (effect is not (1 or 2 or 9 or 11 or 12 or 13 or 16 or 17 or 19 or 20 or 22 or 23 or 25 or 26))
                {
                    AddSlider("风力", -1.5, 1.5, .1, value.Wind,
                        v => Math.Abs(v) < 0.05 ? "无风" : (v < 0 ? $"左 {Math.Abs(v):0.0}" : $"右 {v:0.0}"),
                        (p, n) => p with { Wind = n });
                }
                resetCurrentEffect = () =>
                {
                    try
                    {
                        privacy.SetEffectParameters(effect, OffWorkWidget.EffectParameters.GetDefaults(effect));
                        if (effect == 25) { privacy.SetEarthTextureQuality(0); privacy.SetEarthRealSolarSync(false); }
                        displayedEffect = -1;
                        RefreshParameters(effect);
                    }
                    catch (IOException) { SetNotice("保存失败，请稍后重试。"); }
                };
                var paramCard = new Border
                {
                    CornerRadius = new CornerRadius(12),
                    Background = inputBackgroundBrush,
                    Padding = new Thickness(12, 4, 12, 4),
                    Child = paramStack
                };
                parameterPanel.Children.Add(paramCard);
            }
                        int selectedIndex = Math.Max(0, Array.FindIndex(effects, e => e.Id == privacy.SelectedEffect));
            var action = new Button { Height = 24, MinWidth = 0, Padding = new Thickness(10, 0, 10, 0), CornerRadius = new CornerRadius(12),
                BorderThickness = new Thickness(0), Background = inputBackgroundBrush, Foreground = accentBlue, FontSize = 11.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center };
            action.Resources["ButtonBackgroundPointerOver"] = timeHoverBrush;
            action.Resources["ButtonBackgroundPressed"] = timePressedBrush;

            var summaryRight = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            activeLabel.VerticalAlignment = VerticalAlignment.Center;
            summaryRight.Children.Add(activeLabel);
            summaryRight.Children.Add(action);

            balance.VerticalAlignment = VerticalAlignment.Center;
            var summary = new Grid { ColumnSpacing = 8, MinHeight = 24 };
            summary.ColumnDefinitions.Add(new ColumnDefinition());
            summary.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            summary.Children.Add(balance);
            Grid.SetColumn(summaryRight, 1); summary.Children.Add(summaryRight);
            details.Children.Add(summary);

            var chooser = BuildShopEffectSelector(effects, selectedIndex, index =>
            {
                selectedIndex = index;
                int effect = effects[index].Id;
                if (privacy.EffectUnlocked(effect))
                {
                    try
                    {
                        if (privacy.SelectedEffect != effect) privacy.SelectEffect(effect);
                        previewShopEffect(null);
                        SetNotice("");
                    }
                    catch (IOException)
                    {
                        previewShopEffect(effect == privacy.SelectedEffect ? null : effect);
                        SetNotice("保存失败，请稍后重试。");
                    }
                }
                else
                {
                    previewShopEffect(effect);
                    SetNotice("");
                }
                RefreshEffects();
            });
            details.Children.Add(chooser);
            action.Click += (_, __) =>
            {
                var effect = effects[selectedIndex];
                try
                {
                    if (!privacy.EffectUnlocked(effect.Id))
                    {
                        if (!privacy.UnlockEffect(effect.Id)) { SetNotice("金币不足，继续收集金币吧。"); return; }
                        privacy.SelectEffect(effect.Id);
                        previewShopEffect(null);
                        SetNotice(effect.Name + "已解锁并使用。");
                    }
                    else
                    {
                        privacy.SelectEffect(effect.Id);
                        previewShopEffect(null);
                        SetNotice("");
                    }
                    RefreshEffects();
                }
                catch (IOException) { SetNotice("保存失败，请稍后重试。"); }
            };
            void RefreshBalance()
            {
                void Apply()
                {
                    if (windowClosed) return;
                    try
                    {
                        string text = privacy.CoinBalance.ToString("N0", CultureInfo.InvariantCulture);
                        balance.Text = "可用金币：" + text;
                        if (shopSummaryText != null)
                        {
                            int selected = privacy.SelectedEffect;
                            int index = Math.Max(0, Array.FindIndex(effects, e => e.Id == selected));
                            shopSummaryText.Text = $"可用 {text} 金币 · {effects[index].Name}";
                        }
                    }
                    catch (IOException ex) { Debug.WriteLine("无法读取金币余额：" + ex.Message); }
                }
                if (DispatcherQueue.HasThreadAccess) Apply();
                else DispatcherQueue.TryEnqueue(Apply);
            }
            void RefreshEffects()
            {
                int selected = privacy.SelectedEffect;
                int index = Math.Max(0, Array.FindIndex(effects, e => e.Id == selected));
                activeLabel.Text = privacy.EffectUnlocked(effects[selectedIndex].Id) ? "使用中" : "预览中";
                if (shopSummaryText != null)
                {
                    try { shopSummaryText.Text = $"可用 {privacy.CoinBalance.ToString("N0", CultureInfo.InvariantCulture)} 金币 · {effects[index].Name}"; }
                    catch (IOException) { shopSummaryText.Text = effects[index].Name; }
                }
                int browsing = effects[selectedIndex].Id;
                bool active = browsing == selected;
                bool unlocked = privacy.EffectUnlocked(browsing);
                action.Content = unlocked ? "使用中" : OffWorkWidget.PrivacyStore.EffectPrice(browsing) + " 金币解锁";
                action.IsEnabled = !unlocked;
                action.Visibility = unlocked ? Visibility.Collapsed : Visibility.Visible;
                if (active && selected != 0) RefreshParameters(selected);
                ShowParameters(active && selected != 0);
            }
            refreshEffectShop = () => { RefreshBalance(); RefreshEffects(); };
            details.Children.Add(notice);
            details.Children.Add(parameterHost);


            void OnKoiGrowthUpdated()
            {
                if (windowClosed || displayedEffect != 23 || syncKoiGrowthRow == null) return;
                DispatcherQueue.TryEnqueue(() => { if (!windowClosed && displayedEffect == 23) syncKoiGrowthRow?.Invoke(); });
            }
            privacy.BalanceChanged += RefreshBalance;
            privacy.EffectParametersChanged += OnKoiGrowthUpdated;
            Closed += (_, __) =>
            {
                privacy.BalanceChanged -= RefreshBalance;
                privacy.EffectParametersChanged -= OnKoiGrowthUpdated;
            };
            return details;
        }

        FrameworkElement BuildShopEffectSelector(ShopEffectOption[] effects, int selectedIndex, Action<int> choose)
        {
            const double rowHeight = 36;
            int count = effects.Length;
            int Wrap(int index) => (index % count + count) % count;
            const double viewportHeight = rowHeight * 3;
            var thumbnail = new Image { Width = 32, Height = 26, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Center };
            var name = new TextBlock { FontSize = 13, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center };
            var arrow = CreateChevron(90);
            arrow.Width = arrow.Height = 14;
            var selectorContent = new Grid { ColumnSpacing = 4 };
            selectorContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            selectorContent.ColumnDefinitions.Add(new ColumnDefinition());
            selectorContent.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            selectorContent.Children.Add(thumbnail);
            Grid.SetColumn(name, 1); selectorContent.Children.Add(name);
            Grid.SetColumn(arrow, 2); selectorContent.Children.Add(arrow);
            var selector = new Button
            {
                Height = 36, MinWidth = 0, Padding = new Thickness(8, 0, 8, 0), CornerRadius = new CornerRadius(8),
                Background = inputBackgroundBrush, BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Content = selectorContent
            };
            selector.Resources["ButtonBackgroundPointerOver"] = timeHoverBrush;
            selector.Resources["ButtonBackgroundPressed"] = timePressedBrush;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(selector, "选择背景特效");

            var wheelRowsTransform = new TranslateTransform();
            var wheelRows = new StackPanel
            {
                Padding = new Thickness(0, rowHeight, 0, rowHeight),
                VerticalAlignment = VerticalAlignment.Top,
                UseLayoutRounding = false,
                RenderTransform = wheelRowsTransform
            };
            var viewerClip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, 320, viewportHeight) };
            var viewerHost = new Grid
            {
                Height = viewportHeight,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Clip = viewerClip,
                UseLayoutRounding = false
            };
            viewerHost.Children.Add(wheelRows);
            viewerHost.SizeChanged += (_, __) =>
                viewerClip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, viewerHost.ActualWidth), viewportHeight);
            var viewer = new ContentControl
            {
                Height = viewportHeight,
                IsTabStop = true,
                UseSystemFocusVisuals = false,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                VerticalContentAlignment = VerticalAlignment.Stretch,
                UseLayoutRounding = false,
                Content = viewerHost
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(viewer, "背景特效滚轮");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(viewer, "滚动或使用上下方向键选择特效，点击或按回车关闭");
            var selectionBand = new Border
            {
                Height = rowHeight, CornerRadius = new CornerRadius(rowHeight / 2), IsHitTestVisible = false,
                VerticalAlignment = VerticalAlignment.Center
            };
            var wheelContent = new Grid();
            wheelContent.Children.Add(selectionBand);
            wheelContent.Children.Add(viewer);
            var surfaceScale = new CompositeTransform();
            var surface = new Border
            {
                Height = viewportHeight + 8, Padding = new Thickness(4, 4, 4, 4),
                CornerRadius = new CornerRadius(18), BorderThickness = new Thickness(0),
                Shadow = new ThemeShadow(), Translation = new System.Numerics.Vector3(0, 0, 24),
                RenderTransform = surfaceScale, RenderTransformOrigin = new Windows.Foundation.Point(.5, .5),
                Child = wheelContent
            };
            Storyboard? surfaceOpenStory = null;
            var overlay = new Canvas { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            overlay.Children.Add(surface);
            Canvas.SetZIndex(overlay, 100);
            void PositionOverlay()
            {
                var at = selector.TransformToVisual(windowContent).TransformPoint(new Windows.Foundation.Point());
                surface.Width = selector.ActualWidth;
                Canvas.SetLeft(surface, at.X);
                Canvas.SetTop(surface, at.Y + (selector.ActualHeight - surface.Height) / 2);
            }

            var rowButtons = new List<Button>(effects.Length);
            var iconTransforms = new List<ScaleTransform>(effects.Length);
            var rowLockBadges = new List<(int EffectId, FrameworkElement Badge)>(effects.Length * 3);
            bool ready = false, springing = false;
            double position = selectedIndex, goal = selectedIndex, velocity = 0;
            long lastTick = 0;
            int wheelDelta = 0, previousFirst = 0, previousLast = -1;

            void ShowSelection()
            {
                thumbnail.Source = effects[selectedIndex].Thumbnail;
                name.Text = effects[selectedIndex].Name;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(selector, name.Text);
            }
            ShowSelection();

            int committedIndex = selectedIndex;
            var commitTimer = DispatcherQueue.CreateTimer();
            commitTimer.Interval = TimeSpan.FromMilliseconds(110);
            commitTimer.IsRepeating = false;
            void CommitSelection()
            {
                commitTimer.Stop();
                if (windowClosed || selectedIndex == committedIndex) return;
                committedIndex = selectedIndex;
                int effect = effects[selectedIndex].Id;
                previewShopEffect(effect == privacy.SelectedEffect ? null : effect);
                choose(selectedIndex);
            }
            commitTimer.Tick += (_, __) => CommitSelection();
            Closed += (_, __) => commitTimer.Stop();

            void SelectIndex(int index, bool immediate = false)
            {
                if (index == selectedIndex)
                {
                    if (immediate && selectedIndex != committedIndex) CommitSelection();
                    return;
                }
                selectedIndex = index;
                ShowSelection();
                if (immediate || !springing)
                {
                    CommitSelection();
                }
                else
                {
                    commitTimer.Stop();
                    commitTimer.Start();
                }
            }

            void UpdateWheel(double offset)
            {
                wheelRowsTransform.Y = -offset * rowHeight;
                for (int index = previousFirst; index <= previousLast; index++)
                {
                    rowButtons[index].Opacity = 0;
                    iconTransforms[index].ScaleX = iconTransforms[index].ScaleY = 1;
                }
                int first = Math.Max(0, (int)Math.Floor(offset) - 3);
                int last = Math.Min(rowButtons.Count - 1, (int)Math.Ceiling(offset) + 3);
                for (int index = first; index <= last; index++)
                {
                    double distance = Math.Abs(index - offset);
                    rowButtons[index].Opacity = WheelRowOpacity(distance);
                    double proximity = Math.Max(0, 1 - distance);
                    double scale = 1 + (SelectedIconScale - 1) * proximity * proximity * (3 - 2 * proximity);
                    iconTransforms[index].ScaleX = iconTransforms[index].ScaleY = scale;
                }
                previousFirst = first; previousLast = last;
                SelectIndex(Wrap((int)Math.Round(offset, MidpointRounding.AwayFromZero)));
            }

            void StopMotion()
            {
                if (springing)
                {
                    springing = false;
                    CompositionTarget.Rendering -= MoveWheel;
                }
                velocity = 0;
                CommitSelection();
            }

            void RecenterShop()
            {
                if (position < count * 0.5) { position += count; goal += count; }
                else if (position >= count * 2.5) { position -= count; goal -= count; }
            }

            void MoveWheel(object? sender, object args)
            {
                if (!springing) return;
                if (windowClosed || !ready) { StopMotion(); return; }
                long now = Stopwatch.GetTimestamp();
                double dt = Math.Clamp((now - lastTick) / (double)Stopwatch.Frequency, 0.001, 0.05);
                lastTick = now;
                const double rate = 16;
                double offset = position - goal, slope = velocity + rate * offset;
                double decay = Math.Exp(-rate * dt);
                position = goal + (offset + slope * dt) * decay;
                velocity = (velocity - rate * slope * dt) * decay;
                RecenterShop();
                if (!animationSettings.AnimationsEnabled || (Math.Abs(position - goal) < .002 && Math.Abs(velocity) < .02))
                {
                    position = goal = count + Wrap((int)Math.Round(goal));
                    UpdateWheel(position);
                    StopMotion();
                    return;
                }
                UpdateWheel(position);
            }

            void MoveTo(int index)
            {
                RecenterShop();
                goal = Math.Clamp(index, 0, count * 3 - 1);
                if (!animationSettings.AnimationsEnabled)
                {
                    position = goal = count + Wrap((int)goal);
                    UpdateWheel(position);
                    return;
                }
                if (springing) return;
                if (Math.Abs(position - goal) < .002)
                {
                    position = goal = count + Wrap(index);
                    UpdateWheel(position);
                    return;
                }
                springing = true;
                lastTick = Stopwatch.GetTimestamp();
                CompositionTarget.Rendering += MoveWheel;
            }

            void OnWheel(object sender, PointerRoutedEventArgs e)
            {
                if (e.Handled || !ready) return;
                var wheel = e.GetCurrentPoint(viewer).Properties;
                if (wheel.IsHorizontalMouseWheel) return;
                e.Handled = true;
                wheelDelta += wheel.MouseWheelDelta;
                int steps = wheelDelta / 120;
                wheelDelta %= 120;
                if (steps != 0) MoveTo((springing ? (int)Math.Round(goal) : (int)Math.Round(position)) - steps);
            }

            // The fixed center band supplies the wheel's only row background.
            var wheelRowTemplate = (ControlTemplate)Microsoft.UI.Xaml.Markup.XamlReader.Load("""
                <ControlTemplate xmlns="http://schemas.microsoft.com/winfx/2006/xaml/presentation" TargetType="Button">
                    <ContentPresenter Background="Transparent" Content="{TemplateBinding Content}"
                                      Padding="{TemplateBinding Padding}"
                                      HorizontalContentAlignment="{TemplateBinding HorizontalContentAlignment}"
                                      VerticalContentAlignment="Center" />
                </ControlTemplate>
                """);
            for (int index = 0; index < count * 3; index++)
            {
                int rowIndex = Wrap(index);
                var scale = new ScaleTransform();
                var image = new Image
                {
                    Source = effects[rowIndex].Thumbnail, Width = 25, Height = 20, Stretch = Stretch.Uniform,
                    RenderTransform = scale, RenderTransformOrigin = new Windows.Foundation.Point(.5, .5),
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
                };
                var icon = new Grid { Width = 36, Height = 30 };
                icon.Children.Add(image);
                var content = new Grid { ColumnSpacing = 4 };
                content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                content.ColumnDefinitions.Add(new ColumnDefinition());
                content.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                content.Children.Add(icon);
                var rowTitle = new TextBlock
                {
                    Text = effects[rowIndex].Name, FontSize = 13, Foreground = inkBrush,
                    VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis
                };
                Grid.SetColumn(rowTitle, 1);
                content.Children.Add(rowTitle);
                var lockBadge = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 2, VerticalAlignment = VerticalAlignment.Center,
                    Margin = new Thickness(4, 0, 8, 0), Opacity = .65,
                    Visibility = privacy.EffectUnlocked(effects[rowIndex].Id) ? Visibility.Collapsed : Visibility.Visible
                };
                lockBadge.Children.Add(new FontIcon { Glyph = "\uE72E", FontSize = 10, Foreground = subInkBrush, VerticalAlignment = VerticalAlignment.Center });
                if (effects[rowIndex].Id > 0)
                    lockBadge.Children.Add(new TextBlock
                    {
                        Text = OffWorkWidget.PrivacyStore.EffectPrice(effects[rowIndex].Id).ToString(CultureInfo.InvariantCulture),
                        FontSize = 11, Foreground = subInkBrush, VerticalAlignment = VerticalAlignment.Center
                    });
                Grid.SetColumn(lockBadge, 2);
                content.Children.Add(lockBadge);
                rowLockBadges.Add((effects[rowIndex].Id, lockBadge));
                var item = new Button
                {
                    Height = rowHeight, Template = wheelRowTemplate, HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(3, 0, 0, 0), IsTabStop = false,
                    Opacity = 0, Content = content
                };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(item, effects[rowIndex].Name);
                item.Click += (_, __) => { SelectIndex(rowIndex); CloseOverlay(); };
                item.PointerWheelChanged += OnWheel;
                rowButtons.Add(item);
                iconTransforms.Add(scale);
                wheelRows.Children.Add(item);
            }

            viewer.PointerWheelChanged += OnWheel;
            viewer.KeyDown += (_, args) =>
            {
                int step = args.Key == Windows.System.VirtualKey.Up ? -1 : args.Key == Windows.System.VirtualKey.Down ? 1 : 0;
                if (step != 0)
                {
                    MoveTo((springing ? (int)Math.Round(goal) : (int)Math.Round(position)) + step);
                    args.Handled = true;
                }
                else if (args.Key is Windows.System.VirtualKey.Enter or Windows.System.VirtualKey.Escape)
                {
                    CloseOverlay();
                    args.Handled = true;
                }
            };

            void CloseOverlay()
            {
                ready = false;
                wheelDelta = 0;
                StopMotion();
                windowContent.Children.Remove(overlay);
                if (!windowClosed) selector.Focus(FocusState.Programmatic);
            }
            overlay.PointerPressed += (_, args) =>
            {
                if (ReferenceEquals(args.OriginalSource, overlay)) { args.Handled = true; CloseOverlay(); }
            };
            selector.Click += (_, __) =>
            {
                if (windowContent.Children.Contains(overlay)) return;
                bool dark = root.ActualTheme == ElementTheme.Dark;
                surface.Background = new SolidColorBrush(WheelSurfaceColor(dark));
                surface.BorderBrush = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(46, 255, 255, 255) : Windows.UI.Color.FromArgb(30, 0, 0, 0));
                selectionBand.Background = WheelSelectionBrush(dark);
                surface.RequestedTheme = root.ActualTheme;
                foreach (var entry in rowLockBadges)
                    entry.Badge.Visibility = privacy.EffectUnlocked(entry.EffectId) ? Visibility.Collapsed : Visibility.Visible;
                windowContent.Children.Add(overlay);
                PositionOverlay();
                overlay.UpdateLayout();
                position = goal = count + selectedIndex;
                UpdateWheel(position);
                ready = true;
                surfaceOpenStory?.Stop();
                if (animationSettings.AnimationsEnabled)
                {
                    surface.Opacity = 0;
                    surfaceScale.ScaleX = surfaceScale.ScaleY = .94;
                    var story = new Storyboard();
                    var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
                    var dur = new Duration(TimeSpan.FromMilliseconds(160));
                    var fade = new DoubleAnimation { From = 0, To = 1, Duration = dur, EasingFunction = ease };
                    var sx = new DoubleAnimation { From = .94, To = 1, Duration = dur, EasingFunction = ease };
                    var sy = new DoubleAnimation { From = .94, To = 1, Duration = dur, EasingFunction = ease };
                    Storyboard.SetTarget(fade, surface); Storyboard.SetTargetProperty(fade, "Opacity");
                    Storyboard.SetTarget(sx, surfaceScale); Storyboard.SetTargetProperty(sx, "ScaleX");
                    Storyboard.SetTarget(sy, surfaceScale); Storyboard.SetTargetProperty(sy, "ScaleY");
                    story.Children.Add(fade); story.Children.Add(sx); story.Children.Add(sy);
                    surfaceOpenStory = story;
                    story.Begin();
                }
                else
                {
                    surface.Opacity = 1;
                    surfaceScale.ScaleX = surfaceScale.ScaleY = 1;
                }
                viewer.Focus(FocusState.Programmatic);
            };
            overlay.LayoutUpdated += (_, __) => { if (ready) PositionOverlay(); };
            Closed += (_, __) => { ready = false; StopMotion(); };
            return selector;
        }

        Border BuildCustomGoalRow()
        {
            var card = new Border { Padding = new Thickness(16, 12, 16, 12) };
            var panel = new StackPanel { Spacing = 10 };
            var header = new Grid { ColumnSpacing = 12 };
            header.ColumnDefinitions.Add(new ColumnDefinition());
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var labels = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            labels.Children.Add(new TextBlock { Text = "自定义目标", FontSize = 14, LineHeight = 24, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = inkBrush });
            customGoalSummary = new TextBlock { FontSize = 12, Foreground = subInkBrush, TextTrimming = TextTrimming.CharacterEllipsis };
            labels.Children.Add(customGoalSummary);
            Grid.SetColumn(labels, 0); header.Children.Add(labels);
            customGoalSwitch = CreateGreenSwitch(current.CustomGoalEnabled);
            customGoalSwitch.VerticalAlignment = VerticalAlignment.Center;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(customGoalSwitch, "启用自定义目标倒计时");
            Grid.SetColumn(customGoalSwitch, 1); header.Children.Add(customGoalSwitch);
            panel.Children.Add(header);

            var details = new StackPanel { Spacing = 9, Padding = new Thickness(12, 10, 12, 10) };
            var nameRow = new Grid { ColumnSpacing = 12 };
            nameRow.ColumnDefinitions.Add(new ColumnDefinition());
            nameRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            nameRow.Children.Add(new TextBlock { Text = "目标名称", FontSize = 13, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center });
            customGoalNameBox = new TextBox
            {
                Width = 156,
                PlaceholderText = "如：考研、放假、旅行",
                Text = current.CustomGoalName ?? "",
                MaxLength = 14,
                FontSize = 13,
                FontFamily = AppTypography.Ui,
                CornerRadius = new CornerRadius(9),
                Background = cardBackgroundBrush,
                Foreground = inkBrush,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(10, 6, 10, 6),
                VerticalAlignment = VerticalAlignment.Center
            };
            customGoalNameBox.Loaded += (_, __) => HideTextBoxClearButton(customGoalNameBox);
            var wrappedName = InputFocusShadow.Wrap(customGoalNameBox);
            Grid.SetColumn(wrappedName, 1); nameRow.Children.Add(wrappedName);
            details.Children.Add(nameRow);

            var dateRow = new Grid { ColumnSpacing = 12 };
            dateRow.ColumnDefinitions.Add(new ColumnDefinition());
            dateRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            dateRow.Children.Add(new TextBlock { Text = "目标日期", FontSize = 13, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center });
            customGoalDatePicker = new CalendarDatePicker
            {
                Width = 156,
                DateFormat = "{year.full}-{month.integer(2)}-{day.integer(2)}",
                PlaceholderText = "选择目标日期",
                FontSize = 13,
                FontFamily = AppTypography.Ui,
                CornerRadius = new CornerRadius(9),
                VerticalAlignment = VerticalAlignment.Center
            };
            if (DateTime.TryParseExact((current.CustomGoalDate ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsedGoalDate))
                customGoalDatePicker.Date = new DateTimeOffset(parsedGoalDate);
            else
                customGoalDatePicker.Date = new DateTimeOffset(DateTime.Today.AddDays(30));
            Grid.SetColumn(customGoalDatePicker, 1); dateRow.Children.Add(customGoalDatePicker);
            details.Children.Add(dateRow);

            customGoalDetailsHost = new Border
            {
                CornerRadius = new CornerRadius(12),
                Background = inputBackgroundBrush,
                Margin = new Thickness(0, 2, 0, 0),
                Child = details,
                Visibility = current.CustomGoalEnabled ? Visibility.Visible : Visibility.Collapsed,
                Opacity = current.CustomGoalEnabled ? 1 : 0,
                IsHitTestVisible = current.CustomGoalEnabled
            };
            panel.Children.Add(customGoalDetailsHost);

            var cgClip = new RectangleGeometry();
            var cgClock = new Stopwatch();
            bool cgShown = current.CustomGoalEnabled, cgAnimating = false;
            double cgHeight = 0, cgFrom = 0, cgTarget = 0, cgOpacityFrom = current.CustomGoalEnabled ? 1 : 0;
            void FinishCgReveal()
            {
                CompositionTarget.Rendering -= AnimateCgReveal;
                cgClock.Stop(); cgAnimating = false; cgHeight = cgTarget;
                customGoalDetailsHost.Height = double.NaN; details.Height = double.NaN;
                customGoalDetailsHost.Clip = null;
                customGoalDetailsHost.Visibility = cgShown ? Visibility.Visible : Visibility.Collapsed;
                customGoalDetailsHost.Opacity = cgShown ? 1 : 0;
                customGoalDetailsHost.IsHitTestVisible = cgShown;
            }
            void AnimateCgReveal(object? sender, object args)
            {
                double progress = animationSettings.AnimationsEnabled ? Math.Clamp(cgClock.Elapsed.TotalMilliseconds / 220, 0, 1) : 1;
                double eased = progress * progress * (3 - 2 * progress);
                cgHeight = cgFrom + (cgTarget - cgFrom) * eased;
                customGoalDetailsHost.Height = cgHeight;
                customGoalDetailsHost.Opacity = cgOpacityFrom + ((cgShown ? 1 : 0) - cgOpacityFrom) * eased;
                cgClip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, panel.ActualWidth), Math.Max(0, cgHeight));
                customGoalDetailsHost.Clip = cgClip;
                if (progress >= 1) FinishCgReveal();
            }
            void SetCgDetailsVisible(bool visible)
            {
                if (cgShown == visible && !cgAnimating) return;
                cgShown = visible;
                double width = panel.ActualWidth > 0 ? panel.ActualWidth : 300;
                details.Height = double.NaN;
                details.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
                double natural = details.DesiredSize.Height;
                cgFrom = cgAnimating ? cgHeight : (visible ? 0 : (customGoalDetailsHost.ActualHeight > 0 ? customGoalDetailsHost.ActualHeight : natural));
                cgTarget = visible ? natural : 0;
                cgOpacityFrom = customGoalDetailsHost.Opacity;
                details.Height = natural;
                customGoalDetailsHost.Visibility = Visibility.Visible;
                customGoalDetailsHost.IsHitTestVisible = visible;
                cgClock.Restart();
                if (!cgAnimating) { cgAnimating = true; CompositionTarget.Rendering += AnimateCgReveal; }
                AnimateCgReveal(null, null!);
            }
            Closed += (_, __) => { CompositionTarget.Rendering -= AnimateCgReveal; cgClock.Stop(); };

            void UpdateCustomGoalSummary()
            {
                if (!customGoalSwitch.IsOn)
                {
                    customGoalSummary.Text = "默认下班倒计时";
                    return;
                }
                string n = string.IsNullOrWhiteSpace(customGoalNameBox.Text) ? "目标日" : customGoalNameBox.Text.Trim();
                string d = customGoalDatePicker.Date.HasValue ? customGoalDatePicker.Date.Value.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "未选日期";
                customGoalSummary.Text = $"{n} · {d}";
            }
            customGoalSwitch.Toggled += (_, __) =>
            {
                SetCgDetailsVisible(customGoalSwitch.IsOn);
                UpdateCustomGoalSummary();
            };
            customGoalNameBox.TextChanged += (_, __) => UpdateCustomGoalSummary();
            customGoalDatePicker.DateChanged += (_, __) => UpdateCustomGoalSummary();
            UpdateCustomGoalSummary();

            card.Child = panel;
            return card;
        }

        Border BuildWishCard()
        {
            var card = new Border { Padding = new Thickness(16, 12, 16, 12) };
            var panel = new StackPanel { Spacing = 12 };
            var header = new Grid();
            header.ColumnDefinitions.Add(new ColumnDefinition());
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var headerLabels = new StackPanel { Spacing = 2 };
            headerLabels.Children.Add(new TextBlock { Text = "我的心愿", FontSize = 14, LineHeight = 24, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center });
            wishSummary = new TextBlock { FontSize = 12.5, Foreground = subInkBrush, TextTrimming = TextTrimming.CharacterEllipsis };
            headerLabels.Children.Add(wishSummary);
            Grid.SetColumn(headerLabels, 0); header.Children.Add(headerLabels);
            wishEnabled = CreateGreenSwitch(current.WishEnabled);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(wishEnabled, "显示我的心愿");
            Grid.SetColumn(wishEnabled, 1); header.Children.Add(wishEnabled);
            panel.Children.Add(header);
            var details = new StackPanel { Spacing = 8 };
            wishDetails = details;
            wishDetailsProgress = current.WishEnabled ? 1 : 0;
            wishDetailsHost = new Border { Child = details, Visibility = current.WishEnabled ? Visibility.Visible : Visibility.Collapsed };
            wishEnabled.Toggled += (_, __) => ToggleWishDetails(wishEnabled.IsOn);
            details.Children.Add(new TextBlock { Text = "进度 = 已攒 + 心愿开始后累计工资", FontSize = 13, Foreground = subInkBrush });
            var allocationRow = new Grid { ColumnSpacing = 8 };
            allocationRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            allocationRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            allocationRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            allocationRow.Children.Add(new TextBlock { Text = "多心愿进度", FontSize = 12.5, Foreground = subInkBrush, VerticalAlignment = VerticalAlignment.Center });
            wishAllocation = new ComboBox
            {
                Height = 34, MinWidth = 128, FontSize = 13,
                Background = inputBackgroundBrush, Foreground = inkBrush,
                BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Left
            };
            wishAllocation.Items.Add(new ComboBoxItem { Content = "依次完成", Tag = "sequential" });
            wishAllocation.Items.Add(new ComboBoxItem { Content = "平均分配", Tag = "split" });
            wishAllocation.SelectedIndex = current.WishAllocation == "split" ? 1 : 0;
            ToolTipService.SetToolTip(wishAllocation, "依次完成：总进度池依次填满前面的心愿；平均分配：总进度池平均分到每个心愿");
            Grid.SetColumn(wishAllocation, 1); allocationRow.Children.Add(wishAllocation);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            wishCount = new TextBlock { FontSize = 12.5, Foreground = subInkBrush, VerticalAlignment = VerticalAlignment.Center };
            var accentTint = new SolidColorBrush(Windows.UI.Color.FromArgb(28, 0, 122, 255));
            var accentTintHover = new SolidColorBrush(Windows.UI.Color.FromArgb(44, 0, 122, 255));
            var accentTintPressed = new SolidColorBrush(Windows.UI.Color.FromArgb(60, 0, 122, 255));
            var accentTintDisabled = new SolidColorBrush(Windows.UI.Color.FromArgb(14, 0, 122, 255));
            wishAdd = new Button
            {
                Content = new FontIcon { Glyph = "\uE710", FontSize = 14 },
                Width = 32, Height = 32, MinWidth = 0, Padding = new Thickness(0),
                CornerRadius = new CornerRadius(10),
                Background = accentTint,
                Foreground = accentBlue,
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center
            };
            wishAdd.Resources["ButtonBackgroundPointerOver"] = accentTintHover;
            wishAdd.Resources["ButtonBackgroundPressed"] = accentTintPressed;
            wishAdd.Resources["ButtonBackgroundDisabled"] = accentTintDisabled;
            wishAdd.Resources["ButtonForegroundPointerOver"] = accentBlue;
            wishAdd.Resources["ButtonForegroundPressed"] = accentBlue;
            wishAdd.Resources["ButtonForegroundDisabled"] = subInkBrush;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(wishAdd, "添加心愿");
            ToolTipService.SetToolTip(wishAdd, "添加一个新的小心愿");
            wishAdd.Click += (_, __) => { if (wishRows.Count < OffWorkWidget.Logic.MaxWishes) AddWishRow(new OffWorkWidget.WishEntry(), blank: true); };
            actions.Children.Add(wishCount); actions.Children.Add(wishAdd);
            Grid.SetColumn(actions, 2); allocationRow.Children.Add(actions);
            details.Children.Add(allocationRow);
            var labels = new Grid { ColumnSpacing = 6 };
            labels.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.2, GridUnitType.Star) });
            labels.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
            labels.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
            labels.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            string[] labelText = { "心愿名称", "目标（元）", "已攒（元）" };
            for (int i = 0; i < 3; i++)
            {
                var label = new TextBlock { Text = labelText[i], FontSize = 12.5, LineHeight = 18, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, Foreground = subInkBrush, Margin = new Thickness(8, 0, 0, 4) };
                Grid.SetColumn(label, i); labels.Children.Add(label);
            }
            details.Children.Add(labels);
            wishRowsHost = new StackPanel { Spacing = 12 };
            details.Children.Add(wishRowsHost);
            panel.Children.Add(wishDetailsHost);
            card.Child = panel;

            OffWorkWidget.Logic.NormalizeWishes(current);
            achievedWishKeys.Clear();
            if (current.Wishes.Count > 0)
            {
                decimal pool = OffWorkWidget.Logic.WishPool(DateTime.Now, current);
                var progress = OffWorkWidget.Logic.AllocateWishProgress(current.Wishes, current.WishAllocation, pool);
                for (int i = 0; i < current.Wishes.Count && i < progress.Length; i++)
                {
                    var wish = current.Wishes[i];
                    if (wish.Target > 0 && progress[i] >= wish.Target - .005m) achievedWishKeys.Add(WishKey(wish));
                }
            }
            foreach (var wish in current.Wishes) AddWishRow(wish);
            UpdateWishAddState();
            return card;
        }

        void AddWishRow(OffWorkWidget.WishEntry wish, bool blank = false)
        {
            if (wishRows.Count >= OffWorkWidget.Logic.MaxWishes) return;
            var row = new OffWorkWidget.WishEntry { Id = wish.Id, Name = wish.Name ?? "", Target = wish.Target, Saved = wish.Saved };
            var grid = new Grid { ColumnSpacing = 6 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(2.2, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.3, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            var editor = new WishRowEditor
            {
                Id = row.Id,
                Name = CreateInputBox(blank ? "" : row.Name),
                Target = CreateInputBox(blank ? "" : row.Target.ToString(CultureInfo.InvariantCulture)),
                Saved = CreateInputBox(blank ? "" : row.Saved.ToString(CultureInfo.InvariantCulture))
            };
            foreach (var box in new[] { editor.Name, editor.Target, editor.Saved })
            {
                box.MinWidth = 0;
                box.MinHeight = 40;
                box.FontSize = 15;
                box.Padding = new Thickness(9, 7, 9, 7);
            }
            editor.Name.MaxLength = 8;
            int number = wishRows.Count + 1;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(editor.Name, "心愿名称 " + number);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(editor.Target, "目标金额 " + number + "，元");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(editor.Saved, "已攒金额 " + number + "，元");
            grid.Children.Add(InputFocusShadow.Wrap(editor.Name));
            var targetEditor = InputFocusShadow.Wrap(editor.Target);
            var savedEditor = InputFocusShadow.Wrap(editor.Saved);
            Grid.SetColumn(targetEditor, 1); grid.Children.Add(targetEditor);
            Grid.SetColumn(savedEditor, 2); grid.Children.Add(savedEditor);
            UiTypography.Apply(grid, root.ActualTheme == ElementTheme.Dark);
            editor.Delete = new Button
            {
                Content = new FontIcon { Glyph = "\uE74D", FontSize = 12 },
                Width = 28, Height = 28, MinWidth = 0, Padding = new Thickness(0),
                CornerRadius = new CornerRadius(7),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Foreground = subInkBrush,
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center
            };
            editor.Delete.Resources["ButtonBackgroundPointerOver"] = timeHoverBrush;
            editor.Delete.Resources["ButtonBackgroundPressed"] = timePressedBrush;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(editor.Delete, "删除心愿 " + number);
            ToolTipService.SetToolTip(editor.Delete, "删除这个心愿");
            editor.Delete.Click += (_, __) =>
            {
                wishRows.Remove(editor);
                wishRowsHost.Children.Remove(editor.Card);
                RenumberWishRows();
                UpdateWishAddState();
            };
            Grid.SetColumn(editor.Delete, 3); grid.Children.Add(editor.Delete);
            var rowContainer = new StackPanel { Spacing = 3 };
            rowContainer.Children.Add(grid);
            if (!blank && achievedWishKeys.Contains(WishKey(wish)))
            {
                editor.Status = new TextBlock
                {
                    Text = "已达成", FontSize = 11.5, Foreground = accentBlue,
                    Margin = new Thickness(9, 0, 0, 0), IsTextScaleFactorEnabled = false
                };
                rowContainer.Children.Add(editor.Status);
            }
            editor.Card = rowContainer;
            wishRows.Add(editor);
            wishRowsHost.Children.Add(editor.Card);
            RenumberWishRows();
            UpdateWishAddState();
        }

        void RenumberWishRows()
        {
            for (int index = 0; index < wishRows.Count; index++)
            {
                var row = wishRows[index];
                int number = index + 1;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row.Name, "心愿名称 " + number);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row.Target, "目标金额 " + number + "，元");
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row.Saved, "已攒金额 " + number + "，元");
                if (row.Delete != null)
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row.Delete, "删除心愿 " + number);
            }
        }

        void UpdateWishAddState()
        {
            if (wishAdd == null) return;
            wishAdd.IsEnabled = wishRows.Count < OffWorkWidget.Logic.MaxWishes;
            if (wishCount != null) wishCount.Text = wishRows.Count + "/" + OffWorkWidget.Logic.MaxWishes;
            if (wishSummary != null)
                wishSummary.Text = wishRows.Count == 0 ? "暂无心愿" : "共 " + wishRows.Count + " 个心愿";
            ToolTipService.SetToolTip(wishAdd, wishAdd.IsEnabled ? "添加一个新的小心愿" : "最多添加 8 个小心愿");
        }

        Border CreateChevronSurface(Button owner, Grid icon)
        {
            var surface = new Border
            {
                Width = 24, Height = 24, CornerRadius = new CornerRadius(12),
                Background = eyeGlassBrush, Child = icon
            };
            owner.PointerEntered += (_, __) => surface.Background = chipHoverBrush;
            owner.PointerExited += (_, __) => surface.Background = eyeGlassBrush;
            owner.Click += (_, __) => PopSpringElement(surface);
            return surface;
        }

        Grid CreateChevron(double angle = 0)
        {
            var icon = new Grid { Width = 24, Height = 24, VerticalAlignment = VerticalAlignment.Center, RenderTransformOrigin = new Windows.Foundation.Point(.5, .5), RenderTransform = new RotateTransform { Angle = angle }, IsHitTestVisible = false };
            icon.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
            {
                Width = 12, Height = 12, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry), "M4,2 L8,6 L4,10"),
                Stroke = subInkBrush, StrokeThickness = 1.6, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
            });
            return icon;
        }

        UIElement CreateAccordionHeader(string titleText, out Grid chevron, Action onToggle, int summaryIndex)
        {
            var btn = new Button
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0),
                Padding = new Thickness(12, 12, 12, 12), Margin = new Thickness(4),
                CornerRadius = new CornerRadius(12)
            };
            var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            btn.Resources["ButtonBackgroundPointerOver"] = transparent;
            btn.Resources["ButtonBackgroundPressed"] = transparent;
            var grid = new Grid();
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

            var title = new TextBlock { Text = titleText, FontSize = 14, LineHeight = 24, LineStackingStrategy = LineStackingStrategy.BlockLineHeight, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center };
            chevron = CreateChevron();
            var chevronSurface = CreateChevronSurface(btn, chevron);

            var labels = new StackPanel { Spacing = 2 };
            labels.Children.Add(title);
            var summary = new TextBlock { FontSize = 12, Foreground = subInkBrush, TextTrimming = TextTrimming.CharacterEllipsis, Height = 18 };
            accordionSummaries[summaryIndex] = summary;
            labels.Children.Add(summary);
            Grid.SetColumn(labels, 0); grid.Children.Add(labels);
            Grid.SetColumn(chevronSurface, 1); grid.Children.Add(chevronSurface);
            btn.Content = grid;
            btn.Click += (_, __) => onToggle();
            return btn;
        }

        void EnsureAccordionExpanded(int index)
        {
            if (index == 2 ? !workSectionExpanded : expandedAccordion != index) ToggleAccordion(index);
        }

        void ToggleAccordion(int index)
        {
            if (index == 2) workSectionExpanded = !workSectionExpanded;
            else expandedAccordion = expandedAccordion == index ? 0 : index;
            for (int i = 0; i < 3; i++)
            {
                accordionStart[i] = accordionProgress[i];
                accordionTarget[i] = (i == 1 ? workSectionExpanded : expandedAccordion == i + 1) ? 1 : 0;
            }
            accordionClock.Restart();
            if (!animatingAccordion) { animatingAccordion = true; CompositionTarget.Rendering += AnimateAccordion; }
            AnimateAccordion(null, null!);
        }

        void UpdateAccordionChrome()
        {
            if (accordionSummaries.All(summary => summary != null))
            {
                string mode = scheduleMode == "double" ? "双休" : scheduleMode == "single" ? "单休" : scheduleMode == "alternating" ? "大小周" : "自定义";
                accordionSummaries[1]!.Text = FormatTime(startTime).Replace(" ", "") + "–" + FormatTime(endTime).Replace(" ", "") + " · " + mode;
                accordionSummaries[0]!.Text = "金额保护 · 每月 " + payDay.Text + " 日发薪";
                var reminders = new List<string>();
                if (water.IsOn) reminders.Add("喝水 " + FormatReminderInterval(waterMinutes));
                if (walk.IsOn) reminders.Add("活动 " + FormatReminderInterval(walkMinutes));
                accordionSummaries[2]!.Text = reminders.Count == 0 ? "提醒已关闭" : string.Join(" · ", reminders);
            }
            for (int i = 0; i < 3; i++)
            {
                accordionCards[i].CornerRadius = new CornerRadius(18);
                accordionCards[i].Margin = new Thickness(0, 0, 0, 10);
                if (accordionSummaries[i] is TextBlock summary)
                {
                    summary.Height = 18 * (1 - accordionProgress[i]);
                    summary.Opacity = 1 - accordionProgress[i];
                }
            }
        }
        void AnimateAccordion(object? sender, object args)
        {
            bool enabled = animationSettings.AnimationsEnabled;
            double position = enabled ? Math.Clamp(accordionClock.Elapsed.TotalMilliseconds / 260, 0, 1) : 1;
            double eased = position * position * (3 - 2 * position);
            var contents = new[] { incomeContent, restContent, careContent };
            var arrows = new[] { incomeChevron, restChevron, careChevron };
            for (int i = 0; i < 3; i++)
            {
                double progress = accordionStart[i] + (accordionTarget[i] - accordionStart[i]) * eased;
                accordionProgress[i] = progress;
                var content = contents[i]; var inner = (Border)content.Child;
                double width = Math.Max(1, form.ActualWidth - 32);
                ((FrameworkElement)inner.Child).Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
                double height = ((FrameworkElement)inner.Child).DesiredSize.Height + inner.Padding.Top + inner.Padding.Bottom;
                content.Visibility = progress > 0 || accordionTarget[i] > 0 ? Visibility.Visible : Visibility.Collapsed;
                inner.Height = height;
                content.Height = height * progress;
                content.Opacity = progress;
                content.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, form.ActualWidth), height * progress) };
                arrows[i].RenderTransformOrigin = new Windows.Foundation.Point(.5, .5);
                arrows[i].RenderTransform = new RotateTransform { Angle = progress * 90 };
                if (position >= 1)
                {
                    content.Height = double.NaN; inner.Height = double.NaN; content.Clip = null;
                    content.Visibility = accordionTarget[i] > 0 ? Visibility.Visible : Visibility.Collapsed;
                }
            }
            UpdateAccordionChrome();
            if (position >= 1) { CompositionTarget.Rendering -= AnimateAccordion; accordionClock.Stop(); animatingAccordion = false; }
        }

        void ToggleWishDetails(bool show)
        {
            if (wishDetailsHost == null) return;
            if (wishDetailsHost.XamlRoot == null)
            {
                wishDetailsProgress = wishDetailsTarget = wishDetailsStart = show ? 1 : 0;
                wishDetailsHost.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
                return;
            }
            wishDetailsStart = wishDetailsProgress;
            wishDetailsTarget = show ? 1 : 0;
            wishDetailsHost.Visibility = Visibility.Visible;
            wishDetailsClock.Restart();
            if (!animatingWishDetails) { animatingWishDetails = true; CompositionTarget.Rendering += AnimateWishDetails; }
            AnimateWishDetails(null, null!);
        }

        void AnimateWishDetails(object? sender, object args)
        {
            bool enabled = animationSettings.AnimationsEnabled;
            double position = enabled ? Math.Clamp(wishDetailsClock.Elapsed.TotalMilliseconds / 260, 0, 1) : 1;
            double eased = position * position * (3 - 2 * position);
            double progress = wishDetailsStart + (wishDetailsTarget - wishDetailsStart) * eased;
            wishDetailsProgress = progress;
            double width = Math.Max(1, form.ActualWidth - 32);
            wishDetails.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
            double height = Math.Max(0, wishDetails.DesiredSize.Height) * progress;
            wishDetailsHost.Height = height;
            wishDetailsHost.Opacity = progress;
            wishDetailsHost.Clip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, width, height) };
            if (position >= 1)
            {
                wishDetailsHost.Height = double.NaN; wishDetailsHost.Clip = null;
                wishDetailsHost.Opacity = 1;
                wishDetailsHost.Visibility = wishDetailsTarget > 0 ? Visibility.Visible : Visibility.Collapsed;
                CompositionTarget.Rendering -= AnimateWishDetails; wishDetailsClock.Stop(); animatingWishDetails = false;
            }
        }

        void BuildDesktopLayoutCard()
        {
            // 3. 宠物与外观 (independent card)
            var appearanceBody = new StackPanel { Spacing = 14 };
            var petRow = new Grid();
            petRow.ColumnDefinitions.Add(new ColumnDefinition());
            petRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            petRow.Children.Add(new TextBlock { Text = "桌面宠物", FontSize = 13, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center });
            Grid.SetColumn(petSelector, 1); petRow.Children.Add(petSelector);
            appearanceBody.Children.Add(petRow);
            appearanceBody.Children.Add(new Border { Height = 1, Background = dividerBrush });
            var compactRow = new Grid();
            compactRow.ColumnDefinitions.Add(new ColumnDefinition());
            compactRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var compactLabels = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            compactCardLabels = compactLabels;
            compactLabels.Children.Add(new TextBlock { Text = "无宠物时缩短卡片", FontSize = 13, Foreground = inkBrush });
            compactCardSubtitle = new TextBlock { FontSize = 11, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap };
            compactLabels.Children.Add(compactCardSubtitle);
            compactRow.Children.Add(compactLabels);
            compactCardWithoutPet = CreateGreenSwitch(current.CompactCardWithoutPet);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(compactCardWithoutPet, "无宠物时缩短卡片");
            ToolTipService.SetToolTip(compactCardWithoutPet, "关闭后，无宠物时保持原卡片长度");
            compactCardWithoutPet.Toggled += (_, __) =>
            {
                if (petId == "none") previewCompactCardWithoutPet?.Invoke(compactCardWithoutPet.IsOn);
            };
            Grid.SetColumn(compactCardWithoutPet, 1); compactRow.Children.Add(compactCardWithoutPet);
            appearanceBody.Children.Add(compactRow);
            SyncCompactCardWithoutPetState();
            appearanceBody.Children.Add(new Border { Height = 1, Background = dividerBrush });
            var statsCardRow = new Grid();
            statsCardRow.ColumnDefinitions.Add(new ColumnDefinition());
            statsCardRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            statsCardRow.Children.Add(new TextBlock { Text = "显示底部信息卡片", FontSize = 13, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center });
            showStatsCardSwitch = CreateGreenSwitch(current.ShowStatsCard);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(showStatsCardSwitch, "显示底部信息卡片");
            ToolTipService.SetToolTip(showStatsCardSwitch, "关闭后隐藏底部毛玻璃卡片");
            showStatsCardSwitch.Toggled += (_, __) => previewShowStatsCard?.Invoke(showStatsCardSwitch.IsOn);
            Grid.SetColumn(showStatsCardSwitch, 1); statsCardRow.Children.Add(showStatsCardSwitch);
            appearanceBody.Children.Add(statsCardRow);
            appearanceBody.Children.Add(new Border { Height = 1, Background = dividerBrush });
            appearanceBody.Children.Add(CreateScaleRuler());
            // Group 3: 自定义目标 + 我的心愿 + 宠物与外观 + 金币商城 (one clean iOS inset-grouped card)
            var group2Stack = new StackPanel();
            group2Stack.Children.Add(BuildCustomGoalRow());
            group2Stack.Children.Add(new Border { Height = 1, Background = dividerBrush, Margin = new Thickness(16, 0, 16, 0) });
            if (wishGroupRow != null)
            {
                group2Stack.Children.Add(wishGroupRow);
                group2Stack.Children.Add(new Border { Height = 1, Background = dividerBrush, Margin = new Thickness(16, 0, 16, 0) });
            }
            appearanceSummaryText = new TextBlock { FontSize = 12, Foreground = subInkBrush, TextTrimming = TextTrimming.CharacterEllipsis, Height = 18 };
            group2Stack.Children.Add(new Border
            {
                Padding = new Thickness(16, 12, 16, 12),
                Child = CreateOptionsSection("宠物与外观", appearanceBody, null, appearanceSummaryText)
            });
            UpdateAppearanceSummary();
            group2Stack.Children.Add(new Border { Height = 1, Background = dividerBrush, Margin = new Thickness(16, 0, 16, 0) });

            shopSummaryText = new TextBlock { FontSize = 12, Foreground = subInkBrush, TextTrimming = TextTrimming.CharacterEllipsis, Height = 18 };
            var shopBody = new Border();
            void RefreshCollapsedShop()
            {
                if (!DispatcherQueue.HasThreadAccess) { DispatcherQueue.TryEnqueue(RefreshCollapsedShop); return; }
                if (windowClosed || shopBody.Child != null) return;
                try
                {
                    int selected = privacy.SelectedEffect;
                    var effect = Array.Find(effects, e => e.Id == selected) ?? effects[0];
                    shopSummaryText.Text = $"可用 {privacy.CoinBalance.ToString("N0", CultureInfo.InvariantCulture)} 金币 · {effect.Name}";
                }
                catch (IOException ex) { Debug.WriteLine("无法读取金币商城：" + ex.Message); }
            }
            void OpenShop()
            {
                if (shopBody.Child == null)
                {
                    shopBody.Child = BuildEffectShop();
                    privacy.BalanceChanged -= RefreshCollapsedShop;
                    UpdateStealthLinkages();
                }
                refreshEffectShop?.Invoke();
            }
            group2Stack.Children.Add(new Border
            {
                Padding = new Thickness(16, 12, 16, 12),
                Child = CreateOptionsSection("金币商城", shopBody, OpenShop, shopSummaryText)
            });
            RefreshCollapsedShop();
            privacy.BalanceChanged += RefreshCollapsedShop;
            Closed += (_, __) => privacy.BalanceChanged -= RefreshCollapsedShop;

            var group2Card = CreateCardBorder(new Thickness(0));
            group2Card.Child = group2Stack;
            form.Children.Add(new TextBlock { Text = "陪伴", FontSize = 11.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, CharacterSpacing = 25, Foreground = subInkBrush, Margin = new Thickness(8, 12, 0, 5) });
            form.Children.Add(group2Card);

            // Group 3: 使用偏好 & 关于 (system behavior)
            var group3Stack = new StackPanel();
            appearanceOptions = new StackPanel { Spacing = 0 };
            group3Stack.Children.Add(new Border { Padding = new Thickness(16, 12, 16, 12), Child = appearanceOptions });
            group3Stack.Children.Add(new Border { Height = 1, Background = dividerBrush, Margin = new Thickness(16, 0, 16, 0) });
            group3Stack.Children.Add(new Border { Padding = new Thickness(16, 12, 16, 12), Child = BuildAboutSection() });

            var group3Card = CreateCardBorder(new Thickness(0));
            group3Card.Margin = new Thickness(0);
            group3Card.Child = group3Stack;
            form.Children.Add(new TextBlock { Text = "系统", FontSize = 11.5, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, CharacterSpacing = 25, Foreground = subInkBrush, Margin = new Thickness(8, 12, 0, 5) });
            form.Children.Add(group3Card);
        }
        static string FormatReleaseNotes(string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "包含功能改进与问题修复。";
            var lines = raw.Replace("\r\n", "\n").Split('\n');
            var cleaned = new List<string>(lines.Length);
            foreach (string rawLine in lines)
            {
                string line = rawLine.Trim();
                if (string.IsNullOrEmpty(line)) continue;
                while (line.StartsWith('#')) line = line.Substring(1).TrimStart();
                line = line.Replace("**", "").Replace("__", "").Replace("`", "");
                if (line.StartsWith("- ") || line.StartsWith("* "))
                    line = "• " + line.Substring(2).TrimStart();
                if (!string.IsNullOrEmpty(line)) cleaned.Add(line);
            }
            return cleaned.Count > 0 ? string.Join(Environment.NewLine, cleaned) : "包含功能改进与问题修复。";
        }

        FrameworkElement BuildAboutSection()
        {
            var summaryText = new TextBlock { FontSize = 12, Foreground = subInkBrush, TextTrimming = TextTrimming.CharacterEllipsis };
            var body = new StackPanel { Spacing = 10 };

            // Version + manual check row (clean inset row with pill button)
            var verRow = new Grid { ColumnSpacing = 10 };
            verRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            verRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var verInfoStack = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            var verValue = new TextBlock
            {
                Text = "当前版本 " + (updateService?.CurrentVersionDisplay ?? "v1.1.23"),
                FontSize = 13, FontFamily = AppTypography.Ui, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = inkBrush
            };
            var upToDateHint = new TextBlock
            {
                Text = "已是最新版本，后台将定期低频检查",
                FontSize = 11.5, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap
            };
            verInfoStack.Children.Add(verValue);
            verInfoStack.Children.Add(upToDateHint);
            verRow.Children.Add(verInfoStack);

            var checkNowButton = new Button
            {
                Content = "检查更新", Height = 30, MinWidth = 76, Padding = new Thickness(12, 0, 12, 0),
                CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(0),
                Background = inputBackgroundBrush, Foreground = accentBlue,
                FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                VerticalAlignment = VerticalAlignment.Center
            };
            checkNowButton.Resources["ButtonBackgroundPointerOver"] = timeHoverBrush;
            checkNowButton.Resources["ButtonBackgroundPressed"] = timePressedBrush;
            checkNowButton.Click += (_, __) =>
            {
                if (updateService == null) return;
                PopSpringElement(checkNowButton);
                _ = updateService.CheckForUpdatesManuallyAsync();
            };
            Grid.SetColumn(checkNowButton, 1);
            verRow.Children.Add(checkNowButton);
            body.Children.Add(verRow);

            // New version card (shown only when AvailableUpdate != null)
            var updateCardStack = new StackPanel { Spacing = 8 };
            var updateHeaderRow = new Grid();
            updateHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            updateHeaderRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var newVersionLabel = new TextBlock
            {
                FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = accentBlue, VerticalAlignment = VerticalAlignment.Center
            };
            var sizeLabel = new TextBlock
            {
                FontSize = 11.5, FontFamily = AppTypography.Numeric,
                Foreground = subInkBrush, VerticalAlignment = VerticalAlignment.Center
            };
            Grid.SetColumn(sizeLabel, 1);
            updateHeaderRow.Children.Add(newVersionLabel);
            updateHeaderRow.Children.Add(sizeLabel);
            updateCardStack.Children.Add(updateHeaderRow);

            var notesText = new TextBlock
            {
                FontSize = 12, Foreground = inkBrush, TextWrapping = TextWrapping.Wrap,
                LineHeight = 20, Padding = new Thickness(0, 2, 8, 2)
            };
            var notesScroller = new ScrollViewer
            {
                MaxHeight = 160,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                Content = notesText
            };
            updateCardStack.Children.Add(notesScroller);

            var progressPanel = new StackPanel { Spacing = 4, Visibility = Visibility.Collapsed };
            var progressBar = new ProgressBar
            {
                Minimum = 0, Maximum = 100, Value = 0, Height = 4,
                Foreground = accentBlue
            };
            var progressRow = new Grid { ColumnSpacing = 8 };
            progressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            progressRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var progressLabel = new TextBlock
            {
                FontSize = 11.5, Foreground = subInkBrush, TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center
            };
            var cancelDownloadButton = new Button
            {
                Content = "取消", Height = 22, MinWidth = 0, Padding = new Thickness(8, 0, 8, 0),
                CornerRadius = new CornerRadius(11), BorderThickness = new Thickness(0),
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Foreground = subInkBrush, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center,
                Visibility = Visibility.Collapsed
            };
            cancelDownloadButton.Resources["ButtonBackgroundPointerOver"] = timeHoverBrush;
            cancelDownloadButton.Resources["ButtonBackgroundPressed"] = timePressedBrush;
            cancelDownloadButton.Click += (_, __) => updateService?.CancelUpdate();
            progressRow.Children.Add(progressLabel);
            Grid.SetColumn(cancelDownloadButton, 1);
            progressRow.Children.Add(cancelDownloadButton);
            progressPanel.Children.Add(progressBar);
            progressPanel.Children.Add(progressRow);
            updateCardStack.Children.Add(progressPanel);

            var updateButton = new Button
            {
                Content = "立即更新", Height = 34, HorizontalAlignment = HorizontalAlignment.Stretch,
                CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(0),
                Background = accentBlue, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold
            };
            updateButton.Resources["ButtonBackgroundPointerOver"] = updateBtnHoverBrush;
            updateButton.Resources["ButtonBackgroundPressed"] = updateBtnPressedBrush;
            updateButton.Resources["ButtonForegroundPointerOver"] = new SolidColorBrush(Microsoft.UI.Colors.White);
            updateButton.Resources["ButtonForegroundPressed"] = new SolidColorBrush(Microsoft.UI.Colors.White);
            updateButton.Click += (_, __) =>
            {
                if (updateService == null) return;
                PopSpringElement(updateButton);
                _ = updateService.StartUpdateAsync();
            };
            updateCardStack.Children.Add(updateButton);

            var updateCard = new Border
            {
                CornerRadius = new CornerRadius(12),
                Background = inputBackgroundBrush,
                Padding = new Thickness(12),
                Child = updateCardStack,
                Visibility = Visibility.Collapsed
            };
            body.Children.Add(updateCard);

            // Error & retry banner
            var errorInk = updateErrorInkBrush;
            var errorStack = new StackPanel { Spacing = 6 };
            var errorText = new TextBlock { FontSize = 12, Foreground = errorInk, TextWrapping = TextWrapping.Wrap };
            errorStack.Children.Add(errorText);
            var errorActions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8 };
            var openLogButton = new Button
            {
                Content = "查看日志", Height = 26, MinWidth = 0, Padding = new Thickness(10, 0, 10, 0),
                CornerRadius = new CornerRadius(13), BorderThickness = new Thickness(0),
                Background = inputBackgroundBrush, Foreground = inkBrush, FontSize = 11.5,
                Visibility = Visibility.Collapsed
            };
            var retryButton = new Button
            {
                Content = "重试更新", Height = 26, MinWidth = 0, Padding = new Thickness(10, 0, 10, 0),
                CornerRadius = new CornerRadius(13), BorderThickness = new Thickness(0),
                Background = inputBackgroundBrush, Foreground = accentBlue, FontSize = 11.5,
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Visibility = Visibility.Collapsed
            };
            string? currentLogPath = null;
            openLogButton.Click += (_, __) =>
            {
                if (string.IsNullOrWhiteSpace(currentLogPath)) return;
                try
                {
                    if (File.Exists(currentLogPath))
                        Process.Start(new ProcessStartInfo("explorer.exe", "/select,\"" + currentLogPath + "\"") { UseShellExecute = true });
                    else
                    {
                        string? dir = Path.GetDirectoryName(currentLogPath);
                        if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
                            Process.Start(new ProcessStartInfo("explorer.exe", "\"" + dir + "\"") { UseShellExecute = true });
                    }
                }
                catch { }
            };
            retryButton.Click += (_, __) =>
            {
                if (updateService == null) return;
                PopSpringElement(retryButton);
                _ = updateService.StartUpdateAsync();
            };
            errorActions.Children.Add(retryButton);
            errorActions.Children.Add(openLogButton);
            errorStack.Children.Add(errorActions);
            var errorBanner = new Border
            {
                CornerRadius = new CornerRadius(10),
                Background = updateErrorBgBrush,
                Padding = new Thickness(10, 8, 10, 8),
                Child = errorStack,
                Visibility = Visibility.Collapsed
            };
            body.Children.Add(errorBanner);

            void ApplySnapshot(UpdateUiSnapshot snap)
            {
                verValue.Text = "当前版本 " + snap.CurrentVersion;
                currentLogPath = snap.FailureLogPath;

                bool hasUpdate = snap.AvailableUpdate != null;
                bool checking = snap.Phase == UpdatePhase.Checking;
                bool busy = snap.Phase is UpdatePhase.Downloading or UpdatePhase.Verifying or UpdatePhase.PreparingInstall;
                bool hasError = !string.IsNullOrWhiteSpace(snap.ErrorMessage);

                if (checking)
                {
                    summaryText.Text = $"{snap.CurrentVersion} · 正在检查更新…";
                    summaryText.Foreground = accentBlue;
                }
                else if (busy && hasUpdate)
                {
                    summaryText.Text = $"正在更新至 v{snap.AvailableUpdate!.Version}…";
                    summaryText.Foreground = accentBlue;
                }
                else if (hasUpdate)
                {
                    summaryText.Text = $"{snap.CurrentVersion} · 发现新版本 v{snap.AvailableUpdate!.Version}";
                    summaryText.Foreground = accentBlue;
                }
                else if (hasError)
                {
                    summaryText.Text = $"{snap.CurrentVersion} · 检查/更新失败";
                    summaryText.Foreground = errorInk;
                }
                else
                {
                    summaryText.Text = snap.CurrentVersion;
                    summaryText.Foreground = subInkBrush;
                }

                checkNowButton.IsEnabled = !checking && !busy;
                checkNowButton.Content = checking ? "检查中…" : "检查更新";
                checkNowButton.Visibility = busy ? Visibility.Collapsed : Visibility.Visible;

                if (checking)
                {
                    upToDateHint.Text = "正在检查最新版本…";
                    upToDateHint.Visibility = Visibility.Visible;
                }
                else if (!hasUpdate && !hasError)
                {
                    upToDateHint.Text = string.IsNullOrWhiteSpace(snap.StatusMessage)
                        ? "已是最新版本，后台将定期低频检查"
                        : snap.StatusMessage;
                    upToDateHint.Visibility = Visibility.Visible;
                }
                else
                {
                    upToDateHint.Visibility = Visibility.Collapsed;
                }
                updateCard.Visibility = hasUpdate ? Visibility.Visible : Visibility.Collapsed;

                if (hasUpdate)
                {
                    var u = snap.AvailableUpdate!;
                    newVersionLabel.Text = $"发现新版本 v{u.Version}";
                    sizeLabel.Text = u.InstallerSize > 0 ? $"{u.InstallerSize / 1048576.0:0.0} MB" : "";
                    notesText.Text = FormatReleaseNotes(u.ReleaseNotes);
                    cancelDownloadButton.Visibility = snap.Phase == UpdatePhase.Downloading ? Visibility.Visible : Visibility.Collapsed;
                    progressPanel.Visibility = busy ? Visibility.Visible : Visibility.Collapsed;
                    progressBar.IsIndeterminate = snap.Phase is UpdatePhase.Verifying or UpdatePhase.PreparingInstall || (snap.Phase == UpdatePhase.Downloading && snap.DownloadProgress <= 0);
                    progressBar.Value = Math.Clamp(snap.DownloadProgress * 100.0, 0, 100);
                    progressLabel.Text = snap.StatusMessage;

                    updateButton.IsEnabled = snap.CanStartUpdate;
                    updateButton.Content = snap.Phase switch
                    {
                        UpdatePhase.Downloading => "正在下载…",
                        UpdatePhase.Verifying => "正在校验…",
                        UpdatePhase.PreparingInstall => "正在准备安装…",
                        UpdatePhase.Error => "重试更新",
                        _ => "立即更新"
                    };
                }

                errorBanner.Visibility = hasError ? Visibility.Visible : Visibility.Collapsed;
                if (hasError)
                {
                    errorText.Text = snap.ErrorMessage;
                    openLogButton.Visibility = !string.IsNullOrWhiteSpace(snap.FailureLogPath) ? Visibility.Visible : Visibility.Collapsed;
                    retryButton.Visibility = hasUpdate && snap.CanStartUpdate ? Visibility.Visible : Visibility.Collapsed;
                }

                if (headerUpdateButton != null)
                {
                    headerUpdateButton.Visibility = hasUpdate ? Visibility.Visible : Visibility.Collapsed;
                    headerUpdateButton.IsEnabled = snap.CanStartUpdate;
                    if (headerUpdateDot != null)
                        headerUpdateDot.Visibility = hasUpdate && !busy ? Visibility.Visible : Visibility.Collapsed;
                    if (headerUpdateSpin != null)
                    {
                        bool shouldSpin = hasUpdate && busy && animationSettings.AnimationsEnabled;
                        if (shouldSpin && !headerUpdateSpinning)
                        {
                            headerUpdateSpinning = true;
                            headerUpdateSpin.Begin();
                        }
                        else if (!shouldSpin && headerUpdateSpinning)
                        {
                            headerUpdateSpinning = false;
                            headerUpdateSpin.Stop();
                            if (headerUpdateRotate != null) headerUpdateRotate.Angle = 0;
                        }
                    }
                    if (hasUpdate)
                    {
                        string tip = busy
                            ? (string.IsNullOrWhiteSpace(snap.StatusMessage) ? $"正在更新至 v{snap.AvailableUpdate!.Version}…" : snap.StatusMessage)
                            : $"发现新版本 v{snap.AvailableUpdate!.Version}，点击立即更新";
                        ToolTipService.SetToolTip(headerUpdateButton, tip);
                        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(headerUpdateButton, tip);
                    }
                }
            }

            if (updateService != null)
            {
                ApplySnapshot(updateService.GetSnapshot());
                void OnStateChanged(UpdateUiSnapshot snap)
                {
                    try { DispatcherQueue.TryEnqueue(() => ApplySnapshot(snap)); } catch { }
                }
                updateService.StateChanged += OnStateChanged;
                Closed += (_, __) => updateService.StateChanged -= OnStateChanged;
            }
            else
            {
                summaryText.Text = "当前版本";
            }

            return CreateOptionsSection("关于", body, null, summaryText, null, openAction => expandAboutSection = openAction, scrollToBottomOnOpen: true);
        }

        FrameworkElement CreateScaleRuler()
        {
            var header = new Grid();
            scaleLabel = new TextBlock { Text = "挂件大小", FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center };
            var transparentScale = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            scaleReadout = new TextBox
            {
                TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch, Height = 22, MinHeight = 0, MinWidth = 0,
                Padding = new Thickness(2, 1, 2, 1), BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(11), Background = transparentScale,
                FontSize = 12.5, FontFamily = AppTypography.Numeric, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = inkBrush, IsSpellCheckEnabled = false, IsTextScaleFactorEnabled = false, UseSystemFocusVisuals = false
            };
            scaleReadout.Resources["TextControlBackground"] = transparentScale;
            scaleReadout.Resources["TextControlBackgroundPointerOver"] = timeHoverBrush;
            scaleReadout.Resources["TextControlBackgroundFocused"] = selectionBackgroundBrush;
            scaleReadout.Resources["TextControlBorderBrush"] = transparentScale;
            scaleReadout.Resources["TextControlBorderBrushPointerOver"] = transparentScale;
            scaleReadout.Resources["TextControlBorderBrushFocused"] = accentBlue;
            scaleReadout.Resources["TextControlBorderThemeThickness"] = new Thickness(0);
            scaleReadout.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(1.25);
            scaleReadout.Loaded += (_, __) => HideTextBoxClearButton(scaleReadout);
            scaleReadout.Resources["TextControlForeground"] = inkBrush;
            scaleReadout.Resources["TextControlForegroundPointerOver"] = inkBrush;
            scaleReadout.Resources["TextControlForegroundFocused"] = inkBrush;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(scaleReadout, "挂件大小倍数");
            void CommitScaleInput()
            {
                editingScaleReadout = false;
                string raw = (scaleReadout.Text ?? "").Trim().Replace("×", "").Replace("x", "").Replace("X", "").Trim();
                if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsed))
                {
                    double clamped = Math.Clamp(parsed, .5, 1.5);
                    double snapped = Math.Round(clamped * 50.0) / 50.0;
                    scale.Value = snapped;
                }
                scaleReadout.Text = scale.Value.ToString("0.0#", CultureInfo.InvariantCulture) + "×";
            }
            scaleReadout.GotFocus += (_, __) =>
            {
                editingScaleReadout = true;
                scaleReadout.Text = scale.Value.ToString("0.0#", CultureInfo.InvariantCulture);
                scaleReadout.SelectAll();
            };
            scaleReadout.LostFocus += (_, __) => CommitScaleInput();
            scaleReadout.KeyDown += (_, e) =>
            {
                if (e.Key == Windows.System.VirtualKey.Enter)
                {
                    CommitScaleInput();
                    scale.Focus(FocusState.Programmatic);
                    e.Handled = true;
                }
                else if (e.Key == Windows.System.VirtualKey.Escape)
                {
                    editingScaleReadout = false;
                    scaleReadout.Text = scale.Value.ToString("0.0#", CultureInfo.InvariantCulture) + "×";
                    scale.Focus(FocusState.Programmatic);
                    e.Handled = true;
                }
            };
            header.Children.Add(scaleLabel);
            var band = new Grid { Height = 54 };
            scaleRuler = new Canvas { IsHitTestVisible = false };
            for (int i = 0; i <= 50; i++)
            {
                var tick = new Border { CornerRadius = new CornerRadius(1), Background = subInkBrush };
                scaleTicks.Add(tick); scaleRuler.Children.Add(tick);
            }
            scaleIndicator = new Border { Width = 2, Height = 24, CornerRadius = new CornerRadius(1), Background = inkBrush, IsHitTestVisible = false };
            scaleRuler.Children.Add(scaleIndicator);
            var badgeCanvas = new Canvas();
            scaleReadoutBadge = new Border
            {
                Width = 56, Height = 22, CornerRadius = new CornerRadius(11),
                Background = inputBackgroundBrush, Child = scaleReadout
            };
            badgeCanvas.Children.Add(scaleReadoutBadge);
            scale = new Slider
            {
                Minimum = .5, Maximum = 1.5, StepFrequency = .02, SmallChange = .02, LargeChange = .5,
                Value = Math.Clamp(current.Scale, .5, 1.5), Height = 34, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(0, 0, 0, 0), Padding = new Thickness(0),
                IsThumbToolTipEnabled = false, UseSystemFocusVisuals = false, Opacity = .001
            };
            // Keep the native keyboard/accessibility range. A separate pointer
            // surface delays edits until tap release or a locked horizontal drag.
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(scale, "桌面布局大小");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(scale, "范围0.5至1.5倍，每格0.02倍；横向拖动或点击刻度调整，左右方向键微调；滚轮和纵向拖动滚动页面。");
            scale.ValueChanged += (_, __) =>
            {
                if (settingScaleFromPointer) return;
                scaleDragValue = null;
                UpdateScaleRuler();
                previewScale?.Invoke(scale.Value);
            };
            scaleInput = new Grid
            {
                Height = 30, VerticalAlignment = VerticalAlignment.Top,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                ManipulationMode = ManipulationModes.None
            };
            scaleInput.PointerPressed += OnScalePointerPressed;
            scaleInput.PointerMoved += OnScalePointerMoved;
            scaleInput.PointerReleased += OnScalePointerReleased;
            scaleInput.PointerCanceled += (_, __) => CancelScaleGesture();
            scaleInput.PointerCaptureLost += (_, __) => CancelScaleGesture();
            // No wheel handler here: wheel events bubble to the page ScrollViewer.
            band.Children.Add(scaleRuler); band.Children.Add(scale); band.Children.Add(scaleInput); band.Children.Add(badgeCanvas);
            var body = new StackPanel { Spacing = 6 }; body.Children.Add(header); body.Children.Add(band);
            var frame = new Border { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), CornerRadius = new CornerRadius(8), Padding = new Thickness(0), BorderThickness = new Thickness(1), BorderBrush = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Child = body };
            band.SizeChanged += (_, __) => UpdateScaleRuler();
            UpdateScaleRuler();
            return frame;
        }

        void OnScalePointerPressed(object sender, PointerRoutedEventArgs e)
        {
            if (scalePointerId.HasValue || !e.GetCurrentPoint(scaleInput).Properties.IsLeftButtonPressed) return;
            scale.Focus(FocusState.Pointer);
            if (!scaleInput.CapturePointer(e.Pointer)) return;
            scalePointerId = e.Pointer.PointerId;
            scaleGestureStart = e.GetCurrentPoint(windowSurface).Position;
            scaleGestureStartX = e.GetCurrentPoint(scaleInput).Position.X;
            scaleGestureScrollStart = settingsScroll.VerticalOffset;
            scaleGestureDirection = ScaleGestureDirection.Pending;
            scaleGestureMoved = false;
            e.Handled = true;
        }

        void UpdateScaleGesture(Windows.Foundation.Point position)
        {
            double dx = position.X - scaleGestureStart.X, dy = position.Y - scaleGestureStart.Y;
            double ax = Math.Abs(dx), ay = Math.Abs(dy);
            if (Math.Max(ax, ay) >= 8) scaleGestureMoved = true;
            if (scaleGestureDirection == ScaleGestureDirection.Pending && scaleGestureMoved)
            {
                if (ax >= 8 && ax > ay * 1.25) scaleGestureDirection = ScaleGestureDirection.Horizontal;
                else if (ay >= 8 && ay > ax * 1.25) scaleGestureDirection = ScaleGestureDirection.Vertical;
            }
            if (scaleGestureDirection == ScaleGestureDirection.Horizontal)
                QueueScaleFromPosition(scaleGestureStartX + dx);
            else if (scaleGestureDirection == ScaleGestureDirection.Vertical)
                settingsScroll.ChangeView(null, scaleGestureScrollStart - dy, null, true);
        }

        void QueueScaleFromPosition(double x)
        {
            pendingScaleX = x;
            if (scalePositionQueued) return;
            scalePositionQueued = true;
            CompositionTarget.Rendering += ApplyPendingScalePosition;
        }

        void ApplyPendingScalePosition(object? sender, object args)
        {
            CompositionTarget.Rendering -= ApplyPendingScalePosition;
            scalePositionQueued = false;
            double? x = pendingScaleX;
            pendingScaleX = null;
            if (x.HasValue) SetScaleFromPosition(x.Value);
        }

        void CancelScaleGesture()
        {
            scalePointerId = null;
            pendingScaleX = null;
            scalePositionQueued = false;
            CompositionTarget.Rendering -= ApplyPendingScalePosition;
            FinishScaleDrag();
        }

        void FinishScaleDrag()
        {
            if (!scaleDragValue.HasValue) return;
            scaleDragValue = null;
            UpdateScaleRuler();
            previewScale?.Invoke(scale.Value);
        }

        void SetScaleFromPosition(double x)
        {
            double span = scaleInput.ActualWidth - 24;
            if (span <= 0) return;
            double value = scale.Minimum + Math.Clamp((x - 12) / span, 0, 1) * (scale.Maximum - scale.Minimum);
            // Render the latest pointer position continuously; only the stored draft snaps.
            scaleDragValue = value;
            settingScaleFromPointer = true;
            try
            {
                scale.Value = Math.Clamp(Math.Round(value / scale.StepFrequency, MidpointRounding.AwayFromZero) * scale.StepFrequency,
                    scale.Minimum, scale.Maximum);
            }
            finally { settingScaleFromPointer = false; }
            UpdateScaleRuler();
            previewScale?.Invoke(value);
        }

        void OnScalePointerMoved(object sender, PointerRoutedEventArgs e)
        {
            if (scalePointerId != e.Pointer.PointerId) return;
            UpdateScaleGesture(e.GetCurrentPoint(windowSurface).Position);
            e.Handled = true;
        }

        void OnScalePointerReleased(object sender, PointerRoutedEventArgs e)
        {
            if (scalePointerId != e.Pointer.PointerId) return;
            UpdateScaleGesture(e.GetCurrentPoint(windowSurface).Position);
            ApplyPendingScalePosition(null, null!);
            if (!scaleGestureMoved) SetScaleFromPosition(e.GetCurrentPoint(scaleInput).Position.X);
            FinishScaleDrag();
            scalePointerId = null;
            scaleInput.ReleasePointerCapture(e.Pointer);
            e.Handled = true;
        }

        void UpdateScaleRuler()
        {
            if (scale == null || scaleRuler == null) return;
            if (!editingScaleReadout) scaleReadout.Text = scale.Value.ToString("0.0#", CultureInfo.InvariantCulture) + "×"; UpdateAppearanceSummary();
            double width = scaleRuler.ActualWidth;
            if (width <= 24) return;
            double selected = ((scaleDragValue ?? scale.Value) - .5) / .02;
            for (int i = 0; i < scaleTicks.Count; i++)
            {
                bool major = i % 25 == 0, medium = i % 5 == 0;
                double distance = i - selected;
                double proximity = Math.Max(0, 1 - Math.Abs(distance) / 4);
                proximity = proximity * proximity * (3 - 2 * proximity);
                var tick = scaleTicks[i];
                tick.Visibility = Visibility.Visible;
                tick.Height = Math.Max(major ? 12 : medium ? 7 : 5, 5 + 15 * proximity);
                tick.Width = Math.Max(major ? 1.2 : .9, .9 + .35 * proximity);
                tick.Background = subInkBrush;
                tick.Opacity = Math.Max(major ? .5 : medium ? .34 : .22, .22 + .38 * proximity);
                Canvas.SetLeft(tick, 12 + (width - 24) * i / 50 - tick.Width / 2);
                Canvas.SetTop(tick, 24 - tick.Height);
            }
            double selectedX = 12 + (width - 24) * selected / 50;
            Canvas.SetLeft(scaleIndicator, selectedX - scaleIndicator.Width / 2);
            Canvas.SetTop(scaleIndicator, 0);
            Canvas.SetLeft(scaleReadoutBadge, Math.Clamp(selectedX - 28, 0, Math.Max(0, width - 56)));
            Canvas.SetTop(scaleReadoutBadge, 30);
        }

        FrameworkElement BuildIncomeContent()
        {
            var panel = new StackPanel { Spacing = 10 };

            var grid = new Grid { ColumnSpacing = 12, RowSpacing = 10 };
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            grid.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            for (int i = 0; i < 3; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var salaryHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            salaryHeader.Children.Add(new TextBlock { Text = "月薪（元）", FontSize = 14, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center });

            var eyeBtn = new Button
            {
                Width = 24, Height = 24, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
                Background = eyeGlassBrush, Foreground = subInkBrush,
                BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(12),
                VerticalAlignment = VerticalAlignment.Center
            };
            salaryVisibilityIcon = new FontIcon
            {
                FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 14, IsTextScaleFactorEnabled = false,
                Glyph = salaryAuthorized ? "\uE890" : "\uED1A", Foreground = subInkBrush
            };
            eyeBtn.Content = salaryVisibilityIcon;
            eyeBtn.Resources["ButtonBackgroundPointerOver"] = chipHoverBrush;
            eyeBtn.Resources["ButtonBackgroundPressed"] = chipHoverBrush;
            eyeBtn.Resources["ButtonForegroundPointerOver"] = inkBrush;
            eyeBtn.Resources["ButtonForegroundPressed"] = inkBrush;
            eyeBtn.Click += async (_, __) =>
            {
                PopSpringElement(eyeBtn);
                if (salaryAuthorized)
                {
                    salaryDraft = salary.Text;
                    LockSalaryEditor(false);
                }
                else await RequestUnlockSalary();
            };
            salaryHeader.Children.Add(eyeBtn);
            grid.Children.Add(salaryHeader);

            salary = CreateInputBox("****", true);
            salary.GotFocus += async (_, __) => { if (!salaryAuthorized) await RequestUnlockSalary(); };
            salary.Width = 136;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(salary, "月薪，元");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(eyeBtn, "显示或隐藏月薪");
            var salaryEditor = InputFocusShadow.Wrap(salary);
            Grid.SetColumn(salaryEditor, 1); grid.Children.Add(salaryEditor);

            var daysLabel = new TextBlock { Text = "计薪天数", FontSize = 14, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center };
            workDays = CreateInputBox(current.WorkDays.ToString(CultureInfo.InvariantCulture));
            workDays.Width = 136;
            ToolTipService.SetToolTip(workDays, "每月计薪天数，支持小数");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(workDays, "每月计薪天数");
            Grid.SetRow(daysLabel, 1); grid.Children.Add(daysLabel);
            var daysEditor = InputFocusShadow.Wrap(workDays);
            Grid.SetRow(daysEditor, 1); Grid.SetColumn(daysEditor, 1); grid.Children.Add(daysEditor);

            var payLabel = new TextBlock { Text = "每月发薪日", FontSize = 14, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center };
            payDay = CreateInputBox(current.PayDay.ToString(CultureInfo.InvariantCulture));
            payDay.Width = 136; payDay.PlaceholderText = "1–31";
            ToolTipService.SetToolTip(payDay, "每月发薪日期，填写1–31");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(payDay, "每月发薪日，1至31");
            Grid.SetRow(payLabel, 2); grid.Children.Add(payLabel);
            var paydayEditor = InputFocusShadow.Wrap(payDay);
            Grid.SetRow(paydayEditor, 2); Grid.SetColumn(paydayEditor, 1); grid.Children.Add(paydayEditor);

            panel.Children.Add(grid);

            panel.Children.Add(new Border { Height = 1, Background = dividerBrush, Margin = new Thickness(0, 6, 0, 4) });

            panel.Children.Add(new TextBlock { Text = "隐私保护", FontSize = 12, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = subInkBrush, Margin = new Thickness(0, 2, 0, 2) });

            var layoutRow = new Grid { ColumnSpacing = 12 };
            layoutRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            layoutRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var salaryLayoutLabels = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
            salaryLayoutLabels.Children.Add(new TextBlock { Text = "显示薪资", FontSize = 14, Foreground = inkBrush });
            salaryStealthHint = new TextBlock { Text = "防窥模式下暂停显示", FontSize = 11, Foreground = subInkBrush, Visibility = Visibility.Collapsed };
            salaryLayoutLabels.Children.Add(salaryStealthHint);
            layoutRow.Children.Add(salaryLayoutLabels);
            salaryLayoutSwitch = CreateGreenSwitch(current.ShowSalaryLayout);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(salaryLayoutSwitch, "显示薪资布局");
            salaryLayoutSwitch.Toggled += (_, __) =>
            {
                if (salaryLayoutSwitch.IsOn != current.ShowSalaryLayout) ToggleSalaryLayout();
            };
            Grid.SetColumn(salaryLayoutSwitch, 1); layoutRow.Children.Add(salaryLayoutSwitch);
            panel.Children.Add(layoutRow);
            ToolTipService.SetToolTip(salaryLayoutSwitch, "控制桌面薪资列的显示；眼睛按钮只隐藏金额，查看时需验证密码。");

            var durationRow = new Grid { ColumnSpacing = 12, Margin = new Thickness(0, 2, 0, 0) };
            durationRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            durationRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            durationRow.Children.Add(new TextBlock { Text = "显示时长", FontSize = 14, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center });
            amountDurationSeconds = Math.Clamp(current.AmountVisibleSeconds, 0, 86400);
            amountDurationDisplay = new TextBlock
            {
                Text = FormatAmountDuration(amountDurationSeconds), Foreground = inkBrush, FontSize = 16,
                TextAlignment = TextAlignment.Center, HorizontalAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            amountDurationButton = new Button
            {
                Content = amountDurationDisplay, Width = 136, Height = 36, CornerRadius = new CornerRadius(8),
                Background = inputBackgroundBrush, BorderThickness = new Thickness(0), Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(amountDurationButton, "金额显示时长，分钟和秒");
            UiTypography.Preserve(amountDurationButton);
            amountDurationButton.Resources["ButtonBackgroundPointerOver"] = timeHoverBrush;
            amountDurationButton.Resources["ButtonBackgroundPressed"] = timePressedBrush;
            amountDurationButton.Click += (_, __) => ShowTimeWheel(amountDurationButton, amountDurationDisplay, false, true);
            RefreshSalaryLayoutButton();
            Grid.SetColumn(amountDurationButton, 1); durationRow.Children.Add(amountDurationButton);
            panel.Children.Add(durationRow);
            panel.Children.Add(new TextBlock { Text = "00:00 常显；到时仅隐藏金额", FontSize = 12, Foreground = subInkBrush });

            var passwordRow = new Grid { Margin = new Thickness(0, 6, 0, 0), ColumnSpacing = 12 };
            passwordRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            passwordRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            passwordRow.Children.Add(new TextBlock { Text = "金额密码", FontSize = 14, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center });
            passwordStatus = new TextBlock { Text = privacy.HasPassword ? "已设置" : "未设置", FontSize = 12, Foreground = subInkBrush, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(passwordStatus, 1); passwordRow.Children.Add(passwordStatus);
            panel.Children.Add(passwordRow);

            var pwdBtns = new Grid { ColumnSpacing = 10 };
            pwdBtns.ColumnDefinitions.Add(new ColumnDefinition());
            pwdBtns.ColumnDefinitions.Add(new ColumnDefinition());
            var changePwd = new Button
            {
                Content = "管理密码", FontSize = 13, MinWidth = 0, Height = 34, CornerRadius = new CornerRadius(8),
                Background = inputBackgroundBrush, Foreground = inkBrush, BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(12, 4, 12, 4)
            };
            changePwd.Click += async (_, __) =>
            {
                if (privacyPromptOpen) return;
                privacyPromptOpen = true;
                try { if (!await PrivacyPrompts.ChangeAsync(root.XamlRoot, privacy, root.ActualTheme)) LockSalaryEditor(); }
                catch (Exception ex) { error.Text = ex.Message; error.Visibility = Visibility.Visible; }
                finally { ReconcilePrivacyAfterDialog(); privacyPromptOpen = false; }
            };
            pwdBtns.Children.Add(changePwd);

            var forgotPwd = new Button
            {
                Content = "忘记密码", FontSize = 13, MinWidth = 0, Height = 34, CornerRadius = new CornerRadius(8),
                Background = inputBackgroundBrush, Foreground = inkBrush, BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch, Padding = new Thickness(12, 4, 12, 4)
            };
            foreach (var action in new[] { changePwd, forgotPwd })
            {
                action.Resources["ButtonBackgroundPointerOver"] = timeHoverBrush;
                action.Resources["ButtonBackgroundPressed"] = timePressedBrush;
                action.Resources["ButtonForegroundPointerOver"] = inkBrush;
                action.Resources["ButtonForegroundPressed"] = inkBrush;
            }
            forgotPwd.Click += async (_, __) =>
            {
                if (privacyPromptOpen) return;
                privacyPromptOpen = true;
                try
                {
                    if (await PrivacyPrompts.ResetAsync(root.XamlRoot, privacy, root.ActualTheme))
                    {
                        current.Salary = privacy.LoadSalary();
                        hideSalary();
                        LockSalaryEditor();
                    }
                }
                catch (Exception ex) { error.Text = ex.Message; error.Visibility = Visibility.Visible; }
                finally { ReconcilePrivacyAfterDialog(); privacyPromptOpen = false; }
            };
            Grid.SetColumn(forgotPwd, 1); pwdBtns.Children.Add(forgotPwd);
            panel.Children.Add(pwdBtns);

            return panel;
        }

        bool IsStealthModeActive => stealthClock?.IsOn ?? current.StealthClockMode;

        void UpdateStealthLinkages()
        {
            bool stealth = IsStealthModeActive;
            RefreshSalaryLayoutButton();
            if (showCoinJar != null)
            {
                showCoinJar.IsEnabled = !stealth;
                showCoinJar.Opacity = stealth ? 0.5 : 1.0;
            }
            if (coinJarStealthHint != null)
                coinJarStealthHint.Visibility = stealth ? Visibility.Visible : Visibility.Collapsed;
            if (stealthClockSubtitle != null)
            {
                stealthClockSubtitle.Text = stealth ? "已暂隐薪资、心愿与金币罐" : "伪装为极简桌面时钟";
                stealthClockSubtitle.Foreground = stealth ? accentBlue : subInkBrush;
            }
        }

        internal void RefreshSalaryLayoutButton()
        {
            bool stealth = IsStealthModeActive;
            if (salaryLayoutSwitch != null)
            {
                if (salaryLayoutSwitch.IsOn != current.ShowSalaryLayout)
                    salaryLayoutSwitch.IsOn = current.ShowSalaryLayout;
                salaryLayoutSwitch.IsEnabled = !stealth;
                salaryLayoutSwitch.Opacity = stealth ? 0.5 : 1.0;
            }
            if (salaryStealthHint != null)
                salaryStealthHint.Visibility = stealth ? Visibility.Visible : Visibility.Collapsed;
            if (amountDurationButton != null)
            {
                bool disableDuration = current.ShowSalaryLayout || stealth;
                amountDurationButton.IsEnabled = !disableDuration;
                amountDurationDisplay.Opacity = disableDuration ? .45 : 1;
                if (disableDuration) amountDurationFlyout?.Hide();
            }
        }

        void ToggleSalaryLayout()
        {
            if (IsStealthModeActive) { RefreshSalaryLayoutButton(); return; }
            salaryLayoutSwitch.IsEnabled = false;
            try
            {
                toggleSalaryLayout();
                if (!current.ShowSalaryLayout) LockSalaryEditor();
            }
            catch (Exception ex)
            {
                error.Text = "无法切换薪资布局：" + ex.Message; error.Visibility = Visibility.Visible;
            }
            finally
            {
                ReconcilePrivacyAfterDialog();
                RefreshSalaryLayoutButton();
            }
        }

        async Task RequestUnlockSalary()
        {
            if (salaryAuthorized || privacyPromptOpen) return;
            privacyPromptOpen = true;
            try
            {
                bool unlocked = await PrivacyPrompts.UnlockAsync(root.XamlRoot, privacy, root.ActualTheme);
                if (ReconcilePrivacyAfterDialog() && unlocked)
                {
                    salaryAuthorized = true;
                    salary.IsReadOnly = false;
                    salary.Text = salaryDraft ?? privacy.LoadSalary().ToString(CultureInfo.InvariantCulture);
                    salaryVisibilityIcon.Glyph = "\uE890";
                    salary.Focus(FocusState.Programmatic);
                }
                else if (!unlocked)
                {
                    LockSalaryEditor();
                }
            }
            catch (Exception ex)
            {
                error.Text = "无法读取薪资：" + ex.Message; error.Visibility = Visibility.Visible;
            }
            finally { ReconcilePrivacyAfterDialog(); privacyPromptOpen = false; }
        }

        FrameworkElement BuildRestContent()
        {
            var panel = new StackPanel { Spacing = 10 };

            var presets = new Grid { ColumnSpacing = 2 };
            restPresetButtons.Clear();
            string[] presetNames = { "双休", "单休", "大小周", "自定义" };
            for (int i = 0; i < presetNames.Length; i++)
            {
                int choice = i;
                presets.ColumnDefinitions.Add(new ColumnDefinition());
                var preset = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton
                {
                    Content = presetNames[i], MinHeight = 32, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0),
                    Padding = new Thickness(4, 4, 4, 4), MinWidth = 0, FontSize = 13, HorizontalAlignment = HorizontalAlignment.Stretch,
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Foreground = inkBrush
                };
                foreach (string state in new[] { "", "PointerOver", "Pressed" })
                {
                    preset.Resources["ToggleButtonBackground" + state] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                    preset.Resources["ToggleButtonBackgroundChecked" + state] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                    preset.Resources["ToggleButtonForegroundChecked" + state] = inkBrush;
                    preset.Resources["ToggleButtonBorderBrushChecked" + state] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                }
                preset.Click += (_, __) => SelectPreset(choice);
                restPresetButtons.Add(preset); Grid.SetColumn(preset, i); presets.Children.Add(preset);
            }
            void SelectPreset(int choice)
            {
                if (choice == 3) { SwitchScheduleMode("custom"); dayTimeExpanded = true; alternatingWeekends = false; customRestPreset = true; UpdateRestPresets(); }
                else if (choice == 2) SetWeek(AlternatingWeekMask(), true);
                else SetWeek(choice == 0 ? doubleRestDays : singleRestDays);
            }

            var presetInput = new Grid
            {
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                ManipulationMode = ManipulationModes.None
            };
            uint? presetPointer = null;
            Windows.Foundation.Point presetPress = default;
            double presetScrollStart = 0;
            int presetAxis = 0, pressedChoice = -1, lastSlideChoice = -1;
            int ChoiceAt(double x) => presets.ActualWidth > 0
                ? Math.Clamp((int)(x / presets.ActualWidth * restPresetButtons.Count), 0, restPresetButtons.Count - 1) : -1;
            void SlideTo(double x)
            {
                int choice = ChoiceAt(x);
                if (choice >= 0 && choice != lastSlideChoice) { lastSlideChoice = choice; SelectPreset(choice); }
            }
            presetInput.PointerPressed += (_, e) =>
            {
                var point = e.GetCurrentPoint(presetInput);
                if (presetPointer.HasValue || (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse && !point.Properties.IsLeftButtonPressed)) return;
                if (!presetInput.CapturePointer(e.Pointer)) return;
                presetPointer = e.Pointer.PointerId;
                presetPress = e.GetCurrentPoint(windowSurface).Position;
                presetScrollStart = settingsScroll.VerticalOffset;
                presetAxis = 0;
                lastSlideChoice = -1;
                pressedChoice = ChoiceAt(point.Position.X);
                if (pressedChoice >= 0) restPresetButtons[pressedChoice].Focus(FocusState.Pointer);
                e.Handled = true;
            };
            presetInput.PointerMoved += (_, e) =>
            {
                if (presetPointer != e.Pointer.PointerId) return;
                var point = e.GetCurrentPoint(presetInput).Position;
                var gesturePoint = e.GetCurrentPoint(windowSurface).Position;
                double dx = gesturePoint.X - presetPress.X, dy = gesturePoint.Y - presetPress.Y;
                if (presetAxis == 0 && Math.Max(Math.Abs(dx), Math.Abs(dy)) > 6)
                    presetAxis = Math.Abs(dx) > Math.Abs(dy) ? 1 : 2;
                if (presetAxis == 1) SlideTo(point.X);
                else if (presetAxis == 2 && e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse)
                    settingsScroll.ChangeView(null, Math.Clamp(presetScrollStart - dy, 0, settingsScroll.ScrollableHeight), null, true);
                e.Handled = true;
            };
            presetInput.PointerReleased += (_, e) =>
            {
                if (presetPointer != e.Pointer.PointerId) return;
                var point = e.GetCurrentPoint(presetInput).Position;
                if (presetAxis == 1) SlideTo(point.X);
                else if (presetAxis == 0 && point.X >= 0 && point.X <= presetInput.ActualWidth && point.Y >= 0 && point.Y <= presetInput.ActualHeight && ChoiceAt(point.X) == pressedChoice)
                    SelectPreset(pressedChoice);
                presetPointer = null;
                presetInput.ReleasePointerCapture(e.Pointer);
                e.Handled = true;
            };
            presetInput.PointerCanceled += (_, e) =>
            {
                if (presetPointer != e.Pointer.PointerId) return;
                presetPointer = null;
                presetInput.ReleasePointerCapture(e.Pointer);
                UpdateRestPresets();
            };
            presetInput.PointerCaptureLost += (_, e) =>
            {
                if (presetPointer == e.Pointer.PointerId) { presetPointer = null; UpdateRestPresets(); }
            };
            restPresetIndicator = new Border
            {
                Background = restPresetSelectionBrush, BorderBrush = restPresetBorderBrush, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Left, IsHitTestVisible = false
            };
            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(restPresetIndicator, true);
            restPresetTrack = presets;
            var indicatorLayer = new Grid { IsHitTestVisible = false };
            indicatorLayer.Children.Add(restPresetIndicator);
            indicatorLayer.SizeChanged += (_, e) =>
            {
                int selected = restPresetButtons.FindIndex(button => button.IsChecked == true);
                if (selected >= 0) UpdateRestPresetIndicator(selected, false);
            };
            var presetHost = new Grid();
            presetHost.Children.Add(indicatorLayer);
            presetHost.Children.Add(presets);
            presetHost.Children.Add(presetInput);
            panel.Children.Add(new Border { Background = inputBackgroundBrush, CornerRadius = new CornerRadius(10), Padding = new Thickness(3), Child = presetHost });

            alternatingWeekRow = new Grid { ColumnSpacing = 8 };
            alternatingWeekRow.ColumnDefinitions.Add(new ColumnDefinition());
            alternatingWeekRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            alternatingWeekRow.Children.Add(new TextBlock { Text = "本周安排", FontSize = 13, Foreground = subInkBrush, VerticalAlignment = VerticalAlignment.Center });
            var weekPhaseGrid = new Grid { ColumnSpacing = 2 };
            weekPhaseGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            weekPhaseGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var transparentPhase = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            Button MakeWeekPhaseBtn(string label)
            {
                var btn = new Button
                {
                    Content = label, Height = 28, MinWidth = 0, Padding = new Thickness(12, 0, 12, 0),
                    CornerRadius = new CornerRadius(7), BorderThickness = new Thickness(0),
                    FontSize = 12.5, HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center
                };
                btn.Resources["ButtonBackgroundPointerOver"] = timeHoverBrush;
                btn.Resources["ButtonBackgroundPressed"] = timePressedBrush;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(btn, "大小周本周安排：" + label);
                return btn;
            }
            var doubleWeekBtn = MakeWeekPhaseBtn("本周双休");
            var singleWeekBtn = MakeWeekPhaseBtn("本周单休");
            Grid.SetColumn(singleWeekBtn, 1);
            weekPhaseGrid.Children.Add(doubleWeekBtn);
            weekPhaseGrid.Children.Add(singleWeekBtn);
            void SyncWeekPhaseVisual(bool isDouble)
            {
                doubleWeekBtn.Background = isDouble ? restPresetSelectionBrush : transparentPhase;
                doubleWeekBtn.Foreground = isDouble ? inkBrush : subInkBrush;
                doubleWeekBtn.FontWeight = isDouble ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal;
                singleWeekBtn.Background = isDouble ? transparentPhase : restPresetSelectionBrush;
                singleWeekBtn.Foreground = isDouble ? subInkBrush : inkBrush;
                singleWeekBtn.FontWeight = isDouble ? Microsoft.UI.Text.FontWeights.Normal : Microsoft.UI.Text.FontWeights.SemiBold;
            }
            void SelectWeekPhase(bool isDouble, Button clicked)
            {
                PopSpringElement(clicked);
                doubleRestWeekStart = OffWorkWidget.Logic.WeekStart(DateTime.Today).AddDays(isDouble ? 0 : 7);
                SyncWeekPhaseVisual(isDouble);
                if (alternatingWeekends) SetWeek(AlternatingWeekMask(), true);
            }
            doubleWeekBtn.Click += (_, __) => SelectWeekPhase(true, doubleWeekBtn);
            singleWeekBtn.Click += (_, __) => SelectWeekPhase(false, singleWeekBtn);
            SyncWeekPhaseVisual(AlternatingWeekMask() == 65);
            var weekPhaseSwitch = new Border
            {
                Background = inputBackgroundBrush, CornerRadius = new CornerRadius(9),
                Padding = new Thickness(2), Child = weekPhaseGrid
            };
            Grid.SetColumn(weekPhaseSwitch, 1); alternatingWeekRow.Children.Add(weekPhaseSwitch);
            alternatingWeekReveal = new Border { Child = alternatingWeekRow, Visibility = Visibility.Collapsed, Height = 0, Opacity = 0 };
            var dayGroup = new StackPanel();
            dayGroup.Children.Add(alternatingWeekReveal);
            panel.Children.Add(dayGroup);

            var daysGrid = new Grid { ColumnSpacing = 6, Margin = new Thickness(0, 4, 0, 2) };
            for (int i = 0; i < 7; i++) daysGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            string[] names = { "日", "一", "二", "三", "四", "五", "六" };
            weekdays.Clear();
            var weekdayButtons = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton[7];
            for (int column = 0; column < 7; column++)
            {
                int i = (column + 1) % 7;
                string day = "周" + names[i];
                var cb = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton
                {
                    Content = names[i],
                    IsChecked = ((alternatingWeekends ? AlternatingWeekMask() : current.RestDays) & (1 << i)) != 0,
                    FontFamily = AppTypography.Ui, FontSize = 13,
                    Height = 32, MinWidth = 0, MinHeight = 0, Padding = new Thickness(0),
                    CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0),
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center
                };
                foreach (string state in new[] { "", "PointerOver", "Pressed" })
                {
                    cb.Resources["ToggleButtonBackgroundChecked" + state] = restPresetSelectionBrush;
                    cb.Resources["ToggleButtonForegroundChecked" + state] = inkBrush;
                    cb.Resources["ToggleButtonBorderBrushChecked" + state] = restPresetBorderBrush;
                }
                void UpdateDay()
                {
                    bool selected = cb.IsChecked == true;
                    cb.Background = selected ? restPresetSelectionBrush : inputBackgroundBrush;
                    cb.Foreground = inkBrush;
                    cb.BorderBrush = selected ? restPresetBorderBrush : dividerBrush;
                    cb.BorderThickness = new Thickness(selected ? 1 : 0);
                    cb.Padding = new Thickness(0, selected ? 2 : 0, 0, 0);
                    string description = day + (selected ? "：休息日" : "：工作日");
                    Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(cb, description);
                    ToolTipService.SetToolTip(cb, description);
                }
                void ChangeDay()
                {
                    UpdateDay();
                    if (!settingRestPreset)
                    {
                        int mask = weekdays.Select((d, index) => d.IsChecked == true ? 1 << index : 0).Sum();
                        int count = OffWorkWidget.Logic.RestDayCount(mask);
                        if (count == 1) singleRestDays = mask;
                        if (count == 2) doubleRestDays = mask;
                        SwitchScheduleMode(customRestPreset ? "custom" : count == 2 ? "double" : count == 1 ? "single" : "custom");
                        alternatingWeekends = false; UpdateRestPresets();
                    }
                }
                cb.Checked += (_, __) => ChangeDay();
                cb.Unchecked += (_, __) => ChangeDay();
                UpdateDay();
                weekdayButtons[i] = cb;
                Grid.SetColumn(cb, column);
                daysGrid.Children.Add(cb);
            }
            weekdays.AddRange(weekdayButtons);
            dayGroup.Children.Add(daysGrid);
            restWeekHint = new TextBlock { FontSize = 12, LineHeight = 19, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap };
            panel.Children.Add(restWeekHint);
            UpdateRestPresets();
            restPlanContent = panel;
            panel = new StackPanel { Spacing = 10 };



            var holidayRow = new Grid();
            holidayRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            holidayRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var holidayTitle = new TextBlock { Text = "中国节假日与调休", FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.Medium, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center };
            holidays = CreateGreenSwitch(current.UseChinaHolidays);
            Grid.SetColumn(holidayTitle, 0); holidayRow.Children.Add(holidayTitle);
            Grid.SetColumn(holidays, 1); holidayRow.Children.Add(holidays);


            var holidayStatusRow = new Grid();
            holidayStatusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            holidayStatusRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            int calendarYear = DateTime.Now.Year;
            holidayStatus = new TextBlock { Text = current.Calendar == null ? "节假日数据未加载" : current.Calendar.Status(calendarYear), FontSize = 12, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            var updateBtn = new Button { Content = "更新", Height = 32, MinWidth = 64, Padding = new Thickness(12, 4, 12, 4), CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0), Background = inputBackgroundBrush, Foreground = inkBrush, FontSize = 13 };
            updateBtn.Resources["ButtonBackgroundPointerOver"] = timeHoverBrush;
            updateBtn.Resources["ButtonBackgroundPressed"] = timePressedBrush;
            updateBtn.Click += async (_, __) =>
            {
                if (current.Calendar == null) return;
                updateBtn.IsEnabled = false; holidayStatus.Text = "正在更新节假日…";
                try
                {
                    // Next year's schedule is often published late in the current
                    // year, so refresh both instead of only the calendar year.
                    await Task.WhenAll(
                        current.Calendar.RefreshAsync(calendarYear, true),
                        current.Calendar.RefreshAsync(calendarYear + 1, true),
                        current.Calendar.RefreshAsync(calendarYear + 2, true));
                    holidayStatus.Text = current.Calendar.Status(calendarYear);
                }
                catch { holidayStatus.Text = "更新失败，继续使用本地安排。"; }
                finally { updateBtn.IsEnabled = true; }
            };
            Grid.SetColumn(holidayStatus, 0); holidayStatusRow.Children.Add(holidayStatus);
            Grid.SetColumn(updateBtn, 1); holidayStatusRow.Children.Add(updateBtn);



            var adjustmentBody = new StackPanel { Spacing = 10 };
            adjustmentBody.Children.Add(holidayRow);
            adjustmentBody.Children.Add(holidayStatusRow);
            adjustmentBody.Children.Add(new Border { Height = 1, Background = dividerBrush, Margin = new Thickness(0, 4, 0, 4) });
            adjustmentBody.Children.Add(new TextBlock { Text = "手动调休", FontSize = 14, FontWeight = Microsoft.UI.Text.FontWeights.Medium, Foreground = inkBrush });
            var adjustmentReveal = new Border { Child = adjustmentBody, Padding = new Thickness(0, 10, 0, 0), Visibility = Visibility.Collapsed };
            var adjustmentClip = new RectangleGeometry();
            var adjustmentClock = new Stopwatch();
            var adjustmentRotation = new RotateTransform();
            bool adjustmentOpen = false, adjustmentAnimating = false;
            double adjustmentHeight = 0, adjustmentFrom = 0, adjustmentTo = 0, adjustmentOpacityFrom = 0, adjustmentAngleFrom = 0;
            var adjustmentHeader = new Button
            {
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), BorderThickness = new Thickness(0),
                Padding = new Thickness(0), MinHeight = 36, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            adjustmentHeader.Resources["ButtonBackgroundPointerOver"] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            adjustmentHeader.Resources["ButtonBackgroundPressed"] = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            var adjustmentTitle = new Grid { ColumnSpacing = 8 };
            adjustmentTitle.ColumnDefinitions.Add(new ColumnDefinition());
            adjustmentTitle.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            adjustmentTitle.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            adjustmentTitle.Children.Add(new TextBlock { Text = "调休", FontSize = 14, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center });
            adjustmentSummary = new TextBlock { FontSize = 12, Foreground = subInkBrush, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetColumn(adjustmentSummary, 1); adjustmentTitle.Children.Add(adjustmentSummary);
            var adjustmentChevron = CreateChevron();
            var adjustmentArrowSurface = CreateChevronSurface(adjustmentHeader, adjustmentChevron);
            Grid.SetColumn(adjustmentArrowSurface, 2); adjustmentTitle.Children.Add(adjustmentArrowSurface);
            adjustmentChevron.RenderTransform = adjustmentRotation;
            void FinishAdjustmentReveal()
            {
                CompositionTarget.Rendering -= AnimateAdjustmentReveal;
                adjustmentAnimating = false; adjustmentClock.Stop();
                adjustmentHeight = adjustmentTo;
                adjustmentReveal.Visibility = adjustmentOpen ? Visibility.Visible : Visibility.Collapsed;
                adjustmentReveal.Height = double.NaN; adjustmentReveal.Clip = null;
                adjustmentBody.Height = double.NaN;
                adjustmentReveal.Opacity = adjustmentOpen ? 1 : 0;
                adjustmentRotation.Angle = adjustmentOpen ? 90 : 0;
            }
            void AnimateAdjustmentReveal(object? sender, object args)
            {
                double progress = animationSettings.AnimationsEnabled ? Math.Clamp(adjustmentClock.Elapsed.TotalMilliseconds / 260, 0, 1) : 1;
                double eased = progress * progress * (3 - 2 * progress);
                adjustmentHeight = adjustmentFrom + (adjustmentTo - adjustmentFrom) * eased;
                adjustmentReveal.Height = adjustmentHeight;
                adjustmentReveal.Opacity = adjustmentOpacityFrom + ((adjustmentOpen ? 1 : 0) - adjustmentOpacityFrom) * eased;
                adjustmentClip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, panel.ActualWidth), Math.Max(0, adjustmentHeight));
                adjustmentReveal.Clip = adjustmentClip;
                adjustmentRotation.Angle = adjustmentAngleFrom + ((adjustmentOpen ? 90 : 0) - adjustmentAngleFrom) * eased;
                if (progress >= 1) FinishAdjustmentReveal();
            }
            void UpdateAdjustmentReveal()
            {
                adjustmentFrom = adjustmentAnimating ? adjustmentHeight : adjustmentReveal.Visibility == Visibility.Collapsed ? 0 : adjustmentReveal.ActualHeight;
                adjustmentBody.Height = double.NaN;
                adjustmentBody.Measure(new Windows.Foundation.Size(Math.Max(1, panel.ActualWidth), double.PositiveInfinity));
                double naturalHeight = adjustmentBody.DesiredSize.Height + adjustmentReveal.Padding.Top + adjustmentReveal.Padding.Bottom;
                adjustmentTo = adjustmentOpen ? naturalHeight : 0;
                adjustmentOpacityFrom = adjustmentReveal.Visibility == Visibility.Collapsed ? 0 : adjustmentReveal.Opacity;
                adjustmentAngleFrom = adjustmentRotation.Angle;
                adjustmentReveal.IsHitTestVisible = adjustmentOpen;
                if (!root.IsLoaded || !animationSettings.AnimationsEnabled)
                { FinishAdjustmentReveal(); return; }
                adjustmentBody.Height = Math.Max(0, naturalHeight - adjustmentReveal.Padding.Top - adjustmentReveal.Padding.Bottom);
                adjustmentReveal.Visibility = Visibility.Visible;
                adjustmentClock.Restart();
                if (!adjustmentAnimating) { adjustmentAnimating = true; CompositionTarget.Rendering += AnimateAdjustmentReveal; }
                AnimateAdjustmentReveal(null, null!);
            }
            Closed += (_, __) => { CompositionTarget.Rendering -= AnimateAdjustmentReveal; adjustmentClock.Stop(); };
            refreshAdjustmentReveal = () => { if (adjustmentOpen) UpdateAdjustmentReveal(); };
            adjustmentHeader.Content = adjustmentTitle;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(adjustmentHeader, "调休，展开编辑");
            adjustmentHeader.Click += (_, __) =>
            {
                bool open = adjustmentOpen = !adjustmentOpen;
                UpdateAdjustmentReveal();

                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(adjustmentHeader, open ? "调休，收起编辑" : "调休，展开编辑");
            };
            var adjustmentGroup = new StackPanel();
            adjustmentGroup.Children.Add(adjustmentHeader);
            adjustmentBody.Children.Add(new TextBlock { Text = "手动安排优先于每周规则和节假日", FontSize = 12, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap });

            var adjustGrid = new Grid { ColumnSpacing = 8, RowSpacing = 6 };
            adjustGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            adjustGrid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            adjustGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            adjustGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var from = new CalendarDatePicker { Date = DateTimeOffset.Now.Date, PlaceholderText = "开始日期", Height = 38, FontSize = 13.5, FontFamily = AppTypography.Ui, Background = inputBackgroundBrush, Foreground = inkBrush, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(9), HorizontalAlignment = HorizontalAlignment.Stretch };
            var to = new CalendarDatePicker { Date = DateTimeOffset.Now.Date, PlaceholderText = "结束日期", Height = 38, FontSize = 13.5, FontFamily = AppTypography.Ui, Background = inputBackgroundBrush, Foreground = inkBrush, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(9), HorizontalAlignment = HorizontalAlignment.Stretch };
            var compactCalendar = new Style { TargetType = typeof(CalendarView), BasedOn = (Style)Application.Current.Resources["DefaultCalendarViewStyle"] };
            compactCalendar.Setters.Add(new Setter(FrameworkElement.WidthProperty, 240d));
            compactCalendar.Setters.Add(new Setter(FrameworkElement.HeightProperty, 292d));
            compactCalendar.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 0d));
            compactCalendar.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 0d));
            compactCalendar.Setters.Add(new Setter(CalendarView.DayItemFontSizeProperty, 13d));
            compactCalendar.Setters.Add(new Setter(CalendarView.MonthYearItemFontSizeProperty, 13d));
            compactCalendar.Setters.Add(new Setter(CalendarView.DayItemMarginProperty, new Thickness(0)));
            var compactDay = new Style { TargetType = typeof(CalendarViewDayItem), BasedOn = (Style)Application.Current.Resources[typeof(CalendarViewDayItem)] };
            compactDay.Setters.Add(new Setter(FrameworkElement.MinWidthProperty, 32d));
            compactDay.Setters.Add(new Setter(FrameworkElement.MinHeightProperty, 32d));
            compactDay.Setters.Add(new Setter(FrameworkElement.MarginProperty, new Thickness(0)));
            compactDay.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
            compactCalendar.Setters.Add(new Setter(CalendarView.CalendarViewDayItemStyleProperty, compactDay));
            foreach (var picker in new[] { from, to })
            {
                picker.MinWidth = 0;
                picker.CalendarViewStyle = compactCalendar;





                picker.Resources["CalendarDatePickerBackgroundPointerOver"] = timeHoverBrush;
                picker.Resources["CalendarDatePickerBackgroundPressed"] = timePressedBrush;
            }
            var fromColumn = new StackPanel { Spacing = 4 };
            fromColumn.Children.Add(new TextBlock { Text = "开始日期", FontSize = 12, Foreground = subInkBrush }); fromColumn.Children.Add(from);
            var toColumn = new StackPanel { Spacing = 4 };
            toColumn.Children.Add(new TextBlock { Text = "结束日期", FontSize = 12, Foreground = subInkBrush }); toColumn.Children.Add(to);
            Grid.SetColumn(fromColumn, 0); adjustGrid.Children.Add(fromColumn);
            Grid.SetColumn(toColumn, 1); adjustGrid.Children.Add(toColumn);

            var type = new ComboBox { Height = 38, FontSize = 13.5, FontFamily = AppTypography.Ui, Background = inputBackgroundBrush, Foreground = inkBrush, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(9), HorizontalAlignment = HorizontalAlignment.Stretch };
            type.Resources["ComboBoxBackgroundPointerOver"] = timeHoverBrush;
            type.Resources["ComboBoxBackgroundPressed"] = timePressedBrush;
            type.Items.Add("休息"); type.Items.Add("上班"); type.SelectedIndex = 0;
            Grid.SetRow(type, 1); Grid.SetColumn(type, 0); adjustGrid.Children.Add(type);

            var add = new Button { Content = "应用安排", Height = 38, FontSize = 13.5, FontFamily = AppTypography.Ui, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(9), Background = accentBlue, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, HorizontalAlignment = HorizontalAlignment.Stretch };
            add.Resources["ButtonBackgroundPointerOver"] = updateBtnHoverBrush;
            add.Resources["ButtonBackgroundPressed"] = updateBtnPressedBrush;
            add.Resources["ButtonForegroundPointerOver"] = add.Foreground;
            add.Resources["ButtonForegroundPressed"] = add.Foreground;
            var adjErr = new TextBlock { Foreground = new SolidColorBrush(Microsoft.UI.Colors.IndianRed), FontSize = 12, TextWrapping = TextWrapping.Wrap, Visibility = Visibility.Collapsed };
            add.Click += (_, __) =>
            {
                adjErr.Visibility = Visibility.Collapsed;
                if (!from.Date.HasValue || !to.Date.HasValue) { adjErr.Text = "请选择开始和结束日期。"; adjErr.Visibility = Visibility.Visible; return; }
                DateTime a = from.Date.Value.Date, b = to.Date.Value.Date;
                if (b < a || (b - a).Days >= 366) { adjErr.Text = "结束日期不能早于开始日期，最多 366 天。"; adjErr.Visibility = Visibility.Visible; return; }
                if (b < DateTime.Today) { adjErr.Text = "请选择今天或之后的日期。"; adjErr.Visibility = Visibility.Visible; return; }
                // Ranges touching the past start today; earlier days were auto-cleaned.
                if (a < DateTime.Today) a = DateTime.Today;
                for (DateTime d = a; d <= b; d = d.AddDays(1))
                {
                    string key = d.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    adjustments.RemoveAll(x => x.Date == key);
                    adjustments.Add(new OffWorkWidget.DateAdjustment { Date = key, IsWorkday = type.SelectedIndex == 1 });
                    if (d == DateTime.MaxValue.Date) break;
                }
                RenderAdjustments();
            };
            Grid.SetRow(add, 1); Grid.SetColumn(add, 1); adjustGrid.Children.Add(add);
            adjustmentBody.Children.Add(adjustGrid);
            adjustmentBody.Children.Add(adjErr);
            adjustmentBody.Children.Add(adjustmentRows);
            adjustmentGroup.Children.Add(adjustmentReveal);
            panel.Children.Add(adjustmentGroup);
            RenderAdjustments();

            return panel;
        }

        int AlternatingWeekMask() => OffWorkWidget.Logic.RestDaysForWeek(DateTime.Today,
            new OffWorkWidget.Settings { AlternatingWeekends = true, DoubleRestWeekStart = doubleRestWeekStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) });

        void SetWeek(int mask, bool alternating = false)
        {
            int count = OffWorkWidget.Logic.RestDayCount(mask);
            if (!alternating && count == 1) singleRestDays = mask;
            if (!alternating && count == 2) doubleRestDays = mask;
            SwitchScheduleMode(alternating ? "alternating" : count == 2 ? "double" : count == 1 ? "single" : "custom");
            dayTimeExpanded = scheduleMode != "double";
            alternatingWeekends = alternating;
            settingRestPreset = true;
            try { for (int i = 0; i < weekdays.Count; i++) weekdays[i].IsChecked = (mask & (1 << i)) != 0; }
            finally { settingRestPreset = false; }
            customRestPreset = false;
            UpdateRestPresets();
        }

        void UpdateRestPresetIndicator(int choice, bool animate = true)
        {
            if (restPresetIndicator == null || restPresetTrack == null || choice < 0 || choice >= restPresetButtons.Count) return;
            var button = restPresetButtons[choice];
            if (button.ActualWidth <= 0) return;
            double x = button.TransformToVisual(restPresetTrack).TransformPoint(default).X;
            bool initialized = !double.IsNaN(restPresetTargetX);
            bool changed = !initialized || Math.Abs(x - restPresetTargetX) > .1;
            restPresetIndicator.Width = button.ActualWidth;
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(restPresetIndicator);
            if (!animate || !initialized || !root.IsLoaded || !animationSettings.AnimationsEnabled)
            {
                visual.StopAnimation("Scale");
                visual.Scale = System.Numerics.Vector3.One;
                visual.StopAnimation("Translation.X");
                visual.Properties.InsertVector3("Translation", new System.Numerics.Vector3((float)x, 0, 0));
            }
            else if (changed)
            {
                var easing = visual.Compositor.CreateCubicBezierEasingFunction(new System.Numerics.Vector2(.33f, 0), new System.Numerics.Vector2(.67f, 1));
                var travel = visual.Compositor.CreateScalarKeyFrameAnimation();
                travel.Duration = TimeSpan.FromMilliseconds(240);
                travel.InsertExpressionKeyFrame(0, "this.StartingValue");
                travel.InsertKeyFrame(1, (float)x, easing);
                visual.StartAnimation("Translation.X", travel);
                // Squash inward around the centre; never grow beyond the segment.
                visual.CenterPoint = new System.Numerics.Vector3((float)button.ActualWidth / 2, (float)button.ActualHeight / 2, 0);
                var bounce = visual.Compositor.CreateVector3KeyFrameAnimation();
                bounce.Duration = travel.Duration;
                bounce.InsertExpressionKeyFrame(0, "this.StartingValue");
                if (Math.Abs(x - restPresetTargetX) <= button.ActualWidth * 1.5)
                {
                    // Short moves need only a gentle single compression.
                    bounce.InsertKeyFrame(.25f, new System.Numerics.Vector3(.985f, .93f, 1));
                }
                else
                {
                    bounce.InsertKeyFrame(.15f, new System.Numerics.Vector3(.93f, .78f, 1));
                    bounce.InsertKeyFrame(.62f, System.Numerics.Vector3.One);
                    bounce.InsertKeyFrame(.8f, new System.Numerics.Vector3(.96f, .9f, 1));
                }
                bounce.InsertKeyFrame(1, System.Numerics.Vector3.One);
                visual.StartAnimation("Scale", bounce);
            }
            restPresetTargetX = x;
        }
        void UpdateRestPresets()
        {
            if (weekdays.Count != 7 || restPresetButtons.Count != 4) return;
            int mask = weekdays.Select((day, index) => day.IsChecked == true ? 1 << index : 0).Sum();
            int count = OffWorkWidget.Logic.RestDayCount(mask);
            int choice = alternatingWeekends ? 2 : customRestPreset ? 3 : count == 2 ? 0 : count == 1 ? 1 : 3;
            restWeekHint.Text = alternatingWeekends ? "选中的是本周休息日。" : "选择休息日";
            for (int i = 0; i < restPresetButtons.Count; i++)
            {
                var preset = restPresetButtons[i]; bool selected = i == choice;
                preset.IsChecked = selected;
                preset.Foreground = inkBrush;
            }
            UpdateRestPresetIndicator(choice);
            UpdateAlternatingWeekReveal(alternatingWeekends);
            RefreshScheduleEditor();
        }

        void UpdateAlternatingWeekReveal(bool show)
        {
            if (alternatingWeekReveal == null || alternatingWeekShown == show) return;
            alternatingWeekShown = show;
            if (!root.IsLoaded || !animationSettings.AnimationsEnabled)
            {
                FinishAlternatingWeekReveal(show);
                return;
            }
            double width = Math.Max(1, form.ActualWidth - 32);
            alternatingWeekRow.Measure(new Windows.Foundation.Size(width, double.PositiveInfinity));
            restRowNaturalHeight = Math.Max(1, alternatingWeekRow.DesiredSize.Height);
            double fromHeight = animatingRestRow ? restRowHeight
                : alternatingWeekReveal.Visibility == Visibility.Visible ? alternatingWeekReveal.ActualHeight : 0;
            restRowFromHeight = Math.Clamp(fromHeight, 0, restRowNaturalHeight);
            restRowToHeight = show ? restRowNaturalHeight : 0;
            restRowFromOpacity = animatingRestRow
                ? alternatingWeekReveal.Opacity
                : alternatingWeekReveal.Visibility == Visibility.Visible ? alternatingWeekReveal.Opacity : 0;
            restRowToOpacity = show ? 1 : 0;
            alternatingWeekReveal.Visibility = Visibility.Visible;
            alternatingWeekReveal.Height = restRowFromHeight;
            alternatingWeekReveal.Opacity = restRowFromOpacity;
            alternatingWeekReveal.Margin = new Thickness(0, 0, 0, 10 * restRowFromHeight / restRowNaturalHeight);
            alternatingWeekReveal.IsHitTestVisible = show;
            restRowClip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, form.ActualWidth), restRowFromHeight);
            alternatingWeekReveal.Clip = restRowClip;
            restRowClock.Restart();
            if (!animatingRestRow) { animatingRestRow = true; CompositionTarget.Rendering += AnimateAlternatingWeekReveal; }
            AnimateAlternatingWeekReveal(null, null!);
        }

        void AnimateAlternatingWeekReveal(object? sender, object args)
        {
            if (windowClosed) { CompositionTarget.Rendering -= AnimateAlternatingWeekReveal; animatingRestRow = false; restRowClock.Stop(); return; }
            double position = animationSettings.AnimationsEnabled ? Math.Clamp(restRowClock.Elapsed.TotalMilliseconds / 260, 0, 1) : 1;
            double remaining = 1 - position;
            double eased = 1 - remaining * remaining * remaining;
            restRowHeight = restRowFromHeight + (restRowToHeight - restRowFromHeight) * eased;
            alternatingWeekReveal.Height = restRowHeight;
            alternatingWeekReveal.Opacity = restRowFromOpacity + (restRowToOpacity - restRowFromOpacity) * eased;
            alternatingWeekReveal.Margin = new Thickness(0, 0, 0, 10 * restRowHeight / restRowNaturalHeight);
            restRowClip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, form.ActualWidth), Math.Max(0, restRowHeight));
            if (position >= 1) FinishAlternatingWeekReveal(restRowToHeight > 0);
        }

        void FinishAlternatingWeekReveal(bool show)
        {
            CompositionTarget.Rendering -= AnimateAlternatingWeekReveal;
            animatingRestRow = false; restRowClock.Stop(); alternatingWeekShown = show;
            alternatingWeekReveal.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            alternatingWeekReveal.Height = show ? double.NaN : 0;
            alternatingWeekReveal.Opacity = show ? 1 : 0;
            alternatingWeekReveal.Margin = new Thickness(0, 0, 0, show ? 10 : 0);
            alternatingWeekReveal.Clip = null;
            alternatingWeekReveal.IsHitTestVisible = show;
            restWeekHint.Opacity = 1;
        }

        internal void PruneExpiredAdjustments()
        {
            RenderAdjustments();
        }

        void RenderAdjustments()
        {
            // Past make-up days have already taken effect; remove them instead
            // of leaving stale rows for the user to clean up by hand.
            string todayKey = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            string keepFromKey = DateTime.Today.AddDays(-20).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            adjustments.RemoveAll(a => string.CompareOrdinal(a.Date, keepFromKey) < 0);
            adjustmentRows.Children.Clear();
            var ordered = adjustments.Where(a => string.CompareOrdinal(a.Date, todayKey) >= 0).OrderBy(a => a.Date, StringComparer.Ordinal).ToList();
            adjustmentSummary.Text = ordered.Count == 0 ? "按需设置" : $"{ordered.Count} 天已调整";
            for (int i = 0; i < ordered.Count;)
            {
                int j = i; DateTime first = DateTime.ParseExact(ordered[i].Date, "yyyy-MM-dd", CultureInfo.InvariantCulture), last = first;
                while (j + 1 < ordered.Count && ordered[j + 1].IsWorkday == ordered[i].IsWorkday && DateTime.ParseExact(ordered[j + 1].Date, "yyyy-MM-dd", CultureInfo.InvariantCulture) == last.AddDays(1)) { j++; last = last.AddDays(1); }
                string low = ordered[i].Date, high = ordered[j].Date;
                var row = new Grid { Margin = new Thickness(0, 2, 0, 2) };
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                var txt = new TextBlock { Text = low + (low == high ? "" : " 至 " + high) + (ordered[i].IsWorkday ? "  上班" : "  休息"), FontSize = 13, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center };
                row.ColumnSpacing = 10;
                txt.TextWrapping = TextWrapping.Wrap;
                var del = new Button
                {
                    Content = "撤销安排", Height = 30, MinWidth = 0, FontSize = 12,
                    Padding = new Thickness(10, 2, 10, 2), CornerRadius = new CornerRadius(8),
                    BorderThickness = new Thickness(0), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    Foreground = subInkBrush, VerticalAlignment = VerticalAlignment.Center
                };
                del.Resources["ButtonBackgroundPointerOver"] = timeHoverBrush;
                del.Resources["ButtonBackgroundPressed"] = timePressedBrush;
                del.Resources["ButtonForegroundPointerOver"] = inkBrush;
                del.Resources["ButtonForegroundPressed"] = inkBrush;
                ToolTipService.SetToolTip(del, "撤销这段日期的手动安排，按每周规则和节假日安排计算。保存后生效。");
                del.Click += (_, __) => { adjustments.RemoveAll(a => string.CompareOrdinal(a.Date, low) >= 0 && string.CompareOrdinal(a.Date, high) <= 0); RenderAdjustments(); };
                Grid.SetColumn(txt, 0); row.Children.Add(txt);
                Grid.SetColumn(del, 1); row.Children.Add(del);
                adjustmentRows.Children.Add(row);
                i = j + 1;
            }
            refreshAdjustmentReveal?.Invoke();
        }

        FrameworkElement BuildCareContent()
        {
            var grid = new Grid { ColumnSpacing = 12 };
            grid.ColumnDefinitions.Add(new ColumnDefinition()); grid.ColumnDefinitions.Add(new ColumnDefinition());
            water = CreateGreenSwitch(current.WaterReminder); walk = CreateGreenSwitch(current.WalkReminder);
            waterMinutes = Math.Clamp(current.WaterMinutes, 1, 720);
            walkMinutes = Math.Clamp(current.WalkMinutes, 1, 720);
            waterIntervalButton = CreateReminderIntervalButton(true);
            walkIntervalButton = CreateReminderIntervalButton(false);
            var switches = new[] { water, walk }; var inputs = new[] { waterIntervalButton, walkIntervalButton };
            var titles = new[] { "提醒喝水", "活动一下" };
            for (int i = 0; i < 2; i++)
            {
                var column = new StackPanel { Spacing = 8 };
                var row = new Grid(); row.ColumnDefinitions.Add(new ColumnDefinition()); row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                row.Children.Add(new TextBlock { Text = titles[i], FontSize = 13, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center });
                Grid.SetColumn(switches[i], 1); row.Children.Add(switches[i]); column.Children.Add(row);
                column.Children.Add(new TextBlock { Text = "提醒间隔", FontSize = 13, Foreground = subInkBrush }); column.Children.Add(inputs[i]);
                Grid.SetColumn(column, i); grid.Children.Add(column);
            }
            var panel = new StackPanel { Spacing = 12 };
            panel.Children.Add(grid);
            panel.Children.Add(new TextBlock { Text = "提醒方式", FontSize = 13, Foreground = inkBrush });
            var modes = new Grid { ColumnSpacing = 2 };
            var modeButtons = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton[2];
            reminderPopup = current.ReminderPopup;
            for (int i = 0; i < modeButtons.Length; i++)
            {
                bool popup = i == 1;
                var button = new Microsoft.UI.Xaml.Controls.Primitives.ToggleButton
                {
                    Content = popup ? "弹窗提醒" : "挂件内提醒", IsChecked = popup == reminderPopup,
                    HorizontalAlignment = HorizontalAlignment.Stretch, MinHeight = 32, MinWidth = 0,
                    FontSize = 13, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0),
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Foreground = inkBrush
                };
                foreach (string state in new[] { "", "PointerOver", "Pressed" })
                {
                    button.Resources["ToggleButtonBackgroundChecked" + state] = restPresetSelectionBrush;
                    button.Resources["ToggleButtonForegroundChecked" + state] = inkBrush;
                }
                button.Click += (_, __) =>
                {
                    button.IsChecked = true;
                    if (reminderPopup == popup) return;
                    reminderPopup = popup;
                    modeButtons[popup ? 0 : 1].IsChecked = false;
                    UpdatePopupOptionsReveal(popup);
                };
                modeButtons[i] = button;
                modes.ColumnDefinitions.Add(new ColumnDefinition());
                Grid.SetColumn(button, i);
                modes.Children.Add(button);
            }
            panel.Children.Add(new Border { Child = modes, Padding = new Thickness(3),
                CornerRadius = new CornerRadius(10), Background = inputBackgroundBrush });
            var popupOptions = new StackPanel { Spacing = 10, Margin = new Thickness(0, 6, 0, 2) };
            reminderPosition = current.ReminderPosition;
            reminderX = current.ReminderX;
            reminderY = current.ReminderY;
            var positionSummary = new TextBlock { FontSize = 12, Foreground = subInkBrush };
            bool IsCenteredPosition()
            {
                if (reminderPosition == "center") return true;
                if (reminderPosition != "custom") return false;
                var area = DisplayArea.GetFromPoint(new PointInt32(reminderX, reminderY), DisplayAreaFallback.Primary).WorkArea;
                double dpi = Math.Max(96, GetDpiForWindow(hwnd)) / 96d;
                double dipWidth = double.IsFinite(current.ReminderWidth) ? Math.Clamp(current.ReminderWidth, 280, 800) : 360;
                double dipHeight = double.IsFinite(current.ReminderHeight) ? Math.Clamp(current.ReminderHeight, 190, 600) : 205;
                int width = Math.Min(area.Width, (int)Math.Ceiling(dipWidth * dpi));
                int height = Math.Min(area.Height, (int)Math.Ceiling(dipHeight * dpi));
                return Math.Abs(reminderX - (area.X + (area.Width - width) / 2)) <= 2 &&
                    Math.Abs(reminderY - (area.Y + (area.Height - height) / 2)) <= 2;
            }
            void RefreshPositionSummary()
            {
                int index = Array.IndexOf(ReminderPositions, reminderPosition);
                string[] names = { "右下角", "左下角", "右上角", "左上角", "屏幕居中" };
                positionSummary.Text = "当前位置：" + (IsCenteredPosition() ? "屏幕居中" : index >= 0 ? names[index] : "自定义");
            }
            RefreshPositionSummary();
            var positionCard = new StackPanel { Spacing = 6 };
            positionCard.Children.Add(new TextBlock { Text = "弹窗位置", FontSize = 13, Foreground = inkBrush });
            positionCard.Children.Add(positionSummary);
            var dragIcon = new Grid { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center };
            dragIcon.Children.Add(new Microsoft.UI.Xaml.Shapes.Path
            {
                // Two overlapping window frames with a pointer tail, matching the
                // settings icon language instead of a generic move cross.
                Data = (Geometry)Microsoft.UI.Xaml.Markup.XamlBindingHelper.ConvertValue(typeof(Geometry),
                    "M8.6,1.8 L16.2,1.8 A2.2,2.2 0 0 1 18.4,4 L18.4,10.1 A2.2,2.2 0 0 1 16.2,12.3 L12.2,12.3 " +
                    "M3.4,8.7 L9.1,8.7 A1.8,1.8 0 0 1 10.9,10.5 L10.9,15.1 A1.8,1.8 0 0 1 9.1,16.9 L4.3,16.9 L1.3,18.7 L2.3,15.7 A1.8,1.8 0 0 1 1.7,14.2 L1.7,10.5 A1.8,1.8 0 0 1 3.4,8.7 Z"),
                Stroke = accentBlue, StrokeThickness = 1.6,
                StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round, StrokeLineJoin = PenLineJoin.Round
            });
            dragIcon.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 2.6, Height = 2.6, Fill = accentBlue,
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(13.9, 3.6, 0, 0)
            });
            var positionButton = new Button
            {
                Content = new StackPanel
                {
                    Orientation = Orientation.Horizontal, Spacing = 8,
                    HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                    Children =
                    {
                        dragIcon,
                        new TextBlock { Text = "调整位置", FontSize = 13, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center }
                    }
                },
                HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Center, Height = 42,
                CornerRadius = new CornerRadius(12), Background = inputBackgroundBrush,
                BorderBrush = dividerBrush, BorderThickness = new Thickness(1), Foreground = inkBrush
            };
            positionButton.Resources["ButtonBackgroundPointerOver"] = timeHoverBrush;
            positionButton.Resources["ButtonBackgroundPressed"] = timePressedBrush;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(positionButton, "调整位置");
            ToolTipService.SetToolTip(positionButton, "打开预览窗口，拖动调整弹窗位置");
            positionButton.Click += (_, __) => ShowPositionPreview(RefreshPositionSummary);
            positionCard.Children.Add(positionButton);
            popupOptions.Children.Add(new Border
            {
                CornerRadius = new CornerRadius(18), Background = inputBackgroundBrush,
                BorderBrush = dividerBrush, BorderThickness = new Thickness(1),
                Padding = new Thickness(16, 12, 16, 12), Child = positionCard
            });
            popupOptions.Visibility = reminderPopup ? Visibility.Visible : Visibility.Collapsed;
            // A switch between 挂件内提醒 and 弹窗提醒 grows/collapses the position
            // card instead of snapping the section height.
            popupOptionsPanel = popupOptions;
            popupOptionsReveal = new Border
            {
                Child = popupOptions,
                Visibility = popupOptions.Visibility,
                Opacity = popupOptions.Visibility == Visibility.Visible ? 1 : 0,
                IsHitTestVisible = popupOptions.Visibility == Visibility.Visible
            };
            panel.Children.Add(popupOptionsReveal);
            return panel;
        }

        void UpdatePopupOptionsReveal(bool visible)
        {
            if (popupOptionsReveal == null) return;
            // A collapsed child measures to zero; keep it visible so the card can
            // be measured and faded out instead of flashing an empty slot.
            popupOptionsPanel.Visibility = Visibility.Visible;
            double contentWidth = Math.Max(1, popupOptionsReveal.ActualWidth > 0 ? popupOptionsReveal.ActualWidth :
                popupOptionsPanel.ActualWidth > 0 ? popupOptionsPanel.ActualWidth : form.ActualWidth - 32);
            popupOptionsPanel.Measure(new Windows.Foundation.Size(contentWidth, double.PositiveInfinity));
            double targetHeight = popupOptionsPanel.DesiredSize.Height;
            double height = visible ? targetHeight : 0;
            double currentHeight = animatingPopupOptions ? popupOptionsHeight :
                popupOptionsReveal.Visibility == Visibility.Collapsed ? 0 : popupOptionsReveal.ActualHeight;
            popupOptionsStartHeight = currentHeight; popupOptionsTargetHeight = height;
            popupOptionsStartOpacity = popupOptionsReveal.Opacity; popupOptionsTargetOpacity = visible ? 1 : 0;
            popupOptionsDuration = visible ? 260 : 300;
            popupOptionsElapsed = 0;
            popupOptionsLastTick = 0;
            popupOptionsReveal.IsHitTestVisible = visible;
            if (!root.IsLoaded || !animationSettings.AnimationsEnabled ||
                (Math.Abs(height - currentHeight) < .5 && Math.Abs(popupOptionsTargetOpacity - popupOptionsReveal.Opacity) < .01))
            { FinishPopupOptionsReveal(); return; }
            popupOptionsReveal.Visibility = Visibility.Visible;
            popupOptionsClock.Restart();
            if (!animatingPopupOptions) { animatingPopupOptions = true; CompositionTarget.Rendering += AnimatePopupOptionsReveal; }
            AnimatePopupOptionsReveal(null, null!);
        }

        void AnimatePopupOptionsReveal(object? sender, object args)
        {
            if (windowClosed) { CompositionTarget.Rendering -= AnimatePopupOptionsReveal; animatingPopupOptions = false; popupOptionsClock.Stop(); return; }
            double now = popupOptionsClock.Elapsed.TotalMilliseconds;
            // The reminder-mode flyout blocks rendering for ~150ms while it
            // closes. Advancing by wall time made the card jump 38% when frames
            // resumed; cap each tick so the collapse continues from where it was.
            double delta = popupOptionsLastTick == 0 ? 0 : Math.Min(20, Math.Max(0, now - popupOptionsLastTick));
            popupOptionsLastTick = now;
            popupOptionsElapsed += delta;
            double position = animationSettings.AnimationsEnabled ? Math.Clamp(popupOptionsElapsed / popupOptionsDuration, 0, 1) : 1;
            double eased = position * position * (3 - 2 * position);
            popupOptionsHeight = popupOptionsStartHeight + (popupOptionsTargetHeight - popupOptionsStartHeight) * eased;
            double opacity = popupOptionsStartOpacity + (popupOptionsTargetOpacity - popupOptionsStartOpacity) * eased;
            popupOptionsReveal.Height = popupOptionsHeight;
            popupOptionsReveal.Opacity = opacity;
            // The parent StackPanel reserves 12px of spacing as soon as the card
            // becomes visible; cancel it while the card is still near zero height.
            popupOptionsReveal.Margin = new Thickness(0, -12 * (1 - eased), 0, 0);
            // Keep the caption gap proportional so the first millimetres of the
            // reveal do not jump by the full top margin.
            popupOptionsPanel.Margin = new Thickness(0, 6 * opacity, 0, 2 * opacity);
            double width = Math.Max(1, popupOptionsReveal.ActualWidth > 0 ? popupOptionsReveal.ActualWidth : popupOptionsPanel.ActualWidth);
            popupOptionsClip.Rect = new Windows.Foundation.Rect(0, 0, width, Math.Max(0, popupOptionsHeight));
            popupOptionsReveal.Clip = popupOptionsClip;
            if (position >= 1) FinishPopupOptionsReveal();
        }

        void FinishPopupOptionsReveal()
        {
            CompositionTarget.Rendering -= AnimatePopupOptionsReveal; animatingPopupOptions = false; popupOptionsClock.Stop();
            bool show = popupOptionsTargetOpacity > 0;
            popupOptionsReveal.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            popupOptionsPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
            popupOptionsReveal.Height = double.NaN;
            popupOptionsReveal.Opacity = show ? 1 : 0;
            popupOptionsReveal.Clip = null;
            popupOptionsReveal.IsHitTestVisible = show;
            popupOptionsReveal.Margin = new Thickness(0);
            popupOptionsPanel.Margin = new Thickness(0, 6, 0, 2);
        }

        void ShowPositionPreview(Action onSaved)
        {
            if (positionPreview != null) { positionPreview.Activate(); return; }
            var preview = new Window { Title = "设置弹窗位置" };
            positionPreview = preview;
            IntPtr handle = WinRT.Interop.WindowNative.GetWindowHandle(preview);
            var appWindow = AppWindow.GetFromWindowId(Microsoft.UI.Win32Interop.GetWindowIdFromWindow(handle));
            if (appWindow.Presenter is OverlappedPresenter presenter)
            {
                presenter.SetBorderAndTitleBar(false, false);
                presenter.IsResizable = false; presenter.IsMaximizable = false; presenter.IsMinimizable = false;
                presenter.IsAlwaysOnTop = true;
            }
            preview.ExtendsContentIntoTitleBar = true;
            preview.SetTitleBar(null);
            int style = GetWindowLong(handle, -16);
            SetWindowLong(handle, -16, (style & ~(0x00C00000 | 0x00040000 | 0x00020000 | 0x00010000)) | unchecked((int)0x80000000));
            SetWindowPos(handle, IntPtr.Zero, 0, 0, 0, 0, 0x0037);
            int round = 1, noBorder = -2, ncDisabled = 1;
            DwmSetWindowAttribute(handle, 2, ref ncDisabled, 4);
            DwmSetWindowAttribute(handle, 33, ref round, 4);
            DwmSetWindowAttribute(handle, 34, ref noBorder, 4);

            var area = reminderPosition == "custom"
                ? DisplayArea.GetFromPoint(new PointInt32(reminderX, reminderY), DisplayAreaFallback.Primary).WorkArea
                : DisplayArea.GetFromWindowId(native.Id, DisplayAreaFallback.Primary).WorkArea;
            double dpi = Math.Max(96, GetDpiForWindow(hwnd)) / 96d;
            double width = double.IsFinite(current.ReminderWidth) ? Math.Clamp(current.ReminderWidth, 280, 800) : 360;
            double height = double.IsFinite(current.ReminderHeight) ? Math.Clamp(current.ReminderHeight, 190, 600) : 205;
            var bounds = MainWindow.GetReminderBounds(area, reminderPosition, width, height, dpi);
            if (reminderPosition == "custom")
            {
                bounds.X = Math.Clamp(reminderX, area.X, area.X + area.Width - bounds.Width);
                bounds.Y = Math.Clamp(reminderY, area.Y, area.Y + area.Height - bounds.Height);
            }
            appWindow.MoveAndResize(bounds);

            const double corner = 24;
            var shell = new Grid { RequestedTheme = root.ActualTheme };
            shell.Resources["ContentControlThemeFontFamily"] = AppTypography.Ui;
            var previewTextStyle = new Style(typeof(TextBlock));
            previewTextStyle.Setters.Add(new Setter(TextBlock.FontFamilyProperty, AppTypography.Ui));
            shell.Resources[typeof(TextBlock)] = previewTextStyle;
            SystemBackdrop? previewAcrylic = null;
            if (Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported())
            {
                try { previewAcrylic = new DesktopAcrylicBackdrop(); }
                catch { }
            }
            var frosted = new SystemBackdropElement
            {
                CornerRadius = new CornerRadius(corner), IsHitTestVisible = false,
                SystemBackdrop = previewAcrylic
            };
            bool previewDark = root.ActualTheme == ElementTheme.Dark;
            var tint = new Border
            {
                CornerRadius = new CornerRadius(corner),
                Background = previewAcrylic != null
                    ? (Brush)glassTintBrush
                    : new SolidColorBrush(previewDark ? Windows.UI.Color.FromArgb(246, 32, 32, 36) : Windows.UI.Color.FromArgb(248, 244, 244, 248)),
                IsHitTestVisible = false
            };
            var sheen = new Border
            {
                CornerRadius = new CornerRadius(corner - 1), Background = glassSheenBrush,
                Height = 132, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false
            };
            var rim = new Border
            {
                CornerRadius = new CornerRadius(corner), BorderThickness = new Thickness(1),
                BorderBrush = glassRimBrush, IsHitTestVisible = false
            };
            var content = new Grid { Margin = new Thickness(10), Padding = new Thickness(16, 13, 16, 13) };
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            content.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            content.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var heading = new StackPanel { Spacing = 3 };
            heading.Children.Add(new TextBlock { Text = "设置弹窗位置", FontSize = 16, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = inkBrush });
            heading.Children.Add(new TextBlock { Text = "拖动窗口到想要的位置", FontSize = 12, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap });
            content.Children.Add(heading);
            var coordinate = new TextBlock { FontSize = 12, Foreground = subInkBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            Grid.SetRow(coordinate, 1); content.Children.Add(coordinate);
            var actions = new Grid { ColumnSpacing = 8 };
            for (int i = 0; i < 3; i++) actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            Button MakeButton(string label, bool primary)
            {
                var button = new Button
                {
                    Content = label, Height = 34, HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center, Padding = new Thickness(2, 0, 2, 0),
                    CornerRadius = new CornerRadius(10), FontSize = 13,
                    FontWeight = primary ? Microsoft.UI.Text.FontWeights.SemiBold : Microsoft.UI.Text.FontWeights.Normal,
                    BorderThickness = primary ? new Thickness(0) : new Thickness(1),
                    BorderBrush = dividerBrush,
                    Background = primary ? accentBlue : inputBackgroundBrush,
                    Foreground = primary ? new SolidColorBrush(Microsoft.UI.Colors.White) : inkBrush
                };
                if (primary)
                {
                    button.Resources["ButtonBackgroundPointerOver"] = accentBlue;
                    button.Resources["ButtonBackgroundPressed"] = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 105, 225));
                    button.Resources["ButtonForegroundPointerOver"] = button.Foreground;
                    button.Resources["ButtonForegroundPressed"] = button.Foreground;
                }
                else
                {
                    button.Resources["ButtonBackgroundPointerOver"] = timeHoverBrush;
                    button.Resources["ButtonBackgroundPressed"] = timePressedBrush;
                    button.Resources["ButtonForegroundPointerOver"] = inkBrush;
                    button.Resources["ButtonForegroundPressed"] = inkBrush;
                }
                return button;
            }
            var center = MakeButton("屏幕居中", false);
            var cancel = MakeButton("取消", false);
            var save = MakeButton("保存位置", true);
            Grid.SetColumn(cancel, 1); Grid.SetColumn(save, 2);
            actions.Children.Add(center); actions.Children.Add(cancel); actions.Children.Add(save);
            Grid.SetRow(actions, 2); content.Children.Add(actions);
            var card = new Border
            {
                Margin = new Thickness(10), CornerRadius = new CornerRadius(16),
                Background = cardBackgroundBrush, Child = content
            };
            shell.Children.Add(frosted); shell.Children.Add(tint); shell.Children.Add(sheen);
            shell.Children.Add(card); shell.Children.Add(rim);
            UiTypography.Apply(shell, root.ActualTheme == ElementTheme.Dark);
            preview.SystemBackdrop = new WinUIEx.TransparentTintBackdrop(Windows.UI.Color.FromArgb(0, 0, 0, 0));
            preview.Content = shell;

            Microsoft.UI.Composition.CompositionRoundedRectangleGeometry? geometry = null;
            WinUIEx.Messaging.WindowMessageMonitor? frameMonitor = new WinUIEx.Messaging.WindowMessageMonitor(handle);
            WinUIEx.Messaging.WindowMessageMonitor? renderMonitor = null;
            IntPtr renderHandle = IntPtr.Zero;
            frameMonitor.WindowMessageReceived += SuppressFrameBackground;
            void UpdateContour()
            {
                // A composition clip keeps antialiased corners; a window region
                // only keeps whole pixels and leaves stair steps.
                double w = shell.ActualWidth, h = shell.ActualHeight;
                if ((w <= 0 || h <= 0) && GetClientRect(handle, out ClientRect client))
                {
                    double scale = Math.Max(96, GetDpiForWindow(handle)) / 96d;
                    w = (client.Right - client.Left) / scale; h = (client.Bottom - client.Top) / scale;
                }
                if (w > 0 && h > 0)
                {
                    var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(shell);
                    if (geometry == null)
                    {
                        geometry = visual.Compositor.CreateRoundedRectangleGeometry();
                        visual.Clip = visual.Compositor.CreateGeometricClip(geometry);
                    }
                    geometry.Size = new System.Numerics.Vector2((float)w, (float)h);
                    geometry.CornerRadius = new System.Numerics.Vector2((float)corner);
                }
                IntPtr render = FindWindowEx(handle, IntPtr.Zero, "Microsoft.UI.Content.DesktopChildSiteBridge", null);
                if (render != IntPtr.Zero && render != renderHandle)
                {
                    renderMonitor?.Dispose(); renderHandle = render;
                    renderMonitor = new WinUIEx.Messaging.WindowMessageMonitor(render);
                    renderMonitor.WindowMessageReceived += SuppressFrameBackground;
                }
            }
            shell.Loaded += (_, __) => UpdateContour();
            shell.SizeChanged += (_, __) => UpdateContour();
            bool IsPreviewCentered()
            {
                var work = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
                var pos = appWindow.Position;
                var size = appWindow.Size;
                return Math.Abs(pos.X - (work.X + (work.Width - size.Width) / 2)) <= 2 &&
                    Math.Abs(pos.Y - (work.Y + (work.Height - size.Height) / 2)) <= 2;
            }
            void RefreshPreview()
            {
                var p = appWindow.Position;
                coordinate.Text = IsPreviewCentered() ? "当前位置：屏幕居中" : $"当前位置：{p.X}，{p.Y}";
            }
            bool resizing = false;
            appWindow.Changed += (_, e) =>
            {
                if (!e.DidPositionChange && !e.DidSizeChange) return;
                if (!resizing)
                {
                    var work = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
                    double scale = Math.Max(96, GetDpiForWindow(handle)) / 96d;
                    int w = Math.Min(work.Width, (int)Math.Ceiling(width * scale));
                    int h = Math.Min(work.Height, (int)Math.Ceiling(height * scale));
                    if (appWindow.Size.Width != w || appWindow.Size.Height != h)
                    {
                        resizing = true; appWindow.Resize(new SizeInt32(w, h)); resizing = false;
                    }
                }
                RefreshPreview();
            };
            bool previewDragging = false;
            ScreenPoint dragStart = default;
            PointInt32 windowStart = default, lastPreviewPos = default;
            EventHandler<object>? previewDragTick = null;
            void StopPreviewDrag()
            {
                if (!previewDragging) return;
                previewDragging = false;
                if (previewDragTick != null) CompositionTarget.Rendering -= previewDragTick;
            }
            previewDragTick = (_, __) =>
            {
                if (!previewDragging) return;
                if ((GetAsyncKeyState(1) & 0x8000) == 0) { StopPreviewDrag(); return; }
                if (GetCursorPos(out var point))
                {
                    int nx = windowStart.X + point.X - dragStart.X;
                    int ny = windowStart.Y + point.Y - dragStart.Y;
                    if (nx != lastPreviewPos.X || ny != lastPreviewPos.Y)
                    {
                        lastPreviewPos = new PointInt32(nx, ny);
                        SetWindowPos(handle, IntPtr.Zero, nx, ny, 0, 0, 0x0015 /* SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE */);
                    }
                }
            };
            shell.PointerPressed += (_, e) =>
            {
                if (!e.GetCurrentPoint(shell).Properties.IsLeftButtonPressed) return;
                for (var source = e.OriginalSource as DependencyObject; source != null && source != shell; source = VisualTreeHelper.GetParent(source))
                    if (source is Button) return;
                if (!GetCursorPos(out dragStart)) return;
                windowStart = lastPreviewPos = appWindow.Position;
                if (!previewDragging)
                {
                    previewDragging = true;
                    CompositionTarget.Rendering += previewDragTick;
                }
                e.Handled = true;
            };
            center.Click += (_, __) =>
            {
                var work = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
                var size = appWindow.Size;
                appWindow.Move(new PointInt32(work.X + (work.Width - size.Width) / 2, work.Y + (work.Height - size.Height) / 2));
            };
            cancel.Click += (_, __) => preview.Close();
            save.Click += (_, __) =>
            {
                var work = DisplayArea.GetFromWindowId(appWindow.Id, DisplayAreaFallback.Primary).WorkArea;
                var pos = appWindow.Position; var size = appWindow.Size;
                bool centered = IsPreviewCentered();
                reminderX = Math.Clamp(pos.X, work.X, work.X + work.Width - Math.Min(size.Width, work.Width));
                reminderY = Math.Clamp(pos.Y, work.Y, work.Y + work.Height - Math.Min(size.Height, work.Height));
                reminderPosition = centered ? "center" : "custom";
                onSaved(); preview.Close();
            };
            preview.Closed += (_, __) =>
            {
                StopPreviewDrag();
                renderMonitor?.Dispose(); frameMonitor.Dispose();
                frosted.SystemBackdrop = null;
                preview.SystemBackdrop = null;
                Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(shell).Clip = null;
                geometry?.Dispose();
                if (positionPreview == preview) positionPreview = null;
            };
            preview.Activate(); UpdateContour(); RefreshPreview();
        }
        static string FormatReminderInterval(int minutes)
            => minutes < 60 ? $"{minutes}分钟" : minutes % 60 == 0 ? $"{minutes / 60}小时" : $"{minutes / 60}小时{minutes % 60}分";

        Button CreateReminderIntervalButton(bool isWater)
        {
            var label = new TextBlock { Text = FormatReminderInterval(isWater ? waterMinutes : walkMinutes), FontSize = 14, Foreground = inkBrush };
            var button = new Button
            {
                Content = label, Height = 32, CornerRadius = new CornerRadius(8),
                Background = inputBackgroundBrush, BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Stretch, HorizontalContentAlignment = HorizontalAlignment.Center
            };
            button.Resources["ButtonBackgroundPointerOver"] = timeHoverBrush;
            button.Resources["ButtonBackgroundPressed"] = timePressedBrush;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, (isWater ? "喝水" : "活动") + "提醒间隔，小时和分钟");
            UiTypography.Preserve(button);
            ToolTipService.SetToolTip(button, "滚动或输入提醒间隔，1分钟至12小时");
            button.Click += (_, __) => ShowTimeWheelCore(button, label, false, false,
                value => { if (isWater) waterMinutes = value; else walkMinutes = value; },
                isWater ? waterMinutes : walkMinutes);
            return button;
        }

        internal void RefreshMouseClickThrough(bool enabled)
        {
            current.MouseClickThrough = enabled;
            if (mouseClickThrough != null) mouseClickThrough.IsOn = enabled;
            UpdateHoverDragAvailability();
        }

        internal void RefreshStealthClockMode(bool enabled)
        {
            current.StealthClockMode = enabled;
            syncingStealthClock = true;
            try
            {
                if (stealthClock != null) stealthClock.IsOn = enabled;
            }
            finally { syncingStealthClock = false; }
            UpdatePrefSummary();
            UpdateStealthLinkages();
        }

        void UpdateHoverDragAvailability()
        {
            bool enabled = mouseClickThrough?.IsOn == true;
            if (hoverDragRow is null) return;
            hoverOptionsRevealAction?.Invoke(enabled);
        }

        void BuildWindowOptionsCard()
        {
            var row = new Grid();
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var title = new TextBlock { Text = "始终置顶", FontSize = 14, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center };
            topmost = CreateGreenSwitch(current.Topmost);
            Grid.SetColumn(title, 0); row.Children.Add(title);
            Grid.SetColumn(topmost, 1); row.Children.Add(topmost);
            var behavior = new StackPanel { Spacing = 14 };
            behavior.Children.Add(row);
            behavior.Children.Add(new Border { Height = 1, Background = dividerBrush });
            var throughRow = new Grid { ColumnSpacing = 12 };
            throughRow.ColumnDefinitions.Add(new ColumnDefinition());
            throughRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var throughLabels = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            throughLabels.Children.Add(new TextBlock { Text = "鼠标穿透", FontSize = 14, Foreground = inkBrush, TextWrapping = TextWrapping.Wrap });
            throughLabels.Children.Add(new TextBlock { Text = "点击可操作下层窗口", FontSize = 12, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap });
            mouseClickThrough = CreateGreenSwitch(current.MouseClickThrough);
            mouseClickThrough.VerticalAlignment = VerticalAlignment.Center;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(mouseClickThrough, "鼠标穿透");
            ToolTipService.SetToolTip(mouseClickThrough, "开启后点击穿透到桌面；悬停可临时拖动挂件");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(mouseClickThrough, "开启后点击穿透到桌面；悬停可临时拖动挂件");
            throughRow.Children.Add(throughLabels);
            Grid.SetColumn(mouseClickThrough, 1); throughRow.Children.Add(mouseClickThrough);
            behavior.Children.Add(throughRow);

            hoverDragRow = new Grid { ColumnSpacing = 12 };
            hoverDragRow.ColumnDefinitions.Add(new ColumnDefinition());
            hoverDragRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var hoverLabels = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            hoverLabels.Children.Add(new TextBlock { Text = "悬停拖动", FontSize = 14, Foreground = inkBrush, TextWrapping = TextWrapping.Wrap });
            int initialDragSeconds = Math.Clamp(current.HoverDragSeconds, 1, 3);
            var hoverDragHint = new TextBlock { Text = $"悬停 {initialDragSeconds} 秒后可拖动", FontSize = 12, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap };
            hoverLabels.Children.Add(hoverDragHint);
            hoverDragSeconds = new ComboBox
            {
                Height = 34, Width = 92, MinWidth = 0, FontSize = 13, Background = inputBackgroundBrush,
                Foreground = inkBrush, BorderThickness = new Thickness(0), CornerRadius = new CornerRadius(8),
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
            };
            for (int seconds = 1; seconds <= 3; seconds++) hoverDragSeconds.Items.Add(seconds + " 秒");
            hoverDragSeconds.SelectedIndex = initialDragSeconds - 1;
            hoverDragSeconds.SelectionChanged += (_, __) =>
            {
                int seconds = hoverDragSeconds.SelectedIndex + 1;
                if (seconds >= 1) hoverDragHint.Text = $"悬停 {seconds} 秒后可拖动";
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(hoverDragSeconds, "鼠标穿透悬停拖动时长");
            ToolTipService.SetToolTip(hoverDragSeconds, "鼠标穿透时，悬停该时长即可临时拖动挂件");
            hoverDragRow.Children.Add(hoverLabels);
            Grid.SetColumn(hoverDragSeconds, 1); hoverDragRow.Children.Add(hoverDragSeconds);

            var hoverOptions = new StackPanel { Spacing = 14 };
            hoverOptions.Children.Add(hoverDragRow);
            hoverOptions.Children.Add(BuildHoverEffectSelector());

            // These two rows only exist while click-through is on; they reveal
            // with an eased height/opacity transition.
            var hoverReveal = new Border { Child = hoverOptions, Visibility = Visibility.Collapsed };
            var hoverClip = new RectangleGeometry();
            var hoverClock = new Stopwatch();
            bool hoverShown = !current.MouseClickThrough, hoverAnimating = false;
            double hoverHeight = 0, hoverFrom = 0, hoverTarget = 0, hoverOpacityFrom = 0;
            void FinishHoverReveal()
            {
                CompositionTarget.Rendering -= AnimateHoverReveal;
                hoverClock.Stop(); hoverAnimating = false; hoverHeight = hoverTarget;
                hoverReveal.Height = double.NaN; hoverOptions.Height = double.NaN;
                hoverReveal.Clip = null;
                hoverReveal.Visibility = hoverShown ? Visibility.Visible : Visibility.Collapsed;
                hoverReveal.Opacity = hoverShown ? 1 : 0;
                hoverReveal.IsHitTestVisible = hoverShown;
            }
            void AnimateHoverReveal(object? sender, object args)
            {
                double progress = animationSettings.AnimationsEnabled ? Math.Clamp(hoverClock.Elapsed.TotalMilliseconds / 220, 0, 1) : 1;
                double eased = progress * progress * (3 - 2 * progress);
                hoverHeight = hoverFrom + (hoverTarget - hoverFrom) * eased;
                hoverReveal.Height = hoverHeight;
                hoverReveal.Opacity = hoverOpacityFrom + ((hoverShown ? 1 : 0) - hoverOpacityFrom) * eased;
                hoverClip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, behavior.ActualWidth), Math.Max(0, hoverHeight));
                hoverReveal.Clip = hoverClip;
                if (progress >= 1) FinishHoverReveal();
            }
            void SetHoverOptionsVisible(bool show)
            {
                if (hoverShown == show && !hoverAnimating) return;
                hoverShown = show;
                hoverFrom = hoverAnimating ? hoverHeight : hoverReveal.Visibility == Visibility.Collapsed ? 0 : hoverReveal.ActualHeight;
                hoverOptions.Height = double.NaN;
                hoverOptions.Measure(new Windows.Foundation.Size(Math.Max(1, behavior.ActualWidth), double.PositiveInfinity));
                double natural = hoverOptions.DesiredSize.Height;
                hoverTarget = show ? natural : 0;
                hoverOpacityFrom = hoverReveal.Visibility == Visibility.Collapsed ? 0 : hoverReveal.Opacity;
                hoverReveal.IsHitTestVisible = show;
                if (!root.IsLoaded || !animationSettings.AnimationsEnabled) { FinishHoverReveal(); return; }
                hoverOptions.Height = natural;
                hoverReveal.Visibility = Visibility.Visible;
                hoverClock.Restart();
                if (!hoverAnimating) { hoverAnimating = true; CompositionTarget.Rendering += AnimateHoverReveal; }
                AnimateHoverReveal(null, null!);
            }
            hoverOptionsRevealAction = SetHoverOptionsVisible;
            behavior.Children.Add(hoverReveal);
            Closed += (_, __) => { CompositionTarget.Rendering -= AnimateHoverReveal; hoverClock.Stop(); };
            mouseClickThrough.Toggled += (_, __) => UpdateHoverDragAvailability();
            UpdateHoverDragAvailability();
            behavior.Children.Add(new Border { Height = 1, Background = dividerBrush });
            var stealthRow = new Grid { ColumnSpacing = 12 };
            stealthRow.ColumnDefinitions.Add(new ColumnDefinition());
            stealthRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var stealthLabels = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            stealthLabels.Children.Add(new TextBlock { Text = "防窥时钟", FontSize = 14, Foreground = inkBrush, TextWrapping = TextWrapping.Wrap });
            stealthClockSubtitle = new TextBlock { Text = "伪装为极简桌面时钟", FontSize = 12, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap };
            stealthLabels.Children.Add(stealthClockSubtitle);
            stealthClock = CreateGreenSwitch(current.StealthClockMode);
            stealthClock.VerticalAlignment = VerticalAlignment.Center;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(stealthClock, "防窥时钟");
            ToolTipService.SetToolTip(stealthClock, "隐藏薪资与下班倒计时，伪装为极简桌面时钟");
            stealthRow.Children.Add(stealthLabels);
            Grid.SetColumn(stealthClock, 1); stealthRow.Children.Add(stealthClock);
            behavior.Children.Add(stealthRow);
            var stealthKeyRow = new Grid { ColumnSpacing = 12 };
            stealthKeyRow.ColumnDefinitions.Add(new ColumnDefinition());
            stealthKeyRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var stealthKeyLabels = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            stealthKeyLabels.Children.Add(new TextBlock { Text = "防窥快捷键", FontSize = 13, Foreground = inkBrush, TextWrapping = TextWrapping.Wrap });
            var stealthKeyHint = new TextBlock { Text = "全局一键切换防窥", FontSize = 12, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap };
            stealthKeyLabels.Children.Add(stealthKeyHint);
            stealthHotkeyValue = current.StealthHotkey ?? "Ctrl+Shift+H";
            bool stealthHotkeyConflict = false;
            static string FormatHotkeyLabel(string raw) => string.IsNullOrWhiteSpace(raw) ? "未设置" : raw.Replace("+", " + ");
            bool IsHotkeyAvailable(string spec)
            {
                if (string.IsNullOrWhiteSpace(spec)) return true;
                if (string.Equals(spec, current.StealthHotkey ?? "", StringComparison.OrdinalIgnoreCase)) return true;
                if (!MainWindow.TryParseHotkey(spec, out uint mods, out uint vk)) return false;
                if (RegisterHotKey(hwnd, 0x5951, mods | 0x4000u, vk))
                {
                    UnregisterHotKey(hwnd, 0x5951);
                    return true;
                }
                return false;
            }
            stealthHotkeyButton = new Button
            {
                MinWidth = 128,
                Height = 32,
                Padding = new Thickness(12, 0, 12, 0),
                CornerRadius = new CornerRadius(9),
                FontSize = 12.5,
                FontFamily = AppTypography.Ui,
                Background = inputBackgroundBrush,
                Foreground = inkBrush,
                BorderBrush = dividerBrush,
                BorderThickness = new Thickness(1),
                VerticalAlignment = VerticalAlignment.Center,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                Content = FormatHotkeyLabel(stealthHotkeyValue)
            };
            stealthHotkeyButton.Resources["ButtonBackgroundPointerOver"] = timeHoverBrush;
            stealthHotkeyButton.Resources["ButtonBackgroundPressed"] = timePressedBrush;
            void UpdateHotkeyButtonVisual()
            {
                stealthHotkeyButton.Content = recordingStealthHotkey ? "按下快捷键…" : FormatHotkeyLabel(stealthHotkeyValue);
                stealthHotkeyButton.BorderBrush = recordingStealthHotkey ? accentBlue : (stealthHotkeyConflict ? updateErrorInkBrush : dividerBrush);
                stealthHotkeyButton.BorderThickness = new Thickness(recordingStealthHotkey || stealthHotkeyConflict ? 1.5 : 1);
                stealthHotkeyButton.Foreground = recordingStealthHotkey ? accentBlue : (stealthHotkeyConflict ? updateErrorInkBrush : (string.IsNullOrWhiteSpace(stealthHotkeyValue) ? subInkBrush : inkBrush));
                stealthKeyHint.Text = stealthHotkeyConflict ? "已被其他软件占用，请换一个" : "全局一键切换防窥";
                stealthKeyHint.Foreground = stealthHotkeyConflict ? updateErrorInkBrush : subInkBrush;
            }
            UpdateHotkeyButtonVisual();
            stealthHotkeyButton.Click += (_, __) =>
            {
                recordingStealthHotkey = !recordingStealthHotkey;
                UpdateHotkeyButtonVisual();
                if (recordingStealthHotkey) stealthHotkeyButton.Focus(FocusState.Programmatic);
            };
            stealthHotkeyButton.LostFocus += (_, __) =>
            {
                if (!recordingStealthHotkey) return;
                recordingStealthHotkey = false;
                UpdateHotkeyButtonVisual();
            };
            stealthHotkeyButton.PreviewKeyDown += (_, e) =>
            {
                if (!recordingStealthHotkey) return;
                var key = e.Key;
                if (key == Windows.System.VirtualKey.Escape)
                {
                    e.Handled = true;
                    recordingStealthHotkey = false;
                    UpdateHotkeyButtonVisual();
                    return;
                }
                if (key == Windows.System.VirtualKey.Back || key == Windows.System.VirtualKey.Delete)
                {
                    e.Handled = true;
                    stealthHotkeyValue = "";
                    stealthHotkeyConflict = false;
                    recordingStealthHotkey = false;
                    UpdateHotkeyButtonVisual();
                    return;
                }
                if (key == Windows.System.VirtualKey.Control || key == Windows.System.VirtualKey.LeftControl || key == Windows.System.VirtualKey.RightControl ||
                    key == Windows.System.VirtualKey.Shift || key == Windows.System.VirtualKey.LeftShift || key == Windows.System.VirtualKey.RightShift ||
                    key == Windows.System.VirtualKey.Menu || key == Windows.System.VirtualKey.LeftMenu || key == Windows.System.VirtualKey.RightMenu ||
                    key == Windows.System.VirtualKey.LeftWindows || key == Windows.System.VirtualKey.RightWindows)
                {
                    e.Handled = true;
                    return;
                }
                var mods = new List<string>(3);
                if (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Control).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) mods.Add("Ctrl");
                if (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Menu).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) mods.Add("Alt");
                if (Microsoft.UI.Input.InputKeyboardSource.GetKeyStateForCurrentThread(Windows.System.VirtualKey.Shift).HasFlag(Windows.UI.Core.CoreVirtualKeyStates.Down)) mods.Add("Shift");
                string? mainKey = null;
                if (key >= Windows.System.VirtualKey.A && key <= Windows.System.VirtualKey.Z && mods.Count > 0)
                    mainKey = ((char)('A' + (key - Windows.System.VirtualKey.A))).ToString();
                else if (key >= Windows.System.VirtualKey.Number0 && key <= Windows.System.VirtualKey.Number9 && mods.Count > 0)
                    mainKey = ((char)('0' + (key - Windows.System.VirtualKey.Number0))).ToString();
                else if (key == Windows.System.VirtualKey.Space)
                {
                    e.Handled = true;
                    if (mods.Count > 0) mainKey = "Space";
                    else { stealthKeyHint.Text = "空格需搭配 Ctrl / Alt / Shift 使用"; stealthKeyHint.Foreground = updateErrorInkBrush; return; }
                }
                else if (key >= Windows.System.VirtualKey.F1 && key <= Windows.System.VirtualKey.F12)
                    mainKey = "F" + ((int)(key - Windows.System.VirtualKey.F1) + 1);
                if (mainKey != null)
                {
                    e.Handled = true;
                    mods.Add(mainKey);
                    string candidate = string.Join("+", mods);
                    stealthHotkeyConflict = !IsHotkeyAvailable(candidate);
                    if (!stealthHotkeyConflict) stealthHotkeyValue = candidate;
                    recordingStealthHotkey = false;
                    UpdateHotkeyButtonVisual();
                }
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(stealthHotkeyButton, "防窥快捷键");
            ToolTipService.SetToolTip(stealthHotkeyButton, "点击后直接按下键盘组合键录入，按 Backspace 清空");
            stealthKeyRow.Children.Add(stealthKeyLabels);
            Grid.SetColumn(stealthHotkeyButton, 1); stealthKeyRow.Children.Add(stealthHotkeyButton);
            behavior.Children.Add(stealthKeyRow);
            behavior.Children.Add(new Border { Height = 1, Background = dividerBrush });
            behavior.Children.Add(BuildStartupRow());
            prefSummaryText = new TextBlock { FontSize = 12, Foreground = subInkBrush, TextTrimming = TextTrimming.CharacterEllipsis, Height = 18 };
            topmost.Toggled += (_, __) => UpdatePrefSummary();
            mouseClickThrough.Toggled += (_, __) => UpdatePrefSummary();
            stealthClock.Toggled += (_, __) =>
            {
                UpdatePrefSummary();
                UpdateStealthLinkages();
                if (!syncingStealthClock) previewStealth?.Invoke(stealthClock.IsOn);
            };
            startup.Toggled += (_, __) => UpdatePrefSummary();
            UpdatePrefSummary();
            UpdateStealthLinkages();
            appearanceOptions.Children.Add(CreateOptionsSection("使用偏好", behavior, null, prefSummaryText));
        }

        FrameworkElement CreateOptionsSection(string title, FrameworkElement content, Action? onOpen = null, TextBlock? subtitle = null, FrameworkElement? headerAction = null, Action<Action>? registerEnsureOpen = null, bool scrollToBottomOnOpen = false)
        {
            var section = new StackPanel();
            var transparent = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            var header = new Button
            {
                Background = transparent, BorderThickness = new Thickness(0),
                Padding = new Thickness(0), MinHeight = subtitle != null ? 44 : 34, HorizontalAlignment = HorizontalAlignment.Stretch,
                HorizontalContentAlignment = HorizontalAlignment.Stretch
            };
            header.Resources["ButtonBackgroundPointerOver"] = transparent;
            header.Resources["ButtonBackgroundPressed"] = transparent;
            var heading = new Grid();
            heading.ColumnDefinitions.Add(new ColumnDefinition());
            if (headerAction == null)
                heading.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            if (subtitle != null)
            {
                var labels = new StackPanel { Spacing = 2, VerticalAlignment = VerticalAlignment.Center };
                labels.Children.Add(new TextBlock
                {
                    Text = title, FontSize = 14, LineHeight = 24, LineStackingStrategy = LineStackingStrategy.BlockLineHeight,
                    FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = inkBrush
                });
                labels.Children.Add(subtitle);
                heading.Children.Add(labels);
            }
            else
            {
                heading.Children.Add(new TextBlock
                {
                    Text = title, FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                    Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center
                });
            }
            var arrow = CreateChevron();
            var rotation = (RotateTransform)arrow.RenderTransform;
            FrameworkElement headerContainer;
            Button? arrowButton = null;
            if (headerAction == null)
            {
                var arrowSurface = CreateChevronSurface(header, arrow);
                Grid.SetColumn(arrowSurface, 1); heading.Children.Add(arrowSurface);
                header.Content = heading;
                headerContainer = header;
            }
            else
            {
                header.Content = heading;
                headerAction.Visibility = Visibility.Collapsed;
                headerAction.VerticalAlignment = VerticalAlignment.Center;
                arrowButton = new Button
                {
                    Background = transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0),
                    MinWidth = 0, MinHeight = 0, VerticalAlignment = VerticalAlignment.Center
                };
                arrowButton.Resources["ButtonBackgroundPointerOver"] = transparent;
                arrowButton.Resources["ButtonBackgroundPressed"] = transparent;
                arrowButton.Content = CreateChevronSurface(arrowButton, arrow);
                var bar = new Grid { ColumnSpacing = 8 };
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                bar.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
                bar.Children.Add(header);
                Grid.SetColumn(headerAction, 1); bar.Children.Add(headerAction);
                Grid.SetColumn(arrowButton, 2); bar.Children.Add(arrowButton);
                headerContainer = bar;
            }
            var reveal = new Border { Child = content, Padding = new Thickness(0, 8, 0, 4), Visibility = Visibility.Collapsed };
            var clip = new RectangleGeometry();
            var clock = new Stopwatch();
            bool open = false, animating = false;
            double height = 0, from = 0, target = 0, fromOpacity = 0, fromAngle = 0;
            void Finish()
            {
                CompositionTarget.Rendering -= Animate;
                clock.Stop(); animating = false; height = target;
                reveal.Height = double.NaN; content.Height = double.NaN; reveal.Clip = null;
                reveal.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                reveal.Opacity = open ? 1 : 0; rotation.Angle = open ? 90 : 0;
                if (headerAction != null) headerAction.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                if (open && scrollToBottomOnOpen)
                    DispatcherQueue.TryEnqueue(() => { try { settingsScroll?.ChangeView(null, settingsScroll.ScrollableHeight, null, true); } catch { } });
            }
            void Animate(object? sender, object args)
            {
                double p = animationSettings.AnimationsEnabled ? Math.Clamp(clock.Elapsed.TotalMilliseconds / 260, 0, 1) : 1;
                double eased = p * p * (3 - 2 * p);
                height = from + (target - from) * eased;
                reveal.Height = height; reveal.Opacity = fromOpacity + ((open ? 1 : 0) - fromOpacity) * eased;
                rotation.Angle = fromAngle + ((open ? 90 : 0) - fromAngle) * eased;
                clip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, section.ActualWidth), Math.Max(0, height));
                reveal.Clip = clip;
                if (open && scrollToBottomOnOpen && settingsScroll != null && settingsScroll.ScrollableHeight > 0)
                    settingsScroll.ChangeView(null, settingsScroll.ScrollableHeight, null, true);
                if (p >= 1) Finish();
            }
            void Toggle()
            {
                open = !open;
                if (open) onOpen?.Invoke();
                if (headerAction != null) headerAction.Visibility = open ? Visibility.Visible : Visibility.Collapsed;
                from = animating ? height : reveal.Visibility == Visibility.Collapsed ? 0 : reveal.ActualHeight;
                content.Height = double.NaN;
                content.Measure(new Windows.Foundation.Size(Math.Max(1, section.ActualWidth), double.PositiveInfinity));
                double natural = content.DesiredSize.Height;
                target = open ? natural + reveal.Padding.Top + reveal.Padding.Bottom : 0;
                fromOpacity = reveal.Visibility == Visibility.Collapsed ? 0 : reveal.Opacity;
                fromAngle = rotation.Angle;
                reveal.IsHitTestVisible = open;
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(header, title + (open ? "，收起" : "，展开"));
                if (!animationSettings.AnimationsEnabled) { Finish(); return; }
                content.Height = natural; reveal.Visibility = Visibility.Visible;
                clock.Restart();
                if (!animating) { animating = true; CompositionTarget.Rendering += Animate; }
                Animate(null, null!);
            }
            registerEnsureOpen?.Invoke(() => { if (!open) Toggle(); });
            header.Click += (_, __) => Toggle();
            if (arrowButton != null) arrowButton.Click += (_, __) => Toggle();
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(header, title + "，展开");
            Closed += (_, __) => { CompositionTarget.Rendering -= Animate; clock.Stop(); };
            section.Children.Add(headerContainer); section.Children.Add(reveal);
            return section;
        }
        Grid BuildStartupRow()
        {
            var row = new Grid { ColumnSpacing = 12 };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var labels = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            labels.Children.Add(new TextBlock { Text = "开机启动", FontSize = 14, Foreground = inkBrush, TextWrapping = TextWrapping.Wrap });
            var hint = new TextBlock { Text = "登录后自动显示挂件", FontSize = 12, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap };
            labels.Children.Add(hint);
            bool canRead = true;
            try { startupInitiallyEnabled = StartupRegistration.IsEnabled(); }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
            { canRead = false; hint.Text = "无法读取启动项，请检查系统权限后重试。"; }
            startup = CreateGreenSwitch(startupInitiallyEnabled);
            startup.IsEnabled = canRead;
            startup.VerticalAlignment = VerticalAlignment.Center;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(startup, "开机启动");
            row.Children.Add(labels);
            Grid.SetColumn(startup, 1); row.Children.Add(startup);
            return row;
        }
        FrameworkElement BuildHoverEffectSelector()
        {
            string[] ids = { OffWorkWidget.HoverEffects.Halo, OffWorkWidget.HoverEffects.Aurora, OffWorkWidget.HoverEffects.Orbit };
            int count = ids.Length, repeats = 7, visibleRows = 3;
            double rowHeight = 44, viewportHeight = rowHeight * visibleRows;
            double padding = (viewportHeight - rowHeight) / 2;

            FrameworkElement Icon(string id, double size)
            {
                var host = new Grid { Width = size, Height = size, IsHitTestVisible = false };
                switch (OffWorkWidget.HoverEffects.Normalize(id))
                {
                    case OffWorkWidget.HoverEffects.Halo:
                        var glow = new RadialGradientBrush
                        {
                            Center = new Windows.Foundation.Point(.5, .5),
                            GradientOrigin = new Windows.Foundation.Point(.5, .5),
                            RadiusX = .5, RadiusY = .5
                        };
                        glow.GradientStops.Add(new GradientStop { Offset = 0, Color = Windows.UI.Color.FromArgb(230, accentBlue.Color.R, accentBlue.Color.G, accentBlue.Color.B) });
                        glow.GradientStops.Add(new GradientStop { Offset = .55, Color = Windows.UI.Color.FromArgb(80, accentBlue.Color.R, accentBlue.Color.G, accentBlue.Color.B) });
                        glow.GradientStops.Add(new GradientStop { Offset = 1, Color = Windows.UI.Color.FromArgb(0, accentBlue.Color.R, accentBlue.Color.G, accentBlue.Color.B) });
                        host.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = size * .86, Height = size * .86, Fill = glow, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
                        host.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = size * .22, Height = size * .22, Fill = inkBrush, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center });
                        break;
                    case OffWorkWidget.HoverEffects.Aurora:
                        var aurora = new Canvas { Width = size, Height = size };
                        var auroraBlue = new RadialGradientBrush
                        {
                            Center = new Windows.Foundation.Point(.5, .5),
                            GradientOrigin = new Windows.Foundation.Point(.45, .45),
                            RadiusX = .5, RadiusY = .5
                        };
                        auroraBlue.GradientStops.Add(new GradientStop { Offset = 0, Color = Windows.UI.Color.FromArgb(225, accentBlue.Color.R, accentBlue.Color.G, accentBlue.Color.B) });
                        auroraBlue.GradientStops.Add(new GradientStop { Offset = .6, Color = Windows.UI.Color.FromArgb(70, accentBlue.Color.R, accentBlue.Color.G, accentBlue.Color.B) });
                        auroraBlue.GradientStops.Add(new GradientStop { Offset = 1, Color = Windows.UI.Color.FromArgb(0, accentBlue.Color.R, accentBlue.Color.G, accentBlue.Color.B) });
                        var auroraWarm = new RadialGradientBrush
                        {
                            Center = new Windows.Foundation.Point(.5, .5),
                            GradientOrigin = new Windows.Foundation.Point(.5, .5),
                            RadiusX = .5, RadiusY = .5
                        };
                        auroraWarm.GradientStops.Add(new GradientStop { Offset = 0, Color = Windows.UI.Color.FromArgb(200, 255, 217, 168) });
                        auroraWarm.GradientStops.Add(new GradientStop { Offset = .6, Color = Windows.UI.Color.FromArgb(55, 255, 217, 168) });
                        auroraWarm.GradientStops.Add(new GradientStop { Offset = 1, Color = Windows.UI.Color.FromArgb(0, 255, 217, 168) });
                        var auroraBlueDot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = size * .86, Height = size * .86, Fill = auroraBlue };
                        Canvas.SetLeft(auroraBlueDot, size * .02); Canvas.SetTop(auroraBlueDot, size * .02);
                        var auroraWarmDot = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = size * .58, Height = size * .58, Fill = auroraWarm };
                        Canvas.SetLeft(auroraWarmDot, size * .38); Canvas.SetTop(auroraWarmDot, size * .38);
                        aurora.Children.Add(auroraBlueDot); aurora.Children.Add(auroraWarmDot);
                        host.Children.Add(aurora);
                        break;
                    case OffWorkWidget.HoverEffects.Orbit:
                        var orbit = new Canvas { Width = size, Height = size };
                        var orbitRing = new Microsoft.UI.Xaml.Shapes.Ellipse
                        {
                            Width = size * .74, Height = size * .74, Stroke = accentBlue,
                            StrokeThickness = Math.Max(1, size * .07)
                        };
                        Canvas.SetLeft(orbitRing, size * .13); Canvas.SetTop(orbitRing, size * .13);
                        var orbitDot = new Microsoft.UI.Xaml.Shapes.Ellipse
                        {
                            Width = size * .18, Height = size * .18, Fill = inkBrush
                        };
                        Canvas.SetLeft(orbitDot, size * .67); Canvas.SetTop(orbitDot, size * .1);
                        orbit.Children.Add(orbitRing); orbit.Children.Add(orbitDot);
                        host.Children.Add(orbit);
                        break;
                }
                return host;
            }

            var iconHost = new Grid { Width = 20, Height = 20, VerticalAlignment = VerticalAlignment.Center };
            iconHost.Children.Add(Icon(hoverEffect, 20));
            var effectName = new TextBlock { Text = OffWorkWidget.HoverEffects.DisplayName(hoverEffect), FontSize = 13, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false };
            var arrow = CreateChevron(90); arrow.Width = arrow.Height = 14;
            var selectorContent = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            selectorContent.Children.Add(iconHost); selectorContent.Children.Add(effectName); selectorContent.Children.Add(arrow);
            var selector = new Button
            {
                Content = selectorContent,
                Width = 92, MinWidth = 0, Height = 34,
                Padding = new Thickness(6, 0, 6, 0),
                CornerRadius = new CornerRadius(8),
                Background = inputBackgroundBrush,
                BorderThickness = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Right,
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            selector.Resources["ButtonBackgroundPointerOver"] = inputBackgroundBrush;
            selector.Resources["ButtonBackgroundPressed"] = inputBackgroundBrush;
            ToolTipService.SetToolTip(selector, "选择穿透悬停到点时的特效");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(selector, "悬停特效");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(selector, "HoverEffectSelector");

            var wheelRowsTransform = new TranslateTransform();
            var wheelRows = new StackPanel
            {
                VerticalAlignment = VerticalAlignment.Top,
                UseLayoutRounding = false,
                RenderTransform = wheelRowsTransform
            };
            wheelRows.Children.Add(new Border { Height = padding });
            var rowBorders = new List<Border>();
            var rowScales = new List<CompositeTransform>();
            var wheelClip = new RectangleGeometry { Rect = new Windows.Foundation.Rect(0, 0, 120, viewportHeight) };
            var wheelViewer = new Grid
            {
                Height = viewportHeight,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                Clip = wheelClip,
                UseLayoutRounding = false
            };
            wheelViewer.Children.Add(wheelRows);
            wheelViewer.SizeChanged += (_, __) =>
                wheelClip.Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, wheelViewer.ActualWidth), viewportHeight);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(wheelViewer, "悬停特效选择");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAutomationId(wheelViewer, "HoverEffectWheel");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(wheelViewer, "上下滚动选择悬停特效，点击或关闭完成选择");
            Action<int>? finishRow = null;
            const double hoverIconRestScale = 1, hoverIconSelectedScale = 1.32;
            for (int index = 0; index < count * repeats; index++)
            {
                int wheelIndex = index;
                string id = ids[index % count];
                var rowScale = new CompositeTransform { ScaleX = 1, ScaleY = 1 };
                var icon = Icon(id, 26);
                icon.RenderTransform = rowScale;
                icon.RenderTransformOrigin = new Windows.Foundation.Point(.5, .5);
                var row = new Border { Height = rowHeight, Child = icon, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Opacity = 0 };
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(row, OffWorkWidget.HoverEffects.DisplayName(id));
                row.Tapped += (_, __) => finishRow?.Invoke(wheelIndex);
                rowBorders.Add(row); rowScales.Add(rowScale); wheelRows.Children.Add(row);
            }
            wheelRows.Children.Add(new Border { Height = padding });

            var wheelHost = new Grid { Height = viewportHeight, Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
            var selection = new Border
            {
                Height = rowHeight, VerticalAlignment = VerticalAlignment.Center,
                CornerRadius = new CornerRadius(18), IsHitTestVisible = false
            };
            wheelHost.Children.Add(selection);
            wheelHost.Children.Add(wheelViewer);

            bool wheelOpen = false, wheelSpringing = false;
            double wheelSpringPos = count * 3, wheelSpringVel = 0, wheelSpringGoal = count * 3;
            long wheelSpringLast = 0;
            int previousFirst = 0, previousLast = -1, hoverWheelDelta = 0;
            void ApplyEffect(string id)
            {
                string next = OffWorkWidget.HoverEffects.Normalize(id);
                if (next == hoverEffect) return;
                hoverEffect = next;
                iconHost.Children.Clear();
                iconHost.Children.Add(Icon(hoverEffect, 20));
                effectName.Text = OffWorkWidget.HoverEffects.DisplayName(hoverEffect);
                Microsoft.UI.Xaml.Automation.AutomationProperties.SetHelpText(selector, "当前：" + OffWorkWidget.HoverEffects.DisplayName(hoverEffect));
            }
            void UpdateWheelSelection(bool applySelection = true)
            {
                double position = wheelSpringPos;
                wheelRowsTransform.Y = -position * rowHeight;
                int index = Math.Clamp((int)Math.Round(position), 0, count * repeats - 1);
                if (applySelection && wheelOpen) ApplyEffect(ids[index % count]);
                for (int i = previousFirst; i <= previousLast; i++)
                {
                    rowBorders[i].Opacity = 0;
                    rowScales[i].ScaleX = rowScales[i].ScaleY = 1;
                }
                int first = Math.Max(0, (int)Math.Floor(position) - 3);
                int last = Math.Min(rowBorders.Count - 1, (int)Math.Ceiling(position) + 3);
                for (int i = first; i <= last; i++)
                {
                    double distance = Math.Abs(i - position);
                    rowBorders[i].Opacity = WheelRowOpacity(distance);
                    double proximity = Math.Max(0, 1 - distance);
                    double eased = proximity * proximity * (3 - 2 * proximity);
                    rowScales[i].ScaleX = rowScales[i].ScaleY =
                        hoverIconRestScale + (hoverIconSelectedScale - hoverIconRestScale) * eased;
                }
                previousFirst = first; previousLast = last;
            }
            void PositionWheel(int index)
            {
                wheelSpringPos = wheelSpringGoal = index;
                wheelSpringVel = 0;
                UpdateWheelSelection(false);
            }
            void StepWheel(int direction)
            {
                if (wheelSpringPos < count) { wheelSpringPos += count * 2; wheelSpringGoal += count * 2; }
                else if (wheelSpringPos >= count * (repeats - 1)) { wheelSpringPos -= count * 2; wheelSpringGoal -= count * 2; }
                wheelSpringGoal = Math.Clamp(Math.Round(wheelSpringGoal) + direction, 0, count * repeats - 1);
                if (!animationSettings.AnimationsEnabled)
                {
                    wheelSpringPos = wheelSpringGoal = count * 3 + ((int)wheelSpringGoal % count + count) % count;
                    UpdateWheelSelection();
                    return;
                }
                if (!wheelSpringing)
                {
                    wheelSpringing = true;
                    wheelSpringLast = Stopwatch.GetTimestamp();
                    CompositionTarget.Rendering += AnimateWheelSpring;
                }
            }
            void AnimateWheelSpring(object? sender, object e)
            {
                if (!wheelSpringing) return;
                if (windowClosed || !wheelOpen)
                {
                    wheelSpringing = false;
                    CompositionTarget.Rendering -= AnimateWheelSpring;
                    return;
                }
                long now = Stopwatch.GetTimestamp();
                double dt = Math.Clamp((now - wheelSpringLast) / (double)Stopwatch.Frequency, 0.001, 0.05);
                wheelSpringLast = now;
                const double omega = 15;
                double offset = wheelSpringPos - wheelSpringGoal;
                double slope = wheelSpringVel + omega * offset;
                double decay = Math.Exp(-omega * dt);
                wheelSpringPos = wheelSpringGoal + (offset + slope * dt) * decay;
                wheelSpringVel = (wheelSpringVel - omega * slope * dt) * decay;
                if (Math.Abs(wheelSpringGoal - wheelSpringPos) < .002 && Math.Abs(wheelSpringVel) < .02)
                {
                    wheelSpringPos = Math.Round(wheelSpringGoal);
                    wheelSpringVel = 0; wheelSpringing = false;
                    CompositionTarget.Rendering -= AnimateWheelSpring;
                    int settled = (int)wheelSpringPos;
                    if (settled < count || settled >= count * (repeats - 1))
                        wheelSpringPos = wheelSpringGoal = count * 3 + (settled % count + count) % count;
                    UpdateWheelSelection();
                    return;
                }
                UpdateWheelSelection();
            }
            wheelHost.AddHandler(UIElement.PointerWheelChangedEvent, new PointerEventHandler((_, args) =>
            {
                var props = args.GetCurrentPoint(wheelViewer).Properties;
                if (props.IsHorizontalMouseWheel || props.MouseWheelDelta == 0) return;
                hoverWheelDelta += props.MouseWheelDelta;
                int steps = hoverWheelDelta / 120;
                hoverWheelDelta %= 120;
                if (steps != 0) StepWheel(-steps);
                args.Handled = true;
            }), true);

            var panel = new StackPanel { Width = 104 };
            panel.Children.Add(wheelHost);
            var focusSink = new Button
            {
                Width = 1, Height = 1, Opacity = 0, IsTabStop = true,
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                BorderThickness = new Thickness(0), Padding = new Thickness(0),
                HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top
            };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(focusSink,
                Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            var flyoutRoot = new Grid();
            flyoutRoot.Children.Add(panel);
            flyoutRoot.Children.Add(focusSink);

            var effectMenu = new Flyout { Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Left };
            var menuSurface = new Border
            {
                CornerRadius = new CornerRadius(18), Padding = new Thickness(6), Child = flyoutRoot
            };
            effectMenu.Content = menuSurface;
            var menuStyle = new Style(typeof(FlyoutPresenter));
            menuStyle.Setters.Add(new Setter(Control.PaddingProperty, new Thickness(0)));
            menuStyle.Setters.Add(new Setter(Control.CornerRadiusProperty, new CornerRadius(18)));
            menuStyle.Setters.Add(new Setter(Control.BackgroundProperty, new SolidColorBrush(Microsoft.UI.Colors.Transparent)));
            menuStyle.Setters.Add(new Setter(Control.BorderThicknessProperty, new Thickness(0)));
            effectMenu.FlyoutPresenterStyle = menuStyle;
            finishRow = wheelIndex =>
            {
                ApplyEffect(ids[wheelIndex % count]);
                effectMenu.Hide();
            };

            bool keyboardOpen = false;
            effectMenu.Opening += (_, __) =>
            {
                wheelOpen = false;
                keyboardOpen = selector.FocusState == FocusState.Keyboard;
                panel.RequestedTheme = root.ActualTheme;
                bool dark = root.ActualTheme == ElementTheme.Dark;
                menuSurface.Background = new SolidColorBrush(WheelSurfaceColor(dark));
                selection.Background = WheelSelectionBrush(dark);
            };
            effectMenu.Closing += (_, __) =>
            {
                wheelOpen = false; hoverWheelDelta = 0;
                if (wheelSpringing)
                {
                    wheelSpringing = false;
                    CompositionTarget.Rendering -= AnimateWheelSpring;
                }
            };
            effectMenu.Opened += (_, __) =>
            {
                wheelOpen = true;
                PositionWheel(count * 3 + Math.Max(0, Array.IndexOf(ids, hoverEffect)));
                focusSink.Focus(keyboardOpen ? FocusState.Keyboard : FocusState.Pointer);
            };
            focusSink.KeyDown += (_, args) =>
            {
                int step = args.Key == Windows.System.VirtualKey.Up ? -1
                    : args.Key == Windows.System.VirtualKey.Down ? 1 : 0;
                if (step != 0)
                {
                    StepWheel(step);
                    args.Handled = true;
                }
                else if (args.Key == Windows.System.VirtualKey.Escape)
                {
                    effectMenu.Hide();
                    args.Handled = true;
                }
            };

            void ShowEffectMenu()
            {
                // Always open beside the selector; the footer-aware fallback made
                // the wheel cover the rows at 2K/high-DPI layouts.
                effectMenu.Placement = Microsoft.UI.Xaml.Controls.Primitives.FlyoutPlacementMode.Left;
                effectMenu.ShowAt(selector);
            }
            selector.Click += (_, __) => { if (effectMenu.IsOpen) effectMenu.Hide(); else ShowEffectMenu(); };
            ApplyEffect(hoverEffect);

            var selectorRow = new Grid { ColumnSpacing = 12 };
            selectorRow.ColumnDefinitions.Add(new ColumnDefinition());
            selectorRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var labels = new StackPanel { Spacing = 4, VerticalAlignment = VerticalAlignment.Center };
            labels.Children.Add(new TextBlock { Text = "悬停特效", FontSize = 14, Foreground = inkBrush, TextWrapping = TextWrapping.Wrap });
            labels.Children.Add(new TextBlock { Text = "悬停光标样式", FontSize = 12, Foreground = subInkBrush, TextWrapping = TextWrapping.Wrap });
            selectorRow.Children.Add(labels);
            Grid.SetColumn(selector, 1); selectorRow.Children.Add(selector);
            return selectorRow;
        }

        void BuildFooter()
        {
            var footer = new Border
            {
                Background = footerBackgroundBrush,
                BorderBrush = dividerBrush,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(16, 10, 16, 16)
            };
            footerBar = footer;
            var panel = new StackPanel { Spacing = 8 };
            panel.Children.Add(error);

            var actions = new Grid { ColumnSpacing = 10 };
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            actions.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            var save = new Button
            {
                Content = "保存",
                FontSize = 14, Padding = new Thickness(12, 0, 12, 0),
                Height = 38, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(0),
                Background = accentBlue, Foreground = new SolidColorBrush(Microsoft.UI.Colors.White),
                FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            save.Resources["ButtonBackgroundPointerOver"] = accentBlue;
            save.Resources["ButtonBackgroundPressed"] = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 105, 225));
            save.Resources["ButtonForegroundPointerOver"] = save.Foreground;
            save.Resources["ButtonForegroundPressed"] = save.Foreground;
            save.Click += Save;
            Grid.SetColumn(save, 0); actions.Children.Add(save);

            var cancel = new Button
            {
                Content = "取消", FontSize = 14, Padding = new Thickness(12, 0, 12, 0),
                Height = 38, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(0),
                Background = footerActionBrush, Foreground = inkBrush,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            cancel.Resources["ButtonBackgroundPointerOver"] = selectionBackgroundBrush;
            cancel.Resources["ButtonBackgroundPressed"] = selectionBackgroundBrush;
            cancel.Resources["ButtonForegroundPointerOver"] = inkBrush;
            cancel.Resources["ButtonForegroundPressed"] = inkBrush;
            footerCancel = cancel;
            cancel.Click += (_, __) => CloseSettings();
            Grid.SetColumn(cancel, 1); actions.Children.Add(cancel);

            backToTop = CreateHeaderIconButton("\uE74A", "回到顶部", () => settingsScroll.ChangeView(null, 0, null, false));
            backToTop.Width = backToTop.Height = 36; backToTop.CornerRadius = new CornerRadius(18);
            backToTop.VerticalAlignment = VerticalAlignment.Center;
            backToTop.HorizontalAlignment = HorizontalAlignment.Right;
            backToTop.RenderTransformOrigin = new Windows.Foundation.Point(1, .5);
            backToTop.RenderTransform = footerArrowScale;
            backToTop.BorderThickness = new Thickness(0);
            backToTop.Background = footerActionBrush;
            backToTop.Resources["ButtonBackgroundPointerOver"] = selectionBackgroundBrush;
            backToTop.Resources["ButtonBackgroundPressed"] = selectionBackgroundBrush;
            backToTop.Opacity = 0; backToTop.IsEnabled = false; backToTop.IsHitTestVisible = false; backToTop.IsTabStop = false;
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetAccessibilityView(backToTop, Microsoft.UI.Xaml.Automation.Peers.AccessibilityView.Raw);
            Grid.SetColumn(backToTop, 1); actions.Children.Add(backToTop);
            panel.Children.Add(actions);
            footer.Child = panel;
            footerFade.StartPoint = new Windows.Foundation.Point(0, 0); footerFade.EndPoint = new Windows.Foundation.Point(0, 1);
            footerFade.GradientStops.Add(new GradientStop { Offset = 0 }); footerFade.GradientStops.Add(new GradientStop { Offset = 1 });
            var fade = new Border { Height = 12, VerticalAlignment = VerticalAlignment.Bottom, Background = footerFade, IsHitTestVisible = false };
            Grid.SetRow(fade, 1); root.Children.Add(fade);
            Grid.SetRow(footer, 2); root.Children.Add(footer);
        }

        Border CreateCardBorder(Thickness? padding = null)
        {
            var card = new Border
            {
                CornerRadius = new CornerRadius(16),
                Background = cardBackgroundBrush,
                Padding = padding ?? new Thickness(16),
                Margin = new Thickness(0, 0, 0, 10)
            };
            cardBorders.Add(card);
            return card;
        }

        static void HideTextBoxClearButton(TextBox box)
        {
            box.ApplyTemplate();
            var pending = new Queue<DependencyObject>(); pending.Enqueue(box);
            while (pending.Count > 0)
            {
                var node = pending.Dequeue();
                if (node is FrameworkElement clear && clear.Name == "DeleteButton")
                {
                    clear.Width = clear.MinWidth = clear.MaxWidth = 0;
                    clear.IsHitTestVisible = false;
                }
                for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) pending.Enqueue(VisualTreeHelper.GetChild(node, i));
            }
        }

        TextBox CreateInputBox(string text, bool isReadOnly = false)
        {
            var transparentBorder = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            var box = new TextBox
            {
                Text = text,
                IsReadOnly = isReadOnly,
                MinHeight = 38,
                FontSize = 14, FontFamily = AppTypography.Ui,
                CornerRadius = new CornerRadius(9),
                Background = inputBackgroundBrush, Foreground = inkBrush,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(10, 6, 10, 6),
                VerticalContentAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                UseSystemFocusVisuals = false
            };
            box.Resources["TextControlBackgroundFocused"] = selectionBackgroundBrush;
            box.Resources["TextControlBackgroundPointerOver"] = timeHoverBrush;
            foreach (string state in new[] { "", "PointerOver", "Focused", "Disabled" })
                box.Resources["TextControlBorderBrush" + state] = transparentBorder;
            box.Resources["TextControlBorderThemeThickness"] = new Thickness(0);
            box.Resources["TextControlBorderThemeThicknessFocused"] = new Thickness(0);
            void CenterContent()
            {
                box.ApplyTemplate();
                var pending = new Queue<DependencyObject>(); pending.Enqueue(box);
                while (pending.Count > 0)
                {
                    var node = pending.Dequeue();
                    if (node is ScrollViewer viewer && viewer.Name == "ContentElement")
                    { viewer.VerticalAlignment = VerticalAlignment.Center; break; }
                    for (int i = 0; i < VisualTreeHelper.GetChildrenCount(node); i++) pending.Enqueue(VisualTreeHelper.GetChild(node, i));
                }
            }
            void FitHeight()
            {
                var probe = new TextBlock { Text = "Ag国", FontSize = box.FontSize, FontFamily = box.FontFamily, FontWeight = box.FontWeight };
                probe.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                box.MinHeight = Math.Max(38, Math.Ceiling(probe.DesiredSize.Height + box.Padding.Top + box.Padding.Bottom + 2));
            }
            box.Loaded += (_, __) => { FitHeight(); CenterContent(); };
            box.RegisterPropertyChangedCallback(Control.FontSizeProperty, (_, __) => FitHeight());
            box.RegisterPropertyChangedCallback(Control.FontFamilyProperty, (_, __) => FitHeight());
            FitHeight();
            return box;
        }

        ToggleSwitch CreateGreenSwitch(bool isOn) => SettingsSwitchStyle.Create(isOn);

        void LockSalaryEditor(bool clearDraft = true)
        {
            if (clearDraft) salaryDraft = null;
            salaryAuthorized = false;
            salary.IsReadOnly = true;
            salary.Text = "****";
            if (salaryVisibilityIcon != null) salaryVisibilityIcon.Glyph = "\uED1A";
        }

        bool ReconcilePrivacyAfterDialog()
        {
            try
            {
                if (passwordStatus != null) passwordStatus.Text = privacy.HasPassword ? "已设置" : "未设置";
                decimal saved = privacy.LoadSalary();
                if (saved != current.Salary || saved != observedSalary)
                {
                    current.Salary = saved; observedSalary = saved;
                    LockSalaryEditor(); hideSalary();
                }
                return true;
            }
            catch (Exception ex)
            {
                LockSalaryEditor(); hideSalary();
                error.Text = "无法读取薪资，请重新打开设置：" + ex.Message;
                error.Visibility = Visibility.Visible;
                return false;
            }
        }

        void Save(object sender, RoutedEventArgs args)
        {
            error.Visibility = Visibility.Collapsed;
            if (!ReconcilePrivacyAfterDialog()) return;

            if (endTime <= startTime)
            {
                EnsureAccordionExpanded(2);
                error.Text = "下班时间须晚于上班时间。"; error.Visibility = Visibility.Visible; return;
            }
            if (dayTimeEnabled && dayTimeEnd <= dayTimeStart)
            {
                dayTimeExpanded = true; RefreshDayTimeEditor(); EnsureAccordionExpanded(2);
                error.Text = "所选星期的下班时间须晚于上班时间。"; error.Visibility = Visibility.Visible; return;
            }
            if (lunchEnd <= lunchStart)
            {
                EnsureAccordionExpanded(2);
                error.Text = "午休结束时间须晚于开始时间。"; error.Visibility = Visibility.Visible; return;
            }

            decimal salaryValue = current.Salary;
            string salaryInput = salaryAuthorized ? salary.Text : salaryDraft ?? string.Empty;
            if ((salaryAuthorized || salaryDraft != null) && (!decimal.TryParse(salaryInput, NumberStyles.Number, CultureInfo.InvariantCulture, out salaryValue) || salaryValue < 0 || salaryValue > 100000000))
            {
                error.Text = "月薪须为 0–100000000 的数值。"; error.Visibility = Visibility.Visible;
                EnsureAccordionExpanded(1);
                return;
            }

            if (!decimal.TryParse(workDays.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out decimal work) || work <= 0 || work > 31)
            {
                error.Text = "计薪天数须大于 0 且不超过 31。"; error.Visibility = Visibility.Visible;
                EnsureAccordionExpanded(1);
                return;
            }

            if (!int.TryParse(payDay.Text, NumberStyles.Integer, CultureInfo.InvariantCulture, out int pay) || pay < 1 || pay > 31)
            {
                error.Text = "发薪日须为 1–31 的整数。"; error.Visibility = Visibility.Visible;
                EnsureAccordionExpanded(1);
                return;
            }

            var wishItems = new List<OffWorkWidget.WishEntry>();
            for (int i = 0; i < wishRows.Count; i++)
            {
                var row = wishRows[i];
                string rowName = row.Name.Text.Trim();
                string targetText = row.Target.Text.Trim();
                string savedText = row.Saved.Text.Trim();
                if (rowName.Length == 0 && targetText.Length == 0 && savedText.Length == 0) continue;
                if (rowName.Length == 0)
                {
                    error.Text = $"请填写第 {i + 1} 个心愿的名称。"; error.Visibility = Visibility.Visible;
                    return;
                }
                if (rowName.Length > 8)
                {
                    error.Text = $"第 {i + 1} 个心愿名称最多 8 个字。"; error.Visibility = Visibility.Visible;
                    return;
                }
                if (!decimal.TryParse(targetText, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal rowTarget) || rowTarget <= 0 || rowTarget > 100000000)
                {
                    error.Text = $"第 {i + 1} 个心愿的目标金额须大于 0 且不超过 100000000 元。"; error.Visibility = Visibility.Visible;
                    return;
                }
                if (!decimal.TryParse(savedText, NumberStyles.Number, CultureInfo.InvariantCulture, out decimal rowSaved) || rowSaved < 0 || rowSaved > 100000000)
                {
                    error.Text = $"第 {i + 1} 个心愿的已攒金额须在 0 到 100000000 元之间。"; error.Visibility = Visibility.Visible;
                    return;
                }
                wishItems.Add(new OffWorkWidget.WishEntry { Id = row.Id, Name = rowName, Target = rowTarget, Saved = rowSaved });
            }

            double size = scale.Value;
            if (!double.IsFinite(size) || size < 0.5 || size > 1.5)
            {
                error.Text = "桌面布局大小范围为 0.5–1.5 倍。"; error.Visibility = Visibility.Visible;
                EnsureAccordionExpanded(1);
                return;
            }

            int seconds = amountDurationSeconds;

            int waterVal = waterMinutes;
            if (waterVal < 1 || waterVal > 720)
            {
                error.Text = "喝水提醒间隔须为 1–720 分钟的整数。"; error.Visibility = Visibility.Visible;
                EnsureAccordionExpanded(3);
                return;
            }

            int walkVal = walkMinutes;
            if (walkVal < 1 || walkVal > 720)
            {
                error.Text = "活动提醒间隔须为 1–720 分钟的整数。"; error.Visibility = Visibility.Visible;
                EnsureAccordionExpanded(3);
                return;
            }

            double popupWidth = double.IsFinite(current.ReminderWidth) ? Math.Clamp(current.ReminderWidth, 280, 800) : 360;
            double popupHeight = double.IsFinite(current.ReminderHeight) ? Math.Clamp(current.ReminderHeight, 190, 600) : 205;

            RememberSchedule();
            string wishStartDate = current.WishStartDate;
            if (wishEnabled.IsOn && string.IsNullOrWhiteSpace(wishStartDate))
                wishStartDate = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var next = new OffWorkWidget.Settings
            {
                Start = startTime.ToString(@"hh\:mm", CultureInfo.InvariantCulture),
                End = endTime.ToString(@"hh\:mm", CultureInfo.InvariantCulture),
                LunchEnabled = true,
                LunchStart = lunchStart.ToString(@"hh\:mm", CultureInfo.InvariantCulture),
                LunchEnd = lunchEnd.ToString(@"hh\:mm", CultureInfo.InvariantCulture),
                WorkScheduleMode = scheduleMode,
                WorkSchedules = workSchedules.Select(p => new OffWorkWidget.WorkScheduleProfile { Mode = p.Mode, Start = p.Start, End = p.End, SaturdayEnabled = p.SaturdayEnabled, SaturdayStart = p.SaturdayStart, SaturdayEnd = p.SaturdayEnd, DayTimes = (p.DayTimes ?? new List<OffWorkWidget.DayWorkTime>()).Select(d => new OffWorkWidget.DayWorkTime { Day = d.Day, Enabled = d.Enabled, Start = d.Start, End = d.End }).ToList() }).ToList(),
                Salary = salaryValue,
                WorkDays = work,
                PayDay = pay,
                Scale = size,
                ScaleReferenceVersion = current.ScaleReferenceVersion,
                AutomaticAppearance = automatic,
                NightMode = night,
                PetId = petId,
                CompactCardWithoutPet = compactCardWithoutPet.IsOn,
                ShowStatsCard = showStatsCardSwitch.IsOn,
                HideAmount = current.HideAmount,
                ShowSalaryLayout = current.ShowSalaryLayout,
                ShowCoinJar = showCoinJar?.IsOn ?? current.ShowCoinJar,
                CoinJarX = current.CoinJarX,
                CoinJarY = current.CoinJarY,
                AmountVisibleSeconds = seconds,
                UseChinaHolidays = holidays.IsOn,
                Calendar = current.Calendar,
                RestDays = weekdays.Select((day, index) => day.IsChecked == true ? (1 << index) : 0).Sum(),
                SingleRestDays = singleRestDays,
                DoubleRestDays = doubleRestDays,
                AlternatingWeekends = alternatingWeekends,
                DoubleRestWeekStart = doubleRestWeekStart.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                DateAdjustments = adjustments.Select(a => new OffWorkWidget.DateAdjustment { Date = a.Date, IsWorkday = a.IsWorkday }).ToList(),
                WishEnabled = wishEnabled.IsOn,
                Wishes = wishItems,
                WishAllocation = (wishAllocation.SelectedItem as ComboBoxItem)?.Tag as string ?? "sequential",
                WishStartDate = wishStartDate,
                WishName = wishItems.Count > 0 ? wishItems[0].Name : "",
                WishTarget = wishItems.Count > 0 ? wishItems[0].Target : 0,
                WishSaved = wishItems.Count > 0 ? wishItems[0].Saved : 0,
                WaterReminder = water.IsOn,
                WalkReminder = walk.IsOn,
                ReminderPopup = reminderPopup,
                ReminderPosition = reminderPosition,
                ReminderX = reminderX,
                ReminderY = reminderY,
                ReminderWidth = popupWidth,
                ReminderHeight = popupHeight,
                WaterMinutes = waterVal,
                WalkMinutes = walkVal,
                Topmost = topmost.IsOn,
                MouseClickThrough = mouseClickThrough.IsOn,
                StealthClockMode = stealthClock.IsOn,
                StealthHotkey = stealthHotkeyValue,
                WelcomeHintDismissed = welcomeHintDismissed,
                WelcomeHintDismissedVersion = welcomeHintDismissed ? 2 : current.WelcomeHintDismissedVersion,
                CustomGoalEnabled = customGoalSwitch?.IsOn == true,
                CustomGoalName = (customGoalNameBox?.Text ?? "").Trim(),
                CustomGoalDate = customGoalDatePicker?.Date is DateTimeOffset gd ? gd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "",
                CustomGoalStartDate = customGoalSwitch?.IsOn == true
                    ? (string.Equals(current.CustomGoalDate, customGoalDatePicker?.Date is DateTimeOffset gd2 ? gd2.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "", StringComparison.Ordinal) && !string.IsNullOrWhiteSpace(current.CustomGoalStartDate)
                        ? current.CustomGoalStartDate
                        : DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture))
                    : (current.CustomGoalStartDate ?? ""),
                HoverDragSeconds = Math.Clamp(hoverDragSeconds.SelectedIndex + 1, 1, 3),
                HoverEffect = hoverEffect,
                X = current.X,
                Y = current.Y
            };

            try
            {
                OffWorkWidget.Logic.Validate(next);
                saveSettings(next);
                if (startup.IsEnabled && startup.IsOn != startupInitiallyEnabled)
                {
                    try
                    {
                        StartupRegistration.SetEnabled(startup.IsOn);
                        startupInitiallyEnabled = startup.IsOn;
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                    {
                        error.Text = "其他设置已保存，但开机启动设置失败：" + ex.Message;
                        error.Visibility = Visibility.Visible;
                        return;
                    }
                }
                CloseSettings();
            }
            catch (Exception ex)
            {
                error.Text = "未保存：" + ex.Message;
                error.Visibility = Visibility.Visible;
            }
        }

        static BitmapImage PetImage(string id) => new BitmapImage(new Uri("ms-appx:///assets/" + (id == "polar-bear" ? "polar-bear-idle" : id) + ".png"));
        static string PetName(string id) => id switch { "none" => "无桌宠", "panda" => "熊猫", "polar-bear" => "北极熊", _ => "狸花猫" };

        [StructLayout(LayoutKind.Sequential)] struct ClientRect { internal int Left, Top, Right, Bottom; }
        [StructLayout(LayoutKind.Sequential)] struct ScreenPoint { public int X, Y; }
        [DllImport("user32.dll")] static extern bool GetCursorPos(out ScreenPoint point);
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hwnd, int index);
        [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hwnd, int index, int style);
        internal void BringToFront()
        {
            if (windowClosed) return;
            if (IsIconic(hwnd)) ShowWindow(hwnd, 9); // SW_RESTORE
            Activate();
            raisedForActivation = true;
            SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, 0x0003); // HWND_TOPMOST, no resize or move
            SetForegroundWindow(hwnd);
        }

        [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hwnd, IntPtr after, int x, int y, int width, int height, uint flags);
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr hwnd);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr hwnd, int command);
        [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd, out ClientRect rect);
        [DllImport("user32.dll")] static extern int SetWindowRgn(IntPtr hwnd, IntPtr region, bool redraw);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string? title);
        [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr window);
        [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
        [DllImport("user32.dll", SetLastError = true)] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
        [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);
    }
}