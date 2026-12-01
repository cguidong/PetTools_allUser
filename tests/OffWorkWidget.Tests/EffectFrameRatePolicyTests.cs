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
}
