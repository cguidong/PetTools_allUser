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
    bool ProcessClick(float nx, float ny)
    {
        float ndcX = nx * 2f - 1f;
        float ndcY = -(ny * 2f - 1f);
        GetCameraRay(ndcX, ndcY, out Vector3 rayOrigin, out Vector3 rayDir);

        // When fish are hungry or returning from outside the tank, never let a click-on-koi
        // swallow the user's feeding click — always drop food reliably.
        if (hungerAnticipation < 0.5f && !hungryFishAway && extraAwayFishMask == 0)
        {
            for (int i = 0; i < bigKois.Count; i++)
            {
                if (IsBigKoiAway(i)) continue;
                var k = bigKois[i];
                float ksScale = k.Scale > 0.01f ? k.Scale : fishScale;
                if (RaySphereIntersect(rayOrigin, rayDir, k.Pos, 1.25f * ksScale))
                {
                    StartleBigKoi(k, rayOrigin + rayDir * 8f);
                    return false;
                }
            }
        }

        float hitX = 0f;
        if (MathF.Abs(rayDir.Z) > 0.001f)
        {
            float tHit = -rayOrigin.Z / rayDir.Z;
            if (tHit > 0.5f && tHit < 30f)
                hitX = rayOrigin.X + rayDir.X * tHit;
        }
        return DropFood(hitX, (RandFloat() - 0.5f) * 1.1f, 8);
    }

    bool DropFood(float? centerX, float? centerZ, int count, bool automatic = false)
    {
        if (pellets.Count >= 26 || count <= 0) return false;
        float dropX = centerX.HasValue ? Math.Clamp(centerX.Value, -3.0f, 3.0f) : (RandFloat() - 0.5f) * 4.2f;
        float dropZ = centerZ.HasValue ? Math.Clamp(centerZ.Value, -1.1f, 1.1f) : (RandFloat() - 0.5f) * 1.6f;
        var feedingBatch = new Koi3DFeedingBatch(automatic);

        for (int i = 0; i < count && pellets.Count < 26; i++)
        {
            float px = Math.Clamp(dropX + (RandFloat() - 0.5f) * 1.9f, -SwimHalfW + 1.05f, SwimHalfW - 1.05f);
            float pz = Math.Clamp(dropZ + (RandFloat() - 0.5f) * 1.2f, -SwimHalfD + 0.72f, SwimHalfD - 0.72f);
            float py = WaterY + 0.45f + RandFloat() * 0.75f;
            pellets.Add(new FoodPellet
            {
                Pos = new Vector3(px, py, pz),
                Vel = new Vector3((RandFloat() - 0.5f) * 0.42f, -2.4f - RandFloat() * 0.6f, (RandFloat() - 0.5f) * 0.42f),
                SinkSpeed = 0.58f + RandFloat() * 0.34f,
                Floating = true,
                Batch = feedingBatch,
                WobblePhase = RandFloat() * MathF.Tau,
                Radius = 0.052f + RandFloat() * 0.02f,
                ColorVariant = i % 3
            });
        }
        return true;
    }

    // ---------------------------------------------------------------------
    // Camera & Raycasting
    // ---------------------------------------------------------------------
    void UpdateCameraMatrix(float ndcX, float ndcY, bool pointerInside, float dt)
    {
        float targetX = pointerInside ? ndcX * 0.42f : 0f;
        float targetY = baseCamPos.Y + (pointerInside ? ndcY * 0.24f : 0f);
        float lerp = MathF.Min(1f, dt * 4.2f);
        camPos.X += (targetX - camPos.X) * lerp;
        camPos.Y += (targetY - camPos.Y) * lerp;
        camPos.Z = baseCamPos.Z;

        Matrix4x4 view = Matrix4x4.CreateLookAt(camPos, new Vector3(0f, -0.06f, 0f), Vector3.UnitY);
        Matrix4x4 proj = Matrix4x4.CreatePerspectiveFieldOfView(32f * MathF.PI / 180f, EffectiveAspect, 0.1f, 60f);
        viewProj = view * proj;
        Matrix4x4.Invert(viewProj, out invViewProj);
    }

    void GetCameraRay(float ndcX, float ndcY, out Vector3 origin, out Vector3 dir)
    {
        Vector4 nearClip = Vector4.Transform(new Vector4(ndcX, ndcY, 0f, 1f), invViewProj);
        Vector4 farClip = Vector4.Transform(new Vector4(ndcX, ndcY, 1f, 1f), invViewProj);
        Vector3 nearPt = new(nearClip.X / nearClip.W, nearClip.Y / nearClip.W, nearClip.Z / nearClip.W);
        Vector3 farPt = new(farClip.X / farClip.W, farClip.Y / farClip.W, farClip.Z / farClip.W);
        origin = nearPt;
        dir = SafeNormalize(farPt - nearPt, -Vector3.UnitZ);
    }

    static bool RaySphereIntersect(Vector3 origin, Vector3 dir, Vector3 center, float radius)
    {
        Vector3 oc = origin - center;
        float b = Vector3.Dot(oc, dir);
        float c = Vector3.Dot(oc, oc) - radius * radius;
        return b * b - c >= 0f;
    }

    // ---------------------------------------------------------------------
    // Physics: Food, Big Koi, Small Fish, Environment
    // ---------------------------------------------------------------------
    void UpdateFoodPellets(float dt, float t)
    {
        long now = Environment.TickCount64;
        if (now >= nextAutoFeedAt)
        {
            if (pellets.Count < 3) DropFood(null, null, 7 + Random.Shared.Next(3), automatic: true);
            nextAutoFeedAt = now + Random.Shared.Next(180_000, 300_001);
        }

        for (int i = pellets.Count - 1; i >= 0; i--)
        {
            var p = pellets[i];
            if (p.Eaten) { pellets.RemoveAt(i); continue; }
            p.Age += dt;

            if (!p.InWater)
            {
                p.Vel.Y -= 8.2f * dt;
                p.Pos += p.Vel * dt;
                if (p.Pos.Y <= WaterY)
                {
                    p.Pos.Y = WaterY - 0.04f;
                    p.InWater = true;
                    p.Vel = new Vector3(p.Vel.X * 0.35f, p.Floating ? 0f : -1.15f, p.Vel.Z * 0.35f);
                    SpawnRipple(p.Pos.X, p.Pos.Z, 1.35f, 0.88f);
                    pendingRipples.Add(new PendingRipple { X = p.Pos.X, Z = p.Pos.Z, Delay = 0.16f, MaxScale = 1.02f, Opacity = 0.68f });
                    SpawnSplash(p.Pos.X, p.Pos.Z, 3);
                    SpawnBubble(p.Pos.X, WaterY - 0.06f, p.Pos.Z, 0.018f, 0.45f, 1.0f);
                }
            }
            else
            {
                if (p.Floating)
                {
                    float surfaceY = WaterY - 0.04f + MathF.Sin(t * 1.4f + p.WobblePhase) * 0.015f;
                    // Buoyancy restores the surface gently, so mouth suction can still pull a crumb under.
                    p.Pos.Y += (surfaceY - p.Pos.Y) * MathF.Min(1f, dt * 4f);
                    p.Vel.Y = 0f;
                }
                else
                {
                    p.Vel.Y += (-p.SinkSpeed - p.Vel.Y) * MathF.Min(1f, dt * 3.8f);
                    p.Pos.Y += p.Vel.Y * dt;
                }
                // Each floating crumb drifts with the current instead of merely
                // wobbling back and forth around its landing position.
                float driftSpeed = p.Floating ? 0.025f + (0.5f + 0.5f * MathF.Sin(p.WobblePhase * 1.7f)) * 0.015f : 0f;
                float driftX = MathF.Cos(p.WobblePhase) * driftSpeed;
                float driftZ = MathF.Sin(p.WobblePhase) * driftSpeed;
                p.Pos.X += (p.Vel.X + driftX + MathF.Sin(t * 1.6f + p.WobblePhase) * 0.11f + windBias * 0.12f) * dt;
                p.Pos.Z += (p.Vel.Z + driftZ + MathF.Cos(t * 1.4f + p.WobblePhase) * 0.09f) * dt;
                float drag = MathF.Pow(0.96f, dt * 60f);
                p.Vel.X *= drag;
                p.Vel.Z *= drag;
                if (p.Pos.Y <= FloorY + 0.52f) { p.Pos.Y = FloorY + 0.52f; p.Vel.Y = 0f; }
                if (p.Age > 20f) pellets.RemoveAt(i);
            }
        }
    }

    void ConsumePellet(FoodPellet pellet, Vector3 eaterPos, bool isBig)
    {
        if (pellet.Eaten || (!isBig && pellet.Batch?.CanSmallFishEat(bigKois.Count == 1, pellet.Age) == false)) return;
        if (isBig)
        {
            pellet.Batch?.RecordLargeFishMeal();
            bigFeedStreak++;
            bigFeedStreakDecay = 12f;
            int satietyThreshold = Math.Max(4, bigKois.Count * 3);
            if (bigFeedStreak >= satietyThreshold)
            {
                bigSatietyTimer = 7.5f;
                bigFeedStreak = 0;
            }
        }
        pellet.Eaten = true;
        pellets.Remove(pellet);

        int bCount = isBig ? (bigSatietyTimer > 6.5f ? 9 : 5) : 2;
        for (int b = 0; b < bCount; b++)
        {
            SpawnBubble(
                eaterPos.X + (RandFloat() - 0.5f) * 0.24f,
                eaterPos.Y + (RandFloat() - 0.5f) * 0.14f,
                eaterPos.Z + (RandFloat() - 0.5f) * 0.24f,
                0.016f + RandFloat() * 0.022f,
                0.55f + RandFloat() * 0.35f,
                1.8f);
        }
        if (pellet.Pos.Y > WaterY - 0.55f)
            SpawnRipple(pellet.Pos.X, pellet.Pos.Z, isBig ? 1.6f : 0.95f, 0.58f);
    }

    FoodPellet? FindNearestSmallFishFood(Vector3 pos, out float bestDist)
    {
        FoodPellet? best = null;
        bestDist = float.PositiveInfinity;
        for (int i = 0; i < pellets.Count; i++)
        {
            var p = pellets[i];
            if (p.Eaten || !p.InWater || p.Batch?.CanSmallFishEat(bigKois.Count == 1, p.Age) == false) continue;
            float d = Vector3.Distance(pos, p.Pos);
            if (d < bestDist) { bestDist = d; best = p; }
        }
        return best;
    }

    FoodPellet? SelectBigKoiFood(BigKoiState koi, out float foodDist)
    {
        FoodPellet? current = koi.FeedTarget;
        if (current != null && (current.Eaten || !current.InWater || !pellets.Contains(current)
            || current == koi.BlockedFeedTarget || !CanReachFood(koi, current)))
            current = koi.FeedTarget = null;

        float currentDist = current != null ? Vector3.Distance(koi.Pos, current.Pos) : float.PositiveInfinity;
        if (koi.FeedCooldown > 0f || bigSatietyTimer > 0f || koi.State == KoiBehavior.Flee)
        {
            koi.FeedTarget = null;
            foodDist = float.PositiveInfinity;
            return null;
        }
        if (current != null)
        {
            foreach (var other in bigKois)
            {
                if (ReferenceEquals(other, koi) || other.FeedTarget != current
                    || other.State == KoiBehavior.Flee || other.EscapeTimer > 0f || other.FeedCooldown > 0f) continue;
                current = koi.FeedTarget = null;
                currentDist = float.PositiveInfinity;
                break;
            }
        }
        FoodPellet? best = null;
        float bestScore = float.PositiveInfinity;
        float bestRawDist = float.PositiveInfinity;

        for (int i = 0; i < pellets.Count; i++)
        {
            var p = pellets[i];
            if (p.Eaten || !p.InWater || p == koi.BlockedFeedTarget || !CanReachFood(koi, p)) continue;
            Vector3 toP = p.Pos - koi.Pos;
            float d = toP.Length();
            float forwardDot = d > 0.001f ? Vector3.Dot(koi.SmoothDir, toP / d) : 1f;
            // Prefer pellets ahead of the koi so it sweeps forward in smooth arcs instead of snapping 180 deg.
            float score = d * (1.28f - 0.38f * forwardDot);
            // Avoid head-on collisions over the same crumb if another big koi is already closer to it.
            for (int bi = 0; bi < bigKois.Count; bi++)
            {
                var other = bigKois[bi];
                if (ReferenceEquals(other, koi) || other.FeedTarget != p
                    || other.State == KoiBehavior.Flee || other.EscapeTimer > 0f) continue;
                score = float.PositiveInfinity;
                break;
            }
            if (score < bestScore)
            {
                bestScore = score;
                bestRawDist = d;
                best = p;
            }
        }

        if (current != null)
        {
            // Keep target locked unless another pellet ahead is substantially closer (prevents left/right jitter).
            if (best == null || best == current || bestRawDist >= currentDist * 0.65f)
            {
                foodDist = currentDist;
                return current;
            }
        }

        if (koi.FeedTarget != best)
        {
            koi.FeedStallTimer = 0f;
            koi.BestMouthDistance = float.PositiveInfinity;
        }
        koi.FeedTarget = best;
        foodDist = bestRawDist;
        return best;
    }

    Vector3 FoodApproachDirection(BigKoiState koi, FoodPellet food)
    {
        Vector3 delta = food.Pos - koi.Pos;
        Vector3 horizontal = SafeNormalize(new Vector3(delta.X, 0f, delta.Z),
            SafeNormalize(new Vector3(koi.SmoothDir.X, 0f, koi.SmoothDir.Z), Vector3.UnitX));
        // Floating crumbs are approached nose-up from below the water surface.
        float pitch = Math.Clamp(MathF.Atan2(delta.Y, MathF.Sqrt(delta.X * delta.X + delta.Z * delta.Z)),
            food.Floating ? 0.08f : -MathF.Asin(0.28f), MathF.Asin(0.28f));
        return horizontal * MathF.Cos(pitch) + Vector3.UnitY * MathF.Sin(pitch);
    }

    bool CanReachFood(BigKoiState koi, FoodPellet food)
    {
        float scale = koi.Scale > 0.01f ? koi.Scale : (fishScale > 0.01f ? fishScale : 0.5f);
        Vector3 approach = FoodApproachDirection(koi, food);
        Vector3 center = food.Pos - approach * (1.04f * scale);
        Vector3 velocity = Vector3.Zero;
        ClampPositionToTank(ref center, ref velocity, approach, koi.BodyLen * 0.5f * scale,
            koi.TailLen * scale, 0.38f * scale);
        // Only pursue crumbs the mouth can reach without pushing the body through glass or scenery.
        float reach = 0.42f * MathF.Max(0.80f, scale) + food.Radius;
        return Vector3.Distance(center + approach * (1.04f * scale), food.Pos) < reach
            && !IsInsideAnyRock(center, koi.BodyLen * 0.5f * scale * MathF.Abs(approach.X) + 0.10f,
                0.34f * scale, koi.BodyLen * 0.5f * scale * MathF.Abs(approach.Z) + 0.10f);
    }

    void StartleBigKoi(BigKoiState koi, Vector3 cursorWorld)
    {
        bool wasCalm = koi.FleeEnergy < 0.25f;
        koi.FleeEnergy = 1.0f;
        koi.State = KoiBehavior.Flee;

        if (wasCalm || koi.FleeBurstTimer <= 0f)
        {
            Vector3 away = koi.Pos - cursorWorld;
            if (away.LengthSquared() < 0.01f)
                away = new Vector3(RandFloat() - 0.5f, RandFloat() - 0.5f, RandFloat() - 0.5f);
            away = SafeNormalize(away, Vector3.UnitX);

            Vector3 esc = SafeNormalize(new Vector3(
                away.X + (RandFloat() - 0.5f) * 1.3f,
                away.Y + (RandFloat() - 0.5f) * 0.7f,
                (RandFloat() - 0.5f) * 1.4f), Vector3.UnitX);
            koi.FleeTarget = new Vector3(
                Math.Clamp(koi.Pos.X + esc.X * 3.8f, -SwimHalfW + 1.2f, SwimHalfW - 1.2f),
                Math.Clamp(koi.Pos.Y + esc.Y * 3.8f, SwimMinY + 0.55f, SwimMaxY - 0.55f),
                Math.Clamp(koi.Pos.Z + esc.Z * 3.8f, -SwimHalfD + 0.75f, SwimHalfD - 0.75f));
            koi.FleeBurstTimer = 0.85f + RandFloat() * 0.45f;

            if (wasCalm) koi.Vel += esc * 2.4f;
            for (int i = 0; i < 5; i++)
            {
                SpawnBubble(
                    koi.Pos.X - koi.Dir.X * 0.75f + (RandFloat() - 0.5f) * 0.3f,
                    koi.Pos.Y + (RandFloat() - 0.5f) * 0.25f,
                    koi.Pos.Z - koi.Dir.Z * 0.75f + (RandFloat() - 0.5f) * 0.3f,
                    0.018f + RandFloat() * 0.026f, 0.65f + RandFloat() * 0.45f, 2.0f);
            }
        }
    }

    void UpdateKoiCuriosity(float dt, bool pointerInside, Vector2 pointer)
    {
        curiosityCooldown = MathF.Max(0f, curiosityCooldown - dt);
        if (!pointerInside || Vector2.DistanceSquared(pointer, hoverAnchor) > 0.008f)
        {
            hoverAnchor = pointer;
            hoverStillTime = 0f;
            hoverConsumed = false;
            curiousKoi = null;
        }
        if (!pointerInside || pellets.Count > 0)
        {
            curiousKoi = null;
            return;
        }

        hoverStillTime += dt;
        if (curiousKoi != null && (!bigKois.Contains(curiousKoi) || (hoverStillTime > 5.4f && curiosityPauseRemaining <= 0f)))
            curiousKoi = null;
        if (curiousKoi != null && curiosityPauseRemaining > 0f)
        {
            curiosityPauseRemaining -= dt;
            if (curiosityPauseRemaining <= 0f) curiousKoi = null;
        }
        if (hoverConsumed || curiosityCooldown > 0f || hoverStillTime > 1.4f)
            return;

        GetCameraRay(pointer.X, pointer.Y, out Vector3 origin, out Vector3 direction);
        float nearestDepth = float.PositiveInfinity;
        float anticipation = hungerAnticipation;
        float pickRadiusScale = 1.30f + anticipation * 2.20f;
        foreach (var koi in bigKois)
        {
            float depth = Vector3.Dot(koi.Pos - origin, direction);
            if (depth <= 0f || depth >= nearestDepth || koi.State != KoiBehavior.Cruise
                || !RaySphereIntersect(origin, direction, koi.Pos, pickRadiusScale * MathF.Max(0.5f, koi.Scale)))
                continue;
            curiousKoi = koi;
            nearestDepth = depth;
        }
        if (curiousKoi == null) return;

        hoverConsumed = true;
        hoverStillTime = 0f;
        curiosityCooldown = MathF.Max(2.2f, 6f - anticipation * 3.5f);
        var fish = curiousKoi;
        Vector3 hoverPoint = origin + direction * nearestDepth;
        float side = hoverAnchor.X > 0f ? -1f : 1f;
        curiosityPauseRemaining = 0f;
        float sideOffset = MathF.Max(0.18f, 0.7f - familiarity * 0.37f - anticipation * 0.25f);
        curiosityTarget = new Vector3(
            Math.Clamp(hoverPoint.X + side * sideOffset, -SwimHalfW + 1.1f, SwimHalfW - 1.1f),
            Math.Clamp(hoverPoint.Y - 0.12f + anticipation * 0.28f, SwimMinY + 0.55f, SwimMaxY - 0.35f),
            Math.Clamp(hoverPoint.Z + 0.45f + familiarity * 0.25f + anticipation * 0.22f, -SwimHalfD + 0.65f, SwimHalfD - 0.65f));
        if (familiarity > 0f || anticipation > 0f)
        {
            // A pause near the glass must still be inside the normal cruise steering margins.
            curiosityTarget = Vector3.Clamp(curiosityTarget,
                new Vector3(-SwimHalfW + 1.85f, SwimMinY + 0.68f, -SwimHalfD + 1.05f),
                new Vector3(SwimHalfW - 1.85f, SwimMaxY - 0.68f, SwimHalfD - 1.05f));
        }
        if (anticipation < 0.45f)
        {
            StartleBigKoi(fish, hoverPoint);
            fish.FleeEnergy = MathF.Max(0.10f, (0.55f - familiarity * 0.33f) * (1f - anticipation * 0.75f));
            fish.Vel *= 0.72f - familiarity * 0.30f;
        }
    }

    void UpdateBigKoi(float dt, float t, bool pointerInside, float ndcX, float ndcY)
    {
        RefreshHungrySelection();
        imitationCooldown = MathF.Max(0f, imitationCooldown - dt);
        for (int i = 0; i < bigKois.Count; i++)
        {
            if (IsBigKoiAway(i)) continue;
            var koi = bigKois[i];
            if (koi.TargetScale > 0.01f && MathF.Abs(koi.Scale - koi.TargetScale) > 0.002f)
                koi.Scale += (koi.TargetScale - koi.Scale) * MathF.Min(1f, dt * 3.4f);
            Vector3 previousHeading = koi.SmoothDir;
            float previousTurnSpeed = MathF.Abs(koi.YawRate);
            UpdateSingleBigKoi(koi, i, dt, t, pointerInside, ndcX, ndcY);
            if (bigKois.Count == 1 && koi.State == KoiBehavior.Cruise && imitationCooldown == 0f
                && previousTurnSpeed <= 0.92f && MathF.Abs(koi.YawRate) > 0.92f)
                CueSmallFishTurn(koi, previousHeading);
        }

        // Hard non-penetration & velocity-deflection pass so big koi never collide head-on or clip through each other.
        int count = bigKois.Count;
        if (count < 2) return;
        for (int iter = 0; iter < 2; iter++)
        {
            for (int i = 0; i < count; i++)
            {
                if (IsBigKoiAway(i)) continue;
                var a = bigKois[i];
                float sA = a.Scale > 0.01f ? a.Scale : 0.5f;
                for (int j = i + 1; j < count; j++)
                {
                    if (IsBigKoiAway(j)) continue;
                    var b = bigKois[j];
                    float sB = b.Scale > 0.01f ? b.Scale : 0.5f;
                    Vector3 delta = a.Pos - b.Pos;
                    float distSq = delta.LengthSquared();
                    float hardDist = (sA + sB) * 1.28f;
                    if (distSq >= hardDist * hardDist) continue;

                    float dist = MathF.Sqrt(distSq);
                    Vector3 normal = dist > 0.001f
                        ? delta / dist
                        : new Vector3(i % 2 == 0 ? 1f : -1f, 0.25f, 0.35f);
                    normal = SafeNormalize(normal, Vector3.UnitX);

                    float push = (hardDist - dist) * 0.52f;
                    a.Pos += normal * push;
                    b.Pos -= normal * push;

                    // Remove closing velocity without injecting a tangential impulse every frame.
                    // Repeated opposite lateral impulses make a pair orbit its common center.
                    Vector3 relVel = a.Vel - b.Vel;
                    float closing = Vector3.Dot(relVel, normal);
                    if (closing < 0f)
                    {
                        Vector3 impulse = normal * (-closing * 0.65f);
                        a.Vel += impulse;
                        b.Vel -= impulse;
                    }

                    EnforceTankRebound(ref a.Pos, ref a.Vel, a.SmoothDir, ref a.FleeTarget, ref a.WanderTarget, a.BodyLen * 0.5f * sA, a.TailLen * sA, 0.38f * sA, isBig: true);
                    EnforceTankRebound(ref b.Pos, ref b.Vel, b.SmoothDir, ref b.FleeTarget, ref b.WanderTarget, b.BodyLen * 0.5f * sB, b.TailLen * sB, 0.38f * sB, isBig: true);
                }
            }
        }
        // Pair separation can push a fish upward after its individual update.
        foreach (var koi in bigKois)
        {
            if (IsBigKoiAway(bigKois.IndexOf(koi))) continue;
            float scale = koi.Scale > 0.01f ? koi.Scale : 0.5f;
            ClampPositionToTank(ref koi.Pos, ref koi.Vel, koi.SmoothDir, koi.BodyLen * 0.5f * scale,
                koi.TailLen * scale, 0.38f * scale);
        }
    }

    void UpdateSingleBigKoi(BigKoiState koi, int koiIndex, float dt, float t, bool pointerInside, float ndcX, float ndcY)
    {
        float koiScale = koi.Scale > 0.01f ? koi.Scale : (fishScale > 0.01f ? fishScale : 0.5f);
        if (koiIndex == HungryFishIndex && breachApproachActive && breachExitIntent == Koi3DExitIntent.FollowCursor)
        {
            koi.BreachRecoveryTimer = koi.FleeEnergy = 0f;
            if (koi.State == KoiBehavior.Flee) koi.State = KoiBehavior.Cruise;
        }
        ClampPositionToTank(ref koi.Pos, ref koi.Vel, koi.SmoothDir, koi.BodyLen * 0.5f * koiScale,
            koi.TailLen * koiScale, 0.38f * koiScale);
        koi.FeedCooldown = MathF.Max(0f, koi.FeedCooldown - dt);
        koi.BreachRecoveryTimer = MathF.Max(0f, koi.BreachRecoveryTimer - dt);
        if (koi.BreachRecoveryTimer <= 0f) koi.CursorReturnTarget = null;
        if (koi.CursorReturnTarget is Vector3 reachedTarget && Vector3.DistanceSquared(koi.Pos, reachedTarget) < 0.16f)
        {
            // A top-edge hover can produce a nearby safe target. Once reached,
            // resume swimming instead of overshooting and turning back upward.
            koi.CursorReturnTarget = null;
            koi.BreachRecoveryTimer = 0f;
        }
        koi.EscapeTimer = breachApproachActive ? 0f : MathF.Max(0f, koi.EscapeTimer - dt);
        if (Vector3.DistanceSquared(koi.Pos, koi.ProgressAnchor) > 0.22f * 0.22f)
        {
            koi.ProgressAnchor = koi.Pos;
            koi.NoProgressTimer = 0f;
        }
        else koi.NoProgressTimer += dt;
        if (koi.NoProgressTimer > 3.5f && (koi.State != KoiBehavior.Cruise || koi.EdgePauseTimer <= 0f)
            && !breachApproachActive)
        {
            // Escape a glass/scenery/colony deadlock instead of repeatedly pressing against it.
            koi.EscapeDirection = SafeNormalize(new Vector3(-koi.Pos.X * 0.65f, -koi.Pos.Y * 0.8f,
                -0.8f - koi.Pos.Z), Vector3.UnitX);
            koi.EscapeTimer = 1.5f;
            koi.NoProgressTimer = 0f;
            koi.BlockedFeedTarget = koi.FeedTarget;
            koi.FeedTarget = null;
            koi.WanderTarget = new Vector3(0f, 0f, -0.8f);
            koi.WanderTimer = 2.5f;
        }
        Vector3 cursorWorld = Vector3.Zero;
        if (pointerInside)
        {
            GetCameraRay(ndcX, ndcY, out Vector3 rOrig, out Vector3 rDir);
            if (MathF.Abs(rDir.Z) > 0.001f)
            {
                float tPlane = (koi.Pos.Z - rOrig.Z) / rDir.Z;
                cursorWorld = rOrig + rDir * Math.Clamp(tPlane, 1f, 30f);
            }
        }

        if (koi.FleeEnergy > 0f)
        {
            koi.FleeEnergy = MathF.Max(0f, koi.FleeEnergy - dt * 0.56f);
            if (koi.FleeEnergy <= 0.08f && koi.State == KoiBehavior.Flee)
            {
                koi.State = KoiBehavior.Cruise;
                koi.WanderTarget = PickRandomTankPoint(0.65f, 0.35f, 0.55f);
            }
        }

        FoodPellet? nearestFood = koi.EscapeTimer > 0f || koi.BreachRecoveryTimer > 0f
            || (koiIndex == HungryFishIndex && breachApproachActive) ? null : SelectBigKoiFood(koi, out _);
        if (koi.State != KoiBehavior.Flee)
        {
            if (nearestFood != null)
            {
                koi.State = KoiBehavior.Feed;
                koi.EdgePauseTimer = 0f;
            }
            else if (koi.State == KoiBehavior.Feed) koi.State = KoiBehavior.Cruise;
        }

        float targetSpeed = 1.12f, steerResp = 2.2f;
        bool pausingAtGlass = false;
        Vector3? feedingHeading = null;
        Vector3 desired;
        koi.MouthOpen = 0f;

        if (koi.BreachRecoveryTimer > 0f)
        {
            desired = koi.CursorReturnTarget is Vector3 returnTarget
                ? Koi3DInteractionMotion.CursorReturnHeading(koi.Pos, returnTarget, koi.SmoothDir)
                : SafeNormalize(new Vector3(MathF.Cos(koi.Yaw) * 0.65f, -0.70f, -0.15f), -Vector3.UnitY);
            targetSpeed = 1.65f;
            steerResp = 4.2f;
        }
        else if (koi.State == KoiBehavior.Flee)
        {
            koi.FleeBurstTimer -= dt;
            if (Vector3.Distance(koi.Pos, koi.FleeTarget) < 1.2f || koi.FleeBurstTimer <= 0f)
            {
                Vector3 farCorner = PickRandomTankPoint(0.60f, 0.32f, 0.55f);
                if (pointerInside && Vector3.Distance(farCorner, cursorWorld) < 2.4f)
                    farCorner.X = -MathF.Sign(cursorWorld.X == 0f ? 1f : cursorWorld.X) * (1.8f + RandFloat() * 1.2f);
                koi.FleeTarget = farCorner;
                koi.FleeBurstTimer = 0.80f + RandFloat() * 0.45f;
            }
            Vector3 toFlee = koi.FleeTarget - koi.Pos;
            Vector3 fleeDir = toFlee.LengthSquared() > 0.0001f ? Vector3.Normalize(toFlee) : koi.SmoothDir;
            desired = Vector3.Dot(koi.SmoothDir, fleeDir) < 0.0f
                ? koi.SmoothDir * 0.55f + fleeDir * 0.90f
                : fleeDir;
            targetSpeed = 2.4f + koi.FleeEnergy * 2.2f;
            steerResp = 3.6f;

            koi.BubbleTimer -= dt;
            if (koi.BubbleTimer <= 0f)
            {
                koi.BubbleTimer = 0.09f;
                SpawnBubble(koi.Pos.X - koi.Dir.X * 0.9f, koi.Pos.Y + (RandFloat() - 0.5f) * 0.18f, koi.Pos.Z - koi.Dir.Z * 0.9f, 0.016f + RandFloat() * 0.018f, 0.55f, 1.6f);
            }
        }
        else if (koi.State == KoiBehavior.Feed && nearestFood != null)
        {
            Vector3 approach = FoodApproachDirection(koi, nearestFood);
            feedingHeading = approach;
            float align = Vector3.Dot(koi.SmoothDir, approach);
            // Aim the mouth at the crumb, rather than driving the body center through it.
            // Brake while turning and on arrival; a minimum forward speed creates a perpetual orbit.
            Vector3 centerTarget = nearestFood.Pos - approach * (1.04f * koiScale);
            Vector3 unusedVelocity = Vector3.Zero;
            ClampPositionToTank(ref centerTarget, ref unusedVelocity, approach, koi.BodyLen * 0.5f * koiScale,
                koi.TailLen * koiScale, 0.38f * koiScale);
            desired = centerTarget - koi.Pos;
            targetSpeed = MathF.Min(2.55f, desired.Length() * 2.2f);
            targetSpeed *= Math.Clamp((align + 0.15f) / 0.95f, 0.08f, 1f);
            steerResp = 5.5f;
            pausingAtGlass = true;

            if (koi.GulpTimer > 0.14f)
            {
                // Brief forward glide right after swallowing so switching to the next pellet never twitches.
                feedingHeading = null;
                desired = koi.SmoothDir;
                targetSpeed = 0.65f;
                steerResp = 2.4f;
            }

            Vector3 mouthPos = koi.Pos + koi.SmoothDir * (1.04f * koiScale);
            float mouthDist = Vector3.Distance(mouthPos, nearestFood.Pos);
            if (mouthDist < 1.45f)
                koi.MouthOpen = Math.Clamp((1.45f - mouthDist) / 0.80f, 0f, 1f);

            // Pull food into the lips only after the visible mouth is close and facing it.
            float suctionRadius = 0.54f * MathF.Max(0.80f, koiScale);
            bool inFrontOfMouth = Vector3.Dot(koi.SmoothDir, SafeNormalize(nearestFood.Pos - koi.Pos, koi.SmoothDir)) > 0.25f;
            if (mouthDist < suctionRadius && inFrontOfMouth)
            {
                float pull = MathF.Min(1f, dt * 15.0f);
                nearestFood.Pos = Vector3.Lerp(nearestFood.Pos, mouthPos, pull);
                nearestFood.Vel = Vector3.Zero;
                mouthDist = Vector3.Distance(mouthPos, nearestFood.Pos);
            }
            if (mouthDist < 0.24f * MathF.Max(0.80f, koiScale) + nearestFood.Radius)
            {
                ConsumePellet(nearestFood, mouthPos, isBig: true);
                koi.FeedTarget = null;
                koi.GulpTimer = 0.30f;
                koi.FeedCooldown = 2f;
                koi.WanderTarget = koi.Pos + koi.SmoothDir * 3f;
                Vector3 coastVelocity = Vector3.Zero;
                ClampPositionToTank(ref koi.WanderTarget, ref coastVelocity, koi.SmoothDir,
                    koi.BodyLen * 0.5f * koiScale, koi.TailLen * koiScale, 0.38f * koiScale);
                koi.WanderTimer = 2f;
                for (int b = 0; b < 2; b++)
                {
                    SpawnBubble(
                        mouthPos.X + (RandFloat() - 0.5f) * 0.14f,
                        mouthPos.Y + 0.04f + b * 0.05f,
                        mouthPos.Z + (RandFloat() - 0.5f) * 0.14f,
                        0.015f + RandFloat() * 0.014f, 0.48f, 1.35f);
                }
            }
            else
            {
                if (mouthDist < koi.BestMouthDistance - 0.06f)
                {
                    koi.BestMouthDistance = mouthDist;
                    koi.FeedStallTimer = 0f;
                }
                else koi.FeedStallTimer += dt;
                if (koi.FeedStallTimer > 3f)
                {
                    // A sibling or scenery can block an otherwise valid approach. Resume swimming.
                    koi.BlockedFeedTarget = nearestFood;
                    koi.FeedTarget = null;
                    koi.State = KoiBehavior.Cruise;
                    feedingHeading = null;
                    koi.WanderTarget = PickRandomTankPoint(0.85f, 0.45f, 0.65f);
                    koi.WanderTimer = 2f;
                    desired = koi.WanderTarget - koi.Pos;
                    targetSpeed = 1.12f;
                }
            }
        }
        else if (ReferenceEquals(koi, curiousKoi) && !(koiIndex == HungryFishIndex && breachApproachActive))
        {
            desired = curiosityTarget - koi.Pos;
            float distance = desired.Length();
            targetSpeed = Math.Clamp(distance * 0.9f, 0.42f, 1.42f);
            // Brake within reach at every growth stage. Larger koi cannot approach as
            // closely because their body and fins need more clearance from the glass.
            if (curiosityPauseRemaining > 0f || distance < 0.45f)
            {
                if (familiarity > 0f)
                {
                    if (curiosityPauseRemaining <= 0f) curiosityPauseRemaining = 0.65f * familiarity;
                    pausingAtGlass = true;
                    targetSpeed = 0f;
                    steerResp = 6f;
                }
                else
                {
                    desired = koi.SmoothDir;
                    curiousKoi = null;
                }
            }
        }
        else if (koiIndex == ActiveBreachFishIndex && breachApproachActive && !IsBigKoiAway(koiIndex))
        {
            if (UpdateBreachApproach(koi, koiIndex, koiScale, dt, out desired, out targetSpeed, out Vector3 exitHeading)) return;
            feedingHeading = exitHeading;
            steerResp = 6f;
            pausingAtGlass = true;
        }
        else
        {
            koi.EdgeCooldown = MathF.Max(0f, koi.EdgeCooldown - dt);
            koi.EdgeTurnBoostTimer = MathF.Max(0f, koi.EdgeTurnBoostTimer - dt);
            koi.WanderTimer -= dt;
            if (koi.EdgePauseTimer > 0f)
            {
                koi.EdgePauseTimer -= dt;
                pausingAtGlass = true;
                desired = koi.WanderTarget - koi.Pos;
                targetSpeed = 0.16f;
                steerResp = 2.8f;
                if (koi.EdgePauseTimer <= 0f)
                {
                    koi.EdgeTurnBoostTimer = 0.50f;
                    koi.SwimEffort = MathF.Max(koi.SwimEffort, 1.38f);
                }
            }
            else
            {
                if (koi.WanderTimer <= 0f || Vector3.Distance(koi.Pos, koi.WanderTarget) < 1.05f)
                {
                    Vector3 nextTarget = PickRandomTankPoint(0.55f, 0.30f, 0.50f);
                    // Natural multi-fish vertical layering: larger adults prefer mid-lower water, smaller fry prefer mid-upper water
                    if (bigKois.Count >= 3)
                    {
                        float layerBias = koiScale >= 0.88f ? -0.38f : (koiScale <= 0.65f ? 0.36f : ((koiIndex % 2 == 0 ? 0.16f : -0.16f)));
                        nextTarget.Y = Math.Clamp(nextTarget.Y * 0.90f + layerBias, SwimMinY + 0.30f, SwimMaxY - 0.30f);
                    }
                    koi.WanderTarget = nextTarget;
                    koi.WanderTimer = 3.6f + RandFloat() * 3.2f;
                }
                desired = koi.WanderTarget - koi.Pos;
            // Young fry gently trail behind the nearest larger adult parent's tail for lifelike family schooling.
            if (bigKois.Count >= 2 && koiScale < 0.78f)
            {
                BigKoiState? parent = null;
                float bestParentDist = float.PositiveInfinity;
                for (int pi = 0; pi < bigKois.Count; pi++)
                {
                    if (pi == koiIndex || IsBigKoiAway(pi)) continue;
                    var cand = bigKois[pi];
                    float cScale = cand.Scale > 0.01f ? cand.Scale : 0.5f;
                    if (cScale < koiScale + 0.14f) continue;
                    float pd = Vector3.Distance(koi.Pos, cand.Pos);
                    if (pd < bestParentDist) { bestParentDist = pd; parent = cand; }
                }
                if (parent != null && parent.State == KoiBehavior.Cruise && bestParentDist < 4.5f
                    && bestParentDist > (koiScale + parent.Scale) * 1.6f)
                {
                    float pScale = parent.Scale > 0.01f ? parent.Scale : 0.95f;
                    // Keep the follow point outside the parent's collision radius.
                    float followDistance = (pScale + koiScale) * 1.28f + 0.5f;
                    Vector3 followSpot = parent.Pos - parent.SmoothDir * followDistance;
                    Vector3 toFollow = followSpot - koi.Pos;
                    if (toFollow.LengthSquared() > 0.16f)
                        desired += Vector3.Normalize(toFollow) * 0.45f + parent.SmoothDir * 0.20f;
                }
            }
                float glidePulse = 0.5f + 0.5f * MathF.Sin(t * 0.92f + MathF.Sin(t * 0.37f) * 1.4f);
                float turnBoost = koi.EdgeTurnBoostTimer > 0f ? 0.55f : 0f;
                targetSpeed = 0.82f + glidePulse * 0.60f + turnBoost;
                steerResp = koi.EdgeTurnBoostTimer > 0f ? 2.85f : 1.95f;
            }
        }

        if (koi.GulpTimer > 0f)
        {
            koi.GulpTimer -= dt;
            koi.MouthOpen = MathF.Max(koi.MouthOpen, MathF.Sin(Math.Clamp(koi.GulpTimer / 0.30f, 0f, 1f) * MathF.PI));
        }

        if (koi.Variant is 4 or 5)
        {
            koi.StardustTimer -= dt;
            bool pearlGold = koi.Variant == 4;
            float turnSpeed = MathF.Abs(koi.YawRate);
            bool turnFlash = !koi.GoldTurnActive && turnSpeed > 0.85f;
            if (turnFlash) koi.GoldTurnActive = true;
            else if (turnSpeed < 0.38f) koi.GoldTurnActive = false;
            if (turnFlash || koi.StardustTimer <= 0f)
            {
                // Sparse, graceful celestial starlight drifting off the upper veil fins & wide aura
                koi.StardustTimer = pearlGold ? 0.16f + RandFloat() * 0.12f : 0.19f + RandFloat() * 0.13f;
                Vector3 sideAxis = Vector3.Cross(koi.SmoothDir, Vector3.UnitY);
                if (sideAxis.LengthSquared() < 0.0001f) sideAxis = Vector3.UnitX;
                else sideAxis = Vector3.Normalize(sideAxis);
                int dustCount = turnFlash ? 2 : 1;
                for (int sd = 0; sd < dustCount; sd++)
                {
                    float along = (RandFloat() - 0.55f) * koi.BodyLen * 0.85f * koiScale;
                    float lateral = (RandFloat() - 0.5f) * 0.72f * koiScale;
                    float lift = (0.06f + RandFloat() * 0.34f) * koiScale;
                    Vector3 p = koi.Pos + koi.SmoothDir * along + sideAxis * lateral + new Vector3(0f, lift, 0f);
                    float radius = turnFlash ? 0.048f : (0.028f + RandFloat() * 0.016f);
                    SpawnStardust(p.X, p.Y, p.Z, radius, pearlGold ? (byte)1 : (byte)0);
                }
            }
        }

        if (koi.EscapeTimer > 0f)
        {
            desired = koi.EscapeDirection;
            feedingHeading = null;
            pausingAtGlass = false;
            targetSpeed = 1.35f;
            steerResp = 5f;
        }
        if (desired.LengthSquared() > 0.0001f)
            desired = Vector3.Normalize(desired) * targetSpeed;
        for (int j = 0; j < bigKois.Count; j++)
        {
            if (IsBigKoiAway(j)) continue;
            if (j == koiIndex) continue;
            var sib = bigKois[j];
            float sibScale = sib.Scale > 0.01f ? sib.Scale : 0.5f;
            Vector3 diff = koi.Pos - sib.Pos;
            float d = diff.Length();
            float avoidDist = (koiScale + sibScale) * 1.45f + 0.12f;
            if (d < avoidDist && d > 0.005f)
            {
                Vector3 n = diff / d;
                float closeness = 1f - d / avoidDist;
                float closingSpeed = MathF.Max(0f, -Vector3.Dot(koi.Vel - sib.Vel, n));
                // Radial separation must not continuously spin the whole group around its center.
                // Never pin a sibling nose-first against the front glass (+Z).
                if (koi.Pos.Z > 0.65f && n.Z > 0f) n = SafeNormalize(new Vector3(n.X, n.Y, -0.35f), -Vector3.UnitZ);
                float vertNudge = (koiIndex < j ? 0.24f : -0.24f) * closeness;
                desired += n * (closeness * (1.6f + closingSpeed * 0.6f))
                         + new Vector3(0f, vertNudge, 0f);
            }
            else if (koi.State == KoiBehavior.Cruise && sib.State == KoiBehavior.Cruise && koi.Gender != sib.Gender
                && koi.EdgePauseTimer <= 0f && d >= avoidDist && d < avoidDist + 1.35f)
            {
                // Gentle opposite-gender pair-swim alignment & occasional playful bubbles
                desired += sib.SmoothDir * 0.42f;
                koi.PairSwimCooldown = MathF.Max(0f, koi.PairSwimCooldown - dt);
                if (koi.PairSwimCooldown <= 0f && Vector3.Dot(koi.SmoothDir, sib.SmoothDir) > 0.55f)
                {
                    koi.PairSwimCooldown = 5.5f + RandFloat() * 3.5f;
                    Vector3 mid = (koi.Pos + sib.Pos) * 0.5f;
                    // Delicate double bubbles + 2 soft warm shimmer motes between the paired koi
                    SpawnBubble(mid.X - 0.06f, mid.Y + 0.08f, mid.Z, 0.018f + RandFloat() * 0.010f, 0.52f, 1.6f);
                    SpawnBubble(mid.X + 0.07f, mid.Y + 0.13f, mid.Z, 0.013f + RandFloat() * 0.008f, 0.46f, 1.4f);
                    SpawnStardustWithVel(new Vector3(mid.X - 0.04f, mid.Y + 0.12f, mid.Z), new Vector3(-0.08f, 0.34f, 0f), 0.014f, 1.35f, tintMode: 1);
                    SpawnStardustWithVel(new Vector3(mid.X + 0.05f, mid.Y + 0.15f, mid.Z), new Vector3(0.08f, 0.38f, 0f), 0.012f, 1.25f, tintMode: 1);
                }
            }
        }
        desired += ComputeSoftWallSteer(koi.Pos, 0.55f, 0.32f, 0.55f, koi.State == KoiBehavior.Flee ? 4.4f : 1.85f);
        desired += ComputeRockAvoidSteer(koi.Pos, koi.Vel, 0.24f * koiScale, 0.18f * koiScale, 0.22f * koiScale, koi.State == KoiBehavior.Flee ? 3.8f : 1.95f);
        desired.X += windBias * 0.18f;
        ApplySideGlassSteer(koi, koiIndex, koiScale, dt, ref desired, ref feedingHeading);
        if (koi.EscapeTimer > 0f)
            desired = desired * 0.25f + koi.EscapeDirection * 3f;

        koi.Vel = Vector3.Lerp(koi.Vel, desired, MathF.Min(1f, steerResp * dt));
        float speed = koi.Vel.Length();
        float maxAllowed = koi.State == KoiBehavior.Flee ? 4.8f : (koi.State == KoiBehavior.Feed ? 3.2f : 1.48f);
        if (speed > maxAllowed) koi.Vel *= maxAllowed / speed;
        else if (!pausingAtGlass && speed < 0.36f && speed > 0.001f) koi.Vel *= 0.36f / speed;

        koi.Pos += koi.Vel * dt;
        if (koi.Vel.LengthSquared() > 0.0025f) koi.Dir = Vector3.Normalize(koi.Vel);
        Vector3 edgeNormal = Vector3.Zero;
        bool hitEdge = false;
        if (koiIndex == HungryFishIndex && breachApproachActive)
            ClampPositionToTank(ref koi.Pos, ref koi.Vel, koi.SmoothDir, koi.BodyLen * 0.5f * koiScale, koi.TailLen * koiScale, 0.38f * koiScale);
        else
            hitEdge = EnforceTankRebound(ref koi.Pos, ref koi.Vel, koi.SmoothDir, ref koi.FleeTarget, ref koi.WanderTarget, koi.BodyLen * 0.5f * koiScale, koi.TailLen * koiScale, 0.38f * koiScale, isBig: true, out edgeNormal);
        if (EnforceRockCollision(ref koi.Pos, ref koi.Vel, koi.SmoothDir, koi.BodyLen * 0.5f * koiScale, 0.34f * koiScale, ref koi.WanderTarget, isBig: true))
            ClampPositionToTank(ref koi.Pos, ref koi.Vel, koi.SmoothDir, koi.BodyLen * 0.5f * koiScale, koi.TailLen * koiScale, 0.38f * koiScale);
        if (hitEdge && edgeNormal.X != 0f) LeaveSideGlass(koi, edgeNormal);
        if (hitEdge && edgeNormal.X == 0f && koi.State == KoiBehavior.Cruise && koi.EdgeCooldown <= 0f)
        {
            koi.EdgeCooldown = 2.2f;
            // Pick an inviting interior target away from the contacted border (and deeper in Z if front glass was hit)
            float aspectScale = Math.Clamp(EffectiveAspect / (16f / 9f), 0.75f, 1.35f);
            float tx = edgeNormal.X != 0f ? edgeNormal.X * (1.6f + RandFloat() * 3.4f) * aspectScale : (RandFloat() - 0.5f) * 8.4f * aspectScale;
            float ty = edgeNormal.Y != 0f ? edgeNormal.Y * (0.45f + RandFloat() * 1.45f) : (RandFloat() - 0.5f) * 3.8f;
            float tz = edgeNormal.Z < 0f ? (-1.95f + RandFloat() * 1.55f) : (edgeNormal.Z > 0f ? (0.15f + RandFloat() * 1.15f) : (-1.85f + RandFloat() * 3.1f));
            koi.WanderTarget = new Vector3(tx, ty, tz);
            koi.WanderTimer = 3.5f + RandFloat() * 2.5f;
            if (RandFloat() < 0.50f)
            {
                // Option A: Hover calmly near the edge for 1.0 - 1.9s before turning away
                koi.EdgePauseTimer = 1.0f + RandFloat() * 0.90f;
                koi.Vel *= 0.22f;
            }
            else
            {
                // Option B: Crisp tail-flick turnaround sweep with trailing bubbles
                koi.EdgeTurnBoostTimer = 0.55f;
                koi.SwimEffort = MathF.Max(koi.SwimEffort, 1.52f);
                koi.WagAmp = MathF.Max(koi.WagAmp, 0.23f);
                Vector3 turnDir = SafeNormalize(koi.WanderTarget - koi.Pos, edgeNormal);
                koi.Vel = turnDir * 1.15f;
                for (int b = 0; b < 3; b++)
                {
                    SpawnBubble(
                        koi.Pos.X - koi.SmoothDir.X * (0.65f * koiScale) + (RandFloat() - 0.5f) * 0.20f,
                        koi.Pos.Y + (RandFloat() - 0.5f) * 0.14f,
                        koi.Pos.Z - koi.SmoothDir.Z * (0.65f * koiScale) + (RandFloat() - 0.5f) * 0.20f,
                        0.016f + RandFloat() * 0.016f, 0.58f + RandFloat() * 0.30f, 1.6f);
                }
            }
        }
        if (koi.EscapeTimer > 0f) koi.Dir = koi.EscapeDirection;
        else if (feedingHeading.HasValue && (!hitEdge || (koiIndex == HungryFishIndex && breachApproachActive))) koi.Dir = feedingHeading.Value;
        else if (koi.Vel.LengthSquared() > 0.0025f) koi.Dir = Vector3.Normalize(koi.Vel);

        // Steer Yaw/Pitch with an angular-velocity cap so wall rebounds or reversals never snap/twitch through zero.
        float targetYaw = MathF.Atan2(-koi.Dir.Z, koi.Dir.X);
        if (!float.IsFinite(targetYaw)) targetYaw = 0f;
        float curYaw = float.IsFinite(koi.Yaw) ? koi.Yaw : 0f;
        float yawDiff = MathF.IEEERemainder(targetYaw - curYaw, MathF.Tau);
        float maxYawStep = (koi.State == KoiBehavior.Flee ? 4.4f : 2.3f) * dt;
        float yawStep = Math.Clamp(yawDiff * MathF.Min(1f, dt * 4.5f), -maxYawStep, maxYawStep);
        float yaw = MathF.IEEERemainder(curYaw + yawStep, MathF.Tau);

        float pitchLimit = koi.BreachRecoveryTimer > 0f ? (koi.CursorReturnTarget.HasValue ? 0.94f : 0.48f) : 0.28f;
        float targetPitch = MathF.Asin(Math.Clamp(koi.Dir.Y, -pitchLimit, pitchLimit));
        float maxPitchStep = (koi.State == KoiBehavior.Flee ? 1.8f : 0.95f) * dt;
        float pitchStep = Math.Clamp((targetPitch - koi.Pitch) * MathF.Min(1f, dt * 3.0f), -maxPitchStep, maxPitchStep);
        float pitch = koi.Pitch + pitchStep;
        float cosP = MathF.Cos(pitch);
        koi.SmoothDir = new Vector3(MathF.Cos(yaw) * cosP, MathF.Sin(pitch), -MathF.Sin(yaw) * cosP);

        float clampedYawRate = Math.Clamp(yawStep / MathF.Max(0.012f, dt), -2.6f, 2.6f);
        koi.YawRate += (clampedYawRate - koi.YawRate) * MathF.Min(1f, dt * 4.2f);
        koi.LastYaw = yaw;

        float targetRoll = Math.Clamp(-koi.YawRate * 0.055f, -0.15f, 0.15f);
        koi.Roll += (targetRoll - koi.Roll) * MathF.Min(1f, dt * 4.5f);
        koi.Yaw = yaw;
        koi.Pitch = pitch;
        // Turning changes the body's vertical extent. Recheck after the new pose,
        // not only before it, so a raised head cannot cross the water surface.
        ClampPositionToTank(ref koi.Pos, ref koi.Vel, koi.SmoothDir, koi.BodyLen * 0.5f * koiScale,
            koi.TailLen * koiScale, 0.38f * koiScale);

        if (koi.EscapeTimer > 0f || Vector3.DistanceSquared(koi.Pos, koi.OrbitAnchor) > 36f)
        {
            koi.OrbitAnchor = koi.Pos;
            koi.OrbitTurn = 0f;
        }
        else if (!breachApproachActive)
        {
            koi.OrbitTurn += yawStep;
            if (MathF.Abs(koi.OrbitTurn) > MathF.PI)
            {
                // Break a small-area orbit before another lap with a short opposite turn
                // and a feeding pause, rather than continuing the same circular turn.
                float escapeYaw = yaw - MathF.Sign(koi.OrbitTurn) * 2.0f;
                koi.EscapeDirection = SafeNormalize(new Vector3(MathF.Cos(escapeYaw),
                    -koi.Pos.Y * 0.2f, -MathF.Sin(escapeYaw)), Vector3.UnitX);
                koi.EscapeTimer = 2f;
                koi.FeedCooldown = 3f;
                koi.FeedTarget = null;
                koi.WanderTarget = new Vector3(0f, 0f, -0.8f);
                koi.WanderTimer = 3f;
                koi.OrbitAnchor = koi.Pos;
                koi.OrbitTurn = 0f;
            }
        }


        float curSpeed = koi.Vel.Length();
        float glideWave = 0.5f + 0.5f * MathF.Sin(t * 0.92f + MathF.Sin(t * 0.37f) * 1.4f);
        float targetEffort = koi.State == KoiBehavior.Flee ? 1.55f : (koi.State == KoiBehavior.Feed ? 1.22f : (0.42f + glideWave * 0.68f + MathF.Abs(koi.YawRate) * 0.22f));
        koi.SwimEffort += (targetEffort - koi.SwimEffort) * MathF.Min(1f, dt * 4.5f);

        float wagFreq = 3.2f + curSpeed * 3.1f + koi.SwimEffort * 2.2f + koi.FleeEnergy * 5.2f;
        koi.WagPhase += wagFreq * dt;

        float wagAmp = 0.115f + koi.SwimEffort * 0.065f + MathF.Min(0.085f, curSpeed * 0.016f);
        float targetBend = Math.Clamp(koi.YawRate * 0.24f, -0.95f, 0.95f);
        koi.BodyBend += (targetBend - koi.BodyBend) * MathF.Min(1f, dt * 5.5f);

        koi.WagAmp = wagAmp;

        // Gentle surface ripple when a koi glides close to the water surface
        koi.SurfaceRippleTimer = MathF.Max(0f, koi.SurfaceRippleTimer - dt);
        if (koi.Pos.Y > WaterY - 0.62f && curSpeed > 0.42f && koi.SurfaceRippleTimer <= 0f)
        {
            koi.SurfaceRippleTimer = 1.15f + RandFloat() * 0.75f;
            SpawnRipple(koi.Pos.X, koi.Pos.Z, 0.78f + koiScale * 0.28f, 0.34f);
        }
    }

    void CueSmallFishTurn(BigKoiState koi, Vector3 previousHeading)
    {
        SmallKoiState? first = null, second = null;
        float firstDistance = 9f, secondDistance = 9f;
        int count = Math.Min(activeSmallFishCount, smallFish.Count);
        for (int i = 0; i < count; i++)
        {
            var fish = smallFish[i];
            Vector3 offset = fish.Pos - koi.Pos;
            float distance = offset.LengthSquared();
            if (distance < 0.9f || Vector3.Dot(offset, previousHeading) > 0.35f) continue;
            if (distance < firstDistance)
            {
                second = first;
                secondDistance = firstDistance;
                first = fish;
                firstDistance = distance;
            }
            else if (distance < secondDistance)
            {
                second = fish;
                secondDistance = distance;
            }
        }
        if (first == null) return;
        imitationCooldown = 3.5f + RandFloat() * 1.5f;
        first.ImitationDelay = 0.28f;
        first.ImitationTime = 0.70f;
        if (second == null) return;
        second.ImitationDelay = RandFloat() < 0.4f ? 0.68f : 0.46f;
        second.ImitationTime = 0.58f;
    }


}
