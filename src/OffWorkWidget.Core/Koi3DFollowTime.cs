using System;

namespace OffWorkWidget;

internal static class Koi3DFollowTime
{
    internal static double NormalizeHours(double hours)
        => Math.Round(Math.Clamp(hours, 2, 8), MidpointRounding.AwayFromZero);
}
