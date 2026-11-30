#nullable enable
using System;
using OffWorkWidget;

namespace OffWorkWidget.WinUI;

/// <summary>
/// Centralized presentation &amp; live-preview state coordinator for the desktop widget.
/// Keeps all transient Settings preview overrides, stealth-clock mode, idle-text dimming,
/// and layout-dimension resolution in one cohesive, WinUI-free model so cross-feature
/// interactions (e.g. Stealth Mode vs. Hide-All-Text vs. Coin Jar vs. Scale Preview)
/// cannot drift out of sync across MainWindow.
/// </summary>
internal sealed class WidgetPresentationState
{
    public const double ScaleReference = 0.75;

    public double? PreviewScale { get; set; }
    public string? PreviewPetId { get; set; }
    public bool? PreviewCompactCardWithoutPet { get; set; }
    public bool? PreviewShowStatsCard { get; set; }
    public bool? PreviewStealthMode { get; set; }
    public int? PreviewIdleTextOpacity { get; private set; }
    public bool? PreviewShowCoinJar { get; set; }
    public bool? PreviewMinimalIdleActive { get; set; }

    public bool AppearancePreviewWakeActive { get; set; }

    public void SetPreviewIdleTextOpacity(int? opacity)
    {
        PreviewIdleTextOpacity = opacity.HasValue
            ? (opacity.Value < 0 ? -1 : Math.Clamp(opacity.Value, 0, 100))
            : null;
    }

    public void ClearAllPreviews()
    {
        PreviewScale = null;
        PreviewPetId = null;
        PreviewCompactCardWithoutPet = null;
        PreviewShowStatsCard = null;
        PreviewStealthMode = null;
        PreviewIdleTextOpacity = null;
        PreviewShowCoinJar = null;
        PreviewMinimalIdleActive = null;
    }

    public double GetEffectiveScale(Settings settings) => PreviewScale ?? settings.Scale;

    public double GetPhysicalScale(Settings settings) =>
        Math.Clamp(GetEffectiveScale(settings), 0.5, 1.5) * ScaleReference;

    public string GetEffectivePetId(Settings settings) => PreviewPetId ?? settings.PetId;

    public bool IsPetHidden(Settings settings) => GetEffectivePetId(settings) == "none";

    public bool GetEffectiveStealthMode(Settings settings) => PreviewStealthMode ?? settings.StealthClockMode;

    public bool GetEffectiveShowStatsCard(Settings settings) => PreviewShowStatsCard ?? settings.ShowStatsCard;

    /// <summary>
    /// Stealth clock mode always exempts full-text hiding so the clock stays readable.
    /// </summary>
    public bool GetEffectiveHideAllText(Settings settings) =>
        !GetEffectiveStealthMode(settings) && (PreviewIdleTextOpacity.HasValue
            ? PreviewIdleTextOpacity.Value < 0
            : (settings.IdleTextDimEnabled && settings.HideAllText));

    public int GetEffectiveIdleTextOpacity(Settings settings) => Math.Clamp(
        (PreviewIdleTextOpacity.HasValue && PreviewIdleTextOpacity.Value >= 0)
            ? PreviewIdleTextOpacity.Value
            : (settings.IdleTextDimEnabled ? settings.IdleTextOpacity : 100),
        0, 100);

    public bool IsTextAlwaysHidden(Settings settings) =>
        GetEffectiveHideAllText(settings) && !AppearancePreviewWakeActive;

    public bool IsTextAwake(Settings settings, bool cardPointerInside) =>
        AppearancePreviewWakeActive ||
        (!GetEffectiveHideAllText(settings) && (cardPointerInside ||
            (GetEffectiveIdleTextOpacity(settings) >= 100 && !GetMinimalIdleEnabled(settings))));

    bool GetMinimalIdleEnabled(Settings settings) =>
        PreviewMinimalIdleActive ?? (settings.IdleTextDimEnabled && settings.IdleMinimalMode);

    public bool IsMinimalIdle(Settings settings, bool cardPointerInside) =>
        GetMinimalIdleEnabled(settings) &&
        !IsTextAwake(settings, cardPointerInside);

    public bool IsIdleSlimCountdown(Settings settings, bool cardPointerInside) =>
        !IsTextAlwaysHidden(settings) && !IsTextAwake(settings, cardPointerInside);

    public bool UseCompactPetlessCard(Settings settings) =>
        IsPetHidden(settings) && (PreviewCompactCardWithoutPet ?? settings.CompactCardWithoutPet);

    public double GetWidgetLogicalWidth(Settings settings, double shownWidgetWidth) =>
        UseCompactPetlessCard(settings)
            ? ((!settings.ShowSalaryLayout || GetEffectiveStealthMode(settings)) ? 236 : Math.Clamp(shownWidgetWidth - 108, 260, 288))
            : ((!settings.ShowSalaryLayout || GetEffectiveStealthMode(settings)) ? 336 : shownWidgetWidth);

    public bool GetEffectiveShowCoinJar(Settings settings) =>
        (PreviewShowCoinJar ?? settings.ShowCoinJar) && !GetEffectiveStealthMode(settings);
}
