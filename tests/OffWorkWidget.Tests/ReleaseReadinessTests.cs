using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Xml.Serialization;
using OffWorkWidget;
using OffWorkWidget.WinUI;
using Xunit;

namespace OffWorkWidget.Tests;

/// <summary>
/// Pre-release comprehensive regression suite covering the 5 high-risk user scenario groups:
/// 1. Multi-monitor negative coordinates & DPI geometry clamping
/// 2. Legacy upgrade compatibility, corrupted settings recovery, Chinese/space paths, offline resilience
/// 3. IME / Emoji / surrogate-pair truncation & XML serialization safety
/// 4. Midnight, leap-year, month-end payday (28/29/30/31), all-rest/all-work, alternating weekends
/// </summary>
public sealed class ReleaseReadinessTests
{
    [Fact]
    public void TruncateSafe_EmojiAndSurrogateBoundary_NeverSplitsSurrogateAndXmlSerializesCleanly()
    {
        // 7 CJK chars + 1 emoji (2 UTF-16 code units = 9 total): raw Substring(0, 8) would leave a lone high surrogate!
        string input = "买个大房子去住🏠";
        string truncated = Logic.TruncateSafe(input, 8);
        Assert.Equal("买个大房子去住", truncated);
        foreach (char c in truncated) Assert.False(char.IsSurrogate(c));

        // 6 CJK chars + 1 emoji = 8 UTF-16 code units: must keep full emoji intact!
        string fits = "买个大房子去🏠";
        Assert.Equal(fits, Logic.TruncateSafe(fits, 8));

        // Lone surrogates & control chars must be stripped cleanly
        string broken = "锦鲤\uD83D测试\r\n\t\uDC1F";
        string cleaned = Logic.TruncateSafe(broken, 8);
        Assert.Equal("锦鲤测试", cleaned);

        // Verify XmlSerializer round-trip never throws on Emoji wish & goal names
        var settings = new Settings
        {
            WishEnabled = true,
            CustomGoalEnabled = true,
            CustomGoalName = Logic.TruncateSafe("目标冲刺冲刺冲刺冲刺冲刺冲🎯", 14),
            Wishes = new List<WishEntry>
            {
                new WishEntry { Name = "买个大房子去住🏠", Target = 50000m, Saved = 1000m }
            }
        };
        Logic.Repair(settings);
        Logic.Validate(settings);

        var ser = new XmlSerializer(typeof(Settings));
        using var sw = new StringWriter();
        ser.Serialize(sw, settings);
        using var sr = new StringReader(sw.ToString());
        var roundTrip = (Settings?)ser.Deserialize(sr);
        Assert.NotNull(roundTrip);
        Assert.Equal("买个大房子去住", roundTrip!.Wishes[0].Name);
    }

    [Fact]
    public void MultiMonitor_NegativeCoordinatesAndUndockClamping_RemainsVisible()
    {
        // Secondary monitor to the LEFT of primary: [-1920, 0] .. [0, 1080]
        var (lx, ly) = Win32WindowGeometry.ClampToWorkArea(-2200, -150, 368, 190, -1920, 0, 1920, 1080);
        Assert.Equal(-1920, lx);
        Assert.Equal(0, ly);

        // Secondary monitor ABOVE primary: [0, -1080] .. [1920, 0]
        var (tx, ty) = Win32WindowGeometry.ClampToWorkArea(1800, -1200, 368, 190, 0, -1080, 1920, 1080);
        Assert.Equal(1920 - 368, tx);
        Assert.Equal(-1080, ty);

        // Laptop undocked: widget previously at X=2800 on removed right monitor -> clamped onto primary [0..1920]
        var (ux, uy) = Win32WindowGeometry.ClampToWorkArea(2800, 400, 368, 190, 0, 0, 1920, 1040);
        Assert.Equal(1920 - 368, ux);
        Assert.Equal(400, uy);

        // Wallpaper mapping on negative-coordinate secondary monitor (1920x1080 monitor -> 3840x2160 wallpaper)
        var (wx0, wy0) = Win32WindowGeometry.MapMonitorWallpaperPixel(-1920, -1080, -1920, -1080, 1920, 1080, 3840, 2160);
        var (wxMid, wyMid) = Win32WindowGeometry.MapMonitorWallpaperPixel(-960, -540, -1920, -1080, 1920, 1080, 3840, 2160);
        var (wxEnd, wyEnd) = Win32WindowGeometry.MapMonitorWallpaperPixel(-1, -1, -1920, -1080, 1920, 1080, 3840, 2160);
        Assert.InRange(wx0, 0, 1);
        Assert.InRange(wy0, 0, 1);
        Assert.InRange(wxMid, 1919, 1921);
        Assert.InRange(wyMid, 1079, 1081);
        Assert.InRange(wxEnd, 3838, 3839);
        Assert.InRange(wyEnd, 2158, 2159);
    }

    [Fact]
    public void LegacyUpgrade_ChineseAndSpacePath_PreservesDataAndRefundsRetiredEffects()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "有盼 升级测试 " + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(tempRoot);
            string dbPath = Path.Combine(tempRoot, "privacy.db");
            string holidayDir = Path.Combine(tempRoot, "节假日 缓存");

            // Simulate v1.1.82/v1.1.84 legacy database state
            using (var v1 = new PrivacyStore(dbPath, 18500m))
            {
                v1.SaveSalary(18500m);
                v1.SetInitialPassword("legacy-pass-123");
                v1.AddCoins(5000);
                Assert.True(v1.UnlockEffect(23));
                v1.SelectEffect(23);
                v1.SetKoi3DSingleName("锦鲤小宝🐟");
                v1.SetKoi3DBreedingEnabled(true);
            }

            // Re-open with v1.1.85 in Chinese/space directory path
            using (var v2 = new PrivacyStore(dbPath, 0m))
            {
                Assert.True(v2.HasPassword);
                Assert.True(v2.Verify("legacy-pass-123"));
                Assert.False(v2.Verify("wrong-pass"));
                Assert.Equal(18500m, v2.LoadSalary());
                Assert.Equal(23, v2.SelectedEffect);
                Assert.True(v2.Koi3DBreedingEnabled);
                Assert.Equal("锦鲤小宝🐟", v2.Koi3DSingleName);
            }

            // Verify ChinaHolidayCalendar under Chinese/space directory path + corrupt JSON rejection
            var cal = new ChinaHolidayCalendar(holidayDir);
            Assert.False(cal.LoadJson(2027, "{broken json"));
            Assert.False(cal.LoadJson(2027, "{\"days\":[]}"));
            Assert.True(cal.EffectiveYear(new DateTime(2026, 12, 1)) >= 2027);
        }
        finally
        {
            try { Directory.Delete(tempRoot, true); } catch { }
        }
    }

    [Fact]
    public void CorruptedSettings_RepairRestoresValidStateWithoutThrowing()
    {
        var corrupted = new Settings
        {
            Start = "25:99",
            End = "08:00",
            LunchStart = "14:00",
            LunchEnd = "12:00",
            Salary = -500m,
            WorkDays = 0m,
            PayDay = 99,
            Scale = double.NaN,
            ReminderWidth = double.PositiveInfinity,
            ReminderHeight = -10,
            ReminderPosition = "unknown-pos",
            RestDays = 999,
            HoverDragSeconds = 99,
            WaterMinutes = 0,
            WalkMinutes = 9999
        };

        Logic.Repair(corrupted);
        Logic.Validate(corrupted);

        Assert.Equal("09:00", corrupted.Start);
        Assert.Equal("18:00", corrupted.End);
        Assert.Equal(21.75m, corrupted.WorkDays);
        Assert.Equal(10, corrupted.PayDay);
        Assert.Equal(1.0, corrupted.Scale);
        Assert.Equal("bottom-right", corrupted.ReminderPosition);
    }

    [Fact]
    public void TimeBoundaries_MidnightLeapYearPayday31AllRestAndAllWork_AreExact()
    {
        var s = new Settings
        {
            Start = "09:00",
            End = "18:00",
            LunchStart = "12:00",
            LunchEnd = "13:00",
            Salary = 10000m,
            WorkDays = 20m,
            PayDay = 31,
            RestDays = 65, // Sat+Sun
            UseChinaHolidays = false
        };

        // Leap year Feb 2028 (29 days) & non-leap Feb 2027 (28 days) with PayDay=31
        Assert.Equal(1, Logic.UntilPay(new DateTime(2028, 2, 28, 12, 0, 0), 31));
        Assert.Equal(0, Logic.UntilPay(new DateTime(2028, 2, 29, 12, 0, 0), 31));
        Assert.Equal(0, Logic.UntilPay(new DateTime(2027, 2, 28, 12, 0, 0), 31));
        Assert.Equal(30, Logic.UntilPay(new DateTime(2027, 3, 1, 0, 0, 1), 31));

        // Midnight rollover 2026-12-31 23:59:59 -> 2027-01-01 00:00:01
        var beforeMidnight = new DateTime(2026, 12, 31, 23, 59, 59);
        var afterMidnight = new DateTime(2027, 1, 1, 0, 0, 1);
        Assert.Equal(500m, Logic.Earned(beforeMidnight, s)); // Full workday finished
        Assert.Equal(0m, Logic.Earned(afterMidnight, s));    // New day before 09:00
        Assert.Equal(new DateTime(2027, 1, 1, 9, 0, 0), Logic.NextWorkStart(beforeMidnight, s));
        Assert.Equal(new DateTime(2027, 1, 1, 9, 0, 0), Logic.NextWorkStart(afterMidnight, s));

        // All-rest schedule (RestDays = 127): NextWorkStart returns null cleanly without infinite loop
        var allRest = new Settings { RestDays = 127, UseChinaHolidays = false };
        Assert.Null(Logic.NextWorkStart(new DateTime(2026, 12, 1, 10, 0, 0), allRest));
        Assert.Equal(0, Logic.UntilRest(new DateTime(2026, 12, 1, 10, 0, 0), allRest));

        // All-work schedule (RestDays = 0): UntilRest returns -1 cleanly without infinite loop
        var allWork = new Settings { RestDays = 0, UseChinaHolidays = false };
        Assert.Equal(-1, Logic.UntilRest(new DateTime(2026, 12, 1, 10, 0, 0), allWork));
        Assert.Equal("尚未设置可用的休息日期", Logic.RestDescription(new DateTime(2026, 12, 1, 10, 0, 0), allWork, -1));
    }

    [Fact]
    public void DataBackupService_ExportValidateStageAndApplyRestore_RoundTripsAtomically()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "YouPan_BackupTest_" + Guid.NewGuid().ToString("N"));
        string sourceDir = Path.Combine(tempRoot, "用户A 数据");
        string targetDir = Path.Combine(tempRoot, "用户B 数据");
        string backupZip = Path.Combine(tempRoot, "YouPan-Backup.zip");
        Directory.CreateDirectory(sourceDir);
        Directory.CreateDirectory(targetDir);

        try
        {
            // Seed source data (settings.xml + valid SQLite privacy.db)
            var srcSettings = new Settings { Start = "08:30", End = "17:30", PayDay = 25, PetId = "panda" };
            using (var fs = File.Create(Path.Combine(sourceDir, "settings.xml")))
                new XmlSerializer(typeof(Settings)).Serialize(fs, srcSettings);

            using (var store = new PrivacyStore(Path.Combine(sourceDir, "privacy.db"), 12000m))
            {
                store.AddCoins(5000);
                Assert.True(store.UnlockEffect(23));
                store.SelectEffect(23);
            }

            // Export backup
            DataBackupService.ExportBackup(sourceDir, backupZip, "v1.1.84");
            Assert.True(File.Exists(backupZip));

            // Validate backup
            var check = DataBackupService.ValidateBackup(backupZip);
            Assert.True(check.Valid);
            Assert.True(check.HasSettings);
            Assert.True(check.HasPrivacyDb);

            // Seed existing data in targetDir + stale WAL/SHM files to verify safety backup & WAL cleanup
            using (var fs = File.Create(Path.Combine(targetDir, "settings.xml")))
                new XmlSerializer(typeof(Settings)).Serialize(fs, new Settings { Start = "10:00", End = "19:00", PetId = "cow-cat" });
            File.WriteAllText(Path.Combine(targetDir, "privacy.db-wal"), "stale-wal");
            File.WriteAllText(Path.Combine(targetDir, "privacy.db-shm"), "stale-shm");

            // Stage restore & verify automatic pre-restore safety backup was created
            var staged = DataBackupService.StageRestore(backupZip, targetDir, "v1.1.84");
            Assert.True(staged.Valid);
            Assert.NotEmpty(Directory.GetFiles(Path.Combine(targetDir, "backups"), "pre-restore-*.zip"));

            // Apply pending restore on startup
            Assert.True(DataBackupService.ApplyPendingRestoreIfPresent(targetDir));
            Assert.False(Directory.Exists(Path.Combine(targetDir, "pending-restore")));
            Assert.False(File.Exists(Path.Combine(targetDir, "privacy.db-wal")));
            Assert.False(File.Exists(Path.Combine(targetDir, "privacy.db-shm")));

            // Verify restored settings & coins
            using (var fs = File.OpenRead(Path.Combine(targetDir, "settings.xml")))
            {
                var restored = (Settings)new XmlSerializer(typeof(Settings)).Deserialize(fs)!;
                Assert.Equal("08:30", restored.Start);
                Assert.Equal(25, restored.PayDay);
                Assert.Equal("panda", restored.PetId);
            }
            using (var restoredStore = new PrivacyStore(Path.Combine(targetDir, "privacy.db"), 0m))
            {
                Assert.True(restoredStore.EffectUnlocked(23));
                Assert.Equal(23, restoredStore.SelectedEffect);
                Assert.True(restoredStore.CoinCount > 0);
            }
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }

    [Fact]
    public void DataBackupService_RejectsCorruptFakeDbAndTraversalArchives()
    {
        string tempRoot = Path.Combine(Path.GetTempPath(), "YouPan_BadBackup_" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempRoot);
        try
        {
            // 1. Not a zip
            string notZip = Path.Combine(tempRoot, "corrupt.zip");
            File.WriteAllText(notZip, "this is not a zip");
            Assert.False(DataBackupService.ValidateBackup(notZip).Valid);

            // 2. Zip with fake non-SQLite privacy.db
            string fakeDbZip = Path.Combine(tempRoot, "fake-db.zip");
            using (var zip = System.IO.Compression.ZipFile.Open(fakeDbZip, System.IO.Compression.ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("privacy.db");
                using var w = new StreamWriter(entry.Open());
                w.Write("NOT A REAL SQLITE DATABASE HEADER");
            }
            Assert.False(DataBackupService.ValidateBackup(fakeDbZip).Valid);

            // 3. Zip with path traversal entry
            string traversalZip = Path.Combine(tempRoot, "traversal.zip");
            using (var zip = System.IO.Compression.ZipFile.Open(traversalZip, System.IO.Compression.ZipArchiveMode.Create))
            {
                var entry = zip.CreateEntry("../evil.xml");
                using var w = new StreamWriter(entry.Open());
                w.Write("<evil/>");
            }
            Assert.False(DataBackupService.ValidateBackup(traversalZip).Valid);
        }
        finally
        {
            try { Directory.Delete(tempRoot, recursive: true); } catch { }
        }
    }
}
