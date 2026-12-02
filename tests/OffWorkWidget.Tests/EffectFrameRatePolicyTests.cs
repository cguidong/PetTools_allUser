using OffWorkWidget;
using Xunit;

namespace OffWorkWidget.Tests;

public sealed class EffectFrameRatePolicyTests
{
    [Fact]
    public void ClassifyHardwareTier_DistinguishesLowStandardHighUltraAndNoGpu()
    {
        // No hardware GPU (WARP / RDP) -> always Low
        Assert.Equal(HardwarePerformanceTier.Low,
            EffectFrameRatePolicy.ClassifyHardwareTier(16, 32768, hasHardwareGpu: false, isDiscreteGpu: false));

        // Weak dual-core or 4GB RAM -> Low
        Assert.Equal(HardwarePerformanceTier.Low,
            EffectFrameRatePolicy.ClassifyHardwareTier(2, 8192, hasHardwareGpu: true, isDiscreteGpu: false));
        Assert.Equal(HardwarePerformanceTier.Low,
            EffectFrameRatePolicy.ClassifyHardwareTier(8, 4096, hasHardwareGpu: true, isDiscreteGpu: false));

        // 4-core 8GB integrated -> Standard
        Assert.Equal(HardwarePerformanceTier.Standard,
            EffectFrameRatePolicy.ClassifyHardwareTier(4, 8192, hasHardwareGpu: true, isDiscreteGpu: false));

        // 8-core 8GB integrated -> High
        Assert.Equal(HardwarePerformanceTier.High,
            EffectFrameRatePolicy.ClassifyHardwareTier(8, 8192, hasHardwareGpu: true, isDiscreteGpu: false));

        // 12+ cores & 16GB+ integrated OR 8+ cores & 16GB+ discrete GPU -> Ultra
        Assert.Equal(HardwarePerformanceTier.Ultra,
            EffectFrameRatePolicy.ClassifyHardwareTier(12, 16384, hasHardwareGpu: true, isDiscreteGpu: false));
        Assert.Equal(HardwarePerformanceTier.Ultra,
            EffectFrameRatePolicy.ClassifyHardwareTier(8, 16384, hasHardwareGpu: true, isDiscreteGpu: true));
    }

    [Fact]
    public void ComputeTargetFps_ScalesLightEffects60To120_AndKeepsHeavy3DCool()
    {
        // Ultra PC on 144Hz AC: 2D -> 120fps, Heavy 3D -> 60fps
        Assert.Equal(120, EffectFrameRatePolicy.ComputeTargetFps(
            HardwarePerformanceTier.Ultra, displayHz: 144, isHeavySoftware3D: false,
            onAcPower: true, batterySaverOrLowBattery: false, isDragging: false));
        Assert.Equal(60, EffectFrameRatePolicy.ComputeTargetFps(
            HardwarePerformanceTier.Ultra, displayHz: 144, isHeavySoftware3D: true,
            onAcPower: true, batterySaverOrLowBattery: false, isDragging: false));

        // High PC on 144Hz AC: 2D -> 90fps, Heavy 3D -> 60fps
        Assert.Equal(90, EffectFrameRatePolicy.ComputeTargetFps(
            HardwarePerformanceTier.High, displayHz: 144, isHeavySoftware3D: false,
            onAcPower: true, batterySaverOrLowBattery: false, isDragging: false));

        // Ultra PC on 60Hz monitor: never exceeds monitor Hz (60fps)
        Assert.Equal(60, EffectFrameRatePolicy.ComputeTargetFps(
            HardwarePerformanceTier.Ultra, displayHz: 60, isHeavySoftware3D: false,
            onAcPower: true, batterySaverOrLowBattery: false, isDragging: false));

        // Ultra PC on Battery: 2D falls back to 60fps, Heavy 3D to 45fps
        Assert.Equal(60, EffectFrameRatePolicy.ComputeTargetFps(
            HardwarePerformanceTier.Ultra, displayHz: 144, isHeavySoftware3D: false,
            onAcPower: false, batterySaverOrLowBattery: false, isDragging: false));
        Assert.Equal(45, EffectFrameRatePolicy.ComputeTargetFps(
            HardwarePerformanceTier.Ultra, displayHz: 144, isHeavySoftware3D: true,
            onAcPower: false, batterySaverOrLowBattery: false, isDragging: false));

        // Low / No-GPU WARP PC: 2D -> 45fps, Heavy 3D -> 30fps
        Assert.Equal(45, EffectFrameRatePolicy.ComputeTargetFps(
            HardwarePerformanceTier.Low, displayHz: 144, isHeavySoftware3D: false,
            onAcPower: true, batterySaverOrLowBattery: false, isDragging: false));
        Assert.Equal(30, EffectFrameRatePolicy.ComputeTargetFps(
            HardwarePerformanceTier.Low, displayHz: 144, isHeavySoftware3D: true,
            onAcPower: true, batterySaverOrLowBattery: false, isDragging: false));

        // Active Drag or Energy Saver -> always 30fps
        Assert.Equal(30, EffectFrameRatePolicy.ComputeTargetFps(
            HardwarePerformanceTier.Ultra, displayHz: 200, isHeavySoftware3D: false,
            onAcPower: true, batterySaverOrLowBattery: false, isDragging: true));
        Assert.Equal(30, EffectFrameRatePolicy.ComputeTargetFps(
            HardwarePerformanceTier.Ultra, displayHz: 200, isHeavySoftware3D: false,
            onAcPower: true, batterySaverOrLowBattery: true, isDragging: false));
    }

    [Fact]
    public void EffectFramePacerGuard_StepsDownUnderSustainedLoad_AndRecoversSmoothly()
    {
        var guard = new EffectFramePacerGuard();
        Assert.Equal(0, guard.StepDown);

        // Simulate sustained 6ms UI effect work while targeting 120fps (budget ~3.16ms)
        for (int i = 0; i < 35; i++)
            guard.RecordSample(6.0, currentTargetFps: 120);

        Assert.True(guard.StepDown >= 1);
        int steppedFps = EffectFrameRatePolicy.ComputeTargetFps(
            HardwarePerformanceTier.Ultra, displayHz: 144, isHeavySoftware3D: false,
            onAcPower: true, batterySaverOrLowBattery: false, isDragging: false,
            adaptiveStepDown: guard.StepDown);
        Assert.True(steppedFps <= 90);

        // Simulate sustained lightweight 0.4ms frames -> smoothly recovers back to StepDown == 0
        for (int i = 0; i < 200; i++)
            guard.RecordSample(0.4, currentTargetFps: steppedFps);

        Assert.Equal(0, guard.StepDown);
    }

    [Theory]
    [InlineData(0, 0.0, 60.0)]
    [InlineData(1, 0.0, 60.0)]       // Win32 DEVMODE sentinel 1 ("hardware default") MUST map to 60Hz, NOT 1Hz
    [InlineData(1, 59.94, 59.94)]    // DWM compose Hz overrides Win32 sentinel
    [InlineData(60, 99.01, 99.01)]   // Fractional DWM Hz preferred
    [InlineData(144, 0.0, 144.0)]
    [InlineData(200, 0.0, 200.0)]
    [InlineData(5, 0.0, 5.0)]        // Genuine low-Hz display >= 2Hz preserved
    [InlineData(480, 0.0, 360.0)]    // Upper clamp
    [InlineData(60, double.NaN, 60.0)]
    public void NormalizeDisplayRefreshHz_HandlesSentinelLowAndHighRefreshRates(int win32Hz, double dwmHz, double expected)
    {
        Assert.Equal(expected, EffectFrameRatePolicy.NormalizeDisplayRefreshHz(win32Hz, dwmHz), precision: 3);
    }

    [Theory]
    [InlineData(1.0, 60, false, 1.0)]             // 1Hz -> 1/1s
    [InlineData(10.0, 60, false, 0.1)]            // 10Hz -> 1/10s
    [InlineData(60.0, 60, false, 1.0 / 60.0)]     // 60Hz -> 1:1
    [InlineData(99.0, 90, false, 1.0 / 99.0)]     // 99Hz within 22% of 90fps -> 1:1 VSync lock (zero pulldown judder!)
    [InlineData(144.0, 120, false, 1.0 / 144.0)]  // 144Hz within 22% of 120fps -> 1:1 VSync lock
    [InlineData(144.0, 60, true, 3.0 / 144.0)]    // 144Hz heavy3D cap 60 -> exact divisor 3 (48Hz, zero 3:2 judder)
    [InlineData(165.0, 60, true, 3.0 / 165.0)]    // 165Hz heavy3D cap 60 -> exact divisor 3 (55Hz)
    [InlineData(200.0, 60, true, 4.0 / 200.0)]    // 200Hz heavy3D cap 60 -> exact divisor 4 (50Hz)
    [InlineData(200.0, 120, false, 2.0 / 200.0)]  // 200Hz light2D cap 120 -> exact divisor 2 (100Hz)
    [InlineData(240.0, 120, false, 2.0 / 240.0)]  // 240Hz light2D cap 120 -> exact divisor 2 (120Hz)
    public void ComputeVSyncLockedIntervalSeconds_EliminatesPulldownJudderAcross1To240Hz(
        double exactHz, int capFps, bool heavy3D, double expectedInterval)
    {
        double actual = EffectFrameRatePolicy.ComputeVSyncLockedIntervalSeconds(exactHz, capFps, heavy3D);
        Assert.Equal(expectedInterval, actual, precision: 6);
    }

    [Fact]
    public void ComputePacingToleranceAndSafeDeltaTime_ProtectExtremeRefreshRatesAndNaN()
    {
        // High refresh tolerance stays tight (~0.9-1.5ms); low refresh caps at 4ms
        Assert.InRange(EffectFrameRatePolicy.ComputePacingToleranceSeconds(1.0 / 200.0), 0.0008, 0.0015);
        Assert.InRange(EffectFrameRatePolicy.ComputePacingToleranceSeconds(1.0 / 60.0), 0.003, 0.004);
        Assert.Equal(0.004, EffectFrameRatePolicy.ComputePacingToleranceSeconds(1.0), precision: 6);
        Assert.Equal(0.0015, EffectFrameRatePolicy.ComputePacingToleranceSeconds(double.NaN), precision: 6);

        // Safe dt guards NaN/negative, clamps 60-200Hz at 0.05s, and allows up to 0.25s on 5-10Hz panels
        Assert.Equal(1.0 / 60.0, EffectFrameRatePolicy.ComputeSafeDeltaTime(double.NaN, 144.0), precision: 6);
        Assert.Equal(1.0 / 60.0, EffectFrameRatePolicy.ComputeSafeDeltaTime(-0.1, 144.0), precision: 6);
        Assert.Equal(0.05, EffectFrameRatePolicy.ComputeSafeDeltaTime(0.4, 144.0), precision: 6);
        Assert.Equal(0.12, EffectFrameRatePolicy.ComputeSafeDeltaTime(0.4, 10.0), precision: 6);
        Assert.Equal(0.25, EffectFrameRatePolicy.ComputeSafeDeltaTime(0.9, 1.0), precision: 6);
    }
}
