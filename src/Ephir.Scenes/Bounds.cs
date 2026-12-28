using System.Numerics;

namespace Ephir.Scenes;

/// <summary>An axis-aligned box in world space.</summary>
public readonly record struct Bounds(Vector3 Min, Vector3 Max)
{
    public Vector3 Center => (Min + Max) * 0.5f;
    public Vector3 Size => Max - Min;

    public static Bounds FromCenter(Vector3 center, Vector3 size) => new(center - size * 0.5f, center + size * 0.5f);

    public Bounds Encapsulate(Bounds other) => new(Vector3.Min(Min, other.Min), Vector3.Max(Max, other.Max));

    public float? Intersect(Ray ray) => ray.IntersectBox(Min, Max);
}

/// <summary>Components with a size in the world. Used for editor picking, selection outlines and framing.</summary>
public interface IHasBounds
{
    Bounds? GetBounds();
}
