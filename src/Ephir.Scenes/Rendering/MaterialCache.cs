using System.Text.RegularExpressions;
using Ephir.Graphics;
using Ephir.Render2D;

namespace Ephir.Scenes.Rendering;

/// <summary>A material's shader parameters on the GPU (<c>@group(2)</c>): the parameter struct and the textures.</summary>
sealed class MaterialBindings : IDisposable
{
    readonly GraphicsDevice _device;
    readonly GpuBuffer? _buffer;
    readonly BindGroupCache _groups = new();

    public MaterialBindings(GraphicsDevice device, MaterialShader shader, Dictionary<uint, Texture2D> textures)
    {
        _device = device;
        Shader = shader;
        Textures = textures;
        if (shader.UniformSize > 0) _buffer = new GpuBuffer(device, BufferKind.Uniform, (ulong)((shader.UniformSize + 15) & ~15), "material parameters");
    }

    public MaterialShader Shader { get; }
    /// <summary>By binding number.</summary>
    public Dictionary<uint, Texture2D> Textures { get; }

    public void Write(Material material) => _buffer?.Write<byte>(Shader.Pack(material));

    public BindGroup For(RenderPipeline pipeline) => _groups.For(pipeline, Create);

    BindGroup Create(RenderPipeline pipeline) => BindGroup.Create(_device, pipeline, 2, Shader.Bindings.Select(b => b.Kind switch
    {
        BindingKind.Uniform => BindingEntry.Buffer(b.Binding, _buffer!),
        BindingKind.Texture => BindingEntry.Texture(b.Binding, Textures[b.Binding]),
        _ => BindingEntry.Sampler(b.Binding, Textures[Shader.SamplerTextures[b.Binding]]),
    }).ToArray());

    public void Dispose()
    {
        _groups.Dispose();
        _buffer?.Dispose();
    }
}

/// <summary>
/// Materials on the GPU: compiles their shaders, uploads their parameters, and follows changes of either. A shader that
/// stops compiling keeps its last working version; one that never worked is drawn in magenta.
/// </summary>
public sealed partial class MaterialCache : IDisposable
{
    /// <summary>What a material is drawn on.</summary>
    enum Use { Meshes, Sprites, Screen }

    /// <summary>A shader file compiled for one <see cref="Use"/>.</summary>
    sealed class Compiled
    {
        public MaterialShaderFile? Tried;
        public ShaderProgram? Program;
        /// <summary>The parameters of <see cref="Program"/>, which may be older than the file.</summary>
        public MaterialShader? Info;
        public string? Error;
    }

    sealed class Entry
    {
        public int Version = -1;
        public long CheckedAt = -1, UsedAt;
        public ShaderProgram? Program;
        public bool Failed;
        public MaterialMaps Maps;
        public MaterialBindings? Bindings;
        /// <summary>For meshes: the material on top of each model material it replaces.</summary>
        public readonly Dictionary<RenderMaterial, RenderMaterial> Meshes = [];
        public SpriteEffect? Effect;
        public ScreenMaterial? Screen;
    }

    readonly GraphicsDevice _device;
    readonly TextureCache _textures;
    readonly Dictionary<(string Path, Use On), Compiled> _shaders = [];
    readonly Dictionary<(Material, Use On), Entry> _entries = [];
    readonly List<IDisposable> _replaced = []; // may still be in the frame being put together
    ShaderProgram? _meshProgram;
    double _lastPoll;
    long _frame;

    internal MaterialCache(GraphicsDevice device, TextureCache textures)
    {
        _device = device;
        _textures = textures;
    }

    /// <summary>The built-in mesh shader.</summary>
    internal ShaderProgram MeshProgram => _meshProgram ??= MeshShader.Compile(_device, "", "meshes", [], out var error)
        ?? throw new InvalidOperationException($"Mesh shader failed to compile: {error}");

    /// <summary>Why a shader file doesn't work, or null when it does or no material has been drawn with it yet.</summary>
    public string? ErrorOf(string shaderPath)
    {
        if (Materials.Shader(shaderPath) is { Error: { } parse }) return parse;
        var key = Key(shaderPath);
        foreach (var use in Enum.GetValues<Use>())
            if (_shaders.TryGetValue((key, use), out var compiled) && compiled.Error is { } error)
                return $"For {NameOf(use)}: {error}";
        return null;
    }

    static string Key(string path) => AssetDatabase.Resolve(path).Replace('\\', '/').ToLowerInvariant();

    static string NameOf(Use use) => use == Use.Screen ? "screen effects" : use.ToString().ToLowerInvariant();

    Compiled Compile(string path, Use use)
    {
        var key = (Key(path), use);
        if (!_shaders.TryGetValue(key, out var compiled)) _shaders[key] = compiled = new Compiled();
        var file = Materials.Shader(path);
        if (ReferenceEquals(file, compiled.Tried)) return compiled;
        bool reload = compiled.Tried is not null;
        compiled.Tried = file;
        compiled.Error = file is null ? "The file is missing." : file.Error;
        if (file?.Info is not { } info)
        {
            if (file is not null) Log.Error($"Shader '{path}': {file.Error}");
            return compiled;
        }
        string name = $"{path} ({NameOf(use)})";
        string? error;
        var program = use switch
        {
            Use.Sprites => SpriteShader.Compile(_device, file.Source, name, info.Bindings, out error),
            Use.Screen => ScreenShader.Compile(_device, file.Source, name, info.Bindings, out error),
            _ => MeshShader.Compile(_device, file.Source, name, info.Bindings, out error),
        };
        compiled.Error = error is null ? null : Shorten(error, file.Source.Count(c => c == '\n') + 1);
        if (program is null) return compiled;
        if (compiled.Program is { } old) _replaced.Add(old);
        (compiled.Program, compiled.Info) = (program, info);
        if (reload) Log.Info($"Shader reloaded: {path}");
        return compiled;
    }

    /// <summary>
    /// "Line 12: unknown identifier" from the compiler's report of many lines. Something left open at the end of the file
    /// is noticed in the library after it: then it's the last of the file's <paramref name="lines"/>.
    /// </summary>
    internal static string Shorten(string error, int lines = int.MaxValue)
    {
        var message = ErrorMessage().Match(error) is { Success: true } m ? m.Groups[1].Value.Trim()
            : error.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? error;
        return ErrorLine().Match(error) is { Success: true } line ? $"Line {Math.Min(int.Parse(line.Groups[1].Value), lines)}: {message}" : message;
    }

    [GeneratedRegex(@"(?:parsing |validation )?error: ([^\n]+)", RegexOptions.IgnoreCase)]
    private static partial Regex ErrorMessage();
    [GeneratedRegex(@"wgsl:(\d+):\d+")]
    private static partial Regex ErrorLine();

    /// <summary>The up-to-date GPU side of a material; looked at once per frame and after each change.</summary>
    Entry Look(Material material, Use use)
    {
        if (!_entries.TryGetValue((material, use), out var e)) _entries[(material, use)] = e = new Entry();
        e.UsedAt = _frame;
        if (e.CheckedAt == _frame && e.Version == material.Version) return e;
        bool changed = e.Version != material.Version;
        e.CheckedAt = _frame;
        e.Version = material.Version;

        var shader = material.Shader.Length > 0 ? Compile(material.Shader, use) : null;
        bool failed = ReferenceEquals(material, Material.Missing) || shader is { Program: null };
        var maps = use == Use.Meshes
            ? new MaterialMaps(_textures.Get(material.Texture), _textures.Get(material.SurfaceMap, numbers: true),
                _textures.Get(material.NormalMap, numbers: true), _textures.Get(material.OcclusionMap, numbers: true))
            : new MaterialMaps(_textures.Get(material.Texture));
        changed |= e.Program != shader?.Program || e.Failed != failed || e.Maps != maps;
        (e.Program, e.Failed, e.Maps) = (shader?.Program, failed, maps);

        var info = shader?.Info is { Bindings.Length: > 0 } some ? some : null;
        var textures = new Dictionary<uint, Texture2D>();
        foreach (var p in info?.Parameters ?? [])
            if (p.Kind == ShaderParameterKind.Texture)
                textures[p.Offset] = _textures.Get(material.Textures.GetValueOrDefault(p.Name)) ?? _textures.White;
        if (e.Bindings?.Shader != info || e.Bindings is { } b && !textures.All(t => b.Textures.GetValueOrDefault(t.Key) == t.Value))
        {
            if (e.Bindings is not null) _replaced.Add(e.Bindings);
            e.Bindings = info is null ? null : new MaterialBindings(_device, info, textures);
            changed = true;
        }
        if (!changed) return e;

        e.Bindings?.Write(material);
        e.Effect = null;
        if (e.Screen is { } screen)
        {
            if (!e.Failed && screen.Program == (e.Program ?? ScreenProgram) && screen.Bindings == e.Bindings) screen.Write(material);
            else
            {
                _replaced.Add(screen);
                e.Screen = null;
            }
        }
        foreach (var (own, mesh) in e.Meshes.ToList())
        {
            if (!own.IsDisposed && mesh.Update(material, e.Program ?? MeshProgram, e.Maps, e.Bindings, e.Failed)) continue;
            _replaced.Add(mesh);
            e.Meshes.Remove(own);
        }
        return e;
    }

    /// <summary>A material in the place of a model's own.</summary>
    internal RenderMaterial ForMesh(Material material, RenderMaterial own)
    {
        var e = Look(material, Use.Meshes);
        if (!e.Meshes.TryGetValue(own, out var mesh))
            e.Meshes[own] = mesh = new RenderMaterial(_device, own, material, e.Program ?? MeshProgram, e.Maps, e.Bindings, e.Failed, _textures.White);
        return mesh;
    }

    /// <summary>How to draw sprites with a material, or null when it can't be drawn.</summary>
    internal SpriteEffect? ForSprite(Material material)
    {
        var e = Look(material, Use.Sprites);
        if (e.Failed) return null;
        return e.Effect ??= new SpriteEffect
        {
            Program = e.Program,
            Blend = material.Blend switch
            {
                MaterialBlend.Additive => BlendMode.Additive,
                _ => BlendMode.Alpha,
            },
            // Nearly every sprite has see-through corners: Opaque draws them as sprites without a material are drawn.
            AlphaCutoff = material.Blend is MaterialBlend.Opaque or MaterialBlend.Cutout ? material.AlphaCutoff : 0.001f,
            Parameters = e.Bindings is { } bindings ? bindings.For : null,
        };
    }

    ShaderProgram? _screenProgram;
    ScreenMaterial? _plainScreen;

    ShaderProgram ScreenProgram => _screenProgram ??= ScreenShader.Compile(_device, "", "screen", [], out var error)
        ?? throw new InvalidOperationException($"Screen shader failed to compile: {error}");

    /// <summary>A screen effect that changes nothing.</summary>
    internal ScreenMaterial PlainScreen
    {
        get
        {
            if (_plainScreen is not null) return _plainScreen;
            _plainScreen = new ScreenMaterial(_device, ScreenProgram, null);
            _plainScreen.Write(new Material());
            return _plainScreen;
        }
    }

    /// <summary>How to draw the whole screen through a material, or null when it can't be.</summary>
    internal ScreenMaterial? ForScreen(Material material)
    {
        var e = Look(material, Use.Screen);
        if (e.Failed) return null;
        if (e.Screen is not null) return e.Screen;
        e.Screen = new ScreenMaterial(_device, e.Program ?? ScreenProgram, e.Bindings);
        e.Screen.Write(material);
        return e.Screen;
    }

    /// <summary>Follows changed files and frees what is no longer used. Call once per frame, before drawing.</summary>
    public void Poll(double time)
    {
        _frame++;
        foreach (var r in _replaced) r.Dispose();
        _replaced.Clear();
        if (time - _lastPoll < 0.75) return;
        _lastPoll = time;
        Materials.Refresh();
        foreach (var (key, e) in _entries.ToList())
        {
            foreach (var own in e.Meshes.Keys.Where(k => k.IsDisposed).ToList()) // the model was reloaded
            {
                e.Meshes[own].Dispose();
                e.Meshes.Remove(own);
            }
            if (_frame - e.UsedAt < 600) continue; // copies of destroyed objects, mostly
            Free(e);
            _entries.Remove(key);
        }
    }

    static void Free(Entry e)
    {
        foreach (var m in e.Meshes.Values) m.Dispose();
        e.Screen?.Dispose();
        e.Bindings?.Dispose();
    }

    public void Dispose()
    {
        foreach (var r in _replaced) r.Dispose();
        _replaced.Clear();
        foreach (var e in _entries.Values) Free(e);
        _entries.Clear();
        foreach (var s in _shaders.Values) s.Program?.Dispose();
        _shaders.Clear();
        _meshProgram?.Dispose();
        _meshProgram = null;
        _plainScreen?.Dispose();
        _screenProgram?.Dispose();
        (_plainScreen, _screenProgram) = (null, null);
    }
}
