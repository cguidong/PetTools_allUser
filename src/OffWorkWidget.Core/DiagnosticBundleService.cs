#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace OffWorkWidget;

public sealed record DiagnosticSystemSnapshot(
    string AppVersion,
    bool IsPackagedStore,
    string OsVersion,
    int ProcessorCount,
    string DisplaySummary,
    string GpuSummary,
    int ActiveEffectId,
    bool ShowCoinJar,
    bool AllowScreenCapture,
    bool SafeModeActive);

/// <summary>
/// Exports a privacy-safe diagnostic ZIP containing only redacted hardware/runtime info
/// and diagnostic logs (strictly excluding privacy.db, settings.xml, salary, and personal notes).
/// </summary>
public static class DiagnosticBundleService
{
    public static void ExportBundle(string dataFolder, string destinationZipPath, DiagnosticSystemSnapshot snapshot)
    {
        if (string.IsNullOrWhiteSpace(destinationZipPath))
            throw new ArgumentException("目标路径不能为空。", nameof(destinationZipPath));

        string? outDir = Path.GetDirectoryName(destinationZipPath);
        if (!string.IsNullOrEmpty(outDir)) Directory.CreateDirectory(outDir);
        if (File.Exists(destinationZipPath)) File.Delete(destinationZipPath);

        using var archive = ZipFile.Open(destinationZipPath, ZipArchiveMode.Create);

        var sb = new StringBuilder();
        sb.AppendLine("YouPan (有盼) Diagnostic Summary");
        sb.AppendLine("GeneratedUtc: " + DateTimeOffset.UtcNow.ToString("O", CultureInfo.InvariantCulture));
        sb.AppendLine("AppVersion: " + snapshot.AppVersion);
        sb.AppendLine("Distribution: " + (snapshot.IsPackagedStore ? "Microsoft Store (MSIX)" : "Standalone Installer"));
        sb.AppendLine("OS: " + snapshot.OsVersion);
        sb.AppendLine("ProcessorCount: " + snapshot.ProcessorCount.ToString(CultureInfo.InvariantCulture));
        sb.AppendLine("Display: " + snapshot.DisplaySummary);
        sb.AppendLine("GPU: " + snapshot.GpuSummary);
        sb.AppendLine("ActiveEffectId: " + snapshot.ActiveEffectId.ToString(CultureInfo.InvariantCulture));
        sb.AppendLine("ShowCoinJar: " + snapshot.ShowCoinJar);
        sb.AppendLine("AllowScreenCapture: " + snapshot.AllowScreenCapture);
        sb.AppendLine("SafeModeActive: " + snapshot.SafeModeActive);
        sb.AppendLine("PrivacyNotice: No salary, privacy.db, settings.xml, or personal wishes are included.");

        var infoEntry = archive.CreateEntry("system-info.txt", CompressionLevel.Optimal);
        using (var writer = new StreamWriter(infoEntry.Open(), new UTF8Encoding(false)))
            writer.Write(sb.ToString());

        if (!string.IsNullOrWhiteSpace(dataFolder))
        {
            TryAddFile(archive, Path.Combine(dataFolder, "diagnostics", "lifecycle.log"), "lifecycle.log");
            TryAddFile(archive, Path.Combine(dataFolder, "diagnostics", "startup-errors.log"), "startup-errors.log");
            TryAddFile(archive, Path.Combine(dataFolder, "updates", "last-update-error.json"), "last-update-error.json");
        }
    }

    private static void TryAddFile(ZipArchive archive, string sourcePath, string entryName)
    {
        try
        {
            if (!File.Exists(sourcePath)) return;
            using var fs = new FileStream(sourcePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
            using var dst = entry.Open();
            fs.CopyTo(dst);
        }
        catch { }
    }
}
