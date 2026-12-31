using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace Ephir.Scenes;

/// <summary>
/// Reads and writes scenes as readable JSON (diff-friendly in git). Entities are listed parents first;
/// each component stores its type name and saved members. Entity references are stored as ids.
/// </summary>
public static partial class SceneSerializer
{
    const int FormatVersion = 1;
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    // ---------------------------------------------------------------- scenes

    public static string ToJson(Scene scene)
    {
        var root = new JsonObject
        {
            ["ephirScene"] = FormatVersion,
            ["name"] = scene.Name,
            ["entities"] = SerializeEntities(scene.Roots),
        };
        return Compact(root.ToJsonString(Indented));
    }

    /// <summary>Keeps vectors and colors on one line: [1, 0.5, 0] instead of one number per line.</summary>
    internal static string Compact(string json) => NumberArray().Replace(json, m => !m.Groups[1].Success ? m.Value :
        "[" + string.Join(", ", m.Groups[1].Value.Split(',', StringSplitOptions.TrimEntries)) + "]");

    // Texts are matched first and left alone: "[1,2]" in one of them isn't an array.
    [GeneratedRegex(@"""[^""\\]*(?:\\.[^""\\]*)*""|\[\s*(-?[\d.eE+-]+(?:\s*,\s*-?[\d.eE+-]+)*)\s*\]")]
    private static partial Regex NumberArray();

    /// <summary>Builds a new scene from JSON. Components get <see cref="Component.Awake"/> once everything is loaded.</summary>
    public static Scene FromJson(string json, string? path = null)
    {
        var root = JsonNode.Parse(json)?.AsObject() ?? throw new InvalidDataException("The scene file is empty.");
        var scene = new Scene(root["name"]?.GetValue<string>() ?? "Untitled") { Path = path };
        if (root["entities"] is JsonArray entities) DeserializeEntities(scene, entities, null, newIds: false);
        return scene;
    }

    public static void Save(Scene scene, string assetPath)
    {
        var full = Assets.Path(assetPath);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        SafeFile.WriteAllText(full, ToJson(scene));
        scene.Path = assetPath;
    }

    public static Scene Load(string assetPath) => FromJson(Assets.ReadText(assetPath), assetPath);

    // ---------------------------------------------------------------- entities

    /// <summary>Serializes the given entities and all of their descendants, parents first.</summary>
    /// <param name="idOf">Ids to write (prefabs use their own ids); null means an entity outside the saved set.</param>
    /// <param name="prefabLinks">Write prefab instance links and overrides.</param>
    public static JsonArray SerializeEntities(IEnumerable<Entity> roots, Func<Entity, Guid?>? idOf = null, bool prefabLinks = true)
    {
        idOf ??= e => e.Id;
        var list = new JsonArray();
        foreach (var root in roots.ToArray())
        foreach (var e in root.SelfAndDescendants())
        {
            var components = new JsonArray();
            foreach (var c in e.Components) components.Add(SerializeComponent(c, idOf));
            var node = new JsonObject
            {
                ["id"] = idOf(e)?.ToString("N"),
                ["name"] = e.Name,
            };
            // Roots of the copied set are written without parent so they can be pasted anywhere.
            if (e.Parent is not null && e != root) node["parent"] = idOf(e.Parent)?.ToString("N");
            if (!e.Active) node["active"] = false;
            if (prefabLinks)
            {
                if (e.PrefabPath is { } prefab)
                {
                    node["prefab"] = AssetDatabase.Reference(prefab);
                    var overrides = Prefabs.OverridesForSave(e).ToArray();
                    if (overrides.Length > 0) node["overrides"] = new JsonArray(overrides.Select(o => (JsonNode)o).ToArray());
                }
                if (e.PrefabSource is { } source) node["source"] = source.ToString("N");
            }
            node["components"] = components;
            list.Add(node);
        }
        return list;
    }

    /// <summary>
    /// Creates entities from <paramref name="data"/>. Entities without a parent in the data go under <paramref name="parent"/>.
    /// With <paramref name="newIds"/>, ids are regenerated and references between the new entities are remapped.
    /// Returns the top-level entities that were created.
    /// </summary>
    /// <param name="skipPersistent">
    /// Skip root entities with a <see cref="Persistent"/> key the scene already has (and their children); references to
    /// them point at the surviving entity instead. Used when another scene loads.
    /// </param>
    /// <param name="awake">Call <see cref="Component.Awake"/>; off for scratch scenes that only hold data.</param>
    /// <param name="sync">Bring prefab instances up to date with their prefab files.</param>
    public static List<Entity> DeserializeEntities(Scene scene, JsonArray data, Entity? parent, bool newIds, bool skipPersistent = false,
        bool awake = true, bool sync = true)
    {
        var idMap = new Dictionary<Guid, Guid>();
        var created = new List<Entity>();
        var tops = new List<Entity>();
        var references = new List<(Component Component, ComponentMember Member, JsonNode? Value)>();
        var survivors = skipPersistent ? Persistent.Roots(scene) : null;
        var skipped = new Dictionary<Guid, Entity?>(); // skipped data id -> the surviving entity it stands for

        foreach (var node in data.OfType<JsonObject>())
        {
            if (survivors is { Count: > 0 } && SkipPersistent(node, survivors, skipped, idMap)) continue;
            var oldId = ParseGuid(node["id"]) ?? Guid.NewGuid();
            var id = newIds || scene.FindById(oldId) is not null ? Guid.NewGuid() : oldId;
            idMap[oldId] = id;

            Entity? owner = parent;
            if (ParseGuid(node["parent"]) is { } parentId)
                owner = idMap.TryGetValue(parentId, out var mapped) ? scene.FindById(mapped) : scene.FindById(parentId) ?? parent;

            var entity = scene.CreateEntity(id, node["name"]?.GetValue<string>() ?? "Entity", owner);
            entity.Active = node["active"]?.GetValue<bool>() ?? true;
            entity.PrefabSource = ParseGuid(node["source"]);
            if (node["prefab"]?.GetValue<string>() is { Length: > 0 } prefab)
            {
                entity.PrefabPath = AssetDatabase.Resolve(prefab);
                entity.LoadedOverrides = (node["overrides"] as JsonArray ?? []).Select(o => o?.GetValue<string>() ?? "").ToHashSet();
            }
            created.Add(entity);
            if (owner == parent) tops.Add(entity);

            if (node["components"] is not JsonArray components) continue;
            foreach (var cNode in components.OfType<JsonObject>())
            {
                var typeName = cNode["type"]?.GetValue<string>() ?? "";
                var values = cNode["data"] as JsonObject ?? [];
                var type = ComponentTypes.Find(typeName);
                Component component;
                if (type == typeof(Transform)) component = entity.Transform;
                else if (type is null)
                {
                    component = new MissingComponent { TypeName = typeName, Data = (JsonObject)values.DeepClone() };
                    entity.AttachComponent(component, awake: false);
                    Log.Warn($"Scene '{scene.Name}': component type '{typeName}' on '{entity.Name}' was not found; its data is kept.");
                    continue;
                }
                else
                {
                    component = (Component)Activator.CreateInstance(type)!;
                    entity.AttachComponent(component, awake: false);
                }
                ReadValues(component, values, references);
            }
        }

        Entity? Referenced(Guid id) => scene.FindById(idMap.GetValueOrDefault(id, id));
        foreach (var (component, member, value) in references) ReadValue(component, member, value, Referenced);

        // Prefab instances catch up with their prefab (it may have changed since the scene was saved).
        foreach (var root in created.Where(e => sync && e.PrefabPath is not null).ToList())
        {
            if (root.IsDestroyed) continue; // its parent's prefab no longer has a place for it
            if (Prefabs.Get(root.PrefabPath!) is not { } prefab) continue;
            created.AddRange(Prefabs.Sync(root, root.LoadedOverrides ?? [], prefab, wake: false));
            root.LoadedOverrides = null;
        }

        if (awake) scene.AwakeAll(created);
        return tops;
    }

    /// <summary>True when <paramref name="node"/> is a persistent copy (or a child of one) of an entity the scene keeps.</summary>
    static bool SkipPersistent(JsonObject node, Dictionary<string, Entity> survivors, Dictionary<Guid, Entity?> skipped, Dictionary<Guid, Guid> idMap)
    {
        if (ParseGuid(node["id"]) is not { } id) return false;
        var name = node["name"]?.GetValue<string>() ?? "Entity";
        Entity? survivor;
        if (ParseGuid(node["parent"]) is { } parentId)
        {
            if (!skipped.TryGetValue(parentId, out var parentSurvivor)) return false;
            survivor = parentSurvivor?.Children.FirstOrDefault(c => c.Name == name); // the matching child, if any
        }
        else
        {
            var persistent = (node["components"] as JsonArray)?.OfType<JsonObject>()
                .FirstOrDefault(c => c["type"]?.GetValue<string>() == typeof(Persistent).FullName);
            if (persistent is null) return false;
            var key = (persistent["data"] as JsonObject)?["Key"]?.GetValue<string>();
            if (!survivors.TryGetValue(string.IsNullOrWhiteSpace(key) ? name : key, out survivor)) return false;
        }
        skipped[id] = survivor;
        if (survivor is not null) idMap[id] = survivor.Id;
        else idMap[id] = Guid.Empty; // references to it become null
        return true;
    }

    // ---------------------------------------------------------------- components

    static JsonObject SerializeComponent(Component c, Func<Entity, Guid?> idOf)
    {
        if (c is MissingComponent missing)
            return new JsonObject { ["type"] = missing.TypeName, ["data"] = missing.Data.DeepClone() };

        var data = new JsonObject();
        foreach (var m in Members.Of(c.GetType()))
        {
            var value = MemberValues.Write(m.GetValue(c), m.Type, idOf);
            data[m.Name] = m.Asset is null ? value : WithAssetIds(value);
        }
        return new JsonObject { ["type"] = c.GetType().FullName, ["data"] = data };
    }

    static void ReadValues(Component component, JsonObject values, List<(Component, ComponentMember, JsonNode?)> references)
    {
        foreach (var m in Members.Of(component.GetType()))
        {
            if (!values.TryGetPropertyValue(m.Name, out var node)) continue;
            if (MemberValues.HoldsReferences(m.Type)) references.Add((component, m, node));
            else ReadValue(component, m, node, _ => null);
        }
    }

    static void ReadValue(Component component, ComponentMember m, JsonNode? node, Func<Guid, Entity?> find)
    {
        try { m.SetValue(component, MemberValues.Read(node, m.Type, find)); }
        catch (Exception e) when (e is FormatException or InvalidOperationException or ArgumentException or JsonException)
        {
            Log.Warn($"Could not read {component.GetType().Name}.{m.Name} on '{component.Entity.Name}': {e.Message}");
        }
    }

    /// <summary>Asset paths (also in lists) as references with the asset's id, so they survive renames.</summary>
    static JsonNode? WithAssetIds(JsonNode? node) => node switch
    {
        JsonValue v when v.TryGetValue<string>(out var path) => AssetDatabase.Reference(path),
        JsonArray a => new JsonArray(a.Select(item => WithAssetIds(item?.DeepClone())).ToArray()),
        _ => node,
    };

    internal static JsonNode? WriteValue(object? value) => value switch
    {
        null => null,
        bool b => b,
        int i => i,
        long l => l,
        float f => f,
        double d => d,
        string s => s,
        Enum e => e.ToString(),
        Vector2 v => new JsonArray(v.X, v.Y),
        Vector3 v => new JsonArray(v.X, v.Y, v.Z),
        Vector4 v => new JsonArray(v.X, v.Y, v.Z, v.W),
        Color c => new JsonArray(c.R, c.G, c.B, c.A),
        Entity e => e.Id.ToString("N"),
        Prefab p => AssetDatabase.Reference(p.Path),
        Curve c => c.ToJson(),
        Gradient g => g.ToJson(),
        Animation.Timeline t => t.ToJson(),
        _ => throw new NotSupportedException($"Cannot save values of type {value.GetType().Name}."),
    };

    internal static object? ReadValue(JsonNode? node, Type type)
    {
        if (node is null) return type.IsValueType ? Activator.CreateInstance(type) : null;
        if (type == typeof(bool)) return node.GetValue<bool>();
        if (type == typeof(int)) return (int)Math.Round(Number(node));
        if (type == typeof(long)) return node is JsonValue v && v.TryGetValue<long>(out var l) ? l : (long)Math.Round(Number(node));
        if (type == typeof(float)) return (float)Number(node);
        if (type == typeof(double)) return Number(node);
        // Asset references carry an id ("Sprites/a.png#9f86…"): they come back as the asset's path today.
        if (type == typeof(string)) return AssetDatabase.Resolve(node.GetValue<string>());
        if (type == typeof(Prefab)) return node.GetValue<string>() is { Length: > 0 } p ? new Prefab(AssetDatabase.Resolve(p)) : null;
        if (type == typeof(Curve))
            return new Curve(Rows(node["keys"]).Select(k => new CurveKey(k[0], k[1])), node["smooth"]?.GetValue<bool>() ?? false);
        if (type == typeof(Animation.Timeline)) return Animation.Timeline.FromJson(node);
        if (type == typeof(Gradient))
            return new Gradient(Rows(node, 5).Select(s => new GradientStop(s[0], new Color(s[1], s[2], s[3], s[4]))));
        if (type.IsEnum) return Enum.Parse(type, node.GetValue<string>(), ignoreCase: true);
        var a = node.AsArray().Select(n => (float)Number(n)).ToArray();
        float At(int i) => i < a.Length ? a[i] : 0f;
        if (type == typeof(Vector2)) return new Vector2(At(0), At(1));
        if (type == typeof(Vector3)) return new Vector3(At(0), At(1), At(2));
        if (type == typeof(Vector4)) return new Vector4(At(0), At(1), At(2), At(3));
        if (type == typeof(Color)) return new Color(At(0), At(1), At(2), a.Length > 3 ? a[3] : 1f);
        throw new NotSupportedException($"Cannot read values of type {type.Name}.");
    }

    /// <summary>An array of number arrays, each with at least <paramref name="width"/> numbers.</summary>
    static IEnumerable<float[]> Rows(JsonNode? node, int width = 2)
    {
        foreach (var row in node as JsonArray ?? [])
        {
            var numbers = (row as JsonArray ?? []).Select(n => (float)Number(n)).ToArray();
            yield return numbers.Length >= width ? numbers : throw new FormatException($"Expected {width} numbers, found {numbers.Length}.");
        }
    }

    /// <summary>A number from parsed JSON text or from an in-memory node (which may hold a float or int).</summary>
    internal static double Number(JsonNode? node)
    {
        if (node is not JsonValue v) return 0;
        if (v.TryGetValue<double>(out var d)) return d;
        if (v.TryGetValue<float>(out var f)) return f;
        if (v.TryGetValue<int>(out var i)) return i;
        if (v.TryGetValue<long>(out var l)) return l;
        throw new FormatException($"Expected a number, found {v.ToJsonString()}.");
    }

    static Guid? ParseGuid(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) && Guid.TryParse(s, CultureInfo.InvariantCulture, out var g) ? g : null;
}
