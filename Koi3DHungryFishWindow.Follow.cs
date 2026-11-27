#nullable enable
using System;
using System.Diagnostics;
using System.Numerics;
using Windows.Graphics;

namespace OffWorkWidget.WinUI;

internal sealed partial class Koi3DHungryFishWindow
{
    // Follow-cursor (>= 4h) smooth 3D chase & playful idle-orbit state
    float followX, followY;
    float followVx, followVy;
    bool followInitialized;
    int followFacing = 1; // +1 right (yaw=0), -1 left (yaw=PI)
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
            if (!followLaunchRequested)
            {
                followLaunchRequested = true;
                followLaunchRequestedAtSec = now;
                tank.RequestBreachApproach(Koi3DExitIntent.FollowCursor);
                HideOverlay();
                return;
            }
            if (!tank.TryConsumeBreachLaunch(out float nx, out float direction, out float ny, out _))
            {
                if (now - followLaunchRequestedAtSec > 8)
                {
                    tank.CancelBreachApproach();
                    followLaunchRequested = false;
                }
                HideOverlay();
                return;
            }
            followLaunchRequested = false;
            followInitialized = true;
            followX = widgetRect.X + widgetRect.Width * nx;
            followY = widgetRect.Y + widgetRect.Height * ny;
            followVx = 0f;
            followVy = -140f;
            followFacing = direction >= 0f ? 1 : -1;
            curYaw = followFacing > 0 ? 0f : MathF.PI;
            curPitch = 0f;
            curRoll = 0f;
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
        float trailDist = 54f;
        float targetX, targetY;
        if (cursorStillSec >= 1.4f && dist < 130f)
        {
            // Playful gentle figure-8 orbit beside the stationary cursor, peeking up as if asking for food
            float ang = (float)clock.Elapsed.TotalSeconds * 1.45f;
            targetX = cur.X + MathF.Cos(ang) * 58f;
            targetY = cur.Y + 16f + MathF.Sin(ang * 2f) * 18f;
        }
        else
        {
            targetX = dist > 1f ? cur.X - (dxCursor / dist) * trailDist : cur.X - followFacing * trailDist;
            targetY = dist > 1f ? cur.Y - (dyCursor / dist) * trailDist : cur.Y + 14f;
        }

        float tx = targetX - followX;
        float ty = targetY - followY;
        float desiredVx = Math.Clamp(tx * 4.4f, -680f, 680f);
        float desiredVy = Math.Clamp(ty * 4.4f, -680f, 680f);

        float lerpRate = MathF.Min(1f, dt * 6.8f);
        followVx += (desiredVx - followVx) * lerpRate;
        followVy += (desiredVy - followVy) * lerpRate;
        followX += followVx * dt;
        followY += followVy * dt;

        // Gentle vertical hovering bob when waiting beside the mouse
        float speed = MathF.Sqrt(followVx * followVx + followVy * followVy);
        float bobY = MathF.Sin((float)clock.Elapsed.TotalSeconds * 3.1f) * (speed < 45f ? 3.5f : 1.0f);

        if (followVx > 24f) followFacing = 1;
        else if (followVx < -24f) followFacing = -1;
        else if (MathF.Abs(dxCursor) > 22f) followFacing = dxCursor >= 0f ? 1 : -1;

        // Smooth 3D turnaround (sweeps nose naturally across +Z toward viewer so it feels genuinely 3D)
        float targetYaw = followFacing > 0 ? 0f : MathF.PI;
        float yawDiff = MathF.IEEERemainder(targetYaw - curYaw, MathF.Tau);
        curYaw += yawDiff * MathF.Min(1f, dt * 7.5f);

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

        // Subtle banking roll and body S-curve while turning
        float targetRoll = Math.Clamp(yawDiff * 0.22f + (-followVy / 900f) * followFacing, -0.30f, 0.30f);
        curRoll += (targetRoll - curRoll) * MathF.Min(1f, dt * 8f);
        float targetBend = Math.Clamp(-yawDiff * 0.26f, -0.34f, 0.34f);
        curBend += (targetBend - curBend) * MathF.Min(1f, dt * 9f);

        float effort = Math.Clamp(0.55f + speed / 260f, 0.55f, 1.85f);
        wagPhase += dt * (6.8f + MathF.Min(14f, speed * 0.036f));

        float koiScale = Math.Clamp(Math.Clamp(fishGrowthScale, 0.42f, 1.65f) * (widgetRect.Height / 292.3f), 0.34f, 1.38f);
        PresentFrame(
            (int)MathF.Round(followX - BufW * 0.5f),
            (int)MathF.Round(followY + bobY - BufH * 0.5f),
            variant,
            wagAmp: 0.14f + MathF.Min(0.09f, speed * 0.00022f),
            swimEffort: effort,
            scale: koiScale,
            lightTheme,
            alpha: 1f);
    }

}
