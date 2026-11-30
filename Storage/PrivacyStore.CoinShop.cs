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
        public int CoinBalance => ReadMetaInt("coins_balance");
        internal const int CoinBalanceLimit = 9999;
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
                int refund = (ReadMetaInt("effect_unlocked_4") == 1 ? 200 : 0) + (ReadMetaInt("effect_unlocked_6") == 1 ? 500 : 0) + (ReadMetaInt("effect_unlocked_18") == 1 ? 300 : 0);
                if (refund > 0)
                {
                    WriteMetaInt("effect_unlocked_4", 0); WriteMetaInt("effect_unlocked_6", 0); WriteMetaInt("effect_unlocked_18", 0);
                    int pending = ReadMetaInt("retired_effect_refund_pending");
                    WriteMetaInt("retired_effect_refund_pending", checked(pending + refund));
                }
                int selected = ReadMetaInt("effect_selected");
                if (selected == 4 || selected == 6 || selected == 18) WriteMetaInt("effect_selected", 0);
                ApplyPendingEffectRefund();
                Execute("COMMIT");
            }
            catch { TryRollback(); throw; }
        }
        // Preserve any refund that cannot fit in the integer balance until coins are spent.
        void ApplyPendingEffectRefund()
        {
            int pending = ReadMetaInt("retired_effect_refund_pending");
            if (pending == 0) return;
            int balance = CoinBalance, credit = Math.Min(pending, Math.Max(0, CoinBalanceLimit - balance));
            if (credit == 0) return;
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
                int balance = CoinBalance;
                count = (int)Math.Min(int.MaxValue, (long)count + amount);
                WriteMetaInt("coins_total", count);
                if (balance < CoinBalanceLimit) WriteMetaInt("coins_balance", (int)Math.Min(CoinBalanceLimit, (long)balance + amount));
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
