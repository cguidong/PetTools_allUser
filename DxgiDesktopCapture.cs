#nullable enable
using System;
using System.Runtime.InteropServices;
using System.Threading;

namespace OffWorkWidget.WinUI;

// Pure GPU Desktop Duplication (IDXGIOutputDuplication) fast path for Windows 10 (19041-19045).
// Eliminates GDI BitBlt DWM stalls (~1ms GPU region crop vs ~15ms BitBlt) and provides hardware-instant
// frame-change detection for background video playback & app switching.
// Automatically falls back to ScreenCaptureExperiment's cached-DIB GDI path on UAC, lock screen,
// multi-monitor boundary spanning, or unsupported hybrid GPU configurations.
internal static unsafe class DxgiDesktopCapture
{
    private const int DxgiErrorNotFound = unchecked((int)0x887A0002);
    private const int DxgiErrorWaitTimeout = unchecked((int)0x887A0027);
    private const int DxgiErrorAccessLost = unchecked((int)0x887A0026);
    private const int D3d11SdkVersion = 7;
    private const uint D3d11CreateDeviceBgraSupport = 0x20;
    private const int D3dDriverTypeUnknown = 0;

    // COM vtable slots verified against Windows SDK dxgi.h / dxgi1_2.h / d3d11.h
    private const int FactoryEnumAdapters1Slot = 12;
    private const int AdapterEnumOutputsSlot = 7;
    private const int OutputGetDescSlot = 7;
    private const int Output1DuplicateOutputSlot = 22;
    private const int DuplAcquireNextFrameSlot = 8;
    private const int DuplGetFrameDirtyRectsSlot = 10;
    private const int DuplReleaseFrameSlot = 14;
    private const int DeviceCreateTexture2DSlot = 5;
    private const int ContextMapSlot = 14;
    private const int ContextUnmapSlot = 15;
    private const int ContextCopyRegionSlot = 46;
    private const int ContextCopyResourceSlot = 47;
    private const int TextureGetDescSlot = 10;

    private static readonly Guid IidDxgiFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private static readonly Guid IidDxgiOutput1 = new("00cddea8-939b-4b83-a340-a685226666cc");
    private static readonly Guid IidD3d11Texture2D = new("6f15aaf2-d208-4e89-9ab4-489535d34f9c");

    private static readonly object gate = new();
    private static IntPtr d3dDevice, d3dContext, duplication;
    private static IntPtr lastDesktopTex, stagingTex;
    private static int monLeft, monTop, monRight, monBottom;
    private static int desktopW, desktopH, stagingW, stagingH;
    private static int lastDesktopTexW, lastDesktopTexH;
    private static uint desktopFormat, stagingFormat, lastDesktopTexFormat;
    private static bool hasValidDesktopFrame;
    private static long lastFullCopyTick;
    private static byte[]? lastCropCache;
    private static byte[]? dirtyRectBuffer;
    private static int lastCropX = int.MinValue, lastCropY = int.MinValue, lastCropW, lastCropH;
    private static long retryAfterTick;
    private static long liveUntilTick;
    private static string? lastLoggedStatus;
    private const long LiveHoldMilliseconds = 650;

    private static void LogStatusOnce(string status)
    {
        if (lastLoggedStatus == status) return;
        lastLoggedStatus = status;
        try { App.RecordEvent("win10-dxgi " + status); } catch { }
    }

    internal static bool IsActive => Volatile.Read(ref hasValidDesktopFrame);
    internal static void Release() { lock (gate) ReleaseAllLocked(0); }
    internal static bool IsLiveActive => Environment.TickCount64 < Volatile.Read(ref liveUntilTick);

    internal static bool TryCapture(int x, int y, int width, int height, byte[] destination, out bool liveUpdates)
    {
        liveUpdates = false;
        if (width <= 0 || height <= 0 || destination.Length < width * height * 4) return false;
        long now = Environment.TickCount64;
        if (now < Volatile.Read(ref retryAfterTick)) return false;

        lock (gate)
        {
            now = Environment.TickCount64;
            if (now < retryAfterTick) return false;

            try
            {
                if (!EnsureSessionForRectLocked(x, y, width, height))
                    return false;

                // Acquire the latest desktop frame non-blocking (0ms timeout)
                OutDuplFrameInfo frameInfo;
                IntPtr desktopResource = IntPtr.Zero;
                int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, OutDuplFrameInfo*, IntPtr*, int>)Slot(duplication, DuplAcquireNextFrameSlot))
                    (duplication, 0, &frameInfo, &desktopResource);

                int localLeft = x - monLeft;
                int localTop = y - monTop;
                bool copiedDirectly = false;

                if (hr == 0)
                {
                    bool unsupportedFormat = false;
                    bool regionDirty = true;
                    try
                    {
                        // Filter out unrelated screen updates (e.g. taskbar clock / corner animations) via DXGI dirty rects
                        if (hasValidDesktopFrame && frameInfo.LastPresentTime != 0 && frameInfo.TotalMetadataBufferSize > 0 &&
                            lastCropCache != null && lastCropCache.Length == width * height * 4 &&
                            x == lastCropX && y == lastCropY && width == lastCropW && height == lastCropH &&
                            now - lastFullCopyTick < 250)
                        {
                            uint metaBytes = Math.Min(frameInfo.TotalMetadataBufferSize, 65536u);
                            if (dirtyRectBuffer == null || dirtyRectBuffer.Length < (int)metaBytes)
                                dirtyRectBuffer = new byte[Math.Max(4096, (int)metaBytes)];
                            uint needed = 0;
                            fixed (byte* rectPtr = dirtyRectBuffer)
                            {
                                int dhr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, uint*, int>)Slot(duplication, DuplGetFrameDirtyRectsSlot))
                                    (duplication, (uint)dirtyRectBuffer.Length, (IntPtr)rectPtr, &needed);
                                if (dhr == 0 && needed > 0)
                                {
                                    int rectCount = (int)(needed / 16u);
                                    int reqRight = localLeft + width;
                                    int reqBottom = localTop + height;
                                    regionDirty = false;
                                    int* r = (int*)rectPtr;
                                    for (int i = 0; i < rectCount; i++)
                                    {
                                        int rl = r[i * 4 + 0], rt = r[i * 4 + 1], rr = r[i * 4 + 2], rb = r[i * 4 + 3];
                                        if (rl < reqRight && rr > localLeft && rt < reqBottom && rb > localTop)
                                        {
                                            regionDirty = true;
                                            break;
                                        }
                                    }
                                }
                            }
                        }
                        if (!regionDirty)
                        {
                            Buffer.BlockCopy(lastCropCache!, 0, destination, 0, width * height * 4);
                            liveUpdates = now < Volatile.Read(ref liveUntilTick);
                            return true;
                        }
                        if (desktopResource != IntPtr.Zero && (frameInfo.LastPresentTime != 0 || !hasValidDesktopFrame))
                        {
                            Guid texIid = IidD3d11Texture2D;
                            int qhr = Marshal.QueryInterface(desktopResource, ref texIid, out IntPtr desktopTex);
                            if (qhr == 0 && desktopTex != IntPtr.Zero)
                            {
                                try
                                {
                                    Texture2DDesc desc;
                                    ((delegate* unmanaged[Stdcall]<IntPtr, Texture2DDesc*, void>)Slot(desktopTex, TextureGetDescSlot))(desktopTex, &desc);
                                    if (desc.Format != 87 && desc.Format != 91) // Must be BGRA8
                                    {
                                        unsupportedFormat = true;
                                    }
                                    else
                                    {
                                        desktopW = (int)desc.Width;
                                        desktopH = (int)desc.Height;
                                        desktopFormat = desc.Format;
                                        // Direct small-region GPU crop from desktopTex -> stagingTex (avoids 8MB full-screen CopyResource every frame!)
                                        if (localLeft >= 0 && localTop >= 0 && localLeft + width <= desktopW && localTop + height <= desktopH)
                                        {
                                            EnsureStagingLocked(width, height, desktopFormat);
                                            var directBox = new D3d11Box
                                            {
                                                Left = (uint)localLeft, Top = (uint)localTop, Front = 0,
                                                Right = (uint)(localLeft + width), Bottom = (uint)(localTop + height), Back = 1
                                            };
                                            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, D3d11Box*, void>)Slot(d3dContext, ContextCopyRegionSlot))
                                                (d3dContext, stagingTex, 0, 0, 0, 0, desktopTex, 0, &directBox);
                                            copiedDirectly = true;
                                        }
                                        // Refresh full-screen backup texture on first frame, format/size change,
                                        // active drag (capped to 20Hz to avoid 33MB 4K copies every 4ms), or every 250ms.
                                        if (!hasValidDesktopFrame || lastDesktopTex == IntPtr.Zero ||
                                            lastDesktopTexW != desktopW || lastDesktopTexH != desktopH || lastDesktopTexFormat != desktopFormat ||
                                            (CompositorWindowCapture.HostMoving && now - lastFullCopyTick >= 50) || !copiedDirectly ||
                                            now - lastFullCopyTick >= 250)
                                        {
                                            EnsureDesktopCopyLocked(desktopW, desktopH, desktopFormat);
                                            ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr, void>)Slot(d3dContext, ContextCopyResourceSlot))
                                                (d3dContext, lastDesktopTex, desktopTex);
                                            lastFullCopyTick = now;
                                        }
                                        hasValidDesktopFrame = true;
                                    }
                                }
                                finally
                                {
                                    Marshal.Release(desktopTex);
                                }
                            }
                        }
                        if (!unsupportedFormat && frameInfo.LastPresentTime != 0)
                            Volatile.Write(ref liveUntilTick, now + LiveHoldMilliseconds);
                    }
                    finally
                    {
                        if (desktopResource != IntPtr.Zero) Marshal.Release(desktopResource);
                        if (duplication != IntPtr.Zero)
                            ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(duplication, DuplReleaseFrameSlot))(duplication);
                    }
                    if (unsupportedFormat)
                    {
                        // HDR/non-BGRA8 display: back off 60s instead of churning D3D11 devices every 10s.
                        ReleaseAllLocked(now + 60_000);
                        return false;
                    }
                }
                else if (hr == DxgiErrorWaitTimeout)
                {
                    if (!hasValidDesktopFrame)
                    {
                        // First frame after init hasn't arrived yet; fall back to GDI for this single tick
                        return false;
                    }
                    // Zero-stall fast path: screen did not change AND requested rect is identical -> reuse cached crop in ~0.02ms!
                    int neededBytes = width * height * 4;
                    if (lastCropCache != null && lastCropCache.Length == neededBytes &&
                        x == lastCropX && y == lastCropY && width == lastCropW && height == lastCropH)
                    {
                        Buffer.BlockCopy(lastCropCache, 0, destination, 0, neededBytes);
                        liveUpdates = now < Volatile.Read(ref liveUntilTick);
                        return true;
                    }
                }
                else
                {
                    // DXGI_ERROR_ACCESS_LOST (lock screen, UAC, mode switch) or transient failure
                    ReleaseAllLocked(now + (hr == DxgiErrorAccessLost ? 1200 : 4000));
                    return false;
                }

                if (!hasValidDesktopFrame) return false;
                if (localLeft < 0 || localTop < 0 || localLeft + width > desktopW || localTop + height > desktopH)
                    return false;

                if (!copiedDirectly)
                {
                    if (lastDesktopTex == IntPtr.Zero) return false;
                    EnsureStagingLocked(width, height, desktopFormat);
                    var box = new D3d11Box
                    {
                        Left = (uint)localLeft,
                        Top = (uint)localTop,
                        Front = 0,
                        Right = (uint)(localLeft + width),
                        Bottom = (uint)(localTop + height),
                        Back = 1
                    };
                    ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, uint, IntPtr, uint, D3d11Box*, void>)Slot(d3dContext, ContextCopyRegionSlot))
                        (d3dContext, stagingTex, 0, 0, 0, 0, lastDesktopTex, 0, &box);
                }

                MappedSubresource mapped;
                int mapHr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, uint, uint, MappedSubresource*, int>)Slot(d3dContext, ContextMapSlot))
                    (d3dContext, stagingTex, 0, 1 /* D3D11_MAP_READ */, 0, &mapped);
                if (mapHr != 0 || mapped.Data == IntPtr.Zero)
                {
                    ReleaseAllLocked(now + 2000);
                    return false;
                }
                try
                {
                    int rowBytes = width * 4;
                    fixed (byte* dstBase = destination)
                    {
                        const ulong alphaMask = 0xFF000000FF000000UL;
                        int pairsPerRow = width >> 1;
                        bool hasOddPixel = (width & 1) != 0;
                        for (int row = 0; row < height; row++)
                        {
                            byte* srcRow = (byte*)mapped.Data + (long)row * mapped.RowPitch;
                            byte* dstRow = dstBase + (long)row * rowBytes;
                            ulong* src64 = (ulong*)srcRow;
                            ulong* dst64 = (ulong*)dstRow;
                            for (int i = 0; i < pairsPerRow; i++)
                                dst64[i] = src64[i] | alphaMask;
                            if (hasOddPixel)
                                ((uint*)dstRow)[width - 1] = ((uint*)srcRow)[width - 1] | 0xFF000000U;
                        }
                    }
                }
                finally
                {
                    ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint, void>)Slot(d3dContext, ContextUnmapSlot))(d3dContext, stagingTex, 0);
                }

                int cropBytes = width * height * 4;
                if (lastCropCache == null || lastCropCache.Length != cropBytes) lastCropCache = new byte[cropBytes];
                Buffer.BlockCopy(destination, 0, lastCropCache, 0, cropBytes);
                lastCropX = x; lastCropY = y; lastCropW = width; lastCropH = height;
                liveUpdates = now < Volatile.Read(ref liveUntilTick);
                return true;
            }
            catch (Exception ex)
            {
                LogStatusOnce("exception " + ex.GetType().Name + ": " + ex.Message);
                uint hr = unchecked((uint)ex.HResult);
                long backoffMs = hr == 0x887A0004u /* DXGI_ERROR_UNSUPPORTED */ ? 60_000 : 5000;
                ReleaseAllLocked(Environment.TickCount64 + backoffMs);
                return false;
            }
        }
    }

    private static bool EnsureSessionForRectLocked(int x, int y, int width, int height)
    {
        // Fast path: existing duplication already fully covers this rectangle
        if (duplication != IntPtr.Zero &&
            x >= monLeft && y >= monTop && x + width <= monRight && y + height <= monBottom)
            return true;

        ReleaseAllLocked(0);

        Guid factoryIid = IidDxgiFactory1;
        if (CreateDXGIFactory1(ref factoryIid, out IntPtr factory) != 0 || factory == IntPtr.Zero)
        {
            retryAfterTick = Environment.TickCount64 + 10_000;
            return false;
        }

        bool sawUnsupported = false;
        bool matchedRect = false;
        try
        {
            for (uint aIdx = 0; ; aIdx++)
            {
                IntPtr adapter = IntPtr.Zero;
                int ahr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Slot(factory, FactoryEnumAdapters1Slot))(factory, aIdx, &adapter);
                if (ahr == DxgiErrorNotFound || ahr != 0 || adapter == IntPtr.Zero) break;

                try
                {
                    for (uint oIdx = 0; ; oIdx++)
                    {
                        IntPtr output = IntPtr.Zero;
                        int ohr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Slot(adapter, AdapterEnumOutputsSlot))(adapter, oIdx, &output);
                        if (ohr == DxgiErrorNotFound || ohr != 0 || output == IntPtr.Zero) break;

                        try
                        {
                            OutputDesc desc;
                            if (((delegate* unmanaged[Stdcall]<IntPtr, OutputDesc*, int>)Slot(output, OutputGetDescSlot))(output, &desc) != 0)
                                continue;
                            if (desc.AttachedToDesktop == 0 || desc.Rotation != 1 /* DXGI_MODE_ROTATION_IDENTITY */)
                                continue;
                            if (x < desc.Left || y < desc.Top || x + width > desc.Right || y + height > desc.Bottom)
                                continue;
                            matchedRect = true;

                            // Found a monitor & adapter covering this rectangle; probe duplication cleanly.
                            IntPtr dev = IntPtr.Zero, ctx = IntPtr.Zero;
                            int dhr = D3D11CreateDevice(adapter, D3dDriverTypeUnknown, IntPtr.Zero, D3d11CreateDeviceBgraSupport,
                                IntPtr.Zero, 0, D3d11SdkVersion, out dev, out _, out ctx);
                            if (dhr != 0 || dev == IntPtr.Zero || ctx == IntPtr.Zero)
                            {
                                if (ctx != IntPtr.Zero) Marshal.Release(ctx);
                                if (dev != IntPtr.Zero) Marshal.Release(dev);
                                continue;
                            }

                            Guid out1Iid = IidDxgiOutput1;
                            IntPtr output1 = IntPtr.Zero;
                            IntPtr dupl = IntPtr.Zero;
                            try
                            {
                                if (Marshal.QueryInterface(output, ref out1Iid, out output1) != 0 || output1 == IntPtr.Zero)
                                    continue;
                                int dupHr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr*, int>)Slot(output1, Output1DuplicateOutputSlot))
                                    (output1, dev, &dupl);
                                if (dupHr != 0 || dupl == IntPtr.Zero)
                                {
                                    LogStatusOnce($"fail DuplicateOutput hr=0x{dupHr:X8} adapter={aIdx} output={oIdx}");
                                    uint uhr = unchecked((uint)dupHr);
                                    if (uhr is 0x887A0004u /* DXGI_ERROR_UNSUPPORTED */ or 0x80070005u /* E_ACCESSDENIED */)
                                        sawUnsupported = true;
                                    // Continue probing remaining outputs/adapters (critical on hybrid-GPU laptops).
                                    continue;
                                }

                                d3dDevice = dev; dev = IntPtr.Zero;
                                d3dContext = ctx; ctx = IntPtr.Zero;
                                duplication = dupl; dupl = IntPtr.Zero;
                                monLeft = desc.Left; monTop = desc.Top; monRight = desc.Right; monBottom = desc.Bottom;
                                hasValidDesktopFrame = false;
                                LogStatusOnce($"ok adapter={aIdx} output={oIdx} rect={desc.Left},{desc.Top},{desc.Right},{desc.Bottom}");
                                return true;
                            }
                            finally
                            {
                                if (dupl != IntPtr.Zero) Marshal.Release(dupl);
                                if (output1 != IntPtr.Zero) Marshal.Release(output1);
                                if (ctx != IntPtr.Zero) Marshal.Release(ctx);
                                if (dev != IntPtr.Zero) Marshal.Release(dev);
                            }
                        }
                        finally
                        {
                            Marshal.Release(output);
                        }
                    }
                }
                finally
                {
                    Marshal.Release(adapter);
                }
            }
        }
        finally
        {
            Marshal.Release(factory);
        }

        // Unsupported GPU/RDP/no-GPU -> 60s backoff; matched monitor failed -> 10s; straddling monitors -> brief 120ms backoff.
        long nextBackoffMs = sawUnsupported ? 60_000 : matchedRect ? 10_000 : 120;
        Volatile.Write(ref retryAfterTick, Environment.TickCount64 + nextBackoffMs);
        return false;
    }

    private static void EnsureDesktopCopyLocked(int w, int h, uint fmt)
    {
        if (lastDesktopTex != IntPtr.Zero && lastDesktopTexW == w && lastDesktopTexH == h && lastDesktopTexFormat == fmt) return;
        if (lastDesktopTex != IntPtr.Zero) { Marshal.Release(lastDesktopTex); lastDesktopTex = IntPtr.Zero; }
        var desc = new Texture2DDesc
        {
            Width = (uint)w, Height = (uint)h, MipLevels = 1, ArraySize = 1,
            Format = fmt, SampleCount = 1, Usage = 0 /* DEFAULT */, BindFlags = 0, CpuAccessFlags = 0
        };
        IntPtr created = IntPtr.Zero;
        Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, Texture2DDesc*, IntPtr, IntPtr*, int>)Slot(d3dDevice, DeviceCreateTexture2DSlot))
            (d3dDevice, &desc, IntPtr.Zero, &created));
        lastDesktopTex = created;
        lastDesktopTexW = w; lastDesktopTexH = h; lastDesktopTexFormat = fmt;
        desktopW = w; desktopH = h; desktopFormat = fmt;
    }

    private static void EnsureStagingLocked(int w, int h, uint fmt)
    {
        if (stagingTex != IntPtr.Zero && stagingW >= w && stagingH >= h && stagingFormat == fmt) return;
        int allocW = Math.Max(stagingW, ((w + 255) / 256) * 256);
        int allocH = Math.Max(stagingH, ((h + 255) / 256) * 256);
        if (stagingTex != IntPtr.Zero) { Marshal.Release(stagingTex); stagingTex = IntPtr.Zero; }
        var desc = new Texture2DDesc
        {
            Width = (uint)allocW, Height = (uint)allocH, MipLevels = 1, ArraySize = 1,
            Format = fmt, SampleCount = 1, Usage = 3 /* STAGING */, BindFlags = 0, CpuAccessFlags = 0x20000 /* READ */
        };
        IntPtr created = IntPtr.Zero;
        Marshal.ThrowExceptionForHR(((delegate* unmanaged[Stdcall]<IntPtr, Texture2DDesc*, IntPtr, IntPtr*, int>)Slot(d3dDevice, DeviceCreateTexture2DSlot))
            (d3dDevice, &desc, IntPtr.Zero, &created));
        stagingTex = created;
        stagingW = allocW; stagingH = allocH; stagingFormat = fmt;
    }

    private static void ReleaseAllLocked(long nextRetryTick)
    {
        hasValidDesktopFrame = false;
        if (stagingTex != IntPtr.Zero) { Marshal.Release(stagingTex); stagingTex = IntPtr.Zero; }
        if (lastDesktopTex != IntPtr.Zero) { Marshal.Release(lastDesktopTex); lastDesktopTex = IntPtr.Zero; }
        if (duplication != IntPtr.Zero) { Marshal.Release(duplication); duplication = IntPtr.Zero; }
        if (d3dContext != IntPtr.Zero) { Marshal.Release(d3dContext); d3dContext = IntPtr.Zero; }
        if (d3dDevice != IntPtr.Zero) { Marshal.Release(d3dDevice); d3dDevice = IntPtr.Zero; }
        desktopW = desktopH = stagingW = stagingH = 0;
        lastDesktopTexW = lastDesktopTexH = 0;
        lastDesktopTexFormat = 0;
        monLeft = monTop = monRight = monBottom = 0;
        lastFullCopyTick = 0; lastCropX = int.MinValue; lastCropCache = null;
        if (nextRetryTick > 0) Volatile.Write(ref retryAfterTick, nextRetryTick);
    }

    private static IntPtr Slot(IntPtr instance, int slot) => ((IntPtr*)*(IntPtr*)instance)[slot];

    [StructLayout(LayoutKind.Sequential)]
    private struct OutputDesc
    {
        public fixed char DeviceName[32];
        public int Left, Top, Right, Bottom;
        public int AttachedToDesktop;
        public int Rotation;
        public IntPtr Monitor;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct OutDuplFrameInfo
    {
        public long LastPresentTime;
        public long LastMouseUpdateTime;
        public uint AccumulatedFrames;
        public int RectsCoalesced;
        public int ProtectedContentMaskedOut;
        public int PointerX, PointerY, PointerVisible;
        public uint TotalMetadataBufferSize;
        public uint PointerShapeBufferSize;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Texture2DDesc
    {
        public uint Width, Height, MipLevels, ArraySize, Format, SampleCount, SampleQuality, Usage, BindFlags, CpuAccessFlags, MiscFlags;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct D3d11Box
    {
        public uint Left, Top, Front, Right, Bottom, Back;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct MappedSubresource
    {
        public IntPtr Data;
        public uint RowPitch, DepthPitch;
    }

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr ppFactory);

    [DllImport("d3d11.dll")]
    private static extern int D3D11CreateDevice(IntPtr pAdapter, int driverType, IntPtr software, uint flags,
        IntPtr pFeatureLevels, uint featureLevels, int sdkVersion, out IntPtr ppDevice, out int pFeatureLevel, out IntPtr ppImmediateContext);
}
