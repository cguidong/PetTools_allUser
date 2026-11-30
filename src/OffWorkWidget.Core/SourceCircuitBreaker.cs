#nullable enable
using System;
using System.Collections.Generic;

namespace OffWorkWidget.WinUI;

/// <summary>
/// Thread-safe per-window circuit breaker for synchronous capture backends (e.g. PrintWindow).
/// Isolates hung or slow HWNDs on cooldown with bounded memory so one stalled window
/// never blocks capture of healthy foreground windows.
/// </summary>
internal sealed class SourceCircuitBreaker
{
    private readonly object gate = new();
    private readonly Dictionary<IntPtr, Entry> entries = new();
    private readonly int maxEntries;
    private readonly long baseCooldownMs;
    private readonly long maxCooldownMs;

    private readonly record struct Entry(long BlockedUntilMs, int ConsecutiveFailures);

    internal SourceCircuitBreaker(int maxEntries = 64, long baseCooldownMs = 2000, long maxCooldownMs = 10000)
    {
        this.maxEntries = Math.Max(4, maxEntries);
        this.baseCooldownMs = Math.Max(100, baseCooldownMs);
        this.maxCooldownMs = Math.Max(this.baseCooldownMs, maxCooldownMs);
    }

    internal bool IsOpen(IntPtr sourceHandle, long nowMs)
    {
        lock (gate)
        {
            if (!entries.TryGetValue(sourceHandle, out var entry)) return false;
            if (nowMs < entry.BlockedUntilMs) return true;
            return false;
        }
    }

    internal void RecordFailure(IntPtr sourceHandle, long nowMs)
    {
        lock (gate)
        {
            if (entries.Count >= maxEntries && !entries.ContainsKey(sourceHandle))
                PruneExpiredLocked(nowMs);
            if (entries.Count >= maxEntries && !entries.ContainsKey(sourceHandle))
                entries.Clear();

            int failures = entries.TryGetValue(sourceHandle, out var prev) ? Math.Min(prev.ConsecutiveFailures + 1, 6) : 1;
            long cooldown = Math.Min(maxCooldownMs, baseCooldownMs << Math.Min(failures - 1, 3));
            entries[sourceHandle] = new Entry(nowMs + cooldown, failures);
        }
    }

    internal void RecordSuccess(IntPtr sourceHandle)
    {
        lock (gate) entries.Remove(sourceHandle);
    }

    internal void Clear()
    {
        lock (gate) entries.Clear();
    }

    internal int TrackedCount
    {
        get { lock (gate) return entries.Count; }
    }

    private void PruneExpiredLocked(long nowMs)
    {
        List<IntPtr>? expired = null;
        foreach (var pair in entries)
        {
            if (nowMs >= pair.Value.BlockedUntilMs)
                (expired ??= new List<IntPtr>()).Add(pair.Key);
        }
        if (expired != null)
            foreach (var handle in expired) entries.Remove(handle);
    }
}
