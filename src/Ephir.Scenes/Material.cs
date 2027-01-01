using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ephir.Scenes;

/// <summary>How a material covers what is behind it.</summary>
public enum MaterialBlend
{
    /// <summary>Solid; alpha is ignored. Sprites still leave out their see-through pixels.</summary>
    Opaque,
    /// <summary>Solid with holes where alpha is below <see cref="Material.AlphaCutoff"/> (leaves, pixel art).</summary>
    Cutout,
    /// <summary>Mixed with what is behind by alpha (glass, water).</summary>
    Transparent,
    /// <summary>Added to what is behind (fire, light).</summary>
    Additive,
}

/// <summary>How a mesh answers to light. Sprites aren't lit.</summary>
public enum MaterialShading
{
    /// <summary>Physically based: realistic, from <see cref="Material.Metallic"/> and <see cref="Material.Roughness"/>.</summary>
    Pbr,
    /// <summary>A few flat steps of light, as in a cartoon (see <see cref="Material.ToonSteps"/>).</summary>
    Toon,
    /// <summary>Full brightness everywhere, without light and shade.</summary>
    Unlit,
}

/// <summary>
/// How a surface looks: colors, a texture, and optionally a WGSL shader with parameters. Saved as a <c>.mat</c> file and
/// used by mesh and sprite renderers. Get shared ones from <see cref="Materials"/>: a change shows on everything that
/// uses the material. For one object only, change the copy from <c>renderer.OwnMaterial()</c>.
/// </summary>
public sealed class Material
{
    public const string Extension = ".mat";
    const int FormatVersion = 1;
    internal const float DefaultRoughness = 0.8f;
    const int DefaultToonSteps = 2;

    readonly Dictionary<string, float[]> _numbers = new(StringComparer.Ordinal);
    readonly Dictionary<string, string> _textures = new(StringComparer.Ordinal);

    /// <summary>What is drawn for a material that can't be loaded: plain magenta.</summary>
    internal static Material Missing { get; } = new();

    /// <summary>Goes up with every change, so the renderer knows when to upload again.</summary>
    internal int Version { get; private set; }

    /// <summary>A .wgsl file in Assets, or "" for the built-in look.</summary>
    public string Shader { get; set => Change(ref field, value ?? ""); } = "";
    public MaterialBlend Blend { get; set => Change(ref field, value); }
    /// <summary>For <see cref="MaterialBlend.Cutout"/>, and sprites that are solid: pixels with less alpha are left out.</summary>
    public float AlphaCutoff { get; set => Change(ref field, value); } = 0.5f;
    /// <summary>Show the back of faces too. Meshes only; sprites always have both sides.</summary>
    public bool DoubleSided { get; set => Change(ref field, value); }
    public MaterialShading Shading { get; set => Change(ref field, value); }
    /// <summary>0: wood, stone, plastic. 1: bare metal, which mirrors its surroundings in its own color. PBR only.</summary>
    public float Metallic { get; set => Change(ref field, value); }
    /// <summary>0: polished, with small sharp highlights. 1: matte.</summary>
    public float Roughness { get; set => Change(ref field, value); } = DefaultRoughness;
    /// <summary>For <see cref="MaterialShading.Toon"/>: steps of brightness between shadow and full light.</summary>
    public int ToonSteps { get; set => Change(ref field, value); } = DefaultToonSteps;
    /// <summary>
    /// An image with the surface's small bumps as directions (OpenGL style: green is up). Empty: the model's own, unless
    /// <see cref="Texture"/> is set. Meshes only.
    /// </summary>
    public string NormalMap { get; set => Change(ref field, value ?? ""); } = "";
    /// <summary>How strong the bumps of the <see cref="NormalMap"/> are. 1: as they are in the image.</summary>
    public float NormalStrength { get; set => Change(ref field, value); } = 1f;
    /// <summary>An image whose green multiplies <see cref="Roughness"/> and blue <see cref="Metallic"/>, as in glTF. PBR only.</summary>
    public string SurfaceMap { get; set => Change(ref field, value ?? ""); } = "";
    /// <summary>
    /// An image whose red is how much soft light reaches corners and cracks. It may be the same image as the
    /// <see cref="SurfaceMap"/>. Empty: the model's own, unless <see cref="Texture"/> is set. PBR only.
    /// </summary>
    public string OcclusionMap { get; set => Change(ref field, value ?? ""); } = "";
    /// <summary>0: the <see cref="OcclusionMap"/> has no effect. 1: all of it.</summary>
    public float OcclusionStrength { get; set => Change(ref field, value); } = 1f;
    public Color Color { get; set => Change(ref field, value); } = Color.White;
    /// <summary>An image in Assets. Empty: the model's own texture and color stay. Sprites always show their own image.</summary>
    public string Texture { get; set => Change(ref field, value ?? ""); } = "";
    /// <summary>How often the texture repeats across a mesh.</summary>
    public Vector2 Tiling { get; set => Change(ref field, value); } = Vector2.One;
    public Vector2 Offset { get; set => Change(ref field, value); }
    /// <summary>Light the surface gives off by itself. Meshes only.</summary>
    public Color Emissive { get; set => Change(ref field, value); } = Color.Black;

    /// <summary>The shader parameters that are set (1–4 numbers each); the others have the shader's defaults.</summary>
    public IReadOnlyDictionary<string, float[]> Numbers => _numbers;
    /// <summary>The shader's textures that are set, by parameter name.</summary>
    public IReadOnlyDictionary<string, string> Textures => _textures;

    void Change<T>(ref T field, T value)
    {
        if (EqualityComparer<T>.Default.Equals(field, value)) return;
        field = value;
        Version++;
    }

    // ---------------------------------------------------------------- shader parameters

    public void Set(string parameter, float value) => SetNumbers(parameter, value);
    public void Set(string parameter, Vector2 value) => SetNumbers(parameter, value.X, value.Y);
    public void Set(string parameter, Vector3 value) => SetNumbers(parameter, value.X, value.Y, value.Z);
    public void Set(string parameter, Vector4 value) => SetNumbers(parameter, value.X, value.Y, value.Z, value.W);
    public void Set(string parameter, Color value) => SetNumbers(parameter, value.R, value.G, value.B, value.A);

    /// <summary>Sets a parameter to 1–4 numbers. A number of them that doesn't fit the shader's type has no effect.</summary>
    public void SetNumbers(string parameter, params ReadOnlySpan<float> value)
    {
        if (value.Length is < 1 or > 4) throw new ArgumentException("A parameter has 1 to 4 numbers.", nameof(value));
        if (_numbers.TryGetValue(parameter, out var old) && value.SequenceEqual(old)) return;
        _numbers[parameter] = value.ToArray();
        Version++;
    }

    /// <summary>Sets a texture of the shader to an image in Assets; "" for plain white.</summary>
    public void SetTexture(string parameter, string assetPath)
    {
        if (_textures.GetValueOrDefault(parameter, "") == assetPath) return;
        if (assetPath.Length == 0) _textures.Remove(parameter);
        else _textures[parameter] = assetPath;
        Version++;
    }

    /// <summary>Gives a parameter the shader's default again.</summary>
    public void Reset(string parameter)
    {
        if (_numbers.Remove(parameter) | _textures.Remove(parameter)) Version++;
    }

    // ---------------------------------------------------------------- copies

    public Material Clone()
    {
        var copy = new Material();
        copy.CopyFrom(this);
        return copy;
    }

    /// <summary>Takes over everything from another material.</summary>
    public void CopyFrom(Material other)
    {
        if (ReferenceEquals(other, this)) return;
        (Shader, Blend, AlphaCutoff, DoubleSided) = (other.Shader, other.Blend, other.AlphaCutoff, other.DoubleSided);
        (Shading, Metallic, Roughness, ToonSteps) = (other.Shading, other.Metallic, other.Roughness, other.ToonSteps);
        (Color, Texture, Tiling, Offset, Emissive) = (other.Color, other.Texture, other.Tiling, other.Offset, other.Emissive);
        (NormalMap, NormalStrength, SurfaceMap, OcclusionMap, OcclusionStrength) =
            (other.NormalMap, other.NormalStrength, other.SurfaceMap, other.OcclusionMap, other.OcclusionStrength);
        _numbers.Clear();
        foreach (var (name, value) in other._numbers) _numbers[name] = [.. value];
        _textures.Clear();
        foreach (var (name, path) in other._textures) _textures[name] = path;
        Version++;
    }

    /// <summary>Points what uses the asset at <paramref name="from"/> to <paramref name="to"/>. True when something did.</summary>
    internal bool Rename(string from, string to)
    {
        bool Same(string path) => string.Equals(path, from, StringComparison.OrdinalIgnoreCase);
        int before = Version;
        if (Same(Shader)) Shader = to;
        if (Same(Texture)) Texture = to;
        if (Same(NormalMap)) NormalMap = to;
        if (Same(SurfaceMap)) SurfaceMap = to;
        if (Same(OcclusionMap)) OcclusionMap = to;
        foreach (var (name, _) in _textures.Where(t => Same(t.Value)).ToList()) SetTexture(name, to);
        return Version != before;
    }

    // ---------------------------------------------------------------- files

    /// <summary>The <c>.mat</c> file: only what differs from a new material.</summary>
    public string ToJson()
    {
        var root = new JsonObject { ["ephirMaterial"] = FormatVersion };
        if (Shader.Length > 0) root["shader"] = AssetDatabase.Reference(Shader);
        if (Blend != MaterialBlend.Opaque) root["blend"] = Blend.ToString();
        if (AlphaCutoff != 0.5f) root["alphaCutoff"] = AlphaCutoff;
        if (DoubleSided) root["doubleSided"] = true;
        if (Shading != MaterialShading.Pbr) root["shading"] = Shading.ToString();
        if (Metallic != 0) root["metallic"] = Metallic;
        if (Roughness != DefaultRoughness) root["roughness"] = Roughness;
        if (ToonSteps != DefaultToonSteps) root["toonSteps"] = ToonSteps;
        if (Color != Color.White) root["color"] = SceneSerializer.WriteValue(Color);
        if (Texture.Length > 0) root["texture"] = AssetDatabase.Reference(Texture);
        if (NormalMap.Length > 0) root["normalMap"] = AssetDatabase.Reference(NormalMap);
        if (NormalStrength != 1) root["normalStrength"] = NormalStrength;
        if (SurfaceMap.Length > 0) root["surfaceMap"] = AssetDatabase.Reference(SurfaceMap);
        if (OcclusionMap.Length > 0) root["occlusionMap"] = AssetDatabase.Reference(OcclusionMap);
        if (OcclusionStrength != 1) root["occlusionStrength"] = OcclusionStrength;
        if (Tiling != Vector2.One) root["tiling"] = SceneSerializer.WriteValue(Tiling);
        if (Offset != Vector2.Zero) root["offset"] = SceneSerializer.WriteValue(Offset);
        if (Emissive != Color.Black) root["emissive"] = SceneSerializer.WriteValue(Emissive);
        if (_numbers.Count + _textures.Count > 0)
        {
            var parameters = new JsonObject();
            foreach (var (name, value) in _numbers.OrderBy(p => p.Key, StringComparer.Ordinal))
                parameters[name] = value.Length == 1 ? value[0] : new JsonArray(value.Select(v => (JsonNode?)v).ToArray());
            foreach (var (name, path) in _textures.OrderBy(p => p.Key, StringComparer.Ordinal))
                parameters[name] = AssetDatabase.Reference(path);
            root["parameters"] = parameters;
        }
        return SceneSerializer.Compact(root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    /// <summary>Reads a <c>.mat</c> file. Throws <see cref="FormatException"/> with a readable message when it's wrong.</summary>
    public static Material Parse(string json)
    {
        try
        {
            if (JsonNode.Parse(json) is not JsonObject root || root["ephirMaterial"] is null) throw new FormatException("This isn't a material file.");
            if (SceneSerializer.Number(root["ephirMaterial"]) > FormatVersion) throw new FormatException("This material was saved by a newer version of Ephir.");
            var m = new Material();
            T Read<T>(string key, T value) => root[key] is { } node ? (T)SceneSerializer.ReadValue(node, typeof(T))! : value;
            m.Shader = Read("shader", m.Shader);
            m.Blend = Read("blend", m.Blend);
            m.AlphaCutoff = Read("alphaCutoff", m.AlphaCutoff);
            m.DoubleSided = Read("doubleSided", m.DoubleSided);
            m.Shading = Read("shading", Read("unlit", false) ? MaterialShading.Unlit : m.Shading); // "unlit": files from before Shading
            m.Metallic = Read("metallic", m.Metallic);
            m.Roughness = Read("roughness", m.Roughness);
            m.ToonSteps = Read("toonSteps", m.ToonSteps);
            m.Color = Read("color", m.Color);
            m.Texture = Read("texture", m.Texture);
            m.NormalMap = Read("normalMap", m.NormalMap);
            m.NormalStrength = Read("normalStrength", m.NormalStrength);
            m.SurfaceMap = Read("surfaceMap", m.SurfaceMap);
            m.OcclusionMap = Read("occlusionMap", m.OcclusionMap);
            m.OcclusionStrength = Read("occlusionStrength", m.OcclusionStrength);
            m.Tiling = Read("tiling", m.Tiling);
            m.Offset = Read("offset", m.Offset);
            m.Emissive = Read("emissive", m.Emissive);
            foreach (var (name, node) in root["parameters"] as JsonObject ?? [])
            {
                if (node is JsonValue v && v.TryGetValue<string>(out var path)) m.SetTexture(name, AssetDatabase.Resolve(path));
                else if (node is JsonArray { Count: >= 1 and <= 4 } a) m.SetNumbers(name, a.Select(n => (float)SceneSerializer.Number(n)).ToArray());
                else if (node is JsonValue) m.SetNumbers(name, (float)SceneSerializer.Number(node));
                else throw new FormatException($"The parameter '{name}' should be a number, 1 to 4 numbers or a texture.");
            }
            return m;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or ArgumentException)
        {
            throw new FormatException($"Not a valid material: {e.Message}");
        }
    }
}
