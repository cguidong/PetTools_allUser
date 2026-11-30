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
    bool startupRevealStarted, startupMaskActive = true;
    Microsoft.UI.Composition.CompositionRoundedRectangleGeometry? surfaceGeometry;
    readonly Border card = new Border { CornerRadius = new CornerRadius(36), Margin = new Thickness(0) };
    readonly Border backdropCard = new Border();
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
    (bool Enabled, string Name, string Date, string StartDate)? previewCustomGoal;
    (bool Enabled, string Allocation, System.Collections.Generic.List<WishEntry> Wishes)? previewWishes;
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
    DispatcherQueueTimer? smokeTimer;
    bool previewFrozen, countdownIsStatus;
    readonly ReminderSchedule reminders = new ReminderSchedule();
    readonly Stopwatch elapsed = Stopwatch.StartNew();
    readonly SolidColorBrush statsBackground = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
    readonly SolidColorBrush transparentStatsBrush = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
    readonly SolidColorBrush glassFallback = new SolidColorBrush(Windows.UI.Color.FromArgb(0, 0, 0, 0));
    readonly SolidColorBrush headingForeground = new SolidColorBrush(Colors.White);
    readonly SolidColorBrush statsForeground = new SolidColorBrush(Colors.White);
    readonly LiquidGlassWinUI.LiquidGlassBrush statsGlass = new LiquidGlassWinUI.LiquidGlassBrush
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
    bool settingsOpenRequested, settingsShown, settingsBuildFailed;
    Window? reminderPopup;
    Action<int>? refreshReminderPopup;
    Mutex? instance;
    EventWaitHandle? activation;
    RegisteredWaitHandle? activationWait;
    EventWaitHandle? installerExit;
    RegisteredWaitHandle? installerExitWait;
    DateTime revealedUntil = DateTime.MaxValue, reminderUntil;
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
            catch (Exception ex) when (ex is InvalidOperationException || ex is FormatException || ex is IOException || ex is UnauthorizedAccessException || ex is OverflowException)
            {
                try { File.Copy(config, config + ".invalid-" + DateTime.Now.ToString("yyyyMMddHHmmssfff", CultureInfo.InvariantCulture)); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
                wishAnchorRepaired = false;
                settings = new Settings();
                Debug.WriteLine("设置文件无法读取，已使用默认设置；隐私数据库保持独立。");
            }
        }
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
        desktopSource = new DesktopGlassSource(this, surface, backdropCard);
        desktopSource.FrameUpdated = UpdateAppearance;
        glass.InteractionChanged = desktopSource.WakeRendering;
        desktopSource.NeedsAnimation = () => glass.IsAnimating || textAppearanceClock.IsRunning ||
            statsAppearanceClock.IsRunning || glassAppearanceClock.IsRunning;
        desktopSource.MetricsUpdated = UpdateAppearance;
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
                if (!(isDragging && dragUsesMouse && (GetAsyncKeyState(VK_LBUTTON) & 0x8000) != 0))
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

        timer = DispatcherQueue.CreateTimer();
        timer.Interval = TimeSpan.FromMilliseconds(100);
        timer.Tick += (s, e) =>
        {
            if (!isDragging)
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
            // Freeze text/appearance churn while the HWND is being dragged; the
            // next tick after release catches up. This keeps fast drags smooth.
            if (!isDragging)
            {
                Refresh();
                UpdateAppearance();
                CheckKoi3DMidnightHunger();
            }
            if (!windowSleepPaused && !isDragging && elapsed.ElapsedMilliseconds >= nextAmbientEffectAt)
            {
                nextAmbientEffectAt = elapsed.ElapsedMilliseconds + Random.Shared.Next(2500, 4501);
                ShowAmbientShopEffect();
            }
            KeepCoinCursor();
            if (coinScoreHasEvent) coinScoreBadge.Visibility = elapsed.ElapsedMilliseconds - coinScoreLastAt < 10000 ? Visibility.Visible : Visibility.Collapsed;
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
        if (smokeSettings)
        {
            var settingsTimer = DispatcherQueue.CreateTimer();
            settingsTimer.Interval = TimeSpan.FromMilliseconds(1200);
            settingsTimer.Tick += (_, __) => { settingsTimer.Stop(); OpenSettings(); };
            settingsTimer.Start();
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
            ScaleTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(420) }
        };
        captionStream.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(360) };
        countdownStream.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(420) };
        stats.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(360) };
        text.SizeChanged += (_, __) => text.CenterPoint = new System.Numerics.Vector3((float)(text.ActualWidth * 0.5), (float)(text.ActualHeight * 0.5), 0f);
        textLayer = text;
        text.TranslationTransition = new Vector3Transition { Duration = TimeSpan.FromMilliseconds(420) };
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

    void BuildCoinBank()
    {
        var jarImage = new Image
        {
            Width = 32, Height = 36, Stretch = Stretch.Uniform,
            Source = new BitmapImage(new Uri("ms-appx:///assets/coin-jar.png")),
            IsHitTestVisible = false
        };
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

        coinJarVisualHost = new Viewbox { Width = 19, Height = 21, Stretch = Stretch.Uniform, Child = jarHost, OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(360) } };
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
        coinBankBalance.OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(180) };
        coinBankBalance.Opacity = 0;
        coinBankButton.PointerEntered += (_, __) => { coinJarHovered = true; ShowCoinBankBalance(fromHover: true); };
        coinBankButton.PointerExited += (_, __) => { coinJarHovered = false; if (!coinJarClickPinned) HideCoinBankBalance(); };
        coinBankButton.AddHandler(UIElement.PointerPressedEvent, new PointerEventHandler(CoinJarPointerPressed), true);
        coinBankButton.AddHandler(UIElement.PointerMovedEvent, new PointerEventHandler(CoinJarPointerMoved), true);
        coinBankButton.AddHandler(UIElement.PointerReleasedEvent, new PointerEventHandler(CoinJarPointerReleased), true);
        coinBankButton.AddHandler(UIElement.PointerCaptureLostEvent, new PointerEventHandler(CoinJarPointerCaptureLost), true);
        coinBankButton.Click += (_, __) => { if (!coinJarMoved && !suppressCoinJarClick) ShowCoinBankBalance(fromHover: false); };
        surface.SizeChanged += (_, __) => ApplyCoinJarPosition();
        coinBankButton.Loaded += (_, __) =>
        {
            if (uiSettings.AnimationsEnabled) floatStory.Begin();
            else jarLift.Y = -1;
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

    ShadowTextHost WrapStatShadow(TextBlock text, bool isValue)
    {
        var host = new ShadowTextHost(text);
        statShadowHosts.Add((host, isValue));
        return host;
    }

    StackPanel Stat(string title, TextBlock value)
    {
        var panel = new StackPanel { Spacing = 5 };
        var heading = new TextBlock { Text = title, FontFamily = AppTypography.Ui, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, Foreground = statsForeground };
        statTitles.Add(heading); panel.Children.Add(WrapStatShadow(heading, isValue: false));
        value.FontSize = 20; value.FontFamily = AppTypography.Numeric; value.FontWeight = Microsoft.UI.Text.FontWeights.Medium; value.Foreground = statsForeground;
        panel.Children.Add(new Border { Child = WrapStatShadow(value, isValue: true) });
        return panel;
    }

    void UpdateStatsPager()
    {
        if (statsCorePages.Count == 0) return;
        var allWishes = ValidWishes();
        bool wishEnabledNow = previewWishes.HasValue ? previewWishes.Value.Enabled : settings.WishEnabled;
        string wishAllocNow = previewWishes.HasValue ? previewWishes.Value.Allocation : settings.WishAllocation;
        decimal wishPool = allWishes.Count == 0 ? 0 : Logic.WishPool(DateTime.Now, settings);
        var wishProgress = Logic.AllocateWishProgress(allWishes, wishAllocNow, wishPool);
        if (!previewWishes.HasValue) UpdateWishCompletion(allWishes, wishProgress);
        // Fully funded wishes leave the card; their target stays consumed so the
        // remaining pool is not reused. Settings keeps them as 已达成.
        var wishes = new System.Collections.Generic.List<WishEntry>();
        decimal visiblePool = wishPool;
        for (int i = 0; i < allWishes.Count; i++)
        {
            var wish = allWishes[i];
            if (wish.Target > 0 && wishProgress[i] >= wish.Target - .005m)
            {
                visiblePool -= Math.Min(wish.Target, wishProgress[i]);
                continue;
            }
            wishes.Add(wish);
        }
        if (visiblePool < 0) visiblePool = 0;
        bool inCustomGoal = TryGetCustomGoal(DateTime.Now, out _, out _, out _);
        statsWishCount = (wishEnabledNow && !EffectiveStealthMode && !inCustomGoal) ? Math.Min(wishes.Count, wishPagePanels.Count) : 0;
        bool wanted = statsWishCount > 0;
        bool busy = statsPageAnimating || statsDragging || statsDragSettling;
        if (wanted && !busy) UpdateWishPageValues(wishes, visiblePool);
        if (wanted != statsWishMode)
        {
            if (wanted) EnterWishPager();
            else ExitWishPager();
        }
        if (!wanted || busy) return;

        string signature = "";
        for (int i = 0; i < statsWishCount; i++) signature += wishes[i].Name + "|" + wishes[i].Target.ToString(CultureInfo.InvariantCulture) + ";";
        if (signature != statsWishSignature || statsPageItems.Count == 0)
        {
            statsWishSignature = signature;
            RewireStatsPages(reset: statsPageItems.Count == 0);
        }
    }

    void EnterWishPager()
    {
        statsWishMode = true;
        statsPages.Interactive = true;
        statsLayout.Interactive = true;
        StopStatsPageAnimation();
        statsRow.HorizontalAlignment = HorizontalAlignment.Stretch;
        statsRow.VerticalAlignment = VerticalAlignment.Stretch;
        salaryArea.Visibility = settings.ShowSalaryLayout ? Visibility.Visible : Visibility.Collapsed;
        statsRow.ColumnDefinitions[2].Width = (settings.ShowSalaryLayout && !EffectiveStealthMode) ? new GridLength(1.32, GridUnitType.Star) : new GridLength(0);
        statsPageIndex = 0;
        statsDots.Visibility = Visibility.Visible;
        RewireStatsPages(reset: true);
        SynchronizeStatsGeometry();
    }

    void ExitWishPager()
    {
        statsWishMode = false;
        statsPages.Interactive = false;
        statsLayout.Interactive = false;
        StopStatsPageAnimation();
        statsWishSignature = "";
        statsWishCount = 0;
        statsRow.Opacity = 1; statsRow.IsHitTestVisible = true;
        if (statsRow.RenderTransform is CompositeTransform transform)
        {
            transform.TranslateY = 0;
            transform.ScaleX = transform.ScaleY = 1;
        }
        foreach (var page in wishPagePanels) { page.Opacity = 0; page.IsHitTestVisible = false; }
        salaryArea.Visibility = settings.ShowSalaryLayout ? Visibility.Visible : Visibility.Collapsed;
        salaryArea.Opacity = 1;
        statsRow.ColumnDefinitions[2].Width = (settings.ShowSalaryLayout && !EffectiveStealthMode) ? new GridLength(1.32, GridUnitType.Star) : new GridLength(0);
        statsPageItems.Clear(); statsPageItems.Add(statsRow);
        statsAvailablePages = 1; statsPageIndex = 0;
        statsDots.Children.Clear(); statsDotShapes.Clear(); statsDots.Visibility = Visibility.Collapsed;
        SynchronizeStatsGeometry();
    }

    void UpdateWishPageValues(System.Collections.Generic.List<WishEntry> wishes, decimal pool)
    {
        string wishAllocNow = previewWishes.HasValue ? previewWishes.Value.Allocation : settings.WishAllocation;
        var progressByWish = Logic.AllocateWishProgress(wishes, wishAllocNow, pool);
        for (int i = 0; i < statsWishCount && i < wishes.Count; i++)
        {
            var wish = wishes[i];
            string fullName = string.IsNullOrWhiteSpace(wish.Name) ? "小心愿" : wish.Name.Trim();
            string displayName = fullName.Length > 5 ? fullName.Substring(0, 5) + "…" : fullName;
            if (wishPageNames[i].Text != displayName) wishPageNames[i].Text = displayName;
            decimal target = Math.Max(0, wish.Target);
            decimal progress = i < progressByWish.Length ? progressByWish[i] : 0;
            int percent = target > 0 ? (int)Math.Floor(progress / target * 100) : 0;
            decimal dailyWage = settings.WorkDays > 0 ? settings.Salary / settings.WorkDays : 0;
            decimal remain = Math.Max(0, target - progress);
            string eta = dailyWage > 0 && remain > 0 ? $"\n预计还需约 {Logic.RemainingWorkdays(remain, dailyWage):0} 个工作日" : "";
            string richTip = $"{fullName}\n已累计：¥{progress:N0} / ¥{target:N0}（{percent}%）{eta}";
            if (!Equals(ToolTipService.GetToolTip(wishPagePanels[i]), richTip)) ToolTipService.SetToolTip(wishPagePanels[i], richTip);
            string text = percent.ToString(CultureInfo.InvariantCulture) + "%";
            if (wishPagePercents[i].Text != text) wishPagePercents[i].Text = text;
            var fillWidth = new GridLength(percent, GridUnitType.Star);
            if (!wishBarFillColumns[i].Width.Equals(fillWidth)) wishBarFillColumns[i].Width = fillWidth;
            var restWidth = new GridLength(100 - percent, GridUnitType.Star);
            if (!wishBarRestColumns[i].Width.Equals(restWidth)) wishBarRestColumns[i].Width = restWidth;
        }
    }

    void RewireStatsPages(bool reset)
    {
        statsPageItems.Clear();
        statsPageItems.Add(statsRow);
        for (int i = 0; i < statsWishCount; i++) statsPageItems.Add(wishPagePanels[i]);
        statsAvailablePages = statsPageItems.Count;
        foreach (var page in wishPagePanels)
            if (!statsPageItems.Contains(page)) { page.Opacity = 0; page.IsHitTestVisible = false; }
        RebuildStatsDots(statsAvailablePages);
        if (reset || statsPageIndex >= statsAvailablePages) statsPageIndex = 0;
        ShowStatsPage(statsPageIndex, animate: false);
    }

    void RebuildStatsDots(int count)
    {
        statsDots.Children.Clear(); statsDotShapes.Clear();
        statsDotActiveIndex = -1;
        if (count <= 1) { statsDots.Visibility = Visibility.Collapsed; return; }
        statsDots.Visibility = Visibility.Visible;
        for (int i = 0; i < count; i++)
        {
            var dot = new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Fill = statsForeground, Opacity = .3, IsHitTestVisible = false,
                RenderTransformOrigin = new Point(.5, .5), RenderTransform = new CompositeTransform()
            };
            statsDotShapes.Add(dot); statsDots.Children.Add(dot);
        }
        ApplyDotTypography();
        UpdateStatsDotState();
    }

    void ApplyDotTypography()
    {
        int count = statsDotShapes.Count;
        if (count == 0) return;
        double scale = PhysicalScale, dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
        double Size(double logical) => Math.Round(logical * scale * dpi) / dpi;
        double size = count > 8 ? 3.4 : count > 5 ? 4.4 : 5.2;
        double gap = count > 8 ? 3.0 : 4.8;
        statsDots.Width = Size(8);
        statsDots.Spacing = Size(gap);
        statsDots.Margin = new Thickness(Size(4), 0, 0, 0);
        foreach (var dot in statsDotShapes) { dot.Width = dot.Height = Size(size); dot.HorizontalAlignment = HorizontalAlignment.Center; }
    }

    bool statsDotBreathingHintPlayed;

    bool TryPlayFirstStatsDotBreathingHint()
    {
        if (statsDotBreathingHintPlayed || statsAvailablePages <= 1 || statsDotShapes.Count == 0 || !uiSettings.AnimationsEnabled)
            return false;
        if (privacy.StatsDotBreathingHintShown)
        {
            statsDotBreathingHintPlayed = true;
            return false;
        }
        statsDotBreathingHintPlayed = true;
        MarkStatsHintInBackground();

        statsDotHoverStory?.Stop();
        var story = new Storyboard();
        var halfDur = new Duration(TimeSpan.FromMilliseconds(460));
        var ease = new SineEase { EasingMode = EasingMode.EaseInOut };
        for (int i = 0; i < statsDotShapes.Count; i++)
        {
            var dot = statsDotShapes[i];
            double baseOp = i == statsPageIndex ? 0.88 : 0.36;
            double peakOp = 1.0;
            var opAnim = new DoubleAnimation
            {
                From = baseOp, To = peakOp, Duration = halfDur,
                AutoReverse = true, RepeatBehavior = new RepeatBehavior(2),
                EasingFunction = ease
            };
            Storyboard.SetTarget(opAnim, dot);
            Storyboard.SetTargetProperty(opAnim, "Opacity");
            story.Children.Add(opAnim);
            if (dot.RenderTransform is CompositeTransform dt)
            {
                var sx = new DoubleAnimation
                {
                    From = 1.0, To = 1.42, Duration = halfDur,
                    AutoReverse = true, RepeatBehavior = new RepeatBehavior(2),
                    EasingFunction = ease
                };
                var sy = new DoubleAnimation
                {
                    From = 1.0, To = 1.42, Duration = halfDur,
                    AutoReverse = true, RepeatBehavior = new RepeatBehavior(2),
                    EasingFunction = ease
                };
                Storyboard.SetTarget(sx, dt); Storyboard.SetTargetProperty(sx, "ScaleX");
                Storyboard.SetTarget(sy, dt); Storyboard.SetTargetProperty(sy, "ScaleY");
                story.Children.Add(sx); story.Children.Add(sy);
            }
        }
        story.Completed += (_, __) =>
        {
            if (statsDotHoverStory == story)
            {
                story.Stop();
                statsDotHoverStory = null;
                UpdateStatsDotState();
            }
        };
        statsDotHoverStory = story;
        story.Begin();
        return true;
    }

    void UpdateStatsDotState()
    {
        statsDotHoverStory?.Stop();
        if (uiSettings.AnimationsEnabled && statsDotShapes.Count > 0)
        {
            var story = new Storyboard();
            var dur = new Duration(TimeSpan.FromMilliseconds(160));
            var ease = new CubicEase { EasingMode = EasingMode.EaseOut };
            for (int i = 0; i < statsDotShapes.Count; i++)
            {
                var dot = statsDotShapes[i];
                double targetOpacity = i == statsPageIndex ? 1.0 : (statsHovered ? .76 : .34);
                var opAnim = new DoubleAnimation { To = targetOpacity, Duration = dur, EasingFunction = ease };
                Storyboard.SetTarget(opAnim, dot); Storyboard.SetTargetProperty(opAnim, "Opacity");
                story.Children.Add(opAnim);
                if (dot.RenderTransform is CompositeTransform dt && i != statsPageIndex)
                {
                    double targetScale = statsHovered ? 1.24 : 1.0;
                    var sx = new DoubleAnimation { To = targetScale, Duration = dur, EasingFunction = ease };
                    var sy = new DoubleAnimation { To = targetScale, Duration = dur, EasingFunction = ease };
                    Storyboard.SetTarget(sx, dt); Storyboard.SetTargetProperty(sx, "ScaleX");
                    Storyboard.SetTarget(sy, dt); Storyboard.SetTargetProperty(sy, "ScaleY");
                    story.Children.Add(sx); story.Children.Add(sy);
                }
            }
            statsDotHoverStory = story;
            story.Begin();
        }
        else
        {
            for (int i = 0; i < statsDotShapes.Count; i++)
            {
                statsDotShapes[i].Opacity = i == statsPageIndex ? (statsHovered ? 1.0 : .95) : (statsHovered ? .55 : .3);
                if (statsDotShapes[i].RenderTransform is CompositeTransform dt && i != statsPageIndex)
                    dt.ScaleX = dt.ScaleY = statsHovered ? 1.15 : 1.0;
            }
        }
        if (statsDotActiveIndex != statsPageIndex)
        {
            statsDotActiveIndex = statsPageIndex;
            PopStatsDot(statsPageIndex);
        }
    }

    void PopStatsDot(int index)
    {
        if (index < 0 || index >= statsDotShapes.Count) return;
        if (statsDotShapes[index].RenderTransform is not CompositeTransform transform) return;
        transform.ScaleX = transform.ScaleY = 1;
        if (!uiSettings.AnimationsEnabled) return;
        var story = new Storyboard();
        AddDotPop(story, transform, "ScaleX");
        AddDotPop(story, transform, "ScaleY");
        statsDotStory?.Stop();
        statsDotStory = story;
        story.Begin();
    }

    static void AddDotPop(Storyboard story, CompositeTransform target, string property)
    {
        var animation = new DoubleAnimationUsingKeyFrames();
        animation.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.Zero), Value = 1 });
        animation.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(90)), Value = 1.25, EasingFunction = new SineEase { EasingMode = EasingMode.EaseOut } });
        animation.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(320)), Value = 1, EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut } });
        Storyboard.SetTarget(animation, target);
        Storyboard.SetTargetProperty(animation, property);
        story.Children.Add(animation);
    }

    static CompositeTransform PagerTransform(FrameworkElement page)
    {
        if (page.RenderTransform is CompositeTransform transform) return transform;
        transform = new CompositeTransform();
        page.RenderTransform = transform;
        page.RenderTransformOrigin = new Point(.5, .5);
        return transform;
    }

    void StopStatsPageAnimation()
    {
        statsPageStory?.Stop(); statsPageStory = null;
        statsPageAnimating = false; statsPageQueued = -1; statsPageQueuedDirection = 0; statsPagePending = -1;
    }

    double StatsPagePitch => Math.Max(20, statsPages.ActualHeight) + 8 * PhysicalScale;

    void UpdateStatsPageClip()
    {
        statsPageClip.Rect = new Rect(0, 0, Math.Max(0, statsPages.ActualWidth), Math.Max(0, statsPages.ActualHeight));
    }

    void ResetStatsPageVisual(FrameworkElement page)
    {
        var transform = PagerTransform(page);
        transform.TranslateY = 0; transform.ScaleX = transform.ScaleY = 1;
        page.Opacity = 0; page.IsHitTestVisible = false;
    }

    void NormalizeStatsPages()
    {
        foreach (var page in statsPageItems) ResetStatsPageVisual(page);
        if (statsPageIndex >= 0 && statsPageIndex < statsPageItems.Count)
        {
            var current = statsPageItems[statsPageIndex];
            current.Opacity = 1; current.IsHitTestVisible = true;
        }
    }

    void BeginStatsDrag()
    {
        StopStatsPageAnimation();
        statsDragStory?.Stop(); statsDragStory = null;
        statsDragSettling = false;
        statsDragCurrent = statsPageIndex;
        statsDragAdjacent = -1; statsDragDirection = 0; statsDragOffset = 0; statsDragMoved = false;
        UpdateStatsPageClip();
        NormalizeStatsPages();
        var current = statsPageItems[statsDragCurrent];
        current.Opacity = 1; current.IsHitTestVisible = false;
    }

    void UpdateStatsDrag(double y)
    {
        int count = statsAvailablePages;
        if (count <= 1) return;
        double pitch = StatsPagePitch;
        double dy = Math.Clamp(y - statsDragStartY, -pitch, pitch);
        statsDragOffset = dy;
        if (Math.Abs(dy) > 4) statsDragMoved = true;
        int direction = dy < 0 ? -1 : dy > 0 ? 1 : 0;
        if (direction != statsDragDirection)
        {
            if (statsDragAdjacent >= 0 && statsDragAdjacent < statsPageItems.Count)
                ResetStatsPageVisual(statsPageItems[statsDragAdjacent]);
            statsDragDirection = direction;
            statsDragAdjacent = direction == 0 ? -1 : (statsDragCurrent + (direction < 0 ? 1 : -1) + count) % count;
            if (statsDragAdjacent >= 0)
            {
                var adjacentPage = statsPageItems[statsDragAdjacent];
                adjacentPage.Opacity = 1; adjacentPage.IsHitTestVisible = false;
            }
        }
        var current = statsPageItems[statsDragCurrent];
        var currentTransform = PagerTransform(current);
        currentTransform.TranslateY = dy; currentTransform.ScaleX = currentTransform.ScaleY = 1;
        current.Opacity = 1; current.IsHitTestVisible = false;
        if (statsDragAdjacent >= 0)
        {
            var adjacentPage = statsPageItems[statsDragAdjacent];
            var adjacentTransform = PagerTransform(adjacentPage);
            adjacentTransform.TranslateY = dy - direction * pitch;
            adjacentTransform.ScaleX = adjacentTransform.ScaleY = 1;
            adjacentPage.Opacity = 1; adjacentPage.IsHitTestVisible = false;
        }
    }

    void EndStatsDragRelease(Pointer? pointer, bool allowClick, int clickDirection = 0)
    {
        if (!statsDragging) return;
        statsDragging = false;
        if (pointer != null) card.ReleasePointerCapture(pointer);
        if (statsAvailablePages <= 1) { NormalizeStatsPages(); return; }
        if (!statsDragMoved)
        {
            NormalizeStatsPages();
            if (allowClick) ShowStatsPage(statsPageIndex + (clickDirection == 0 ? 1 : clickDirection), true);
            return;
        }
        double pitch = StatsPagePitch;
        bool commit = statsDragAdjacent >= 0 && Math.Abs(statsDragOffset) >= pitch * .3;
        int target = commit ? statsDragAdjacent : statsDragCurrent;
        var current = statsPageItems[statsDragCurrent];
        var currentTransform = PagerTransform(current);
        var adjacent = statsDragAdjacent >= 0 ? statsPageItems[statsDragAdjacent] : null;
        var adjacentTransform = adjacent != null ? PagerTransform(adjacent) : null;
        double currentTarget = commit ? (statsDragDirection < 0 ? -pitch : pitch) : 0;
        double adjacentTarget = commit ? 0 : (statsDragDirection < 0 ? pitch : -pitch);
        var story = new Storyboard();
        var ease = new QuinticEase { EasingMode = EasingMode.EaseOut };
        var currentAnimation = new DoubleAnimation { From = currentTransform.TranslateY, To = currentTarget, Duration = new Duration(TimeSpan.FromMilliseconds(commit ? 340 : 240)), EasingFunction = ease };
        Storyboard.SetTarget(currentAnimation, currentTransform); Storyboard.SetTargetProperty(currentAnimation, "TranslateY"); story.Children.Add(currentAnimation);
        if (adjacentTransform != null)
        {
            var adjacentAnimation = new DoubleAnimation { From = adjacentTransform.TranslateY, To = adjacentTarget, Duration = new Duration(TimeSpan.FromMilliseconds(commit ? 340 : 240)), EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseOut } };
            Storyboard.SetTarget(adjacentAnimation, adjacentTransform); Storyboard.SetTargetProperty(adjacentAnimation, "TranslateY"); story.Children.Add(adjacentAnimation);
        }
        statsDragStory = story; statsDragSettling = true;
        story.Completed += (_, __) =>
        {
            statsDragStory = null; statsDragSettling = false;
            foreach (var page in statsPageItems) ResetStatsPageVisual(page);
            var visible = statsPageItems[commit ? target : statsDragCurrent];
            visible.Opacity = 1; visible.IsHitTestVisible = true;
            if (commit) { statsPageIndex = target; UpdateStatsDotState(); }
            statsDragDirection = 0; statsDragAdjacent = -1; statsDragOffset = 0; statsDragMoved = false;
        };
        story.Begin();
    }

    void ShowStatsPage(int index, bool animate, int direction = 0)
    {
        if (statsDragging || statsDragSettling) return;
        int count = statsAvailablePages;
        if (count <= 0) return;
        index = ((index % count) + count) % count;
        statsDragStory?.Stop(); statsDragStory = null;
        UpdateStatsPageClip();
        if (!animate || !uiSettings.AnimationsEnabled)
        {
            StopStatsPageAnimation();
            for (int i = 0; i < count; i++)
            {
                var page = statsPageItems[i];
                var transform = PagerTransform(page);
                page.Opacity = i == index ? 1 : 0;
                page.IsHitTestVisible = i == index;
                transform.TranslateY = 0; transform.ScaleX = transform.ScaleY = 1;
            }
            statsPageIndex = index; UpdateStatsDotState(); return;
        }
        if (statsPageAnimating) { statsPageQueued = index; statsPageQueuedDirection = direction; return; }
        if (index == statsPageIndex) { UpdateStatsDotState(); return; }
        var outgoing = statsPageItems[statsPageIndex];
        var incoming = statsPageItems[index];
        int step = direction != 0 ? Math.Sign(direction) : index > statsPageIndex ? 1 : -1;
        if (direction == 0)
        {
            if (index == 0 && statsPageIndex != 0) step = -1;
            else if (statsPageIndex == 0 && index == count - 1) step = -1;
        }
        GlassProfile.Event($"stats-page {statsPageIndex}->{index} step={step} count={count} direction={direction}");
        double pitch = StatsPagePitch;
        for (int i = 0; i < count; i++)
        {
            var page = statsPageItems[i];
            if (page == outgoing || page == incoming) continue;
            ResetStatsPageVisual(page);
        }
        var outTransform = PagerTransform(outgoing);
        var inTransform = PagerTransform(incoming);
        outTransform.TranslateY = 0; outTransform.ScaleX = outTransform.ScaleY = 1;
        inTransform.TranslateY = step > 0 ? pitch : -pitch; inTransform.ScaleX = inTransform.ScaleY = 1;
        outgoing.Opacity = 1; outgoing.IsHitTestVisible = false;
        incoming.Opacity = 1; incoming.IsHitTestVisible = false;
        var story = new Storyboard();
        var slideOut = new DoubleAnimation { From = 0, To = step > 0 ? -pitch : pitch, Duration = new Duration(TimeSpan.FromMilliseconds(380)), EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseInOut } };
        Storyboard.SetTarget(slideOut, outTransform); Storyboard.SetTargetProperty(slideOut, "TranslateY"); story.Children.Add(slideOut);
        var slideIn = new DoubleAnimation { From = step > 0 ? pitch : -pitch, To = 0, Duration = new Duration(TimeSpan.FromMilliseconds(380)), EasingFunction = new QuinticEase { EasingMode = EasingMode.EaseInOut } };
        Storyboard.SetTarget(slideIn, inTransform); Storyboard.SetTargetProperty(slideIn, "TranslateY"); story.Children.Add(slideIn);
        statsPageStory = story; statsPageAnimating = true; statsPagePending = index;
        story.Completed += (_, __) =>
        {
            outgoing.Opacity = 0; outTransform.TranslateY = 0;
            incoming.Opacity = 1; inTransform.TranslateY = 0; incoming.IsHitTestVisible = true;
            statsPageIndex = index; statsPageAnimating = false; statsPageStory = null; statsPagePending = -1;
            UpdateStatsDotState();
            int queued = statsPageQueued, queuedDirection = statsPageQueuedDirection;
            statsPageQueued = -1; statsPageQueuedDirection = 0;
            if (queued >= 0 && queued != statsPageIndex) ShowStatsPage(queued, animate: true, direction: queuedDirection);
        };
        story.Begin();
    }

    void OnStatsPointerWheelChanged(object sender, PointerRoutedEventArgs e)
    {
        if (disposed || exiting || !statsWishMode) return;
        if (statsDragging || statsDragSettling) { e.Handled = true; return; }
        int delta = e.GetCurrentPoint(stats).Properties.MouseWheelDelta;
        if (delta == 0) return;
        int current = statsPageAnimating && statsPagePending >= 0 ? statsPagePending : statsPageIndex;
        int direction = delta < 0 ? 1 : -1;
        ShowStatsPage(current + direction, animate: true, direction);
        e.Handled = true;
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

    void UpdateRestTypography()
    {
        bool unset = rest.Text == "未设置";
        bool compact = unset || rest.Text == "休息日" || rest.Text == "未开始" || rest.Text.Contains('h') || rest.Text.Contains('/') || (UseCompactPetlessCard && settings.ShowSalaryLayout && !EffectiveStealthMode);
        double logicalSize = compact ? 18 : 20;
        double dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96d;
        double statFont = Math.Round(logicalSize * PhysicalScale * dpi) / dpi;
        bool dark = surface.RequestedTheme == ElementTheme.Dark;
        rest.FontSize = statFont;
        pay.FontSize = statFont;
        earned.FontSize = statFont;
        UiTypography.SetWeight(rest, unset ? Microsoft.UI.Text.FontWeights.Normal : Microsoft.UI.Text.FontWeights.SemiBold, dark);
        UiTypography.SetWeight(pay, Microsoft.UI.Text.FontWeights.SemiBold, dark);
        UiTypography.SetWeight(earned, Microsoft.UI.Text.FontWeights.SemiBold, dark);
    }
    static string NormalizePet(string id) =>
        id == "cat" || id == "samoyed" || id == "corgi" || id == "red-panda" ? "cow-cat" :
        id == "none" || id == "cow-cat" || id == "panda" || id == "polar-bear" ? id : "polar-bear";

    static bool IsRichPet(string id) => id == "polar-bear";
    CancellationTokenSource petAnimationLoads = new();

    void LoadPet()
    {
        if (disposed || exiting) return;
        petAnimationLoads.Cancel();
        petAnimationLoads.Dispose();
        petAnimationLoads = new CancellationTokenSource();
        int revision = ++petAnimationRevision;
        CancelSlack(false); slackAnimation?.Dispose(); slackAnimation = null; slackLoading = false; slackMouseBlocked = false;
        ScheduleSlack();
        reminderAnimationRevision++;
        napActive = false; napPending = false; napRevision++;
        napEndAt = DateTime.MinValue;
        napAnimation?.Dispose(); napAnimation = null;
        startWorkRevision++; startWorkActive = false;
        startWorkAnimation?.Dispose(); startWorkAnimation = null;
        reminderPetActive = false;
        coinPetActive = false; coinPetRequestedAt = -10000;
        coinPetAnimation?.Dispose(); coinPetAnimation = null;
        reminderAnimation?.Dispose(); reminderAnimation = null;
        waterPetOverlay.Visibility = Visibility.Collapsed; waterPetOverlay.Source = null; pet.Opacity = 1;
        var previousPetAnimation = petAnimation; petAnimation = null;
        petHoverTimer?.Stop();
        string activePet = EffectivePetId;
        if (activePet == "none")
        {
            pet.Source = null;
            pet.Visibility = Visibility.Collapsed;
            previousPetAnimation?.Dispose();
            return;
        }
        pet.Visibility = Visibility.Visible;
        pet.Opacity = 1;
        bool polar = activePet == "polar-bear";
        pet.Source = new BitmapImage(new Uri("ms-appx:///assets/" + (polar ? "polar-bear-idle" : activePet) + ".png"));
        previousPetAnimation?.Dispose();
        _ = LoadPetAnimationAsync(revision, activePet);
        if (IsRichPet(activePet)) _ = LoadCoinPetAnimationAsync(revision, activePet);
    }

    async Task LoadPetAnimationAsync(int revision, string petId)
    {
        try
        {
            var animation = await PetAnimationPlayer.LoadAsync(pet, Path.Combine(AppContext.BaseDirectory, "assets", petId == "polar-bear" ? "polar-bear-idle.frames.br" : petId == "panda" ? "panda-doze.frames.br" : "tabby-office.frames.br"), petAnimationLoads.Token).ConfigureAwait(false);
            if (!DispatcherQueue.TryEnqueue(() =>
            {
                if (exiting || disposed || revision != petAnimationRevision || EffectivePetId != petId)
                { animation.Dispose(); return; }
                petAnimation = animation;
                animation.RestorePosterAfterHover = petId == "cow-cat";
                if (!reminderPetActive && !napActive) { animation.ShowPoster(); UpdatePetHoverMonitor(); }
                else if (!napActive && (petId == "panda" || petId == "cow-cat") && DateTime.Now < reminderUntil) animation.PlayOnce();
                if (IsRichPet(petId) && elapsed.ElapsedMilliseconds - coinPetRequestedAt < PetAnimationPlayer.TriggerQuietMilliseconds) PlayPolarCoinAction();
            })) animation.Dispose();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is OverflowException || ex is COMException)
        { Debug.WriteLine("宠物动画无法载入：" + ex.Message); GlassProfile.Event("pet-animation-error " + ex.GetType().Name); }
    }

    async Task LoadCoinPetAnimationAsync(int revision, string petId)
    {
        try
        {
            string file = "polar-bear-coins.frames.br";
            var animation = await PetAnimationPlayer.LoadAsync(pet, Path.Combine(AppContext.BaseDirectory, "assets", file), petAnimationLoads.Token).ConfigureAwait(false);
            if (!DispatcherQueue.TryEnqueue(() =>
            {
                if (exiting || disposed || revision != petAnimationRevision || EffectivePetId != petId)
                { animation.Dispose(); return; }
                coinPetAnimation = animation;
                GlassProfile.Event("pet-coin-animation-ready");
                if (elapsed.ElapsedMilliseconds - coinPetRequestedAt < PetAnimationPlayer.TriggerQuietMilliseconds) PlayPolarCoinAction();
            })) animation.Dispose();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is OverflowException || ex is COMException)
        { Debug.WriteLine("北极熊金币动画无法载入：" + ex.Message); GlassProfile.Event("pet-coin-animation-error " + ex.GetType().Name); }
    }

    void PlayPolarCoinAction()
    {
        CancelSlack(true);
        var source = napActive ? napAnimation : petAnimation;
        if (!IsRichPet(EffectivePetId) || reminderPetActive || startWorkActive || source == null || coinPetAnimation == null ||
            !uiSettings.AnimationsEnabled || disposed || exiting || !IsWindowVisible(hwnd)) return;
        if (coinPetActive) { coinPetAnimation.PulseTriggeredLoop(); return; }
        var from = source.CaptureFrame();
        var idle = napActive && napAnimation != null ? napAnimation.LastFrame() : petAnimation!.PosterFrame();
        source.Stop();
        coinPetActive = true;
        var action = coinPetAnimation;
        int revision = petAnimationRevision;
        action.StartTriggeredLoop(from, idle, () =>
        {
            if (disposed || exiting || revision != petAnimationRevision || coinPetAnimation != action) return;
            coinPetActive = false;
            if (napActive && napAnimation != null) napAnimation.ShowLastFrame();
            else { petAnimation?.ResetIdle(); UpdatePetHoverMonitor(); }
        });
    }

    void CancelPolarCoinAction(bool showIdle)
    {
        coinPetRequestedAt = -10000;
        coinPetAnimation?.Stop();
        if (!coinPetActive) return;
        coinPetActive = false;
        if (showIdle) petAnimation?.ResetIdle();
    }

    void UpdatePetHoverMonitor()
    {
        bool active = petAnimation != null && !reminderPetActive && !napActive && !napPending && !startWorkActive && !exiting && !disposed && !startupMaskActive && startupRevealStarted && IsWindowVisible(hwnd);
        if (!active) { petHoverTimer?.Stop(); CancelSlack(false); CancelPolarCoinAction(true); petAnimation?.Stop(); return; }
        if (petHoverTimer == null)
        {
            petHoverTimer = DispatcherQueue.CreateTimer();
            petHoverTimer.Interval = TimeSpan.FromMilliseconds(50);
            petHoverTimer.Tick += (_, __) => UpdatePetAnimationHover();
        }
        petHoverTimer.Start();
    }

    void UpdatePetAnimationHover()
    {
        if (petAnimation == null || reminderPetActive || napActive || napPending || startWorkActive || exiting || disposed) return;
        if (!IsWindowVisible(hwnd) || startupMaskActive) { UpdatePetHoverMonitor(); return; }
        if (coinPetActive) return;
        if (UpdateSlack()) return;
        bool inside = false, overPetPixels = false;
        if (uiSettings.AnimationsEnabled && !isDragging && TryGetHoverPoint(out Point point))
        {
            var inverse = pet.TransformToVisual(hostSurface).Inverse;
            if (inverse != null)
            {
                Point local = inverse.TransformPoint(point);
                overPetPixels = petAnimation.HitTest(local.X, local.Y);
                inside = overPetPixels && IsCursorOverWidget();
            }
        }
        petAnimation.SetHover(inside, overPetPixels);
    }

    void ScheduleSlack() => nextSlackAt = elapsed.ElapsedMilliseconds + Random.Shared.Next(60 * 60_000, 120 * 60_000 + 1);

    void CancelSlack(bool restoreIdle)
    {
        if (!slackActive) return;
        slackActive = false;
        slackAnimation?.Stop();
        ScheduleSlack();
        if (restoreIdle) petAnimation?.ResetIdle();
    }

    bool CanStartSlack()
    {
        if (!IsRichPet(EffectivePetId) || petAnimation == null || petAnimation.IsPlaying ||
            reminderPetActive || reminderDue != 0 || pendingReminders != 0 || napActive || napPending || startWorkActive ||
            coinPetActive || isDragging || !uiSettings.AnimationsEnabled || IsCursorOverWidget()) return false;
        try
        {
            DateTime now = DateTime.Now;
            var hours = Logic.WorkHours(now, settings);
            return Logic.WorkingDay(now, settings) && now.TimeOfDay >= hours.Start &&
                now.AddSeconds(12).Date == now.Date && now.AddSeconds(12).TimeOfDay < hours.End &&
                !Logic.IsWorkdayLunch(now, settings) && !Logic.IsWorkdayLunch(now.AddSeconds(12), settings);
        }
        catch (FormatException) { return false; }
    }

    bool UpdateSlack()
    {
        if (!IsRichPet(EffectivePetId) || (!slackActive && !slackMouseBlocked && elapsed.ElapsedMilliseconds < nextSlackAt)) return false;
        bool over = IsCursorOverWidget();
        if (slackMouseBlocked)
        {
            if (over) return true;
            slackMouseBlocked = false;
        }
        if (slackActive)
        {
            if (over)
            {
                CancelSlack(true);
                slackMouseBlocked = true;
            }
            else if (slackAnimation == null || !slackAnimation.IsPlaying) CancelSlack(true);
            return true;
        }
        if (elapsed.ElapsedMilliseconds < nextSlackAt || !CanStartSlack()) return false;
        if (slackAnimation == null)
        {
            if (!slackLoading) { slackLoading = true; _ = LoadSlackAsync(petAnimationRevision); }
            return false;
        }
        petAnimation!.Stop();
        slackActive = true;
        slackAnimation.PlayOnce();
        GlassProfile.Event("pet-slack-start");
        return true;
    }

    async Task LoadSlackAsync(int revision)
    {
        try
        {
            string slackPet = EffectivePetId;
            string slackFile = "polar-bear-slack.frames.br";
            var animation = await PetAnimationPlayer.LoadAsync(pet, Path.Combine(AppContext.BaseDirectory, "assets", slackFile), petAnimationLoads.Token).ConfigureAwait(false);
            if (!DispatcherQueue.TryEnqueue(() =>
            {
                if (exiting || disposed || revision != petAnimationRevision || EffectivePetId != slackPet)
                { animation.Dispose(); return; }
                slackLoading = false;
                slackAnimation = animation;
            })) animation.Dispose();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is OverflowException || ex is COMException)
        {
            Debug.WriteLine("北极熊摸鱼动画无法载入：" + ex.Message);
            DispatcherQueue.TryEnqueue(() => { if (!disposed && !exiting && revision == petAnimationRevision) { slackLoading = false; ScheduleSlack(); } });
        }
    }

    readonly Stopwatch layoutTransitionClock = new Stopwatch();
    bool layoutTransitionActive, layoutHostActive;
    long layoutLastFrameAt;
    int layoutFrameCount;
    int layoutClipLeft = int.MinValue, layoutClipWidth = -1;
    int layoutCurrentWidth, layoutCurrentX, layoutHostX, layoutHostWidth;
    int layoutInsetX, layoutInsetY, layoutInsetWidth, layoutInsetHeight;
    double layoutProgress, layoutStartProgress;
    int layoutStartWidth, layoutTargetWidth, layoutTargetHeight, layoutStartX, layoutTargetX;
    double shownWidgetWidth = 368;
    string? previewPetId { get => presentation.PreviewPetId; set => presentation.PreviewPetId = value; }
    string EffectivePetId => presentation.GetEffectivePetId(settings);
    bool PetHidden => presentation.IsPetHidden(settings);
    bool? previewStealthMode { get => presentation.PreviewStealthMode; set => presentation.PreviewStealthMode = value; }
    bool EffectiveStealthMode => presentation.GetEffectiveStealthMode(settings);
    bool petTransitionActive, petTransUseShift;
    int petTransStartX, petTransTargetX;
    double petTransStartW, petTransTargetW, petTransStartCol, petTransTargetCol, petTransStartOpacity, petTransTargetOpacity;
    readonly Stopwatch petTransClock = new Stopwatch();
    bool layoutWaitingBackdrop;
    bool stealthTransitionActive, stealthTransWaitingBackdrop;
    double stealthTransStartW, stealthTransTargetW;
    readonly Stopwatch stealthTransClock = new Stopwatch();
    bool? previewCompactCardWithoutPet { get => presentation.PreviewCompactCardWithoutPet; set => presentation.PreviewCompactCardWithoutPet = value; }
    bool? previewShowStatsCard { get => presentation.PreviewShowStatsCard; set => presentation.PreviewShowStatsCard = value; }
    bool EffectiveShowStatsCard => presentation.GetEffectiveShowStatsCard(settings);
    StackPanel? textLayer;
    FrameworkElement? idlePetHost;
    Border? countdownBreathHost;
    bool idleBreathRunning;
    bool cardPointerInside;
    DispatcherQueueTimer? pointerLeaveIdleTimer;
    DispatcherQueueTimer? minimalIdlePauseTimer;
    int? previewIdleTextOpacity => presentation.PreviewIdleTextOpacity;
    bool appearancePreviewWakeActive { get => presentation.AppearancePreviewWakeActive; set => presentation.AppearancePreviewWakeActive = value; }
    DispatcherTimer? appearancePreviewWakeTimer;

    bool EffectiveHideAllText => presentation.GetEffectiveHideAllText(settings);
    int EffectiveIdleTextOpacity => presentation.GetEffectiveIdleTextOpacity(settings);
    bool IsTextAlwaysHidden => presentation.IsTextAlwaysHidden(settings);
    bool IsTextAwake => presentation.IsTextAwake(settings, cardPointerInside);
    bool IsIdleSlimCountdown => presentation.IsIdleSlimCountdown(settings, cardPointerInside);

    void ApplyCountdownWeight(bool animate = true)
    {
        if (countdown == null || surface == null || countdownStream == null) return;
        bool dark = surface.RequestedTheme == ElementTheme.Dark;
        UiTypography.SetWeight(countdown, Microsoft.UI.Text.FontWeights.Medium, dark);
        bool slim = IsIdleSlimCountdown;
        var dur = TimeSpan.FromMilliseconds(animate && uiSettings.AnimationsEnabled && !disposed && !exiting ? 130 : 0);
        countdownStream.SetSlimMode(slim, dark, dur);
    }

    void SetCardPointerInside(bool inside, bool immediate = false)
    {
        if (disposed || exiting) return;
        if (inside)
        {
            pointerLeaveIdleTimer?.Stop();
            if (!cardPointerInside)
            {
                cardPointerInside = true;
                UpdateTextIdleOpacity();
            }
            return;
        }
        bool shouldDwell = !immediate && (settings.IdleTextDimEnabled || presentation.PreviewMinimalIdleActive == true) && uiSettings.AnimationsEnabled;
        if (!shouldDwell)
        {
            pointerLeaveIdleTimer?.Stop();
            if (cardPointerInside)
            {
                cardPointerInside = false;
                UpdateTextIdleOpacity();
            }
            return;
        }
        if (!cardPointerInside) return;
        if (pointerLeaveIdleTimer == null)
        {
            pointerLeaveIdleTimer = DispatcherQueue.CreateTimer();
            pointerLeaveIdleTimer.Interval = TimeSpan.FromMilliseconds(220);
            pointerLeaveIdleTimer.IsRepeating = false;
            pointerLeaveIdleTimer.Tick += (_, __) =>
            {
                pointerLeaveIdleTimer.Stop();
                if (disposed || exiting || !cardPointerInside) return;
                if (IsCursorOverWidget()) return;
                cardPointerInside = false;
                UpdateTextIdleOpacity();
            };
        }
        if (!pointerLeaveIdleTimer.IsRunning) pointerLeaveIdleTimer.Start();
    }

    void ApplyMinimalIdleWorkPause(bool pause)
    {
        if (disposed || exiting) return;
        bool pauseWork = windowSleepPaused || pause;
        PauseAmbientStoriesForDrag(pauseWork);
        if (!isDragging) SetPetAnimationsDragPaused(pauseWork);
        SyncMusicMonitorSleepState(pauseWork);
    }

    void TriggerAppearancePreviewWake(int durationMs = 2400)
    {
        if (disposed || exiting) return;
        appearancePreviewWakeActive = true;
        if (appearancePreviewWakeTimer == null)
        {
            appearancePreviewWakeTimer = new DispatcherTimer();
            appearancePreviewWakeTimer.Tick += (_, __) =>
            {
                appearancePreviewWakeTimer.Stop();
                if (!appearancePreviewWakeActive) return;
                appearancePreviewWakeActive = false;
                UpdateTextIdleOpacity();
            };
        }
        appearancePreviewWakeTimer.Stop();
        appearancePreviewWakeTimer.Interval = TimeSpan.FromMilliseconds(durationMs);
        appearancePreviewWakeTimer.Start();
        UpdateTextIdleOpacity();
    }

    void ClearAppearancePreviewWake()
    {
        appearancePreviewWakeTimer?.Stop();
        pointerLeaveIdleTimer?.Stop();
        minimalIdlePauseTimer?.Stop();
        appearancePreviewWakeActive = false;
    }

    void SetIdleBreathActive(bool active)
    {
        if (countdownBreathHost == null || idleBreathRunning == active) return;
        idleBreathRunning = active;
        try
        {
            var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(countdownBreathHost);
            if (!active)
            {
                visual.StopAnimation("Opacity");
                visual.Opacity = 1f;
                return;
            }
            var compositor = visual.Compositor;
            var ease = compositor.CreateCubicBezierEasingFunction(
                new System.Numerics.Vector2(0.45f, 0f),
                new System.Numerics.Vector2(0.55f, 1f));
            var anim = compositor.CreateScalarKeyFrameAnimation();
            anim.InsertKeyFrame(0f, 1f);
            anim.InsertKeyFrame(0.5f, 0.78f, ease);
            anim.InsertKeyFrame(1f, 1f, ease);
            anim.Duration = TimeSpan.FromMilliseconds(4500);
            anim.IterationBehavior = Microsoft.UI.Composition.AnimationIterationBehavior.Forever;
            visual.StartAnimation("Opacity", anim);
        }
        catch { idleBreathRunning = false; }
    }

    void UpdateTextIdleOpacity()
    {
        if (textLayer == null) return;
        UpdateMinimalIdlePresentation();
        bool alwaysHide = IsTextAlwaysHidden;
        textLayer.IsHitTestVisible = !alwaysHide;
        if (alwaysHide)
        {
            SetIdleBreathActive(false);
            if (!uiSettings.AnimationsEnabled)
            {
                if (countdownStream.OpacityTransition != null) countdownStream.OpacityTransition = null;
                if (captionStream.OpacityTransition != null) captionStream.OpacityTransition = null;
                if (stats.OpacityTransition != null) stats.OpacityTransition = null;
                if (textLayer.ScaleTransition != null) textLayer.ScaleTransition = null;
            }
            if (countdownStream.Opacity > 0.001) countdownStream.Opacity = 0;
            if (captionStream.Opacity > 0.001) captionStream.Opacity = 0;
            if (stats.Opacity > 0.001) stats.Opacity = 0;
            if (MathF.Abs(textLayer.Scale.X - 1.0f) > 0.001f)
                textLayer.Scale = new System.Numerics.Vector3(1f, 1f, 1f);
            if (EffectiveShowCoinJar)
            {
                if (coinJarVisualHost != null) coinJarVisualHost.Opacity = 0;
                coinBankButton.IsHitTestVisible = false;
                HideCoinBankBalance();
            }
            return;
        }
        int idlePct = EffectiveIdleTextOpacity;
        bool awake = IsTextAwake;
        // Asymmetric transitions: snappy wake (220-240ms) on hover, soft settle (360-460ms) into idle.
        bool animOn = uiSettings.AnimationsEnabled;
        var mainDur = TimeSpan.FromMilliseconds(awake ? 240 : 460);
        var subDur = TimeSpan.FromMilliseconds(awake ? 220 : 340);
        if (!animOn)
        {
            if (countdownStream.OpacityTransition != null) countdownStream.OpacityTransition = null;
            if (captionStream.OpacityTransition != null) captionStream.OpacityTransition = null;
            if (stats.OpacityTransition != null) stats.OpacityTransition = null;
            if (textLayer.ScaleTransition != null) textLayer.ScaleTransition = null;
        }
        else
        {
            if (countdownStream.OpacityTransition == null || countdownStream.OpacityTransition.Duration != mainDur)
                countdownStream.OpacityTransition = new ScalarTransition { Duration = mainDur };
            if (captionStream.OpacityTransition == null || captionStream.OpacityTransition.Duration != subDur)
                captionStream.OpacityTransition = new ScalarTransition { Duration = subDur };
            if (stats.OpacityTransition == null || stats.OpacityTransition.Duration != subDur)
                stats.OpacityTransition = new ScalarTransition { Duration = subDur };
            if (textLayer.ScaleTransition == null || textLayer.ScaleTransition.Duration != mainDur)
                textLayer.ScaleTransition = new Vector3Transition { Duration = mainDur };
        }
        double mainOp = awake ? 1.0 : idlePct / 100.0;
        double subOp = awake ? 1.0 : 0.0;
        if (Math.Abs(countdownStream.Opacity - mainOp) > 0.001) countdownStream.Opacity = mainOp;
        if (Math.Abs(captionStream.Opacity - subOp) > 0.001) captionStream.Opacity = subOp;
        if (Math.Abs(stats.Opacity - subOp) > 0.001) stats.Opacity = subOp;
        ApplyCountdownWeight();
        textLayer.CenterPoint = new System.Numerics.Vector3((float)(textLayer.ActualWidth * 0.5), (float)(textLayer.ActualHeight * 0.5), 0f);
        bool minimalIdle = presentation.IsMinimalIdle(settings, cardPointerInside);
        float targetScale = awake || minimalIdle ? 1.0f : 0.94f;
        if (MathF.Abs(textLayer.Scale.X - targetScale) > 0.001f)
            textLayer.Scale = new System.Numerics.Vector3(targetScale, targetScale, 1f);
        SetIdleBreathActive(!awake && !minimalIdle && idlePct > 0 && uiSettings.AnimationsEnabled);
        if (EffectiveShowCoinJar)
        {
            if (coinJarVisualHost != null)
            {
                if (!animOn)
                {
                    if (coinJarVisualHost.OpacityTransition != null) coinJarVisualHost.OpacityTransition = null;
                }
                else if (coinJarVisualHost.OpacityTransition == null || coinJarVisualHost.OpacityTransition.Duration != subDur)
                    coinJarVisualHost.OpacityTransition = new ScalarTransition { Duration = subDur };
                coinJarVisualHost.Opacity = awake ? 1 : 0;
            }
            coinBankButton.IsHitTestVisible = awake;
            if (!awake) HideCoinBankBalance();
        }
    }

    bool minimalIdleVisualActive;
    bool minimalIdleActive;

    void UpdateMinimalIdlePresentation()
    {
        if (textLayer == null) return;
        bool minimal = presentation.IsMinimalIdle(settings, cardPointerInside);
        if (minimal != minimalIdleVisualActive)
        {
            minimalIdleVisualActive = minimal;
            if (minimal)
            {
                // Let 3D Koi, pets & effects stay alive while fading out, then pause once fully invisible.
                if (uiSettings.AnimationsEnabled)
                {
                    if (minimalIdlePauseTimer == null)
                    {
                        minimalIdlePauseTimer = DispatcherQueue.CreateTimer();
                        minimalIdlePauseTimer.Interval = TimeSpan.FromMilliseconds(420);
                        minimalIdlePauseTimer.IsRepeating = false;
                        minimalIdlePauseTimer.Tick += (_, __) =>
                        {
                            minimalIdlePauseTimer.Stop();
                            if (!disposed && !exiting && minimalIdleVisualActive)
                            {
                                minimalIdleActive = true;
                                ApplyMinimalIdleWorkPause(true);
                            }
                        };
                    }
                    minimalIdlePauseTimer.Stop();
                    minimalIdlePauseTimer.Start();
                }
                else
                {
                    minimalIdlePauseTimer?.Stop();
                    minimalIdleActive = true;
                    ApplyMinimalIdleWorkPause(true);
                }
            }
            else
            {
                // Cancel pending pause and resume background stories on the next low-priority tick
                // so Frame 0 of the wake translation/fade never hitches.
                minimalIdlePauseTimer?.Stop();
                if (minimalIdleActive)
                {
                    DispatcherQueue.TryEnqueue(Microsoft.UI.Dispatching.DispatcherQueuePriority.Low, () =>
                    {
                        if (!disposed && !exiting && !minimalIdleVisualActive)
                        {
                            minimalIdleActive = false;
                            ApplyMinimalIdleWorkPause(false);
                        }
                    });
                }
            }
        }
        var translateDuration = TimeSpan.FromMilliseconds(uiSettings.AnimationsEnabled ? (minimal ? 460 : 240) : 0);
        var fadeDuration = TimeSpan.FromMilliseconds(uiSettings.AnimationsEnabled ? (minimal ? 360 : 240) : 0);
        void Fade(UIElement? element)
        {
            if (element == null) return;
            if (element.OpacityTransition == null || element.OpacityTransition.Duration != fadeDuration)
                element.OpacityTransition = new ScalarTransition { Duration = fadeDuration };
            element.Opacity = minimal ? 0 : 1;
        }
        Fade(idlePetHost);
        if (idlePetHost != null) idlePetHost.IsHitTestVisible = !minimal;
        Fade(idleEffectsHost);
        Fade(waterPetOverlay);

        // ActualOffset is the layout position, independent of an in-flight Translation.
        // This lets rapid pointer reversals and repeated refreshes keep the same target.
        var target = System.Numerics.Vector3.Zero;
        if (minimal && countdownBreathHost != null && card.ActualWidth > 0 && card.ActualHeight > 0)
        {
            float x = (float)(countdown.ActualWidth / 2);
            float y = (float)(countdown.ActualHeight / 2);
            FrameworkElement? node = countdown;
            while (node != null && node != card)
            {
                x += node.ActualOffset.X;
                y += node.ActualOffset.Y;
                node = VisualTreeHelper.GetParent(node) as FrameworkElement;
            }
            if (node == card)
                target = new System.Numerics.Vector3((float)(card.ActualWidth / 2) - x, (float)(card.ActualHeight / 2) - y, 0);
        }
        if (textLayer.TranslationTransition == null || textLayer.TranslationTransition.Duration != translateDuration)
            textLayer.TranslationTransition = new Vector3Transition { Duration = translateDuration };
        if (System.Numerics.Vector3.DistanceSquared(textLayer.Translation, target) > 0.001f)
            textLayer.Translation = target;
    }

    void PreviewIdleTextOpacity(int? opacity)
    {
        if (disposed || exiting) return;
        ClearAppearancePreviewWake();
        presentation.SetPreviewIdleTextOpacity(opacity);
        UpdateTextIdleOpacity();
    }

    void PreviewMinimalIdle(bool? active)
    {
        if (disposed || exiting) return;
        ClearAppearancePreviewWake();
        presentation.PreviewMinimalIdleActive = active;
        UpdateTextIdleOpacity();
    }

    void PreviewCustomGoal((bool Enabled, string Name, string Date, string StartDate)? preview)
    {
        if (disposed || exiting) return;
        previewCustomGoal = preview;
        UpdateStatsPager();
        Refresh();
    }

    void PreviewWishes((bool Enabled, string Allocation, System.Collections.Generic.List<WishEntry> Wishes)? preview)
    {
        if (disposed || exiting) return;
        previewWishes = preview;
        UpdateStatsPager();
        if (preview is { Enabled: true } && statsWishMode && statsPageIndex == 0 && statsAvailablePages > 1)
            ShowStatsPage(1, animate: true);
    }
    bool UseCompactPetlessCard => presentation.UseCompactPetlessCard(settings);
    double WidgetLogicalWidth => presentation.GetWidgetLogicalWidth(settings, shownWidgetWidth);
    double WidgetLogicalHeight => 190;

    bool? previewShowCoinJar { get => presentation.PreviewShowCoinJar; set => presentation.PreviewShowCoinJar = value; }
    bool EffectiveShowCoinJar => presentation.GetEffectiveShowCoinJar(settings);

    void PreviewShowCoinJar(bool? show)
    {
        if (disposed || exiting) return;
        previewShowCoinJar = show;
        if (show == true) TriggerAppearancePreviewWake();
        else if (!show.HasValue) ClearAppearancePreviewWake();
        UpdateCoinJarVisibility();
        UpdateTextIdleOpacity();
    }

    void UpdateCoinJarVisibility()
    {
        bool showJar = EffectiveShowCoinJar;
        coinBankButton.Visibility = showJar ? Visibility.Visible : Visibility.Collapsed;
        if (!showJar)
        {
            if (coinJarVisualHost != null) coinJarVisualHost.Opacity = 0;
            coinBankButton.IsHitTestVisible = false;
            HideCoinBankBalance(immediate: true);
            return;
        }
        bool jarVisible = IsTextAwake;
        if (coinJarVisualHost != null) coinJarVisualHost.Opacity = jarVisible ? 1 : 0;
        coinBankButton.IsHitTestVisible = jarVisible;
        if (!jarVisible) HideCoinBankBalance();
    }

    void ApplySettings(bool reloadPet = true)
    {
        settings.Calendar = calendar;
        settings.PetId = NormalizePet(settings.PetId);
        settings.IdleTextOpacity = Math.Clamp(settings.IdleTextOpacity, 0, 100);
        UpdateTextIdleOpacity();
        UpdateCoinJarVisibility();
        if (!settings.MouseClickThrough) hoverDragArmed = false;
        ApplyWidgetSize();
        ApplyMouseClickThrough();
        ApplyStealthHotkey();
        UpdateHoverDragMonitor();
        CloseReminderPopup();
        pendingReminders = reminderDue = 0;
        reminderUntil = DateTime.MinValue;
        walkTimer?.Stop();
        if (reloadPet) LoadPet();
        reminders.Reset(); Refresh();
    }

    void PreviewScale(double value)
    {
        if (disposed || exiting || !double.IsFinite(value)) return;
        double clamped = Math.Clamp(value, .5, 1.5);
        pendingScalePreview = clamped;
        long nowMs = elapsed.ElapsedMilliseconds;
        // 16ms leading + trailing coalescing throttle: instant response on first tick, max ~60Hz relayout on 165-200Hz sliders.
        if (nowMs - lastScalePreviewAppliedMs >= 16)
        {
            scalePreviewThrottleTimer?.Stop();
            ApplyPreviewScaleCore(clamped);
            return;
        }
        if (scalePreviewThrottleTimer == null)
        {
            scalePreviewThrottleTimer = DispatcherQueue.CreateTimer();
            scalePreviewThrottleTimer.Interval = TimeSpan.FromMilliseconds(16);
            scalePreviewThrottleTimer.Tick += (_, __) =>
            {
                scalePreviewThrottleTimer.Stop();
                if (disposed || exiting || !pendingScalePreview.HasValue) return;
                ApplyPreviewScaleCore(pendingScalePreview.Value);
            };
        }
        if (!scalePreviewThrottleTimer.IsRunning) scalePreviewThrottleTimer.Start();
    }

    void ApplyPreviewScaleCore(double value)
    {
        if (disposed || exiting) return;
        pendingScalePreview = null;
        lastScalePreviewAppliedMs = elapsed.ElapsedMilliseconds;
        long applyStarted = GlassProfile.Timestamp();
        if (layoutTransitionActive) CompleteLayoutTransition();
        StopPetTransition();
        StopStealthTransition();
        if (!scalePreviewHostActive) BeginScalePreviewHost();
        else if (scalePreviewSettled && desktopSource.TryGetRenderBounds(out int x, out int y, out int width, out int height))
        {
            scalePreviewSettled = false;
            desktopSource.BeginVisualDrag(x, y, width, height, renderImmediately: false);
        }
        previewScale = value;
        long stageStarted = GlassProfile.Timestamp();
        ApplyWidgetSize();
        double sizeMs = GlassProfile.Ms(stageStarted);
        stageStarted = GlassProfile.Timestamp();
        Refresh();
        if (GlassProfile.Enabled)
            GlassProfile.Event($"scale-apply total={GlassProfile.Ms(applyStarted):F2} size={sizeMs:F2} refresh={GlassProfile.Ms(stageStarted):F2} value={previewScale:F3}");
        // The settings page can remain open for hours after using the ruler.
        // Stop high-frequency capture after input settles, while retaining the host
        // until preview closes so the next jump cannot expose new native backing.
        if (scalePreviewSettleTimer == null)
        {
            scalePreviewSettleTimer = DispatcherQueue.CreateTimer();
            scalePreviewSettleTimer.Interval = TimeSpan.FromMilliseconds(250);
            scalePreviewSettleTimer.Tick += (_, __) =>
            {
                scalePreviewSettleTimer.Stop();
                if (disposed || exiting || !scalePreviewHostActive) return;
                desktopSource.EndVisualDrag(keepBounds: true);
                scalePreviewSettled = true;
                GlassProfile.Event("scale-preview-settled");
            };
        }
        scalePreviewSettleTimer.Stop(); scalePreviewSettleTimer.Start();
    }

    void StopPetTransition()
    {
        if (!petTransitionActive) return;
        petTransitionActive = false;
        petTransUseShift = false;
        petTransClock.Stop();
        CompositionTarget.Rendering -= AnimatePetTransition;
    }

    void AnimatePetTransition(object? sender, object args)
    {
        if (disposed || exiting || !petTransitionActive) { StopPetTransition(); return; }
        double scale = PhysicalScale;
        double dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
        double t = uiSettings.AnimationsEnabled ? Math.Clamp(petTransClock.Elapsed.TotalMilliseconds / 240.0, 0, 1) : 1;
        // Cubic ease-out for silky Apple-style settle
        double eased = 1 - Math.Pow(1 - t, 3);
        double curW = petTransStartW + (petTransTargetW - petTransStartW) * eased;
        double curCol = petTransStartCol + (petTransTargetCol - petTransStartCol) * eased;
        double curOp = petTransStartOpacity + (petTransTargetOpacity - petTransStartOpacity) * eased;
        int curX = petTransUseShift ? (int)Math.Round(petTransStartX + (petTransTargetX - petTransStartX) * eased) : native.Position.X;

        surface.Width = curW * scale;
        card.Width = curW * scale;
        if (card.Child is Grid body)
        {
            double rightPad = (20 + (6 - 20) * (curCol / Math.Max(1, 132 * scale))) * scale;
            double leftPad = 20 * scale;
            body.Margin = new Thickness(leftPad, 18 * scale, rightPad, 18 * scale);
            body.ColumnDefinitions[1].Width = new GridLength(Math.Max(0, curCol));
        }
        pet.Opacity = Math.Clamp(curOp, 0, 1);
        int winW = (int)Math.Ceiling(curW * dpi * scale);
        int winH = (int)Math.Ceiling(WidgetLogicalHeight * dpi * scale);
        if (petTransUseShift && curX != native.Position.X)
        {
            SetWindowPos(hwnd, IntPtr.Zero, curX, native.Position.Y, 0, 0, 0x0015 /* SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE */);
        }
        if (scalePreviewHostActive)
        {
            UpdateScalePreviewViewport(winW, winH);
        }

        if (t >= 1)
        {
            bool shifted = petTransUseShift;
            int finalX = petTransTargetX;
            StopPetTransition();
            if (shifted) settings.X = finalX;
            bool keepPreviewHost = settingsWindow != null && scalePreviewHostActive;
            if (!keepPreviewHost)
            {
                if (!previewScale.HasValue && scalePreviewHostActive) EndScalePreviewHost();
                ApplyWidgetSize();
            }
            else
            {
                surface.Width = WidgetLogicalWidth * scale;
                card.Width = WidgetLogicalWidth * scale;
                ApplyTypography();
            }
            if (!(IsRichPet(EffectivePetId) && napActive)) LoadPet();
            RefreshKoi3DRenderColony();
            Refresh();
            if (scalePreviewHostActive)
            {
                desktopSource.EndVisualDrag(keepBounds: true);
                scalePreviewSettled = true;
            }
        }
    }

    void StopStealthTransition()
    {
        if (!stealthTransitionActive) return;
        stealthTransitionActive = false;
        stealthTransClock.Stop();
        CompositionTarget.Rendering -= AnimateStealthTransition;
    }

    void AnimateStealthTransition(object? sender, object args)
    {
        if (disposed || exiting || !stealthTransitionActive) { StopStealthTransition(); return; }
        double scale = PhysicalScale;
        double dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
        if (stealthTransWaitingBackdrop)
        {
            int targetWpx = (int)Math.Ceiling(stealthTransTargetW * dpi * scale);
            int targetHpx = (int)Math.Ceiling(WidgetLogicalHeight * dpi * scale);
            bool covered = !desktopSource.TryGetHostRenderBounds(out int sx, out int sy, out _, out _) ||
                desktopSource.AtlasCovers(sx, sy, Math.Max(1, targetWpx - scalePreviewInsetWidth), Math.Max(1, targetHpx - scalePreviewInsetHeight));
            if (!covered && stealthTransClock.Elapsed.TotalMilliseconds < 110.0)
            {
                desktopSource.Capture();
                return;
            }
            stealthTransWaitingBackdrop = false;
            stealthTransClock.Restart();
        }
        double t = uiSettings.AnimationsEnabled ? Math.Clamp(stealthTransClock.Elapsed.TotalMilliseconds / 240.0, 0, 1) : 1;
        double eased = 1 - Math.Pow(1 - t, 3);
        double curW = stealthTransStartW + (stealthTransTargetW - stealthTransStartW) * eased;
        surface.Width = curW * scale;
        card.Width = curW * scale;
        int winW = (int)Math.Ceiling(curW * dpi * scale);
        int winH = (int)Math.Ceiling(WidgetLogicalHeight * dpi * scale);
        if (scalePreviewHostActive) UpdateScalePreviewViewport(winW, winH);
        if (t >= 1)
        {
            StopStealthTransition();
            if (!previewScale.HasValue && scalePreviewHostActive)
                EndScalePreviewHost();
            ApplyWidgetSize();
            Refresh();
            if (scalePreviewHostActive)
            {
                desktopSource.EndVisualDrag(keepBounds: true);
                scalePreviewSettled = true;
            }
        }
    }

    void RunStealthTransition(double prevW, bool wakeForSwitch = true)
    {
        if (layoutTransitionActive) CompleteLayoutTransition();
        StopPetTransition();
        StopStealthTransition();
        if (EffectiveStealthMode) { if (statsPageIndex != 0) statsPageIndex = 0; CloseReminderPopup(); }
        bool followIdlePointer = settings.IdleTextDimEnabled || presentation.PreviewMinimalIdleActive == true;
        if (wakeForSwitch && !followIdlePointer) TriggerAppearancePreviewWake(3000);
        else
        {
            ClearAppearancePreviewWake();
            pointerLeaveIdleTimer?.Stop();
            cardPointerInside = IsCursorOverWidget();
            UpdateTextIdleOpacity();
        }
        UpdateCoinJarVisibility();
        UpdateStatsPager();
        Refresh();
        double targetW = WidgetLogicalWidth;
        if (Math.Abs(prevW - targetW) > 0.5 && uiSettings.AnimationsEnabled)
        {
            if (!scalePreviewHostActive) BeginScalePreviewHost();
            else if (scalePreviewSettled && desktopSource.TryGetRenderBounds(out int x, out int y, out int w, out int h))
            {
                scalePreviewSettled = false;
                desktopSource.BeginVisualDrag(x, y, w, h, renderImmediately: false);
            }
            stealthTransStartW = prevW;
            stealthTransTargetW = targetW;
            if (stealthTransTargetW > stealthTransStartW && desktopSource.TryGetHostRenderBounds(out int sx, out int sy, out _, out _))
            {
                double sDpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
                int targetWpx = (int)Math.Ceiling(stealthTransTargetW * sDpi * PhysicalScale);
                int targetHpx = (int)Math.Ceiling(WidgetLogicalHeight * sDpi * PhysicalScale);
                desktopSource.UpdateVisualBounds(sx, sy, Math.Max(1, targetWpx - scalePreviewInsetWidth), Math.Max(1, targetHpx - scalePreviewInsetHeight));
                desktopSource.Capture();
            }
            stealthTransWaitingBackdrop = stealthTransTargetW > stealthTransStartW;
            stealthTransitionActive = true;
            stealthTransClock.Restart();
            CompositionTarget.Rendering += AnimateStealthTransition;
            if (!stealthTransWaitingBackdrop) AnimateStealthTransition(null, null!);
        }
        else if (Math.Abs(prevW - targetW) > 0.5)
        {
            ApplyWidgetSize();
            Refresh();
        }
    }

    void PreviewStealthMode(bool? enabled)
    {
        if (disposed || exiting) return;
        bool prev = EffectiveStealthMode;
        double prevW = WidgetLogicalWidth;
        previewStealthMode = enabled;
        bool next = EffectiveStealthMode;
        if (prev == next) return;
        RunStealthTransition(prevW, wakeForSwitch: enabled.HasValue);
    }

    void PreviewCompactCardWithoutPet(bool? compact)
    {
        if (disposed || exiting) return;
        bool previous = UseCompactPetlessCard;
        double prevW = petTransitionActive ? card.Width / Math.Max(0.01, PhysicalScale) : WidgetLogicalWidth;
        previewCompactCardWithoutPet = compact;
        if (compact.HasValue) TriggerAppearancePreviewWake();
        else { ClearAppearancePreviewWake(); UpdateTextIdleOpacity(); }
        if (previous == UseCompactPetlessCard) return;

        double targetW = WidgetLogicalWidth;
        if (Math.Abs(prevW - targetW) > 0.5 && uiSettings.AnimationsEnabled)
        {
            if (layoutTransitionActive) CompleteLayoutTransition();
            StopStealthTransition();
            StopPetTransition();
            double scale = PhysicalScale;
            if (!scalePreviewHostActive) BeginScalePreviewHost();
            else if (scalePreviewSettled && desktopSource.TryGetRenderBounds(out int x, out int y, out int w, out int h))
            {
                scalePreviewSettled = false;
                desktopSource.BeginVisualDrag(x, y, w, h, renderImmediately: false);
            }
            petTransStartW = prevW;
            petTransTargetW = targetW;
            double pDpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
            int startWpx = (int)Math.Ceiling(petTransStartW * pDpi * scale);
            int targetWpx = (int)Math.Ceiling(petTransTargetW * pDpi * scale);
            int targetHpx = (int)Math.Ceiling(WidgetLogicalHeight * pDpi * scale);
            petTransStartX = native.Position.X;
            var petArea = DisplayArea.GetFromPoint(new PointInt32(petTransStartX + startWpx / 2, native.Position.Y + targetHpx / 2), DisplayAreaFallback.Nearest).WorkArea;
            petTransTargetX = Math.Clamp(petTransStartX, petArea.X, Math.Max(petArea.X, petArea.X + petArea.Width - targetWpx));
            petTransUseShift = petTransTargetX < petTransStartX;
            if (petTransTargetW > petTransStartW && desktopSource.TryGetHostRenderBounds(out int px, out int py, out _, out _))
            {
                int capX = petTransUseShift ? petTransTargetX + scalePreviewInsetX : px;
                desktopSource.UpdateVisualBounds(capX, py, Math.Max(1, targetWpx - scalePreviewInsetWidth), Math.Max(1, targetHpx - scalePreviewInsetHeight));
                desktopSource.Capture();
            }
            petTransStartCol = 0;
            petTransTargetCol = 0;
            petTransStartOpacity = 0;
            petTransTargetOpacity = 0;
            caption.HorizontalAlignment = HorizontalAlignment.Center;
            countdown.HorizontalAlignment = HorizontalAlignment.Center;
            stats.Margin = new Thickness(0);
            petTransitionActive = true;
            petTransClock.Restart();
            CompositionTarget.Rendering += AnimatePetTransition;
            AnimatePetTransition(null, null!);
        }
        else
        {
            ApplyWidgetSize();
            Refresh();
        }
    }

    void PreviewShowStatsCard(bool? show)
    {
        if (disposed || exiting) return;
        bool previous = EffectiveShowStatsCard;
        previewShowStatsCard = show;
        if (show.HasValue) TriggerAppearancePreviewWake();
        else { ClearAppearancePreviewWake(); UpdateTextIdleOpacity(); }
        if (previous == EffectiveShowStatsCard) return;
        UpdateAppearance();
    }

    void PreviewPet(string? id)
    {
        if (disposed || exiting) return;
        string? normalized = id == null ? null : NormalizePet(id);
        string prevPet = EffectivePetId;
        bool wasHidden = prevPet == "none";
        // Reverse a running transition from its visible frame, including the pet column.
        double prevW = petTransitionActive ? surface.Width / PhysicalScale : WidgetLogicalWidth;
        double prevCol = petTransitionActive && card.Child is Grid body
            ? body.ColumnDefinitions[1].Width.Value : (wasHidden ? 0 : 132 * PhysicalScale);
        double prevOpacity = petTransitionActive ? pet.Opacity : (wasHidden ? 0 : 1);
        previewPetId = normalized;
        string nextPet = EffectivePetId;
        if (prevPet == nextPet) return;
        bool nextHidden = nextPet == "none";

        // Fast wheel scroll from none -> polar-bear -> panda/cow-cat while width transition is still animating:
        // swap the pet sprite in-place without aborting the transition or tearing down the oversized preview host.
        if (petTransitionActive && wasHidden == nextHidden && !nextHidden)
        {
            bool polar = nextPet == "polar-bear";
            pet.Source = new BitmapImage(new Uri("ms-appx:///assets/" + (polar ? "polar-bear-idle" : nextPet) + ".png"));
            return;
        }

        if (layoutTransitionActive) CompleteLayoutTransition();
        StopStealthTransition();
        StopPetTransition();

        if (wasHidden != nextHidden && uiSettings.AnimationsEnabled)
        {
            double scale = PhysicalScale;
            if (!scalePreviewHostActive) BeginScalePreviewHost();
            else if (scalePreviewSettled && desktopSource.TryGetRenderBounds(out int x, out int y, out int w, out int h))
            {
                scalePreviewSettled = false;
                desktopSource.BeginVisualDrag(x, y, w, h, renderImmediately: false);
            }
            if (!nextHidden)
            {
                pet.Width = 132 * scale;
                pet.Height = 150 * scale;
                pet.Visibility = Visibility.Visible;
                bool polar = nextPet == "polar-bear";
                bool polarNapNow = false;
                if (polar)
                {
                    try { polarNapNow = Logic.NapWindow(DateTime.Now, settings).HasValue; }
                    catch (FormatException) { polarNapNow = false; }
                }
                if (polarNapNow)
                {
                    // Start sleeping pose immediately so rest/after-work hours never flash the office bear.
                    pet.Source = null;
                    UpdateNap(DateTime.Now);
                }
                else
                {
                    pet.Source = new BitmapImage(new Uri("ms-appx:///assets/" + (polar ? "polar-bear-idle" : nextPet) + ".png"));
                }
                pet.Opacity = 0;
            }
            petTransStartW = prevW;
            petTransTargetW = WidgetLogicalWidth;
            double pDpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
            int startWpx = (int)Math.Ceiling(petTransStartW * pDpi * scale);
            int targetWpx = (int)Math.Ceiling(petTransTargetW * pDpi * scale);
            int targetHpx = (int)Math.Ceiling(WidgetLogicalHeight * pDpi * scale);
            petTransStartX = native.Position.X;
            var petArea = DisplayArea.GetFromPoint(new PointInt32(petTransStartX + startWpx / 2, native.Position.Y + targetHpx / 2), DisplayAreaFallback.Nearest).WorkArea;
            petTransTargetX = Math.Clamp(petTransStartX, petArea.X, Math.Max(petArea.X, petArea.X + petArea.Width - targetWpx));
            petTransUseShift = petTransTargetX < petTransStartX;
            if (petTransTargetW > petTransStartW && desktopSource.TryGetHostRenderBounds(out int px, out int py, out _, out _))
            {
                int capX = petTransUseShift ? petTransTargetX + scalePreviewInsetX : px;
                desktopSource.UpdateVisualBounds(capX, py, Math.Max(1, targetWpx - scalePreviewInsetWidth), Math.Max(1, targetHpx - scalePreviewInsetHeight));
                desktopSource.Capture();
            }
            petTransStartCol = prevCol;
            petTransTargetCol = nextHidden ? 0 : 132 * scale;
            petTransStartOpacity = prevOpacity;
            petTransTargetOpacity = nextHidden ? 0 : 1;
            caption.HorizontalAlignment = HorizontalAlignment.Center;
            countdown.HorizontalAlignment = HorizontalAlignment.Center;
            stats.Margin = new Thickness(0);
            petTransitionActive = true;
            petTransClock.Restart();
            CompositionTarget.Rendering += AnimatePetTransition;
            AnimatePetTransition(null, null!);
        }
        else
        {
            // Pet-to-pet switch (e.g., polar-bear <-> cow-cat <-> panda) keeps the exact same widget size.
            // Skip ApplyWidgetSize() so we never trigger a redundant native.Resize / DWM black flash.
            if (wasHidden != nextHidden || Math.Abs(prevW - WidgetLogicalWidth) > 0.5)
                ApplyWidgetSize();
            LoadPet();
            Refresh();
            if (!nextHidden && uiSettings.AnimationsEnabled)
            {
                petPreviewFadeStory?.Stop();
                pet.Opacity = 1;
                var fade = new DoubleAnimation { From = 0.2, To = 1, Duration = TimeSpan.FromMilliseconds(180), EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }, FillBehavior = FillBehavior.Stop };
                var sb = new Storyboard { FillBehavior = FillBehavior.Stop };
                Storyboard.SetTarget(fade, pet);
                Storyboard.SetTargetProperty(fade, "Opacity");
                sb.Children.Add(fade);
                sb.Completed += (_, __) => { try { sb.Stop(); } catch { } if (ReferenceEquals(petPreviewFadeStory, sb)) petPreviewFadeStory = null; };
                petPreviewFadeStory = sb;
                sb.Begin();
            }
        }
    }

    Storyboard? petPreviewFadeStory;

    void ApplyWidgetSize()
    {
        if (layoutHostActive) FinishLayoutHost();
        StopStealthTransition();
        StopPetTransition();
        if (!previewScale.HasValue) EndScalePreviewHost();
        layoutTransitionActive = false; layoutTransitionClock.Stop(); CompositionTarget.Rendering -= AnimateLayoutTransition;
        if (!statsWishMode) salaryArea.Opacity = 1;
        shownWidgetWidth = 368; // Re-measure at the current scale instead of retaining a wider preview.
        double scale = PhysicalScale;
        surface.Width = WidgetLogicalWidth; surface.Height = WidgetLogicalHeight;
        card.Width = WidgetLogicalWidth * scale; card.Height = WidgetLogicalHeight * scale;
        card.RenderTransformOrigin = new Point(0, 0);
        card.RenderTransform = null;
        ApplyTypography();
        card.HorizontalAlignment = HorizontalAlignment.Left; card.VerticalAlignment = VerticalAlignment.Top;
        contentScale.ScaleX = contentScale.ScaleY = scale;
        ambientEffectScale.ScaleX = ambientEffectScale.ScaleY = scale;
        glass.Brush.BlurAmount = 0;
        surface.HorizontalAlignment = HorizontalAlignment.Left; surface.VerticalAlignment = VerticalAlignment.Top;
        pixelScale = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0 * scale;
        int winW = (int)Math.Ceiling(WidgetLogicalWidth * pixelScale);
        int winH = (int)Math.Ceiling(WidgetLogicalHeight * pixelScale);
        // Resolve the target XAML geometry before resizing the native surface.
        // A native resize can present before the next XAML layout/render pass.
        double dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
        if (scalePreviewHostActive)
            UpdateScalePreviewViewport(winW, winH);
        else
        {
            int insetW = 0, insetH = 0;
            if (desktopSource.TryGetHostRenderBounds(out _, out _, out int previousW, out int previousH))
            {
                insetW = Math.Max(0, native.Size.Width - previousW);
                insetH = Math.Max(0, native.Size.Height - previousH);
            }
            int renderW = Math.Max(1, winW - insetW);
            int renderH = Math.Max(1, winH - insetH);
            bool nativeSizeChanged = native.Size.Width != winW || native.Size.Height != winH;
            if (nativeSizeChanged)
            {
                EnsureRenderEraseMonitor();
                SetRenderGeometry(renderW, renderH, dpi, scale);
                native.Resize(new SizeInt32(winW, winH));
                ClearTransparentHostBackground();
                UpdateRenderViewport();
            }
            else if (Math.Abs(surface.Width - renderW / dpi) > 0.5 || Math.Abs(surface.Height - renderH / dpi) > 0.5)
            {
                SetRenderGeometry(renderW, renderH, dpi, scale);
                UpdateRenderViewport();
            }
        }
        if (native.Presenter is OverlappedPresenter presenter) presenter.IsAlwaysOnTop = settings.Topmost;
        int posX = (int)settings.X;
        int posY = (int)settings.Y;
        bool hasPosition = posX != -1 || posY != -1;
        var area = hasPosition
            ? DisplayArea.GetFromPoint(new PointInt32(posX + winW / 2, posY + winH / 2), DisplayAreaFallback.Nearest).WorkArea
            : DisplayArea.GetFromWindowId(native.Id, DisplayAreaFallback.Primary).WorkArea;
        if (posX == -1 && posY == -1)
        {
            posX = area.X + Math.Max(0, (area.Width - winW) / 2);
            posY = area.Y + Math.Max(0, (area.Height - winH) / 2);
        }
        else
        {
            // Clamp to screen work area to prevent disappearing off-screen
            posX = Math.Clamp(posX, area.X, Math.Max(area.X, area.X + area.Width - winW));
            posY = Math.Clamp(posY, area.Y, Math.Max(area.Y, area.Y + area.Height - winH));
        }
        if (native.Position.X != posX || native.Position.Y != posY)
            native.Move(new PointInt32(posX, posY));
        RefreshKoi3DRenderColony();
    }

    void BeginStartupReveal()
    {
        if (startupRevealStarted || disposed) return;
        startupRevealStarted = true;
        var wait = Stopwatch.StartNew();
        startupRevealTimer = DispatcherQueue.CreateTimer();
        startupRevealTimer.Interval = TimeSpan.FromMilliseconds(16);
        startupRevealTimer.Tick += (_, __) =>
        {
            if (disposed) { startupRevealTimer.Stop(); return; }
            // Give the first captured background a chance to arrive, without
            // leaving the widget invisible when capture isn't available.
            if (!desktopSource.IsReady && wait.ElapsedMilliseconds < 300) return;
            startupRevealTimer.Stop();
            if (settings.X == -1 && settings.Y == -1)
            {
                var area = DisplayArea.Primary.WorkArea;
                native.Move(new PointInt32(area.X + Math.Max(0, (area.Width - native.Size.Width) / 2),
                    area.Y + Math.Max(0, (area.Height - native.Size.Height) / 2)));
                UpdateRenderViewport();
                desktopSource.Capture();
            }
            RememberWindowPosition();
            Save();
            ClearTransparentHostBackground();
            // Prepare the first settings window incrementally on the idle timer instead of
            // synchronously building the entire visual tree inside the startup reveal tick.
            PrepareSettingsWindow();
            startupMaskActive = false;
            SetLayeredWindowAttributes(hwnd, 0, 255, 2 /* LWA_ALPHA */);
            UpdateRenderViewport();
            desktopSource.Capture();
            UpdatePetHoverMonitor();
            nextAmbientEffectAt = 0;
            ShowAmbientShopEffect();
            if (!uiSettings.AnimationsEnabled) { hostSurface.Opacity = 1; ApplyMouseClickThrough(); UpdateHoverDragMonitor(); CheckShowJustUpdatedToast(); CheckShowFirstLaunchGuide(); return; }
            var fade = new DoubleAnimation
            {
                From = 0, To = 1, Duration = new Duration(TimeSpan.FromMilliseconds(420)),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(fade, hostSurface); Storyboard.SetTargetProperty(fade, "Opacity");
            var reveal = new Storyboard(); reveal.Children.Add(fade);
            reveal.Completed += (_, __) => { hostSurface.Opacity = 1; reveal.Stop(); ApplyMouseClickThrough(); UpdateHoverDragMonitor(); CheckShowJustUpdatedToast(); CheckShowFirstLaunchGuide(); };
            reveal.Begin();
        };
        startupRevealTimer.Start();
    }

    void CheckShowFirstLaunchGuide()
    {
        if (smoke || disposed || exiting) return;
        if (settings.WelcomeHintDismissedVersion >= 4) return;
        ShowWelcomeGuide(markDismissedOnClose: true);
    }

    internal void ShowWelcomeGuide(bool markDismissedOnClose = false)
    {
        if (disposed || exiting) return;
        if (welcomeGuideWindow != null) { try { welcomeGuideWindow.Activate(); } catch { } return; }
        var theme = settings.AutomaticAppearance ? ElementTheme.Default : (settings.NightMode ? ElementTheme.Dark : ElementTheme.Light);
        var guide = new WelcomeGuideWindow(theme, () =>
        {
            welcomeGuideWindow = null;
            if (markDismissedOnClose && !disposed && !exiting)
            {
                settings.WelcomeHintDismissed = true;
                settings.WelcomeHintDismissedVersion = 4;
                Save(false);
            }
        });
        welcomeGuideWindow = guide;
        guide.Activate();
    }

    void CheckShowJustUpdatedToast()
    {
        if (disposed || exiting) return;
        string? ver = updateService?.ConsumeJustUpdatedVersion();
        if (string.IsNullOrEmpty(ver)) return;
        bool dark = surface.RequestedTheme == ElementTheme.Dark;
        var pillStack = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 5, VerticalAlignment = VerticalAlignment.Center };
        pillStack.Children.Add(new FontIcon
        {
            Glyph = "\uE73E", FontSize = 10.5,
            FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"),
            Foreground = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(255, 74, 222, 128) : Windows.UI.Color.FromArgb(255, 22, 138, 68)),
            VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
        });
        pillStack.Children.Add(new TextBlock
        {
            Text = $"已更新至 v{ver}", FontFamily = AppTypography.Ui, FontSize = 11.5,
            FontWeight = Microsoft.UI.Text.FontWeights.Normal,
            Foreground = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(240, 244, 245, 248) : Windows.UI.Color.FromArgb(235, 28, 30, 36)),
            VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
        });
        var pill = new Border
        {
            CornerRadius = new CornerRadius(12),
            Padding = new Thickness(10, 4, 11, 4),
            Margin = new Thickness(0, 10, 0, 0),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Top,
            Background = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(215, 32, 34, 40) : Windows.UI.Color.FromArgb(228, 250, 251, 253)),
            BorderBrush = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(42, 255, 255, 255) : Windows.UI.Color.FromArgb(28, 0, 0, 0)),
            BorderThickness = new Thickness(1),
            IsHitTestVisible = false,
            Opacity = 0,
            OpacityTransition = new ScalarTransition { Duration = TimeSpan.FromMilliseconds(260) },
            Child = pillStack
        };
        surface.Children.Add(pill);
        DispatcherQueue.TryEnqueue(() => { if (!disposed && !exiting) pill.Opacity = 1; });
        var hideTimer = DispatcherQueue.CreateTimer();
        hideTimer.Interval = TimeSpan.FromMilliseconds(3800);
        hideTimer.IsRepeating = false;
        hideTimer.Tick += (_, __) =>
        {
            if (disposed || exiting) return;
            pill.Opacity = 0;
            var rmTimer = DispatcherQueue.CreateTimer();
            rmTimer.Interval = TimeSpan.FromMilliseconds(320);
            rmTimer.IsRepeating = false;
            rmTimer.Tick += (_, __) => { if (!disposed && !exiting) try { surface.Children.Remove(pill); } catch { } };
            rmTimer.Start();
        };
        hideTimer.Start();
    }

    void RememberWindowPosition()
    {
        // Temporary backing windows used by layout/scale previews aren't the
        // user's visible card position. Those paths already track their target.
        if (layoutHostActive || scalePreviewHostActive) return;
        settings.X = native.Position.X;
        settings.Y = native.Position.Y;
    }

    void BeginScalePreviewHost()
    {
        EnsureRenderEraseMonitor();
        if (!desktopSource.TryGetHostRenderBounds(out int x, out int y, out int width, out int height)) return;
        scalePreviewInsetX = x - native.Position.X; scalePreviewInsetY = y - native.Position.Y;
        scalePreviewInsetWidth = native.Size.Width - width; scalePreviewInsetHeight = native.Size.Height - height;
        scalePreviewWidth = native.Size.Width; scalePreviewHeight = native.Size.Height;
        scalePreviewHostActive = true; preparingScalePreviewHost = true; scalePreviewRevealPending = true; scalePreviewRevealFrames = 2;
        // Keep the filled crop until the enlarged viewport has a covering scene.
        desktopSource.BeginVisualDrag(x, y, width, height, renderImmediately: false);
        try
        {
            // Reserve rounding headroom; keep this host until the preview closes.
            double dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
            native.Resize(new SizeInt32((int)Math.Ceiling((Math.Max(368, shownWidgetWidth) + 96) * 1.5 * ScaleReference * dpi),
                (int)Math.Ceiling(WidgetLogicalHeight * 1.5 * ScaleReference * dpi)));
            ClearTransparentHostBackground();
            UpdateScalePreviewViewport(scalePreviewWidth, scalePreviewHeight);
        }
        finally { preparingScalePreviewHost = false; }
    }

    void EndScalePreviewHost()
    {
        scalePreviewSettleTimer?.Stop();
        scalePreviewThrottleTimer?.Stop();
        pendingScalePreview = null;
        if (!scalePreviewHostActive) return;
        scalePreviewHostActive = false; scalePreviewSettled = false; scalePreviewRevealPending = false;
        desktopSource.EndVisualDrag();
    }

    void UpdateScalePreviewBounds(bool rendering = false)
    {
        if (!scalePreviewHostActive || preparingScalePreviewHost) return;
        // Let XAML submit its new outline before exposing the initialized spare host.
        if (rendering && scalePreviewRevealPending && --scalePreviewRevealFrames <= 0)
        {
            scalePreviewRevealPending = false;
            UpdateSurfaceClip();
        }
        if (desktopSource.TryGetHostRenderBounds(out int x, out int y, out _, out _))
        {
            int boundW = scalePreviewWidth;
            if (petTransitionActive && petTransTargetW > petTransStartW)
                boundW = Math.Max(boundW, (int)Math.Ceiling(petTransTargetW * (Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0) * PhysicalScale));
            if (stealthTransitionActive && stealthTransTargetW > stealthTransStartW)
                boundW = Math.Max(boundW, (int)Math.Ceiling(stealthTransTargetW * (Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0) * PhysicalScale));
            desktopSource.UpdateVisualBounds(x, y, Math.Max(1, boundW - scalePreviewInsetWidth),
                Math.Max(1, scalePreviewHeight - scalePreviewInsetHeight));
        }
    }

    void UpdateScalePreviewViewport(int width, int height)
    {
        if (preparingScalePreviewHost) return;
        bool hostGrew = false;
        if (width > native.Size.Width || height > native.Size.Height)
        {
            // Rounded font metrics can make a salary row slightly wider than the
            // original maximum reservation. Grow once, with spare pixels still clipped.
            preparingScalePreviewHost = true;
            try
            {
                native.Resize(new SizeInt32(Math.Max(width, native.Size.Width), Math.Max(height, native.Size.Height)));
                ClearTransparentHostBackground();
                hostGrew = true;
            }
            finally { preparingScalePreviewHost = false; }
        }
        double dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
        int renderWidth = Math.Max(1, width - scalePreviewInsetWidth);
        int renderHeight = Math.Max(1, height - scalePreviewInsetHeight);
        if (scalePreviewWidth == width && scalePreviewHeight == height &&
            scaleViewportDpi == dpi && scaleViewportScale == PhysicalScale &&
            surface.Width == renderWidth / dpi && surface.Height == renderHeight / dpi &&
            card.Width == surface.Width && card.Height == surface.Height)
        {
            UpdateScalePreviewBounds();
            return;
        }
        scalePreviewWidth = width; scalePreviewHeight = height;
        scaleViewportDpi = dpi; scaleViewportScale = PhysicalScale;
        pixelScale = dpi * PhysicalScale;
        SetRenderGeometry(renderWidth, renderHeight, dpi, PhysicalScale);
        UpdateScalePreviewBounds();
        desktopSource.SynchronizeVisualFrame();
        if (hostGrew) UpdateSurfaceClip();
    }

    void ApplyTypography()
    {
        double scale = PhysicalScale, dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
        double Size(double logical) => Math.Round(logical * scale * dpi) / dpi;
        card.UseLayoutRounding = true;
        coinScoreBadge.UseLayoutRounding = true;
        coinScore.FontSize = Size(18);
        coinScoreHeading.FontSize = Size(12);
        coinScoreTarget.FontSize = Size(14); coinScoreDivider.FontSize = Size(13);
        coinScoreNumbers.Spacing = Size(4);
        coinScoreWords.Spacing = Size(1); coinScoreContent.Spacing = Size(8);
        coinScoreRingHost.Width = coinScoreRingHost.Height = Size(26);
        coinScoreBadge.Padding = new Thickness(0); coinScoreBadge.BorderThickness = new Thickness(0);
        coinScoreBadge.Margin = new Thickness(0, Size(6), Size(16), 0);
        coinBankButton.Width = Size(32); coinBankButton.Height = Size(36);
        coinBankButton.Margin = new Thickness(0, 0, Size(4), Size(10));
        ApplyCoinJarPosition();
        coinBankBalance.Padding = new Thickness(Size(9), Size(5), Size(9), Size(5));
        coinBankBalanceText.FontSize = Size(13);
        var statAlign = HorizontalAlignment.Center;
        double smallScaleT = Math.Clamp((1.0 - EffectiveScale) / 0.5, 0.0, 1.0);
        caption.FontSize = Size(15); caption.CharacterSpacing = 0;
        countdown.FontSize = Size(31); countdown.CharacterSpacing = -15; Microsoft.UI.Xaml.Documents.Typography.SetNumeralAlignment(countdown, FontNumeralAlignment.Tabular); countdown.Margin = new Thickness(0, Size(3 - 2 * smallScaleT), 0, Size(8 - 5 * smallScaleT)); ApplyCountdownWeight(animate: false);
        if (salaryHeader != null)
        {
            salaryHeader.HorizontalAlignment = statAlign;
            salaryHeader.Height = Size(20);
        }
        foreach (var heading in statTitles)
        {
            heading.FontSize = Size(13.5);
            heading.Opacity = 1.0;
            heading.HorizontalAlignment = statAlign;
            heading.VerticalAlignment = VerticalAlignment.Center;
            if (heading.Parent is ShadowTextHost shadowParent)
            {
                shadowParent.HorizontalAlignment = statAlign;
                if (shadowParent.Parent is StackPanel hp && hp != salaryHeader)
                    heading.Height = Size(20);
            }
            else if (heading.Parent is StackPanel parent && parent != salaryHeader)
                heading.Height = Size(20);
            UiTypography.SetWeight(heading, Microsoft.UI.Text.FontWeights.Normal, surface.RequestedTheme == ElementTheme.Dark);
            heading.IsTextScaleFactorEnabled = false;
        }
        foreach (var value in new[] { rest, pay, earned })
        {
            value.FontSize = Size(20); value.IsTextScaleFactorEnabled = false;
            value.LineHeight = 0; value.LineStackingStrategy = LineStackingStrategy.MaxHeight;
            value.TextLineBounds = TextLineBounds.Tight;
            value.VerticalAlignment = VerticalAlignment.Center;
            value.HorizontalAlignment = statAlign;
            UiTypography.SetWeight(value, Microsoft.UI.Text.FontWeights.SemiBold, surface.RequestedTheme == ElementTheme.Dark);
            if (value.Parent is ShadowTextHost valueHost && valueHost.Parent is Border wrappedSlot)
            {
                valueHost.HorizontalAlignment = statAlign;
                wrappedSlot.Height = Size(28);
                wrappedSlot.HorizontalAlignment = statAlign;
            }
            else if (value.Parent is Border valueSlot)
            {
                valueSlot.Height = Size(28);
                valueSlot.HorizontalAlignment = statAlign;
            }
        }
        foreach (var value in wishPagePercents)
        {
            value.FontSize = Size(17); value.IsTextScaleFactorEnabled = false;
            value.LineHeight = 0; value.LineStackingStrategy = LineStackingStrategy.MaxHeight;
            value.TextLineBounds = TextLineBounds.Tight;
            value.VerticalAlignment = VerticalAlignment.Center;
            UiTypography.SetWeight(value, Microsoft.UI.Text.FontWeights.SemiBold, surface.RequestedTheme == ElementTheme.Dark);
            if (value.Parent is Border valueSlot) valueSlot.Height = Size(28);
        }
        foreach (var name in wishPageNames)
        {
            name.FontSize = Size(14.5);
            name.Opacity = 1.0;
            name.HorizontalAlignment = HorizontalAlignment.Left;
            if (name.Parent is ShadowTextHost wh) wh.HorizontalAlignment = HorizontalAlignment.Stretch;
            UiTypography.SetWeight(name, Microsoft.UI.Text.FontWeights.Medium, surface.RequestedTheme == ElementTheme.Dark);
        }
        foreach (var bar in wishBarHosts) { bar.Height = Size(5); bar.Margin = new Thickness(0); }
        foreach (var track in wishBarTracks) track.CornerRadius = new CornerRadius(Size(2.5));
        foreach (var fill in wishBarFills) fill.CornerRadius = new CornerRadius(Size(2.5));
        UpdateRestTypography();
        caption.IsTextScaleFactorEnabled = false; countdown.IsTextScaleFactorEnabled = false;
        if (card.Child is Grid body)
        {
            double bodyVMargin = Size(18 - 8 * smallScaleT);
            body.Margin = PetHidden
                ? new Thickness(Size(20), bodyVMargin, Size(20), bodyVMargin)
                : new Thickness(Size(20), bodyVMargin, Size(6), bodyVMargin);
            body.ColumnDefinitions[1].Width = new GridLength(PetHidden ? 0 : 132 * scale);
            body.ColumnSpacing = 0;
        }
        caption.HorizontalAlignment = HorizontalAlignment.Center;
        countdown.HorizontalAlignment = HorizontalAlignment.Center;
        FitCaptionToColumn();
        FitCountdownToColumn();
        pet.Visibility = PetHidden ? Visibility.Collapsed : Visibility.Visible;
        pet.Width = PetHidden ? 0 : 132 * scale; pet.Height = PetHidden ? 0 : 150 * scale;
        statsGlass.BlurAmount = Math.Max(3, 8 * scale);
        statsGlass.RefThickness = scale;
        statsGlass.RefFactor = Math.Sqrt(1 + (1.003 * 1.003 - 1) * scale * scale);
        statsGlass.GlareRange = 30 * Math.Sqrt(scale);
        statsGlass.RefFresnelRange = 30 * Math.Sqrt(scale);
        statsGlass.GlareHardness = statsGlass.RefFresnelHardness = 0;
        double statsVPadding = Size(7 - 3 * smallScaleT);
        stats.Padding = (settings.ShowSalaryLayout && !EffectiveStealthMode) ? new Thickness(Size(6), statsVPadding, Size(6), statsVPadding) : new Thickness(Size(10), statsVPadding, Size(10), statsVPadding);
        stats.Margin = new Thickness(0); stats.CornerRadius = new CornerRadius(20 * scale);
        SynchronizeStatsGeometry();
        foreach (var page in wishPagePanels) { page.Spacing = Size(4); page.Margin = new Thickness(Size(12), 0, Size(12), 0); }
        foreach (var page in statsCorePages) if (page is StackPanel panel) { panel.Spacing = Size(4); panel.HorizontalAlignment = statAlign; }
        ApplyDotTypography();
        earningsEye.Width = Size(16); earningsEye.Height = Size(16);
        earningsVisibilityIcon.FontSize = Size(13); earningsVisibilityIcon.Opacity = 1.0;
    }

    string? fittedCaptionText;
    double fittedCaptionPreferred, fittedCaptionAvailable, fittedCaptionFont;

    void FitCaptionToColumn()
    {
        if (card.Child is not Grid body || string.IsNullOrEmpty(caption.Text)) return;
        double dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
        double preferred = Math.Round(15 * PhysicalScale * dpi) / dpi;
        double available = card.Width - body.Margin.Left - body.Margin.Right - body.ColumnDefinitions[1].Width.Value - body.ColumnSpacing - 2 / dpi;
        if (coinScoreBadge.Visibility == Visibility.Visible && coinScoreBadge.ActualWidth > 0)
            available = Math.Min(available, card.Width - body.Margin.Left - coinScoreBadge.Margin.Right - coinScoreBadge.ActualWidth - 8 * PhysicalScale);
        if (available <= 0) return;
        if (fittedCaptionText == caption.Text && fittedCaptionPreferred == preferred && fittedCaptionAvailable == available && caption.FontSize == fittedCaptionFont) return;
        fittedCaptionText = caption.Text; fittedCaptionPreferred = preferred; fittedCaptionAvailable = available;
        caption.FontSize = preferred;
        caption.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        if (caption.DesiredSize.Width > available)
            caption.FontSize = Math.Max(1, Math.Floor(preferred * available / caption.DesiredSize.Width * dpi) / dpi);
        fittedCaptionFont = caption.FontSize;
    }

    string? fittedCountdownText;
    double fittedCountdownPreferred, fittedCountdownAvailable, fittedCountdownFont;

    void FitCountdownToColumn()
    {
        if (card.Child is not Grid body || string.IsNullOrEmpty(countdown.Text)) return;
        double dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
        double preferred = Math.Round(31 * PhysicalScale * dpi) / dpi;
        double available = card.Width - body.Margin.Left - body.Margin.Right - body.ColumnDefinitions[1].Width.Value - body.ColumnSpacing - 4 / dpi;
        if (available <= 0) return;
        if (fittedCountdownText == countdown.Text && fittedCountdownPreferred == preferred && fittedCountdownAvailable == available && countdown.FontSize == fittedCountdownFont) return;
        fittedCountdownText = countdown.Text; fittedCountdownPreferred = preferred; fittedCountdownAvailable = available;
        countdown.FontSize = preferred;
        countdown.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
        if (countdown.DesiredSize.Width > available)
            countdown.FontSize = Math.Max(6, Math.Floor(preferred * available / countdown.DesiredSize.Width * dpi) / dpi);
        fittedCountdownFont = countdown.FontSize;
        countdownStream?.SyncSlimMetrics(surface.RequestedTheme == ElementTheme.Dark);
    }

    void UpdateSalaryLayout()
    {
        if (isDragging || disposed || petTransitionActive || stealthTransitionActive) return;
        if (card.Child is Grid body)
        {
            double layoutScale = PhysicalScale;
            var margin = PetHidden ? new Thickness(20 * layoutScale, 18 * layoutScale, 20 * layoutScale, 18 * layoutScale) : new Thickness(20 * layoutScale, 18 * layoutScale, 6 * layoutScale, 18 * layoutScale);
            if (!body.Margin.Equals(margin)) body.Margin = margin;
            double gap = 0;
            if (body.ColumnSpacing != gap) body.ColumnSpacing = gap;
        }
        if (settings.ShowSalaryLayout && !EffectiveStealthMode)
        {
            // Measure the complete row, not the space left by the current window.
            // Extra-long amounts can expand the card without clipping the last glyph,
            // while resetting to the compact 368px baseline when amounts shrink.
            double widest = 0;
            foreach (FrameworkElement page in statsCorePages)
            {
                page.Measure(new Windows.Foundation.Size(double.PositiveInfinity, double.PositiveInfinity));
                widest = Math.Max(widest, page.DesiredSize.Width);
            }
            double needed = Math.Ceiling((widest + 2 / (Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0)) * 3 / PhysicalScale + 144);
            shownWidgetWidth = Math.Clamp(Math.Max(368, needed), 368, 396);
        }
        else
        {
            shownWidgetWidth = 368;
        }
        double scale = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0 * PhysicalScale;
        var size = new SizeInt32((int)Math.Ceiling(WidgetLogicalWidth * scale), (int)Math.Ceiling(WidgetLogicalHeight * scale));
        if (layoutTransitionActive)
        {
            layoutTargetWidth = size.Width; layoutTargetHeight = size.Height;
            return;
        }
        if (scalePreviewHostActive)
        {
            UpdateScalePreviewViewport(size.Width, size.Height);
            return;
        }
        if (native.Size.Width != size.Width || native.Size.Height != size.Height)
        {
            double dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
            int insetW = 0, insetH = 0;
            if (desktopSource.TryGetHostRenderBounds(out _, out _, out int previousW, out int previousH))
            {
                insetW = Math.Max(0, native.Size.Width - previousW); insetH = Math.Max(0, native.Size.Height - previousH);
            }
            SetRenderGeometry(Math.Max(1, size.Width - insetW), Math.Max(1, size.Height - insetH), dpi, PhysicalScale);
            native.Resize(size);
            ClearTransparentHostBackground(); UpdateRenderViewport();
        }
    }

    void UpdateRenderViewport()
    {
        if (disposed || layoutHostActive) return;
        if (scalePreviewHostActive)
        {
            UpdateScalePreviewViewport(scalePreviewWidth, scalePreviewHeight);
            return;
        }
        double scale = PhysicalScale;
        double dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
        pixelScale = dpi * scale;
        if (desktopSource.TryGetRenderBounds(out _, out _, out int renderW, out int renderH))
        {
            // Keep the captured bitmap at one physical pixel per displayed pixel.
            // Only the foreground card is transformed for the user's chosen scale.
            SetRenderGeometry(renderW, renderH, dpi, scale);
        }
        ApplyTypography();
        UpdateSurfaceClip();
    }

    void SetRenderGeometry(int renderWidth, int renderHeight, double dpi, double scale)
    {
        surface.Width = renderWidth / dpi; surface.Height = renderHeight / dpi;
        card.Width = surface.Width; card.Height = surface.Height;
        UpdateCompositionClip();
        desktopSource.SynchronizeGeometry();
        if (!petTransitionActive) surface.UpdateLayout();
    }

    void UpdateCompositionClip()
    {
        if (surface.Width <= 0 || surface.Height <= 0) return;
        var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(surface);
        visual.BorderMode = Microsoft.UI.Composition.CompositionBorderMode.Soft;
        if (surfaceGeometry == null)
        {
            surfaceGeometry = visual.Compositor.CreateRoundedRectangleGeometry();
            visual.Clip = visual.Compositor.CreateGeometricClip(surfaceGeometry);
        }
        // Inset the soft-AA composition clip by 1 DIP and remove the duplicate CornerRadius on
        // backdropCard so LiquidGlassBrush's 1px dark outer SDF fringe is trimmed cleanly and
        // GPU CompositionBorderMode.Soft owns the rounded edge with zero double-clip jaggedness.
        const float aaInset = 1.0f;
        float clipW = Math.Max(1f, (float)surface.Width - aaInset * 2f);
        float clipH = Math.Max(1f, (float)surface.Height - aaInset * 2f);
        float outerRadius = (float)Math.Min(36 * PhysicalScale, Math.Min(surface.Width, surface.Height) * .5);
        float clipRadius = Math.Max(1f, outerRadius - aaInset);
        surfaceGeometry.Offset = new System.Numerics.Vector2(aaInset, aaInset);
        surfaceGeometry.Size = new System.Numerics.Vector2(clipW, clipH);
        surfaceGeometry.CornerRadius = new System.Numerics.Vector2(clipRadius);
        if (backdropCard.CornerRadius.TopLeft != 0)
            backdropCard.CornerRadius = new CornerRadius(0);
        glass.SynchronizeScale(PhysicalScale);
        glass.Brush.ShapeRadius = Math.Clamp(outerRadius / Math.Max(1, Math.Min(surface.Width, surface.Height) * .5), 0, 1);
    }

    void SynchronizeStatsGeometry()
    {
        statsGlass.ShapeRadius = Math.Clamp(stats.CornerRadius.TopLeft / Math.Max(1, Math.Min(stats.ActualWidth, stats.ActualHeight) * .5 - 1), 0, 1);
    }

    void UpdateSurfaceClip()
    {
        if (scalePreviewHostActive && scalePreviewRevealPending) return;
        try
        {
            // Native hit testing follows the same child viewport as the composed clip.
            // The child has a real inset; the spare HWND row is not part of the card.
            int diameter = (int)Math.Round(72 * pixelScale);
            int left = scalePreviewHostActive ? scalePreviewInsetX : 0;
            int top = scalePreviewHostActive ? scalePreviewInsetY : 0;
            int width = Math.Max(1, scalePreviewWidth - scalePreviewInsetWidth);
            int height = Math.Max(1, scalePreviewHeight - scalePreviewInsetHeight);
            if (!scalePreviewHostActive)
            {
                width = native.Size.Width; height = native.Size.Height;
                if (desktopSource.TryGetHostRenderBounds(out int childX, out int childY, out int childWidth, out int childHeight))
                {
                    left = childX - native.Position.X; top = childY - native.Position.Y;
                    width = Math.Min(childWidth, (int)Math.Ceiling(surface.Width * Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0));
                    height = Math.Min(childHeight, (int)Math.Ceiling(surface.Height * Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0));
                }
            }
            // Keep the preview host region stable; composition owns the changing outline.
            // Shrinking its native corner before XAML presents can expose a white wedge.
            if (scalePreviewHostActive)
            {
                width = Math.Max(1, native.Size.Width - scalePreviewInsetWidth);
                height = Math.Max(1, native.Size.Height - scalePreviewInsetHeight);
                diameter = 0;
            }
            int right = left + Math.Max(1, width), bottom = top + Math.Max(1, height);
            var clipBounds = (left, top, right, bottom, diameter);
            if (surfaceClipBounds == clipBounds) return;
            // HRGN edges are binary. A real outward guard preserves the compositor's
            // partial-coverage pixels, including the right/bottom raster boundary.
            const int guard = 4;
            SetProp(hwnd, "OffWorkWidget.GlassDiameterPx", new IntPtr(diameter));
            SetProp(hwnd, "OffWorkWidget.GlassGuardPx", new IntPtr(guard));
            IntPtr region = CreateContentRegion(left, top, right, bottom, diameter, guard);
            if (region != IntPtr.Zero)
            {
                if (SetWindowRgn(hwnd, region, true) == 0)
                    DeleteObject(region); // Windows owns the region only after success.
                else
                {
                    // Retry identical geometry if its native backing couldn't be
                    // cleared during a transient resize; don't cache that failure.
                    surfaceClipBounds = ClearTransparentHostBackground() ? clipBounds : null;
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine(ex.Message);
        }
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
        if (!settings.HideAmount && now >= revealedUntil) HideSalary();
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
                // Upcoming years can be published early; keep two years ahead warm.
                _ = calendar.RefreshAsync(now.Year, false);
                _ = calendar.RefreshAsync(now.Year + 1, false);
                _ = calendar.RefreshAsync(now.Year + 2, false);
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

    void UpdateNap(DateTime now)
    {
        // Lunch is a break for every pet: discard queued drink/walk reminders;
        // ReminderSchedule restarts both counters from zero when lunch ends.
        if (Logic.IsWorkdayLunch(now, settings))
            pendingReminders = 0;
        if (!IsRichPet(EffectivePetId))
        {
            if (napActive) EndNap();
            napPending = false;
            return;
        }
        if (napActive)
        {
            if (now < napEndAt) return;
            bool playStartWork = IsRichPet(EffectivePetId);
            if (playStartWork) PlayStartWork();
            else { EndNap(); StartNextReminder(); }
            return;
        }
        (DateTime? PlayFrom, DateTime End, bool Lunch)? window;
        try { window = Logic.NapWindow(now, settings); }
        catch (FormatException) { window = null; }
        if (!window.HasValue)
        {
            napPending = false;
            return;
        }
        if (reminderPetActive || coinPetActive)
        {
            // Let the current reminder or coin action finish; the nap starts on
            // the next tick and then holds until the window ends.
            napPending = true;
            return;
        }
        napPending = false;
        BeginNap(now, window.Value);
    }

    void BeginNap(DateTime now, (DateTime? PlayFrom, DateTime End, bool Lunch) window)
    {
        if (exiting || disposed || napActive || !IsRichPet(EffectivePetId)) return;
        CancelSlack(true);
        napActive = true;
        napEndAt = window.End;
        int revision = ++napRevision;
        petHoverTimer?.Stop();
        // Entering near the start plays the transition; opening the app mid-lunch
        // or after work goes straight to the sleeping frame.
        bool play = window.PlayFrom.HasValue &&
            now >= window.PlayFrom.Value && now - window.PlayFrom.Value <= TimeSpan.FromSeconds(6) &&
            window.End - now >= TimeSpan.FromSeconds(11);
        byte[]? fromFrame = null;
        if (play)
        {
            try { fromFrame = petAnimation?.CaptureFrame(); }
            catch (Exception ex) when (ex is InvalidOperationException || ex is ObjectDisposedException) { }
        }
        petAnimation?.Stop();
        CancelPolarCoinAction(false);
        reminderAnimation?.Dispose(); reminderAnimation = null;
        waterPetOverlay.Visibility = Visibility.Collapsed; waterPetOverlay.Source = null; pet.Opacity = 1;
        _ = LoadNapAsync(revision, play, fromFrame);
        GlassProfile.Event($"pet-nap-start {(play ? "play" : "hold")} {(window.Lunch ? "lunch" : "off-work")} remain={(int)(window.End - now).TotalSeconds}");
    }

    async Task LoadNapAsync(int revision, bool play, byte[]? fromFrame)
    {
        try
        {
            string napPet = EffectivePetId;
            string napFile = "polar-bear-nap.frames.br";
            var animation = await PetAnimationPlayer.LoadAsync(pet, Path.Combine(AppContext.BaseDirectory, "assets", napFile), petAnimationLoads.Token).ConfigureAwait(false);
            if (!DispatcherQueue.TryEnqueue(() =>
            {
                if (exiting || disposed || revision != napRevision || !napActive || EffectivePetId != napPet)
                { animation.Dispose(); return; }
                napAnimation = animation;
                if (play) animation.PlayOnceFrom(fromFrame, 180); else animation.ShowLastFrame();
                GlassProfile.Event("pet-nap-ready " + (play ? "play" : "last"));
            })) animation.Dispose();
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is OverflowException || ex is COMException)
        {
            Debug.WriteLine("北极熊午睡动画无法载入：" + ex.Message);
            GlassProfile.Event("pet-nap-error " + ex.GetType().Name);
            DispatcherQueue.TryEnqueue(() => { if (!disposed && !exiting && revision == napRevision) EndNap(); });
        }
    }

    void EndNap(bool startReminders = true, bool resetIdle = true)
    {
        if (!napActive && napAnimation == null) return;
        napActive = false; napPending = false; napRevision++;
        napEndAt = DateTime.MinValue;
        CancelPolarCoinAction(false);
        var animation = napAnimation; napAnimation = null;
        animation?.Dispose();
        if (resetIdle)
        {
            if (petAnimation != null)
            {
                petAnimation.ResetIdle();
                UpdatePetHoverMonitor();
            }
            else LoadPet();
        }
        GlassProfile.Event("pet-nap-end");
        if (startReminders) StartNextReminder();
    }

    void PlayStartWork()
    {
        if (exiting || disposed || startWorkActive || !IsRichPet(EffectivePetId)) return;
        startWorkActive = true;
        int revision = ++startWorkRevision;
        petHoverTimer?.Stop();
        CancelPolarCoinAction(false);
        reminderAnimation?.Dispose(); reminderAnimation = null;
        // Keep the nap's last frame visible while the next pack loads; EndNap
        // happens only when the wake-up animation is ready, so there is no
        // idle-frame flash between the two animations.
        GlassProfile.Event("pet-start-work-load");
        _ = LoadStartWorkAsync(revision);
    }

    async Task LoadStartWorkAsync(int revision)
    {
        try
        {
            string swkPet = EffectivePetId;
            string swkFile = "polar-bear-start-work.frames.br";
            var animation = await PetAnimationPlayer.LoadAsync(pet, Path.Combine(AppContext.BaseDirectory, "assets", swkFile), petAnimationLoads.Token).ConfigureAwait(false);
            var duration = animation.Duration;
            if (!DispatcherQueue.TryEnqueue(() =>
            {
                if (exiting || disposed || revision != startWorkRevision || !startWorkActive || EffectivePetId != swkPet)
                { animation.Dispose(); return; }
                startWorkAnimation?.Dispose();
                startWorkAnimation = animation;
                if (napActive) EndNap(startReminders: false, resetIdle: false);
                petAnimation?.Stop();
                animation.PlayOnce();
                GlassProfile.Event("pet-start-work-play");
            })) { animation.Dispose(); return; }
            await Task.Delay(duration + TimeSpan.FromMilliseconds(120)).ConfigureAwait(false);
            DispatcherQueue.TryEnqueue(() => EndStartWork(revision));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is OverflowException || ex is COMException)
        {
            Debug.WriteLine("北极熊上班动画无法载入：" + ex.Message);
            GlassProfile.Event("pet-start-work-error " + ex.GetType().Name);
            DispatcherQueue.TryEnqueue(() => EndStartWork(revision));
        }
    }

    void EndStartWork(int revision)
    {
        if (revision != startWorkRevision || !startWorkActive) return;
        startWorkActive = false;
        var animation = startWorkAnimation; startWorkAnimation = null;
        animation?.Dispose();
        if (napActive) EndNap(startReminders: false, resetIdle: false);
        if (petAnimation != null)
        {
            petAnimation.ResetIdle();
            UpdatePetHoverMonitor();
        }
        else LoadPet();
        GlassProfile.Event("pet-start-work-end");
        StartNextReminder();
    }

    void QueueReminders(int due)
    {
        pendingReminders |= due & 3;
        StartNextReminder();
    }

    void StartNextReminder()
    {
        // Never start a queued reminder during lunch, even if it was queued
        // in the last tick before lunch began.
        if (pendingReminders != 0 && Logic.IsWorkdayLunch(DateTime.Now, settings))
            pendingReminders = 0;
        if (reminderDue != 0 || pendingReminders == 0 || napActive || napPending || startWorkActive || exiting || disposed) return;
        bool water = (pendingReminders & 1) != 0, walk = (pendingReminders & 2) != 0;
        reminderDue = (water ? 1 : 0) | (walk ? 2 : 0);
        pendingReminders = 0;
        // A combined reminder plays the stretch pose first, then the cup-walk pose.
        reminderUntil = DateTime.Now.AddSeconds(reminderDue == 3 ? 22 : 20);
        if (settings.ReminderPopup && !EffectiveStealthMode) ShowReminderPopup(reminderDue);
        GlassProfile.Event("pet-reminder-queued-start " + reminderDue);
        _ = StartReminderAnimation();
    }

    static (string Title, string Message, string Body) ReminderText(int due) => due == 3
        ? ("休息提醒", "起身走走，喝口水吧", "先舒展一下身体，再补充水分。")
        : due == 1
            ? ("喝水提醒", "喝口水，休息一下", "补充水分，让自己舒服一点。")
            : ("活动提醒", "站起来活动一下", "伸伸懒腰，放松一下身体。");

    void ShowReminderPopup(int due)
    {
        if (hiddenForFullscreen || fullscreenAppActive || activitySessionLocked) return;
        Window? popup = null;
        try
        {
            if (reminderPopup != null && refreshReminderPopup != null)
            {
                refreshReminderPopup(due);
                reminderPopup.AppWindow.Show(false);
                return;
            }
            bool dark = SystemTheme.IsDark();
            var reminderText = ReminderText(due);
            popup = new Window { Title = reminderText.Title };
            bool acrylicSupported = Microsoft.UI.Composition.SystemBackdrops.DesktopAcrylicController.IsSupported();
            var background = new SolidColorBrush(acrylicSupported
                ? (dark ? Windows.UI.Color.FromArgb(84, 4, 8, 14) : Windows.UI.Color.FromArgb(34, 92, 104, 120))
                : (dark ? Windows.UI.Color.FromArgb(255, 38, 38, 41) : Windows.UI.Color.FromArgb(255, 248, 248, 250)));
            var textBrush = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(255, 245, 245, 247) : Windows.UI.Color.FromArgb(255, 28, 28, 30));
            var secondaryBrush = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(255, 172, 172, 180) : Windows.UI.Color.FromArgb(255, 105, 105, 114));
            var panel = new Grid { Padding = new Thickness(22, 16, 22, 18) };
            panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(32) });
            panel.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            var header = new Grid { Height = 32 };
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            var headerTitle = new TextBlock { Text = reminderText.Title, Foreground = secondaryBrush, FontSize = 14, VerticalAlignment = VerticalAlignment.Center }; header.Children.Add(headerTitle);
            var dismiss = new Button { Content = new FontIcon { Glyph = "\uE8BB", FontSize = 12 }, Width = 32, Height = 32, MinWidth = 0, Padding = new Thickness(0), CornerRadius = new CornerRadius(10), Background = new SolidColorBrush(Microsoft.UI.Colors.Transparent), Foreground = secondaryBrush, BorderThickness = new Thickness(0) };
            Microsoft.UI.Xaml.Automation.AutomationProperties.SetName(dismiss, "关闭提醒");
            Grid.SetColumn(dismiss, 1); header.Children.Add(dismiss); panel.Children.Add(header);
            var message = new StackPanel { Spacing = 6, VerticalAlignment = VerticalAlignment.Center };
            var messageTitle = new TextBlock { Text = reminderText.Message, Foreground = textBrush, FontSize = 20, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap }; message.Children.Add(messageTitle);
            var messageBody = new TextBlock { Text = reminderText.Body, Foreground = secondaryBrush, FontSize = 14, TextWrapping = TextWrapping.Wrap }; message.Children.Add(messageBody);
            var messageBackground = new SolidColorBrush(dark ? Windows.UI.Color.FromArgb(255, 65, 65, 68) : Windows.UI.Color.FromArgb(255, 250, 250, 251));
            var messageCard = new Border { Background = messageBackground, CornerRadius = new CornerRadius(12), Padding = new Thickness(12, 8, 12, 8), VerticalAlignment = VerticalAlignment.Center, Child = message };
            var messageGroup = new StackPanel { MaxWidth = 420, Spacing = 8, HorizontalAlignment = HorizontalAlignment.Stretch, VerticalAlignment = VerticalAlignment.Center };
            messageGroup.Children.Add(messageCard);
            Grid.SetRow(messageGroup, 1); panel.Children.Add(messageGroup);
            var close = new Button { Content = "知道了", HorizontalAlignment = HorizontalAlignment.Right, MinWidth = 88, Height = 36, CornerRadius = new CornerRadius(11), Background = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 0, 122, 255)), Foreground = new SolidColorBrush(Microsoft.UI.Colors.White), BorderThickness = new Thickness(0) };
            var owned = popup;
            close.Click += (_, __) => CloseReminderPopup();
            dismiss.Click += (_, __) => CloseReminderPopup();
            messageGroup.Children.Add(close);
            // Use the same antialiased composition contour as the settings window.
            var popupSurface = new Grid { RequestedTheme = dark ? ElementTheme.Dark : ElementTheme.Light };
            var frostedBackground = new SystemBackdropElement { CornerRadius = new CornerRadius(24), IsHitTestVisible = false, SystemBackdrop = acrylicSupported ? new ActiveAcrylicBackdrop() : null };
            popupSurface.Children.Add(frostedBackground);
            popupSurface.Children.Add(new Border { Background = background, Child = panel });
            popup.Content = popupSurface;
            popup.SystemBackdrop = new WinUIEx.TransparentTintBackdrop(Windows.UI.Color.FromArgb(0, 0, 0, 0));
            WinUIEx.Messaging.WindowMessageMonitor? popupFrameMonitor = null, popupRenderMonitor = null;
            Microsoft.UI.Composition.CompositionRoundedRectangleGeometry? popupGeometry = null;
            IntPtr popupRenderHandle = IntPtr.Zero;
            bool popupClosed = false;
            void PaintPopupFrame(object? sender, WinUIEx.Messaging.WindowMessageEventArgs args)
            {
                if (args.Message.MessageId != 0x0014 ||
                    !GetClientRect(args.Message.Hwnd, out NativeClientRect bounds)) return;
                IntPtr dc = (IntPtr)args.Message.WParam;
                if (dc == IntPtr.Zero || FillRect(dc, ref bounds, GetStockObject(4)) == 0) return;
                args.Result = (IntPtr)1;
                args.Handled = true;
            }
            popup.Closed += (_, __) =>
            {
                popupClosed = true;
                popupRenderMonitor?.Dispose(); popupFrameMonitor?.Dispose();
                frostedBackground.SystemBackdrop = null;
                popup.SystemBackdrop = null;
                try { Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(popupSurface).Clip = null; } catch { }
                try { popupGeometry?.Dispose(); } catch { }
                if (ReferenceEquals(reminderPopup, owned)) { reminderPopup = null; refreshReminderPopup = null; }
            };
            reminderPopup = popup;
            var popupWindow = popup.AppWindow;
            popupWindow.Closing += (_, e) => { if (!exiting && !disposed) { e.Cancel = true; popupWindow.Hide(); } };
            if (popupWindow.Presenter is OverlappedPresenter presenter)
            { presenter.SetBorderAndTitleBar(false, false); presenter.IsResizable = false; presenter.IsMaximizable = false; presenter.IsMinimizable = false; presenter.IsAlwaysOnTop = true; }
            // Win10 does not round borderless windows automatically; match the settings radius in physical pixels.
            IntPtr popupHandle = WinRT.Interop.WindowNative.GetWindowHandle(popup);
            PositionReminderPopup(popupWindow, popupHandle);
            int popupStyle = GetWindowLong(popupHandle, GWL_STYLE);
            SetWindowLong(popupHandle, GWL_STYLE, (popupStyle & ~(0x00C00000 | 0x00040000 | 0x00020000 | 0x00010000)) | WS_POPUP);
            SetWindowPos(popupHandle, IntPtr.Zero, 0, 0, 0, 0, 0x0037);
            int noBorder = -2, ncDisabled = 1, round = 1;
            DwmSetWindowAttribute(popupHandle, 2, ref ncDisabled, 4);
            DwmSetWindowAttribute(popupHandle, 33, ref round, 4);
            DwmSetWindowAttribute(popupHandle, 34, ref noBorder, 4);
            popup.ExtendsContentIntoTitleBar = true;
            popup.SetTitleBar(null);
            popupFrameMonitor = new WinUIEx.Messaging.WindowMessageMonitor(popupHandle);
            popupFrameMonitor.WindowMessageReceived += PaintPopupFrame;
            void UpdatePopupContour()
            {
                if (popupClosed) return;
                SetWindowRgn(popupHandle, IntPtr.Zero, false);
                double w = popupSurface.ActualWidth, h = popupSurface.ActualHeight;
                if ((w <= 0 || h <= 0) && GetClientRect(popupHandle, out NativeClientRect bounds))
                {
                    double dpi = Math.Max(96, GetDpiForWindow(popupHandle)) / 96d;
                    w = (bounds.Right - bounds.Left) / dpi; h = (bounds.Bottom - bounds.Top) / dpi;
                }
                if (w > 0 && h > 0)
                {
                    var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(popupSurface);
                    if (popupGeometry == null)
                    {
                        popupGeometry = visual.Compositor.CreateRoundedRectangleGeometry();
                        visual.Clip = visual.Compositor.CreateGeometricClip(popupGeometry);
                    }
                    popupGeometry.Size = new System.Numerics.Vector2((float)w, (float)h);
                    popupGeometry.CornerRadius = new System.Numerics.Vector2(24);
                }
                IntPtr render = FindWindowEx(popupHandle, IntPtr.Zero, "Microsoft.UI.Content.DesktopChildSiteBridge", null);
                if (render != IntPtr.Zero && render != popupRenderHandle)
                {
                    popupRenderMonitor?.Dispose(); popupRenderHandle = render;
                    popupRenderMonitor = new WinUIEx.Messaging.WindowMessageMonitor(render);
                    popupRenderMonitor.WindowMessageReceived += PaintPopupFrame;
                }
                ClearTransparentWindowBackground(popupHandle);
                if (popupRenderHandle != IntPtr.Zero) ClearTransparentWindowBackground(popupRenderHandle);
            }
            popupSurface.Loaded += (_, __) => UpdatePopupContour();
            popupSurface.SizeChanged += (_, __) => UpdatePopupContour();
            UpdatePopupContour();
            refreshReminderPopup = newDue =>
            {
                bool isDark = SystemTheme.IsDark();
                var text = ReminderText(newDue);
                owned.Title = text.Title;
                headerTitle.Text = text.Title;
                messageTitle.Text = text.Message;
                messageBody.Text = text.Body;
                popupSurface.RequestedTheme = isDark ? ElementTheme.Dark : ElementTheme.Light;
                UiTypography.Apply(popupSurface, isDark);
                if (frostedBackground.SystemBackdrop is ActiveAcrylicBackdrop acrylic) acrylic.UpdateTheme(isDark);
                background.Color = acrylicSupported ? (isDark ? Windows.UI.Color.FromArgb(84, 4, 8, 14) : Windows.UI.Color.FromArgb(34, 92, 104, 120)) : (isDark ? Windows.UI.Color.FromArgb(255, 38, 38, 41) : Windows.UI.Color.FromArgb(255, 248, 248, 250));
                messageBackground.Color = isDark ? Windows.UI.Color.FromArgb(255, 65, 65, 68) : Windows.UI.Color.FromArgb(255, 250, 250, 251);
                textBrush.Color = isDark ? Windows.UI.Color.FromArgb(255, 245, 245, 247) : Windows.UI.Color.FromArgb(255, 28, 28, 30);
                secondaryBrush.Color = isDark ? Windows.UI.Color.FromArgb(255, 172, 172, 180) : Windows.UI.Color.FromArgb(255, 105, 105, 114);
                PositionReminderPopup(popupWindow, popupHandle);
            };
            refreshReminderPopup(due);
            popupWindow.Show(false);
            GlassProfile.Event("reminder-popup-show " + due);
        }
        catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex))
        {
            Debug.WriteLine("提醒弹窗无法显示：" + ex.Message);
            GlassProfile.Event("reminder-popup-error " + ex.GetType().Name);
            CloseReminderPopup();
        }
    }

    void PositionReminderPopup(AppWindow popupWindow, IntPtr popupHandle)
    {
        var targetPoint = new Win32Point { X = settings.ReminderX, Y = settings.ReminderY };
        IntPtr targetMonitor = settings.ReminderPosition == "custom"
            ? MonitorFromPoint(targetPoint, 2 /* MONITOR_DEFAULTTONEAREST */)
            : MonitorFromWindow(hwnd, 2);
        if (targetMonitor != IntPtr.Zero && MonitorFromWindow(popupHandle, 2) != targetMonitor)
        {
            // Move to the destination before measuring the popup's effective DPI.
            double initialScale = Math.Max(1, GetDpiForWindow(popupHandle) / 96.0);
            popupWindow.MoveAndResize(GetReminderPopupBounds(initialScale));
        }
        double scale = Math.Max(1, GetDpiForWindow(popupHandle) / 96.0);
        popupWindow.MoveAndResize(GetReminderPopupBounds(scale));
    }
    RectInt32 GetReminderPopupBounds(double scale)
    {
        bool custom = settings.ReminderPosition == "custom";
        var area = custom
            ? DisplayArea.GetFromPoint(new PointInt32(settings.ReminderX, settings.ReminderY), DisplayAreaFallback.Nearest).WorkArea
            : DisplayArea.GetFromWindowId(native.Id, DisplayAreaFallback.Primary).WorkArea;
        var bounds = GetReminderBounds(area, settings.ReminderPosition, settings.ReminderWidth, settings.ReminderHeight, scale);
        if (custom)
        {
            bounds.X = Math.Clamp(settings.ReminderX, area.X, area.X + area.Width - bounds.Width);
            bounds.Y = Math.Clamp(settings.ReminderY, area.Y, area.Y + area.Height - bounds.Height);
        }
        return bounds;
    }
    // Position within the widget monitor's work area, including negative monitor coordinates.
    internal static RectInt32 GetReminderBounds(RectInt32 area, string position, double widthDip, double heightDip, double scale)
    {
        int width = Math.Min(area.Width, (int)Math.Ceiling(widthDip * scale));
        int height = Math.Min(area.Height, (int)Math.Ceiling(heightDip * scale));
        int marginX = Math.Min(20, area.Width - width), marginY = Math.Min(20, area.Height - height);
        int left = area.X + marginX, right = area.X + area.Width - width - marginX;
        int top = area.Y + marginY, bottom = area.Y + area.Height - height - marginY;
        int x = position switch { "top-left" or "center-left" or "bottom-left" => left, "top-right" or "center-right" or "bottom-right" => right, _ => area.X + (area.Width - width) / 2 };
        int y = position switch { "top-left" or "top-center" or "top-right" => top, "bottom-left" or "bottom-center" or "bottom-right" => bottom, _ => area.Y + (area.Height - height) / 2 };
        return new RectInt32(x, y, width, height);
    }

    void CloseReminderPopup()
    {
        if (exiting || disposed)
        {
            var popup = reminderPopup;
            reminderPopup = null;
            refreshReminderPopup = null;
            try { popup?.Close(); } catch { }
            return;
        }
        reminderPopup?.AppWindow.Hide();
    }

    Task StartReminderAnimation()
    {
        if (IsRichPet(EffectivePetId)) return StartPolarReminder(reminderDue);
        reminderPetActive = true;
        petHoverTimer?.Stop();
        petAnimation?.PlayOnce();
        walkTimer.Stop();
        walkTimer.Start();
        return Task.CompletedTask;
    }


    async Task StartPolarReminder(int due)
    {
        if (exiting || disposed || !IsRichPet(EffectivePetId)) return;
        int revision = ++reminderAnimationRevision;
        CancelSlack(true);
        CancelPolarCoinAction(false);
        reminderPetActive = true;
        petHoverTimer?.Stop();
        petAnimation?.Stop();
        petAnimation?.ShowPoster();
        reminderAnimation?.Dispose(); reminderAnimation = null;
        walkTimer.Stop(); walkTimer.Start();
        // Each reminder owns the shared pet image until its display period ends.
        bool water = (due & 1) != 0, walk = (due & 2) != 0;
        if (water && walk)
        {
            var stretch = await PlayPolarPhase(true, revision).ConfigureAwait(false);
            if (stretch == null) return;
            await Task.Delay(stretch.Value).ConfigureAwait(false);
            if (exiting || disposed || revision != reminderAnimationRevision || !IsRichPet(EffectivePetId) || DateTime.Now >= reminderUntil) return;
            await PlayPolarPhase(false, revision).ConfigureAwait(false);
            return;
        }
        await PlayPolarPhase(water, revision).ConfigureAwait(false);
    }

    async Task<TimeSpan?> PlayPolarPhase(bool stretch, int revision)
    {
        string file = stretch ? "polar-bear-stretch.frames.br" : "polar-bear-cup-walk.frames.br";
        try
        {
            var animation = await PetAnimationPlayer.LoadAsync(stretch ? pet : waterPetOverlay, Path.Combine(AppContext.BaseDirectory, "assets", file), petAnimationLoads.Token).ConfigureAwait(false);
            var duration = animation.Duration;
            if (!DispatcherQueue.TryEnqueue(() =>
            {
                if (exiting || disposed || revision != reminderAnimationRevision || EffectivePetId != "polar-bear" || DateTime.Now >= reminderUntil)
                { animation.Dispose(); return; }
                reminderAnimation?.Dispose();
                reminderAnimation = animation;
                animation.ShowPoster();
                if (!stretch) { pet.Opacity = 0; waterPetOverlay.Visibility = Visibility.Visible; UpdateWaterOverlayBounds(); }
                animation.PlayOnce();
                GlassProfile.Event("pet-reminder " + (stretch ? "stretch" : "cup-walk"));
            })) { animation.Dispose(); return null; }
            return duration;
        }
        catch (OperationCanceledException) { return null; }
        catch (Exception ex) when (ex is IOException || ex is InvalidDataException || ex is UnauthorizedAccessException || ex is InvalidOperationException || ex is OverflowException || ex is COMException)
        { Debug.WriteLine("北极熊提醒动画无法载入：" + ex.Message); GlassProfile.Event("pet-reminder-error " + ex.GetType().Name); return null; }
    }

    void UpdateWaterOverlayBounds()
    {
        if (waterPetOverlay.Visibility != Visibility.Visible || disposed || pet.ActualWidth <= 0 || pet.ActualHeight <= 0) return;
        try
        {
            // The idle asset is square, centered within the taller Image. The
            // 4:3 water canvas contains that square in its rightmost 3/4.
            double side = Math.Min(pet.ActualWidth, pet.ActualHeight);
            var origin = pet.TransformToVisual(surface).TransformPoint(new Point((pet.ActualWidth - side) / 2, (pet.ActualHeight - side) / 2));
            double width = side * 4 / 3, left = origin.X + side - width, top = origin.Y;
            if (!double.IsFinite(left) || !double.IsFinite(top)) return;
            if (!double.IsFinite(waterPetOverlay.Width) || Math.Abs(waterPetOverlay.Width - width) > .01) waterPetOverlay.Width = width;
            if (!double.IsFinite(waterPetOverlay.Height) || Math.Abs(waterPetOverlay.Height - side) > .01) waterPetOverlay.Height = side;
            var margin = waterPetOverlay.Margin;
            if (Math.Abs(margin.Left - left) > .01 || Math.Abs(margin.Top - top) > .01)
                waterPetOverlay.Margin = new Thickness(left, top, 0, 0);
        }
        catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex))
        { Debug.WriteLine("喝水动画位置更新失败：" + ex.Message); }
    }

    void EndPolarReminder()
    {
        reminderAnimationRevision++;
        reminderPetActive = false;
        reminderDue = 0;
        var animation = reminderAnimation;
        reminderAnimation = null;
        animation?.Dispose();
        waterPetOverlay.Visibility = Visibility.Collapsed; waterPetOverlay.Source = null; pet.Opacity = 1;
        if (petAnimation != null)
        {
            petAnimation.ResetIdle();
            UpdatePetHoverMonitor();
        }
        else
        {
            LoadPet();
        }
        GlassProfile.Event("pet-reminder-reset");
    }

    void UpdateAppearance()
    {
        long appearanceStarted = GlassProfile.Timestamp();
        double layoutMs = 0;
        if (analysisRegionsDirty)
        {
            long layoutStarted = GlassProfile.Timestamp();
            UpdateAnalysisRegions();
            layoutMs = GlassProfile.Ms(layoutStarted);
        }
        double textTarget;
        double glassTarget;
        if (settings.AutomaticAppearance)
        {
            if (desktopSource.IsReady)
            {
                double textLight = desktopSource.TextRegionLuminance ?? desktopSource.TextLuminance;
                textTarget = textLight < .51 ? 1 : textLight > .60 ? 0 : textAppearanceInitialized ? textTargetTone : textLight < .55 ? 1 : 0;
                double light = desktopSource.Luminance;
                glassTarget = light < .51 ? 1 : light > .60 ? 0 : glassAppearanceInitialized ? glassTargetTone : light < .55 ? 1 : 0;
            }
            else
            {
                double sysDark = SystemTheme.IsDark() ? 1.0 : 0.0;
                textTarget = sysDark;
                glassTarget = sysDark;
            }
        }
        else
        {
            glassTarget = settings.NightMode ? 1.0 : 0.0;
            if (desktopSource.IsReady)
            {
                // Both manual materials stay fixed, but the outer heading
                // follows the background so it stays readable on any wallpaper.
                double textLight = desktopSource.TextRegionLuminance ?? desktopSource.TextLuminance;
                textTarget = textLight < .51 ? 1 : textLight > .60 ? 0 : textAppearanceInitialized ? textTargetTone : textLight < .55 ? 1 : 0;
            }
            else textTarget = SystemTheme.IsDark() ? 1.0 : 0.0;
        }

        if (!textAppearanceInitialized)
        {
            textAppearanceInitialized = true;
            lightness = textFromTone = textTargetTone = textTarget;
        }
        else if (textTarget != textTargetTone)
        {
            if (!desktopSource.IsReady)
            {
                lightness = textFromTone = textTargetTone = textTarget;
                textAppearanceClock.Reset();
            }
            else
            {
                UpdateTextTransition();
                textFromTone = lightness; textTargetTone = textTarget;
                textAppearanceClock.Restart();
            }
        }
        UpdateTextTransition();

        // The inner stats/wish card keeps the day/night material; only the text
        // ink follows the background.
        if (settings.AutomaticAppearance)
        {
            if (desktopSource.IsReady && desktopSource.StatsDark is bool dark) statsDark = dark;
            else if (!desktopSource.IsReady && !statsAppearanceInitialized) statsDark = textTarget > .5;
        }
        else statsDark = settings.NightMode;
        double targetTone = statsDark ? 1 : 0;
        if (!statsAppearanceInitialized)
        {
            statsAppearanceInitialized = true;
            statsTone = statsFromTone = statsTargetTone = targetTone;
        }
        else if (targetTone != statsTargetTone)
        {
            if (!desktopSource.IsReady)
            {
                statsTone = statsFromTone = statsTargetTone = targetTone;
                statsAppearanceClock.Reset();
            }
            else
            {
                UpdateStatsTransition();
                statsFromTone = statsTone; statsTargetTone = targetTone;
                statsAppearanceClock.Restart();
            }
        }
        UpdateStatsTransition();
        bool showStatsCard = EffectiveShowStatsCard;
        Brush statsBrush = !showStatsCard
            ? transparentStatsBrush
            : (string.IsNullOrEmpty(LiquidGlassWinUI.LiquidGlassBrush.LastError) ? statsGlass : statsBackground);
        if (stats.Background != statsBrush) stats.Background = statsBrush;

        bool glassReady = string.IsNullOrEmpty(LiquidGlassWinUI.LiquidGlassBrush.LastError) && desktopSource.IsReady;
        var expBg = glassReady ? (Brush)glass.Brush : glassFallback;
        if (backdropCard.Background != expBg) backdropCard.Background = expBg;
        // Let the LiquidGlass optical shader own the bevel/Fresnel rim when ready;
        // only draw a fallback border while capture is unavailable.
        var fallbackBorder = glassReady ? new Thickness(0) : new Thickness(1);
        if (backdropCard.BorderThickness != fallbackBorder)
        {
            backdropCard.BorderThickness = fallbackBorder;
            backdropCard.BorderBrush = glassReady ? null : new SolidColorBrush(Windows.UI.Color.FromArgb(60, 255, 255, 255));
        }
        if (!glassReady && backdropCard.CornerRadius.TopLeft != 0)
            backdropCard.CornerRadius = new CornerRadius(0);

        // Manual modes only dye the glass when the wallpaper fights the chosen
        // palette; automatic mode stays pure optical glass.
        double tintTarget = 0;
        // Manual night uses a charcoal tint; day stays clear frost.
        if (!settings.AutomaticAppearance && settings.NightMode) tintTarget = .5;
        // Manual day is a clear frost, manual night a smoked frost: both diffuse
        // the wallpaper instead of switching material with the background.
        double blurTarget = !settings.AutomaticAppearance ? 6 : 0;
        if (Math.Abs(glass.Brush.BlurAmount - blurTarget) > .01) glass.Brush.BlurAmount = blurTarget;
        if (!glassAppearanceInitialized)
        {
            glassAppearanceInitialized = true;
            glassTone = glassFromTone = glassTargetTone = glassTarget;
            glassTint = glassFromTint = glassTargetTint = tintTarget;
        }
        else if (glassTarget != glassTargetTone || tintTarget != glassTargetTint)
        {
            if (!desktopSource.IsReady)
            {
                glassTone = glassFromTone = glassTargetTone = glassTarget;
                glassTint = glassFromTint = glassTargetTint = tintTarget;
                glassAppearanceClock.Reset();
            }
            else
            {
                UpdateGlassTransition();
                glassFromTone = glassTone; glassTargetTone = glassTarget;
                glassFromTint = glassTint; glassTargetTint = tintTarget;
                glassAppearanceClock.Restart();
            }
        }
        UpdateGlassTransition();

        // Defer heavy XAML RequestedTheme tree rebuilds until drag ends, and debounce stationary rapid video/window flips.
        if (!isDragging)
        {
            var theme = glassTarget > .5 ? ElementTheme.Dark : ElementTheme.Light;
            long nowThemeMs = elapsed.ElapsedMilliseconds;
            if (surface.RequestedTheme != theme &&
                (!settings.AutomaticAppearance || nowThemeMs - lastRequestedThemeSwitchAt >= 650))
            {
                lastRequestedThemeSwitchAt = nowThemeMs;
                surface.RequestedTheme = theme;
                UiTypography.Apply(surface, theme == ElementTheme.Dark);
                countdownStream?.SyncSlimMetrics(theme == ElementTheme.Dark);
                fittedCaptionText = null;
                FitCaptionToColumn();
                FitCountdownToColumn();
            }
            if (hostSurface.RequestedTheme != theme && surface.RequestedTheme == theme)
                hostSurface.RequestedTheme = theme;
        }
        if (desktopSource.NeedsAnimation?.Invoke() == true) desktopSource.WakeRendering();
        GlassProfile.Appearance(GlassProfile.Ms(appearanceStarted), layoutMs, 0, 0,
            textTarget, glassTarget, statsDark, settings.AutomaticAppearance);
    }

    bool UsesCelestialLightHeading()
    {
        if (lightness >= 0.5 || koi3DRenderer != null) return false;
        int activeEff = shopEffectPreview ?? privacy.SelectedEffect;
        if (activeEff is not (25 or 26)) return false;
        if (!shopEffectPreview.HasValue && !privacy.EffectUnlocked(activeEff)) return false;
        return privacy.GetEffectParameters(activeEff).Opacity >= 40;
    }

    void UpdateAnalysisRegions()
    {
        if (!analysisRegionsDirty) return;
        if (caption.ActualWidth <= 0 || countdown.ActualWidth <= 0) return;
        var a = caption.TransformToVisual(surface).TransformPoint(new Point(0, 0));
        var b = countdown.TransformToVisual(surface).TransformPoint(new Point(0, 0));
        double dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
        double left = Math.Min(a.X, b.X), top = Math.Min(a.Y, b.Y);
        double right = Math.Max(a.X + caption.ActualWidth, b.X + countdown.ActualWidth);
        double bottom = Math.Max(a.Y + caption.ActualHeight, b.Y + countdown.ActualHeight);
        int textX = (int)Math.Floor(left * dpi), textY = (int)Math.Floor(top * dpi);
        int textW = (int)Math.Ceiling((right - left) * dpi), textH = (int)Math.Ceiling((bottom - top) * dpi);
        int statsX = 0, statsY = 0, statsW = 0, statsH = 0;
        if (stats.ActualWidth > 0 && stats.ActualHeight > 0)
        {
            var origin = stats.TransformToVisual(surface).TransformPoint(new Point(0, 0));
            statsX = (int)Math.Round(origin.X * dpi); statsY = (int)Math.Round(origin.Y * dpi);
            statsW = (int)Math.Round(stats.ActualWidth * dpi); statsH = (int)Math.Round(stats.ActualHeight * dpi);
        }
        desktopSource.SetAnalysisRegions(textX, textY, textW, textH, statsX, statsY, statsW, statsH);
        analysisRegionsDirty = false;
    }

    void UpdateGlassTransition()
    {
        if (disposed || !glassAppearanceInitialized) return;
        double progress = glassAppearanceClock.IsRunning && uiSettings.AnimationsEnabled ? Math.Clamp(glassAppearanceClock.Elapsed.TotalMilliseconds / 320, 0, 1) : 1;
        double eased = progress * progress * (3 - 2 * progress);
        glassTone = glassFromTone + (glassTargetTone - glassFromTone) * eased;
        glassTint = glassFromTint + (glassTargetTint - glassFromTint) * eased;
        if (progress >= 1) glassAppearanceClock.Stop();
        const double darkGlassTint = 24;
        double tintRGB = 255 + (darkGlassTint - 255) * glassTone;
        if (Math.Abs(glass.Brush.TintR - tintRGB) > .5) glass.Brush.TintR = glass.Brush.TintG = glass.Brush.TintB = tintRGB;
        if (Math.Abs(glass.Brush.TintA - glassTint) > .001) glass.Brush.TintA = glassTint;
        var fallback = Windows.UI.Color.FromArgb(200, (byte)Math.Round(245 - 205 * glassTone), (byte)Math.Round(245 - 205 * glassTone), (byte)Math.Round(248 - 204 * glassTone));
        if (glassFallback.Color != fallback) glassFallback.Color = fallback;
        glass.UpdateInteraction(uiSettings.AnimationsEnabled);
        if (Math.Abs(statsGlass.GlareAngle - glass.Brush.GlareAngle) > .01) statsGlass.GlareAngle = glass.Brush.GlareAngle;
        double innerGlare = glass.Brush.GlareFactor * .5;
        if (Math.Abs(statsGlass.GlareFactor - innerGlare) > .005) statsGlass.GlareFactor = innerGlare;
    }

    void UpdateTextTransition()
    {
        if (disposed || !textAppearanceInitialized) return;
        double progress = textAppearanceClock.IsRunning && uiSettings.AnimationsEnabled ? Math.Clamp(textAppearanceClock.Elapsed.TotalMilliseconds / 320, 0, 1) : 1;
        double eased = progress * progress * (3 - 2 * progress);
        lightness = textFromTone + (textTargetTone - textFromTone) * eased;
        if (progress >= 1) textAppearanceClock.Stop();
        byte channel = (byte)Math.Round(20 + 235 * lightness);
        var color = Windows.UI.Color.FromArgb(255, channel, channel, channel);
        if (foreground.Color != color) foreground.Color = color;
        bool celestialWhite = UsesCelestialLightHeading();
        var headingColor = celestialWhite ? Colors.White : color;
        if (headingForeground.Color != headingColor) headingForeground.Color = headingColor;
        bool rich3DEffect = ambientEffectKind is Koi3DShopEffect or 13 or 25 or 26;
        if (celestialWhite)
        {
            captionStream.SetSoftShadow(0.75f, 5.5f, 1.0f);
            countdownStream.SetSoftShadow(0.82f, 7.5f, 1.2f);
        }
        else if (rich3DEffect)
        {
            // Subtle glass-surface text separation so countdown stays razor-sharp when bright 3D koi swim behind digits
            float lift = lightness >= 0.45 ? 1.0f : 0.48f;
            captionStream.SetSoftShadow(0.32f * lift, 4.5f, 0.8f);
            countdownStream.SetSoftShadow(0.46f * lift, 6.0f, 1.0f);
        }
        else
        {
            captionStream.SetSoftShadow(0f);
            countdownStream.SetSoftShadow(0f);
        }
        var ringColor = Windows.UI.Color.FromArgb(255, (byte)Math.Round(154 + 46 * lightness), (byte)Math.Round(126 + 55 * lightness), (byte)Math.Round(67 + 67 * lightness));
        if (coinScoreRingAccent.Color != ringColor) coinScoreRingAccent.Color = ringColor;
    }

    void UpdateStatsTransition()
    {
        if (disposed || !statsAppearanceInitialized) return;
        double progress = statsAppearanceClock.IsRunning && uiSettings.AnimationsEnabled ? Math.Clamp(statsAppearanceClock.Elapsed.TotalMilliseconds / 320, 0, 1) : 1;
        double eased = progress * progress * (3 - 2 * progress);
        statsTone = statsFromTone + (statsTargetTone - statsFromTone) * eased;
        if (progress >= 1) statsAppearanceClock.Stop();
        byte Mix(double light, double dark) => (byte)Math.Round(light + (dark - light) * statsTone);
        // Match top celestial white-text + soft-shadow style in light mode so top & bottom stay 100% unified.
        bool showStatsCard = EffectiveShowStatsCard;
        bool celestialWhite = UsesCelestialLightHeading();
        double statsInkLevel = celestialWhite ? 1.0 : (showStatsCard && statsTone > 0.5 ? Math.Max(lightness, statsTone) : lightness);
        byte inkTone = (byte)Math.Round(20 + 235 * statsInkLevel);
        var ink = Windows.UI.Color.FromArgb(255, inkTone, inkTone, inkTone);
        if (statsForeground.Color != ink) statsForeground.Color = ink;
        bool rich3DStats = ambientEffectKind is Koi3DShopEffect or 13 or 25 or 26;
        float stats3DAlpha = rich3DStats ? (lightness >= 0.45 ? 0.40f : 0.18f) : 0f;
        foreach (var (host, isValue) in statShadowHosts)
            host.SetSoftShadow(celestialWhite ? (isValue ? 0.80f : 0.72f) : (isValue ? stats3DAlpha : stats3DAlpha * 0.82f), isValue ? 6.5f : 5.0f, 1.0f);
        // The eye sits on the stats card, so derive its chip tone from the card
        // (light card -> dark chip, black card -> light chip), not the outer ink.
        byte eyeTone = (byte)Math.Round(20 + 235 * (showStatsCard ? statsTone : (celestialWhite ? 1.0 : lightness)));
        if (eyeGlass.GradientStops.Count == 0)
        {
            foreach (var brush in new[] { eyeGlass, eyeHoverGlass, eyePressedGlass })
            {
                brush.Center = new Windows.Foundation.Point(.5, .5);
                brush.GradientOrigin = new Windows.Foundation.Point(.5, .5);
                brush.RadiusX = .5;
                brush.RadiusY = .5;
                foreach (double offset in new[] { 0d, .45, .7, .88, 1d })
                    brush.GradientStops.Add(new GradientStop { Offset = offset });
            }
        }
        // Long feathered fade with no rim, matching the settings arrows.
        void SetEyeChip(RadialGradientBrush brush, byte a0, byte a1, byte a2, byte a3)
        {
            brush.GradientStops[0].Color = Windows.UI.Color.FromArgb(a0, eyeTone, eyeTone, eyeTone);
            brush.GradientStops[1].Color = Windows.UI.Color.FromArgb(a1, eyeTone, eyeTone, eyeTone);
            brush.GradientStops[2].Color = Windows.UI.Color.FromArgb(a2, eyeTone, eyeTone, eyeTone);
            brush.GradientStops[3].Color = Windows.UI.Color.FromArgb(a3, eyeTone, eyeTone, eyeTone);
            brush.GradientStops[4].Color = Windows.UI.Color.FromArgb(0, eyeTone, eyeTone, eyeTone);
        }
        SetEyeChip(eyeGlass, 20, 18, 13, 6);
        SetEyeChip(eyeHoverGlass, 34, 30, 21, 10);
        SetEyeChip(eyePressedGlass, 46, 41, 29, 14);
        double tintStrength = 1 - .75 * (1 - statsTone) * lightness;
        var tint = celestialWhite
            ? Windows.UI.Color.FromArgb(148, 28, 34, 48)
            : Windows.UI.Color.FromArgb((byte)Math.Round(210 * tintStrength), Mix(245, 34), Mix(245, 36), Mix(248, 42));
        if (statsBackground.Color != tint) statsBackground.Color = tint;
        if (statsGlass.FallbackColor != tint) statsGlass.FallbackColor = tint;
        if (Math.Abs(statsGlass.TintR - tint.R) > .5) { statsGlass.TintR = tint.R; statsGlass.TintG = tint.G; statsGlass.TintB = tint.B; }
        double alpha = celestialWhite ? 0.16 : (.42 - .06 * statsTone) * tintStrength;
        if (Math.Abs(statsGlass.TintA - alpha) > .001) statsGlass.TintA = alpha;
    }

    void PopEyeButton()
    {
        if (disposed || !uiSettings.AnimationsEnabled) return;
        var visual = Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(earningsEye);
        visual.CenterPoint = new System.Numerics.Vector3((float)earningsEye.ActualWidth / 2, (float)earningsEye.ActualHeight / 2, 0);
        var spring = visual.Compositor.CreateSpringVector3Animation();
        spring.DampingRatio = .32f;
        spring.Period = TimeSpan.FromMilliseconds(220);
        spring.InitialValue = new System.Numerics.Vector3(1.18f, 1.18f, 1);
        spring.FinalValue = new System.Numerics.Vector3(1, 1, 1);
        visual.StartAnimation("Scale", spring);
    }

    async Task<bool> RevealSalary(XamlRoot root)
    {
        var promptTheme = settings.AutomaticAppearance
            ? (SystemTheme.IsDark() ? ElementTheme.Dark : ElementTheme.Light)
            : (settings.NightMode ? ElementTheme.Dark : ElementTheme.Light);
        bool unlocked = await PrivacyPrompts.UnlockAsync(root, privacy, promptTheme);
        if (exiting || disposed) return false;
        decimal storedSalary = privacy.LoadSalary();
        if (settings.Salary != storedSalary) { settings.Salary = storedSalary; HideSalary(); }
        if (!unlocked) return false;
        settings.HideAmount = false; settings.Salary = privacy.LoadSalary(); revealedUntil = settings.AmountVisibleSeconds == 0 ? DateTime.MaxValue : DateTime.Now.AddSeconds(settings.AmountVisibleSeconds); Refresh(); return true;
    }

    void ToggleSalaryLayout()
    {
        if (exiting || disposed) return;
        if (isDragging) EndDrag(null);
        StopPetTransition();
        StopStealthTransition();
        if (scalePreviewHostActive)
        {
            EndScalePreviewHost();
            double curDpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
            int curW = (int)Math.Ceiling(WidgetLogicalWidth * curDpi * PhysicalScale);
            int curH = (int)Math.Ceiling(WidgetLogicalHeight * curDpi * PhysicalScale);
            EnsureRenderEraseMonitor();
            SetRenderGeometry(curW, curH, curDpi, PhysicalScale);
            native.Resize(new SizeInt32(curW, curH));
            ClearTransparentHostBackground();
            UpdateRenderViewport();
        }
        layoutStartProgress = layoutTransitionActive ? layoutProgress : settings.ShowSalaryLayout ? 1 : 0;
        layoutStartWidth = layoutHostActive ? layoutCurrentWidth : native.Size.Width;
        layoutStartX = layoutHostActive ? layoutCurrentX : native.Position.X;
        settings.ShowSalaryLayout = !settings.ShowSalaryLayout;
        if (!settings.ShowSalaryLayout) settings.HideAmount = true;
        shownWidgetWidth = 368;
        layoutTransitionActive = uiSettings.AnimationsEnabled;
        layoutProgress = layoutStartProgress;
        layoutFrameCount = 0; layoutLastFrameAt = 0;
        // Refresh calculates the target geometry without resizing during the transition.
        Refresh();
        if (GlassProfile.Enabled)
            GlassProfile.Event($"layout-toggle show={settings.ShowSalaryLayout} startProgress={layoutStartProgress:F3} startWidth={layoutStartWidth} target={layoutTargetWidth}");
        if (layoutTransitionActive)
        {
            var area = DisplayArea.GetFromPoint(new PointInt32(layoutStartX + layoutStartWidth / 2, native.Position.Y + native.Size.Height / 2), DisplayAreaFallback.Nearest).WorkArea;
            layoutTargetX = Math.Clamp(layoutStartX, area.X, Math.Max(area.X, area.X + area.Width - layoutTargetWidth));
            settings.X = layoutTargetX;
            try
            {
                BeginLayoutHost();
                layoutTransitionClock.Restart(); UpdateLayoutTransition();
                CompositionTarget.Rendering -= AnimateLayoutTransition;
                if (layoutTransitionActive) CompositionTarget.Rendering += AnimateLayoutTransition;
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex.Message);
                layoutTransitionActive = false; layoutTransitionClock.Stop(); CompositionTarget.Rendering -= AnimateLayoutTransition;
                if (!statsWishMode) salaryArea.Opacity = 1;
                FinishLayoutHost(); Refresh();
            }
        }
        Save();
    }

    void RunSmokeLayoutCycle()
    {
        int ticks = 0;
        GlassProfile.Event("smoke-layout-start");
        cycleTimer = DispatcherQueue.CreateTimer();
        cycleTimer.Interval = TimeSpan.FromMilliseconds(1000);
        cycleTimer.Tick += (_, __) =>
        {
            if (disposed || exiting || ++ticks > 20) { cycleTimer.Stop(); GlassProfile.Event("smoke-layout-end"); return; }
            ToggleSalaryLayout();
        };
        cycleTimer.Start();
    }

    void RunSmokeScaleCycle()
    {
        int step = 0;
        GlassProfile.Event("smoke-scale-start");
        cycleTimer = DispatcherQueue.CreateTimer();
        cycleTimer.Interval = TimeSpan.FromMilliseconds(smokeScaleFast ? 5 : 33);
        cycleTimer.Tick += (_, __) =>
        {
            if (disposed || exiting || ++step > 240) { cycleTimer.Stop(); GlassProfile.Event("smoke-scale-end"); return; }
            PreviewScale(1.125 + 0.375 * Math.Sin(step * Math.PI * 4 / 240.0));
        };
        cycleTimer.Start();
    }

    void AnimateLayoutTransition(object? sender, object args)
    {
        try { UpdateLayoutTransition(); }
        catch (Exception ex)
        {
            App.RecordFailure(ex);
            if (!disposed) CompleteLayoutTransition();
        }
        if (!layoutTransitionActive || disposed) CompositionTarget.Rendering -= AnimateLayoutTransition;
    }

    void UpdateLayoutTransition()
    {
        if (!layoutTransitionActive || disposed) return;
        long frameStarted = GlassProfile.Timestamp();
        int unionLeft = Math.Min(layoutStartX, layoutTargetX);
        int unionWidth = Math.Max(layoutStartX + layoutStartWidth, layoutTargetX + layoutTargetWidth) - unionLeft;
        bool holdingReveal = layoutFrameCount < 2;
        if (!holdingReveal && layoutWaitingBackdrop)
        {
            bool unionCovered = desktopSource.AtlasCovers(unionLeft + layoutInsetX, native.Position.Y + layoutInsetY,
                Math.Max(1, unionWidth - layoutInsetWidth), Math.Max(1, layoutTargetHeight - layoutInsetHeight));
            if (unionCovered || layoutTransitionClock.Elapsed.TotalMilliseconds >= 90.0)
            {
                layoutWaitingBackdrop = false;
                layoutTransitionClock.Restart();
            }
            else
            {
                desktopSource.Capture();
                holdingReveal = true;
            }
        }
        double time = holdingReveal ? 0 : uiSettings.AnimationsEnabled ? Math.Clamp(layoutTransitionClock.Elapsed.TotalMilliseconds / 220, 0, 1) : 1;
        double eased = 1 - Math.Pow(1 - time, 3);
        layoutProgress = layoutStartProgress + ((settings.ShowSalaryLayout ? 1 : 0) - layoutStartProgress) * eased;
        statsRow.ColumnDefinitions[2].Width = layoutProgress > 0 ? new GridLength(layoutProgress * 1.32, GridUnitType.Star) : new GridLength(0);
        if (!statsWishMode) salaryArea.Opacity = layoutProgress * layoutProgress;
        int width = (int)Math.Round(layoutStartWidth + (layoutTargetWidth - layoutStartWidth) * eased);
        int x = (int)Math.Round(layoutStartX + (layoutTargetX - layoutStartX) * eased);
        layoutCurrentWidth = width; layoutCurrentX = x;
        if (x != native.Position.X)
        {
            layoutHostX = x;
            SetWindowPos(hwnd, IntPtr.Zero, x, native.Position.Y, 0, 0, 0x0015 /* SWP_NOSIZE | SWP_NOZORDER | SWP_NOACTIVATE */);
        }
        double dpi = Math.Max(96u, GetDpiForWindow(hwnd)) / 96.0;
        int renderWidth = Math.Max(1, width - layoutInsetWidth);
        int renderHeight = Math.Max(1, layoutTargetHeight - layoutInsetHeight);
        bool sizeChanged = surface.Width != renderWidth / dpi || surface.Height != renderHeight / dpi;
        surface.Width = renderWidth / dpi; surface.Height = renderHeight / dpi;
        card.Width = surface.Width; card.Height = surface.Height;
        UpdateCompositionClip();
        // Resolve XAML sizing (including the glass brush's size-dependent geometry)
        // before widening the native outline into the newly visible pixels.
        if (sizeChanged) surface.UpdateLayout();
        desktopSource.UpdateVisualBounds(x + layoutInsetX, native.Position.Y + layoutInsetY, renderWidth, renderHeight);
        bool covered = desktopSource.AtlasCovers(x + layoutInsetX, native.Position.Y + layoutInsetY, renderWidth, renderHeight);
        bool published = desktopSource.SynchronizeVisualFrame();
        // Keep the initial native outline through two render submissions, matching
        // scale preview's reveal guard; UpdateLayout alone has not presented XAML.
        if (layoutFrameCount == 2)
        {
            UpdateLayoutHostClip(x, layoutHostWidth);
            if (!layoutWaitingBackdrop) layoutTransitionClock.Restart();
        }
        layoutFrameCount++;
        if (GlassProfile.Enabled)
        {
            double interval = layoutLastFrameAt == 0 ? 0 : GlassProfile.Ms(layoutLastFrameAt);
            layoutLastFrameAt = GlassProfile.Timestamp();
            GlassProfile.Event($"layout-frame p={layoutProgress:F3} ui={GlassProfile.Ms(frameStarted):F2} int={interval:F2} w={width} h={renderHeight} target={layoutTargetWidth} covered={(covered ? 1 : 0)} published={(published ? 1 : 0)}");
        }
        // Keep the native region stable; the composed clip owns the animated edge.
        if (time >= 1) CompleteLayoutTransition();
    }

    void BeginLayoutHost()
    {
        EnsureRenderEraseMonitor();
        if (!layoutHostActive)
        {
            if (!desktopSource.TryGetHostRenderBounds(out int x, out int y, out int width, out int height))
                throw new InvalidOperationException("无法读取布局视口。");
            layoutInsetX = x - native.Position.X; layoutInsetY = y - native.Position.Y;
            layoutInsetWidth = native.Size.Width - width; layoutInsetHeight = native.Size.Height - height;
        }
        layoutHostActive = true;
        layoutCurrentX = layoutStartX; layoutCurrentWidth = layoutStartWidth;
        layoutHostX = layoutStartX;
        layoutHostWidth = Math.Max(layoutStartWidth, layoutTargetWidth);
        int unionLeft = Math.Min(layoutStartX, layoutTargetX);
        int unionWidth = Math.Max(layoutStartX + layoutStartWidth, layoutTargetX + layoutTargetWidth) - unionLeft;
        // Keep HWND X pinned at layoutStartX on frame 0 (zero 1-frame jump vs XAML!) and only grow width if needed.
        // At the right screen edge, UpdateLayoutTransition glides X leftward in lockstep via SWP_NOSIZE SetWindowPos.
        layoutClipLeft = int.MinValue; layoutClipWidth = -1;
        if (native.Size.Width != layoutHostWidth || native.Size.Height != layoutTargetHeight)
        {
            native.Resize(new SizeInt32(layoutHostWidth, layoutTargetHeight));
            ClearTransparentHostBackground();
        }
        surface.RenderTransform = null;
        // Pre-capture the full on-screen union rectangle (including leftward expansion at the right screen edge)
        // so frames 1..N never stutter waiting for uncaptured desktop pixels.
        desktopSource.BeginVisualDrag(unionLeft + layoutInsetX, native.Position.Y + layoutInsetY,
            Math.Max(1, unionWidth - layoutInsetWidth), Math.Max(1, layoutTargetHeight - layoutInsetHeight));
        layoutWaitingBackdrop = layoutTargetWidth > layoutStartWidth;
        // Keep the exposed spare area clipped to the card until XAML has presented the first animated frame.
        UpdateLayoutHostClip(layoutStartX, layoutStartWidth);
        if (GlassProfile.Enabled)
            GlassProfile.Event($"layout-host x={layoutHostX} w={layoutHostWidth} start={layoutStartX}:{layoutStartWidth} target={layoutTargetX}:{layoutTargetWidth} inset={layoutInsetX},{layoutInsetY}:{layoutInsetWidth},{layoutInsetHeight}");
        // WinUI installs its caption handler after activation; keep our spare-area hit test first.
        sessionMonitor?.Dispose();
        sessionMonitor = new WinUIEx.Messaging.WindowMessageMonitor(this);
        sessionMonitor.WindowMessageReceived += OnSessionChanged;
        sessionMonitor.WindowMessageReceived += OnLayoutHitTest;
        sessionMonitor.WindowMessageReceived += OnEraseBackground;
        sessionMonitor.WindowMessageReceived += OnActivityMessage;
        sessionMonitor.WindowMessageReceived += OnStealthHotkeyMessage;
        sessionMonitor.WindowMessageReceived += OnPetEnterKeyMessage;
    }

    void UpdateLayoutHostClip(int x, int width)
    {
        int left = x + layoutInsetX - layoutHostX;
        int renderWidth = Math.Max(1, width - layoutInsetWidth);
        if (left == layoutClipLeft && renderWidth == layoutClipWidth) return;
        int top = layoutInsetY;
        int renderHeight = Math.Max(1, layoutTargetHeight - layoutInsetHeight);
        int diameter = (int)Math.Round(72 * pixelScale);
        const int guard = 4;
        SetProp(hwnd, "OffWorkWidget.GlassDiameterPx", new IntPtr(diameter));
        SetProp(hwnd, "OffWorkWidget.GlassGuardPx", new IntPtr(guard));
        IntPtr region = CreateContentRegion(left, top, left + renderWidth, top + renderHeight, diameter, guard);
        if (region == IntPtr.Zero) return;
        if (SetWindowRgn(hwnd, region, false) == 0) DeleteObject(region);
        else
        {
            surfaceClipBounds = null;
            layoutClipLeft = left; layoutClipWidth = renderWidth;
            ClearTransparentHostBackground();
        }
    }

    void FinishLayoutHost()
    {
        if (!layoutHostActive) return;
        layoutWaitingBackdrop = false;
        // The whole maximum rectangle was initialized before animation; skip redundant MoveAndResize when already exact.
        if (native.Position.X != layoutTargetX || native.Size.Width != layoutTargetWidth || native.Size.Height != layoutTargetHeight)
            native.MoveAndResize(new RectInt32(layoutTargetX, native.Position.Y, layoutTargetWidth, layoutTargetHeight));
        desktopSource.EndVisualDrag();
        surface.RenderTransform = null;
        layoutHostActive = false;
        UpdateRenderViewport();
    }

    void CompleteLayoutTransition()
    {
        if (GlassProfile.Enabled)
            GlassProfile.Event($"layout-complete frames={layoutFrameCount} elapsed={layoutTransitionClock.Elapsed.TotalMilliseconds:F1} progress={layoutProgress:F3}");
        layoutTransitionActive = false; layoutTransitionClock.Stop(); CompositionTarget.Rendering -= AnimateLayoutTransition;
        if (!statsWishMode) salaryArea.Opacity = 1;
        FinishLayoutHost();
        Refresh();
        FitCaptionToColumn();
        FitCountdownToColumn();
    }

    void HideSalary() { if (exiting || disposed) return; settings.HideAmount = true; Refresh(); }

    static IntPtr CreateContentRegion(int left, int top, int right, int bottom, int diameter, int guard)
    {
        IntPtr rounded = CreateRoundRectRgn(left - guard, top - guard, right + guard, bottom + guard,
            diameter + guard * 2, diameter + guard * 2);
        if (rounded == IntPtr.Zero) return IntPtr.Zero;
        // Keep the rounded AA guard inside the real XAML viewport. The parent
        // HWND has a spare top row that XAML never paints; exposing it shows a
        // white native edge even when the entire XAML tree is transparent.
        IntPtr content = CreateRectRgn(left, top, right, bottom);
        if (content == IntPtr.Zero) { DeleteObject(rounded); return IntPtr.Zero; }
        try
        {
            if (CombineRgn(rounded, rounded, content, 1 /* RGN_AND */) == 0)
            { DeleteObject(rounded); return IntPtr.Zero; }
            return rounded;
        }
        finally { DeleteObject(content); }
    }

    void TryRegisterSessionNotifications()
    {
        if (disposed) return;
        nextSessionRegistrationAttempt = elapsed.Elapsed.TotalSeconds + 5;
        sessionNotificationRegistered = WTSRegisterSessionNotification(hwnd, 0);
    }

    void OnLayoutHitTest(object? sender, WinUIEx.Messaging.WindowMessageEventArgs args)
    {
        if ((!layoutHostActive && !scalePreviewHostActive) || args.Message.MessageId != 0x0084 /* WM_NCHITTEST */) return;
        long position = args.Message.LParam.ToInt64();
        double x = (short)(position & 0xffff) - (scalePreviewHostActive ? native.Position.X + scalePreviewInsetX : layoutCurrentX + layoutInsetX);
        double y = (short)((position >> 16) & 0xffff) - native.Position.Y - (scalePreviewHostActive ? scalePreviewInsetY : layoutInsetY);
        double width = Math.Max(1, scalePreviewHostActive ? scalePreviewWidth - scalePreviewInsetWidth : layoutCurrentWidth - layoutInsetWidth);
        double height = Math.Max(1, scalePreviewHostActive ? scalePreviewHeight - scalePreviewInsetHeight : layoutTargetHeight - layoutInsetHeight);
        double radius = Math.Min(36 * pixelScale, Math.Min(width, height) * .5);
        double dx = x - Math.Clamp(x, radius, width - radius);
        double dy = y - Math.Clamp(y, radius, height - radius);
        if (x < 0 || x >= width || y < 0 || y >= height || dx * dx + dy * dy > radius * radius)
        {
            args.Result = new IntPtr(-1); // HTTRANSPARENT: spare animation host is not interactive.
            args.Handled = true;
        }
    }

    void EnsureWidgetOnScreen()
    {
        if (disposed || exiting || isDragging) return;
        var pos = native.Position;
        var size = native.Size;
        if (size.Width <= 0 || size.Height <= 0) return;
        var area = DisplayArea.GetFromPoint(new PointInt32(pos.X + size.Width / 2, pos.Y + size.Height / 2), DisplayAreaFallback.Nearest).WorkArea;
        int x = Math.Clamp(pos.X, area.X, Math.Max(area.X, area.X + area.Width - size.Width));
        int y = Math.Clamp(pos.Y, area.Y, Math.Max(area.Y, area.Y + area.Height - size.Height));
        if (x != pos.X || y != pos.Y)
        {
            native.Move(new PointInt32(x, y));
            settings.X = x;
            settings.Y = y;
            Save(false);
        }
    }

    void OnSessionChanged(object? sender, WinUIEx.Messaging.WindowMessageEventArgs args)
    {
        if (args.Message.MessageId == 0x007E /* WM_DISPLAYCHANGE */ || args.Message.MessageId == 0x02E0 /* WM_DPICHANGED */)
        {
            if (args.Message.MessageId == 0x007E) ScreenCaptureExperiment.Release();
            desktopSource.NotifyDpiChanged();
            if (args.Message.MessageId == 0x007E) DispatcherQueue.TryEnqueue(EnsureWidgetOnScreen);
            return;
        }
        if (args.Message.MessageId == 0x0218 /* WM_POWERBROADCAST */)
        {
            long powerEvent = unchecked((long)args.Message.WParam);
            if (powerEvent == 4 /* PBT_APMSUSPEND */)
            {
                CompositorWindowCapture.ReleaseAll();
                ScreenCaptureExperiment.Release();
                DispatcherQueue.TryEnqueue(() => { if (!disposed && !exiting) desktopSource.Pause(); });
            }
            else if (powerEvent is 7 /* PBT_APMRESUMESUSPEND */ or 18 /* PBT_APMRESUMEAUTOMATIC */)
            {
                CompositorWindowCapture.ReleaseAll();
                ScreenCaptureExperiment.Release();
                DispatcherQueue.TryEnqueue(() =>
                {
                    if (disposed || exiting) return;
                    desktopSource.NotifyDpiChanged();
                    UpdateWindowSleepState(force: true);
                    if (!windowSleepPaused && !koi3DPausedGlass && IsWindowVisible(hwnd)) desktopSource.Resume();
                    Refresh();
                });
            }
            return;
        }
        if (args.Message.MessageId != 0x02B1) return;
        long change = unchecked((long)args.Message.WParam);
        Diag("session-change " + change);
        if (change is 1 or 2 or 3 or 4)
        {
            CompositorWindowCapture.ReleaseAll();
            ScreenCaptureExperiment.Release();
            DispatcherQueue.TryEnqueue(() => { if (!disposed && !exiting) desktopSource.NotifyDpiChanged(); });
        }
        else if (change is 7 or 8)
        {
            activitySessionLocked = change == 7;
            UpdateActivityRegistration();
            DispatcherQueue.TryEnqueue(() =>
            {
                if (activitySessionLocked) { EndDrag(null); HideSalary(); }
                UpdateWindowSleepState(force: true);
            });
        }
    }

    void Diag(string note) => App.RecordEvent("widget " + note);

    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr window, out uint processId);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr window, System.Text.StringBuilder name, int count);

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] static extern bool WTSRegisterSessionNotification(IntPtr window, uint flags);
    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)] static extern bool WTSUnRegisterSessionNotification(IntPtr window);

    void OpenSettings()
    {
        if (exiting || disposed) return;
        GlassProfile.Event("settings-opening");
        settingsOpenRequested = true;
        PrepareSettingsWindow();
        if (settingsBuildTimer != null) settingsBuildTimer.Interval = TimeSpan.FromMilliseconds(16);
        if (settingsBuild == null) ShowPreparedSettings();
    }

    void PrepareSettingsWindow()
    {
        if (settingsWindow != null || exiting || disposed) return;
        settingsBuildFailed = false;
        settingsWindow = new SettingsWindow(settings, privacy, ToggleSalaryLayout, HideSalary, next => {
            bool petChanged = NormalizePet(next.PetId) != NormalizePet(settings.PetId) || previewPetId != null;
            int prevAmountVisibleSeconds = settings.AmountVisibleSeconds;
            AppUpdateService.CopyUpdateState(settings, next);
            settings = next;
            if (!settings.HideAmount && settings.AmountVisibleSeconds != prevAmountVisibleSeconds)
            {
                revealedUntil = settings.AmountVisibleSeconds == 0
                    ? DateTime.MaxValue
                    : DateTime.Now.AddSeconds(settings.AmountVisibleSeconds);
            }
            updateService.UpdateSettingsReference(settings);
            ClearAppearancePreviewWake(); presentation.ClearAllPreviews();
            previewCustomGoal = null;
            previewWishes = null;
            ApplySettings(reloadPet: petChanged);
            Save();
        }, SetShopEffectPreview, PreviewScale, updateService, PreviewPet, PreviewStealthMode, () => ShowWelcomeGuide(markDismissedOnClose: false), PreviewCompactCardWithoutPet, PreviewShowStatsCard, TriggerKoi3DBirthCeremony, PingKoi3DFish, PreviewIdleTextOpacity, PreviewShowCoinJar, PreviewMinimalIdle, PreviewCustomGoal, PreviewWishes);
        settingsWindow.Closed += (s, e) =>
        {
            settingsBuildTimer?.Stop();
            settingsBuild?.Dispose();
            settingsBuild = null;
            settingsWindow = null;
            settingsOpenRequested = false;
            settingsShown = false;
            if (disposed || exiting) return;
            SetShopEffectPreview(null);
            if (previewPetId != null && !disposed && !exiting)
            {
                StopPetTransition();
                previewPetId = null;
                previewCompactCardWithoutPet = null;
                ApplyWidgetSize();
                LoadPet();
                Refresh();
            }
            ClearAppearancePreviewWake();
            if (presentation.PreviewMinimalIdleActive.HasValue) PreviewMinimalIdle(null);
            if (previewCustomGoal.HasValue) PreviewCustomGoal(null);
            if (previewWishes.HasValue) PreviewWishes(null);
            if (previewCompactCardWithoutPet.HasValue) PreviewCompactCardWithoutPet(null);
            if (previewShowStatsCard.HasValue) PreviewShowStatsCard(null);
            if (previewIdleTextOpacity.HasValue) PreviewIdleTextOpacity(null);
            if (previewShowCoinJar.HasValue) PreviewShowCoinJar(null);
            if (previewStealthMode.HasValue && !disposed && !exiting) PreviewStealthMode(null);
            if ((previewScale.HasValue || (scalePreviewHostActive && !petTransitionActive && !stealthTransitionActive)) && !disposed && !exiting)
            {
                scalePreviewThrottleTimer?.Stop();
                pendingScalePreview = null;
                previewScale = null;
                EndScalePreviewHost();
                ApplyWidgetSize();
                Refresh();
            }
            // A failed build must wait for a manual retry rather than repeatedly
            // constructing the same broken settings window in the background.
            if (!settingsBuildFailed) _ = Task.Delay(1500).ContinueWith(_ =>
            {
                if (!disposed && !exiting && !settingsBuildFailed)
                    DispatcherQueue.TryEnqueue(DispatcherQueuePriority.Low, () =>
                    {
                        if (!disposed && !exiting && !settingsBuildFailed) PrepareSettingsWindow();
                    });
            }, TaskScheduler.Default);
        };
        settingsBuild = settingsWindow.BuildContent();
        if (settingsBuildTimer == null)
        {
            settingsBuildTimer = DispatcherQueue.CreateTimer();
            settingsBuildTimer.Tick += (_, __) => AdvanceSettingsBuild();
        }
        settingsBuildTimer.Interval = TimeSpan.FromMilliseconds(settingsOpenRequested ? 16 : 55);
        settingsBuildTimer.Start();
    }

    void AdvanceSettingsBuild()
    {
        if (disposed || exiting || settingsWindow == null || settingsBuild == null)
        {
            settingsBuildTimer?.Stop();
            settingsBuild?.Dispose();
            settingsBuild = null;
            return;
        }
        // Defer background settings pre-build chunks while actively dragging the widget.
        if (isDragging && !settingsOpenRequested) return;
        try
        {
            if (settingsBuild.MoveNext()) return;
        }
        catch (Exception ex)
        {
            App.RecordFailure(ex);
            settingsBuildFailed = true;
            settingsBuildTimer?.Stop();
            var failedBuild = settingsBuild;
            settingsBuild = null;
            var failedWindow = settingsWindow;
            settingsWindow = null;
            settingsOpenRequested = false;
            settingsShown = false;
            try { failedBuild?.Dispose(); }
            catch (Exception cleanupError) { App.RecordFailure(cleanupError); }
            try { failedWindow?.Close(); }
            catch (Exception cleanupError) { App.RecordFailure(cleanupError); }
            return;
        }
        settingsBuild.Dispose();
        settingsBuild = null;
        settingsBuildTimer?.Stop();
        GlassProfile.Event("settings-ready");
        if (settingsOpenRequested) ShowPreparedSettings();
    }

    void ShowPreparedSettings()
    {
        if (settingsWindow == null || exiting || disposed) return;
        settingsOpenRequested = false;
        if (!settingsShown)
        {
            settingsShown = true;
            settingsWindow.RefreshMouseClickThrough(settings.MouseClickThrough);
            settingsWindow.RefreshStealthClockMode(settings.StealthClockMode);
            settingsWindow.RefreshIdleTextDim(settings.IdleTextDimEnabled);
        }
        settingsWindow.BringToFront();
        settingsWindow.ReportNonFatalFailure(protectedFeatureMessage);
        GlassProfile.Event("settings-activated");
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

    WinUIEx.Messaging.WindowMessageMonitor? renderEraseMonitor;
    IntPtr eraseRenderHandle;

    bool disposed;
    void DisposeResources()
    {
        if (disposed) return;
        try { EndDrag(null); } catch (Exception ex) { Debug.WriteLine(ex.Message); }
        disposed = true;
        petAnimationLoads.Cancel();
        petAnimationLoads.Dispose();
        activityInput?.Dispose();
        privacy.EffectUnlockedChanged -= RefreshActivityShopState;
        // Exit already drained queued activity writes before native teardown.
        coinBankTimer?.Stop();
        appearancePreviewWakeTimer?.Stop();
        pointerLeaveIdleTimer?.Stop();
        minimalIdlePauseTimer?.Stop();
        hoverDragArmed = false;
        ResetHoverHold();
        UnregisterStealthHotkey();
        StopStealthTransition();
        StopPetTransition();
        HideHoverEffect();
        hoverDragTimer?.Stop();
        StopPausedDragRendering();
        dragReleaseTimer?.Stop();
        CloseCoinLayer();
        ClearAmbientShopEffects();
        petAnimationRevision++;
        petHoverTimer?.Stop(); CancelSlack(false); slackAnimation?.Dispose(); slackAnimation = null; petAnimation?.Dispose(); petAnimation = null;
        startWorkRevision++; startWorkActive = false;
        startWorkAnimation?.Dispose(); startWorkAnimation = null;
        coinPetActive = false;
        coinPetAnimation?.Dispose(); coinPetAnimation = null;
        reminderAnimationRevision++;
        reminderAnimation?.Dispose(); reminderAnimation = null;
        napRevision++; napActive = false; napPending = false;
        napAnimation?.Dispose(); napAnimation = null;
        popupSettleTimer?.Stop();
        nudgeReturnTimer?.Stop();
        settingsBuildTimer?.Stop();
        settingsBuild?.Dispose(); settingsBuild = null;
        try { welcomeGuideWindow?.Close(); } catch { } welcomeGuideWindow = null;
        koi3DHungryWindow?.Shutdown(); koi3DHungryWindow = null;
        CloseReminderPopup();
        reminderPetActive = false; pendingReminders = reminderDue = 0;

        layoutTransitionActive = false; layoutTransitionClock.Stop(); CompositionTarget.Rendering -= AnimateLayoutTransition;
        timer?.Stop();
        startupRevealTimer?.Stop();
        scalePreviewSettleTimer?.Stop();
        scalePreviewThrottleTimer?.Stop();
        pendingScalePreview = null;
        walkTimer?.Stop();
        smokeTimer?.Stop();
        if (sessionNotificationRegistered) { WTSUnRegisterSessionNotification(hwnd); sessionNotificationRegistered = false; }
        sessionMonitor?.Dispose();
        tray?.Dispose();
        widgetMenu?.Shutdown(); widgetMenu = null;
        installerExitWait?.Unregister(null);
        installerExit?.Dispose();
        activationWait?.Unregister(null);
        activation?.Dispose();
        // Keep the instance handle until process teardown so installers wait for all mapped files.
        desktopSource.Dispose();
        try { Microsoft.UI.Xaml.Hosting.ElementCompositionPreview.GetElementVisual(surface).Clip = null; } catch { }
        try { surfaceGeometry?.Dispose(); } catch { } surfaceGeometry = null;
        renderEraseMonitor?.Dispose();
        statsAppearanceClock.Stop(); textAppearanceClock.Stop(); glassAppearanceClock.Stop();
        stats.Background = null;
        glass.Dispose();
        updateService?.Dispose();
        cycleStartTimer?.Stop();
        cycleTimer?.Stop();
        privacy.BalanceChanged -= UpdateCoinJarFill;
        privacy.EffectParametersChanged -= QueueAmbientPreview;
        privacy.Dispose();
        GlassProfile.Shutdown();
    }

    [StructLayout(LayoutKind.Sequential)] struct NativeClientRect { internal int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool GetClientRect(IntPtr hwnd, out NativeClientRect rect);
    [DllImport("user32.dll")] static extern IntPtr LoadCursor(IntPtr instance, IntPtr name);
    [DllImport("user32.dll")] static extern IntPtr SetCursor(IntPtr cursor);
    [DllImport("user32.dll")] static extern void mouse_event(uint flags, int dx, int dy, uint data, IntPtr extra);
    delegate bool EnumWindowsProc(IntPtr window, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumWindowsProc callback, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr window);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr window, int index);
    [DllImport("user32.dll", EntryPoint = "SetWindowLongPtrW")] static extern IntPtr SetWindowLongPtr(IntPtr window, int index, IntPtr value);
    delegate IntPtr SUBCLASSPROC(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam, UIntPtr id, UIntPtr data);
    [DllImport("comctl32.dll")] static extern bool SetWindowSubclass(IntPtr hwnd, SUBCLASSPROC callback, UIntPtr id, UIntPtr data);
    [DllImport("comctl32.dll")] static extern bool RemoveWindowSubclass(IntPtr hwnd, SUBCLASSPROC callback, UIntPtr id);
    [DllImport("comctl32.dll", EntryPoint = "DefSubclassProc")] static extern IntPtr DefSubclassProcCursor(IntPtr hwnd, uint message, IntPtr wParam, IntPtr lParam);
    [DllImport("user32.dll")] static extern IntPtr WindowFromPoint(Win32Point point);
    [DllImport("user32.dll")] static extern IntPtr GetAncestor(IntPtr hwnd, uint flags);
    [DllImport("user32.dll")] static extern IntPtr GetTopWindow(IntPtr parent);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr hwnd, uint command);
    [DllImport("user32.dll")] static extern IntPtr GetDC(IntPtr hwnd);
    [DllImport("user32.dll")] static extern int ReleaseDC(IntPtr hwnd, IntPtr dc);
    [DllImport("user32.dll")] static extern int FillRect(IntPtr dc, ref NativeClientRect rect, IntPtr brush);
    [DllImport("gdi32.dll")] static extern IntPtr GetStockObject(int index);
    [StructLayout(LayoutKind.Sequential)] struct Win32Point { internal int X, Y; }
    [StructLayout(LayoutKind.Sequential)] struct GlassMargins { internal int Left, Right, Top, Bottom; }
    [DllImport("dwmapi.dll")] static extern int DwmExtendFrameIntoClientArea(IntPtr window, ref GlassMargins margins);
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr handle, int attribute, ref int value, int size);
    [DllImport("user32.dll")] static extern int GetSystemMetrics(int index);
    [DllImport("user32.dll")] static extern uint GetDoubleClickTime();
    [DllImport("user32.dll")] static extern uint GetDpiForWindow(IntPtr window);
    [DllImport("user32.dll")] static extern bool GetCursorPos(out Win32Point lpPoint);
    [DllImport("user32.dll")] static extern short GetAsyncKeyState(int vKey);
    const int VK_LBUTTON = 0x01;
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr window);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string? title);
    [DllImport("user32.dll")] static extern bool ClientToScreen(IntPtr window, ref Win32Point point);
    [DllImport("comctl32.dll")] static extern IntPtr DefSubclassProc(IntPtr hwnd, uint message, nuint wParam, nint lParam);
    [DllImport("user32.dll")] static extern int GetWindowLong(IntPtr hWnd, int nIndex);
    [DllImport("user32.dll")] static extern int SetWindowLong(IntPtr hWnd, int nIndex, int dwNewLong);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool SetProp(IntPtr hwnd, string name, IntPtr value);
    [DllImport("user32.dll", SetLastError = true)] static extern int SetWindowRgn(IntPtr hWnd, IntPtr hRgn, bool bRedraw);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRoundRectRgn(int x1, int y1, int x2, int y2, int cx, int cy);
    [DllImport("gdi32.dll")] static extern IntPtr CreateRectRgn(int x1, int y1, int x2, int y2);
    [DllImport("gdi32.dll")] static extern int CombineRgn(IntPtr destination, IntPtr first, IntPtr second, int mode);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr value);
    [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr hWnd);
    [DllImport("user32.dll")] static extern bool SetWindowPos(IntPtr hWnd, IntPtr hWndInsertAfter, int X, int Y, int cx, int cy, uint uFlags);
    const int GWL_STYLE = -16;
    const int GWL_EXSTYLE = -20;
    const int WS_POPUP = unchecked((int)0x80000000);
    const int WS_CAPTION = 0x00C00000;
    const int WS_THICKFRAME = 0x00040000;
    const int WS_MINIMIZEBOX = 0x00020000;
    const int WS_MAXIMIZEBOX = 0x00010000;
    const int WS_SYSMENU = 0x00080000;
    const int WS_EX_TOOLWINDOW = 0x00000080;
    const int WS_EX_APPWINDOW = 0x00040000;
    const int WS_EX_LAYERED = 0x00080000;
    const int WS_EX_TRANSPARENT = 0x00000020;
    const uint GA_ROOT = 2;
    const uint GW_HWNDNEXT = 2;
    [DllImport("user32.dll")] static extern bool SetLayeredWindowAttributes(IntPtr window, uint colorKey, byte alpha, uint flags);
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MonitorInfoEx
    {
        internal int Size;
        internal NativeClientRect MonitorRect;
        internal NativeClientRect WorkRect;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] internal string Device;
    }
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr window, uint flags);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromPoint(Win32Point point, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr monitor, ref MonitorInfoEx info);
    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint fsModifiers, uint vk);
    [DllImport("user32.dll", SetLastError = true)] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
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
