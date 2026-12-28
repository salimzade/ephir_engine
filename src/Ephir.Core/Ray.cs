using System.Numerics;

namespace Ephir;

/// <summary>A half-line in world space, e.g. from the camera through the mouse cursor.</summary>
public readonly record struct Ray(Vector3 Origin, Vector3 Direction)
{
    public Vector3 PointAt(float distance) => Origin + Direction * distance;

    /// <summary>Where the ray hits the horizontal plane at height <paramref name="y"/>, or null if it never does.</summary>
    public Vector3? IntersectPlaneY(float y = 0f)
    {
        if (MathF.Abs(Direction.Y) < 1e-6f) return null;
        float t = (y - Origin.Y) / Direction.Y;
        return t >= 0 ? PointAt(t) : null;
    }

    /// <summary>Distance along the ray to an axis-aligned box, or null on a miss (slab method).</summary>
    public float? IntersectBox(Vector3 min, Vector3 max)
    {
        var inv = Vector3.One / Direction;
        var t1 = (min - Origin) * inv;
        var t2 = (max - Origin) * inv;
        var tMin = Vector3.Min(t1, t2);
        var tMax = Vector3.Max(t1, t2);
        float near = MathF.Max(MathF.Max(tMin.X, tMin.Y), tMin.Z);
        float far = MathF.Min(MathF.Min(tMax.X, tMax.Y), tMax.Z);
        if (far < 0 || near > far) return null;
        return near >= 0 ? near : far;
    }
}
