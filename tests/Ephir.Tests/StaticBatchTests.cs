using System.Numerics;
using Ephir.Graphics;
using Ephir.Scenes.Rendering;

namespace Ephir.Tests;

/// <summary>Merging static meshes into one in world space.</summary>
public sealed class StaticBatchTests
{
    static MeshPart Triangle() => MeshPart.Create(
        [new(new Vector3(0, 0, 0), Vector3.UnitZ, Vector2.Zero), new(new Vector3(1, 0, 0), Vector3.UnitZ, Vector2.UnitX), new(new Vector3(0, 1, 0), Vector3.UnitZ, Vector2.UnitY)],
        [0, 1, 2]);

    static Vector3 FaceNormal(MeshPart m, int t)
    {
        var (a, b, c) = (m.Vertices[m.Indices[t * 3]].Position, m.Vertices[m.Indices[t * 3 + 1]].Position, m.Vertices[m.Indices[t * 3 + 2]].Position);
        return Vector3.Normalize(Vector3.Cross(b - a, c - a));
    }

    [Fact]
    public void Parts_are_moved_into_world_space_and_indexed_after_each_other()
    {
        var merged = StaticBatches.Merge([
            (Triangle(), Matrix4x4.CreateTranslation(10, 0, 0)),
            (Triangle(), Matrix4x4.CreateRotationY(MathF.PI / 2) * Matrix4x4.CreateTranslation(0, 0, 5)),
        ]);
        Assert.Equal(6, merged.Vertices.Length);
        Assert.Equal([0u, 1, 2, 3, 4, 5], merged.Indices);
        Assert.Equal(new Vector3(11, 0, 0), merged.Vertices[1].Position);
        Assert.Equal(new Vector3(0, 0, 4), merged.Vertices[4].Position with { X = MathF.Round(merged.Vertices[4].Position.X, 4) }, new Vector3Comparer());
        Assert.Equal(1f, merged.Vertices[3].Normal.X, 4); // the normal turns with it
        Assert.Equal(new Vector3(11, 1, 5), merged.Max);
    }

    [Fact]
    public void A_mirrored_part_keeps_its_faces_turned_the_way_they_look()
    {
        var mirror = Matrix4x4.CreateScale(-2, 1, 1);
        var merged = StaticBatches.Merge([(Triangle(), mirror)]);
        var normal = Vector3.Normalize(Vector3.TransformNormal(Vector3.UnitZ, Matrix4x4.Transpose(Inverse(mirror))));
        Assert.True(Vector3.Dot(FaceNormal(merged, 0), normal) > 0.99f);
        Assert.True(Vector3.Dot(merged.Vertices[0].Normal, normal) > 0.99f);
        Assert.Equal(1f, merged.Vertices[0].Normal.Length(), 4);
    }

    static Matrix4x4 Inverse(Matrix4x4 m) => Matrix4x4.Invert(m, out var i) ? i : m;

    sealed class Vector3Comparer : IEqualityComparer<Vector3>
    {
        public bool Equals(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 1e-4f;
        public int GetHashCode(Vector3 v) => 0;
    }
}
