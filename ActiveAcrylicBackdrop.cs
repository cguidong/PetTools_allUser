using System;
using Microsoft.UI.Composition;
using Microsoft.UI.Composition.SystemBackdrops;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Media;
using Windows.UI;
namespace OffWorkWidget.WinUI;
internal sealed class ActiveAcrylicBackdrop : SystemBackdrop
{
    DesktopAcrylicController? controller;
    SystemBackdropConfiguration? configuration;
    bool isDark;
    internal void UpdateTheme(bool dark)
    {
        isDark = dark;
        if (configuration != null)
            configuration.Theme = dark ? SystemBackdropTheme.Dark : SystemBackdropTheme.Light;
        ApplyFallbackPalette();
    }
    void ApplyFallbackPalette()
    {
        if (controller == null) return;
        try
        {
            controller.FallbackColor = isDark
                ? Color.FromArgb(245, 32, 34, 39)
                : Color.FromArgb(245, 245, 247, 250);
        }
        catch { }
    }
    protected override void OnTargetConnected(ICompositionSupportsSystemBackdrop target, XamlRoot root)
    {
        base.OnTargetConnected(target, root);
        if (!DesktopAcrylicController.IsSupported()) return;
        try
        {
            configuration = new SystemBackdropConfiguration { IsInputActive = true, Theme = isDark ? SystemBackdropTheme.Dark : SystemBackdropTheme.Light };
            SyncSystemAccessibility(target, root);
            controller = new DesktopAcrylicController();
            ApplyFallbackPalette();
            controller.AddSystemBackdropTarget(target);
            controller.SetSystemBackdropConfiguration(configuration);
        }
        catch
        {
            try { controller?.Dispose(); } catch { }
            controller = null;
            configuration = null;
        }
    }
    protected override void OnDefaultSystemBackdropConfigurationChanged(ICompositionSupportsSystemBackdrop target, XamlRoot root)
    {
        base.OnDefaultSystemBackdropConfigurationChanged(target, root);
        try { SyncSystemAccessibility(target, root); } catch { }
    }
    void SyncSystemAccessibility(ICompositionSupportsSystemBackdrop target, XamlRoot root)
    {
        if (configuration == null) return;
        var system = GetDefaultSystemBackdropConfiguration(target, root);
        configuration.HighContrastBackgroundColor = system.HighContrastBackgroundColor;
        configuration.IsHighContrast = system.IsHighContrast;
    }
    protected override void OnTargetDisconnected(ICompositionSupportsSystemBackdrop target)
    {
        base.OnTargetDisconnected(target);
        try { controller?.RemoveSystemBackdropTarget(target); } catch { }
        try { controller?.Dispose(); } catch { }
        controller = null;
        configuration = null;
    }
}
