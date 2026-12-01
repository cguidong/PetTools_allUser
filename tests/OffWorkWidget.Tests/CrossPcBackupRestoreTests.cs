using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using OffWorkWidget;
using Xunit;

namespace OffWorkWidget.Tests;

public sealed class CrossPcBackupRestoreTests
{
    const string SqliteDll = "winsqlite3.dll";

    [DllImport(SqliteDll, CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_open_v2(byte[] path, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(SqliteDll, CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_close_v2(IntPtr db);
    [DllImport(SqliteDll, CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr cb, IntPtr arg, out IntPtr errMsg);
    [DllImport(SqliteDll, CallingConvention = CallingConvention.Cdecl)]
    static extern void sqlite3_free(IntPtr ptr);
    [DllImport(SqliteDll, CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_prepare_v2(IntPtr db, byte[] sql, int nByte, out IntPtr stmt, IntPtr tail);
    [DllImport(SqliteDll, CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_step(IntPtr stmt);
    [DllImport(SqliteDll, CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_column_bytes(IntPtr stmt, int col);
    [DllImport(SqliteDll, CallingConvention = CallingConvention.Cdecl)]
    static extern IntPtr sqlite3_column_text(IntPtr stmt, int col);
    [DllImport(SqliteDll, CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_finalize(IntPtr stmt);

    static void ExecSql(string dbPath, string sql)
    {
        Assert.Equal(0, sqlite3_open_v2(Encoding.UTF8.GetBytes(dbPath + "\0"), out IntPtr db, 2, IntPtr.Zero));
        try
        {
            int rc = sqlite3_exec(db, Encoding.UTF8.GetBytes(sql + "\0"), IntPtr.Zero, IntPtr.Zero, out IntPtr err);
            if (err != IntPtr.Zero) sqlite3_free(err);
            Assert.Equal(0, rc);
        }
        finally { sqlite3_close_v2(db); }
    }

    static string? QueryScalar(string dbPath, string sql)
    {
        Assert.Equal(0, sqlite3_open_v2(Encoding.UTF8.GetBytes(dbPath + "\0"), out IntPtr db, 1, IntPtr.Zero));
        try
        {
            Assert.Equal(0, sqlite3_prepare_v2(db, Encoding.UTF8.GetBytes(sql + "\0"), -1, out IntPtr stmt, IntPtr.Zero));
            try
            {
                if (sqlite3_step(stmt) != 100) return null;
                int len = sqlite3_column_bytes(stmt, 0);
                IntPtr ptr = sqlite3_column_text(stmt, 0);
                if (len <= 0 || ptr == IntPtr.Zero) return "";
                byte[] buf = new byte[len];
                Marshal.Copy(ptr, buf, 0, len);
                return Encoding.UTF8.GetString(buf);
            }
            finally { sqlite3_finalize(stmt); }
        }
        finally { sqlite3_close_v2(db); }
    }

    [Fact]
    public void PortableBackup_RestoredOnForeignDpapiMachine_PreservesDataAndReSealsLocally()
    {
        string temp = Path.Combine(Path.GetTempPath(), "YouPan-CrossPc-" + Guid.NewGuid().ToString("N"));
        try
        {
            string pcADir = Path.Combine(temp, "pcA");
            string pcBDir = Path.Combine(temp, "pcB");
            Directory.CreateDirectory(pcADir);
            Directory.CreateDirectory(pcBDir);

            string pcADb = Path.Combine(pcADir, "privacy.db");
            string portableTmp = Path.Combine(temp, "portable.db");
            string zipPath = Path.Combine(temp, "backup.zip");

            // 1. PC A builds user state (coins, unlocked effects, selected effect, Koi name) and exports portable backup.
            using (var storeA = new PrivacyStore(pcADb, 15000m))
            {
                storeA.AddCoins(8888);
                Assert.True(storeA.UnlockEffect(1));
                Assert.True(storeA.UnlockEffect(23));
                storeA.SelectEffect(23);
                storeA.SetKoi3DSingleName("小红");
                storeA.CreatePortableBackupCopy(portableTmp);
            }

            // Live DB on PC A must NOT contain the portable key row.
            Assert.Null(QueryScalar(pcADb, "SELECT value FROM privacy_meta WHERE key='__yp_mk_portable_v2'"));
            // Exported portable copy MUST contain the portable key row.
            Assert.NotNull(QueryScalar(portableTmp, "SELECT value FROM privacy_meta WHERE key='__yp_mk_portable_v2'"));

            DataBackupService.ExportBackup(pcADir, zipPath, "1.1.85", overridePrivacyDbPath: portableTmp);
            var validation = DataBackupService.StageRestore(zipPath, pcBDir, "1.1.85");
            Assert.True(validation.Valid);
            Assert.True(DataBackupService.ApplyPendingRestoreIfPresent(pcBDir));

            // 2. Simulate PC B (different Windows user / machine where PC A's DPAPI blobs throw 0x8009000B).
            string pcBDb = Path.Combine(pcBDir, "privacy.db");
            string foreignDpapiBlob = Convert.ToBase64String(new byte[64]); // Un-decryptable by local DPAPI
            ExecSql(pcBDb, $"UPDATE privacy_meta SET value='{foreignDpapiBlob}' WHERE key='__yp_mk_v2';");
            ExecSql(pcBDb, $"UPDATE privacy SET salary='{foreignDpapiBlob}' WHERE id=1;");

            // 3. Open on PC B: must NOT throw CryptographicException, must preserve all user progress!
            int expectedCoinsAfterUnlocks;
            using (var storeB = new PrivacyStore(pcBDb, 0m))
            {
                Assert.True(storeB.EffectUnlocked(1));
                Assert.True(storeB.EffectUnlocked(23));
                Assert.Equal(23, storeB.SelectedEffect);
                Assert.Equal("小红", storeB.Koi3DSingleName);
                Assert.InRange(storeB.CoinBalance, 1, PrivacyStore.CoinBalanceLimit);
                Assert.Equal(0m, storeB.LoadSalary());
                expectedCoinsAfterUnlocks = storeB.CoinBalance;
            }

            // 4. After first launch on PC B, portable key must be purged and local DPAPI key re-sealed!
            Assert.Null(QueryScalar(pcBDb, "SELECT value FROM privacy_meta WHERE key='__yp_mk_portable_v2'"));
            Assert.NotEqual(foreignDpapiBlob, QueryScalar(pcBDb, "SELECT value FROM privacy_meta WHERE key='__yp_mk_v2'"));

            // 5. Re-opening on PC B works purely via PC B's local DPAPI.
            using (var storeB2 = new PrivacyStore(pcBDb, 0m))
            {
                Assert.Equal(expectedCoinsAfterUnlocks, storeB2.CoinBalance);
                Assert.True(storeB2.EffectUnlocked(23));
                Assert.Equal("小红", storeB2.Koi3DSingleName);
            }
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
        }
    }

    [Fact]
    public void LegacyForeignDpapiDb_WithoutPortableKey_RecoversGracefullyWithoutStartupCrash()
    {
        string temp = Path.Combine(Path.GetTempPath(), "YouPan-LegacyDpapi-" + Guid.NewGuid().ToString("N"));
        try
        {
            Directory.CreateDirectory(temp);
            string dbPath = Path.Combine(temp, "privacy.db");

            using (var store = new PrivacyStore(dbPath, 10000m))
            {
                store.AddCoins(500);
            }

            // Simulate pre-v1.1.85 backup restored on another PC (foreign __yp_mk_v2, NO __yp_mk_portable_v2).
            string foreignDpapiBlob = Convert.ToBase64String(new byte[64]);
            ExecSql(dbPath, $"UPDATE privacy_meta SET value='{foreignDpapiBlob}' WHERE key='__yp_mk_v2';");
            ExecSql(dbPath, "DELETE FROM privacy_meta WHERE key='__yp_mk_portable_v2';");

            // Opening must NOT throw 0x8009000B; it backs up unreadable DB and initializes a clean working store.
            using (var recovered = new PrivacyStore(dbPath, 0m))
            {
                Assert.Equal(0, recovered.CoinBalance);
                recovered.AddCoins(120);
                Assert.Equal(120, recovered.CoinBalance);
            }

            Assert.True(File.Exists(dbPath + ".dpapi-bak"));
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
        }
    }
}
