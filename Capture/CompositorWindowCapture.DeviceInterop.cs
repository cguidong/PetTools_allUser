using System;
using System.Runtime.InteropServices;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace OffWorkWidget.WinUI;

internal static partial class CompositorWindowCapture
{
    static void LimitCaptureRate(GraphicsCaptureSession capture, int milliseconds = FrameIntervalMilliseconds)
    {
        if (!Windows.Foundation.Metadata.ApiInformation.IsPropertyPresent(
            "Windows.Graphics.Capture.GraphicsCaptureSession", "MinUpdateInterval")) return;
        try
        {
            var timing = capture.As<IGraphicsCaptureSession5>();
            try { timing.MinUpdateInterval = TimeSpan.FromMilliseconds(milliseconds).Ticks; }
            finally { if (Marshal.IsComObject(timing)) Marshal.ReleaseComObject(timing); }
        }
        catch (Exception error) when (error is COMException || error is UnauthorizedAccessException || error is InvalidCastException || error is NotImplementedException)
        { /* Older capture implementations retain the CPU readback limit. */ }
    }

    static bool IsDeviceLost(Exception error)
    {
        for (Exception? current = error; current != null; current = current.InnerException)
        {
            uint hr = unchecked((uint)current.HResult);
            if (hr is 0x887A0005u /* DXGI_ERROR_DEVICE_REMOVED */
                or 0x887A0006u /* DXGI_ERROR_DEVICE_HUNG */
                or 0x887A0007u /* DXGI_ERROR_DEVICE_RESET */)
                return true;
        }
        return false;
    }

    internal static void ResetSharedDevice()
    {
        IDirect3DDevice? stale;
        lock (sharedDeviceLock)
        {
            stale = sharedCaptureDevice;
            sharedCaptureDevice = null;
            Interlocked.Increment(ref sharedDeviceGeneration);
        }
        // Release all active capture sources BEFORE disposing the shared D3D11 device so
        // in-flight ReadFramesAsync workers never dereference a disposed native device.
        ReleaseAll();
        if (stale != null)
        {
            if (GlassProfile.Enabled) GlassProfile.Event("shared-d3d-reset");
            _ = Task.Run(async () =>
            {
                try { await Task.Delay(250).ConfigureAwait(false); stale.Dispose(); }
                catch { }
            });
        }
    }

    // Returns an AddRef'd native ID3D11Device* backed by the shared WGC capture device so
    // CompositionSwapChainPresenter can perform same-device VRAM-to-VRAM CopySubresourceRegion.
    internal static IntPtr AcquireSharedD3D11DeviceAddRef(out int generation)
    {
        lock (sharedDeviceLock)
        {
            var dev = sharedCaptureDevice;
            if (dev == null)
            {
                try { sharedCaptureDevice = dev = CreateDevice(); }
                catch { generation = Volatile.Read(ref sharedDeviceGeneration); return IntPtr.Zero; }
            }
            generation = Volatile.Read(ref sharedDeviceGeneration);
            try
            {
                var access = dev.As<IDirect3DDxgiInterfaceAccess>();
                try
                {
                    var iid = new Guid("db6f6ddb-ac77-4e88-8253-819df9bbf140"); // IID_ID3D11Device
                    if (access.GetInterface(ref iid, out IntPtr nativeDev) >= 0 && nativeDev != IntPtr.Zero)
                        return nativeDev;
                }
                finally { if (Marshal.IsComObject(access)) Marshal.ReleaseComObject(access); }
            }
            catch { }
            return IntPtr.Zero;
        }
    }

    static IDirect3DDevice? GetOrCreateSharedDevice()
    {
        var existing = Volatile.Read(ref sharedCaptureDevice);
        if (existing != null) return existing;
        lock (sharedDeviceLock)
        {
            if (sharedCaptureDevice != null) return sharedCaptureDevice;
            try { sharedCaptureDevice = CreateDevice(); return sharedCaptureDevice; }
            catch { return null; }
        }
    }

    static unsafe IDirect3DDevice CreateDevice()
    {
        IntPtr native = IntPtr.Zero, context = IntPtr.Zero, dxgi = IntPtr.Zero, wrapped = IntPtr.Zero, multithread = IntPtr.Zero;
        try
        {
            int hr = D3D11CreateDevice(IntPtr.Zero, 1 /* HARDWARE */, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out native, out _, out context);
            if (hr < 0)
            {
                if (context != IntPtr.Zero) { Marshal.Release(context); context = IntPtr.Zero; }
                if (native != IntPtr.Zero) { Marshal.Release(native); native = IntPtr.Zero; }
                hr = D3D11CreateDevice(IntPtr.Zero, 5 /* WARP */, IntPtr.Zero, 0x20, IntPtr.Zero, 0, 7, out native, out _, out context);
            }
            Marshal.ThrowExceptionForHR(hr);
            var mtIid = new Guid("9b7e4e00-342c-4106-a19f-4f2704f689f0");
            if (Marshal.QueryInterface(context, ref mtIid, out multithread) >= 0 && multithread != IntPtr.Zero)
            {
                IntPtr slot = ((IntPtr*)*(IntPtr*)multithread)[5];
                ((delegate* unmanaged[Stdcall]<IntPtr, int, int>)slot)(multithread, 1);
            }
            var iid = new Guid("54ec77fa-1377-44e6-8c32-88fd5f44c84c");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(native, ref iid, out dxgi));
            Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgi, out wrapped));
            return MarshalInterface<IDirect3DDevice>.FromAbi(wrapped);
        }
        finally
        {
            if (multithread != IntPtr.Zero) Marshal.Release(multithread);
            if (wrapped != IntPtr.Zero) Marshal.Release(wrapped);
            if (dxgi != IntPtr.Zero) Marshal.Release(dxgi);
            if (context != IntPtr.Zero) Marshal.Release(context);
            if (native != IntPtr.Zero) Marshal.Release(native);
        }
    }

    internal static async Task<bool> RequestBorderlessAccessAsync()
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 22000)) return false;
        try
        {
            if (!Windows.Foundation.Metadata.ApiInformation.IsTypePresent("Windows.Graphics.Capture.GraphicsCaptureAccess"))
                return false;
            var op = CreateBorderlessAccessOperation();
            if (op == null) return false;
            var status = await op;
            return status == Windows.Security.Authorization.AppCapabilityAccess.AppCapabilityAccessStatus.Allowed;
        }
        catch
        {
            return false;
        }
    }

    static unsafe Windows.Foundation.IAsyncOperation<Windows.Security.Authorization.AppCapabilityAccess.AppCapabilityAccessStatus>? CreateBorderlessAccessOperation()
    {
        IntPtr name = IntPtr.Zero, factory = IntPtr.Zero, opPtr = IntPtr.Zero;
        try
        {
            const string className = "Windows.Graphics.Capture.GraphicsCaptureAccess";
            if (WindowsCreateString(className, (uint)className.Length, out name) < 0 || name == IntPtr.Zero) return null;
            var iid = new Guid("743ED370-06EC-5040-A58A-901F0F757095"); // IGraphicsCaptureAccessStatics
            if (RoGetActivationFactory(name, ref iid, out factory) < 0 || factory == IntPtr.Zero) return null;
            IntPtr slot = ((IntPtr*)*(IntPtr*)factory)[6]; // RequestAccessAsync(GraphicsCaptureAccessKind, IAsyncOperation**)
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, int, out IntPtr, int>)slot)(factory, 0 /* Borderless */, out opPtr);
            if (hr < 0 || opPtr == IntPtr.Zero) return null;
            return MarshalInterface<Windows.Foundation.IAsyncOperation<Windows.Security.Authorization.AppCapabilityAccess.AppCapabilityAccessStatus>>.FromAbi(opPtr);
        }
        finally
        {
            if (opPtr != IntPtr.Zero) Marshal.Release(opPtr);
            if (factory != IntPtr.Zero) Marshal.Release(factory);
            if (name != IntPtr.Zero) WindowsDeleteString(name);
        }
    }

    static GraphicsCaptureItem CreateItem(IntPtr hwnd)
    {
        IntPtr name = IntPtr.Zero, factory = IntPtr.Zero, result = IntPtr.Zero;
        IGraphicsCaptureItemInterop? interop = null;
        try
        {
            const string className = "Windows.Graphics.Capture.GraphicsCaptureItem";
            Marshal.ThrowExceptionForHR(WindowsCreateString(className, (uint)className.Length, out name));
            var iid = new Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(name, ref iid, out factory));
            interop = (IGraphicsCaptureItemInterop)Marshal.GetObjectForIUnknown(factory);
            var itemId = new Guid("79C3F95B-31F7-4EC2-A464-632EF5D30760");
            interop.CreateForWindow(hwnd, ref itemId, out result);
            return MarshalInterface<GraphicsCaptureItem>.FromAbi(result);
        }
        finally
        {
            if (result != IntPtr.Zero) Marshal.Release(result);
            if (interop != null && Marshal.IsComObject(interop)) Marshal.ReleaseComObject(interop);
            if (factory != IntPtr.Zero) Marshal.Release(factory);
            if (name != IntPtr.Zero) WindowsDeleteString(name);
        }
    }

    [ComImport, Guid("67c0ea62-1f85-5061-925a-239be0ac09cb"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IGraphicsCaptureSession5
    {
        void GetIids(out uint count, out IntPtr values);
        void GetRuntimeClassName(out IntPtr value);
        void GetTrustLevel(out int value);
        long MinUpdateInterval { get; set; }
    }

    [ComImport, Guid("f2cdd966-22ae-5ea1-9596-3a289344c3be"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IGraphicsCaptureSession3
    {
        void GetIids(out uint count, out IntPtr values);
        void GetRuntimeClassName(out IntPtr value);
        void GetTrustLevel(out int value);
        bool IsBorderRequired { [return: MarshalAs(UnmanagedType.U1)] get; [param: MarshalAs(UnmanagedType.U1)] set; }
    }

    [ComImport, Guid("a9b3d012-3df2-4ee3-b8d1-8695f457d3c1"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IDirect3DDxgiInterfaceAccess
    {
        [PreserveSig] int GetInterface(ref Guid iid, out IntPtr result);
    }

    [ComImport, Guid("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IGraphicsCaptureItemInterop
    {
        void CreateForWindow(IntPtr hwnd, ref Guid iid, out IntPtr result);
        void CreateForMonitor(IntPtr monitor, ref Guid iid, out IntPtr result);
    }

    [StructLayout(LayoutKind.Sequential)] struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr hwnd, out Rect rect);
    [DllImport("user32.dll")] static extern bool IsWindow(IntPtr hwnd);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr hwnd, StringBuilder text, int count);

    static string ClassName(IntPtr hwnd)
    {
        var text = new StringBuilder(128);
        GetClassName(hwnd, text, text.Capacity);
        return text.ToString();
    }

    [DllImport("d3d11.dll")] static extern int D3D11CreateDevice(IntPtr adapter, uint driver, IntPtr software, uint flags, IntPtr levels, uint levelCount, uint sdk, out IntPtr device, out uint chosen, out IntPtr context);
    [DllImport("d3d11.dll")] static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgi, out IntPtr device);
    [DllImport("combase.dll")] static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string text, uint length, out IntPtr value);
    [DllImport("combase.dll")] static extern int WindowsDeleteString(IntPtr value);
    [DllImport("combase.dll")] static extern int RoGetActivationFactory(IntPtr name, ref Guid iid, out IntPtr factory);
}
