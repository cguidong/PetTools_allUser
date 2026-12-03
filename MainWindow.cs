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

public sealed partial class MainWindow : Window
{
    Settings settings = new Settings();
    readonly WidgetPresentationState presentation = new();
    readonly WidgetTransitionCoordinator transitionCoordinator = new();
    double? previewScale { get => presentation.PreviewScale; set => presentation.PreviewScale = value; }
    bool scalePreviewHostActive, preparingScalePreviewHost, scalePreviewSettled, scalePreviewRevealPending;
    bool IsScalePreviewAnimating => scalePreviewHostActive && !scalePreviewSettled;
    DispatcherQueueTimer? scalePreviewSettleTimer;
    DispatcherQueueTimer? scalePreviewThrottleTimer;
    double? pendingScalePreview;
    long lastScalePreviewAppliedMs = -100;
    DispatcherQueueTimer? hoverDragTimer;
    DispatcherQueueTimer? dragReleaseTimer;
    long hoverDragSinceTick;
    bool hoverDragArmed;
    bool hoverMonitorActive;
    // Countdown waits until the pointer rests in place, so sweeping across
    // the click-through widget never consumes the hover delay.
    const int HoverHoldDelayMs = 300;
    const int HoverHoldDriftPx = 5;
    const int HoverMoveSamplePx = 2;
    long hoverHoldSinceTick;
    int hoverHoldX, hoverHoldY, hoverSampleX, hoverSampleY;
    double scaleViewportDpi, scaleViewportScale;
    (int Left, int Top, int Right, int Bottom, int Diameter)? surfaceClipBounds;
    int scalePreviewWidth, scalePreviewHeight, scalePreviewRevealFrames;
    int scalePreviewInsetX, scalePreviewInsetY, scalePreviewInsetWidth, scalePreviewInsetHeight;
    const double ScaleReference = WidgetPresentationState.ScaleReference;
    double EffectiveScale => presentation.GetEffectiveScale(settings);
    double PhysicalScale => presentation.GetPhysicalScale(settings);
    readonly string dataFolder;
    readonly bool smoke;
    bool smokeLayoutCycle, smokeScaleCycle, smokeScaleFast;
    DispatcherQueueTimer? cycleStartTimer, cycleTimer;
    readonly PrivacyStore privacy;
    readonly AppUpdateService updateService;
    readonly ChinaHolidayCalendar calendar;
    readonly Grid surface = new Grid();
    readonly Grid hostSurface = new Grid { Opacity = 0 };
    DispatcherQueueTimer? startupRevealTimer;
    DispatcherQueueTimer? startupRevealFallbackTimer;
    Storyboard? startupRevealStory;
    bool startupRevealStarted, startupRevealCompleted, startupMaskActive = true;
    Microsoft.UI.Composition.CompositionRoundedRectangleGeometry? surfaceGeometry;
    readonly Border card = new Border { CornerRadius = new CornerRadius(36), Margin = new Thickness(0) };
    readonly Border backdropCard = new Border();
    readonly Grid transparentRimOverlay = new Grid { IsHitTestVisible = false, Visibility = Visibility.Collapsed, Opacity = 0, Margin = new Thickness(1) };
    readonly Border transparentRimOuterHalo = new Border { IsHitTestVisible = false, BorderThickness = new Thickness(1.5) };
    readonly Border transparentRimInnerBevel = new Border { IsHitTestVisible = false, Margin = new Thickness(1), BorderThickness = new Thickness(1) };
    readonly LinearGradientBrush transparentRimOuterBrush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
    readonly LinearGradientBrush transparentRimBrush = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
    readonly Canvas ambientEffects = new Canvas { IsHitTestVisible = false };
    readonly Grid idleEffectsHost = new Grid { IsHitTestVisible = false };
    readonly ScaleTransform ambientEffectScale = new ScaleTransform();
    readonly System.Collections.Generic.HashSet<Storyboard> ambientEffectStories = new();
    readonly Canvas foregroundLayer = new Canvas();
    readonly ScaleTransform contentScale = new ScaleTransform();
    readonly Canvas coins = new Canvas { IsHitTestVisible = false };
    readonly Button coinBankButton = new Button { HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom };
    readonly TranslateTransform coinJarPosition = new TranslateTransform();
    Point coinJarPressPoint, coinJarPressPosition;
    bool coinJarPointerDown, coinJarMoved, suppressCoinJarClick;
    readonly Border coinBankBalance = new Border { HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    readonly TextBlock coinBankBalanceText = new TextBlock { IsTextScaleFactorEnabled = false };
    Canvas? coinJarFillLayer;
    DispatcherQueueTimer? coinBankTimer;
    readonly Canvas coinOverlay = new Canvas { IsHitTestVisible = false };
    readonly Canvas hoverEffectLayer = new Canvas { IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    readonly Canvas hoverEffectRoot = new Canvas { Width = 120, Height = 120, RenderTransformOrigin = new Point(.5, .5), IsHitTestVisible = false };
    readonly CompositeTransform hoverEffectTransform = new CompositeTransform();
    readonly SolidColorBrush hoverEffectAccent = new(Colors.Transparent);
    readonly SolidColorBrush hoverEffectCompanion = new(Colors.Transparent);
    readonly RadialGradientBrush hoverEffectHalo = new();
    Microsoft.UI.Xaml.Shapes.Ellipse? hoverHaloVisual;
    Microsoft.UI.Xaml.Shapes.Ellipse? hoverReadyRing;
    Microsoft.UI.Xaml.Shapes.Ellipse? hoverReadyRingOuter;
    Microsoft.UI.Xaml.Shapes.Ellipse? hoverRipple1;
    Microsoft.UI.Xaml.Shapes.Ellipse? hoverRipple2;
    Microsoft.UI.Xaml.Shapes.Path? hoverOrbitTrail;
    PathFigure? hoverOrbitTrailFigure;
    PolyLineSegment? hoverOrbitTrailSegment;
    Microsoft.UI.Xaml.Shapes.Path? hoverOrbitTrailSoft;
    PathFigure? hoverOrbitTrailSoftFigure;
    PolyLineSegment? hoverOrbitTrailSoftSegment;
    Microsoft.UI.Xaml.Shapes.Path? hoverOrbitProgress;
    PathFigure? hoverOrbitProgressFigure;
    ArcSegment? hoverOrbitProgressSegment;
    Microsoft.UI.Xaml.Shapes.Ellipse? hoverOrbitHead;
    Microsoft.UI.Xaml.Shapes.Ellipse? hoverOrbitGlow;
    Microsoft.UI.Xaml.Shapes.Ellipse? hoverOrbitTrack;
    readonly RadialGradientBrush hoverOrbitGlowBrush = new();
    readonly SolidColorBrush hoverOrbitInk = new();
    readonly SolidColorBrush hoverOrbitRingBrush = new();
    readonly SolidColorBrush hoverOrbitHeadBrush = new();
    Canvas? hoverAuroraLayer;
    Microsoft.UI.Xaml.Shapes.Ellipse? hoverAuroraA;
    Microsoft.UI.Xaml.Shapes.Ellipse? hoverAuroraB;
    Microsoft.UI.Xaml.Shapes.Ellipse? hoverAuroraC;
    Microsoft.UI.Xaml.Shapes.Path? hoverAuroraCrescent;
    readonly RadialGradientBrush hoverAuroraBrushA = new();
    readonly RadialGradientBrush hoverAuroraBrushB = new();
    readonly RadialGradientBrush hoverAuroraBrushC = new();
    readonly RotateTransform hoverAuroraRotate = new();
    readonly ScaleTransform hoverAuroraScale = new();
    readonly ScaleTransform hoverHaloScale = new();
    readonly ScaleTransform hoverReadyScale = new();
    readonly ScaleTransform hoverReadyOuterScale = new();
    ScaleTransform? hoverRipple1Scale;
    ScaleTransform? hoverRipple2Scale;
    Storyboard? hoverBloomStoryboard;
    bool hoverEffectVisible, hoverEffectReady, hoverEffectLoopActive;
    long hoverEffectStartTick, hoverEffectReadyAt;
    string hoverEffectStyle = HoverEffects.Halo;
    bool? hoverEffectDark;
    bool hoverEffectPale;
    readonly Microsoft.UI.Xaml.Controls.Primitives.Popup coinPopup = new()
    {
        ShouldConstrainToRootBounds = false, IsLightDismissEnabled = false, IsHitTestVisible = false, Shadow = null
    };
    const double CoinHeadroom = 90;
    bool trackingCoins;
    readonly TranslateTransform petClickLift = new TranslateTransform();
    Storyboard? petClickAnimation;
    int emittedCoins;
    bool dragStartedOnPet;
    long coinScoreLastAt;
    long nextAmbientEffectAt;
    bool ambientPreviewPending;
    Point? ambientClick;
    int? shopEffectPreview;
    DateTime? observedWorkEnd;
    readonly System.Collections.Generic.Dictionary<string, BitmapImage> ambientSprites = new();
    int ambientEffectKind = -1, ambientParticlesActive;
    bool coinScoreHasEvent;
    readonly TextBlock coinScore = new TextBlock { FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, IsTextScaleFactorEnabled = false, TextLineBounds = TextLineBounds.Full, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock coinScoreTarget = new TextBlock { IsTextScaleFactorEnabled = false, TextLineBounds = TextLineBounds.Full, Opacity = .65, VerticalAlignment = VerticalAlignment.Center };
    readonly TextBlock coinScoreHeading = new TextBlock { Text = "累计金币", IsTextScaleFactorEnabled = false, TextLineBounds = TextLineBounds.Full, Opacity = .65 };
    readonly TextBlock coinScoreDivider = new TextBlock { Text = "/", IsTextScaleFactorEnabled = false, TextLineBounds = TextLineBounds.Full, Opacity = .4, VerticalAlignment = VerticalAlignment.Center };
    readonly StackPanel coinScoreNumbers = new StackPanel { Orientation = Orientation.Horizontal };
    readonly StackPanel coinScoreWords = new StackPanel();
    readonly StackPanel coinScoreContent = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
    readonly Viewbox coinScoreRingHost = new Viewbox { VerticalAlignment = VerticalAlignment.Center };
    readonly SolidColorBrush coinScoreRingAccent = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 200, 181, 134));
    readonly ArcSegment coinScoreRingSegment = new ArcSegment { Size = new Windows.Foundation.Size(10, 10), SweepDirection = SweepDirection.Clockwise };
    readonly Microsoft.UI.Xaml.Shapes.Path coinScoreRingArc = new Microsoft.UI.Xaml.Shapes.Path { StrokeThickness = 1.5, StrokeStartLineCap = PenLineCap.Round, StrokeEndLineCap = PenLineCap.Round };
    readonly Border coinScoreBadge = new Border
    {
        HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top,
        IsHitTestVisible = false, Visibility = Visibility.Collapsed
    };
    readonly System.Collections.Generic.HashSet<Storyboard> coinStories = new();
    Border? activeCoinUpgrade;
    FrameworkElement? activeWishCelebration;
    Storyboard? activeWishStory;
    System.Collections.Generic.List<UIElement>? activeWishVisuals;
    readonly TextBlock caption = new TextBlock { FontSize = 14, CharacterSpacing = 15, FontFamily = AppTypography.Ui, FontWeight = Microsoft.UI.Text.FontWeights.Normal };
    readonly TextBlock countdown = new TextBlock { FontSize = 31, CharacterSpacing = -15, FontWeight = Microsoft.UI.Text.FontWeights.Medium, FontFamily = AppTypography.Numeric, Margin = new Thickness(0, 3, 0, 8) };
    readonly StreamingText captionStream, countdownStream;
    readonly TextBlock rest = new TextBlock(), pay = new TextBlock(), earned = new TextBlock();
    readonly System.Collections.Generic.List<TextBlock> statTitles = new();
    readonly System.Collections.Generic.List<(ShadowTextHost Host, bool IsValue)> statShadowHosts = new();


    readonly Button earningsEye = new Button { Padding = new Thickness(0), BorderThickness = new Thickness(0), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0)), MinWidth = 0, MinHeight = 0 };
    readonly FontIcon earningsVisibilityIcon = new() { FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), Glyph = "\uED1A", IsTextScaleFactorEnabled = false };
    readonly RadialGradientBrush eyeGlass = new();
    readonly RadialGradientBrush eyeHoverGlass = new();
    readonly RadialGradientBrush eyePressedGlass = new();
    readonly StackPanel salaryArea = new StackPanel { Spacing = 4 };
    StackPanel salaryHeader = null!;
    readonly Grid statsRow = new Grid();
    readonly InteractiveCursorGrid statsPages = new InteractiveCursorGrid { Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent) };
    readonly InteractiveCursorGrid statsLayout = new InteractiveCursorGrid();
    readonly StackPanel statsDots = new StackPanel { Orientation = Orientation.Vertical, Spacing = 4, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 0, 0) };
    readonly System.Collections.Generic.List<Microsoft.UI.Xaml.Shapes.Ellipse> statsDotShapes = new();
    readonly System.Collections.Generic.List<FrameworkElement> statsPageItems = new();
    readonly System.Collections.Generic.List<FrameworkElement> statsCorePages = new();
    readonly System.Collections.Generic.List<StackPanel> wishPagePanels = new();
    readonly System.Collections.Generic.List<TextBlock> wishPageNames = new();
    readonly System.Collections.Generic.List<TextBlock> wishPagePercents = new();
    readonly System.Collections.Generic.List<Grid> wishBarHosts = new();
    readonly System.Collections.Generic.List<Border> wishBarTracks = new();
    readonly System.Collections.Generic.List<Border> wishBarFills = new();
    readonly System.Collections.Generic.List<ColumnDefinition> wishBarFillColumns = new();
    readonly System.Collections.Generic.List<ColumnDefinition> wishBarRestColumns = new();
    bool statsWishMode;
    CustomGoalPreview? previewCustomGoal;
    WishesPreview? previewWishes;
    readonly System.Collections.Generic.HashSet<string> completedWishKeys = new();
    bool wishCompletionPrimed;
    string statsWishSignature = "";
    int statsWishCount, statsDotActiveIndex = -1;
    int statsPageIndex, statsAvailablePages;
    bool statsPageAnimating;
    int statsPageQueued = -1, statsPageQueuedDirection, statsPagePending = -1;
    Storyboard? statsPageStory, statsDotStory, statsDragStory;
    readonly RectangleGeometry statsPageClip = new();
    double statsDragStartY, statsDragOffset;
    bool statsDragging, statsDragMoved, statsDragSettling;
    int statsDragCurrent, statsDragAdjacent = -1, statsDragDirection;
    uint statsDragPointerId;
    readonly Border stats = new Border { CornerRadius = new CornerRadius(20), Padding = new Thickness(8, 6, 8, 6), Margin = new Thickness(-8, 0, 0, 0), HorizontalAlignment = HorizontalAlignment.Stretch };
    bool statsHovered;
    Storyboard? statsDotHoverStory;
    readonly Image pet = new Image { Width = 132, Height = 150, Stretch = Stretch.Uniform, VerticalAlignment = VerticalAlignment.Bottom, IsHitTestVisible = false };
    readonly Image waterPetOverlay = new Image { Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Left, VerticalAlignment = VerticalAlignment.Top, IsHitTestVisible = false, Visibility = Visibility.Collapsed };
    PetAnimationPlayer? petAnimation;
    PetAnimationPlayer? slackAnimation;
    bool slackActive, slackLoading, slackMouseBlocked;
    long nextSlackAt;
    PetAnimationPlayer? reminderAnimation;
    PetAnimationPlayer? coinPetAnimation;
    bool coinPetActive;
    long coinPetRequestedAt = -10000;
    bool reminderPetActive;
    int reminderAnimationRevision, reminderDue, pendingReminders;
    PetAnimationPlayer? napAnimation;
    bool napActive, napPending;
    int napRevision;
    DateTime napEndAt = DateTime.MinValue;
    PetAnimationPlayer? startWorkAnimation;
    bool startWorkActive;
    int startWorkRevision;
    DispatcherQueueTimer? petHoverTimer;
    int petAnimationRevision;
    readonly DispatcherQueueTimer timer;
    DispatcherQueueTimer? smokeTimer, smokeSettingsTimer;
    DispatcherQueueTimer? startupGuardHealthyTimer;
    bool startupSafeModeActive;
    bool displayPowerOff;
    IntPtr displayPowerNotifyHandle;
    bool previewFrozen, countdownIsStatus;
    readonly ReminderSchedule reminders = new ReminderSchedule();
    readonly Stopwatch elapsed = Stopwatch.StartNew();
    readonly SolidColorBrush statsBackground = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
    readonly SolidColorBrush transparentStatsBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
    readonly SolidColorBrush glassFallback = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
    readonly SolidColorBrush headingForeground = new SolidColorBrush(Colors.White);
    readonly SolidColorBrush statsForeground = new SolidColorBrush(Colors.White);
    LiquidGlassWinUI.LiquidGlassBrush statsGlass = new LiquidGlassWinUI.LiquidGlassBrush
    {
        BlurAmount = 6, RefThickness = 6, RefFactor = 1.012, RefDispersion = .08,
        GlareFactor = 5.5, GlareHardness = 0, RefFresnelFactor = 4.5, RefFresnelHardness = 0, ShapeRoundness = 2,
        TintR = 40, TintG = 40, TintB = 44, TintA = .36
    };
    bool statsDark = true, statsAppearanceInitialized;
    readonly Stopwatch statsAppearanceClock = new Stopwatch();
    double statsTone = 1, statsFromTone = 1, statsTargetTone = 1;
    readonly Windows.UI.ViewManagement.UISettings uiSettings = new Windows.UI.ViewManagement.UISettings();
    readonly SolidColorBrush foreground = new SolidColorBrush(Colors.White);
    readonly AppWindow native;
    readonly GlassBackdrop glass;
    readonly DesktopGlassSource desktopSource;
    double pixelScale = 1;
    readonly IntPtr hwnd;
    NativeTrayIcon? tray;
    WinUIEx.Messaging.WindowMessageMonitor? sessionMonitor;
    static readonly IntPtr handCursor = LoadCursor(IntPtr.Zero, (IntPtr)32649 /* IDC_HAND */);
    bool sessionNotificationRegistered;
    double nextSessionRegistrationAttempt;
    SettingsWindow? settingsWindow;
    WelcomeGuideWindow? welcomeGuideWindow;
    System.Collections.Generic.IEnumerator<object?>? settingsBuild;
    DispatcherQueueTimer? settingsBuildTimer;
    bool settingsOpenRequested, settingsShown, settingsWindowDragging;
    readonly AuxiliaryDragCoordinator auxDragCoordinator = new();
    Window? reminderPopup;
    Action<int>? refreshReminderPopup;
    Mutex? instance;
    EventWaitHandle? activation;
    RegisteredWaitHandle? activationWait;
    EventWaitHandle? installerExit;
    RegisteredWaitHandle? installerExitWait;
    readonly SalaryPrivacyController salaryPrivacy = new SalaryPrivacyController();
    DateTime reminderUntil;
    DateTime holidayDay;
    bool exiting;
    string exitReason = "unspecified";
    double lightness = 1, textFromTone = 1, textTargetTone = 1;
    bool textAppearanceInitialized;
    readonly Stopwatch textAppearanceClock = new Stopwatch();
    readonly Stopwatch glassAppearanceClock = new Stopwatch();
    bool glassAppearanceInitialized;
    double glassTone, glassFromTone, glassTargetTone, glassTint, glassFromTint, glassTargetTint;
    bool analysisRegionsDirty = true;
    readonly DispatcherQueueTimer walkTimer;

    public MainWindow()
    {
        smoke = Environment.GetCommandLineArgs().Contains("--smoke-test");
        string? isolatedDataFolder = Environment.GetEnvironmentVariable("OFFWORKWIDGET_TEST_DATA");
        dataFolder = isolatedDataFolder ?? (smoke ? Path.Combine(Path.GetTempPath(), "OffWorkWidget-WinUI-smoke") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "OffWorkWidget"));
        Directory.CreateDirectory(dataFolder);
        GlassProfile.Configure(dataFolder);
        Title = "有盼";
        Diag("start pid=" + Environment.ProcessId);
        try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.Normal; } catch { }
        hwnd = WinRT.Interop.WindowNative.GetWindowHandle(this);
        // Resize/presenter setup can expose native backing before XAML is ready.
        SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_LAYERED);
        SetLayeredWindowAttributes(hwnd, 0, 0, 2 /* LWA_ALPHA */);
        native = AppWindow.GetFromWindowId(Win32Interop.GetWindowIdFromWindow(hwnd));
        string instanceKey = Environment.UserName + (isolatedDataFolder == null ? "" : "-WinUI-Isolated");
        if (!smoke)
        {
            instance = new Mutex(true, "Local\\OffWorkWidget-" + instanceKey, out bool first);
            if (!first)
            {
                for (int attempt = 0; attempt < 20; attempt++)
                {
                    try { using var signal = EventWaitHandle.OpenExisting("Local\\OffWorkWidget-Activate-" + instanceKey); signal.Set(); break; }
                    catch (WaitHandleCannotBeOpenedException) { Thread.Sleep(50); }
                }
                instance.Dispose(); Environment.Exit(0);
            }
            activation = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\OffWorkWidget-Activate-" + instanceKey);
            activationWait = ThreadPool.RegisterWaitForSingleObject(activation, (_, __) => DispatcherQueue.TryEnqueue(ShowWidget), null, Timeout.Infinite, false);
            installerExit = new EventWaitHandle(false, EventResetMode.AutoReset, "Local\\OffWorkWidget-InstallerExit-" + instanceKey);
            installerExitWait = ThreadPool.RegisterWaitForSingleObject(installerExit, (_, __) => DispatcherQueue.TryEnqueue(() => { exitReason = "installer"; Exit(); }), null, Timeout.Infinite, false);
        }
        DataBackupService.ApplyPendingRestoreIfPresent(dataFolder);
        string config = Path.Combine(dataFolder, "settings.xml");
        bool wishAnchorRepaired = false;
        if (File.Exists(config))
        {
            try
            {
                using var stream = File.OpenRead(config);
                var loaded = (Settings?)new XmlSerializer(typeof(Settings)).Deserialize(stream);
                if (loaded == null) throw new InvalidDataException("设置文件内容为空。");
                if (loaded.Scale > 1.5 && loaded.Scale <= 2) loaded.Scale = 1.5; // Preserve existing settings from the former range.
                loaded.HoverEffect = HoverEffects.Normalize(loaded.HoverEffect);
                Logic.Repair(loaded);
                // Existing wish pools keep the current cycle's progress, then never
                // drop back when the next payday arrives.
                if (loaded.WishEnabled &&
                    !DateTime.TryParseExact(loaded.WishStartDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _))
                {
                    loaded.WishStartDate = Logic.CurrentPayCycleStart(DateTime.Today, loaded).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    wishAnchorRepaired = true;
                }
                Logic.Validate(loaded);
                string configText = File.ReadAllText(config);
                if (!configText.Contains("<ScaleReferenceVersion>") || loaded.ScaleReferenceVersion < 1)
                {
                    loaded.Scale = Math.Clamp(loaded.Scale / ScaleReference, .5, 1.5);
                    loaded.ScaleReferenceVersion = 1;
                }
                if (!configText.Contains("<ShowSalaryLayout>")) loaded.ShowSalaryLayout = !loaded.HideAmount;
                settings = loaded;
            }
            catch (Exception ex) when (ex is InvalidOperationException || ex is FormatException || ex is IOException || ex is UnauthorizedAccessException || ex is OverflowException || ex is ArgumentException)
            {
                try { File.Copy(config, config + ".invalid-" + DateTime.Now.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture)); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                wishAnchorRepaired = false;
                settings = new Settings();
                Debug.WriteLine("设置文件无法读取，已使用默认设置；隐私数据库保持独立。");
            }
        }
        var crashGuard = StartupCrashGuard.BeginLaunch(dataFolder);
        startupSafeModeActive = crashGuard.SafeMode;
        if (startupSafeModeActive)
            App.RecordEvent("startup-safe-mode-activated prevCrashes=" + crashGuard.ConsecutiveCrashes);
        calendar = new ChinaHolidayCalendar(Path.Combine(dataFolder, "holidays"));
        settings.Calendar = calendar;
        privacy = new PrivacyStore(Path.Combine(dataFolder, "privacy.db"), settings.Salary);
        privacy.BackgroundWriteFailed += App.RecordFailure;
        privacy.EffectParametersChanged += QueueAmbientPreview;
        updateService = new AppUpdateService(
            dataFolder,
            settings,
            () => DispatcherQueue.TryEnqueue(() => { if (!disposed && !exiting) Save(false); }),
            () => DispatcherQueue.TryEnqueue(() => { exitReason = "in-app-update"; Exit(); }));
        if (!smoke && !StoreEnvironment.IsPackaged) updateService.StartBackgroundSchedule();
        settings.Salary = privacy.LoadSalary(); settings.HideAmount = true;
        if (wishAnchorRepaired) Save();
        emittedCoins = privacy.CoinCount;
        // Manual make-up work/rest entries only matter on their date; drop the
        // ones that have already passed so the list cleans itself up.
        string todayKey = DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        bool prunedAdjustments = settings.DateAdjustments != null &&
            settings.DateAdjustments.RemoveAll(a => a == null || string.CompareOrdinal(a.Date, todayKey) < 0) > 0;
        if (prunedAdjustments) Save();
        // Keep the Run entry pointing at the current install when the app moved.
        if (!smoke && isolatedDataFolder == null)
        {
            try { StartupRegistration.RepairPathIfNeeded(); } catch { }
        }
        bool smokeSettings = false;
        if (smoke)
        {
            foreach (string arg in Environment.GetCommandLineArgs())
            {
                if (arg.StartsWith("--smoke-scale=") && double.TryParse(arg.Substring(14), NumberStyles.Float, CultureInfo.InvariantCulture, out double size)) settings.Scale = Math.Clamp(size, .5, 1.5);
                if (arg == "--smoke-dark") { settings.AutomaticAppearance = false; settings.NightMode = true; }
                if (arg == "--smoke-light") { settings.AutomaticAppearance = false; settings.NightMode = false; }
                if (arg == "--smoke-settings") smokeSettings = true;
            }
        }
        foreach (string arg in Environment.GetCommandLineArgs())
        {
            if (arg == "--smoke-layout-cycle") smokeLayoutCycle = true;
            if (arg == "--smoke-scale-cycle") smokeScaleCycle = true;
            if (arg == "--smoke-scale-fast") smokeScaleFast = true;
        }
        ExtendsContentIntoTitleBar = true;
        SetTitleBar(null);
        Content = hostSurface;
        hostSurface.Children.Add(surface);
        hostSurface.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
        surface.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
        surface.Children.Add(backdropCard);
        InitTransparentRimOverlay();
        surface.Children.Add(transparentRimOverlay);
        ambientEffects.RenderTransform = ambientEffectScale;
        idleEffectsHost.Children.Add(ambientEffects);
        surface.Children.Add(idleEffectsHost);
        surface.Children.Add(foregroundLayer);
        foregroundLayer.Children.Add(card);
        card.Background = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
        captionStream = new StreamingText(caption);
        countdownStream = new StreamingText(countdown);
        BuildCard();
        coinOverlay.Children.Add(coins);
        coinPopup.Child = coinOverlay;
        coins.RenderTransform = contentScale;
        surface.Children.Add(waterPetOverlay);
        surface.LayoutUpdated += (_, __) => UpdateWaterOverlayBounds();
        coinScore.Foreground = coinScoreHeading.Foreground = coinScoreTarget.Foreground = coinScoreDivider.Foreground = foreground;
        coinScore.FontFamily = coinScoreTarget.FontFamily = coinScoreDivider.FontFamily = AppTypography.Numeric;
        var scoreRing = new Canvas { Width = 26, Height = 26 };
        var scoreTrack = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 21.5, Height = 21.5, Stroke = foreground, StrokeThickness = 1.5, Opacity = .1 };
        Canvas.SetLeft(scoreTrack, 2.25); Canvas.SetTop(scoreTrack, 2.25); scoreRing.Children.Add(scoreTrack);
        var scoreFigure = new PathFigure { StartPoint = new Point(13, 3), IsFilled = false };
        scoreFigure.Segments.Add(coinScoreRingSegment);
        var scoreGeometry = new PathGeometry(); scoreGeometry.Figures.Add(scoreFigure);
        coinScoreRingArc.Data = scoreGeometry; coinScoreRingArc.Stroke = coinScoreRingAccent; scoreRing.Children.Add(coinScoreRingArc);
        coinScoreRingHost.Child = scoreRing;
        coinScoreNumbers.Children.Add(coinScore); coinScoreNumbers.Children.Add(coinScoreDivider); coinScoreNumbers.Children.Add(coinScoreTarget);
        coinScoreWords.Children.Add(coinScoreHeading); coinScoreWords.Children.Add(coinScoreNumbers);
        coinScoreContent.Children.Add(coinScoreRingHost); coinScoreContent.Children.Add(coinScoreWords);
        coinScoreBadge.Child = coinScoreContent;
        coinScoreBadge.SizeChanged += (_, __) => FitCaptionToColumn();
        surface.Children.Add(coinScoreBadge);
        BuildCoinBank();
        BuildHoverEffect();

        if (native.Presenter is OverlappedPresenter presenter)
        {
            presenter.SetBorderAndTitleBar(false, false);
            presenter.IsResizable = false;
            presenter.IsMaximizable = false;
        }
        int noBorder = -2, ncRenderingDisabled = 1, doNotRound = 1;
        DwmSetWindowAttribute(hwnd, 34, ref noBorder, 4); // DWMWA_BORDER_COLOR = NONE
        DwmSetWindowAttribute(hwnd, 33, ref doNotRound, 4); // DWMWA_WINDOW_CORNER_PREFERENCE = DONOTROUND (handled precisely by SetWindowRgn)
        DwmSetWindowAttribute(hwnd, 2, ref ncRenderingDisabled, 4); // DWMWA_NCRENDERING_POLICY = DISABLED (prevents DWM caption/frame border line)
        var margins = new GlassMargins { Left = -1, Right = -1, Top = -1, Bottom = -1 };
        DwmExtendFrameIntoClientArea(hwnd, ref margins);
        bool visibleTestWindow = !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("OFFWORKWIDGET_TEST_DATA")) && Environment.GetEnvironmentVariable("OFFWORKWIDGET_TEST_WINDOW") == "1";
        try { native.IsShownInSwitchers = visibleTestWindow; } catch { }
        try
        {
            int style = GetWindowLong(hwnd, GWL_STYLE);
            style &= ~(WS_CAPTION | WS_THICKFRAME | WS_MINIMIZEBOX | WS_MAXIMIZEBOX | WS_SYSMENU);
            style |= WS_POPUP;
            SetWindowLong(hwnd, GWL_STYLE, style);

            int exStyle = GetWindowLong(hwnd, GWL_EXSTYLE);
            SetWindowLong(hwnd, GWL_EXSTYLE, visibleTestWindow ? (exStyle | WS_EX_APPWINDOW) & ~WS_EX_TOOLWINDOW : (exStyle | WS_EX_TOOLWINDOW) & ~WS_EX_APPWINDOW);
        }
        catch { }
        string icon = Path.Combine(AppContext.BaseDirectory, "assets", "app-icon.ico");
        if (File.Exists(icon)) native.SetIcon(icon);
        glass = GlassBackdrop.Apply(this, backdropCard);
        surface.Loaded += (_, __) => EnsureRenderEraseMonitor();
        ScreenCaptureExperiment.UserAllowScreenCapture = settings.AllowScreenCapture;
        desktopSource = new DesktopGlassSource(this, surface, backdropCard);
        desktopSource.FrameUpdated = UpdateAppearance;
        glass.InteractionChanged = desktopSource.WakeRendering;
        desktopSource.NeedsAnimation = () => glass.IsAnimating || textAppearanceClock.IsRunning ||
            statsAppearanceClock.IsRunning || glassAppearanceClock.IsRunning;
        desktopSource.MetricsUpdated = UpdateAppearance;
        desktopSource.GpuDeviceRecovered = () => ScheduleDwmTransparencyRecovery(recreateGlassBrush: true);
        desktopSource.BeforeRender = () => { UpdateDragFrame(); UpdateScalePreviewBounds(rendering: true); UpdateStatsTransition(); UpdateTextTransition(); UpdateGlassTransition(); };
        surface.Loaded += (_, __) => UpdateRenderViewport();
        surface.Loaded += (_, __) => WarmWidgetMenu();
        hostSurface.Loaded += (_, __) => BeginStartupReveal();
        surface.LayoutUpdated += (_, __) => analysisRegionsDirty = true;
        caption.SizeChanged += (_, __) => analysisRegionsDirty = true;
        countdown.SizeChanged += (_, __) => analysisRegionsDirty = true;
        stats.SizeChanged += (_, __) => analysisRegionsDirty = true;
        native.Changed += (_, args) => { if (args.DidSizeChange) UpdateRenderViewport(); };
        ApplySettings();

        surface.PointerReleased += OnSurfacePointerReleased;
        surface.AddHandler(UIElement.KeyDownEvent, new KeyEventHandler(OnSurfaceKeyDown), handledEventsToo: true);
        surface.RightTapped += OnSurfaceRightTapped;
        card.PointerPressed += OnCardPointerPressed;
        card.PointerEntered += (_, __) => SetCardPointerInside(true);
        card.PointerMoved += OnCardPointerMoved;
        card.PointerExited += (_, __) => { glass.SetInteraction(0, 0, false); SetCardPointerInside(false); };
        card.PointerReleased += OnCardPointerReleased;
        card.PointerCaptureLost += OnCardPointerCaptureLost;
        card.PointerCanceled += OnCardPointerCaptureLost;
        Activated += (_, args) =>
        {
            if (args.WindowActivationState == WindowActivationState.Deactivated)
            {
                if (!(isDragging && dragUsesMouse && IsPrimaryMouseButtonDown()))
                    EndDrag(null);
                glass.SetInteraction(0, 0, false);
            }
        };
        surface.DoubleTapped += (_, e) =>
        {
            CancelPendingKoi3DClick();
            if (elapsed.ElapsedMilliseconds - lastDoubleClickSettingsAt < 350) return;
            var position = e.GetPosition(stats);
            if (settings.WishEnabled && position.X >= 0 && position.Y >= 0 &&
                position.X < stats.ActualWidth && position.Y < stats.ActualHeight)
            {
                e.Handled = true;
                return;
            }
            // A small pointer shift between the two taps can otherwise be
            // interpreted as a drag before the double-tap is recognized.
            if (restoreDoubleTapPosition)
            {
                EndDrag(null);
                if (native.Position.X != doubleTapStartWindow.X || native.Position.Y != doubleTapStartWindow.Y)
                {
                    native.Move(doubleTapStartWindow);
                    settings.X = doubleTapStartWindow.X; settings.Y = doubleTapStartWindow.Y;
                    Save(); desktopSource.Capture();
                }
                restoreDoubleTapPosition = false;
            }
            OpenSettings();
        };
        native.Closing += (_, e) => { if (!exiting) { EndDrag(null); Diag("closing -> hide"); e.Cancel = true; HideWidget(); } };
        Closed += (_, __) => { Diag("closed"); DisposeResources(); };
        sessionMonitor = new WinUIEx.Messaging.WindowMessageMonitor(this);
        sessionMonitor.WindowMessageReceived += OnSessionChanged;
        sessionMonitor.WindowMessageReceived += OnLayoutHitTest;
        sessionMonitor.WindowMessageReceived += OnEraseBackground;
        sessionMonitor.WindowMessageReceived += OnActivityMessage;
        sessionMonitor.WindowMessageReceived += OnStealthHotkeyMessage;
        sessionMonitor.WindowMessageReceived += OnPetEnterKeyMessage;
        ApplyStealthHotkey();
        TryRegisterSessionNotifications();

        InitializeActivityInput();

        long lastMainTimerFaultAt = -10_000;
        timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(100);
        timer.Tick += (s, e) =>
        {
            if (disposed || exiting) return;
            try
            {
                if (!isDragging && !settingsWindowDragging)
                {
                    UpdateWindowSleepState();
                    if (!windowSleepPaused) desktopSource.UpdateRemoteBackdrop();
                    FlushActivityCoins();
                }
                if (!sessionNotificationRegistered && elapsed.Elapsed.TotalSeconds >= nextSessionRegistrationAttempt) TryRegisterSessionNotifications();
                if (!smoke && !previewFrozen && elapsed.Elapsed.TotalSeconds > 5 && Environment.GetEnvironmentVariable("OFFWORKWIDGET_TEST_DATA") != null)
                {
                    previewFrozen = true;
                    File.WriteAllText(Path.Combine(dataFolder, "capture-status.txt"),
                        "Frames=" + desktopSource.FrameCount + "; Ready=" + desktopSource.IsReady + "; Error=" + desktopSource.LastError +
                        "; Glass=" + glass.LastError + "; Supported=" + glass.IsSupported);
                }
                if (smoke && !previewFrozen && elapsed.Elapsed.TotalSeconds > 5 && desktopSource.IsReady)
                {
                    desktopSource.FreezeForPreview();
                    previewFrozen = true;
                    File.WriteAllText(Path.Combine(dataFolder, "preview-source.txt"), "Frames=" + desktopSource.FrameCount + "; Luminance=" + desktopSource.Luminance + "; TextLuminance=" + desktopSource.TextLuminance + "; LastError=" + desktopSource.LastError);
                }
                // Freeze text/appearance churn while either MainWindow or SettingsWindow is being dragged
                // on the shared UI thread; the very next tick after release catches up cleanly.
                if (!isDragging && !settingsWindowDragging)
                {
                    Refresh();
                    UpdateAppearance();
                    CheckKoi3DMidnightHunger();
                }
                if (!windowSleepPaused && !isDragging && !settingsWindowDragging && elapsed.ElapsedMilliseconds >= nextAmbientEffectAt)
                {
                    nextAmbientEffectAt = elapsed.ElapsedMilliseconds + Random.Shared.Next(2500, 4501);
                    ShowAmbientShopEffect();
                }
                KeepCoinCursor();
                if (coinScoreHasEvent) coinScoreBadge.Visibility = elapsed.ElapsedMilliseconds - coinScoreLastAt < 10000 ? Visibility.Visible : Visibility.Collapsed;
            }
            catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex))
            {
                long now = Environment.TickCount64;
                if (now - lastMainTimerFaultAt >= 10_000)
                {
                    lastMainTimerFaultAt = now;
                    App.RecordFailure(ex);
                    App.RecordEvent("main-timer-fault " + ex.GetType().Name + " hr=0x" + ex.HResult.ToString("X8"));
                }
            }
        };
        walkTimer = DispatcherQueue.CreateTimer();
        walkTimer.Interval = TimeSpan.FromMilliseconds(140);
        walkTimer.Tick += (_, __) =>
        {
            if (DateTime.Now >= reminderUntil)
            {
                walkTimer.Stop();
                CloseReminderPopup();
                if (IsRichPet(EffectivePetId)) EndPolarReminder();
                else { reminderDue = 0; LoadPet(); }
                StartNextReminder();
                return;
            }
        };
        timer.Start();
        startupGuardHealthyTimer = DispatcherQueue.CreateTimer();
        startupGuardHealthyTimer.Interval = TimeSpan.FromSeconds(5);
        startupGuardHealthyTimer.IsRepeating = false;
        startupGuardHealthyTimer.Tick += (_, __) =>
        {
            startupGuardHealthyTimer = null;
            StartupCrashGuard.MarkHealthy(dataFolder);
        };
        startupGuardHealthyTimer.Start();
        if (smokeSettings)
        {
            smokeSettingsTimer = DispatcherQueue.CreateTimer();
            smokeSettingsTimer.Interval = TimeSpan.FromMilliseconds(1200);
            smokeSettingsTimer.IsRepeating = false;
            smokeSettingsTimer.Tick += (_, __) => { smokeSettingsTimer?.Stop(); smokeSettingsTimer = null; OpenSettings(); };
            smokeSettingsTimer.Start();
        }
        if (!smoke) CreateTray(icon);
        Refresh();
        UpdateAppearance();
        if (smoke)
        {
            smokeTimer = DispatcherQueue.CreateTimer();
            var end = smokeTimer;
            end.Interval = TimeSpan.FromSeconds(300);
            end.Tick += (_, __) =>
            {
                File.WriteAllText(Path.Combine(dataFolder, "runtime.txt"), "LiquidGlass.LastError=" + LiquidGlassWinUI.LiquidGlassBrush.LastError + Environment.NewLine + "SalaryHidden=" + settings.HideAmount);
                end.Stop();
                Exit();
            };
            end.Start();
        }
        if (smokeLayoutCycle || smokeScaleCycle)
        {
            cycleStartTimer = DispatcherQueue.CreateTimer();
            cycleStartTimer.Interval = TimeSpan.FromSeconds(2.5);
            cycleStartTimer.IsRepeating = false;
            cycleStartTimer.Tick += (_, __) =>
            {
                GlassProfile.Event("cycle-start-timer");
                if (smokeLayoutCycle) RunSmokeLayoutCycle();
                else RunSmokeScaleCycle();
            };
            cycleStartTimer.Start();
        }
        // XAML opacity cannot hide the parent HWND's cold native backing.
        // Mask the whole window before its first Activate/Show, until the real
        // content viewport and transparent backing are initialized.
        SetWindowLong(hwnd, GWL_EXSTYLE, GetWindowLong(hwnd, GWL_EXSTYLE) | WS_EX_LAYERED);
        SetLayeredWindowAttributes(hwnd, 0, 0, 2 /* LWA_ALPHA */);
    }

    WidgetMenuWindow? widgetMenu;
    bool widgetMenuOpen;
    long widgetMenuShownAt;

    WidgetMenuWindow EnsureWidgetMenu()
    {
        if (widgetMenu != null) return widgetMenu;
        widgetMenu = new WidgetMenuWindow(command =>
        {
            switch (command)
            {
                case 1: OpenSettings(); break;
                case 2: HideWidget(); break;
                case 3: exitReason = "widget-menu"; Exit(); break;
                case 4: ToggleMouseClickThrough(); break;
                case 5: ToggleStealthClockMode(); break;
                case 6: ToggleIdleTextDim(); break;
            }
        }, () => widgetMenuOpen = false);
        return widgetMenu;
    }

    void WarmWidgetMenu()
    {
        if (disposed || exiting) return;
        try { EnsureWidgetMenu(); }
        catch (Exception ex) { Debug.WriteLine("右键菜单预热失败：" + ex.Message); }
    }
    void BuildCard()
    {
        var body = new Grid { Margin = new Thickness(24, 18, 12, 18), ColumnSpacing = 20 };
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        body.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(132) });
        body.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        body.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var text = new StackPanel
        {
            Spacing = 0,
            VerticalAlignment = VerticalAlignment.Center,
            ScaleTransition = uiSettings.AnimationsEnabled ? new Vector3Transition { Duration = TimeSpan.FromMilliseconds(420) } : null
        };
        if (uiSettings.AnimationsEnabled)
        {
            captionStream.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(360) };
            countdownStream.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(420) };
            stats.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(360) };
            text.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(420) };
        }
        text.SizeChanged += (_, __) => text.CenterPoint = new System.Numerics.Vector3((float)(text.ActualWidth * 0.5), (float)(text.ActualHeight * 0.5), 0f);
        textLayer = text;
        text.SizeChanged += (_, __) => UpdateMinimalIdlePresentation();
        card.SizeChanged += (_, __) => UpdateMinimalIdlePresentation();
        countdownBreathHost = new Border { Child = countdownStream };
        caption.Foreground = headingForeground; countdown.Foreground = headingForeground;
        text.Children.Add(captionStream); text.Children.Add(countdownBreathHost);
        var restPage = Stat("距休息", rest); var payPage = Stat("距发薪", pay);
        restPage.IsHitTestVisible = false;
        payPage.IsHitTestVisible = false;
        salaryHeader = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 1, VerticalAlignment = VerticalAlignment.Center };
        var salaryTitle = new TextBlock { Text = "今天赚了", FontFamily = AppTypography.Ui, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = statsForeground, VerticalAlignment = VerticalAlignment.Center };
        statTitles.Add(salaryTitle);
        salaryHeader.Children.Add(WrapStatShadow(salaryTitle, isValue: false));
        earningsVisibilityIcon.Foreground = statsForeground;
        earningsEye.Content = earningsVisibilityIcon;
        earningsEye.Foreground = statsForeground;
        earningsEye.Background = eyeGlass;
        earningsEye.CornerRadius = new CornerRadius(100);
        earningsEye.Resources.SetResource("ButtonBackgroundPointerOver", eyeHoverGlass);
        earningsEye.Resources.SetResource("ButtonBackgroundPressed", eyePressedGlass);
        earningsEye.Resources.SetResource("ButtonForegroundPointerOver", statsForeground);
        earningsEye.Resources.SetResource("ButtonForegroundPressed", statsForeground);
        earningsEye.Click += async (_, __) =>
        {
            PopEyeButton();
            earningsEye.IsEnabled = false;
            try { if (settings.HideAmount) await RevealSalary(surface.XamlRoot); else HideSalary(); }
            catch (Exception ex) { App.RecordFailure(ex); HideSalary(); }
            finally { earningsEye.IsEnabled = true; }
        };
        salaryHeader.Children.Add(earningsEye);
        salaryArea.Children.Add(salaryHeader); salaryArea.Children.Add(new Border { Child = WrapStatShadow(earned, isValue: true) });
        earned.FontSize = 20; earned.FontFamily = AppTypography.Numeric; earned.FontWeight = Microsoft.UI.Text.FontWeights.Medium; earned.Foreground = statsForeground;
        for (int i = 0; i < 8; i++)
        {
            var wishHeading = new TextBlock
            {
                FontFamily = AppTypography.Ui, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                Foreground = statsForeground, IsTextScaleFactorEnabled = false,
                TextTrimming = TextTrimming.CharacterEllipsis, MaxLines = 1,
                VerticalAlignment = VerticalAlignment.Center
            };
            var wishValue = new TextBlock
            {
                FontFamily = AppTypography.Numeric, FontWeight = Microsoft.UI.Text.FontWeights.Medium,
                Foreground = statsForeground, IsTextScaleFactorEnabled = false,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center
            };
            var wishRow = new Grid { IsHitTestVisible = false };
            wishRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            wishRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var wishHeadingHost = WrapStatShadow(wishHeading, isValue: false);
            wishHeadingHost.HorizontalAlignment = HorizontalAlignment.Stretch;
            wishRow.Children.Add(wishHeadingHost);
            var wishValueHost = WrapStatShadow(wishValue, isValue: true);
            wishValueHost.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(wishValueHost, 1); wishRow.Children.Add(wishValueHost);
            var wishBar = new Grid { Height = 5, VerticalAlignment = VerticalAlignment.Center, IsHitTestVisible = false };
            var wishTrack = new Border { Background = statsForeground, Opacity = .16, CornerRadius = new CornerRadius(2.5) };
            var wishFillGrid = new Grid();
            var fillColumn = new ColumnDefinition { Width = new GridLength(0, GridUnitType.Star) };
            var restColumn = new ColumnDefinition { Width = new GridLength(100, GridUnitType.Star) };
            wishFillGrid.ColumnDefinitions.Add(fillColumn); wishFillGrid.ColumnDefinitions.Add(restColumn);
            var wishFill = new Border { Background = statsForeground, Opacity = .9, CornerRadius = new CornerRadius(2.5) };
            wishFillGrid.Children.Add(wishFill);
            wishBar.Children.Add(wishTrack); wishBar.Children.Add(wishFillGrid);

            var wishPage = new StackPanel
            {
                Spacing = 4, Margin = new Thickness(12, 0, 12, 0),
                HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0, IsHitTestVisible = false,
                RenderTransformOrigin = new Point(.5, .5), RenderTransform = new CompositeTransform()
            };
            wishPage.Children.Add(wishRow);
            wishPage.Children.Add(wishBar);
            statTitles.Add(wishHeading);
            wishPagePanels.Add(wishPage); wishPageNames.Add(wishHeading); wishPagePercents.Add(wishValue);
            wishBarHosts.Add(wishBar); wishBarTracks.Add(wishTrack); wishBarFills.Add(wishFill);
            wishBarFillColumns.Add(fillColumn); wishBarRestColumns.Add(restColumn);
            statsPages.Children.Add(wishPage);
        }
        statsCorePages.Add(restPage); statsCorePages.Add(payPage); statsCorePages.Add(salaryArea);
        var row = statsRow;
        for (int i = 0; i < 3; i++) row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        restPage.VerticalAlignment = VerticalAlignment.Center;
        Grid.SetColumn(payPage, 1); row.Children.Add(restPage); row.Children.Add(payPage);
        Grid.SetColumn(salaryArea, 2); row.Children.Add(salaryArea);
        foreach (FrameworkElement column in row.Children) column.HorizontalAlignment = HorizontalAlignment.Center;

        statsLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        statsLayout.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        statsLayout.Children.Add(statsPages);
        Grid.SetColumn(statsDots, 1); statsLayout.Children.Add(statsDots);
        statsDots.Visibility = Visibility.Collapsed;

        statsPages.Children.Insert(0, statsRow);
        statsPageItems.Add(statsRow); statsAvailablePages = 1; statsPageIndex = 0;
        statsRow.Opacity = 1; statsRow.IsHitTestVisible = true;
        stats.Background = EffectiveShowStatsCard ? (Brush)statsGlass : transparentStatsBrush; stats.Child = statsLayout;
        statsPages.Clip = statsPageClip;
        statsPages.SizeChanged += (_, __) => UpdateStatsPageClip();
        stats.SizeChanged += (_, __) => { SynchronizeStatsGeometry(); UpdateStatsPageClip(); };
        stats.PointerWheelChanged += OnStatsPointerWheelChanged;
        stats.PointerEntered += (_, __) =>
        {
            statsHovered = true;
            if (!TryPlayFirstStatsDotBreathingHint()) UpdateStatsDotState();
        };
        stats.PointerExited += (_, __) => { statsHovered = false; UpdateStatsDotState(); };
        text.Children.Add(stats);
        body.Children.Add(text);
        var petHost = new HandCursorGrid
        {
            Background = new SolidColorBrush(Colors.Transparent), VerticalAlignment = VerticalAlignment.Bottom
        };
        petHost.Children.Add(pet);
        idlePetHost = petHost;
        Grid.SetColumn(petHost, 1); body.Children.Add(petHost);
        card.Child = body;
        petHost.DoubleTapped += (_, e) => { e.Handled = true; };
        pet.RenderTransformOrigin = new Point(.5, 1);
        pet.RenderTransform = petClickLift;
        pet.PointerEntered += (_, __) => UpdatePetAnimationHover();
        pet.PointerMoved += (_, __) => UpdatePetAnimationHover();
    }



    bool IsCursorOverHandArea(Point point)
    {
        if (IsPointInside(coinBankButton, point) || (!EffectiveStealthMode && IsPointInside(pet, point))) return true;
        return statsWishMode && IsPointInside(stats, point);
    }

    void KeepCoinCursor()
    {
        // The coin popup window can pin the stationary cursor to the arrow while
        // coins are in the air; reassert the hand until the popup closes.
        if (!trackingCoins || disposed || exiting || !IsWindowVisible(hwnd)) return;
        if (!IsCursorOverWidget() || !TryGetHoverPoint(out Point point) || !IsCursorOverHandArea(point)) return;
        SetCursor(handCursor);
    }

    bool IsPointInside(FrameworkElement element, Point point)
    {
        if (element.Visibility != Visibility.Visible || element.ActualWidth <= 0 || element.ActualHeight <= 0) return false;
        try
        {
            Windows.Foundation.Rect bounds = element.TransformToVisual(hostSurface)
                .TransformBounds(new Windows.Foundation.Rect(0, 0, element.ActualWidth, element.ActualHeight));
            return bounds.Contains(point);
        }
        catch (ArgumentException) { return false; }
    }






    bool TryGetCustomGoal(DateTime now, out string goalName, out DateTime targetDate, out int progressPercent)
    {
        goalName = "";
        targetDate = default;
        progressPercent = 0;
        bool cgEnabled = previewCustomGoal.HasValue ? previewCustomGoal.Value.Enabled : settings.CustomGoalEnabled;
        string cgDate = previewCustomGoal.HasValue ? previewCustomGoal.Value.Date : settings.CustomGoalDate;
        string cgName = previewCustomGoal.HasValue ? previewCustomGoal.Value.Name : settings.CustomGoalName;
        string cgStart = previewCustomGoal.HasValue ? previewCustomGoal.Value.StartDate : settings.CustomGoalStartDate;
        if (!cgEnabled || string.IsNullOrWhiteSpace(cgDate)) return false;
        if (!DateTime.TryParseExact(cgDate.Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out targetDate))
            return false;
        goalName = string.IsNullOrWhiteSpace(cgName) ? "目标日" : cgName.Trim();
        DateTime startDate = DateTime.TryParseExact((cgStart ?? "").Trim(), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime parsedStart)
            ? parsedStart.Date
            : now.Date;
        if (now.Date >= targetDate.Date) progressPercent = 100;
        else if (targetDate.Date <= startDate) progressPercent = 0;
        else
        {
            double totalHours = (targetDate.Date - startDate).TotalHours;
            double elapsedHours = Math.Max(0, (now - startDate).TotalHours);
            progressPercent = totalHours > 0 ? Math.Clamp((int)Math.Round(elapsedHours * 100.0 / totalHours), 0, 100) : 100;
        }
        return true;
    }

    void Refresh()
    {
        DateTime now = DateTime.Now;
        if (salaryPrivacy.ShouldAutoHide(settings, now)) HideSalary();
        bool work = Logic.WorkingDay(now, settings); var hours = Logic.WorkHours(now, settings); TimeSpan start = hours.Start, end = hours.End;
        DateTime workEnd = now.Date + end;
        bool workingNow = work && now.TimeOfDay >= start && now < workEnd;
        if (workingNow) observedWorkEnd = workEnd;
        else if (observedWorkEnd is DateTime expectedEnd && now >= expectedEnd)
        {
            observedWorkEnd = null;
            if (work && expectedEnd == workEnd && now - workEnd < TimeSpan.FromSeconds(5) && !EffectiveStealthMode)
                ShowAmbientShopEffect(celebration: true);
        }
        else observedWorkEnd = null;
        string captionText;
        if (EffectiveStealthMode)
        {
            captionText = now.ToString("M月d日", CultureInfo.InvariantCulture) + " · 周" + "日一二三四五六"[(int)now.DayOfWeek];
            captionStream.Show(captionText, animate: true, prepareLayout: FitCaptionToColumn);
            if (countdownIsStatus)
            {
                countdownIsStatus = false;
                countdown.FontFamily = AppTypography.Ui;
                ApplyCountdownWeight();
            }
            countdownStream.Show(now.ToString("HH : mm : ss", CultureInfo.InvariantCulture), animate: false);
            statTitles[0].Text = "今日专注";
            int todayProgress;
            TimeSpan sessionFocused = elapsed.Elapsed;
            if (!work)
            {
                rest.Text = string.Format(CultureInfo.InvariantCulture, "{0}h {1:00}m", (int)sessionFocused.TotalHours, sessionFocused.Minutes);
                ToolTipService.SetToolTip(rest, "本次专注时长");
                todayProgress = Math.Clamp((int)Math.Round(now.TimeOfDay.TotalMinutes * 100.0 / 1440.0), 0, 100);
            }
            else
            {
                TimeSpan lunchStart = TimeSpan.TryParse(settings.LunchStart, CultureInfo.InvariantCulture, out var ls) ? ls : TimeSpan.FromHours(12);
                TimeSpan lunchEnd = TimeSpan.TryParse(settings.LunchEnd, CultureInfo.InvariantCulture, out var le) ? le : TimeSpan.FromHours(13);
                bool hasLunch = lunchEnd > lunchStart && lunchStart >= start && lunchEnd <= end;
                TimeSpan totalWork = end - start - (hasLunch ? (lunchEnd - lunchStart) : TimeSpan.Zero);
                if (totalWork <= TimeSpan.Zero) totalWork = end - start;
                if (now.TimeOfDay < start)
                {
                    rest.Text = string.Format(CultureInfo.InvariantCulture, "{0}h {1:00}m", (int)sessionFocused.TotalHours, sessionFocused.Minutes);
                    ToolTipService.SetToolTip(rest, "本次专注时长");
                    todayProgress = 0;
                }
                else
                {
                    TimeSpan current = now.TimeOfDay < end ? now.TimeOfDay : end;
                    TimeSpan worked = current - start;
                    if (hasLunch && current > lunchStart)
                    {
                        TimeSpan lunchElapsed = (current < lunchEnd ? current : lunchEnd) - lunchStart;
                        if (lunchElapsed > TimeSpan.Zero && lunchElapsed < worked) worked -= lunchElapsed;
                    }
                    if (worked < TimeSpan.Zero) worked = TimeSpan.Zero;
                    rest.Text = string.Format(CultureInfo.InvariantCulture, "{0}h {1:00}m", (int)worked.TotalHours, worked.Minutes);
                    ToolTipService.SetToolTip(rest, "今日专注时长");
                    todayProgress = totalWork > TimeSpan.Zero ? Math.Clamp((int)Math.Round(worked.TotalMinutes * 100.0 / totalWork.TotalMinutes), 0, 100) : 100;
                }
            }
            UpdateRestTypography();
            statTitles[1].Text = "今日进度";
            pay.Text = todayProgress + "%";
            salaryArea.Visibility = Visibility.Collapsed;
            var zeroWidth = new GridLength(0);
            if (!statsRow.ColumnDefinitions[2].Width.Equals(zeroWidth)) statsRow.ColumnDefinitions[2].Width = zeroWidth;
        }
        else if (TryGetCustomGoal(now, out string goalName, out DateTime targetDate, out _))
        {
            TimeSpan? left = null;
            string status = "";
            captionText = $"距离{goalName}还有";
            if (now.Date > targetDate.Date) { captionText = goalName; status = "已达成"; }
            else if (now.Date == targetDate.Date) { captionText = goalName; status = "就是今天"; }
            else
            {
                TimeSpan remain = targetDate.Date - now;
                if (remain.TotalHours >= 24) status = string.Format(CultureInfo.InvariantCulture, "{0}天 {1:00}时", (int)remain.TotalDays, remain.Hours);
                else left = remain;
            }
            if (now < reminderUntil && reminderDue != 0)
                captionText = reminderDue == 3 ? "起身走走，喝口水吧"
                    : reminderDue == 1 ? "歇一歇，喝口水吧" : "活动一下，放松身心";
            captionStream.Show(captionText, animate: true, prepareLayout: FitCaptionToColumn);
            bool showStatus = !left.HasValue;
            if (countdownIsStatus != showStatus)
            {
                countdownIsStatus = showStatus;
                countdown.FontFamily = AppTypography.Ui;
                ApplyCountdownWeight();
                FitCountdownToColumn();
            }
            if (left.HasValue) countdownStream.Show(string.Format(CultureInfo.InvariantCulture, "{0:00} : {1:00} : {2:00}", (int)left.Value.TotalHours, left.Value.Minutes, left.Value.Seconds), animate: false);
            else countdownStream.Show(status, animate: true, prepareLayout: FitCountdownToColumn);
            statTitles[0].Text = "目标日期";
            rest.Text = targetDate.ToString("M/d", CultureInfo.InvariantCulture);
            ToolTipService.SetToolTip(rest, $"{goalName}：{targetDate:yyyy-MM-dd}");
            UpdateRestTypography();
            statTitles[1].Text = "目标星期";
            pay.Text = "周" + "日一二三四五六"[(int)targetDate.DayOfWeek];
            salaryArea.Visibility = Visibility.Collapsed;
            var goalZeroWidth = new GridLength(0);
            if (!statsRow.ColumnDefinitions[2].Width.Equals(goalZeroWidth)) statsRow.ColumnDefinitions[2].Width = goalZeroWidth;
        }
        else
        {
            TimeSpan? left = null;
            int days = Logic.UntilRest(now, settings);
            bool restStarted = Logic.RestStarted(now, settings, days);
            string status = "";
            if (!work) { captionText = "今天休息，好好放松"; status = "休息中"; }
            else if (now.TimeOfDay < start) { captionText = "距离上班还有"; left = start - now.TimeOfDay; }
            else if (now.TimeOfDay < end) { captionText = "距离下班还有"; left = end - now.TimeOfDay; }
            else if (restStarted) { captionText = "已经放假啦"; status = "好好休息"; }
            else { captionText = "今天辛苦了，自由时间到"; status = "已下班"; }
            if (now < reminderUntil && reminderDue != 0)
                captionText = reminderDue == 3 ? "起身走走，喝口水吧"
                    : reminderDue == 1 ? "歇一歇，喝口水吧" : "活动一下，放松身心";
            captionStream.Show(captionText, animate: true, prepareLayout: FitCaptionToColumn);
            bool showStatus = !left.HasValue;
            if (countdownIsStatus != showStatus)
            {
                countdownIsStatus = showStatus;
                countdown.FontFamily = AppTypography.Ui;
                ApplyCountdownWeight();
                FitCountdownToColumn();
            }
            if (left.HasValue) countdownStream.Show(string.Format(CultureInfo.InvariantCulture, "{0:00} : {1:00} : {2:00}", (int)left.Value.TotalHours, left.Value.Minutes, left.Value.Seconds), animate: false);
            else countdownStream.Show(status, animate: true, prepareLayout: FitCountdownToColumn);
            statTitles[0].Text = restStarted ? "下次上班" : "距休息";
            if (restStarted)
            {
                var next = Logic.NextWorkStart(now, settings);
                rest.Text = !next.HasValue ? "未设置" : (next.Value.Date - now.Date).Days < 7
                    ? "周" + "日一二三四五六"[(int)next.Value.DayOfWeek] : next.Value.ToString("M/d", CultureInfo.InvariantCulture);
                ToolTipService.SetToolTip(rest, next.HasValue ? "下次上班：" + next.Value.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture) : "尚未设置可用的上班日期");
            }
            else
            {
                int displayDays = days > 1 && work && now.TimeOfDay >= end ? days - 1 : days;
                rest.Text = days < 0 ? "未设置" : displayDays + "天";
                ToolTipService.SetToolTip(rest, Logic.RestDescription(now, settings, days));
            }
            UpdateRestTypography();
            statTitles[1].Text = "距发薪";
            pay.Text = Logic.UntilPay(now, settings.PayDay) + "天";
            if (!layoutTransitionActive)
            {
                salaryArea.Visibility = settings.ShowSalaryLayout ? Visibility.Visible : Visibility.Collapsed;
                var salaryColumnWidth = settings.ShowSalaryLayout ? new GridLength(1.32, GridUnitType.Star) : new GridLength(0);
                if (!statsRow.ColumnDefinitions[2].Width.Equals(salaryColumnWidth)) statsRow.ColumnDefinitions[2].Width = salaryColumnWidth;
            }
            else salaryArea.Visibility = Visibility.Visible;
        }
        UpdateStatsPager();
        earned.Text = settings.HideAmount ? "***元" : Logic.Earned(now, settings).ToString("F2", CultureInfo.InvariantCulture) + "元";
        earningsVisibilityIcon.Glyph = settings.HideAmount ? "\uED1A" : "\uE890";
        string eyeAction = settings.HideAmount ? "显示金额（需验证密码）" : "隐藏金额";
        ToolTipService.SetToolTip(earningsEye, eyeAction);
        Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(earningsEye, eyeAction);
        UpdateSalaryLayout();
        FitCaptionToColumn();
        settingsWindow?.RefreshSalaryLayoutButton();
        int due = reminders.Tick(now, elapsed.Elapsed, settings);
        if (due != 0) QueueReminders(due);
        UpdateNap(now);
        if (!smoke && holidayDay != now.Date)
        {
            holidayDay = now.Date;
            // A manual make-up day only applies to its own date; drop it once
            // that date has passed, even when the app stays open overnight.
            string todayKey = now.Date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (settings.DateAdjustments != null &&
                settings.DateAdjustments.RemoveAll(a => a == null || string.CompareOrdinal(a.Date, todayKey) < 0) > 0)
            {
                if (settingsBuild == null) settingsWindow?.PruneExpiredAdjustments();
                Save();
            }
            if (settings.UseChinaHolidays)
            {
                // Advance to next year automatically once all current-year holidays have passed.
                int baseYear = calendar.EffectiveYear(now);
                _ = calendar.RefreshAsync(baseYear, false);
                _ = calendar.RefreshAsync(baseYear + 1, false);
            }
        }
    }

    System.Collections.Generic.List<WishEntry> ValidWishes()
    {
        var wishes = new System.Collections.Generic.List<WishEntry>();
        var source = previewWishes.HasValue ? previewWishes.Value.Wishes : settings.Wishes;
        if (source != null)
            foreach (var wish in source)
                if (wish != null && !string.IsNullOrWhiteSpace(wish.Name) && wish.Target > 0 && wish.Saved >= 0)
                    wishes.Add(wish);
        return wishes;
    }

    void UpdateWishCompletion(System.Collections.Generic.List<WishEntry> wishes, decimal[] progress)
    {
        var completed = new System.Collections.Generic.HashSet<string>();
        for (int i = 0; i < wishes.Count && i < progress.Length; i++)
        {
            var wish = wishes[i];
            decimal target = Math.Max(0, wish.Target);
            if (target <= 0 || progress[i] < target - .005m) continue;
            string key = wish.Name + "|" + wish.Target.ToString(CultureInfo.InvariantCulture);
            completed.Add(key);
            if (wishCompletionPrimed && settings.WishEnabled && !EffectiveStealthMode && !completedWishKeys.Contains(key))
                CelebrateWishCompleted(wish.Name);
        }
        completedWishKeys.Clear();
        foreach (var key in completed) completedWishKeys.Add(key);
        wishCompletionPrimed = true;
    }







}

static class InputCursors
{
    internal static readonly InputCursor Hand = InputSystemCursor.Create(InputSystemCursorShape.Hand);
}

sealed class HandCursorGrid : Grid
{
    internal HandCursorGrid() => ProtectedCursor = InputCursors.Hand;
}

sealed class InteractiveCursorGrid : Grid
{
    internal bool Interactive { set => ProtectedCursor = value ? InputCursors.Hand : null; }
}
