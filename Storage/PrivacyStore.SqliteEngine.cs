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
        void TryRollback() { try { Execute("ROLLBACK"); } catch { } InvalidateMetaCache(); }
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
        static string SealMetaKeyPortable(byte[] key)
        {
            byte[] blob = new byte[12 + 16 + key.Length];
            RandomNumberGenerator.Fill(blob.AsSpan(0, 12));
            using var aes = new AesGcm(PortableWrapKey, 16);
            aes.Encrypt(blob.AsSpan(0, 12), key, blob.AsSpan(28), blob.AsSpan(12, 16), PortableWrapAad);
            return Convert.ToBase64String(blob);
        }

        static byte[]? TryUnsealMetaKeyPortable(string? stored)
        {
            if (string.IsNullOrWhiteSpace(stored)) return null;
            byte[] blob;
            try { blob = Convert.FromBase64String(stored); }
            catch (FormatException) { return null; }
            if (blob.Length != 12 + 16 + 32) return null;
            byte[] plain = new byte[32];
            try
            {
                using var aes = new AesGcm(PortableWrapKey, 16);
                aes.Decrypt(blob.AsSpan(0, 12), blob.AsSpan(28), blob.AsSpan(12, 16), plain, PortableWrapAad);
                return plain;
            }
            catch (CryptographicException)
            {
                Array.Clear(plain, 0, plain.Length);
                return null;
            }
        }

        static string? TrySealMetaKeyDpapi(byte[] key)
        {
            try { return Convert.ToBase64String(NativeDataProtection.Protect(key, MetaKeyEntropy)); }
            catch (CryptographicException) { return null; }
        }

        static byte[]? TryUnsealMetaKeyDpapi(string? sealedKey)
        {
            if (string.IsNullOrWhiteSpace(sealedKey)) return null;
            try
            {
                byte[] unwrapped = NativeDataProtection.Unprotect(Convert.FromBase64String(sealedKey), MetaKeyEntropy);
                if (unwrapped.Length == 32) return unwrapped;
                Array.Clear(unwrapped, 0, unwrapped.Length);
                return null;
            }
            catch (Exception ex) when (ex is CryptographicException || ex is FormatException)
            {
                return null;
            }
        }

        // Writes an exportable copy of this database to destinationDbPath with a portable wrapped
        // meta key so restoring the backup on another PC / Windows account preserves coins (<=9999),
        // unlocked effects, 3D Koi progress, and effect parameters without DPAPI 0x8009000B crashes.
        internal void CreatePortableBackupCopy(string destinationDbPath)
        {
            if (databasePath == ":memory:")
                throw new InvalidOperationException("内存数据库不支持导出备份。");
            byte[] key = RequireMetaKey();
            EnforceCoinBalanceLimit();
            Execute("PRAGMA wal_checkpoint(TRUNCATE)");
            string? dir = Path.GetDirectoryName(destinationDbPath);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.Copy(databasePath, destinationDbPath, overwrite: true);
            string portable = SealMetaKeyPortable(key);
            IntPtr copyDb = IntPtr.Zero;
            try
            {
                Check(Native.sqlite3_open_v2(Utf8(destinationDbPath), out copyDb, 2 /* SQLITE_OPEN_READWRITE */, IntPtr.Zero));
                ExecOnDb(copyDb, "PRAGMA journal_mode=DELETE");
                ExecOnDb(copyDb, "INSERT OR REPLACE INTO privacy_meta(key,value) VALUES(?,?)", MetaPortableKeyRow, portable);
            }
            finally
            {
                if (copyDb != IntPtr.Zero) Native.sqlite3_close(copyDb);
                try { if (File.Exists(destinationDbPath + "-wal")) File.Delete(destinationDbPath + "-wal"); } catch { }
                try { if (File.Exists(destinationDbPath + "-shm")) File.Delete(destinationDbPath + "-shm"); } catch { }
            }
        }

        static void ExecOnDb(IntPtr handle, string sql, params string[] values)
        {
            IntPtr stmt;
            int rc = Native.sqlite3_prepare_v2(handle, Utf8(sql), -1, out stmt, IntPtr.Zero);
            if (rc != 0) throw new IOException("隐私数据库操作失败：" + rc);
            try
            {
                for (int i = 0; i < values.Length; i++)
                {
                    byte[] text = Utf8(values[i]);
                    int brc = Native.sqlite3_bind_text(stmt, i + 1, text, text.Length - 1, new IntPtr(-1));
                    if (brc != 0) throw new IOException("隐私数据库绑定失败：" + brc);
                }
                int step = Native.sqlite3_step(stmt);
                if (step != 101 && step != 100) throw new IOException("隐私数据库执行失败：" + step);
            }
            finally { Native.sqlite3_finalize(stmt); }
        }

        void InitializeMetaEncryption(string path)
        {
            string? sealedKey = ReadRawMeta(MetaMasterKeyRow);
            string? portableKey = ReadRawMeta(MetaPortableKeyRow);

            // 1. Same-PC normal path: unwrap with local Windows CurrentUser DPAPI.
            if (sealedKey != null)
            {
                byte[]? unwrapped = TryUnsealMetaKeyDpapi(sealedKey);
                if (unwrapped != null)
                {
                    metaKey = unwrapped;
                    // Remove any leftover portable wrapper once opened on a working DPAPI machine.
                    if (portableKey != null)
                    {
                        try { Execute("DELETE FROM privacy_meta WHERE key=?", MetaPortableKeyRow); } catch { }
                    }
                    return;
                }
            }

            // 2. Cross-PC backup restore (or broken Windows DPAPI): unwrap portable key and immediately
            //    re-seal with this machine's local DPAPI, preserving coins (<=9999), Koi, and unlocks.
            if (portableKey != null)
            {
                byte[]? unwrapped = TryUnsealMetaKeyPortable(portableKey);
                if (unwrapped != null)
                {
                    metaKey = unwrapped;
                    string? localSealed = TrySealMetaKeyDpapi(unwrapped);
                    if (localSealed != null)
                    {
                        Execute("BEGIN IMMEDIATE");
                        try
                        {
                            Execute("INSERT OR REPLACE INTO privacy_meta(key,value) VALUES(?,?)", MetaMasterKeyRow, localSealed);
                            Execute("DELETE FROM privacy_meta WHERE key=?", MetaPortableKeyRow);
                            Execute("COMMIT");
                        }
                        catch
                        {
                            TryRollback();
                        }
                    }
                    return;
                }
            }

            // 3. Unrecoverable foreign DPAPI key (e.g. backup exported before portable keys existed,
            //    or Windows password reset wiped DPAPI master key): back up unreadable DB and recover
            //    cleanly with a fresh local key instead of crashing in a permanent startup loop.
            bool hadUnreadableKey = sealedKey != null || portableKey != null;
            if (hadUnreadableKey && path != ":memory:" && File.Exists(path))
            {
                try { File.Copy(path, path + ".dpapi-bak", overwrite: true); } catch { }
            }

            byte[] freshKey = RandomNumberGenerator.GetBytes(32);
            string? sealedFresh = TrySealMetaKeyDpapi(freshKey);
            string? portableFallback = sealedFresh == null ? SealMetaKeyPortable(freshKey) : null;
            bool hadLegacyRows = false;
            Execute("BEGIN IMMEDIATE");
            try
            {
                var legacyRows = hadUnreadableKey ? new List<(string Key, string Value)>() : ReadAllRawMeta();
                bool hasExistingPrivacyRow = Read() != null;
                bool isFreshFirstInstall = !hadUnreadableKey && legacyRows.Count == 0 && !hasExistingPrivacyRow;
                hadLegacyRows = hadUnreadableKey || legacyRows.Count > 0;
                if (hadLegacyRows) Execute("DELETE FROM privacy_meta");
                if (sealedFresh != null)
                    Execute("INSERT OR REPLACE INTO privacy_meta(key,value) VALUES(?,?)", MetaMasterKeyRow, sealedFresh);
                else
                    Execute("INSERT OR REPLACE INTO privacy_meta(key,value) VALUES(?,?)", MetaPortableKeyRow, portableFallback!);
                metaKey = freshKey;
                bool hasBalance = false;
                string? legacyTotal = null;
                foreach (var entry in legacyRows)
                {
                    if (entry.Key == MetaMasterKeyRow || entry.Key == MetaPortableKeyRow) continue;
                    string valueToWrite = entry.Value;
                    if (entry.Key == "coins_balance")
                    {
                        hasBalance = true;
                        valueToWrite = ClampMetaIntString(entry.Value, CoinBalanceLimit);
                    }
                    else if (entry.Key == "retired_effect_refund_pending")
                    {
                        valueToWrite = ClampMetaIntString(entry.Value, MaxRetiredEffectRefund);
                    }
                    else if (entry.Key == "coins_total")
                    {
                        legacyTotal = entry.Value;
                    }
                    WriteMeta(entry.Key, valueToWrite);
                }
                if (!hasBalance)
                {
                    string initialBalance = isFreshFirstInstall
                        ? FirstInstallStarterCoins.ToString(CultureInfo.InvariantCulture)
                        : ClampMetaIntString(legacyTotal, CoinBalanceLimit);
                    WriteMeta("coins_balance", initialBalance);
                }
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
        readonly Dictionary<string, string?> metaCache = new(StringComparer.Ordinal);
        readonly object metaCacheGate = new();
        internal void InvalidateMetaCache()
        {
            lock (metaCacheGate) metaCache.Clear();
        }
        int ReadMetaInt(string key) => int.TryParse(ReadMeta(key), NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? Math.Max(0, value) : 0;
        string? ReadMeta(string key)
        {
            lock (metaCacheGate)
            {
                if (metaCache.TryGetValue(key, out string? cached))
                    return cached;
            }
            string? stored = ReadRawMeta(HashMetaKey(key));
            string? decoded = stored == null ? null : DecryptMetaValue(key, stored);
            lock (metaCacheGate) metaCache[key] = decoded;
            return decoded;
        }
        void WriteMeta(string key, string value)
        {
            Execute("INSERT OR REPLACE INTO privacy_meta(key,value) VALUES(?,?)",
                HashMetaKey(key), EncryptMetaValue(key, value));
            lock (metaCacheGate) metaCache[key] = value;
        }
        void DeleteMeta(string key)
        {
            Execute("DELETE FROM privacy_meta WHERE key=?", HashMetaKey(key));
            lock (metaCacheGate) metaCache[key] = null;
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
