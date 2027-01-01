using System.Buffers.Binary;

namespace Ephir.Graphics;

/// <summary>A mesh unpacked by <see cref="DracoDecoder"/>.</summary>
sealed class DracoMesh
{
    public required int PointCount { get; init; }
    public required uint[] Indices { get; init; }
    /// <summary>By the id that <c>KHR_draco_mesh_compression</c> refers to them with.</summary>
    public required Dictionary<int, DracoValues> Attributes { get; init; }
}

/// <summary>Values of one vertex attribute, <paramref name="Components"/> for each point.</summary>
readonly record struct DracoValues(int Components, float[] Values);

/// <summary>
/// Unpacks triangle meshes compressed with Google's Draco (bitstream 2.2, which every exporter of
/// <c>KHR_draco_mesh_compression</c> writes), after its specification: https://google.github.io/draco/spec/
/// <para>
/// A mesh is stored as the order in which its triangles were peeled off (the "EdgeBreaker"), and then each attribute's
/// values in the order the triangles lead to them, as small differences from a guess made from the neighbors.
/// Corners are numbered so that corner c belongs to triangle c / 3.
/// </para>
/// </summary>
sealed class DracoDecoder
{
    const int None = -1;

    public static DracoMesh Decode(byte[] data)
    {
        try { return new DracoDecoder(data).Decode(); }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentException or OverflowException or DivideByZeroException or InvalidOperationException)
        {
            throw Broken();
        }
    }

    static InvalidDataException Broken() => new("The model's Draco mesh data is broken.");

    readonly byte[] _data;
    int _at;

    DracoDecoder(byte[] data) => _data = data;

    // ---------------------------------------------------------------- reading

    byte Byte() => _data[_at++];

    int Int32()
    {
        int v = BinaryPrimitives.ReadInt32LittleEndian(_data.AsSpan(_at, 4));
        _at += 4;
        return v;
    }

    float Single() => BitConverter.Int32BitsToSingle(Int32());

    int Number()
    {
        ulong v = 0;
        for (int shift = 0; ; shift += 7)
        {
            byte b = Byte();
            v |= (ulong)(b & 127) << shift;
            if (b < 128) break;
            if (shift > 56) throw Broken();
        }
        return v <= int.MaxValue ? (int)v : throw Broken();
    }

    /// <summary>Skips <paramref name="length"/> bytes and returns where they start.</summary>
    int Skip(int length)
    {
        if (length > _data.Length - _at) throw Broken();
        int start = _at;
        _at += length;
        return start;
    }

    /// <summary>Numbers of a few bits each, lowest bits first.</summary>
    struct Bits(byte[] data, int start)
    {
        long _bit = start * 8L;

        public uint Read(int count)
        {
            uint v = 0;
            for (int i = 0; i < count; i++, _bit++) v |= (uint)(data[_bit >> 3] >> (int)(_bit & 7) & 1) << i;
            return v;
        }

        public readonly int End => (int)((_bit + 7) >> 3);
    }

    /// <summary>Range-coded numbers (rANS), which are read from the end of their bytes.</summary>
    struct Rans
    {
        readonly byte[] _data;
        readonly int _start;
        int _at;
        uint _state;

        public Rans(byte[] data, int start, int length, uint lowest)
        {
            if (length < 1) throw Broken();
            (_data, _start) = (data, start);
            int end = start + length, bytes = (data[end - 1] >> 6) + 1;
            if (bytes > length) throw Broken();
            _at = end - bytes;
            uint v = 0;
            for (int i = 0; i < bytes; i++) v |= (uint)data[_at + i] << (8 * i);
            _state = (v & (uint)((1L << (8 * bytes - 2)) - 1)) + lowest;
        }

        /// <summary>One bit; <paramref name="zero"/> is how likely it is 0, out of 256.</summary>
        public bool Bit(int zero)
        {
            uint p = (uint)(256 - zero);
            if (_state < 4096 && _at > _start) _state = _state << 8 | _data[--_at];
            uint quotient = _state >> 8, rest = _state & 255;
            if (rest < p)
            {
                _state = quotient * p + rest;
                return true;
            }
            _state -= quotient * p + p;
            return false;
        }

        public int Symbol(SymbolTable table)
        {
            uint lowest = 4u << table.Precision;
            while (_state < lowest && _at > _start) _state = _state << 8 | _data[--_at];
            uint quotient = _state >> table.Precision, rest = _state & (1u << table.Precision) - 1;
            int symbol = table.Find[rest];
            _state = quotient * table.Chance[symbol] + rest - table.Before[symbol];
            return symbol;
        }
    }

    /// <summary>A run of bits with the same chance each.</summary>
    struct BitRun
    {
        Rans _rans;
        readonly int _zero;

        public BitRun(DracoDecoder from)
        {
            _zero = from.Byte();
            int length = from.Number();
            _rans = new Rans(from._data, from.Skip(length), length, 4096);
        }

        public bool Next() => _rans.Bit(_zero);
    }

    sealed class SymbolTable
    {
        public readonly int Precision;
        public readonly uint[] Chance, Before;
        public readonly int[] Find;

        public SymbolTable(DracoDecoder from, int precision)
        {
            Precision = precision;
            int count = from.Number();
            if (count > 64L * (from._data.Length - from._at)) throw Broken(); // one byte skips 64 symbols at most
            Chance = new uint[count];
            Before = new uint[count];
            Find = new int[1 << precision];
            for (int i = 0; i < count; i++)
            {
                int b = from.Byte(), token = b & 3;
                if (token == 3)
                {
                    i += b >> 2; // that many more symbols that never come
                    continue;
                }
                uint chance = (uint)b >> 2;
                for (int j = 0; j < token; j++) chance |= (uint)from.Byte() << (8 * (j + 1) - 2);
                Chance[i] = chance;
            }
            uint sum = 0;
            for (int i = 0; i < count; i++)
            {
                Before[i] = sum;
                if (Chance[i] > Find.Length - sum) throw Broken();
                Find.AsSpan((int)sum, (int)Chance[i]).Fill(i);
                sum += Chance[i];
            }
            if (count > 0 && sum != Find.Length) throw Broken();
        }
    }

    uint[] Symbols(int count, int components)
    {
        var result = new uint[count];
        if (count == 0) return result;
        int scheme = Byte();
        if (scheme == 0)
        {
            // Each group of components has its own number of bits.
            var table = new SymbolTable(this, 12);
            int length = Number();
            var sizes = new Rans(_data, Skip(length), length, 16384);
            var bits = new Bits(_data, _at);
            for (int i = 0; i < count; i += components)
            {
                int size = sizes.Symbol(table);
                for (int j = 0; j < components; j++) result[i + j] = bits.Read(size);
            }
            _at = bits.End;
        }
        else if (scheme == 1)
        {
            int precision = Math.Clamp(3 * Byte() / 2, 12, 20);
            var table = new SymbolTable(this, precision);
            int length = Number();
            var symbols = new Rans(_data, Skip(length), length, 4u << precision);
            for (int i = 0; i < count; i++) result[i] = (uint)symbols.Symbol(table);
        }
        else throw Broken();
        return result;
    }

    // ---------------------------------------------------------------- the file

    bool _edgeBreaker;
    int _faces, _points;
    /// <summary>The corner across the edge that faces each corner, or <see cref="None"/> at a border.</summary>
    int[] _opposite = [];
    /// <summary>Each corner's vertex (a place on the surface), and a corner of each vertex: the left-most one at a border.</summary>
    int[] _vertex = [], _cornerOf = [];
    bool[] _border = [];
    /// <summary>Each corner's point: a vertex with one set of attribute values.</summary>
    int[] _point = [];
    Seams[] _seams = [];
    long _steps;

    /// <summary>Broken data could make a walk around a vertex go on forever.</summary>
    void Step()
    {
        if (++_steps > 1000 + 100L * _opposite.Length) throw Broken();
    }

    DracoMesh Decode()
    {
        if (_data.Length < 11 || !_data.AsSpan(0, 5).SequenceEqual("DRACO"u8)) throw Broken();
        if ((_data[5], _data[6]) != (2, 2)) throw new NotSupportedException($"The model's Draco data has version {_data[5]}.{_data[6]}; only 2.2 can be read. Export it again.");
        if (_data[7] != 1) throw new NotSupportedException("The model's Draco data is a point cloud; only meshes can be read.");
        _edgeBreaker = _data[8] switch { 0 => false, 1 => true, _ => throw Broken() };
        bool metadata = (_data[10] & 0x80) != 0;
        _at = 11;
        if (metadata)
        {
            for (int i = Number(); i > 0; i--)
            {
                Number();
                SkipMetadata(0);
            }
            SkipMetadata(0);
        }
        if (_edgeBreaker) EdgeBreaker();
        else Sequential();
        return Attributes();
    }

    void SkipMetadata(int depth)
    {
        if (depth > 16) throw Broken();
        for (int i = Number(); i > 0; i--)
        {
            Skip(Byte());
            Skip(Byte());
        }
        for (int i = Number(); i > 0; i--)
        {
            Skip(Byte());
            SkipMetadata(depth + 1);
        }
    }

    /// <summary>Triangles as a plain list.</summary>
    void Sequential()
    {
        _faces = Number();
        _points = Number();
        bool compressed = Byte() == 0;
        _point = new int[checked(_faces * 3)];
        if (compressed)
        {
            var symbols = Symbols(_point.Length, 1);
            int last = 0;
            for (int i = 0; i < symbols.Length; i++)
            {
                int difference = (int)(symbols[i] >> 1);
                _point[i] = last += (symbols[i] & 1) != 0 ? -difference : difference;
            }
        }
        else
            for (int i = 0; i < _point.Length; i++)
                _point[i] = _points < 1 << 8 ? Byte() : _points < 1 << 16 ? Byte() | Byte() << 8 : _points < 1 << 21 ? Number() : Int32();
        foreach (int p in _point)
            if ((uint)p >= (uint)_points) throw Broken();
    }

    // ---------------------------------------------------------------- triangles

    static int Next(int c) => c < 0 ? c : c % 3 == 2 ? c - 2 : c + 1;
    static int Previous(int c) => c < 0 ? c : c % 3 == 0 ? c + 2 : c - 1;
    int Opposite(int c) => c < 0 ? None : _opposite[c];

    void Join(int a, int b) => (_opposite[a], _opposite[b]) = (b, a);

    void Place(int corner, int vertex)
    {
        _vertex[corner] = vertex;
        _cornerOf[vertex] = corner;
    }

    void EdgeBreaker()
    {
        int traversal = Byte();
        if (traversal is not (0 or 2)) throw new NotSupportedException("The model's Draco data uses an old way to store triangles. Export it again.");
        bool byValence = traversal == 2;
        int vertices = Number();
        _faces = Number();
        int attributeData = Byte(), symbols = Number();
        vertices = checked(vertices + Number());
        if (symbols > _faces) throw Broken();
        _opposite = new int[checked(_faces * 3)];
        _opposite.AsSpan().Fill(None);
        _vertex = new int[_opposite.Length];
        _cornerOf = new int[vertices];
        _cornerOf.AsSpan().Fill(None);
        _border = new bool[vertices];
        _border.AsSpan().Fill(true);

        // Where the strip of triangles was split and comes back to itself later.
        var splits = new (int Source, int Split, bool Right)[Number()];
        int source = 0;
        for (int i = 0; i < splits.Length; i++)
        {
            source += Number();
            splits[i] = (source, source - Number(), false);
        }
        var bits = new Bits(_data, _at);
        for (int i = 0; i < splits.Length; i++) splits[i].Right = bits.Read(1) != 0;
        _at = bits.End;

        Bits steps = default;
        if (!byValence)
        {
            int length = Number();
            steps = new Bits(_data, Skip(length));
        }
        var closed = new BitRun(this);
        var seamBits = new BitRun[attributeData];
        for (int i = 0; i < seamBits.Length; i++) seamBits[i] = new BitRun(this);
        var byContext = new uint[6][];
        var left = new int[6];
        var valence = byValence ? new int[vertices] : [];
        if (byValence)
            for (int i = 0; i < 6; i++) byContext[i] = Symbols(left[i] = Number(), 1);

        ReadOnlySpan<int> kinds = [C, S, L, R, E];
        var open = new Stack<int>();
        var rejoin = new Dictionary<int, int>();
        int context = -1, lastVertex = -1, split = splits.Length - 1;
        for (int t = 0; t < symbols; t++)
        {
            int kind, corner = 3 * t;
            if (!byValence)
            {
                kind = (int)steps.Read(1);
                if (kind != C) kind |= (int)steps.Read(2) << 1;
            }
            else kind = context < 0 ? E : kinds[(int)byContext[context][--left[context]]];

            int a, b, v0, v1, v2;
            switch (kind)
            {
                case C: // closes the fan around a vertex
                    a = open.Pop();
                    b = Previous(a);
                    while (Opposite(b) >= 0)
                    {
                        b = Previous(Opposite(b));
                        Step();
                    }
                    (v0, v1, v2) = (_vertex[Next(a)], _vertex[Next(b)], _vertex[Previous(a)]);
                    Join(a, corner + 1);
                    Join(b, corner + 2);
                    _border[v0] = false;
                    if (byValence)
                    {
                        valence[v1]++;
                        valence[v2]++;
                    }
                    break;
                case S: // joins two strips
                    b = open.Pop();
                    if (rejoin.Remove(t, out int again)) open.Push(again);
                    a = open.Pop();
                    (v0, v1, v2) = (_vertex[Previous(a)], _vertex[Next(a)], _vertex[Previous(b)]);
                    Join(a, corner + 2);
                    Join(b, corner + 1);
                    int merged = _vertex[Next(b)];
                    if (byValence)
                    {
                        valence[v0] += valence[merged];
                        valence[v1]++;
                        valence[v2]++;
                    }
                    for (int c = Next(b), first = c; c >= 0; )
                    {
                        Place(c, v0);
                        c = Next(Opposite(Next(c)));
                        if (c == first) throw Broken();
                        Step();
                    }
                    if (merged != v0) _cornerOf[merged] = None;
                    break;
                case R or L: // a new vertex at one side
                    a = open.Pop();
                    int added = ++lastVertex;
                    (v0, v1, v2) = kind == R ? (_vertex[Previous(a)], _vertex[Next(a)], added) : (_vertex[Next(a)], added, _vertex[Previous(a)]);
                    Join(corner + (kind == R ? 2 : 1), a);
                    if (byValence)
                    {
                        valence[v0]++;
                        valence[v1]++;
                        valence[v2]++;
                        valence[added]++;
                    }
                    break;
                case E: // a triangle on its own
                    (v0, v1, v2) = (lastVertex + 1, lastVertex + 2, lastVertex + 3);
                    lastVertex += 3;
                    if (byValence) valence[v0] = valence[v1] = valence[v2] = 2;
                    break;
                default: throw Broken();
            }
            Place(corner, v0);
            Place(corner + 1, v1);
            Place(corner + 2, v2);
            open.Push(corner);
            if (byValence) context = Math.Clamp(valence[v1], 2, 7) - 2;
            if (kind is C or S) continue;
            for (; split >= 0 && splits[split].Source == symbols - t - 1; split--)
                rejoin[symbols - splits[split].Split - 1] = splits[split].Right ? Next(open.Peek()) : Previous(open.Peek());
        }

        int face = symbols;
        while (open.Count > 0)
        {
            int a = open.Pop();
            if (!closed.Next()) continue;
            // A last triangle closes the hole that is left.
            int b = Previous(a), c = Next(a);
            while (Opposite(b) >= 0)
            {
                b = Previous(Opposite(b));
                Step();
            }
            while (Opposite(c) >= 0)
            {
                c = Next(Opposite(c));
                Step();
            }
            int corner = 3 * face++, nextA = _vertex[Next(a)], nextB = _vertex[Next(b)], nextC = _vertex[Next(c)];
            Join(corner, a);
            Join(corner + 1, b);
            Join(corner + 2, c);
            Place(corner, nextB);
            Place(corner + 1, nextC);
            Place(corner + 2, nextA);
            _border[nextA] = _border[nextB] = _border[nextC] = false;
        }
        if (face != _faces) throw Broken();

        for (int v = 0; v < _cornerOf.Length; v++)
        {
            if (!_border[v] || _cornerOf[v] < 0) continue;
            int first = _cornerOf[v], c = first;
            for (int n = Next(Opposite(Next(c))); n >= 0 && n != first; n = Next(Opposite(Next(n))))
            {
                c = n;
                Step();
            }
            _cornerOf[v] = c;
        }
        ReadSeams(seamBits);
        NumberPoints();
    }

    const int C = 0, S = 1, L = 3, R = 5, E = 7;

    /// <summary>The edges where an attribute's values don't go on from one triangle to the next, such as the borders of a texture's islands.</summary>
    sealed class Seams
    {
        /// <summary>By corner: the edge facing it is a seam.</summary>
        public required bool[] Edge;
        /// <summary>By vertex (on the surface): a seam ends or passes there.</summary>
        public required bool[] At;
        /// <summary>By corner: its vertex, where a vertex cut by seams counts as several.</summary>
        public required int[] Vertex;
        /// <summary>The left-most corner of each of those vertices.</summary>
        public readonly List<int> CornerOf = [];
    }

    void ReadSeams(BitRun[] bits)
    {
        _seams = new Seams[bits.Length];
        for (int i = 0; i < bits.Length; i++) _seams[i] = new Seams { Edge = new bool[_vertex.Length], At = new bool[_cornerOf.Length], Vertex = new int[_vertex.Length] };
        for (int c = 0; c < _vertex.Length; c++)
        {
            int other = _opposite[c];
            if (other >= 0 && other < c) continue;
            for (int i = 0; i < bits.Length; i++)
            {
                if (other >= 0 && !bits[i].Next()) continue;
                var s = _seams[i];
                s.Edge[c] = s.At[_vertex[Next(c)]] = s.At[_vertex[Previous(c)]] = true;
                if (other >= 0) s.Edge[other] = true;
            }
        }
        foreach (var s in _seams)
            foreach (int start in _cornerOf)
            {
                if (start < 0) continue;
                int first = start;
                if (s.At[_vertex[start]])
                    for (int c = SwingLeft(s, first); c >= 0 && c != start; c = SwingLeft(s, c))
                    {
                        first = c;
                        Step();
                    }
                int vertex = s.CornerOf.Count;
                s.CornerOf.Add(first);
                s.Vertex[first] = vertex;
                for (int c = SwingRight(null, first); c >= 0 && c != first; c = SwingRight(null, c))
                {
                    if (s.Edge[Next(c)])
                    {
                        vertex = s.CornerOf.Count;
                        s.CornerOf.Add(c);
                    }
                    s.Vertex[c] = vertex;
                    Step();
                }
            }
    }

    int Opposite(Seams? s, int c) => c < 0 || s is not null && s.Edge[c] ? None : _opposite[c];
    int SwingLeft(Seams? s, int c) => Next(Opposite(s, Next(c)));
    int SwingRight(Seams? s, int c) => Previous(Opposite(s, Previous(c)));

    /// <summary>Gives every corner its point: corners of a vertex share one until a seam of any attribute comes between them.</summary>
    void NumberPoints()
    {
        _point = new int[_vertex.Length];
        for (int v = 0; v < _cornerOf.Length; v++)
        {
            int first = _cornerOf[v];
            if (first < 0) continue;
            if (!_border[v])
            {
                // Start at a seam, or the last point would have to be joined with the first.
                int start = first;
                foreach (var s in _seams)
                {
                    if (!s.At[v]) continue;
                    for (int c = SwingRight(null, start); c >= 0 && c != start; c = SwingRight(null, c))
                    {
                        Step();
                        if (s.Vertex[c] == s.Vertex[start]) continue;
                        first = c;
                        break;
                    }
                    if (first != start) break;
                }
            }
            _point[first] = _points++;
            for (int before = first, c = SwingRight(null, first); c >= 0 && c != first; before = c, c = SwingRight(null, c))
            {
                bool seam = false;
                foreach (var s in _seams) seam |= s.Vertex[c] != s.Vertex[before];
                _point[c] = seam ? _points++ : _point[before];
                Step();
            }
        }
    }

    // ---------------------------------------------------------------- attributes

    sealed class Attribute
    {
        public int Type, DataType, Components, Id, Coding;
        public int[] Values = [];
        public float[]? Floats;
    }

    /// <summary>Attributes that were stored together, in the same order of values ("entries").</summary>
    sealed class Group
    {
        /// <summary>Null when the values never part from the surface's vertices.</summary>
        public Seams? Seams;
        public bool ByDegree;
        public Attribute[] Attributes = [];
        public readonly List<int> CornerOfEntry = [];
        public int[] EntryOfVertex = [];
    }

    DracoMesh Attributes()
    {
        var groups = new Group[Byte()];
        for (int i = 0; i < groups.Length; i++)
        {
            groups[i] = new Group();
            if (!_edgeBreaker) continue;
            int seams = (sbyte)Byte();
            if (Byte() != 0) groups[i].Seams = _seams[seams];
            groups[i].ByDegree = Byte() switch { 0 => false, 1 => true, _ => throw Broken() };
        }
        foreach (var g in groups)
        {
            int count = Number();
            if (count > _data.Length) throw Broken();
            g.Attributes = new Attribute[count];
            for (int i = 0; i < count; i++)
            {
                var a = g.Attributes[i] = new Attribute { Type = Byte(), DataType = Byte(), Components = Byte() };
                Byte(); // whether it is normalized; the glTF accessor says so too
                a.Id = Number();
            }
            foreach (var a in g.Attributes) a.Coding = Byte();
        }

        var result = new Dictionary<int, DracoValues>();
        foreach (var g in groups)
        {
            if (_edgeBreaker) Order(g);
            int entries = _edgeBreaker ? g.CornerOfEntry.Count : _points;
            foreach (var a in g.Attributes) ReadValues(g, a, entries);
            foreach (var a in g.Attributes) Finish(a, entries);
            if (_positions is null && g.Attributes.FirstOrDefault(a => a.Type == 0 && a.Components == 3) is { } position) _positions = (g, position);
            foreach (var a in g.Attributes)
            {
                var values = a.Floats!;
                int n = a.Components;
                if (_edgeBreaker)
                {
                    var byPoint = new float[checked(_points * n)];
                    for (int c = 0; c < _point.Length; c++)
                        values.AsSpan(g.EntryOfVertex[VertexOf(g, c)] * n, n).CopyTo(byPoint.AsSpan(_point[c] * n));
                    values = byPoint;
                }
                result[a.Id] = new DracoValues(n, values);
            }
        }
        return new DracoMesh { PointCount = _points, Indices = Array.ConvertAll(_point, p => (uint)p), Attributes = result };
    }

    (Group Group, Attribute Attribute)? _positions;

    int VertexOf(Group g, int corner) => g.Seams is { } s ? s.Vertex[corner] : _vertex[corner];
    int EntryOf(Group g, int corner) => g.EntryOfVertex[VertexOf(g, corner)];

    /// <summary>Walks over the triangles the way the encoder did, which is the order the values are stored in.</summary>
    void Order(Group g)
    {
        int vertices = g.Seams?.CornerOf.Count ?? _cornerOf.Length;
        g.EntryOfVertex = new int[vertices];
        g.EntryOfVertex.AsSpan().Fill(None);
        var done = new bool[_faces];
        bool Done(int corner) => corner < 0 || done[corner / 3];
        void Visit(int corner)
        {
            ref int entry = ref g.EntryOfVertex[VertexOf(g, corner)];
            if (entry >= 0) return;
            entry = g.CornerOfEntry.Count;
            g.CornerOfEntry.Add(corner);
        }

        if (g.ByDegree)
        {
            OrderByDegree(g, done, Visit);
            return;
        }
        var stack = new Stack<int>();
        for (int f = 0; f < _faces; f++)
        {
            if (done[f]) continue;
            stack.Push(3 * f);
            Visit(3 * f + 1);
            Visit(3 * f + 2);
            while (stack.TryPop(out int corner))
            {
                if (Done(corner)) continue;
                while (true)
                {
                    done[corner / 3] = true;
                    if (EntryOf(g, corner) < 0)
                    {
                        Visit(corner);
                        int v = _vertex[corner];
                        if (!_border[v] && g.Seams?.At[v] != true)
                        {
                            corner = Opposite(Next(corner));
                            if (corner < 0) throw Broken();
                            continue;
                        }
                    }
                    int right = Opposite(g.Seams, Next(corner)), left = Opposite(g.Seams, Previous(corner));
                    if (Done(right) && Done(left)) break;
                    if (Done(right)) corner = left;
                    else if (Done(left)) corner = right;
                    else
                    {
                        stack.Push(left);
                        stack.Push(right);
                        break;
                    }
                }
            }
        }
    }

    void OrderByDegree(Group g, bool[] done, Action<int> visit)
    {
        var degree = new int[g.EntryOfVertex.Length];
        Stack<int>[] stacks = [new(), new(), new()];
        int best = 0;
        bool Done(int corner) => corner < 0 || done[corner / 3];
        int Priority(int corner)
        {
            int v = VertexOf(g, corner);
            return g.EntryOfVertex[v] >= 0 ? 0 : ++degree[v] > 1 ? 1 : 2;
        }
        void Push(int corner, int priority)
        {
            stacks[priority].Push(corner);
            best = Math.Min(best, priority);
        }

        for (int f = 0; f < _faces; f++)
        {
            if (done[f]) continue;
            stacks[0].Push(3 * f);
            best = 0;
            visit(3 * f + 1);
            visit(3 * f + 2);
            visit(3 * f);
            while (true)
            {
                while (best < 3 && stacks[best].Count == 0) best++;
                if (best == 3) break;
                int corner = stacks[best].Pop();
                if (Done(corner)) continue;
                while (true)
                {
                    done[corner / 3] = true;
                    visit(corner);
                    int right = Opposite(g.Seams, Next(corner)), left = Opposite(g.Seams, Previous(corner));
                    bool rightDone = Done(right);
                    if (!Done(left))
                    {
                        int priority = Priority(left);
                        if (rightDone && priority <= best)
                        {
                            corner = left;
                            continue;
                        }
                        Push(left, priority);
                    }
                    if (!rightDone)
                    {
                        int priority = Priority(right);
                        if (priority <= best)
                        {
                            corner = right;
                            continue;
                        }
                        Push(right, priority);
                    }
                    break;
                }
            }
        }
    }

    void ReadValues(Group g, Attribute a, int entries)
    {
        if (a.Coding == 0)
        {
            ReadRaw(a, entries);
            return;
        }
        int n = a.Coding == 3 ? 2 : a.Components; // normals are folded onto a square
        int guess = (sbyte)Byte(), transform = guess == -2 ? -1 : (sbyte)Byte();
        uint[] symbols;
        int total = checked(entries * n);
        if (Byte() != 0) symbols = Symbols(total, n);
        else
        {
            int size = Byte();
            if (size is < 1 or > 4) throw Broken();
            symbols = new uint[total];
            for (int i = 0; i < total; i++)
                for (int b = 0; b < size; b++) symbols[i] |= (uint)Byte() << (8 * b);
        }
        var values = a.Values = new int[total];
        for (int i = 0; i < total; i++)
            values[i] = transform == 3 ? (int)symbols[i] : (int)(symbols[i] >> 1) ^ -(int)(symbols[i] & 1);
        if (guess == -2) return;
        if (!_edgeBreaker && guess != 0) throw Broken();

        // What a guess needs besides the values: crease marks and orientations come before the transform's numbers, flips after.
        var creases = new bool[4][];
        var orientations = new Stack<bool>();
        if (guess == 4)
            for (int i = 0; i < 4; i++)
            {
                int count = Number();
                creases[i] = new bool[Math.Min(count, checked(entries * 4))];
                if (count == 0) continue;
                var bits = new BitRun(this);
                for (int j = 0; j < creases[i].Length; j++) creases[i][j] = bits.Next();
            }
        else if (guess == 5)
        {
            int count = Int32();
            if (count < 0 || count > entries) throw Broken();
            var bits = new BitRun(this);
            bool last = true;
            for (int i = 0; i < count; i++) orientations.Push(last = bits.Next() ? last : !last);
        }
        int low = transform is 1 or 3 ? Int32() : throw Broken(), high = Int32();
        var undo = new Transform(transform, low, high);

        var predicted = new int[n];
        switch (guess)
        {
            case 0:
                for (int e = 0; e < entries; e++)
                {
                    if (e > 0) values.AsSpan((e - 1) * n, n).CopyTo(predicted);
                    undo.Apply(predicted, values.AsSpan(e * n, n));
                }
                break;
            case 1:
                for (int e = 0; e < entries; e++)
                {
                    if (e > 0 && !Parallelogram(g, e, g.CornerOfEntry[e], values, predicted)) values.AsSpan((e - 1) * n, n).CopyTo(predicted);
                    undo.Apply(predicted, values.AsSpan(e * n, n));
                }
                break;
            case 4:
                ParallelogramsAround(g, entries, values, n, creases, undo);
                break;
            case 5:
                if (n != 2) throw Broken();
                for (int e = 0; e < entries; e++)
                {
                    GuessTexture(g, e, values, orientations, predicted);
                    undo.Apply(predicted, values.AsSpan(e * 2, 2));
                }
                break;
            case 6:
                if (n != 2 || transform != 3) throw Broken();
                var flips = new BitRun(this);
                for (int e = 0; e < entries; e++)
                {
                    GuessNormal(g, e, undo, flips.Next(), predicted);
                    undo.Apply(predicted, values.AsSpan(e * 2, 2));
                }
                break;
            default: throw new NotSupportedException($"The model's Draco data uses prediction {guess}, which can't be read. Export it again.");
        }
    }

    /// <summary>Plain values, as they were in the original buffer.</summary>
    void ReadRaw(Attribute a, int entries)
    {
        var floats = a.Floats = new float[checked(entries * a.Components)];
        for (int i = 0; i < floats.Length; i++)
            floats[i] = a.DataType switch
            {
                1 => (sbyte)Byte(),
                2 or 11 => Byte(),
                3 => (short)(Byte() | Byte() << 8),
                4 => Byte() | Byte() << 8,
                5 => Int32(),
                6 => (uint)Int32(),
                9 => Single(),
                _ => throw new NotSupportedException($"The model's Draco data has values of type {a.DataType}, which can't be read."),
            };
    }

    /// <summary>From whole numbers to the original values.</summary>
    void Finish(Attribute a, int entries)
    {
        if (a.Coding == 0) return;
        if (a.Coding == 1)
        {
            // Stored as they are, whatever whole type they have.
            a.Floats = Array.ConvertAll(a.Values, v => a.DataType == 6 ? (uint)v : (float)v);
            return;
        }
        var floats = a.Floats = new float[checked(entries * a.Components)];
        if (a.Coding == 2)
        {
            var min = new float[a.Components];
            for (int i = 0; i < min.Length; i++) min[i] = Single();
            float range = Single();
            int bits = Byte();
            if (bits is < 1 or > 31) throw Broken();
            float scale = 1f / ((1u << bits) - 1);
            for (int i = 0; i < floats.Length; i++) floats[i] = a.Values[i] * scale * range + min[i % min.Length];
        }
        else if (a.Coding == 3)
        {
            int bits = Byte();
            if (bits is < 2 or > 30 || a.Components != 3) throw Broken();
            float scale = 1f / ((1 << bits) - 2);
            for (int e = 0; e < entries; e++) Unfold(a.Values[e * 2] * scale, a.Values[e * 2 + 1] * scale).CopyTo(floats, e * 3);
        }
        else throw Broken();
    }

    /// <summary>A unit vector from a place on the square that the octahedron was folded onto.</summary>
    static System.Numerics.Vector3 Unfold(float s, float t)
    {
        float sum = s + t, difference = s - t, sign = 1;
        if (!(sum >= 0.5f && sum <= 1.5f && difference >= -0.5f && difference <= 0.5f))
        {
            sign = -1;
            (s, t) = sum <= 0.5f ? (0.5f - t, 0.5f - s) : sum >= 1.5f ? (1.5f - t, 1.5f - s) : difference <= -0.5f ? (t - 0.5f, s + 0.5f) : (t + 0.5f, s - 0.5f);
            (sum, difference) = (s + t, s - t);
        }
        float x = MathF.Min(MathF.Min(2 * sum - 1, 3 - 2 * sum), MathF.Min(2 * difference + 1, 1 - 2 * difference)) * sign;
        var v = new System.Numerics.Vector3(x, 2 * s - 1, 2 * t - 1);
        return v.LengthSquared() < 1e-6f ? default : System.Numerics.Vector3.Normalize(v);
    }

    // ---------------------------------------------------------------- guesses

    /// <summary>The fourth corner of the parallelogram over the edge facing <paramref name="corner"/>, when its other three are known.</summary>
    bool Parallelogram(Group g, int entry, int corner, int[] values, Span<int> guess)
    {
        int other = Opposite(g.Seams, corner);
        if (other < 0) return false;
        int o = EntryOf(g, other), a = EntryOf(g, Next(other)), b = EntryOf(g, Previous(other)), n = guess.Length;
        if (o >= entry || a >= entry || b >= entry) return false;
        for (int i = 0; i < n; i++) guess[i] = values[a * n + i] + values[b * n + i] - values[o * n + i];
        return true;
    }

    /// <summary>The average of up to four parallelograms around the vertex, without those over a crease.</summary>
    void ParallelogramsAround(Group g, int entries, int[] values, int n, bool[][] creases, Transform undo)
    {
        var guesses = new int[4 * n];
        var used = new int[4];
        var guess = new int[n];
        for (int e = 0; e < entries; e++)
        {
            int found = 0;
            if (e > 0)
            {
                int start = g.CornerOfEntry[e], corner = start;
                bool left = true;
                while (corner >= 0)
                {
                    Step();
                    if (Parallelogram(g, e, corner, values, guesses.AsSpan(found * n, n)) && ++found == 4) break;
                    corner = left ? SwingLeft(g.Seams, corner) : SwingRight(g.Seams, corner);
                    if (corner == start) break;
                    if (corner >= 0 || !left) continue;
                    left = false;
                    corner = SwingRight(g.Seams, start);
                }
            }
            Array.Clear(guess);
            int count = 0;
            for (int i = 0; i < found; i++)
            {
                if (creases[found - 1][used[found - 1]++]) continue;
                count++;
                for (int j = 0; j < n; j++) guess[j] += guesses[i * n + j];
            }
            if (count > 0)
                for (int j = 0; j < n; j++) guess[j] /= count;
            else if (e > 0) values.AsSpan((e - 1) * n, n).CopyTo(guess);
            undo.Apply(guess, values.AsSpan(e * n, n));
        }
    }

    readonly record struct Int3(long X, long Y, long Z)
    {
        public static Int3 operator +(Int3 a, Int3 b) => new(a.X + b.X, a.Y + b.Y, a.Z + b.Z);
        public static Int3 operator -(Int3 a, Int3 b) => new(a.X - b.X, a.Y - b.Y, a.Z - b.Z);
        public static Int3 operator *(Int3 a, long b) => new(a.X * b, a.Y * b, a.Z * b);
        public static Int3 operator /(Int3 a, long b) => new(a.X / b, a.Y / b, a.Z / b);
        public static long Dot(Int3 a, Int3 b) => a.X * b.X + a.Y * b.Y + a.Z * b.Z;
        public static Int3 Cross(Int3 a, Int3 b) => new(a.Y * b.Z - a.Z * b.Y, a.Z * b.X - a.X * b.Z, a.X * b.Y - a.Y * b.X);
    }

    Int3 Position(int corner)
    {
        var (group, attribute) = _positions ?? throw Broken();
        int at = EntryOf(group, corner) * 3;
        return new(attribute.Values[at], attribute.Values[at + 1], attribute.Values[at + 2]);
    }

    /// <summary>Where the triangle's third corner is on the texture if it has the same shape there as on the surface.</summary>
    void GuessTexture(Group g, int entry, int[] values, Stack<bool> orientations, int[] guess)
    {
        int corner = g.CornerOfEntry[entry], next = EntryOf(g, Next(corner)), previous = EntryOf(g, Previous(corner));
        if (next < entry && previous < entry)
        {
            long nu = values[next * 2], nv = values[next * 2 + 1], pu = values[previous * 2], pv = values[previous * 2 + 1];
            if (nu == pu && nv == pv)
            {
                (guess[0], guess[1]) = ((int)pu, (int)pv);
                return;
            }
            Int3 tip = Position(corner), from = Position(Next(corner)), edge = Position(Previous(corner)) - from;
            long length = Int3.Dot(edge, edge);
            if (length != 0)
            {
                long along = Int3.Dot(tip - from, edge);
                long u = (pu - nu) * along + nu * length, v = (pv - nv) * along + nv * length;
                var off = tip - (from + edge * along / length);
                long height = (long)Root((ulong)Int3.Dot(off, off) * (ulong)length);
                long hu = (pv - nv) * height, hv = -(pu - nu) * height;
                bool up = orientations.Pop();
                (guess[0], guess[1]) = up ? ((int)((u + hu) / length), (int)((v + hv) / length)) : ((int)((u - hu) / length), (int)((v - hv) / length));
                return;
            }
        }
        int known = next < entry ? next : entry - 1;
        (guess[0], guess[1]) = known < 0 ? (0, 0) : (values[known * 2], values[known * 2 + 1]);
    }

    /// <summary>The whole part of a square root, to the bit as the encoder has it.</summary>
    static ulong Root(ulong number)
    {
        if (number == 0) return 0;
        ulong root = 1;
        for (ulong n = number; n >= 2; n /= 4) root *= 2;
        do root = (root + number / root) / 2;
        while (root * root > number);
        return root;
    }

    /// <summary>The direction that the triangles around the corner face together.</summary>
    void GuessNormal(Group g, int entry, Transform transform, bool flip, int[] guess)
    {
        int start = g.CornerOfEntry[entry];
        var center = Position(start);
        var sum = new Int3(0, 0, 0);
        bool left = true;
        for (int corner = start; corner >= 0;)
        {
            Step();
            sum += Int3.Cross(Position(Next(corner)) - center, Position(Previous(corner)) - center);
            corner = left ? SwingLeft(g.Seams, corner) : SwingRight(g.Seams, corner);
            if (corner == start) break;
            if (corner >= 0 || !left) continue;
            left = false;
            corner = SwingRight(g.Seams, start);
        }
        long size = Math.Abs(sum.X) + Math.Abs(sum.Y) + Math.Abs(sum.Z);
        if (size > 1 << 29) sum /= size / (1 << 29);
        transform.Fold(sum, flip, guess);
    }

    /// <summary>Puts a stored difference and the guess back together.</summary>
    readonly struct Transform
    {
        readonly bool _fold;
        readonly int _low, _high;
        /// <summary>For folded normals: how many steps the square has, and its middle.</summary>
        readonly int _steps, _middle;

        public Transform(int kind, int low, int high)
        {
            (_fold, _low, _high) = (kind == 3, low, high);
            if (!_fold)
            {
                if (low > high) throw Broken();
                return;
            }
            if (low is < 1 or > 1 << 30) throw Broken();
            _steps = (1 << System.Numerics.BitOperations.Log2((uint)low) + 1) - 1;
            _middle = (_steps - 1) / 2;
        }

        public void Apply(ReadOnlySpan<int> guess, Span<int> value)
        {
            if (_fold)
            {
                (value[0], value[1]) = Around(guess[0], guess[1], value[0], value[1]);
                return;
            }
            // Values that leave the range come in again at its other end.
            int range = 1 + _high - _low;
            for (int i = 0; i < value.Length; i++)
            {
                int v = Math.Clamp(guess[i], _low, _high) + value[i];
                value[i] = v > _high ? v - range : v < _low ? v + range : v;
            }
        }

        (int, int) Around(int s, int t, int ds, int dt)
        {
            (s, t) = (s - _middle, t - _middle);
            bool inside = Math.Abs(s) + Math.Abs(t) <= _middle;
            if (!inside) (s, t) = Invert(s, t);
            // Differences are stored as if the guess were in the lower left quarter.
            int turns = s == 0 && t == 0 || s < 0 && t <= 0 ? 0 : s == 0 ? (t > 0 ? 3 : 1) : s > 0 ? (t >= 0 ? 2 : 1) : 3;
            (s, t) = Turn(s, t, turns);
            (s, t) = Turn(Wrap(s + ds), Wrap(t + dt), (4 - turns) % 4);
            if (!inside) (s, t) = Invert(s, t);
            return (s + _middle, t + _middle);
        }

        int Wrap(int v) => v > _middle ? v - _steps : v < -_middle ? v + _steps : v;

        static (int, int) Turn(int s, int t, int turns) => turns switch { 1 => (t, -s), 2 => (-s, -t), 3 => (-t, s), _ => (s, t) };

        /// <summary>Swaps the inside of the diamond (one half of the sphere) with the square's corners (the other half).</summary>
        (int, int) Invert(int s, int t)
        {
            int ss, st;
            if (s >= 0 && t >= 0) ss = st = 1;
            else if (s <= 0 && t <= 0) ss = st = -1;
            else (ss, st) = (s > 0 ? 1 : -1, t > 0 ? 1 : -1);
            int cs = ss * _middle, ct = st * _middle;
            (s, t) = (2 * s - cs, 2 * t - ct);
            (s, t) = ss * st >= 0 ? (-t, -s) : (t, s);
            return ((s + cs) / 2, (t + ct) / 2);
        }

        public void Fold(Int3 v, bool flip, int[] to)
        {
            long size = Math.Abs(v.X) + Math.Abs(v.Y) + Math.Abs(v.Z);
            int x = _middle, y = 0, z = 0;
            if (size != 0)
            {
                x = (int)(v.X * _middle / size);
                y = (int)(v.Y * _middle / size);
                z = _middle - Math.Abs(x) - Math.Abs(y);
                if (v.Z < 0) z = -z;
            }
            if (flip) (x, y, z) = (-x, -y, -z);
            int max = _steps - 1, s, t;
            if (x >= 0) (s, t) = (y + _middle, z + _middle);
            else (s, t) = (y < 0 ? Math.Abs(z) : max - Math.Abs(z), z < 0 ? Math.Abs(y) : max - Math.Abs(y));
            // Places on the square's border that mean the same direction.
            if (s == 0 && t == 0 || s == 0 && t == max || s == max && t == 0) s = t = max;
            else if (s == 0 && t > _middle) t = 2 * _middle - t;
            else if (s == max && t < _middle) t = 2 * _middle - t;
            else if (t == max && s < _middle) s = 2 * _middle - s;
            else if (t == 0 && s > _middle) s = 2 * _middle - s;
            (to[0], to[1]) = (s, t);
        }
    }
}
