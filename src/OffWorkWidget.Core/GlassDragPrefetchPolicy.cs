using System;

namespace OffWorkWidget;

// Pure, WinUI-free math for silky high-refresh glass dragging:
// adaptive atlas prefetch runway and critically-damped optical glare spring.
public static class GlassDragPrefetchPolicy
{
    public const int DefaultMovingMarginPx = 256;
    public const int DxgiWin10MovingMarginPx = 256;
    public const int GdiWin10MovingMarginPx = 144;
    public const int MinEdgeGuardPx = 72;
    public const int MaxEdgeGuardPx = 192;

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

    /// <summary>
    /// Computes continuous velocity-based prefetch lead (in physical pixels) along each axis
    /// so ultra-fast flings and sharp direction reversals immediately shift the next drag atlas
    /// ahead of the card without waiting for a 16px deadzone hysteresis flip.
    /// </summary>
    public static (int LeadX, int LeadY) ComputeVelocityLeadPx(
        double vxPxPerSec, double vyPxPerSec, int fallbackDirX, int fallbackDirY, int atlasMarginPx)
    {
        int maxLead = Math.Max(0, (int)Math.Round(atlasMarginPx * 0.65));
        if (maxLead == 0) return (0, 0);

        int leadX = double.IsFinite(vxPxPerSec) && Math.Abs(vxPxPerSec) >= 120.0
            ? Math.Clamp((int)Math.Round(vxPxPerSec * 0.08), -maxLead, maxLead)
            : Math.Sign(fallbackDirX) * (atlasMarginPx / 2);

        int leadY = double.IsFinite(vyPxPerSec) && Math.Abs(vyPxPerSec) >= 120.0
            ? Math.Clamp((int)Math.Round(vyPxPerSec * 0.08), -maxLead, maxLead)
            : Math.Sign(fallbackDirY) * (atlasMarginPx / 2);

        return (leadX, leadY);
    }

    /// <summary>
    /// Decides whether an existing screen-anchored drag atlas can keep its current origin instead
    /// of recentering. Uses the same velocity-scaled edgeGuard as the reuse check so fast flings
    /// never cancel their own early prefetch by reverting back to the old atlas bounds.
    /// </summary>
    public static bool CanKeepAnchoredDragAtlas(
        int x, int y, int width, int height,
        int atlasX, int atlasY, int atlasWidth, int atlasHeight,
        int screenLeft, int screenTop, int screenRight, int screenBottom,
        int edgeGuardPx)
    {
        if (width <= 0 || height <= 0 || atlasWidth < width || atlasHeight < height) return false;
        if (x < atlasX || y < atlasY || x + width > atlasX + atlasWidth || y + height > atlasY + atlasHeight)
            return false;
        return IsComfortablyInside(x, y, width, height, atlasX, atlasY, atlasWidth, atlasHeight,
            screenLeft, screenTop, screenRight, screenBottom, edgeGuardPx);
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
