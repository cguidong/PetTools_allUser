#nullable enable
using System;
using System.Diagnostics;
using System.Numerics;
using Windows.Graphics;

namespace OffWorkWidget.WinUI;

internal sealed partial class Koi3DHungryFishWindow
{
    readonly Koi3DInteractionStateMachine state = new();
    Koi3DHungryMode mode => state.Mode;
    readonly Stopwatch clock = Stopwatch.StartNew();
    double lastTickSec;

    internal void Suspend()
    {
        // A canceled tank approach cannot produce a launch; request a fresh one after resuming.
        state.Reset();
        approachRequested = false;
        jumpStartSec = -1;
        HideOverlay();
    }

    internal void Update(Koi3DHungryMode desiredMode, int variant, float fishGrowthScale, RectInt32 widgetRect, bool lightTheme, IKoi3DInteractionTank? tankRenderer)
    {
        if (shutdown || hwnd == IntPtr.Zero || dibBits == IntPtr.Zero || soloRenderer == null) return;
        double now = clock.Elapsed.TotalSeconds;
        float dt = (float)Math.Clamp(now - lastTickSec, 0.004, 0.05);
        lastTickSec = now;

        if (IsReturningToTank || (mode == Koi3DHungryMode.FollowCursor && desiredMode != Koi3DHungryMode.FollowCursor && BeginReturnToTank()))
        {
            if (returnLanded && desiredMode == Koi3DHungryMode.None)
            {
                tankRenderer?.SetHungryFishAway(false);
                Suspend();
                return;
            }
            StepReturnToTank(now, dt, variant, fishGrowthScale, widgetRect, lightTheme, tankRenderer);
            return;
        }

        if (desiredMode == Koi3DHungryMode.FollowCursor && tankRenderer != null && GetCursorPos(out POINT cursor)
            && state.DecideCursor(Koi3DInteractionMotion.IsInsideTank(cursor.X, cursor.Y, widgetRect.X, widgetRect.Y,
                widgetRect.Width, widgetRect.Height), followInitialized) != Koi3DCursorAction.FollowOutside)
        {
            if (BeginReturnToTank())
                StepReturnToTank(now, dt, variant, fishGrowthScale, widgetRect, lightTheme, tankRenderer);
            else
            {
                if (followLaunchRequested) tankRenderer.CancelBreachApproach();
                followLaunchRequested = false;
                followInitialized = false;
                state.Enter(Koi3DHungryMode.FollowCursor);
                tankRenderer.SetHungryFishAway(false);
                HideOverlay();
            }
            return;
        }

        if (desiredMode == Koi3DHungryMode.None)
        {
            Suspend();
            return;
        }

        if (mode != desiredMode)
        {
            // A longer threshold can return a following fish to the jump stage.
            state.Enter(desiredMode);
            approachRequested = false;
            jumpStartSec = -1;
            if (mode == Koi3DHungryMode.BreachJump)
            {
                jumpSchedule.Enter(now);
            }
            else if (mode == Koi3DHungryMode.FollowCursor)
            {
                tankRenderer?.CancelBreachApproach();
                followInitialized = false;
                followLaunchRequested = false;
            }
        }

        if (mode == Koi3DHungryMode.BreachJump)
            StepBreachJump(now, dt, variant, fishGrowthScale, widgetRect, lightTheme, tankRenderer);
        else if (mode == Koi3DHungryMode.FollowCursor)
            StepFollowCursor(now, dt, variant, fishGrowthScale, widgetRect, lightTheme, tankRenderer);
    }

}
