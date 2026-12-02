#nullable enable
using System;

namespace OffWorkWidget.WinUI;

[Flags]
internal enum AuxiliaryDragSource
{
    None = 0,
    SettingsHeader = 1 << 0,
    ReminderPreview = 1 << 1,
    WelcomeGuide = 1 << 2,
    ScaleRuler = 1 << 3,
    TimeWheel = 1 << 4,

    WindowDrags = SettingsHeader | ReminderPreview | WelcomeGuide,
    ControlDrags = ScaleRuler | TimeWheel
}

/// <summary>
/// Pure state coordinator tracking all auxiliary-window and continuous control drags that share
/// the WinUI UI thread with MainWindow. Distinguishes whole-window drags (which should pause
/// heavy MainWindow UI uploads and pace backdrop hooks) from in-window control drags (such as
/// ScaleRuler live resize preview or TimeWheel scrubbing, which still keep MainWindow preview
/// responsive while asking the cursor-following koi overlay to avoid DWM/Z-order contention).
/// </summary>
internal sealed class AuxiliaryDragCoordinator
{
    AuxiliaryDragSource activeSources;
    IntPtr settingsWindowHandle;
    IntPtr reminderPreviewHandle;
    IntPtr welcomeGuideHandle;

    internal bool IsWindowDragActive => (activeSources & AuxiliaryDragSource.WindowDrags) != 0;
    internal bool IsControlDragActive => (activeSources & AuxiliaryDragSource.ControlDrags) != 0;
    internal bool IsAnyDragActive => activeSources != AuxiliaryDragSource.None;

    internal IntPtr ActiveDraggedWindowHandle
    {
        get
        {
            if ((activeSources & AuxiliaryDragSource.ReminderPreview) != 0 && reminderPreviewHandle != IntPtr.Zero)
                return reminderPreviewHandle;
            if ((activeSources & AuxiliaryDragSource.SettingsHeader) != 0 && settingsWindowHandle != IntPtr.Zero)
                return settingsWindowHandle;
            if ((activeSources & AuxiliaryDragSource.WelcomeGuide) != 0 && welcomeGuideHandle != IntPtr.Zero)
                return welcomeGuideHandle;
            return IntPtr.Zero;
        }
    }

    internal bool SetSourceState(AuxiliaryDragSource source, bool active, IntPtr windowHandle = default)
    {
        if (source == AuxiliaryDragSource.None) return false;
        AuxiliaryDragSource before = activeSources;
        IntPtr beforeHandle = ActiveDraggedWindowHandle;

        if (active)
        {
            activeSources |= source;
            if ((source & AuxiliaryDragSource.SettingsHeader) != 0) settingsWindowHandle = windowHandle;
            if ((source & AuxiliaryDragSource.ReminderPreview) != 0) reminderPreviewHandle = windowHandle;
            if ((source & AuxiliaryDragSource.WelcomeGuide) != 0) welcomeGuideHandle = windowHandle;
        }
        else
        {
            activeSources &= ~source;
            if ((source & AuxiliaryDragSource.SettingsHeader) != 0) settingsWindowHandle = IntPtr.Zero;
            if ((source & AuxiliaryDragSource.ReminderPreview) != 0) reminderPreviewHandle = IntPtr.Zero;
            if ((source & AuxiliaryDragSource.WelcomeGuide) != 0) welcomeGuideHandle = IntPtr.Zero;
        }

        return before != activeSources || beforeHandle != ActiveDraggedWindowHandle;
    }

    internal bool ClearMask(AuxiliaryDragSource mask)
    {
        if (mask == AuxiliaryDragSource.None) return false;
        AuxiliaryDragSource before = activeSources;
        IntPtr beforeHandle = ActiveDraggedWindowHandle;
        activeSources &= ~mask;
        if ((mask & AuxiliaryDragSource.SettingsHeader) != 0) settingsWindowHandle = IntPtr.Zero;
        if ((mask & AuxiliaryDragSource.ReminderPreview) != 0) reminderPreviewHandle = IntPtr.Zero;
        if ((mask & AuxiliaryDragSource.WelcomeGuide) != 0) welcomeGuideHandle = IntPtr.Zero;
        return before != activeSources || beforeHandle != ActiveDraggedWindowHandle;
    }

    internal bool Reset() => ClearMask(AuxiliaryDragSource.WindowDrags | AuxiliaryDragSource.ControlDrags);
}
