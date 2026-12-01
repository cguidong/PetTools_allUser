#nullable enable
using System;
using System.Numerics;
using System.Runtime.InteropServices;
using Microsoft.Graphics.DirectX;
using Microsoft.UI.Composition;
using Microsoft.UI.Xaml.Hosting;
using Windows.Graphics;
using WinRT;

namespace OffWorkWidget.WinUI;

internal sealed unsafe partial class CompositionSwapChainPresenter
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

    void OnRenderingDeviceReplaced(CompositionGraphicsDevice sender, RenderingDeviceReplacedEventArgs args)
    {
        if (disposed) return;
        bool needSharedReset;
        lock (gpuGate)
        {
            deviceLost = true;
            hasStagedFrame = false;
            hasPresentedFrame = false;
            recoveryFailureCount = 0;
            nextRecoveryAllowedAt = 0;
            needSharedReset = sharedDeviceGen < 0 || sharedDeviceGen == CompositorWindowCapture.SharedDeviceGeneration;
        }
        // Only reset the shared WGC D3D11 device if it hasn't already moved to a newer generation
        // (avoids redundant reset cascades during WM_DISPLAYCHANGE + RenderingDeviceReplaced bursts).
        if (needSharedReset) CompositorWindowCapture.ResetSharedDevice();
        try { App.RecordEvent("glass-rendering-device-replaced"); } catch { }
        DeviceLostDetected?.Invoke();
    }

    bool TryRecoverDeviceOnUiThread()
    {
        long now = Environment.TickCount64;
        if (now < nextRecoveryAllowedAt) return false;
        try
        {
            // Only reset the shared WGC D3D11 device if CompositorWindowCapture has NOT already
            // advanced to a newer generation; otherwise adopt the already-fresh shared device
            // instead of bouncing SharedDeviceGeneration in a self-triggering recovery loop.
            bool needSharedReset;
            lock (gpuGate)
            {
                needSharedReset = sharedDeviceGen < 0 || sharedDeviceGen == CompositorWindowCapture.SharedDeviceGeneration;
            }
            if (needSharedReset) CompositorWindowCapture.ResetSharedDevice();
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
            recoveryFailureCount = 0;
            nextRecoveryAllowedAt = 0;
            try { App.RecordEvent("glass-surface-recovered"); } catch { }
            return true;
        }
        catch (Exception ex)
        {
            deviceLost = true;
            recoveryFailureCount++;
            nextRecoveryAllowedAt = Environment.TickCount64 + Math.Min(500, 120 * recoveryFailureCount);
            try { App.RecordEvent("glass-surface-recover-failed " + ex.GetType().Name + " attempt=" + recoveryFailureCount); } catch { }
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

    bool EnsureMetricsStagingTextureLocked(int width, int height)
    {
        if (metricsStagingTexture != IntPtr.Zero && metricsStagingW == width && metricsStagingH == height)
            return true;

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
            // The glass backdrop surface is 100% opaque (outer rounded contour is owned by surfaceGeometry).
            // Using DirectXAlphaMode.Ignore prevents A=0 GPU backbuffers (Chromium/Electron/NVIDIA after GPU reset)
            // from turning into pure-black transparent holes or super-luminous additive white flashes in DComp.
            CompositionDrawingSurface newSurface;
            var surfSize = new SizeInt32(Math.Max(64, width), Math.Max(64, height));
            try
            {
                newSurface = newGfxDev.CreateDrawingSurface2(
                    surfSize, DirectXPixelFormat.B8G8R8A8UIntNormalized, DirectXAlphaMode.Ignore);
            }
            catch
            {
                newSurface = newGfxDev.CreateDrawingSurface2(
                    surfSize, DirectXPixelFormat.B8G8R8A8UIntNormalized, DirectXAlphaMode.Premultiplied);
            }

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
            newGfxDev.RenderingDeviceReplaced += OnRenderingDeviceReplaced;
            if (oldGfxDev != null) { try { oldGfxDev.RenderingDeviceReplaced -= OnRenderingDeviceReplaced; } catch { } }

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
        try { if (graphicsDevice != null) { graphicsDevice.RenderingDeviceReplaced -= OnRenderingDeviceReplaced; graphicsDevice.Dispose(); } } catch { }
        DeviceLostDetected = null;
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
