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
        public int CoinCount => ReadMetaInt("coins_total");
        public int CoinBalance => Math.Clamp(ReadMetaInt("coins_balance"), 0, CoinBalanceLimit);
        internal const int CoinBalanceLimit = 9999;
        internal const int FirstInstallStarterCoins = 500;
        // Maximum legitimate retired-effect refund (effects #4=200, #6=500, #15=300, #18=300).
        internal const int MaxRetiredEffectRefund = 1300;

        static string ClampMetaIntString(string? raw, int max)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "0";
            if (long.TryParse(raw.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out long parsed))
                return Math.Clamp(parsed, 0L, max).ToString(CultureInfo.InvariantCulture);
            return "0";
        }

        // Persistently enforces the 9999 coin balance cap (and pending refund cap) in SQLite on startup,
        // after backup restore, and before backup export so pre-encryption tampered databases (e.g. 9999999)
        // are permanently normalized to 9999 on disk.
        internal void EnforceCoinBalanceLimit()
        {
            Execute("BEGIN IMMEDIATE");
            try
            {
                string? rawBalanceText = ReadMeta("coins_balance");
                int clampedBalance = int.Parse(ClampMetaIntString(rawBalanceText, CoinBalanceLimit), CultureInfo.InvariantCulture);
                if (rawBalanceText == null || !string.Equals(rawBalanceText.Trim(), clampedBalance.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
                    WriteMetaInt("coins_balance", clampedBalance);

                string? rawPendingText = ReadMeta("retired_effect_refund_pending");
                if (rawPendingText != null)
                {
                    int clampedPending = int.Parse(ClampMetaIntString(rawPendingText, MaxRetiredEffectRefund), CultureInfo.InvariantCulture);
                    if (!string.Equals(rawPendingText.Trim(), clampedPending.ToString(CultureInfo.InvariantCulture), StringComparison.Ordinal))
                        WriteMetaInt("retired_effect_refund_pending", clampedPending);
                }
                Execute("COMMIT");
            }
            catch { TryRollback(); throw; }
        }
        internal event Action? BalanceChanged;
        internal event Action? EffectUnlockedChanged;
        internal void NotifyBalanceChanged() => BalanceChanged?.Invoke();
        public int SelectedEffect => ReadMetaInt("effect_selected");
        static int ShopPrice(int effect) => EffectCatalog.TryGetPrice(effect);
        public static int EffectPrice(int effect) => EffectCatalog.GetPrice(effect);
        internal bool AllShopEffectsUnlocked()
        {
            foreach (var item in EffectCatalog.All)
                if (item.Price > 0 && !EffectUnlocked(item.Id)) return false;
            return true;
        }

        public bool EffectUnlocked(int effect) => effect == 0 || (ShopPrice(effect) > 0 && ReadMetaInt("effect_unlocked_" + effect) == 1);
        internal event Action? EffectParametersChanged;
        internal EffectParameters GetEffectParameters(int effect)
        {
            var defaults = EffectParameters.GetDefaults(effect);
            var json = ReadMeta("effect_parameters_" + effect);
            if (json == null) return defaults;
            try
            {
                var value = System.Text.Json.JsonSerializer.Deserialize<EffectParameters>(json);
                if (!value.IsValid) return defaults;
                var (min, max) = EffectParameters.GetCountRange(effect);
                return value.Count < min || value.Count > max ? value with { Count = Math.Clamp(value.Count, min, max) } : value;
            }
            catch (System.Text.Json.JsonException) { return defaults; }
        }
        internal void SetEffectParameters(int effect, EffectParameters value)
        {
            var defaults = EffectParameters.GetDefaults(effect);
            if (!EffectUnlocked(effect) || !value.IsValidFor(effect)) throw new ArgumentOutOfRangeException(nameof(value));
            string key = "effect_parameters_" + effect;
            if (value == defaults) DeleteMeta(key);
            else WriteMeta(key, System.Text.Json.JsonSerializer.Serialize(value));
            EffectParametersChanged?.Invoke();
        }
        // 0 = 2K 标准 (default), 1 = 4K 超清
        internal int EarthTextureQuality => ReadMetaInt("effect_earth_quality") == 1 ? 1 : 0;
        internal void SetEarthTextureQuality(int quality)
        {
            int normalized = quality == 1 ? 1 : 0;
            WriteMetaInt("effect_earth_quality", normalized);
            EffectParametersChanged?.Invoke();
        }
        // false = 经典自转 (default), true = 实时太阳昼夜同步
        internal bool EarthRealSolarSync => ReadMetaInt("effect_earth_real_solar") == 1;
        internal void SetEarthRealSolarSync(bool enabled)
        {
            WriteMetaInt("effect_earth_real_solar", enabled ? 1 : 0);
            EffectParametersChanged?.Invoke();
        }

        void RefundRetiredEffects()
        {
            Execute("BEGIN IMMEDIATE");
            try
            {
                int refund = (ReadMetaInt("effect_unlocked_4") == 1 ? 200 : 0) + (ReadMetaInt("effect_unlocked_6") == 1 ? 500 : 0)
                    + (ReadMetaInt("effect_unlocked_15") == 1 ? 300 : 0) + (ReadMetaInt("effect_unlocked_18") == 1 ? 300 : 0);
                if (refund > 0)
                {
                    WriteMetaInt("effect_unlocked_4", 0); WriteMetaInt("effect_unlocked_6", 0);
                    WriteMetaInt("effect_unlocked_15", 0); WriteMetaInt("effect_unlocked_18", 0);
                    int pending = Math.Clamp(ReadMetaInt("retired_effect_refund_pending"), 0, MaxRetiredEffectRefund);
                    WriteMetaInt("retired_effect_refund_pending", Math.Min(MaxRetiredEffectRefund, pending + refund));
                }
                int selected = ReadMetaInt("effect_selected");
                if (selected is 4 or 6 or 15 or 18) WriteMetaInt("effect_selected", 0);
                ApplyPendingEffectRefund();
                Execute("COMMIT");
            }
            catch { TryRollback(); throw; }
        }
        // Preserve any refund that cannot fit in the integer balance until coins are spent.
        void ApplyPendingEffectRefund()
        {
            int rawPending = ReadMetaInt("retired_effect_refund_pending");
            int pending = Math.Clamp(rawPending, 0, MaxRetiredEffectRefund);
            if (pending != rawPending) WriteMetaInt("retired_effect_refund_pending", pending);
            if (pending == 0) return;
            int rawBalance = ReadMetaInt("coins_balance");
            int balance = Math.Clamp(rawBalance, 0, CoinBalanceLimit);
            int credit = Math.Min(pending, Math.Max(0, CoinBalanceLimit - balance));
            if (credit == 0)
            {
                if (balance != rawBalance) WriteMetaInt("coins_balance", balance);
                return;
            }
            WriteMetaInt("coins_balance", balance + credit);
            WriteMetaInt("retired_effect_refund_pending", pending - credit);
        }
        public int AddCoin() => AddCoins(1);

        internal int AddCoins(int amount)
        {
            int count;
            Execute("BEGIN IMMEDIATE");
            try
            {
                count = CoinCount;
                int rawBalance = ReadMetaInt("coins_balance");
                int clampedBalance = Math.Clamp(rawBalance, 0, CoinBalanceLimit);
                count = (int)Math.Min(int.MaxValue, (long)count + amount);
                WriteMetaInt("coins_total", count);
                int nextBalance = (int)Math.Clamp((long)clampedBalance + amount, 0, CoinBalanceLimit);
                if (nextBalance != rawBalance) WriteMetaInt("coins_balance", nextBalance);
                Execute("COMMIT");
            }
            catch { TryRollback(); throw; }
            BalanceChanged?.Invoke();
            return count;
        }
        public bool UnlockEffect(int effect)
        {
            int price = EffectPrice(effect);
            Execute("BEGIN IMMEDIATE");
            try
            {
                if (EffectUnlocked(effect)) { Execute("COMMIT"); return true; }
                int balance = CoinBalance;
                if (balance < price) { Execute("COMMIT"); return false; }
                WriteMetaInt("coins_balance", balance - price);
                WriteMetaInt("effect_unlocked_" + effect, 1);
                ApplyPendingEffectRefund();
                Execute("COMMIT");
            }
            catch { TryRollback(); throw; }
            BalanceChanged?.Invoke();
            EffectUnlockedChanged?.Invoke();
            return true;
        }
        public void SelectEffect(int effect)
        {
            if (!EffectUnlocked(effect)) throw new InvalidOperationException("请先解锁特效。");
            int previous = SelectedEffect;
            Execute("BEGIN IMMEDIATE");
            try
            {
                WriteMetaInt("effect_selected", effect);
                if (!Koi3DBreedingEnabled && previous != effect && (previous == 23 || effect == 23))
                    WriteMeta("koi3d_single_hunger_eval_date", (effect == 23 ? DateTime.Today.AddDays(-1) : DateTime.Today).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture));
                if (Koi3DBreedingEnabled && previous != effect)
                {
                    string today = DateTime.Now.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                    if (previous == 23 && effect != 23)
                    {
                        var state = LoadKoi3DBreedingState();
                        state.PausedSinceDate = today;
                        state.LastEvalDate = today;
                        SaveKoi3DBreedingState(state);
                    }
                    else if (previous != 23 && effect == 23)
                    {
                        var state = LoadKoi3DBreedingState();
                        state.PausedSinceDate = "";
                        state.LastEvalDate = DateTime.Today.AddDays(-1).ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);
                        SaveKoi3DBreedingState(state);
                    }
                }
                Execute("COMMIT");
            }
            catch { TryRollback(); throw; }
            EffectParametersChanged?.Invoke();
        }

    }
}
