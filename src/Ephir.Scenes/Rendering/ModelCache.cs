using Ephir.Graphics;

namespace Ephir.Scenes.Rendering;

/// <summary>
/// Models on the GPU, made on first use from <see cref="Models"/> and shared; made again when the file changes.
/// </summary>
public sealed class ModelCache : IDisposable
{
    readonly GraphicsDevice _device;
    readonly TextureCache _textures;
    readonly MaterialCache _materials;
    readonly Dictionary<ModelData, RenderModel> _models = [];
    readonly SharedTextures _shared = new();

    /// <summary>Textures on the GPU for all models; fewer than they have when files share the same image.</summary>
    internal int TextureCount => _shared.Count;
    RenderModel? _primitives;
    double _lastPoll;
    const long BigLoad = 64 << 20;

    internal ModelCache(GraphicsDevice device, TextureCache textures, MaterialCache materials)
    {
        _device = device;
        _textures = textures;
        _materials = materials;
    }

    /// <summary>The model at an asset-relative path, or null when the path is empty or the file is missing or broken.</summary>
    public RenderModel? Get(string? assetPath) => Models.Get(assetPath) is { } data ? For(data, assetPath!) : null;

    /// <summary>The built-in shapes: <c>Primitives.Mesh("Cube")</c>.</summary>
    public RenderModel Primitives => _primitives ??= new RenderModel(_device, _materials.MeshProgram, Models.Primitives, _textures.White, "primitives");

    RenderModel For(ModelData data, string name)
    {
        if (!_models.TryGetValue(data, out var model))
        {
            var path = AssetDatabase.Resolve(name).Replace('\\', '/');
            long before = GC.GetTotalAllocatedBytes();
            _models[data] = model = new RenderModel(_device, _materials.MeshProgram, data, _textures.White, path, path, _shared);
            // A big scan leaves up to a gigabyte of decoded images behind, and the game may not allocate enough to clean them up for minutes.
            if (GC.GetTotalAllocatedBytes() - before > BigLoad) GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true);
        }
        return model;
    }

    /// <summary>Reloads changed files and frees the GPU copies of models that were replaced. Cheap; call once per frame.</summary>
    public void Poll(double time)
    {
        if (Assets.IsPacked || time - _lastPoll < 0.75) return;
        _lastPoll = time;
        if (!Models.Refresh()) return;
        // A reloaded file is a new ModelData: drop GPU models whose data the cache no longer hands out.
        foreach (var (data, model) in _models.ToList())
        {
            if (Models.IsCurrent(data)) continue;
            model.Dispose();
            _models.Remove(data);
        }
    }

    public void Dispose()
    {
        foreach (var m in _models.Values) m.Dispose();
        _models.Clear();
        _primitives?.Dispose();
        _primitives = null;
    }
}
