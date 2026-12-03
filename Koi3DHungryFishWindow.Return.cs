#nullable enable
using System;
using System.Diagnostics;
using System.Numerics;
using Windows.Graphics;

namespace OffWorkWidget.WinUI;

internal sealed partial class Koi3DHungryFishWindow
{
    bool returnInitialized, returnLanded;
    double returnStartSec;
    float returnDuration;
    Vector2 returnFrom, returnTo, returnVelocity;
    float returnNormX;
    Vector2? returnCursorTarget;
    float returnDelayRemaining;

    internal bool IsReturningToTank => isReturningToTank;

    internal bool BeginReturnToTank(float delaySeconds = 0f)
    {
        if (shutdown) return false;
        lock (stateLock)
        {
            if (shutdown) return false;
            if (isReturningToTank) return true;
            if (!isFollowActive) return false;
            pendingReturnDelaySec = MathF.Max(0f, delaySeconds);
            returnRequested = true;
            isReturningToTank = true;
            isFollowActive = false;
        }
        SignalWake();
        return true;
    }

    bool BeginReturnToTankOnWorker(float delaySeconds = 0f)
    {
        if (state.IsReturning) return true;
        if (!state.TryBeginReturn(followInitialized))
        {
            isReturningToTank = false;
            return false;
        }
        returnInitialized = returnLanded = false;
        returnDelayRemaining = MathF.Max(returnDelayRemaining, MathF.Max(0f, delaySeconds));
        returnCursorTarget = null;
        approachRequested = false;
        jumpStartSec = -1;
        isReturningToTank = true;
        isFollowActive = false;
        return true;
    }

    void StepReturnToTank(double now, float dt, int variant, int tankFishIndex, float scale, RectInt32 rect, bool light, IKoi3DInteractionTank? tank)
    {
        if (tank == null) { SuspendOnWorker(); return; }
        if (returnLanded)
        {
            HideOverlayOnWorker();
            bool stillAway = formationSlot == 0 ? tank.HungryFishAway : (tankFishIndex >= 0 && tank.IsFishAway(tankFishIndex));
            if (!stillAway || (returnLandedAtSec >= 0 && now - returnLandedAtSec >= 1.5))
            {
                if (stillAway)
                {
                    if (formationSlot == 0) tank.SetHungryFishAway(false);
                    else if (tankFishIndex >= 0) tank.SetFishAway(tankFishIndex, false);
                }
                returnLandedAtSec = -1;
                state.Reset();
                isReturningToTank = false;
            }
            return;
        }
        // Staggered sequential return: hold cleanly outside the tank with gentle deceleration while earlier fish dive in.
        if (!returnInitialized && returnDelayRemaining > 0f)
        {
            returnDelayRemaining = MathF.Max(0f, returnDelayRemaining - dt);
            float damp = MathF.Max(0f, 1f - dt * 5.0f);
            followVx *= damp;
            followVy *= damp;
            followX += followVx * dt;
            followY += followVy * dt;
            if (MathF.Abs(followVx) > 14f) followFacing = followVx >= 0f ? 1 : -1;
            float wTargetYaw = followFacing > 0 ? 0f : -MathF.PI;
            curYaw = Math.Clamp(curYaw, -MathF.PI, 0f);
            float wYawDiff = wTargetYaw - curYaw;
            curYaw += wYawDiff * MathF.Min(1f, dt * 7.5f);
            float wSpeed = MathF.Sqrt(followVx * followVx + followVy * followVy);
            curPitch += (Math.Clamp(-followVy / MathF.Max(140f, wSpeed), -0.35f, 0.35f) - curPitch) * MathF.Min(1f, dt * 8f);
            curRoll += (Math.Clamp(wYawDiff * 0.16f, -0.25f, 0.25f) - curRoll) * MathF.Min(1f, dt * 8f);
            curBend += (Math.Clamp(-wYawDiff * 0.24f, -0.35f, 0.35f) - curBend) * MathF.Min(1f, dt * 9f);
            wagPhase += dt * (7.5f + MathF.Min(8f, wSpeed * 0.025f));
            float waitScale = ComputeRenderedKoiScale(scale, rect.Height);
            PresentFrame((int)MathF.Round(followX - BufW * 0.5f), (int)MathF.Round(followY - BufH * 0.5f),
                variant, 0.15f, 1.0f, waitScale, light, 1f);
            return;
        }
        // Hovering into the tank is a return command even without a click.
        // Keep the latest in-tank cursor position until the actual landing.
        if (GetCursorPos(out POINT cursor) && Koi3DInteractionMotion.IsInsideTank(cursor.X, cursor.Y,
            rect.X, rect.Y, rect.Width, rect.Height))
            returnCursorTarget = new Vector2((cursor.X - rect.X) / Math.Max(1f, rect.Width),
                (cursor.Y - rect.Y) / Math.Max(1f, rect.Height));
        if (!returnInitialized)
        {
            returnInitialized = true;
            returnStartSec = now;
            returnFrom = new Vector2(followX, followY);
            tank.PrepareCursorReturn((followX - rect.X) / Math.Max(1f, rect.Width), out returnNormX, out float normY);
            returnTo = new Vector2(rect.X + returnNormX * rect.Width, rect.Y + normY * rect.Height);
            returnDuration = Math.Clamp(Vector2.Distance(returnFrom, returnTo) / 480f, 0.45f, 1.8f);
            returnVelocity = new Vector2(Math.Clamp(followVx, -300f, 300f), Math.Clamp(followVy, -300f, 300f));
            float maxInitialSpeed = Math.Clamp(Vector2.Distance(returnFrom, returnTo) / returnDuration * 1.4f, 60f, 300f);
            if (returnVelocity.LengthSquared() > maxInitialSpeed * maxInitialSpeed)
                returnVelocity = Vector2.Normalize(returnVelocity) * maxInitialSpeed;
            Array.Clear(drops);
        }
        float t = (float)((now - returnStartSec) / returnDuration);
        var path = Koi3DInteractionMotion.EvaluateReturnPath(t, returnFrom, returnVelocity, returnTo, returnDuration);
        if (t >= 1f)
        {
            returnLanded = true;
            returnLandedAtSec = now;
            if (formationSlot == 0) tank.CompleteBreachLanding(returnNormX, followFacing, returnCursorTarget); else if (tankFishIndex >= 0) tank.CompleteFishBreachLanding(tankFishIndex, returnNormX, followFacing, returnCursorTarget);
            HideOverlay();
            return;
        }
        float speed = path.Velocity.Length();
        if (t > 0.45f && returnCursorTarget is Vector2 target)
        {
            float dx = rect.X + target.X * rect.Width - path.Position.X;
            if (MathF.Abs(dx) > 6f) followFacing = dx >= 0f ? 1 : -1;
        }
        else if (MathF.Abs(path.Velocity.X) > 15f) followFacing = path.Velocity.X >= 0f ? 1 : -1;
        float targetYaw = followFacing > 0 ? 0f : MathF.PI;
        float yawDiff = MathF.IEEERemainder(targetYaw - curYaw, MathF.Tau);
        curYaw += yawDiff * MathF.Min(1f, dt * 7.5f);
        curPitch += (Math.Clamp(-path.Velocity.Y / MathF.Max(140f, speed), -0.4f, 0.6f) - curPitch) * MathF.Min(1f, dt * 8.5f);
        curRoll += (Math.Clamp(yawDiff * 0.16f, -0.22f, 0.22f) - curRoll) * MathF.Min(1f, dt * 8f);
        curBend += (Math.Clamp(-yawDiff * 0.20f, -0.30f, 0.30f) - curBend) * MathF.Min(1f, dt * 8f);
        wagPhase += dt * (7f + MathF.Min(10f, speed * 0.025f));
        float renderedScale = ComputeRenderedKoiScale(scale, rect.Height);
        PresentFrame((int)MathF.Round(path.Position.X - BufW * 0.5f), (int)MathF.Round(path.Position.Y - BufH * 0.5f),
            variant, 0.16f, 1.2f, renderedScale, light, 1f);
    }

}
