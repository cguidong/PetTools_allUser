#nullable enable
using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace OffWorkWidget.WinUI;

// Zero-WriteableBitmap native Windows App SDK CompositionDrawingSurface + D3D11 GPU-copy presenter.
// 1. Capture worker uploads premultiplied BGRA8 pixels into a private D3D11 texture via UpdateSubresource (OFF UI thread).
// 2. UI thread executes a pure VRAM-to-VRAM CopySubresourceRegion inside BeginDraw/EndDraw (~0.08ms) and updates
//    CompositionSurfaceBrush.TransformMatrix atomically in the same DWM frame.
// 3. Because CompositionDrawingSurface is DWM's native surface primitive (unlike an external DXGI SwapChain),
//    LiquidGlassBrush's CompositionBackdropBrush samples it at exact 1:1 native pixel sharpness with full refraction.
internal sealed unsafe partial class CompositionSwapChainPresenter : IGlassPresenter
{
    readonly object gpuGate = new();
    FrameworkElement? hostElement;
    Compositor? compositor;
    CompositionGraphicsDevice? graphicsDevice;
    CompositionDrawingSurface? drawingSurface;
    SpriteVisual? spriteVisual;
    CompositionSurfaceBrush? surfaceBrush;

    IntPtr d3dDevice;
    IntPtr d3dContext;
    IntPtr stagedTexture;
    IntPtr metricsStagingTexture;
    IntPtr surfaceInterop;
    int sharedDeviceGen = -1;
    int stagedTexW;
    int stagedTexH;
    int metricsStagingW;
    int metricsStagingH;
    int stagedCopyW;
    int stagedCopyH;
    int surfaceW;
    int surfaceH;
    bool hasStagedFrame;
    bool hasPresentedFrame;
    int stagedPassId;
    int latestAcceptedPassId;
    int consecutiveBeginDrawFailures;
    int recoveryFailureCount;
    long nextRecoveryAllowedAt;
    bool presentDirtyParity;
    volatile bool deviceLost;
    volatile bool disposed;
    float lastHostW = -1f, lastHostH = -1f;
    Matrix3x2 lastTransform;
    bool hasLastTransform;

    public bool IsHardwareSwapChain => !disposed && !deviceLost && d3dDevice != IntPtr.Zero && drawingSurface != null;
    public bool HasPublishedSurface => hasPresentedFrame && !disposed && !deviceLost;
    public bool CanStageOffUiThread => !disposed && !deviceLost && d3dDevice != IntPtr.Zero;
    internal bool IsPermanentlyFailed => disposed || (deviceLost && recoveryFailureCount >= 8);
    internal event Action? DeviceLostDetected;

    internal void MarkDeviceLostForDisplayReset()
    {
        if (disposed) return;
        lock (gpuGate)
        {
            deviceLost = true;
            hasStagedFrame = false;
            hasPresentedFrame = false;
            recoveryFailureCount = 0;
            nextRecoveryAllowedAt = 0;
        }
    }

    private CompositionSwapChainPresenter() { }

    internal static CompositionSwapChainPresenter? TryCreate(FrameworkElement host)
    {
        var presenter = new CompositionSwapChainPresenter();
        try
        {
            presenter.Attach(host);
            return presenter;
        }
        catch (Exception ex)
        {
            presenter.Dispose();
            try { App.RecordEvent("glass-surface-init-fallback " + ex.GetType().Name + ": " + ex.Message); } catch { }
            return null;
        }
    }

    public void Attach(FrameworkElement host)
    {
        hostElement = host;
        var hostVisual = ElementCompositionPreview.GetElementVisual(host);
        compositor = hostVisual.Compositor;

        lock (gpuGate)
        {
            CreateDevicesLocked();
        }
        CreateCompositionSurfaceOnUiThread(64, 64);
        UpdateHostSize(host.Width, host.Height);
    }

    public void UpdateHostSize(double widthDip, double heightDip)
    {
        if (disposed) return;
        float w = double.IsFinite(widthDip) && widthDip > 0 ? (float)widthDip : 0f;
        float h = double.IsFinite(heightDip) && heightDip > 0 ? (float)heightDip : 0f;
        if (w <= 0f || h <= 0f) return;
        if (MathF.Abs(w - lastHostW) > 0.01f || MathF.Abs(h - lastHostH) > 0.01f)
        {
            lastHostW = w;
            lastHostH = h;
            if (spriteVisual != null) spriteVisual.Size = new Vector2(w, h);
        }
    }

    public bool StageGpuSurface(IDirect3DSurface gpuSurface, int srcX, int srcY,
        int copyWidth, int copyHeight, int minBackingWidth, int minBackingHeight, int passId = 0)
    {
        if (disposed || deviceLost || gpuSurface == null || copyWidth <= 0 || copyHeight <= 0 || srcX < 0 || srcY < 0)
            return false;

        IntPtr srcTex = IntPtr.Zero;
        try
        {
            var access = gpuSurface.As<IDirect3DDxgiInterfaceAccess>();
            try
            {
                Guid texIid = IidId3d11Texture2D;
                if (access.GetInterface(ref texIid, out srcTex) < 0 || srcTex == IntPtr.Zero)
                    return false;
            }
            finally { if (Marshal.IsComObject(access)) Marshal.ReleaseComObject(access); }

            lock (gpuGate)
            {
                if (disposed || deviceLost || d3dDevice == IntPtr.Zero || d3dContext == IntPtr.Zero) return false;
                if (passId > 0 && passId < latestAcceptedPassId) return false;
                if (sharedDeviceGen >= 0 && sharedDeviceGen != CompositorWindowCapture.SharedDeviceGeneration)
                {
                    deviceLost = true;
                    return false;
                }

                // Strictly verify same ID3D11Device before same-device CopySubresourceRegion.
                IntPtr srcDev = IntPtr.Zero;
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, void>)Slot(srcTex, DeviceChildGetDeviceSlot))(srcTex, &srcDev);
                bool sameDevice = srcDev == d3dDevice;
                if (srcDev != IntPtr.Zero) Marshal.Release(srcDev);
                if (!sameDevice) return false;

                D3d11Texture2DDesc srcDesc;
                ((delegate* unmanaged[Stdcall]<IntPtr, D3d11Texture2DDesc*, void>)Slot(srcTex, Texture2DGetDescSlot))(srcTex, &srcDesc);
                if ((srcDesc.Format != 87 && srcDesc.Format != 91) || srcDesc.SampleCount != 1 ||
                    (long)srcX + copyWidth > srcDesc.Width || (long)srcY + copyHeight > srcDesc.Height)
                    return false;

                int needW = Math.Max(copyWidth, minBackingWidth);
                int needH = Math.Max(copyHeight, minBackingHeight);
                if (stagedTexture == IntPtr.Zero || needW > stagedTexW || needH > stagedTexH)
                {
                    int allocW = Math.Max(stagedTexW, (needW + 63) & ~63);
                    int allocH = Math.Max(stagedTexH, (needH + 63) & ~63);
                    if (!EnsureStagedTextureLocked(allocW, allocH)) return false;
                }

                var srcBox = new D3d11Box
                {
                    Left = (uint)srcX,
                    Top = (uint)srcY,
                    Front = 0,
                    Right = checked((uint)(srcX + copyWidth)),
                    Bottom = checked((uint)(srcY + copyHeight)),
                    Back = 1
                };
                // Pure VRAM-to-VRAM copy directly from WGC frame into stagedTexture (0 CPU readback!).
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, D3d11Box*, void>)Slot(d3dContext, ContextCopyRegionSlot))
                    (d3dContext, stagedTexture, 0, 0, 0, 0, srcTex, 0, &srcBox);
                stagedCopyW = copyWidth;
                stagedCopyH = copyHeight;
                stagedPassId = passId;
                if (passId > latestAcceptedPassId) latestAcceptedPassId = passId;
                hasStagedFrame = true;
                return true;
            }
        }
        catch
        {
            return false;
        }
        finally
        {
            if (srcTex != IntPtr.Zero) Marshal.Release(srcTex);
        }
    }

    public bool TryReadStagedRegion(int srcX, int srcY, int width, int height, ref byte[]? destination, int expectedPassId = 0)
    {
        if (disposed || deviceLost || width <= 0 || height <= 0 || srcX < 0 || srcY < 0) return false;
        int rowBytes = checked(width * 4);
        int totalBytes = checked(rowBytes * height);

        lock (gpuGate)
        {
            if (disposed || deviceLost || stagedTexture == IntPtr.Zero || d3dContext == IntPtr.Zero) return false;
            if (expectedPassId > 0 && stagedPassId != expectedPassId) return false;
            if (srcX + width > stagedCopyW || srcY + height > stagedCopyH) return false;
            if (!EnsureMetricsStagingTextureLocked(width, height)) return false;

            var srcBox = new D3d11Box
            {
                Left = (uint)srcX,
                Top = (uint)srcY,
                Front = 0,
                Right = checked((uint)(srcX + width)),
                Bottom = checked((uint)(srcY + height)),
                Back = 1
            };
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, D3d11Box*, void>)Slot(d3dContext, ContextCopyRegionSlot))
                (d3dContext, metricsStagingTexture, 0, 0, 0, 0, stagedTexture, 0, &srcBox);

            MappedResource mapped;
            int mhr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, MappedResource*, int>)Slot(d3dContext, ContextMapSlot))
                (d3dContext, metricsStagingTexture, 0, 1 /* D3D11_MAP_READ */, 0, &mapped);
            if (mhr < 0) return false;
            try
            {
                if (mapped.Data == IntPtr.Zero || mapped.RowPitch < rowBytes) return false;
                if (destination == null || destination.Length < totalBytes)
                    destination = new byte[totalBytes];
                if (mapped.RowPitch == rowBytes)
                    Marshal.Copy(mapped.Data, destination, 0, totalBytes);
                else
                    for (int row = 0; row < height; row++)
                        Marshal.Copy(IntPtr.Add(mapped.Data, checked((int)((long)row * mapped.RowPitch))), destination, row * rowBytes, rowBytes);
                return true;
            }
            finally
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Slot(d3dContext, ContextUnmapSlot))
                    (d3dContext, metricsStagingTexture, 0);
            }
        }
    }

    public bool StagePixels(byte[] bgraPixels, int sourceWidth, int sourceHeight,
        int srcX, int srcY, int copyWidth, int copyHeight, int minBackingWidth, int minBackingHeight, int passId = 0)
    {
        if (disposed || deviceLost || bgraPixels == null || copyWidth <= 0 || copyHeight <= 0) return false;
        if (srcX < 0 || srcY < 0 || srcX + copyWidth > sourceWidth || srcY + copyHeight > sourceHeight) return false;
        long requiredBytes = (long)sourceWidth * sourceHeight * 4;
        if (bgraPixels.Length < requiredBytes) return false;

        lock (gpuGate)
        {
            return StagePixelsLocked(bgraPixels, sourceWidth, sourceHeight, srcX, srcY,
                copyWidth, copyHeight, minBackingWidth, minBackingHeight, passId);
        }
    }

    bool StagePixelsLocked(byte[] bgraPixels, int sourceWidth, int sourceHeight,
        int srcX, int srcY, int copyWidth, int copyHeight, int minBackingWidth, int minBackingHeight, int passId)
    {
        if (disposed || deviceLost || d3dDevice == IntPtr.Zero || d3dContext == IntPtr.Zero) return false;
        if (passId > 0 && passId < latestAcceptedPassId) return false;
        if (srcX < 0 || srcY < 0 || copyWidth <= 0 || copyHeight <= 0 ||
            srcX + copyWidth > sourceWidth || srcY + copyHeight > sourceHeight) return false;
        long requiredBytes = (long)sourceWidth * sourceHeight * 4;
        if (bgraPixels.Length < requiredBytes) return false;

        int needW = Math.Max(copyWidth, minBackingWidth);
        int needH = Math.Max(copyHeight, minBackingHeight);
        if (stagedTexture == IntPtr.Zero || needW > stagedTexW || needH > stagedTexH)
        {
            int allocW = Math.Max(stagedTexW, (needW + 63) & ~63);
            int allocH = Math.Max(stagedTexH, (needH + 63) & ~63);
            if (!EnsureStagedTextureLocked(allocW, allocH)) return false;
        }

        var dstBox = new D3d11Box
        {
            Left = 0,
            Top = 0,
            Front = 0,
            Right = (uint)copyWidth,
            Bottom = (uint)copyHeight,
            Back = 1
        };
        uint srcRowPitch = (uint)(sourceWidth * 4);
        int startByte = checked((srcY * sourceWidth + srcX) * 4);
        fixed (byte* basePtr = bgraPixels)
        {
            byte* srcPtr = basePtr + startByte;
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, D3d11Box*, void*, uint, uint, void>)Slot(d3dContext, ContextUpdateSubresourceSlot))
                (d3dContext, stagedTexture, 0, &dstBox, srcPtr, srcRowPitch, 0);
        }
        stagedCopyW = copyWidth;
        stagedCopyH = copyHeight;
        stagedPassId = passId;
        if (passId > latestAcceptedPassId) latestAcceptedPassId = passId;
        hasStagedFrame = true;
        return true;
    }

    public bool Commit(int offsetX, int offsetY, uint dpi, int viewWidth, int viewHeight,
        bool presentStagedFrame, bool visualDrag, byte[]? fallbackPixels = null,
        int fallbackSourceWidth = 0, int fallbackSourceHeight = 0, int expectedPassId = 0)
    {
        if (disposed || spriteVisual == null || surfaceBrush == null || drawingSurface == null) return false;

        if (deviceLost && !TryRecoverDeviceOnUiThread())
            return false;

        bool presentedNow = false;
        if (presentStagedFrame)
        {
            lock (gpuGate)
            {
                if (!TryPresentStagedFrameLocked(offsetX, offsetY, viewWidth, viewHeight, visualDrag,
                    fallbackPixels, fallbackSourceWidth, fallbackSourceHeight, expectedPassId))
                    return false;
                presentedNow = true;
            }
        }

        if (!hasPresentedFrame) return false;

        float pixelRatio = 96.0f / Math.Max(96u, dpi);
        float tx = visualDrag ? -offsetX * pixelRatio : 0f;
        float ty = visualDrag ? -offsetY * pixelRatio : 0f;
        var matrix = new Matrix3x2(pixelRatio, 0f, 0f, pixelRatio, tx, ty);
        if (!hasLastTransform || matrix != lastTransform)
        {
            surfaceBrush.TransformMatrix = matrix;
            lastTransform = matrix;
            hasLastTransform = true;
        }
        // Force DirectComposition to dirty BOTH surfaceBrush AND spriteVisual -> LiquidGlassBrush's
        // CompositionBackdropBrush whenever new pixels were drawn while stationary (matrix unchanged),
        // preventing stale glass frames after rapid black/white window switches or long idle periods.
        if (presentedNow)
        {
            presentDirtyParity = !presentDirtyParity;
            float nudge = presentDirtyParity ? 0.002f : 0f;
            surfaceBrush.Offset = new Vector2(nudge, 0f);
            spriteVisual.Offset = new Vector3(nudge, 0f, 0f);
        }

        return presentedNow || hasPresentedFrame;
    }

    bool TryPresentStagedFrameLocked(int offsetX, int offsetY, int viewWidth, int viewHeight, bool visualDrag,
        byte[]? fallbackPixels, int fallbackSourceWidth, int fallbackSourceHeight, int expectedPassId)
    {
        if (disposed || deviceLost || surfaceInterop == IntPtr.Zero)
            return false;

        if (expectedPassId > 0 && hasStagedFrame && stagedPassId != expectedPassId)
        {
            // If a newer pass already staged pixels, refuse to overwrite it with an older pass.
            if (stagedPassId > expectedPassId) return false;
            hasStagedFrame = false;
        }
        if (!hasStagedFrame && fallbackPixels != null && fallbackSourceWidth > 0 && fallbackSourceHeight > 0)
        {
            if (visualDrag)
                StagePixelsLocked(fallbackPixels, fallbackSourceWidth, fallbackSourceHeight, 0, 0,
                    fallbackSourceWidth, fallbackSourceHeight, fallbackSourceWidth, fallbackSourceHeight, expectedPassId);
            else
                StagePixelsLocked(fallbackPixels, fallbackSourceWidth, fallbackSourceHeight,
                    offsetX, offsetY, viewWidth, viewHeight, viewWidth, viewHeight, expectedPassId);
        }

        if (disposed || deviceLost || surfaceInterop == IntPtr.Zero || stagedTexture == IntPtr.Zero || !hasStagedFrame)
            return false;

        int copyW = stagedCopyW;
        int copyH = stagedCopyH;
        // High-water-mark drawingSurface across drag start/stop so releasing a drag never triggers a synchronous
        // DirectComposition GPU surface reallocation hitch; TrimBuffers() shrinks oversized surfaces on pause/idle.
        // In stationary mode, BeginDraw STILL passes null (full-surface invalidation) so DWM never caches stale pixels.
        bool needResize = copyW > surfaceW || copyH > surfaceH;
        if (needResize)
        {
            int targetW = visualDrag ? Math.Max(surfaceW, stagedTexW) : Math.Max(surfaceW, copyW);
            int targetH = visualDrag ? Math.Max(surfaceH, stagedTexH) : Math.Max(surfaceH, copyH);
            var size = new Win32Size { Width = targetW, Height = targetH };
            int rhr = ((delegate* unmanaged[Stdcall]<IntPtr, Win32Size, int>)Slot(surfaceInterop, DrawingSurfaceResizeSlot))
                (surfaceInterop, size);
            if (rhr < 0)
            {
                if (IsDeviceLostHr(rhr)) deviceLost = true;
                return false;
            }
            surfaceW = targetW;
            surfaceH = targetH;
            hasPresentedFrame = false;
        }

        Guid dxgiSurfIid = IidIdxgiSurface;
        IntPtr dxgiSurface = IntPtr.Zero;
        Win32Point updateOffset;
        // Always pass null updateRect when stationary, initial, resized, or full-size so DirectComposition
        // invalidates the entire surface cleanly with zero partial-rect DWM caching quirks.
        var updateRect = new Win32Rect { Left = 0, Top = 0, Right = copyW, Bottom = copyH };
        Win32Rect* rectPtr = (!visualDrag || !hasPresentedFrame || (copyW == surfaceW && copyH == surfaceH)) ? null : &updateRect;
        int bhr = ((delegate* unmanaged[Stdcall]<IntPtr, Win32Rect*, Guid*, IntPtr*, Win32Point*, int>)Slot(surfaceInterop, DrawingSurfaceBeginDrawSlot))
            (surfaceInterop, rectPtr, &dxgiSurfIid, &dxgiSurface, &updateOffset);
        if (bhr < 0 && rectPtr != null)
        {
            // Any partial-rect rejection falls back immediately to full-surface BeginDraw(null).
            bhr = ((delegate* unmanaged[Stdcall]<IntPtr, Win32Rect*, Guid*, IntPtr*, Win32Point*, int>)Slot(surfaceInterop, DrawingSurfaceBeginDrawSlot))
                (surfaceInterop, null, &dxgiSurfIid, &dxgiSurface, &updateOffset);
        }
        if (bhr < 0 || dxgiSurface == IntPtr.Zero)
        {
            consecutiveBeginDrawFailures++;
            if (IsDeviceLostHr(bhr) || consecutiveBeginDrawFailures >= 2) deviceLost = true;
            try { App.RecordEvent("glass-surface-begindraw-hr=0x" + bhr.ToString("X8")); } catch { }
            return false;
        }
        consecutiveBeginDrawFailures = 0;

        IntPtr dstTex = IntPtr.Zero;
        try
        {
            Guid texIid = IidId3d11Texture2D;
            int qhr = Marshal.QueryInterface(dxgiSurface, ref texIid, out dstTex);
            if (qhr < 0 || dstTex == IntPtr.Zero) return false;

            var srcBox = new D3d11Box
            {
                Left = 0,
                Top = 0,
                Front = 0,
                Right = (uint)copyW,
                Bottom = (uint)copyH,
                Back = 1
            };
            // Pure VRAM-to-VRAM GPU copy directly into DWM's composition atlas (~0.05ms).
            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, D3d11Box*, void>)Slot(d3dContext, ContextCopyRegionSlot))
                (d3dContext, dstTex, 0, (uint)updateOffset.X, (uint)updateOffset.Y, 0, stagedTexture, 0, &srcBox);
        }
        finally
        {
            if (dstTex != IntPtr.Zero) Marshal.Release(dstTex);
            Marshal.Release(dxgiSurface);
            int ehr = ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(surfaceInterop, DrawingSurfaceEndDrawSlot))(surfaceInterop);
            if (ehr < 0 && IsDeviceLostHr(ehr)) deviceLost = true;
        }

        if (deviceLost) return false;
        hasStagedFrame = false;
        hasPresentedFrame = true;
        return true;
    }

    public void TrimBuffers()
    {
        lock (gpuGate)
        {
            hasStagedFrame = false;
            if (disposed || deviceLost) return;
            if (metricsStagingTexture != IntPtr.Zero)
            {
                Marshal.Release(metricsStagingTexture);
                metricsStagingTexture = IntPtr.Zero;
                metricsStagingW = 0;
                metricsStagingH = 0;
            }
            if (stagedTexture != IntPtr.Zero && (long)stagedTexW * stagedTexH > 1_000_000)
            {
                Marshal.Release(stagedTexture);
                stagedTexture = IntPtr.Zero;
                stagedTexW = 0;
                stagedTexH = 0;
            }
            if (surfaceInterop != IntPtr.Zero && (long)surfaceW * surfaceH > 1_000_000)
            {
                var size = new Win32Size { Width = 64, Height = 64 };
                if (((delegate* unmanaged[Stdcall]<IntPtr, Win32Size, int>)Slot(surfaceInterop, DrawingSurfaceResizeSlot))(surfaceInterop, size) >= 0)
                {
                    surfaceW = 64;
                    surfaceH = 64;
                    hasPresentedFrame = false;
                }
            }
        }
    }
}
