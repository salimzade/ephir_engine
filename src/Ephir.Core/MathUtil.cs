using System.Numerics;

namespace Ephir;

/// <summary>Small math helpers that System.Numerics doesn't have.</summary>
public static class MathUtil
{
    public const float Deg2Rad = MathF.PI / 180f;
    public const float Rad2Deg = 180f / MathF.PI;

    /// <summary>Signed angle in radians from <paramref name="from"/> to <paramref name="to"/>, measured around <paramref name="axis"/> (right-handed).</summary>
    public static float SignedAngle(Vector3 from, Vector3 to, Vector3 axis) =>
        MathF.Atan2(Vector3.Dot(Vector3.Cross(from, to), axis), Vector3.Dot(from, to));

    /// <summary>Rounds <paramref name="value"/> to the nearest multiple of <paramref name="step"/> (no-op when step ≤ 0).</summary>
    public static float Snap(float value, float step) => step > 0 ? MathF.Round(value / step) * step : value;

    public static Vector3 Snap(Vector3 value, float step) => new(Snap(value.X, step), Snap(value.Y, step), Snap(value.Z, step));

    /// <summary>Distance from point <paramref name="p"/> to the segment a–b (2D).</summary>
    public static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
    {
        var ab = b - a;
        float len2 = ab.LengthSquared();
        float t = len2 < 1e-12f ? 0 : Math.Clamp(Vector2.Dot(p - a, ab) / len2, 0f, 1f);
        return Vector2.Distance(p, a + ab * t);
    }
}
