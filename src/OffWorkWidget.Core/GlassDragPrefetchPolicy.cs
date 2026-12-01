using System;

namespace OffWorkWidget;

// Pure, WinUI-free math for silky high-refresh glass dragging:
// adaptive atlas prefetch runway and critically-damped optical glare spring.
public static class GlassDragPrefetchPolicy
{
    public const int DefaultMovingMarginPx = 224;
    public const int DxgiWin10MovingMarginPx = 256;
    public const int GdiWin10MovingMarginPx = 144;
    public const int MinEdgeGuardPx = 72;
    public const int MaxEdgeGuardPx = 168;

    public static int ComputeMovingMarginPx(bool dxgiWin10, bool gdiWin10Fallback) =>
        gdiWin10Fallback ? GdiWin10MovingMarginPx : (dxgiWin10 ? DxgiWin10MovingMarginPx : DefaultMovingMarginPx);

    // Scales the prefetch trigger distance with drag speed (~75ms look-ahead) so fast flings
    // start capturing the next atlas well before the card reaches the current texture edge.
    public static int ComputeEdgeGuardPx(double dragSpeedPxPerSec, int atlasMarginPx)
    {
        int maxGuard = Math.Max(MinEdgeGuardPx, Math.Min(MaxEdgeGuardPx, atlasMarginPx - 32));
        if (!double.IsFinite(dragSpeedPxPerSec) || dragSpeedPxPerSec <= 0) return MinEdgeGuardPx;
        int lookAhead = (int)Math.Round(dragSpeedPxPerSec * 0.075);
        return Math.Clamp(lookAhead, MinEdgeGuardPx, maxGuard);
    }

    public static bool IsComfortablyInside(
        int x, int y, int width, int height,
        int atlasX, int atlasY, int atlasWidth, int atlasHeight,
        int screenLeft, int screenTop, int screenRight, int screenBottom,
        int guardPx)
    {
        int guard = Math.Max(0, guardPx);
        return (x >= atlasX + guard || atlasX <= screenLeft) &&
               (y >= atlasY + guard || atlasY <= screenTop) &&
               (x + width <= atlasX + atlasWidth - guard || atlasX + atlasWidth >= screenRight) &&
               (y + height <= atlasY + atlasHeight - guard || atlasY + atlasHeight >= screenBottom);
    }

    // Exact analytical critically-damped spring integration (zero overshoot, frame-rate independent).
    public static (double Value, double Velocity) StepCriticallyDampedSpring(
        double value, double velocity, double target, double omega, double dt, double settleEpsilon = 0.01)
    {
        if (!double.IsFinite(dt) || dt <= 0 || !double.IsFinite(omega) || omega <= 0)
            return (value, velocity);

        double clampedDt = Math.Min(dt, 0.05);
        double offset = value - target;
        double exp = Math.Exp(-omega * clampedDt);
        double c1 = offset;
        double c2 = velocity + omega * offset;
        double nextValue = target + (c1 + c2 * clampedDt) * exp;
        double nextVelocity = (c2 - omega * (c1 + c2 * clampedDt)) * exp;

        if (Math.Abs(nextValue - target) <= settleEpsilon && Math.Abs(nextVelocity) <= settleEpsilon * omega)
            return (target, 0.0);

        return (nextValue, nextVelocity);
    }
}
