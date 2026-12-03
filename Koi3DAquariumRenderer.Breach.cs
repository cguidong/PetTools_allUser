#nullable enable
using System;
using System.Numerics;

namespace OffWorkWidget.WinUI;

// Worker-owned water entry/exit and the synchronized interaction port.
internal sealed unsafe partial class Koi3DAquariumRenderer
{
    volatile bool hungryFishAway;
    volatile int extraAwayFishMask;
    volatile bool breachApproachActive;
    volatile bool breachLaunchReady;
    float breachLaunchNormX = 0.5f;
    float breachLaunchDirX = 1f;
    float breachLaunchNormY = 0.15f, breachWaterNormY = 0.08f;
    float breachLaunchZ = 0.08f;
    float breachApproachElapsed;
    long breachApproachVersion;
    Koi3DExitIntent breachExitIntent;
    long breachPlanVersion = -1;
    Vector3 breachApproachTarget;
    float breachApproachDirection;
    int hungryFishIndex, lastJumpFishIndex = -1;
    long hungrySelectionVersion = -1;
    int hungryAppearanceVariant;
    float hungryAppearanceScale = 0.85f;
    int HungryFishIndex => Math.Clamp(hungryFishIndex, 0, Math.Max(0, bigKois.Count - 1));
    (float NormX, float DirX, Vector2? CursorTarget)? pendingBreachLand;
    float returnMinNormX = 0.20f, returnMaxNormX = 0.80f, returnCenterNormY = 0.22f, returnWaterNormY = 0.13f;

    public bool HungryFishAway => hungryFishAway;
    internal int CurrentHungryFishIndex => HungryFishIndex;
    internal void SetExtraAwayFishMask(int mask) => extraAwayFishMask = mask;
    internal bool IsBigKoiAway(int index)
        => (hungryFishAway && index == HungryFishIndex)
        || (index >= 0 && index < 30 && (extraAwayFishMask & (1 << index)) != 0);

    public void GetHungryFishAppearance(out int variant, out float scale)
    {
        lock (inputLock) { variant = hungryAppearanceVariant; scale = hungryAppearanceScale; }
    }

    void RefreshHungrySelection()
    {
        if (bigKois.Count == 0) return;
        lock (inputLock)
        {
            if (breachApproachActive && hungrySelectionVersion != breachApproachVersion)
            {
                hungrySelectionVersion = breachApproachVersion;
                hungryFishIndex = breachExitIntent == Koi3DExitIntent.FollowCursor && lastJumpFishIndex >= 0
                    ? Math.Clamp(lastJumpFishIndex, 0, bigKois.Count - 1)
                    : Koi3DInteractionSelection.ChooseFish(bigKois.Count, lastJumpFishIndex, bigKois.Count > 1 ? RandFloat() : 0f);
            }
            var koi = bigKois[HungryFishIndex];
            hungryAppearanceVariant = koi.Variant;
            hungryAppearanceScale = koi.Scale > 0.01f ? koi.Scale : 0.5f;
        }
    }

    public void GetBreachSurfaceBounds(out float minX, out float maxX)
    {
        lock (inputLock) { minX = returnMinNormX; maxX = returnMaxNormX; }
    }

    public void PrepareCursorReturn(float preferredNormX, out float normX, out float normY)
    {
        lock (inputLock)
        {
            normX = Math.Clamp(preferredNormX, returnMinNormX, returnMaxNormX);
            normY = returnCenterNormY;
            breachLaunchNormY = returnCenterNormY;
            breachLaunchZ = 0.08f;
            breachWaterNormY = returnWaterNormY;
        }
    }

    void UpdateBreachSurfaceProjection()
    {
        if (bigKois.Count == 0) return;
        var koi = bigKois[HungryFishIndex];
        float scale = koi.Scale > 0.01f ? koi.Scale : (fishScale > 0.01f ? fishScale : 0.5f);
        GetSafeTankBounds(0.08f, new Vector3(MathF.Cos(0.4f), -MathF.Sin(0.4f), 0f),
            koi.BodyLen * 0.5f * scale, koi.TailLen * scale, 0.38f * scale,
            out float maxX, out _, out float maxY, out _, out _);
        Vector4 left = Vector4.Transform(new Vector4(-maxX, maxY - 0.02f, 0.08f, 1f), viewProj);
        Vector4 right = Vector4.Transform(new Vector4(maxX, maxY - 0.02f, 0.08f, 1f), viewProj);
        Vector4 water = Vector4.Transform(new Vector4(0f, WaterY, 0.08f, 1f), viewProj);
        if (left.W <= 0.01f || right.W <= 0.01f || water.W <= 0.01f) return;
        lock (inputLock)
        {
            returnMinNormX = Math.Clamp(0.5f + left.X / left.W * 0.5f, 0.14f, 0.49f);
            returnMaxNormX = Math.Clamp(0.5f + right.X / right.W * 0.5f, 0.51f, 0.86f);
            returnCenterNormY = 0.5f - left.Y / left.W * 0.5f;
            returnWaterNormY = 0.5f - water.Y / water.W * 0.5f;
        }
    }

    public void SetHungryFishAway(bool away) { hungryFishAway = away; if (!away) extraAwayFishMask = 0; }

    public void RequestBreachApproach(Koi3DExitIntent intent = Koi3DExitIntent.BreachJump)
    {
        lock (inputLock)
        {
            breachApproachVersion++;
            breachExitIntent = intent;
            breachLaunchReady = false;
            breachApproachElapsed = 0f;
            breachApproachActive = true;
        }
    }

    bool UpdateBreachApproach(BigKoiState koi, float scale, float dt,
        out Vector3 desired, out float speed, out Vector3 heading)
    {
        desired = Vector3.Zero;
        speed = 0f;
        heading = koi.SmoothDir;
        long version;
        Koi3DExitIntent intent;
        lock (inputLock)
        {
            if (!breachApproachActive || hungryFishAway) return true;
            version = breachApproachVersion;
            intent = breachExitIntent;
        }
        GetSafeTankBounds(koi.Pos.Z, koi.SmoothDir, koi.BodyLen * 0.5f * scale,
            koi.TailLen * scale, 0.38f * scale, out float maxX, out _, out float maxY, out _, out _);
        if (breachPlanVersion != version)
        {
            breachPlanVersion = version;
            breachApproachElapsed = 0f;
            breachApproachDirection = MathF.Abs(koi.SmoothDir.X) > 0.15f ? MathF.Sign(koi.SmoothDir.X) : (koi.Pos.X >= 0f ? -1f : 1f);
            if (koi.Pos.X * breachApproachDirection > maxX * 0.55f) breachApproachDirection = -breachApproachDirection;
            // Follow exits at its current depth. A jump may prepare closer to the front.
            breachApproachTarget = new Vector3(Math.Clamp(koi.Pos.X + breachApproachDirection * 0.55f,
                -maxX * 0.75f, maxX * 0.75f), 0f, intent == Koi3DExitIntent.FollowCursor ? koi.Pos.Z : 0.08f);
        }
        breachApproachElapsed += dt;
        koi.EdgePauseTimer = 0f;
        breachApproachTarget.Y = maxY - 0.04f;
        desired = breachApproachTarget - koi.Pos;
        speed = MathF.Min(2.35f, desired.Length() * 2.8f);
        heading = intent == Koi3DExitIntent.FollowCursor
            ? new Vector3(breachApproachDirection * MathF.Sqrt(1f - 0.28f * 0.28f), 0.28f, 0f)
            : SafeNormalize(new Vector3(desired.X, MathF.Max(0.28f, desired.Y), desired.Z), Vector3.UnitY);
        koi.SwimEffort = MathF.Max(koi.SwimEffort, 1.4f);
        float preparationDelay = intent == Koi3DExitIntent.FollowCursor ? 0.12f : 0.45f;
        bool depthReady = intent == Koi3DExitIntent.FollowCursor || MathF.Abs(koi.Pos.Z - 0.08f) < 0.24f;
        if (breachApproachElapsed < preparationDelay || koi.Pos.Y < maxY - 0.12f || !depthReady || koi.SmoothDir.Y <= 0.08f)
            return false;
        Vector4 clip = Vector4.Transform(new Vector4(koi.Pos, 1f), viewProj);
        Vector4 water = Vector4.Transform(new Vector4(koi.Pos.X, WaterY, koi.Pos.Z, 1f), viewProj);
        lock (inputLock)
        {
            if (!breachApproachActive || version != breachApproachVersion) return true;
            breachLaunchNormX = clip.W > 0.01f ? Math.Clamp(0.5f + clip.X / clip.W * 0.5f, 0.05f, 0.95f) : 0.5f;
            breachLaunchNormY = clip.W > 0.01f ? 0.5f - clip.Y / clip.W * 0.5f : 0.15f;
            breachWaterNormY = water.W > 0.01f ? 0.5f - water.Y / water.W * 0.5f : 0.08f;
            breachLaunchDirX = breachApproachDirection;
            breachLaunchZ = koi.Pos.Z;
            breachLaunchReady = true;
            breachApproachActive = false;
            hungryFishAway = true;
            lastJumpFishIndex = HungryFishIndex;
            koi.FeedTarget = null;
        }
        SpawnRipple(koi.Pos.X, koi.Pos.Z, 1.40f, 0.78f);
        pendingRipples.Add(new PendingRipple { X = koi.Pos.X, Z = koi.Pos.Z, Delay = 0.12f, MaxScale = 1.05f, Opacity = 0.52f });
        SpawnSplash(koi.Pos.X, koi.Pos.Z, 4);
        return true;
    }

    public void CancelBreachApproach()
    {
        lock (inputLock)
        {
            breachApproachVersion++;
            breachApproachActive = false;
            breachLaunchReady = false;
            pendingBreachLand = null;
        }
    }

    public bool TryConsumeBreachLaunch(out float normX, out float dirX)
        => TryConsumeBreachLaunch(out normX, out dirX, out _, out _);

    public bool TryConsumeBreachLaunch(out float normX, out float dirX, out float normY, out float waterNormY)
    {
        lock (inputLock)
        {
            if (breachLaunchReady)
            {
                normX = breachLaunchNormX;
                dirX = breachLaunchDirX;
                normY = breachLaunchNormY;
                waterNormY = breachWaterNormY;
                breachLaunchReady = false;
                return true;
            }
        }
        normX = 0.5f;
        dirX = 1f;
        normY = breachLaunchNormY;
        waterNormY = breachWaterNormY;
        return false;
    }

    public void CompleteBreachLanding(float normX, float dirX, Vector2? cursorTarget = null)
    {
        lock (inputLock)
        {
            breachApproachVersion++;
            breachApproachActive = false;
            breachLaunchReady = false;
            pendingBreachLand = (Math.Clamp(normX, 0.14f, 0.86f), dirX >= 0f ? 1f : -1f, cursorTarget);
        }
    }

    void ApplyBreachLanding(float normX, float dirX, Vector2? cursorTarget)
    {
        if (bigKois.Count == 0) return;
        var koi = bigKois[HungryFishIndex];
        float scale = koi.Scale > 0.01f ? koi.Scale : (fishScale > 0.01f ? fishScale : 0.5f);
        float z = breachLaunchZ;
        GetCameraRay(normX * 2f - 1f, 1f - breachLaunchNormY * 2f, out Vector3 origin, out Vector3 ray);
        float worldX = MathF.Abs(ray.Z) > 0.001f ? (origin + ray * ((z - origin.Z) / ray.Z)).X : 0f;
        koi.Yaw = dirX >= 0f ? 0f : MathF.PI;
        koi.Pitch = -0.40f;
        koi.Roll = 0f;
        koi.Dir = koi.SmoothDir = new Vector3(dirX * MathF.Cos(koi.Pitch), MathF.Sin(koi.Pitch), 0f);
        GetSafeTankBounds(z, koi.SmoothDir, koi.BodyLen * 0.5f * scale, koi.TailLen * scale, 0.38f * scale,
            out float maxX, out float minY, out float maxY, out _, out _);
        worldX = Math.Clamp(worldX, -maxX, maxX);
        koi.Pos = new Vector3(worldX, maxY - 0.02f, z);
        koi.Vel = new Vector3(dirX * 1.15f, -1.65f, -0.18f);
        koi.CursorReturnTarget = null;
        if (cursorTarget is Vector2 cursor && float.IsFinite(cursor.X) && float.IsFinite(cursor.Y))
        {
            GetCameraRay(Math.Clamp(cursor.X, 0f, 1f) * 2f - 1f, 1f - Math.Clamp(cursor.Y, 0f, 1f) * 2f,
                out Vector3 cursorOrigin, out Vector3 cursorRay);
            if (MathF.Abs(cursorRay.Z) > 0.001f)
            {
                float distance = (z - cursorOrigin.Z) / cursorRay.Z;
                if (distance > 0f && float.IsFinite(distance))
                {
                    Vector3 target = cursorOrigin + cursorRay * distance;
                    target = new Vector3(Math.Clamp(target.X, -maxX, maxX),
                        Math.Clamp(target.Y, minY, MathF.Max(minY, maxY - 0.15f)), z);
                    Vector3 heading = Koi3DInteractionMotion.CursorReturnHeading(koi.Pos, target, koi.SmoothDir);
                    koi.Vel = heading * 1.75f;
                    ClampPositionToTank(ref koi.Pos, ref koi.Vel, heading,
                        koi.BodyLen * 0.5f * scale, koi.TailLen * scale, 0.38f * scale);
                    // A steeper dive changes body clearance. Keep the target
                    // below that adjusted entry position, including top-edge hovers.
                    GetSafeTankBounds(z, heading, koi.BodyLen * 0.5f * scale, koi.TailLen * scale, 0.38f * scale,
                        out float entryMaxX, out float entryMinY, out float entryMaxY, out _, out _);
                    target = new Vector3(Math.Clamp(target.X, -entryMaxX, entryMaxX),
                        Math.Clamp(target.Y, entryMinY, MathF.Max(entryMinY, entryMaxY - 0.15f)), z);
                    koi.CursorReturnTarget = target;
                    heading = Koi3DInteractionMotion.CursorReturnHeading(koi.Pos, target, heading);
                    koi.Yaw = MathF.Atan2(-heading.Z, heading.X);
                    koi.Pitch = MathF.Asin(Math.Clamp(heading.Y, -0.94f, 0.94f));
                    koi.Dir = koi.SmoothDir = new Vector3(MathF.Cos(koi.Yaw) * MathF.Cos(koi.Pitch),
                        MathF.Sin(koi.Pitch), -MathF.Sin(koi.Yaw) * MathF.Cos(koi.Pitch));
                    koi.Vel = heading * 1.75f;
                    koi.LastYaw = koi.Yaw;
                    koi.YawRate = 0f;
                }
            }
        }
        koi.State = KoiBehavior.Cruise;
        koi.FeedTarget = null;
        koi.FeedCooldown = 2f;
        koi.BreachRecoveryTimer = 1.1f;
        koi.EscapeTimer = koi.EdgePauseTimer = 0f;
        koi.EdgeCooldown = 1.6f;
        koi.SwimEffort = 1.4f;
        koi.WanderTarget = new Vector3(Math.Clamp(worldX + dirX * 1.6f, -maxX * 0.8f, maxX * 0.8f), -0.45f, -0.35f);
        if (koi.CursorReturnTarget is Vector3 cursorWorld) koi.WanderTarget = cursorWorld;
        koi.WanderTimer = 2.6f;
        koi.OrbitTurn = koi.NoProgressTimer = 0f;
        koi.ProgressAnchor = koi.OrbitAnchor = koi.Pos;
        if (ReferenceEquals(curiousKoi, koi)) curiousKoi = null;
        hungryFishAway = false;
        // The entry disturbance belongs to the water surface, not the airborne overlay.
        SpawnRipple(worldX, z, 1.85f, 0.88f);
        pendingRipples.Add(new PendingRipple { X = worldX, Z = z, Delay = 0.14f, MaxScale = 1.35f, Opacity = 0.64f });
        SpawnSplash(worldX, z, 7);
        for (int b = 0; b < 5; b++)
            SpawnBubble(worldX + (RandFloat() - 0.5f) * 0.45f, koi.Pos.Y - RandFloat() * 0.20f,
                z + (RandFloat() - 0.5f) * 0.22f, 0.018f + RandFloat() * 0.012f, 0.45f, 1.2f);
    }

}
