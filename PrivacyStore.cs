using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

[assembly: DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
namespace OffWorkWidget
{
    internal readonly record struct EffectParameters(int Count, double Speed, double Size, int Opacity, double Wind)
    {
        internal static EffectParameters GetDefaults(int effect) => effect switch
        {
            1 => new(7, 1, 1, 100, 0),
            2 => new(24, .8, 1, 80, .1),
            3 => new(32, .8, 1, 85, .2),
            5 => new(16, .9, 1, 88, .4),
            7 => new(20, .9, 1, 88, .6),
            8 => new(20, .7, 1, 90, 0),
            9 => new(24, .8, 1, 75, .2),
            10 => new(34, 1.2, 1, 75, -.3),
            11 => new(6, 1, 1, 92, 0),
            12 => new(28, 1, 1, 90, .2),
            13 => new(26, 1, 1, 90, 0),
            14 => new(22, .8, 1, 86, .3),
            15 => new(18, 1, 1, 72, 0),
            16 => new(9, .9, 1, 92, 0),
            17 => new(18, 1, 1, 90, 0),
            18 => new(6, .8, 1, 85, .1),
            19 => new(24, 1, 1, 90, 0),
            20 => new(9, .85, 1, 94, 0),
            21 => new(6, .85, 1, 93, .2),
            22 => new(12, .75, 1, 94, .3),
            23 => new(11, 1, 1, 92, 0),
            24 => new(18, 1, 1, 92, 0),
            25 => new(8, 1, 1, 96, 0),
            26 => new(8, 1, 1, 96, 0),
            _ => throw new ArgumentOutOfRangeException(nameof(effect))
        };

        internal static (int Min, int Max) GetCountRange(int effect) => effect switch
        {
            1 or 11 or 21 => (2, 12),
            16 or 20 or 22 or 23 or 25 or 26 => (3, 16),
            24 => (6, 28),
            5 or 7 or 15 or 17 => (4, 26),
            2 or 8 or 9 or 12 or 13 or 14 or 19 => (6, 35),
            3 or 10 => (8, 48),
            _ => (6, 35)
        };

        internal bool IsValid => Count is >= 2 and <= 55 && Speed is >= .3 and <= 2.2 &&
            Size is >= .5 and <= 1.8 && Opacity is >= 0 and <= 100 && Wind is >= -1.5 and <= 1.5;

        internal bool IsValidFor(int effect)
        {
            var (min, max) = GetCountRange(effect);
            int minOp = effect == 23 ? 0 : 20;
            return Count >= min && Count <= max && Speed is >= .3 and <= 2.2 &&
                Size is >= .5 and <= 1.8 && Opacity >= minOp && Opacity <= 100 && Wind is >= -1.5 and <= 1.5;
        }
    }

    public sealed class PrivacyStore : IDisposable
    {
        [Flags]
        internal enum Changes { None = 0, Balance = 1, Unlocks = 2, Parameters = 4 }
        readonly object writeQueueGate = new();
        Task writeQueueTail = Task.CompletedTask;
        PrivacyStore? backgroundWriter;
        readonly string databasePath;
        internal event Action<Exception>? BackgroundWriteFailed;

        // Background writes share one dedicated serialized writer connection so
        // bursts never rebuild SQLite/WAL/DPAPI state per call while never holding
        // the foreground connection mutex.
        internal async Task<T> WriteAsync<T>(Func<PrivacyStore, T> operation, Changes changes = Changes.Parameters)
        {
            if (databasePath == ":memory:") return operation(this);
            Task<T> pending;
            lock (writeQueueGate)
            {
                if (db == IntPtr.Zero) throw new ObjectDisposedException(nameof(PrivacyStore));
                pending = writeQueueTail.ContinueWith(_ =>
                {
                    PrivacyStore writer;
                    lock (writeQueueGate)
                    {
                        if (db == IntPtr.Zero) throw new ObjectDisposedException(nameof(PrivacyStore));
                        writer = backgroundWriter ??= new PrivacyStore(databasePath, 0);
                    }
                    try { return operation(writer); }
                    catch
                    {
                        lock (writeQueueGate)
                        {
                            if (ReferenceEquals(backgroundWriter, writer)) backgroundWriter = null;
                        }
                        try { writer.Dispose(); } catch { }
                        throw;
                    }
                }, CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                // A failed operation is observed but does not poison later work.
                writeQueueTail = pending.ContinueWith(done => { _ = done.Exception; },
                    CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            T result;
            try { result = await pending; }
            catch (Exception error) when (OffWorkWidget.WinUI.FeatureFaultBoundary.IsRecoverable(error) && error is not OperationCanceledException)
            {
                BackgroundWriteFailed?.Invoke(error);
                throw new IOException("数据库后台保存失败，请稍后重试。", error);
            }
            if (db != IntPtr.Zero)
            {
                if ((changes & Changes.Parameters) != 0)
                {
                    koi3DHungryInteractionEnabled = null;
                    koi3DHungryFollowHours = null;
                    NotifyWriteSubscribers(EffectParametersChanged);
                }
                if ((changes & Changes.Balance) != 0) NotifyWriteSubscribers(BalanceChanged);
                if ((changes & Changes.Unlocks) != 0) NotifyWriteSubscribers(EffectUnlockedChanged);
            }
            return result;
        }

        internal Task WriteAsync(Action<PrivacyStore> operation, Changes changes = Changes.Parameters)
            => WriteAsync(writer => { operation(writer); return true; }, changes);

        internal Task DrainWritesAsync()
        {
            lock (writeQueueGate) return writeQueueTail;
        }

        void NotifyWriteSubscribers(Action? subscribers)
        {
            if (subscribers == null) return;
            foreach (Action subscriber in subscribers.GetInvocationList())
            {
                try { subscriber(); }
                catch (Exception error) when (OffWorkWidget.WinUI.FeatureFaultBoundary.IsRecoverable(error))
                { BackgroundWriteFailed?.Invoke(error); }
            }
        }
        const int Rounds = 210000;
        const string MetaMasterKeyRow = "__yp_mk_v2";
        const string MetaValuePrefix = "v2:";
        IntPtr db;
        byte[]? metaKey;
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("OffWorkWidget.salary.v1");
        static readonly byte[] MetaKeyEntropy = Encoding.UTF8.GetBytes("OffWorkWidget.meta.key.v2");
        public PrivacyStore(string path, decimal initialSalary)
        {
            databasePath = path == ":memory:" ? path : Path.GetFullPath(path);
            try
            {
                if (path != ":memory:" && Path.GetDirectoryName(Path.GetFullPath(path)) is string directory)
                    Directory.CreateDirectory(directory);
                Check(Native.sqlite3_open_v2(Utf8(path), out db, 6, IntPtr.Zero));
                Check(Native.sqlite3_busy_timeout(db, 3000));
                Execute("PRAGMA journal_mode=WAL");
                Execute("PRAGMA secure_delete=ON");
                Execute("PRAGMA synchronous=NORMAL");
                Execute("CREATE TABLE IF NOT EXISTS privacy (id INTEGER PRIMARY KEY CHECK(id=1), salt TEXT NOT NULL, hash TEXT NOT NULL, rounds TEXT NOT NULL, salary TEXT NOT NULL)");
                Execute("CREATE TABLE IF NOT EXISTS privacy_meta (key TEXT PRIMARY KEY, value TEXT NOT NULL)");
                InitializeMetaEncryption(path);
                if (ReadMeta("coins_balance") == null)
                    WriteMeta("coins_balance", ReadMeta("coins_total") ?? "0");
                if (Read() == null) Execute("INSERT OR IGNORE INTO privacy(id,salt,hash,rounds,salary) VALUES(1,'','','',?)", Seal(initialSalary));
                LoadSalary(); // A damaged database must not fall back to an unlocked default.
                RefundRetiredEffects();
                _ = Koi3DLastFeedUtc; // Initialize once here, never on an animation's first read.
            }
            catch { Dispose(); throw; }
        }
        public int CoinCount => ReadMetaInt("coins_total");
        public int CoinBalance => ReadMetaInt("coins_balance");
        internal const int CoinBalanceLimit = 9999;
        internal event Action? BalanceChanged;
        internal event Action? EffectUnlockedChanged;
        internal void NotifyBalanceChanged() => BalanceChanged?.Invoke();
        public int SelectedEffect => ReadMetaInt("effect_selected");
        static int ShopPrice(int effect) => effect switch
        {
            1 => 100, 2 or 8 => 150, 3 or 5 or 7 or 12 or 14 or 15 => 300, 9 or 11 => 500, 10 => 200, 16 => 1000, 17 => 260, 19 => 520, 20 => 600, 21 => 640, 22 => 780, 13 or 23 or 25 or 26 => 2000, 24 => 880, _ => 0
        };
        public static int EffectPrice(int effect) => ShopPrice(effect) is > 0 and var price ? price : throw new ArgumentOutOfRangeException(nameof(effect));
        internal bool AllShopEffectsUnlocked()
        {
            for (int effect = 1; effect <= 26; effect++)
                if (ShopPrice(effect) > 0 && !EffectUnlocked(effect)) return false;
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
        double? koi3DHungryFollowHours;
        internal bool Koi3DHungryInteractionEnabled =>
            koi3DHungryInteractionEnabled ??= ReadMeta("koi3d_hungry_interaction_enabled") != "0";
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
                if (long.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out long unix) && unix > 0)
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

        static string NormalizeKoiName(string? name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "";
            string trimmed = name.Replace("\r", "").Replace("\n", "").Replace("\t", " ").Trim();
            return trimmed.Length > 8 ? trimmed[..8] : trimmed;
        }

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
        public bool HasPassword { get { return ReadRequired()[1].Length != 0; } }
        public decimal LoadSalary()
        {
            var clear = NativeDataProtection.Unprotect(Convert.FromBase64String(ReadRequired()[3]), Entropy);
            try { return decimal.Parse(Encoding.UTF8.GetString(clear), CultureInfo.InvariantCulture); }
            finally { Array.Clear(clear,0,clear.Length); }
        }
        public void SaveSalary(decimal value)
        {
            if (value < 0 || value > 100000000) throw new ArgumentOutOfRangeException("value");
            if (LoadSalary() != value) Execute("UPDATE privacy SET salary=? WHERE id=1", Seal(value));
        }
        public bool Verify(string password)
        {
            return VerifyRow(password, ReadRequired());
        }
        static bool VerifyRow(string password, string[] row)
        {
            if (row[1].Length == 0) return false;
            int rounds = int.Parse(row[2], CultureInfo.InvariantCulture);
            if (rounds < 100000 || rounds > 2000000) throw new InvalidDataException("密码数据无效。");
            byte[] actual = Derive(password, Convert.FromBase64String(row[0]), rounds), expected = Convert.FromBase64String(row[1]);
            try
            {
                int difference = actual.Length ^ expected.Length;
                for(int i=0; i<Math.Min(actual.Length,expected.Length); i++) difference |= actual[i] ^ expected[i];
                return difference == 0;
            }
            finally { Array.Clear(actual,0,actual.Length); Array.Clear(expected,0,expected.Length); }
        }
        // Only PBKDF2 runs on the pool; database access resumes on the calling UI context.
        public int UnlockFailures => ReadMetaInt("unlock_failures");
        public async Task<bool> VerifyAsync(string password, CancellationToken cancellationToken = default)
        {
            var row = ReadRequired();
            cancellationToken.ThrowIfCancellationRequested();
            bool verified = await Task.Run(() => VerifyRow(password, row), cancellationToken);
            return await WriteAsync(writer =>
            {
                writer.Execute("BEGIN IMMEDIATE");
                try
                {
                    writer.EnsurePasswordState(row, cancellationToken);
                    writer.WriteMetaInt("unlock_failures", verified ? 0 : Math.Min(writer.UnlockFailures, 998) + 1);
                    writer.Execute("COMMIT");
                    return verified;
                }
                catch { writer.TryRollback(); throw; }
            }, Changes.None);
        }
        public async Task SetInitialPasswordAsync(string password, CancellationToken cancellationToken = default)
        {
            var row = ReadRequired();
            if (row[1].Length != 0) throw new InvalidOperationException("已设置密码，请验证原密码后修改。");
            await WritePasswordAsync(password, false, row, cancellationToken);
        }
        public async Task ChangePasswordAsync(string oldPassword, string newPassword, CancellationToken cancellationToken = default)
        {
            var row = ReadRequired();
            cancellationToken.ThrowIfCancellationRequested();
            bool verified = await Task.Run(() => VerifyRow(oldPassword, row), cancellationToken);
            EnsurePasswordState(row, cancellationToken);
            if (!verified) throw new ArgumentException("原密码不正确。");
            await WritePasswordAsync(newPassword, false, row, cancellationToken);
        }
        public Task ResetPasswordAndSalaryAsync(string password, CancellationToken cancellationToken = default)
        {
            return WritePasswordAsync(password, true, ReadRequired(), cancellationToken);
        }
        async Task WritePasswordAsync(string password, bool resetSalary, string[] original, CancellationToken cancellationToken)
        {
            ValidatePassword(password);
            cancellationToken.ThrowIfCancellationRequested();
            byte[] salt = RandomNumberGenerator.GetBytes(32);
            byte[]? hash = null;
            try
            {
                hash = await Task.Run(() => Derive(password, salt, Rounds), cancellationToken);
                await WriteAsync(writer => writer.CommitPassword(salt, hash, resetSalary, original, cancellationToken), Changes.None);
            }
            finally
            {
                if (hash != null) Array.Clear(hash, 0, hash.Length);
                Array.Clear(salt, 0, salt.Length);
            }
        }
        void EnsurePasswordState(string[] original, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var current = ReadRequired();
            for (int i = 0; i < 3; i++)
                if (current[i] != original[i]) throw new InvalidOperationException("密码状态已变化，请重新操作。");
        }
        public static void ValidatePassword(string password)
        {
            if (string.IsNullOrWhiteSpace(password) || password.Length < 4 || password.Length > 20) throw new ArgumentException("密码长度须为 4–20 位，不能全为空格。");
        }
        public void SetInitialPassword(string password)
        {
            var row = ReadRequired();
            if (row[1].Length != 0) throw new InvalidOperationException("已设置密码，请验证原密码后修改。");
            WritePassword(password, false, row);
        }
        public void ChangePassword(string oldPassword, string newPassword)
        {
            var row = ReadRequired();
            if (!VerifyRow(oldPassword, row)) throw new ArgumentException("原密码不正确。");
            WritePassword(newPassword, false, row);
        }
        public void ResetPasswordAndSalary(string password) { WritePassword(password, true, ReadRequired()); }
        void WritePassword(string password, bool resetSalary, string[] original)
        {
            ValidatePassword(password);
            byte[] salt = RandomNumberGenerator.GetBytes(32);
            byte[]? hash = null;
            try
            {
                hash = Derive(password, salt, Rounds);
                CommitPassword(salt, hash, resetSalary, original, CancellationToken.None);
            }
            finally
            {
                if (hash != null) Array.Clear(hash, 0, hash.Length);
                Array.Clear(salt, 0, salt.Length);
            }
        }
        void CommitPassword(byte[] salt, byte[] hash, bool resetSalary, string[] original, CancellationToken cancellationToken)
        {
            Execute("BEGIN IMMEDIATE");
            try
            {
                EnsurePasswordState(original, cancellationToken);
                Execute("UPDATE privacy SET salt=?,hash=?,rounds=? WHERE id=1",
                    Convert.ToBase64String(salt), Convert.ToBase64String(hash), Rounds.ToString(CultureInfo.InvariantCulture));
                if (resetSalary) Execute("UPDATE privacy SET salary=? WHERE id=1", Seal(0));
                WriteMetaInt("unlock_failures", 0);
                Execute("COMMIT");
            }
            catch { TryRollback(); throw; }
        }
        static byte[] Derive(string password, byte[] salt, int rounds)
        {
            using(var derive = new Rfc2898DeriveBytes(password,salt,rounds,HashAlgorithmName.SHA256)) return derive.GetBytes(32);
        }
        static string Seal(decimal value)
        {
            byte[] clear = Encoding.UTF8.GetBytes(value.ToString(CultureInfo.InvariantCulture));
            try { return Convert.ToBase64String(NativeDataProtection.Protect(clear,Entropy)); }
            finally { Array.Clear(clear,0,clear.Length); }
        }
        string[] ReadRequired() { var row = Read(); if(row == null) throw new InvalidDataException("隐私数据缺失。"); return row; }
        string[]? Read()
        {
            IntPtr stmt = Prepare("SELECT salt,hash,rounds,salary FROM privacy WHERE id=1");
            try
            {
                int result = Native.sqlite3_step(stmt); if(result == 101) return null; if(result != 100) Check(result);
                var row = new string[4];
                for(int i=0;i<4;i++) { int length = Native.sqlite3_column_bytes(stmt,i); IntPtr ptr = Native.sqlite3_column_text(stmt,i); if (length > 0 && ptr != IntPtr.Zero) { byte[] bytes = new byte[length]; Marshal.Copy(ptr,bytes,0,length); row[i] = Encoding.UTF8.GetString(bytes); } else { row[i] = ""; } }
                return row;
            }
            finally { Native.sqlite3_finalize(stmt); }
        }
        IntPtr Prepare(string sql)
        {
            if (db == IntPtr.Zero) throw new ObjectDisposedException(nameof(PrivacyStore));
            IntPtr stmt; Check(Native.sqlite3_prepare_v2(db,Utf8(sql),-1,out stmt,IntPtr.Zero)); return stmt;
        }
        void TryRollback() { try { Execute("ROLLBACK"); } catch { } }
        void Execute(string sql, params string[] values)
        {
            IntPtr stmt = Prepare(sql);
            try
            {
                for(int i=0;i<values.Length;i++) { byte[] text = Utf8(values[i]); Check(Native.sqlite3_bind_text(stmt,i+1,text,text.Length-1,new IntPtr(-1))); }
                int result = Native.sqlite3_step(stmt); if(result != 101 && result != 100) Check(result);
            }
            finally { Native.sqlite3_finalize(stmt); }
        }
        void InitializeMetaEncryption(string path)
        {
            string? sealedKey = ReadRawMeta(MetaMasterKeyRow);
            if (sealedKey != null)
            {
                byte[] unwrapped = NativeDataProtection.Unprotect(Convert.FromBase64String(sealedKey), MetaKeyEntropy);
                if (unwrapped.Length != 32)
                {
                    Array.Clear(unwrapped, 0, unwrapped.Length);
                    throw new InvalidDataException("隐私数据库主密钥无效。");
                }
                metaKey = unwrapped;
                return;
            }
            byte[] freshKey = RandomNumberGenerator.GetBytes(32);
            string sealedFresh = Convert.ToBase64String(NativeDataProtection.Protect(freshKey, MetaKeyEntropy));
            bool hadLegacyRows = false;
            Execute("BEGIN IMMEDIATE");
            try
            {
                var legacyRows = ReadAllRawMeta();
                hadLegacyRows = legacyRows.Count > 0;
                if (hadLegacyRows) Execute("DELETE FROM privacy_meta");
                Execute("INSERT OR REPLACE INTO privacy_meta(key,value) VALUES(?,?)", MetaMasterKeyRow, sealedFresh);
                metaKey = freshKey;
                bool hasBalance = false;
                string? legacyTotal = null;
                foreach (var entry in legacyRows)
                {
                    if (entry.Key == MetaMasterKeyRow) continue;
                    if (entry.Key == "coins_balance") hasBalance = true;
                    else if (entry.Key == "coins_total") legacyTotal = entry.Value;
                    WriteMeta(entry.Key, entry.Value);
                }
                if (!hasBalance) WriteMeta("coins_balance", legacyTotal ?? "0");
                Execute("COMMIT");
            }
            catch
            {
                metaKey = null;
                Array.Clear(freshKey, 0, freshKey.Length);
                TryRollback();
                throw;
            }
            // Rewrite database pages after migrating plaintext rows so old unencrypted bytes are purged from disk.
            if (hadLegacyRows && path != ":memory:")
            {
                try { Execute("VACUUM"); } catch { }
            }
        }
        byte[] RequireMetaKey() => metaKey ?? throw new ObjectDisposedException(nameof(PrivacyStore));
        string HashMetaKey(string key)
        {
            byte[] digest = HMACSHA256.HashData(RequireMetaKey(), Encoding.UTF8.GetBytes("key:" + key));
            return Convert.ToHexString(digest);
        }
        string EncryptMetaValue(string key, string value)
        {
            byte[] k = RequireMetaKey();
            byte[] plain = Encoding.UTF8.GetBytes(value);
            byte[] blob = new byte[12 + 16 + plain.Length];
            byte[] aad = Encoding.UTF8.GetBytes("OffWorkWidget.meta.v2:" + key);
            try
            {
                RandomNumberGenerator.Fill(blob.AsSpan(0, 12));
                using (var aes = new AesGcm(k, 16))
                    aes.Encrypt(blob.AsSpan(0, 12), plain, blob.AsSpan(28), blob.AsSpan(12, 16), aad);
                return MetaValuePrefix + Convert.ToBase64String(blob);
            }
            finally { Array.Clear(plain, 0, plain.Length); }
        }
        string? DecryptMetaValue(string key, string stored)
        {
            if (!stored.StartsWith(MetaValuePrefix, StringComparison.Ordinal)) return null;
            byte[] blob;
            try { blob = Convert.FromBase64String(stored.Substring(MetaValuePrefix.Length)); }
            catch (FormatException) { return null; }
            if (blob.Length < 28) return null;
            byte[] k = RequireMetaKey();
            byte[] plain = new byte[blob.Length - 28];
            byte[] aad = Encoding.UTF8.GetBytes("OffWorkWidget.meta.v2:" + key);
            try
            {
                using (var aes = new AesGcm(k, 16))
                    aes.Decrypt(blob.AsSpan(0, 12), blob.AsSpan(28), blob.AsSpan(12, 16), plain, aad);
                return Encoding.UTF8.GetString(plain);
            }
            catch (CryptographicException) { return null; }
            finally { Array.Clear(plain, 0, plain.Length); }
        }
        List<(string Key, string Value)> ReadAllRawMeta()
        {
            var list = new List<(string Key, string Value)>();
            IntPtr stmt = Prepare("SELECT key, value FROM privacy_meta");
            try
            {
                while (true)
                {
                    int result = Native.sqlite3_step(stmt);
                    if (result == 101) break;
                    if (result != 100) Check(result);
                    int kLen = Native.sqlite3_column_bytes(stmt, 0);
                    byte[] kBytes = new byte[kLen];
                    if (kLen > 0) Marshal.Copy(Native.sqlite3_column_text(stmt, 0), kBytes, 0, kLen);
                    int vLen = Native.sqlite3_column_bytes(stmt, 1);
                    byte[] vBytes = new byte[vLen];
                    if (vLen > 0) Marshal.Copy(Native.sqlite3_column_text(stmt, 1), vBytes, 0, vLen);
                    list.Add((Encoding.UTF8.GetString(kBytes), Encoding.UTF8.GetString(vBytes)));
                }
            }
            finally { Native.sqlite3_finalize(stmt); }
            return list;
        }
        string? ReadRawMeta(string rawKey)
        {
            IntPtr stmt = Prepare("SELECT value FROM privacy_meta WHERE key=?");
            try
            {
                byte[] text = Utf8(rawKey);
                Check(Native.sqlite3_bind_text(stmt, 1, text, text.Length - 1, new IntPtr(-1)));
                int result = Native.sqlite3_step(stmt);
                if (result == 101) return null;
                if (result != 100) Check(result);
                int length = Native.sqlite3_column_bytes(stmt, 0);
                byte[] bytes = new byte[length];
                if (length > 0) Marshal.Copy(Native.sqlite3_column_text(stmt, 0), bytes, 0, length);
                return Encoding.UTF8.GetString(bytes);
            }
            finally { Native.sqlite3_finalize(stmt); }
        }
        int ReadMetaInt(string key) => int.TryParse(ReadMeta(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? Math.Max(0, value) : 0;
        string? ReadMeta(string key)
        {
            string? stored = ReadRawMeta(HashMetaKey(key));
            return stored == null ? null : DecryptMetaValue(key, stored);
        }
        void WriteMeta(string key, string value)
        {
            Execute("INSERT OR REPLACE INTO privacy_meta(key,value) VALUES(?,?)",
                HashMetaKey(key), EncryptMetaValue(key, value));
        }
        void DeleteMeta(string key)
        {
            Execute("DELETE FROM privacy_meta WHERE key=?", HashMetaKey(key));
        }
        void WriteMetaInt(string key, int value) => WriteMeta(key, value.ToString(CultureInfo.InvariantCulture));
        static byte[] Utf8(string text) { return Encoding.UTF8.GetBytes(text + "\0"); }
        static void Check(int result) { if(result != 0) throw new IOException("隐私数据库操作失败，错误码：" + result); }
        public void Dispose()
        {
            Task? closeTail = null;
            PrivacyStore? writerToClose;
            lock (writeQueueGate)
            {
                writerToClose = backgroundWriter;
                backgroundWriter = null;
                if (writerToClose != null) closeTail = writeQueueTail;
                if (metaKey != null) { Array.Clear(metaKey, 0, metaKey.Length); metaKey = null; }
                if (db != IntPtr.Zero) { Native.sqlite3_close(db); db = IntPtr.Zero; }
            }
            if (writerToClose != null)
            {
                if (closeTail == null || closeTail.IsCompleted)
                {
                    try { writerToClose.Dispose(); } catch { }
                }
                else
                {
                    // Close the dedicated background writer only after any in-flight queued write finishes.
                    _ = closeTail.ContinueWith(_ => { try { writerToClose.Dispose(); } catch { } },
                        CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
                }
            }
        }
        static class Native
        {
            const string Library = "winsqlite3.dll";
            [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] internal static extern int sqlite3_open_v2(byte[] path,out IntPtr db,int flags,IntPtr vfs);
            [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] internal static extern int sqlite3_close(IntPtr db);
            [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] internal static extern int sqlite3_busy_timeout(IntPtr db,int milliseconds);
            [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] internal static extern int sqlite3_prepare_v2(IntPtr db,byte[] sql,int length,out IntPtr stmt,IntPtr tail);
            [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] internal static extern int sqlite3_bind_text(IntPtr stmt,int index,byte[] value,int length,IntPtr destructor);
            [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] internal static extern int sqlite3_step(IntPtr stmt);
            [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] internal static extern int sqlite3_finalize(IntPtr stmt);
            [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] internal static extern IntPtr sqlite3_column_text(IntPtr stmt,int index);
            [DllImport(Library,CallingConvention=CallingConvention.Cdecl)] internal static extern int sqlite3_column_bytes(IntPtr stmt,int index);
        }
    }
}
