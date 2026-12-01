#nullable enable
using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Hosting;
using Windows.Graphics;
using Microsoft.Graphics.DirectX;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace OffWorkWidget.WinUI;

// Zero-WriteableBitmap native Windows App SDK CompositionDrawingSurface + D3D11 GPU-copy presenter.
// 1. Capture worker uploads premultiplied BGRA8 pixels into a private D3D11 texture via UpdateSubresource (OFF UI thread).
// 2. UI thread executes a pure VRAM-to-VRAM CopySubresourceRegion inside BeginDraw/EndDraw (~0.08ms) and updates
//    CompositionSurfaceBrush.TransformMatrix atomically in the same DWM frame.
// 3. Because CompositionDrawingSurface is DWM's native surface primitive (unlike an external DXGI SwapChain),
//    LiquidGlassBrush's CompositionBackdropBrush samples it at exact 1:1 native pixel sharpness with full refraction.
internal sealed unsafe class CompositionSwapChainPresenter : IGlassPresenter
{
    // Verified COM vtable slots against Windows SDK d3d11.h / Microsoft.UI.Composition.Interop.h
    const int DeviceChildGetDeviceSlot = 3;
    const int DeviceCreateTexture2DSlot = 5;
    const int DeviceImmediateContextSlot = 40;
    const int Texture2DGetDescSlot = 10;
    const int ContextMapSlot = 14;
    const int ContextUnmapSlot = 15;
    const int ContextCopyRegionSlot = 46;
    const int ContextUpdateSubresourceSlot = 48;
    const int MultithreadSetProtectedSlot = 5;
    const int CompositorCreateGraphicsDeviceSlot = 3;
    const int DrawingSurfaceBeginDrawSlot = 3;
    const int DrawingSurfaceEndDrawSlot = 4;
    const int DrawingSurfaceResizeSlot = 5;

    const int DxgiErrorDeviceRemoved = unchecked((int)0x887A0005);
    const int DxgiErrorDeviceHung = unchecked((int)0x887A0006);
    const int DxgiErrorDeviceReset = unchecked((int)0x887A0007);
    const int DxgiErrorDriverInternalError = unchecked((int)0x887A0020);
    const uint DxgiFormatB8G8R8A8Unorm = 87;
    const uint D3d11CreateDeviceBgraSupport = 0x20;
    const uint D3d11SdkVersion = 7;

    static readonly Guid IidId3d10Multithread = new("9b7e4e00-342c-4106-a19f-4f2704f689f0");
    static readonly Guid IidId3d11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");
    static readonly Guid IidIdxgiSurface = new("cafcb56c-6ac3-4889-bf47-9e23bbd260ec");
    static readonly Guid IidCompositorInterop = new("FAB19398-6D19-4D8A-B752-8F096C396069");
    static readonly Guid IidCompositionDrawingSurfaceInterop = new("2D6355C2-AD57-4EAE-92E4-4C3EFF65D578");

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
    bool presentDirtyParity;
    volatile bool deviceLost;
    volatile bool disposed;
    float lastHostW = -1f, lastHostH = -1f;
    Matrix3x2 lastTransform;
    bool hasLastTransform;

    public bool IsHardwareSwapChain => !disposed && !deviceLost && d3dDevice != IntPtr.Zero && drawingSurface != null;
    public bool HasPublishedSurface => hasPresentedFrame && !disposed && !deviceLost;
    public bool CanStageOffUiThread => !disposed && !deviceLost && d3dDevice != IntPtr.Zero;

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

            if (metricsStagingTexture == IntPtr.Zero || metricsStagingW != width || metricsStagingH != height)
            {
                if (metricsStagingTexture != IntPtr.Zero)
                {
                    Marshal.Release(metricsStagingTexture);
                    metricsStagingTexture = IntPtr.Zero;
                    metricsStagingW = metricsStagingH = 0;
                }
                var desc = new D3d11Texture2DDesc
                {
                    Width = (uint)width,
                    Height = (uint)height,
                    MipLevels = 1,
                    ArraySize = 1,
                    Format = DxgiFormatB8G8R8A8Unorm,
                    SampleCount = 1,
                    SampleQuality = 0,
                    Usage = 3, // D3D11_USAGE_STAGING
                    BindFlags = 0,
                    CpuAccessFlags = 0x20000, // D3D11_CPU_ACCESS_READ
                    MiscFlags = 0
                };
                IntPtr created = IntPtr.Zero;
                int chr = ((delegate* unmanaged[Stdcall]<IntPtr, D3d11Texture2DDesc*, IntPtr, IntPtr*, int>)Slot(d3dDevice, DeviceCreateTexture2DSlot))
                    (d3dDevice, &desc, IntPtr.Zero, &created);
                if (chr < 0 || created == IntPtr.Zero) return false;
                metricsStagingTexture = created;
                metricsStagingW = width;
                metricsStagingH = height;
            }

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
                // In stationary mode, keep drawingSurface sized EXACTLY to (copyW, copyH) so every single
                // stationary BeginDraw passes null (full-surface invalidation, zero partial-rect DWM caching quirks).
                bool needResize = visualDrag
                    ? (copyW > surfaceW || copyH > surfaceH)
                    : (copyW > 0 && copyH > 0 && (surfaceW != copyW || surfaceH != copyH));
                if (needResize)
                {
                    int targetW = visualDrag ? Math.Max(surfaceW, stagedTexW) : copyW;
                    int targetH = visualDrag ? Math.Max(surfaceH, stagedTexH) : copyH;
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
                // Pass null updateRect on initial/resized/exact-size draws so DirectComposition invalidates the full surface.
                var updateRect = new Win32Rect { Left = 0, Top = 0, Right = copyW, Bottom = copyH };
                Win32Rect* rectPtr = (!hasPresentedFrame || (copyW == surfaceW && copyH == surfaceH)) ? null : &updateRect;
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

    bool TryRecoverDeviceOnUiThread()
    {
        try
        {
            lock (gpuGate)
            {
                ReleaseGpuResourcesLocked();
                deviceLost = false;
                hasStagedFrame = false;
                hasPresentedFrame = false;
                CreateDevicesLocked();
            }
            CreateCompositionSurfaceOnUiThread(Math.Max(64, surfaceW), Math.Max(64, surfaceH));
            hasLastTransform = false;
            try { App.RecordEvent("glass-surface-recovered"); } catch { }
            return true;
        }
        catch (Exception ex)
        {
            deviceLost = true;
            try { App.RecordEvent("glass-surface-recover-failed " + ex.GetType().Name); } catch { }
            return false;
        }
    }

    void CreateDevicesLocked()
    {
        IntPtr device = IntPtr.Zero, context = IntPtr.Zero, multithread = IntPtr.Zero;
        try
        {
            // Prefer sharing CompositorWindowCapture's D3D11 device so WGC GPU surfaces can copy
            // directly VRAM-to-VRAM via CopySubresourceRegion with zero CPU readback.
            device = CompositorWindowCapture.AcquireSharedD3D11DeviceAddRef(out int gen);
            if (device != IntPtr.Zero)
            {
                sharedDeviceGen = gen;
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, void>)Slot(device, DeviceImmediateContextSlot))(device, &context);
                if (context == IntPtr.Zero)
                {
                    Marshal.Release(device);
                    device = IntPtr.Zero;
                    sharedDeviceGen = -1;
                }
            }
            if (device == IntPtr.Zero)
            {
                int hr = D3D11CreateDevice(IntPtr.Zero, 1 /* D3D_DRIVER_TYPE_HARDWARE */, IntPtr.Zero,
                    D3d11CreateDeviceBgraSupport, IntPtr.Zero, 0, D3d11SdkVersion, out device, out _, out context);
                if (hr < 0)
                {
                    if (context != IntPtr.Zero) { Marshal.Release(context); context = IntPtr.Zero; }
                    if (device != IntPtr.Zero) { Marshal.Release(device); device = IntPtr.Zero; }
                    hr = D3D11CreateDevice(IntPtr.Zero, 5 /* D3D_DRIVER_TYPE_WARP */, IntPtr.Zero,
                        D3d11CreateDeviceBgraSupport, IntPtr.Zero, 0, D3d11SdkVersion, out device, out _, out context);
                }
                Marshal.ThrowExceptionForHR(hr);
            }

            Guid mtIid = IidId3d10Multithread;
            if (Marshal.QueryInterface(context, ref mtIid, out multithread) >= 0 && multithread != IntPtr.Zero)
            {
                ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)Slot(multithread, MultithreadSetProtectedSlot))(multithread, 1);
            }

            d3dDevice = device; device = IntPtr.Zero;
            d3dContext = context; context = IntPtr.Zero;
        }
        finally
        {
            if (multithread != IntPtr.Zero) Marshal.Release(multithread);
            if (context != IntPtr.Zero) Marshal.Release(context);
            if (device != IntPtr.Zero) Marshal.Release(device);
        }
    }

    bool EnsureStagedTextureLocked(int allocW, int allocH)
    {
        if (stagedTexture != IntPtr.Zero)
        {
            Marshal.Release(stagedTexture);
            stagedTexture = IntPtr.Zero;
            stagedTexW = stagedTexH = 0;
        }
        var desc = new D3d11Texture2DDesc
        {
            Width = (uint)allocW,
            Height = (uint)allocH,
            MipLevels = 1,
            ArraySize = 1,
            Format = DxgiFormatB8G8R8A8Unorm,
            SampleCount = 1,
            SampleQuality = 0,
            Usage = 0, // D3D11_USAGE_DEFAULT
            BindFlags = 0x8, // D3D11_BIND_SHADER_RESOURCE
            CpuAccessFlags = 0,
            MiscFlags = 0
        };
        IntPtr created = IntPtr.Zero;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, D3d11Texture2DDesc*, IntPtr, IntPtr*, int>)Slot(d3dDevice, DeviceCreateTexture2DSlot))
            (d3dDevice, &desc, IntPtr.Zero, &created);
        if (hr < 0 || created == IntPtr.Zero)
        {
            if (IsDeviceLostHr(hr)) deviceLost = true;
            return false;
        }
        stagedTexture = created;
        stagedTexW = allocW;
        stagedTexH = allocH;
        return true;
    }

    void CreateCompositionSurfaceOnUiThread(int width, int height)
    {
        if (compositor == null || hostElement == null) throw new InvalidOperationException("Host visual not ready.");
        IntPtr compositorPtr = ((IWinRTObject)compositor).NativeObject.ThisPtr;
        IntPtr interopPtr = IntPtr.Zero;
        IntPtr gfxDevPtr = IntPtr.Zero;
        try
        {
            Guid interopIid = IidCompositorInterop;
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(compositorPtr, ref interopIid, out interopPtr));
            IntPtr renderDev;
            lock (gpuGate) { renderDev = d3dDevice; }
            Marshal.ThrowExceptionForHR(
                ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)Slot(interopPtr, CompositorCreateGraphicsDeviceSlot))
                    (interopPtr, renderDev, &gfxDevPtr));
            var newGfxDev = MarshalInterface<CompositionGraphicsDevice>.FromAbi(gfxDevPtr);
            var newSurface = newGfxDev.CreateDrawingSurface2(
                new SizeInt32(Math.Max(64, width), Math.Max(64, height)),
                DirectXPixelFormat.B8G8R8A8UIntNormalized,
                DirectXAlphaMode.Premultiplied);

            IntPtr surfRaw = ((IWinRTObject)newSurface).NativeObject.ThisPtr;
            Guid surfInteropIid = IidCompositionDrawingSurfaceInterop;
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(surfRaw, ref surfInteropIid, out IntPtr newSurfInterop));

            var oldSurface = drawingSurface;
            var oldGfxDev = graphicsDevice;
            IntPtr oldSurfInterop;
            lock (gpuGate)
            {
                oldSurfInterop = surfaceInterop;
                surfaceInterop = newSurfInterop;
                surfaceW = Math.Max(64, width);
                surfaceH = Math.Max(64, height);
            }
            drawingSurface = newSurface;
            graphicsDevice = newGfxDev;

            if (surfaceBrush == null)
            {
                surfaceBrush = compositor.CreateSurfaceBrush(newSurface);
                surfaceBrush.Stretch = CompositionStretch.None;
                surfaceBrush.HorizontalAlignmentRatio = 0f;
                surfaceBrush.VerticalAlignmentRatio = 0f;
                surfaceBrush.BitmapInterpolationMode = CompositionBitmapInterpolationMode.Linear;
                surfaceBrush.SnapToPixels = false;
            }
            else
            {
                surfaceBrush.Surface = newSurface;
            }

            if (spriteVisual == null)
            {
                spriteVisual = compositor.CreateSpriteVisual();
                spriteVisual.Brush = surfaceBrush;
                if (lastHostW > 0f && lastHostH > 0f)
                    spriteVisual.Size = new Vector2(lastHostW, lastHostH);
                ElementCompositionPreview.SetElementChildVisual(hostElement, spriteVisual);
            }
            else
            {
                spriteVisual.Brush = surfaceBrush;
            }

            if (oldSurfInterop != IntPtr.Zero) Marshal.Release(oldSurfInterop);
            try { oldSurface?.Dispose(); } catch { }
            try { oldGfxDev?.Dispose(); } catch { }
        }
        finally
        {
            if (gfxDevPtr != IntPtr.Zero) Marshal.Release(gfxDevPtr);
            if (interopPtr != IntPtr.Zero) Marshal.Release(interopPtr);
        }
    }

    void ReleaseGpuResourcesLocked()
    {
        if (surfaceInterop != IntPtr.Zero) { Marshal.Release(surfaceInterop); surfaceInterop = IntPtr.Zero; }
        if (metricsStagingTexture != IntPtr.Zero) { Marshal.Release(metricsStagingTexture); metricsStagingTexture = IntPtr.Zero; }
        metricsStagingW = metricsStagingH = 0;
        if (stagedTexture != IntPtr.Zero) { Marshal.Release(stagedTexture); stagedTexture = IntPtr.Zero; }
        stagedTexW = stagedTexH = 0;
        sharedDeviceGen = -1;
        if (d3dContext != IntPtr.Zero) { Marshal.Release(d3dContext); d3dContext = IntPtr.Zero; }
        if (d3dDevice != IntPtr.Zero) { Marshal.Release(d3dDevice); d3dDevice = IntPtr.Zero; }
    }

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        lock (gpuGate) { ReleaseGpuResourcesLocked(); }
        try { if (hostElement != null) ElementCompositionPreview.SetElementChildVisual(hostElement, null); } catch { }
        try { if (spriteVisual != null) { spriteVisual.Brush = null; spriteVisual.Dispose(); } } catch { }
        try { if (surfaceBrush != null) { surfaceBrush.Surface = null; surfaceBrush.Dispose(); } } catch { }
        try { drawingSurface?.Dispose(); } catch { }
        try { graphicsDevice?.Dispose(); } catch { }
        spriteVisual = null;
        surfaceBrush = null;
        drawingSurface = null;
        graphicsDevice = null;
        compositor = null;
        hostElement = null;
    }

    static bool IsDeviceLostHr(int hr) =>
        hr == DxgiErrorDeviceRemoved || hr == DxgiErrorDeviceHung ||
        hr == DxgiErrorDeviceReset || hr == DxgiErrorDriverInternalError;
    static IntPtr Slot(IntPtr instance, int slot) => ((IntPtr*)*(IntPtr*)instance)[slot];

    [StructLayout(LayoutKind.Sequential)]
    struct D3d11Box { internal uint Left, Top, Front, Right, Bottom, Back; }

    [StructLayout(LayoutKind.Sequential)]
    struct Win32Rect { internal int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential)]
    struct Win32Point { internal int X, Y; }

    [StructLayout(LayoutKind.Sequential)]
    struct Win32Size { internal int Width, Height; }

    [StructLayout(LayoutKind.Sequential)]
    struct D3d11Texture2DDesc
    {
        internal uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality;
        internal uint Usage, BindFlags, CpuAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MappedResource { internal IntPtr Data; internal uint RowPitch, DepthPitch; }

    [ComImport, Guid("a9b3d012-3df2-4ee3-b8d1-8695f457d3c1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDirect3DDxgiInterfaceAccess
    {
        [PreserveSig] int GetInterface(ref Guid iid, out IntPtr result);
    }

    [DllImport("d3d11.dll")]
    static extern int D3D11CreateDevice(
        IntPtr adapter, uint driverType, IntPtr software, uint flags,
        IntPtr featureLevels, uint featureLevelsCount, uint sdkVersion,
        out IntPtr device, out uint featureLevel, out IntPtr immediateContext);
}
