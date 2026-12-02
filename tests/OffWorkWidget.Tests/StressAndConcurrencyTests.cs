using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using OffWorkWidget;
using OffWorkWidget.WinUI;
using Xunit;

namespace OffWorkWidget.Tests;

public sealed class StressAndConcurrencyTests
{
    private static string CreateTempDir(string prefix)
    {
        string path = Path.Combine(Path.GetTempPath(), $"offwork-stress-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    [Fact]
    public async Task PrivacyStore_HighConcurrencyWriteQueue_100ParallelWrites_ZeroBusyErrors()
    {
        string dir = CreateTempDir("sqlite-concurrent");
        string dbPath = Path.Combine(dir, "privacy.db");
        try
        {
            using var store = new PrivacyStore(dbPath, initialSalary: 10000m);
            var tasks = new List<Task>(100);
            for (int i = 0; i < 100; i++)
            {
                int idx = i;
                tasks.Add(Task.Run(async () =>
                {
                    if (idx % 4 == 0)
                        await store.WriteAsync(w => w.AddCoins(10), PrivacyStore.Changes.Balance);
                    else if (idx % 4 == 1)
                        await store.WriteAsync(w => w.SetEarthTextureQuality(idx % 2), PrivacyStore.Changes.Parameters);
                    else if (idx % 4 == 2)
                        await store.WriteAsync(w => w.SetKoi3DWaterStyle(idx % 2), PrivacyStore.Changes.Parameters);
                    else
                        await store.WriteAsync(w => w.SetKoi3DHungryFollowHours(2 + (idx % 7)), PrivacyStore.Changes.Parameters);
                }));
            }

            await Task.WhenAll(tasks);
            await store.DrainWritesAsync();

            // 500 first-install starter coins + 25 coin-add tasks * 10 coins = 750 exact (no lost writes, no SQLITE_BUSY)
            Assert.Equal(PrivacyStore.FirstInstallStarterCoins + 250, store.CoinBalance);
            Assert.Equal(250, store.CoinCount);
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void All24ShopEffects_UnlockSelectAndBoundaryParameters_FullMatrix()
    {
        string dir = CreateTempDir("all-effects");
        string dbPath = Path.Combine(dir, "privacy.db");
        try
        {
            using var store = new PrivacyStore(dbPath, initialSalary: 8000m);
            foreach (var desc in EffectCatalog.All)
            {
                if (desc.Id == 0) continue;

                // Top up coins for each effect and unlock
                store.AddCoins(desc.Price);
                Assert.True(store.UnlockEffect(desc.Id), $"Failed to unlock effect {desc.Id} ({desc.Name})");
                Assert.True(store.EffectUnlocked(desc.Id));

                store.SelectEffect(desc.Id);
                Assert.Equal(desc.Id, store.SelectedEffect);

                // Boundary parameter write: min & max valid extremes
                var minP = new EffectParameters(desc.MinCount, 0.3, 0.5, desc.MinOpacity, -1.5);
                var maxP = new EffectParameters(desc.MaxCount, 2.2, 1.8, 100, 1.5);
                Assert.True(minP.IsValidFor(desc.Id));
                Assert.True(maxP.IsValidFor(desc.Id));

                store.SetEffectParameters(desc.Id, minP);
                Assert.Equal(minP, store.GetEffectParameters(desc.Id));

                store.SetEffectParameters(desc.Id, maxP);
                Assert.Equal(maxP, store.GetEffectParameters(desc.Id));

                // Restore defaults deletes override cleanly
                store.SetEffectParameters(desc.Id, desc.Defaults);
                Assert.Equal(desc.Defaults, store.GetEffectParameters(desc.Id));
            }

            Assert.True(store.AllShopEffectsUnlocked());
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void PresentationState_Exhaustive1024StateMatrix_HoldsAllInvariants()
    {
        var state = new WidgetPresentationState();
        int checkedStates = 0;

        for (int mask = 0; mask < 1024; mask++)
        {
            bool stealth = (mask & 1) != 0;
            bool idleDim = (mask & 2) != 0;
            bool idleMin = (mask & 4) != 0;
            bool hideAll = (mask & 8) != 0;
            bool petHidden = (mask & 16) != 0;
            bool compact = (mask & 32) != 0;
            bool showSalary = (mask & 64) != 0;
            bool showCoinJar = (mask & 128) != 0;
            bool pointerIn = (mask & 256) != 0;
            bool wakeActive = (mask & 512) != 0;

            var s = new Settings
            {
                Scale = 0.5 + (mask % 11) * 0.1,
                PetId = petHidden ? "none" : "polar-bear",
                CompactCardWithoutPet = compact,
                StealthClockMode = stealth,
                IdleTextDimEnabled = idleDim,
                IdleMinimalMode = idleMin,
                HideAllText = hideAll,
                IdleTextOpacity = (mask * 17) % 101,
                ShowSalaryLayout = showSalary,
                ShowCoinJar = showCoinJar
            };
            state.AppearancePreviewWakeActive = wakeActive;

            // Invariant 1: Stealth mode ALWAYS exempts HideAllText and suppresses CoinJar
            if (stealth)
            {
                Assert.False(state.GetEffectiveHideAllText(s));
                Assert.False(state.IsTextAlwaysHidden(s));
                Assert.False(state.GetEffectiveShowCoinJar(s));
            }

            // Invariant 2: Physical scale always clamped [0.375, 1.125]
            double phys = state.GetPhysicalScale(s);
            Assert.InRange(phys, 0.3749, 1.1251);

            // Invariant 3: Logical width always positive & sane
            double w = state.GetWidgetLogicalWidth(s, shownWidgetWidth: 380);
            Assert.InRange(w, 236, 380);

            // Invariant 4: Text cannot simultaneously be AlwaysHidden and Awake
            Assert.False(state.IsTextAlwaysHidden(s) && state.IsTextAwake(s, pointerIn));

            checkedStates++;
        }

        Assert.Equal(1024, checkedStates);
    }

    [Fact]
    public void AllScheduleModes_400DaySweep_NeverThrowsOrOverflows()
    {
        string dir = CreateTempDir("sched-sweep");
        try
        {
            var cal = new ChinaHolidayCalendar(dir);
            var modes = new[]
            {
                new Settings { RestDays = 65, UseChinaHolidays = true, Calendar = cal },
                new Settings { RestDays = 1, UseChinaHolidays = true, Calendar = cal },
                new Settings { AlternatingWeekends = true, DoubleRestWeekStart = "2026-01-05", UseChinaHolidays = true, Calendar = cal },
                new Settings { RestDays = 0, UseChinaHolidays = false },
                new Settings { RestDays = 127, UseChinaHolidays = false }
            };

            var start = new DateTime(2026, 1, 1, 14, 30, 0);
            foreach (var s in modes)
            {
                for (int d = 0; d < 400; d++)
                {
                    var now = start.AddDays(d);
                    _ = Logic.WorkingDay(now, s);
                    _ = Logic.UntilRest(now, s);
                    _ = Logic.UntilPay(now, s.PayDay);
                    decimal earned = Logic.Earned(now, s);
                    Assert.True(earned >= 0m);
                    _ = Logic.EarnedSinceLastPayday(now, s);
                    _ = Logic.NapWindow(now, s);
                    _ = Logic.NextWorkStart(now, s);
                    int effYear = cal.EffectiveYear(now);
                    Assert.InRange(effYear, now.Year, now.Year + 1);
                }
            }
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public async Task HighFrequencyStress_DragTransitionsAndCircuitBreaker_ZeroDeadlocksOrNaN()
    {
        // 1. 10,000 drag ticks across 1..240Hz
        double vx = 0, vy = 0;
        int snapX = 0, snapY = 0;
        var rng = new Random(42);
        for (int i = 0; i < 10_000; i++)
        {
            double dt = 1.0 / (1 + (i % 240));
            int dx = rng.Next(-120, 121);
            int dy = rng.Next(-120, 121);
            (vx, vy) = WidgetDragPhysics.SmoothVelocity(vx, vy, dx, dy, 1.0, dt);
            Assert.True(double.IsFinite(vx) && double.IsFinite(vy));
            var (sx, sy) = WidgetDragPhysics.SnapToEdgesWithHysteresis(
                rng.Next(-1920, 3840), rng.Next(-1080, 2160), 300, 150,
                -1920, -1080, 3840, 2160, 12, Math.Sqrt(vx * vx + vy * vy), ref snapX, ref snapY);
            Assert.InRange(sx, -1920, 3840);
            Assert.InRange(sy, -1080, 2160);
        }

        // 2. 5,000 rapid interleaved layout host transitions
        var coord = new WidgetTransitionCoordinator();
        var kinds = new[]
        {
            WidgetHostTransitionKind.ScalePreview,
            WidgetHostTransitionKind.PetSwitch,
            WidgetHostTransitionKind.StealthSwitch,
            WidgetHostTransitionKind.SalaryLayout
        };
        int activeCount = 0;
        for (int i = 0; i < 5_000; i++)
        {
            var next = kinds[rng.Next(kinds.Length)];
            bool same = coord.IsActive(next);
            coord.Begin(next, () => activeCount--);
            if (!same) activeCount++;
            Assert.Equal(1, activeCount);
            if (i % 7 == 0)
            {
                coord.Complete(next);
                activeCount--;
                Assert.Equal(0, activeCount);
            }
        }
        coord.AbortActive();
        Assert.Equal(0, activeCount);

        // 3. Multi-threaded SourceCircuitBreaker stress across 500 windows
        var breaker = new SourceCircuitBreaker(maxEntries: 64, baseCooldownMs: 500, maxCooldownMs: 4000);
        var workers = new Task[8];
        for (int t = 0; t < workers.Length; t++)
        {
            int seed = t + 100;
            workers[t] = Task.Run(() =>
            {
                var r = new Random(seed);
                for (int i = 0; i < 500; i++)
                {
                    var h = new IntPtr(r.Next(1, 501));
                    long now = 1000L + i * 25L;
                    _ = breaker.IsOpen(h, now);
                    if (i % 3 == 0) breaker.RecordFailure(h, now);
                    else if (i % 5 == 0) breaker.RecordSuccess(h);
                }
            });
        }
        await Task.WhenAll(workers);
        Assert.True(breaker.TrackedCount <= 64);
    }
}
