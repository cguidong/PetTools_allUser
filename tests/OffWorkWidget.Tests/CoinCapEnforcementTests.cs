using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using OffWorkWidget;
using Xunit;

namespace OffWorkWidget.Tests;

public sealed class CoinCapEnforcementTests
{
    const string SqliteDll = "winsqlite3.dll";

    [DllImport(SqliteDll, CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_open_v2(byte[] path, out IntPtr db, int flags, IntPtr vfs);
    [DllImport(SqliteDll, CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_close(IntPtr db);
    [DllImport(SqliteDll, CallingConvention = CallingConvention.Cdecl)]
    static extern int sqlite3_exec(IntPtr db, byte[] sql, IntPtr cb, IntPtr arg, out IntPtr errMsg);
    [DllImport(SqliteDll, CallingConvention = CallingConvention.Cdecl)]
    static extern void sqlite3_free(IntPtr ptr);

    static void CreateLegacyPlaintextDb(string dbPath, params (string Key, string Value)[] metaRows)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(dbPath)!);
        int openRc = sqlite3_open_v2(Encoding.UTF8.GetBytes(dbPath + "\0"), out IntPtr db, 6, IntPtr.Zero);
        Assert.Equal(0, openRc);
        try
        {
            Exec(db, "CREATE TABLE privacy (id INTEGER PRIMARY KEY CHECK(id=1), salt TEXT NOT NULL, hash TEXT NOT NULL, rounds TEXT NOT NULL, salary TEXT NOT NULL);");
            Exec(db, "CREATE TABLE privacy_meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);");
            foreach (var (k, v) in metaRows)
                Exec(db, $"INSERT INTO privacy_meta(key, value) VALUES('{k}', '{v}');");
        }
        finally
        {
            sqlite3_close(db);
        }
    }

    static void Exec(IntPtr db, string sql)
    {
        int rc = sqlite3_exec(db, Encoding.UTF8.GetBytes(sql + "\0"), IntPtr.Zero, IntPtr.Zero, out IntPtr err);
        if (err != IntPtr.Zero) sqlite3_free(err);
        Assert.Equal(0, rc);
    }

    [Fact]
    public void LegacyPreEncryptionDb_With9999999Coins_IsForciblyClampedTo9999OnDisk()
    {
        string temp = Path.Combine(Path.GetTempPath(), "YouPan-CoinCap-Legacy-" + Guid.NewGuid().ToString("N"));
        try
        {
            string dbPath = Path.Combine(temp, "privacy.db");
            CreateLegacyPlaintextDb(dbPath,
                ("coins_balance", "9999999"),
                ("coins_total", "9999999"),
                ("retired_effect_refund_pending", "9999999"));

            using (var store = new PrivacyStore(dbPath, 0m))
            {
                Assert.Equal(PrivacyStore.CoinBalanceLimit, store.CoinBalance);
                // Pending refunds can refill only the available space after a purchase.
                Assert.True(store.UnlockEffect(1));
                Assert.True(store.CoinBalance <= PrivacyStore.CoinBalanceLimit);
            }

            // Re-opening confirms 9999 cap was persisted to SQLite
            using (var reopened = new PrivacyStore(dbPath, 0m))
            {
                Assert.True(reopened.CoinBalance <= PrivacyStore.CoinBalanceLimit);
                reopened.AddCoins(50000);
                Assert.Equal(PrivacyStore.CoinBalanceLimit, reopened.CoinBalance);
            }
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
        }
    }

    [Theory]
    [InlineData("1", "15", 0, 9299)]
    [InlineData("1", "16", 16, 9299)]
    [InlineData("0", "15", 0, 8999)]
    public void RetiredMatrixEffect_UpgradesSelectionAndRefundsPaidCoinsOnce(
        string wasUnlocked, string selection, int expectedSelection, int balanceAfterPurchase)
    {
        string temp = Path.Combine(Path.GetTempPath(), "YouPan-RetiredEffect-" + Guid.NewGuid().ToString("N"));
        try
        {
            string dbPath = Path.Combine(temp, "privacy.db");
            CreateLegacyPlaintextDb(dbPath, ("coins_balance", "9999"), ("coins_total", "12500"),
                ("retired_effect_refund_pending", "1000"), ("effect_selected", selection),
                ("effect_unlocked_15", wasUnlocked), ("effect_unlocked_16", "1"));

            using (var store = new PrivacyStore(dbPath, 0m))
            {
                Assert.Equal(expectedSelection, store.SelectedEffect);
                Assert.False(store.EffectUnlocked(15));
                Assert.True(store.EffectUnlocked(16));
                Assert.Throws<InvalidOperationException>(() => store.SelectEffect(15));
                Assert.Throws<ArgumentOutOfRangeException>(() => store.UnlockEffect(15));
                Assert.Equal(9999, store.CoinBalance);
            }

            using (var reopened = new PrivacyStore(dbPath, 0m))
            {
                Assert.True(reopened.UnlockEffect(13)); // Spend 2000, leaving room for pending refunds.
                Assert.Equal(balanceAfterPurchase, reopened.CoinBalance);
            }

            using var final = new PrivacyStore(dbPath, 0m);
            Assert.Equal(balanceAfterPurchase, final.CoinBalance);
            Assert.Equal(12500, final.CoinCount);
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
        }
    }

    [Fact]
    public void LegacyPreEncryptionDb_WithoutBalanceRow_ClampsCopiedTotalTo9999()
    {
        string temp = Path.Combine(Path.GetTempPath(), "YouPan-CoinCap-NoBal-" + Guid.NewGuid().ToString("N"));
        try
        {
            string dbPath = Path.Combine(temp, "privacy.db");
            CreateLegacyPlaintextDb(dbPath, ("coins_total", "9999999"));

            using var store = new PrivacyStore(dbPath, 0m);
            Assert.Equal(PrivacyStore.CoinBalanceLimit, store.CoinBalance);
            Assert.True(store.UnlockEffect(1)); // Price = 100
            Assert.Equal(PrivacyStore.CoinBalanceLimit - 100, store.CoinBalance);
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
        }
    }

    [Fact]
    public void AlreadyEncryptedDb_With9999999StoredBalance_IsClampedTo9999OnReopen()
    {
        string temp = Path.Combine(Path.GetTempPath(), "YouPan-CoinCap-Enc-" + Guid.NewGuid().ToString("N"));
        try
        {
            string dbPath = Path.Combine(temp, "privacy.db");
            using (var store = new PrivacyStore(dbPath, 0m))
            {
                // Simulate a user who already migrated a tampered 9999999 balance into v2-encrypted storage before this fix
                var writeMeta = typeof(PrivacyStore).GetMethod("WriteMeta",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                Assert.NotNull(writeMeta);
                writeMeta!.Invoke(store, new object[] { "coins_balance", "9999999" });
            }

            // Re-open must forcibly normalize encrypted coins_balance to 9999 on disk
            using (var reopened = new PrivacyStore(dbPath, 0m))
            {
                Assert.Equal(PrivacyStore.CoinBalanceLimit, reopened.CoinBalance);
                Assert.True(reopened.UnlockEffect(1)); // Price = 100
                Assert.Equal(9899, reopened.CoinBalance);
            }
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
        }
    }

    [Fact]
    public void SharedExportedBackup_With9999999Coins_IsClampedTo9999AfterRestore()
    {
        string srcDir = Path.Combine(Path.GetTempPath(), "YouPan-CoinCap-Src-" + Guid.NewGuid().ToString("N"));
        string dstDir = Path.Combine(Path.GetTempPath(), "YouPan-CoinCap-Dst-" + Guid.NewGuid().ToString("N"));
        string zipPath = Path.Combine(Path.GetTempPath(), "YouPan-CoinCap-Shared-" + Guid.NewGuid().ToString("N") + ".zip");
        try
        {
            // User A had a tampered 9999999 plaintext DB and exported a backup zip to share with User B
            CreateLegacyPlaintextDb(Path.Combine(srcDir, "privacy.db"),
                ("coins_balance", "9999999"),
                ("coins_total", "9999999"));
            DataBackupService.ExportBackup(srcDir, zipPath, "1.1.85");

            // User B restores that backup via DataBackupService
            var staged = DataBackupService.StageRestore(zipPath, dstDir, "1.1.85");
            Assert.True(staged.Valid, staged.ErrorMessage);
            Assert.True(DataBackupService.ApplyPendingRestoreIfPresent(dstDir));

            // On User B's launch, PrivacyStore migrates & forcibly caps coins_balance to 9999
            using var userBStore = new PrivacyStore(Path.Combine(dstDir, "privacy.db"), 0m);
            Assert.Equal(PrivacyStore.CoinBalanceLimit, userBStore.CoinBalance);
            Assert.True(userBStore.UnlockEffect(1)); // Price = 100
            Assert.Equal(9899, userBStore.CoinBalance);
        }
        finally
        {
            try { Directory.Delete(srcDir, true); } catch { }
            try { Directory.Delete(dstDir, true); } catch { }
            try { if (File.Exists(zipPath)) File.Delete(zipPath); } catch { }
        }
    }

    [Fact]
    public void FirstInstallNewDatabase_Grants500StarterCoins_AndNeverRegrantsAfterSpendingToZero()
    {
        string temp = Path.Combine(Path.GetTempPath(), "YouPan-Starter500-Fresh-" + Guid.NewGuid().ToString("N"));
        try
        {
            string dbPath = Path.Combine(temp, "privacy.db");
            using (var store = new PrivacyStore(dbPath, 0m))
            {
                Assert.Equal(500, store.CoinBalance);
                Assert.Equal(0, store.CoinCount);
                // Spend all 500 starter coins on effect #9 (极光流光, Price = 500)
                Assert.True(store.UnlockEffect(9));
                Assert.Equal(0, store.CoinBalance);
            }

            // Reopening after spending all starter coins must stay at 0 (never re-grant 500)
            using (var reopened = new PrivacyStore(dbPath, 0m))
            {
                Assert.Equal(0, reopened.CoinBalance);
                Assert.True(reopened.EffectUnlocked(9));
            }
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
        }
    }

    [Fact]
    public void LegacyPlaintextUpgrade_WithZeroCoins_DoesNotGrantStarterCoins()
    {
        string temp = Path.Combine(Path.GetTempPath(), "YouPan-Starter500-Legacy0-" + Guid.NewGuid().ToString("N"));
        try
        {
            string dbPath = Path.Combine(temp, "privacy.db");
            CreateLegacyPlaintextDb(dbPath, ("coins_balance", "0"), ("effect_unlocked_1", "1"));

            using var store = new PrivacyStore(dbPath, 0m);
            Assert.Equal(0, store.CoinBalance);
            Assert.True(store.EffectUnlocked(1));
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
        }
    }

    [Fact]
    public void LegacyPlaintextUpgrade_WithExistingPrivacyRowOnly_DoesNotGrantStarterCoins()
    {
        string temp = Path.Combine(Path.GetTempPath(), "YouPan-Starter500-PrivRow-" + Guid.NewGuid().ToString("N"));
        try
        {
            string dbPath = Path.Combine(temp, "privacy.db");
            Directory.CreateDirectory(temp);
            int openRc = sqlite3_open_v2(Encoding.UTF8.GetBytes(dbPath + "\0"), out IntPtr db, 6, IntPtr.Zero);
            Assert.Equal(0, openRc);
            try
            {
                Exec(db, "CREATE TABLE privacy (id INTEGER PRIMARY KEY CHECK(id=1), salt TEXT NOT NULL, hash TEXT NOT NULL, rounds TEXT NOT NULL, salary TEXT NOT NULL);");
                Exec(db, "CREATE TABLE privacy_meta (key TEXT PRIMARY KEY, value TEXT NOT NULL);");
                // Existing user DB with a privacy row but empty privacy_meta (no balance yet)
                Exec(db, "INSERT INTO privacy(id, salt, hash, rounds, salary) VALUES(1, '', '', '', '0');");
            }
            finally { sqlite3_close(db); }

            using var store = new PrivacyStore(dbPath, 0m);
            Assert.Equal(0, store.CoinBalance);
        }
        finally
        {
            try { Directory.Delete(temp, true); } catch { }
        }
    }
}
