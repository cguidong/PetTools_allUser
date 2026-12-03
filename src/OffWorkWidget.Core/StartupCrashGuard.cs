#nullable enable
using System;
using System.Globalization;
using System.IO;
using System.Text;

namespace OffWorkWidget;

/// <summary>
/// Tracks consecutive rapid startup crashes (exits before the healthy-launch window completes).
/// If 2 consecutive launches fail to reach healthy state, the 3rd launch enters Safe Mode
/// (temporarily disabling coin jar and ambient effects) so the app can never stay stuck crashing.
/// </summary>
public static class StartupCrashGuard
{
    public const int DefaultCrashThreshold = 2;

    public static string GetMarkerPath(string dataFolder) =>
        Path.Combine(dataFolder, "diagnostics", "startup-guard.txt");

    public static (bool SafeMode, int ConsecutiveCrashes) BeginLaunch(string dataFolder, int crashThreshold = DefaultCrashThreshold)
    {
        if (string.IsNullOrWhiteSpace(dataFolder)) return (false, 0);
        int threshold = Math.Max(1, crashThreshold);
        string path = GetMarkerPath(dataFolder);
        int previous = 0;
        try
        {
            if (File.Exists(path))
            {
                string raw = File.ReadAllText(path, Encoding.UTF8).Trim();
                if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out int parsed) && parsed > 0)
                    previous = parsed;
            }
        }
        catch { }

        bool safeMode = previous >= threshold;
        int next = Math.Min(previous + 1, threshold + 1);
        try
        {
            string? dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, next.ToString(CultureInfo.InvariantCulture), new UTF8Encoding(false));
        }
        catch { }

        return (safeMode, previous);
    }

    public static void MarkHealthy(string dataFolder)
    {
        if (string.IsNullOrWhiteSpace(dataFolder)) return;
        try
        {
            string path = GetMarkerPath(dataFolder);
            if (File.Exists(path)) File.Delete(path);
        }
        catch { }
    }
}
