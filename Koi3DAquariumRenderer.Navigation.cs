using System;
using System.Numerics;

namespace OffWorkWidget.WinUI;

internal sealed unsafe partial class Koi3DAquariumRenderer
{
    void ApplySideGlassSteer(BigKoiState koi, int index, float scale, float dt, ref Vector3 desired, ref Vector3? heading)
    {
        koi.SideAvoidTimer = MathF.Max(0f, koi.SideAvoidTimer - dt);
        if ((index == HungryFishIndex && breachApproachActive) || koi.BreachRecoveryTimer > 0f) return;
        GetSafeTankBounds(koi.Pos.Z, koi.SmoothDir, koi.BodyLen * 0.5f * scale, koi.TailLen * scale,
            0.38f * scale, out float maxX, out _, out _, out _, out _);
        float side = koi.Pos.X >= 0f ? 1f : -1f;
        float clearance = maxX - MathF.Abs(koi.Pos.X);
        // A large fish may back toward glass to align its mouth with a crumb inside
        // the tank. Its nose already points away from glass; do not override that arrival.
        if (koi.State == KoiBehavior.Feed && koi.FeedTarget != null && heading.HasValue
            && heading.Value.X * side < -0.15f && (koi.FeedTarget.Pos.X - koi.Pos.X) * side < 0f) return;
        // Use body clearance, not a fixed camera margin that only reacts after the nose hits glass.
        if (clearance < 0.55f && (desired.X * side > 0.10f || koi.Vel.X * side > 0.15f))
        {
            koi.SideAvoidDirection = -side;
            koi.SideAvoidTimer = MathF.Max(koi.SideAvoidTimer, 0.9f);
            koi.EdgePauseTimer = 0f;
            koi.WanderTarget.X = -side * MathF.Min(maxX * 0.5f, 2f);
            koi.WanderTimer = MathF.Max(koi.WanderTimer, 2f);
        }
        if (koi.SideAvoidTimer <= 0f) return;
        desired.X = koi.SideAvoidDirection * MathF.Max(1.05f, MathF.Abs(desired.X));
        desired.Z += (-0.6f - koi.Pos.Z) * 0.25f;
        heading = SafeNormalize(desired, new Vector3(koi.SideAvoidDirection, 0f, 0f));
    }

    void LeaveSideGlass(BigKoiState koi, Vector3 normal)
    {
        koi.SideAvoidDirection = normal.X;
        koi.SideAvoidTimer = 0.9f;
        koi.EdgePauseTimer = 0f;
        koi.Vel.X = normal.X * MathF.Max(0.9f, MathF.Abs(koi.Vel.X));
        koi.WanderTarget.X = normal.X * MathF.Min(2f, MathF.Abs(koi.Pos.X) * 0.5f);
        koi.WanderTimer = 2f;
    }
}
