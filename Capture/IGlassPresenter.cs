using System;
using Microsoft.UI.Xaml;

namespace OffWorkWidget.WinUI;

// Abstracts the backdrop pixel presentation surface rendered directly behind LiquidGlassBrush.
// Hardware SwapChain presenter uploads pixels on the worker thread via D3D11 UpdateSubresource
// and only flips + sets CompositionSurfaceBrush.TransformMatrix on the UI thread (~0.05ms).
internal interface IGlassPresenter : IDisposable
{
    bool IsHardwareSwapChain { get; }
    bool HasPublishedSurface { get; }
    bool CanStageOffUiThread { get; }

    void Attach(FrameworkElement host);
    void UpdateHostSize(double widthDip, double heightDip);

    // Uploads a sub-rectangle of premultiplied BGRA8 pixels into the presenter's backing surface.
    // When CanStageOffUiThread is true, safe to invoke from the capture worker thread.
    bool StagePixels(byte[] bgraPixels, int sourceWidth, int sourceHeight,
        int srcX, int srcY, int copyWidth, int copyHeight, int minBackingWidth, int minBackingHeight);

    // Publishes staged pixels (if presentStagedFrame) and updates the screen-anchored sampling transform.
    // Must be called on the UI thread so SwapChain.Present and CompositionSurfaceBrush.TransformMatrix commit together.
    bool Commit(int offsetX, int offsetY, uint dpi, int viewWidth, int viewHeight,
        bool presentStagedFrame, bool visualDrag, byte[]? fallbackPixels = null,
        int fallbackSourceWidth = 0, int fallbackSourceHeight = 0);

    // Releases oversized backing buffers when paused or hidden.
    void TrimBuffers();
}
