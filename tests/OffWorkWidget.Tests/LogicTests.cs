using System;
using System.Collections.Generic;
using OffWorkWidget;
using Xunit;

namespace OffWorkWidget.Tests;

public sealed class LogicTests
{
    private static Settings DefaultSettings() => new Settings
    {
        Start = "09:00",
        End = "18:00",
        LunchStart = "12:00",
        LunchEnd = "13:00",
        Salary = 10000m,
        WorkDays = 20m, // daily = 500
        PayDay = 10,
        UseChinaHolidays = false,
        RestDays = 65 // Sun + Sat
    };

    [Fact]
    public void Earned_RespectsLunchBreakAndCapsAtDailyWage()
    {
        var s = DefaultSettings();
        // Monday 2026-03-02 (workday): 8 effective working hours (9-12, 13-18)
        var monday = new DateTime(2026, 3, 2);

        Assert.Equal(0m, Logic.Earned(monday.AddHours(8.5), s));
        Assert.Equal(187.5m, Logic.Earned(monday.AddHours(12), s)); // 3/8 of 500
        Assert.Equal(187.5m, Logic.Earned(monday.AddHours(12.5), s)); // frozen during lunch
        Assert.Equal(187.5m, Logic.Earned(monday.AddHours(13), s)); // still 3/8 at lunch end
        Assert.Equal(500m, Logic.Earned(monday.AddHours(18), s));
        Assert.Equal(500m, Logic.Earned(monday.AddHours(20), s));
    }

    [Fact]
    public void Earned_IsZeroOnRestDay()
    {
        var s = DefaultSettings();
        var saturday = new DateTime(2026, 3, 7, 15, 0, 0);
        Assert.False(Logic.WorkingDay(saturday, s));
        Assert.Equal(0m, Logic.Earned(saturday, s));
    }

    [Fact]
    public void DateAdjustments_OverrideWeeklyRestRules()
    {
        var s = DefaultSettings();
        var saturday = new DateTime(2026, 3, 7);
        var monday = new DateTime(2026, 3, 9);

        s.DateAdjustments.Add(new DateAdjustment { Date = "2026-03-07", IsWorkday = true });
        s.DateAdjustments.Add(new DateAdjustment { Date = "2026-03-09", IsWorkday = false });

        Assert.True(Logic.WorkingDay(saturday, s));
        Assert.False(Logic.WorkingDay(monday, s));
    }

    [Fact]
    public void ChinaHolidayCalendar_AppliesOfficialHolidayAndMakeUpWorkday()
    {
        var calendar = new ChinaHolidayCalendar(System.IO.Path.Combine(System.IO.Path.GetTempPath(), "offwork-test-holidays"));
        bool loaded = calendar.LoadJson(2026, """
        {
          "year": 2026,
          "papers": ["https://www.gov.cn/zhengce/content/2025-11/content_000000.htm"],
          "days": [
            { "name": "劳动节", "date": "2026-05-01", "isOffDay": true },
            { "name": "劳动节调休", "date": "2026-05-09", "isOffDay": false }
          ]
        }
        """);
        Assert.True(loaded);
        Assert.False(calendar.LoadJson(2026, """
        {
          "year": 2026,
          "papers": ["https://evil.example.com/fake.htm"],
          "days": [{ "name": "假", "date": "2026-05-01", "isOffDay": true }]
        }
        """));

        var s = DefaultSettings();
        s.UseChinaHolidays = true;
        s.Calendar = calendar;

        // 2026-05-01 is Friday (official holiday -> not working day)
        Assert.False(Logic.WorkingDay(new DateTime(2026, 5, 1), s));
        // 2026-05-09 is Saturday (make-up workday -> working day)
        Assert.True(Logic.WorkingDay(new DateTime(2026, 5, 9), s));
    }

    [Fact]
    public void AlternatingWeekends_SwapsDoubleAndSingleRestEveryWeek()
    {
        var s = DefaultSettings();
        s.AlternatingWeekends = true;
        s.DoubleRestWeekStart = "2026-03-02"; // Monday of double-rest week

        var doubleRestSat = new DateTime(2026, 3, 7);
        var singleRestSat = new DateTime(2026, 3, 14);
        var singleRestSun = new DateTime(2026, 3, 15);

        Assert.False(Logic.WorkingDay(doubleRestSat, s));
        Assert.True(Logic.WorkingDay(singleRestSat, s));
        Assert.False(Logic.WorkingDay(singleRestSun, s));
    }

    [Fact]
    public void UntilPay_HandlesShortMonthAndNextMonthRollover()
    {
        // Payday 31 in February 2026 clamps to Feb 28
        Assert.Equal(3, Logic.UntilPay(new DateTime(2026, 2, 25), 31));
        Assert.Equal(0, Logic.UntilPay(new DateTime(2026, 2, 28), 31));
        // After March 10 payday, rolls to April 10
        Assert.Equal(30, Logic.UntilPay(new DateTime(2026, 3, 11), 10));
    }

    [Fact]
    public void AllocateWishProgress_SequentialAndSplitModes()
    {
        var wishes = new List<WishEntry>
        {
            new() { Name = "耳机", Target = 1000m },
            new() { Name = "键盘", Target = 600m }
        };

        decimal[] seq = Logic.AllocateWishProgress(wishes, "sequential", 1200m);
        Assert.Equal(1000m, seq[0]);
        Assert.Equal(200m, seq[1]);

        decimal[] split = Logic.AllocateWishProgress(wishes, "split", 1400m);
        // First pass: 700 each -> index 1 caps at 600, leftover 100 goes to index 0 -> 800
        Assert.Equal(800m, split[0]);
        Assert.Equal(600m, split[1]);
    }

    [Fact]
    public void Repair_FixesCorruptedSettingsWithoutResettingValidFields()
    {
        var s = DefaultSettings();
        s.Start = "25:99";
        s.End = "08:00";
        s.Salary = -500m;
        s.WorkDays = 0m;
        s.PayDay = 42;
        s.Scale = double.NaN;
        s.AmountVisibleSeconds = -10;
        s.ReminderPosition = "invalid-pos";
        s.PetId = "lihua-cat";

        Logic.Repair(s);

        Assert.Equal("09:00", s.Start);
        Assert.Equal("18:00", s.End);
        Assert.Equal(0m, s.Salary);
        Assert.Equal(21.75m, s.WorkDays);
        Assert.Equal(10, s.PayDay);
        Assert.Equal(1.0, s.Scale);
        Assert.Equal(0, s.AmountVisibleSeconds);
        Assert.Equal("bottom-right", s.ReminderPosition);
        Assert.Equal("lihua-cat", s.PetId); // valid field untouched
    }

    [Fact]
    public void Validate_RejectsInvalidScheduleAndValidatesDefaults()
    {
        var valid = DefaultSettings();
        Logic.Validate(valid);

        var bad = DefaultSettings();
        bad.Start = "18:00";
        bad.End = "09:00";
        Assert.Throws<FormatException>(() => Logic.Validate(bad));
    }
}
