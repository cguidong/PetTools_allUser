#nullable enable
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;

namespace OffWorkWidget;

public sealed class DisplayPositionEntry
{
    public string TopologyKey = "";
    public double X;
    public double Y;
}

/// <summary>
/// Pure policy for remembering independent widget positions per monitor topology
/// (e.g., laptop solo screen vs. dual-monitor office dock).
/// </summary>
public static class DisplayTopologyPositionPolicy
{
    public static string BuildTopologyKey(IReadOnlyList<(int X, int Y, int Width, int Height)> monitors)
    {
        if (monitors == null || monitors.Count == 0) return "";
        var sorted = new List<(int X, int Y, int Width, int Height)>(monitors.Count);
        for (int i = 0; i < monitors.Count; i++)
        {
            var m = monitors[i];
            if (m.Width > 0 && m.Height > 0) sorted.Add(m);
        }
        if (sorted.Count == 0) return "";
        sorted.Sort(static (a, b) =>
        {
            int c = a.X.CompareTo(b.X);
            if (c != 0) return c;
            c = a.Y.CompareTo(b.Y);
            if (c != 0) return c;
            c = a.Width.CompareTo(b.Width);
            return c != 0 ? c : a.Height.CompareTo(b.Height);
        });

        var sb = new StringBuilder();
        for (int i = 0; i < sorted.Count; i++)
        {
            if (i > 0) sb.Append('|');
            var m = sorted[i];
            sb.Append(m.X.ToString(CultureInfo.InvariantCulture))
              .Append(',')
              .Append(m.Y.ToString(CultureInfo.InvariantCulture))
              .Append(',')
              .Append(m.Width.ToString(CultureInfo.InvariantCulture))
              .Append('x')
              .Append(m.Height.ToString(CultureInfo.InvariantCulture));
        }
        return sb.ToString();
    }

    public static void UpsertPosition(List<DisplayPositionEntry> entries, string topologyKey, double x, double y, int maxEntries = 12)
    {
        if (entries == null || string.IsNullOrWhiteSpace(topologyKey)) return;
        if (!double.IsFinite(x) || !double.IsFinite(y)) return;

        for (int i = entries.Count - 1; i >= 0; i--)
        {
            if (entries[i] == null || string.Equals(entries[i].TopologyKey, topologyKey, StringComparison.Ordinal))
                entries.RemoveAt(i);
        }
        entries.Add(new DisplayPositionEntry { TopologyKey = topologyKey, X = x, Y = y });

        int limit = Math.Max(1, maxEntries);
        while (entries.Count > limit)
            entries.RemoveAt(0);
    }

    public static bool TryGetPosition(IReadOnlyList<DisplayPositionEntry>? entries, string topologyKey, out double x, out double y)
    {
        x = 0; y = 0;
        if (entries == null || string.IsNullOrWhiteSpace(topologyKey)) return false;
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            var e = entries[i];
            if (e != null && string.Equals(e.TopologyKey, topologyKey, StringComparison.Ordinal) &&
                double.IsFinite(e.X) && double.IsFinite(e.Y))
            {
                x = e.X;
                y = e.Y;
                return true;
            }
        }
        return false;
    }
}
