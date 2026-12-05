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
    void ToggleStealthClockMode()
    {
        if (exiting || disposed) return;
        double prevW = WidgetLogicalWidth;
        bool nextStealth = !EffectiveStealthMode;
        previewStealthMode = null;
        settings.StealthClockMode = nextStealth;
        if (EffectiveStealthMode)
        {
            BeginReturnExtraHungryWindows();
            if (koi3DHungryWindow?.BeginReturnToTank() != true)
                koi3DRenderer?.CancelBreachApproach();
        }
        RunStealthTransition(prevW);
        if (settingsBuild == null) settingsWindow?.RefreshStealthClockMode(settings.StealthClockMode);
        Save(false);
    }

    void ToggleIdleTextDim()
    {
        if (exiting || disposed) return;
        bool next = !settings.IdleTextDimEnabled;
        settings.IdleTextDimEnabled = next;
        int? fallbackOpacity = null;
        if (next && settings.IdleTextOpacity >= 100 && !settings.IdleMinimalMode && !settings.HideAllText)
        {
            settings.IdleTextOpacity = 50;
            fallbackOpacity = 50;
        }
        if (presentation.PreviewMinimalIdleActive.HasValue) presentation.PreviewMinimalIdleActive = null;
        if (presentation.PreviewIdleTextOpacity.HasValue) presentation.SetPreviewIdleTextOpacity(null);
        ClearAppearancePreviewWake();
        pointerLeaveIdleTimer?.Stop();
        cardPointerInside = IsCursorOverWidget();
        UpdateTextIdleOpacity();
        if (settingsBuild == null) settingsWindow?.RefreshIdleTextDim(settings.IdleTextDimEnabled, fallbackOpacity);
        Save(false);
    }

    const int StealthHotkeyId = 0x5950;
    bool stealthHotkeyRegistered;

    void UnregisterStealthHotkey()
    {
        if (!stealthHotkeyRegistered) return;
        try { UnregisterHotKey(hwnd, StealthHotkeyId); } catch { }
        stealthHotkeyRegistered = false;
    }

    void ApplyStealthHotkey()
    {
        if (disposed || exiting || hwnd == IntPtr.Zero) return;
        UnregisterStealthHotkey();
        if (!TryParseHotkey(settings.StealthHotkey, out uint mods, out uint vk)) return;
        try { stealthHotkeyRegistered = RegisterHotKey(hwnd, StealthHotkeyId, mods | 0x4000u /* MOD_NOREPEAT */, vk); }
        catch { stealthHotkeyRegistered = false; }
    }

    void OnStealthHotkeyMessage(object? sender, WinUIEx.Messaging.WindowMessageEventArgs e)
    {
        if (e.Message.MessageId != 0x0312 /* WM_HOTKEY */) return;
        if (unchecked((long)e.Message.WParam) != StealthHotkeyId) return;
        e.Handled = true;
        DispatcherQueue.TryEnqueue(ToggleStealthClockMode);
    }

    internal static bool TryParseHotkey(string? spec, out uint modifiers, out uint vk)
    {
        modifiers = 0; vk = 0;
        if (string.IsNullOrWhiteSpace(spec)) return false;
        string s = spec.Trim();
        if (string.Equals(s, "None", StringComparison.OrdinalIgnoreCase)) return false;
        string[] parts = s.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;
        string keyPart = parts[^1].ToUpperInvariant();
        for (int i = 0; i < parts.Length - 1; i++)
        {
            string mod = parts[i].ToUpperInvariant();
            if (mod == "CTRL" || mod == "CONTROL") modifiers |= 0x0002u;
            else if (mod == "ALT") modifiers |= 0x0001u;
            else if (mod == "SHIFT") modifiers |= 0x0004u;
            else if (mod == "WIN") modifiers |= 0x0008u;
            else return false;
        }
        if (keyPart.Length == 1 && ((keyPart[0] >= 'A' && keyPart[0] <= 'Z') || (keyPart[0] >= '0' && keyPart[0] <= '9')))
        {
            if (modifiers == 0) return false;
            vk = keyPart[0];
            return true;
        }
        if (keyPart == "SPACE")
        {
            if (modifiers == 0) return false;
            vk = 0x20u; // VK_SPACE
            return true;
        }
        if (keyPart.StartsWith("F") && int.TryParse(keyPart.Substring(1), out int fn) && fn >= 1 && fn <= 12)
        {
            vk = (uint)(0x70 + fn - 1);
            return true;
        }
        return false;
    }

    void ToggleMouseClickThrough()
    {
        if (exiting || disposed) return;
        settings.MouseClickThrough = !settings.MouseClickThrough;
        hoverDragArmed = false;
        hoverDragSinceTick = 0;
        ResetHoverHold();
        ApplyMouseClickThrough();
        UpdateHoverDragMonitor();
        if (settings.MouseClickThrough) ShowClickThroughHintToast();
        else DismissClickThroughHintToast();
        if (settingsBuild == null) settingsWindow?.RefreshMouseClickThrough(settings.MouseClickThrough);
        Save(false);
    }

    void ShowWidget()
    {
        if (exiting || disposed) return;
        hiddenForFullscreen = false;
        Diag("show");
        EnsureWidgetOnScreen();
        native.Show();
        timer.Interval = TimeSpan.FromMilliseconds(100);
        ApplyMouseClickThrough();
        UpdateHoverDragMonitor();
        Activate();
        try
        {
            SetForegroundWindow(hwnd);
            SetWindowPos(hwnd, new IntPtr(settings.Topmost ? -1 : -2) /* HWND_TOPMOST / HWND_NOTOPMOST */, 0, 0, 0, 0, 0x0001 | 0x0002 /* SWP_NOSIZE | SWP_NOMOVE */);
        }
        catch { }
        UpdateWindowSleepState(force: true);
        if (!koi3DPausedGlass && !windowSleepPaused) desktopSource.Resume();
    }

    void OnTrayPrimaryAction()
    {
        if (exiting || disposed) return;
        if (!IsWindowVisible(hwnd) || IsIconic(hwnd)) ShowWidget();
        else OpenSettings();
    }

    void CreateTray(string path)
    {
        tray = new NativeTrayIcon(hwnd, path, OnTrayPrimaryAction, ShowWidget, OpenSettings, () => { exitReason = "tray-menu"; Exit(); },
            ToggleMouseClickThrough, () => settings.MouseClickThrough,
            ToggleStealthClockMode, () => settings.StealthClockMode,
            ToggleIdleTextDim, () => settings.IdleTextDimEnabled);
    }

    static Settings CloneSettings(Settings s)
    {
        return new Settings
        {
            Start = s.Start,
            End = s.End,
            LunchEnabled = s.LunchEnabled,
            LunchStart = s.LunchStart,
            LunchEnd = s.LunchEnd,
            WorkScheduleMode = s.WorkScheduleMode,
            WorkSchedules = s.WorkSchedules != null ? s.WorkSchedules.ConvertAll(p => new WorkScheduleProfile { Mode = p.Mode, Start = p.Start, End = p.End, SaturdayEnabled = p.SaturdayEnabled, SaturdayStart = p.SaturdayStart, SaturdayEnd = p.SaturdayEnd, DayTimes = p.DayTimes != null ? p.DayTimes.ConvertAll(d => new DayWorkTime { Day = d.Day, Enabled = d.Enabled, Start = d.Start, End = d.End }) : new System.Collections.Generic.List<DayWorkTime>() }) : new System.Collections.Generic.List<WorkScheduleProfile>(),
            Salary = 0, // privacy protected
            WorkDays = s.WorkDays,
            PayDay = s.PayDay,
            Topmost = s.Topmost,
            MouseClickThrough = s.MouseClickThrough,
            AllowScreenCapture = s.AllowScreenCapture,
            DisplayPositions = s.DisplayPositions?.Where(e => e != null && !string.IsNullOrWhiteSpace(e.TopologyKey))
                .Select(e => new DisplayPositionEntry { TopologyKey = e.TopologyKey, X = e.X, Y = e.Y }).ToList() ?? new(),
            StealthClockMode = s.StealthClockMode,
            StealthHotkey = s.StealthHotkey,
            CustomGoalEnabled = s.CustomGoalEnabled,
            CustomGoalName = s.CustomGoalName,
            CustomGoalDate = s.CustomGoalDate,
            CustomGoalStartDate = s.CustomGoalStartDate,
            WelcomeHintDismissed = s.WelcomeHintDismissed,
            WelcomeHintDismissedVersion = s.WelcomeHintDismissedVersion,
            HoverDragSeconds = s.HoverDragSeconds,
            HoverEffect = HoverEffects.Normalize(s.HoverEffect),
            NightMode = s.NightMode,
            AutomaticAppearance = s.AutomaticAppearance,
            PetId = s.PetId,
            CompactCardWithoutPet = s.CompactCardWithoutPet,
            ShowStatsCard = s.ShowStatsCard,
            IdleTextDimEnabled = s.IdleTextDimEnabled,
            IdleMinimalMode = s.IdleMinimalMode,
            HideAllText = s.HideAllText,
            IdleTextOpacity = Math.Clamp(s.IdleTextOpacity, 0, 100),
            UseChinaHolidays = s.UseChinaHolidays,
            RestDays = s.RestDays,
            SingleRestDays = s.SingleRestDays,
            DoubleRestDays = s.DoubleRestDays,
            AlternatingWeekends = s.AlternatingWeekends,
            DoubleRestWeekStart = s.DoubleRestWeekStart,
            HideAmount = true,
            ShowSalaryLayout = s.ShowSalaryLayout,
            ShowCoinJar = s.ShowCoinJar,
            CoinJarX = s.CoinJarX,
            CoinJarY = s.CoinJarY,
            WishEnabled = s.WishEnabled,
            Wishes = s.Wishes != null ? s.Wishes.ConvertAll(w => new WishEntry { Id = w.Id, Name = w.Name, Target = w.Target, Saved = w.Saved }) : new System.Collections.Generic.List<WishEntry>(),
            WishAllocation = s.WishAllocation,
            WishStartDate = s.WishStartDate,
            WishName = s.WishName,
            WishTarget = s.WishTarget,
            WishSaved = s.WishSaved,
            AmountVisibleSeconds = s.AmountVisibleSeconds,
            WaterReminder = s.WaterReminder,
            WalkReminder = s.WalkReminder,
            ReminderPopup = s.ReminderPopup,
            ReminderPosition = s.ReminderPosition,
            ReminderX = s.ReminderX,
            ReminderY = s.ReminderY,
            ReminderWidth = s.ReminderWidth,
            ReminderHeight = s.ReminderHeight,
            WaterMinutes = s.WaterMinutes,
            WalkMinutes = s.WalkMinutes,
            Scale = s.Scale,
            ScaleReferenceVersion = s.ScaleReferenceVersion,
            X = s.X,
            Y = s.Y,
            UpdateLastAttemptUtc = s.UpdateLastAttemptUtc,
            UpdateCheckFailureCount = s.UpdateCheckFailureCount,
            StoreUpdateLastAttemptUtc = s.StoreUpdateLastAttemptUtc,
            StoreUpdateCheckFailureCount = s.StoreUpdateCheckFailureCount,
            StoreUpdateAvailableForVersion = s.StoreUpdateAvailableForVersion,
            IgnoredUpdateVersion = s.IgnoredUpdateVersion,
            CachedStoreUpdateVersion = s.CachedStoreUpdateVersion,
            IgnoredStoreUpdateVersion = s.IgnoredStoreUpdateVersion,
            CachedUpdateVersion = s.CachedUpdateVersion,
            CachedUpdateTag = s.CachedUpdateTag,
            CachedUpdateNotes = s.CachedUpdateNotes,
            CachedUpdateInstallerName = s.CachedUpdateInstallerName,
            CachedUpdateInstallerUrl = s.CachedUpdateInstallerUrl,
            CachedUpdateInstallerSize = s.CachedUpdateInstallerSize,
            CachedUpdateSha256Name = s.CachedUpdateSha256Name,
            CachedUpdateSha256Url = s.CachedUpdateSha256Url,
            CachedUpdatePublishedUtc = s.CachedUpdatePublishedUtc,
            DateAdjustments = s.DateAdjustments != null ? s.DateAdjustments.ConvertAll(a => new DateAdjustment { Date = a.Date, IsWorkday = a.IsWorkday }) : new System.Collections.Generic.List<DateAdjustment>()
        };
    }

    static readonly object saveLock = new object();
    long saveRevision;

    void WriteSettingsSnapshot(Settings snapshot, string folder, long revision, bool throwOnFailure = false)
    {
        try
        {
            lock (saveLock)
            {
                if (revision < System.Threading.Volatile.Read(ref saveRevision)) return;
                Directory.CreateDirectory(folder);
                string path = Path.Combine(folder, "settings.xml");
                string temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
                try
                {
                    using (var writer = new StreamWriter(temp, false, new System.Text.UTF8Encoding(true)))
                        new XmlSerializer(typeof(Settings)).Serialize(writer, snapshot);
                    int maxAttempts = throwOnFailure ? 1 : 3;
                    for (int attempt = 1; ; attempt++)
                    {
                        try
                        {
                            if (File.Exists(path)) File.Replace(temp, path, null);
                            else File.Move(temp, path);
                            break;
                        }
                        catch (Exception ioEx) when ((ioEx is IOException || ioEx is UnauthorizedAccessException) && attempt < maxAttempts)
                        {
                            Thread.Sleep(60);
                        }
                    }
                }
                finally
                {
                    try { File.Delete(temp); }
                    catch (IOException) { }
                    catch (UnauthorizedAccessException) { }
                }
            }
        }
        catch (Exception ex)
        {
            Debug.WriteLine("保存设置失败：" + ex.Message);
            try { App.RecordEvent("save-settings-error " + ex.GetType().Name + ": " + ex.Message + (ex.InnerException != null ? " -> " + ex.InnerException.GetType().Name + ": " + ex.InnerException.Message : "")); } catch { }
            if (throwOnFailure) throw;
        }
    }

    void Save(bool synchronous = false)
    {
        if (smoke) return;
        long revision = System.Threading.Interlocked.Increment(ref saveRevision);
        var snapshot = CloneSettings(settings);
        if (synchronous) WriteSettingsSnapshot(snapshot, dataFolder, revision, true);
        else _ = Task.Run(() => WriteSettingsSnapshot(snapshot, dataFolder, revision));
    }

    bool restartAfterExit;
    internal async Task ExportDiagnosticsBundleAsync(string destinationZipPath)
    {
        if (exiting || disposed) throw new InvalidOperationException("应用正在退出。");
        string ver = updateService?.CurrentVersionDisplay ?? "v1.1.91";
        string displaySummary = GetCurrentDisplayTopologyKey();
        var hw = HardwareCapabilityProbe.Current;
        string gpuSummary = $"HasHardwareGpu={hw.HasHardwareGpu}, Discrete={hw.IsDiscreteGpu}, Tier={hw.Tier}, RamMb={hw.TotalRamMb}";
        int effectId = 0;
        try { effectId = privacy.SelectedEffect; } catch { }
        var snap = new DiagnosticSystemSnapshot(
            ver,
            StoreEnvironment.IsPackaged,
            Environment.OSVersion.VersionString,
            Environment.ProcessorCount,
            string.IsNullOrEmpty(displaySummary) ? "unknown" : displaySummary,
            gpuSummary,
            effectId,
            settings.ShowCoinJar,
            settings.AllowScreenCapture,
            startupSafeModeActive);
        await Task.Run(() => DiagnosticBundleService.ExportBundle(dataFolder, destinationZipPath, snap));
    }

    internal async Task ExportDataBackupAsync(string destinationZipPath)
    {
        if (exiting || disposed) throw new InvalidOperationException("应用正在退出。");
        long rev = Interlocked.Increment(ref saveRevision);
        var snapshot = CloneSettings(settings);
        await Task.Run(() => WriteSettingsSnapshot(snapshot, dataFolder, rev));
        await FlushActivityCoinsForExitAsync();
        string tempPortableDb = Path.Combine(Path.GetTempPath(), "YouPan-PortableBackup-" + Guid.NewGuid().ToString("N") + ".db");
        try
        {
            await privacy.CreatePortableBackupDbAsync(tempPortableDb);
            string ver = updateService?.CurrentVersionDisplay ?? "v1.1.91";
            await Task.Run(() => DataBackupService.ExportBackup(dataFolder, destinationZipPath, ver, overridePrivacyDbPath: tempPortableDb));
        }
        finally
        {
            try { if (File.Exists(tempPortableDb)) File.Delete(tempPortableDb); } catch { }
            try { if (File.Exists(tempPortableDb + "-wal")) File.Delete(tempPortableDb + "-wal"); } catch { }
            try { if (File.Exists(tempPortableDb + "-shm")) File.Delete(tempPortableDb + "-shm"); } catch { }
        }
    }

    internal async Task<BackupValidationResult> RestoreDataBackupAndRestartAsync(string sourceZipPath)
    {
        if (exiting || disposed) return new BackupValidationResult(false, false, false, "应用正在退出。");
        long rev = Interlocked.Increment(ref saveRevision);
        var snapshot = CloneSettings(settings);
        await Task.Run(() => WriteSettingsSnapshot(snapshot, dataFolder, rev));
        await FlushActivityCoinsForExitAsync();
        await privacy.CheckpointForBackupAsync();
        string ver = updateService?.CurrentVersionDisplay ?? "v1.1.91";
        var result = await Task.Run(() => DataBackupService.StageRestore(sourceZipPath, dataFolder, ver));
        if (result.Valid)
        {
            restartAfterExit = true;
            exitReason = "backup-restore";
            DispatcherQueue.TryEnqueue(Exit);
        }
        return result;
    }

    async void Exit()
    {
        if (exiting) return; exiting = true;
        Diag("exit reason=" + exitReason);
        // Start watchdog at the very top of Exit so even a hung DB drain or COM teardown
        // can never strand a ghost process holding the single-instance mutex.
        var watchdog = new Thread(() =>
        {
            Thread.Sleep(5000);
            Diag("watchdog force-exit");
            Environment.Exit(0);
        }) { IsBackground = true, Name = "ExitWatchdog" };
        watchdog.Start();
        timer?.Stop(); walkTimer?.Stop(); settingsBuildTimer?.Stop();
        try
        {
            // Closing Settings flushes its debounced parameter writes. Drain
            // those and activity coins asynchronously with a bounded timeout before teardown starts.
            settingsWindow?.ForceClose();
            await Task.WhenAny(FlushActivityCoinsForExitAsync(), Task.Delay(1500));
            await Task.WhenAny(privacy.DrainWritesAsync(), Task.Delay(2500));
        }
        catch (Exception error) when (FeatureFaultBoundary.IsRecoverable(error)) { App.RecordFailure(error); }
        try
        {
            EndDrag(null);
            RememberWindowPosition();
            if (!smoke && !restartAfterExit)
            {
                long revision = System.Threading.Interlocked.Increment(ref saveRevision);
                var snapshot = CloneSettings(settings);
                WriteSettingsSnapshot(snapshot, dataFolder, revision);
            }
        }
        catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException || ex is InvalidOperationException)
        { Debug.WriteLine("退出时未能保存设置；继续释放应用资源。"); }
        finally
        {
            try { settingsWindow?.ForceClose(); }
            finally
            {
                try { DisposeResources(); }
                finally
                {
                    if (restartAfterExit)
                    {
                        try { instance?.ReleaseMutex(); } catch { }
                        try { instance?.Dispose(); instance = null; } catch { }
                        try
                        {
                            if (StoreEnvironment.IsPackaged)
                            {
                                Microsoft.Windows.AppLifecycle.AppInstance.Restart("");
                            }
                            else
                            {
                                string? exe = Environment.ProcessPath;
                                if (!string.IsNullOrEmpty(exe) && File.Exists(exe))
                                    Process.Start(new ProcessStartInfo(exe) { UseShellExecute = false });
                            }
                        }
                        catch (Exception ex) { App.RecordFailure(ex); }
                    }
                    try { Close(); } finally { Application.Current.Exit(); }
                }
            }
        }
    }

}
