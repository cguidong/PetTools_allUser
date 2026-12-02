#nullable enable
using System;
using System.IO;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace OffWorkWidget.WinUI;

// Safe software fallback presenter using WriteableBitmap + ImageBrush when hardware SwapChain
// composition is unavailable (e.g. headless/virtual driver restrictions).
internal sealed class WriteableBitmapGlassPresenter : IGlassPresenter
{
    readonly ImageBrush sourceBrush = new() { Stretch = Stretch.Fill };
    readonly MatrixTransform samplingTransform = new();
    Border? hostBorder;
    WriteableBitmap? bitmap, atlasBitmap;
    Stream? bitmapStream, atlasStream;
    byte[]? atlasRowPackBuffer, stationaryUploadBuffer;
    bool disposed;

    public bool IsHardwareSwapChain => false;
    public bool HasPublishedSurface => !disposed && sourceBrush.ImageSource != null;
    public bool CanStageOffUiThread => false;
    public bool IgnoresAlpha => false;
    public bool LastCommitPresentedStaged { get; private set; }

    public void Attach(FrameworkElement host)
    {
        if (host is Border b)
        {
            hostBorder = b;
            b.Background = sourceBrush;
        }
    }

    public void UpdateHostSize(double widthDip, double heightDip)
    {
        // Border dimensions are driven directly by DesktopGlassSource.SynchronizeGeometry.
    }

    public bool StageGpuSurface(Windows.Graphics.DirectX.Direct3D11.IDirect3DSurface gpuSurface, int srcX, int srcY,
        int copyWidth, int copyHeight, int minBackingWidth, int minBackingHeight, int passId = 0)
        => false;

    public bool StagePixels(byte[] bgraPixels, int sourceWidth, int sourceHeight,
        int srcX, int srcY, int copyWidth, int copyHeight, int minBackingWidth, int minBackingHeight, int passId = 0)
    {
        // WriteableBitmap can only be mutated on the UI thread inside Commit().
        return false;
    }

    public bool TryReadStagedRegion(int srcX, int srcY, int width, int height, ref byte[]? destination, int expectedPassId = 0)
        => false;

    public bool Commit(int offsetX, int offsetY, uint dpi, int viewWidth, int viewHeight,
        bool presentStagedFrame, bool visualDrag, byte[]? fallbackPixels = null,
        int fallbackSourceWidth = 0, int fallbackSourceHeight = 0, int expectedPassId = 0)
    {
        LastCommitPresentedStaged = false;
        if (disposed || fallbackPixels == null || fallbackSourceWidth <= 0 || fallbackSourceHeight <= 0 ||
            viewWidth <= 0 || viewHeight <= 0)
            return false;
        long requiredSourceBytes = (long)fallbackSourceWidth * fallbackSourceHeight * 4;
        if (requiredSourceBytes <= 0 || requiredSourceBytes > int.MaxValue || fallbackPixels.Length < requiredSourceBytes)
            return false;

        if (visualDrag)
        {
            if (atlasBitmap == null || atlasBitmap.PixelWidth < fallbackSourceWidth || atlasBitmap.PixelHeight < fallbackSourceHeight)
            {
                atlasStream?.Dispose();
                int allocW = Math.Max(fallbackSourceWidth, atlasBitmap?.PixelWidth ?? 0);
                int allocH = Math.Max(fallbackSourceHeight, atlasBitmap?.PixelHeight ?? 0);
                atlasBitmap = new WriteableBitmap(allocW, allocH);
                atlasStream = atlasBitmap.PixelBuffer.AsStream();
                presentStagedFrame = true;
            }
            atlasStream ??= atlasBitmap.PixelBuffer.AsStream();
            if (presentStagedFrame)
            {
                if (atlasBitmap.PixelWidth == fallbackSourceWidth && atlasBitmap.PixelHeight == fallbackSourceHeight)
                {
                    atlasStream.Position = 0;
                    atlasStream.Write(fallbackPixels, 0, (int)requiredSourceBytes);
                }
                else
                {
                    int srcStride = checked(fallbackSourceWidth * 4);
                    int dstStride = checked(atlasBitmap.PixelWidth * 4);
                    int totalBytes = checked(dstStride * fallbackSourceHeight);
                    if (atlasRowPackBuffer == null || atlasRowPackBuffer.Length < totalBytes)
                        atlasRowPackBuffer = new byte[totalBytes];
                    for (int row = 0; row < fallbackSourceHeight; row++)
                        Buffer.BlockCopy(fallbackPixels, row * srcStride, atlasRowPackBuffer, row * dstStride, srcStride);
                    atlasStream.Position = 0;
                    atlasStream.Write(atlasRowPackBuffer, 0, totalBytes);
                }
                atlasBitmap.Invalidate();
                LastCommitPresentedStaged = true;
            }
            sourceBrush.Stretch = Stretch.None;
            sourceBrush.AlignmentX = AlignmentX.Left;
            sourceBrush.AlignmentY = AlignmentY.Top;
            sourceBrush.Transform = samplingTransform;
            if (sourceBrush.ImageSource != atlasBitmap) sourceBrush.ImageSource = atlasBitmap;
            double pixelRatio = 96.0 / Math.Max(96u, dpi);
            samplingTransform.Matrix = new Matrix(pixelRatio, 0, 0, pixelRatio, -offsetX * pixelRatio, -offsetY * pixelRatio);
            return true;
        }
        else
        {
            if (offsetX < 0 || offsetY < 0 ||
                (long)offsetX + viewWidth > fallbackSourceWidth ||
                (long)offsetY + viewHeight > fallbackSourceHeight)
                return false;

            bool resized = bitmap == null || bitmap.PixelWidth != viewWidth || bitmap.PixelHeight != viewHeight;
            if (resized)
            {
                bitmapStream?.Dispose();
                bitmap = new WriteableBitmap(viewWidth, viewHeight);
                bitmapStream = bitmap.PixelBuffer.AsStream();
                presentStagedFrame = true;
            }
            if (presentStagedFrame)
            {
                bitmapStream ??= bitmap!.PixelBuffer.AsStream();
                int sourceStride = checked(fallbackSourceWidth * 4);
                int sourceOffset = checked((offsetY * fallbackSourceWidth + offsetX) * 4);
                bitmapStream.Position = 0;
                if (viewWidth == fallbackSourceWidth)
                    bitmapStream.Write(fallbackPixels, sourceOffset, checked(sourceStride * viewHeight));
                else
                {
                    int rowBytes = checked(viewWidth * 4);
                    int totalBytes = checked(rowBytes * viewHeight);
                    if (stationaryUploadBuffer == null || stationaryUploadBuffer.Length < totalBytes)
                        stationaryUploadBuffer = new byte[totalBytes];
                    for (int row = 0; row < viewHeight; row++)
                        Buffer.BlockCopy(fallbackPixels, sourceOffset + row * sourceStride, stationaryUploadBuffer, row * rowBytes, rowBytes);
                    bitmapStream.Write(stationaryUploadBuffer, 0, totalBytes);
                }
                bitmap!.Invalidate();
                LastCommitPresentedStaged = true;
            }
            sourceBrush.Transform = null;
            sourceBrush.Stretch = Stretch.Fill;
            if (sourceBrush.ImageSource != bitmap) sourceBrush.ImageSource = bitmap;
            return true;
        }
    }

    public void TrimBuffers()
    {
        atlasRowPackBuffer = null;
        stationaryUploadBuffer = null;
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        bitmapStream?.Dispose();
        atlasStream?.Dispose();
        bitmapStream = atlasStream = null;
        bitmap = atlasBitmap = null;
        atlasRowPackBuffer = stationaryUploadBuffer = null;
        sourceBrush.ImageSource = null;
        if (hostBorder != null && ReferenceEquals(hostBorder.Background, sourceBrush))
            hostBorder.Background = null;
        hostBorder = null;
    }
}
