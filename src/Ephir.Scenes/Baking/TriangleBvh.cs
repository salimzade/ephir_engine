using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Ephir.Scenes.Baking;

/// <summary>Where a ray meets a triangle.</summary>
/// <param name="Triangle">As it was given to <see cref="TriangleBvh"/>.</param>
/// <param name="U">Share of the second corner; <paramref name="V"/> of the third.</param>
readonly record struct RayHit(int Triangle, float Distance, float U, float V);

/// <summary>Finds what a ray meets among many triangles: boxes in boxes, split where the surface area says it pays off.</summary>
sealed class TriangleBvh
{
    /// <summary>One box. <see cref="Count"/> 0: its two halves are at <see cref="First"/> and the next one; else its triangles.</summary>
    [StructLayout(LayoutKind.Sequential)]
    struct Node
    {
        public Vector3 Min;
        public int First;
        public Vector3 Max;
        public int Count;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Triangle
    {
        public Vector3 A;
        public int Id;
        public Vector3 Ab;
        /// <summary>May have holes: <see cref="_solid"/> decides.</summary>
        public int Holes;
        public Vector3 Ac;
    }

    const int Bins = 16, LeafSize = 4, Parallel = 1 << 15;

    readonly Node[] _nodes;
    readonly Triangle[] _triangles;
    readonly Func<int, float, float, bool>? _solid;
    int _used = 1;

    /// <param name="corners">Three for each triangle.</param>
    /// <param name="holes">Which triangles may have holes, or null when none has.</param>
    /// <param name="solid">Whether a triangle with holes is there at a place in it (U, V).</param>
    public TriangleBvh(Vector3[] corners, bool[]? holes = null, Func<int, float, float, bool>? solid = null)
    {
        int count = corners.Length / 3;
        _solid = solid;
        _nodes = new Node[Math.Max(count * 2, 1)];
        var min = new Vector3[count];
        var max = new Vector3[count];
        var order = new int[count];
        System.Threading.Tasks.Parallel.For(0, count, i =>
        {
            Vector3 a = corners[i * 3], b = corners[i * 3 + 1], c = corners[i * 3 + 2];
            (min[i], max[i], order[i]) = (Vector3.Min(a, Vector3.Min(b, c)), Vector3.Max(a, Vector3.Max(b, c)), i);
        });
        Split(0, 0, count, order, min, max);
        _triangles = new Triangle[count];
        System.Threading.Tasks.Parallel.For(0, count, i =>
        {
            int t = order[i];
            _triangles[i] = new Triangle { A = corners[t * 3], Ab = corners[t * 3 + 1] - corners[t * 3], Ac = corners[t * 3 + 2] - corners[t * 3], Id = t, Holes = holes?[t] == true ? 1 : 0 };
        });
    }

    struct Bin
    {
        public Vector3 Min, Max;
        public int Count;
    }

    static float Area(Vector3 min, Vector3 max)
    {
        var d = Vector3.Max(max - min, Vector3.Zero);
        return d.X * d.Y + d.Y * d.Z + d.Z * d.X;
    }

    void Split(int node, int first, int count, int[] order, Vector3[] min, Vector3[] max)
    {
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue), from = lo, to = hi;
        for (int i = first; i < first + count; i++)
        {
            int t = order[i];
            (lo, hi) = (Vector3.Min(lo, min[t]), Vector3.Max(hi, max[t]));
            var middle = (min[t] + max[t]) * 0.5f;
            (from, to) = (Vector3.Min(from, middle), Vector3.Max(to, middle));
        }
        _nodes[node] = new Node { Min = lo, Max = hi, First = first, Count = count };
        var extent = to - from;
        int axis = extent.X >= extent.Y && extent.X >= extent.Z ? 0 : extent.Y >= extent.Z ? 1 : 2;
        if (count <= LeafSize || !(extent[axis] > 0)) 
        {
            if (count <= 64) return;
        }

        int half = Partition(first, count, order, min, max, axis, from[axis], extent[axis]);
        int children = Interlocked.Add(ref _used, 2) - 2;
        _nodes[node].First = children;
        _nodes[node].Count = 0;
        if (count > Parallel)
            System.Threading.Tasks.Parallel.Invoke(() => Split(children, first, half, order, min, max), () => Split(children + 1, first + half, count - half, order, min, max));
        else
        {
            Split(children, first, half, order, min, max);
            Split(children + 1, first + half, count - half, order, min, max);
        }
    }

    /// <summary>Puts the triangles of the left half first and returns how many there are.</summary>
    static int Partition(int first, int count, int[] order, Vector3[] min, Vector3[] max, int axis, float from, float extent)
    {
        if (!(extent > 0)) return count / 2;
        Span<Bin> bins = stackalloc Bin[Bins];
        foreach (ref var b in bins) b = new Bin { Min = new(float.MaxValue), Max = new(float.MinValue) };
        float scale = Bins * 0.9999f / extent;
        for (int i = first; i < first + count; i++)
        {
            int t = order[i];
            ref var b = ref bins[(int)(((min[t][axis] + max[t][axis]) * 0.5f - from) * scale)];
            (b.Min, b.Max, b.Count) = (Vector3.Min(b.Min, min[t]), Vector3.Max(b.Max, max[t]), b.Count + 1);
        }
        Span<float> right = stackalloc float[Bins];
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        int n = 0;
        for (int b = Bins - 1; b > 0; b--)
        {
            (lo, hi, n) = (Vector3.Min(lo, bins[b].Min), Vector3.Max(hi, bins[b].Max), n + bins[b].Count);
            right[b] = Area(lo, hi) * n;
        }
        (lo, hi, n) = (new(float.MaxValue), new(float.MinValue), 0);
        float best = float.MaxValue;
        int cut = Bins / 2;
        for (int b = 1; b < Bins; b++)
        {
            (lo, hi, n) = (Vector3.Min(lo, bins[b - 1].Min), Vector3.Max(hi, bins[b - 1].Max), n + bins[b - 1].Count);
            if (n == 0 || n == count) continue;
            float cost = Area(lo, hi) * n + right[b];
            if (cost < best) (best, cut) = (cost, b);
        }
        int left = first, end = first + count;
        while (left < end)
        {
            int t = order[left];
            if ((int)(((min[t][axis] + max[t][axis]) * 0.5f - from) * scale) < cut) left++;
            else (order[left], order[end - 1], end) = (order[end - 1], t, end - 1);
        }
        return left == first || left == first + count ? count / 2 : left - first;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    static float Enter(in Node node, Vector3 origin, Vector3 inverse, float reach)
    {
        Vector3 a = (node.Min - origin) * inverse, b = (node.Max - origin) * inverse;
        Vector3 near = Vector3.MinNative(a, b), far = Vector3.MaxNative(a, b);
        float enter = float.MaxNative(float.MaxNative(near.X, near.Y), float.MaxNative(near.Z, 0)), leave = float.MinNative(float.MinNative(far.X, far.Y), float.MinNative(far.Z, reach));
        return enter <= leave ? enter : float.MaxValue;
    }

    /// <summary>The nearest triangle in the way, from either side.</summary>
    /// <param name="any">Any one will do, not the nearest: faster.</param>
    [SkipLocalsInit]
    public unsafe bool Trace(Vector3 origin, Vector3 direction, float reach, out RayHit hit, bool any = false)
    {
        hit = new RayHit(-1, reach, 0, 0);
        if (_triangles.Length == 0) return false;
        static float Invert(float d) => 1f / (MathF.Abs(d) > 1e-12f ? d : MathF.CopySign(1e-12f, d));
        var inverse = new Vector3(Invert(direction.X), Invert(direction.Y), Invert(direction.Z));
        const int room = 96;
        var stack = stackalloc (int Node, float Distance)[room];
        int top = 0;
        ref var nodes = ref MemoryMarshal.GetArrayDataReference(_nodes);
        ref var triangles = ref MemoryMarshal.GetArrayDataReference(_triangles);
        int current = 0;
        if (Enter(nodes, origin, inverse, reach) == float.MaxValue) return false;
        while (true)
        {
            ref var node = ref Unsafe.Add(ref nodes, current);
            if (node.Count > 0)
            {
                for (int i = node.First; i < node.First + node.Count; i++)
                {
                    ref var t = ref Unsafe.Add(ref triangles, i);
                    var p = Vector3.Cross(direction, t.Ac);
                    float det = Vector3.Dot(t.Ab, p);
                    if (MathF.Abs(det) < 1e-20f) continue;
                    float f = 1 / det;
                    var s = origin - t.A;
                    float u = f * Vector3.Dot(s, p);
                    if (u < 0 || u > 1) continue;
                    var q = Vector3.Cross(s, t.Ab);
                    float v = f * Vector3.Dot(direction, q);
                    if (v < 0 || u + v > 1) continue;
                    float d = f * Vector3.Dot(t.Ac, q);
                    if (d <= 0 || d >= hit.Distance) continue;
                    if (t.Holes != 0 && _solid is not null && !_solid(t.Id, u, v)) continue;
                    hit = new RayHit(t.Id, d, u, v);
                    if (any) return true;
                }
            }
            else
            {
                float a = Enter(Unsafe.Add(ref nodes, node.First), origin, inverse, hit.Distance);
                float b = Enter(Unsafe.Add(ref nodes, node.First + 1), origin, inverse, hit.Distance);
                int near = node.First, far = near + 1;
                if (b < a) (near, far, a, b) = (far, near, b, a);
                if (a < float.MaxValue)
                {
                    if (b < float.MaxValue && top < room) stack[top++] = (far, b);
                    current = near;
                    continue;
                }
            }
            // Those behind what was found since don't matter any more.
            while (top > 0 && stack[top - 1].Distance >= hit.Distance) top--;
            if (top == 0) break;
            current = stack[--top].Node;
        }
        return hit.Triangle >= 0;
    }
}
