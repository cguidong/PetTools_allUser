using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading.Tasks;

namespace OffWorkWidget.WinUI;

public sealed partial class MainWindow
{
    InputActivityService? activityInput;
    bool activitySessionLocked, activityShopComplete;
    const int ActivityInputsPerCoin = 10;
    int pendingActivityInputs;
    int pendingActivityCoins;
    int activityBatchCount;
    long nextActivityFlush, lastActivityBreath = -1000, lastLocalCoin = -1000;
    Task<int>? activityBatch;

    bool EarnsFromGlobalActivity => !activitySessionLocked && !hiddenForFullscreen && !fullscreenAppActive && !activityShopComplete && activityInput?.Listening == true;
    static bool SupportsTypingBreath(int id) => id is 2 or 8 or 12 or 13 or 15 or 19 or MusicNoteShopEffect;

    void InitializeActivityInput()
    {
        activityInput = new InputActivityService(hwnd);
        nextActivityFlush = elapsed.ElapsedMilliseconds + 30_000;
        RefreshActivityShopState();
        privacy.EffectUnlockedChanged += RefreshActivityShopState;
    }

    void RefreshActivityShopState()
    {
        activityShopComplete = privacy.AllShopEffectsUnlocked();
        UpdateActivityRegistration();
    }

    void UpdateActivityRegistration()
    {
        if (activityInput == null || disposed || exiting) return;
        bool activeWindow = !activitySessionLocked && !hiddenForFullscreen && !fullscreenAppActive;
        bool needCoins = activeWindow && !activityShopComplete;
        bool needTypingBreath = activeWindow && uiSettings.AnimationsEnabled && SupportsTypingBreath(shopEffectPreview ?? privacy.SelectedEffect);
        // Never register 1000-8000Hz Mouse raw input during active MainWindow/SettingsWindow drag or when only Typing Breath needs Keyboard.
        bool needMouse = needCoins && !isDragging && !settingsWindowDragging;
        bool needKeyboard = needCoins || needTypingBreath;
        if (activityInput.ListeningMouse == needMouse && activityInput.ListeningKeyboard == needKeyboard) return;
        if (activityInput.SetListening(mouse: needMouse, keyboard: needKeyboard))
            GlassProfile.Event(activityInput.Listening ? "activity-listening" : "activity-stopped");
        else DebugActivityRegistrationFailure();
    }

    static void DebugActivityRegistrationFailure() =>
        App.RecordEvent("Raw Input registration failed: " + Marshal.GetLastWin32Error());

    void OnActivityMessage(object? sender, WinUIEx.Messaging.WindowMessageEventArgs args)
    {
        if (disposed || exiting || activitySessionLocked || hiddenForFullscreen || fullscreenAppActive ||
            isDragging || settingsWindowDragging || activityInput?.Listening != true) return;
        var message = args.Message;
        if (message.MessageId == InputActivityService.DeviceChangeMessage)
        {
            if (message.WParam == 2) activityInput.ForgetDevice(message.LParam);
            return;
        }
        if (message.MessageId != InputActivityService.InputMessage) return;
        var (count, keyboard) = activityInput.ReadActivity(message.LParam);
        if (count == 0) return;
        if (!activityShopComplete)
        {
            pendingActivityInputs += count;
            int earnedCoins = pendingActivityInputs / ActivityInputsPerCoin;
            if (earnedCoins > 0)
            {
                pendingActivityInputs %= ActivityInputsPerCoin;
                pendingActivityCoins = (int)Math.Min(int.MaxValue, (long)pendingActivityCoins + earnedCoins);
            }
        }
        long now = elapsed.ElapsedMilliseconds;
        if (keyboard && uiSettings.AnimationsEnabled)
        {
            if (ambientEffectKind == MusicNoteShopEffect) NotifyMusicTypingImpulse(count);
            if (now - lastActivityBreath >= 75 && SupportsTypingBreath(ambientEffectKind))
            {
                lastActivityBreath = now;
                if (ambientEffectKind != MusicNoteShopEffect && now + 200 < nextAmbientEffectAt) nextAmbientEffectAt = now + 200;
            }
        }
        // Leave WM_INPUT unhandled so the original window procedure can clean it up.
    }

    void FlushActivityCoins()
    {
        if (disposed || exiting) return;
        if (activityBatch != null && activityBatch.IsCompleted)
        {
            try
            {
                emittedCoins = Math.Max(emittedCoins, activityBatch.GetAwaiter().GetResult());
                privacy.NotifyBalanceChanged();
            }
            catch (ObjectDisposedException) { }
            catch (Exception error)
            {
                pendingActivityCoins = (int)Math.Min(int.MaxValue, (long)pendingActivityCoins + activityBatchCount);
                App.RecordEvent("Activity coins batch failed: " + error.GetType().Name);
            }
            finally
            {
                activityBatch = null;
                activityBatchCount = 0;
            }
        }
        long now = elapsed.ElapsedMilliseconds;
        long flushInterval = settingsShown ? 1_500 : 30_000;
        if (nextActivityFlush > now + flushInterval)
            nextActivityFlush = now + flushInterval;
        if (now < nextActivityFlush) return;
        nextActivityFlush = now + flushInterval;
        if (pendingActivityCoins == 0 || activityBatch != null) return;
        int count = activityBatchCount = pendingActivityCoins;
        pendingActivityCoins = 0;
        activityBatch = privacy.WriteAsync(store => store.AddCoins(count), PrivacyStore.Changes.None);
        activityBatch.ContinueWith(_ =>
        {
            if (!disposed && !exiting)
                DispatcherQueue.TryEnqueue(() => { if (!disposed && !exiting) FlushActivityCoins(); });
        }, TaskScheduler.Default);
    }

    async Task FlushActivityCoinsForExitAsync()
    {
        if (activityBatch != null)
        {
            try { emittedCoins = Math.Max(emittedCoins, await activityBatch); }
            catch (Exception error) when (FeatureFaultBoundary.IsRecoverable(error))
            {
                pendingActivityCoins = (int)Math.Min(int.MaxValue, (long)pendingActivityCoins + activityBatchCount);
                App.RecordFailure(error);
            }
            activityBatch = null;
            activityBatchCount = 0;
        }
        int count = pendingActivityCoins;
        pendingActivityCoins = 0;
        if (count == 0) return;
        try { await privacy.WriteAsync(store => store.AddCoins(count), PrivacyStore.Changes.None); }
        catch (Exception error) when (FeatureFaultBoundary.IsRecoverable(error)) { App.RecordFailure(error); }
    }

    void EarnFromWidgetClick(Windows.Foundation.Point point)
    {
        long now = elapsed.ElapsedMilliseconds;
        if (activitySessionLocked || now - lastLocalCoin < 140) return;
        lastLocalCoin = now;
        // Avoid double-counting the click already observed by global Raw Input while still playing the full coin pop animation.
        if (EarnsFromGlobalActivity && pendingActivityInputs > 0) pendingActivityInputs--;
        int roll = Random.Shared.Next(100);
        EmitCoin(point, roll < 2 ? 3 : roll < 10 ? 2 : 1);
    }
}
