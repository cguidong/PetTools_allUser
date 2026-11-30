#nullable enable
using System;

namespace OffWorkWidget.WinUI;

internal enum WidgetHostTransitionKind
{
    None = 0,
    ScalePreview = 1,
    PetSwitch = 2,
    StealthSwitch = 3,
    SalaryLayout = 4
}

/// <summary>
/// Enforces single-active-host mutual exclusion across desktop widget layout transitions.
/// Entering a new transition automatically aborts any conflicting active transition
/// via its registered cleanup callback, preventing black frames or window geometry races.
/// </summary>
internal sealed class WidgetTransitionCoordinator
{
    private Action? abortCurrent;

    internal WidgetHostTransitionKind Active { get; private set; } = WidgetHostTransitionKind.None;

    internal bool IsActive(WidgetHostTransitionKind kind) => Active == kind;

    internal void Begin(WidgetHostTransitionKind kind, Action? onAbort = null)
    {
        if (kind == WidgetHostTransitionKind.None)
        {
            AbortActive();
            return;
        }
        if (Active != WidgetHostTransitionKind.None && Active != kind)
            AbortActive();

        Active = kind;
        abortCurrent = onAbort;
    }

    internal void Complete(WidgetHostTransitionKind kind)
    {
        if (Active != kind) return;
        Active = WidgetHostTransitionKind.None;
        abortCurrent = null;
    }

    internal void AbortActive()
    {
        if (Active == WidgetHostTransitionKind.None) return;
        var abort = abortCurrent;
        Active = WidgetHostTransitionKind.None;
        abortCurrent = null;
        abort?.Invoke();
    }
}
