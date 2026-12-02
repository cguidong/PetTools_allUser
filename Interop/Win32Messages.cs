#nullable enable

namespace OffWorkWidget.WinUI;

// Centralized Win32 window message & DWM attribute constants to avoid magic hex literals.
internal static class Win32Messages
{
    internal const uint WmTimeChange = 0x001E;
    internal const uint WmDisplayChange = 0x007E;
    internal const uint WmPowerBroadcast = 0x0218;
    internal const uint WmDpiChanged = 0x02E0;
    internal const uint WmDwmCompositionChanged = 0x031E;

    internal const int DwmwaNcRenderingPolicy = 2;
    internal const int DwmwaWindowCornerPreference = 33;
    internal const int DwmwaBorderColor = 34;

    internal const int DwmNcrpDisabled = 1;
    internal const int DwmWcpDoNotRound = 1;
    internal const int DwmColorNone = -2;
}
