using System;
using System.Linq;
using OffWorkWidget;
using OffWorkWidget.WinUI;
using Xunit;

namespace OffWorkWidget.Tests;

public sealed class CoreArchitectureTests
{
    [Fact]
    public void EffectCatalog_HasUniqueIdsValidDefaultsAndExpectedSpecialEffects()
    {
        var all = EffectCatalog.All;
        Assert.Equal(new[] { 0, 1, 2, 3, 5, 7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 20, 21, 22, 23, 24, 25, 26 }, all.Select(e => e.Id));
        Assert.Equal(all.Count, all.Select(e => e.Id).Distinct().Count());

        foreach (var e in all)
        {
            Assert.False(string.IsNullOrWhiteSpace(e.Name));
            Assert.False(string.IsNullOrWhiteSpace(e.Asset));
            if (e.Id == 0)
            {
                Assert.Equal(0, e.Price);
            }
            else
            {
                Assert.True(e.Price > 0);
                Assert.True(e.Defaults.IsValidFor(e.Id), $"Defaults invalid for effect {e.Id}");
            }
        }

        // Verify special effects metadata matches historical behavior
        var koi = EffectCatalog.Get(EffectCatalog.Koi3DId);
        Assert.Equal("锦鲤设置", koi.ParameterSectionTitle);
        Assert.Equal("水体浓度", koi.OpacityLabel);
        Assert.Equal(0, koi.MinOpacity);
        Assert.False(koi.HasCountSlider);
        Assert.False(koi.HasSpeedSlider);
        Assert.False(koi.HasSizeSlider);
        Assert.False(koi.HasWindSlider);

        Assert.True(EffectCatalog.UsesCelestialLightHeading(EffectCatalog.Earth3DId));
        Assert.True(EffectCatalog.UsesCelestialLightHeading(EffectCatalog.Moon3DId));
        Assert.False(EffectCatalog.UsesCelestialLightHeading(EffectCatalog.Koi3DId));
    }

    [Fact]
    public void SourceCircuitBreaker_OpensWithBackoffAndRecoversOnSuccess()
    {
        var breaker = new SourceCircuitBreaker(maxEntries: 8, baseCooldownMs: 2000, maxCooldownMs: 10000);
        var h1 = new IntPtr(0x1001);
        var h2 = new IntPtr(0x2002);

        Assert.False(breaker.IsOpen(h1, nowMs: 1000));

        // 1st failure -> 2000ms cooldown
        breaker.RecordFailure(h1, nowMs: 1000);
        Assert.True(breaker.IsOpen(h1, nowMs: 2999));
        Assert.False(breaker.IsOpen(h1, nowMs: 3000));
        // Unrelated window is never affected
        Assert.False(breaker.IsOpen(h2, nowMs: 1500));

        // 2nd consecutive failure -> 4000ms cooldown
        breaker.RecordFailure(h1, nowMs: 3000);
        Assert.True(breaker.IsOpen(h1, nowMs: 6999));
        Assert.False(breaker.IsOpen(h1, nowMs: 7000));

        // Success resets failure streak immediately
        breaker.RecordSuccess(h1);
        Assert.False(breaker.IsOpen(h1, nowMs: 3500));
        Assert.Equal(0, breaker.TrackedCount);
    }

    [Fact]
    public void SourceCircuitBreaker_EnforcesBoundedCapacity()
    {
        var breaker = new SourceCircuitBreaker(maxEntries: 4, baseCooldownMs: 1000, maxCooldownMs: 5000);
        for (int i = 1; i <= 10; i++)
            breaker.RecordFailure(new IntPtr(i), nowMs: 100);
        Assert.True(breaker.TrackedCount <= 4);
    }

    [Fact]
    public void WidgetTransitionCoordinator_EnforcesSingleActiveHostAndAbortsPrevious()
    {
        var coord = new WidgetTransitionCoordinator();
        int scaleAborted = 0;
        int petAborted = 0;

        coord.Begin(WidgetHostTransitionKind.ScalePreview, () => scaleAborted++);
        Assert.Equal(WidgetHostTransitionKind.ScalePreview, coord.Active);

        // Entering PetSwitch automatically aborts ScalePreview
        coord.Begin(WidgetHostTransitionKind.PetSwitch, () => petAborted++);
        Assert.Equal(1, scaleAborted);
        Assert.Equal(0, petAborted);
        Assert.Equal(WidgetHostTransitionKind.PetSwitch, coord.Active);

        // Re-entering same transition updates callback without aborting self
        coord.Begin(WidgetHostTransitionKind.PetSwitch, () => petAborted += 10);
        Assert.Equal(0, petAborted);

        // Completing a different transition does not disturb current active transition
        coord.Complete(WidgetHostTransitionKind.ScalePreview);
        Assert.Equal(WidgetHostTransitionKind.PetSwitch, coord.Active);

        // Completing active transition clears cleanly without calling abort
        coord.Complete(WidgetHostTransitionKind.PetSwitch);
        Assert.Equal(WidgetHostTransitionKind.None, coord.Active);
        Assert.Equal(0, petAborted);
    }
}
