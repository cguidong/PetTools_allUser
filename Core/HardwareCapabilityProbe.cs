#nullable enable
using System;
using System.Runtime.InteropServices;

namespace OffWorkWidget.WinUI;

/// <summary>
/// One-shot startup hardware capability snapshot (CPU cores, RAM, hardware/discrete GPU via DXGI).
/// Zero D3D device creation and zero recurring runtime overhead.
/// </summary>
internal static unsafe class HardwareCapabilityProbe
{
    internal readonly record struct Snapshot(
        int LogicalCores,
        long TotalRamMb,
        bool HasHardwareGpu,
        bool IsDiscreteGpu,
        HardwarePerformanceTier Tier);

    private static readonly object probeLock = new();
    private static Snapshot? cached;
    internal static Snapshot Current
    {
        get
        {
            var snap = cached;
            if (snap.HasValue) return snap.Value;
            return Refresh();
        }
    }

    internal static Snapshot Refresh()
    {
        var snap = ProbeOnce();
        lock (probeLock) { cached = snap; }
        return snap;
    }

    private const int FactoryEnumAdapters1Slot = 12;
    private const int Adapter1GetDesc1Slot = 10;
    private const uint DxgiAdapterFlagSoftware = 2;
    private static readonly Guid IidDxgiFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");

    private static Snapshot ProbeOnce()
    {
        int cores = Math.Max(1, Environment.ProcessorCount);
        long ramMb = QueryTotalRamMb();
        bool hasHardwareGpu, isDiscreteGpu;
        if (D3D11Interop.ForceWarpForTest)
        {
            hasHardwareGpu = false;
            isDiscreteGpu = false;
        }
        else
        {
            ProbeGpu(out hasHardwareGpu, out isDiscreteGpu);
        }
        var tier = EffectFrameRatePolicy.ClassifyHardwareTier(cores, ramMb, hasHardwareGpu, isDiscreteGpu);
        return new Snapshot(cores, ramMb, hasHardwareGpu, isDiscreteGpu, tier);
    }

    private static long QueryTotalRamMb()
    {
        try
        {
            var mem = new MemoryStatusEx { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
            if (GlobalMemoryStatusEx(ref mem) && mem.TotalPhys > 0)
                return (long)(mem.TotalPhys / (1024UL * 1024UL));
        }
        catch { }
        return 8192;
    }

    private static void ProbeGpu(out bool hasHardwareGpu, out bool isDiscreteGpu)
    {
        hasHardwareGpu = false;
        isDiscreteGpu = false;
        IntPtr factory = IntPtr.Zero;
        try
        {
            Guid iid = IidDxgiFactory1;
            if (CreateDXGIFactory1(ref iid, out factory) < 0 || factory == IntPtr.Zero)
                return;

            for (uint i = 0; i < 8; i++)
            {
                IntPtr adapter = IntPtr.Zero;
                int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Slot(factory, FactoryEnumAdapters1Slot))
                    (factory, i, &adapter);
                if (hr < 0 || adapter == IntPtr.Zero) break;
                try
                {
                    DxgiAdapterDesc1 desc;
                    if (((delegate* unmanaged[Stdcall]<IntPtr, DxgiAdapterDesc1*, int>)Slot(adapter, Adapter1GetDesc1Slot))(adapter, &desc) >= 0)
                    {
                        bool isSoftware = (desc.Flags & DxgiAdapterFlagSoftware) != 0;
                        // Microsoft Basic Render Driver uses VendorId 0x1414
                        if (!isSoftware && desc.VendorId != 0x1414)
                        {
                            hasHardwareGpu = true;
                            // Discrete GPUs typically report >= 1024 MiB dedicated VRAM
                            if ((ulong)desc.DedicatedVideoMemory >= 1024UL * 1024UL * 1024UL)
                                isDiscreteGpu = true;
                        }
                    }
                }
                finally { Marshal.Release(adapter); }
            }
        }
        catch
        {
            // Conservative fallback: assume integrated hardware GPU only if probe fails unexpectedly.
            hasHardwareGpu = true;
            isDiscreteGpu = false;
        }
        finally
        {
            if (factory != IntPtr.Zero) Marshal.Release(factory);
        }
    }

    private static IntPtr Slot(IntPtr instance, int slot) => ((IntPtr*)*(IntPtr*)instance)[slot];

    [StructLayout(LayoutKind.Sequential)]
    private struct MemoryStatusEx
    {
        internal uint Length;
        internal uint MemoryLoad;
        internal ulong TotalPhys, AvailPhys, TotalPageFile, AvailPageFile, TotalVirtual, AvailVirtual, AvailExtendedVirtual;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DxgiAdapterDesc1
    {
        internal fixed char Description[128];
        internal uint VendorId, DeviceId, SubSysId, Revision;
        internal UIntPtr DedicatedVideoMemory, DedicatedSystemMemory, SharedSystemMemory;
        internal ulong AdapterLuid;
        internal uint Flags;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    [DllImport("dxgi.dll")]
    private static extern int CreateDXGIFactory1(ref Guid riid, out IntPtr ppFactory);
}
