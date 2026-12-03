using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using OffWorkWidget;
using Xunit;

namespace OffWorkWidget.Tests;

public sealed class ResilienceAndTopologyTests
{
    [Fact]
    public void StartupCrashGuard_EntersSafeModeOnThirdConsecutiveRapidCrash_AndClearsOnHealthy()
    {
        string dir = Path.Combine(Path.GetTempPath(), "yp-guard-" + Guid.NewGuid().ToString("N"));
        try
        {
            var r1 = StartupCrashGuard.BeginLaunch(dir);
            Assert.False(r1.SafeMode);
            Assert.Equal(0, r1.ConsecutiveCrashes);

            var r2 = StartupCrashGuard.BeginLaunch(dir);
            Assert.False(r2.SafeMode);
            Assert.Equal(1, r2.ConsecutiveCrashes);

            var r3 = StartupCrashGuard.BeginLaunch(dir);
            Assert.True(r3.SafeMode);
            Assert.Equal(2, r3.ConsecutiveCrashes);

            StartupCrashGuard.MarkHealthy(dir);
            var r4 = StartupCrashGuard.BeginLaunch(dir);
            Assert.False(r4.SafeMode);
            Assert.Equal(0, r4.ConsecutiveCrashes);
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void DiagnosticBundleService_ExportsRedactedSummaryAndLogs_WithoutPrivacyDbOrSettings()
    {
        string dir = Path.Combine(Path.GetTempPath(), "yp-diag-" + Guid.NewGuid().ToString("N"));
        string zipPath = Path.Combine(dir, "diag.zip");
        try
        {
            Directory.CreateDirectory(Path.Combine(dir, "diagnostics"));
            File.WriteAllText(Path.Combine(dir, "diagnostics", "lifecycle.log"), "2026-12-02 widget start");
            File.WriteAllText(Path.Combine(dir, "privacy.db"), "SECRET_SALARY_DATA");
            File.WriteAllText(Path.Combine(dir, "settings.xml"), "<Settings><Salary>99999</Salary></Settings>");

            var snap = new DiagnosticSystemSnapshot(
                "v1.1.86", false, "Windows 11", 16, "0,0,2560x1440", "HasHardwareGpu=True", 23, false, false, false);
            DiagnosticBundleService.ExportBundle(dir, zipPath, snap);

            using var archive = ZipFile.OpenRead(zipPath);
            Assert.NotNull(archive.GetEntry("system-info.txt"));
            Assert.NotNull(archive.GetEntry("lifecycle.log"));
            Assert.Null(archive.GetEntry("privacy.db"));
            Assert.Null(archive.GetEntry("settings.xml"));
        }
        finally
        {
            try { if (Directory.Exists(dir)) Directory.Delete(dir, true); } catch { }
        }
    }

    [Fact]
    public void DisplayTopologyPositionPolicy_RemembersIndependentCoordinatesPerMonitorLayout()
    {
        string laptopKey = DisplayTopologyPositionPolicy.BuildTopologyKey(new[] { (0, 0, 1920, 1080) });
        string dockKeyA = DisplayTopologyPositionPolicy.BuildTopologyKey(new[] { (2560, 0, 1920, 1080), (0, 0, 2560, 1440) });
        string dockKeyB = DisplayTopologyPositionPolicy.BuildTopologyKey(new[] { (0, 0, 2560, 1440), (2560, 0, 1920, 1080) });
        Assert.Equal(dockKeyA, dockKeyB);
        Assert.NotEqual(laptopKey, dockKeyA);

        var entries = new List<DisplayPositionEntry>();
        DisplayTopologyPositionPolicy.UpsertPosition(entries, laptopKey, 1500, 820);
        DisplayTopologyPositionPolicy.UpsertPosition(entries, dockKeyA, 4100, 900);

        Assert.True(DisplayTopologyPositionPolicy.TryGetPosition(entries, laptopKey, out double lx, out double ly));
        Assert.Equal(1500, lx);
        Assert.Equal(820, ly);

        Assert.True(DisplayTopologyPositionPolicy.TryGetPosition(entries, dockKeyB, out double dx, out double dy));
        Assert.Equal(4100, dx);
        Assert.Equal(900, dy);
    }
}
