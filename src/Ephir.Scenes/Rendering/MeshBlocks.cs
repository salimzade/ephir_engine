using System.Numerics;
using Ephir.Graphics;

namespace Ephir.Scenes.Rendering;

/// <summary>Neighboring triangles of a big mesh: a piece of its indices, and the box around them.</summary>
readonly record struct MeshBlock(uint First, uint Count, Vector3 Center, Vector3 HalfSize);

/// <summary>
/// Puts the triangles of big meshes into an order where neighbors are next to each other, in blocks with a box each. Then a
/// building that is one mesh doesn't have to be drawn whole when only a corner of it is in sight.
/// </summary>
static class MeshBlocks
{
    /// <summary>The most triangles in a block.</summary>
    public const int Triangles = 4096;
    /// <summary>Meshes with fewer triangles stay whole: they cost less than the extra draw calls.</summary>
    public const int Smallest = 4 * Triangles;

    /// <summary>The same triangles in another order, and their blocks; null for a mesh that stays as it is.</summary>
    public static (uint[] Indices, MeshBlock[] Blocks)? Split(MeshPart part)
    {
        int count = part.Indices.Length / 3;
        if (count < Smallest || part.Skin is { Length: > 0 }) return null;
        var vertices = part.Vertices;
        var source = part.Indices;
        var centers = new Vector3[count]; // times 3, which is all the same for sorting
        var order = new int[count];
        for (int i = 0; i < count; i++)
        {
            centers[i] = vertices[source[i * 3]].Position + vertices[source[i * 3 + 1]].Position + vertices[source[i * 3 + 2]].Position;
            order[i] = i;
        }
        var indices = new uint[count * 3];
        var blocks = new List<MeshBlock>();
        var other = new int[count];
        var open = new Stack<(int First, int Count)>();
        open.Push((0, count));
        while (open.TryPop(out var piece))
        {
            var (first, n) = piece;
            if (n <= Triangles)
            {
                blocks.Add(Write(first, n));
                continue;
            }
            Vector3 min = new(float.MaxValue), max = new(float.MinValue);
            foreach (int t in order.AsSpan(first, n)) (min, max) = (Vector3.Min(min, centers[t]), Vector3.Max(max, centers[t]));
            var size = max - min;
            int axis = size.X >= size.Y && size.X >= size.Z ? 0 : size.Y >= size.Z ? 1 : 2;
            float middle = (min[axis] + max[axis]) * 0.5f;
            int low = 0, high = 0; // both halves keep their order: it suits the GPU's vertex cache
            for (int i = first; i < first + n; i++)
            {
                int t = order[i];
                if (centers[t][axis] < middle) order[first + low++] = t;
                else other[high++] = t;
            }
            other.AsSpan(0, high).CopyTo(order.AsSpan(first + low));
            if (low == 0 || high == 0) low = n / 2; // all in one spot
            open.Push((first + low, n - low));
            open.Push((first, low));
        }
        return (indices, [.. blocks]);

        MeshBlock Write(int first, int n)
        {
            Vector3 min = new(float.MaxValue), max = new(float.MinValue);
            for (int i = first; i < first + n; i++)
            for (int k = 0; k < 3; k++)
            {
                uint v = source[order[i] * 3 + k];
                indices[i * 3 + k] = v;
                (min, max) = (Vector3.Min(min, vertices[v].Position), Vector3.Max(max, vertices[v].Position));
            }
            return new MeshBlock((uint)first * 3, (uint)n * 3, (min + max) * 0.5f, (max - min) * 0.5f);
        }
    }

    /// <summary>The pieces of the indices that may be in sight; blocks next to each other are one piece.</summary>
    public static void Visible(ReadOnlySpan<MeshBlock> blocks, in Matrix4x4 world, in Frustum frustum, List<(uint First, uint Count)> pieces)
    {
        pieces.Clear();
        foreach (ref readonly var block in blocks)
        {
            if (!frustum.Intersects(RenderPart.BoxAround(block.Center, block.HalfSize, world))) continue;
            if (pieces.Count > 0 && pieces[^1] is var last && last.First + last.Count == block.First) pieces[^1] = (last.First, last.Count + block.Count);
            else pieces.Add((block.First, block.Count));
        }
    }
}
