using System.Numerics;

namespace Ephir.Scenes.Rendering;

/// <summary>The space that a view-projection matrix shows, to skip what is outside of it.</summary>
public readonly struct Frustum
{
    readonly Plane _left, _right, _bottom, _top, _near, _far;

    public Frustum(in Matrix4x4 m)
    {
        static Plane Make(float x, float y, float z, float w) => Plane.Normalize(new Plane(x, y, z, w));
        _left = Make(m.M14 + m.M11, m.M24 + m.M21, m.M34 + m.M31, m.M44 + m.M41);
        _right = Make(m.M14 - m.M11, m.M24 - m.M21, m.M34 - m.M31, m.M44 - m.M41);
        _bottom = Make(m.M14 + m.M12, m.M24 + m.M22, m.M34 + m.M32, m.M44 + m.M42);
        _top = Make(m.M14 - m.M12, m.M24 - m.M22, m.M34 - m.M32, m.M44 - m.M42);
        _near = Make(m.M13, m.M23, m.M33, m.M43); // depth goes from 0 to 1
        _far = Make(m.M14 - m.M13, m.M24 - m.M23, m.M34 - m.M33, m.M44 - m.M43);
    }

    /// <summary>False only when the box is surely outside.</summary>
    public bool Intersects(in Bounds box)
    {
        Vector3 center = box.Center, half = box.Size * 0.5f;
        bool Inside(in Plane p) => Plane.DotCoordinate(p, center) >= -Vector3.Dot(Vector3.Abs(p.Normal), half);
        return Inside(_left) && Inside(_right) && Inside(_bottom) && Inside(_top) && Inside(_near) && Inside(_far);
    }

    /// <summary>False only when the sphere is surely outside.</summary>
    public bool Intersects(Vector3 center, float radius)
    {
        bool Inside(in Plane p) => Plane.DotCoordinate(p, center) >= -radius;
        return Inside(_left) && Inside(_right) && Inside(_bottom) && Inside(_top) && Inside(_near) && Inside(_far);
    }
}
