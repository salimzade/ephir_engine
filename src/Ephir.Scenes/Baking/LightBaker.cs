using System.Numerics;
using Ephir.Graphics;
using Ephir.Scenes.Components;
using Ephir.Scenes.Rendering;

namespace Ephir.Scenes.Baking;

/// <summary>Works out the light of a <see cref="BakedLight"/>. Needs no GPU.</summary>
public sealed class LightBaker
{
    sealed record Source(Guid Entity, Matrix4x4 World, MeshData Mesh, (int Material, bool Blended)[] Parts);

    /// <summary>A picture to load: a file in Assets, or one inside a model.</summary>
    readonly record struct Picture(string Path, ModelData? Model, int Index);

    readonly List<Source> _objects = [];
    readonly List<(BakeMaterial Material, Picture? Picture)> _materials = [];
    readonly List<(GpuLight, bool)> _lights = [];
    EnvironmentState _environment = new();
    bool _fromSky;
    string _panorama = "";
    float _skyScale, _skyTurn;
    float _detail, _probeSpacing;
    int _samples, _bounces;

    LightBaker() { }

    /// <summary>Nothing on a renderer's entity or those above it could move it: no scripts, bodies or animations.</summary>
    public static bool StandsStill(MeshRenderer renderer)
    {
        for (var e = renderer.Entity; e is not null; e = e.Parent)
            foreach (var c in e.Components)
                if (c is not (Transform or MeshRenderer or Light or ReflectionProbe or BakedLight or SceneEnvironment or PostProcessing or Audio.AudioSource)
                    && !(c.GetType().Assembly.GetName().Name!.StartsWith("Ephir.", StringComparison.Ordinal) && c.GetType().Name.EndsWith("Collider", StringComparison.Ordinal))) return false;
        return true;
    }

    /// <summary>How many renderers the light will be baked into.</summary>
    public int ObjectCount => _objects.Count;

    /// <summary>Takes down what the scene looks like now. Call it on the thread that runs the scene; <see cref="Bake"/> can run on another.</summary>
    /// <exception cref="InvalidOperationException">There is nothing to bake; the message says why.</exception>
    public static LightBaker Prepare(Scene scene, BakedLight settings)
    {
        var baker = new LightBaker
        {
            _detail = Math.Clamp(settings.Detail, 0.1f, 64), _samples = Math.Clamp(settings.Samples, 1, 4096),
            _bounces = Math.Clamp(settings.Bounces, 1, 16), _probeSpacing = Math.Max(settings.ProbeSpacing, 0.1f),
        };
        foreach (var r in scene.ComponentsOf<MeshRenderer>())
        {
            if (!r.IsActive || r.IsRemoved || !r.Static || r.Source is not { } source || source.Model.SkinOf(source.Model.Meshes.IndexOf(source.Mesh)) is not null) continue;
            var over = Materials.Pick(r.OwnOrNull, r.Material);
            var parts = source.Mesh.Parts.Select(p => baker.Add(source.Model, string.IsNullOrEmpty(r.Model) ? "" : r.Model, p, over, r.Tint)).ToArray();
            baker._objects.Add(new Source(r.Entity.Id, r.Transform.WorldMatrix, source.Mesh, parts));
        }
        if (baker._objects.Count == 0) throw new InvalidOperationException("No mesh stands still: turn on Static on the mesh renderers of walls, floors and furniture.");

        bool any = false;
        foreach (var light in scene.ComponentsOf<Light>())
        {
            any = true;
            if (light.IsActive && !light.IsRemoved && light.Baking != LightBaking.Realtime && LightSet.Convert(light) is { } gpu)
                baker._lights.Add((gpu, light.Baking == LightBaking.Baked));
        }
        if (!any) baker._lights.Add((LightSet.DefaultSun, false));

        baker._environment.Collect(scene, scene.MainCamera?.Background ?? Color.Black, perspective: true, textures: null);
        if (scene.ComponentsOf<SceneEnvironment>().FirstOrDefault(e => e.IsActive && !e.IsRemoved) is { } env && env.Ambient == AmbientType.Sky && env.Sky != SkyType.Background)
        {
            baker._fromSky = true;
            baker._skyScale = MathF.Max(env.SkyBrightness, 0) * MathF.Max(env.AmbientIntensity, 0);
            if (env.Sky == SkyType.Panorama) (baker._panorama, baker._skyTurn) = (env.Panorama, env.SkyRotation / 360f);
        }
        return baker;
    }

    (int, bool) Add(ModelData model, string path, MeshPart part, Material? over, Color tint)
    {
        var own = part.Material >= 0 && part.Material < model.Materials.Count ? model.Materials[part.Material] : new ModelMaterial { Name = "Default" };
        var sum = Vector4.Zero;
        foreach (var v in part.Vertices) sum += v.Color;
        var color = (part.Vertices.Length > 0 ? sum / part.Vertices.Length : Vector4.One) * new Vector4(tint.R, tint.G, tint.B, tint.A);
        var result = new BakeMaterial { DoubleSided = own.DoubleSided };
        Picture? picture = own.BaseColorTexture >= 0 && own.BaseColorTexture < model.Textures.Count ? new Picture(path, model, own.BaseColorTexture) : null;
        bool blended = own.AlphaMode == MaterialAlphaMode.Blend;
        if (over is null || over.Texture.Length == 0)
        {
            color *= own.BaseColor;
            (result.Uv, result.Emissive) = (own.UvTransform, own.Emissive);
            result.Cutoff = own.AlphaMode == MaterialAlphaMode.Mask ? own.AlphaCutoff : 0;
        }
        else (picture, result.DoubleSided) = (new Picture(over.Texture, null, 0), false);
        if (over is not null)
        {
            color *= new Vector4(over.Color.R, over.Color.G, over.Color.B, over.Color.A);
            result.Uv *= Matrix3x2.CreateScale(over.Tiling) * Matrix3x2.CreateTranslation(over.Offset);
            result.Emissive += new Vector3(over.Emissive.R, over.Emissive.G, over.Emissive.B);
            result.DoubleSided |= over.DoubleSided;
            result.Cutoff = over.Blend == MaterialBlend.Cutout ? over.AlphaCutoff : 0;
            blended = over.Blend is MaterialBlend.Transparent or MaterialBlend.Additive;
        }
        (result.Color, result.Alpha) = (new Vector3(color.X, color.Y, color.Z), color.W);
        _materials.Add((result, picture));
        return (_materials.Count - 1, blended);
    }

    /// <summary>A place on a surface, and the light found there.</summary>
    struct Spot
    {
        public Vector3 Point, Normal;
        public Vector3 Soft, Hard;
        public bool Found;
    }

    /// <summary>A part's share of an object's work.</summary>
    sealed class Work
    {
        public required Source Object;
        public Vector3[][] Points = [];
        public Vector3[][] Normals = [];
        public List<LightmapChart> Charts = [];
        /// <summary>For each triangle of <see cref="Charts"/>: the part and its first index.</summary>
        public (int Part, int First)[] Triangles = [];
        public Spot[][] Spots = [];
        /// <summary>Close vertices are worked out together, by where they are and which way they face.</summary>
        public Dictionary<(int, int, int, int), int>? Cells;
    }

    /// <summary>The whole work, on all cores but one.</summary>
    /// <param name="progress">Told how far it is, 0 to 1, from any thread.</param>
    /// <returns>The contents of a <c>.light</c> file for <see cref="BakedLight.Data"/>.</returns>
    public byte[] Bake(Action<float>? progress = null, CancellationToken cancel = default) => Run(progress, cancel).ToBytes();

    internal BakedLightData Run(Action<float>? progress = null, CancellationToken cancel = default)
    {
        var options = new ParallelOptions { CancellationToken = cancel, MaxDegreeOfParallelism = Math.Max(Environment.ProcessorCount - 1, 1) };
        progress?.Invoke(0);
        LoadPictures(options);
        var works = new Work[_objects.Count];
        Parallel.For(0, works.Length, options, i => works[i] = Place(_objects[i]));
        var world = Triangles(works);
        cancel.ThrowIfCancellationRequested();
        world.Build();
        var tracer = new PathTracer(world, _bounces);
        progress?.Invoke(0.03f);

        // Which way each object takes its light.
        double pixels = 0;
        foreach (var w in works) pixels += Area(w) * _detail * _detail;
        // Pages have 16 numbers: a big place gets bigger ones, and a huge one fewer pixels.
        int pageSize = pixels > 6e6 ? 4096 : pixels > 1.5e6 ? 2048 : 1024;
        float detail = _detail;
        int pages;
        while (true)
        {
            Parallel.ForEach(works, options, w => Divide(w, detail, pageSize));
            pages = LightmapCharts.Pack(works.SelectMany(w => w.Charts).ToList(), pageSize);
            if (pages <= BakedLightData.MaxPages) break;
            detail *= 0.8f;
        }
        cancel.ThrowIfCancellationRequested();

        var probes = ProbeGrid(world);
        var all = works.SelectMany(w => w.Spots).Where(s => s.Length > 0).ToArray();
        long total = all.Sum(s => (long)s.Length) + probes.Values.Length / 3, done = 0;
        int shown = 0;
        void Advance(int count)
        {
            long now = Interlocked.Add(ref done, count);
            int percent = (int)(now * 100 / Math.Max(total, 1));
            if (percent > Interlocked.Exchange(ref shown, Math.Max(percent, shown))) progress?.Invoke(0.05f + 0.9f * percent / 100);
        }
        // In small pieces from everywhere, so that all cores stay busy to the end.
        const int piece = 64;
        var pieces = all.SelectMany((spots, k) => Enumerable.Range(0, (spots.Length + piece - 1) / piece).Select(i => (k, i * piece))).ToArray();
        bool anyBaked = world.Lights.Any(l => l.Baked);
        Parallel.ForEach(System.Collections.Concurrent.Partitioner.Create(pieces, loadBalance: true), options, job =>
        {
            var spots = all[job.k];
            int end = Math.Min(job.Item2 + piece, spots.Length);
            for (int i = job.Item2; i < end; i++)
            {
                ref var s = ref spots[i];
                if (s.Normal == default) continue;
                uint seed = (uint)(job.k * 7919 + i);
                if (tracer.Soft(s.Point, s.Normal, _samples, seed) is { } soft) (s.Soft, s.Found) = (soft, true);
                if (anyBaked) s.Hard = Hard(tracer, s, detail, seed);
            }
            Advance(end - job.Item2);
        });
        Trace(probes, tracer, options, Advance);

        var maps = new uint[pages][];
        for (int i = 0; i < pages; i++) maps[i] = new uint[pageSize * pageSize];
        var objects = new BakedObject[works.Length];
        Parallel.For(0, works.Length, options, i => objects[i] = Finish(works[i], detail, pageSize, maps));
        progress?.Invoke(1);
        return new BakedLightData { PageSize = pageSize, Pages = maps, Objects = objects, Probes = probes };
    }

    // ---------------------------------------------------------------- what is there

    void LoadPictures(ParallelOptions options)
    {
        const int size = 512; // light from a wall is a mix of all of it
        var loaded = new System.Collections.Concurrent.ConcurrentDictionary<Picture, (Vector4[], int, int)?>();
        var pictures = _materials.Where(m => m.Picture is not null).Select(m => m.Picture!.Value).Distinct().ToArray();
        // Big ones take a quarter of a gigabyte each while they are read.
        Parallel.ForEach(pictures, new ParallelOptions { CancellationToken = options.CancellationToken, MaxDegreeOfParallelism = 3 }, p =>
        {
            try
            {
                var settings = new TextureImportSettings { MaxSize = size };
                ImportedTexture? image = null;
                if (p.Model is null) image = TextureImporter.Import(Assets.ReadBytes(p.Path), settings, canCompress: false);
                else if (p.Model.Textures[p.Index].Encoded is { } file)
                    image = TextureImporter.LoadEmbedded(p.Path.Length > 0 ? AssetDatabase.IdOf(p.Path) : null, 10000 + p.Index, file, settings, canCompress: false);
                loaded[p] = image is null ? null : (Linear(image.Levels[0]), image.Width, image.Height);
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                Log.Warn($"Baking: a picture of {p.Path} could not be read: {e.Message}");
                loaded[p] = null;
            }
        });
        foreach (var (material, picture) in _materials)
            if (picture is { } p && loaded[p] is var (pixels, width, height)) (material.Image, material.Width, material.Height) = (pixels, width, height);
    }

    static Vector4[] Linear(byte[] rgba)
    {
        var table = Enumerable.Range(0, 256).Select(i => Color.FromSrgb((byte)i, 0, 0).R).ToArray();
        var result = new Vector4[rgba.Length / 4];
        for (int i = 0; i < result.Length; i++) result[i] = new Vector4(table[rgba[i * 4]], table[rgba[i * 4 + 1]], table[rgba[i * 4 + 2]], rgba[i * 4 + 3] / 255f);
        return result;
    }

    /// <summary>Puts an object's vertices into the world.</summary>
    static Work Place(Source o)
    {
        Matrix4x4.Invert(o.World, out var inverse);
        var turn = Matrix4x4.Transpose(inverse);
        var points = new Vector3[o.Mesh.Parts.Count][];
        var normals = new Vector3[points.Length][];
        for (int p = 0; p < points.Length; p++)
        {
            var vertices = o.Mesh.Parts[p].Vertices;
            (points[p], normals[p]) = (new Vector3[vertices.Length], new Vector3[vertices.Length]);
            for (int i = 0; i < vertices.Length; i++)
            {
                points[p][i] = Vector3.Transform(vertices[i].Position, o.World);
                var n = Vector3.TransformNormal(vertices[i].Normal, turn);
                normals[p][i] = n.LengthSquared() > 1e-20f ? Vector3.Normalize(n) : Vector3.UnitY;
            }
        }
        return new Work { Object = o, Points = points, Normals = normals };
    }

    BakeWorld Triangles(Work[] works)
    {
        int count = works.Sum(w => w.Object.Mesh.Parts.Where((_, p) => !w.Object.Parts[p].Blended).Sum(p => p.Indices.Length));
        var corners = new Vector3[count];
        var uvs = new Vector2[count];
        var materials = new int[count / 3];
        int next = 0;
        foreach (var w in works)
        {
            bool mirrored = w.Object.World.GetDeterminant() < 0;
            for (int p = 0; p < w.Points.Length; p++)
            {
                if (w.Object.Parts[p].Blended) continue; // light goes through
                var part = w.Object.Mesh.Parts[p];
                for (int i = 0; i + 2 < part.Indices.Length; i += 3)
                {
                    materials[next / 3] = w.Object.Parts[p].Material;
                    for (int k = 0; k < 3; k++)
                    {
                        uint v = part.Indices[i + (mirrored ? 2 - k : k)];
                        (corners[next], uvs[next]) = (w.Points[p][v], part.Vertices[v].Uv);
                        next++;
                    }
                }
            }
        }
        var sky = Sky(out var sun);
        return new BakeWorld
        {
            Corners = corners, Uvs = uvs, Materials = materials, Palette = _materials.Select(m => m.Material).ToArray(),
            Lights = sun is { } s ? [.. _lights, (s, true)] : [.. _lights], Sky = sky,
        };
    }

    /// <summary>
    /// Takes the sun out of a panorama, as a light of its own: it is so small that hardly any ray would find it, and those
    /// few would leave bright blotches.
    /// </summary>
    /// <param name="turn">How far the panorama is turned, in turns.</param>
    internal static GpuLight? TakeSun(Vector3[] pixels, int width, int height, float turn)
    {
        static float Bright(Vector3 c) => MathF.Max(c.X, MathF.Max(c.Y, c.Z));
        float Angle(int row) => (row + 0.5f) / height * MathF.PI;
        Vector3 Way(int i)
        {
            var (sin, cos) = MathF.SinCos(Angle(i / width));
            var (east, north) = MathF.SinCos(((i % width + 0.5f) / width - 0.5f - turn) * MathF.Tau);
            return new Vector3(east * sin, cos, -north * sin);
        }
        int brightest = 0;
        for (int i = 0; i < pixels.Length; i++)
            if (Bright(pixels[i]) > Bright(pixels[brightest])) brightest = i;
        // The middle one, not the average: a sun may be brighter than all the rest together.
        var sorted = pixels.Select(Bright).Order().ToArray();
        float most = MathF.Max(sorted[sorted.Length / 2] * 3, 1e-4f);
        if (Bright(pixels[brightest]) < most * 2) return null;

        // What is brighter than the rest of the sky within 15 degrees of it.
        var middle = Way(brightest);
        Vector3 light = default, way = default;
        for (int i = 0; i < pixels.Length; i++)
        {
            float b = Bright(pixels[i]);
            var d = Way(i);
            if (b <= most || Vector3.Dot(d, middle) < 0.966f) continue;
            var extra = pixels[i] * (1 - most / b);
            float share = MathF.Sin(Angle(i / width)) * MathF.Tau * MathF.PI / (width * height); // of all directions, as an angle
            (light, way) = (light + extra * (share / MathF.PI), way + d * (Bright(extra) * share));
            pixels[i] -= extra;
        }
        return new GpuLight { Direction = new Vector4(-Vector3.Normalize(way), (float)LightType.Directional), Color = new Vector4(light, 0) };
    }

    Func<Vector3, Vector3> Sky(out GpuLight? sun)
    {
        sun = null;
        float scale = _skyScale;
        if (_fromSky && _panorama.Length > 0)
        {
            try
            {
                var file = Assets.ReadBytes(_panorama);
                Vector3[] pixels;
                int width, height;
                if (_panorama.EndsWith(HdrImage.Extension, StringComparison.OrdinalIgnoreCase))
                {
                    var image = HdrImage.Parse(file, 256);
                    (width, height) = (image.Width, image.Height);
                    pixels = new Vector3[width * height];
                    for (int i = 0; i < pixels.Length; i++) pixels[i] = new Vector3((float)image.Levels[0][i * 4], (float)image.Levels[0][i * 4 + 1], (float)image.Levels[0][i * 4 + 2]);
                }
                else
                {
                    var image = TextureImporter.Import(file, new TextureImportSettings { MaxSize = 256 }, canCompress: false);
                    (width, height) = (image.Width, image.Height);
                    pixels = Linear(image.Levels[0]).Select(p => new Vector3(p.X, p.Y, p.Z)).ToArray();
                }
                float turn = _skyTurn;
                sun = TakeSun(pixels, width, height, turn);
                if (sun is { } s) sun = s with { Color = s.Color * scale };
                return d =>
                {
                    float u = MathF.Atan2(d.X, -d.Z) / MathF.Tau + 0.5f + turn, v = MathF.Acos(Math.Clamp(d.Y, -1, 1)) / MathF.PI;
                    return pixels[Math.Min((int)(v * height), height - 1) * width + Math.Min((int)((u - MathF.Floor(u)) * width), width - 1)] * scale;
                };
            }
            catch (Exception e) { Log.Warn($"Baking: the panorama {_panorama} could not be read: {e.Message}"); }
        }
        else if (_fromSky)
        {
            var gradient = _environment.Gradient;
            return d => gradient.At(d.Y) * scale;
        }
        // Gives what faces up and down the same light as without baking.
        Vector3 even = (_environment.AmbientSky + _environment.AmbientGround) * 0.5f, up = (_environment.AmbientSky - _environment.AmbientGround) * 0.75f;
        return d => Vector3.Max(even + up * d.Y, Vector3.Zero);
    }

    // ---------------------------------------------------------------- where to look

    static double Area(Work w)
    {
        double area = 0;
        for (int p = 0; p < w.Points.Length; p++)
        {
            if (w.Object.Parts[p].Blended) continue;
            var (indices, points) = (w.Object.Mesh.Parts[p].Indices, w.Points[p]);
            for (int i = 0; i + 2 < indices.Length; i += 3)
                area += Vector3.Cross(points[indices[i + 1]] - points[indices[i]], points[indices[i + 2]] - points[indices[i]]).Length() * 0.5;
        }
        return area;
    }

    /// <summary>Decides where the light on an object is looked at: in pixels of a lightmap, or at the vertices when they are close enough together.</summary>
    static void Divide(Work w, float detail, int pageSize)
    {
        (w.Charts, w.Spots, w.Cells) = ([], [], null);
        double pixels = Area(w) * detail * detail;
        int vertices = w.Points.Where((_, p) => !w.Object.Parts[p].Blended).Sum(p => p.Length);
        if (pixels < 48 || vertices == 0) return; // a small thing: the probes will do
        if (vertices > 200 && vertices > pixels * 0.5)
        {
            Gather(w, 1 / detail);
            return;
        }

        var triangles = new List<(int, int)>();
        var corners = new List<Vector3>();
        for (int p = 0; p < w.Points.Length; p++)
        {
            if (w.Object.Parts[p].Blended) continue;
            var indices = w.Object.Mesh.Parts[p].Indices;
            for (int i = 0; i + 2 < indices.Length; i += 3)
            {
                triangles.Add((p, i));
                for (int k = 0; k < 3; k++) corners.Add(w.Points[p][indices[i + k]]);
            }
        }
        w.Triangles = [.. triangles];
        w.Charts = LightmapCharts.Cut([.. corners], detail, pageSize);
        w.Spots = new Spot[w.Charts.Count][];
        for (int c = 0; c < w.Charts.Count; c++)
        {
            var chart = w.Charts[c];
            var spots = new Spot[chart.Width * chart.Height];
            var closest = new float[spots.Length];
            Array.Fill(closest, 1.5f); // as far as smooth reading goes from inside of a triangle
            for (int t = 0; t < chart.Triangles.Length; t++)
            {
                var (p, first) = w.Triangles[chart.Triangles[t]];
                var indices = w.Object.Mesh.Parts[p].Indices;
                uint i0 = indices[first], i1 = indices[first + 1], i2 = indices[first + 2];
                foreach (var (x, y) in LightmapCharts.Pixels(chart, t, 2))
                {
                    var (at, distance) = LightmapCharts.Closest(new Vector2(x + 0.5f, y + 0.5f), chart.Corners[t * 3], chart.Corners[t * 3 + 1], chart.Corners[t * 3 + 2]);
                    int k = y * chart.Width + x;
                    if (distance >= closest[k]) continue;
                    closest[k] = distance;
                    var n = w.Normals[p][i0] * at.X + w.Normals[p][i1] * at.Y + w.Normals[p][i2] * at.Z;
                    // A little inside: at the very edge a ray may slip out between two walls.
                    at = Vector3.Lerp(at, new Vector3(1 / 3f), 0.01f);
                    spots[k].Point = w.Points[p][i0] * at.X + w.Points[p][i1] * at.Y + w.Points[p][i2] * at.Z;
                    spots[k].Normal = n.LengthSquared() > 1e-12f ? Vector3.Normalize(n) : Vector3.UnitY;
                }
            }
            w.Spots[c] = spots;
        }
    }

    static (int, int, int, int) Cell(Vector3 p, int side, float size) => ((int)MathF.Floor(p.X / size), (int)MathF.Floor(p.Y / size), (int)MathF.Floor(p.Z / size), side);

    static int Side(Vector3 n)
    {
        var a = Vector3.Abs(n);
        return a.X >= a.Y && a.X >= a.Z ? n.X > 0 ? 0 : 1 : a.Y >= a.Z ? n.Y > 0 ? 2 : 3 : n.Z > 0 ? 4 : 5;
    }

    static void Gather(Work w, float size)
    {
        // The vertex nearest to the middle of those in each cell stands for them.
        var sums = new Dictionary<(int, int, int, int), (Vector3 Sum, int Count, int Part, int Vertex, float Distance)>();
        void Each(Action<(int, int, int, int), int, int> action)
        {
            for (int p = 0; p < w.Points.Length; p++)
            {
                if (w.Object.Parts[p].Blended) continue;
                for (int i = 0; i < w.Points[p].Length; i++) action(Cell(w.Points[p][i], Side(w.Normals[p][i]), size), p, i);
            }
        }
        Each((cell, p, i) =>
        {
            (Vector3 Sum, int Count, int Part, int Vertex, float Distance) s = sums.GetValueOrDefault(cell, (Vector3.Zero, 0, 0, 0, float.MaxValue));
            sums[cell] = s with { Sum = s.Sum + w.Points[p][i], Count = s.Count + 1 };
        });
        Each((cell, p, i) =>
        {
            var s = sums[cell];
            float d = Vector3.DistanceSquared(s.Sum / s.Count, w.Points[p][i]);
            if (d < s.Distance) sums[cell] = s with { Part = p, Vertex = i, Distance = d };
        });
        w.Cells = new(sums.Count);
        var spots = new Spot[sums.Count];
        foreach (var (cell, s) in sums)
        {
            spots[w.Cells.Count] = new Spot { Point = w.Points[s.Part][s.Vertex], Normal = w.Normals[s.Part][s.Vertex] };
            w.Cells[cell] = w.Cells.Count;
        }
        w.Spots = [spots];
    }

    /// <summary>Light straight from the lamps that are baked, over the whole pixel: its shadows get soft edges.</summary>
    static Vector3 Hard(PathTracer tracer, in Spot s, float detail, uint seed)
    {
        var dice = new Dice(seed);
        var right = Vector3.Normalize(Vector3.Cross(MathF.Abs(s.Normal.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX, s.Normal));
        var up = Vector3.Cross(s.Normal, right);
        Vector3 sum = default;
        for (int k = 0; k < 4; k++)
        {
            float x = ((k & 1) + dice.Next()) * 0.5f - 0.5f, y = ((k >> 1) + dice.Next()) * 0.5f - 0.5f;
            // Not from behind the next wall, where a pixel at the edge sticks out.
            var aside = (right * x + up * y) / detail * 0.9f;
            sum += tracer.Direct(tracer.IsFree(s.Point, s.Normal, aside) ? s.Point + aside : s.Point, s.Normal, onlyBaked: true);
        }
        return sum * 0.25f;
    }

    // ---------------------------------------------------------------- probes

    BakedProbes ProbeGrid(BakeWorld world)
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var p in world.Corners) (min, max) = (Vector3.Min(min, p), Vector3.Max(max, p));
        if (world.Corners.Length == 0) min = max = Vector3.Zero;
        float spacing = _probeSpacing;
        int x, y, z;
        while (true)
        {
            var size = (max - min) / spacing;
            (x, y, z) = ((int)MathF.Ceiling(size.X) + 1, (int)MathF.Ceiling(size.Y) + 1, (int)MathF.Ceiling(size.Z) + 1);
            if ((double)x * y * z <= 30000) break;
            spacing *= 1.15f;
        }
        // In the middle of the cells, not in the walls around.
        var middle = (min + max) * 0.5f;
        (x, y, z) = (Math.Max(x - 1, 1), Math.Max(y - 1, 1), Math.Max(z - 1, 1));
        return new BakedProbes
        {
            Origin = middle - new Vector3(x - 1, y - 1, z - 1) * (spacing * 0.5f), Spacing = spacing,
            CountX = x, CountY = y, CountZ = z, Values = new Vector4[x * y * z * 3],
        };
    }

    void Trace(BakedProbes probes, PathTracer tracer, ParallelOptions options, Action<int> advance)
    {
        int count = probes.Values.Length / 3;
        var found = new bool[count];
        (int X, int Y, int Z) Where(int i) => (i % probes.CountX, i / probes.CountX % probes.CountY, i / probes.CountX / probes.CountY);
        Parallel.For(0, count, options, i =>
        {
            var (x, y, z) = Where(i);
            if (tracer.Around(probes.Origin + new Vector3(x, y, z) * probes.Spacing, Math.Max(_samples * 2, 64), (uint)i + 77) is { } light)
                (probes.Values[i * 3], probes.Values[i * 3 + 1], probes.Values[i * 3 + 2], found[i]) = (light.R, light.G, light.B, true);
            advance(1);
        });
        // One inside of a wall takes the light of those next to it.
        for (bool missing = found.Contains(false) && found.Contains(true); missing;)
        {
            missing = false;
            var before = (bool[])found.Clone();
            for (int i = 0; i < count; i++)
            {
                if (before[i]) continue;
                var (x, y, z) = Where(i);
                int near = 0;
                foreach (var (dx, dy, dz) in ((int, int, int)[])[(1, 0, 0), (-1, 0, 0), (0, 1, 0), (0, -1, 0), (0, 0, 1), (0, 0, -1)])
                {
                    if (x + dx < 0 || x + dx >= probes.CountX || y + dy < 0 || y + dy >= probes.CountY || z + dz < 0 || z + dz >= probes.CountZ) continue;
                    int other = ((z + dz) * probes.CountY + y + dy) * probes.CountX + x + dx;
                    if (!before[other]) continue;
                    near++;
                    for (int k = 0; k < 3; k++) probes.Values[i * 3 + k] += probes.Values[other * 3 + k];
                }
                if (near == 0) missing = true;
                else
                {
                    for (int k = 0; k < 3; k++) probes.Values[i * 3 + k] /= near;
                    found[i] = true;
                }
            }
        }
    }

    // ---------------------------------------------------------------- putting it together

    static BakedObject Finish(Work w, float detail, int pageSize, uint[][] pages)
    {
        var parts = new BakedPart?[w.Points.Length];
        if (w.Cells is not null)
            for (int p = 0; p < parts.Length; p++)
            {
                if (w.Object.Parts[p].Blended) continue;
                var values = new uint[w.Points[p].Length];
                int part = p;
                Parallel.For(0, values.Length, i => values[i] = BakedLightData.Pack(Blend(w, w.Points[part][i], w.Normals[part][i], 1 / detail)));
                parts[p] = new BakedPart(values, null, null);
            }
        else if (w.Charts.Count > 0)
        {
            var made = new (Dictionary<(int Chart, uint Vertex), uint> Index, List<uint> Values, List<int> Sources, uint[] Indices)?[parts.Length];
            for (int p = 0; p < parts.Length; p++)
                if (!w.Object.Parts[p].Blended) made[p] = ([], [], [], new uint[w.Object.Mesh.Parts[p].Indices.Length]);
            for (int c = 0; c < w.Charts.Count; c++)
            {
                var chart = w.Charts[c];
                FillGaps(chart, w.Spots[c]);
                var light = Smooth(chart, w.Spots[c], 1 / detail);
                for (int y = 0; y < chart.Height; y++)
                for (int x = 0; x < chart.Width; x++)
                    pages[chart.Page][(chart.Y + y) * pageSize + chart.X + x] = BakedLightData.Pack(light[y * chart.Width + x] + w.Spots[c][y * chart.Width + x].Hard);
                for (int t = 0; t < chart.Triangles.Length; t++)
                {
                    var (p, first) = w.Triangles[chart.Triangles[t]];
                    var m = made[p]!.Value;
                    for (int k = 0; k < 3; k++)
                    {
                        uint vertex = w.Object.Mesh.Parts[p].Indices[first + k];
                        if (!m.Index.TryGetValue((c, vertex), out uint index))
                        {
                            m.Index[(c, vertex)] = index = (uint)m.Values.Count;
                            m.Values.Add(BakedLightData.Place((chart.Corners[t * 3 + k] + new Vector2(chart.X, chart.Y)) / pageSize, chart.Page));
                            m.Sources.Add((int)vertex);
                        }
                        m.Indices[first + k] = index;
                    }
                }
            }
            for (int p = 0; p < parts.Length; p++)
                if (made[p] is { } m) parts[p] = new BakedPart([.. m.Values], [.. m.Sources], m.Indices);
        }
        return new BakedObject(w.Object.Entity, w.Object.World, parts);
    }

    /// <summary>The light at a vertex, from the spots around it that face about the same way.</summary>
    static Vector3 Blend(Work w, Vector3 point, Vector3 normal, float size)
    {
        var (x, y, z, _) = Cell(point, 0, size);
        Vector3 sum = default, any = default;
        float weight = 0, anyWeight = 0;
        for (int axis = 0; axis < 3; axis++)
        {
            int side = axis * 2 + (normal[axis] > 0 ? 0 : 1);
            for (int k = 0; k < 27; k++)
            {
                if (!w.Cells!.TryGetValue((x + k % 3 - 1, y + k / 3 % 3 - 1, z + k / 9 - 1, side), out int i)) continue;
                ref readonly var s = ref w.Spots[0][i];
                if (!s.Found) continue;
                float near = MathF.Exp(-Vector3.DistanceSquared(s.Point, point) / (0.72f * size * size));
                float same = MathF.Max(Vector3.Dot(s.Normal, normal), 0);
                same *= same;
                (any, anyWeight) = (any + (s.Soft + s.Hard) * near, anyWeight + near);
                (sum, weight) = (sum + (s.Soft + s.Hard) * (near * same * same), weight + near * same * same);
            }
        }
        return weight > 1e-4f ? sum / weight : anyWeight > 1e-6f ? any / anyWeight : Vector3.Zero;
    }

    /// <summary>Pixels inside of something, such as the floor under a crate, take the light of those next to them: theirs would show at its edge.</summary>
    static void FillGaps(LightmapChart chart, Spot[] spots)
    {
        int w = chart.Width, h = chart.Height;
        for (int round = 0; round < 64; round++)
        {
            var filled = new List<(int, Vector3, Vector3)>();
            bool missing = false;
            for (int i = 0; i < spots.Length; i++)
            {
                if (spots[i].Found || spots[i].Normal == default) continue;
                missing = true;
                Vector3 soft = default, hard = default;
                int near = 0;
                for (int k = 0; k < 9; k++)
                {
                    int x = i % w + k % 3 - 1, y = i / w + k / 3 - 1;
                    if (x < 0 || y < 0 || x >= w || y >= h || !spots[y * w + x].Found) continue;
                    (soft, hard, near) = (soft + spots[y * w + x].Soft, hard + spots[y * w + x].Hard, near + 1);
                }
                if (near > 0) filled.Add((i, soft / near, hard / near));
            }
            foreach (var (i, soft, hard) in filled) (spots[i].Soft, spots[i].Hard, spots[i].Found) = (soft, hard, true);
            if (!missing || filled.Count == 0) return;
        }
    }

    /// <summary>Takes out the noise of the few rays: each pixel is mixed with those around it on the same surface.</summary>
    static Vector3[] Smooth(LightmapChart chart, Spot[] spots, float pixel)
    {
        var light = spots.Select(s => s.Soft).ToArray();
        ReadOnlySpan<float> shares = [1, 4, 6, 4, 1];
        for (int step = 1; step <= 2; step++)
        {
            var next = new Vector3[light.Length];
            float reach = 1 / (2 * 6.25f * step * step * pixel * pixel);
            for (int y = 0; y < chart.Height; y++)
            for (int x = 0; x < chart.Width; x++)
            {
                int i = y * chart.Width + x;
                if (!spots[i].Found) continue;
                Vector3 sum = default;
                float weight = 0;
                for (int dy = -2; dy <= 2; dy++)
                for (int dx = -2; dx <= 2; dx++)
                {
                    int px = x + dx * step, py = y + dy * step;
                    if (px < 0 || py < 0 || px >= chart.Width || py >= chart.Height) continue;
                    int k = py * chart.Width + px;
                    if (!spots[k].Found) continue;
                    float same = MathF.Max(Vector3.Dot(spots[i].Normal, spots[k].Normal), 0);
                    same *= same;
                    float s = shares[dx + 2] * shares[dy + 2] * same * same * MathF.Exp(-Vector3.DistanceSquared(spots[i].Point, spots[k].Point) * reach);
                    (sum, weight) = (sum + light[k] * s, weight + s);
                }
                next[i] = weight > 0 ? sum / weight : light[i];
            }
            light = next;
        }
        return light;
    }
}
