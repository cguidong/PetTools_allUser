using OffWorkWidget;
using OffWorkWidget.WinUI;
using Xunit;

namespace OffWorkWidget.Tests;

public sealed class WidgetPresentationStateTests
{
    private static Settings CreateSettings() => new Settings
    {
        Scale = 1.0,
        PetId = "polar-bear",
        CompactCardWithoutPet = true,
        ShowStatsCard = true,
        StealthClockMode = false,
        IdleTextDimEnabled = false,
        IdleMinimalMode = false,
        HideAllText = false,
        IdleTextOpacity = 25,
        ShowSalaryLayout = true,
        ShowCoinJar = true
    };

    [Fact]
    public void StealthMode_AlwaysExemptsHideAllText_AndSuppressesCoinJar()
    {
        var s = CreateSettings();
        s.IdleTextDimEnabled = true;
        s.HideAllText = true;
        s.StealthClockMode = true;
        var state = new WidgetPresentationState();

        Assert.True(state.GetEffectiveStealthMode(s));
        Assert.True(state.GetEffectiveHideAllText(s));
        Assert.True(state.IsTextAlwaysHidden(s));
        Assert.False(state.GetEffectiveShowCoinJar(s));
    }

    [Fact]
    public void PreviewOverrides_ApplyAndClearAtomically()
    {
        var s = CreateSettings();
        var state = new WidgetPresentationState
        {
            PreviewScale = 0.72,
            PreviewPetId = "none",
            PreviewCompactCardWithoutPet = true,
            PreviewShowStatsCard = false,
            PreviewStealthMode = true,
            PreviewShowCoinJar = true,
            PreviewMinimalIdleActive = true
        };
        state.SetPreviewIdleTextOpacity(-1);

        Assert.Equal(0.72, state.GetEffectiveScale(s));
        Assert.True(state.IsPetHidden(s));
        Assert.True(state.UseCompactPetlessCard(s));
        Assert.False(state.GetEffectiveShowStatsCard(s));
        Assert.True(state.GetEffectiveStealthMode(s));
        // Pure-ornament hide-all-text preview stays active while Stealth mode suppresses coin jar
        Assert.True(state.GetEffectiveHideAllText(s));
        Assert.False(state.GetEffectiveShowCoinJar(s));

        state.ClearAllPreviews();

        Assert.Equal(1.0, state.GetEffectiveScale(s));
        Assert.Equal("polar-bear", state.GetEffectivePetId(s));
        Assert.False(state.IsPetHidden(s));
        Assert.True(state.GetEffectiveShowStatsCard(s));
        Assert.False(state.GetEffectiveStealthMode(s));
        Assert.True(state.GetEffectiveShowCoinJar(s));
    }

    [Fact]
    public void IdleTextDimAndMinimalMode_WakeOnHoverOrAppearancePreview()
    {
        var s = CreateSettings();
        s.IdleTextDimEnabled = true;
        s.IdleMinimalMode = true;
        s.IdleTextOpacity = 30;
        var state = new WidgetPresentationState();

        Assert.False(state.IsTextAwake(s, cardPointerInside: false));
        Assert.True(state.IsMinimalIdle(s, cardPointerInside: false));
        Assert.True(state.IsIdleSlimCountdown(s, cardPointerInside: false));

        // Hovering wakes text
        Assert.True(state.IsTextAwake(s, cardPointerInside: true));
        Assert.False(state.IsMinimalIdle(s, cardPointerInside: true));

        // Appearance preview wakes text even when pointer is outside
        state.AppearancePreviewWakeActive = true;
        Assert.True(state.IsTextAwake(s, cardPointerInside: false));
        Assert.False(state.IsMinimalIdle(s, cardPointerInside: false));
    }

    [Fact]
    public void WidgetLogicalWidth_CompactsWhenPetHidden()
    {
        var s = CreateSettings();
        s.PetId = "none";
        s.CompactCardWithoutPet = true;
        s.ShowSalaryLayout = false;
        var state = new WidgetPresentationState();

        Assert.Equal(236, state.GetWidgetLogicalWidth(s, shownWidgetWidth: 380));

        s.ShowSalaryLayout = true;
        Assert.Equal(272, state.GetWidgetLogicalWidth(s, shownWidgetWidth: 380)); // 380 - 108 clamped [260, 288]

        // Stealth mode uses compact non-salary width
        state.PreviewStealthMode = true;
        Assert.Equal(236, state.GetWidgetLogicalWidth(s, shownWidgetWidth: 380));
    }
}
