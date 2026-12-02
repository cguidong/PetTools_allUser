using System;
using OffWorkWidget.WinUI;
using Xunit;

namespace OffWorkWidget.Tests;

public sealed class AuxiliaryDragCoordinatorTests
{
    [Fact]
    public void SettingsHeaderDrag_ActivatesWindowAndAnyDragAndTracksHandle()
    {
        var coord = new AuxiliaryDragCoordinator();
        var hwnd = new IntPtr(0x1001);

        Assert.False(coord.IsWindowDragActive);
        Assert.False(coord.IsControlDragActive);
        Assert.False(coord.IsAnyDragActive);
        Assert.Equal(IntPtr.Zero, coord.ActiveDraggedWindowHandle);

        Assert.True(coord.SetSourceState(AuxiliaryDragSource.SettingsHeader, true, hwnd));
        Assert.True(coord.IsWindowDragActive);
        Assert.False(coord.IsControlDragActive);
        Assert.True(coord.IsAnyDragActive);
        Assert.Equal(hwnd, coord.ActiveDraggedWindowHandle);

        // Idempotent repeat returns false
        Assert.False(coord.SetSourceState(AuxiliaryDragSource.SettingsHeader, true, hwnd));

        Assert.True(coord.SetSourceState(AuxiliaryDragSource.SettingsHeader, false));
        Assert.False(coord.IsWindowDragActive);
        Assert.False(coord.IsAnyDragActive);
        Assert.Equal(IntPtr.Zero, coord.ActiveDraggedWindowHandle);
    }

    [Fact]
    public void ControlDrag_OnlySetsControlAndAnyDrag_NotWindowDrag()
    {
        var coord = new AuxiliaryDragCoordinator();

        Assert.True(coord.SetSourceState(AuxiliaryDragSource.ScaleRuler, true));
        Assert.False(coord.IsWindowDragActive);
        Assert.True(coord.IsControlDragActive);
        Assert.True(coord.IsAnyDragActive);
        Assert.Equal(IntPtr.Zero, coord.ActiveDraggedWindowHandle);

        Assert.True(coord.SetSourceState(AuxiliaryDragSource.TimeWheel, true));
        Assert.True(coord.SetSourceState(AuxiliaryDragSource.ScaleRuler, false));
        Assert.True(coord.IsControlDragActive);
        Assert.True(coord.IsAnyDragActive);

        Assert.True(coord.SetSourceState(AuxiliaryDragSource.TimeWheel, false));
        Assert.False(coord.IsControlDragActive);
        Assert.False(coord.IsAnyDragActive);
    }

    [Fact]
    public void OverlappingWindowDrags_PreserveActiveStateUntilAllEnd()
    {
        var coord = new AuxiliaryDragCoordinator();
        var settingsHwnd = new IntPtr(0x2001);
        var previewHwnd = new IntPtr(0x2002);
        var guideHwnd = new IntPtr(0x2003);

        coord.SetSourceState(AuxiliaryDragSource.SettingsHeader, true, settingsHwnd);
        coord.SetSourceState(AuxiliaryDragSource.ReminderPreview, true, previewHwnd);
        Assert.Equal(previewHwnd, coord.ActiveDraggedWindowHandle);

        // Ending ReminderPreview falls back cleanly to SettingsHeader
        coord.SetSourceState(AuxiliaryDragSource.ReminderPreview, false);
        Assert.True(coord.IsWindowDragActive);
        Assert.Equal(settingsHwnd, coord.ActiveDraggedWindowHandle);

        // WelcomeGuide works independently
        coord.SetSourceState(AuxiliaryDragSource.WelcomeGuide, true, guideHwnd);
        coord.ClearMask(AuxiliaryDragSource.SettingsHeader | AuxiliaryDragSource.ReminderPreview);
        Assert.True(coord.IsWindowDragActive);
        Assert.Equal(guideHwnd, coord.ActiveDraggedWindowHandle);

        Assert.True(coord.Reset());
        Assert.False(coord.IsWindowDragActive);
        Assert.False(coord.IsAnyDragActive);
        Assert.Equal(IntPtr.Zero, coord.ActiveDraggedWindowHandle);
    }
}
