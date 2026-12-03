#nullable enable
using System;

namespace OffWorkWidget.WinUI;

public sealed partial class MainWindow
{
    private WidgetSettingsBridge? settingsBridge;

    private IWidgetSettingsBridge EnsureSettingsBridge() => settingsBridge ??= new WidgetSettingsBridge(this);

    /// <summary>
    /// Lifecycle-managed bridge between SettingsWindow and MainWindow.
    /// Consolidates saving, live-preview dispatching, and atomic preview rollback.
    /// </summary>
    private sealed class WidgetSettingsBridge : IWidgetSettingsBridge
    {
        private readonly MainWindow owner;

        internal WidgetSettingsBridge(MainWindow owner) => this.owner = owner;

        public AppUpdateService? UpdateService => owner.updateService;

        public void ToggleSalaryLayout() => owner.ToggleSalaryLayout();

        public void HideSalary() => owner.HideSalary();

        public void SaveSettings(Settings next)
        {
            if (owner.exiting || owner.disposed) return;
            bool petChanged = NormalizePet(next.PetId) != NormalizePet(owner.settings.PetId) || owner.previewPetId != null;
            int prevAmountVisibleSeconds = owner.settings.AmountVisibleSeconds;
            bool clickThroughJustEnabled = !owner.settings.MouseClickThrough && next.MouseClickThrough;
            AppUpdateService.CopyUpdateState(owner.settings, next);
            owner.settings = next;
            owner.salaryPrivacy.OnSettingsSaved(owner.settings, prevAmountVisibleSeconds, DateTime.Now);
            owner.updateService.UpdateSettingsReference(owner.settings);
            owner.ClearAppearancePreviewWake();
            owner.presentation.ClearAllPreviews();
            owner.previewCustomGoal = null;
            owner.previewWishes = null;
            owner.ApplySettings(reloadPet: petChanged);
            if (clickThroughJustEnabled) owner.ShowClickThroughHintToast();
            else if (!owner.settings.MouseClickThrough) owner.DismissClickThroughHintToast();
            owner.Save();
        }

        public void PreviewShopEffect(int? effectId) => owner.SetShopEffectPreview(effectId);

        public void PreviewScale(double scale) => owner.PreviewScale(scale);

        public void PreviewPet(string? petId) => owner.PreviewPet(petId);

        public void PreviewStealthMode(bool? enabled) => owner.PreviewStealthMode(enabled);

        public void PreviewCompactCardWithoutPet(bool? compact) => owner.PreviewCompactCardWithoutPet(compact);

        public void PreviewShowStatsCard(bool? show) => owner.PreviewShowStatsCard(show);

        public void PreviewIdleTextOpacity(int? opacity) => owner.PreviewIdleTextOpacity(opacity);

        public void PreviewShowCoinJar(bool? show) => owner.PreviewShowCoinJar(show);

        public void PreviewMinimalIdle(bool? minimal) => owner.PreviewMinimalIdle(minimal);

        public void PreviewCustomGoal(CustomGoalPreview? preview) => owner.PreviewCustomGoal(preview);

        public void PreviewWishes(WishesPreview? preview) => owner.PreviewWishes(preview);

        public void TriggerKoi3DBirthCeremony(PrivacyStore.Koi3DBirthOutcome outcome, int rareVariant) =>
            owner.TriggerKoi3DBirthCeremony(outcome, rareVariant);

        public void PingKoi3DFish(int index) => owner.PingKoi3DFish(index);

        public void OpenWelcomeGuide() => owner.ShowWelcomeGuide(markDismissedOnClose: false);

        public System.Threading.Tasks.Task ExportBackupAsync(string destinationZipPath) =>
            owner.ExportDataBackupAsync(destinationZipPath);

        public System.Threading.Tasks.Task ExportDiagnosticsAsync(string destinationZipPath) =>
            owner.ExportDiagnosticsBundleAsync(destinationZipPath);

        public System.Threading.Tasks.Task<BackupValidationResult> RestoreBackupAndRestartAsync(string sourceZipPath) =>
            owner.RestoreDataBackupAndRestartAsync(sourceZipPath);

        public void CancelAllPreviews()
        {
            if (owner.disposed || owner.exiting) return;
            owner.SetShopEffectPreview(null);
            if (owner.previewPetId != null && !owner.disposed && !owner.exiting)
            {
                owner.StopPetTransition();
                owner.previewPetId = null;
                owner.previewCompactCardWithoutPet = null;
                owner.ApplyWidgetSize();
                owner.LoadPet();
                owner.Refresh();
            }
            owner.ClearAppearancePreviewWake();
            if (owner.presentation.PreviewMinimalIdleActive.HasValue) owner.PreviewMinimalIdle(null);
            if (owner.previewCustomGoal.HasValue) owner.PreviewCustomGoal(null);
            if (owner.previewWishes.HasValue) owner.PreviewWishes(null);
            if (owner.previewCompactCardWithoutPet.HasValue) owner.PreviewCompactCardWithoutPet(null);
            if (owner.previewShowStatsCard.HasValue) owner.PreviewShowStatsCard(null);
            if (owner.previewIdleTextOpacity.HasValue) owner.PreviewIdleTextOpacity(null);
            if (owner.previewShowCoinJar.HasValue) owner.PreviewShowCoinJar(null);
            if (owner.previewStealthMode.HasValue && !owner.disposed && !owner.exiting) owner.PreviewStealthMode(null);
            if ((owner.previewScale.HasValue || (owner.scalePreviewHostActive && !owner.petTransitionActive && !owner.stealthTransitionActive)) && !owner.disposed && !owner.exiting)
            {
                owner.scalePreviewThrottleTimer?.Stop();
                owner.pendingScalePreview = null;
                owner.previewScale = null;
                owner.EndScalePreviewHost();
                owner.ApplyWidgetSize();
                owner.Refresh();
            }
        }
    }
}
