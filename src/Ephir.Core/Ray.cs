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

    /// <summary>Where the ray hits the plane through <paramref name="point"/> with <paramref name="normal"/>, or null if parallel or behind.</summary>
    public Vector3? IntersectPlane(Vector3 point, Vector3 normal)
    {
        float denom = Vector3.Dot(normal, Direction);
        if (MathF.Abs(denom) < 1e-6f) return null;
        float t = Vector3.Dot(point - Origin, normal) / denom;
        return t >= 0 ? PointAt(t) : null;
    }

    /// <summary>
    /// The point on the infinite line (<paramref name="lineOrigin"/>, <paramref name="lineDirection"/>) closest to this ray,
    /// as a distance along the line (in units of <paramref name="lineDirection"/>). Null when the two are parallel.
    /// Used to drag along an axis with the mouse.
    /// </summary>
    public float? ClosestPointOnLine(Vector3 lineOrigin, Vector3 lineDirection)
    {
        var w0 = Origin - lineOrigin;
        float a = Vector3.Dot(Direction, Direction);
        float b = Vector3.Dot(Direction, lineDirection);
        float c = Vector3.Dot(lineDirection, lineDirection);
        float d = Vector3.Dot(Direction, w0);
        float e = Vector3.Dot(lineDirection, w0);
        float denom = a * c - b * b;
        if (MathF.Abs(denom) < 1e-6f * a * c) return null;
        return (a * e - b * d) / denom;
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
