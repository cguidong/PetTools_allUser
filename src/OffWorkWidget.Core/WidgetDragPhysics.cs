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
    public const double VelocitySmoothingRate = 42.0; // Matches ~0.503 alpha at 60Hz, uniform across 1-240Hz
    public const double MinVelocityDtSec = 0.002;

    public static (double VelX, double VelY) SmoothVelocity(
        double prevVelX, double prevVelY,
        int dxPx, int dyPx,
        double velScale, double elapsedSec)
    {
        double dt = Math.Max(MinVelocityDtSec, elapsedSec);
        double denom = Math.Max(0.01, velScale * dt);
        double instVx = Math.Clamp(dxPx / denom, -MaxAxisVelocityDipPerSec, MaxAxisVelocityDipPerSec);
        double instVy = Math.Clamp(dyPx / denom, -MaxAxisVelocityDipPerSec, MaxAxisVelocityDipPerSec);
        double alpha = 1.0 - Math.Exp(-Math.Min(0.1, dt) * VelocitySmoothingRate);
        double nextVx = prevVelX * (1.0 - alpha) + instVx * alpha;
        double nextVy = prevVelY * (1.0 - alpha) + instVy * alpha;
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

    public static (int X, int Y) SnapToEdgesWithHysteresis(
        int x, int y,
        int width, int height,
        int left, int top, int right, int bottom,
        int snapThresholdPx, double speedDipPerSec,
        ref int snappedEdgeX, ref int snappedEdgeY)
    {
        if (snapThresholdPx <= 0)
        {
            snappedEdgeX = 0; snappedEdgeY = 0;
            return (x, y);
        }
        int maxX = Math.Max(left, right - width);
        int maxY = Math.Max(top, bottom - height);
        // Release threshold must exceed snap threshold (true hysteresis) so the window cannot oscillate/ghost in the dead zone.
        int releasePx = Math.Max(snapThresholdPx + 4, (int)Math.Round(snapThresholdPx * 1.6));
        bool allowFreshSnap = speedDipPerSec <= 900.0;

        int sx = x;
        if (snappedEdgeX == -1)
        {
            if (x - left <= releasePx) sx = left;
            else snappedEdgeX = 0;
        }
        else if (snappedEdgeX == 1)
        {
            if (maxX - x <= releasePx) sx = maxX;
            else snappedEdgeX = 0;
        }
        else if (allowFreshSnap)
        {
            if (Math.Abs(x - left) <= snapThresholdPx) { sx = left; snappedEdgeX = -1; }
            else if (Math.Abs(x - maxX) <= snapThresholdPx) { sx = maxX; snappedEdgeX = 1; }
        }

        int sy = y;
        if (snappedEdgeY == -1)
        {
            if (y - top <= releasePx) sy = top;
            else snappedEdgeY = 0;
        }
        else if (snappedEdgeY == 1)
        {
            if (maxY - y <= releasePx) sy = maxY;
            else snappedEdgeY = 0;
        }
        else if (allowFreshSnap)
        {
            if (Math.Abs(y - top) <= snapThresholdPx) { sy = top; snappedEdgeY = -1; }
            else if (Math.Abs(y - maxY) <= snapThresholdPx) { sy = maxY; snappedEdgeY = 1; }
        }
        return (sx, sy);
    }
}
