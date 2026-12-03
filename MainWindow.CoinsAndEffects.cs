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
    void CloseCoinLayer()
    {
        CompositionTarget.Rendering -= TrackCoinLayer;
        trackingCoins = false;
        if (coinPopupWindow != IntPtr.Zero && popupSubclass != null)
        {
            try { RemoveWindowSubclass(coinPopupWindow, popupSubclass, (UIntPtr)1); } catch { }
        }
        coinPopup.IsOpen = false;
        coinPopupWindow = IntPtr.Zero;
        foreach (var story in coinStories.ToArray()) story.Stop();
        coinStories.Clear();
        activeCoinUpgrade = null;
        ClearActiveWishCelebration();
        coins.Children.Clear();
        if (popupSettleTimer == null)
        {
            popupSettleTimer = DispatcherQueue.CreateTimer();
            popupSettleTimer.Interval = TimeSpan.FromMilliseconds(150);
            popupSettleTimer.IsRepeating = false;
            popupSettleTimer.Tick += (_, __) => NudgeForCursor();
        }
        popupSettleTimer.Start();
    }

    DispatcherQueueTimer? popupSettleTimer, nudgeReturnTimer;
    int nudgeX, nudgeY;

    void NudgeForCursor()
    {
        if (disposed || exiting || !IsWindowVisible(hwnd)) return;
        if (!IsCursorOverWidget() || !TryGetHoverPoint(out Point point) || !IsCursorOverHandArea(point)) return;
        if (!GetCursorPos(out Win32Point cursor)) return;
        nudgeX = cursor.X; nudgeY = cursor.Y;
        MoveCursorAbsolute(nudgeX + 1, nudgeY);
        if (nudgeReturnTimer == null)
        {
            nudgeReturnTimer = DispatcherQueue.CreateTimer();
            nudgeReturnTimer.Interval = TimeSpan.FromMilliseconds(60);
            nudgeReturnTimer.IsRepeating = false;
            nudgeReturnTimer.Tick += (_, __) => { if (!disposed && !exiting) MoveCursorAbsolute(nudgeX, nudgeY); };
        }
        nudgeReturnTimer.Start();
    }

    static void MoveCursorAbsolute(int x, int y)
    {
        int vx = GetSystemMetrics(76 /* SM_XVIRTUALSCREEN */);
        int vy = GetSystemMetrics(77 /* SM_YVIRTUALSCREEN */);
        int vw = Math.Max(1, GetSystemMetrics(78 /* SM_CXVIRTUALSCREEN */));
        int vh = Math.Max(1, GetSystemMetrics(79 /* SM_CYVIRTUALSCREEN */));
        int normX = (int)Math.Round((x - vx) * 65535.0 / Math.Max(1, vw - 1));
        int normY = (int)Math.Round((y - vy) * 65535.0 / Math.Max(1, vh - 1));
        mouse_event(0xC001 /* MOVE | ABSOLUTE | VIRTUALDESK */,
            Math.Clamp(normX, 0, 65535),
            Math.Clamp(normY, 0, 65535), 0, IntPtr.Zero);
    }

    // Never initialize WinRT/XAML FontFamily in a static field: background Save() touches
    // MainWindow.saveLock on a ThreadPool thread and would poison MainWindow..cctor with RPC_E_WRONG_THREAD.
    FontFamily? matrixFont;
    FontFamily MatrixFont => matrixFont ??= new FontFamily("Consolas");

    void ClearAmbientShopEffects()
    {
        StopKoi3DEffect();
        StopMusicNoteEffect();
        StopRedesignedEffect();
        StopFishEffect();
        StopReferenceEffect();
        foreach (var story in ambientEffectStories) story.Stop();
        ambientEffectStories.Clear();
        ambientEffects.Children.Clear();
        ambientClick = null;
        ambientParticlesActive = 0;
        ambientEffectKind = 0;
        InvalidateCelestialHeadingCache();
        lightEffectPacer.Reset();
        heavy3DEffectPacer.Reset();
    }

    DispatcherQueueTimer? shopEffectPreviewTimer;
    long lastShopEffectPreviewAppliedMs = -1000;
    const long ShopEffectPreviewCoalesceMs = 80;

    void ApplyShopEffectPreviewCore()
    {
        if (disposed || exiting) return;
        lastShopEffectPreviewAppliedMs = elapsed.ElapsedMilliseconds;
        UpdateActivityRegistration();
        nextAmbientEffectAt = elapsed.ElapsedMilliseconds;
        ShowAmbientShopEffect();
        UpdateTextTransition();
        UpdateStatsTransition();
    }

    void SetShopEffectPreview(int? effect)
    {
        if (shopEffectPreview == effect || disposed || exiting) return;
        shopEffectPreview = effect;
        // Leaving preview (unlocking / closing settings) applies immediately.
        if (!effect.HasValue || elapsed.ElapsedMilliseconds - lastShopEffectPreviewAppliedMs >= ShopEffectPreviewCoalesceMs)
        {
            shopEffectPreviewTimer?.Stop();
            ApplyShopEffectPreviewCore();
            return;
        }
        // Coalesce rapid wheel scroll bursts so intermediate heavy renderers
        // (#13 Magma, #23 3D Koi, #24 WASAPI Music, #25/#26 3D Planets) never churn back-to-back.
        if (shopEffectPreviewTimer == null)
        {
            shopEffectPreviewTimer = DispatcherQueue.CreateTimer();
            shopEffectPreviewTimer.Interval = TimeSpan.FromMilliseconds(ShopEffectPreviewCoalesceMs);
            shopEffectPreviewTimer.IsRepeating = false;
            shopEffectPreviewTimer.Tick += (_, __) =>
            {
                shopEffectPreviewTimer.Stop();
                ApplyShopEffectPreviewCore();
            };
        }
        shopEffectPreviewTimer.Stop();
        shopEffectPreviewTimer.Start();
    }

    void QueueAmbientPreview()
    {
        if (disposed || exiting) return;
        if (!DispatcherQueue.HasThreadAccess) { DispatcherQueue.TryEnqueue(QueueAmbientPreview); return; }
        UpdateActivityRegistration();
        if (!ambientPreviewPending) nextAmbientEffectAt = elapsed.ElapsedMilliseconds + 150;
        ambientPreviewPending = true;
    }

    bool UsesDayEffectPalette()
    {
        if (!settings.AutomaticAppearance) return !settings.NightMode;
        return glassAppearanceInitialized ? glassTargetTone < .5 : !SystemTheme.IsDark();
    }


    bool windowSleepPaused;
    bool hiddenForFullscreen;
    bool batterySaverLowFps;
    long nextFullscreenCheckAt;

    bool IsSameMonitorFullscreenForeground()
    {
        IntPtr fg = GetForegroundWindow();
        if (fg == IntPtr.Zero || fg == hwnd || !IsWindowVisible(fg) || IsIconic(fg)) return false;
        if (GetWindowThreadProcessId(fg, out uint fgPid) != 0 && fgPid == (uint)Environment.ProcessId) return false;
        IntPtr widgetMonitor = MonitorFromWindow(hwnd, 2 /* MONITOR_DEFAULTTONEAREST */);
        if (widgetMonitor == IntPtr.Zero || MonitorFromWindow(fg, 2) != widgetMonitor) return false;

        var cls = new System.Text.StringBuilder(64);
        if (GetClassName(fg, cls, cls.Capacity) > 0)
        {
            string c = cls.ToString();
            if (c is "Progman" or "WorkerW" or "Shell_TrayWnd" or "Shell_SecondaryTrayWnd"
                or "Windows.UI.Core.CoreWindow" or "XamlExplorerHostIslandWindow")
                return false;
        }

        // The foreground window itself must physically cover the full monitor (including taskbar area)
        // before any fullscreen-hide rule can trigger, preventing global QUNS_BUSY (Focus Assist / DND /
        // Wallpaper Engine) from hiding the widget whenever any normal app is focused.
        var info = new MonitorInfoEx { Size = Marshal.SizeOf<MonitorInfoEx>() };
        if (!GetMonitorInfo(widgetMonitor, ref info) || !GetWindowRect(fg, out NativeClientRect fgRect))
            return false;
        var mon = info.MonitorRect;
        var work = info.WorkRect;
        bool coversFullMonitor =
            fgRect.Left <= mon.Left + 2 && fgRect.Top <= mon.Top + 2 &&
            fgRect.Right >= mon.Right - 2 && fgRect.Bottom >= mon.Bottom - 2;
        if (!coversFullMonitor) return false;

        // 1. Exclusive D3D fullscreen (3) or presentation mode (4) on this full-monitor foreground window.
        // Intentionally excludes QUNS_BUSY (2), which fires globally under Windows Focus Assist / DND.
        if (SHQueryUserNotificationState(out int state) == 0 && (state == 3 || state == 4))
            return true;

        // 2. When a visible taskbar exists on this monitor (work area strictly smaller than monitor rect),
        // any non-shell foreground window covering the entire physical monitor (including over the taskbar)
        // is genuinely fullscreen (Chrome/Edge f/F11 video, borderless-fullscreen games, PotPlayer/VLC).
        // Chrome/Edge keep WS_MAXIMIZE when entering fullscreen from a maximized window, so do not reject WS_MAXIMIZE here.
        bool hasVisibleTaskbar =
            work.Left > mon.Left + 4 || work.Top > mon.Top + 4 ||
            work.Right < mon.Right - 4 || work.Bottom < mon.Bottom - 4;
        if (hasVisibleTaskbar) return true;

        // 3. Auto-hide taskbar fallback (work == monitor): require non-maximized captionless or full-client window.
        int fgStyle = GetWindowLong(fg, GWL_STYLE);
        bool isMaximized = (fgStyle & 0x01000000 /* WS_MAXIMIZE */) != 0;
        if (isMaximized) return false;
        if ((fgStyle & 0x00C00000 /* WS_CAPTION */) == 0) return true;
        if (GetClientRect(fg, out NativeClientRect clientRect))
        {
            int monW = mon.Right - mon.Left, monH = mon.Bottom - mon.Top;
            if ((clientRect.Right - clientRect.Left) >= monW - 2 &&
                (clientRect.Bottom - clientRect.Top) >= monH - 2)
                return true;
        }
        return false;
    }

    void UpdateWindowSleepState(bool force = false)
    {
        if (disposed || exiting) return;
        long now = elapsed.ElapsedMilliseconds;
        if (!force && now < nextFullscreenCheckAt) return;
        nextFullscreenCheckAt = now + 800;
        bool fullscreenBusy = false;
        if (!activitySessionLocked)
        {
            try { fullscreenBusy = IsSameMonitorFullscreenForeground(); }
            catch { }
        }
        bool onBatterySaver = false;
        bool acOnline = true;
        try
        {
            if (GetSystemPowerStatus(out SystemPowerStatus power))
            {
                acOnline = power.ACLineStatus != 0;
                bool energySaverOn = (power.SystemStatusFlag & 1) != 0;
                bool lowBatteryOnDc = power.ACLineStatus == 0 && power.BatteryLifePercent <= 20;
                onBatterySaver = energySaverOn || lowBatteryOnDc;
            }
        }
        catch { }

        // Auto-hide to tray when a fullscreen / borderless-fullscreen game runs on this monitor,
        // and restore automatically when the user leaves the game.
        if (fullscreenBusy && !isDragging)
        {
            if (!hiddenForFullscreen && IsWindowVisible(hwnd))
            {
                hiddenForFullscreen = true;
                koi3DHungryWindow?.Suspend(); SuspendExtraHungryWindows();
                native.Hide();
                Diag("fullscreen-auto-hide");
            }
        }
        else if (!fullscreenBusy && hiddenForFullscreen)
        {
            hiddenForFullscreen = false;
            native.Show();
            ApplyMouseClickThrough();
            UpdateHoverDragMonitor();
            try
            {
                SetWindowPos(hwnd, new IntPtr(settings.Topmost ? -1 : -2), 0, 0, 0, 0, 0x0013 /* SWP_NOSIZE | SWP_NOMOVE | SWP_NOACTIVATE */);
            }
            catch { }
            Diag("fullscreen-auto-restore");
        }

        bool fullscreenChanged = fullscreenAppActive != fullscreenBusy;
        fullscreenAppActive = fullscreenBusy;
        effectOnAcPower = acOnline;
        batterySaverLowFps = onBatterySaver || fullscreenBusy;
        if (fullscreenChanged) UpdateActivityRegistration();
        bool shouldSleep = activitySessionLocked || displayPowerOff || fullscreenBusy;
        if (shouldSleep == windowSleepPaused) return;
        windowSleepPaused = shouldSleep;
        bool pauseWork = shouldSleep || minimalIdleActive;
        PauseAmbientStoriesForDrag(pauseWork || settingsWindowDragging);
        if (!isDragging && !settingsWindowDragging) SetPetAnimationsDragPaused(pauseWork);
        SyncMusicMonitorSleepState(pauseWork);
        if (shouldSleep)
        {
            koi3DRenderer?.CancelBreachApproach();
            koi3DRenderer?.SetHungryFishAway(false);
            koi3DHungryWindow?.Suspend(); SuspendExtraHungryWindows();
            if (!isDragging) desktopSource.Pause();
        }
        else if (!koi3DPausedGlass && IsWindowVisible(hwnd))
        {
            desktopSource.Resume();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public int BatteryLifeTime;
        public int BatteryFullLifeTime;
    }

    [DllImport("kernel32.dll")] static extern bool GetSystemPowerStatus(out SystemPowerStatus status);
    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr window, out NativeClientRect rect);

    bool effectOnAcPower = true;
    readonly EffectFramePacerGuard lightEffectPacer = new();
    readonly EffectFramePacerGuard heavy3DEffectPacer = new();
    bool effectTierLogged;

    int GetAdaptiveEffectTargetFps(bool isHeavySoftware3D, bool isActiveDrag)
    {
        var hw = HardwareCapabilityProbe.Current;
        int displayHz = desktopSource?.DisplayRefreshHz ?? 60;
        var pacer = isHeavySoftware3D ? heavy3DEffectPacer : lightEffectPacer;
        bool throttledDrag = isActiveDrag || settingsWindowDragging;
        int fps = EffectFrameRatePolicy.ComputeTargetFps(
            hw.Tier,
            displayHz,
            isHeavySoftware3D,
            effectOnAcPower,
            batterySaverLowFps,
            throttledDrag,
            pacer.StepDown);
        if (settingsWindowDragging)
            fps = Math.Min(fps, isHeavySoftware3D ? 24 : 30);
        if (!effectTierLogged && GlassProfile.Enabled)
        {
            effectTierLogged = true;
            int fps2D = EffectFrameRatePolicy.ComputeTargetFps(hw.Tier, displayHz, false, effectOnAcPower, batterySaverLowFps, false, 0);
            int fps3D = EffectFrameRatePolicy.ComputeTargetFps(hw.Tier, displayHz, true, effectOnAcPower, batterySaverLowFps, false, 0);
            GlassProfile.Event($"effect-tier={hw.Tier} cores={hw.LogicalCores} ram={hw.TotalRamMb}MB gpu={hw.HasHardwareGpu} dgpu={hw.IsDiscreteGpu} hz={displayHz} exactHz={(desktopSource?.ExactDisplayRefreshHz ?? displayHz):F2} ac={effectOnAcPower} 2d={fps2D}fps 3d={fps3D}fps");
        }
        return fps;
    }

    double GetAdaptiveEffectFrameInterval(bool isHeavySoftware3D, bool isActiveDrag, out int targetFps)
    {
        targetFps = GetAdaptiveEffectTargetFps(isHeavySoftware3D, isActiveDrag);
        double exactHz = desktopSource?.ExactDisplayRefreshHz ?? (desktopSource?.DisplayRefreshHz ?? 60);
        return EffectFrameRatePolicy.ComputeVSyncLockedIntervalSeconds(exactHz, targetFps, isHeavySoftware3D);
    }

    static double GetAdaptiveEffectPacingTolerance(double intervalSeconds) =>
        EffectFrameRatePolicy.ComputePacingToleranceSeconds(intervalSeconds);

    static long StartAdaptiveEffectFrameSample() => Stopwatch.GetTimestamp();

    void RecordAdaptiveEffectFrameCost(long startTimestamp, bool isHeavySoftware3D, int targetFps, bool isActiveDrag)
    {
        if (isActiveDrag || batterySaverLowFps) return;
        double ms = (Stopwatch.GetTimestamp() - startTimestamp) * 1000.0 / Stopwatch.Frequency;
        (isHeavySoftware3D ? heavy3DEffectPacer : lightEffectPacer).RecordSample(ms, targetFps);
    }

    void PauseAmbientStoriesForDrag(bool pause)
    {
        foreach (var story in ambientEffectStories)
        {
            try { if (pause) story.Pause(); else story.Resume(); } catch { }
        }
    }

    void ShowAmbientShopEffect(bool celebration = false)
    {
        if (EffectSafety.IsOpen) return;
        try { ShowAmbientShopEffectCore(celebration); }
        catch (Exception error) when (FeatureFaultBoundary.IsRecoverable(error))
        { EffectSafety.Fail(error); }
    }

    void ShowAmbientShopEffectCore(bool celebration)
    {
        if (disposed || exiting || !uiSettings.AnimationsEnabled || !IsWindowVisible(hwnd) || IsIconic(hwnd)) return;
        if (!celebration && (layoutTransitionActive || IsScalePreviewAnimating || windowSleepPaused || (startupSafeModeActive && !shopEffectPreview.HasValue))) return;
        int selectedEffect = celebration ? 17 : shopEffectPreview ?? privacy.SelectedEffect;
        bool selectionChanged = ambientEffectKind != selectedEffect;
        bool preview = !celebration && ambientPreviewPending && ambientEffectKind == selectedEffect;
        if (!celebration)
        {
            ambientPreviewPending = false;
            if (selectionChanged || preview) InvalidateCelestialHeadingCache();
            if (selectionChanged || (preview && selectedEffect is not (Koi3DShopEffect or MusicNoteShopEffect or 13 or 25 or 26)))
            {
                ClearAmbientShopEffects();
                ambientEffectKind = selectedEffect;
                InvalidateCelestialHeadingCache();
                if (GlassProfile.Enabled) GlassProfile.Event((shopEffectPreview.HasValue ? "shop-preview=" : "shop-active=") + selectedEffect);
            }
            if (selectedEffect == 0 || (!shopEffectPreview.HasValue && !privacy.EffectUnlocked(selectedEffect))) return;
        }
        var parameters = celebration ? new EffectParameters(18, 1, 1.15, 92, 0) : privacy.GetEffectParameters(selectedEffect);
        int limit = parameters.Count;
        int cadence = selectedEffect == 1 ? 320 : selectedEffect is 10 or 11 ? 420 : 850;
        if (!celebration) nextAmbientEffectAt = elapsed.ElapsedMilliseconds + (long)(cadence / parameters.Speed);
        double cardWidth = surface.Width / PhysicalScale;
        double cardHeight = surface.Height / PhysicalScale;
        if (cardWidth < 32 || cardHeight < 32 || surface.XamlRoot == null) return;
        if (selectedEffect == Koi3DShopEffect)
        {
            // Continuous renderers schedule their own VSync frames; preview/param changes wake this timer.
            nextAmbientEffectAt = long.MaxValue;
            StartKoi3DEffect(parameters, cardWidth, cardHeight);
            return;
        }
        if (selectedEffect == MusicNoteShopEffect)
        {
            nextAmbientEffectAt = long.MaxValue;
            StartMusicNoteEffect(parameters, cardWidth, cardHeight);
            return;
        }
        if (!celebration && UsesRedesignedRenderer(selectedEffect))
        {
            nextAmbientEffectAt = long.MaxValue;
            StartRedesignedEffect(selectedEffect, parameters, cardWidth, cardHeight);
            return;
        }
        if (selectedEffect == FishShopEffect)
        {
            nextAmbientEffectAt = long.MaxValue;
            StartFishEffect(parameters, cardWidth, cardHeight);
            return;
        }
        if (!celebration && UsesReferenceRenderer(selectedEffect))
        {
            nextAmbientEffectAt = long.MaxValue;
            StartReferenceEffect(selectedEffect, parameters, cardWidth, cardHeight);
            return;
        }
        int batchTarget = (limit + 2) / 3;
        int particleCount = celebration ? limit : Math.Min(batchTarget, Math.Max(0, limit - ambientParticlesActive));
        if (particleCount == 0) return;
        var storyboard = new Storyboard();
        void Motion(DependencyObject target, string property, params (int At, double Value, EasingMode? Ease)[] keys)
        {
            var motion = new DoubleAnimationUsingKeyFrames();
            foreach (var key in keys)
            {
                var frame = new EasingDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(key.At / parameters.Speed)), Value = key.Value };
                if (key.Ease is EasingMode ease) frame.EasingFunction = new QuadraticEase { EasingMode = ease };
                motion.KeyFrames.Add(frame);
            }
            Storyboard.SetTarget(motion, target); Storyboard.SetTargetProperty(motion, property);
            storyboard.Children.Add(motion);
        }
        var effectVisuals = new System.Collections.Generic.List<UIElement>(particleCount);
        bool lightEffectBackground = UsesDayEffectPalette();
        double peakOpacity = (lightEffectBackground ? .95 : .68) * parameters.Opacity / 100;
        double holdOpacity = (lightEffectBackground ? .86 : .62) * parameters.Opacity / 100;
        if (SupportsTypingBreath(selectedEffect) && elapsed.ElapsedMilliseconds - lastActivityBreath < 280)
            peakOpacity = Math.Min(1, peakOpacity * 1.18);
        string daySuffix = lightEffectBackground ? "-day" : "";
        double wind = parameters.Wind * 18;
        Image Sprite(string name, double width, double height, double x, double y, out CompositeTransform transform)
        {
            if (!ambientSprites.TryGetValue(name, out var source))
                ambientSprites[name] = source = new BitmapImage(new Uri("ms-appx:///assets/shop-effects/" + name + ".png"));
            transform = new CompositeTransform();
            var image = new Image { Width = width, Height = height, Stretch = Stretch.Fill, Source = source,
                IsHitTestVisible = false, Opacity = 0, RenderTransformOrigin = new Point(.5, .5), RenderTransform = transform };
            Canvas.SetLeft(image, x); Canvas.SetTop(image, y);
            ambientEffects.Children.Add(image); effectVisuals.Add(image);
            return image;
        }
        int Delay(int index) => index * Math.Min(150, cadence / Math.Max(1, particleCount)) + Random.Shared.Next(15, 70);
        if (selectedEffect == 17)
        {
            Point? click = celebration ? new Point(cardWidth * .47, cardHeight * .46) : ambientClick;
            if (!celebration) ambientClick = null;
            double centerX = click?.X ?? cardWidth * (.22 + Random.Shared.NextDouble() * .56);
            double centerY = click?.Y ?? cardHeight * (.25 + Random.Shared.NextDouble() * .36);

            for (int i = 0; i < particleCount; i++)
            {
                int delay = Delay(i);
                double random = Random.Shared.NextDouble();
                double size = (4 + random * 5) * parameters.Size;
                double angle = (i + random * .4) * Math.Tau / Math.Max(1, particleCount);
                double radius = (26 + random * 40) * parameters.Size;
                string sprite = celebration && i % 3 == 0 ? "gold-flake" : "gold-glint";
                var particle = Sprite(sprite + daySuffix, size, size, centerX - size / 2, centerY - size / 2, out var movement);
                const int duration = 1100;
                Motion(movement, "TranslateX", (delay, 0, null), (delay + duration, Math.Cos(angle) * radius + wind, EasingMode.EaseOut));
                Motion(movement, "TranslateY", (delay, 0, null), (delay + duration / 2, Math.Sin(angle) * radius * .8, EasingMode.EaseOut),
                    (delay + duration, Math.Sin(angle) * radius + 14, EasingMode.EaseIn));
                Motion(particle, "Opacity", (delay, 0, null), (delay + 130, peakOpacity, null),
                    (delay + duration * 2 / 3, holdOpacity, null), (delay + duration, 0, EasingMode.EaseInOut));
            }
        }
        else
        {
            for (int i = 0; i < particleCount; i++)
            {
                double kind = Random.Shared.NextDouble();
                if (selectedEffect == 15)
                {
                    const string glyphs = "01アイウエオカキクケコサシスセソ∑∆Ω79";
                    double fontSize = (8 + kind * 3) * parameters.Size;
                    int chars = Random.Shared.Next(4, 8);
                    var flow = new TranslateTransform();
                    var stream = new TextBlock { FontFamily = MatrixFont, FontSize = fontSize,
                        IsTextScaleFactorEnabled = false, LineHeight = fontSize * 1.15, Opacity = 0, IsHitTestVisible = false,
                        TextAlignment = TextAlignment.Center, RenderTransform = flow };
                    var green = lightEffectBackground ? Windows.UI.Color.FromArgb(255, 6, 101, 80) : Windows.UI.Color.FromArgb(255, 52, 211, 153);
                    int appear = Delay(i), finish = appear + Random.Shared.Next(1800, 2701);
                    for (int k = 0; k < chars; k++)
                    {
                        if (k > 0) stream.Inlines.Add(new Microsoft.UI.Xaml.Documents.LineBreak());
                        bool head = k == chars - 1;
                        var tint = head ? (lightEffectBackground ? Windows.UI.Color.FromArgb(255, 0, 105, 75) : Windows.UI.Color.FromArgb(255, 236, 253, 245)) :
                            Windows.UI.Color.FromArgb((byte)(190 * (k + 1) / chars), green.R, green.G, green.B);
                        var rune = new Microsoft.UI.Xaml.Documents.Run { Text = glyphs[Random.Shared.Next(glyphs.Length)].ToString(), Foreground = new SolidColorBrush(tint) };
                        stream.Inlines.Add(rune);
                        if (head)
                        {
                            var swap = new ObjectAnimationUsingKeyFrames();
                            for (int tick = appear + 260; tick < finish; tick += 280)
                                swap.KeyFrames.Add(new DiscreteObjectKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(tick / parameters.Speed)),
                                    Value = glyphs[Random.Shared.Next(glyphs.Length)].ToString() });
                            Storyboard.SetTarget(swap, rune); Storyboard.SetTargetProperty(swap, "Text"); storyboard.Children.Add(swap);
                        }
                    }
                    double x = 4 + Random.Shared.NextDouble() * (cardWidth - fontSize - 6);
                    double y = Random.Shared.NextDouble() * cardHeight * .5 - chars * stream.LineHeight;
                    Canvas.SetLeft(stream, x); Canvas.SetTop(stream, y);
                    ambientEffects.Children.Add(stream); effectVisuals.Add(stream);
                    Motion(flow, "X", (appear, 0, null), (finish, wind * .45, null));
                    Motion(flow, "Y", (appear, 0, null), (finish, cardHeight - y, null));
                    Motion(stream, "Opacity", (appear, 0, null), (appear + 200, peakOpacity, null),
                        (finish - 240, holdOpacity, null), (finish, 0, null));
                    continue;
                }
                // #8 萤火微光
                string sprite = (kind < .65 ? "firefly-lime" : "firefly-amber") + daySuffix;
                double size = (14 + Random.Shared.NextDouble() * 6) * parameters.Size;
                double travel = Math.Min(Math.Max(0, cardHeight - size - 12), 38 + Random.Shared.NextDouble() * 16);
                double startX = 12 + Random.Shared.NextDouble() * Math.Max(0, cardWidth - size - 24);
                double startY = 6 + Random.Shared.NextDouble() * Math.Max(0, cardHeight - size - travel - 12);
                int delay = Delay(i);
                int duration = Random.Shared.Next(3200, 4601), end = delay + duration, mid = delay + duration / 2;
                var particle = Sprite(sprite, size, size, startX, startY, out var particleTransform);
                double drift = (Random.Shared.Next(2) == 0 ? -1 : 1) * (5 + Random.Shared.NextDouble() * 6);
                Motion(particleTransform, "TranslateX", (delay, 0, null), (mid, drift + wind * .5, EasingMode.EaseInOut), (end, -drift * .45 + wind, EasingMode.EaseInOut));
                Motion(particleTransform, "TranslateY", (delay, 0, null), (mid, drift, EasingMode.EaseInOut), (end, -drift * .7, EasingMode.EaseInOut));
                Motion(particle, "Opacity", (0, 0, null), (delay, 0, null), (delay + 440, peakOpacity, null),
                    (mid, holdOpacity * .12, EasingMode.EaseInOut),
                    (end - 620, holdOpacity, EasingMode.EaseInOut), (end, 0, EasingMode.EaseInOut));
            }
        }
        if (!celebration) ambientParticlesActive += particleCount;
        storyboard.Completed += (_, __) =>
        {
            if (!ambientEffectStories.Remove(storyboard)) return;
            foreach (var visual in effectVisuals) ambientEffects.Children.Remove(visual);
            if (!celebration) ambientParticlesActive -= particleCount;
        };
        ambientEffectStories.Add(storyboard);
        storyboard.Begin();
        if (celebration) GlassProfile.Event("off-work-celebration");
        if (preview || (selectionChanged && shopEffectPreview.HasValue))
            storyboard.Seek(TimeSpan.FromMilliseconds(380 / parameters.Speed));
    }

    async void EmitCoin(Point origin, int amount)
    {
        if (disposed || exiting || EffectiveStealthMode || emittedCoins == int.MaxValue) return;
        try { emittedCoins = Math.Max(emittedCoins, await privacy.WriteAsync(writer => writer.AddCoins(amount), PrivacyStore.Changes.Balance)); }
        catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex)) { App.RecordEvent("coin save failed: " + ex.Message); return; }
        if (disposed || exiting || surface.XamlRoot == null) return;
        try
        {
        GlassProfile.Event("coin-emit");
        if (!uiSettings.AnimationsEnabled) return;
        if (EffectivePetId == "polar-bear")
        {
            coinPetRequestedAt = elapsed.ElapsedMilliseconds;
            PlayPolarCoinAction();
        }
        if (!trackingCoins)
        {
            coinPopup.XamlRoot = surface.XamlRoot;
            PositionCoinLayer();
            coinPopup.IsOpen = true;
            trackingCoins = true;
            CompositionTarget.Rendering += TrackCoinLayer;
        }
        int tier = CoinTier(emittedCoins);
        double coinSize = 27 + tier * .35, halfCoin = coinSize / 2;
        var face = CreateCoinFace(tier, coinSize, out Border? sheen);
        var coin = new Border
        {
            Width = coinSize, Height = coinSize, Child = face, RenderTransformOrigin = new Point(.5, .5)
        };
        // The popup has a different visual root: map via the main surface, then
        // convert the click to the logical coordinates of the scaled coin canvas.
        double left = origin.X / PhysicalScale - halfCoin;
        double top = CoinHeadroom + origin.Y / PhysicalScale - coinSize;
        double landing = CoinHeadroom - coinSize - top;
        double glassWidth = Math.Max(90, surface.Width / PhysicalScale);
        double minHitX = 40, maxHitX = Math.Max(minHitX, glassWidth - 40);
        double startX = left + halfCoin;
        // A balanced fan of short arcs, with small variations instead of unrelated random parameters.
        int lane = (emittedCoins - 1) % 5;
        double offset = lane switch { 0 => -36, 1 => -12, 2 => 22, 3 => -24, _ => 10 };
        double hitX = Math.Clamp(startX + offset + Random.Shared.NextDouble() * 6 - 3, minHitX, maxHitX);
        double drift = Math.Sign(hitX - startX) * (7 + Random.Shared.NextDouble() * 3);
        double secondX = Math.Clamp(hitX + drift * .7, minHitX, maxHitX);
        double finalX = Math.Clamp(hitX + drift, minHitX, maxHitX);
        int apexAt = Random.Shared.Next(240, 257), hitAt = Random.Shared.Next(515, 542);
        int secondAt = hitAt + 245, thirdAt = secondAt + 165;
        double jump = (lane == 0 ? 44 : lane == 2 ? 42 : 38) + Random.Shared.NextDouble() * 4 - 2 + tier * .5;
        double bounce = 10.5 + Random.Shared.NextDouble() * 3;
        bool rollBorder = uiSettings.AnimationsEnabled && Random.Shared.NextDouble() < .15;
        Canvas.SetLeft(coin, left); Canvas.SetTop(coin, top);
        var transform = new CompositeTransform(); coin.RenderTransform = transform;
        coins.Children.Add(coin);
        var storyboard = new Storyboard();
        void Motion(DependencyObject target, string property, params (int At, double Value, EasingMode? Ease)[] keys)
        {
            var motion = new DoubleAnimationUsingKeyFrames();
            foreach (var key in keys)
            {
                var frame = new EasingDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(key.At)), Value = key.Value };
                if (key.Ease is EasingMode ease) frame.EasingFunction = new QuadraticEase { EasingMode = ease };
                motion.KeyFrames.Add(frame);
            }
            Storyboard.SetTarget(motion, target); Storyboard.SetTargetProperty(motion, property);
            storyboard.Children.Add(motion);
        }
        var burstBits = new System.Collections.Generic.List<UIElement>();
        for (int i = 0; i < 5; i++)
        {
            double angle = (i - 2) * .58;
            double distance = 15 + Random.Shared.NextDouble() * 12;
            var sparkle = CreateShopStar(4 + Random.Shared.NextDouble() * 3, UsesDayEffectPalette());
            var sparkleMotion = new TranslateTransform();
            sparkle.RenderTransform = sparkleMotion;
            sparkle.Opacity = 0;
            Canvas.SetLeft(sparkle, left + halfCoin);
            Canvas.SetTop(sparkle, top + coinSize);
            coins.Children.Add(sparkle);
            burstBits.Add(sparkle);
            Motion(sparkleMotion, "X", (0, 0, null), (490, Math.Sin(angle) * distance, EasingMode.EaseOut));
            Motion(sparkleMotion, "Y", (0, 0, null), (340, -Math.Cos(angle) * distance, EasingMode.EaseOut), (490, -distance * .62, null));
            Motion(sparkle, "Opacity", (0, 0, null), (110, .8, null), (490, 0, null));
        }

        if (sheen?.RenderTransform is CompositeTransform shimmer)
        {
            Motion(shimmer, "TranslateX", (0, -6, null), (280, 5, EasingMode.EaseOut), (530, 5, null));
            Motion(sheen, "Opacity", (0, 0, null), (160, .2 + tier * .035, null), (380, 0, null));
        }
        var xKeys = new System.Collections.Generic.List<(int At, double Value, EasingMode? Ease)>
        {
            (0, 0, null), (apexAt, (hitX - startX) * apexAt / hitAt, null),
            (hitAt, hitX - startX, null), (secondAt, secondX - startX, null), (thirdAt, finalX - startX, null)
        };
        var yKeys = new System.Collections.Generic.List<(int At, double Value, EasingMode? Ease)>
        {
            (0, 0, null), (apexAt, landing - jump, EasingMode.EaseOut), (hitAt, landing, EasingMode.EaseIn),
            (hitAt + (secondAt - hitAt) / 2, landing - bounce, EasingMode.EaseOut), (secondAt, landing, EasingMode.EaseIn),
            (secondAt + (thirdAt - secondAt) / 2, landing - bounce * .35, EasingMode.EaseOut), (thirdAt, landing, EasingMode.EaseIn)
        };
        int endAt = thirdAt + 330;
        double tilt = Math.Sign(hitX - startX) * (12 + Random.Shared.NextDouble() * 6);
        var rotationKeys = new System.Collections.Generic.List<(int At, double Value, EasingMode? Ease)>
        { (0, 0, null), (thirdAt, tilt, null) };
        if (rollBorder)
        {
            // Stay on the straight top edge and fade during the latter half of the short roll.
            double topLength = glassWidth - 80;
            int direction = Random.Shared.Next(2) == 0 ? -1 : 1;
            double available = direction > 0 ? glassWidth - 40 - finalX : finalX - 40;
            if (available < Math.Min(70, topLength * .3))
            {
                direction = -direction;
                available = direction > 0 ? glassWidth - 40 - finalX : finalX - 40;
            }
            double distance = Math.Min(available, topLength * (.32 + Random.Shared.NextDouble() * .18));
            int rollDuration = Random.Shared.Next(900, 1401);
            endAt = thirdAt + rollDuration;
            xKeys.Add((endAt, finalX - startX + direction * distance, EasingMode.EaseOut));
            rotationKeys.Add((endAt, tilt + direction * distance / halfCoin * 180 / Math.PI, EasingMode.EaseOut));
        }
        Motion(transform, "TranslateX", xKeys.ToArray());
        Motion(transform, "TranslateY", yKeys.ToArray());
        Motion(transform, "Rotation", rotationKeys.ToArray());
        long goal = NextCoinGoal(emittedCoins);
        coinScore.Text = emittedCoins.ToString("N0", CultureInfo.InvariantCulture);
        coinScoreTarget.Text = goal.ToString("N0", CultureInfo.InvariantCulture);
        double scoreProgress = Math.Clamp(emittedCoins / (double)goal, 0, 1);
        double scoreAngle = -Math.PI / 2 + scoreProgress * Math.PI * 2;
        coinScoreRingSegment.Point = new Point(13 + Math.Cos(scoreAngle) * 10, 13 + Math.Sin(scoreAngle) * 10);
        coinScoreRingSegment.IsLargeArc = scoreProgress > .5;
        coinScoreLastAt = elapsed.ElapsedMilliseconds;
        coinScoreHasEvent = true;
        coinScoreBadge.Visibility = Visibility.Visible;
        Motion(transform, "ScaleX", (0, 1, null), (apexAt / 2, .3 + Random.Shared.NextDouble() * .06, null),
            (apexAt, 1, null), ((apexAt + hitAt) / 2, .25, null), (hitAt, 1, null),
            (hitAt + 30, 1.1, null), (hitAt + 80, 1, null));
        Motion(transform, "ScaleY", (0, 1, null), (hitAt - 10, 1, null), (hitAt + 20, .8, null),
            (hitAt + 80, 1, null), (secondAt - 10, 1, null), (secondAt + 15, .92, null), (secondAt + 65, 1, null));
        int fadeAt = rollBorder ? thirdAt + (int)((endAt - thirdAt) * .4) : endAt - 250;
        Motion(coin, "Opacity", (0, 1, null), (fadeAt, 1, null), (endAt, 0, null));

        var impacts = new System.Collections.Generic.List<Canvas>();
        if (uiSettings.AnimationsEnabled)
        {
            foreach (var hit in new[] { (At: hitAt, X: hitX, Strength: 1d), (At: secondAt, X: secondX, Strength: .36),
                (At: thirdAt, X: finalX, Strength: .15) })
            {
                var impact = CreateCoinImpact(tier, hit.X, hit.At, hit.Strength, storyboard);
                Canvas.SetTop(impact, CoinHeadroom - 16);
                coins.Children.Insert(0, impact); impacts.Add(impact);
            }
        }
        storyboard.Completed += (_, __) =>
        {
            coinStories.Remove(storyboard);
            coins.Children.Remove(coin);
            foreach (var visual in burstBits) coins.Children.Remove(visual);
            foreach (var impact in impacts) coins.Children.Remove(impact);
            if (coins.Children.Count == 0 && activeWishCelebration == null) CloseCoinLayer();
        };
        coinStories.Add(storyboard);
        storyboard.Begin();
        if (IsCoinMilestone(emittedCoins)) CelebrateCoins(emittedCoins, left + halfCoin, top + halfCoin);

        // A separate transform keeps click feedback independent of breathing/hover.
        petClickAnimation?.Stop();
        var lift = new DoubleAnimation
        {
            From = 0, To = -2, AutoReverse = true, Duration = new Duration(TimeSpan.FromMilliseconds(100)),
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseOut }
        };
        Storyboard.SetTarget(lift, petClickLift); Storyboard.SetTargetProperty(lift, "Y");
        petClickAnimation = new Storyboard(); petClickAnimation.Children.Add(lift); petClickAnimation.Begin();
        }
        catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex))
        {
            App.RecordEvent("coin emit ui failed: " + ex.Message);
        }
    }

    static FrameworkElement CreateShopStar(double size, bool lightBackground)
    {
        var canvas = new Canvas { Width = 20, Height = 20, IsHitTestVisible = false };
        var tint = lightBackground ? Windows.UI.Color.FromArgb(255, 171, 105, 28) : Windows.UI.Color.FromArgb(255, 255, 224, 157);
        var glow = new RadialGradientBrush { Center = new Point(.5, .5), GradientOrigin = new Point(.5, .5), RadiusX = .5, RadiusY = .5 };
        glow.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(85, tint.R, tint.G, tint.B), Offset = 0 });
        glow.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(0, tint.R, tint.G, tint.B), Offset = 1 });
        canvas.Children.Add(new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 20, Height = 20, Fill = glow });
        var star = new Microsoft.UI.Xaml.Shapes.Polygon { Points = new PointCollection(), Fill = new SolidColorBrush(tint), Stroke = new SolidColorBrush(lightBackground ? Windows.UI.Color.FromArgb(230, 111, 63, 12) : Windows.UI.Color.FromArgb(190, 128, 82, 30)), StrokeThickness = .8 };
        foreach (var point in new[] { new Point(10, 2.7), new Point(11.6, 8.2), new Point(17.3, 10), new Point(11.6, 11.8), new Point(10, 17.3), new Point(8.4, 11.8), new Point(2.7, 10), new Point(8.4, 8.2) }) star.Points.Add(point);
        canvas.Children.Add(star);
        return new Viewbox { Width = size, Height = size, Stretch = Stretch.Uniform, Child = canvas, IsHitTestVisible = false, Opacity = 0 };
    }

    Canvas CreateCoinImpact(int tier, double x, int hitAt, double strength, Storyboard story)
    {
        int duration = 420 + tier * 65;
        double reach = 8 + tier * 3;
        var layer = new Canvas
        {
            Width = coins.Width, Height = 32, Opacity = strength, IsHitTestVisible = false,
            Clip = new RectangleGeometry { Rect = new Rect(20, 0, Math.Max(1, coins.Width - 40), 32) }
        };
        var gold = new SolidColorBrush(Windows.UI.Color.FromArgb(255, 255, 227, 162));
        var reflection = new LinearGradientBrush { StartPoint = new Point(0, .5), EndPoint = new Point(1, .5) };
        reflection.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(0, 255, 233, 179), Offset = 0 });
        reflection.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(220, 255, 233, 179), Offset = .5 });
        reflection.GradientStops.Add(new GradientStop { Color = Windows.UI.Color.FromArgb(0, 255, 233, 179), Offset = 1 });
        void Add(FrameworkElement element, double left, double top)
        { element.Opacity = 0; Canvas.SetLeft(element, left); Canvas.SetTop(element, top); layer.Children.Add(element); }
        void Fade(UIElement target, double peak, int delay = 0)
        {
            var fade = new DoubleAnimationUsingKeyFrames { BeginTime = TimeSpan.FromMilliseconds(hitAt + delay) };
            fade.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.Zero), Value = 0 });
            fade.KeyFrames.Add(new LinearDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(24)), Value = peak });
            fade.KeyFrames.Add(new EasingDoubleKeyFrame
            {
                KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(Math.Max(25, duration - delay))), Value = 0,
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            });
            Storyboard.SetTarget(fade, target); Storyboard.SetTargetProperty(fade, "Opacity"); story.Children.Add(fade);
        }
        void Move(DependencyObject target, string property, double from, double to, int delay = 0)
        {
            var animation = new DoubleAnimation
            {
                From = from, To = to, BeginTime = TimeSpan.FromMilliseconds(hitAt + delay),
                Duration = new Duration(TimeSpan.FromMilliseconds(Math.Max(1, duration - delay))),
                EasingFunction = new CubicEase { EasingMode = EasingMode.EaseOut }
            };
            Storyboard.SetTarget(animation, target); Storyboard.SetTargetProperty(animation, property); story.Children.Add(animation);
        }
        var contact = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = 10 + tier, Height = 4, Fill = reflection };
        Add(contact, x - contact.Width / 2, 14); Fade(contact, .65);
        if (tier >= 1)
        {
            int count = tier >= 2 ? 2 : 1;
            for (int i = 0; i < count; i++)
            {
                double radius = (4 + reach) * (i == 0 ? 1 : .72);
                var wave = new Microsoft.UI.Xaml.Shapes.Ellipse
                {
                    Width = radius * 2, Height = 2.2 + tier * .24, Stroke = gold, StrokeThickness = .7,
                    RenderTransformOrigin = new Point(.5, .5), RenderTransform = new ScaleTransform()
                };
                Add(wave, x - radius, 16 - wave.Height / 2 + i * .8);
                Fade(wave, i == 0 ? .4 : .23, i * 80);
                Move(wave.RenderTransform, "ScaleX", .25, 1, i * 80);
                Move(wave.RenderTransform, "ScaleY", 1, 1.6, i * 80);
            }
        }
        if (tier >= 3)
        {
            var edgeLight = new Border { Width = reach * 2.8, Height = .8, Background = reflection, RenderTransformOrigin = new Point(.5, .5), RenderTransform = new ScaleTransform() };
            Add(edgeLight, x - edgeLight.Width / 2, 15.6); Fade(edgeLight, .5);
            Move(edgeLight.RenderTransform, "ScaleX", .35, 1);
        }
        if (tier >= 4)
        {
            int count = tier >= 6 ? 3 : 2;
            for (int i = 0; i < count; i++)
            {
                double side = i - (count - 1) / 2d;
                var spark = new Microsoft.UI.Xaml.Shapes.Ellipse
                {
                    Width = i == 1 ? 1.8 : 1.3, Height = i == 1 ? 1.8 : 1.3, Fill = gold,
                    RenderTransform = new TranslateTransform()
                };
                Add(spark, x + side * 5 - spark.Width / 2, 13); Fade(spark, .6);
                Move(spark.RenderTransform, "X", 0, side * 8);
                Move(spark.RenderTransform, "Y", 0, -3 - (i % 2) * 3);
            }
        }
        if (tier >= 5)
        {
            var innerReflection = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = reach * 2, Height = 4.5, Fill = reflection };
            Add(innerReflection, x - reach, 17); Fade(innerReflection, .22);
        }
        GlassProfile.Event("coin-impact " + tier + " " + hitAt);
        return layer;
    }

    static readonly uint[,] CoinMetals =
    {
        { 0xD9AD69, 0xC38B3D, 0x9C6327 }, { 0xFFE49A, 0xEDB94D, 0xCA8C26 },
        { 0xFFEDAE, 0xF2BF4B, 0xCB8D25 }, { 0xFFF1C7, 0xEFD38B, 0xB99036 },
        { 0xFFF1C3, 0xF1CC70, 0xC79531 }, { 0xFFF2BE, 0xF4D078, 0xC79531 },
        { 0xFFF7DC, 0xECDBA4, 0xAE893A }, { 0xFFFCE9, 0xF7E5B2, 0xB6994A }
    };

    static Canvas CreateCoinFace(int tier, double size, out Border? sheen)
    {
        double r = size / 2;
        Windows.UI.Color Tint(uint rgb) => Windows.UI.Color.FromArgb(255, (byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
        var top = new SolidColorBrush(Tint(CoinMetals[tier, 0]));
        var middle = Tint(CoinMetals[tier, 1]);
        var edge = new SolidColorBrush(Tint(CoinMetals[tier, 2]));
        var face = new Canvas { Width = size, Height = size, IsHitTestVisible = false };
        void Add(UIElement visual, double x, double y)
        { Canvas.SetLeft(visual, x); Canvas.SetTop(visual, y); face.Children.Add(visual); }
        void Outline(double radius, Brush? fill, Brush stroke, double thickness, bool faceted)
        {
            Microsoft.UI.Xaml.Shapes.Shape shape;
            if (faceted)
            {
                var polygon = new Microsoft.UI.Xaml.Shapes.Polygon();
                for (int i = 0; i < 12; i++)
                {
                    double angle = -Math.PI / 2 + i * Math.PI / 6;
                    polygon.Points.Add(new Point(radius + Math.Cos(angle) * radius, radius + Math.Sin(angle) * radius));
                }
                shape = polygon;
            }
            else shape = new Microsoft.UI.Xaml.Shapes.Ellipse { Width = radius * 2, Height = radius * 2 };
            shape.Fill = fill; shape.Stroke = stroke; shape.StrokeThickness = thickness;
            Add(shape, r - radius, r - radius);
        }
        var metal = new LinearGradientBrush { StartPoint = new Point(0, 0), EndPoint = new Point(1, 1) };
        metal.GradientStops.Add(new GradientStop { Color = top.Color, Offset = 0 });
        metal.GradientStops.Add(new GradientStop { Color = middle, Offset = .4 });
        metal.GradientStops.Add(new GradientStop { Color = edge.Color, Offset = .7 });
        metal.GradientStops.Add(new GradientStop { Color = middle, Offset = 1 });
        Outline(r - .65, metal, edge, 1.3, tier >= 6);
        if (tier >= 1) Outline(r - 1.5, null, top, 1.15, tier >= 6);
        if (tier >= 2)
        {
            var grooves = new PathGeometry();
            for (int i = 0; i < 24; i++)
            {
                double angle = i * Math.PI / 12;
                var line = new PathFigure { StartPoint = new Point(r + Math.Cos(angle) * (r - 1.8), r + Math.Sin(angle) * (r - 1.8)), IsFilled = false };
                line.Segments.Add(new LineSegment { Point = new Point(r + Math.Cos(angle) * (r - 3.5), r + Math.Sin(angle) * (r - 3.5)) });
                grooves.Figures.Add(line);
            }
            Add(new Microsoft.UI.Xaml.Shapes.Path { Data = grooves, Stroke = edge, StrokeThickness = .65 }, 0, 0);
        }
        if (tier >= 3)
        {
            var center = new LinearGradientBrush { StartPoint = new Point(.5, 0), EndPoint = new Point(.5, 1) };
            center.GradientStops.Add(new GradientStop { Color = top.Color, Offset = 0 });
            center.GradientStops.Add(new GradientStop { Color = middle, Offset = 1 });
            Outline(r - 4, center, edge, .6, false);
            Outline(r - 4.8, null, top, .6, false);
        }
        if (tier >= 4)
        {
            var wreath = new PathGeometry();
            foreach (int side in new[] { -1, 1 })
            {
                var stem = new PathFigure { StartPoint = new Point(r + side * 3, r + 8), IsFilled = false };
                stem.Segments.Add(new QuadraticBezierSegment { Point1 = new Point(r + side * 11, r + 4), Point2 = new Point(r + side * 7, r - 6) });
                wreath.Figures.Add(stem);
                for (int i = 0; i < 4; i++)
                {
                    double x = r + side * (6.3 + Math.Sin(i * .7) * 1.8), y = r + 5 - i * 2.6;
                    var leaf = new PathFigure { StartPoint = new Point(x - .8, y), IsClosed = true };
                    leaf.Segments.Add(new QuadraticBezierSegment { Point1 = new Point(x - side * 1.2, y - 2), Point2 = new Point(x + .8, y) });
                    leaf.Segments.Add(new QuadraticBezierSegment { Point1 = new Point(x + side * 1.2, y + 2), Point2 = new Point(x - .8, y) });
                    wreath.Figures.Add(leaf);
                }
            }
            Add(new Microsoft.UI.Xaml.Shapes.Path { Data = wreath, Stroke = edge, StrokeThickness = .55, Fill = edge }, 0, 0);
        }
        Add(new Border
        {
            Width = size, Height = size, Padding = new Thickness(0, tier >= 5 ? 3.6 : 1, 0, 0),
            Child = new TextBlock
            {
                Text = "￥", FontSize = tier >= 4 ? 12 : 16, FontFamily = AppTypography.Ui,
                FontWeight = Microsoft.UI.Text.FontWeights.Bold, IsTextScaleFactorEnabled = false, TextLineBounds = TextLineBounds.Tight,
                Foreground = tier == 0 ? new SolidColorBrush(Tint(0x754817)) : edge,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center
            }
        }, 0, 0);
        if (tier >= 5)
            Add(new TextBlock { Text = "✦", FontSize = 7, IsTextScaleFactorEnabled = false, Foreground = edge, TextLineBounds = TextLineBounds.Tight, Width = 8, TextAlignment = TextAlignment.Center }, r - 4, r - 10);
        sheen = null;
        if (tier >= 1)
        {
            sheen = new Border
            {
                Width = 2, Height = size * .48, Opacity = 0, CornerRadius = new CornerRadius(1),
                Background = new SolidColorBrush(Windows.UI.Color.FromArgb(160, 255, 254, 240)),
                RenderTransformOrigin = new Point(.5, .5), RenderTransform = new CompositeTransform { Rotation = -25 }
            };
            Add(sheen, r - 1, r - size * .24);
        }
        if (tier == 7)
        {
            var glint = new PathFigure { StartPoint = new Point(r - r * .7, r - r * .35), IsFilled = false };
            glint.Segments.Add(new LineSegment { Point = new Point(r - r * .5, r - r * .65) });
            glint.Segments.Add(new LineSegment { Point = new Point(r - r * .15, r - r * .81) });
            var geometry = new PathGeometry(); geometry.Figures.Add(glint);
            Add(new Microsoft.UI.Xaml.Shapes.Path { Data = geometry, Stroke = new SolidColorBrush(Tint(0xFFFDF1)), StrokeThickness = .7 }, 0, 0);
        }
        return face;
    }

    static int CoinTier(int count) => count < 10 ? 0 : count < 50 ? 1 : count < 100 ? 2 : count < 200 ? 3 :
        count < 300 ? 4 : count < 500 ? 5 : count < 1000 ? 6 : 7;

    static long NextCoinGoal(int count) => count < 10 ? 10 : count < 50 ? 50 : count < 100 ? 100 :
        count < 200 ? 200 : count < 300 ? 300 : count < 500 ? 500 : count < 1000 ? 1000 : ((long)count / 1000 + 1) * 1000;

    static bool IsCoinMilestone(int count) => count == 1 || count == 10 || count == 50 || count == 100 ||
        count == 200 || count == 300 || count == 500 || (count >= 1000 && count % 1000 == 0);

    void CelebrateCoins(int count, double x, double y)
    {
        int level = CoinTier(count);
        string[] titles = { "第一枚金币", "小有收获", "渐入佳境", "百枚达成", "金币高手", "财运亨通", "闪耀时刻", "千金成就" };
        var palette = new[] { Windows.UI.Color.FromArgb(255, 255, 230, 172), Windows.UI.Color.FromArgb(255, 245, 204, 120),
            Windows.UI.Color.FromArgb(255, 255, 241, 204) };
        var story = new Storyboard();
        var visuals = new System.Collections.Generic.List<UIElement>();
        void Add(UIElement visual, double left, double top)
        {
            Canvas.SetLeft(visual, left); Canvas.SetTop(visual, top);
            visuals.Add(visual); coins.Children.Add(visual);
        }
        void Animate(DependencyObject target, string property, double from, double to, int start, int duration, bool ease = true)
        {
            var animation = new DoubleAnimation
            {
                From = from, To = to, BeginTime = TimeSpan.FromMilliseconds(start),
                Duration = new Duration(TimeSpan.FromMilliseconds(duration)),
                EasingFunction = ease ? new CubicEase { EasingMode = EasingMode.EaseOut } : null
            };
            Storyboard.SetTarget(animation, target); Storyboard.SetTargetProperty(animation, property);
            story.Children.Add(animation);
        }
        bool paleBackground = textAppearanceInitialized && lightness < .5;
        var gold = new SolidColorBrush(paleBackground ? Windows.UI.Color.FromArgb(255, 111, 79, 30) : Windows.UI.Color.FromArgb(255, 255, 232, 174));
        bool upgraded = CoinTier(count) > CoinTier(Math.Max(0, count - 1));
        double width = Math.Min(upgraded ? 216 : 204, coins.Width - 32);
        var label = new Border
        {
            Width = width, Padding = new Thickness(0), BorderThickness = new Thickness(0),
            IsHitTestVisible = false,
        };
        if (upgraded)
        {
            if (activeCoinUpgrade != null) coins.Children.Remove(activeCoinUpgrade);
            activeCoinUpgrade = label;
            var row = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10, HorizontalAlignment = HorizontalAlignment.Center };
            var rotation = new PlaneProjection();
            var upgradedCoin = new Viewbox
            {
                Width = 34, Height = 34, Child = CreateCoinFace(level, 34, out _), Projection = rotation
            };
            row.Children.Add(upgradedCoin);
            var wording = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Spacing = 2 };
            wording.Children.Add(new TextBlock
            {
                Text = titles[level], FontSize = 17, FontWeight = Microsoft.UI.Text.FontWeights.SemiBold,
                IsTextScaleFactorEnabled = false, Foreground = gold
            });
            wording.Children.Add(new TextBlock
            {
                Text = "金币升级 · " + count.ToString("N0", CultureInfo.InvariantCulture) + " 枚", FontSize = 12,
                IsTextScaleFactorEnabled = false, Foreground = new SolidColorBrush(paleBackground ? Windows.UI.Color.FromArgb(255, 76, 76, 84) : Windows.UI.Color.FromArgb(255, 196, 198, 208))
            });
            row.Children.Add(wording); label.Child = row;
            if (uiSettings.AnimationsEnabled)
            {
                var spin = new DoubleAnimation
                {
                    From = 0, To = 720, Duration = new Duration(TimeSpan.FromMilliseconds(1800)),
                    EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
                };
                Storyboard.SetTarget(spin, rotation); Storyboard.SetTargetProperty(spin, "RotationY"); story.Children.Add(spin);
            }
        }
        else label.Child = new TextBlock
        {
            Text = titles[level] + " · " + count.ToString("N0", CultureInfo.InvariantCulture), FontSize = 15,
            FontWeight = Microsoft.UI.Text.FontWeights.SemiBold, IsTextScaleFactorEnabled = false,
            Foreground = gold, TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.NoWrap,
            TextTrimming = TextTrimming.CharacterEllipsis
        };
        Add(label, upgraded ? Math.Max(16, (coins.Width - width) / 2) : Math.Clamp(x - width / 2, 8, Math.Max(8, coins.Width - width - 8)), 10);
        var labelMove = new TranslateTransform { Y = 8 }; label.RenderTransform = labelMove;
        Animate(labelMove, "Y", 8, 0, 0, 260);
        Animate(label, "Opacity", 1, 0, upgraded ? 2200 : 1300, 400, false);
        if (uiSettings.AnimationsEnabled)
        {
            int particles = 4 + level * 2;
            for (int i = 0; i < particles; i++)
            {
                double angle = -Math.PI + Math.PI * 2 * i / particles;
                double distance = 20 + level * 3 + (i % 3) * 5;
                var spark = new TextBlock
                {
                    Text = i % 3 == 0 ? "✦" : "•", FontSize = i % 3 == 0 ? 13 : 10,
                    Foreground = new SolidColorBrush(palette[i % palette.Length]),
                    IsTextScaleFactorEnabled = false, RenderTransformOrigin = new Point(.5, .5)
                };
                Add(spark, x - 7, y - 7);
                var movement = new CompositeTransform(); spark.RenderTransform = movement;
                double maxSparkX = Math.Max(10, coins.Width - 18);
                double maxSparkY = Math.Max(48, coins.Height - 18);
                double endX = Math.Clamp(x + Math.Cos(angle) * distance, 10, maxSparkX) - x;
                double endY = Math.Clamp(y + Math.Sin(angle) * distance, 48, maxSparkY) - y;
                int duration = 950 + (i % 4) * 100;
                Animate(movement, "TranslateX", 0, endX, 0, duration);
                Animate(movement, "TranslateY", 0, endY, 0, duration);
                Animate(spark, "Opacity", 1, 0, 200, duration, false);
            }
            if (level >= 3)
            {
                int rings = level >= 5 ? 2 : 1;
                for (int i = 0; i < rings; i++)
                {
                    var halo = new Microsoft.UI.Xaml.Shapes.Ellipse
                    {
                        Width = 40, Height = 40, StrokeThickness = 1,
                        Stroke = new SolidColorBrush(palette[i]), RenderTransformOrigin = new Point(.5, .5)
                    };
                    Add(halo, x - 20, y - 20);
                    var expansion = new ScaleTransform(); halo.RenderTransform = expansion;
                    double radius = Math.Min(34 + level * 2, Math.Max(20, Math.Min(Math.Min(x - 2, coins.Width - x - 2), Math.Min(y - 2, coins.Height - y - 2))));
                    int delay = i * 120;
                    halo.Opacity = 0;
                    Animate(expansion, "ScaleX", .7, radius / 20, delay, 1000);
                    Animate(expansion, "ScaleY", level >= 5 ? .46 : .7, radius / 20 * (level >= 5 ? .66 : 1), delay, 1000);
                    Animate(halo, "Opacity", .32, 0, delay, 1200, false);
                }
            }
            if (level >= 5)
            {
                double radius = Math.Min(31 + level, Math.Max(10, Math.Min(x - 10, coins.Width - x - 10)));
                for (int i = 0; i < 2; i++)
                {
                    var spark = new TextBlock
                    {
                        Text = "✦", FontSize = 12, IsTextScaleFactorEnabled = false,
                        Foreground = new SolidColorBrush(palette[i]), Opacity = .65
                    };
                    Add(spark, x - 6, y - 6);
                    var orbit = new TranslateTransform(); spark.RenderTransform = orbit;
                    foreach (bool horizontal in new[] { true, false })
                    {
                        var motion = new DoubleAnimationUsingKeyFrames();
                        for (int k = 0; k <= 18; k++)
                        {
                            double angle = i * Math.PI + k / 18d * Math.PI;
                            motion.KeyFrames.Add(new LinearDoubleKeyFrame
                            {
                                KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(k * 100)),
                                Value = horizontal ? Math.Cos(angle) * radius : Math.Sin(angle) * radius * .65
                            });
                        }
                        Storyboard.SetTarget(motion, orbit); Storyboard.SetTargetProperty(motion, horizontal ? "X" : "Y");
                        story.Children.Add(motion);
                    }
                    Animate(spark, "Opacity", .65, 0, 800, 1000, false);
                }
            }
        }
        story.Completed += (_, __) =>
        {
            coinStories.Remove(story);
            if (ReferenceEquals(activeCoinUpgrade, label)) activeCoinUpgrade = null;
            foreach (var visual in visuals) coins.Children.Remove(visual);
            if (coins.Children.Count == 0 && activeWishCelebration == null) CloseCoinLayer();
        };
        coinStories.Add(story); story.Begin();
        GlassProfile.Event("coin-milestone " + count);
    }

    void ClearActiveWishCelebration()
    {
        if (activeWishStory != null)
        {
            activeWishStory.Stop();
            coinStories.Remove(activeWishStory);
            activeWishStory = null;
        }
        if (activeWishVisuals != null)
        {
            foreach (var v in activeWishVisuals) coins.Children.Remove(v);
            activeWishVisuals = null;
        }
        if (activeWishCelebration != null)
        {
            coinOverlay.Children.Remove(activeWishCelebration);
            activeWishCelebration = null;
        }
    }

    void CelebrateWishCompleted(string name)
    {
        if (disposed || exiting || !uiSettings.AnimationsEnabled || surface.XamlRoot == null) return;
        if (!trackingCoins)
        {
            coinPopup.XamlRoot = surface.XamlRoot;
            PositionCoinLayer();
            coinPopup.IsOpen = true;
            trackingCoins = true;
            CompositionTarget.Rendering += TrackCoinLayer;
        }
        else
        {
            PositionCoinLayer();
        }
        double scale = Math.Max(.5, PhysicalScale);
        double canvasW = coins.Width > 0 ? coins.Width : Math.Max(220, surface.Width / scale);
        double overlayW = coinOverlay.Width > 0 ? coinOverlay.Width : Math.Max(220, surface.Width);
        var story = new Storyboard();
        var visuals = new System.Collections.Generic.List<UIElement>();
        void AddSpark(UIElement visual, double left, double top)
        {
            Canvas.SetLeft(visual, Math.Round(left)); Canvas.SetTop(visual, Math.Round(top));
            visuals.Add(visual); coins.Children.Add(visual);
        }
        void Animate(DependencyObject target, string property, double from, double to, int start, int duration, bool ease = true)
        {
            var animation = new DoubleAnimation
            {
                From = from, To = to, BeginTime = TimeSpan.FromMilliseconds(start),
                Duration = new Duration(TimeSpan.FromMilliseconds(duration)),
                EasingFunction = ease ? new CubicEase { EasingMode = EasingMode.EaseOut } : null
            };
            Storyboard.SetTarget(animation, target); Storyboard.SetTargetProperty(animation, property);
            story.Children.Add(animation);
        }
        void AddKeyFrames(DependencyObject target, string property, int beginMs, params (int Ms, double Value, EasingFunctionBase? Ease)[] frames)
        {
            var anim = new DoubleAnimationUsingKeyFrames { BeginTime = TimeSpan.FromMilliseconds(beginMs) };
            foreach (var f in frames)
                anim.KeyFrames.Add(new EasingDoubleKeyFrame { KeyTime = KeyTime.FromTimeSpan(TimeSpan.FromMilliseconds(f.Ms)), Value = f.Value, EasingFunction = f.Ease });
            Storyboard.SetTarget(anim, target); Storyboard.SetTargetProperty(anim, property);
            story.Children.Add(anim);
        }

        ClearActiveWishCelebration();

        bool paleBackground = textAppearanceInitialized && lightness < .5;
        var textColor = paleBackground ? Windows.UI.Color.FromArgb(245, 24, 24, 28) : Windows.UI.Color.FromArgb(250, 255, 255, 255);
        var shadowColor = paleBackground ? Windows.UI.Color.FromArgb(46, 255, 255, 255) : Windows.UI.Color.FromArgb(140, 0, 0, 0);
        var accentColor = paleBackground ? Windows.UI.Color.FromArgb(255, 10, 132, 255) : Windows.UI.Color.FromArgb(245, 186, 230, 253);
        var palette = paleBackground
            ? new[]
            {
                Windows.UI.Color.FromArgb(255, 10, 132, 255),
                Windows.UI.Color.FromArgb(255, 56, 189, 248),
                Windows.UI.Color.FromArgb(255, 99, 102, 241),
                Windows.UI.Color.FromArgb(255, 245, 158, 11)
            }
            : new[]
            {
                Windows.UI.Color.FromArgb(245, 255, 255, 255),
                Windows.UI.Color.FromArgb(245, 186, 230, 253),
                Windows.UI.Color.FromArgb(240, 153, 246, 228),
                Windows.UI.Color.FromArgb(240, 254, 243, 199)
            };

        // Delicate starlight bursts flanking the floating text in the headroom above the card
        double centerX = canvasW / 2;
        double spreadX = Math.Min(72, Math.Max(30, canvasW * .26));
        var bursts = new (double X, double Y, int Delay)[]
        {
            (Math.Max(26, centerX - spreadX), 36, 40),
            (Math.Min(canvasW - 26, centerX + spreadX), 30, 220)
        };
        for (int b = 0; b < bursts.Length; b++)
        {
            var (bx, by, delay) = bursts[b];
            var halo = new Microsoft.UI.Xaml.Shapes.Ellipse
            {
                Width = 16, Height = 16, StrokeThickness = 1,
                Stroke = new SolidColorBrush(palette[b % palette.Length]),
                Opacity = 0, IsHitTestVisible = false, RenderTransformOrigin = new Point(.5, .5)
            };
            AddSpark(halo, bx - 8, by - 8);
            var haloScale = new ScaleTransform { ScaleX = .35, ScaleY = .35 };
            halo.RenderTransform = haloScale;
            Animate(haloScale, "ScaleX", .35, 2.4, delay, 620);
            Animate(haloScale, "ScaleY", .35, 2.4, delay, 620);
            AddKeyFrames(halo, "Opacity", delay,
                (0, 0, null),
                (70, .48, new CubicEase { EasingMode = EasingMode.EaseOut }),
                (620, 0, new CubicEase { EasingMode = EasingMode.EaseIn }));

            const int sparksPerBurst = 10;
            for (int i = 0; i < sparksPerBurst; i++)
            {
                double angle = Math.PI * 2 * i / sparksPerBurst + (b == 1 ? .22 : 0);
                double dist = 18 + (i % 3) * 9;
                bool isStar = i % 3 == 0;
                var sparkBrush = new SolidColorBrush(palette[(i + b) % palette.Length]);
                FrameworkElement spark;
                double half;
                if (isStar)
                {
                    spark = new TextBlock
                    {
                        Text = "✦", FontSize = 10, FontFamily = AppTypography.Ui, Foreground = sparkBrush,
                        IsTextScaleFactorEnabled = false, IsHitTestVisible = false,
                        Opacity = 0, RenderTransformOrigin = new Point(.5, .5)
                    };
                    half = 5;
                }
                else
                {
                    double dot = i % 2 == 0 ? 4 : 3;
                    spark = new Microsoft.UI.Xaml.Shapes.Ellipse
                    {
                        Width = dot, Height = dot, Fill = sparkBrush,
                        IsHitTestVisible = false, Opacity = 0, RenderTransformOrigin = new Point(.5, .5)
                    };
                    half = dot / 2;
                }
                AddSpark(spark, bx - half, by - half);
                var movement = new TranslateTransform();
                spark.RenderTransform = movement;
                double endX = Math.Clamp(bx + Math.Cos(angle) * dist, 8, Math.Max(8, canvasW - 14)) - bx;
                double peakY = Math.Clamp(by + Math.Sin(angle) * dist * .78, 6, CoinHeadroom + 14) - by;
                double droopY = Math.Clamp(by + Math.Sin(angle) * dist * .78 + 14, 8, CoinHeadroom + 26) - by;
                int dur = 1050 + (i % 3) * 140;
                int peakMs = (int)(dur * .52);
                Animate(movement, "X", 0, endX, delay, dur);
                AddKeyFrames(movement, "Y", delay,
                    (0, 0, null),
                    (peakMs, peakY, new CubicEase { EasingMode = EasingMode.EaseOut }),
                    (dur, droopY, new SineEase { EasingMode = EasingMode.EaseIn }));
                AddKeyFrames(spark, "Opacity", delay,
                    (0, 0, null),
                    (60, .95, null),
                    (peakMs, .82, null),
                    (dur, 0, new CubicEase { EasingMode = EasingMode.EaseIn }));
            }
        }

        // Borderless native-DPI floating text directly on coinOverlay (no ScaleTransform resampling, no opaque pill)
        string display = string.IsNullOrWhiteSpace(name) ? "小心愿" : name.Trim();
        string fullLabel = "心愿达成 · " + display;
        double textSize = Math.Clamp(Math.Round(14 * scale), 12, 22);
        double glyphSize = Math.Clamp(Math.Round(12 * scale), 10, 18);

        Grid BuildLabelRow(Windows.UI.Color fg, Windows.UI.Color glyphFg)
        {
            var g = new Grid { ColumnSpacing = 6, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            var star = new TextBlock
            {
                Text = "✦", FontSize = glyphSize, FontFamily = AppTypography.Ui, Foreground = new SolidColorBrush(glyphFg),
                VerticalAlignment = VerticalAlignment.Center, IsTextScaleFactorEnabled = false
            };
            var text = new TextBlock
            {
                Text = fullLabel, FontSize = textSize, FontFamily = caption.FontFamily,
                Foreground = new SolidColorBrush(fg), TextWrapping = TextWrapping.NoWrap,
                TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center,
                IsTextScaleFactorEnabled = false
            };
            UiTypography.SetWeight(text, Microsoft.UI.Text.FontWeights.Normal, !paleBackground);
            Grid.SetColumn(star, 0);
            Grid.SetColumn(text, 1);
            g.Children.Add(star);
            g.Children.Add(text);
            return g;
        }

        var labelStack = new Grid
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            MaxWidth = Math.Max(160, overlayW - 20),
            IsHitTestVisible = false
        };
        var shadowRow = BuildLabelRow(shadowColor, shadowColor);
        shadowRow.Margin = new Thickness(0, 1, 0, 0);
        labelStack.Children.Add(shadowRow);
        labelStack.Children.Add(BuildLabelRow(textColor, accentColor));

        var host = new Grid
        {
            Width = Math.Round(overlayW), IsHitTestVisible = false,
            UseLayoutRounding = true, Opacity = 0
        };
        host.Children.Add(labelStack);
        activeWishCelebration = host;

        double bannerTop = Math.Round(Math.Max(14 * scale, (CoinHeadroom - 32) * scale));
        Canvas.SetLeft(host, 0);
        Canvas.SetTop(host, bannerTop);
        coinOverlay.Children.Add(host);

        var hostMove = new TranslateTransform { Y = Math.Round(8 * scale) };
        host.RenderTransform = hostMove;
        AddKeyFrames(hostMove, "Y", 0,
            (0, Math.Round(8 * scale), null),
            (280, 0, new CubicEase { EasingMode = EasingMode.EaseOut }),
            (2750, 0, null),
            (3150, -Math.Round(5 * scale), new CubicEase { EasingMode = EasingMode.EaseIn }));
        AddKeyFrames(host, "Opacity", 0,
            (0, 0, null),
            (220, 1, new CubicEase { EasingMode = EasingMode.EaseOut }),
            (2750, 1, null),
            (3150, 0, new CubicEase { EasingMode = EasingMode.EaseIn }));

        activeWishStory = story;
        activeWishVisuals = visuals;
        story.Completed += (_, __) =>
        {
            coinStories.Remove(story);
            coinOverlay.Children.Remove(host);
            foreach (var visual in visuals) coins.Children.Remove(visual);
            if (ReferenceEquals(activeWishStory, story)) activeWishStory = null;
            if (ReferenceEquals(activeWishVisuals, visuals)) activeWishVisuals = null;
            if (ReferenceEquals(activeWishCelebration, host)) activeWishCelebration = null;
            if (coins.Children.Count == 0 && activeWishCelebration == null) CloseCoinLayer();
        };
        coinStories.Add(story); story.Begin();
        GlassProfile.Event("wish-completed");
    }

    bool isDragging, endingDrag, dragMoved, dragUsesMouse, dragReleasePending, pausedDragRendering;
    long lastRequestedThemeSwitchAt = -10000, lastPriorityCheckAt = -60000;
    bool planetSpinDragging;
    uint planetSpinPointerId;
    Point planetSpinLastPoint;
    double dragVelX, dragVelY, dragAnchorX, dragAnchorY, dragGatherBlend;
    long lastDragVelSampleAt;

    (double Vx, double Vy, double AnchorX, double AnchorY, double Gather) SampleDragFollow(double dt, double width, double height)
    {
        bool moving = isDragging && dragMoved && elapsed.ElapsedMilliseconds - lastDragVelSampleAt <= 140;
        if (moving)
        {
            if (TryGetHoverPoint(out Point liveCursor))
            {
                double lx = liveCursor.X / PhysicalScale;
                double ly = liveCursor.Y / PhysicalScale;
                if (lx >= 0 && lx <= width && ly >= 0 && ly <= height)
                {
                    dragAnchorX += (lx - dragAnchorX) * Math.Min(1, dt * 10);
                    dragAnchorY += (ly - dragAnchorY) * Math.Min(1, dt * 10);
                }
            }
            dragGatherBlend = Math.Min(1, dragGatherBlend + dt * 0.72);
        }
        else
        {
            double decay = Math.Exp(-dt * 3.8);
            dragVelX *= decay;
            dragVelY *= decay;
            if (Math.Abs(dragVelX) < 2) dragVelX = 0;
            if (Math.Abs(dragVelY) < 2) dragVelY = 0;
            dragGatherBlend = Math.Max(0, dragGatherBlend - dt * 1.25);
        }
        double ax = Math.Clamp(dragAnchorX, 16, Math.Max(16, width - 16));
        double ay = Math.Clamp(dragAnchorY, 16, Math.Max(16, height - 16));
        return (dragVelX, dragVelY, ax, ay, dragGatherBlend);
    }
    Win32Point initialCursor;
    PointInt32 initialWindowPos;
    PointInt32 lastDragPosition;
}
