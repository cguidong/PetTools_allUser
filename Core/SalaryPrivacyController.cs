#nullable enable
using System;
using OffWorkWidget;

namespace OffWorkWidget.WinUI;

/// <summary>
/// Pure, WinUI-free state controller for salary reveal, auto-hide countdown,
/// settings-save duration sync, and password-prompt theme resolution.
/// </summary>
internal sealed class SalaryPrivacyController
{
    public DateTime RevealedUntil { get; private set; } = DateTime.MaxValue;

    public void MarkRevealed(Settings settings, DateTime now)
    {
        settings.HideAmount = false;
        RevealedUntil = ComputeRevealedUntil(settings.AmountVisibleSeconds, now);
    }

    public void Hide(Settings settings)
    {
        settings.HideAmount = true;
        RevealedUntil = DateTime.MaxValue;
    }

    public bool ShouldAutoHide(Settings settings, DateTime now) =>
        !settings.HideAmount && now >= RevealedUntil;

    /// <summary>
    /// Recomputes the remaining visibility window immediately when the user saves
    /// a changed AmountVisibleSeconds while the salary is already unlocked.
    /// </summary>
    public void OnSettingsSaved(Settings settings, int previousAmountVisibleSeconds, DateTime now)
    {
        if (!settings.HideAmount && settings.AmountVisibleSeconds != previousAmountVisibleSeconds)
            RevealedUntil = ComputeRevealedUntil(settings.AmountVisibleSeconds, now);
    }

    public static bool ResolvePromptDarkMode(Settings settings, bool systemIsDark) =>
        settings.AutomaticAppearance ? systemIsDark : settings.NightMode;

    private static DateTime ComputeRevealedUntil(int amountVisibleSeconds, DateTime now) =>
        amountVisibleSeconds <= 0 ? DateTime.MaxValue : now.AddSeconds(amountVisibleSeconds);
}
