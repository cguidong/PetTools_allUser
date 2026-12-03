#nullable enable
using System.Collections.Generic;
using OffWorkWidget;

namespace OffWorkWidget.WinUI;

internal readonly record struct CustomGoalPreview(bool Enabled, string Name, string Date, string StartDate);

internal readonly record struct WishesPreview(bool Enabled, string Allocation, List<WishEntry> Wishes);

/// <summary>
/// Strongly-typed contract between SettingsWindow and MainWindow.
/// Replaces 18 ad-hoc Action callbacks with a single lifecycle-managed bridge
/// whose <see cref="CancelAllPreviews"/> atomically resets every transient preview state.
/// </summary>
internal interface IWidgetSettingsBridge
{
    AppUpdateService? UpdateService { get; }

    void ToggleSalaryLayout();
    void HideSalary();
    void SaveSettings(Settings next);

    void PreviewShopEffect(int? effectId);
    void PreviewScale(double scale);
    void PreviewPet(string? petId);
    void PreviewStealthMode(bool? enabled);
    void PreviewCompactCardWithoutPet(bool? compact);
    void PreviewShowStatsCard(bool? show);
    void PreviewIdleTextOpacity(int? opacity);
    void PreviewShowCoinJar(bool? show);
    void PreviewMinimalIdle(bool? minimal);
    void PreviewCustomGoal(CustomGoalPreview? preview);
    void PreviewWishes(WishesPreview? preview);

    void TriggerKoi3DBirthCeremony(PrivacyStore.Koi3DBirthOutcome outcome, int rareVariant);
    void PingKoi3DFish(int index);
    void OpenWelcomeGuide();
    System.Threading.Tasks.Task ExportBackupAsync(string destinationZipPath);
    System.Threading.Tasks.Task ExportDiagnosticsAsync(string destinationZipPath);
    System.Threading.Tasks.Task<BackupValidationResult> RestoreBackupAndRestartAsync(string sourceZipPath);

    /// <summary>
    /// Atomically clears all transient live-preview overrides when the settings session ends without saving.
    /// </summary>
    void CancelAllPreviews();
}
