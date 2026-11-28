#nullable enable
using System;
using System.Numerics;

namespace OffWorkWidget.WinUI;

// Pure motion strategies: independent of Win32, application state and tank rendering.
internal static class Koi3DInteractionMotion
{
    internal static Vector3 CursorReturnHeading(Vector3 position, Vector3 target, Vector3 fallback)
    {
        Vector3 delta = target - position;
        if (float.IsFinite(delta.X) && float.IsFinite(delta.Y) && float.IsFinite(delta.Z) && delta.LengthSquared() > 0.0001f)
            return Vector3.Normalize(delta);
        return fallback.LengthSquared() > 0.0001f ? Vector3.Normalize(fallback) : -Vector3.UnitY;
    }

    internal static bool IsInsideTank(float x, float y, float left, float top, float width, float height)
        => x >= left && x < left + width && y >= top && y < top + height;
    internal static (float X, float Y, float Pitch) EvaluateBreachArc(float progress, float startX, float startY, float spanX, float peakHeight)
    {
        float t = Math.Clamp(progress, 0f, 1f);
        return (startX + spanX * t, startY - 4f * t * (1f - t) * peakHeight,
            Math.Clamp(MathF.Atan2(4f * peakHeight * (1f - 2f * t), MathF.Max(1f, MathF.Abs(spanX))), -0.70f, 0.70f));
    }

    internal static float ChooseBreachSpan(float start, float facing, float sample, float minX, float maxX)
    {
        float direction = facing >= 0f ? 1f : -1f;
        float available = direction > 0f ? maxX - start : start - minX;
        if (available < 0.12f) { direction = -direction; available = direction > 0f ? maxX - start : start - minX; }
        float distance = MathF.Min(available, MathF.Max(0.10f, available * (0.25f + 0.75f * Math.Clamp(sample, 0f, 1f))));
        return direction * MathF.Max(0f, distance);
    }

    internal static (Vector2 Position, Vector2 Velocity) EvaluateReturnPath(float progress, Vector2 start, Vector2 initialVelocity, Vector2 end, float duration)
    {
        float t = Math.Clamp(progress, 0f, 1f), t2 = t * t, t3 = t2 * t;
        float seconds = MathF.Max(0.1f, duration);
        Vector2 entryVelocity = new(MathF.Sign(end.X - start.X) * 45f, 100f);
        Vector2 position = (2 * t3 - 3 * t2 + 1) * start + (t3 - 2 * t2 + t) * seconds * initialVelocity
            + (-2 * t3 + 3 * t2) * end + (t3 - t2) * seconds * entryVelocity;
        Vector2 velocity = ((6 * t2 - 6 * t) * start + (3 * t2 - 4 * t + 1) * seconds * initialVelocity
            + (-6 * t2 + 6 * t) * end + (3 * t2 - 2 * t) * seconds * entryVelocity) / seconds;
        return (position, velocity);
    }

}
