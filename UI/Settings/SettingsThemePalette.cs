#nullable enable
using Microsoft.UI.Xaml.Media;

namespace OffWorkWidget.WinUI;

/// <summary>
/// Shared live-updating theme brush palette for SettingsWindow and all standalone ISettingsSection components.
/// Because brushes are mutated in-place on theme switch, every section automatically reflects Day/Night/Auto changes
/// without holding a reference back to SettingsWindow.
/// </summary>
internal sealed class SettingsThemePalette
{
    internal SolidColorBrush Ink { get; } = new();
    internal SolidColorBrush SubInk { get; } = new();
    internal SolidColorBrush CardBackground { get; } = new();
    internal SolidColorBrush InputBackground { get; } = new();
    internal SolidColorBrush SelectionBackground { get; } = new();
    internal SolidColorBrush AppearanceSelection { get; } = new();
    internal SolidColorBrush AppearanceSelectionRim { get; } = new();
    internal RadialGradientBrush EyeGlass { get; } = new();
    internal RadialGradientBrush ChipHover { get; } = new();
    internal SolidColorBrush RestPresetSelection { get; } = new();
    internal SolidColorBrush RestPresetBorder { get; } = new();
    internal SolidColorBrush TimeHover { get; } = new();
    internal SolidColorBrush TimePressed { get; } = new();
    internal SolidColorBrush Divider { get; } = new();
    internal SolidColorBrush AccentBlue { get; } = new(Windows.UI.Color.FromArgb(255, 0, 122, 255));
    internal SolidColorBrush UpdateHeaderBg { get; } = new(Windows.UI.Color.FromArgb(24, 0, 122, 255));
    internal SolidColorBrush UpdateHeaderHover { get; } = new(Windows.UI.Color.FromArgb(44, 0, 122, 255));
    internal SolidColorBrush UpdateHeaderPressed { get; } = new(Windows.UI.Color.FromArgb(66, 0, 122, 255));
    internal SolidColorBrush UpdateBadgeDot { get; } = new(Windows.UI.Color.FromArgb(255, 255, 59, 48));
    internal SolidColorBrush UpdateErrorInk { get; } = new(Windows.UI.Color.FromArgb(255, 217, 48, 37));
    internal SolidColorBrush UpdateErrorBg { get; } = new(Windows.UI.Color.FromArgb(22, 217, 48, 37));
    internal SolidColorBrush UpdateBtnHover { get; } = new(Windows.UI.Color.FromArgb(255, 0, 110, 235));
    internal SolidColorBrush UpdateBtnPressed { get; } = new(Windows.UI.Color.FromArgb(255, 0, 96, 210));
}
