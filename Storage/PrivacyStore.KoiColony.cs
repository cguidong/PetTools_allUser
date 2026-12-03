using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace OffWorkWidget
{
    public sealed partial class PrivacyStore
    {
        // #23 工笔锦鲤养成与繁殖模式：
        // - 单鱼模式：1 条大鱼，0..30 天从 0.50x 成长至 1.60x
        // - 繁殖模式：固定 2 条起步（2 条为保底底线）；
        //   初始 2 条前 5 天从 0.50x 长到 0.95x（每天 +0.09x），第 5 天成年并生第 1 条鱼仔；
        //   后续鱼仔 10 天从 0.50x 长到 0.95x（每天 +0.045x），每 10 天两条一起生（5% 概率 1 条鱼难产）；
        //   休息日与法定节假日免扣饥饿：仅正常工作日连续超 2 天未喂每天回退 1 天成长（最低 0.50x）；
        //   超 15 个工作日未喂触发消失判定（基础 5%，鱼越多概率越高，剩 2 条绝不再消失）
        internal const int Koi3DMaxGrowthDays = 30;
        internal const int Koi3DBreedingFirstCycleDays = 5;
        internal const int Koi3DBreedingCycleDays = 10;
        internal const int Koi3DBreedingAdultDays = 10;
        internal const int Koi3DBreedingMinFish = 2;
        internal const int Koi3DBreedingMaxFish = 6;
        internal const double Koi3DBreedingMinScale = 0.50;
        internal const double Koi3DBreedingMaxScale = 0.95;
        static int GetBreedingCycleTargetDays(int birthCyclesCompleted) =>
            birthCyclesCompleted == 0 ? Koi3DBreedingFirstCycleDays : Koi3DBreedingCycleDays;

        public enum Koi3DBirthOutcome
        {
            None = 0,
            NormalBirth = 1,
            RareMutation = 2,
            Dystocia = 3,
            FullPondCoins = 4,
            FullPondTransmute = 5
        }

        sealed class Koi3DBreedingState
        {
            public List<int> FishDays { get; set; } = new() { 0, 0 };
            public List<int> FishVariants { get; set; } = new() { 0, 1 };
            public List<int> FishAdultDays { get; set; } = new() { Koi3DBreedingFirstCycleDays, Koi3DBreedingFirstCycleDays };
            public List<string> FishNames { get; set; } = new() { "", "" };
            public List<int> FishGenders { get; set; } = new() { 0, 1 };
            public int CycleFeedDays { get; set; }
            public int BirthCyclesCompleted { get; set; }
            public bool PendingBirth { get; set; }
            public int PendingBirthVariant { get; set; } = -1;
            public int PendingBirthGender { get; set; } = -1;
            public int MissedWorkdays { get; set; }
            public string PausedSinceDate { get; set; } = "";
            public string LastFeedDate { get; set; } = "";
            public string LastEvalDate { get; set; } = "";
            public string LastEvent { get; set; } = "";
        }

        internal static string Koi3DVariantName(int variant) => Math.Clamp(variant, 0, 5) switch
        {
            1 => "招财鎏金",
            2 => "水墨昭和",
            3 => "冰瓷青鲤",
            4 => "琉璃金鲤",
            5 => "墨玉金龙",
            _ => "经典红白"
        };

        internal int Koi3DGrowthDays => Math.Clamp(ReadMetaInt("koi3d_growth_days"), 0, Koi3DMaxGrowthDays);
        internal int Koi3DSingleCompanionDays => Math.Max(Koi3DGrowthDays, ReadMetaInt("koi3d_single_companion_days"));
        // 管理员预览开关：设为 true 时开放全部隐藏变异鱼供测试，正式发版给用户前改回 false 即可恢复 2% 变异解锁
        internal static readonly bool Koi3DAdminUnlockAllRare = false;

        internal bool IsKoi3DRareUnlocked(int variant) =>
            variant is 4 or 5 && (Koi3DAdminUnlockAllRare || ReadMetaInt($"koi3d_rare_unlocked_{variant}") == 1 || LoadKoi3DBreedingState().FishVariants.Contains(variant));

        internal int Koi3DSingleVariant
        {
            get
            {
                int v = Math.Clamp(ReadMetaInt("koi3d_single_variant"), 0, 5);
                return (v < 4 || IsKoi3DRareUnlocked(v)) ? v : 0;
            }
        }
        internal bool Koi3DFedToday => Koi3DBreedingEnabled
            ? LoadKoi3DBreedingState().LastFeedDate == DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)
            : ReadMeta("koi3d_last_feed_date") == DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
        internal double Koi3DGrowthScale => 0.5 + (Koi3DGrowthDays / (double)Koi3DMaxGrowthDays) * 1.1;
        internal bool Koi3DBreedingEnabled => ReadMetaInt("koi3d_breeding_enabled") == 1;
        // 0 = 新版清泉冰青/幽蓝墨青, 1 = 经典宋瓷墨青
        internal int Koi3DWaterStyle => ReadMetaInt("koi3d_water_style") == 1 ? 1 : 0;
        internal void SetKoi3DWaterStyle(int style)
        {
            int next = style == 1 ? 1 : 0;
            if (Koi3DWaterStyle == next) return;
            WriteMetaInt("koi3d_water_style", next);
            EffectParametersChanged?.Invoke();
        }

        bool? koi3DHungryInteractionEnabled;
        bool? koi3DMultiFishFollowEnabled;
        double? koi3DHungryFollowHours;
        internal bool Koi3DHungryInteractionEnabled =>
            koi3DHungryInteractionEnabled ??= ReadMeta("koi3d_hungry_interaction_enabled") != "0";
        internal bool Koi3DMultiFishFollowEnabled =>
            koi3DMultiFishFollowEnabled ??= ReadMeta("koi3d_multi_fish_follow_enabled") == "1";
        internal double Koi3DHungryFollowHours => koi3DHungryFollowHours ??=
            int.TryParse(ReadMeta("koi3d_hungry_follow_half_hours"), NumberStyles.Integer,
                CultureInfo.InvariantCulture, out int halfHours) ? Koi3DFollowTime.NormalizeHours(Math.Clamp(halfHours, 4, 16) / 2.0) : 4.0;

        internal void SetKoi3DHungryInteractionEnabled(bool enabled)
        {
            if (Koi3DHungryInteractionEnabled == enabled) return;
            WriteMeta("koi3d_hungry_interaction_enabled", enabled ? "1" : "0");
            koi3DHungryInteractionEnabled = enabled;
            EffectParametersChanged?.Invoke();
        }

        internal void SetKoi3DMultiFishFollowEnabled(bool enabled)
        {
            if (Koi3DMultiFishFollowEnabled == enabled) return;
            WriteMeta("koi3d_multi_fish_follow_enabled", enabled ? "1" : "0");
            koi3DMultiFishFollowEnabled = enabled;
            EffectParametersChanged?.Invoke();
        }

        internal void SetKoi3DHungryFollowHours(double hours)
        {
            if (!double.IsFinite(hours)) throw new ArgumentOutOfRangeException(nameof(hours));
            int halfHours = (int)Koi3DFollowTime.NormalizeHours(hours) * 2;
            if (Koi3DHungryFollowHours == halfHours / 2.0) return;
            WriteMetaInt("koi3d_hungry_follow_half_hours", halfHours);
            koi3DHungryFollowHours = halfHours / 2.0;
            EffectParametersChanged?.Invoke();
        }

        internal bool StatsDotBreathingHintShown => ReadMetaInt("stats_dot_breathing_hint_v3") == 1;
        internal void MarkStatsDotBreathingHintShown()
        {
            try { WriteMeta("stats_dot_breathing_hint_v3", "1"); } catch { }
        }

        internal DateTimeOffset Koi3DLastFeedUtc
        {
            get
            {
                string? raw = ReadMeta("koi3d_last_feed_utc");
                if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long unix) && unix > 0 && unix <= DateTimeOffset.MaxValue.ToUnixTimeSeconds())
                    return DateTimeOffset.FromUnixTimeSeconds(unix);
                // First run / upgrade without timestamp: initialize to now so users aren't ambushed immediately
                var now = DateTimeOffset.UtcNow;
                try { WriteMeta("koi3d_last_feed_utc", now.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture)); } catch { }
                return now;
            }
        }

        internal void RecordKoi3DFeedInteraction()
        {
            WriteMeta("koi3d_last_feed_utc", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
        }

        internal void AdminSetKoi3DHungryHours(double hours)
        {
            if (!Koi3DAdminUnlockAllRare) return;
            try
            {
                var target = DateTimeOffset.UtcNow - TimeSpan.FromHours(Math.Max(0, hours));
                WriteMeta("koi3d_last_feed_utc", target.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
            }
            catch { }
        }

        internal static string Koi3DSingleStageName(int days) =>
            days >= Koi3DMaxGrowthDays ? "鱼王"
            : days >= 20 ? "锦鲤"
            : days >= 10 ? "游鲤"
            : "幼鲤";

        static string NormalizeKoiName(string? name) => Logic.TruncateSafe(name, 8);

        internal static string FormatKoiDisplayName(int variant, string? customName)
        {
            string vName = Koi3DVariantName(variant);
            string n = NormalizeKoiName(customName);
            return string.IsNullOrEmpty(n) ? vName : $"{n}（{vName}）";
        }

        internal string Koi3DSingleName => NormalizeKoiName(ReadMeta("koi3d_single_name"));

        internal void SetKoi3DSingleName(string? name)
        {
            string normalized = NormalizeKoiName(name);
            Execute("BEGIN IMMEDIATE");
            try
            {
                WriteMeta("koi3d_single_name", normalized);
                Execute("COMMIT");
            }
            catch { TryRollback(); throw; }
            EffectParametersChanged?.Invoke();
        }

        internal void SetKoi3DSingleVariant(int variant)
        {
            int clamped = Math.Clamp(variant, 0, 5);
            if (clamped >= 4 && !IsKoi3DRareUnlocked(clamped)) clamped = 0;
            Execute("BEGIN IMMEDIATE");
            try
            {
                WriteMetaInt("koi3d_single_variant", clamped);
                Execute("COMMIT");
            }
            catch { TryRollback(); throw; }
            EffectParametersChanged?.Invoke();
        }

        static double BreedingDaysToScale(int days, int adultDays)
        {
            int cap = adultDays == Koi3DBreedingFirstCycleDays ? Koi3DBreedingFirstCycleDays : Koi3DBreedingAdultDays;
            double ratio = Math.Clamp(days, 0, cap) / (double)cap;
            return Koi3DBreedingMinScale + (Koi3DBreedingMaxScale - Koi3DBreedingMinScale) * ratio;
        }
        static int GetFishAdultDays(Koi3DBreedingState state, int index) =>
            index < state.FishAdultDays.Count && state.FishAdultDays[index] > 0
                ? state.FishAdultDays[index]
                : (index < Koi3DBreedingMinFish ? Koi3DBreedingFirstCycleDays : Koi3DBreedingAdultDays);

        Koi3DBreedingState LoadKoi3DBreedingState()
        {
            string? json = ReadMeta("koi3d_breeding_state");
            Koi3DBreedingState? state = null;
            if (!string.IsNullOrEmpty(json))
            {
                try { state = System.Text.Json.JsonSerializer.Deserialize<Koi3DBreedingState>(json); }
                catch (System.Text.Json.JsonException) { state = null; }
            }
            if (state == null || state.FishDays == null || state.FishDays.Count < Koi3DBreedingMinFish)
            {
                int seedDays = Math.Clamp(Koi3DGrowthDays, 0, Koi3DBreedingFirstCycleDays);
                string today = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                state = new Koi3DBreedingState
                {
                    FishDays = new List<int> { seedDays, seedDays },
                    FishVariants = new List<int> { 0, 1 },
                    FishAdultDays = new List<int> { Koi3DBreedingFirstCycleDays, Koi3DBreedingFirstCycleDays },
                    FishNames = new List<string> { "", "" },
                    FishGenders = new List<int> { 0, 1 },
                    CycleFeedDays = Math.Min(seedDays, Koi3DBreedingFirstCycleDays - 1),
                    BirthCyclesCompleted = 0,
                    LastFeedDate = ReadMeta("koi3d_last_feed_date") ?? today,
                    LastEvalDate = today,
                    LastEvent = ""
                };
            }
            if (state.FishDays.Count > Koi3DBreedingMaxFish)
                state.FishDays.RemoveRange(Koi3DBreedingMaxFish, state.FishDays.Count - Koi3DBreedingMaxFish);
            state.FishAdultDays ??= new List<int>();
            while (state.FishAdultDays.Count < state.FishDays.Count)
            {
                int idx = state.FishAdultDays.Count;
                state.FishAdultDays.Add(idx < Koi3DBreedingMinFish ? Koi3DBreedingFirstCycleDays : Koi3DBreedingAdultDays);
            }
            if (state.FishAdultDays.Count > state.FishDays.Count)
                state.FishAdultDays.RemoveRange(state.FishDays.Count, state.FishAdultDays.Count - state.FishDays.Count);
            for (int i = 0; i < state.FishAdultDays.Count; i++)
                state.FishAdultDays[i] = state.FishAdultDays[i] == Koi3DBreedingFirstCycleDays ? Koi3DBreedingFirstCycleDays : Koi3DBreedingAdultDays;
            for (int i = 0; i < state.FishDays.Count; i++)
                state.FishDays[i] = Math.Clamp(state.FishDays[i], 0, state.FishAdultDays[i]);
            state.FishVariants ??= new List<int>();
            while (state.FishVariants.Count < state.FishDays.Count)
                state.FishVariants.Add(state.FishVariants.Count % 4);
            if (state.FishVariants.Count > state.FishDays.Count)
                state.FishVariants.RemoveRange(state.FishDays.Count, state.FishVariants.Count - state.FishDays.Count);
            bool seenRare4 = false, seenRare5 = false;
            int nextRegular = 0;
            for (int i = 0; i < state.FishVariants.Count; i++)
            {
                int v = Math.Clamp(state.FishVariants[i], 0, 5);
                if (v == 4)
                {
                    if (seenRare4) v = (nextRegular++) % 4;
                    else seenRare4 = true;
                }
                else if (v == 5)
                {
                    if (seenRare5) v = (nextRegular++) % 4;
                    else seenRare5 = true;
                }
                state.FishVariants[i] = v;
            }
            state.FishNames ??= new List<string>();
            while (state.FishNames.Count < state.FishDays.Count)
                state.FishNames.Add("");
            if (state.FishNames.Count > state.FishDays.Count)
                state.FishNames.RemoveRange(state.FishDays.Count, state.FishNames.Count - state.FishDays.Count);
            for (int i = 0; i < state.FishNames.Count; i++)
                state.FishNames[i] = NormalizeKoiName(state.FishNames[i]);
            state.FishGenders ??= new List<int>();
            while (state.FishGenders.Count < state.FishDays.Count)
                state.FishGenders.Add(state.FishGenders.Count % 2);
            if (state.FishGenders.Count > state.FishDays.Count)
                state.FishGenders.RemoveRange(state.FishDays.Count, state.FishGenders.Count - state.FishDays.Count);
            for (int i = 0; i < state.FishGenders.Count; i++)
                state.FishGenders[i] = state.FishGenders[i] == 1 ? 1 : 0;
            // Breeding safety guarantee: with >= 2 fish, always ensure at least 1 male (0) and 1 female (1)
            if (state.FishGenders.Count >= 2 && (!state.FishGenders.Contains(0) || !state.FishGenders.Contains(1)))
            {
                state.FishGenders[0] = 0;
                state.FishGenders[1] = 1;
            }
            int targetDays = GetBreedingCycleTargetDays(state.BirthCyclesCompleted);
            state.CycleFeedDays = Math.Clamp(state.CycleFeedDays, 0, state.PendingBirth ? targetDays : targetDays - 1);
            return state;
        }

        void SaveKoi3DBreedingState(Koi3DBreedingState state)
        {
            WriteMeta("koi3d_breeding_state", System.Text.Json.JsonSerializer.Serialize(state));
        }

        internal void SetKoi3DBreedingEnabled(bool enabled)
        {
            Execute("BEGIN IMMEDIATE");
            try
            {
                if (Koi3DBreedingEnabled != enabled)
                {
                    string lastEval = ReadMeta("koi3d_single_hunger_eval_date") ?? "";
                    string lastFeed = ReadMeta("koi3d_last_feed_date") ?? "";
                    if (!enabled && lastFeed.Length > 0 && string.CompareOrdinal(lastFeed, lastEval) >= 0)
                        WriteMetaInt("koi3d_single_missed_workdays", 0);
                    // Inactive single-fish days are managed automatically, just like inactive effects.
                    WriteMeta("koi3d_single_hunger_eval_date", (enabled ? DateTime.Today : DateTime.Today.AddDays(-1)).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                    if (!string.IsNullOrEmpty(ReadMeta("koi3d_breeding_state")))
                    {
                        var state = LoadKoi3DBreedingState();
                        bool active = enabled && SelectedEffect == 23;
                        state.PausedSinceDate = active ? "" : DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                        state.LastEvalDate = (active ? DateTime.Today.AddDays(-1) : DateTime.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                        SaveKoi3DBreedingState(state);
                    }
                }
                WriteMetaInt("koi3d_breeding_enabled", enabled ? 1 : 0);
                if (enabled && string.IsNullOrEmpty(ReadMeta("koi3d_breeding_state")))
                    SaveKoi3DBreedingState(LoadKoi3DBreedingState());
                Execute("COMMIT");
            }
            catch { TryRollback(); throw; }
            EffectParametersChanged?.Invoke();
        }

        internal (double Scale, int Variant, int Gender)[] GetKoi3DActiveColony()
        {
            if (!Koi3DBreedingEnabled) return new[] { (Koi3DGrowthScale, Koi3DSingleVariant, 0) };
            var state = LoadKoi3DBreedingState();
            var result = new (double Scale, int Variant, int Gender)[state.FishDays.Count];
            for (int i = 0; i < state.FishDays.Count; i++)
                result[i] = (BreedingDaysToScale(state.FishDays[i], GetFishAdultDays(state, i)), state.FishVariants[i], state.FishGenders[i]);
            return result;
        }

        internal (int FishCount, int CycleFeedDays, int CycleTargetDays, bool FedToday, bool PendingBirth, double PrimaryScale, string LastEvent, string DetailTooltip) GetKoi3DBreedingSummary()
        {
            var state = LoadKoi3DBreedingState();
            string today = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            double primaryScale = Koi3DBreedingMinScale;
            var sb = new StringBuilder();
            for (int i = 0; i < state.FishDays.Count; i++)
            {
                int d = state.FishDays[i];
                int adult = GetFishAdultDays(state, i);
                double scale = BreedingDaysToScale(d, adult);
                if (scale > primaryScale) primaryScale = scale;
                if (i > 0) sb.Append('\n');
                string displayName = FormatKoiDisplayName(state.FishVariants[i], state.FishNames[i]);
                string gMark = state.FishGenders[i] == 1 ? "♀" : "♂";
                sb.Append($"{gMark} {displayName} · {d}/{adult}天 ({scale:0.00}×)");
            }
            sb.Append("\n繁殖有概率孵出隐藏星尘鱼");
            int cycleTarget = GetBreedingCycleTargetDays(state.BirthCyclesCompleted);
            return (state.FishDays.Count, state.CycleFeedDays, cycleTarget, state.LastFeedDate == today, state.PendingBirth, primaryScale, state.LastEvent ?? "", sb.ToString());
        }

        internal bool EvaluateKoi3DHunger(Settings? settings = null) => Koi3DBreedingEnabled
            ? EvaluateKoi3DBreedingHunger(settings) : EvaluateKoi3DSingleHunger(settings);

        internal bool EvaluateKoi3DSingleHunger(Settings? settings = null)
        {
            if (Koi3DBreedingEnabled || SelectedEffect != 23) return false;
            DateTime today = DateTime.Today, yesterday = today.AddDays(-1);
            string rawEval = ReadMeta("koi3d_single_hunger_eval_date") ?? "";
            bool hasEval = DateTime.TryParseExact(rawEval, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime lastEval);
            if (hasEval && lastEval >= yesterday) return false;
            bool changed = false;
            Execute("BEGIN IMMEDIATE");
            try
            {
                // New/old saves start counting now; never charge days before this rule existed.
                if (!hasEval)
                {
                    WriteMeta("koi3d_single_hunger_eval_date", yesterday.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                    WriteMetaInt("koi3d_single_missed_workdays", 0);
                }
                else
                {
                    DateTime.TryParseExact(ReadMeta("koi3d_last_feed_date"), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime lastFeed);
                    DateTime start = (lastEval > lastFeed ? lastEval : lastFeed).AddDays(1);
                    int missed = ReadMetaInt("koi3d_single_missed_workdays");
                    int days = Koi3DGrowthDays, previousDays = days;
                    for (DateTime d = start; d <= yesterday; d = d.AddDays(1))
                    {
                        if (settings != null && !Logic.WorkingDay(d, settings)) continue;
                        if (missed < int.MaxValue) missed++;
                        if (missed > 2 && days > 0) days--;
                    }
                    if (days != previousDays)
                    {
                        WriteMetaInt("koi3d_single_companion_days", Koi3DSingleCompanionDays);
                        WriteMetaInt("koi3d_growth_days", days);
                        changed = true;
                    }
                    WriteMetaInt("koi3d_single_missed_workdays", missed);
                    WriteMeta("koi3d_single_hunger_eval_date", yesterday.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                }
                Execute("COMMIT");
            }
            catch { TryRollback(); throw; }
            if (changed) EffectParametersChanged?.Invoke();
            return changed;
        }

        internal bool EvaluateKoi3DBreedingHunger(Settings? settings = null)
        {
            // 仅在启用繁殖模式且当前正式选用 3D 锦鲤特效(#23)时结算饥饿；切换其他特效期间自动托管冻结
            if (!Koi3DBreedingEnabled || SelectedEffect != 23) return false;
            DateTime today = DateTime.Today;
            DateTime yesterday = today.AddDays(-1);
            string yesterdayStr = yesterday.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            var preview = LoadKoi3DBreedingState();
            if (string.IsNullOrEmpty(preview.PausedSinceDate) &&
                string.CompareOrdinal(preview.LastEvalDate, yesterdayStr) >= 0)
                return false;

            bool changed = false;
            Execute("BEGIN IMMEDIATE");
            try
            {
                var state = LoadKoi3DBreedingState();
                if (!string.IsNullOrEmpty(state.PausedSinceDate))
                {
                    state.PausedSinceDate = "";
                    state.LastEvalDate = yesterdayStr;
                    SaveKoi3DBreedingState(state);
                    Execute("COMMIT");
                    return false;
                }
                if (string.CompareOrdinal(state.LastEvalDate, yesterdayStr) >= 0)
                {
                    Execute("COMMIT");
                    return false;
                }
                if (!DateTime.TryParseExact(state.LastFeedDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime lastFeed))
                    lastFeed = today;
                if (!DateTime.TryParseExact(state.LastEvalDate, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime lastEval))
                    lastEval = lastFeed;

                // 只结算已结束的过去工作日（截止到昨天），当天尚未结束不提前扣饥饿
                DateTime evalStart = (lastEval > lastFeed ? lastEval : lastFeed).AddDays(1);
                int shrinkDays = 0;
                int lostCount = 0;
                for (DateTime d = evalStart; d <= yesterday; d = d.AddDays(1))
                {
                    // 休息日与法定节假日自动免扣饥饿，仅计入正常工作日
                    if (settings != null && !Logic.WorkingDay(d, settings))
                        continue;
                    state.MissedWorkdays++;

                    if (state.MissedWorkdays > 2)
                    {
                        bool anyShrank = false;
                        for (int i = 0; i < state.FishDays.Count; i++)
                        {
                            if (state.FishDays[i] > 0)
                            {
                                state.FishDays[i]--;
                                anyShrank = true;
                            }
                        }
                        if (anyShrank) shrinkDays++;
                    }
                    if (state.MissedWorkdays > 15 && state.FishDays.Count > Koi3DBreedingMinFish)
                    {
                        // 保底机制：3 条时 5%，鱼越多概率越高，剩 2 条绝不再消失
                        double deathProb = Math.Min(0.50, 0.05 + (state.FishDays.Count - 3) * 0.04);
                        if (Random.Shared.NextDouble() < deathProb)
                        {
                            int victimIdx = state.FishDays.Count - 1;
                            int minScore = state.FishDays[victimIdx] + (victimIdx < state.FishVariants.Count && state.FishVariants[victimIdx] >= 4 ? 1000 : 0);
                            for (int i = state.FishDays.Count - 2; i >= 0; i--)
                            {
                                int score = state.FishDays[i] + (i < state.FishVariants.Count && state.FishVariants[i] >= 4 ? 1000 : 0);
                                if (score < minScore) { minScore = score; victimIdx = i; }
                            }
                            state.FishDays.RemoveAt(victimIdx);
                            if (victimIdx < state.FishVariants.Count) state.FishVariants.RemoveAt(victimIdx);
                            if (victimIdx < state.FishAdultDays.Count) state.FishAdultDays.RemoveAt(victimIdx);
                            if (victimIdx < state.FishNames.Count) state.FishNames.RemoveAt(victimIdx);
                            if (victimIdx < state.FishGenders.Count) state.FishGenders.RemoveAt(victimIdx);
                            lostCount++;
                        }
                    }
                }
                if (lostCount > 0)
                    state.LastEvent = $"超 15 个工作日未喂食，{lostCount} 条锦鲤消失了（保底留 2 条）";
                else if (shrinkDays > 0)
                    state.LastEvent = $"超 2 个工作日未喂食，鱼群已缩水 {shrinkDays} 天";
                state.LastEvalDate = yesterdayStr;
                SaveKoi3DBreedingState(state);
                Execute("COMMIT");
                changed = shrinkDays > 0 || lostCount > 0;
            }
            catch { TryRollback(); throw; }
            if (changed) EffectParametersChanged?.Invoke();
            return changed;
        }


    }
}
