using System;
using System.Diagnostics;
using LiquidGlassWinUI;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;

namespace OffWorkWidget.WinUI;

// The host stays transparent; the optical effect is limited to the card.
internal sealed class GlassBackdrop : IDisposable
{
    private readonly Window window;
    private bool disposed;
    private readonly Stopwatch interactionClock = Stopwatch.StartNew();
    private double lastInteractionTime, glareAngle = -55, glareTargetAngle = -55, glareAngleVel;
    private double glareFactor = 6.2, glareTargetFactor = 6.2, glareFactorVel;
    private double hoverAngleOffset, hoverFactorBonus;
    private double dragAngleOffset, dragFactorBonus;
    private double opticalScale = -1;
    internal LiquidGlassBrush Brush { get; private set; }
    internal bool IsAnimating =>
        glareAngle != glareTargetAngle || glareFactor != glareTargetFactor ||
        Math.Abs(glareAngleVel) > 0.01 || Math.Abs(glareFactorVel) > 0.005;
    internal Action? InteractionChanged;
    internal bool IsSupported => true;
    internal string? LastError => LiquidGlassBrush.LastError;

    private GlassBackdrop(Window window, Border card)
    {
        this.window = window;
        Brush = new LiquidGlassBrush
        {
            // The package blur mirrors texture edges, creating repeated edge content.
            // Keep the liquid-glass refraction and its own multi-sample smoothing.
            BlurAmount = 0,
            RefThickness = 22,
            RefFactor = 1.024,
            RefDispersion = .18,
            GlareRange = 56,
            GlareHardness = 0,
            GlareFactor = 6.2,
            GlareAngle = -55,
            GlareConvergence = 48,
            GlareOppositeFactor = 46,
            RefFresnelRange = 42,
            RefFresnelHardness = 0,
            RefFresnelFactor = 2.4,
            ShapeRadius = 0.38,
            ShapeRoundness = 2,
            FallbackColor = Windows.UI.Color.FromArgb(200, 245, 245, 248),
            TintA = 0
        };
        card.Background = Brush;
        // Use transparent black, matching the native zero-alpha backing. The
        // named Transparent color carries white RGB, which can bleed at edges.
        window.SystemBackdrop = new WinUIEx.TransparentTintBackdrop(Windows.UI.Color.FromArgb(0, 0, 0, 0));
    }

    internal static GlassBackdrop Apply(Window window, Border card)
    {
        return new GlassBackdrop(window, card);
    }

    internal static LiquidGlassBrush CloneBrush(LiquidGlassBrush source) => new()
    {
        BlurAmount = source.BlurAmount,
        RefThickness = source.RefThickness,
        RefFactor = source.RefFactor,
        RefDispersion = source.RefDispersion,
        GlareRange = source.GlareRange,
        GlareHardness = source.GlareHardness,
        GlareFactor = source.GlareFactor,
        GlareAngle = source.GlareAngle,
        GlareConvergence = source.GlareConvergence,
        GlareOppositeFactor = source.GlareOppositeFactor,
        RefFresnelRange = source.RefFresnelRange,
        RefFresnelHardness = source.RefFresnelHardness,
        RefFresnelFactor = source.RefFresnelFactor,
        ShapeRadius = source.ShapeRadius,
        ShapeRoundness = source.ShapeRoundness,
        FallbackColor = source.FallbackColor,
        TintR = source.TintR,
        TintG = source.TintG,
        TintB = source.TintB,
        TintA = source.TintA
    };

    // Re-binds TransparentTintBackdrop and optionally rebuilds LiquidGlassBrush on the new Compositor
    // after an eGPU disconnect, GPU TDR, or DWM composition reset so the outer bevel/guard ring never
    // turns opaque black.
    internal void RecoverAfterGpuOrDwmReset(Border card, bool recreateBrush)
    {
        if (disposed) return;
        try
        {
            window.SystemBackdrop = null;
            window.SystemBackdrop = new WinUIEx.TransparentTintBackdrop(Windows.UI.Color.FromArgb(0, 0, 0, 0));
        }
        catch { }

        if (recreateBrush)
        {
            var prev = Brush;
            var fresh = CloneBrush(prev);
            Brush = fresh;
            opticalScale = -1;
            // Re-attach fresh brush even if a transient GPU TDR previously swapped card.Background
            // to glassFallback, so LiquidGlassBrush reconnects on the surviving Compositor instead
            // of staying permanently degraded for the rest of the session.
            if (card.Background == prev || (HardwareCapabilityProbe.Current.HasHardwareGpu && card.Background is SolidColorBrush))
                card.Background = fresh;
        }
        else if (card.Background == Brush)
        {
            card.Background = null;
            card.Background = Brush;
        }
    }

    internal void SetInteraction(double x, double y, bool active)
    {
        hoverAngleOffset = active ? Math.Clamp(x, -1, 1) * 10 - Math.Clamp(y, -1, 1) * 5 : 0;
        hoverFactorBonus = active ? 2.3 : 0;
        RecomputeGlareTargets();
    }

    internal void SetDragVelocity(double vxDipPerSec, double vyDipPerSec)
    {
        double speed = Math.Sqrt(vxDipPerSec * vxDipPerSec + vyDipPerSec * vyDipPerSec);
        if (speed < 25)
        {
            if (dragAngleOffset == 0 && dragFactorBonus == 0) return;
            dragAngleOffset = 0;
            dragFactorBonus = 0;
        }
        else
        {
            dragAngleOffset = Math.Clamp(vxDipPerSec / 110.0 - vyDipPerSec / 220.0, -14.0, 14.0);
            dragFactorBonus = Math.Clamp((speed - 25.0) / 900.0, 0.0, 1.8) * 1.1;
        }
        RecomputeGlareTargets();
    }

    void RecomputeGlareTargets()
    {
        glareTargetAngle = -55 + hoverAngleOffset + dragAngleOffset;
        glareTargetFactor = 6.2 + Math.Max(hoverFactorBonus, dragFactorBonus);
        if (IsAnimating) InteractionChanged?.Invoke();
    }

    internal void UpdateInteraction(bool animationsEnabled)
    {
        if (disposed) return;
        double now = interactionClock.Elapsed.TotalSeconds;
        double delta = Math.Clamp(now - lastInteractionTime, 0, .05);
        lastInteractionTime = now;
        if (animationsEnabled && HardwareCapabilityProbe.Current.HasHardwareGpu)
        {
            // Critically-damped optical spring: fluid mercury glide with zero overshoot.
            (glareAngle, glareAngleVel) = GlassDragPrefetchPolicy.StepCriticallyDampedSpring(
                glareAngle, glareAngleVel, glareTargetAngle, omega: 16.0, dt: delta, settleEpsilon: 0.02);
            (glareFactor, glareFactorVel) = GlassDragPrefetchPolicy.StepCriticallyDampedSpring(
                glareFactor, glareFactorVel, glareTargetFactor, omega: 14.0, dt: delta, settleEpsilon: 0.008);
        }
        else
        {
            glareAngle = glareTargetAngle; glareAngleVel = 0;
            glareFactor = glareTargetFactor; glareFactorVel = 0;
        }
        if (Math.Abs(Brush.GlareAngle - glareAngle) > .01) Brush.GlareAngle = glareAngle;
        if (Math.Abs(Brush.GlareFactor - glareFactor) > .005) Brush.GlareFactor = glareFactor;
    }

    internal void SynchronizeScale(double scale)
    {
        if (opticalScale != scale)
        {
            opticalScale = scale;
            double rangeScale = Math.Sqrt(scale);
            Brush.RefThickness = 22 * scale;
            Brush.RefFactor = Math.Sqrt(1 + (1.024 * 1.024 - 1) * scale * scale);
            Brush.RefDispersion = .18;
            // The shader's spatial falloff width is proportional to Range squared.
            Brush.GlareRange = 56 * rangeScale;
            Brush.RefFresnelRange = 42 * rangeScale;
        }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        if (window.SystemBackdrop is WinUIEx.TransparentTintBackdrop) window.SystemBackdrop = null;
    }
}
