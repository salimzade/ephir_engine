using System.Numerics;
using System.Runtime.CompilerServices;
using BepuPhysics.Collidables;
using BepuUtilities.Memory;
using Ephir.Graphics;

namespace Ephir.Physics;

/// <summary>
/// What physics needs to know about a mesh, worked out once and shared by every <see cref="MeshCollider"/> that uses it.
/// All of it is in the mesh's own space, without scale.
/// </summary>
internal sealed class CollisionMesh
{
    /// <summary>Hulls with more corners than this are simplified: collisions get slow, and nobody sees the difference.</summary>
    const int MaxHullPoints = 128;
    /// <summary>Meshes with more edges than this are outlined by their box in the editor.</summary>
    const int MaxOutlineEdges = 6000;

    static readonly ConditionalWeakTable<MeshData, CollisionMesh> Cache = [];

    readonly Lazy<Vector3[]> _hullPoints;
    readonly Lazy<(Vector3 A, Vector3 B)[]> _edges, _hullEdges;

    CollisionMesh(MeshData source)
    {
        var triangles = new List<Vector3>();
        foreach (var part in source.Parts)
            for (int i = 0; i + 2 < part.Indices.Length; i += 3)
            {
                Vector3 a = part.Vertices[part.Indices[i]].Position, b = part.Vertices[part.Indices[i + 1]].Position, c = part.Vertices[part.Indices[i + 2]].Position;
                if (Vector3.Cross(b - a, c - a).LengthSquared() > 0) triangles.AddRange([a, b, c]); // the rest have no surface to touch
            }
        Triangles = triangles.ToArray();
        if (Triangles.Length > 0)
        {
            Min = Triangles.Aggregate(Vector3.Min);
            Max = Triangles.Aggregate(Vector3.Max);
        }
        _hullPoints = new(() => FindHullPoints(Triangles.Distinct().ToArray(), Min, Max));
        _edges = new(FindEdges);
        _hullEdges = new(FindHullEdges);
    }

    /// <summary>The shared collision data of a mesh, or null when it has no triangles.</summary>
    public static CollisionMesh? Of(MeshData mesh) => Cache.GetValue(mesh, m => new CollisionMesh(m)) is { Triangles.Length: > 0 } c ? c : null;

    /// <summary>Three corners per triangle, counter-clockwise when seen from the front.</summary>
    public Vector3[] Triangles { get; }
    public Vector3 Min { get; }
    public Vector3 Max { get; }

    /// <summary>Points whose convex hull wraps the mesh; never flat, so the hull always has a volume.</summary>
    public Vector3[] HullPoints => _hullPoints.Value;

    /// <summary>The edges to draw for the mesh's surface, or for its hull.</summary>
    public (Vector3 A, Vector3 B)[] Edges(bool hull) => hull ? _hullEdges.Value : _edges.Value;

    static Vector3[] FindHullPoints(Vector3[] points, Vector3 min, Vector3 max)
    {
        if (points.Length > MaxHullPoints) points = Outermost(points);

        // A flat mesh (a plane, a sign) has no volume to give a body: make it a thin slab.
        float size = (max - min).Length();
        float thickness = size * 0.005f;
        var origin = points[0];
        var along = points.MaxBy(p => Vector3.DistanceSquared(p, origin)) - origin;
        var normal = points.Select(p => Vector3.Cross(along, p - origin)).MaxBy(n => n.LengthSquared());
        normal = Vector3.Normalize(normal); // triangles have an area, so some point is off the line
        if (points.Any(p => MathF.Abs(Vector3.Dot(p - origin, normal)) > size * 1e-3f)) return points;
        return points.SelectMany(p => new[] { p + normal * thickness, p - normal * thickness }).ToArray();
    }

    /// <summary>The points furthest out in evenly spread directions, and along each axis so that the size stays exact.</summary>
    static Vector3[] Outermost(Vector3[] points)
    {
        var directions = new List<Vector3> { Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ };
        int spread = MaxHullPoints - directions.Count;
        for (int i = 0; i < spread; i++)
        {
            float y = 1 - 2 * (i + 0.5f) / spread, r = MathF.Sqrt(1 - y * y);
            var (sin, cos) = MathF.SinCos(i * 2.39996323f); // the golden angle
            directions.Add(new Vector3(cos * r, y, sin * r));
        }
        return directions.Select(d => points.MaxBy(p => Vector3.Dot(p, d))).Distinct().ToArray();
    }

    /// <summary>Edges where the surface ends or bends; the diagonals inside flat faces are left out.</summary>
    (Vector3, Vector3)[] FindEdges()
    {
        var edges = new Dictionary<(Vector3, Vector3), (Vector3 Normal, bool Draw)>();
        for (int i = 0; i < Triangles.Length; i += 3)
        {
            var normal = Vector3.Normalize(Vector3.Cross(Triangles[i + 1] - Triangles[i], Triangles[i + 2] - Triangles[i]));
            for (int k = 0; k < 3; k++)
            {
                Vector3 a = Triangles[i + k], b = Triangles[i + (k + 1) % 3];
                var key = (a.X, a.Y, a.Z).CompareTo((b.X, b.Y, b.Z)) < 0 ? (a, b) : (b, a);
                // Seen once: an open border, drawn. Seen again: drawn only when the two faces form an angle.
                edges[key] = edges.TryGetValue(key, out var seen) ? (seen.Normal, Vector3.Dot(seen.Normal, normal) < 0.9999f) : (normal, true);
            }
        }
        var result = edges.Where(e => e.Value.Draw).Select(e => e.Key).ToArray();
        return result.Length <= MaxOutlineEdges ? result : BoxEdges(Min, Max);
    }

    (Vector3, Vector3)[] FindHullEdges()
    {
        var pool = new BufferPool();
        try
        {
            var hull = new ConvexHull(HullPoints.ToArray(), pool, out var center);
            var edges = new HashSet<(Vector3, Vector3)>();
            for (int f = 0; f < hull.FaceToVertexIndicesStart.Length; f++)
            {
                hull.GetVertexIndicesForFace(f, out var face);
                for (int i = 0; i < face.Length; i++)
                {
                    hull.GetPoint(face[i], out var a);
                    hull.GetPoint(face[(i + 1) % face.Length], out var b);
                    edges.Add((a.X, a.Y, a.Z).CompareTo((b.X, b.Y, b.Z)) < 0 ? (a + center, b + center) : (b + center, a + center));
                }
            }
            return edges.ToArray();
        }
        finally { pool.Clear(); }
    }

    static (Vector3, Vector3)[] BoxEdges(Vector3 min, Vector3 max)
    {
        var edges = new List<(Vector3, Vector3)>();
        Vector3 Corner(int i) => new((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z);
        for (int i = 0; i < 8; i++)
            for (int bit = 1; bit <= 4; bit <<= 1)
                if ((i & bit) == 0) edges.Add((Corner(i), Corner(i | bit)));
        return edges.ToArray();
    }
}
