using System;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml.Media;

namespace OffWorkWidget.WinUI;

/// <summary>
/// Hardware capability gate and factory for native <see cref="DesktopAcrylicBackdrop"/>
/// attached to <see cref="Microsoft.UI.Xaml.Controls.SystemBackdropElement"/>.
///
/// IMPORTANT (Windows App SDK 2.2.1): Never attach a custom managed subclass of
/// <see cref="SystemBackdrop"/> to <see cref="Microsoft.UI.Xaml.Controls.SystemBackdropElement"/>
/// on secondary windows. When the window closes and the managed CCW is collected on the GC
/// finalizer thread, native <c>Microsoft.UI.Input.dll</c> triggers a fatal <c>0xC0000409</c>
/// (<c>FAST_FAIL_FATAL_APP_EXIT</c>) crash. The built-in WinRT <see cref="DesktopAcrylicBackdrop"/>
/// avoids this CCW teardown bug completely.
/// </summary>
internal static class ActiveAcrylicBackdrop
{
    internal static bool CanUseHardwareAcrylic()
    {
        try
        {
            if (!DesktopAcrylicController.IsSupported()) return false;
            if (!HardwareCapabilityProbe.Current.HasHardwareGpu) return false;
            return new Windows.UI.ViewManagement.UISettings().AdvancedEffectsEnabled;
        }
        catch { return false; }
    }

    internal static DesktopAcrylicBackdrop? CreateSafeAcrylic()
    {
        if (!CanUseHardwareAcrylic()) return null;
        try { return new DesktopAcrylicBackdrop(); }
        catch { return null; }
    }
}
