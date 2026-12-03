#nullable enable
using System;
using System.Diagnostics;
using System.Numerics;
using System.Threading;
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
        if (shutdown) return;
        lock (stateLock)
        {
            if (shutdown || !pendingInput.HasInput) return;
            pendingInput = default;
            suspendRequested = true;
            returnRequested = false;
            isReturningToTank = false;
            isFollowActive = false;
        }
        // Hide visually right away without blocking UI thread; worker thread resets state immediately.
        IntPtr h = Volatile.Read(ref sharedHwnd);
        if (h != IntPtr.Zero) ShowWindowAsync(h, 0 /* SW_HIDE */);
        SignalWake();
    }

    void SuspendOnWorker()
    {
        // A canceled tank approach cannot produce a launch; request a fresh one after resuming.
        state.Reset();
        returnDelayRemaining = 0f;
        approachRequested = false;
        followLaunchRequested = false;
        followInitialized = false;
        jumpStartSec = -1;
        isReturningToTank = false;
        isFollowActive = false;
        HideOverlayOnWorker();
    }

    internal void Update(Koi3DHungryMode desiredMode, int variant, float fishGrowthScale, RectInt32 widgetRect, bool lightTheme, IKoi3DInteractionTank? tankRenderer, int targetMoveFps = 60, int tankFishIndex = -1)
    {
        if (shutdown) return;
        bool shouldWake;
        lock (stateLock)
        {
            if (shutdown) return;
            bool modeChanged = !pendingInput.HasInput || pendingInput.DesiredMode != desiredMode;
            pendingInput = new OverlayInput
            {
                DesiredMode = desiredMode,
                Variant = variant,
                TankFishIndex = tankFishIndex,
                FishGrowthScale = fishGrowthScale,
                WidgetRect = widgetRect,
                LightTheme = lightTheme,
                Tank = tankRenderer,
                TargetMoveFps = Math.Clamp(targetMoveFps, 30, 120),
                HasInput = true
            };
            shouldWake = modeChanged || !isShown;
        }
        if (shouldWake) SignalWake();
    }

    void TickOnWorker(Koi3DHungryMode desiredMode, int variant, int tankFishIndex, float fishGrowthScale, RectInt32 widgetRect, bool lightTheme, IKoi3DInteractionTank? tankRenderer)
    {
        if (shutdown || hwnd == IntPtr.Zero || dibBits == IntPtr.Zero || soloRenderer == null) return;
        double now = clock.Elapsed.TotalSeconds;
        float dt = (float)Math.Clamp(now - lastTickSec, 0.004, 0.05);
        lastTickSec = now;

        if (state.IsReturning || (mode == Koi3DHungryMode.FollowCursor && desiredMode != Koi3DHungryMode.FollowCursor && BeginReturnToTankOnWorker(formationSlot * 0.30f)))
        {
            isReturningToTank = state.IsReturning;
            isFollowActive = false;
            if (returnLanded && desiredMode == Koi3DHungryMode.None)
            {
                if (formationSlot == 0) tankRenderer?.SetHungryFishAway(false); else if (tankFishIndex >= 0) tankRenderer?.SetFishAway(tankFishIndex, false);
                SuspendOnWorker();
                return;
            }
            StepReturnToTank(now, dt, variant, tankFishIndex, fishGrowthScale, widgetRect, lightTheme, tankRenderer);
            isReturningToTank = state.IsReturning;
            return;
        }

        if (desiredMode == Koi3DHungryMode.FollowCursor && tankRenderer != null && GetCursorPos(out POINT cursor)
            && state.DecideCursor(Koi3DInteractionMotion.IsInsideTank(cursor.X, cursor.Y, widgetRect.X, widgetRect.Y,
                widgetRect.Width, widgetRect.Height), followInitialized) != Koi3DCursorAction.FollowOutside)
        {
            if (BeginReturnToTankOnWorker(formationSlot * 0.28f))
            {
                isReturningToTank = state.IsReturning;
                isFollowActive = false;
                StepReturnToTank(now, dt, variant, tankFishIndex, fishGrowthScale, widgetRect, lightTheme, tankRenderer);
                isReturningToTank = state.IsReturning;
            }
            else
            {
                if (followLaunchRequested) { if (formationSlot == 0) tankRenderer.CancelBreachApproach(); else if (tankFishIndex >= 0) tankRenderer.CancelFishBreachApproach(tankFishIndex); }
                followLaunchRequested = false;
                followInitialized = false;
                isFollowActive = false;
                isReturningToTank = false;
                state.Enter(Koi3DHungryMode.FollowCursor);
                if (formationSlot == 0) tankRenderer.SetHungryFishAway(false); else if (tankFishIndex >= 0) tankRenderer.SetFishAway(tankFishIndex, false);
                HideOverlayOnWorker();
            }
            return;
        }

        if (desiredMode == Koi3DHungryMode.None)
        {
            SuspendOnWorker();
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
                if (formationSlot == 0) tankRenderer?.CancelBreachApproach(); else if (tankFishIndex >= 0) tankRenderer?.CancelFishBreachApproach(tankFishIndex);
                followInitialized = false;
                followLaunchRequested = false;
            }
        }

        if (mode == Koi3DHungryMode.BreachJump)
        {
            isFollowActive = false;
            StepBreachJump(now, dt, variant, tankFishIndex, fishGrowthScale, widgetRect, lightTheme, tankRenderer);
        }
        else if (mode == Koi3DHungryMode.FollowCursor)
        {
            StepFollowCursor(now, dt, variant, tankFishIndex, fishGrowthScale, widgetRect, lightTheme, tankRenderer);
            isFollowActive = followInitialized && !state.IsReturning;
        }
        isReturningToTank = state.IsReturning;
    }
}
