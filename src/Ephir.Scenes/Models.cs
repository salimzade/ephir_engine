using System.Numerics;
using Ephir.Graphics;
using Ephir.Scenes.Components;

namespace Ephir.Scenes;

/// <summary>
/// 3D models (glTF/GLB from Blender and other tools) read from the Assets folder: a shared cache of their data,
/// reloaded when a file changes, and placing a model in a scene as a tree of entities.
/// </summary>
public static class Models
{
    public static readonly string[] Extensions = [".glb", ".gltf"];

    sealed class Entry
    {
        public ModelData? Data;
        public DateTime Stamp;
        public bool Reported;
    }

    static readonly Dictionary<string, Entry> Cache = new(StringComparer.OrdinalIgnoreCase);
    static readonly Lock Gate = new();

    /// <summary>The built-in shapes (<see cref="PrimitiveMeshes.Names"/>) as one model, used when a renderer has no model file.</summary>
    public static ModelData Primitives { get; } = new()
    {
        Meshes = PrimitiveMeshes.Names.Select(n => PrimitiveMeshes.Get(n)!).ToList(),
    };

    /// <summary>Whether a file is a model by its extension.</summary>
    public static bool IsModel(string path) =>
        Extensions.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// The model at <paramref name="assetPath"/> (relative to Assets, may carry an id), or null when it is missing or broken.
    /// The same object is returned until the file changes and <see cref="Refresh"/> notices.
    /// </summary>
    public static ModelData? Get(string? assetPath)
    {
        if (string.IsNullOrWhiteSpace(assetPath)) return null;
        var key = Key(assetPath);
        lock (Gate)
        {
            if (!Cache.TryGetValue(key, out var entry))
            {
                Cache[key] = entry = new Entry();
                Load(key, entry);
            }
            return entry.Data;
        }
    }

    /// <summary>Reads again the models whose files changed. Returns true when any did.</summary>
    public static bool Refresh()
    {
        if (Assets.IsPacked) return false;
        bool changed = false;
        lock (Gate)
        {
            foreach (var (key, entry) in Cache)
            {
                var stamp = Assets.Stamp(key);
                if (stamp == entry.Stamp) continue;
                bool had = entry.Data is not null;
                Load(key, entry);
                if (had && entry.Data is not null) Log.Info($"Model reloaded: {key}");
                changed = true;
            }
        }
        return changed;
    }

    /// <summary>Whether <paramref name="data"/> is what <see cref="Get"/> hands out now (not replaced by a reload).</summary>
    public static bool IsCurrent(ModelData data)
    {
        lock (Gate) return Cache.Values.Any(e => ReferenceEquals(e.Data, data));
    }

    /// <summary>Forgets cached models (all, or one), so they are read again on next use.</summary>
    public static void Forget(string? assetPath = null)
    {
        lock (Gate)
        {
            if (assetPath is null) Cache.Clear();
            else Cache.Remove(Key(assetPath));
        }
    }

    static string Key(string assetPath) => AssetDatabase.Resolve(assetPath).Replace('\\', '/');

    static void Load(string key, Entry entry)
    {
        entry.Stamp = Assets.Stamp(key);
        if (!Assets.Exists(key))
        {
            if (!entry.Reported) Log.Warn($"Model not found: {key}");
            entry.Reported = true;
            entry.Data = null;
            return;
        }
        try
        {
            var folder = Path.GetDirectoryName(key) ?? "";
            entry.Data = GltfLoader.Load(Assets.ReadBytes(key), uri => Assets.ReadBytes(Path.Combine(folder, uri).Replace('\\', '/')));
            entry.Reported = false;
        }
        catch (Exception e) // a broken file can fail in many ways; none of them should stop the game
        {
            if (!entry.Reported) Log.Error($"Model '{key}' could not be read: {e.Message}");
            entry.Reported = true;
            entry.Data = null;
        }
    }

    /// <summary>
    /// Places a model in <paramref name="scene"/> as entities: a root named after the file, with one child per node of the model,
    /// each node with a mesh getting a <see cref="MeshRenderer"/>, and the root a <see cref="ModelAnimator"/> when the model
    /// has animations. The entities are ordinary ones: move, delete or add to them freely.
    /// </summary>
    /// <param name="position">The root's position, relative to <paramref name="parent"/>.</param>
    public static Entity Instantiate(Scene scene, string assetPath, Entity? parent = null, Vector3 position = default)
    {
        var path = AssetDatabase.Resolve(assetPath).Replace('\\', '/');
        var data = Get(path) ?? throw new InvalidDataException($"The model {path} could not be read; see the log.");
        var reference = AssetDatabase.Reference(path);
        var root = scene.CreateEntity(Path.GetFileNameWithoutExtension(path), parent);
        root.Transform.LocalPosition = position;
        var visiting = new HashSet<int>();
        foreach (int r in data.Roots) AddNode(scene, data, r, root, reference, visiting);
        if (data.Clips.Count > 0)
        {
            var animator = root.AddComponent<ModelAnimator>();
            animator.Model = reference;
            int idle = data.Clips.FindIndex(c => c.Name.Contains("idle", StringComparison.OrdinalIgnoreCase));
            animator.Clip = data.ClipKey(Math.Max(0, idle));
        }
        return root;
    }

    static void AddNode(Scene scene, ModelData data, int index, Entity parent, string reference, HashSet<int> visiting)
    {
        if (index < 0 || index >= data.Nodes.Count || !visiting.Add(index)) return; // a broken file could loop
        var node = data.Nodes[index];
        var e = scene.CreateEntity(node.Name, parent);
        e.Transform.LocalPosition = node.Translation;
        e.Transform.LocalRotation = node.Rotation;
        e.Transform.LocalScale = node.Scale;
        if (node.Mesh >= 0 && node.Mesh < data.Meshes.Count)
        {
            var renderer = e.AddComponent<MeshRenderer>();
            renderer.Model = reference;
            renderer.Mesh = data.MeshKey(node.Mesh);
        }
        foreach (int c in node.Children) AddNode(scene, data, c, e, reference, visiting);
        visiting.Remove(index);
    }
}
