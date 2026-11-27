#nullable enable
using System;

namespace OffWorkWidget.WinUI;

/// <summary>
/// Pure WinUI-free drag velocity &amp; monitor-bounds physics helper for the desktop widget.
/// Decouples EMA velocity smoothing and screen clamping from MainWindow pointer/Win32 plumbing.
/// </summary>
internal static class WidgetDragPhysics
{
    public const double MaxAxisVelocityDipPerSec = 1400.0;
    public const double VelocitySmoothingAlpha = 0.5;
    public const double MinVelocityDtSec = 0.004;

    public static (double VelX, double VelY) SmoothVelocity(
        double prevVelX, double prevVelY,
        int dxPx, int dyPx,
        double velScale, double elapsedSec)
    {
        double dt = Math.Max(MinVelocityDtSec, elapsedSec);
        double denom = Math.Max(0.01, velScale * dt);
        double instVx = Math.Clamp(dxPx / denom, -MaxAxisVelocityDipPerSec, MaxAxisVelocityDipPerSec);
        double instVy = Math.Clamp(dyPx / denom, -MaxAxisVelocityDipPerSec, MaxAxisVelocityDipPerSec);
        double nextVx = prevVelX * (1.0 - VelocitySmoothingAlpha) + instVx * VelocitySmoothingAlpha;
        double nextVy = prevVelY * (1.0 - VelocitySmoothingAlpha) + instVy * VelocitySmoothingAlpha;
        return (nextVx, nextVy);
    }

    public static (int X, int Y) ClampToBounds(
        int x, int y,
        int width, int height,
        int left, int top, int right, int bottom)
    {
        return (
            Math.Clamp(x, left, Math.Max(left, right - width)),
            Math.Clamp(y, top, Math.Max(top, bottom - height))
        );
    }

    public static (int X, int Y) SnapToEdges(
        int x, int y,
        int width, int height,
        int left, int top, int right, int bottom,
        int snapThresholdPx)
    {
        if (snapThresholdPx <= 0) return (x, y);
        int maxX = Math.Max(left, right - width);
        int maxY = Math.Max(top, bottom - height);
        int sx = x, sy = y;
        if (Math.Abs(x - left) <= snapThresholdPx) sx = left;
        else if (Math.Abs(x - maxX) <= snapThresholdPx) sx = maxX;
        if (Math.Abs(y - top) <= snapThresholdPx) sy = top;
        else if (Math.Abs(y - maxY) <= snapThresholdPx) sy = maxY;
        return (sx, sy);
    }
}
