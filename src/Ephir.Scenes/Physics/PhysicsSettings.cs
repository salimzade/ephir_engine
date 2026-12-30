using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using Ephir.Scenes;

namespace Ephir.Physics;

/// <summary>
/// The project's physics settings, from <c>Assets/Physics.json</c>: gravity, layer names and which layers collide.
/// New scenes start with them; scripts can still change a running scene through <c>Physics</c>.
/// </summary>
public sealed class PhysicsSettings
{
    public const string FileName = "Physics.json";
    public const int LayerCount = 32;

    readonly string[] _names = new string[LayerCount];
    readonly uint[] _masks = new uint[LayerCount];

    public PhysicsSettings()
    {
        Array.Fill(_names, "");
        Array.Fill(_masks, uint.MaxValue);
        _names[0] = "Default";
    }

    /// <summary>The settings in effect.</summary>
    public static PhysicsSettings Current { get; set; } = new();

    public Vector3 Gravity { get; set; } = new(0, -9.81f, 0);

    /// <summary>The layer's name, or "" when it is unused.</summary>
    public string NameOf(int layer) => _names[layer];

    /// <summary>The name to show for a layer: "3: Enemies" or "3".</summary>
    public string LabelOf(int layer) => _names[layer].Length > 0 ? $"{layer}: {_names[layer]}" : layer.ToString();

    public void Rename(int layer, string name) => _names[layer] = name.Trim();

    /// <summary>The layer called <paramref name="name"/>, or -1.</summary>
    public int LayerOf(string name) => name.Length == 0 ? -1 : Array.FindIndex(_names, n => string.Equals(n, name, StringComparison.OrdinalIgnoreCase));

    public bool Collide(int a, int b) => (_masks[a] & (1u << b)) != 0;

    public void SetCollide(int a, int b, bool collide)
    {
        if (collide)
        {
            _masks[a] |= 1u << b;
            _masks[b] |= 1u << a;
        }
        else
        {
            _masks[a] &= ~(1u << b);
            _masks[b] &= ~(1u << a);
        }
    }

    public void ApplyTo(PhysicsWorld world)
    {
        world.Gravity = Gravity;
        for (int a = 0; a < LayerCount; a++)
        for (int b = a; b < LayerCount; b++)
            world.IgnoreLayerCollision(a, b, !Collide(a, b));
    }

    public void ApplyTo(PhysicsWorld2D world)
    {
        world.Gravity = new Vector2(Gravity.X, Gravity.Y);
        for (int a = 0; a < LayerCount; a++)
        for (int b = a; b < LayerCount; b++)
            world.IgnoreLayerCollision(a, b, !Collide(a, b));
    }

    public string ToJson()
    {
        var layers = new JsonObject();
        for (int i = 0; i < LayerCount; i++)
            if (_names[i].Length > 0) layers[i.ToString()] = _names[i];
        var ignore = new JsonArray();
        for (int a = 0; a < LayerCount; a++)
        for (int b = a; b < LayerCount; b++)
            if (!Collide(a, b)) ignore.Add(new JsonArray(a, b));
        var root = new JsonObject
        {
            ["ephirPhysics"] = 1,
            ["gravity"] = new JsonArray(Gravity.X, Gravity.Y, Gravity.Z),
            ["layers"] = layers,
            ["ignore"] = ignore,
        };
        return SceneSerializer.Compact(root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
    }

    public static PhysicsSettings Parse(string json)
    {
        var root = JsonNode.Parse(json) as JsonObject ?? throw new InvalidDataException("The physics settings file is empty.");
        var settings = new PhysicsSettings();
        if (root["gravity"] is { } g) settings.Gravity = (Vector3)SceneSerializer.ReadValue(g, typeof(Vector3))!;
        foreach (var (key, name) in root["layers"] as JsonObject ?? [])
            if (int.TryParse(key, out int layer) && layer is >= 0 and < LayerCount) settings.Rename(layer, name?.GetValue<string>() ?? "");
        foreach (var pair in (root["ignore"] as JsonArray ?? []).OfType<JsonArray>())
        {
            if (pair.Count != 2) continue;
            int a = (int)SceneSerializer.Number(pair[0]), b = (int)SceneSerializer.Number(pair[1]);
            if (a is >= 0 and < LayerCount && b is >= 0 and < LayerCount) settings.SetCollide(a, b, false);
        }
        return settings;
    }

    /// <summary>Reads <c>Assets/Physics.json</c> into <see cref="Current"/>. Without the file the defaults apply.</summary>
    public static void Load()
    {
        var path = Assets.Path(FileName);
        try { Current = File.Exists(path) ? Parse(File.ReadAllText(path)) : new PhysicsSettings(); }
        catch (Exception e) when (e is IOException or JsonException or InvalidDataException or InvalidOperationException or FormatException)
        {
            Log.Error($"{FileName} could not be read: {e.Message}");
        }
    }

    public void Save() => File.WriteAllText(Assets.Path(FileName), ToJson());
}
