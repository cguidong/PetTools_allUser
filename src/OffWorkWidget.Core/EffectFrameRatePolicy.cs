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

    /// <summary>
    /// Normalizes monitor refresh rate reported by DWM / Win32 EnumDisplaySettings / GetDeviceCaps.
    /// Rejects the Win32 DEVMODE sentinel value 1 (which means "hardware default" on RDP/VM/Basic Display,
    /// NOT a literal 1Hz display) while still supporting genuine low-refresh panels (>= 2Hz) and
    /// fractional high-refresh panels (e.g. 59.94 / 99.9 / 143.98 / 239.76Hz) up to 360Hz.
    /// </summary>
    public static double NormalizeDisplayRefreshHz(int reportedWin32Hz, double dwmComposeHz = 0)
    {
        if (double.IsFinite(dwmComposeHz) && dwmComposeHz >= 2.0 && dwmComposeHz <= 500.0)
            return Math.Clamp(dwmComposeHz, 2.0, 360.0);
        if (reportedWin32Hz >= 2 && reportedWin32Hz <= 500)
            return Math.Clamp(reportedWin32Hz, 2.0, 360.0);
        return 60.0;
    }

    /// <summary>
    /// Computes an exact integer VSync divisor interval for any display from 1Hz to 360Hz so effects
    /// never exhibit 3:2 / 5:4 beat-frequency pulldown judder (e.g. 60fps on 144Hz/165Hz/200Hz or
    /// 45fps on 60Hz). When a lightweight 2D effect cap is within 20% of native Hz (e.g. 120 on 144Hz),
    /// locks 1:1 to native VSync; otherwise picks the smallest integer divisor >= 1 respecting the cap.
    /// </summary>
    public static double ComputeVSyncLockedIntervalSeconds(double exactDisplayHz, int targetCapFps, bool isHeavySoftware3D)
    {
        double safeHz = double.IsFinite(exactDisplayHz) && exactDisplayHz >= 1.0
            ? Math.Clamp(exactDisplayHz, 1.0, 360.0)
            : 60.0;
        double safeCap = Math.Clamp(targetCapFps, 1, 360);
        if (safeHz <= safeCap) return 1.0 / safeHz;
        if (!isHeavySoftware3D && safeHz <= safeCap * 1.22)
            return 1.0 / safeHz;
        int divisor = Math.Max(1, (int)Math.Ceiling(safeHz / safeCap - 1e-6));
        return divisor / safeHz;
    }

    /// <summary>
    /// Computes an early-VSync arrival tolerance proportional to the target interval so
    /// 1-15Hz monitors never drop frames in half due to 2ms DWM jitter and 144-240Hz monitors
    /// never skip VSync slots.
    /// </summary>
    public static double ComputePacingToleranceSeconds(double intervalSeconds)
    {
        if (!double.IsFinite(intervalSeconds) || intervalSeconds <= 0) return 0.0015;
        return Math.Clamp(intervalSeconds * 0.22, 0.0008, 0.004);
    }

    /// <summary>
    /// Clamps simulation delta time safely across 1Hz-360Hz displays: keeps 60-240Hz crisp (<=0.05s)
    /// while preventing extreme 20x slow-motion on 1-15Hz low-refresh virtual/e-ink displays
    /// and blocking NaN/Infinity physics explosions.
    /// </summary>
    public static double ComputeSafeDeltaTime(double rawDtSeconds, double exactDisplayHz, double normalMaxDt = 0.05)
    {
        if (!double.IsFinite(rawDtSeconds) || rawDtSeconds <= 0) return 1.0 / 60.0;
        double maxDt = (double.IsFinite(exactDisplayHz) && exactDisplayHz >= 1.0 && exactDisplayHz < 20.0)
            ? Math.Clamp(1.2 / exactDisplayHz, normalMaxDt, 0.25)
            : normalMaxDt;
        return Math.Min(rawDtSeconds, maxDt);
    }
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
