using System;
using Microsoft.UI.Xaml;
using Windows.Graphics.DirectX.Direct3D11;

namespace OffWorkWidget.WinUI;

// Abstracts the backdrop pixel presentation surface rendered directly behind LiquidGlassBrush.
// Hardware CompositionDrawingSurface presenter supports BOTH:
// 1. Pure VRAM-to-VRAM CopySubresourceRegion from shared-device WGC GPU surfaces (0 CPU readback!)
// 2. Worker-thread D3D11 UpdateSubresource for multi-window / transparent / wallpaper frames
// UI thread only performs a ~0.07ms VRAM CopySubresourceRegion + atomic TransformMatrix update.
internal interface IGlassPresenter : IDisposable
{
    bool IsHardwareSwapChain { get; }
    bool HasPublishedSurface { get; }
    bool CanStageOffUiThread { get; }
    bool IgnoresAlpha { get; }
    bool LastCommitPresentedStaged { get; }

    void Attach(FrameworkElement host);
    void UpdateHostSize(double widthDip, double heightDip);

    // Pure GPU VRAM-to-VRAM staging directly from a WGC IDirect3DSurface (zero CPU readback).
    bool StageGpuSurface(IDirect3DSurface gpuSurface, int srcX, int srcY,
        int copyWidth, int copyHeight, int minBackingWidth, int minBackingHeight, int passId = 0);

    // Uploads a sub-rectangle of premultiplied BGRA8 pixels into the presenter's backing surface.
    // When CanStageOffUiThread is true, safe to invoke from the capture worker thread.
    bool StagePixels(byte[] bgraPixels, int sourceWidth, int sourceHeight,
        int srcX, int srcY, int copyWidth, int copyHeight, int minBackingWidth, int minBackingHeight, int passId = 0);

    // Reads back ONLY the small card region from staged VRAM texture for 200ms adaptive-ink luminance.
    bool TryReadStagedRegion(int srcX, int srcY, int width, int height, ref byte[]? destination, int expectedPassId = 0);

    // Publishes staged pixels (if presentStagedFrame) and updates the screen-anchored sampling transform.
    // Must be called on the UI thread so BeginDraw/EndDraw and CompositionSurfaceBrush.TransformMatrix commit together.
    bool Commit(int offsetX, int offsetY, uint dpi, int viewWidth, int viewHeight,
        bool presentStagedFrame, bool visualDrag, byte[]? fallbackPixels = null,
        int fallbackSourceWidth = 0, int fallbackSourceHeight = 0, int expectedPassId = 0);

    // Releases oversized backing buffers when paused or hidden.
    void TrimBuffers();
}
