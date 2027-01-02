using System.IO.Compression;
using System.Numerics;
using Ephir.Physics;

namespace Ephir.Scenes.Navigation;

// Scanning floors, on the main thread or in the background, and baked nav mesh files.
public sealed partial class NavMesh
{
    /// <summary>How the box is cut into cells and tiles, and the settings it was made with.</summary>
    sealed record Layout(Vector3 Origin, float Cell, int TileCells, int CellsX, int CellsZ, int Settings)
    {
        public int TilesX => (CellsX + TileCells - 1) / TileCells;
        public int TilesZ => (CellsZ + TileCells - 1) / TileCells;
        public int Tiles => TilesX * TilesZ;

        public (int X0, int Z0, int W, int D) Tile(int index)
        {
            int x0 = index % TilesX * TileCells, z0 = index / TilesX * TileCells;
            return (x0, z0, Math.Min(TileCells, CellsX - x0), Math.Min(TileCells, CellsZ - z0));
        }
    }

    /// <summary>What scanning needs, copied from the component so another thread can use it.</summary>
    readonly record struct ScanSettings(float Top, float Depth, float Radius, float Height, float Step, float Slope);

    readonly record struct AreaInfo(Bounds Box, bool Blocked, float Cost)
    {
        public bool Contains(Vector3 p) =>
            p.X >= Box.Min.X && p.X <= Box.Max.X && p.Y >= Box.Min.Y && p.Y <= Box.Max.Y && p.Z >= Box.Min.Z && p.Z <= Box.Max.Z;
    }

    /// <summary>Tiles to scan with a copy of the colliders around them: runs anywhere, then is put in on the main thread.</summary>
    sealed class ScanJob
    {
        public required Layout Layout;
        public required ScanSettings Settings;
        public required StaticSnapshot Colliders;
        public required AreaInfo[] Areas;
        public required int[] Tiles;
        public required bool Full;
        public required HashSet<NavSource> Sources;
        public (int[] First, Span[] Spans)[] Results = [];
        public int Done;
        public Task? Task;
        public readonly CancellationTokenSource Cancel = new();

        public void Run(CancellationToken cancel = default, Action<float>? progress = null)
        {
            try
            {
                var results = new (int[], Span[])[Tiles.Length];
                for (int i = 0; i < Tiles.Length; i++)
                {
                    cancel.ThrowIfCancellationRequested();
                    Cancel.Token.ThrowIfCancellationRequested();
                    results[i] = ScanTile(Layout, Settings, Colliders, Areas, Tiles[i]);
                    Interlocked.Increment(ref Done);
                    progress?.Invoke(Done / (float)Tiles.Length);
                }
                Results = results;
            }
            finally
            {
                Colliders.Dispose();
            }
        }
    }

    ScanJob? _job;

    /// <summary>Building or rescanning in the background right now; the mesh as it was still answers queries (none at first).</summary>
    public bool IsBuilding => _job is not null;

    /// <summary>How far the background build is, 0..1 (1 when none is running).</summary>
    public float BuildProgress => _job is { } j ? j.Done / (float)Math.Max(1, j.Tiles.Length) : 1f;

    /// <summary>The last full build came from the baked file (<see cref="Data"/>) rather than from scanning everything.</summary>
    public bool LoadedFromBake { get; private set; }

    /// <summary>The mesh is ready after a full build, a load from the baked file, or a background build finishing.</summary>
    public event Action? Built;

    Layout CurrentLayout()
    {
        float cell = MathF.Max(0.05f, CellSize);
        return new Layout(Origin, cell, Math.Clamp(TileSize, 8, 256),
            Math.Clamp((int)MathF.Ceiling(Size.X / cell), 1, MaxCells), Math.Clamp((int)MathF.Ceiling(Size.Z / cell), 1, MaxCells), SettingsHash());
    }

    /// <summary>Copies what scanning <paramref name="tiles"/> needs: the colliders near them, the areas, the settings. Main thread.</summary>
    ScanJob Capture(Layout layout, int[] tiles, bool full)
    {
        var sources = new HashSet<NavSource>();
        NavSources.Collect(Scene, sources, skipObstacles: true);
        // Only colliders that reach the tiles (with room for an agent) are copied.
        var min = new Vector2(float.MaxValue);
        var max = new Vector2(float.MinValue);
        foreach (int t in tiles)
        {
            var (x0, z0, w, d) = layout.Tile(t);
            min = Vector2.Min(min, new Vector2(layout.Origin.X + x0 * layout.Cell, layout.Origin.Z + z0 * layout.Cell));
            max = Vector2.Max(max, new Vector2(layout.Origin.X + (x0 + w) * layout.Cell, layout.Origin.Z + (z0 + d) * layout.Cell));
        }
        float margin = AgentRadius + layout.Cell;
        min -= new Vector2(margin);
        max += new Vector2(margin);
        var colliders = new List<Collider>();
        foreach (var c in Scene.ComponentsOf<Collider>())
        {
            if ((LayerMask & (1 << c.Layer)) == 0 || !NavSources.Counts(c, skipObstacles: true)) continue;
            var (cMin, cMax) = NavSources.Area(c);
            if (cMax.X < min.X || cMax.Y < min.Y || cMin.X > max.X || cMin.Y > max.Y) continue;
            colliders.Add(c);
        }
        var areas = Scene.ComponentsOf<NavArea>().Where(a => a.IsActive).Select(a => new AreaInfo(a.WorldBounds, a.Blocked, a.ClampedCost)).ToArray();
        return new ScanJob
        {
            Layout = layout,
            Settings = new ScanSettings(layout.Origin.Y + Size.Y, Size.Y, AgentRadius, AgentHeight, StepHeight, MaxSlope),
            Colliders = StaticSnapshot.Capture(colliders),
            Areas = areas,
            Tiles = tiles,
            Full = full,
            Sources = sources,
        };
    }

    /// <summary>Finds every floor in a tile's columns with rays down from the top of the volume, storey by storey. Any thread.</summary>
    static (int[] First, Span[] Spans) ScanTile(Layout layout, ScanSettings s, StaticSnapshot colliders, AreaInfo[] areas, int tile)
    {
        var (x0, z0, w, d) = layout.Tile(tile);
        float minUp = MathF.Cos(s.Slope * MathF.PI / 180f);
        // The clearance box starts above step height (anything lower can be stepped over) and is a hair narrower than
        // the agent, so a wall that only touches the cell's edge doesn't block it.
        float lift = MathF.Max(0.05f, s.Step) + 0.02f;
        float width = MathF.Max(0.02f, s.Radius * 2 - 0.04f);
        var boxSize = new Vector3(width, MathF.Max(0.05f, s.Height - lift), width);
        var first = new int[w * d + 1];
        var spans = new List<Span>(w * d);
        var hits = new List<(float Distance, Vector3 Normal)>();
        for (int lz = 0; lz < d; lz++)
        for (int lx = 0; lx < w; lx++)
        {
            first[lz * w + lx] = spans.Count;
            var p = new Vector3(layout.Origin.X + (x0 + lx + 0.5f) * layout.Cell, s.Top, layout.Origin.Z + (z0 + lz + 0.5f) * layout.Cell);
            if (colliders.Count == 0) continue;
            colliders.RaycastAll(p, -Vector3.UnitY, s.Depth + 0.05f, hits);
            float last = float.MaxValue;
            foreach (var (distance, normal) in hits)
            {
                float y = p.Y - distance;
                if (last - y < 0.05f) continue; // the same floor from two colliders
                last = y;
                if (normal.Y < minUp) continue; // a wall or a steep roof
                if (colliders.Overlaps(new Vector3(p.X, y + lift + boxSize.Y * 0.5f, p.Z), boxSize)) continue;

                float cost = 1f;
                bool inArea = false;
                var floor = new Vector3(p.X, y, p.Z);
                foreach (var area in areas)
                {
                    if (!area.Contains(floor)) continue;
                    if (area.Blocked) { cost = 0; break; }
                    cost = inArea ? MathF.Max(cost, area.Cost) : area.Cost; // overlapping areas: the dearest wins
                    inArea = true;
                }
                if (cost > 0) spans.Add(new Span { Y = y, Cost = cost, Poly = -1 });
            }
        }
        first[^1] = spans.Count;
        return (first, spans.ToArray());
    }

    void StartJob(ScanJob job)
    {
        _job = job;
        job.Task = Task.Run(() => job.Run());
    }

    void CancelJob()
    {
        _job?.Cancel.Cancel();
        _job = null;
    }

    /// <summary>Takes in a background scan that has finished.</summary>
    void TakeFinishedJob()
    {
        if (_job is not { Task.IsCompleted: true } job) return;
        _job = null;
        if (job.Task.IsFaulted)
        {
            Log.Error($"Nav mesh '{Entity.Name}': building failed: {job.Task.Exception?.GetBaseException().Message}");
            return;
        }
        if (!job.Task.IsCanceled) Install(job);
    }

    /// <summary>Puts scanned floors in: a whole new mesh, or the tiles of the one there is.</summary>
    void Install(ScanJob job)
    {
        if (job.Full)
        {
            InstallFull(job.Layout, job.Results, job.Sources);
            TilesScanned += job.Tiles.Length;
            LoadedFromBake = false;
            Built?.Invoke();
            return;
        }
        if (!_built || job.Layout != _layout) return; // the settings changed meanwhile: a full build is on its way
        for (int i = 0; i < job.Tiles.Length; i++)
        {
            var t = _tiles[job.Tiles[i]];
            (t.First, t.Spans) = job.Results[i];
        }
        _builtFrom = job.Sources;
        TilesScanned += job.Tiles.Length;
        Rebuild(job.Tiles.ToHashSet());
    }

    Layout? _layout;

    void InstallFull(Layout layout, (int[] First, Span[] Spans)[] tiles, HashSet<NavSource> sources)
    {
        _layout = layout;
        _builtSettings = layout.Settings;
        _builtFrom = sources;
        (_origin, _cell, _tileCells, _cellsX, _cellsZ) = (layout.Origin, layout.Cell, layout.TileCells, layout.CellsX, layout.CellsZ);
        (_tilesX, _tilesZ) = (layout.TilesX, layout.TilesZ);
        _tiles = new Tile[layout.Tiles];
        for (int i = 0; i < _tiles.Length; i++)
        {
            var (x0, z0, w, d) = layout.Tile(i);
            _tiles[i] = new Tile(x0, z0, w, d) { First = tiles[i].First, Spans = tiles[i].Spans };
        }
        _polys.Clear();
        _freePolys.Clear();
        _polyCount = 0;
        _carved.Clear();
        CollectCarvers(_carvers);
        foreach (var o in _carvers) _carved[o.Obstacle] = o.Footprint;
        _built = true; // before linking: links look for the floors under their ends
        Rebuild(Enumerable.Range(0, _tiles.Length).ToHashSet());
    }

    static int[] AllTiles(Layout layout) => Enumerable.Range(0, layout.Tiles).ToArray();

    // ---------------------------------------------------------------- building

    /// <summary>
    /// Builds the whole mesh now, on this thread: from the baked file when it fits (rescanning only what changed since),
    /// otherwise by scanning everything. Queries build on their own (in the background with <see cref="BuildInBackground"/>).
    /// </summary>
    public void Build()
    {
        CancelJob();
        _dirty = _lookForChanges = false;
        if (TryLoadBaked(out var stale))
        {
            if (stale.Length > 0) RunNow(Capture(_layout!, stale, full: false));
            return;
        }
        var layout = CurrentLayout();
        RunNow(Capture(layout, AllTiles(layout), full: true));
    }

    void RunNow(ScanJob job)
    {
        job.Run();
        Install(job);
    }

    /// <summary>Starts a full build the way the settings say: from the baked file, in the background or right now.</summary>
    void StartBuild()
    {
        if (!BuildInBackground)
        {
            Build();
            return;
        }
        CancelJob();
        _dirty = _lookForChanges = false;
        if (TryLoadBaked(out var stale))
        {
            if (stale.Length > 0) StartJob(Capture(_layout!, stale, full: false));
            return;
        }
        var layout = CurrentLayout();
        StartJob(Capture(layout, AllTiles(layout), full: true));
    }

    /// <summary>Waits for a background build to finish and takes it in (behind a loading screen, say).</summary>
    public void WaitForBuild()
    {
        EnsureUpToDate();
        while (_job is { } job)
        {
            try { job.Task?.Wait(); }
            catch (AggregateException) { }
            EnsureUpToDate();
        }
    }

    /// <summary>The tiles around sources that were added, removed or changed.</summary>
    static int[] TilesAround(Layout layout, HashSet<NavSource> now, HashSet<NavSource> before, float radius)
    {
        var tiles = new HashSet<int>();
        float reach = radius + layout.Cell;
        var corner = new Vector2(layout.Origin.X, layout.Origin.Z);
        void Mark(NavSource s)
        {
            Vector2 min = (s.Min - corner - new Vector2(reach)) / layout.Cell, max = (s.Max - corner + new Vector2(reach)) / layout.Cell;
            int x0 = Math.Max(0, (int)MathF.Floor(min.X)), x1 = Math.Min(layout.CellsX - 1, (int)MathF.Floor(max.X));
            int z0 = Math.Max(0, (int)MathF.Floor(min.Y)), z1 = Math.Min(layout.CellsZ - 1, (int)MathF.Floor(max.Y));
            if (x0 > x1 || z0 > z1) return;
            for (int tz = z0 / layout.TileCells; tz <= z1 / layout.TileCells; tz++)
            for (int tx = x0 / layout.TileCells; tx <= x1 / layout.TileCells; tx++)
                tiles.Add(tz * layout.TilesX + tx);
        }
        foreach (var s in now) if (!before.Contains(s)) Mark(s);
        foreach (var s in before) if (!now.Contains(s)) Mark(s);
        return tiles.Order().ToArray();
    }

    /// <summary>Rescans the tiles around colliders and areas that were added, removed or changed since the last look.</summary>
    void ScanChanges()
    {
        if (SettingsHash() != _builtSettings)
        {
            StartBuild();
            return;
        }
        NavSources.Collect(Scene, _sources, skipObstacles: true);
        if (_sources.SetEquals(_builtFrom)) return;
        var stale = TilesAround(_layout!, _sources, _builtFrom, AgentRadius);
        if (stale.Length == 0)
        {
            (_builtFrom, _sources) = (_sources, _builtFrom);
            return;
        }
        var job = Capture(_layout!, stale, full: false);
        if (BuildInBackground) StartJob(job);
        else RunNow(job);
    }

    // ---------------------------------------------------------------- baked files

    /// <summary>The file extension of baked nav meshes.</summary>
    public const string Extension = ".navmesh";

    const int FileVersion = 1;
    static ReadOnlySpan<byte> Magic => "EPHIRNAV"u8;

    /// <summary>
    /// Scans the whole box in the background and gives back the contents of a <c>.navmesh</c> file for <see cref="Data"/>.
    /// Call on the main thread: the colliders are copied first.
    /// </summary>
    public Task<byte[]> BakeAsync(Action<float>? progress = null, CancellationToken cancel = default)
    {
        var layout = CurrentLayout();
        var job = Capture(layout, AllTiles(layout), full: true);
        var settings = BakedSettings();
        return Task.Run(() =>
        {
            job.Run(cancel, progress);
            return Write(layout, settings, job.Sources, job.Results);
        }, cancel);
    }

    /// <summary>The settings a baked file must have been made with, exactly.</summary>
    float[] BakedSettings() =>
    [
        Origin.X, Origin.Y, Origin.Z, Size.X, Size.Y, Size.Z, CellSize, TileSize, AgentRadius, AgentHeight, StepHeight, MaxSlope,
        BitConverter.Int32BitsToSingle(LayerMask),
    ];

    static byte[] Write(Layout layout, float[] settings, HashSet<NavSource> sources, (int[] First, Span[] Spans)[] tiles)
    {
        using var memory = new MemoryStream();
        memory.Write(Magic);
        using (var zip = new ZLibStream(memory, CompressionLevel.Optimal, leaveOpen: true))
        using (var w = new BinaryWriter(zip))
        {
            w.Write(FileVersion);
            w.Write(settings.Length);
            foreach (var f in settings) w.Write(f);
            w.Write(layout.CellsX);
            w.Write(layout.CellsZ);
            w.Write(sources.Count);
            foreach (var s in sources.OrderBy(s => s.Hash))
            {
                w.Write(s.Hash);
                w.Write(s.Min.X);
                w.Write(s.Min.Y);
                w.Write(s.Max.X);
                w.Write(s.Max.Y);
            }
            w.Write(tiles.Length);
            foreach (var (first, spans) in tiles)
            {
                w.Write(first.Length - 1);
                for (int i = 0; i + 1 < first.Length; i++) w.Write((byte)Math.Min(255, first[i + 1] - first[i]));
                w.Write(spans.Length);
                foreach (var s in spans)
                {
                    w.Write(s.Y);
                    w.Write(s.Cost);
                }
            }
        }
        return memory.ToArray();
    }

    string _bakeProblem = "";

    /// <summary>Puts in the floors from the baked file when it was made with these settings; <paramref name="stale"/>: tiles to rescan.</summary>
    bool TryLoadBaked(out int[] stale)
    {
        stale = [];
        if (Data.Length == 0) return false;
        string problem;
        try
        {
            if (!Assets.Exists(Data)) problem = "the file is missing";
            else if (Read(Assets.ReadBytes(Data), out problem) is { } baked)
            {
                var layout = CurrentLayout();
                if (baked.Tiles.Length != layout.Tiles || baked.CellsX != layout.CellsX || baked.CellsZ != layout.CellsZ)
                    problem = "its tiles don't match";
                else
                {
                    InstallFull(layout, baked.Tiles, baked.Sources);
                    LoadedFromBake = true;
                    _bakeProblem = "";
                    // What changed since baking is scanned again; the rest is taken as it is.
                    var now = new HashSet<NavSource>();
                    NavSources.Collect(Scene, now, skipObstacles: true);
                    stale = TilesAround(layout, now, baked.Sources, AgentRadius);
                    Built?.Invoke();
                    return true;
                }
            }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or EndOfStreamException)
        {
            problem = e.Message;
        }
        if (problem != _bakeProblem) Log.Warn($"Nav mesh '{Entity.Name}': not using {Data} ({problem}); building it instead. Bake it again.");
        _bakeProblem = problem;
        return false;
    }

    sealed record BakedFile(int CellsX, int CellsZ, HashSet<NavSource> Sources, (int[] First, Span[] Spans)[] Tiles);

    BakedFile? Read(byte[] bytes, out string problem)
    {
        problem = "";
        if (bytes.Length < Magic.Length || !bytes.AsSpan(0, Magic.Length).SequenceEqual(Magic))
        {
            problem = "not a nav mesh file";
            return null;
        }
        using var zip = new ZLibStream(new MemoryStream(bytes, Magic.Length, bytes.Length - Magic.Length), CompressionMode.Decompress);
        using var r = new BinaryReader(zip);
        if (r.ReadInt32() != FileVersion)
        {
            problem = "made by another version";
            return null;
        }
        var expected = BakedSettings();
        int count = r.ReadInt32();
        var settings = new float[count];
        for (int i = 0; i < count; i++) settings[i] = r.ReadSingle();
        if (!settings.AsSpan().SequenceEqual(expected))
        {
            problem = "the nav mesh's settings or place changed since it was baked";
            return null;
        }
        int cellsX = r.ReadInt32(), cellsZ = r.ReadInt32();
        var sources = new HashSet<NavSource>();
        for (int i = r.ReadInt32(); i > 0; i--)
            sources.Add(new NavSource(r.ReadInt32(), new Vector2(r.ReadSingle(), r.ReadSingle()), new Vector2(r.ReadSingle(), r.ReadSingle())));
        var tiles = new (int[], Span[])[r.ReadInt32()];
        for (int t = 0; t < tiles.Length; t++)
        {
            int columns = r.ReadInt32();
            var first = new int[columns + 1];
            for (int i = 0; i < columns; i++) first[i + 1] = first[i] + r.ReadByte();
            var spans = new Span[r.ReadInt32()];
            if (spans.Length != first[^1]) throw new InvalidDataException("the file is damaged");
            for (int i = 0; i < spans.Length; i++) spans[i] = new Span { Y = r.ReadSingle(), Cost = r.ReadSingle(), Poly = -1 };
            tiles[t] = (first, spans);
        }
        return new BakedFile(cellsX, cellsZ, sources, tiles);
    }
}
