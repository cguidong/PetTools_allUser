#nullable enable
using System;

namespace OffWorkWidget.WinUI;

/// <summary>
/// Pure, WinUI-free window hit-testing and screen-clamping geometry helpers.
/// </summary>
internal static class Win32WindowGeometry
{
    /// <summary>
    /// Returns true if local point (x, y) lies outside the rounded rectangle [0..width] x [0..height]
    /// with corner radius <paramref name="radius"/>.
    /// </summary>
    internal static bool IsOutsideRoundedRect(double x, double y, double width, double height, double radius)
    {
        if (width <= 0 || height <= 0) return true;
        if (x < 0 || x >= width || y < 0 || y >= height) return true;
        double clampedRadius = Math.Min(Math.Max(0, radius), Math.Min(width, height) * 0.5);
        double dx = x - Math.Clamp(x, clampedRadius, width - clampedRadius);
        double dy = y - Math.Clamp(y, clampedRadius, height - clampedRadius);
        return dx * dx + dy * dy > clampedRadius * clampedRadius;
    }

    /// <summary>
    /// Clamps window top-left position (posX, posY) so a window of size (winWidth, winHeight)
    /// stays inside the monitor work area.
    /// </summary>
    internal static (int X, int Y) ClampToWorkArea(
        int posX, int posY, int winWidth, int winHeight,
        int areaX, int areaY, int areaWidth, int areaHeight)
    {
        int maxX = Math.Max(areaX, areaX + areaWidth - winWidth);
        int maxY = Math.Max(areaY, areaY + areaHeight - winHeight);
        return (Math.Clamp(posX, areaX, maxX), Math.Clamp(posY, areaY, maxY));
    }

    /// <summary>
    /// Maps a virtual-desktop screen pixel (x, y) into decoded wallpaper coordinates (wallW, wallH)
    /// relative to the containing monitor bounds so heterogeneous multi-monitor setups (including
    /// negative coordinates to the left/above the primary monitor) sample smoothly without tiling seams.
    /// </summary>
    internal static (int SrcX, int SrcY) MapMonitorWallpaperPixel(
        int x, int y,
        int monLeft, int monTop, int monWidth, int monHeight,
        int wallWidth, int wallHeight)
    {
        if (wallWidth <= 0 || wallHeight <= 0) return (0, 0);
        if (monWidth > 0 && monHeight > 0)
        {
            int sx = (int)(((long)(x - monLeft) * 2 + 1) * wallWidth / (monWidth * 2L));
            int sy = (int)(((long)(y - monTop) * 2 + 1) * wallHeight / (monHeight * 2L));
            return (Math.Clamp(sx, 0, wallWidth - 1), Math.Clamp(sy, 0, wallHeight - 1));
        }
        return (((x % wallWidth) + wallWidth) % wallWidth, ((y % wallHeight) + wallHeight) % wallHeight);
    }
}
