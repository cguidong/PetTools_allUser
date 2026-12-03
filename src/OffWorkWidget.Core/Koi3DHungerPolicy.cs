using System;

namespace OffWorkWidget.WinUI;

internal static class Koi3DHungerPolicy
{
    internal static double ReminderStartHours(double followHours) => Math.Max(0, followHours - 1);

    internal static Koi3DHungryMode ModeAt(double hungryHours, double followHours, bool enabled = true)
        => !enabled ? Koi3DHungryMode.None
            : hungryHours >= followHours ? Koi3DHungryMode.FollowCursor
            : hungryHours >= ReminderStartHours(followHours) ? Koi3DHungryMode.BreachJump
            : Koi3DHungryMode.None;

    internal const int MaxSimultaneousFollowFish = 6;

    internal static double SlotReminderStartHours(int slotIndex, double followHours)
        => Math.Max(0, slotIndex) * Math.Max(0, followHours) + ReminderStartHours(followHours);

    internal static double SlotFollowStartHours(int slotIndex, double followHours)
        => (Math.Max(0, slotIndex) + 1) * Math.Max(0, followHours);

    internal static Koi3DHungryMode SlotModeAt(int slotIndex, double hungryHours, double followHours, bool enabled = true)
    {
        if (!enabled || slotIndex < 0 || slotIndex >= MaxSimultaneousFollowFish || followHours <= 0)
            return Koi3DHungryMode.None;
        if (hungryHours >= SlotFollowStartHours(slotIndex, followHours))
            return Koi3DHungryMode.FollowCursor;
        if (hungryHours >= SlotReminderStartHours(slotIndex, followHours))
            return Koi3DHungryMode.BreachJump;
        return Koi3DHungryMode.None;
    }

    internal static int ActiveSlotCount(double hungryHours, double followHours, int availableFishCount, bool enabled = true)
    {
        if (!enabled || followHours <= 0 || availableFishCount <= 0) return 0;
        int cap = Math.Clamp(availableFishCount, 0, MaxSimultaneousFollowFish);
        int count = 0;
        for (int i = 0; i < cap; i++)
        {
            if (SlotModeAt(i, hungryHours, followHours, enabled) != Koi3DHungryMode.None)
                count++;
        }
        return count;
    }

    internal static double JumpIntervalSeconds(double sample) => 180 + Math.Clamp(sample, 0, 1) * 120;
}

// A reminder session keeps its next due time across temporary pauses and mode refreshes.
internal sealed class Koi3DBreachSchedule
{
    bool initialized;
    double nextJumpAt;

    internal void Enter(double now)
    {
        if (initialized) return;
        initialized = true;
        nextJumpAt = now + 0.30;
    }

    internal bool IsDue(double now) => initialized && now >= nextJumpAt;
    internal void Completed(double now, double sample) => nextJumpAt = now + Koi3DHungerPolicy.JumpIntervalSeconds(sample);
    internal void Retry(double now) => nextJumpAt = now + 2;
    internal void PauseNearby(double now) => nextJumpAt = Math.Max(nextJumpAt, now + 2);

    internal static bool IsNearTank(float x, float y, float left, float top, float width, float height)
    {
        float margin = Math.Clamp(height * 0.15f, 24f, 48f);
        return Koi3DInteractionMotion.IsInsideTank(x, y, left - margin, top - margin, width + margin * 2, height + margin * 2);
    }
}
