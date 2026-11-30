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

    public sealed partial class PrivacyStore : IDisposable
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
    }
}
