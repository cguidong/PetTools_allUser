#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Serialization;

namespace OffWorkWidget;

public readonly record struct BackupValidationResult(
    bool Valid,
    bool HasSettings,
    bool HasPrivacyDb,
    string? ErrorMessage);

public static class DataBackupService
{
    public const string ManifestEntryName = "manifest.json";
    public const string SettingsEntryName = "settings.xml";
    public const string PrivacyDbEntryName = "privacy.db";
    public const string PendingRestoreFolderName = "pending-restore";
    public const string SafetyBackupFolderName = "backups";
    private const long MaxBackupFileBytes = 64L * 1024 * 1024;
    private static readonly byte[] SqliteMagic = Encoding.ASCII.GetBytes("SQLite format 3\0");

    public static void ExportBackup(string dataFolder, string destinationZipPath, string appVersion, string? overridePrivacyDbPath = null)
    {
        if (string.IsNullOrWhiteSpace(dataFolder)) throw new ArgumentException("数据目录无效。", nameof(dataFolder));
        if (string.IsNullOrWhiteSpace(destinationZipPath)) throw new ArgumentException("导出路径无效。", nameof(destinationZipPath));

        string settingsPath = Path.Combine(dataFolder, SettingsEntryName);
        string privacyPath = !string.IsNullOrWhiteSpace(overridePrivacyDbPath)
            ? overridePrivacyDbPath
            : Path.Combine(dataFolder, PrivacyDbEntryName);
        bool hasSettings = File.Exists(settingsPath);
        bool hasPrivacy = File.Exists(privacyPath);
        if (!hasSettings && !hasPrivacy)
            throw new InvalidOperationException("当前暂无可导出的本地数据。");

        string? destDir = Path.GetDirectoryName(destinationZipPath);
        if (!string.IsNullOrEmpty(destDir)) Directory.CreateDirectory(destDir);

        string tempPath = destinationZipPath + ".tmp-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        try
        {
            using (var fs = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            using (var zip = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false))
            {
                var manifest = new
                {
                    formatVersion = 1,
                    app = "YouPan",
                    appVersion = string.IsNullOrWhiteSpace(appVersion) ? "1.1.86" : appVersion,
                    createdUtc = DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture),
                    hasSettings,
                    hasPrivacyDb = hasPrivacy
                };
                var manifestEntry = zip.CreateEntry(ManifestEntryName, CompressionLevel.Optimal);
                using (var writer = new StreamWriter(manifestEntry.Open(), new UTF8Encoding(false)))
                    writer.Write(JsonSerializer.Serialize(manifest));

                if (hasSettings)
                    AddFileEntryShared(zip, settingsPath, SettingsEntryName);
                if (hasPrivacy)
                    AddFileEntryShared(zip, privacyPath, PrivacyDbEntryName);
            }
            File.Move(tempPath, destinationZipPath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try { File.Delete(tempPath); } catch { }
            }
        }
    }

    public static BackupValidationResult ValidateBackup(string sourceZipPath)
    {
        if (string.IsNullOrWhiteSpace(sourceZipPath) || !File.Exists(sourceZipPath))
            return new BackupValidationResult(false, false, false, "找不到指定的备份文件。");

        try
        {
            var info = new FileInfo(sourceZipPath);
            if (info.Length <= 0 || info.Length > MaxBackupFileBytes)
                return new BackupValidationResult(false, false, false, "备份文件大小异常。");

            using var fs = new FileStream(sourceZipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);

            ZipArchiveEntry? settingsEntry = null;
            ZipArchiveEntry? privacyEntry = null;
            long totalUncompressed = 0;

            foreach (var entry in zip.Entries)
            {
                if (entry.Length < 0 || entry.Length > MaxBackupFileBytes)
                    return new BackupValidationResult(false, false, false, "备份内包含异常超大文件。");
                totalUncompressed += entry.Length;
                if (totalUncompressed > MaxBackupFileBytes)
                    return new BackupValidationResult(false, false, false, "备份解压体积超过安全上限。");

                string normalized = entry.FullName.Replace('\\', '/').TrimStart('/');
                if (normalized.Contains("..", StringComparison.Ordinal))
                    return new BackupValidationResult(false, false, false, "备份文件路径不合法。");

                if (string.Equals(normalized, SettingsEntryName, StringComparison.OrdinalIgnoreCase))
                    settingsEntry = entry;
                else if (string.Equals(normalized, PrivacyDbEntryName, StringComparison.OrdinalIgnoreCase))
                    privacyEntry = entry;
            }

            if (settingsEntry == null && privacyEntry == null)
                return new BackupValidationResult(false, false, false, "该压缩包不是有效的有盼备份文件。");

            if (settingsEntry != null)
            {
                using var s = settingsEntry.Open();
                var loaded = (Settings?)new XmlSerializer(typeof(Settings)).Deserialize(s);
                if (loaded == null)
                    return new BackupValidationResult(false, false, false, "备份中的 settings.xml 为空。");
                Logic.Repair(loaded);
                Logic.Validate(loaded);
            }

            if (privacyEntry != null)
            {
                using var s = privacyEntry.Open();
                byte[] header = new byte[SqliteMagic.Length];
                int read = ReadExact(s, header);
                if (read < SqliteMagic.Length || !header.AsSpan().SequenceEqual(SqliteMagic))
                    return new BackupValidationResult(false, false, false, "备份中的数据库文件已损坏。");
            }

            return new BackupValidationResult(true, settingsEntry != null, privacyEntry != null, null);
        }
        catch (Exception ex) when (ex is InvalidDataException || ex is InvalidOperationException || ex is IOException || ex is FormatException || ex is ArgumentException || ex is OverflowException)
        {
            return new BackupValidationResult(false, false, false, "备份文件损坏或格式不兼容。");
        }
    }

    public static BackupValidationResult StageRestore(string sourceZipPath, string dataFolder, string appVersion)
    {
        var check = ValidateBackup(sourceZipPath);
        if (!check.Valid) return check;

        Directory.CreateDirectory(dataFolder);

        // Always save an automatic safety snapshot of existing user data before staging a restore.
        if (File.Exists(Path.Combine(dataFolder, SettingsEntryName)) || File.Exists(Path.Combine(dataFolder, PrivacyDbEntryName)))
        {
            string safetyDir = Path.Combine(dataFolder, SafetyBackupFolderName);
            Directory.CreateDirectory(safetyDir);
            string safetyZip = Path.Combine(safetyDir, "pre-restore-" + DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture) + ".zip");
            try { ExportBackup(dataFolder, safetyZip, appVersion); } catch { }
        }

        string stagingDir = Path.Combine(dataFolder, PendingRestoreFolderName);
        string stagingTmp = stagingDir + ".tmp-" + Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture);
        Directory.CreateDirectory(stagingTmp);
        try
        {
            using var fs = new FileStream(sourceZipPath, FileMode.Open, FileAccess.Read, FileShare.Read);
            using var zip = new ZipArchive(fs, ZipArchiveMode.Read, leaveOpen: false);
            foreach (var entry in zip.Entries)
            {
                string normalized = entry.FullName.Replace('\\', '/').TrimStart('/');
                if (string.Equals(normalized, SettingsEntryName, StringComparison.OrdinalIgnoreCase))
                    ExtractEntryBounded(entry, Path.Combine(stagingTmp, SettingsEntryName));
                else if (string.Equals(normalized, PrivacyDbEntryName, StringComparison.OrdinalIgnoreCase))
                    ExtractEntryBounded(entry, Path.Combine(stagingTmp, PrivacyDbEntryName));
            }

            if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, recursive: true);
            Directory.Move(stagingTmp, stagingDir);
            return check;
        }
        catch
        {
            if (Directory.Exists(stagingTmp))
            {
                try { Directory.Delete(stagingTmp, recursive: true); } catch { }
            }
            throw;
        }
    }

    public static bool ApplyPendingRestoreIfPresent(string dataFolder)
    {
        if (string.IsNullOrWhiteSpace(dataFolder)) return false;
        string stagingDir = Path.Combine(dataFolder, PendingRestoreFolderName);
        if (!Directory.Exists(stagingDir)) return false;

        bool applied = false;
        try
        {
            string stagedSettings = Path.Combine(stagingDir, SettingsEntryName);
            if (File.Exists(stagedSettings))
            {
                File.Move(stagedSettings, Path.Combine(dataFolder, SettingsEntryName), overwrite: true);
                applied = true;
            }

            string stagedDb = Path.Combine(stagingDir, PrivacyDbEntryName);
            if (File.Exists(stagedDb))
            {
                string liveDb = Path.Combine(dataFolder, PrivacyDbEntryName);
                TryDeleteFile(liveDb + "-wal");
                TryDeleteFile(liveDb + "-shm");
                File.Move(stagedDb, liveDb, overwrite: true);
                applied = true;
            }
        }
        finally
        {
            try { if (Directory.Exists(stagingDir)) Directory.Delete(stagingDir, recursive: true); } catch { }
        }
        return applied;
    }

    private static void AddFileEntryShared(ZipArchive zip, string sourcePath, string entryName)
    {
        var entry = zip.CreateEntry(entryName, CompressionLevel.Optimal);
        using var src = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        using var dst = entry.Open();
        src.CopyTo(dst);
    }

    private static void ExtractEntryBounded(ZipArchiveEntry entry, string destPath)
    {
        using var src = entry.Open();
        using var dst = new FileStream(destPath, FileMode.Create, FileAccess.Write, FileShare.None);
        byte[] buffer = new byte[65536];
        long written = 0;
        int read;
        while ((read = src.Read(buffer, 0, buffer.Length)) > 0)
        {
            written += read;
            if (written > MaxBackupFileBytes)
                throw new InvalidDataException("备份解压体积超限。");
            dst.Write(buffer, 0, read);
        }
    }

    private static int ReadExact(Stream stream, byte[] buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = stream.Read(buffer, total, buffer.Length - total);
            if (n <= 0) break;
            total += n;
        }
        return total;
    }

    private static void TryDeleteFile(string path)
    {
        try { if (File.Exists(path)) File.Delete(path); } catch { }
    }
}
