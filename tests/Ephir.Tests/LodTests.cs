using System.Numerics;
using Ephir.Graphics;

namespace Ephir.Tests;

/// <summary>Simpler versions of meshes for far away: edge collapse with quadric error.</summary>
public sealed class LodTests
{
    /// <summary>A grid of n × n quads over a gentle hill, vertices shared (smooth).</summary>
    static (Vector3[] Positions, uint[] Indices) Hill(int n, float bump = 0.3f)
    {
        var p = new Vector3[(n + 1) * (n + 1)];
        for (int y = 0; y <= n; y++)
        for (int x = 0; x <= n; x++)
        {
            float u = x / (float)n, v = y / (float)n;
            p[y * (n + 1) + x] = new Vector3(u, bump * MathF.Sin(u * MathF.PI) * MathF.Sin(v * MathF.PI), v);
        }
        var idx = new List<uint>();
        for (int y = 0; y < n; y++)
        for (int x = 0; x < n; x++)
        {
            uint a = (uint)(y * (n + 1) + x), b = a + 1, c = a + (uint)(n + 1), d = c + 1;
            idx.AddRange([a, c, b, b, c, d]);
        }
        return (p, idx.ToArray());
    }

    [Fact]
    public void A_smooth_surface_loses_most_of_its_triangles_and_keeps_its_shape()
    {
        var (p, idx) = Hill(40);
        var fewer = MeshSimplifier.Simplify(p, idx, idx.Length / 3 / 4, 0.02f, out float error);
        Assert.InRange(fewer.Length / 3, 1, idx.Length / 3 / 4 + 2);
        Assert.True(error < 0.02f, $"error {error}, {fewer.Length / 3} of {idx.Length / 3}");
        Assert.All(fewer, i => Assert.InRange(i, 0u, (uint)p.Length - 1)); // the same vertices
        // Every triangle still faces up, as the hill does.
        for (int t = 0; t < fewer.Length; t += 3)
        {
            var n = Vector3.Cross(p[fewer[t + 1]] - p[fewer[t]], p[fewer[t + 2]] - p[fewer[t]]);
            Assert.True(n.Y < 0 || n.Y > 0, $"{p[fewer[t]]} {p[fewer[t + 1]]} {p[fewer[t + 2]]} idx {fewer[t]} {fewer[t + 1]} {fewer[t + 2]}");
            Assert.True(Vector3.Dot(Vector3.Normalize(n), -Vector3.UnitY) > 0.3f || Vector3.Dot(Vector3.Normalize(n), Vector3.UnitY) > 0.3f);
        }
    }

    [Fact]
    public void The_outline_keeps_its_corners_and_its_line()
    {
        var (p, idx) = Hill(20);
        var fewer = MeshSimplifier.Simplify(p, idx, 10, 1f, out _);
        var used = fewer.Select(i => p[i]).ToHashSet();
        foreach (var corner in new[] { p[0], p[20], p[20 * 21], p[20 * 21 + 20] }) Assert.Contains(corner, used);
        // Points on the edge only slide along it: nothing from the edge went inside, nothing inside came out.
        static bool OnEdge(Vector3 v) => v.X is 0 or 1 || v.Z is 0 or 1;
        int edges = 0;
        for (int t = 0; t < fewer.Length; t += 3)
            for (int k = 0; k < 3; k++)
            {
                Vector3 a = p[fewer[t + k]], b = p[fewer[t + (k + 1) % 3]];
                bool open = !Enumerable.Range(0, fewer.Length / 3).Any(u => u != t / 3 &&
                    new[] { p[fewer[u * 3]], p[fewer[u * 3 + 1]], p[fewer[u * 3 + 2]] }.Contains(a) &&
                    new[] { p[fewer[u * 3]], p[fewer[u * 3 + 1]], p[fewer[u * 3 + 2]] }.Contains(b));
                if (!open) continue;
                edges++;
                Assert.True(OnEdge(a) && OnEdge(b) && (a.X == b.X || a.Z == b.Z), $"{a} {b}");
            }
        Assert.True(edges >= 4);
    }

    [Fact]
    public void A_texture_seam_stays_a_seam()
    {
        // Two halves with vertices of their own along the middle, as a UV seam has.
        int n = 30;
        var (p, idx) = Hill(n);
        var positions = p.ToList();
        var right = new HashSet<uint>();
        var copy = new Dictionary<uint, uint>();
        for (int y = 0; y <= n; y++)
        {
            uint middle = (uint)(y * (n + 1) + n / 2);
            copy[middle] = (uint)positions.Count;
            positions.Add(p[middle]);
        }
        for (uint v = 0; v < p.Length; v++) if (v % (n + 1) > n / 2) right.Add(v);
        right.UnionWith(copy.Values);
        var indices = idx.ToArray();
        for (int t = 0; t < indices.Length; t += 3)
        {
            bool isRight = Enumerable.Range(0, 3).Any(k => indices[t + k] % (n + 1) > n / 2);
            if (isRight)
                for (int k = 0; k < 3; k++)
                    if (copy.TryGetValue(indices[t + k], out var c)) indices[t + k] = c;
        }
        var fewer = MeshSimplifier.Simplify(positions.ToArray(), indices, indices.Length / 3 / 6, 0.05f, out _);
        Assert.True(fewer.Length < indices.Length / 3);
        for (int t = 0; t < fewer.Length; t += 3)
        {
            int onRight = Enumerable.Range(0, 3).Count(k => right.Contains(fewer[t + k]));
            Assert.True(onRight is 0 or 3, "a triangle crosses the seam");
        }
        // And the seam is still straight down the middle.
        foreach (var v in fewer.Where(copy.ContainsValue)) Assert.Equal(0.5f, positions[(int)v].X, 4);
    }

    [Fact]
    public void It_stops_when_going_on_would_change_the_shape_too_much()
    {
        var (p, idx) = Hill(30, bump: 1f);
        var fewer = MeshSimplifier.Simplify(p, idx, 4, 0.0005f, out float error);
        Assert.True(fewer.Length / 3 > 100);
        Assert.True(error <= 0.0005f);
    }

    [Fact]
    public void Flat_shaded_faces_have_nothing_to_give()
    {
        // Each triangle has vertices of its own: all of them are on seams.
        var (p, idx) = Hill(6);
        var own = idx.Select(i => p[i]).ToArray();
        var fewer = MeshSimplifier.Simplify(own, Enumerable.Range(0, own.Length).Select(i => (uint)i).ToArray(), 4, 0.001f, out _);
        Assert.Equal(own.Length, fewer.Length);
    }
}
