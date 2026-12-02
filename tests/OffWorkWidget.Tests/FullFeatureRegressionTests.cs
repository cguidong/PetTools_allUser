using System;
using System.IO;
using System.Threading.Tasks;
using System.Xml.Serialization;
using OffWorkWidget;
using OffWorkWidget.WinUI;
using Xunit;

namespace OffWorkWidget.Tests;

public sealed class FullFeatureRegressionTests
{
    private static string CreateTempDir(string prefix)
    {
        string path = Path.Combine(Path.GetTempPath(), $"offwork-{prefix}-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    [Fact]
    public void HolidayCalendar_AutoAdvancesToNextYearOnceAllCurrentYearDatesPassed()
    {
        string dir = CreateTempDir("holidays");
        try
        {
            var cal = new ChinaHolidayCalendar(dir);
            // Embedded china-holidays-2026.json ends at 2026-10-10
            Assert.True(cal.HasYear(2026));

            // Mid-2026 and exact last adjustment day (2026-10-10) stay on 2026
            Assert.Equal(2026, cal.EffectiveYear(new DateTime(2026, 5, 1)));
            Assert.Equal(2026, cal.EffectiveYear(new DateTime(2026, 10, 10)));
            Assert.Equal("2026 年节假日已就绪", cal.Status(cal.EffectiveYear(new DateTime(2026, 10, 10))));

            // After 2026-10-10 (e.g. 2026-10-11 or 2026-12-01), automatically advances to 2027
            Assert.Equal(2027, cal.EffectiveYear(new DateTime(2026, 10, 11)));
            Assert.Equal(2027, cal.EffectiveYear(new DateTime(2026, 12, 1)));
            Assert.Contains("2027 年", cal.Status(cal.EffectiveYear(new DateTime(2026, 12, 1))));

            // Once 2027 data is loaded, status immediately reflects 2027 ready
            bool loaded2027 = cal.LoadJson(2027, """
            {
              "year": 2027,
              "papers": ["https://www.gov.cn/zhengce/content/2026-11/content_000001.htm"],
              "days": [
                { "name": "元旦", "date": "2027-01-01", "isOffDay": true }
              ]
            }
            """);
            Assert.True(loaded2027);
            Assert.Equal("2027 年节假日已就绪", cal.Status(cal.EffectiveYear(new DateTime(2026, 12, 1))));
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void ReminderSchedule_TriggersInWorkHours_ResetsOnLunchAndSleepGaps()
    {
        var s = new Settings
        {
            Start = "09:00",
            End = "18:00",
            LunchStart = "12:00",
            LunchEnd = "13:00",
            WaterReminder = true,
            WalkReminder = true,
            WaterMinutes = 1, // 60s
            WalkMinutes = 2,  // 120s
            UseChinaHolidays = false,
            RestDays = 65
        };

        var sched = new ReminderSchedule();
        var t0 = new DateTime(2026, 3, 2, 10, 0, 0); // Monday work hour
        var elapsed = TimeSpan.Zero;

        // Tick every 10s for 60s -> water due (1) at 60s
        Assert.Equal(0, sched.Tick(t0, elapsed, s));
        int waterHits = 0, walkHits = 0;
        for (int step = 1; step <= 12; step++)
        {
            elapsed += TimeSpan.FromSeconds(10);
            int due = sched.Tick(t0.AddSeconds(step * 10), elapsed, s);
            if ((due & 1) != 0) waterHits++;
            if ((due & 2) != 0) walkHits++;
        }
        Assert.Equal(2, waterHits);
        Assert.Equal(1, walkHits);

        // Entering lunch resets counters cleanly
        var lunchTime = new DateTime(2026, 3, 2, 12, 0, 5);
        Assert.Equal(0, sched.Tick(lunchTime, elapsed + TimeSpan.FromSeconds(5), s));

        // Large sleep jump (>15s) does NOT burst-fire reminders
        Assert.Equal(0, sched.Tick(t0.AddMinutes(30), elapsed + TimeSpan.FromMinutes(30), s));
    }

    [Fact]
    public void ComplexSchedules_NapWindow_AndEdgeRestMasks_NeverThrowOrLoopInfinitely()
    {
        var s = new Settings
        {
            Start = "09:00",
            End = "18:00",
            LunchStart = "12:00",
            LunchEnd = "13:00",
            UseChinaHolidays = false,
            RestDays = 1, // Single rest: Sunday only
            WorkScheduleMode = "single",
            WorkSchedules = new()
            {
                new WorkScheduleProfile
                {
                    Mode = "single",
                    Start = "09:00",
                    End = "18:00",
                    SaturdayEnabled = true,
                    SaturdayStart = "09:30",
                    SaturdayEnd = "12:30"
                }
            }
        };

        // Saturday uses Saturday custom hours
        var sat = new DateTime(2026, 3, 7);
        Assert.Equal((new TimeSpan(9, 30, 0), new TimeSpan(12, 30, 0)), Logic.WorkHours(sat, s));

        // Nap window during weekday lunch returns Lunch = true
        var mondayLunch = new DateTime(2026, 3, 2, 12, 15, 0);
        var nap = Logic.NapWindow(mondayLunch, s);
        Assert.NotNull(nap);
        Assert.True(nap!.Value.Lunch);

        // Extreme masks: all 7 days rest (127) and 0 days rest (0)
        var allRest = new Settings { RestDays = 127, UseChinaHolidays = false };
        Assert.Null(Logic.NextWorkStart(new DateTime(2026, 3, 2, 10, 0, 0), allRest));
        Assert.Equal(0, Logic.UntilRest(new DateTime(2026, 3, 2, 10, 0, 0), allRest));

        var noRest = new Settings { RestDays = 0, UseChinaHolidays = false };
        Assert.Equal(-1, Logic.UntilRest(new DateTime(2026, 3, 2, 10, 0, 0), noRest));
    }

    [Fact]
    public void SettingsXml_LegacyMigrationAndRepair_RoundTripsCleanly()
    {
        // Legacy settings XML with old single-wish fields and out-of-range values
        const string legacyXml = """
        <?xml version="1.0" encoding="utf-8"?>
        <Settings>
          <Start>09:00</Start>
          <End>18:00</End>
          <LunchEnabled>false</LunchEnabled>
          <Salary>12000</Salary>
          <WorkDays>21.75</WorkDays>
          <PayDay>15</PayDay>
          <WishEnabled>true</WishEnabled>
          <WishName>旅行基金</WishName>
          <WishTarget>5000</WishTarget>
          <WishSaved>1000</WishSaved>
          <Scale>9.99</Scale>
        </Settings>
        """;

        var ser = new XmlSerializer(typeof(Settings));
        Settings loaded;
        using (var sr = new StringReader(legacyXml))
            loaded = (Settings)ser.Deserialize(sr)!;

        Logic.Repair(loaded);
        Logic.Validate(loaded);

        Assert.Equal(1.0, loaded.Scale);
        Assert.Single(loaded.Wishes);
        Assert.Equal("旅行基金", loaded.Wishes[0].Name);
        Assert.Equal(5000m, loaded.Wishes[0].Target);
        Assert.Equal(1000m, loaded.Wishes[0].Saved);
    }

    [Fact]
    public async Task PrivacyStore_EndToEnd_CredentialsCoinsEffectsAndKoi3DBreeding()
    {
        string dir = CreateTempDir("privacy");
        string dbPath = Path.Combine(dir, "privacy.db");
        try
        {
            using (var store = new PrivacyStore(dbPath, initialSalary: 8888.50m))
            {
                // 1. DPAPI Salary & Repository interfaces
                ICredentialsRepository creds = store.Credentials;
                ICoinShopRepository shop = store.CoinShop;
                IKoiColonyRepository koi = store.KoiColony;

                Assert.Equal(8888.50m, creds.LoadSalary());
                Assert.False(creds.HasPassword);

                creds.SetInitialPassword("123456");
                Assert.True(creds.HasPassword);
                Assert.False(await store.VerifyAsync("000000"));
                Assert.Equal(1, creds.UnlockFailures);
                Assert.True(await store.VerifyAsync("123456"));
                Assert.Equal(0, creds.UnlockFailures);

                creds.ChangePassword("123456", "654321");
                Assert.True(creds.Verify("654321"));

                creds.SaveSalary(15000m);
                Assert.Equal(15000m, creds.LoadSalary());

                // 2. Coin Shop, 500 first-install starter coins, 9999 balance cap & Effect unlocking
                Assert.Equal(PrivacyStore.FirstInstallStarterCoins, shop.CoinBalance);
                Assert.False(shop.UnlockEffect(EffectCatalog.Koi3DId)); // insufficient balance (need 2000)
                Assert.True(shop.UnlockEffect(1)); // price = 100
                Assert.Equal(PrivacyStore.FirstInstallStarterCoins - 100, shop.CoinBalance);
                Assert.True(shop.EffectUnlocked(1));
                store.AddCoins(500);
                Assert.Equal(PrivacyStore.FirstInstallStarterCoins + 400, shop.CoinBalance);

                shop.SelectEffect(1);
                Assert.Equal(1, shop.SelectedEffect);

                var customParams = EffectCatalog.GetDefaults(1) with { Opacity = 77 };
                shop.SetEffectParameters(1, customParams);
                Assert.Equal(77, shop.GetEffectParameters(1).Opacity);

                // Balance caps at 9999
                store.AddCoins(20000);
                Assert.Equal(PrivacyStore.CoinBalanceLimit, shop.CoinBalance);

                // 3. Background serialized write queue
                await store.WriteAsync(w => w.SetEarthTextureQuality(1));
                Assert.Equal(1, store.EarthTextureQuality);

                // 4. 3D Koi single growth + breeding colony + minimum-2 floor protection
                Assert.True(shop.UnlockEffect(EffectCatalog.Koi3DId));
                shop.SelectEffect(EffectCatalog.Koi3DId);

                store.SetKoi3DSingleName("小锦");
                Assert.Equal("小锦", store.Koi3DSingleName);
                Assert.True(store.TryRecordKoi3DDailyFeed(out _));
                Assert.Equal(1, koi.Koi3DGrowthDays);

                store.SetKoi3DBreedingEnabled(true);
                Assert.True(koi.Koi3DBreedingEnabled);
                Assert.Equal(2, koi.GetKoi3DActiveColony().Length);

                // Cannot release below minimum 2 fish floor
                Assert.False(store.ReleaseKoi3DFish(0, out _));
                Assert.Equal(2, koi.GetKoi3DActiveColony().Length);

                // Confirm a birth -> 3 fish (or still 2 if rare dystocia roll? ConfirmKoi3DBirth retries or handles outcome)
                var outcome = store.ConfirmKoi3DBirth(out _, out _, bypassPendingCheck: true);
                Assert.NotEqual(PrivacyStore.Koi3DBirthOutcome.None, outcome);
                if (store.GetKoi3DActiveColony().Length >= 3)
                {
                    Assert.True(store.SetKoi3DBreedingFishName(2, "三宝"));
                    Assert.Equal("三宝", store.GetKoi3DBreedingFishList()[2].CustomName);
                    Assert.True(store.ReleaseKoi3DFish(2, out _));
                }
                Assert.Equal(2, koi.GetKoi3DActiveColony().Length);

                // 5. Forgot password resets salary to 0 and sets new password
                await creds.ResetPasswordAndSalaryAsync("999999");
                Assert.Equal(0m, creds.LoadSalary());
                Assert.True(creds.Verify("999999"));

                await store.DrainWritesAsync();
            }

            // Re-open database from disk to verify full persistence
            using (var reopened = new PrivacyStore(dbPath, initialSalary: 1234m))
            {
                Assert.True(reopened.HasPassword);
                Assert.True(reopened.Verify("999999"));
                Assert.Equal(0m, reopened.LoadSalary());
                Assert.True(reopened.EffectUnlocked(EffectCatalog.Koi3DId));
                Assert.Equal(EffectCatalog.Koi3DId, reopened.SelectedEffect);
                Assert.True(reopened.Koi3DBreedingEnabled);
                Assert.Equal(2, reopened.GetKoi3DActiveColony().Length);
            }
        }
        finally { try { Directory.Delete(dir, true); } catch { } }
    }

    [Fact]
    public void DragPhysics_AndKoiFollowTime_StayFiniteAcross1To200Hz()
    {
        // Velocity smoothing stays finite and clamped across 1Hz (1s), 60Hz (16.7ms), and 200Hz (5ms)
        double vx = 0, vy = 0;
        foreach (double dt in new[] { 1.0, 1.0 / 60.0, 0.005, 0.0005 })
        {
            (vx, vy) = WidgetDragPhysics.SmoothVelocity(vx, vy, dxPx: 40, dyPx: -25, velScale: 1.0, elapsedSec: dt);
            Assert.True(double.IsFinite(vx) && double.IsFinite(vy));
            Assert.InRange(vx, -WidgetDragPhysics.MaxAxisVelocityDipPerSec, WidgetDragPhysics.MaxAxisVelocityDipPerSec);
            Assert.InRange(vy, -WidgetDragPhysics.MaxAxisVelocityDipPerSec, WidgetDragPhysics.MaxAxisVelocityDipPerSec);
        }

        // Edge hysteresis prevents oscillation near screen edge
        int snapX = 0, snapY = 0;
        var (sx1, _) = WidgetDragPhysics.SnapToEdgesWithHysteresis(8, 200, 300, 150, 0, 0, 1920, 1080, 12, 300, ref snapX, ref snapY);
        Assert.Equal(0, sx1);
        Assert.Equal(-1, snapX);
        // Pulling past release threshold releases snap cleanly
        var (sx2, _) = WidgetDragPhysics.SnapToEdgesWithHysteresis(30, 200, 300, 150, 0, 0, 1920, 1080, 12, 300, ref snapX, ref snapY);
        Assert.Equal(30, sx2);
        Assert.Equal(0, snapX);

        // Koi3D follow time normalization [2..8]
        Assert.Equal(4.0, Koi3DFollowTime.NormalizeHours(4.0));
        Assert.Equal(2.0, Koi3DFollowTime.NormalizeHours(-5.0));
        Assert.Equal(8.0, Koi3DFollowTime.NormalizeHours(999.0));
    }
}
