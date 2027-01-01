using System.Numerics;

namespace Ephir.Graphics;

/// <summary>
/// Makes a mesh with fewer triangles out of the same vertices (edge collapse with quadric error): each step moves one
/// point onto a neighbour where it changes the shape least. Only the indices change, so simpler versions (levels of
/// detail) can share one vertex buffer.
/// </summary>
/// <remarks>
/// Vertices in one place (a seam in the texture or in the normals) move together, and only along their seam, so a
/// texture stays on its side of it. Points on an open edge slide only along that edge, and the edge keeps its line.
/// Corners where seams or edges meet stay put. Smooth, dense meshes (scans, sculpts) simplify well; flat-shaded ones,
/// where every face has vertices of its own, hardly at all, and don't need to.
/// </remarks>
public static class MeshSimplifier
{
    /// <summary>
    /// Indices for about <paramref name="targetTriangles"/> triangles, or fewer steps when going on would move the surface
    /// more than <paramref name="maxError"/> (a distance, on average over the planes around a point).
    /// </summary>
    /// <param name="error">How far the surface moved at most, in the same units.</param>
    public static uint[] Simplify(ReadOnlySpan<Vector3> positions, ReadOnlySpan<uint> indices, int targetTriangles, float maxError, out float error)
    {
        var state = new State(positions, indices);
        error = MathF.Sqrt((float)state.Run(Math.Max(targetTriangles, 1), (double)maxError * maxError));
        return state.Result();
    }

    /// <summary>What a point (the vertices in one place) may do.</summary>
    enum Kind : byte
    {
        /// <summary>Moves onto any neighbour.</summary>
        Free,
        /// <summary>On a seam: moves only along it.</summary>
        Seam,
        /// <summary>On an open edge: moves only along it.</summary>
        Border,
        /// <summary>Where seams or edges meet, or the surface is odd: stays.</summary>
        Fixed,
    }

    /// <summary>
    /// Works on points: all vertices in one place, which move together. A triangle is alive while its three vertices are
    /// in three different points.
    /// </summary>
    sealed class State
    {
        readonly int[] _tri;          // three vertex indices per triangle, updated as points collapse
        readonly bool[] _alive;
        int _aliveCount;

        readonly int[] _pointOf;      // the point of each vertex
        readonly Vector3[] _at;       // each point's place
        readonly int[][] _members;    // each point's vertices
        readonly Kind[] _kind;
        readonly (int A, int B)[] _line; // for seam and border points: the two neighbours along the seam or edge
        readonly bool[] _removed;
        readonly double[] _q;         // a quadric per point: 10 numbers and the weight
        readonly List<int>[] _faces;  // the alive triangles around each point
        readonly int[] _version;
        readonly PriorityQueue<(int P, int Q, int Version), double> _queue = new();
        const int Q = 11;

        public State(ReadOnlySpan<Vector3> positions, ReadOnlySpan<uint> indices)
        {
            int n = positions.Length, t = indices.Length / 3;
            _tri = new int[t * 3];
            _alive = new bool[t];
            for (int i = 0; i < t * 3; i++) _tri[i] = (int)Math.Min(indices[i], (uint)Math.Max(n - 1, 0));

            // Points: vertices in one place.
            var byPlace = new Dictionary<Vector3, int>(n);
            _pointOf = new int[n];
            var places = new List<Vector3>(n);
            var counts = new List<int>(n);
            for (int v = 0; v < n; v++)
            {
                if (!byPlace.TryGetValue(positions[v], out int p))
                {
                    byPlace[positions[v]] = p = places.Count;
                    places.Add(positions[v]);
                    counts.Add(0);
                }
                _pointOf[v] = p;
                counts[p]++;
            }
            int points = places.Count;
            _at = places.ToArray();
            _members = new int[points][];
            for (int p = 0; p < points; p++) _members[p] = new int[counts[p]];
            var fill = new int[points];
            for (int v = 0; v < n; v++) _members[_pointOf[v]][fill[_pointOf[v]]++] = v;
            _kind = new Kind[points];
            _line = new (int, int)[points];
            _removed = new bool[points];
            _q = new double[points * Q];
            _version = new int[points];
            _faces = new List<int>[points];
            for (int p = 0; p < points; p++) _faces[p] = [];

            // Edges between points: how many triangles have each, and whether they use the same two vertices (a seam if not).
            var edges = new Dictionary<(int, int), (int Count, int Va, int Vb, bool Seam, int Face)>(t * 3);
            for (int f = 0; f < t; f++)
            {
                int a = _tri[f * 3], b = _tri[f * 3 + 1], c = _tri[f * 3 + 2];
                int pa = _pointOf[a], pb = _pointOf[b], pc = _pointOf[c];
                if (pa == pb || pb == pc || pa == pc) continue; // flat already
                _alive[f] = true;
                _aliveCount++;
                Edge(edges, a, b, f);
                Edge(edges, b, c, f);
                Edge(edges, c, a, f);
                AddPlane(f);
                _faces[pa].Add(f);
                _faces[pb].Add(f);
                _faces[pc].Add(f);
            }

            // What each point may do, from the seams and open edges that meet there.
            var seams = new int[points];
            var borders = new int[points];
            var odd = new bool[points];
            var lineA = new int[points];
            var lineB = new int[points];
            Array.Fill(lineA, -1);
            Array.Fill(lineB, -1);
            foreach (var ((pa, pb), e) in edges)
            {
                if (e.Count > 2) { odd[pa] = odd[pb] = true; continue; }
                if (e.Count == 2 && !e.Seam) continue;
                if (e.Count == 1) { borders[pa]++; borders[pb]++; }
                else { seams[pa]++; seams[pb]++; }
                Link(lineA, lineB, pa, pb);
                Link(lineA, lineB, pb, pa);
                AddEdgePlane(pa, pb, e.Face);
            }
            for (int p = 0; p < points; p++)
            {
                _kind[p] = odd[p] ? Kind.Fixed
                    : borders[p] > 0 ? (borders[p] == 2 && seams[p] == 0 ? Kind.Border : Kind.Fixed)
                    : seams[p] > 0 ? (seams[p] == 2 ? Kind.Seam : Kind.Fixed)
                    : _members[p].Length == 1 ? Kind.Free : Kind.Fixed; // several vertices with no seam between them: leave them be
                _line[p] = (lineA[p], lineB[p]);
            }
        }

        static void Link(int[] lineA, int[] lineB, int p, int other)
        {
            if (lineA[p] < 0) lineA[p] = other;
            else if (lineB[p] < 0) lineB[p] = other;
        }

        void Edge(Dictionary<(int, int), (int Count, int Va, int Vb, bool Seam, int Face)> edges, int va, int vb, int face)
        {
            int pa = _pointOf[va], pb = _pointOf[vb];
            if (pa > pb) (pa, pb, va, vb) = (pb, pa, vb, va);
            // Not a long key: its hash is a ^ b, and neighbours in a grid would all collide.
            if (edges.TryGetValue((pa, pb), out var e))
                edges[(pa, pb)] = (e.Count + 1, e.Va, e.Vb, e.Seam || e.Va != va || e.Vb != vb, e.Face);
            else
                edges[(pa, pb)] = (1, va, vb, false, face);
        }

        void AddPlane(int f)
        {
            Vector3 a = At(f, 0), b = At(f, 1), c = At(f, 2);
            var normal = Vector3.Cross(b - a, c - a);
            double area = normal.Length();
            if (area < 1e-20) return;
            var plane = Plane(normal / (float)area, a);
            double w = area * 0.5;
            for (int k = 0; k < 3; k++) Add(_pointOf[_tri[f * 3 + k]], plane, w, weighs: true);
        }

        /// <summary>A plane through a seam or an open edge, upright on its face: moving off the line costs.</summary>
        void AddEdgePlane(int pa, int pb, int face)
        {
            Vector3 a = At(face, 0), b = At(face, 1), c = At(face, 2);
            var faceNormal = Vector3.Cross(b - a, c - a);
            var along = _at[pb] - _at[pa];
            var normal = Vector3.Cross(along, faceNormal);
            float length = normal.Length();
            if (length < 1e-20f) return;
            var plane = Plane(normal / length, _at[pa]);
            double w = along.LengthSquared() * 4;
            Add(pa, plane, w, weighs: false);
            Add(pb, plane, w, weighs: false);
        }

        static double[] Plane(Vector3 n, Vector3 on)
        {
            double x = n.X, y = n.Y, z = n.Z, d = -(x * on.X + y * on.Y + z * on.Z);
            return [x * x, x * y, x * z, x * d, y * y, y * z, y * d, z * z, z * d, d * d, 1];
        }

        void Add(int p, double[] plane, double w, bool weighs)
        {
            int o = p * Q;
            for (int i = 0; i < 10; i++) _q[o + i] += plane[i] * w;
            if (weighs) _q[o + 10] += w;
        }

        Vector3 At(int f, int k) => _at[_pointOf[_tri[f * 3 + k]]];

        /// <summary>The average squared distance of <paramref name="at"/> from the planes of points p and q.</summary>
        double Cost(int p, int q, Vector3 at)
        {
            int a = p * Q, b = q * Q;
            double x = at.X, y = at.Y, z = at.Z;
            double Sum(int i) => _q[a + i] + _q[b + i];
            double e = Sum(0) * x * x + 2 * Sum(1) * x * y + 2 * Sum(2) * x * z + 2 * Sum(3) * x
                     + Sum(4) * y * y + 2 * Sum(5) * y * z + 2 * Sum(6) * y
                     + Sum(7) * z * z + 2 * Sum(8) * z + Sum(9);
            double w = Sum(10);
            return w > 0 ? Math.Max(e, 0) / w : 0;
        }

        /// <summary>Point p may move onto q by what it is.</summary>
        bool Allowed(int p, int q) => _kind[p] switch
        {
            Kind.Free => true,
            Kind.Seam or Kind.Border => (_line[p].A == q || _line[p].B == q) && _line[p].A != _line[p].B,
            _ => false,
        };

        readonly List<(int From, int To)> _map = [];

        /// <summary>Which vertex of q each vertex of p becomes: the one it shares a triangle with, and only one.</summary>
        bool Map(int p, int q)
        {
            _map.Clear();
            foreach (int v in _members[p])
            {
                int to = -1;
                foreach (int f in _faces[p])
                {
                    int o = f * 3;
                    if (_tri[o] != v && _tri[o + 1] != v && _tri[o + 2] != v) continue;
                    for (int k = 0; k < 3; k++)
                    {
                        int w = _tri[o + k];
                        if (_pointOf[w] != q) continue;
                        if (to >= 0 && to != w) return false; // two vertices there: which side would it go to?
                        to = w;
                    }
                }
                if (to < 0)
                {
                    // A vertex of p with no triangle next to q is only allowed when it has no triangles left at all.
                    foreach (int f in _faces[p])
                        if (_tri[f * 3] == v || _tri[f * 3 + 1] == v || _tri[f * 3 + 2] == v) return false;
                    continue;
                }
                _map.Add((v, to));
            }
            return _map.Count > 0;
        }

        /// <summary>Moving p onto q would turn a triangle over, or squash it flat.</summary>
        bool Flips(int p, int q)
        {
            foreach (int f in _faces[p])
            {
                int o = f * 3;
                int pa = _pointOf[_tri[o]], pb = _pointOf[_tri[o + 1]], pc = _pointOf[_tri[o + 2]];
                if (pa == q || pb == q || pc == q) continue; // it goes away
                Vector3 a = _at[pa], b = _at[pb], c = _at[pc];
                var before = Vector3.Cross(b - a, c - a);
                if (pa == p) a = _at[q];
                if (pb == p) b = _at[q];
                if (pc == p) c = _at[q];
                var after = Vector3.Cross(b - a, c - a);
                float size = after.Length();
                if (Vector3.Dot(before, after) < 0.3f * before.Length() * size) return true;
                float thin = Thinness(size, a, b, c);
                if (thin < 0.05f && thin < Thinness(before.Length(), _at[pa], _at[pb], _at[pc])) return true; // a sliver, and thinner than it was
            }
            return false;
        }

        /// <summary>Twice the area over the longest side squared: about 0.87 for an even triangle, 0 for a flat one.</summary>
        static float Thinness(float twiceArea, Vector3 a, Vector3 b, Vector3 c)
        {
            float longest = MathF.Max((b - a).LengthSquared(), MathF.Max((c - a).LengthSquared(), (c - b).LengthSquared()));
            return longest > 0 ? twiceArea / longest : 0;
        }

        readonly List<(double Cost, int Q)> _candidates = [];

        void Consider(int p)
        {
            if (_kind[p] == Kind.Fixed || _removed[p]) return;
            _version[p]++;
            _candidates.Clear();
            foreach (int f in _faces[p])
                for (int k = 0; k < 3; k++)
                {
                    int q = _pointOf[_tri[f * 3 + k]];
                    if (q != p && Allowed(p, q) && !_candidates.Exists(c => c.Q == q)) _candidates.Add((Cost(p, q, _at[q]), q));
                }
            _candidates.Sort((a, b) => a.Cost.CompareTo(b.Cost));
            foreach (var (cost, q) in _candidates) // the cheapest that works
                if (!Flips(p, q) && Map(p, q))
                {
                    _queue.Enqueue((p, q, _version[p]), cost);
                    return;
                }
        }

        public double Run(int target, double maxError)
        {
            for (int p = 0; p < _at.Length; p++) Consider(p);
            double worst = 0;
            while (_aliveCount > target && _queue.TryDequeue(out var step, out _))
            {
                var (p, q, version) = step;
                if (_removed[p] || _removed[q] || version != _version[p]) continue;
                double cost = Cost(p, q, _at[q]); // q may have taken in others since
                if (cost > maxError) break;
                if (!Allowed(p, q) || Flips(p, q) || !Map(p, q)) { Consider(p); continue; }
                Collapse(p, q);
                worst = Math.Max(worst, cost);
            }
            return worst;
        }

        readonly HashSet<int> _touched = [];

        void Collapse(int p, int q)
        {
            _touched.Clear();
            foreach (int f in _faces[p])
            {
                if (!_alive[f]) continue;
                int o = f * 3;
                bool dies = false;
                for (int k = 0; k < 3; k++)
                {
                    int v = _tri[o + k];
                    if (_pointOf[v] == q) dies = true;
                    else if (_pointOf[v] == p)
                        foreach (var (from, to) in _map)
                            if (from == v) { _tri[o + k] = to; break; }
                }
                if (dies && _alive[f])
                {
                    _alive[f] = false;
                    _aliveCount--;
                }
                for (int k = 0; k < 3; k++) _touched.Add(_pointOf[_tri[o + k]]);
            }
            for (int i = 0; i < Q; i++) _q[q * Q + i] += _q[p * Q + i];
            _removed[p] = true;

            // The seam or edge goes on past p: its neighbour on the other side is q's neighbour now.
            if (_kind[p] is Kind.Seam or Kind.Border)
            {
                int beyond = _line[p].A == q ? _line[p].B : _line[p].A;
                Relink(q, p, beyond);
                Relink(beyond, p, q);
            }

            var faces = _faces[q];
            faces.RemoveAll(f => !_alive[f]);
            foreach (int f in _faces[p])
                if (_alive[f]) faces.Add(f);
            _faces[p] = [];
            foreach (int w in _touched)
                if (w != q && w != p) _faces[w].RemoveAll(f => !_alive[f]);
            foreach (int f in faces)
                for (int k = 0; k < 3; k++) _touched.Add(_pointOf[_tri[f * 3 + k]]);
            foreach (int w in _touched) Consider(w);
        }

        void Relink(int p, int from, int to)
        {
            if (p < 0 || _kind[p] is not (Kind.Seam or Kind.Border)) return;
            if (_line[p].A == from) _line[p].A = to;
            else if (_line[p].B == from) _line[p].B = to;
        }

        public uint[] Result()
        {
            var result = new uint[_aliveCount * 3];
            int i = 0;
            for (int f = 0; f < _alive.Length; f++)
                if (_alive[f])
                    for (int k = 0; k < 3; k++) result[i++] = (uint)_tri[f * 3 + k];
            return result;
        }
    }
}
