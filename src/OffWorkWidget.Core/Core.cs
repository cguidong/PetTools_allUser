using System;
using System.Globalization;

namespace OffWorkWidget
{
    public class DateAdjustment
    {
        public string Date = "";
        public bool IsWorkday;
    }
    public class DayWorkTime
    {
        public int Day;
        public bool Enabled = false;
        public string Start = "09:00";
        public string End = "18:00";
    }
    public class WorkScheduleProfile
    {
        public string Mode = "";
        public string Start = "09:00";
        public string End = "18:00";
        public System.Collections.Generic.List<DayWorkTime> DayTimes = new System.Collections.Generic.List<DayWorkTime>();
        public bool SaturdayEnabled = false;
        public string SaturdayStart = "09:00";
        public string SaturdayEnd = "12:00";
    }
    public static class HoverEffects
    {
        public const string Halo = "halo";
        public const string Aurora = "aurora";
        public const string Orbit = "orbit";
        public static string Normalize(string? value) =>
            value == Aurora || value == "ticks" ? Aurora
            : value == Orbit ? Orbit
            : Halo;
        public static string DisplayName(string? value)
        {
            string normalized = Normalize(value);
            return normalized == Aurora ? "极光"
                : normalized == Orbit ? "轨道"
                : "柔光";
        }
    }
    public class WishEntry
    {
        public string Id = Guid.NewGuid().ToString("N");
        public string Name = "";
        public decimal Target = 0;
        public decimal Saved = 0;
    }
    public class Settings
    {
        public string Start = "09:00";
        public string End = "18:00";
        public bool LunchEnabled = true; // Retained for compatibility with older settings files.
        public string LunchStart = "12:00";
        public string LunchEnd = "13:00";
        public string WorkScheduleMode = "";
        public System.Collections.Generic.List<WorkScheduleProfile> WorkSchedules = new System.Collections.Generic.List<WorkScheduleProfile>();
        public decimal Salary = 8000;
        public decimal WorkDays = 21.75m;
        public int PayDay = 10;
        public bool Topmost = true;
        public bool MouseClickThrough = false;
        public bool AllowScreenCapture = false;
        public System.Collections.Generic.List<DisplayPositionEntry> DisplayPositions = new();
        public bool StealthClockMode = false;
        public string StealthHotkey = "Ctrl+Shift+H";
        public bool CustomGoalEnabled = false;
        public string CustomGoalName = "";
        public string CustomGoalDate = "";
        public string CustomGoalStartDate = "";
        public bool WelcomeHintDismissed = false;
        public int WelcomeHintDismissedVersion = 0;
        public int HoverDragSeconds = 1;
        public string HoverEffect = HoverEffects.Orbit;
        public bool NightMode = false;
        public bool AutomaticAppearance = true;
        public string PetId = "polar-bear";
        public bool CompactCardWithoutPet = true;
        public bool ShowStatsCard = true;
        public bool IdleTextDimEnabled = false;
        public bool IdleMinimalMode = false;
        public bool HideAllText = false;
        public int IdleTextOpacity = 25;
        public bool UseChinaHolidays = true;
        internal ChinaHolidayCalendar? Calendar;
        public int RestDays = 65; // Sunday = bit 0, Saturday = bit 6.
        public int SingleRestDays = 1;
        public int DoubleRestDays = 65;
        public bool AlternatingWeekends = false;
        public string DoubleRestWeekStart = "";
        public System.Collections.Generic.List<DateAdjustment> DateAdjustments = new System.Collections.Generic.List<DateAdjustment>();
        public bool WishEnabled = false;
        public System.Collections.Generic.List<WishEntry> Wishes = new System.Collections.Generic.List<WishEntry>();
        public string WishAllocation = "sequential";
        public string WishStartDate = "";
        // Legacy single-wish fields, kept only to migrate existing settings files.
        public string WishName = "";
        public decimal WishTarget = 0;
        public decimal WishSaved = 0;
        public bool HideAmount = true;
        public bool ShowSalaryLayout = false;
        public bool ShowCoinJar = false;
        public double CoinJarX = -1;
        public double CoinJarY = -1;
        public int AmountVisibleSeconds = 0;
        public bool WaterReminder = true;
        public bool WalkReminder = true;
        public bool ReminderPopup = false;
        public string ReminderPosition = "bottom-right";
        public int ReminderX = 0;
        public int ReminderY = 0;
        public double ReminderWidth = 360;
        public double ReminderHeight = 205;
        public int WaterMinutes = 60;
        public int WalkMinutes = 90;
        public double Scale = 1;
        public int ScaleReferenceVersion = 1;
        public double X = -1;
        public double Y = -1;
        public string UpdateLastAttemptUtc = "";
        public int UpdateCheckFailureCount;
        public string StoreUpdateLastAttemptUtc = "";
        public int StoreUpdateCheckFailureCount;
        public string StoreUpdateAvailableForVersion = "";
        public string IgnoredUpdateVersion = "";
        public string CachedStoreUpdateVersion = "";
        public string IgnoredStoreUpdateVersion = "";
        public string CachedUpdateVersion = "";
        public string CachedUpdateTag = "";
        public string CachedUpdateNotes = "";
        public string CachedUpdateInstallerName = "";
        public string CachedUpdateInstallerUrl = "";
        public long CachedUpdateInstallerSize = 0;
        public string CachedUpdateSha256Name = "";
        public string CachedUpdateSha256Url = "";
        public string CachedUpdatePublishedUtc = "";
    }
    public static class Logic
    {
        public const int MaxWishes = 8;
        public static void NormalizeWishes(Settings s)
        {
            if (s.Wishes == null) s.Wishes = new System.Collections.Generic.List<WishEntry>();
            if (s.WishAllocation != "sequential" && s.WishAllocation != "split") s.WishAllocation = "sequential";
            s.Wishes.RemoveAll(w => w == null);
            if (s.Wishes.Count == 0 &&
                !string.IsNullOrWhiteSpace(s.WishName) && s.WishTarget > 0 && s.WishSaved >= 0)
                s.Wishes.Add(new WishEntry { Name = s.WishName.Trim(), Target = s.WishTarget, Saved = s.WishSaved });
            var wishIds = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var wish in s.Wishes)
            {
                if (!Guid.TryParseExact(wish.Id, "N", out _) || !wishIds.Add(wish.Id))
                {
                    wish.Id = Guid.NewGuid().ToString("N");
                    wishIds.Add(wish.Id);
                }
                wish.Name = TruncateSafe(wish.Name, 8);
            }
            var first = s.Wishes.Count > 0 ? s.Wishes[0] : null;
            if (first != null)
            {
                s.WishName = first.Name;
                s.WishTarget = first.Target;
                s.WishSaved = first.Saved;
            }
        }
        /// <summary>
        /// Trims control characters, strips lone UTF-16 surrogates, and truncates to at most
        /// <paramref name="maxChars"/> UTF-16 code units without ever splitting a surrogate pair (e.g. Emoji).
        /// Prevents XmlSerializer ArgumentException and broken glyph rendering.
        /// </summary>
        public static string TruncateSafe(string? value, int maxChars)
        {
            if (string.IsNullOrWhiteSpace(value) || maxChars <= 0) return "";
            string cleaned = value.Replace("\r", "").Replace("\n", "").Replace("\t", " ").Trim();
            if (cleaned.Length == 0) return "";
            var sb = new System.Text.StringBuilder(Math.Min(cleaned.Length, maxChars));
            for (int i = 0; i < cleaned.Length; i++)
            {
                char c = cleaned[i];
                if (char.IsHighSurrogate(c))
                {
                    if (i + 1 < cleaned.Length && char.IsLowSurrogate(cleaned[i + 1]))
                    {
                        if (sb.Length + 2 > maxChars) break;
                        sb.Append(c);
                        sb.Append(cleaned[i + 1]);
                        i++;
                    }
                    // Skip lone high surrogate
                    continue;
                }
                if (char.IsLowSurrogate(c) || char.IsControl(c)) continue;
                if (sb.Length + 1 > maxChars) break;
                sb.Append(c);
            }
            return sb.ToString().Trim();
        }

        public static TimeSpan Time(string value)
        {
            TimeSpan t;
            if (!TimeSpan.TryParseExact(value, @"hh\:mm", CultureInfo.InvariantCulture, out t) || t.TotalHours >= 24)
                throw new FormatException("时间请填写为 HH:mm，例如 09:00。");
            return t;
        }
        public static int RestDayCount(int mask)
        {
            int count = 0;
            for (int day = 0; day < 7; day++) if ((mask & (1 << day)) != 0) count++;
            return count;
        }
        public static string ScheduleMode(Settings s)
        {
            if (s.AlternatingWeekends) return "alternating";
            if (s.WorkScheduleMode == "custom") return "custom";
            int count = RestDayCount(s.RestDays);
            return count == 2 ? "double" : count == 1 ? "single" : "custom";
        }
        public static (TimeSpan Start, TimeSpan End) WorkHours(DateTime date, Settings s)
        {
            string mode = ScheduleMode(s);
            if (s.WorkSchedules != null) foreach (var profile in s.WorkSchedules)
            {
                if (profile == null || profile.Mode != mode) continue;
                var dayTime = mode == "double" ? null : DayTime(profile, (int)date.DayOfWeek);
                return dayTime != null && dayTime.Enabled
                    ? (Time(dayTime.Start), Time(dayTime.End))
                    : (Time(profile.Start), Time(profile.End));
            }
            return (Time(s.Start), Time(s.End));
        }
        public static DayWorkTime? DayTime(WorkScheduleProfile profile, int day)
        {
            if (profile.DayTimes != null) foreach (var entry in profile.DayTimes)
                if (entry != null && entry.Day == day) return entry;
            return day == 6 && profile.SaturdayEnabled
                ? new DayWorkTime { Day = 6, Enabled = true, Start = profile.SaturdayStart, End = profile.SaturdayEnd }
                : null;
        }
        public static bool WorkingDay(DateTime d, Settings s)
        {
            string date = d.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
            if(s.DateAdjustments != null) foreach(var adjustment in s.DateAdjustments) if(adjustment.Date == date) return adjustment.IsWorkday;
            bool workday; if(s.UseChinaHolidays && s.Calendar != null && s.Calendar.TryGetWorkday(d,out workday)) return workday;
            return (RestDaysForWeek(d, s) & (1 << (int)d.DayOfWeek)) == 0;
        }
        public static DateTime WeekStart(DateTime date) => date.Date.AddDays(-((int)date.DayOfWeek + 6) % 7);
        public static int RestDaysForWeek(DateTime date, Settings s)
        {
            if (!s.AlternatingWeekends) return s.RestDays;
            DateTime anchor;
            if (!DateTime.TryParseExact(s.DoubleRestWeekStart, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out anchor))
                anchor = new DateTime(2024, 1, 1);
            int weeks = (WeekStart(date) - WeekStart(anchor)).Days / 7;
            return weeks % 2 == 0 ? 65 : 1;
        }
        public static bool RestStarted(DateTime now, Settings s, int days)
        {
            return days == 0 || (days == 1 && now.TimeOfDay >= WorkHours(now, s).End);
        }
        public static bool IsLunchTime(DateTime now, Settings s)
        {
            try
            {
                var start = Time(s.LunchStart);
                var end = Time(s.LunchEnd);
                return end > start && now.TimeOfDay >= start && now.TimeOfDay < end;
            }
            catch (FormatException) { return false; }
        }
        public static bool LunchCovered(DateTime date, Settings s)
        {
            var hours = WorkHours(date, s);
            var lunchStart = Time(s.LunchStart);
            var lunchEnd = Time(s.LunchEnd);
            return lunchEnd > lunchStart && hours.Start <= lunchStart && lunchEnd <= hours.End;
        }
        public static bool IsWorkdayLunch(DateTime now, Settings s)
        {
            try { return WorkingDay(now, s) && LunchCovered(now, s) && IsLunchTime(now, s); }
            catch (FormatException) { return false; }
        }
        public static (DateTime? PlayFrom, DateTime End, bool Lunch)? NapWindow(DateTime now, Settings s)
        {
            bool workday = WorkingDay(now, s);
            if (workday)
            {
                var hours = WorkHours(now, s);
                var lunchStartTime = Time(s.LunchStart);
                var lunchEndTime = Time(s.LunchEnd);
                var lunchStart = now.Date.Add(lunchStartTime);
                var lunchEnd = now.Date.Add(lunchEndTime);
                if (hours.Start <= lunchStartTime && lunchEndTime <= hours.End &&
                    now >= lunchStart && now < lunchEnd) return (lunchStart, lunchEnd, true);
                if (now.TimeOfDay >= hours.Start && now.TimeOfDay < hours.End) return null;
            }
            var next = NextWorkStart(now, s);
            if (!next.HasValue || next.Value <= now) return null;
            DateTime? playFrom = null;
            // Only replay the transition when the app opens right at a work end.
            for (int i = 0; i <= 1; i++)
            {
                var date = now.Date.AddDays(-i);
                if (!WorkingDay(date, s)) continue;
                var end = date.Date.Add(WorkHours(date, s).End);
                var age = now - end;
                if (age >= TimeSpan.Zero && age <= TimeSpan.FromSeconds(6)) { playFrom = end; break; }
            }
            return (playFrom, next.Value, false);
        }
        public static DateTime? NextWorkStart(DateTime now, Settings s)
        {
            DateTime? StartOn(DateTime date)
            {
                if (!WorkingDay(date, s)) return null;
                DateTime start = date.Date.Add(WorkHours(date, s).Start);
                return start >= now ? start : null;
            }
            if (s.RestDays == 127 && !s.AlternatingWeekends)
            {
                DateTime? nearest = null;
                var candidates = new System.Collections.Generic.List<DateTime>();
                if (s.DateAdjustments != null) foreach (var adjustment in s.DateAdjustments)
                    if (DateTime.TryParseExact(adjustment.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime date) && date >= now.Date) candidates.Add(date);
                if (s.UseChinaHolidays && s.Calendar != null) candidates.AddRange(s.Calendar.KnownDates);
                foreach (DateTime date in candidates)
                {
                    var start = StartOn(date);
                    if (start.HasValue && (!nearest.HasValue || start.Value < nearest.Value)) nearest = start;
                }
                return nearest;
            }
            int limit = 7 * (1 + (s.DateAdjustments?.Count ?? 0) + (s.UseChinaHolidays && s.Calendar != null ? s.Calendar.RuleCount : 0)) + 1;
            limit = Math.Min(limit, (DateTime.MaxValue.Date - now.Date).Days + 1);
            for (int i = 0; i < limit; i++)
            {
                var start = StartOn(now.Date.AddDays(i));
                if (start.HasValue) return start;
            }
            return null;
        }
        public static string RestDescription(DateTime now, Settings s, int days)
        {
            if(days < 0) return "尚未设置可用的休息日期";
            DateTime date = now.Date.AddDays(days);
            string reason = s.AlternatingWeekends ? "大小周休息日" : "每周休息日", key = date.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture);
            bool manual = false;
            if(s.DateAdjustments != null) foreach(var adjustment in s.DateAdjustments)
                if(adjustment.Date == key) { manual = true; reason = "手动调休"; break; }
            bool workday;
            if(!manual && s.UseChinaHolidays && s.Calendar != null && s.Calendar.TryGetWorkday(date,out workday) && !workday) reason = "中国节假日安排";
            return (days == 0 ? "今天休息" : RestStarted(now, s, days) ? "已进入休息，本轮休息日" : "下次休息") + "：" + key + "（" + reason + "）";
        }
        public static int UntilRest(DateTime now, Settings s)
        {
            if(s.RestDays == 0 && !s.AlternatingWeekends)
            {
                int nearest = int.MaxValue;
                var candidates = new System.Collections.Generic.List<DateTime>();
                if(s.DateAdjustments != null) foreach(var adjustment in s.DateAdjustments)
                {
                    DateTime date;
                    if(DateTime.TryParseExact(adjustment.Date,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out date)) candidates.Add(date);
                }
                if(s.UseChinaHolidays && s.Calendar != null) candidates.AddRange(s.Calendar.KnownDates);
                foreach(DateTime date in candidates) if(date >= now.Date && !WorkingDay(date,s)) nearest = Math.Min(nearest,(date - now.Date).Days);
                return nearest == int.MaxValue ? -1 : nearest;
            }
            int limit = 7 * (1 + (s.DateAdjustments == null ? 0 : s.DateAdjustments.Count) + (s.UseChinaHolidays && s.Calendar != null ? s.Calendar.RuleCount : 0));
            limit = Math.Min(limit,(DateTime.MaxValue.Date - now.Date).Days + 1);
            for (int i = 0; i < limit; i++) if (!WorkingDay(now.Date.AddDays(i), s)) return i;
            return -1;
        }
        public static decimal Earned(DateTime now, Settings s)
        {
            if (!WorkingDay(now, s)) return 0;
            var hours = WorkHours(now, s);
            double start = hours.Start.TotalSeconds, end = hours.End.TotalSeconds;
            double elapsed = Math.Max(0, Math.Min(end - start, now.TimeOfDay.TotalSeconds - start));
            double duration = end - start;
            // Lunch is always applied, including when an older settings file stored false.
            double lunchStart = Math.Max(start, Time(s.LunchStart).TotalSeconds);
            double lunchEnd = Math.Min(end, Time(s.LunchEnd).TotalSeconds);
            if (lunchEnd > lunchStart)
            {
                duration -= lunchEnd - lunchStart;
                elapsed -= Math.Max(0, Math.Min(now.TimeOfDay.TotalSeconds, lunchEnd) - lunchStart);
            }
            double ratio = duration > 0 ? Math.Max(0, Math.Min(1, elapsed / duration)) : 0;
            return s.Salary / s.WorkDays * (decimal)ratio;
        }
        public static decimal EarnedSinceLastPayday(DateTime now, Settings s) =>
            EarnedSince(CurrentPayCycleStart(now, s), now, s);
        public static DateTime CurrentPayCycleStart(DateTime now, Settings s)
        {
            DateTime currentPay = PayDate(now.Year, now.Month, s.PayDay);
            if (now.Date >= currentPay) return currentPay;
            DateTime previous = now.AddMonths(-1);
            return PayDate(previous.Year, previous.Month, s.PayDay);
        }
        public static decimal EarnedSince(DateTime startDate, DateTime now, Settings s)
        {
            decimal total = 0;
            int count = CountWorkingDays(startDate.Date, now.Date, s);
            if (count > 0)
            {
                try { total = s.Salary / s.WorkDays * count; }
                catch (OverflowException) { total = decimal.MaxValue; }
            }
            return AddNonnegativeClamped(total, Earned(now, s));
        }
        static int CountWorkingDays(DateTime start, DateTime end, Settings s)
        {
            int days = (end - start).Days;
            if (days <= 0) return 0;
            // Weekly schedules repeat after 7 days, alternating weekends after
            // 14. Count whole cycles once, then correct only explicit overrides.
            int cycle = s.AlternatingWeekends ? 14 : 7;
            int count = 0, cycleWorkdays = 0;
            bool Scheduled(DateTime date) => (RestDaysForWeek(date, s) & (1 << (int)date.DayOfWeek)) == 0;
            if (days >= cycle)
            {
                for (int i = 0; i < cycle; i++) if (Scheduled(start.AddDays(i))) cycleWorkdays++;
                count = days / cycle * cycleWorkdays;
            }
            for (int i = 0; i < days % cycle; i++) if (Scheduled(start.AddDays(i))) count++;
            var exceptions = new System.Collections.Generic.HashSet<DateTime>();
            if (s.DateAdjustments != null) foreach (var adjustment in s.DateAdjustments)
                if (adjustment != null && DateTime.TryParseExact(adjustment.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture,
                    DateTimeStyles.None, out DateTime date) && date >= start && date < end) exceptions.Add(date);
            if (s.UseChinaHolidays && s.Calendar != null) foreach (DateTime date in s.Calendar.KnownDates)
                if (date >= start && date < end) exceptions.Add(date);
            foreach (DateTime date in exceptions)
                count += (WorkingDay(date, s) ? 1 : 0) - (Scheduled(date) ? 1 : 0);
            return count;
        }
        // Wish progress uses a fixed anchor so it never drops back at payday.
        public static decimal WishEarned(DateTime now, Settings s)
        {
            if (DateTime.TryParseExact(s.WishStartDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime start) && start <= now.Date)
                return EarnedSince(start, now, s);
            return EarnedSinceLastPayday(now, s);
        }
        public static decimal WishPool(DateTime now, Settings s)
        {
            decimal pool = WishEarned(now, s);
            if (s.Wishes != null) foreach (var wish in s.Wishes)
                if (wish != null && !string.IsNullOrWhiteSpace(wish.Name) && wish.Target > 0 && wish.Saved >= 0)
                    pool = AddNonnegativeClamped(pool, Math.Max(0, wish.Saved));
            return pool;
        }
        static decimal AddNonnegativeClamped(decimal left, decimal right) =>
            right > decimal.MaxValue - left ? decimal.MaxValue : left + right;

        public static decimal RemainingWorkdays(decimal remaining, decimal dailyWage)
        {
            if (remaining <= 0 || dailyWage <= 0) return 0;
            // Both inputs may be valid decimals while their quotient overflows.
            if (dailyWage < 1 && remaining > decimal.MaxValue * dailyWage) return decimal.MaxValue;
            return Math.Ceiling(remaining / dailyWage);
        }
        public static decimal[] AllocateWishProgress(System.Collections.Generic.IReadOnlyList<WishEntry>? wishes, string allocation, decimal pool)
        {
            if (wishes == null) return Array.Empty<decimal>();
            int count = wishes.Count;
            var result = new decimal[count];
            if (count == 0) return result;
            if (allocation != "split")
            {
                decimal remaining = pool;
                for (int i = 0; i < count; i++)
                {
                    decimal target = Math.Max(0, wishes[i].Target);
                    decimal progress = target > 0 ? Math.Min(target, remaining) : 0;
                    result[i] = progress;
                    remaining = Math.Max(0, remaining - progress);
                }
                return result;
            }
            var unmet = new System.Collections.Generic.List<int>();
            for (int i = 0; i < count; i++) if (wishes[i].Target > 0) unmet.Add(i);
            decimal unassigned = pool;
            while (unassigned > .005m && unmet.Count > 0)
            {
                decimal share = unassigned / unmet.Count;
                decimal assigned = 0;
                for (int k = unmet.Count - 1; k >= 0; k--)
                {
                    int index = unmet[k];
                    decimal need = Math.Max(0, wishes[index].Target - result[index]);
                    decimal add = Math.Min(need, share);
                    result[index] += add; assigned += add;
                    if (result[index] >= wishes[index].Target - .005m) unmet.RemoveAt(k);
                }
                if (assigned <= .005m) break;
                unassigned -= assigned;
            }
            return result;
        }
        static DateTime PayDate(int year, int month, int day) =>
            new DateTime(year, month, Math.Min(day, DateTime.DaysInMonth(year, month)));
        public static int UntilPay(DateTime now, int day)
        {
            DateTime pay = new DateTime(now.Year, now.Month, Math.Min(day, DateTime.DaysInMonth(now.Year, now.Month)));
            if (pay < now.Date) { DateTime next = now.AddMonths(1); pay = new DateTime(next.Year, next.Month, Math.Min(day, DateTime.DaysInMonth(next.Year, next.Month))); }
            return (pay - now.Date).Days;
        }
        // Repair individual fields so one bad value cannot discard every setting.
        public static void Repair(Settings s)
        {
            if (s == null) return;
            static bool ValidTime(string? value, out TimeSpan time)
            {
                try { time = Time(value ?? ""); return true; }
                catch (FormatException) { time = default; return false; }
            }
            if (!ValidTime(s.Start, out TimeSpan start) || !ValidTime(s.End, out TimeSpan end) || end <= start)
            { s.Start = "09:00"; s.End = "18:00"; }
            if (!ValidTime(s.LunchStart, out TimeSpan lunchStart) || !ValidTime(s.LunchEnd, out TimeSpan lunchEnd) || lunchEnd <= lunchStart)
            { s.LunchStart = "12:00"; s.LunchEnd = "13:00"; }
            if (s.WorkScheduleMode != "" && s.WorkScheduleMode != "double" && s.WorkScheduleMode != "single" && s.WorkScheduleMode != "alternating" && s.WorkScheduleMode != "custom")
                s.WorkScheduleMode = "";
            if (s.WorkSchedules != null)
            {
                var seenModes = new System.Collections.Generic.HashSet<string>();
                s.WorkSchedules.RemoveAll(p => p == null || (p.Mode != "double" && p.Mode != "single" && p.Mode != "alternating" && p.Mode != "custom") || !seenModes.Add(p.Mode));
                foreach (var profile in s.WorkSchedules)
                {
                    if (!ValidTime(profile.Start, out TimeSpan ps) || !ValidTime(profile.End, out TimeSpan pe) || pe <= ps)
                    { profile.Start = "09:00"; profile.End = "18:00"; }
                    if (profile.DayTimes != null)
                    {
                        var seenDays = new System.Collections.Generic.HashSet<int>();
                        profile.DayTimes.RemoveAll(d => d == null || d.Day < 0 || d.Day > 6 || !seenDays.Add(d.Day) ||
                            (d.Enabled && (!ValidTime(d.Start, out TimeSpan ds) || !ValidTime(d.End, out TimeSpan de) || de <= ds)));
                    }
                    if (profile.SaturdayEnabled &&
                        (!ValidTime(profile.SaturdayStart, out TimeSpan ss) || !ValidTime(profile.SaturdayEnd, out TimeSpan se) || se <= ss))
                        profile.SaturdayEnabled = false;
                }
            }
            if (s.Salary < 0 || s.Salary > 100000000) s.Salary = Math.Clamp(s.Salary, 0, 100000000);
            if (s.WorkDays <= 0 || s.WorkDays > 31) s.WorkDays = 21.75m;
            if (s.PayDay < 1 || s.PayDay > 31) s.PayDay = 10;
            if (s.WaterMinutes < 1 || s.WaterMinutes > 720) s.WaterMinutes = 60;
            if (s.WalkMinutes < 1 || s.WalkMinutes > 720) s.WalkMinutes = 90;
            if (s.HoverDragSeconds < 1 || s.HoverDragSeconds > 3) s.HoverDragSeconds = 1;
            if (s.AmountVisibleSeconds < 0 || s.AmountVisibleSeconds > 86400) s.AmountVisibleSeconds = 0;
            if (s.ReminderPosition != "custom" && s.ReminderPosition != "center" && s.ReminderPosition != "top-left" && s.ReminderPosition != "top-center" && s.ReminderPosition != "top-right" &&
                s.ReminderPosition != "center-left" && s.ReminderPosition != "center-right" && s.ReminderPosition != "bottom-left" &&
                s.ReminderPosition != "bottom-center" && s.ReminderPosition != "bottom-right")
                s.ReminderPosition = "bottom-right";
            if (double.IsNaN(s.ReminderWidth) || double.IsInfinity(s.ReminderWidth) || s.ReminderWidth < 280 || s.ReminderWidth > 800) s.ReminderWidth = 360;
            if (double.IsNaN(s.ReminderHeight) || double.IsInfinity(s.ReminderHeight) || s.ReminderHeight < 190 || s.ReminderHeight > 600) s.ReminderHeight = 205;
            if (s.RestDays < 0 || s.RestDays > 127) s.RestDays = 65;
            if (s.SingleRestDays < 0 || s.SingleRestDays > 127 || RestDayCount(s.SingleRestDays) != 1) s.SingleRestDays = 1;
            if (s.DoubleRestDays < 0 || s.DoubleRestDays > 127 || RestDayCount(s.DoubleRestDays) != 2) s.DoubleRestDays = 65;
            if (s.AlternatingWeekends &&
                (!DateTime.TryParseExact(s.DoubleRestWeekStart, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime anchor) || anchor.DayOfWeek != DayOfWeek.Monday))
                s.DoubleRestWeekStart = WeekStart(DateTime.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (s.DateAdjustments != null)
            {
                var seenDates = new System.Collections.Generic.HashSet<string>();
                s.DateAdjustments.RemoveAll(a => a == null ||
                    !DateTime.TryParseExact(a.Date, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out _) || !seenDates.Add(a.Date));
            }
            if (double.IsNaN(s.Scale) || double.IsInfinity(s.Scale) || s.Scale < .5 || s.Scale > 1.5) s.Scale = 1;
            NormalizeWishes(s);
            s.Wishes.RemoveAll(w => w == null || string.IsNullOrWhiteSpace(w.Name) || w.Target <= 0 || w.Target > 100000000 || w.Saved < 0 || w.Saved > 100000000);
            if (s.Wishes.Count > MaxWishes) s.Wishes.RemoveRange(MaxWishes, s.Wishes.Count - MaxWishes);
        }
        public static void Validate(Settings s)
        {
            NormalizeWishes(s);
            if (Time(s.End) <= Time(s.Start)) throw new FormatException("下班时间须晚于上班时间，当前版本支持当天班次。");
            // Validate lunch even when an older settings file stored LunchEnabled=false.
            try
            {
                if (Time(s.LunchEnd) <= Time(s.LunchStart)) throw new FormatException();
            }
            catch (FormatException) { throw new FormatException("午休结束时间须晚于开始时间，格式为 HH:mm。"); }
            var modes = new System.Collections.Generic.HashSet<string>();
            if (s.WorkScheduleMode != "" && s.WorkScheduleMode != "double" && s.WorkScheduleMode != "single" && s.WorkScheduleMode != "alternating" && s.WorkScheduleMode != "custom")
                throw new FormatException("工作时间所属休息规则无效。");
            if (s.WorkSchedules != null) foreach (var profile in s.WorkSchedules)
            {
                if (profile == null || (profile.Mode != "double" && profile.Mode != "single" && profile.Mode != "alternating" && profile.Mode != "custom") || !modes.Add(profile.Mode))
                    throw new FormatException("工作时间所属休息规则无效或重复。");
                string label = profile.Mode == "double" ? "双休" : profile.Mode == "single" ? "单休" : profile.Mode == "alternating" ? "大小周" : "自定义";
                try
                {
                    if (Time(profile.End) <= Time(profile.Start)) throw new FormatException();
                }
                catch (FormatException) { throw new FormatException(label + "下班时间须晚于上班时间，格式为 HH:mm。"); }
                var days = new System.Collections.Generic.HashSet<int>();
                if (profile.DayTimes != null) foreach (var entry in profile.DayTimes)
                {
                    if (entry == null || entry.Day < 0 || entry.Day > 6 || !days.Add(entry.Day))
                        throw new FormatException(label + "独立时段的星期无效或重复。");
                    if (!entry.Enabled) continue;
                    string dayLabel = new[] { "周日", "周一", "周二", "周三", "周四", "周五", "周六" }[entry.Day];
                    try
                    {
                        if (Time(entry.End) <= Time(entry.Start)) throw new FormatException();
                    }
                    catch (FormatException) { throw new FormatException(label + dayLabel + "下班时间须晚于上班时间，格式为 HH:mm。"); }
                }
                if (profile.SaturdayEnabled)
                {
                    try
                    {
                        if (Time(profile.SaturdayEnd) <= Time(profile.SaturdayStart)) throw new FormatException();
                    }
                    catch (FormatException) { throw new FormatException(label + "周六下班时间须晚于上班时间，格式为 HH:mm。"); }
                }
            }
            if (s.Salary < 0 || s.Salary > 100000000 || s.WorkDays <= 0 || s.WorkDays > 31 || s.PayDay < 1 || s.PayDay > 31)
                throw new FormatException("请检查月薪、月计薪天数（大于 0 且不超过 31）和发薪日（1–31）。");
            try { _ = 100000000m / s.WorkDays; }
            catch (OverflowException) { throw new FormatException("计薪天数过小，超出薪资计算范围，请增大计薪天数。"); }
            if (s.WishEnabled)
            {
                if (s.Wishes.Count > MaxWishes) throw new FormatException($"小心愿最多添加 {MaxWishes} 个。");
                if (s.WishAllocation != "sequential" && s.WishAllocation != "split") throw new FormatException("多心愿进度分配方式无效。");
                foreach (var wish in s.Wishes)
                {
                    if (string.IsNullOrWhiteSpace(wish.Name)) throw new FormatException("请填写心愿名称。");
                    if (wish.Name.Trim().Length > 8) throw new FormatException("心愿名称最多 8 个字符。");
                    if (wish.Target <= 0 || wish.Target > 100000000m) throw new FormatException("心愿目标金额须大于 0 且不超过 1 亿元。");
                    if (wish.Saved < 0 || wish.Saved > 100000000m) throw new FormatException("已攒金额须在 0 到 1 亿元之间。");
                }
            }
            if (s.WaterMinutes < 1 || s.WaterMinutes > 720 || s.WalkMinutes < 1 || s.WalkMinutes > 720) throw new FormatException("提醒间隔须为 1–720 分钟。");
            if (s.ReminderPosition != "custom" && s.ReminderPosition != "center" && s.ReminderPosition != "top-left" && s.ReminderPosition != "top-center" && s.ReminderPosition != "top-right" &&
                s.ReminderPosition != "center-left" && s.ReminderPosition != "center-right" && s.ReminderPosition != "bottom-left" &&
                s.ReminderPosition != "bottom-center" && s.ReminderPosition != "bottom-right")
                throw new FormatException("提醒弹窗位置无效。");
            if (double.IsNaN(s.ReminderWidth) || double.IsInfinity(s.ReminderWidth) || s.ReminderWidth < 280 || s.ReminderWidth > 800 ||
                double.IsNaN(s.ReminderHeight) || double.IsInfinity(s.ReminderHeight) || s.ReminderHeight < 190 || s.ReminderHeight > 600)
                throw new FormatException("提醒弹窗宽度须为 280–800，高度须为 190–600。");
            if (s.HoverDragSeconds < 1 || s.HoverDragSeconds > 3) throw new FormatException("穿透悬停拖动时长须为 1–3 秒。");
            if (s.AmountVisibleSeconds < 0 || s.AmountVisibleSeconds > 86400) throw new FormatException("金额显示时长须为 0–86400 秒，0 表示一直显示。");
            if (s.RestDays < 0 || s.RestDays > 127) throw new FormatException("休息日设置无效。");
            if (s.SingleRestDays < 0 || s.SingleRestDays > 127 || RestDayCount(s.SingleRestDays) != 1)
                throw new FormatException("单休须设置 1 个休息日。");
            if (s.DoubleRestDays < 0 || s.DoubleRestDays > 127 || RestDayCount(s.DoubleRestDays) != 2)
                throw new FormatException("双休须设置 2 个休息日。");
            if (s.AlternatingWeekends && (!DateTime.TryParseExact(s.DoubleRestWeekStart, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime anchor) || anchor.DayOfWeek != DayOfWeek.Monday))
                throw new FormatException("大小周起始日期须为有效的周一。");
            var dates = new System.Collections.Generic.HashSet<string>();
            if(s.DateAdjustments != null) foreach(var adjustment in s.DateAdjustments)
            {
                DateTime date;
                if(adjustment == null || !DateTime.TryParseExact(adjustment.Date,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out date) || !dates.Add(adjustment.Date))
                    throw new FormatException("调休日期无效或重复。");
            }
            if (s.Scale < .5 || s.Scale > 1.5 || double.IsNaN(s.Scale) || double.IsInfinity(s.Scale)) throw new FormatException("缩放范围为 0.5–1.5。");
        }
    }
}
