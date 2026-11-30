namespace OffWorkWidget.WinUI;

internal enum Koi3DHungryMode { None, BreachJump, FollowCursor, ReturnToTank }
internal enum Koi3DCursorAction { StayInTank, ReturnToTank, FollowOutside }

// Coordinates transitions only. It knows nothing about Win32, drawing or tank physics.
internal sealed class Koi3DInteractionStateMachine
{
    internal Koi3DHungryMode Mode { get; private set; }
    internal bool IsReturning => Mode == Koi3DHungryMode.ReturnToTank;

    internal void Enter(Koi3DHungryMode mode) => Mode = mode;
    internal void Reset() => Mode = Koi3DHungryMode.None;

    internal bool TryBeginReturn(bool hasActiveFollower)
    {
        if (IsReturning) return true;
        if (Mode != Koi3DHungryMode.FollowCursor || !hasActiveFollower) return false;
        Mode = Koi3DHungryMode.ReturnToTank;
        return true;
    }

    internal Koi3DCursorAction DecideCursor(bool insideTank, bool hasActiveFollower)
    {
        if (IsReturning) return Koi3DCursorAction.ReturnToTank;
        if (!insideTank) return Koi3DCursorAction.FollowOutside;
        return Mode == Koi3DHungryMode.FollowCursor && hasActiveFollower
            ? Koi3DCursorAction.ReturnToTank : Koi3DCursorAction.StayInTank;
    }
}
