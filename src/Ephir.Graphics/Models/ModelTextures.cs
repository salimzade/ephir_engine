using System.Text.Json.Nodes;
using StbImageSharp;

namespace Ephir.Graphics;

/// <summary>How the textures inside a model are imported. Kept in the <c>"model"</c> part of the model's meta file.</summary>
public sealed record ModelImportSettings
{
    /// <summary>
    /// Block-compress textures with a side of <see cref="LargeTexture"/> pixels or more: an eighth of the memory (a quarter
    /// with see-through parts), slight loss of quality. Smaller ones stay as they are.
    /// </summary>
    public bool CompressTextures { get; init; } = true;

    /// <summary>The longest side of a texture is scaled down to this many pixels. 0: its own size.</summary>
    public int MaxTextureSize { get; init; }

    public const int LargeTexture = 2048;

    public static readonly ModelImportSettings Default = new();

    /// <summary>The settings in a model's meta file (defaults when it has none).</summary>
    public static ModelImportSettings For(string assetPath) => FromJson(AssetDatabase.ReadMeta(assetPath)["model"]);

    public static ModelImportSettings FromJson(JsonNode? node) => node is not JsonObject o ? Default : new ModelImportSettings
    {
        CompressTextures = o["compressTextures"]?.GetValue<bool>() ?? true,
        MaxTextureSize = Math.Max(0, o["maxTextureSize"]?.GetValue<int>() ?? 0),
    };
}

/// <summary>Gets the images inside models ready for the GPU, several at a time.</summary>
public static class ModelTextures
{
    /// <summary>A texture of a model in one of its uses.</summary>
    /// <param name="Index">In <see cref="ModelData.Textures"/>.</param>
    /// <param name="Linear">The pixels are numbers (normals, roughness), not colors.</param>
    public readonly record struct Use(int Index, bool Linear);

    /// <summary>Images are decoded side by side until they have this many pixels together (two of 8192×8192): each takes 5 bytes per pixel.</summary>
    const long PixelsAtOnce = 2 * 8192L * 8192;

    /// <summary>The textures that a model's materials use.</summary>
    public static List<Use> Used(ModelData model)
    {
        var uses = new List<Use>();
        void Add(int index, bool linear)
        {
            if (index >= 0 && index < model.Textures.Count && model.Textures[index].Encoded is not null && !uses.Contains(new(index, linear)))
                uses.Add(new(index, linear));
        }
        foreach (var m in model.Materials)
        {
            Add(m.BaseColorTexture, false);
            Add(m.MetallicRoughnessTexture, true);
            Add(m.NormalTexture, true);
            Add(m.OcclusionTexture, true);
        }
        return uses;
    }

    /// <summary>How one of a model's textures is imported, and whether that is slow enough to keep the result.</summary>
    static (TextureImportSettings Settings, bool Keep, long Pixels) Plan(ModelTexture texture, bool linear, ModelImportSettings import, int maxSize)
    {
        using var stream = new MemoryStream(texture.Encoded!, writable: false);
        var (width, height) = ImageInfo.FromStream(stream) is { } info ? (info.Width, info.Height) : (0, 0);
        int size = Math.Max(width, height);
        int limit = import.MaxTextureSize > 0 ? Math.Min(import.MaxTextureSize, maxSize) : maxSize;
        // Compressed blocks blur normals and mix up numbers; only colors take them well.
        bool compress = import.CompressTextures && !linear && Math.Min(size, limit) >= ModelImportSettings.LargeTexture;
        var settings = new TextureImportSettings
        {
            Smooth = texture.Smooth,
            Mipmaps = texture.Smooth,
            Repeat = texture.Repeat,
            Compress = compress,
            MaxSize = size > limit ? limit : 0,
            Linear = linear,
        };
        return (settings, compress, (long)width * height);
    }

    /// <summary>
    /// The textures in <paramref name="uses"/>, imported on all cores. They come a few at a time, so that a model with
    /// many big ones doesn't need the memory for all of them at once. A broken image is logged and left out.
    /// </summary>
    /// <param name="assetPath">The model's file, for its settings and the cache; null for a model that isn't an asset.</param>
    /// <param name="maxSize">The biggest texture the GPU takes.</param>
    public static IEnumerable<(Use Use, ImportedTexture Image)> Import(ModelData model, IReadOnlyList<Use> uses, string? assetPath, bool canCompress, int maxSize)
    {
        var import = assetPath is null ? ModelImportSettings.Default : ModelImportSettings.For(assetPath);
        var id = assetPath is null ? null : AssetDatabase.IdOf(assetPath);
        int next = 0;
        while (next < uses.Count)
        {
            var batch = new List<(Use Use, TextureImportSettings Settings, bool Keep)>();
            for (long pixels = 0; next < uses.Count; next++)
            {
                var use = uses[next];
                (TextureImportSettings Settings, bool Keep, long Pixels) plan;
                try { plan = Plan(model.Textures[use.Index], use.Linear, import, maxSize); }
                catch (Exception e)
                {
                    Warn(use, e);
                    continue;
                }
                if (batch.Count > 0 && pixels + plan.Pixels > PixelsAtOnce) break;
                pixels += plan.Pixels;
                batch.Add((use, plan.Settings, plan.Keep));
            }
            var images = new ImportedTexture?[batch.Count];
            Parallel.For(0, batch.Count, i =>
            {
                var (use, settings, keep) = batch[i];
                var file = model.Textures[use.Index].Encoded!;
                try
                {
                    images[i] = keep
                        ? TextureImporter.LoadEmbedded(id, use.Index, file, settings, canCompress)
                        : TextureImporter.Import(file, settings, canCompress);
                }
                catch (Exception e) { Warn(use, e); } // a broken image can fail in many ways
            });
            for (int i = 0; i < images.Length; i++)
            {
                if (images[i] is not { } image) continue;
                images[i] = null;
                yield return (batch[i].Use, image);
            }
        }

        void Warn(Use use, Exception e) => Log.Warn($"{assetPath ?? "Model"}: texture '{model.Textures[use.Index].Name}' could not be decoded: {e.Message}");
    }

    /// <summary>
    /// For a built game's pack: the model's big textures, ready for the GPU, so the game doesn't import them at start.
    /// </summary>
    public static IEnumerable<(string Path, byte[] Bytes)> ForPack(string assetPath, Guid id)
    {
        var model = GltfLoader.Load(Assets.ReadBytes(assetPath), GltfLoader.Neighbors(assetPath), imagesOnly: true);
        var import = ModelImportSettings.For(assetPath);
        foreach (var use in Used(model))
        {
            var texture = model.Textures[use.Index];
            (TextureImportSettings Settings, bool Keep, long Pixels) plan;
            try { plan = Plan(texture, use.Linear, import, maxSize: int.MaxValue); }
            catch (Exception) { continue; } // the game says so when it loads the model
            if (!plan.Keep) continue;
            var image = TextureImporter.LoadEmbedded(id, use.Index, texture.Encoded!, plan.Settings, canCompress: true);
            using var stream = new MemoryStream();
            image.Write(stream, TextureImporter.EmbeddedKey(texture.Encoded!, plan.Settings, canCompress: true));
            yield return (TextureImporter.PackedPath(id, use.Index), stream.ToArray());
        }
    }
}
