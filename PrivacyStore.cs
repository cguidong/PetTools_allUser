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
                // Synchronize in-memory read cache after any background writer commit so UI hot paths
                // stay 100% consistent without ever hitting SQLite + HMAC + AES-GCM per render frame.
                InvalidateMetaCache();
                if ((changes & Changes.Parameters) != 0)
                {
                    koi3DHungryInteractionEnabled = null;
                    koi3DMultiFishFollowEnabled = null;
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

        internal Task CheckpointForBackupAsync()
        {
            if (databasePath == ":memory:") return Task.CompletedTask;
            return WriteAsync(writer =>
            {
                writer.EnforceCoinBalanceLimit();
                writer.Execute("PRAGMA wal_checkpoint(TRUNCATE)");
            }, Changes.None);
        }

        // Creates a self-contained portable backup snapshot of privacy.db whose meta key can be
        // unwrapped on another Windows PC / account, then immediately re-sealed with the target PC's DPAPI.
        // The live on-disk privacy.db remains strictly local-DPAPI-only.
        internal Task CreatePortableBackupDbAsync(string destinationDbPath)
        {
            if (databasePath == ":memory:")
                throw new InvalidOperationException("内存数据库不支持导出备份。");
            return WriteAsync(writer =>
            {
                writer.EnforceCoinBalanceLimit();
                writer.Execute("PRAGMA wal_checkpoint(TRUNCATE)");
                writer.CreatePortableBackupCopy(destinationDbPath);
            }, Changes.None);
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
        const string MetaPortableKeyRow = "__yp_mk_portable_v2";
        const string MetaValuePrefix = "v2:";
        IntPtr db;
        byte[]? metaKey;
        static readonly byte[] Entropy = Encoding.UTF8.GetBytes("OffWorkWidget.salary.v1");
        static readonly byte[] MetaKeyEntropy = Encoding.UTF8.GetBytes("OffWorkWidget.meta.key.v2");
        static readonly byte[] PortableWrapKey = SHA256.HashData(Encoding.UTF8.GetBytes("OffWorkWidget.YouPan.MetaKeyWrap.Portable.v2.2026"));
        static readonly byte[] PortableWrapAad = Encoding.UTF8.GetBytes("OffWorkWidget.mk.portable.v2");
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
                    WriteMetaInt("coins_balance", Math.Clamp(ReadMetaInt("coins_total"), 0, CoinBalanceLimit));
                if (Read() == null) Execute("INSERT OR IGNORE INTO privacy(id,salt,hash,rounds,salary) VALUES(1,'','','',?)", Seal(initialSalary));
                LoadSalary(); // A damaged database must not fall back to an unlocked default.
                RefundRetiredEffects();
                EnforceCoinBalanceLimit();
                _ = Koi3DLastFeedUtc; // Initialize once here, never on an animation's first read.
            }
            catch { Dispose(); throw; }
        }
    }
}
