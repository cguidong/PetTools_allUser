using System;
using OffWorkWidget;
using OffWorkWidget.WinUI;
using Xunit;

namespace OffWorkWidget.Tests;

public sealed class SalaryPrivacyControllerTests
{
    [Fact]
    public void MarkRevealed_AutoHidesAfterConfiguredSeconds()
    {
        var s = new Settings { HideAmount = true, AmountVisibleSeconds = 30 };
        var ctrl = new SalaryPrivacyController();
        var t0 = new DateTime(2026, 6, 1, 10, 0, 0);

        ctrl.MarkRevealed(s, t0);
        Assert.False(s.HideAmount);
        Assert.False(ctrl.ShouldAutoHide(s, t0.AddSeconds(29)));
        Assert.True(ctrl.ShouldAutoHide(s, t0.AddSeconds(30)));

        ctrl.Hide(s);
        Assert.True(s.HideAmount);
        Assert.False(ctrl.ShouldAutoHide(s, t0.AddHours(1)));
    }

    [Fact]
    public void ZeroDuration_StaysRevealedUntilManualHideOrSettingsChange()
    {
        var s = new Settings { HideAmount = true, AmountVisibleSeconds = 0 };
        var ctrl = new SalaryPrivacyController();
        var t0 = new DateTime(2026, 6, 1, 10, 0, 0);

        ctrl.MarkRevealed(s, t0);
        Assert.Equal(DateTime.MaxValue, ctrl.RevealedUntil);
        Assert.False(ctrl.ShouldAutoHide(s, t0.AddYears(1)));

        // Saving a shorter duration while revealed immediately activates the new deadline
        s.AmountVisibleSeconds = 10;
        ctrl.OnSettingsSaved(s, previousAmountVisibleSeconds: 0, now: t0.AddMinutes(1));
        Assert.False(ctrl.ShouldAutoHide(s, t0.AddMinutes(1).AddSeconds(9)));
        Assert.True(ctrl.ShouldAutoHide(s, t0.AddMinutes(1).AddSeconds(10)));
    }

    [Fact]
    public void ResolvePromptDarkMode_MatchesAutoSystemOrManualNightSetting()
    {
        var autoSettings = new Settings { AutomaticAppearance = true, NightMode = false };
        Assert.True(SalaryPrivacyController.ResolvePromptDarkMode(autoSettings, systemIsDark: true));
        Assert.False(SalaryPrivacyController.ResolvePromptDarkMode(autoSettings, systemIsDark: false));

        var manualDark = new Settings { AutomaticAppearance = false, NightMode = true };
        Assert.True(SalaryPrivacyController.ResolvePromptDarkMode(manualDark, systemIsDark: false));

        var manualLight = new Settings { AutomaticAppearance = false, NightMode = false };
        Assert.False(SalaryPrivacyController.ResolvePromptDarkMode(manualLight, systemIsDark: true));
    }
}
