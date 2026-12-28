using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ephir.Scenes;

/// <summary>The contents of a <c>.prefab</c> file: an entity tree in the same JSON form as a scene.</summary>
public sealed class PrefabData
{
    internal sealed record Node(Guid Id, Guid? Parent, string Name, bool Active, List<(string Type, int Index, JsonObject Data)> Components);

    public required string Name { get; init; }
    public required JsonArray Entities { get; init; }
    internal IReadOnlyList<Node> Nodes { get; init; } = [];
    public Guid RootId => Nodes[0].Id;
}

/// <summary>
/// Prefabs: entity trees saved as assets and placed in scenes as linked instances.
/// <para>
/// Every entity of an instance remembers the id of its counterpart in the prefab file (<see cref="Entity.PrefabSource"/>);
/// the instance root also stores the prefab's path. Changes made to an instance are <i>overrides</i>: when the prefab
/// changes, instances take the new values except where they were overridden. The root's position and rotation always
/// belong to the instance. Overrides are worked out by comparing the instance with the prefab and saved with the scene.
/// </para>
/// </summary>
public static class Prefabs
{
    const int FormatVersion = 1;
    public const string Extension = ".prefab";
    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true };

    // The version of each prefab that the open scenes are in sync with. It changes only through Save/Apply here,
    // so overrides are always measured against the prefab as the instances last saw it.
    static readonly Dictionary<string, PrefabData?> Library = new(StringComparer.OrdinalIgnoreCase);

    // ---------------------------------------------------------------- files

    /// <summary>The prefab at <paramref name="path"/> (relative to Assets), or null when the file is missing or broken.</summary>
    public static PrefabData? Get(string path)
    {
        path = Normalize(path);
        if (Library.TryGetValue(path, out var cached)) return cached;
        PrefabData? data = null;
        var full = Assets.Path(path);
        try
        {
            if (File.Exists(full)) data = Parse(File.ReadAllText(full));
            else Log.Warn($"Prefab not found: {path}");
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidDataException)
        {
            Log.Error($"Prefab '{path}' could not be read: {e.Message}");
        }
        Library[path] = data;
        return data;
    }

    /// <summary>Forgets cached prefabs (all, or one), so they are read from disk again.</summary>
    public static void Forget(string? path = null)
    {
        if (path is null) Library.Clear();
        else Library.Remove(Normalize(path));
    }

    static string Normalize(string path) => path.Replace('\\', '/');

    public static PrefabData Parse(string json)
    {
        var root = JsonNode.Parse(json)?.AsObject() ?? throw new InvalidDataException("The prefab file is empty.");
        var entities = root["entities"] as JsonArray ?? throw new InvalidDataException("The prefab has no entities.");
        var nodes = new List<PrefabData.Node>();
        foreach (var n in entities.OfType<JsonObject>())
        {
            var counts = new Dictionary<string, int>();
            var components = new List<(string, int, JsonObject)>();
            foreach (var c in (n["components"] as JsonArray ?? []).OfType<JsonObject>())
            {
                var type = c["type"]?.GetValue<string>() ?? "";
                int index = counts.GetValueOrDefault(type);
                counts[type] = index + 1;
                components.Add((type, index, c["data"] as JsonObject ?? []));
            }
            nodes.Add(new PrefabData.Node(
                ParseGuid(n["id"]) ?? throw new InvalidDataException("A prefab entity has no id."),
                ParseGuid(n["parent"]),
                n["name"]?.GetValue<string>() ?? "Entity",
                n["active"]?.GetValue<bool>() ?? true,
                components));
        }
        if (nodes.Count == 0 || nodes[0].Parent is not null) throw new InvalidDataException("A prefab must start with its root entity.");
        return new PrefabData { Name = root["name"]?.GetValue<string>() ?? "Prefab", Entities = entities, Nodes = nodes };
    }

    /// <summary>The prefab file text for <paramref name="root"/> and its children (prefab links are not saved inside).</summary>
    public static string ToJson(Entity root)
    {
        var inside = root.SelfAndDescendants().ToHashSet();
        Guid? IdOf(Entity e) => inside.Contains(e) ? e.PrefabSource ?? e.Id : null;
        var entities = SceneSerializer.SerializeEntities([root], IdOf, prefabLinks: false);
        // The root's position and rotation belong to each instance; the prefab is authored around the origin.
        if (entities[0]?["components"]?[0]?["data"] is JsonObject transform)
        {
            transform["LocalPosition"] = new JsonArray(0f, 0f, 0f);
            transform["LocalEulerAngles"] = new JsonArray(0f, 0f, 0f);
        }
        var file = new JsonObject { ["ephirPrefab"] = FormatVersion, ["name"] = root.Name, ["entities"] = entities };
        return SceneSerializer.Compact(file.ToJsonString(Indented));
    }

    /// <summary>Writes <paramref name="root"/> as the prefab at <paramref name="path"/>. Instances are not touched.</summary>
    public static void Save(Entity root, string path)
    {
        path = Normalize(path);
        var json = ToJson(root);
        var full = Assets.Path(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        File.WriteAllText(full, json);
        Library[path] = Parse(json);
    }

    // ---------------------------------------------------------------- instances

    /// <summary>Saves <paramref name="entity"/> as a new prefab and turns it into an instance of it.</summary>
    public static void Create(Entity entity, string path)
    {
        // Prefabs inside prefabs are not supported yet: links below become plain entities.
        foreach (var e in entity.SelfAndDescendants())
        {
            e.PrefabPath = null;
            e.PrefabSource = null;
        }
        Save(entity, path);
        entity.PrefabPath = Normalize(path);
        foreach (var e in entity.SelfAndDescendants()) e.PrefabSource = e.Id;
    }

    /// <summary>Creates a linked instance of the prefab at <paramref name="path"/>.</summary>
    public static Entity Instantiate(Scene scene, string path, Entity? parent, Vector3 position)
    {
        var data = Get(path) ?? throw new FileNotFoundException($"Prefab not found: {path}");
        var copy = (JsonArray)data.Entities.DeepClone();
        foreach (var n in copy.OfType<JsonObject>()) n["source"] = n["id"]?.DeepClone();
        copy[0]!["prefab"] = Normalize(path);
        var root = SceneSerializer.DeserializeEntities(scene, copy, parent, newIds: true)[0];
        root.Transform.LocalPosition = position;
        return root;
    }

    public static IEnumerable<Entity> InstancesOf(Scene scene, string path) =>
        scene.All().Where(e => e.PrefabPath is { } p && string.Equals(p, Normalize(path), StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>Writes the instance's current state into its prefab and updates every other instance in the scene.</summary>
    public static void Apply(Entity instance)
    {
        if (instance.PrefabPath is not { } path) throw new InvalidOperationException($"'{instance.Name}' is not a prefab instance.");
        var scene = instance.Scene;
        var old = Get(path);
        var others = InstancesOf(scene, path).Where(e => e != instance)
            .Select(e => (Entity: e, Overrides: old is null ? new HashSet<string>() : (ISet<string>)Overrides(e, old)))
            .ToList();

        // Entities added to this instance by hand become part of the prefab.
        foreach (var e in instance.SelfAndDescendants())
        {
            if (e != instance) e.PrefabPath = null;
            e.PrefabSource ??= e.Id;
        }
        Save(instance, path);
        var data = Get(path)!;
        foreach (var (e, overrides) in others) Sync(e, overrides, data, wake: true);
    }

    /// <summary>Throws away the instance's overrides and additions, so it matches its prefab again.</summary>
    public static void Revert(Entity instance)
    {
        if (instance.PrefabPath is not { } path || Get(path) is not { } data) return;
        foreach (var e in instance.SelfAndDescendants().ToList())
            if (e.PrefabSource is null && e.Parent?.PrefabRoot == instance) instance.Scene.Destroy(e);
        Sync(instance, new HashSet<string>(), data, wake: true);
    }

    /// <summary>Breaks the link: the entities stay, but no longer follow the prefab.</summary>
    public static void Unpack(Entity instance)
    {
        // Collect first: once the root loses its link, its children no longer report it as their prefab root.
        var members = instance.SelfAndDescendants().Where(e => e.PrefabRoot == instance).ToList();
        foreach (var e in members) e.PrefabSource = null;
        instance.PrefabPath = null;
    }

    // ---------------------------------------------------------------- overrides

    static string Key(Guid source, string rest) => $"{source:N}/{rest}";
    static string ComponentKey(string type, int index) => index == 0 ? type : $"{type}#{index}";
    static string TypeNameOf(Component c) => c is MissingComponent m ? m.TypeName : c.GetType().FullName!;

    static bool IsRootPlacement(Component c, ComponentMember m, bool isRoot) =>
        isRoot && c is Transform && m.Name is nameof(Transform.LocalPosition) or nameof(Transform.LocalEulerAngles);

    /// <summary>Entities of this instance by their prefab id (not counting hand-added ones or nested instances).</summary>
    static Dictionary<Guid, Entity> Map(Entity root)
    {
        var map = new Dictionary<Guid, Entity>();
        foreach (var e in root.SelfAndDescendants())
            if (e.PrefabSource is { } s && e.PrefabRoot == root) map.TryAdd(s, e);
        return map;
    }

    static (string Type, int Index) IdentityOf(Entity e, Component c)
    {
        var type = TypeNameOf(c);
        int index = 0;
        foreach (var other in e.Components)
        {
            if (other == c) break;
            if (TypeNameOf(other) == type) index++;
        }
        return (type, index);
    }

    static Component? FindComponent(Entity e, string type, int index)
    {
        foreach (var c in e.Components)
            if (TypeNameOf(c) == type && index-- == 0) return c;
        return null;
    }

    /// <summary>
    /// What differs between an instance and the prefab: keys such as <c>id/name</c>, <c>id/Type/Member</c>,
    /// <c>id/Type/+</c> (added component), <c>id/Type/-</c> (removed) and <c>id/deleted</c> (removed child).
    /// </summary>
    public static SortedSet<string> Overrides(Entity root, PrefabData data)
    {
        var result = new SortedSet<string>(StringComparer.Ordinal);
        var map = Map(root);
        foreach (var node in data.Nodes)
        {
            if (!map.TryGetValue(node.Id, out var e))
            {
                // Only the top of a removed branch is recorded.
                if (node.Parent is { } p && map.ContainsKey(p)) result.Add(Key(node.Id, "deleted"));
                continue;
            }
            bool isRoot = node.Parent is null;
            if (!isRoot)
            {
                if (e.Name != node.Name) result.Add(Key(node.Id, "name"));
                if (e.Active != node.Active) result.Add(Key(node.Id, "active"));
            }
            var seen = new HashSet<(string, int)>();
            foreach (var (type, index, values) in node.Components)
            {
                seen.Add((type, index));
                var key = Key(node.Id, ComponentKey(type, index));
                if (FindComponent(e, type, index) is not { } c)
                {
                    result.Add(key + "/-");
                    continue;
                }
                if (c is MissingComponent) continue;
                foreach (var m in Members.Of(c.GetType()))
                {
                    if (IsRootPlacement(c, m, isRoot) || !values.TryGetPropertyValue(m.Name, out var stored)) continue;
                    if (!SameValue(c, m, stored, map)) result.Add($"{key}/{m.Name}");
                }
            }
            foreach (var c in e.Components)
                if (IdentityOf(e, c) is var id && !seen.Contains(id))
                    result.Add(Key(node.Id, ComponentKey(id.Type, id.Index)) + "/+");
        }
        return result;
    }

    /// <summary>The overrides to save with the scene for an instance root.</summary>
    internal static IEnumerable<string> OverridesForSave(Entity root) =>
        root.PrefabPath is { } path && Get(path) is { } data ? Overrides(root, data) : (IEnumerable<string>?)root.LoadedOverrides ?? [];

    /// <summary>Whether one member of an instance matches the prefab's stored value.</summary>
    public static bool IsOverridden(Component c, ComponentMember m)
    {
        var e = c.Entity;
        if (e.PrefabRoot is not { } root || e.PrefabSource is not { } source || Get(root.PrefabPath!) is not { } data) return false;
        var node = data.Nodes.FirstOrDefault(n => n.Id == source);
        if (node is null) return false;
        var (type, index) = IdentityOf(e, c);
        var values = node.Components.FirstOrDefault(x => x.Type == type && x.Index == index).Data;
        if (values is null) return true; // a component added to the instance
        if (IsRootPlacement(c, m, e == root) || !values.TryGetPropertyValue(m.Name, out var stored)) return false;
        return !SameValue(c, m, stored, Map(root));
    }

    /// <summary>Sets one member of an instance back to the prefab's value.</summary>
    public static void RevertMember(Component c, ComponentMember m)
    {
        var e = c.Entity;
        if (e.PrefabRoot is not { } root || e.PrefabSource is not { } source || Get(root.PrefabPath!) is not { } data) return;
        var (type, index) = IdentityOf(e, c);
        var values = data.Nodes.FirstOrDefault(n => n.Id == source)?.Components.FirstOrDefault(x => x.Type == type && x.Index == index).Data;
        if (values is null || !values.TryGetPropertyValue(m.Name, out var stored)) return;
        if (m.Type == typeof(Entity))
            m.SetValue(c, ParseGuid(stored) is { } g && Map(root).TryGetValue(g, out var t) ? t : null);
        else m.SetValue(c, SceneSerializer.ReadValue(stored, m.Type));
    }

    static bool SameValue(Component c, ComponentMember m, JsonNode? stored, Dictionary<Guid, Entity> map)
    {
        var value = m.GetValue(c);
        if (m.Type == typeof(Entity))
        {
            // Compare what the prefab's reference means in this instance (its own entity, or nothing when that
            // entity was deleted) with what the instance points at. References outside the instance are overrides.
            var expected = ParseGuid(stored) is { } g && map.TryGetValue(g, out var mapped) ? mapped : null;
            var actual = value is Entity { IsDestroyed: false } target ? target : null;
            return expected == actual;
        }
        try { return Equals(SceneSerializer.ReadValue(stored, m.Type), value); }
        catch (Exception e) when (e is FormatException or InvalidOperationException or ArgumentException or JsonException) { return false; }
    }

    // ---------------------------------------------------------------- syncing

    /// <summary>
    /// Brings an instance up to date with <paramref name="data"/>, keeping <paramref name="overrides"/>.
    /// Creates missing entities and components and removes ones the prefab no longer has. Returns created entities.
    /// With <paramref name="wake"/>, new components get Awake and changed ones OnValidate.
    /// </summary>
    public static List<Entity> Sync(Entity root, ISet<string> overrides, PrefabData data, bool wake)
    {
        var scene = root.Scene;
        var map = Map(root);
        var created = new HashSet<Entity>();
        var added = new List<Component>();
        var changed = new HashSet<Component>();
        var references = new List<(Component Component, ComponentMember Member, Guid? Id)>();

        foreach (var node in data.Nodes)
        {
            Entity e;
            if (node.Parent is not { } parentId) e = root;
            else
            {
                if (overrides.Contains(Key(node.Id, "deleted")) || !map.TryGetValue(parentId, out var parent)) continue;
                if (!map.TryGetValue(node.Id, out e!))
                {
                    e = scene.CreateEntity(Guid.NewGuid(), node.Name, parent);
                    e.PrefabSource = node.Id;
                    map[node.Id] = e;
                    created.Add(e);
                }
                else if (e.Parent != parent) e.SetParent(parent, keepWorldPosition: false);
                if (!overrides.Contains(Key(node.Id, "name"))) e.Name = node.Name;
                if (!overrides.Contains(Key(node.Id, "active"))) e.Active = node.Active;
            }
            bool fresh = created.Contains(e);
            bool isRoot = e == root;

            var seen = new HashSet<(string, int)>();
            foreach (var (type, index, values) in node.Components)
            {
                seen.Add((type, index));
                var key = Key(node.Id, ComponentKey(type, index));
                var c = FindComponent(e, type, index);
                if (!fresh && overrides.Contains(key + "/-"))
                {
                    if (c is not null and not Transform) e.RemoveComponent(c);
                    continue;
                }
                bool isNew = false;
                if (c is null)
                {
                    if (ComponentTypes.Find(type) is not { } t || t == typeof(Transform))
                    {
                        e.AttachComponent(new MissingComponent { TypeName = type, Data = (JsonObject)values.DeepClone() }, awake: false);
                        continue;
                    }
                    c = (Component)Activator.CreateInstance(t)!;
                    e.AttachComponent(c, awake: false);
                    added.Add(c);
                    isNew = true;
                }
                if (c is MissingComponent missing)
                {
                    missing.Data = (JsonObject)values.DeepClone();
                    continue;
                }
                foreach (var m in Members.Of(c.GetType()))
                {
                    if (IsRootPlacement(c, m, isRoot) || !values.TryGetPropertyValue(m.Name, out var stored)) continue;
                    if (!isNew && !fresh && overrides.Contains($"{key}/{m.Name}")) continue;
                    if (m.Type == typeof(Entity))
                    {
                        references.Add((c, m, ParseGuid(stored)));
                        continue;
                    }
                    try
                    {
                        var v = SceneSerializer.ReadValue(stored, m.Type);
                        if (Equals(v, m.GetValue(c))) continue;
                        m.SetValue(c, v);
                        changed.Add(c);
                    }
                    catch (Exception ex) when (ex is FormatException or InvalidOperationException or ArgumentException or JsonException)
                    {
                        Log.Warn($"Prefab '{data.Name}': could not read {c.GetType().Name}.{m.Name}: {ex.Message}");
                    }
                }
            }

            // Components the prefab no longer has (unless they were added to this instance on purpose).
            if (!fresh)
                foreach (var c in e.Components.ToArray())
                {
                    if (c is Transform) continue;
                    var id = IdentityOf(e, c);
                    if (!seen.Contains(id) && !overrides.Contains(Key(node.Id, ComponentKey(id.Type, id.Index)) + "/+"))
                        e.RemoveComponent(c);
                }
        }

        // Entities the prefab no longer has (or that the instance deleted).
        var ids = data.Nodes.Select(n => n.Id).ToHashSet();
        foreach (var (source, e) in map)
            if (e != root && !e.IsDestroyed && (!ids.Contains(source) || overrides.Contains(Key(source, "deleted"))))
                scene.Destroy(e);

        foreach (var (c, m, id) in references)
        {
            var target = id is { } g && map.TryGetValue(g, out var t) && !t.IsDestroyed ? t : null;
            if (ReferenceEquals(m.GetValue(c), target)) continue;
            m.SetValue(c, target);
            changed.Add(c);
        }

        if (wake)
        {
            scene.AwakeAll(created);
            foreach (var c in added.Where(c => !created.Contains(c.Entity)))
            {
                scene.SafeCall(c, c.OnValidate, "OnValidate");
                scene.SafeCall(c, c.Awake, "Awake");
            }
            foreach (var c in changed.Where(c => !created.Contains(c.Entity) && !added.Contains(c)))
                scene.SafeCall(c, c.OnValidate, "OnValidate");
        }
        return [.. created];
    }

    static Guid? ParseGuid(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) && Guid.TryParse(s, CultureInfo.InvariantCulture, out var g) ? g : null;
}
