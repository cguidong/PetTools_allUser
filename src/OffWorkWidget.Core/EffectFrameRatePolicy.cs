#nullable enable
using System;

namespace OffWorkWidget;

public enum HardwarePerformanceTier
{
    Low = 0,
    Standard = 1,
    High = 2,
    Ultra = 3
}

/// <summary>
/// Pure, Win32-free hardware-adaptive effect frame rate policy (30–120 fps).
/// Separates lightweight 2D/vector/particle/audio effects (eligible for 90–120 fps on
/// capable high-refresh PCs) from CPU software-rasterized 3D effects (#13/#23/#25/#26,
/// capped at 60 fps to keep thermals and CPU usage low).
/// </summary>
public static class EffectFrameRatePolicy
{
    private static readonly int[] LightLadder = { 120, 90, 60, 45, 30 };
    private static readonly int[] Heavy3DLadder = { 60, 45, 30 };

    public static HardwarePerformanceTier ClassifyHardwareTier(
        int logicalCores,
        long totalRamMb,
        bool hasHardwareGpu,
        bool isDiscreteGpu)
    {
        if (!hasHardwareGpu || logicalCores < 4 || totalRamMb < 6144)
            return HardwarePerformanceTier.Low;

        // Ultra: 12+ logical cores with >=16GB RAM (modern desktop/performance laptop)
        // OR 8+ logical cores with >=16GB RAM and a dedicated GPU.
        if ((logicalCores >= 12 && totalRamMb >= 15360) ||
            (logicalCores >= 8 && totalRamMb >= 15360 && isDiscreteGpu))
            return HardwarePerformanceTier.Ultra;

        // High: 8+ logical cores with >=8GB RAM and hardware GPU.
        if (logicalCores >= 8 && totalRamMb >= 7680)
            return HardwarePerformanceTier.High;

        return HardwarePerformanceTier.Standard;
    }

    public static int ComputeTargetFps(
        HardwarePerformanceTier tier,
        int displayHz,
        bool isHeavySoftware3D,
        bool onAcPower,
        bool batterySaverOrLowBattery,
        bool isDragging,
        int adaptiveStepDown = 0)
    {
        int safeDisplayHz = displayHz >= 1 ? Math.Clamp(displayHz, 1, 240) : 60;

        if (isDragging || batterySaverOrLowBattery)
            return Math.Min(30, safeDisplayHz);

        int baseFps;
        int[] ladder;

        if (isHeavySoftware3D)
        {
            ladder = Heavy3DLadder;
            baseFps = tier switch
            {
                HardwarePerformanceTier.Ultra => onAcPower ? 60 : 45,
                HardwarePerformanceTier.High => onAcPower ? 60 : 45,
                HardwarePerformanceTier.Standard => onAcPower ? 60 : 45,
                _ => 30
            };
        }
        else
        {
            ladder = LightLadder;
            if (!onAcPower)
            {
                baseFps = tier == HardwarePerformanceTier.Low ? 45 : 60;
            }
            else
            {
                baseFps = tier switch
                {
                    HardwarePerformanceTier.Ultra => safeDisplayHz >= 100 ? Math.Min(safeDisplayHz, 120) : (safeDisplayHz >= 85 ? Math.Min(safeDisplayHz, 90) : 60),
                    HardwarePerformanceTier.High => safeDisplayHz >= 85 ? Math.Min(safeDisplayHz, 90) : 60,
                    HardwarePerformanceTier.Standard => 60,
                    _ => 45
                };
            }
        }

        int target = Math.Min(baseFps, safeDisplayHz);
        int steps = Math.Max(0, adaptiveStepDown);
        if (steps > 0)
        {
            int idx = 0;
            while (idx < ladder.Length - 1 && ladder[idx] > target) idx++;
            int nextIdx = Math.Min(ladder.Length - 1, idx + steps);
            target = Math.Min(target, ladder[nextIdx]);
        }

        return Math.Clamp(target, 1, safeDisplayHz);
    }

    public static double FrameIntervalSeconds(int fps) => 1.0 / Math.Clamp(fps, 1, 240);
}

/// <summary>
/// Closed-loop EMA frame-cost guard that automatically steps down effect refresh rate if
/// actual UI-thread work repeatedly exceeds a comfortable slice of the frame budget,
/// and steps back up smoothly once system load subsides.
/// </summary>
public sealed class EffectFramePacerGuard
{
    private const int DownshiftStreakThreshold = 28;
    private const int UpshiftStreakThreshold = 150;
    private const int MaxStepDown = 3;

    private double emaMs;
    private int highStreak;
    private int lowStreak;
    private int stepDown;

    public int StepDown => stepDown;
    public double EmaMs => emaMs;

    public void Reset()
    {
        emaMs = 0;
        highStreak = 0;
        lowStreak = 0;
        stepDown = 0;
    }

    public void RecordSample(double frameWorkMs, int currentTargetFps)
    {
        if (!double.IsFinite(frameWorkMs) || frameWorkMs < 0) return;
        double clamped = Math.Min(frameWorkMs, 50.0);
        emaMs = emaMs <= 0 ? clamped : emaMs * 0.85 + clamped * 0.15;

        // Allow at most ~38% of the frame interval for UI-thread effect work (e.g. 3.1ms @ 120fps, 4.2ms @ 90fps).
        double budgetMs = (1000.0 / Math.Clamp(currentTargetFps, 30, 120)) * 0.38;
        if (emaMs > budgetMs && currentTargetFps > 30)
        {
            highStreak++;
            lowStreak = 0;
            if (highStreak >= DownshiftStreakThreshold)
            {
                highStreak = 0;
                if (stepDown < MaxStepDown) stepDown++;
            }
        }
        else if (stepDown > 0 && emaMs < budgetMs * 0.45)
        {
            lowStreak++;
            highStreak = 0;
            if (lowStreak >= UpshiftStreakThreshold)
            {
                lowStreak = 0;
                stepDown--;
            }
        }
        else
        {
            highStreak = Math.Max(0, highStreak - 1);
        }
    }
}
