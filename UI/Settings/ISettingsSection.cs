#nullable enable
using Microsoft.UI.Xaml;

namespace OffWorkWidget.WinUI;

/// <summary>
/// Contract for truly decoupled Settings UI section components.
/// Each section owns its private controls and draft state, receives only shared services
/// (palette + preview bridge), and cannot touch any other section's fields at compile time.
/// </summary>
internal interface ISettingsSection
{
    FrameworkElement BuildView();
    void CollectDraft(Settings draft);
}
