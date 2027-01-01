using System.Numerics;

namespace Ephir.Scenes.Baking;

/// <summary>A flat piece of a surface in a lightmap. Measured in its pixels.</summary>
sealed class LightmapChart
{
    /// <summary>Indices into the triangles of the object.</summary>
    public required int[] Triangles { get; init; }
    /// <summary>Where the corners are in the chart, three for each triangle: pixel centers are at whole numbers and a half.</summary>
    public required Vector2[] Corners { get; init; }
    public required int Width { get; init; }
    public required int Height { get; init; }
    public int Page, X, Y;
}

/// <summary>Cuts surfaces into flat pieces and lays them out on the pages of a lightmap.</summary>
static class LightmapCharts
{
    /// <summary>Empty pixels at each edge of a chart, so that smooth reading at its border finds only its own.</summary>
    const float Margin = 1.5f;

    /// <param name="corners">Three for each triangle, in the world.</param>
    /// <param name="density">Pixels for each unit of length.</param>
    /// <param name="largest">The longest side a chart may have; bigger ones are scaled down.</param>
    public static List<LightmapChart> Cut(Vector3[] corners, float density, int largest)
    {
        int count = corners.Length / 3;
        var normals = new Vector3[count];
        var areas = new float[count];
        for (int t = 0; t < count; t++)
        {
            var n = Vector3.Cross(corners[t * 3 + 1] - corners[t * 3], corners[t * 3 + 2] - corners[t * 3]);
            areas[t] = n.Length();
            normals[t] = areas[t] > 1e-12f ? n / areas[t] : default;
        }
        var neighbors = Neighbors(corners);
        var order = Enumerable.Range(0, count).OrderByDescending(t => areas[t]).ToArray();
        var charts = new List<LightmapChart>();
        var taken = new int[count];
        int round = 0;
        foreach (int seed in order)
            if (taken[seed] == 0) Add(Grow(seed, 0.64f, null), 0.64f);
        return charts;

        // Everything connected to the seed that faces about the same way.
        List<int> Grow(int seed, float cosine, HashSet<int>? among)
        {
            round++;
            var found = new List<int> { seed };
            taken[seed] = round;
            for (int i = 0; i < found.Count; i++)
                for (int e = 0; e < 3; e++)
                {
                    int other = neighbors[found[i] * 3 + e];
                    if (other < 0 || (among is null ? taken[other] != 0 : !among.Contains(other)) || Vector3.Dot(normals[other], normals[seed]) < cosine && areas[other] > 1e-12f) continue;
                    if (among is null) taken[other] = round;
                    else among.Remove(other);
                    found.Add(other);
                }
            return found;
        }

        void Add(List<int> triangles, float cosine)
        {
            var chart = Flatten(corners, normals[triangles[0]], triangles, density, largest);
            if (triangles.Count == 1 || !FoldsOver(chart, corners, density))
            {
                charts.Add(chart);
                return;
            }
            // A winding surface, such as a spiral staircase, lies over itself: cut it into smaller pieces.
            if (cosine < 0.9f)
            {
                var among = triangles.ToHashSet();
                foreach (int seed in triangles)
                    if (among.Remove(seed)) Add(Grow(seed, 0.95f, among), 0.95f);
                return;
            }
            Add(triangles[..(triangles.Count / 2)], 1);
            Add(triangles[(triangles.Count / 2)..], 1);
        }
    }

    /// <summary>For each edge of each triangle the triangle on its other side, or -1.</summary>
    static int[] Neighbors(Vector3[] corners)
    {
        var points = new Dictionary<Vector3, int>();
        var ids = new int[corners.Length];
        for (int i = 0; i < corners.Length; i++)
        {
            // The same corner of two triangles may differ in the last digits.
            var p = corners[i];
            var key = new Vector3(MathF.Round(p.X * 4096), MathF.Round(p.Y * 4096), MathF.Round(p.Z * 4096)) + Vector3.Zero; // no -0
            if (!points.TryGetValue(key, out ids[i])) points[key] = ids[i] = points.Count;
        }
        var result = new int[corners.Length];
        Array.Fill(result, -1);
        var edges = new Dictionary<(int, int), int>();
        for (int t = 0; t < corners.Length / 3; t++)
            for (int e = 0; e < 3; e++)
            {
                int a = ids[t * 3 + e], b = ids[t * 3 + (e + 1) % 3];
                if (a == b) continue;
                if (edges.Remove((b, a), out int other)) (result[t * 3 + e], result[other]) = (other / 3, t);
                else edges.TryAdd((a, b), t * 3 + e);
            }
        return result;
    }

    static LightmapChart Flatten(Vector3[] corners, Vector3 normal, List<int> triangles, float density, int largest)
    {
        if (normal == default) normal = Vector3.UnitY;
        var right = Vector3.Normalize(Vector3.Cross(MathF.Abs(normal.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitZ, normal));
        var up = Vector3.Cross(normal, right);
        var flat = new Vector2[triangles.Count * 3];
        for (int i = 0; i < flat.Length; i++)
        {
            var p = corners[triangles[i / 3] * 3 + i % 3];
            flat[i] = new Vector2(Vector3.Dot(p, right), Vector3.Dot(p, up));
        }
        // Turned so that it fits into the smallest box: along one of its edges.
        float best = float.MaxValue, turn = 0;
        for (int k = 0; k < Math.Min(flat.Length, 48); k++)
        {
            var edge = flat[k - k % 3 + (k + 1) % 3] - flat[k];
            if (edge.LengthSquared() < 1e-12f) continue;
            float angle = -MathF.Atan2(edge.Y, edge.X);
            var (min, max) = Box(flat, angle);
            float area = (max.X - min.X) * (max.Y - min.Y);
            if (area < best * 0.999f) (best, turn) = (area, angle);
        }
        var (lo, hi) = Box(flat, turn);
        var size = (hi - lo) * density;
        float scale = density * MathF.Min(1, (largest - 2 * Margin - 1) / MathF.Max(MathF.Max(size.X, size.Y), 1e-6f));
        var rotate = Matrix3x2.CreateRotation(turn);
        for (int i = 0; i < flat.Length; i++) flat[i] = (Vector2.Transform(flat[i], rotate) - lo) * scale + new Vector2(Margin);
        size = (hi - lo) * scale;
        return new LightmapChart
        {
            Triangles = [.. triangles],
            Corners = flat,
            Width = (int)MathF.Ceiling(size.X + 2 * Margin),
            Height = (int)MathF.Ceiling(size.Y + 2 * Margin),
        };
    }

    static (Vector2 Min, Vector2 Max) Box(Vector2[] points, float angle)
    {
        var rotate = Matrix3x2.CreateRotation(angle);
        Vector2 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var p in points)
        {
            var q = Vector2.Transform(p, rotate);
            (min, max) = (Vector2.Min(min, q), Vector2.Max(max, q));
        }
        return (min, max);
    }

    static bool FoldsOver(LightmapChart chart, Vector3[] corners, float density)
    {
        var seen = new (bool There, Vector3 Point)[chart.Width * chart.Height];
        float far = 3 / density;
        for (int t = 0; t < chart.Triangles.Length; t++)
        {
            Vector2 a = chart.Corners[t * 3], b = chart.Corners[t * 3 + 1], c = chart.Corners[t * 3 + 2];
            foreach (var (x, y) in Pixels(chart, t, 0))
            {
                var at = Shares(new Vector2(x + 0.5f, y + 0.5f), a, b, c);
                if (at.X < 0.001f || at.Y < 0.001f || at.Z < 0.001f) continue;
                int k = chart.Triangles[t] * 3;
                var p = corners[k] * at.X + corners[k + 1] * at.Y + corners[k + 2] * at.Z;
                ref var s = ref seen[y * chart.Width + x];
                if (s.There && Vector3.DistanceSquared(s.Point, p) > far * far) return true;
                s = (true, p);
            }
        }
        return false;
    }

    /// <summary>The pixels of the box around a triangle of a chart, and as many more around it.</summary>
    public static IEnumerable<(int X, int Y)> Pixels(LightmapChart chart, int triangle, int more)
    {
        Vector2 a = chart.Corners[triangle * 3], b = chart.Corners[triangle * 3 + 1], c = chart.Corners[triangle * 3 + 2];
        Vector2 min = Vector2.Min(a, Vector2.Min(b, c)), max = Vector2.Max(a, Vector2.Max(b, c));
        int x0 = Math.Max((int)min.X - more, 0), x1 = Math.Min((int)max.X + more, chart.Width - 1);
        int y0 = Math.Max((int)min.Y - more, 0), y1 = Math.Min((int)max.Y + more, chart.Height - 1);
        for (int y = y0; y <= y1; y++)
        for (int x = x0; x <= x1; x++) yield return (x, y);
    }

    /// <summary>How much of each corner a point has; not inside the triangle when one is below 0.</summary>
    public static Vector3 Shares(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
    {
        Vector2 ab = b - a, ac = c - a, ap = p - a;
        float area = ab.X * ac.Y - ab.Y * ac.X;
        if (MathF.Abs(area) < 1e-12f) return new Vector3(-1);
        float v = (ap.X * ac.Y - ap.Y * ac.X) / area, w = (ab.X * ap.Y - ab.Y * ap.X) / area;
        return new Vector3(1 - v - w, v, w);
    }

    /// <summary>The place in a triangle closest to a point, and its distance.</summary>
    public static (Vector3 Shares, float Distance) Closest(Vector2 p, Vector2 a, Vector2 b, Vector2 c)
    {
        var inside = Shares(p, a, b, c);
        if (inside is { X: >= 0, Y: >= 0, Z: >= 0 }) return (inside, 0);
        var best = (Shares: Vector3.UnitX, Distance: float.MaxValue);
        Edge(a, b, Vector3.UnitX, Vector3.UnitY);
        Edge(b, c, Vector3.UnitY, Vector3.UnitZ);
        Edge(c, a, Vector3.UnitZ, Vector3.UnitX);
        return best;
        void Edge(Vector2 from, Vector2 to, Vector3 one, Vector3 two)
        {
            var d = to - from;
            float t = Math.Clamp(Vector2.Dot(p - from, d) / MathF.Max(d.LengthSquared(), 1e-12f), 0, 1), distance = Vector2.Distance(p, from + d * t);
            if (distance < best.Distance) best = (Vector3.Lerp(one, two, t), distance);
        }
    }

    /// <summary>Places charts on square pages and returns how many there are.</summary>
    public static int Pack(List<LightmapChart> charts, int pageSize)
    {
        // Row by row, the highest first. New rows open on any page with room.
        var rows = new List<(int Page, int Y, int Height, int Used)>();
        var filled = new List<int>();
        foreach (var chart in charts.OrderByDescending(c => c.Height).ThenByDescending(c => c.Width))
        {
            int row = rows.FindIndex(r => r.Used + chart.Width <= pageSize && r.Height >= chart.Height && r.Height <= chart.Height * 1.5f + 2);
            if (row < 0)
            {
                int page = filled.FindIndex(y => y + chart.Height <= pageSize);
                if (page < 0) (page, _) = (filled.Count, Open());
                rows.Add((page, filled[page], chart.Height, 0));
                filled[page] += chart.Height;
                row = rows.Count - 1;
            }
            var r = rows[row];
            (chart.Page, chart.X, chart.Y) = (r.Page, r.Used, r.Y);
            rows[row] = r with { Used = r.Used + chart.Width };
        }
        return filled.Count;
        bool Open()
        {
            filled.Add(0);
            return true;
        }
    }
}
