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
        internal bool TryRecordKoi3DDailyFeed(out bool bornNewFish, Settings? settings = null)
        {
            bornNewFish = false;
            string today = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
            if (Koi3DBreedingEnabled)
            {
                EvaluateKoi3DBreedingHunger(settings);
                Execute("BEGIN IMMEDIATE");
                try
                {
                    var state = LoadKoi3DBreedingState();
                    if (state.LastFeedDate == today)
                    {
                        Execute("ROLLBACK");
                        return false;
                    }
                    for (int i = 0; i < state.FishDays.Count; i++)
                        state.FishDays[i] = Math.Min(GetFishAdultDays(state, i), state.FishDays[i] + 1);
                    state.CycleFeedDays++;
                    state.MissedWorkdays = 0;
                    state.PausedSinceDate = "";
                    state.LastFeedDate = today;
                    state.LastEvalDate = today;
                    state.LastEvent = "";

                    int cycleTarget = GetBreedingCycleTargetDays(state.BirthCyclesCompleted);
                    if (!state.PendingBirth && state.CycleFeedDays >= cycleTarget)
                    {
                        state.CycleFeedDays = cycleTarget;
                        state.PendingBirth = true;
                        state.LastEvent = state.FishDays.Count >= Koi3DBreedingMaxFish
                            ? "满池已喂满，点「锦鲤献瑞」揭晓！"
                            : "已喂满周期，点「点我接生」揭晓！";
                    }
                    else if (state.PendingBirth)
                    {
                        state.CycleFeedDays = cycleTarget;
                    }
                    SaveKoi3DBreedingState(state);
                    WriteMeta("koi3d_last_feed_date", today);
                    Execute("COMMIT");
                }
                catch { TryRollback(); throw; }
                EffectParametersChanged?.Invoke();
                return true;
            }

            EvaluateKoi3DSingleHunger(settings);
            int days = Koi3DGrowthDays;
            if (ReadMeta("koi3d_last_feed_date") == today) return false;
            Execute("BEGIN IMMEDIATE");
            try
            {
                days = Koi3DGrowthDays;
                if (ReadMeta("koi3d_last_feed_date") == today)
                {
                    Execute("ROLLBACK");
                    return false;
                }
                int nextDays = Math.Min(Koi3DMaxGrowthDays, days + 1);
                int compDays = Math.Max(days, ReadMetaInt("koi3d_single_companion_days")) + 1;
                WriteMetaInt("koi3d_growth_days", nextDays);
                WriteMetaInt("koi3d_single_companion_days", compDays);
                WriteMeta("koi3d_last_feed_date", today);
                WriteMetaInt("koi3d_single_missed_workdays", 0);
                WriteMeta("koi3d_single_hunger_eval_date", today);
                Execute("COMMIT");
            }
            catch { TryRollback(); throw; }
            EffectParametersChanged?.Invoke();
            return true;
        }
        internal (bool Ready, int Variant, int Gender, bool IsRare, bool IsFullPond) PeekOrRollPendingKoi3DBirth(bool adminForce = false, bool forceRare = false)
        {
            if (!Koi3DBreedingEnabled) return (false, 0, 0, false, false);
            Execute("BEGIN IMMEDIATE");
            try
            {
                var state = LoadKoi3DBreedingState();
                int cycleTarget = GetBreedingCycleTargetDays(state.BirthCyclesCompleted);
                if (adminForce && Koi3DAdminUnlockAllRare)
                {
                    state.PendingBirth = true;
                    state.PendingBirthVariant = -1;
                    state.PendingBirthGender = -1;
                }
                if (!state.PendingBirth && state.CycleFeedDays < cycleTarget)
                {
                    Execute("ROLLBACK");
                    return (false, 0, 0, false, false);
                }
                bool isFull = state.FishDays.Count >= Koi3DBreedingMaxFish;
                if (state.PendingBirthVariant < 0 || state.PendingBirthVariant > 5)
                {
                    int rolledVar = -1;
                    if (forceRare || Random.Shared.NextDouble() < 0.02)
                    {
                        var missingRare = new List<int>(2);
                        if (!state.FishVariants.Contains(4)) missingRare.Add(4);
                        if (!state.FishVariants.Contains(5)) missingRare.Add(5);
                        if (missingRare.Count > 0)
                            rolledVar = missingRare[Random.Shared.Next(0, missingRare.Count)];
                    }
                    if (rolledVar < 0)
                    {
                        var missing = new List<int>(4);
                        for (int v = 0; v < 4; v++)
                            if (!state.FishVariants.Contains(v)) missing.Add(v);
                        rolledVar = missing.Count > 0
                            ? missing[Random.Shared.Next(0, missing.Count)]
                            : Random.Shared.Next(0, 4);
                    }
                    state.PendingBirthVariant = rolledVar;
                    state.PendingBirthGender = Random.Shared.Next(0, 2);
                    SaveKoi3DBreedingState(state);
                }
                int resVar = state.PendingBirthVariant;
                int resGen = state.PendingBirthGender == 1 ? 1 : 0;
                Execute("COMMIT");
                return (true, resVar, resGen, resVar is 4 or 5, isFull);
            }
            catch
            {
                TryRollback();
                throw;
            }
        }

        internal bool SkipPendingKoi3DBirth()
        {
            if (!Koi3DBreedingEnabled) return false;
            Execute("BEGIN IMMEDIATE");
            try
            {
                var state = LoadKoi3DBreedingState();
                int cycleTarget = GetBreedingCycleTargetDays(state.BirthCyclesCompleted);
                if (!state.PendingBirth && state.CycleFeedDays < cycleTarget)
                {
                    Execute("ROLLBACK");
                    return false;
                }
                state.PendingBirth = false;
                state.PendingBirthVariant = -1;
                state.PendingBirthGender = -1;
                state.CycleFeedDays = 0;
                state.LastEvent = "已淘汰本胎，继续积累下一胎";
                SaveKoi3DBreedingState(state);
                Execute("COMMIT");
            }
            catch
            {
                TryRollback();
                throw;
            }
            EffectParametersChanged?.Invoke();
            return true;
        }

        internal Koi3DBirthOutcome ConfirmKoi3DBirth(out string eventMessage, out int highlightVariant, bool bypassPendingCheck = false)
        {
            eventMessage = "";
            highlightVariant = 0;
            if (!Koi3DBreedingEnabled) return Koi3DBirthOutcome.None;

            Koi3DBirthOutcome outcome = Koi3DBirthOutcome.None;
            int awardedBonusCoins = 0;
            Execute("BEGIN IMMEDIATE");
            try
            {
                var state = LoadKoi3DBreedingState();
                int cycleTarget = GetBreedingCycleTargetDays(state.BirthCyclesCompleted);
                if (!bypassPendingCheck && !state.PendingBirth && state.CycleFeedDays < cycleTarget)
                {
                    Execute("ROLLBACK");
                    return Koi3DBirthOutcome.None;
                }

                int preRolledVariant = state.PendingBirthVariant;
                int preRolledGender = state.PendingBirthGender;
                bool preRolledUsed = false;
                state.PendingBirth = false;
                state.PendingBirthVariant = -1;
                state.PendingBirthGender = -1;
                state.CycleFeedDays = 0;

                string? rareBornName = null;
                int rareBornId = 0;
                int PickBabyGender()
                {
                    if (!preRolledUsed && preRolledGender is 0 or 1) return preRolledGender;
                    return Random.Shared.Next(0, 2);
                }
                int PickBabyVariant()
                {
                    if (!preRolledUsed && preRolledVariant is >= 0 and <= 5)
                    {
                        preRolledUsed = true;
                        if (preRolledVariant is 4 or 5)
                        {
                            rareBornId = preRolledVariant;
                            rareBornName = Koi3DVariantName(preRolledVariant);
                            WriteMetaInt($"koi3d_rare_unlocked_{preRolledVariant}", 1);
                        }
                        return preRolledVariant;
                    }
                    if (Random.Shared.NextDouble() < 0.02)
                    {
                        var missingRare = new List<int>(2);
                        if (!state.FishVariants.Contains(4)) missingRare.Add(4);
                        if (!state.FishVariants.Contains(5)) missingRare.Add(5);
                        if (missingRare.Count > 0)
                        {
                            int rare = missingRare[Random.Shared.Next(0, missingRare.Count)];
                            rareBornId = rare;
                            rareBornName = Koi3DVariantName(rare);
                            WriteMetaInt($"koi3d_rare_unlocked_{rare}", 1);
                            return rare;
                        }
                    }
                    var missing = new List<int>(4);
                    for (int v = 0; v < 4; v++)
                    {
                        if (!state.FishVariants.Contains(v)) missing.Add(v);
                    }
                    return missing.Count > 0
                        ? missing[Random.Shared.Next(0, missing.Count)]
                        : Random.Shared.Next(0, 4);
                }

                if (state.FishDays.Count >= Koi3DBreedingMaxFish)
                {
                    int reward = Random.Shared.Next(20, 51);
                    int bal = CoinBalance;
                    int credit = Math.Min(reward, Math.Max(0, CoinBalanceLimit - bal));
                    if (credit > 0)
                    {
                        WriteMetaInt("coins_balance", bal + credit);
                        awardedBonusCoins = credit;
                    }

                    // 满池献瑞：4% 概率触发「祥瑞蜕变」，将 1 条普通锦鲤蜕变为未集齐的隐藏星尘鱼
                    var missingRare = new List<int>(2);
                    if (!state.FishVariants.Contains(4)) missingRare.Add(4);
                    if (!state.FishVariants.Contains(5)) missingRare.Add(5);
                    int regularIdx = -1;
                    int bestDays = -1;
                    for (int i = 0; i < state.FishVariants.Count; i++)
                    {
                        if (state.FishVariants[i] < 4 && state.FishDays[i] >= bestDays)
                        {
                            bestDays = state.FishDays[i];
                            regularIdx = i;
                        }
                    }

                    if (missingRare.Count > 0 && regularIdx >= 0 && Random.Shared.NextDouble() < 0.04)
                    {
                        int rare = missingRare[Random.Shared.Next(0, missingRare.Count)];
                        state.FishVariants[regularIdx] = rare;
                        WriteMetaInt($"koi3d_rare_unlocked_{rare}", 1);
                        string rName = Koi3DVariantName(rare);
                        highlightVariant = rare;
                        outcome = Koi3DBirthOutcome.FullPondTransmute;
                        state.LastEvent = credit > 0
                            ? $"祥瑞蜕变！「{rName}」现世，赠 {credit} 金币"
                            : $"祥瑞蜕变！1 条锦鲤化为「{rName}」";
                    }
                    else
                    {
                        outcome = Koi3DBirthOutcome.FullPondCoins;
                        state.LastEvent = credit > 0 ? $"锦鲤献瑞，获赠 {credit} 金币" : "锦鲤献瑞（金币已满）";
                    }
                }
                else if (state.BirthCyclesCompleted == 0)
                {
                    int v = PickBabyVariant();
                    state.FishDays.Add(0);
                    state.FishVariants.Add(v);
                    state.FishAdultDays.Add(Koi3DBreedingAdultDays);
                    state.FishNames.Add("");
                    state.FishGenders.Add(PickBabyGender());
                    if (rareBornName != null)
                    {
                        highlightVariant = rareBornId;
                        outcome = Koi3DBirthOutcome.RareMutation;
                        state.LastEvent = $"稀有变异！孵出「{rareBornName}」";
                    }
                    else
                    {
                        highlightVariant = v;
                        outcome = Koi3DBirthOutcome.NormalBirth;
                        state.LastEvent = $"顺产！喜添 1 条{Koi3DVariantName(v)}小锦鲤";
                    }
                }
                else
                {
                    bool dystocia = Random.Shared.NextDouble() < 0.05;
                    if (dystocia)
                    {
                        if (state.FishDays.Count > Koi3DBreedingMinFish)
                        {
                            // Protect rare variants (+1000) and player-named fish (+500) during dystocia, and remove FishGenders in sync
                            int victim = 0;
                            int minScore = int.MaxValue;
                            for (int i = 0; i < state.FishDays.Count; i++)
                            {
                                bool isRareFish = i < state.FishVariants.Count && state.FishVariants[i] >= 4;
                                bool isNamedFish = i < state.FishNames.Count && !string.IsNullOrWhiteSpace(state.FishNames[i]);
                                int score = (isRareFish ? 1000 : 0) + (isNamedFish ? 500 : 0) + state.FishDays[i];
                                if (score < minScore) { minScore = score; victim = i; }
                            }
                            state.FishDays.RemoveAt(victim);
                            if (victim < state.FishVariants.Count) state.FishVariants.RemoveAt(victim);
                            if (victim < state.FishAdultDays.Count) state.FishAdultDays.RemoveAt(victim);
                            if (victim < state.FishNames.Count) state.FishNames.RemoveAt(victim);
                            if (victim < state.FishGenders.Count) state.FishGenders.RemoveAt(victim);
                        }
                        if (state.FishDays.Count < Koi3DBreedingMaxFish)
                        {
                            int v = PickBabyVariant();
                            state.FishDays.Add(0);
                            state.FishVariants.Add(v);
                            state.FishAdultDays.Add(Koi3DBreedingAdultDays);
                            state.FishNames.Add("");
                            state.FishGenders.Add(PickBabyGender());
                            highlightVariant = rareBornName != null ? rareBornId : v;
                        }
                        outcome = rareBornName != null ? Koi3DBirthOutcome.RareMutation : Koi3DBirthOutcome.Dystocia;
                        state.LastEvent = rareBornName != null
                            ? $"1 条鱼难产，孵出稀有「{rareBornName}」"
                            : "惊险难产：失去 1 条大鱼，保住 1 条小崽";
                    }
                    else
                    {
                        // Unified 1-baby-per-cycle WYSIWYG breeding matching the live preview card
                        int born = 0;
                        int lastV = 0;
                        if (state.FishDays.Count < Koi3DBreedingMaxFish)
                        {
                            lastV = PickBabyVariant();
                            state.FishDays.Add(0);
                            state.FishVariants.Add(lastV);
                            state.FishAdultDays.Add(Koi3DBreedingAdultDays);
                            state.FishNames.Add("");
                            state.FishGenders.Add(PickBabyGender());
                            born = 1;
                        }
                        if (rareBornName != null)
                        {
                            highlightVariant = rareBornId;
                            outcome = Koi3DBirthOutcome.RareMutation;
                            state.LastEvent = $"稀有变异！孵出「{rareBornName}」";
                        }
                        else
                        {
                            highlightVariant = lastV;
                            outcome = Koi3DBirthOutcome.NormalBirth;
                            state.LastEvent = born > 0 ? $"顺产双喜！新增 {born} 条小锦鲤" : "鱼池已满";
                        }
                    }
                }

                state.BirthCyclesCompleted++;
                eventMessage = state.LastEvent;
                SaveKoi3DBreedingState(state);
                Execute("COMMIT");
                if (awardedBonusCoins > 0) BalanceChanged?.Invoke();
            }
            catch { TryRollback(); throw; }
            EffectParametersChanged?.Invoke();
            return outcome;
        }

        internal (int Index, int Variant, int Days, int AdultDays, double Scale, string CustomName, string VariantName, int Gender)[] GetKoi3DBreedingFishList()
        {
            var state = LoadKoi3DBreedingState();
            var list = new (int Index, int Variant, int Days, int AdultDays, double Scale, string CustomName, string VariantName, int Gender)[state.FishDays.Count];
            for (int i = 0; i < state.FishDays.Count; i++)
            {
                int v = state.FishVariants[i];
                int d = state.FishDays[i];
                int adult = GetFishAdultDays(state, i);
                double scale = BreedingDaysToScale(d, adult);
                list[i] = (i, v, d, adult, scale, state.FishNames[i], Koi3DVariantName(v), state.FishGenders[i]);
            }
            return list;
        }

        internal bool SetKoi3DBreedingFishName(int index, string? name)
        {
            if (!Koi3DBreedingEnabled) return false;
            string normalized = NormalizeKoiName(name);
            Execute("BEGIN IMMEDIATE");
            try
            {
                var state = LoadKoi3DBreedingState();
                if (index < 0 || index >= state.FishDays.Count)
                {
                    Execute("ROLLBACK");
                    return false;
                }
                if (state.FishNames[index] == normalized)
                {
                    Execute("ROLLBACK");
                    return false;
                }
                state.FishNames[index] = normalized;
                SaveKoi3DBreedingState(state);
                Execute("COMMIT");
            }
            catch { TryRollback(); throw; }
            EffectParametersChanged?.Invoke();
            return true;
        }

        internal void ReleaseSingleKoi3DFish()
        {
            Execute("BEGIN IMMEDIATE");
            try
            {
                WriteMetaInt("koi3d_growth_days", 0);
                WriteMetaInt("koi3d_single_companion_days", 0);
                WriteMetaInt("koi3d_single_missed_workdays", 0);
                WriteMeta("koi3d_single_hunger_eval_date", DateTime.Today.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                WriteMeta("koi3d_last_feed_date", "");
                WriteMeta("koi3d_single_name", "");
                WriteMeta("koi3d_last_feed_utc", DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString(CultureInfo.InvariantCulture));
                Execute("COMMIT");
            }
            catch { TryRollback(); throw; }
            EffectParametersChanged?.Invoke();
        }

        internal bool ReleaseKoi3DFish(int index, out string message)
        {
            message = "";
            if (!Koi3DBreedingEnabled) return false;
            Execute("BEGIN IMMEDIATE");
            try
            {
                var state = LoadKoi3DBreedingState();
                if (state.FishDays.Count <= Koi3DBreedingMinFish)
                {
                    message = $"鱼池至少保留 {Koi3DBreedingMinFish} 条保底锦鲤";
                    Execute("ROLLBACK");
                    return false;
                }
                if (index < 0 || index >= state.FishDays.Count)
                {
                    Execute("ROLLBACK");
                    return false;
                }
                string removedName = (index < state.FishNames.Count && !string.IsNullOrWhiteSpace(state.FishNames[index]))
                    ? state.FishNames[index]
                    : Koi3DVariantName(index < state.FishVariants.Count ? state.FishVariants[index] : 0);
                state.FishDays.RemoveAt(index);
                if (index < state.FishVariants.Count) state.FishVariants.RemoveAt(index);
                if (index < state.FishAdultDays.Count) state.FishAdultDays.RemoveAt(index);
                if (index < state.FishNames.Count) state.FishNames.RemoveAt(index);
                if (index < state.FishGenders.Count) state.FishGenders.RemoveAt(index);
                if (state.FishGenders.Count >= 2 && (!state.FishGenders.Contains(0) || !state.FishGenders.Contains(1)))
                {
                    state.FishGenders[0] = 0;
                    state.FishGenders[1] = 1;
                }
                state.LastEvent = $"已放生 {removedName}，为鱼池腾出了新空间";
                SaveKoi3DBreedingState(state);
                Execute("COMMIT");
            }
            catch { TryRollback(); throw; }
            EffectParametersChanged?.Invoke();
            return true;
        }

        internal bool AdminRemoveKoi3DFish(int index, out string message)
        {
            message = "";
            if (!Koi3DAdminUnlockAllRare || !Koi3DBreedingEnabled) return false;
            Execute("BEGIN IMMEDIATE");
            try
            {
                var state = LoadKoi3DBreedingState();
                if (state.FishDays.Count <= Koi3DBreedingMinFish)
                {
                    Execute("ROLLBACK");
                    message = $"保底至少保留 {Koi3DBreedingMinFish} 条鱼";
                    return false;
                }
                if (index < 0 || index >= state.FishDays.Count)
                {
                    Execute("ROLLBACK");
                    return false;
                }
                string removedName = FormatKoiDisplayName(state.FishVariants[index], index < state.FishNames.Count ? state.FishNames[index] : "");
                state.FishDays.RemoveAt(index);
                if (index < state.FishVariants.Count) state.FishVariants.RemoveAt(index);
                if (index < state.FishAdultDays.Count) state.FishAdultDays.RemoveAt(index);
                if (index < state.FishNames.Count) state.FishNames.RemoveAt(index);
                if (index < state.FishGenders.Count) state.FishGenders.RemoveAt(index);
                state.LastEvent = $"已移除 {removedName}（可重新接生）";
                message = state.LastEvent;
                SaveKoi3DBreedingState(state);
                Execute("COMMIT");
            }
            catch { TryRollback(); throw; }
            EffectParametersChanged?.Invoke();
            return true;
        }

        internal Koi3DBirthOutcome AdminForceKoi3DBirth(bool forceRare, out string eventMessage, out int highlightVariant)
        {
            eventMessage = "";
            highlightVariant = 0;
            if (!Koi3DAdminUnlockAllRare || !Koi3DBreedingEnabled) return Koi3DBirthOutcome.None;

            if (!forceRare)
                return ConfirmKoi3DBirth(out eventMessage, out highlightVariant, bypassPendingCheck: true);

            // Force a rare stardust mutation (or full-pond transmutation if already at 6 fish) for admin preview
            Koi3DBirthOutcome outcome;
            Execute("BEGIN IMMEDIATE");
            try
            {
                var state = LoadKoi3DBreedingState();
                state.PendingBirth = false;
                state.CycleFeedDays = 0;
                var missingRare = new List<int>(2);
                if (!state.FishVariants.Contains(4)) missingRare.Add(4);
                if (!state.FishVariants.Contains(5)) missingRare.Add(5);
                int rare = missingRare.Count > 0
                    ? missingRare[Random.Shared.Next(0, missingRare.Count)]
                    : (Random.Shared.Next(0, 2) == 0 ? 4 : 5);
                WriteMetaInt($"koi3d_rare_unlocked_{rare}", 1);
                string rName = Koi3DVariantName(rare);
                highlightVariant = rare;

                if (state.FishDays.Count >= Koi3DBreedingMaxFish)
                {
                    int targetIdx = missingRare.Count > 0 ? state.FishVariants.FindIndex(v => v < 4) : -1;
                    if (targetIdx >= 0)
                    {
                        state.FishVariants[targetIdx] = rare;
                        state.LastEvent = $"祥瑞蜕变！1 条锦鲤化为「{rName}」";
                    }
                    else
                    {
                        // 池中已集齐全部 2 种隐藏星尘鱼，不再覆盖其余普通锦鲤，仅播放祥瑞仪式动画
                        state.LastEvent = $"双星齐聚！「{rName}」祥瑞献礼";
                    }
                    outcome = Koi3DBirthOutcome.FullPondTransmute;
                }
                else
                {
                    state.FishDays.Add(0);
                    state.FishVariants.Add(rare);
                    state.FishAdultDays.Add(Koi3DBreedingAdultDays);
                    state.FishNames.Add("");
                    state.FishGenders.Add(Random.Shared.Next(0, 2));
                    outcome = Koi3DBirthOutcome.RareMutation;
                    state.LastEvent = $"稀有变异！孵出「{rName}」";
                }
                state.BirthCyclesCompleted++;
                eventMessage = state.LastEvent;
                SaveKoi3DBreedingState(state);
                Execute("COMMIT");
            }
            catch { TryRollback(); throw; }
            EffectParametersChanged?.Invoke();
            return outcome;
        }


    }
}
