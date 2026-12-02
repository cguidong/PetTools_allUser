#nullable enable
using System;

namespace OffWorkWidget.WinUI;

/// <summary>
/// Pure, Win32-free detector for the Windows 10 DWM <c>WDA_EXCLUDEFROMCAPTURE</c>
/// black-box cutout bug (where <c>SetWindowDisplayAffinity(hwnd, 0x11)</c> returns true
/// yet <c>IDXGIOutputDuplication</c> / <c>BitBlt</c> renders the excluded widget HWND
/// as a solid <c>RGB(0,0,0)</c> rectangle instead of omitting it).
/// </summary>
internal static class BlackBoxCutoutDetector
{
    internal const byte InteriorBlackChannelThreshold = 2;
    internal const byte OuterNonBlackChannelThreshold = 8;
    internal const double MinInteriorPureBlackRatio = 0.97;
    internal const double MinOuterNonBlackRatio = 0.12;

    /// <summary>
    /// Fast coarse scan of the widget card interior (inset from edges to exclude rounded corners).
    /// Returns true only when at least 97% of sampled interior pixels are pure black (RGB &lt;= 2),
    /// ensuring dark-mode themes (#1E1E1E / #202020) and dark videos never trigger outer-ring probes.
    /// </summary>
    internal static bool IsInteriorPureBlack(
        byte[] pixelsBgra,
        int bufferWidth,
        int bufferHeight,
        int cardOffsetX,
        int cardOffsetY,
        int cardWidth,
        int cardHeight,
        out double pureBlackRatio)
    {
        pureBlackRatio = 0;
        if (pixelsBgra == null || bufferWidth <= 0 || bufferHeight <= 0 || cardWidth <= 0 || cardHeight <= 0)
            return false;
        long requiredBytes = (long)bufferWidth * bufferHeight * 4;
        if (requiredBytes <= 0 || requiredBytes > pixelsBgra.Length)
            return false;

        int insetX = Math.Min(16, Math.Max(0, cardWidth / 6));
        int insetY = Math.Min(16, Math.Max(0, cardHeight / 6));
        int left = Math.Max(0, cardOffsetX + insetX);
        int top = Math.Max(0, cardOffsetY + insetY);
        int right = Math.Min(bufferWidth, cardOffsetX + cardWidth - insetX);
        int bottom = Math.Min(bufferHeight, cardOffsetY + cardHeight - insetY);
        if (right <= left || bottom <= top)
            return false;

        int stepX = Math.Max(1, (right - left) / 24);
        int stepY = Math.Max(1, (bottom - top) / 24);
        int sampled = 0;
        int pureBlack = 0;
        for (int y = top; y < bottom; y += stepY)
        {
            int rowStart = y * bufferWidth * 4;
            for (int x = left; x < right; x += stepX)
            {
                int idx = rowStart + x * 4;
                sampled++;
                if (pixelsBgra[idx] <= InteriorBlackChannelThreshold &&
                    pixelsBgra[idx + 1] <= InteriorBlackChannelThreshold &&
                    pixelsBgra[idx + 2] <= InteriorBlackChannelThreshold)
                {
                    pureBlack++;
                }
            }
        }
        if (sampled == 0) return false;
        pureBlackRatio = (double)pureBlack / sampled;
        return pureBlackRatio >= MinInteriorPureBlackRatio;
    }

    /// <summary>
    /// Samples a ring strictly outside the widget rectangle within a larger captured buffer
    /// (e.g. a drag atlas or expanded +8px probe) and returns the fraction of non-black pixels.
    /// Returns -1 when the buffer does not extend beyond the card rectangle on any side.
    /// </summary>
    internal static double MeasureOuterRingNonBlackRatio(
        byte[] pixelsBgra,
        int bufferWidth,
        int bufferHeight,
        int cardOffsetX,
        int cardOffsetY,
        int cardWidth,
        int cardHeight,
        int ringGapPx = 3)
    {
        if (pixelsBgra == null || bufferWidth <= 0 || bufferHeight <= 0 || cardWidth <= 0 || cardHeight <= 0)
            return -1;
        long requiredBytes = (long)bufferWidth * bufferHeight * 4;
        if (requiredBytes <= 0 || requiredBytes > pixelsBgra.Length)
            return -1;

        int sampled = 0;
        int nonBlack = 0;

        void SamplePoint(int px, int py)
        {
            if (px < 0 || px >= bufferWidth || py < 0 || py >= bufferHeight) return;
            int idx = (py * bufferWidth + px) * 4;
            sampled++;
            if (pixelsBgra[idx] > OuterNonBlackChannelThreshold ||
                pixelsBgra[idx + 1] > OuterNonBlackChannelThreshold ||
                pixelsBgra[idx + 2] > OuterNonBlackChannelThreshold)
            {
                nonBlack++;
            }
        }

        int stepX = Math.Max(1, cardWidth / 24);
        int stepY = Math.Max(1, cardHeight / 24);
        int topY = cardOffsetY - ringGapPx;
        int bottomY = cardOffsetY + cardHeight + ringGapPx;
        int leftX = cardOffsetX - ringGapPx;
        int rightX = cardOffsetX + cardWidth + ringGapPx;

        if (topY >= 0 && topY < bufferHeight)
        {
            for (int x = Math.Max(0, cardOffsetX); x < Math.Min(bufferWidth, cardOffsetX + cardWidth); x += stepX)
                SamplePoint(x, topY);
        }
        if (bottomY >= 0 && bottomY < bufferHeight)
        {
            for (int x = Math.Max(0, cardOffsetX); x < Math.Min(bufferWidth, cardOffsetX + cardWidth); x += stepX)
                SamplePoint(x, bottomY);
        }
        if (leftX >= 0 && leftX < bufferWidth)
        {
            for (int y = Math.Max(0, cardOffsetY); y < Math.Min(bufferHeight, cardOffsetY + cardHeight); y += stepY)
                SamplePoint(leftX, y);
        }
        if (rightX >= 0 && rightX < bufferWidth)
        {
            for (int y = Math.Max(0, cardOffsetY); y < Math.Min(bufferHeight, cardOffsetY + cardHeight); y += stepY)
                SamplePoint(rightX, y);
        }

        return sampled > 0 ? (double)nonBlack / sampled : -1;
    }

    /// <summary>
    /// Decides whether the captured scene exhibits a WDA_MONITOR black-box cutout
    /// (razor-sharp pure-black card interior surrounded by visible non-black desktop content).
    /// </summary>
    internal static bool IsBlackBoxCutout(double interiorPureBlackRatio, double outerNonBlackRatio) =>
        interiorPureBlackRatio >= MinInteriorPureBlackRatio &&
        outerNonBlackRatio >= MinOuterNonBlackRatio;
}
