#nullable enable
using System;
using System.Diagnostics;
using System.Numerics;
using Windows.Graphics;

namespace OffWorkWidget.WinUI;

internal sealed partial class Koi3DHungryFishWindow
{
    // Shared cursor breadcrumb trail & 6-fish Boids separation state (zero-allocation, thread-safe)
    struct CursorTrailSample
    {
        public double TimeSec;
        public float X, Y;
    }

    const int CursorTrailCapacity = 72;
    static readonly object schoolSync = new();
    static readonly Stopwatch schoolClock = Stopwatch.StartNew();
    static readonly CursorTrailSample[] cursorTrail = new CursorTrailSample[CursorTrailCapacity];
    static int cursorTrailHead = -1;
    static int cursorTrailCount;
    static double lastTrailRecordSec = -1.0;
    static readonly Vector2[] schoolPositions = new Vector2[Koi3DHungerPolicy.MaxSimultaneousFollowFish];
    static readonly bool[] schoolActive = new bool[Koi3DHungerPolicy.MaxSimultaneousFollowFish];

    void ClearSchoolSlotPosition()
    {
        lock (schoolSync)
        {
            if (formationSlot >= 0 && formationSlot < schoolActive.Length)
                schoolActive[formationSlot] = false;
        }
    }

    static double RecordCursorTrail(float cx, float cy)
    {
        double nowSec = schoolClock.Elapsed.TotalSeconds;
        lock (schoolSync)
        {
            if (cursorTrailCount == 0 || nowSec - lastTrailRecordSec >= 0.015)
            {
                cursorTrailHead = (cursorTrailHead + 1) % CursorTrailCapacity;
                cursorTrail[cursorTrailHead] = new CursorTrailSample { TimeSec = nowSec, X = cx, Y = cy };
                if (cursorTrailCount < CursorTrailCapacity) cursorTrailCount++;
                lastTrailRecordSec = nowSec;
            }
        }
        return nowSec;
    }

    static bool SampleCursorTrail(double nowSec, double delaySec, float curX, float curY,
        out float outX, out float outY, out float tanX, out float tanY)
    {
        outX = curX;
        outY = curY;
        tanX = 0f;
        tanY = 0f;
        lock (schoolSync)
        {
            if (cursorTrailCount < 2 || cursorTrailHead < 0) return false;
            double targetTime = nowSec - delaySec;
            int newerIdx = cursorTrailHead;
            int olderIdx = cursorTrailHead;
            for (int step = 0; step < cursorTrailCount; step++)
            {
                int idx = (cursorTrailHead - step + CursorTrailCapacity) % CursorTrailCapacity;
                if (cursorTrail[idx].TimeSec <= targetTime)
                {
                    olderIdx = idx;
                    break;
                }
                newerIdx = idx;
                olderIdx = idx;
            }
            var a = cursorTrail[olderIdx];
            var b = cursorTrail[newerIdx];
            double span = b.TimeSec - a.TimeSec;
            if (span > 0.0001 && olderIdx != newerIdx)
            {
                float frac = (float)Math.Clamp((targetTime - a.TimeSec) / span, 0.0, 1.0);
                outX = a.X + (b.X - a.X) * frac;
                outY = a.Y + (b.Y - a.Y) * frac;
            }
            else
            {
                outX = a.X;
                outY = a.Y;
            }
            // Compute a smoothed tangent over ~6 samples (~90ms) so tiny cursor jitter never flips lateral offsets.
            int prevIdx = (olderIdx - Math.Min(6, cursorTrailCount - 1) + CursorTrailCapacity) % CursorTrailCapacity;
            float dx = cursorTrail[newerIdx].X - cursorTrail[prevIdx].X;
            float dy = cursorTrail[newerIdx].Y - cursorTrail[prevIdx].Y;
            float len = MathF.Sqrt(dx * dx + dy * dy);
            if (len > 4f)
            {
                tanX = dx / len;
                tanY = dy / len;
                return true;
            }
        }
        return false;
    }

    void UpdateSchoolPositionAndSeparation(float x, float y, float sizeFactor, out float sepVx, out float sepVy)
    {
        sepVx = 0f;
        sepVy = 0f;
        float minDist = 58f * sizeFactor;
        lock (schoolSync)
        {
            if (formationSlot >= 0 && formationSlot < schoolPositions.Length)
            {
                schoolPositions[formationSlot] = new Vector2(x, y);
                schoolActive[formationSlot] = true;
            }
            for (int i = 0; i < schoolPositions.Length; i++)
            {
                if (i == formationSlot || !schoolActive[i]) continue;
                float dx = x - schoolPositions[i].X;
                float dy = y - schoolPositions[i].Y;
                float d2 = dx * dx + dy * dy;
                if (d2 >= minDist * minDist) continue;
                float d = MathF.Sqrt(d2);
                if (d < 0.5f)
                {
                    float ang = (formationSlot + 1) * 1.37f;
                    dx = MathF.Cos(ang);
                    dy = MathF.Sin(ang);
                    d = 1f;
                }
                float ratio = (minDist - d) / minDist;
                float push = ratio * MathF.Sqrt(ratio) * 155f;
                sepVx += (dx / d) * push;
                sepVy += (dy / d) * push;
            }
        }
        sepVx = Math.Clamp(sepVx, -170f, 170f);
        sepVy = Math.Clamp(sepVy, -170f, 170f);
    }

    // Follow-cursor smooth 3D chase, breadcrumb school trail, organic U-turn & compact dual-ring idle orbit
    float followX, followY;
    float followVx, followVy;
    bool followInitialized;
    int followFacing = 1; // +1 right (yaw=0), -1 left (yaw=-PI, sweeping across +Z camera side)
    float followYawVel;
    float followTurnArcSign = 1f;
    float followTurnBoost;
    float followTurnCooldown;
    float smoothTanX = 1f, smoothTanY;
    int lastCursorX, lastCursorY;
    float cursorStillSec;
    float trailDropCooldown;
    bool followLaunchRequested;
    double followLaunchRequestedAtSec;

    void StepFollowCursor(double now, float dt, int variant, int tankFishIndex, float fishGrowthScale, RectInt32 widgetRect, bool lightTheme, IKoi3DInteractionTank? tank)
    {
        if (!GetCursorPos(out POINT cur)) return;
        double schoolTime = RecordCursorTrail(cur.X, cur.Y);
        if (!followInitialized)
        {
            if (tank == null) { HideOverlay(); return; }
            float nx, direction, ny;
            if (formationSlot > 0 && tankFishIndex >= 0)
            {
                if (!followLaunchRequested)
                {
                    // Wait politely in line so each fish swims up and splashes out of the tank one by one!
                    if (!tank.TryRequestFishBreachApproach(tankFishIndex, Koi3DExitIntent.FollowCursor))
                    {
                        HideOverlay();
                        return;
                    }
                    followLaunchRequested = true;
                    followLaunchRequestedAtSec = now;
                    HideOverlay();
                    return;
                }
                if (!tank.TryConsumeFishBreachLaunch(tankFishIndex, out nx, out direction, out ny, out _))
                {
                    if (now - followLaunchRequestedAtSec > 8)
                    {
                        tank.CancelFishBreachApproach(tankFishIndex);
                        followLaunchRequested = false;
                    }
                    HideOverlay();
                    return;
                }
            }
            else if (formationSlot > 0)
            {
                HideOverlay();
                return;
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
            smoothTanX = followFacing;
            smoothTanY = 0f;
            // Keep yaw in [-PI, 0] so every turnaround sweeps the nose cleanly across +Z (toward the viewer).
            curYaw = followFacing > 0 ? 0f : -MathF.PI;
            followYawVel = 0f;
            followTurnBoost = 0f;
            followTurnCooldown = 0f;
            curPitch = 0f;
            curRoll = 0f;
            curBend = 0f;
        }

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

        // Compute true rendered koi scale once so formation spacing, orbit radii & Boids separation
        // automatically adapt to baby/adult fish size, compact card mode, widget zoom, and monitor DPI.
        float koiScale = ComputeRenderedKoiScale(fishGrowthScale, widgetRect.Height);
        float sizeFactor = Math.Clamp(koiScale / 0.72f, 0.72f, 1.55f);

        float targetX, targetY;
        bool isOuterRing = formationSlot >= 3;
        float idleCaptureRadius = (isOuterRing ? 175f : 135f) * sizeFactor;
        if (cursorStillSec >= 1.4f && dist < idleCaptureRadius)
        {
            // Compact dual-ring idle orbit scaled to fish size & DPI
            int ringIdx = isOuterRing ? (formationSlot - 3) : formationSlot;
            float basePhase = ringIdx * (MathF.Tau / 3f) + (isOuterRing ? 1.05f : 0f);
            float angSpeed = isOuterRing ? 1.18f : 1.42f;
            float ang = (float)schoolTime * angSpeed + basePhase;
            float orbitRx = (isOuterRing ? (92f + ringIdx * 7f) : (58f + ringIdx * 8f)) * sizeFactor;
            float orbitRy = (isOuterRing ? (30f + ringIdx * 3f) : (20f + ringIdx * 3f)) * sizeFactor;
            targetX = cur.X + MathF.Cos(ang) * orbitRx;
            targetY = cur.Y + 14f * sizeFactor + MathF.Sin(ang * 2f) * orbitRy;
        }
        else if (formationSlot == 0)
        {
            // Lead fish trails behind cursor scaled to its real size so it stays snappy without blocking clicks
            float trailDist = 54f * sizeFactor;
            targetX = dist > 1f ? cur.X - (dxCursor / dist) * trailDist : cur.X - followFacing * trailDist;
            targetY = dist > 1f ? cur.Y - (dyCursor / dist) * trailDist : cur.Y + 14f * sizeFactor;
        }
        else
        {
            // Extra fish (slots 1-5) follow the real cursor breadcrumb trail with staggered time delay
            // + gentle organic lateral S-weave scaled to fish size & DPI.
            double delaySec = formationSlot * 0.12;
            if (SampleCursorTrail(schoolTime, delaySec, cur.X, cur.Y, out float trailX, out float trailY, out float rawTanX, out float rawTanY))
            {
                float tanLerp = MathF.Min(1f, dt * 6.5f);
                smoothTanX += (rawTanX - smoothTanX) * tanLerp;
                smoothTanY += (rawTanY - smoothTanY) * tanLerp;
            }
            float tanLen = MathF.Sqrt(smoothTanX * smoothTanX + smoothTanY * smoothTanY);
            float txDir = tanLen > 0.05f ? smoothTanX / tanLen : followFacing;
            float tyDir = tanLen > 0.05f ? smoothTanY / tanLen : 0f;
            float perpX = -tyDir;
            float perpY = txDir;

            float behindDist = (44f + formationSlot * 15f) * sizeFactor;
            float sideSign = (formationSlot % 2 == 1) ? 1f : -1f;
            float gentleLane = ((formationSlot + 1) / 2) * 14f * sideSign * sizeFactor;
            float weave = MathF.Sin((float)schoolTime * (1.75f + formationSlot * 0.14f) + formationSlot * 1.45f) * (13f * sizeFactor);
            float lateralOffset = gentleLane + weave;

            targetX = trailX - txDir * behindDist + perpX * lateralOffset;
            targetY = trailY - tyDir * behindDist + perpY * lateralOffset;
        }

        float tx = targetX - followX;
        float ty = targetY - followY;

        // Unified jitter-free facing for ALL 6 fish: consistent hysteresis + 0.28s turn cooldown
        // so slot 0 never flickers left/right and slots 1-5 turn symmetrically in both directions.
        followTurnCooldown = MathF.Max(0f, followTurnCooldown - dt);
        int prevFacing = followFacing;
        bool inIdleOrbit = cursorStillSec >= 1.4f && dist < idleCaptureRadius;
        if (followTurnCooldown <= 0f)
        {
            if (followFacing > 0)
            {
                if (followVx < -36f || (tx < -42f && followVx < 12f) || (!inIdleOrbit && MathF.Abs(followVx) < 22f && dxCursor < -44f))
                    followFacing = -1;
            }
            else
            {
                if (followVx > 36f || (tx > 42f && followVx > -12f) || (!inIdleOrbit && MathF.Abs(followVx) < 22f && dxCursor > 44f))
                    followFacing = 1;
            }
        }
        if (followFacing != prevFacing)
        {
            followTurnCooldown = 0.28f;
            followTurnArcSign = MathF.Abs(ty) > 10f ? (ty >= 0f ? 1f : -1f) : -followTurnArcSign;
            followTurnBoost = 1f;
            bool gold = variant is 4 or 5;
            for (int i = 0; i < 3; i++)
            {
                EmitSingleDrop(
                    BufW * 0.5f - prevFacing * (30f + i * 7f) * MathF.Min(1.2f, sizeFactor),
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
        float yawAccel = yawDiff * 78f - followYawVel * 14.5f;
        followYawVel = Math.Clamp(followYawVel + yawAccel * dt, -14.5f, 14.5f);
        curYaw = Math.Clamp(curYaw + followYawVel * dt, -MathF.PI, 0f);
        float turnFrac = MathF.Sin(Math.Clamp(-curYaw, 0f, MathF.PI));

        // Boids separation keeps all 6 fish gliding smoothly around each other without overlapping
        UpdateSchoolPositionAndSeparation(followX, followY, sizeFactor, out float sepVx, out float sepVy);

        float sepWeight = formationSlot == 0 ? 0.35f : 1.0f;
        float desiredVx = Math.Clamp(tx * 4.5f + sepVx * sepWeight, -680f, 680f);
        float desiredVy = Math.Clamp(ty * 4.5f + sepVy * sepWeight, -680f, 680f);
        if (turnFrac > 0.08f)
        {
            float headingX = MathF.Cos(curYaw);
            float forwardAlign = MathF.Max(0.22f, headingX * followFacing);
            desiredVx *= forwardAlign;
            desiredVy += followTurnArcSign * turnFrac * 92f;
        }

        float slotAgility = MathF.Max(4.4f, 6.8f - formationSlot * 0.38f);
        float lerpRate = MathF.Min(1f, dt * (slotAgility + followTurnBoost * 2.4f));
        followVx += (desiredVx - followVx) * lerpRate;
        followVy += (desiredVy - followVy) * lerpRate;
        followX += followVx * dt;
        followY += followVy * dt;

        float speed = MathF.Sqrt(followVx * followVx + followVy * followVy);
        float bobY = MathF.Sin((float)schoolTime * 3.1f + formationSlot * 0.9f) * (speed < 45f ? 3.5f : 1.0f);

        float targetPitch = (cursorStillSec >= 1.4f && dist < idleCaptureRadius)
            ? 0.20f
            : (speed > 18f
                ? Math.Clamp(-followVy / MathF.Max(140f, speed), -0.56f, 0.56f)
                : Math.Clamp(-dyCursor / 180f, -0.22f, 0.22f));
        trailDropCooldown -= dt;
        if (trailDropCooldown <= 0f && speed > 55f)
        {
            trailDropCooldown = 0.20f + (float)Random.Shared.NextDouble() * 0.16f;
            EmitSingleDrop(BufW * 0.5f - followFacing * (42f * MathF.Min(1.2f, sizeFactor)), BufH * 0.52f + ((float)Random.Shared.NextDouble() - 0.5f) * 14f,
                -followFacing * (18f + (float)Random.Shared.NextDouble() * 24f), -12f + (float)Random.Shared.NextDouble() * 28f,
                1.8f + (float)Random.Shared.NextDouble() * 1.3f, 0.55f, variant is 4 or 5);
        }
        StepDrops(dt);
        curPitch += (targetPitch - curPitch) * MathF.Min(1f, dt * 8.5f);

        float turnSign = MathF.Sign(followYawVel);
        float targetRoll = Math.Clamp(followYawVel * 0.048f + (-followVy / 900f) * followFacing, -0.42f, 0.42f);
        curRoll += (targetRoll - curRoll) * MathF.Min(1f, dt * 9.5f);
        float targetBend = Math.Clamp(-followYawVel * 0.082f - turnSign * turnFrac * 0.14f, -0.58f, 0.58f);
        curBend += (targetBend - curBend) * MathF.Min(1f, dt * 11.5f);

        float effort = Math.Clamp(0.55f + speed / 260f + turnFrac * 0.52f + followTurnBoost * 0.25f, 0.55f, 2.0f);
        wagPhase += dt * (6.8f + MathF.Min(14f, speed * 0.036f) + turnFrac * 7.5f + followTurnBoost * 4.0f);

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
