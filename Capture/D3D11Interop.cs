#nullable enable
using System;
using System.Runtime.InteropServices;

namespace OffWorkWidget.WinUI;

// Shared native D3D11 / DXGI helpers so WGC capture and CompositionSwapChainPresenter
// stay strictly synchronized on device-lost HRESULTs, Hardware->WARP fallback, and COM lifetime.
internal static unsafe class D3D11Interop
{
    internal static readonly bool ForceWarpForTest = Environment.GetEnvironmentVariable("OFFWORKWIDGET_FORCE_WARP") == "1";

    internal const int DxgiErrorDeviceRemoved = unchecked((int)0x887A0005);
    internal const int DxgiErrorDeviceHung = unchecked((int)0x887A0006);
    internal const int DxgiErrorDeviceReset = unchecked((int)0x887A0007);
    internal const int DxgiErrorDriverInternalError = unchecked((int)0x887A0020);

    internal const uint D3dDriverTypeHardware = 1;
    internal const uint D3dDriverTypeWarp = 5;
    internal const uint D3d11CreateDeviceBgraSupport = 0x20;
    internal const uint D3d11SdkVersion = 7;

    const int MultithreadSetProtectedSlot = 5;
    const int DxgiInterfaceAccessGetInterfaceSlot = 3;
    static readonly Guid IidId3d10Multithread = new("9b7e4e00-342c-4106-a19f-4f2704f689f0");
    static readonly Guid IidDirect3DDxgiInterfaceAccess = new("a9b3d012-3df2-4ee3-b8d1-8695f457d3c1");

    internal static bool IsDeviceLostHr(int hr) =>
        hr == DxgiErrorDeviceRemoved ||
        hr == DxgiErrorDeviceHung ||
        hr == DxgiErrorDeviceReset ||
        hr == DxgiErrorDriverInternalError;

    internal static bool IsDeviceLost(Exception? error)
    {
        for (Exception? current = error; current != null; current = current.InnerException)
        {
            if (IsDeviceLostHr(current.HResult))
                return true;
        }
        return false;
    }

    internal static int CreateHardwareOrWarpDevice(out IntPtr device, out IntPtr context)
    {
        device = IntPtr.Zero;
        context = IntPtr.Zero;
        int hr = ForceWarpForTest
            ? unchecked((int)0x887A0004)
            : D3D11CreateDevice(
                IntPtr.Zero, D3dDriverTypeHardware, IntPtr.Zero,
                D3d11CreateDeviceBgraSupport, IntPtr.Zero, 0, D3d11SdkVersion,
                out device, out _, out context);
        if (hr < 0)
        {
            SafeRelease(ref context);
            SafeRelease(ref device);
            hr = D3D11CreateDevice(
                IntPtr.Zero, D3dDriverTypeWarp, IntPtr.Zero,
                D3d11CreateDeviceBgraSupport, IntPtr.Zero, 0, D3d11SdkVersion,
                out device, out _, out context);
        }
        return hr;
    }

    // Raw QI + vtable call avoiding shared CLR [ComImport] RCW ReleaseComObject races across threads.
    internal static int TryGetDxgiInterface(object winrtObject, Guid interfaceIid, out IntPtr nativeInterface)
    {
        nativeInterface = IntPtr.Zero;
        if (winrtObject is not WinRT.IWinRTObject winrt) return unchecked((int)0x80004002);
        IntPtr thisPtr = winrt.NativeObject.ThisPtr;
        if (thisPtr == IntPtr.Zero) return unchecked((int)0x80000013); // RO_E_CLOSED
        Guid accessIid = IidDirect3DDxgiInterfaceAccess;
        int hr = Marshal.QueryInterface(thisPtr, ref accessIid, out IntPtr accessPtr);
        if (hr < 0 || accessPtr == IntPtr.Zero) return hr < 0 ? hr : unchecked((int)0x80004002);
        try
        {
            IntPtr slot = ((IntPtr*)*(IntPtr*)accessPtr)[DxgiInterfaceAccessGetInterfaceSlot];
            Guid targetIid = interfaceIid;
            IntPtr localNative = IntPtr.Zero;
            int ghr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)slot)(accessPtr, &targetIid, &localNative);
            nativeInterface = localNative;
            return ghr;
        }
        finally
        {
            Marshal.Release(accessPtr);
        }
    }

    internal static void EnableMultithreadProtection(IntPtr d3dContext)
    {
        if (d3dContext == IntPtr.Zero) return;
        IntPtr multithread = IntPtr.Zero;
        try
        {
            Guid mtIid = IidId3d10Multithread;
            if (Marshal.QueryInterface(d3dContext, ref mtIid, out multithread) >= 0 && multithread != IntPtr.Zero)
            {
                IntPtr slot = ((IntPtr*)*(IntPtr*)multithread)[MultithreadSetProtectedSlot];
                ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)slot)(multithread, 1);
            }
        }
        finally
        {
            SafeRelease(ref multithread);
        }
    }

    internal static void SafeRelease(ref IntPtr comPtr)
    {
        if (comPtr != IntPtr.Zero)
        {
            Marshal.Release(comPtr);
            comPtr = IntPtr.Zero;
        }
    }

    internal static void SafeReleaseCom(object? comObject)
    {
        if (comObject != null && Marshal.IsComObject(comObject))
            Marshal.ReleaseComObject(comObject);
    }

    [ComImport, Guid("a9b3d012-3df2-4ee3-b8d1-8695f457d3c1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IDirect3DDxgiInterfaceAccess
    {
        [PreserveSig] int GetInterface(ref Guid iid, out IntPtr result);
    }

    [DllImport("d3d11.dll")]
    static extern int D3D11CreateDevice(
        IntPtr adapter, uint driverType, IntPtr software, uint flags,
        IntPtr featureLevels, uint featureLevelsCount, uint sdkVersion,
        out IntPtr device, out uint featureLevel, out IntPtr immediateContext);
}
