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
        public bool HasPassword { get { return ReadRequired()[1].Length != 0; } }
        public decimal LoadSalary()
        {
            try
            {
                var clear = NativeDataProtection.Unprotect(Convert.FromBase64String(ReadRequired()[3]), Entropy);
                try { return decimal.Parse(Encoding.UTF8.GetString(clear), CultureInfo.InvariantCulture); }
                finally { Array.Clear(clear, 0, clear.Length); }
            }
            catch (Exception ex) when (ex is CryptographicException || ex is FormatException || ex is InvalidDataException)
            {
                // Cross-PC / cross-account backup restore cannot decrypt another Windows account's DPAPI blob.
                // Reset salary safely to 0 on this machine while preserving coins, Koi colony, and unlocked effects.
                try { Execute("UPDATE privacy SET salary=? WHERE id=1", Seal(0m)); } catch { }
                return 0m;
            }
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

    }
}
