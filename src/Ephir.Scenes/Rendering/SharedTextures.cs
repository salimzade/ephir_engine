using Ephir.Graphics;

namespace Ephir.Scenes.Rendering;

/// <summary>
/// Textures of models, shared when their pixels are the same: model packs often give every file its own copy of one
/// palette. One copy saves memory, and materials with it look the same, so their meshes can be drawn together.
/// </summary>
sealed class SharedTextures
{
    sealed class Entry(ImportedTexture image, TextureFilter filter, bool repeat, bool linear, Texture2D texture)
    {
        public readonly ImportedTexture Image = image;
        public readonly TextureFilter Filter = filter;
        public readonly bool Repeat = repeat, Linear = linear;
        public readonly Texture2D Texture = texture;
        public int Users = 1;
    }

    readonly Dictionary<int, List<Entry>> _byHash = [];
    readonly Dictionary<Texture2D, (int Hash, Entry Entry)> _byTexture = [];

    public int Count => _byTexture.Count;

    public Texture2D Get(GraphicsDevice device, ImportedTexture image, TextureFilter filter, bool repeat, bool linear, string name)
    {
        int hash = Hash(image, filter, repeat, linear);
        if (_byHash.TryGetValue(hash, out var list))
            foreach (var e in list)
                if (e.Filter == filter && e.Repeat == repeat && e.Linear == linear && SamePixels(e.Image, image))
                {
                    e.Users++;
                    return e.Texture;
                }
        var texture = Texture2D.FromImported(device, image, filter, repeat, name, linear);
        var entry = new Entry(image, filter, repeat, linear, texture);
        if (list is null) _byHash[hash] = list = [];
        list.Add(entry);
        _byTexture[texture] = (hash, entry);
        return texture;
    }

    public void Release(Texture2D texture)
    {
        if (!_byTexture.TryGetValue(texture, out var found)) return;
        if (--found.Entry.Users > 0) return;
        _byTexture.Remove(texture);
        var list = _byHash[found.Hash];
        list.Remove(found.Entry);
        if (list.Count == 0) _byHash.Remove(found.Hash);
        texture.Dispose();
    }

    static int Hash(ImportedTexture image, TextureFilter filter, bool repeat, bool linear)
    {
        var h = new HashCode();
        h.Add(image.Width);
        h.Add(image.Height);
        h.Add(image.Format);
        h.Add(filter);
        h.Add(repeat);
        h.Add(linear);
        if (image.Levels.Length > 0) h.AddBytes(image.Levels[0]);
        return h.ToHashCode();
    }

    static bool SamePixels(ImportedTexture a, ImportedTexture b)
    {
        if (a.Width != b.Width || a.Height != b.Height || a.Format != b.Format || a.Levels.Length != b.Levels.Length) return false;
        for (int i = 0; i < a.Levels.Length; i++)
            if (!a.Levels[i].AsSpan().SequenceEqual(b.Levels[i])) return false;
        return true;
    }
}
