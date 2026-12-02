using OffWorkWidget.WinUI;
using Xunit;

namespace OffWorkWidget.Tests;

public sealed class BlackBoxCutoutDetectorTests
{
    static byte[] CreateFilledBuffer(int w, int h, byte r, byte g, byte b, byte a = 255)
    {
        var buf = new byte[w * h * 4];
        for (int i = 0; i < buf.Length; i += 4)
        {
            buf[i] = b;
            buf[i + 1] = g;
            buf[i + 2] = r;
            buf[i + 3] = a;
        }
        return buf;
    }

    static void FillRect(byte[] buf, int strideW, int rx, int ry, int rw, int rh, byte r, byte g, byte b)
    {
        for (int y = ry; y < ry + rh; y++)
        {
            for (int x = rx; x < rx + rw; x++)
            {
                int i = (y * strideW + x) * 4;
                buf[i] = b;
                buf[i + 1] = g;
                buf[i + 2] = r;
                buf[i + 3] = 255;
            }
        }
    }

    [Fact]
    public void Detects_SolidBlackCutout_Over_WhiteIdeWindow()
    {
        // Simulates exact Win10 WDA_MONITOR bug: white IDE background (#F4F4F4) with pure black widget cutout
        int bufW = 360, bufH = 220;
        var buf = CreateFilledBuffer(bufW, bufH, 244, 244, 244);
        FillRect(buf, bufW, 20, 20, 320, 180, 0, 0, 0);

        bool interiorBlack = BlackBoxCutoutDetector.IsInteriorPureBlack(buf, bufW, bufH, 20, 20, 320, 180, out double blackRatio);
        double outerNonBlack = BlackBoxCutoutDetector.MeasureOuterRingNonBlackRatio(buf, bufW, bufH, 20, 20, 320, 180);

        Assert.True(interiorBlack);
        Assert.Equal(1.0, blackRatio);
        Assert.Equal(1.0, outerNonBlack);
        Assert.True(BlackBoxCutoutDetector.IsBlackBoxCutout(blackRatio, outerNonBlack));
    }

    [Fact]
    public void DoesNotFalsePositive_On_DarkModeIdeOrDarkWallpaper()
    {
        // VS Code / Windows Dark Mode (#1E1E1E = 30,30,30)
        int bufW = 360, bufH = 220;
        var buf = CreateFilledBuffer(bufW, bufH, 30, 30, 30);

        bool interiorBlack = BlackBoxCutoutDetector.IsInteriorPureBlack(buf, bufW, bufH, 20, 20, 320, 180, out double blackRatio);

        Assert.False(interiorBlack);
        Assert.Equal(0.0, blackRatio);
    }

    [Fact]
    public void DoesNotFalsePositive_On_PureBlackFullScreenWallpaper()
    {
        // Legitimate pure-black (#000000) desktop wallpaper: both interior AND outer ring are pure black
        int bufW = 360, bufH = 220;
        var buf = CreateFilledBuffer(bufW, bufH, 0, 0, 0);

        bool interiorBlack = BlackBoxCutoutDetector.IsInteriorPureBlack(buf, bufW, bufH, 20, 20, 320, 180, out double blackRatio);
        double outerNonBlack = BlackBoxCutoutDetector.MeasureOuterRingNonBlackRatio(buf, bufW, bufH, 20, 20, 320, 180);

        Assert.True(interiorBlack);
        Assert.Equal(0.0, outerNonBlack);
        Assert.False(BlackBoxCutoutDetector.IsBlackBoxCutout(blackRatio, outerNonBlack));
    }

    [Fact]
    public void OuterRingReturnsNegativeOne_WhenBufferHasNoMargin()
    {
        var buf = CreateFilledBuffer(320, 180, 0, 0, 0);

        double outer = BlackBoxCutoutDetector.MeasureOuterRingNonBlackRatio(buf, 320, 180, 0, 0, 320, 180);

        Assert.Equal(-1, outer);
        Assert.False(BlackBoxCutoutDetector.IsBlackBoxCutout(1.0, outer));
    }

    [Fact]
    public void Detects_Cutout_EvenWhenCardTouchesTopLeftMonitorEdge()
    {
        // Card pinned at (0,0), outer ring only available on right and bottom edges
        int bufW = 340, bufH = 200;
        var buf = CreateFilledBuffer(bufW, bufH, 220, 225, 235);
        FillRect(buf, bufW, 0, 0, 320, 180, 0, 0, 0);

        bool interiorBlack = BlackBoxCutoutDetector.IsInteriorPureBlack(buf, bufW, bufH, 0, 0, 320, 180, out double blackRatio);
        double outerNonBlack = BlackBoxCutoutDetector.MeasureOuterRingNonBlackRatio(buf, bufW, bufH, 0, 0, 320, 180);

        Assert.True(interiorBlack);
        Assert.Equal(1.0, outerNonBlack);
        Assert.True(BlackBoxCutoutDetector.IsBlackBoxCutout(blackRatio, outerNonBlack));
    }
}
