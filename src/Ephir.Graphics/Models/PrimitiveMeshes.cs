using System.Numerics;

namespace Ephir.Graphics;

/// <summary>Built-in shapes for blocking out levels: one unit across, centered on the origin (the plane lies on XZ).</summary>
public static class PrimitiveMeshes
{
    public static readonly string[] Names = ["Cube", "Sphere", "Cylinder", "Plane"];

    /// <summary>The shape with this name, or null.</summary>
    public static MeshData? Get(string? name) => name switch
    {
        "Cube" => Cube(),
        "Sphere" => Sphere(),
        "Cylinder" => Cylinder(),
        "Plane" => Plane(),
        _ => null,
    };

    static MeshData Wrap(string name, List<MeshVertex> v, List<uint> i) =>
        new() { Name = name, Parts = [MeshPart.Create(v.ToArray(), i.ToArray())] };

    /// <summary>Adds a quad from four corners in counter-clockwise order seen from the front.</summary>
    static void Quad(List<MeshVertex> v, List<uint> idx, Vector3 a, Vector3 b, Vector3 c, Vector3 d, Vector3 n)
    {
        uint s = (uint)v.Count;
        v.Add(new MeshVertex(a, n, new Vector2(0, 1)));
        v.Add(new MeshVertex(b, n, new Vector2(1, 1)));
        v.Add(new MeshVertex(c, n, new Vector2(1, 0)));
        v.Add(new MeshVertex(d, n, new Vector2(0, 0)));
        idx.AddRange([s, s + 1, s + 2, s, s + 2, s + 3]);
    }

    public static MeshData Cube()
    {
        var v = new List<MeshVertex>();
        var i = new List<uint>();
        const float h = 0.5f;
        foreach (var n in (Vector3[])[Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ])
        {
            // Two axes along the face, so that (u × w) points out of it.
            var u = MathF.Abs(n.Y) > 0.5f ? new Vector3(n.Y, 0, 0) : Vector3.Cross(Vector3.UnitY, n);
            var w = Vector3.Cross(n, u);
            var c = n * h;
            Quad(v, i, c - u * h - w * h, c + u * h - w * h, c + u * h + w * h, c - u * h + w * h, n);
        }
        return Wrap("Cube", v, i);
    }

    public static MeshData Plane()
    {
        var v = new List<MeshVertex>();
        var i = new List<uint>();
        Quad(v, i, new(-0.5f, 0, 0.5f), new(0.5f, 0, 0.5f), new(0.5f, 0, -0.5f), new(-0.5f, 0, -0.5f), Vector3.UnitY);
        return Wrap("Plane", v, i);
    }

    public static MeshData Sphere(int segments = 32, int rings = 16)
    {
        var v = new List<MeshVertex>();
        var i = new List<uint>();
        for (int r = 0; r <= rings; r++)
        {
            float phi = MathF.PI * r / rings;
            for (int s = 0; s <= segments; s++)
            {
                float theta = 2 * MathF.PI * s / segments;
                var n = new Vector3(MathF.Sin(phi) * MathF.Sin(theta), MathF.Cos(phi), MathF.Sin(phi) * MathF.Cos(theta));
                v.Add(new MeshVertex(n * 0.5f, n, new Vector2((float)s / segments, (float)r / rings)));
            }
        }
        uint row = (uint)segments + 1;
        for (uint r = 0; r < rings; r++)
        for (uint s = 0; s < segments; s++)
        {
            uint a = r * row + s, b = a + row;
            i.AddRange([a, b, b + 1, a, b + 1, a + 1]);
        }
        return Wrap("Sphere", v, i);
    }

    public static MeshData Cylinder(int segments = 32)
    {
        var v = new List<MeshVertex>();
        var i = new List<uint>();
        const float h = 0.5f;
        for (int s = 0; s <= segments; s++)
        {
            float theta = 2 * MathF.PI * s / segments;
            var n = new Vector3(MathF.Sin(theta), 0, MathF.Cos(theta));
            float u = (float)s / segments;
            v.Add(new MeshVertex(n * 0.5f + new Vector3(0, -h, 0), n, new Vector2(u, 1)));
            v.Add(new MeshVertex(n * 0.5f + new Vector3(0, h, 0), n, new Vector2(u, 0)));
        }
        for (uint s = 0; s < segments; s++)
        {
            uint a = s * 2;
            i.AddRange([a, a + 2, a + 3, a, a + 3, a + 1]);
        }
        foreach (float y in (float[])[h, -h])
        {
            var n = new Vector3(0, MathF.Sign(y), 0);
            uint center = (uint)v.Count;
            v.Add(new MeshVertex(new Vector3(0, y, 0), n, new Vector2(0.5f, 0.5f)));
            for (int s = 0; s <= segments; s++)
            {
                float theta = 2 * MathF.PI * s / segments;
                var p = new Vector3(MathF.Sin(theta) * 0.5f, y, MathF.Cos(theta) * 0.5f);
                v.Add(new MeshVertex(p, n, new Vector2(0.5f + p.X, 0.5f - p.Z)));
            }
            for (uint s = 0; s < segments; s++)
            {
                uint a = center + 1 + s;
                if (y > 0) i.AddRange([center, a, a + 1]);
                else i.AddRange([center, a + 1, a]);
            }
        }
        return Wrap("Cylinder", v, i);
    }
}
