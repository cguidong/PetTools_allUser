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
                if (IsRichPet(petId) && elapsed.ElapsedMilliseconds - coinPetRequestedAt < PetAnimationPlayer.TriggerQuietMilliseconds)
                {
                    try { PlayPolarCoinAction(); }
                    catch (Exception ex) { App.RecordEvent("pet-coin-action-error " + ex.GetType().Name); }
                }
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
                if (elapsed.ElapsedMilliseconds - coinPetRequestedAt < PetAnimationPlayer.TriggerQuietMilliseconds)
                {
                    try { PlayPolarCoinAction(); }
                    catch (Exception ex) { App.RecordEvent("pet-coin-action-error " + ex.GetType().Name); }
                }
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
            try
            {
                var inverse = pet.TransformToVisual(hostSurface).Inverse;
                if (inverse != null)
                {
                    Point local = inverse.TransformPoint(point);
                    overPetPixels = petAnimation.HitTest(local.X, local.Y);
                    inside = overPetPixels && IsCursorOverWidget();
                }
            }
            catch (Exception ex) when (FeatureFaultBoundary.IsRecoverable(ex)) { }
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

}
