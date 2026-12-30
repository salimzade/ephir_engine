using System.Globalization;
using System.Numerics;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ephir.Scenes;

/// <summary>The contents of a <c>.prefab</c> file: an entity tree in the same JSON form as a scene.</summary>
public sealed class PrefabData
{
    /// <param name="Prefab">On the root of a prefab placed inside this one (or this prefab's own root, for a variant): its path.</param>
    /// <param name="Source">The id of the matching entity in that other prefab.</param>
    internal sealed record Node(Guid Id, Guid? Parent, string Name, bool Active, List<(string Type, int Index, JsonObject Data)> Components,
        string? Prefab = null, Guid? Source = null, string[]? Overrides = null);

    public required string Name { get; init; }
    public required JsonArray Entities { get; init; }
    internal IReadOnlyList<Node> Nodes { get; init; } = [];
    public Guid RootId => Nodes[0].Id;

    /// <summary>The prefab this one is a variant of, or null.</summary>
    public string? Base => Nodes[0].Prefab;

    /// <summary>Every prefab this one is made of: placed inside it, its base, and what those use themselves.</summary>
    public IReadOnlySet<string> Uses { get; internal set; } = new HashSet<string>();
}

/// <summary>
/// Prefabs: entity trees saved as assets and placed in scenes as linked instances.
/// <para>
/// Every entity of an instance remembers the id of its counterpart in the prefab file (<see cref="Entity.PrefabSource"/>);
/// the instance root also stores the prefab's path. Changes made to an instance are <i>overrides</i>: when the prefab
/// changes, instances take the new values except where they were overridden. The root's position and rotation always
/// belong to the instance. Overrides are worked out by comparing the instance with the prefab and saved with the scene.
/// </para>
/// <para>
/// A prefab file can hold instances of other prefabs, saved the same way as in a scene. A <i>variant</i> is a prefab whose
/// root is such an instance: it follows its base except for its own changes. <see cref="Get"/> brings all of that up to
/// date, so an instance in a scene only has to compare itself with one complete entity tree, whatever it's made of.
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
            if (System.IO.File.Exists(full)) data = Resolve(path, Parse(System.IO.File.ReadAllText(full)));
            else Log.Warn($"Prefab not found: {path}");
        }
        catch (Exception e) when (e is IOException or JsonException or InvalidDataException)
        {
            Log.Error($"Prefab '{path}' could not be read: {e.Message}");
        }
        Library[path] = data;
        return data;
    }

    /// <summary>Forgets cached prefabs (all, or one and those made of it), so they are read from disk again.</summary>
    public static void Forget(string? path = null)
    {
        if (path is null)
        {
            Library.Clear();
            return;
        }
        path = Normalize(path);
        Library.Remove(path);
        foreach (var user in Library.Where(p => p.Value?.Uses.Contains(path) == true).Select(p => p.Key).ToList()) Library.Remove(user);
    }

    /// <summary>Whether the prefab at <paramref name="path"/> is <paramref name="other"/> or has it inside.</summary>
    public static bool Contains(string path, string other) =>
        string.Equals(Normalize(path), Normalize(other), StringComparison.OrdinalIgnoreCase) || Get(path)?.Uses.Contains(Normalize(other)) == true;

    static readonly HashSet<string> Resolving = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Brings the prefabs inside a prefab up to date with their own files.</summary>
    static PrefabData Resolve(string path, PrefabData data)
    {
        if (data.Nodes.All(n => n.Prefab is null)) return data;
        if (!Resolving.Add(path)) throw new InvalidDataException("it contains itself.");
        try
        {
            var uses = UsesOf(data);
            if (uses.Contains(path)) throw new InvalidDataException("it contains itself.");
            var scene = new Scene(data.Name);
            var root = SceneSerializer.DeserializeEntities(scene, (JsonArray)data.Entities.DeepClone(), null, newIds: false, awake: false)[0];
            var resolved = Parse(File(data.Name, SceneSerializer.SerializeEntities([root])).ToJsonString());
            resolved.Uses = uses;
            return resolved;
        }
        finally { Resolving.Remove(path); }
    }

    static HashSet<string> UsesOf(PrefabData data)
    {
        var uses = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var link in data.Nodes.Select(n => n.Prefab).OfType<string>().Distinct())
        {
            uses.Add(Normalize(link));
            if (Get(link) is { } inner) uses.UnionWith(inner.Uses);
        }
        return uses;
    }

    static JsonObject File(string name, JsonArray entities) => new() { ["ephirPrefab"] = FormatVersion, ["name"] = name, ["entities"] = entities };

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
                components,
                n["prefab"]?.GetValue<string>(),
                ParseGuid(n["source"]),
                (n["overrides"] as JsonArray)?.Select(o => o?.GetValue<string>() ?? "").ToArray()));
        }
        if (nodes.Count == 0 || nodes[0].Parent is not null) throw new InvalidDataException("A prefab must start with its root entity.");
        return new PrefabData { Name = root["name"]?.GetValue<string>() ?? "Prefab", Entities = entities, Nodes = nodes };
    }

    /// <summary>
    /// The prefab file text for <paramref name="root"/> and its children. Prefab instances among them stay linked; so does the
    /// root when it's an instance of another prefab than <paramref name="path"/>, which makes the file a variant of it.
    /// </summary>
    public static string ToJson(Entity root, string? path = null) => ToJson(root, path, out _);

    static string ToJson(Entity root, string? path, out Dictionary<Entity, Guid> ids)
    {
        var tree = root.SelfAndDescendants().ToArray();
        var inside = tree.ToHashSet();
        // Saving an instance of this same prefab: its entities go back under the ids they have in the file.
        bool own = root.PrefabPath is { } p && (path is null || string.Equals(p, Normalize(path), StringComparison.OrdinalIgnoreCase));

        var fileIds = ids = [];
        var used = new HashSet<Guid>();
        var links = new List<(string? Prefab, Guid? Source, IEnumerable<string>? Overrides)>();
        foreach (var e in tree)
        {
            var owner = e.PrefabRoot;
            Guid id = own && owner == root && e.PrefabSource is { } s && !used.Contains(s) ? s : e.Id;
            used.Add(id);
            ids[e] = id;
            if (owner is not null && (owner == root ? own : !inside.Contains(owner))) links.Add(InnerLink(e));
            else links.Add((e.PrefabPath, owner is null ? null : e.PrefabSource, e.LoadedOverrides));
        }

        var entities = SceneSerializer.SerializeEntities([root], e => fileIds.TryGetValue(e, out var id) ? id : null, prefabLinks: false);
        // The root's position and rotation belong to each instance; the prefab is authored around the origin.
        if (entities[0]?["components"]?[0]?["data"] is JsonObject transform)
        {
            transform["LocalPosition"] = new JsonArray(0f, 0f, 0f);
            transform["LocalEulerAngles"] = new JsonArray(0f, 0f, 0f);
        }

        if (links.Any(l => l.Prefab is not null))
        {
            for (int i = 0; i < links.Count; i++)
            {
                if (links[i].Source is { } source) entities[i]!["source"] = source.ToString("N");
                if (links[i].Prefab is not { } prefab) continue;
                entities[i]!["prefab"] = prefab;
                if (links[i].Overrides is { } known) entities[i]!["overrides"] = new JsonArray(known.Select(o => (JsonNode)o).ToArray());
            }
            // A scratch copy where only the links that stay are in place works out what each of them overrides.
            var scratch = SceneSerializer.DeserializeEntities(new Scene(root.Name), entities, null, newIds: false, awake: false, sync: false)[0];
            foreach (var e in scratch.SelfAndDescendants().Where(e => e.PrefabRoot is null).ToList()) e.PrefabSource = null;
            entities = SceneSerializer.SerializeEntities([scratch]);
        }
        return SceneSerializer.Compact(File(root.Name, entities).ToJsonString(Indented));
    }

    /// <summary>What an entity is one level down: its link to the prefab that its instance's own prefab has inside.</summary>
    static (string? Prefab, Guid? Source, IEnumerable<string>? Overrides) InnerLink(Entity e) =>
        e.PrefabRoot is { } owner && NodeOf(owner.PrefabPath!, e.PrefabSource) is { } node ? (node.Prefab, node.Source, node.Overrides) : default;

    static PrefabData.Node? NodeOf(string path, Guid? id) => Get(path)?.Nodes.FirstOrDefault(n => n.Id == id);

    /// <summary>
    /// The prefab an entity is the root of, also when it's inside an instance of a bigger prefab. Null for other entities.
    /// </summary>
    public static string? PathOf(Entity e) => e.PrefabPath ?? InnerLink(e).Prefab;

    /// <summary>
    /// Writes <paramref name="root"/> as the prefab at <paramref name="path"/>. Instances are not touched.
    /// Throws <see cref="InvalidOperationException"/> when the prefab would contain itself.
    /// </summary>
    public static void Save(Entity root, string path) => Save(root, path, out _);

    static void Save(Entity root, string path, out Dictionary<Entity, Guid> ids)
    {
        path = Normalize(path);
        var json = ToJson(root, path, out ids);
        var data = Parse(json);
        if (UsesOf(data).Contains(path))
            throw new InvalidOperationException($"'{Path.GetFileNameWithoutExtension(path)}' can't contain itself, also not through another prefab.");
        var full = Assets.Path(path);
        Directory.CreateDirectory(Path.GetDirectoryName(full)!);
        System.IO.File.WriteAllText(full, json);
        Forget(path);
        Library[path] = Resolve(path, data);
    }

    // ---------------------------------------------------------------- instances

    /// <summary>
    /// Saves <paramref name="entity"/> as a new prefab and turns it into an instance of it. Prefab instances below it stay
    /// linked inside the new prefab. An entity that is an instance itself gives a variant of its prefab.
    /// </summary>
    public static void Create(Entity entity, string path)
    {
        Save(entity, path, out var ids);
        Relink(entity, Normalize(path), ids);
    }

    /// <summary>Makes a prefab that follows <paramref name="basePath"/> except where it's changed.</summary>
    public static void CreateVariant(string basePath, string path, string? name = null)
    {
        var data = Get(basePath) ?? throw new FileNotFoundException($"Prefab not found: {basePath}");
        var root = SceneSerializer.DeserializeEntities(new Scene(data.Name), InstanceOf(basePath, data), null, newIds: true, awake: false)[0];
        root.Name = name ?? Path.GetFileNameWithoutExtension(path);
        Save(root, path);
    }

    /// <summary>Turns a tree that was just saved into an instance of its prefab, with everything inside belonging to it.</summary>
    static void Relink(Entity root, string path, Dictionary<Entity, Guid> ids)
    {
        foreach (var (e, id) in ids)
        {
            e.PrefabPath = null;
            e.PrefabSource = id;
            e.LoadedOverrides = null;
        }
        root.PrefabPath = path;
    }

    /// <summary>The entities of a prefab as data for a new instance: linked to this prefab only.</summary>
    static JsonArray InstanceOf(string path, PrefabData data)
    {
        var copy = (JsonArray)data.Entities.DeepClone();
        foreach (var n in copy.OfType<JsonObject>())
        {
            n.Remove("prefab");
            n.Remove("overrides");
            n["source"] = n["id"]?.DeepClone();
        }
        copy[0]!["prefab"] = Normalize(path);
        return copy;
    }

    /// <summary>Creates a linked instance of the prefab at <paramref name="path"/>.</summary>
    public static Entity Instantiate(Scene scene, string path, Entity? parent, Vector3 position)
    {
        var data = Get(path) ?? throw new FileNotFoundException($"Prefab not found: {path}");
        var root = SceneSerializer.DeserializeEntities(scene, InstanceOf(path, data), parent, newIds: true)[0];
        root.Transform.LocalPosition = position;
        return root;
    }

    public static IEnumerable<Entity> InstancesOf(Scene scene, string path) =>
        scene.All().Where(e => e.PrefabPath is { } p && string.Equals(p, Normalize(path), StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>
    /// Writes the instance's current state into its prefab and updates every other instance in the scene, also those of
    /// prefabs that have this one inside.
    /// </summary>
    public static void Apply(Entity instance)
    {
        if (instance.PrefabPath is not { } path) throw new InvalidOperationException($"'{instance.Name}' is not a prefab instance.");
        // Measured before the prefab changes. An instance around this one (in prefab mode, for example) is up to date already.
        var others = instance.Scene.All().Where(e => e != instance && e.PrefabPath is { } p && Contains(p, path)).ToList()
            .Select(e => (Entity: e, Overrides: Get(e.PrefabPath!) is { } old ? (ISet<string>)Overrides(e, old) : new HashSet<string>()))
            .ToList();

        Save(instance, path, out var ids);
        Relink(instance, Normalize(path), ids); // entities added to this instance by hand are part of the prefab now
        foreach (var (e, overrides) in others)
            if (!e.IsDestroyed && e.PrefabPath is { } p && Get(p) is { } data) Sync(e, overrides, data, wake: true);
    }

    /// <summary>Throws away the instance's overrides and additions, so it matches its prefab again.</summary>
    public static void Revert(Entity instance)
    {
        if (instance.PrefabPath is not { } path || Get(path) is not { } data) return;
        foreach (var e in instance.SelfAndDescendants().ToList())
            if (e.PrefabSource is null && e.Parent?.PrefabRoot == instance) instance.Scene.Destroy(e);
        Sync(instance, new HashSet<string>(), data, wake: true);
    }

    /// <summary>
    /// Breaks the link: the entities stay, but no longer follow the prefab. Prefabs that it had inside become instances of
    /// their own.
    /// </summary>
    public static void Unpack(Entity instance)
    {
        // Collect first: once the root loses its link, its children no longer report it as their prefab root.
        var members = instance.SelfAndDescendants().Where(e => e.PrefabRoot == instance).Select(e => (Entity: e, Link: InnerLink(e))).ToList();
        foreach (var (e, link) in members) (e.PrefabPath, e.PrefabSource) = (link.Prefab, link.Source);
        foreach (var (e, _) in members)
            if (e.PrefabRoot is null) e.PrefabSource = null; // the root of that inner prefab is gone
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
                    // The same id every time, so overrides in prefabs and scenes around this instance still find it.
                    var id = Combine(root.Id, node.Id);
                    e = scene.CreateEntity(scene.FindById(id) is null ? id : Guid.NewGuid(), node.Name, parent);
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

    /// <summary>An id made from two others, always the same for the same pair.</summary>
    static Guid Combine(Guid a, Guid b)
    {
        Span<byte> both = stackalloc byte[32], hash = stackalloc byte[32];
        a.TryWriteBytes(both);
        b.TryWriteBytes(both[16..]);
        System.Security.Cryptography.SHA256.HashData(both, hash);
        return new Guid(hash[..16]);
    }

    static Guid? ParseGuid(JsonNode? node) =>
        node is JsonValue v && v.TryGetValue<string>(out var s) && Guid.TryParse(s, CultureInfo.InvariantCulture, out var g) ? g : null;
}
