using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace OffWorkWidget.WinUI;

internal static partial class WindowBackdropCapture
{
    internal static bool TryGetCaptureOrigin(IntPtr window, int width, int height, out int x, out int y)
    {
        bool matched = TryGetCompositorBounds(window, width, height, out Rect bounds);
        x = bounds.Left; y = bounds.Top;
        return matched;
    }

    internal static bool TryGetCompositorBounds(IntPtr window, int width, int height, out Rect bounds)
    {
        if (GetWindowVisualBounds(window, out bounds) && bounds.Right - bounds.Left == width && bounds.Bottom - bounds.Top == height)
            return true;
        return GetWindowRect(window, out bounds) && bounds.Right - bounds.Left == width && bounds.Bottom - bounds.Top == height;
    }

    private static unsafe void CompositeOpaque(byte[] output, int outputWidth, Rect target, byte[] source, int sourceWidth, Rect sourceBounds, Rect hit)
    {
        int copyW = hit.Right - hit.Left;
        int copyH = hit.Bottom - hit.Top;
        if (copyW <= 0 || copyH <= 0 || sourceWidth <= 0 || outputWidth <= 0) return;

        int srcX0 = hit.Left - sourceBounds.Left;
        int srcY0 = hit.Top - sourceBounds.Top;
        int dstX0 = hit.Left - target.Left;
        int dstY0 = hit.Top - target.Top;
        if (srcX0 < 0 || srcY0 < 0 || dstX0 < 0 || dstY0 < 0 ||
            (long)srcX0 + copyW > sourceWidth || (long)dstX0 + copyW > outputWidth) return;
        long maxSrcEnd = ((long)(srcY0 + copyH - 1) * sourceWidth + srcX0 + copyW) * 4;
        long maxDstEnd = ((long)(dstY0 + copyH - 1) * outputWidth + dstX0 + copyW) * 4;
        if (maxSrcEnd > source.Length || maxDstEnd > output.Length) return;

        fixed (byte* srcBase = source)
        fixed (byte* dstBase = output)
        {
            for (int row = 0; row < copyH; row++)
            {
                uint* src32 = (uint*)(srcBase + (((long)(srcY0 + row) * sourceWidth + srcX0) * 4));
                uint* dst32 = (uint*)(dstBase + (((long)(dstY0 + row) * outputWidth + dstX0) * 4));
                int x = 0;
                // 64-bit fast path: 2 pixels/op when destination alpha is 0 (95%+ of fresh cleared buffer pixels)
                for (; x + 1 < copyW; x += 2)
                {
                    ulong dstPair = *(ulong*)(dst32 + x);
                    if ((dstPair & 0xFF000000_FF000000UL) == 0)
                    {
                        *(ulong*)(dst32 + x) = (*(ulong*)(src32 + x)) | 0xFF000000_FF000000UL;
                        continue;
                    }
                    BlendOpaquePixel(dst32 + x, src32[x]);
                    BlendOpaquePixel(dst32 + x + 1, src32[x + 1]);
                }
                if (x < copyW)
                    BlendOpaquePixel(dst32 + x, src32[x]);
            }
        }
    }

    private static unsafe void BlendOpaquePixel(uint* dstPixel, uint srcPixel)
    {
        uint d = *dstPixel;
        uint da = d >> 24;
        if (da == 0)
        {
            *dstPixel = srcPixel | 0xFF000000u;
            return;
        }
        if (da == 255) return;
        uint remaining = 255u - da;
        byte* dp = (byte*)dstPixel;
        uint sb = srcPixel & 0xFFu;
        uint sg = (srcPixel >> 8) & 0xFFu;
        uint sr = (srcPixel >> 16) & 0xFFu;
        uint b = dp[0] + ((sb * remaining + 127u) / 255u);
        uint g = dp[1] + ((sg * remaining + 127u) / 255u);
        uint r = dp[2] + ((sr * remaining + 127u) / 255u);
        dp[0] = b > 255u ? (byte)255 : (byte)b;
        dp[1] = g > 255u ? (byte)255 : (byte)g;
        dp[2] = r > 255u ? (byte)255 : (byte)r;
        dp[3] = 255;
    }

    private static unsafe void CompositeTransparent(byte[] output, int outputWidth, Rect target, byte[] source, int sourceWidth, Rect sourceBounds, Rect hit)
    {
        int copyW = hit.Right - hit.Left;
        int copyH = hit.Bottom - hit.Top;
        if (copyW <= 0 || copyH <= 0 || sourceWidth <= 0 || outputWidth <= 0) return;

        int srcX0 = hit.Left - sourceBounds.Left;
        int srcY0 = hit.Top - sourceBounds.Top;
        int dstX0 = hit.Left - target.Left;
        int dstY0 = hit.Top - target.Top;
        if (srcX0 < 0 || srcY0 < 0 || dstX0 < 0 || dstY0 < 0 ||
            (long)srcX0 + copyW > sourceWidth || (long)dstX0 + copyW > outputWidth) return;
        long maxSrcEnd = ((long)(srcY0 + copyH - 1) * sourceWidth + srcX0 + copyW) * 4;
        long maxDstEnd = ((long)(dstY0 + copyH - 1) * outputWidth + dstX0 + copyW) * 4;
        if (maxSrcEnd > source.Length || maxDstEnd > output.Length) return;

        fixed (byte* srcBase = source)
        fixed (byte* dstBase = output)
        {
            for (int row = 0; row < copyH; row++)
            {
                uint* src32 = (uint*)(srcBase + (((long)(srcY0 + row) * sourceWidth + srcX0) * 4));
                uint* dst32 = (uint*)(dstBase + (((long)(dstY0 + row) * outputWidth + dstX0) * 4));
                for (int x = 0; x < copyW; x++)
                {
                    uint s = src32[x];
                    uint sa = s >> 24;
                    if (sa == 0) continue;
                    uint d = dst32[x];
                    uint da = d >> 24;
                    if (da == 255) continue;
                    if (da == 0)
                    {
                        dst32[x] = s;
                        continue;
                    }
                    uint remaining = 255u - da;
                    byte* dp = (byte*)(dst32 + x);
                    uint b = dp[0] + (((s & 0xFFu) * remaining + 127u) / 255u);
                    uint g = dp[1] + ((((s >> 8) & 0xFFu) * remaining + 127u) / 255u);
                    uint r = dp[2] + ((((s >> 16) & 0xFFu) * remaining + 127u) / 255u);
                    uint a = da + ((sa * remaining + 127u) / 255u);
                    dp[0] = b > 255u ? (byte)255 : (byte)b;
                    dp[1] = g > 255u ? (byte)255 : (byte)g;
                    dp[2] = r > 255u ? (byte)255 : (byte)r;
                    dp[3] = a > 255u ? (byte)255 : (byte)a;
                }
            }
        }
    }

    private static List<Rect> RemoveOpaqueCoverage(byte[] pixels, int width, Rect target, List<Rect> uncovered)
    {
        var result = new List<Rect>();
        foreach (Rect piece in uncovered)
        {
            var strips = new List<Rect>();
            var previous = new Dictionary<(int, int), int>();
            var current = new Dictionary<(int, int), int>();
            bool complex = false;
            for (int y = piece.Top; y < piece.Bottom && !complex; y++)
            {
                current.Clear();
                int x = piece.Left;
                while (x < piece.Right)
                {
                    while (x < piece.Right && pixels[((y - target.Top) * width + x - target.Left) * 4 + 3] == 255) x++;
                    int left = x;
                    while (x < piece.Right && pixels[((y - target.Top) * width + x - target.Left) * 4 + 3] != 255) x++;
                    if (left == x) continue;
                    var key = (left, x);
                    if (previous.TryGetValue(key, out int index))
                    {
                        Rect strip = strips[index]; strip.Bottom = y + 1; strips[index] = strip;
                        current[key] = index;
                    }
                    else
                    {
                        current[key] = strips.Count;
                        strips.Add(new Rect(left, y, x, y + 1));
                        // Unusual alpha masks must not create unbounded region bookkeeping.
                        if (strips.Count > 512) { complex = true; break; }
                    }
                }
                (previous, current) = (current, previous);
            }
            if (complex) result.Add(piece);
            else result.AddRange(strips);
        }
        return result;
    }

    private static void CopyOpaqueRow(byte[] source, byte[] output, int offset, int count, bool blend)
        => CopyOpaqueRow(source, output, offset, offset, count, blend);

    private static void CopyOpaqueRow(byte[] source, byte[] output, int srcOffset, int dstOffset, int count, bool blend)
    {
        if (!blend)
        {
            Buffer.BlockCopy(source, srcOffset, output, dstOffset, count);
            for (int i = dstOffset + 3; i < dstOffset + count; i += 4) output[i] = 255;
            return;
        }
        for (int i = 0; i < count; i += 4)
            WriteOpaque(output, dstOffset + i, source[srcOffset + i], source[srcOffset + i + 1], source[srcOffset + i + 2], true);
    }

    private static void FillOpaqueRect(byte[] output, int outputWidth, Rect target, Rect rect, byte blue, byte green, byte red, bool blend)
    {
        int left = Math.Max(rect.Left, target.Left);
        int right = Math.Min(rect.Right, target.Right);
        int top = Math.Max(rect.Top, target.Top);
        int bottom = Math.Min(rect.Bottom, target.Bottom);
        if (right <= left || bottom <= top) return;
        for (int y = top; y < bottom; y++)
        {
            int rowStart = ((y - target.Top) * outputWidth + left - target.Left) * 4;
            int rowEnd = rowStart + (right - left) * 4;
            if (rowStart < 0 || rowEnd > output.Length) continue;
            for (int i = rowStart; i < rowEnd; i += 4)
                WriteOpaque(output, i, blue, green, red, blend);
        }
    }

    private static void WriteOpaque(byte[] output, int offset, byte blue, byte green, byte red, bool blend)
    {
        int remaining = blend ? 255 - output[offset + 3] : 255;
        if (remaining == 255) { output[offset] = blue; output[offset + 1] = green; output[offset + 2] = red; }
        else if (remaining != 0)
        {
            output[offset] = (byte)Math.Min(255, output[offset] + (blue * remaining + 127) / 255);
            output[offset + 1] = (byte)Math.Min(255, output[offset + 1] + (green * remaining + 127) / 255);
            output[offset + 2] = (byte)Math.Min(255, output[offset + 2] + (red * remaining + 127) / 255);
        }
        output[offset + 3] = 255;
    }

    private static Frame Failed(string message, int width, int height, int count) =>
        new Frame { Width = width, Height = height, CapturedWindows = count, Error = message };

    internal static bool IsDesktopWindow(IntPtr hWnd)
    {
        var sb = new StringBuilder(64);
        if (GetClassName(hWnd, sb, sb.Capacity) > 0)
        {
            string name = sb.ToString();
            if (name == "Progman" || name == "WorkerW")
                return true;
        }
        return false;
    }

    internal static bool IsDesktopShellHost(IntPtr hWnd) =>
        FindWindowEx(hWnd, IntPtr.Zero, "SHELLDLL_DefView", null) != IntPtr.Zero;

    internal static bool IsTrayOverflowWindow(IntPtr window)
    {
        var name = new StringBuilder(64);
        return GetClassName(window, name, name.Capacity) > 0 &&
            name.ToString() == "TopLevelWindowForOverflowXamlIsland";
    }

    private static void GetTrayContentCoverage(byte[] pixels, Rect bounds, List<Rect> coverage)
    {
        int width = bounds.Right - bounds.Left, height = bounds.Bottom - bounds.Top;
        if (width <= 0 || height <= 0 || pixels.Length != (long)width * height * 4)
        { coverage.Add(bounds); return; }
        var rows = new List<Rect>();
        int nonBlack = 0, firstRow = -1, lastRow = -1, minX = width, maxX = 0;
        for (int y = 0; y < height; y++)
        {
            int left = width, right = -1;
            for (int x = 0; x < width; x++)
            {
                int index = (y * width + x) * 4;
                if (pixels[index] == 0 && pixels[index + 1] == 0 && pixels[index + 2] == 0) continue;
                if (left == width) left = x;
                right = x; nonBlack++;
            }
            if (right < left) continue;
            if (firstRow < 0) firstRow = y;
            lastRow = y; minX = Math.Min(minX, left); maxX = Math.Max(maxX, right + 1);
            rows.Add(new Rect(bounds.Left + left, bounds.Top + y, bounds.Left + right + 1, bounds.Top + y + 1));
        }
        int contentWidth = maxX - minX, contentHeight = lastRow - firstRow + 1;
        // Restrict this correction to a continuous, mostly painted tray panel.
        // Sparse icons, all-black/high-contrast captures and ordinary windows
        // must never have their legitimate black pixels treated as transparent.
        if (firstRow < 0 || rows.Count != contentHeight || contentWidth < width / 2 ||
            contentHeight < height / 2 || nonBlack < (long)contentWidth * contentHeight * .65)
        { coverage.Add(bounds); return; }
        foreach (Rect row in rows)
            if (row.Right - row.Left < contentWidth / 2)
            { coverage.Add(bounds); return; }
        foreach (Rect row in rows)
        {
            if (coverage.Count > 0)
            {
                Rect previous = coverage[coverage.Count - 1];
                if (previous.Left == row.Left && previous.Right == row.Right && previous.Bottom == row.Top)
                { previous.Bottom = row.Bottom; coverage[coverage.Count - 1] = previous; continue; }
            }
            coverage.Add(row);
        }
    }

    internal static bool GetWindowVisualBounds(IntPtr window, out Rect bounds)
    {
        if (DwmGetWindowAttribute(window, 9 /* DWMWA_EXTENDED_FRAME_BOUNDS */, out bounds, Marshal.SizeOf<Rect>()) == 0)
        {
            if (bounds.Right > bounds.Left && bounds.Bottom > bounds.Top)
                return true;
        }
        return GetWindowRect(window, out bounds);
    }

    private static bool IsCloaked(IntPtr window)
    {
        return DwmGetWindowAttribute(window, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0;
    }

    internal static bool Intersect(Rect left, Rect right, out Rect result)
    {
        result = new Rect(Math.Max(left.Left, right.Left), Math.Max(left.Top, right.Top),
            Math.Min(left.Right, right.Right), Math.Min(left.Bottom, right.Bottom));
        return result.Right > result.Left && result.Bottom > result.Top;
    }

    internal static void Subtract(Rect source, Rect cover, List<Rect> destination)
    {
        if (!Intersect(source, cover, out Rect hit)) { destination.Add(source); return; }
        if (source.Top < hit.Top) destination.Add(new Rect(source.Left, source.Top, source.Right, hit.Top));
        if (hit.Bottom < source.Bottom) destination.Add(new Rect(source.Left, hit.Bottom, source.Right, source.Bottom));
        if (source.Left < hit.Left) destination.Add(new Rect(source.Left, hit.Top, hit.Left, hit.Bottom));
        if (hit.Right < source.Right) destination.Add(new Rect(hit.Right, hit.Top, source.Right, hit.Bottom));
    }
}
