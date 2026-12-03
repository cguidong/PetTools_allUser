#nullable enable
using System;
using System.Diagnostics;
using System.Numerics;
using Windows.Graphics;

namespace OffWorkWidget.WinUI;

internal sealed partial class Koi3DHungryFishWindow
{
    // Follow-cursor (>= 4h) smooth 3D chase, organic U-turn & playful idle-orbit state
    float followX, followY;
    float followVx, followVy;
    bool followInitialized;
    int followFacing = 1; // +1 right (yaw=0), -1 left (yaw=-PI, sweeping across +Z camera side)
    float followYawVel;
    float followTurnArcSign = 1f;
    float followTurnBoost;
    int lastCursorX, lastCursorY;
    float cursorStillSec;
    float trailDropCooldown;
    bool followLaunchRequested;
    double followLaunchRequestedAtSec;

    void StepFollowCursor(double now, float dt, int variant, float fishGrowthScale, RectInt32 widgetRect, bool lightTheme, IKoi3DInteractionTank? tank)
    {
        if (!GetCursorPos(out POINT cur)) return;
        if (!followInitialized)
        {
            if (tank == null) { HideOverlay(); return; }
            float nx, direction, ny;
            if (formationSlot > 0)
            {
                nx = Math.Clamp(0.24f + ((formationSlot * 0.17f + (float)Random.Shared.NextDouble() * 0.12f) % 0.54f), 0.22f, 0.78f);
                ny = 0.17f;
                direction = (cur.X >= widgetRect.X + widgetRect.Width * nx) ? 1f : -1f;
                EmitSplashBurst(BufW * 0.5f, BufH * 0.58f, 6, upward: true, gold: variant is 4 or 5);
            }
            else
            {
                if (!followLaunchRequested)
                {
                    followLaunchRequested = true;
                    followLaunchRequestedAtSec = now;
                    tank.RequestBreachApproach(Koi3DExitIntent.FollowCursor);
                    HideOverlay();
                    return;
                }
                if (!tank.TryConsumeBreachLaunch(out nx, out direction, out ny, out _))
                {
                    if (now - followLaunchRequestedAtSec > 8)
                    {
                        tank.CancelBreachApproach();
                        followLaunchRequested = false;
                    }
                    HideOverlay();
                    return;
                }
            }
            followLaunchRequested = false;
            followInitialized = true;
            followX = widgetRect.X + widgetRect.Width * nx;
            followY = widgetRect.Y + widgetRect.Height * ny;
            followVx = 0f;
            followVy = -140f;
            followFacing = direction >= 0f ? 1 : -1;
            // Keep yaw in [-PI, 0] so every turnaround sweeps the nose cleanly across +Z (toward the viewer).
            curYaw = followFacing > 0 ? 0f : -MathF.PI;
            followYawVel = 0f;
            followTurnBoost = 0f;
            curPitch = 0f;
            curRoll = 0f;
            curBend = 0f;
        }

        // Swim gently to a trailing point ~54px behind the cursor so it never blocks clicking
        float dxCursor = cur.X - followX;
        float dyCursor = cur.Y - followY;
        float dist = MathF.Sqrt(dxCursor * dxCursor + dyCursor * dyCursor);

        if (Math.Abs(cur.X - lastCursorX) <= 5 && Math.Abs(cur.Y - lastCursorY) <= 5)
            cursorStillSec = MathF.Min(10f, cursorStillSec + dt);
        else
        {
            lastCursorX = cur.X; lastCursorY = cur.Y;
            cursorStillSec = 0f;
        }
        // Staggered school formation: lead fish trails 54px behind cursor, extra fish fan out cleanly behind it
        float trailDist = 54f + formationSlot * 30f;
        float fanSide = (formationSlot % 2 == 1) ? 1f : -1f;
        float fanSpread = formationSlot == 0 ? 0f : ((formationSlot + 1) / 2) * 32f * fanSide;
        float targetX, targetY;
        if (cursorStillSec >= 1.4f && dist < 130f + formationSlot * 34f)
        {
            // Playful staggered figure-8 orbit around the stationary cursor so multiple fish never overlap
            float ang = (float)clock.Elapsed.TotalSeconds * (1.45f - formationSlot * 0.06f) + formationSlot * 1.15f;
            float orbitRx = 58f + formationSlot * 16f;
            float orbitRy = 18f + formationSlot * 6f;
            targetX = cur.X + MathF.Cos(ang) * orbitRx;
            targetY = cur.Y + 16f + formationSlot * 4f + MathF.Sin(ang * 2f) * orbitRy;
        }
        else
        {
            float dirX = dist > 1f ? dxCursor / dist : followFacing;
            float dirY = dist > 1f ? dyCursor / dist : 0f;
            float perpX = -dirY;
            float perpY = dirX;
            targetX = cur.X - dirX * trailDist + perpX * fanSpread;
            targetY = cur.Y - dirY * trailDist + perpY * fanSpread + (dist <= 1f ? 14f : 0f);
        }

        float tx = targetX - followX;
        float ty = targetY - followY;

        // Early reversal detection: start the 3D U-turn as soon as the cursor/target reverses side
        // instead of waiting for smoothed velocity to slide backwards first.
        int prevFacing = followFacing;
        if (followFacing > 0)
        {
            if (tx < -26f || (dxCursor < -24f && followVx < 20f))
                followFacing = -1;
        }
        else
        {
            if (tx > 26f || (dxCursor > 24f && followVx > -20f))
                followFacing = 1;
        }
        if (followFacing != prevFacing)
        {
            followTurnArcSign = MathF.Abs(ty) > 10f ? (ty >= 0f ? 1f : -1f) : -followTurnArcSign;
            followTurnBoost = 1f;
            // Fling 2-3 crisp wake droplets off the whipping tail on sharp reversal
            bool gold = variant is 4 or 5;
            for (int i = 0; i < 3; i++)
            {
                EmitSingleDrop(
                    BufW * 0.5f - prevFacing * (30f + i * 7f),
                    BufH * 0.52f + ((float)Random.Shared.NextDouble() - 0.5f) * 16f,
                    prevFacing * (26f + (float)Random.Shared.NextDouble() * 32f),
                    -18f + (float)Random.Shared.NextDouble() * 36f,
                    1.7f + (float)Random.Shared.NextDouble() * 1.3f,
                    0.46f + (float)Random.Shared.NextDouble() * 0.16f,
                    gold);
            }
        }
        followTurnBoost = MathF.Max(0f, followTurnBoost - dt * 2.4f);

        // Smooth, spring-damped 3D turnaround always sweeping through yaw = -PI/2 (nose toward +Z viewer)
        curYaw = Math.Clamp(curYaw, -MathF.PI, 0f);
        float targetYaw = followFacing > 0 ? 0f : -MathF.PI;
        float yawDiff = targetYaw - curYaw;
        // Critically-damped spring gives a natural ease-in, peak sweep across camera, and soft settle
        float yawAccel = yawDiff * 78f - followYawVel * 14.5f;
        followYawVel = Math.Clamp(followYawVel + yawAccel * dt, -14.5f, 14.5f);
        curYaw = Math.Clamp(curYaw + followYawVel * dt, -MathF.PI, 0f);
        // turnFrac peaks at 1.0 when yaw = -PI/2 (mid-turn facing viewer) and 0.0 when aligned left/right
        float turnFrac = MathF.Sin(Math.Clamp(-curYaw, 0f, MathF.PI));

        // Carve a slight U-turn vertical arc & damp backward sliding mid-turn so it swims around the turn
        float desiredVx = Math.Clamp(tx * 4.5f, -680f, 680f);
        float desiredVy = Math.Clamp(ty * 4.5f, -680f, 680f);
        if (turnFrac > 0.08f)
        {
            // Forward-bias horizontal speed while turning so the fish pivots cleanly instead of sliding tail-first
            float headingX = MathF.Cos(curYaw); // +1 right, 0 mid-turn, -1 left
            float forwardAlign = MathF.Max(0.22f, headingX * followFacing);
            desiredVx *= forwardAlign;
            desiredVy += followTurnArcSign * turnFrac * 92f;
        }

        float slotAgility = MathF.Max(4.2f, 6.8f - formationSlot * 0.42f);
        float lerpRate = MathF.Min(1f, dt * (slotAgility + followTurnBoost * 2.4f));
        followVx += (desiredVx - followVx) * lerpRate;
        followVy += (desiredVy - followVy) * lerpRate;
        followX += followVx * dt;
        followY += followVy * dt;

        // Gentle vertical hovering bob when waiting beside the mouse
        float speed = MathF.Sqrt(followVx * followVx + followVy * followVy);
        float bobY = MathF.Sin((float)clock.Elapsed.TotalSeconds * 3.1f) * (speed < 45f ? 3.5f : 1.0f);

        // Pitch tilts nose up/down toward vertical swim velocity (screen +Y is down, world +Y is up)
        float targetPitch = (cursorStillSec >= 1.4f && dist < 130f)
            ? 0.20f
            : (speed > 18f
                ? Math.Clamp(-followVy / MathF.Max(140f, speed), -0.56f, 0.56f)
                : Math.Clamp(-dyCursor / 180f, -0.22f, 0.22f));
        trailDropCooldown -= dt;
        if (trailDropCooldown <= 0f && speed > 55f)
        {
            trailDropCooldown = 0.20f + (float)Random.Shared.NextDouble() * 0.16f;
            EmitSingleDrop(BufW * 0.5f - followFacing * 44f, BufH * 0.52f + ((float)Random.Shared.NextDouble() - 0.5f) * 14f,
                -followFacing * (18f + (float)Random.Shared.NextDouble() * 24f), -12f + (float)Random.Shared.NextDouble() * 28f,
                1.8f + (float)Random.Shared.NextDouble() * 1.3f, 0.55f, variant is 4 or 5);
        }
        StepDrops(dt);
        curPitch += (targetPitch - curPitch) * MathF.Min(1f, dt * 8.5f);

        // Expressive C-curve spine bend & banking roll synced with 3D turn angular velocity
        float turnSign = MathF.Sign(followYawVel);
        float targetRoll = Math.Clamp(followYawVel * 0.048f + (-followVy / 900f) * followFacing, -0.42f, 0.42f);
        curRoll += (targetRoll - curRoll) * MathF.Min(1f, dt * 9.5f);
        float targetBend = Math.Clamp(-followYawVel * 0.082f - turnSign * turnFrac * 0.14f, -0.58f, 0.58f);
        curBend += (targetBend - curBend) * MathF.Min(1f, dt * 11.5f);

        float effort = Math.Clamp(0.55f + speed / 260f + turnFrac * 0.52f + followTurnBoost * 0.25f, 0.55f, 2.0f);
        wagPhase += dt * (6.8f + MathF.Min(14f, speed * 0.036f) + turnFrac * 7.5f + followTurnBoost * 4.0f);

        float koiScale = Math.Clamp(Math.Clamp(fishGrowthScale, 0.42f, 1.65f) * (widgetRect.Height / 292.3f), 0.34f, 1.38f);
        PresentFrame(
            (int)MathF.Round(followX - BufW * 0.5f),
            (int)MathF.Round(followY + bobY - BufH * 0.5f),
            variant,
            wagAmp: 0.14f + MathF.Min(0.09f, speed * 0.00022f) + turnFrac * 0.10f,
            swimEffort: effort,
            scale: koiScale,
            lightTheme,
            alpha: 1f);
    }

}
