#nullable enable
using System;
using System.Diagnostics;
using System.Numerics;
using Windows.Graphics;

namespace OffWorkWidget.WinUI;

internal sealed partial class Koi3DHungryFishWindow
{
    // Breach-jump (3h - 4h) synchronized tank -> air -> tank parabolic arc state
    readonly Koi3DBreachSchedule jumpSchedule = new();
    bool approachRequested;
    double jumpStartSec = -1;
    double jumpDurationSec = 1.08;
    float jumpStartX, jumpSpanX, jumpDirSign;
    float jumpStartY, jumpWaterLineY;
    float jumpPeakHeight;
    double approachRequestedAtSec;
    bool jumpLandedNotified;

    void StepBreachJump(double now, float dt, int variant, float fishGrowthScale, RectInt32 widgetRect, bool lightTheme, IKoi3DInteractionTank? tankRenderer)
    {
        if (tankRenderer == null) { HideOverlay(); return; }
        if (jumpStartSec < 0)
        {
            jumpSchedule.Enter(now);
            if (GetCursorPos(out POINT cursor) && Koi3DBreachSchedule.IsNearTank(cursor.X, cursor.Y,
                widgetRect.X, widgetRect.Y, widgetRect.Width, widgetRect.Height))
            {
                jumpSchedule.PauseNearby(now);
                if (approachRequested)
                {
                    if (formationSlot == 0) { tankRenderer.CancelBreachApproach(); tankRenderer.SetHungryFishAway(false); }
                    approachRequested = false;
                }
                HideOverlay();
                return;
            }
            if (!jumpSchedule.IsDue(now))
            {
                HideOverlay();
                return;
            }
            if (formationSlot > 0)
            {
                float launchNormX = 0.22f + (float)Random.Shared.NextDouble() * 0.56f;
                float launchNormY = 0.17f;
                float waterNormY = 0.11f;
                jumpStartX = widgetRect.X + launchNormX * widgetRect.Width;
                jumpStartY = widgetRect.Y + launchNormY * widgetRect.Height;
                jumpWaterLineY = widgetRect.Y + waterNormY * widgetRect.Height;
                jumpDirSign = launchNormX >= 0.5f ? -1f : 1f;
                jumpSpanX = Koi3DInteractionMotion.ChooseBreachSpan(launchNormX, jumpDirSign, (float)Random.Shared.NextDouble(), 0.16f, 0.84f) * widgetRect.Width;
                jumpDirSign = jumpSpanX >= 0f ? 1f : -1f;
            }
            else if (tankRenderer != null)
            {
                if (!approachRequested)
                {
                    approachRequested = true;
                    approachRequestedAtSec = now;
                    tankRenderer.RequestBreachApproach();
                    HideOverlay();
                    return;
                }
                if (!tankRenderer.TryConsumeBreachLaunch(out float launchNormX, out float launchDirX,
                    out float launchNormY, out float waterNormY))
                {
                    if (now - approachRequestedAtSec > 8)
                    {
                        tankRenderer.CancelBreachApproach();
                        approachRequested = false;
                        jumpSchedule.Retry(now);
                    }
                    HideOverlay();
                    return;
                }
                approachRequested = false;
                jumpStartX = widgetRect.X + launchNormX * widgetRect.Width;
                jumpStartY = widgetRect.Y + launchNormY * widgetRect.Height;
                jumpWaterLineY = widgetRect.Y + waterNormY * widgetRect.Height;
                jumpDirSign = launchDirX >= 0f ? 1f : -1f;
                tankRenderer.GetBreachSurfaceBounds(out float minX, out float maxX);
                jumpSpanX = Koi3DInteractionMotion.ChooseBreachSpan(launchNormX, jumpDirSign, (float)Random.Shared.NextDouble(), minX, maxX) * widgetRect.Width;
                jumpDirSign = jumpSpanX >= 0f ? 1f : -1f;
            }

            jumpStartSec = now;
            jumpPeakHeight = Math.Clamp(MathF.Max(0f, jumpStartY - jumpWaterLineY) + widgetRect.Height * 0.22f, 40f, 96f);
            // A higher arc needs a little more airtime while keeping a continuous rise and fall.
            jumpDurationSec = Math.Clamp((0.64 + Random.Shared.NextDouble() * 0.10) * Math.Sqrt(jumpPeakHeight / 40f), 0.72, 1.0);
            jumpLandedNotified = false;
            curYaw = jumpDirSign >= 0f ? 0f : MathF.PI;
            curPitch = MathF.Asin(0.28f);
            curRoll = jumpDirSign >= 0f ? 0.12f : -0.12f;
            // Surface splashes are rendered by the tank at the true exit point.
            Array.Clear(drops);
        }

        float t = (float)((now - jumpStartSec) / jumpDurationSec);
        if (t >= 1f)
        {
            if (!jumpLandedNotified)
            {
                jumpLandedNotified = true;
                float landNormX = Math.Clamp(((jumpStartX + jumpSpanX) - widgetRect.X) / Math.Max(1f, widgetRect.Width), 0.14f, 0.86f);
                if (formationSlot == 0) tankRenderer?.CompleteBreachLanding(landNormX, jumpDirSign);
            }
            jumpStartSec = -1;
            jumpSchedule.Completed(now, Random.Shared.NextDouble());
            HideOverlay();
            return;
        }

        var arc = Koi3DInteractionMotion.EvaluateBreachArc(t, jumpStartX, jumpStartY, jumpSpanX, jumpPeakHeight);
        float cx = arc.X, cy = arc.Y;

        // Align the nose with the arc's instantaneous velocity: rise, level, then dive.
        float targetPitch = arc.Pitch;
        curPitch += (targetPitch - curPitch) * MathF.Min(1f, dt * 18f);
        curYaw = jumpDirSign >= 0f ? 0f : MathF.PI;
        curRoll = MathF.Sin(t * MathF.PI) * (jumpDirSign >= 0f ? 0.14f : -0.14f);
        curBend = MathF.Sin(t * MathF.PI * 2.2f) * 0.24f;
        wagPhase += dt * (t < 0.18f ? 17f : 8f);

        StepDrops(dt);

        float alpha = t > 0.96f ? (1f - t) / 0.04f : 1f;
        float koiScale = Math.Clamp(Math.Clamp(fishGrowthScale, 0.42f, 1.65f) * (widgetRect.Height / 292.3f), 0.34f, 1.38f);
        PresentFrame(
            (int)MathF.Round(cx - BufW * 0.5f),
            (int)MathF.Round(cy - BufH * 0.5f),
            variant, wagAmp: 0.21f, swimEffort: 1.50f, scale: koiScale, lightTheme, alpha);
    }

}
