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
        bool customGoalModeEnabled;
        TextBox customGoalNameBox = null!;
        CalendarDatePicker customGoalDatePicker = null!;
        StackPanel? workModeSection, goalModeSection;
        Action? emitCustomGoalPreviewAction;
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
        void SyncCompactCardWithoutPetState(bool animate = true)
        {
            syncCompactCardReveal?.Invoke(petId == "none", animate);
        }

        void UpdateAppearanceSummary()
        {
            MarkFormDirty();
            if (appearanceSummaryText == null) return;
            string petLabel = PetName(petId);
            double s = scale?.Value ?? current.Scale;
            appearanceSummaryText.Text = $"{petLabel} · {s.ToString("0.0#", CultureInfo.InvariantCulture)}×";
        }
        void UpdatePrefSummary()
        {
            MarkFormDirty();
            if (prefSummaryText == null) return;
            var items = new List<string>();
            if (topmost?.IsOn == true) items.Add("置顶");
            if (mouseClickThrough?.IsOn == true) items.Add("鼠标穿透");
            if (stealthClock?.IsOn == true) items.Add("防窥中");
            if (idleTextDimEnabled) items.Add(hideAllText ? "纯享隐藏文字" : "息屏淡隐");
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
        bool formDirtyReady, formHasUnsavedChanges;
        void MarkFormDirty() { if (!formDirtyReady || formHasUnsavedChanges) return; formHasUnsavedChanges = true; if (footerSave != null) footerSave.Opacity = 1.0; }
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
        readonly Action<OffWorkWidget.PrivacyStore.Koi3DBirthOutcome, int>? onKoiBirthConfirmed;
        readonly Action<int>? onPingKoiFish;
        readonly Action<int?>? previewIdleTextOpacity;
        readonly Action<bool?>? previewMinimalIdle;
        readonly Action<(bool Enabled, string Name, string Date, string StartDate)?>? previewCustomGoal;
        readonly Action<(bool Enabled, string Allocation, List<OffWorkWidget.WishEntry> Wishes)?>? previewWishes;
        readonly Action<bool?>? previewShowCoinJar;
        bool idleTextDimEnabled;
        Action<bool, int?>? syncIdleTextDimFromExternal;
        bool idleMinimalMode;
        bool hideAllText;
        int idleTextOpacity;
        readonly Action<bool?>? previewStealth;
        readonly Action? onOpenWelcomeGuide;
        readonly AppUpdateService? updateService;

        public SettingsWindow(OffWorkWidget.Settings current, OffWorkWidget.PrivacyStore privacy,
            Action toggleSalaryLayout, Action hideSalary,
            Action<OffWorkWidget.Settings> saveSettings, Action<int?> previewShopEffect, Action<double>? previewScale = null,
            AppUpdateService? updateService = null, Action<string?>? previewPet = null, Action<bool?>? previewStealth = null,
            Action? onOpenWelcomeGuide = null, Action<bool?>? previewCompactCardWithoutPet = null,
            Action<bool?>? previewShowStatsCard = null,
            Action<OffWorkWidget.PrivacyStore.Koi3DBirthOutcome, int>? onKoiBirthConfirmed = null,
            Action<int>? onPingKoiFish = null,
            Action<int?>? previewIdleTextOpacity = null,
            Action<bool?>? previewShowCoinJar = null, Action<bool?>? previewMinimalIdle = null,
            Action<(bool Enabled, string Name, string Date, string StartDate)?>? previewCustomGoal = null,
            Action<(bool Enabled, string Allocation, List<OffWorkWidget.WishEntry> Wishes)?>? previewWishes = null)
        {
            this.current = current; this.privacy = privacy; this.toggleSalaryLayout = toggleSalaryLayout;
            this.hideSalary = hideSalary; this.saveSettings = saveSettings; this.previewScale = previewScale;
            this.previewShopEffect = previewShopEffect;
            this.updateService = updateService;
            this.previewPet = previewPet;
            this.previewCompactCardWithoutPet = previewCompactCardWithoutPet;
            this.previewShowStatsCard = previewShowStatsCard;
            this.onKoiBirthConfirmed = onKoiBirthConfirmed;
            this.onPingKoiFish = onPingKoiFish;
            this.previewIdleTextOpacity = previewIdleTextOpacity;
            this.previewMinimalIdle = previewMinimalIdle;
            this.previewCustomGoal = previewCustomGoal;
            this.previewWishes = previewWishes;
            this.previewShowCoinJar = previewShowCoinJar;
            idleTextDimEnabled = current.IdleTextDimEnabled;
            idleMinimalMode = current.IdleMinimalMode;
            hideAllText = current.HideAllText;
            idleTextOpacity = Math.Clamp(current.IdleTextOpacity, 0, 100);
            compactCardWithoutPetValue = current.CompactCardWithoutPet;
            showStatsCardValue = current.ShowStatsCard;
            this.previewStealth = previewStealth;
            this.onOpenWelcomeGuide = onOpenWelcomeGuide;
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
            frameMonitor = new WinUIEx.Messaging.WindowMessageMonitor(hwnd);
            frameMonitor.WindowMessageReceived += SuppressFrameBackground;
            root.Loaded += (_, __) => { UpdateWindowContour(); formDirtyReady = true; };
            native.Changed += (_, args) => { if (args.DidSizeChange) UpdateWindowContour(); };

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
                renderFrameMonitor?.Dispose(); frameMonitor.Dispose();
                frostedBackground.SystemBackdrop = null; SystemBackdrop = null;
                try { Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(windowContent).Clip = null; } catch { }
                var geo = windowGeometry;
                windowGeometry = null;
                try { geo?.Dispose(); } catch { }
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
            if (windowClosed) return;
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
                        try
                        {
                            automatic = targetAutomatic;
                            night = targetNight;
                            FinishThemeFade();
                            ApplyTheme();
                        }
                        catch { }
                    }
                }
                finally
                {
                    manualThemeCaptureActive = false;
                    try { ConsumePendingAppearance(); } catch { }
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
            catch (Exception error)
            {
                App.RecordFailure(error);
                if (!windowClosed)
                {
                    try
                    {
                        root.RequestedTheme = ElementTheme.Default;
                        windowSurface.RequestedTheme = ElementTheme.Default;
                        FinishThemeFade();
                    }
                    catch { }
                }
            }
            finally
            {
                autoThemeCaptureActive = false;
                try { ConsumePendingAppearance(); } catch { }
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
            catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex))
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
            footerSaveBgBrush.Color = dark ? Windows.UI.Color.FromArgb(255, 242, 242, 247) : Windows.UI.Color.FromArgb(255, 24, 24, 27);
            footerSaveHoverBrush.Color = dark ? Windows.UI.Color.FromArgb(255, 226, 226, 232) : Windows.UI.Color.FromArgb(255, 42, 42, 46);
            footerSavePressedBrush.Color = dark ? Windows.UI.Color.FromArgb(255, 206, 206, 214) : Windows.UI.Color.FromArgb(255, 58, 58, 64);
            footerSaveFgBrush.Color = dark ? Windows.UI.Color.FromArgb(255, 24, 24, 27) : Windows.UI.Color.FromArgb(255, 255, 255, 255);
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
                ? Windows.UI.Color.FromArgb(255, 92, 98, 108)
                : Windows.UI.Color.FromArgb(255, 227, 228, 231);
            restPresetBorderBrush.Color = dark
                ? Windows.UI.Color.FromArgb(115, 148, 154, 166)
                : Windows.UI.Color.FromArgb(112, 196, 198, 202);
            inputBackgroundBrush.Color = dark
                ? Windows.UI.Color.FromArgb(20, 255, 255, 255)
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
            long lastPointerRevealAt = 0;
            settingsScroll.ViewChanged += (_, __) => Reveal();
            settingsScroll.SizeChanged += (_, __) => UpdateRail();
            rail.SizeChanged += (_, __) => UpdateRail();
            host.PointerMoved += (_, __) =>
            {
                long now = Environment.TickCount64;
                if (now - lastPointerRevealAt < 120) return;
                lastPointerRevealAt = now;
                Reveal();
            };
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
                Background = updateHeaderBgBrush, UseSystemFocusVisuals = false,
                Content = updateIconHost,
                Visibility = Visibility.Collapsed
            };
            headerUpdateButton.Resources.SetResource("ButtonBackgroundPointerOver", updateHeaderHoverBrush);
            headerUpdateButton.Resources.SetResource("ButtonBackgroundPressed", updateHeaderPressedBrush);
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
            // Non-modal VSync header drag: avoids Win32 SC_MOVE modal loop so shared UI-thread
            // MainWindow 2D/3D effects keep rendering smoothly while dragging SettingsWindow.
            bool headerDragging = false;
            bool headerDragMoved = false;
            ScreenPoint headerDragStart = default;
            PointInt32 headerWindowStart = default, headerLastPos = default;
            RectInt32 headerDragArea = default;
            RectInt32 headerDragOuter = default;
            EventHandler<object>? headerDragTick = null;
            void StopHeaderDrag()
            {
                if (!headerDragging) return;
                headerDragging = false;
                headerDragMoved = false;
                if (headerDragTick != null) CompositionTarget.Rendering -= headerDragTick;
                // The VSync callback can observe mouse-up before PointerReleased arrives.
                // Releasing capture there synchronously raises PointerCaptureLost while
                // WinUI is rendering, causing CXcpDispatcher::CheckReentrancy to fail-fast.
                // End the drag immediately, but release capture after rendering unwinds.
                // A queued release must not cancel a new drag or touch a closed window.
                if (!windowClosed)
                    DispatcherQueue.TryEnqueue(() =>
                    {
                        if (windowClosed || headerDragging) return;
                        try { header.ReleasePointerCaptures(); }
                        catch (Exception error) when (FeatureFaultBoundary.IsRecoverable(error))
                        { App.RecordFailure(error); }
                    });
            }
            headerDragTick = (_, __) =>
            {
                if (windowClosed || !headerDragging) { StopHeaderDrag(); return; }
                if ((GetAsyncKeyState(1) & 0x8000) == 0) { StopHeaderDrag(); return; }
                if (GetCursorPos(out var pt))
                {
                    int dx = pt.X - headerDragStart.X;
                    int dy = pt.Y - headerDragStart.Y;
                    if (!headerDragMoved)
                    {
                        if (Math.Abs(dx) < 4 && Math.Abs(dy) < 4) return;
                        headerDragMoved = true;
                    }
                    int nx = headerWindowStart.X + dx;
                    int ny = headerWindowStart.Y + dy;
                    // Test against OuterBounds (includes taskbar) so hovering over the taskbar does
                    // not call WinRT DisplayArea.GetFromPoint on every 144-200Hz VSync tick.
                    if (headerDragOuter.Width <= 0 || pt.X < headerDragOuter.X || pt.X >= headerDragOuter.X + headerDragOuter.Width ||
                        pt.Y < headerDragOuter.Y || pt.Y >= headerDragOuter.Y + headerDragOuter.Height)
                    {
                        var da = DisplayArea.GetFromPoint(new PointInt32(pt.X, pt.Y), DisplayAreaFallback.Nearest);
                        headerDragArea = da.WorkArea;
                        headerDragOuter = da.OuterBounds;
                    }
                    int winW = Math.Max(120, native.Size.Width);
                    int minX = headerDragArea.X - winW + 80;
                    int maxX = headerDragArea.X + headerDragArea.Width - 80;
                    int maxY = headerDragArea.Y + headerDragArea.Height - 48;
                    nx = Math.Clamp(nx, minX, Math.Max(minX, maxX));
                    ny = Math.Clamp(ny, headerDragArea.Y, Math.Max(headerDragArea.Y, maxY));
                    if (nx != headerLastPos.X || ny != headerLastPos.Y)
                    {
                        headerLastPos = new PointInt32(nx, ny);
                        SetWindowPos(hwnd, IntPtr.Zero, nx, ny, 0, 0, 0x0015 /* SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE */);
                    }
                }
            };
            header.PointerPressed += (_, e) =>
            {
                if (windowClosed || !e.GetCurrentPoint(header).Properties.IsLeftButtonPressed) return;
                for (var src = e.OriginalSource as DependencyObject; src != null && src != header; src = VisualTreeHelper.GetParent(src))
                    if (src is Button) return;
                if (!GetCursorPos(out headerDragStart)) return;
                headerWindowStart = headerLastPos = native.Position;
                var da = DisplayArea.GetFromPoint(new PointInt32(headerDragStart.X, headerDragStart.Y), DisplayAreaFallback.Nearest);
                headerDragArea = da.WorkArea;
                headerDragOuter = da.OuterBounds;
                headerDragMoved = false;
                try { header.CapturePointer(e.Pointer); } catch { }
                if (!headerDragging)
                {
                    headerDragging = true;
                    CompositionTarget.Rendering += headerDragTick;
                }
                e.Handled = true;
            };
            header.PointerReleased += (_, __) => StopHeaderDrag();
            header.PointerCanceled += (_, __) => StopHeaderDrag();
            header.PointerCaptureLost += (_, __) =>
            {
                if (headerDragging && (GetAsyncKeyState(1) & 0x8000) == 0) StopHeaderDrag();
            };
            Closed += (_, __) => StopHeaderDrag();

            toolbar = new Border { Child = header, BorderBrush = dividerBrush };
            Canvas.SetZIndex(toolbar, 2);
            Grid.SetRow(toolbar, 0); root.Children.Add(toolbar);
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
            var visual = compactTitleVisual ??= Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(compactTitle);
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
            double rightMargin = Math.Max(0, 46 * value);
            if (Math.Abs(rightMargin - lastFooterCancelMargin) >= 0.25)
            {
                lastFooterCancelMargin = rightMargin;
                footerCancel.Margin = new Thickness(0, 0, rightMargin, 0);
            }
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
                UseSystemFocusVisuals = false,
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

        void PopSoftPill(FrameworkElement? element)
        {
            if (element == null || windowClosed || !animationSettings.AnimationsEnabled) return;
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(element);
            visual.CenterPoint = new System.Numerics.Vector3((float)element.ActualWidth / 2, (float)element.ActualHeight / 2, 0);
            var spring = visual.Compositor.CreateSpringVector3Animation();
            spring.DampingRatio = .62f;
            spring.Period = TimeSpan.FromMilliseconds(130);
            spring.InitialValue = new System.Numerics.Vector3(1.06f, 1.06f, 1);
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
                button.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush); button.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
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
            dayHeaderButton.Resources.SetResource("ButtonBackgroundPointerOver", dayHeaderButton.Background);
            dayHeaderButton.Resources.SetResource("ButtonBackgroundPressed", dayHeaderButton.Background);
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
                button.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush); button.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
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
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        var dot = new Microsoft.UI.Xaml.Shapes.Ellipse
                        {
                            Width = 4, Height = 4,
                            HorizontalAlignment = HorizontalAlignment.Center,
                            VerticalAlignment = VerticalAlignment.Bottom,
                            Margin = new Thickness(0, 0, 0, 3.5),
                            CenterPoint = new System.Numerics.Vector3(2f, 2f, 0f),
                            Opacity = 0,
                            Scale = new System.Numerics.Vector3(0.25f, 0.25f, 1f),
                            IsHitTestVisible = false
                        };
                        var pillContent = new Grid
                        {
                            Height = 30,
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                            VerticalAlignment = VerticalAlignment.Center
                        };
                        pillContent.Children.Add(lbl);
                        pillContent.Children.Add(dot);
                        var dayBtn = new Button
                        {
                            Content = pillContent,
                            Height = 32,
                            MinWidth = 0,
                            Padding = new Thickness(0),
                            HorizontalAlignment = HorizontalAlignment.Stretch,
                            HorizontalContentAlignment = HorizontalAlignment.Stretch,
                            VerticalContentAlignment = VerticalAlignment.Center,
                            CornerRadius = new CornerRadius(8),
                            BorderThickness = new Thickness(0)
                        };
                        dayBtn.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
                        dayBtn.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
                        dayBtn.Click += (_, __) => { if (loadingSchedule) return; PopSoftPill(dayBtn); RememberDayTime(); editingDay = day; LoadDayTime(); RefreshDayTimeEditor(); };
                        Grid.SetColumn(dayBtn, idx);
                        dayTimeDayBar.Children.Add(dayBtn);
                        dayTimeDayButtons.Add((day, dayBtn, lbl, dot));
                    }
                }
                var transparentBorder = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
                bool animateDot = root.IsLoaded && animationSettings.AnimationsEnabled;
                var dotOpacityDuration = TimeSpan.FromMilliseconds(animateDot ? 200 : 0);
                var dotMotionDuration = TimeSpan.FromMilliseconds(animateDot ? 220 : 0);
                foreach (var (day, btn, lbl, dot) in dayTimeDayButtons)
                {
                    bool isSel = selectable && day == editingDay;
                    bool hasCustom = dayTimes.Any(d => d.Day == day && d.Enabled);
                    btn.Background = isSel ? restPresetSelectionBrush : inputBackgroundBrush;
                    btn.BorderThickness = new Thickness(1);
                    btn.BorderBrush = isSel ? restPresetBorderBrush : transparentBorder;
                    btn.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
                    btn.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
                    btn.Resources.SetResource("ButtonBorderBrushPointerOver", isSel ? restPresetBorderBrush : transparentBorder);
                    btn.Resources.SetResource("ButtonBorderBrushPressed", isSel ? restPresetBorderBrush : transparentBorder);
                    lbl.Foreground = inkBrush;
                    lbl.FontWeight = Microsoft.UI.Text.FontWeights.Normal;
                    if (!animateDot)
                    {
                        if (lbl.TranslationTransition != null) lbl.TranslationTransition = null;
                    }
                    else if (lbl.TranslationTransition == null || lbl.TranslationTransition.Duration != dotMotionDuration)
                        lbl.TranslationTransition = new Vector3Transition { Duration = dotMotionDuration };
                    var targetLabelOffset = hasCustom ? new System.Numerics.Vector3(0f, -3f, 0f) : System.Numerics.Vector3.Zero;
                    if (System.Numerics.Vector3.DistanceSquared(lbl.Translation, targetLabelOffset) > 0.001f)
                        lbl.Translation = targetLabelOffset;
                    dot.Fill = accentBlue;
                    if (!animateDot)
                    {
                        if (dot.OpacityTransition != null) dot.OpacityTransition = null;
                        if (dot.ScaleTransition != null) dot.ScaleTransition = null;
                    }
                    else
                    {
                        if (dot.OpacityTransition == null || dot.OpacityTransition.Duration != dotOpacityDuration)
                            dot.OpacityTransition = new ScalarTransition { Duration = dotOpacityDuration };
                        if (dot.ScaleTransition == null || dot.ScaleTransition.Duration != dotMotionDuration)
                            dot.ScaleTransition = new Vector3Transition { Duration = dotMotionDuration };
                    }
                    double targetDotOpacity = hasCustom ? 1.0 : 0.0;
                    if (Math.Abs(dot.Opacity - targetDotOpacity) > 0.001)
                        dot.Opacity = targetDotOpacity;
                    var targetDotScale = hasCustom ? System.Numerics.Vector3.One : new System.Numerics.Vector3(0.25f, 0.25f, 1f);
                    if (System.Numerics.Vector3.DistanceSquared(dot.Scale, targetDotScale) > 0.001f)
                        dot.Scale = targetDotScale;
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
            dayTimeTimesReveal.Height = dayTimeTimesFrom;
            double headerHeight = ((FrameworkElement)dayTimeSection.Children[0]).DesiredSize.Height
                + ((FrameworkElement)dayTimeSection.Children[1]).DesiredSize.Height + dayTimeSection.Spacing
                + dayTimeSection.Margin.Top + dayTimeSection.Margin.Bottom;
            double height = visible ? dayTimeExpanded ? fullHeight : headerHeight : 0, opacity = visible ? 1 : 0;
            double editorOpacity = visible && dayTimeExpanded ? 1 : 0;
            dayTimeEditor.IsHitTestVisible = editorOpacity > 0;
            double angle = dayTimeExpanded ? 90 : 0;
            if (animatingDayTimeReveal && Math.Abs(height - dayTimeRevealTargetHeight) < .5 && opacity == dayTimeRevealTargetOpacity && angle == dayTimeArrowTarget && editorOpacity == dayTimeEditorTargetOpacity && Math.Abs(dayTimeTimesTo - dayTimeTimesFrom) < .5)
            {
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
            if (!root.IsLoaded || !animationSettings.AnimationsEnabled || (Math.Abs(height - currentHeight) < .5 && Math.Abs(opacity - dayTimeReveal.Opacity) < .01 && Math.Abs(editorOpacity - dayTimeEditor.Opacity) < .01 && Math.Abs(dayTimeTimesTo - dayTimeTimesFrom) < .5))
            { FinishDayTimeReveal(); return; }
            dayTimeSection.Height = Math.Max(0, fullHeight - dayTimeSection.Margin.Top - dayTimeSection.Margin.Bottom);
            dayTimeReveal.Visibility = Visibility.Visible;
            dayTimeRevealClock.Restart();
            if (!animatingDayTimeReveal) { animatingDayTimeReveal = true; CompositionTarget.Rendering += AnimateDayTimeReveal; }
            AnimateDayTimeReveal(null, null!);
        }

        void AnimateDayTimeReveal(object? sender, object args)
        {
            double position = animationSettings.AnimationsEnabled ? Math.Clamp(dayTimeRevealClock.Elapsed.TotalMilliseconds / 260, 0, 1) : 1;
            double inv = 1 - position;
            double eased = 1 - inv * inv * inv;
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

            btn.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
            btn.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
            UiTypography.Preserve(btn);

            btn.Click += (_, __) =>
            {
                ShowTimeWheel(btn, label, isStart);
            };
            return btn;
        }

        static string FormatAmountDuration(int seconds) => $"{seconds / 60:00} : {seconds % 60:00}";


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

            var wishCard = CreateCardBorder(new Thickness(0));
            wishCard.Child = BuildWishCard();
            wishCard.Margin = new Thickness(0, 10, 0, 0);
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
            customGoalModeEnabled = current.CustomGoalEnabled;

            // Top dual-mode switcher: 下班倒计时 | 目标倒计时
            var modeTrack = new Border
            {
                Background = inputBackgroundBrush,
                CornerRadius = new CornerRadius(12),
                Padding = new Thickness(3),
                Margin = new Thickness(0, 0, 0, 10)
            };
            var modeHost = new Grid();
            var modeThumb = new Border
            {
                Background = restPresetSelectionBrush,
                BorderBrush = restPresetBorderBrush,
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(9),
                HorizontalAlignment = HorizontalAlignment.Left,
                VerticalAlignment = VerticalAlignment.Stretch,
                IsHitTestVisible = false
            };
            Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.SetIsTranslationEnabled(modeThumb, true);
            double modeThumbTargetX = double.NaN;
            var modeCols = new Grid { ColumnSpacing = 3 };
            modeCols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            modeCols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

            Button MakeModeTab(string label, int col)
            {
                var btn = new Button
                {
                    Content = new TextBlock
                    {
                        Text = label, FontFamily = AppTypography.Ui, FontSize = 13,
                        FontWeight = Microsoft.UI.Text.FontWeights.Normal,
                        HorizontalAlignment = HorizontalAlignment.Center,
                        VerticalAlignment = VerticalAlignment.Center,
                        IsTextScaleFactorEnabled = false
                    },
                    Height = 32, MinHeight = 0, MinWidth = 0,
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    HorizontalContentAlignment = HorizontalAlignment.Center,
                    VerticalContentAlignment = VerticalAlignment.Center,
                    Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                    BorderThickness = new Thickness(0),
                    CornerRadius = new CornerRadius(9),
                    UseSystemFocusVisuals = false
                };
                btn.Resources.SetResource("ButtonBackgroundPointerOver", new SolidColorBrush(Microsoft.UI.Colors.Transparent));
                btn.Resources.SetResource("ButtonBackgroundPressed", new SolidColorBrush(Microsoft.UI.Colors.Transparent));
                Grid.SetColumn(btn, col);
                modeCols.Children.Add(btn);
                return btn;
            }
            var workModeBtn = MakeModeTab("下班倒计时", 0);
            var goalModeBtn = MakeModeTab("目标倒计时", 1);
            var modeInput = new Grid
            {
                Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent),
                ManipulationMode = ManipulationModes.None
            };
            modeHost.Children.Add(modeThumb);
            modeHost.Children.Add(modeCols);
            modeHost.Children.Add(modeInput);
            modeTrack.Child = modeHost;
            form.Children.Add(modeTrack);

            var sectionFade = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(220) };
            var sectionSlide = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(240) };
            workModeSection = new StackPanel();
            workModeSection.Children.Add(SectionCaption("作息", first: true));
            workModeSection.Children.Add(workCard);
            workModeSection.Children.Add(SectionCaption("薪资"));
            workModeSection.Children.Add(salaryCard);
            workModeSection.Children.Add(wishCard);
            form.Children.Add(workModeSection);

            goalModeSection = new StackPanel();
            goalModeSection.Children.Add(SectionCaption("目标", first: true));
            goalModeSection.Children.Add(BuildCustomGoalCard());
            form.Children.Add(goalModeSection);

            void RevealSection(StackPanel panel, bool show, bool animate)
            {
                if (!show)
                {
                    panel.OpacityTransition = null;
                    panel.TranslationTransition = null;
                    panel.Visibility = Visibility.Collapsed;
                    panel.Opacity = 0;
                    panel.Translation = System.Numerics.Vector3.Zero;
                    return;
                }
                if (!animate || !animationSettings.AnimationsEnabled)
                {
                    panel.OpacityTransition = null;
                    panel.TranslationTransition = null;
                    panel.Visibility = Visibility.Visible;
                    panel.Opacity = 1;
                    panel.Translation = System.Numerics.Vector3.Zero;
                    return;
                }
                panel.OpacityTransition = null;
                panel.TranslationTransition = null;
                panel.Opacity = 0;
                panel.Translation = new System.Numerics.Vector3(0f, 8f, 0f);
                panel.Visibility = Visibility.Visible;
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (windowClosed || panel.Visibility != Visibility.Visible) return;
                    panel.OpacityTransition = sectionFade;
                    panel.TranslationTransition = sectionSlide;
                    panel.Opacity = 1;
                    panel.Translation = System.Numerics.Vector3.Zero;
                });
            }

            double lastModeHostWidth = double.NaN;
            void UpdateTopModeThumb(bool animate)
            {
                bool isGoal = customGoalModeEnabled;
                if (workModeBtn.Content is TextBlock wt) wt.Foreground = !isGoal ? inkBrush : subInkBrush;
                if (goalModeBtn.Content is TextBlock gt) gt.Foreground = isGoal ? inkBrush : subInkBrush;
                double w = modeHost.ActualWidth;
                if (w <= 10) return;
                lastModeHostWidth = w;
                double half = Math.Max(0, (w - 3) / 2.0);
                double targetX = isGoal ? (half + 3.0) : 0.0;
                bool initialized = !double.IsNaN(modeThumbTargetX);
                bool changed = !initialized || Math.Abs(targetX - modeThumbTargetX) > 0.1;
                modeThumb.Width = half;
                var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(modeThumb);
                if (!animate || !initialized || !root.IsLoaded || !animationSettings.AnimationsEnabled)
                {
                    visual.StopAnimation("Scale");
                    visual.Scale = System.Numerics.Vector3.One;
                    visual.StopAnimation("Translation.X");
                    visual.Properties.InsertVector3("Translation", new System.Numerics.Vector3((float)targetX, 0f, 0f));
                }
                else if (changed)
                {
                    var easing = visual.Compositor.CreateCubicBezierEasingFunction(
                        new System.Numerics.Vector2(.33f, 0f), new System.Numerics.Vector2(.67f, 1f));
                    var travel = visual.Compositor.CreateScalarKeyFrameAnimation();
                    travel.Duration = TimeSpan.FromMilliseconds(240);
                    travel.InsertExpressionKeyFrame(0f, "this.StartingValue");
                    travel.InsertKeyFrame(1f, (float)targetX, easing);
                    visual.StartAnimation("Translation.X", travel);
                    float h = (float)Math.Max(16, modeHost.ActualHeight > 0 ? modeHost.ActualHeight : 32);
                    visual.CenterPoint = new System.Numerics.Vector3((float)half / 2f, h / 2f, 0f);
                    var bounce = visual.Compositor.CreateVector3KeyFrameAnimation();
                    bounce.Duration = travel.Duration;
                    bounce.InsertExpressionKeyFrame(0f, "this.StartingValue");
                    // Match adjacent rest-preset single gentle compression (silky, zero double-jitter).
                    bounce.InsertKeyFrame(.25f, new System.Numerics.Vector3(.985f, .93f, 1f));
                    bounce.InsertKeyFrame(1f, System.Numerics.Vector3.One);
                    visual.StartAnimation("Scale", bounce);
                }
                modeThumbTargetX = targetX;
            }
            void SyncTopModeUi(bool animate)
            {
                bool isGoal = customGoalModeEnabled;
                UpdateTopModeThumb(animate);
                RevealSection(workModeSection, !isGoal, animate);
                RevealSection(goalModeSection, isGoal, animate);
            }
            void SelectTopMode(int choice)
            {
                bool nextGoal = choice == 1;
                if (customGoalModeEnabled == nextGoal) return;
                customGoalModeEnabled = nextGoal;
                SyncTopModeUi(animate: true);
                emitCustomGoalPreviewAction?.Invoke();
            }
            workModeBtn.Click += (_, __) => SelectTopMode(0);
            goalModeBtn.Click += (_, __) => SelectTopMode(1);

            uint? modePointer = null;
            Windows.Foundation.Point modePress = default;
            double modeScrollStart = 0;
            int modeAxis = 0, modePressedChoice = -1, modeLastSlideChoice = -1;
            int ModeChoiceAt(double x) => modeHost.ActualWidth > 0
                ? Math.Clamp((int)(x / modeHost.ActualWidth * 2), 0, 1) : -1;
            void SlideTopModeTo(double x)
            {
                int choice = ModeChoiceAt(x);
                if (choice >= 0 && choice != modeLastSlideChoice) { modeLastSlideChoice = choice; SelectTopMode(choice); }
            }
            modeInput.PointerPressed += (_, e) =>
            {
                var point = e.GetCurrentPoint(modeInput);
                if (modePointer.HasValue || (e.Pointer.PointerDeviceType == Microsoft.UI.Input.PointerDeviceType.Mouse && !point.Properties.IsLeftButtonPressed)) return;
                if (!modeInput.CapturePointer(e.Pointer)) return;
                modePointer = e.Pointer.PointerId;
                modePress = e.GetCurrentPoint(windowSurface).Position;
                modeScrollStart = settingsScroll.VerticalOffset;
                modeAxis = 0;
                modeLastSlideChoice = -1;
                modePressedChoice = ModeChoiceAt(point.Position.X);
                if (modePressedChoice == 0) workModeBtn.Focus(FocusState.Pointer);
                else if (modePressedChoice == 1) goalModeBtn.Focus(FocusState.Pointer);
                e.Handled = true;
            };
            modeInput.PointerMoved += (_, e) =>
            {
                if (modePointer != e.Pointer.PointerId) return;
                var point = e.GetCurrentPoint(modeInput).Position;
                var gesturePoint = e.GetCurrentPoint(windowSurface).Position;
                double dx = gesturePoint.X - modePress.X, dy = gesturePoint.Y - modePress.Y;
                if (modeAxis == 0 && Math.Max(Math.Abs(dx), Math.Abs(dy)) > 6)
                    modeAxis = Math.Abs(dx) > Math.Abs(dy) ? 1 : 2;
                if (modeAxis == 1) SlideTopModeTo(point.X);
                else if (modeAxis == 2 && e.Pointer.PointerDeviceType != Microsoft.UI.Input.PointerDeviceType.Mouse)
                    settingsScroll.ChangeView(null, Math.Clamp(modeScrollStart - dy, 0, settingsScroll.ScrollableHeight), null, true);
                e.Handled = true;
            };
            modeInput.PointerReleased += (_, e) =>
            {
                if (modePointer != e.Pointer.PointerId) return;
                var point = e.GetCurrentPoint(modeInput).Position;
                if (modeAxis == 1) SlideTopModeTo(point.X);
                else if (modeAxis == 0 && point.X >= 0 && point.X <= modeInput.ActualWidth && point.Y >= 0 && point.Y <= modeInput.ActualHeight && ModeChoiceAt(point.X) == modePressedChoice)
                    SelectTopMode(modePressedChoice);
                modePointer = null;
                modeInput.ReleasePointerCapture(e.Pointer);
                e.Handled = true;
            };
            modeInput.PointerCanceled += (_, e) =>
            {
                if (modePointer != e.Pointer.PointerId) return;
                modePointer = null;
                modeInput.ReleasePointerCapture(e.Pointer);
                UpdateTopModeThumb(animate: false);
            };
            modeInput.PointerCaptureLost += (_, e) =>
            {
                if (modePointer == e.Pointer.PointerId) { modePointer = null; UpdateTopModeThumb(animate: false); }
            };

            modeHost.Loaded += (_, __) => UpdateTopModeThumb(animate: false);
            modeHost.SizeChanged += (_, __) =>
            {
                if (double.IsNaN(lastModeHostWidth) || Math.Abs(modeHost.ActualWidth - lastModeHostWidth) > 1.0)
                    UpdateTopModeThumb(animate: false);
            };
            SyncTopModeUi(animate: false);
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
            wishEnabled.Toggled += (_, __) => { ToggleWishDetails(wishEnabled.IsOn); EmitWishPreview(); };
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
            wishAllocation.SelectionChanged += (_, __) => EmitWishPreview();
            ToolTipService.SetToolTip(wishAllocation, "依次填满 / 平均分配进度");
            Grid.SetColumn(wishAllocation, 1); allocationRow.Children.Add(wishAllocation);
            var actions = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
            wishCount = new TextBlock { FontSize = 12.5, Foreground = subInkBrush, VerticalAlignment = VerticalAlignment.Center };
            wishAdd = new Button
            {
                Content = new FontIcon { Glyph = "\uE710", FontSize = 14 },
                Width = 32, Height = 32, MinWidth = 0, Padding = new Thickness(0),
                CornerRadius = new CornerRadius(10),
                Background = inputBackgroundBrush,
                Foreground = inkBrush,
                BorderThickness = new Thickness(0),
                VerticalAlignment = VerticalAlignment.Center
            };
            wishAdd.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
            wishAdd.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
            wishAdd.Resources.SetResource("ButtonBackgroundDisabled", inputBackgroundBrush);
            wishAdd.Resources.SetResource("ButtonForegroundPointerOver", inkBrush);
            wishAdd.Resources.SetResource("ButtonForegroundPressed", inkBrush);
            wishAdd.Resources.SetResource("ButtonForegroundDisabled", subInkBrush);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(wishAdd, "添加心愿");
            wishAdd.Click += (_, __) => { if (wishRows.Count < OffWorkWidget.Logic.MaxWishes) { AddWishRow(new OffWorkWidget.WishEntry(), blank: true); EmitWishPreview(); } };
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
                box.TextChanged += (_, __) => EmitWishPreview();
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
            editor.Delete.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
            editor.Delete.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(editor.Delete, "删除心愿 " + number);
            ToolTipService.SetToolTip(editor.Delete, "删除");
            editor.Delete.Click += (_, __) =>
            {
                wishRows.Remove(editor);
                wishRowsHost.Children.Remove(editor.Card);
                RenumberWishRows();
                UpdateWishAddState();
                EmitWishPreview();
            };
            Grid.SetColumn(editor.Delete, 3); grid.Children.Add(editor.Delete);
            var rowContainer = new StackPanel { Spacing = 3 };
            rowContainer.Children.Add(grid);
            if (!blank && achievedWishKeys.Contains(WishKey(wish)))
            {
                editor.Status = new TextBlock
                {
                    Text = "已达成", FontSize = 11.5, Foreground = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 22, 163, 74)),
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

        void EmitWishPreview()
        {
            if (previewWishes == null || wishEnabled == null) return;
            var list = new List<OffWorkWidget.WishEntry>();
            foreach (var row in wishRows)
            {
                string name = (row.Name.Text ?? "").Trim();
                if (string.IsNullOrWhiteSpace(name)) continue;
                if (!decimal.TryParse((row.Target.Text ?? "").Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal target) || target <= 0) continue;
                decimal saved = 0;
                if (decimal.TryParse((row.Saved.Text ?? "").Trim(), NumberStyles.Number, CultureInfo.InvariantCulture, out decimal parsedSaved) && parsedSaved >= 0)
                    saved = parsedSaved;
                list.Add(new OffWorkWidget.WishEntry { Id = row.Id, Name = name, Target = target, Saved = saved });
            }
            string alloc = (wishAllocation?.SelectedItem as ComboBoxItem)?.Tag as string == "split" ? "split" : "sequential";
            previewWishes.Invoke((wishEnabled.IsOn, alloc, list));
        }

        void UpdateWishAddState()
        {
            if (wishAdd == null) return;
            wishAdd.IsEnabled = wishRows.Count < OffWorkWidget.Logic.MaxWishes;
            if (wishCount != null) wishCount.Text = wishRows.Count + "/" + OffWorkWidget.Logic.MaxWishes;
            if (wishSummary != null)
                wishSummary.Text = wishRows.Count == 0 ? "暂无心愿" : "共 " + wishRows.Count + " 个心愿";
            ToolTipService.SetToolTip(wishAdd, wishAdd.IsEnabled ? null : "最多 8 个心愿");
        }

        void ApplySegmentHover(Button button, Border? contentPill = null)
        {
            const string prefix = "Button";
            button.Resources.SetResource(prefix + "BackgroundPointerOver", timeHoverBrush);
            button.Resources.SetResource(prefix + "BackgroundPressed", timePressedBrush);
            button.Resources.SetResource(prefix + "ForegroundPointerOver", inkBrush);
            button.Resources.SetResource(prefix + "ForegroundPressed", inkBrush);
            if (contentPill == null) return;

            // Some segments draw selection on a Border inside the button. That
            // opaque content covers the template hover brush, so tint the same
            // surface and remember selection changes made while it is hovered.
            Brush? normal = contentPill.Background;
            bool hovering = false, pressed = false, applying = false;
            void Paint()
            {
                applying = true;
                try { contentPill.Background = button.IsEnabled && hovering ? (pressed ? timePressedBrush : timeHoverBrush) : normal; }
                finally { applying = false; }
            }
            contentPill.RegisterPropertyChangedCallback(Border.BackgroundProperty, (_, __) =>
            {
                if (applying) return;
                normal = contentPill.Background;
                Paint();
            });
            button.PointerEntered += (_, __) => { hovering = true; Paint(); };
            button.PointerExited += (_, __) => { hovering = pressed = false; Paint(); };
            button.PointerPressed += (_, __) => { pressed = true; Paint(); };
            button.PointerReleased += (_, __) => { pressed = false; Paint(); };
            button.PointerCaptureLost += (_, __) => { pressed = false; Paint(); };
            button.PointerCanceled += (_, __) => { hovering = pressed = false; Paint(); };
            button.RegisterPropertyChangedCallback(Control.IsEnabledProperty, (_, __) => Paint());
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

        Action<bool, bool> CreateChevronAnimation(Grid icon)
        {
            var rotation = (RotateTransform)icon.RenderTransform;
            Storyboard? active = null;
            void SetOpen(bool open, bool animate)
            {
                double current = rotation.Angle;
                active?.Stop();
                active = null;
                double target = open ? 90 : 0;
                rotation.Angle = current;
                if (!animate || windowClosed || !animationSettings.AnimationsEnabled)
                {
                    rotation.Angle = target;
                    return;
                }
                var story = new Storyboard();
                var turn = new DoubleAnimation
                {
                    From = current, To = target, Duration = new Duration(TimeSpan.FromMilliseconds(220)),
                    EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
                };
                Storyboard.SetTarget(turn, rotation);
                Storyboard.SetTargetProperty(turn, "Angle");
                story.Children.Add(turn);
                story.Completed += (_, __) =>
                {
                    if (!ReferenceEquals(active, story)) return;
                    rotation.Angle = target;
                    story.Stop();
                    active = null;
                };
                active = story;
                story.Begin();
            }
            Closed += (_, __) => { active?.Stop(); active = null; };
            return SetOpen;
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
            btn.Resources.SetResource("ButtonBackgroundPointerOver", transparent);
            btn.Resources.SetResource("ButtonBackgroundPressed", transparent);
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

        void UpdateAccordionChrome(bool markDirty = true)
        {
            if (accordionSummaries.All(summary => summary != null))
            {
                string mode = scheduleMode == "double" ? "双休" : scheduleMode == "single" ? "单休" : scheduleMode == "alternating" ? "大小周" : "自定义";
                if (markDirty) MarkFormDirty();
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
        readonly RectangleGeometry[] accordionClips = { new(), new(), new() };
        readonly RotateTransform[] accordionRotates = { new(), new(), new() };
        void AnimateAccordion(object? sender, object args)
        {
            if (windowClosed) { CompositionTarget.Rendering -= AnimateAccordion; accordionClock.Stop(); animatingAccordion = false; return; }
            bool enabled = animationSettings.AnimationsEnabled;
            double position = enabled ? Math.Clamp(accordionClock.Elapsed.TotalMilliseconds / 260, 0, 1) : 1;
            double eased = position * position * (3 - 2 * position);
            var contents = new[] { incomeContent, restContent, careContent };
            var arrows = new[] { incomeChevron, restChevron, careChevron };
            for (int i = 0; i < 3; i++)
            {
                if (Math.Abs(accordionStart[i] - accordionTarget[i]) < 0.0001 && position < 1) continue;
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
                accordionClips[i].Rect = new Windows.Foundation.Rect(0, 0, Math.Max(1, form.ActualWidth), height * progress);
                if (!ReferenceEquals(content.Clip, accordionClips[i])) content.Clip = accordionClips[i];
                arrows[i].RenderTransformOrigin = new Windows.Foundation.Point(.5, .5);
                accordionRotates[i].Angle = progress * 90;
                if (!ReferenceEquals(arrows[i].RenderTransform, accordionRotates[i])) arrows[i].RenderTransform = accordionRotates[i];
                if (position >= 1)
                {
                    content.Height = double.NaN; inner.Height = double.NaN; content.Clip = null;
                    content.Visibility = accordionTarget[i] > 0 ? Visibility.Visible : Visibility.Collapsed;
                }
            }
            UpdateAccordionChrome(markDirty: false);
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


        FrameworkElement CreateScaleRuler()
        {
            var header = new Grid();
            scaleLabel = new TextBlock { Text = "挂件大小", FontSize = 13, FontWeight = Microsoft.UI.Text.FontWeights.Normal, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center };
            var transparentScale = new SolidColorBrush(Microsoft.UI.Colors.Transparent);
            scaleReadout = new TextBox
            {
                TextAlignment = TextAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch, Height = 26, MinHeight = 0, MinWidth = 0,
                Padding = new Thickness(4, 1, 4, 1), BorderThickness = new Thickness(0),
                CornerRadius = new CornerRadius(13), Background = transparentScale,
                FontSize = 12.5, FontFamily = AppTypography.Numeric, FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                Foreground = inkBrush, SelectionHighlightColor = accentBlue, SelectionHighlightColorWhenNotFocused = accentBlue,
                IsSpellCheckEnabled = false, IsTextScaleFactorEnabled = false, UseSystemFocusVisuals = false
            };
            scaleReadout.Resources.SetResource("TextControlBackground", transparentScale);
            scaleReadout.Resources.SetResource("TextControlBackgroundPointerOver", timeHoverBrush);
            scaleReadout.Resources.SetResource("TextControlBackgroundFocused", selectionBackgroundBrush);
            scaleReadout.Resources.SetResource("TextControlBorderBrush", transparentScale);
            scaleReadout.Resources.SetResource("TextControlBorderBrushPointerOver", transparentScale);
            scaleReadout.Resources.SetResource("TextControlBorderBrushFocused", accentBlue);
            scaleReadout.Resources.SetResource("TextControlBorderThemeThickness", new Thickness(0));
            scaleReadout.Resources.SetResource("TextControlBorderThemeThicknessFocused", new Thickness(1.25));
            scaleReadout.Loaded += (_, __) => HideTextBoxClearButton(scaleReadout);
            scaleReadout.Resources.SetResource("TextControlForeground", inkBrush);
            scaleReadout.Resources.SetResource("TextControlForegroundPointerOver", inkBrush);
            scaleReadout.Resources.SetResource("TextControlForegroundFocused", inkBrush);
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
            var band = new Grid { Height = 58 };
            scaleRuler = new Canvas { IsHitTestVisible = false };
            for (int i = 0; i <= 50; i++)
            {
                var tick = new Border
                {
                    Width = 1.25,
                    Height = 20,
                    CornerRadius = new CornerRadius(1),
                    Background = subInkBrush,
                    RenderTransformOrigin = new Windows.Foundation.Point(0.5, 1.0),
                    RenderTransform = new ScaleTransform { ScaleX = 0.72, ScaleY = 0.25 }
                };
                scaleTicks.Add(tick); scaleRuler.Children.Add(tick);
            }
            scaleIndicator = new Border { Width = 2, Height = 24, CornerRadius = new CornerRadius(1), Background = inkBrush, IsHitTestVisible = false };
            scaleRuler.Children.Add(scaleIndicator);
            var badgeCanvas = new Canvas();
            scaleReadoutBadge = new Border
            {
                Width = 58, Height = 26, CornerRadius = new CornerRadius(13),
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
            if (windowClosed) return;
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
            if (windowClosed) return;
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
            bool relayout = Math.Abs(width - lastScaleRulerWidth) > 0.5;
            if (relayout) lastScaleRulerWidth = width;
            double selected = ((scaleDragValue ?? scale.Value) - .5) / .02;
            for (int i = 0; i < scaleTicks.Count; i++)
            {
                bool major = i % 25 == 0, medium = i % 5 == 0;
                double distance = i - selected;
                double proximity = Math.Max(0, 1 - Math.Abs(distance) / 4);
                proximity = proximity * proximity * (3 - 2 * proximity);
                var tick = scaleTicks[i];
                double targetH = Math.Max(major ? 12 : medium ? 7 : 5, 5 + 15 * proximity);
                double targetW = Math.Max(major ? 1.2 : .9, .9 + .35 * proximity);
                if (relayout)
                {
                    tick.Visibility = Visibility.Visible;
                    Canvas.SetLeft(tick, 12 + (width - 24) * i / 50 - 0.625);
                    Canvas.SetTop(tick, 4);
                }
                if (tick.RenderTransform is ScaleTransform st)
                {
                    st.ScaleX = targetW / 1.25;
                    st.ScaleY = targetH / 20.0;
                }
                tick.Opacity = Math.Max(major ? .5 : medium ? .34 : .22, .22 + .38 * proximity);
            }
            double selectedX = 12 + (width - 24) * selected / 50;
            Canvas.SetLeft(scaleIndicator, selectedX - scaleIndicator.Width / 2);
            Canvas.SetTop(scaleIndicator, 0);
            Canvas.SetLeft(scaleReadoutBadge, Math.Clamp(selectedX - 29, 0, Math.Max(0, width - 58)));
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
            eyeBtn.Resources.SetResource("ButtonBackgroundPointerOver", chipHoverBrush);
            eyeBtn.Resources.SetResource("ButtonBackgroundPressed", chipHoverBrush);
            eyeBtn.Resources.SetResource("ButtonForegroundPointerOver", inkBrush);
            eyeBtn.Resources.SetResource("ButtonForegroundPressed", inkBrush);
            eyeBtn.Click += async (_, __) =>
            {
                try
                {
                    if (windowClosed) return;
                    PopSpringElement(eyeBtn);
                    if (salaryAuthorized)
                    {
                        salaryDraft = salary.Text;
                        LockSalaryEditor(false);
                    }
                    else await RequestUnlockSalary();
                }
                catch { }
            };
            salaryHeader.Children.Add(eyeBtn);
            grid.Children.Add(salaryHeader);

            salary = CreateInputBox("****", true);
            salary.GotFocus += async (_, __) => { try { if (!windowClosed && !salaryAuthorized) await RequestUnlockSalary(); } catch { } };
            salary.LostFocus += (_, __) =>
            {
                if (windowClosed || !salaryAuthorized || privacyPromptOpen) return;
                if (root.XamlRoot != null && ReferenceEquals(Microsoft.UI.Xaml.Input.FocusManager.GetFocusedElement(root.XamlRoot), eyeBtn)) return;
                salaryDraft = salary.Text;
                LockSalaryEditor(clearDraft: false);
            };
            static bool IsDescendantOf(object? source, DependencyObject ancestor)
            {
                var cur = source as DependencyObject;
                while (cur != null)
                {
                    if (ReferenceEquals(cur, ancestor)) return true;
                    cur = VisualTreeHelper.GetParent(cur);
                }
                return false;
            }
            PointerEventHandler onRootPointerPressedForSalary = (_, e) =>
            {
                if (windowClosed || !salaryAuthorized || privacyPromptOpen) return;
                if (IsDescendantOf(e.OriginalSource, salary) || IsDescendantOf(e.OriginalSource, eyeBtn)) return;
                salaryDraft = salary.Text;
                LockSalaryEditor(clearDraft: false);
                if (salary.FocusState != FocusState.Unfocused)
                {
                    salary.IsEnabled = false;
                    salary.IsEnabled = true;
                }
            };
            root.AddHandler(UIElement.PointerPressedEvent, onRootPointerPressedForSalary, true);
            Closed += (_, __) => root.RemoveHandler(UIElement.PointerPressedEvent, onRootPointerPressedForSalary);
            salary.Width = 136;
            salary.TextChanged += (_, __) => MarkFormDirty();
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(salary, "月薪，元");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(eyeBtn, "显示或隐藏月薪");
            var salaryEditor = InputFocusShadow.Wrap(salary);
            Grid.SetColumn(salaryEditor, 1); grid.Children.Add(salaryEditor);

            var daysLabel = new TextBlock { Text = "计薪天数", FontSize = 14, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center };
            workDays = CreateInputBox(current.WorkDays.ToString(CultureInfo.InvariantCulture));
            workDays.Width = 136;
            workDays.TextChanged += (_, __) => MarkFormDirty();
            ToolTipService.SetToolTip(workDays, "计薪天数，支持小数");
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(workDays, "每月计薪天数");
            Grid.SetRow(daysLabel, 1); grid.Children.Add(daysLabel);
            var daysEditor = InputFocusShadow.Wrap(workDays);
            Grid.SetRow(daysEditor, 1); Grid.SetColumn(daysEditor, 1); grid.Children.Add(daysEditor);

            var payLabel = new TextBlock { Text = "每月发薪日", FontSize = 14, Foreground = inkBrush, VerticalAlignment = VerticalAlignment.Center };
            payDay = CreateInputBox(current.PayDay.ToString(CultureInfo.InvariantCulture));
            payDay.Width = 136; payDay.PlaceholderText = "1–31";
            ToolTipService.SetToolTip(payDay, "发薪日 1–31");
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
            ToolTipService.SetToolTip(salaryLayoutSwitch, "在挂件中显示今日已赚");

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
            amountDurationButton.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
            amountDurationButton.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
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
                if (privacyPromptOpen || windowClosed) return;
                privacyPromptOpen = true;
                try
                {
                    bool changed = await PrivacyPrompts.ChangeAsync(root.XamlRoot, privacy, root.ActualTheme);
                    if (!windowClosed && !changed) LockSalaryEditor();
                }
                catch (Exception ex)
                {
                    if (!windowClosed) { error.Text = ex.Message; error.Visibility = Visibility.Visible; }
                }
                finally
                {
                    if (!windowClosed) ReconcilePrivacyAfterDialog();
                    privacyPromptOpen = false;
                }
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
                action.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
                action.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
                action.Resources.SetResource("ButtonForegroundPointerOver", inkBrush);
                action.Resources.SetResource("ButtonForegroundPressed", inkBrush);
            }
            forgotPwd.Click += async (_, __) =>
            {
                if (privacyPromptOpen || windowClosed) return;
                privacyPromptOpen = true;
                try
                {
                    if (await PrivacyPrompts.ResetAsync(root.XamlRoot, privacy, root.ActualTheme) && !windowClosed)
                    {
                        current.Salary = privacy.LoadSalary();
                        hideSalary();
                        LockSalaryEditor();
                    }
                }
                catch (Exception ex)
                {
                    if (!windowClosed) { error.Text = ex.Message; error.Visibility = Visibility.Visible; }
                }
                finally
                {
                    if (!windowClosed) ReconcilePrivacyAfterDialog();
                    privacyPromptOpen = false;
                }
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
            }
            if (salaryStealthHint != null)
                salaryStealthHint.Visibility = stealth ? Visibility.Visible : Visibility.Collapsed;
            if (amountDurationButton != null)
            {
                bool disableDuration = !current.ShowSalaryLayout || stealth;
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
                del.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
                del.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
                del.Resources.SetResource("ButtonForegroundPointerOver", inkBrush);
                del.Resources.SetResource("ButtonForegroundPressed", inkBrush);
                ToolTipService.SetToolTip(del, "删除此条调休");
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
                    button.Resources.SetResource("ToggleButtonBackgroundChecked" + state,
                        state == "PointerOver" ? timeHoverBrush : state == "Pressed" ? timePressedBrush : restPresetSelectionBrush);
                    button.Resources.SetResource("ToggleButtonForegroundChecked" + state, inkBrush);
                }
                button.Click += (_, __) =>
                {
                    button.IsChecked = true;
                    if (reminderPopup == popup) return;
                    reminderPopup = popup;
                    modeButtons[popup ? 0 : 1].IsChecked = false;
                    UpdatePopupOptionsReveal(popup);
                };
                button.Resources.SetResource("ToggleButtonBackgroundPointerOver", timeHoverBrush);
                button.Resources.SetResource("ToggleButtonBackgroundPressed", timePressedBrush);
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
            positionButton.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
            positionButton.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(positionButton, "调整位置");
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
            // Cap per-frame step at 50ms so 150ms flyout close stalls don't jump the card,
            // while 24-30Hz displays still play at real-time speed.
            double delta = popupOptionsLastTick == 0 ? 0 : Math.Min(50, Math.Max(0, now - popupOptionsLastTick));
            popupOptionsLastTick = now;
            popupOptionsElapsed += delta;
            double position = animationSettings.AnimationsEnabled ? Math.Clamp(popupOptionsElapsed / popupOptionsDuration, 0, 1) : 1;
            double eased = position * position * (3 - 2 * position);
            popupOptionsHeight = popupOptionsStartHeight + (popupOptionsTargetHeight - popupOptionsStartHeight) * eased;
            double opacity = popupOptionsStartOpacity + (popupOptionsTargetOpacity - popupOptionsStartOpacity) * eased;
            popupOptionsReveal.Height = popupOptionsHeight;
            popupOptionsReveal.Opacity = opacity;
            // The parent StackPanel reserves 12px of spacing as soon as the card
            // becomes visible; cancel it proportionally to opacity so both expand and collapse stay seamless.
            popupOptionsReveal.Margin = new Thickness(0, -12 * (1 - opacity), 0, 0);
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
            button.Resources.SetResource("ButtonBackgroundPointerOver", timeHoverBrush);
            button.Resources.SetResource("ButtonBackgroundPressed", timePressedBrush);
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(button, (isWater ? "喝水" : "活动") + "提醒间隔，小时和分钟");
            UiTypography.Preserve(button);
            ToolTipService.SetToolTip(button, "滚轮或输入（1分–12小时）");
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

        internal void RefreshIdleTextDim(bool enabled, int? fallbackOpacity = null)
        {
            current.IdleTextDimEnabled = enabled;
            idleTextDimEnabled = enabled;
            if (fallbackOpacity is int pct)
            {
                current.IdleTextOpacity = pct;
                idleTextOpacity = pct;
            }
            syncIdleTextDimFromExternal?.Invoke(enabled, fallbackOpacity);
            UpdatePrefSummary();
        }

        void UpdateHoverDragAvailability()
        {
            bool enabled = mouseClickThrough?.IsOn == true;
            if (hoverDragRow is null) return;
            hoverOptionsRevealAction?.Invoke(enabled);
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
                FontSize = 13.5, Padding = new Thickness(12, 0, 12, 0),
                Height = 36, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(0),
                Background = footerSaveBgBrush, Foreground = footerSaveFgBrush,
                FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            save.Resources.SetResource("ButtonBackgroundPointerOver", footerSaveHoverBrush);
            save.Resources.SetResource("ButtonBackgroundPressed", footerSavePressedBrush);
            save.Resources.SetResource("ButtonForegroundPointerOver", footerSaveFgBrush);
            save.Resources.SetResource("ButtonForegroundPressed", footerSaveFgBrush);
            footerSave = save;
            save.Click += Save;
            Grid.SetColumn(save, 0); actions.Children.Add(save);

            var cancel = new Button
            {
                Content = "取消", FontSize = 13.5, Padding = new Thickness(12, 0, 12, 0),
                Height = 36, CornerRadius = new CornerRadius(10), BorderThickness = new Thickness(0),
                Background = footerActionBrush, Foreground = inkBrush,
                HorizontalAlignment = HorizontalAlignment.Stretch
            };
            cancel.Resources.SetResource("ButtonBackgroundPointerOver", selectionBackgroundBrush);
            cancel.Resources.SetResource("ButtonBackgroundPressed", selectionBackgroundBrush);
            cancel.Resources.SetResource("ButtonForegroundPointerOver", inkBrush);
            cancel.Resources.SetResource("ButtonForegroundPressed", inkBrush);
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
            backToTop.Resources.SetResource("ButtonBackgroundPointerOver", selectionBackgroundBrush);
            backToTop.Resources.SetResource("ButtonBackgroundPressed", selectionBackgroundBrush);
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
                else if (node is FrameworkElement content && (content.Name == "ContentElement" || content.Name == "PlaceholderTextContentPresenter"))
                {
                    content.VerticalAlignment = VerticalAlignment.Center;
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
                SelectionHighlightColor = accentBlue, SelectionHighlightColorWhenNotFocused = accentBlue,
                BorderThickness = new Thickness(0),
                Padding = new Thickness(10, 6, 10, 6),
                VerticalContentAlignment = VerticalAlignment.Center,
                HorizontalAlignment = HorizontalAlignment.Stretch,
                UseSystemFocusVisuals = false
            };
            box.Resources.SetResource("TextControlBackgroundFocused", selectionBackgroundBrush);
            box.Resources.SetResource("TextControlBackgroundPointerOver", timeHoverBrush);
            foreach (string state in new[] { "", "PointerOver", "Focused", "Disabled" })
                box.Resources.SetResource("TextControlBorderBrush" + state, transparentBorder);
            box.Resources.SetResource("TextControlBorderThemeThickness", new Thickness(0));
            box.Resources.SetResource("TextControlBorderThemeThicknessFocused", new Thickness(0));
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

        internal void ReportNonFatalFailure(string? message)
        {
            if (windowClosed || string.IsNullOrEmpty(message)) return;
            error.Text = message;
            error.Visibility = Visibility.Visible;
        }

        bool savingSettings;
        async void Save(object sender, RoutedEventArgs args)
        {
            if (savingSettings || windowClosed) return;
            savingSettings = true;
            try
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
                CompactCardWithoutPet = compactCardWithoutPetValue,
                ShowStatsCard = showStatsCardValue,
                IdleTextDimEnabled = idleTextDimEnabled,
                IdleMinimalMode = idleMinimalMode,
                HideAllText = hideAllText,
                IdleTextOpacity = idleTextOpacity,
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
                WelcomeHintDismissed = current.WelcomeHintDismissed,
                WelcomeHintDismissedVersion = current.WelcomeHintDismissedVersion,
                CustomGoalEnabled = customGoalModeEnabled,
                CustomGoalName = (customGoalNameBox?.Text ?? "").Trim(),
                CustomGoalDate = customGoalDatePicker?.Date is DateTimeOffset gd ? gd.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture) : "",
                CustomGoalStartDate = customGoalModeEnabled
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
                if (next.Salary != current.Salary)
                    await privacy.WriteAsync(writer => writer.SaveSalary(next.Salary), OffWorkWidget.PrivacyStore.Changes.None);
                if (windowClosed) return;
                saveSettings(next);
                if (startup.IsEnabled && startup.IsOn != startupInitiallyEnabled)
                {
                    bool desiredStartup = startup.IsOn;
                    try
                    {
                        await StartupRegistration.SetEnabledAsync(desiredStartup);
                        if (windowClosed) return;
                        startupInitiallyEnabled = desiredStartup;
                    }
                    catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is System.Security.SecurityException)
                    {
                        if (!windowClosed)
                        {
                            error.Text = "其他设置已保存，但开机启动设置失败：" + ex.Message;
                            error.Visibility = Visibility.Visible;
                        }
                        return;
                    }
                }
                if (!windowClosed) CloseSettings();
            }
            catch (Exception ex)
            {
                if (!windowClosed)
                {
                    error.Text = "未保存：" + ex.Message;
                    error.Visibility = Visibility.Visible;
                }
            }
            }
            finally
            {
                savingSettings = false;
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
            try { native.Show(); } catch { }
            Activate();
            raisedForActivation = true;
            SetWindowPos(hwnd, new IntPtr(-1), 0, 0, 0, 0, 0x0003); // HWND_TOPMOST, no resize or move
            SetForegroundWindow(hwnd);
            UpdateWindowContour();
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
