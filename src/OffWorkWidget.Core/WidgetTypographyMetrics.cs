#nullable enable
using System;

namespace OffWorkWidget.WinUI;

/// <summary>
/// Pure, WinUI-free typography &amp; vertical-spacing calculations for the desktop widget.
/// Keeps small-scale (&lt; 1.0x) vertical compression deterministic and unit-testable
/// while guaranteeing &gt;= 1.0x stays pixel-identical to the reference design.
/// </summary>
internal readonly record struct WidgetTypographyMetrics(
    double SmallScaleT,
    double BodyVerticalMargin,
    double CountdownTopMargin,
    double CountdownBottomMargin,
    double StatsVerticalPadding)
{
    internal static double SnapToDpi(double logical, double physicalScale, double dpi) =>
        Math.Round(logical * physicalScale * dpi) / dpi;

    internal static WidgetTypographyMetrics Compute(double effectiveScale, double physicalScale, double dpi)
    {
        double smallScaleT = Math.Clamp((1.0 - effectiveScale) / 0.5, 0.0, 1.0);
        return new WidgetTypographyMetrics(
            SmallScaleT: smallScaleT,
            BodyVerticalMargin: SnapToDpi(18 - 8 * smallScaleT, physicalScale, dpi),
            CountdownTopMargin: SnapToDpi(3 - 2 * smallScaleT, physicalScale, dpi),
            CountdownBottomMargin: SnapToDpi(8 - 5 * smallScaleT, physicalScale, dpi),
            StatsVerticalPadding: SnapToDpi(7 - 3 * smallScaleT, physicalScale, dpi));
    }
}
