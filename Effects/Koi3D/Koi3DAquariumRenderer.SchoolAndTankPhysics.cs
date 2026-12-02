#nullable enable
using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using Microsoft.UI.Xaml.Media.Imaging;
using OffWorkWidget;

namespace OffWorkWidget.WinUI;

internal sealed unsafe partial class Koi3DAquariumRenderer
{
    void UpdateSmallFish(float dt, float t)
    {
        int effSmall = bigKois.Count >= 2 ? 0 : activeSmallFishCount;
        int count = Math.Min(effSmall, smallFish.Count);
        for (int i = 0; i < count; i++)
        {
            var f = smallFish[i];
            FoodPellet? nearestFood = FindNearestSmallFishFood(f.Pos, out float foodDist);

            Vector3 sep = Vector3.Zero, ali = Vector3.Zero, coh = Vector3.Zero;
            int neighbors = 0;
            for (int j = 0; j < count; j++)
            {
                if (i == j) continue;
                var o = smallFish[j];
                Vector3 diff = f.Pos - o.Pos;
                float distSq = diff.LengthSquared();
                if (distSq < 2.2f && distSq > 0.0001f)
                {
                    float d = MathF.Sqrt(distSq);
                    neighbors++;
                    ali += o.Vel;
                    coh += o.Pos;
                    if (d < 0.58f) sep += diff * ((0.58f - d) / d);
                }
            }

            Vector3 accel = Vector3.Zero;
            if (neighbors > 0)
            {
                ali = SafeNormalize(ali / neighbors, f.Dir) * (nearestFood != null ? 0.38f : 0.80f);
                coh = (coh / neighbors - f.Pos) * (nearestFood != null ? 0.16f : 0.40f);
                accel += ali + coh + sep * 2.6f;
            }

            float distBig = float.PositiveInfinity;
            float avoidR = 1.15f;
            bool anyBigFlee = false;
            for (int bi = 0; bi < bigKois.Count; bi++)
            {
                if (bi == HungryFishIndex && hungryFishAway) continue;
                var bk = bigKois[bi];
                Vector3 fromBig = f.Pos - bk.Pos;
                float dB = fromBig.Length();
                float rB = bk.State == KoiBehavior.Flee ? 2.2f : (bk.State == KoiBehavior.Feed ? 1.55f : 1.15f);
                if (dB < distBig) { distBig = dB; avoidR = rB; }
                if (dB < rB && dB > 0.01f)
                {
                    if (bk.State == KoiBehavior.Flee) anyBigFlee = true;
                    float push = (1f - dB / rB) * (bk.State == KoiBehavior.Flee ? 8.5f : (bk.State == KoiBehavior.Feed ? 5.2f : 3.2f));
                    accel += SafeNormalize(fromBig, Vector3.UnitX) * push;
                }
            }

            if (nearestFood != null)
            {
                Vector3 toFood = nearestFood.Pos - f.Pos;
                float yieldFactor = distBig < avoidR
                    ? Math.Clamp((distBig - 0.55f) / MathF.Max(0.2f, avoidR - 0.55f), 0.12f, 1f)
                    : 1f;
                if (toFood.LengthSquared() > 0.0001f) accel += Vector3.Normalize(toFood) * (4.8f * yieldFactor);
                if (foodDist < 0.30f) ConsumePellet(nearestFood, f.Pos, isBig: false);
            }
            else
            {
                accel.X += MathF.Sin(t * 0.9f + i * 2.1f) * 0.48f + windBias * 0.15f;
                accel.Y += MathF.Cos(t * 0.8f + i * 1.7f) * 0.20f;
                accel.Z += MathF.Sin(t * 0.7f + i * 3.3f) * 0.38f;
                float followWave = MathF.Sin(t * 0.28f + i * 0.4f);
                if (i < 3 && bigKois.Count == 1 && !hungryFishAway && bigKois[0].State == KoiBehavior.Cruise
                    && distBig > avoidR + 0.35f && f.ImitationTime <= 0f && followWave > 0.35f)
                {
                    var leader = bigKois[0];
                    Vector3 right = SafeNormalize(new Vector3(-leader.SmoothDir.Z, 0f, leader.SmoothDir.X), Vector3.UnitZ);
                    Vector3 followSlot = leader.Pos - leader.SmoothDir * (1.65f + i * 0.55f)
                        + right * ((i - 1) * 0.45f) + new Vector3(0f, -0.08f * i, 0f);
                    followSlot = new Vector3(
                        Math.Clamp(followSlot.X, -SwimHalfW + 0.75f, SwimHalfW - 0.75f),
                        Math.Clamp(followSlot.Y, SwimMinY + 0.38f, SwimMaxY - 0.38f),
                        Math.Clamp(followSlot.Z, -SwimHalfD + 0.65f, SwimHalfD - 0.65f));
                    Vector3 toSlot = followSlot - f.Pos;
                    float slotDist = toSlot.Length();
                    if (slotDist > 0.38f && slotDist < 4.5f)
                    {
                        float ramp = Math.Clamp((followWave - 0.35f) / 0.25f, 0f, 1f);
                        accel += (toSlot / slotDist) * (1.10f * ramp);
                    }
                }
            }

            if (nearestFood != null || hungryFishAway || bigKois.Count != 1 || bigKois[0].State != KoiBehavior.Cruise)
                f.ImitationDelay = f.ImitationTime = 0f;
            if (f.ImitationDelay > 0f)
            {
                f.ImitationDelay -= dt;
                if (f.ImitationDelay <= 0f) f.ImitationHeading = bigKois[0].SmoothDir;
            }
            else if (f.ImitationTime > 0f)
            {
                f.ImitationTime -= dt;
                accel += (f.ImitationHeading * f.MaxSpeed - f.Vel) * 1.85f;
            }

            accel += ComputeSoftWallSteer(f.Pos, 0.45f, 0.28f, 0.55f, 3.8f);
            accel += ComputeRockAvoidSteer(f.Pos, f.Vel, 0.12f * f.Scale, 0.10f * f.Scale, 0.12f * f.Scale, 2.65f);
            f.Vel += accel * (dt * 1.65f);
            float spd = f.Vel.Length();
            float maxSpd = nearestFood != null ? f.MaxSpeed * 1.45f : (anyBigFlee && distBig < avoidR ? f.MaxSpeed * 1.65f : f.MaxSpeed);
            if (spd > maxSpd) f.Vel *= maxSpd / spd;
            else if (spd < 0.48f && spd > 0.001f) f.Vel *= 0.48f / spd;

            f.Pos += f.Vel * dt;
            if (spd > 0.02f) f.Dir = Vector3.Normalize(f.Vel);
            Vector3 dummy1 = Vector3.Zero, dummy2 = Vector3.Zero;
            EnforceTankRebound(ref f.Pos, ref f.Vel, f.Dir, ref dummy1, ref dummy2, 0.24f, 0.22f, 0.14f, isBig: false);
            if (EnforceRockCollision(ref f.Pos, ref f.Vel, f.Dir, 0.24f * f.Scale, 0.15f * f.Scale, ref dummy2, isBig: false))
                ClampPositionToTank(ref f.Pos, ref f.Vel, f.Dir, 0.24f * f.Scale, 0.22f * f.Scale, 0.14f * f.Scale);

            float curSpd = f.Vel.Length();
            if (curSpd > 0.04f)
            {
                Vector3 nextDir = SafeNormalize(f.Vel, f.Dir);
                // Avoid zero-vector singularity on 180-degree reversals by nudging sideways slightly.
                if (Vector3.Dot(f.SmoothDir, nextDir) < -0.92f)
                    nextDir = SafeNormalize(nextDir + new Vector3(-f.SmoothDir.Z, 0f, f.SmoothDir.X) * 0.35f, nextDir);
                f.SmoothDir = SafeNormalize(Vector3.Lerp(f.SmoothDir, nextDir, MathF.Min(1f, dt * 4.8f)), f.Dir);
            }
            ClampPositionToTank(ref f.Pos, ref f.Vel, f.SmoothDir,
                0.24f * f.Scale, 0.22f * f.Scale, 0.14f * f.Scale);
            f.WagPhase += (7.2f + curSpd * 4.5f) * dt;
        }
    }

    void UpdateEnvironment(float dt, float t)
    {
        oxygenTimer -= dt;
        const float interval = 0.072f;
        while (oxygenTimer <= 0f)
        {
            oxygenTimer += interval * (0.7f + RandFloat() * 0.6f);
            float ang = RandFloat() * MathF.Tau;
            float rad = MathF.Sqrt(RandFloat()) * 0.20f;
            bool isFine = RandFloat() < 0.68f;
            float r = isFine ? (0.015f + RandFloat() * 0.015f) : (0.028f + RandFloat() * 0.024f);
            SpawnBubble(
                oxygenPos.X + MathF.Cos(ang) * rad,
                oxygenPos.Y + 0.085f,
                oxygenPos.Z + MathF.Sin(ang) * rad,
                r, 0.75f + r * 20f + RandFloat() * 0.35f, 5.5f);
        }

        oxygenRippleTimer -= dt;
        if (oxygenRippleTimer <= 0f)
        {
            oxygenRippleTimer = 0.55f;
            SpawnRipple(oxygenPos.X + (RandFloat() - 0.5f) * 0.42f, oxygenPos.Z + (RandFloat() - 0.5f) * 0.42f, 0.68f + RandFloat() * 0.32f, 0.42f);
        }

        for (int i = pendingRipples.Count - 1; i >= 0; i--)
        {
            var pr = pendingRipples[i];
            pr.Delay -= dt;
            if (pr.Delay <= 0f)
            {
                SpawnRipple(pr.X, pr.Z, pr.MaxScale, pr.Opacity);
                pendingRipples.RemoveAt(i);
            }
            else pendingRipples[i] = pr;
        }

        if (birthCeremonyActive)
        {
            birthCeremonyAge += dt;
            if (!birthCeremonyRevealed)
            {
                // Phase 1 (0..1.45s): suspenseful underwater stardust vortex swirl + rising ripples & bubbles
                birthCeremonyPulseTimer -= dt;
                if (birthCeremonyPulseTimer <= 0f)
                {
                    birthCeremonyPulseTimer = 0.24f;
                    SpawnRipple((RandFloat() - 0.5f) * 0.7f, (RandFloat() - 0.5f) * 0.45f, 1.85f + birthCeremonyAge * 0.55f, 0.72f);
                    for (int b = 0; b < 3; b++)
                        SpawnBubble((RandFloat() - 0.5f) * 0.85f, -0.35f + RandFloat() * 0.5f, (RandFloat() - 0.5f) * 0.65f, 0.022f + RandFloat() * 0.022f, 0.95f + RandFloat() * 0.45f, 2.0f);
                }
                birthCeremonyVortexTimer -= dt;
                if (birthCeremonyVortexTimer <= 0f)
                {
                    birthCeremonyVortexTimer = 0.11f;
                    float prog = Math.Clamp(birthCeremonyAge / 1.45f, 0f, 1f);
                    float ringR = 1.35f - prog * 0.85f;
                    byte vTint = (birthCeremonyOutcome is PrivacyStore.Koi3DBirthOutcome.RareMutation or PrivacyStore.Koi3DBirthOutcome.FullPondTransmute && birthCeremonyHighlightVariant == 4)
                        ? (byte)1
                        : (byte)0;
                    for (int k = 0; k < 2; k++)
                    {
                        float a = birthCeremonyAge * 5.2f + k * MathF.PI;
                        Vector3 pos = new(MathF.Cos(a) * ringR, -0.15f + prog * 0.35f + (RandFloat() - 0.5f) * 0.15f, MathF.Sin(a) * ringR * 0.65f);
                        Vector3 tangent = new(-MathF.Sin(a) * 1.15f - MathF.Cos(a) * 0.55f, 0.28f, MathF.Cos(a) * 0.75f - MathF.Sin(a) * 0.38f);
                        SpawnStardustWithVel(pos, tangent, 0.015f + prog * 0.008f, 0.62f, vTint);
                    }
                }
                for (int i = 0; i < bigKois.Count; i++)
                {
                    var k = bigKois[i];
                    float ang = simTime * 2.4f + i * (MathF.Tau / Math.Max(1, bigKois.Count));
                    k.WanderTarget = new Vector3(MathF.Cos(ang) * 1.15f, 0.05f + MathF.Sin(ang * 1.5f) * 0.28f, MathF.Sin(ang) * 0.65f);
                    k.WanderTimer = 0.2f;
                    k.SwimEffort = MathF.Max(k.SwimEffort, 1.55f);
                }
                if (birthCeremonyAge >= 1.45f)
                {
                    birthCeremonyRevealed = true;
                    if (birthCeremonyNextFish != null)
                    {
                        ApplyColony(birthCeremonyNextFish, dramaticNewborn: true);
                        familiarity = birthCeremonyNextFam;
                        birthCeremonyNextFish = null;
                    }
                    // Phase 2 (1.45s): dramatic reveal tailored to outcome!
                    if (birthCeremonyOutcome is PrivacyStore.Koi3DBirthOutcome.RareMutation or PrivacyStore.Koi3DBirthOutcome.FullPondTransmute)
                    {
                        byte tint = birthCeremonyHighlightVariant == 4 ? (byte)1 : (byte)0;
                        for (int r = 0; r < 4; r++)
                            SpawnRipple((RandFloat() - 0.5f) * 1.4f, (RandFloat() - 0.5f) * 0.8f, 2.5f + r * 0.55f, 0.88f);
                        for (int b = 0; b < 18; b++)
                            SpawnBubble((RandFloat() - 0.5f) * 1.4f, -0.1f + RandFloat() * 0.6f, (RandFloat() - 0.5f) * 0.9f, 0.026f + RandFloat() * 0.028f, 1.0f + RandFloat() * 0.6f, 2.4f);
                        // 360-degree expanding stardust ring
                        for (int s = 0; s < 20; s++)
                        {
                            float ang = s * (MathF.Tau / 20f);
                            Vector3 dir = new(MathF.Cos(ang) * 1.85f, (RandFloat() - 0.35f) * 0.55f, MathF.Sin(ang) * 1.15f);
                            SpawnStardustWithVel(new Vector3(0f, 0.05f, 0f), dir, 0.021f + RandFloat() * 0.011f, 1.05f, tint);
                        }
                        for (int s = 0; s < 12; s++)
                            SpawnStardust((RandFloat() - 0.5f) * 2.1f, (RandFloat() - 0.5f) * 0.9f, (RandFloat() - 0.5f) * 1.3f, 0.018f + RandFloat() * 0.012f, tint);
                        for (int i = 0; i < bigKois.Count; i++) bigKois[i].SwimEffort = 1.80f;
                    }
                    else if (birthCeremonyOutcome == PrivacyStore.Koi3DBirthOutcome.Dystocia)
                    {
                        // Soft silver-white mist dispersion + somber ripple when dystocia occurs
                        SpawnRipple(0f, 0f, 2.2f, 0.65f);
                        for (int b = 0; b < 6; b++)
                            SpawnBubble((RandFloat() - 0.5f) * 0.9f, 0f, (RandFloat() - 0.5f) * 0.7f, 0.020f, 0.65f, 1.8f);
                        for (int s = 0; s < 14; s++)
                        {
                            float ang = s * (MathF.Tau / 14f);
                            Vector3 dir = new(MathF.Cos(ang) * 0.72f, 0.14f + RandFloat() * 0.18f, MathF.Sin(ang) * 0.48f);
                            SpawnStardustWithVel(new Vector3(0f, 0.05f, 0f), dir, 0.017f + RandFloat() * 0.008f, 1.10f, tintMode: 2);
                        }
                        for (int i = 0; i < bigKois.Count; i++) bigKois[i].SwimEffort = 0.85f;
                    }
                    else
                    {
                        // Joyful normal birth or full-pond coin burst: 360-degree golden ring + bubbles
                        for (int r = 0; r < 3; r++)
                            SpawnRipple((RandFloat() - 0.5f) * 1.3f, (RandFloat() - 0.5f) * 0.7f, 2.3f + r * 0.45f, 0.82f);
                        for (int b = 0; b < 16; b++)
                            SpawnBubble((RandFloat() - 0.5f) * 1.3f, -0.1f + RandFloat() * 0.5f, (RandFloat() - 0.5f) * 0.9f, 0.024f + RandFloat() * 0.026f, 0.9f + RandFloat() * 0.5f, 2.3f);
                        int ringCount = birthCeremonyOutcome == PrivacyStore.Koi3DBirthOutcome.FullPondCoins ? 18 : 14;
                        for (int s = 0; s < ringCount; s++)
                        {
                            float ang = s * (MathF.Tau / ringCount);
                            Vector3 dir = new(MathF.Cos(ang) * 1.45f, (RandFloat() - 0.3f) * 0.42f, MathF.Sin(ang) * 0.95f);
                            SpawnStardustWithVel(new Vector3(0f, 0.05f, 0f), dir, 0.017f + RandFloat() * 0.009f, 0.88f, tintMode: 0);
                        }
                        for (int i = 0; i < bigKois.Count; i++) bigKois[i].SwimEffort = 1.65f;
                    }
                }
            }
            else if (birthCeremonyAge >= 2.55f)
            {
                birthCeremonyActive = false;
            }
        }

        float particleDrag = MathF.Pow(0.96f, Math.Clamp(dt * 60f, 0.05f, 4f));
        for (int i = stardusts.Count - 1; i >= 0; i--)
        {
            var sd = stardusts[i];
            sd.Age += dt;
            sd.Pos += sd.Vel * dt;
            sd.Vel *= particleDrag;
            if (sd.Age >= sd.Life) stardusts.RemoveAt(i);
            else stardusts[i] = sd;
        }

        for (int i = splashDrops.Count - 1; i >= 0; i--)
        {
            var d = splashDrops[i];
            d.Age += dt;
            d.Vel.Y -= 7.8f * dt;
            d.Pos += d.Vel * dt;
            if (d.Pos.Y <= WaterY || d.Age > 0.45f) splashDrops.RemoveAt(i);
            else splashDrops[i] = d;
        }

        for (int i = bubbles.Count - 1; i >= 0; i--)
        {
            var b = bubbles[i];
            b.Age += dt;
            b.Pos.Y += b.Vy * dt;
            b.Pos.X += (b.Vx + MathF.Sin(t * b.WobbleFreq + b.WobblePhase) * b.WobbleAmp + windBias * 0.18f) * dt;
            b.Pos.Z += (b.Vz + MathF.Cos(t * (b.WobbleFreq * 0.88f) + b.WobblePhase) * b.WobbleAmp) * dt;
            b.Vx *= particleDrag; b.Vz *= particleDrag;
            if (b.Pos.Y >= WaterY - 0.03f || b.Age >= b.Life) bubbles.RemoveAt(i);
            else bubbles[i] = b;
        }

        for (int i = ripples.Count - 1; i >= 0; i--)
        {
            var rp = ripples[i];
            rp.Age += dt;
            if (rp.Age >= rp.MaxAge) ripples.RemoveAt(i);
            else ripples[i] = rp;
        }

        float plantXScale = Math.Clamp(EffectiveAspect / (16f / 9f), 0.76f, 1.34f);
        for (int p = 0; p < plants.Count; p++)
        {
            var blade = plants[p];
            float wakePush = 0f;
            Vector3 rootPos = new(blade.World.M41 * plantXScale, blade.World.M42 + blade.Height * 0.45f, blade.World.M43);
            for (int ki = 0; ki < bigKois.Count; ki++)
            {
                if (ki == HungryFishIndex && hungryFishAway) continue;
                var k = bigKois[ki];
                float d2 = Vector3.DistanceSquared(k.Pos, rootPos);
                if (d2 < 3.4f)
                {
                    float influence = (1f - MathF.Sqrt(d2) / 1.85f);
                    wakePush += Math.Clamp(k.Vel.X * 0.22f, -0.34f, 0.34f) * influence;
                }
            }
            blade.WakeBend += (Math.Clamp(wakePush, -0.38f, 0.38f) - blade.WakeBend) * MathF.Min(1f, dt * 4.5f);
            var pos = blade.Mesh.Positions;
            var orig = blade.OrigPositions;
            var uvs = blade.Mesh.Uvs;
            float wakeFactor = blade.IsBroadLeaf ? 0.45f : 1.0f;
            for (int i = 0; i < pos.Length; i++)
            {
                float frac = Math.Clamp(1f - uvs[i].Y, 0f, 1f);
                float f2 = frac * frac;
                float bend = MathF.Sin(t * 1.08f + blade.Phase - frac * 2.4f) * blade.SwayAmp * f2
                           + MathF.Sin(t * 1.92f + blade.Phase * 1.35f - frac * 3.8f) * blade.SwayAmp * 0.24f * frac
                           + (windBias * 0.16f + blade.WakeBend * wakeFactor) * f2;
                float droopY = -MathF.Abs(bend) * 0.14f * frac;
                pos[i] = new Vector3(orig[i].X + bend, orig[i].Y + droopY, orig[i].Z + bend * 0.34f);
            }
        }
    }

    void SpawnStardust(float x, float y, float z, float radius, byte tintMode)
    {
        if (stardusts.Count > 72) return;
        stardusts.Add(new StardustParticle
        {
            Pos = new Vector3(x, y, z),
            Vel = new Vector3((RandFloat() - 0.5f) * 0.22f, 0.14f + RandFloat() * 0.14f, (RandFloat() - 0.5f) * 0.22f),
            Radius = radius,
            Phase = RandFloat() * MathF.Tau,
            Life = (tintMode == 1 ? 0.95f : 0.78f) + RandFloat() * 0.35f,
            TintMode = tintMode
        });
    }

    void SpawnStardustWithVel(Vector3 pos, Vector3 vel, float radius, float life, byte tintMode)
    {
        if (stardusts.Count > 88) return;
        stardusts.Add(new StardustParticle
        {
            Pos = pos,
            Vel = vel,
            Radius = radius,
            Phase = RandFloat() * MathF.Tau,
            Life = life,
            TintMode = tintMode
        });
    }

    void SpawnBubble(float x, float y, float z, float radius, float vy, float life)
    {
        if (bubbles.Count > 75) return;
        bubbles.Add(new BubbleState
        {
            Pos = new Vector3(x, y, z),
            Radius = radius,
            Vy = vy,
            Vx = (RandFloat() - 0.5f) * 0.22f,
            Vz = (RandFloat() - 0.5f) * 0.22f,
            WobblePhase = RandFloat() * MathF.Tau,
            WobbleFreq = 3.4f + RandFloat() * 3.2f,
            WobbleAmp = 0.14f + radius * 3.5f,
            Life = life
        });
    }

    void SpawnRipple(float x, float z, float maxScale, float opacity)
    {
        if (ripples.Count > 18) return;
        ripples.Add(new SurfaceRipple { X = x, Z = z, Age = 0f, MaxAge = 1.35f, MaxScale = maxScale, BaseOpacity = opacity });
    }

    void SpawnSplash(float x, float z, int count)
    {
        if (splashDrops.Count > 18) return;
        for (int i = 0; i < count; i++)
        {
            float ang = RandFloat() * MathF.Tau;
            float spd = 0.28f + RandFloat() * 0.42f;
            splashDrops.Add(new SplashDrop
            {
                Pos = new Vector3(x + (RandFloat() - 0.5f) * 0.06f, WaterY + 0.02f, z + (RandFloat() - 0.5f) * 0.06f),
                Vel = new Vector3(MathF.Cos(ang) * spd, 0.95f + RandFloat() * 0.65f, MathF.Sin(ang) * spd)
            });
        }
    }

    void GetSafeTankBounds(float z, Vector3 dir, float halfBody, float tailExtra, float sideRadius,
        out float maxX, out float minY, out float maxY, out float minZ, out float maxZ)
    {
        // Exact perspective frustum half-extents at depth z (fovY = 32 deg -> tan(16 deg) = 0.28675)
        float camDist = MathF.Max(5.2f, baseCamPos.Z - z);
        float visHalfH = camDist * 0.28675f;
        float visHalfW = visHalfH * EffectiveAspect;
        float screenCenterY = -0.06f + (z / baseCamPos.Z) * (baseCamPos.Y + 0.06f);

        // Tight nose/fin clearance so koi explore the full visible widget area without clipping out
        float bodyRadius = halfBody + tailExtra * 0.38f;
        float padX = MathF.Max(sideRadius * 0.85f, MathF.Abs(dir.X) * bodyRadius + sideRadius * 0.22f) + 0.08f;
        float padY = MathF.Max(sideRadius * 0.80f, MathF.Abs(dir.Y) * bodyRadius + sideRadius * 0.18f) + 0.06f;
        float padZ = MathF.Max(sideRadius * 1.05f, MathF.Abs(dir.Z) * (halfBody + tailExtra * 0.35f)) + 0.14f;

        maxX = MathF.Max(1.0f, MathF.Min(SwimHalfW, visHalfW - 0.10f) - padX);
        maxY = MathF.Min(SwimMaxY - padY * 0.25f, screenCenterY + visHalfH - 0.12f - padY);
        // The camera's visible area extends above the water. Visibility is not a
        // swimming boundary: keep the body, including pose/breathing clearance, submerged.
        float surfacePad = MathF.Max(padY, sideRadius * 1.12f + MathF.Abs(dir.Y) * halfBody * 0.25f) + 0.025f;
        maxY = MathF.Min(maxY, WaterY - surfacePad);
        minY = MathF.Max(SwimMinY + padY * 0.25f, screenCenterY - visHalfH + 0.12f + padY);
        if (minY > maxY) minY = maxY;

        minZ = MathF.Min(-0.50f, -SwimHalfD + padZ * 0.65f);
        maxZ = MathF.Max(0.55f, 2.05f - padZ * 0.72f);
    }

    Vector3 PickRandomTankPoint(float marginX, float marginY, float marginZ)
    {
        Vector3 candidate = Vector3.Zero;
        for (int attempt = 0; attempt < 8; attempt++)
        {
            float z = -SwimHalfD + marginZ + RandFloat() * MathF.Max(1.0f, (2.05f + SwimHalfD) - marginZ * 2f);
            float camDist = MathF.Max(5.2f, baseCamPos.Z - z);
            float visHalfH = camDist * 0.28675f;
            float visHalfW = visHalfH * EffectiveAspect;
            float screenCenterY = -0.06f + (z / baseCamPos.Z) * (baseCamPos.Y + 0.06f);

            float usableHalfW = MathF.Max(1.4f, MathF.Min(SwimHalfW, visHalfW - 0.16f) - marginX);
            float topY = MathF.Min(SwimMaxY - marginY, screenCenterY + visHalfH - 0.18f - marginY);
            topY = MathF.Min(topY, WaterY - marginY - 0.08f);
            float botY = MathF.Max(SwimMinY + marginY, screenCenterY - visHalfH + 0.18f + marginY);
            if (botY > topY) botY = topY = screenCenterY;

            candidate = new Vector3(
                (RandFloat() - 0.5f) * usableHalfW * 2f,
                botY + RandFloat() * (topY - botY),
                z);
            if (!IsInsideAnyRock(candidate, 0.28f, 0.22f, 0.26f))
                return candidate;
        }
        return candidate;
    }

    float GetSceneryXScale() => Math.Clamp(EffectiveAspect / (16f / 9f), 0.76f, 1.34f);

    bool IsInsideAnyRock(Vector3 pos, float padX, float padY, float padZ)
    {
        float xScale = GetSceneryXScale();
        for (int i = 0; i < rockColliders.Count; i++)
        {
            var r = rockColliders[i];
            float dx = (pos.X - r.BaseX * xScale) / (r.Rx + padX);
            float dy = (pos.Y - r.Y) / (r.Ry + padY);
            float dz = (pos.Z - r.Z) / (r.Rz + padZ);
            if (dx * dx + dy * dy + dz * dz < 1.0f)
                return true;
        }
        return false;
    }

    Vector3 ComputeRockAvoidSteer(Vector3 pos, Vector3 vel, float padX, float padY, float padZ, float strength)
    {
        if (rockColliders.Count == 0) return Vector3.Zero;
        float xScale = GetSceneryXScale();
        Vector3 steer = Vector3.Zero;
        for (int i = 0; i < rockColliders.Count; i++)
        {
            var r = rockColliders[i];
            float cx = r.BaseX * xScale;
            float sx = r.Rx + padX + 0.30f;
            float sy = r.Ry + padY + 0.24f;
            float sz = r.Rz + padZ + 0.28f;
            float dx = pos.X - cx;
            float dy = pos.Y - r.Y;
            float dz = pos.Z - r.Z;
            float nx = dx / sx, ny = dy / sy, nz = dz / sz;
            float u2 = nx * nx + ny * ny + nz * nz;
            if (u2 >= 1.0f || u2 < 1e-6f) continue;

            float u = MathF.Sqrt(u2);
            float weight = (1f - u) * (1f - u) * strength;
            Vector3 normal = SafeNormalize(new Vector3(dx / (sx * sx), dy / (sy * sy), dz / (sz * sz)), Vector3.UnitY);
            if (normal.Y < 0.15f && pos.Y < FloorY + 0.95f)
                normal = SafeNormalize(new Vector3(normal.X, MathF.Max(0.45f, normal.Y + 0.55f), normal.Z), Vector3.UnitY);

            Vector3 tangent = vel - normal * Vector3.Dot(vel, normal);
            if (tangent.LengthSquared() < 0.06f)
            {
                float preferZ = dz <= 0f ? -1f : 1f;
                float inwardX = cx > 0f ? -0.55f : 0.55f;
                tangent = new Vector3(inwardX, 0.65f, preferZ * 0.80f);
            }
            tangent = SafeNormalize(tangent, Vector3.UnitY);
            steer += (normal * 1.05f + tangent * 0.75f) * weight;
        }
        return steer;
    }

    bool EnforceRockCollision(ref Vector3 pos, ref Vector3 vel, Vector3 dir, float halfBody, float sideRadius, ref Vector3 wanderTarget, bool isBig)
    {
        if (rockColliders.Count == 0) return false;
        float xScale = GetSceneryXScale();
        float bodyPadX = MathF.Max(sideRadius, MathF.Abs(dir.X) * halfBody * 0.78f + sideRadius * 0.25f) + 0.05f;
        float bodyPadY = MathF.Max(sideRadius, MathF.Abs(dir.Y) * halfBody * 0.68f + sideRadius * 0.24f) + 0.05f;
        float bodyPadZ = MathF.Max(sideRadius, MathF.Abs(dir.Z) * halfBody * 0.84f + sideRadius * 0.28f) + 0.07f;

        Vector3 totalPush = Vector3.Zero;
        Vector3 avgNormal = Vector3.Zero;
        int hitCount = 0;
        float highestEscapeY = pos.Y;
        float escapeBiasX = 0f;

        for (int i = 0; i < rockColliders.Count; i++)
        {
            var r = rockColliders[i];
            float cx = r.BaseX * xScale;
            float rx = r.Rx + bodyPadX;
            float ry = r.Ry + bodyPadY;
            float rz = r.Rz + bodyPadZ;

            float dx = pos.X - cx;
            float dy = pos.Y - r.Y;
            float dz = pos.Z - r.Z;
            float nx = dx / rx, ny = dy / ry, nz = dz / rz;
            float u2 = nx * nx + ny * ny + nz * nz;
            if (u2 >= 1.0f) continue;

            float u = MathF.Sqrt(MathF.Max(0.08f, u2));
            Vector3 grad = new Vector3(dx / (rx * rx), dy / (ry * ry), dz / (rz * rz));
            Vector3 normal = grad.LengthSquared() > 1e-6f ? Vector3.Normalize(grad) : Vector3.UnitY;

            if (pos.Y < FloorY + sideRadius + 0.45f && normal.Y < 0.30f)
                normal = SafeNormalize(new Vector3(normal.X * 0.65f, 0.75f, normal.Z), Vector3.UnitY);

            float pen = MathF.Min(0.18f, (1.0f - u) * MathF.Min(rx, MathF.Min(ry, rz)));
            totalPush += normal * (pen + 0.004f);
            avgNormal += normal;
            hitCount++;
            highestEscapeY = MathF.Max(highestEscapeY, r.Y + ry + 0.35f);
            escapeBiasX += cx > 0f ? -0.6f : 0.6f;
        }

        if (hitCount == 0) return false;

        Vector3 netNormal = SafeNormalize(avgNormal, Vector3.UnitY);
        const float maxPushPerFrame = 0.085f;
        float pushLen = totalPush.Length();
        if (pushLen > maxPushPerFrame)
            totalPush *= maxPushPerFrame / pushLen;
        if (pos.Y + totalPush.Y < FloorY + sideRadius + 0.10f && totalPush.Y < 0f)
            totalPush.Y = MathF.Max(0f, (FloorY + sideRadius + 0.10f) - pos.Y);

        pos += totalPush;
        float vn = Vector3.Dot(vel, netNormal);
        if (vn < 0f) vel -= netNormal * vn;

        if (isBig && IsInsideAnyRock(wanderTarget, 0.28f, 0.22f, 0.28f))
        {
            wanderTarget.Y = MathF.Max(wanderTarget.Y, highestEscapeY);
            wanderTarget.X += escapeBiasX / hitCount;
        }
        return true;
    }

    void ClampPositionToTank(ref Vector3 pos, ref Vector3 vel, Vector3 dir, float halfBody, float tailExtra, float sideRadius)
    {
        GetSafeTankBounds(pos.Z, dir, halfBody, tailExtra, sideRadius, out float maxX, out float minY, out float maxY, out float minZ, out float maxZ);
        if (pos.X > maxX) { pos.X = maxX; if (vel.X > 0f) vel.X = 0f; }
        else if (pos.X < -maxX) { pos.X = -maxX; if (vel.X < 0f) vel.X = 0f; }
        if (pos.Y > maxY) { pos.Y = maxY; if (vel.Y > 0f) vel.Y = 0f; }
        else if (pos.Y < minY) { pos.Y = minY; if (vel.Y < 0f) vel.Y = 0f; }
        if (pos.Z > maxZ) { pos.Z = maxZ; if (vel.Z > 0f) vel.Z = 0f; }
        else if (pos.Z < minZ) { pos.Z = minZ; if (vel.Z < 0f) vel.Z = 0f; }
    }

    Vector3 ComputeSoftWallSteer(Vector3 pos, float marginX, float marginY, float marginZ, float strength)
    {
        Vector3 s = Vector3.Zero;
        float camDist = MathF.Max(5.2f, baseCamPos.Z - pos.Z);
        float visHalfH = camDist * 0.28675f;
        float visHalfW = visHalfH * EffectiveAspect;
        float screenCenterY = -0.06f + (pos.Z / baseCamPos.Z) * (baseCamPos.Y + 0.06f);

        float maxX = MathF.Max(1.2f, MathF.Min(SwimHalfW, visHalfW - 0.16f) - marginX);
        float maxY = MathF.Min(SwimMaxY - marginY, screenCenterY + visHalfH - 0.16f - marginY);
        float minY = MathF.Max(SwimMinY + marginY, screenCenterY - visHalfH + 0.16f + marginY);
        float minZ = -SwimHalfD + marginZ;
        float maxZ = 2.05f - marginZ;

        if (pos.X > maxX) s.X -= ((pos.X - maxX) / marginX) * strength;
        if (pos.X < -maxX) s.X += ((-maxX - pos.X) / marginX) * strength;
        if (pos.Y > maxY) s.Y -= ((pos.Y - maxY) / marginY) * strength;
        if (pos.Y < minY) s.Y += ((minY - pos.Y) / marginY) * strength;
        if (pos.Z > maxZ) s.Z -= ((pos.Z - maxZ) / marginZ) * (strength * 1.45f);
        if (pos.Z < minZ) s.Z += ((minZ - pos.Z) / marginZ) * strength;
        return s;
    }

    bool EnforceTankRebound(ref Vector3 pos, ref Vector3 vel, Vector3 dir, ref Vector3 fleeTarget, ref Vector3 wanderTarget, float halfBody, float tailExtra, float sideRadius, bool isBig)
        => EnforceTankRebound(ref pos, ref vel, dir, ref fleeTarget, ref wanderTarget, halfBody, tailExtra, sideRadius, isBig, out _);

    bool EnforceTankRebound(ref Vector3 pos, ref Vector3 vel, Vector3 dir, ref Vector3 fleeTarget, ref Vector3 wanderTarget, float halfBody, float tailExtra, float sideRadius, bool isBig, out Vector3 edgeNormal)
    {
        GetSafeTankBounds(pos.Z, dir, halfBody, tailExtra, sideRadius, out float maxX, out float minY, out float maxY, out float minZ, out float maxZ);
        float boost = isBig ? 0.78f : 0.80f;
        float minReb = isBig ? 0.55f : 0.40f;
        bool hit = false;
        edgeNormal = Vector3.Zero;

        if (pos.X > maxX) { pos.X = maxX; vel.X = -MathF.Max(minReb, MathF.Abs(vel.X) * boost); hit = true; edgeNormal.X = -1f; if (isBig) { fleeTarget.X = -MathF.Abs(fleeTarget.X); wanderTarget.X = -MathF.Abs(wanderTarget.X); } }
        else if (pos.X < -maxX) { pos.X = -maxX; vel.X = MathF.Max(minReb, MathF.Abs(vel.X) * boost); hit = true; edgeNormal.X = 1f; if (isBig) { fleeTarget.X = MathF.Abs(fleeTarget.X); wanderTarget.X = MathF.Abs(wanderTarget.X); } }

        // Large fish pointing vertically can leave less than 0.70 units of clearance.
        // Keep the inset interval ordered, including when the safe region collapses to a point.
        float insetY = MathF.Min(0.35f, (maxY - minY) * 0.5f);
        float safeMinY = minY + insetY;
        float safeMaxY = MathF.Max(safeMinY, maxY - insetY);
        if (pos.Y > maxY)
        {
            pos.Y = maxY;
            vel.Y = -MathF.Min(0.22f, MathF.Abs(vel.Y) * 0.45f);
            hit = true; edgeNormal.Y = -1f;
            if (isBig) { fleeTarget.Y = Math.Clamp(fleeTarget.Y, safeMinY, safeMaxY); wanderTarget.Y = Math.Clamp(wanderTarget.Y, safeMinY, safeMaxY); }
        }
        else if (pos.Y < minY)
        {
            pos.Y = minY;
            vel.Y = MathF.Min(0.22f, MathF.Abs(vel.Y) * 0.45f);
            hit = true; edgeNormal.Y = 1f;
            if (isBig) { fleeTarget.Y = Math.Clamp(fleeTarget.Y, safeMinY, safeMaxY); wanderTarget.Y = Math.Clamp(wanderTarget.Y, safeMinY, safeMaxY); }
        }

        if (pos.Z > maxZ)
        {
            pos.Z = maxZ;
            // Push cleanly back & sideways away from the front glass so no koi ever gets glued nose-first to +Z
            vel.Z = -MathF.Max(minReb * 1.15f, MathF.Abs(vel.Z) * boost);
            if (MathF.Abs(vel.X) < 0.45f) vel.X += (pos.X >= 0f ? -0.65f : 0.65f);
            hit = true; edgeNormal.Z = -1f;
            if (isBig) { fleeTarget.Z = MathF.Min(fleeTarget.Z, -0.45f); wanderTarget.Z = MathF.Min(wanderTarget.Z, -0.45f); }
        }
        else if (pos.Z < minZ)
        {
            pos.Z = minZ;
            vel.Z = MathF.Max(minReb, MathF.Abs(vel.Z) * boost);
            hit = true; edgeNormal.Z = 1f;
            if (isBig) { fleeTarget.Z = MathF.Max(fleeTarget.Z, 0.15f); wanderTarget.Z = MathF.Max(wanderTarget.Z, 0.15f); }
        }
        if (hit && edgeNormal.LengthSquared() > 0.001f) edgeNormal = Vector3.Normalize(edgeNormal);
        return hit;
    }

    // ---------------------------------------------------------------------
    // Fast Unsafe Scene Rendering Pipeline (Background BelowNormal Thread)
    // ---------------------------------------------------------------------

}
