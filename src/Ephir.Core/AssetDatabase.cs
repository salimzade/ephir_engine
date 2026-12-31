using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ephir;

/// <summary>
/// Gives every asset an id that stays when the file is renamed or moved. The id lives in a small <c>.meta</c> file next
/// to the asset (<c>hero.png</c> → <c>hero.png.meta</c>), which also keeps its import settings.
/// <para>
/// Scenes and prefabs store a reference as the path with the id after it: <c>"Sprites/hero.png#9f86…"</c>. The path keeps
/// files readable; the id finds the asset after it moved (see <see cref="Reference"/> and <see cref="Resolve"/>).
/// </para>
/// <para>
/// The editor calls <see cref="Refresh"/>: it writes missing meta files, follows files that were renamed or moved outside
/// the editor, and reports moves through <see cref="Moved"/>. A game only reads the ids, from loose files or the pack.
/// </para>
/// </summary>
public static class AssetDatabase
{
    public const string MetaExtension = ".meta";

    sealed record Known(Guid Id, long Size, DateTime Stamp);

    static readonly Lock Gate = new();
    static readonly Dictionary<Guid, string> Paths = [];
    static readonly Dictionary<string, Known> Ids = new(StringComparer.OrdinalIgnoreCase);
    static string? _indexedRoot;
    static AssetPack? _indexedPack;

    /// <summary>An asset was renamed or moved (asset-relative paths, '/' separated). Raised on the thread that noticed it.</summary>
    public static event Action<string, string>? Moved;

    // ---------------------------------------------------------------- references

    /// <summary>The stored form of a reference: <c>path#id</c> when the asset has an id, else the path as it is.</summary>
    public static string Reference(string path)
    {
        if (string.IsNullOrEmpty(path)) return path ?? "";
        path = Split(path).Path;
        return IdOf(path) is { } id ? $"{path}#{id:N}" : path;
    }

    /// <summary>
    /// The current path of a stored reference: the asset with its id wherever it is now, else the path that was stored.
    /// Plain paths come back unchanged.
    /// </summary>
    public static string Resolve(string stored)
    {
        if (string.IsNullOrEmpty(stored)) return stored ?? "";
        var (path, id) = Split(stored);
        return id is { } known && PathOf(known) is { } current ? current : path;
    }

    /// <summary>"Sprites/a.png#9f86…" → ("Sprites/a.png", id). Anything else is a path without an id.</summary>
    public static (string Path, Guid? Id) Split(string stored)
    {
        int hash = stored.Length - 33;
        if (hash > 0 && stored[hash] == '#' &&
            Guid.TryParseExact(stored.AsSpan(hash + 1), "N", out var id))
            return (stored[..hash], id);
        return (stored, null);
    }

    public static Guid? IdOf(string path)
    {
        Ensure();
        lock (Gate) return Ids.TryGetValue(Normalize(path), out var known) ? known.Id : null;
    }

    public static string? PathOf(Guid id)
    {
        Ensure();
        lock (Gate) return Paths.GetValueOrDefault(id);
    }

    /// <summary>Every asset that has an id, by path.</summary>
    public static IReadOnlyDictionary<string, Guid> All()
    {
        Ensure();
        lock (Gate) return Ids.ToDictionary(p => p.Key, p => p.Value.Id, StringComparer.OrdinalIgnoreCase);
    }

    // ---------------------------------------------------------------- meta files

    /// <summary>Files that get an id: everything in Assets except scripts, meta files, hidden files and the project's settings.</summary>
    public static bool HasMeta(string path)
    {
        path = Normalize(path);
        if (path.Split('/').Any(part => part.StartsWith('.'))) return false;
        var ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
        if (ext is MetaExtension or ".cs" or ".csproj" or ".user" or ".tmp") return false;
        // Game.json, Input.json, Physics.json…: settings of the project rather than assets.
        if (!path.Contains('/') && ext == ".json") return false;
        return true;
    }

    /// <summary>The meta file's contents, or an empty object when the asset has none (or it's unreadable).</summary>
    public static JsonObject ReadMeta(string path)
    {
        var meta = Normalize(path) + MetaExtension;
        if (!Assets.Exists(meta)) return [];
        try { return JsonNode.Parse(Assets.ReadText(meta)) as JsonObject ?? []; }
        catch (Exception e) when (e is JsonException or IOException)
        {
            Log.Warn($"Assets: {meta} could not be read: {e.Message}");
            return [];
        }
    }

    /// <summary>Writes the meta file of an asset. Its id is kept (or given when it has none).</summary>
    public static void WriteMeta(string path, JsonObject meta)
    {
        path = Normalize(path);
        var id = IdOf(path) ?? Guid.NewGuid();
        var data = new JsonObject { ["id"] = id.ToString("N") };
        foreach (var (key, value) in meta)
            if (key != "id") data[key] = value?.DeepClone();
        SafeFile.WriteAllText(Assets.Path(path + MetaExtension), data.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n");
        lock (Gate) Remember(path, id);
    }

    /// <summary>When the meta file last changed, or <see cref="DateTime.MinValue"/> when there is none.</summary>
    public static DateTime MetaStamp(string path) => Assets.Stamp(Normalize(path) + MetaExtension);

    // ---------------------------------------------------------------- editing

    /// <summary>
    /// Renames or moves a file or folder inside Assets together with its meta files, so the ids stay. Paths are relative
    /// to Assets. Raises <see cref="Moved"/> for every asset that moved.
    /// </summary>
    public static void Move(string from, string to)
    {
        from = Normalize(from);
        to = Normalize(to);
        if (string.Equals(from, to, StringComparison.Ordinal)) return;
        string fullFrom = Assets.Path(from), fullTo = Assets.Path(to);
        if (File.Exists(fullTo) || Directory.Exists(fullTo)) throw new IOException($"{to} already exists.");
        Directory.CreateDirectory(System.IO.Path.GetDirectoryName(fullTo)!);

        var moves = new List<(string From, string To)>();
        if (Directory.Exists(fullFrom))
        {
            if ((to + "/").StartsWith(from + "/", StringComparison.OrdinalIgnoreCase))
                throw new IOException("A folder can't go inside itself.");
            foreach (var file in Directory.EnumerateFiles(fullFrom, "*", SearchOption.AllDirectories))
            {
                var rel = Normalize(System.IO.Path.GetRelativePath(fullFrom, file));
                if (!rel.EndsWith(MetaExtension, StringComparison.OrdinalIgnoreCase)) moves.Add(($"{from}/{rel}", $"{to}/{rel}"));
            }
            Directory.Move(fullFrom, fullTo);
        }
        else
        {
            File.Move(fullFrom, fullTo);
            if (File.Exists(fullFrom + MetaExtension) && !File.Exists(fullTo + MetaExtension)) File.Move(fullFrom + MetaExtension, fullTo + MetaExtension);
            moves.Add((from, to));
        }

        lock (Gate)
            foreach (var (a, b) in moves)
                if (Ids.Remove(a, out var known))
                {
                    Ids[b] = known;
                    Paths[known.Id] = b;
                }
        foreach (var (a, b) in moves) Moved?.Invoke(a, b);
    }

    /// <summary>Forgets an asset that was deleted and removes its meta file (or the meta files inside a deleted folder).</summary>
    public static void Forget(string path)
    {
        path = Normalize(path);
        var meta = Assets.Path(path + MetaExtension);
        if (File.Exists(meta) && !File.Exists(Assets.Path(path))) File.Delete(meta);
        lock (Gate)
            foreach (var key in Ids.Keys.Where(k => k.Equals(path, StringComparison.OrdinalIgnoreCase) ||
                                                    k.StartsWith(path + "/", StringComparison.OrdinalIgnoreCase)).ToList())
            {
                Paths.Remove(Ids[key].Id);
                Ids.Remove(key);
            }
    }

    // ---------------------------------------------------------------- indexing

    /// <summary>Drops what is known, so the next lookup reads the meta files again (after <see cref="Assets.Root"/> changed, or in tests).</summary>
    public static void Reset()
    {
        lock (Gate)
        {
            Paths.Clear();
            Ids.Clear();
            _indexedRoot = null;
            _indexedPack = null;
        }
    }

    /// <summary>Reads the ids once for the current asset folder or pack; doesn't write anything.</summary>
    static void Ensure()
    {
        var root = Assets.Root;
        var pack = Assets.Pack;
        lock (Gate)
        {
            if (_indexedRoot == root && _indexedPack == pack) return;
            Paths.Clear();
            Ids.Clear();
            _indexedRoot = root;
            _indexedPack = pack;
            if (pack is not null)
            {
                foreach (var meta in pack.Files.Where(f => f.EndsWith(MetaExtension, StringComparison.OrdinalIgnoreCase)))
                    if (ReadId(meta) is { } id) Remember(meta[..^MetaExtension.Length], id);
                return;
            }
        }
        Refresh(write: false);
    }

    /// <summary>
    /// Looks through the asset folder. With <paramref name="write"/> (the editor), assets without a meta file get one,
    /// meta files follow assets that were renamed or moved outside the editor, copies of an id get a new one, and meta
    /// files whose asset is gone are removed. Returns the moves it found (also raised through <see cref="Moved"/>).
    /// </summary>
    public static List<(string From, string To)> Refresh(bool write = true)
    {
        var moves = new List<(string From, string To)>();
        var root = Assets.Root;
        if (Assets.IsPacked || !Directory.Exists(root)) return moves;

        // What is on disk now.
        var files = new Dictionary<string, FileInfo>(StringComparer.OrdinalIgnoreCase);
        var metas = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            foreach (var full in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
            {
                var rel = Normalize(System.IO.Path.GetRelativePath(root, full));
                if (rel.Split('/').Any(part => part.StartsWith('.'))) continue;
                if (rel.EndsWith(MetaExtension, StringComparison.OrdinalIgnoreCase)) metas.Add(rel);
                else if (HasMeta(rel)) files[rel] = new FileInfo(full);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Log.Warn($"Assets: could not list {root}: {e.Message}");
            return moves;
        }

        Dictionary<string, Known> before;
        lock (Gate)
        {
            before = _indexedRoot == root ? new(Ids, StringComparer.OrdinalIgnoreCase) : [];
            _indexedRoot = root;
            _indexedPack = null;
        }

        var ids = new Dictionary<string, Known>(StringComparer.OrdinalIgnoreCase);
        var owners = new Dictionary<Guid, string>();
        var missing = new List<string>(); // assets without a (readable, unique) meta file

        foreach (var (path, info) in files.OrderBy(f => f.Key, StringComparer.Ordinal))
        {
            Guid? id = metas.Contains(path + MetaExtension) ? ReadId(path + MetaExtension) : null;
            if (id is { } g && owners.TryGetValue(g, out var other))
            {
                // A copy of another asset with its meta file: the one that had the id before keeps it.
                bool otherKeeps = !before.TryGetValue(path, out var was) || was.Id != g;
                if (!otherKeeps)
                {
                    missing.Add(other);
                    ids.Remove(other);
                }
                else id = null;
            }
            if (id is { } own)
            {
                owners[own] = path;
                ids[path] = new Known(own, info.Length, info.LastWriteTimeUtc);
            }
            else missing.Add(path);
        }

        // Meta files whose asset is gone: the asset may have moved without them.
        var orphans = metas.Select(m => m[..^MetaExtension.Length]).Where(p => !files.ContainsKey(p) && HasMeta(p)).ToList();
        var gone = before.Where(b => !files.ContainsKey(b.Key) && !ids.Values.Any(k => k.Id == b.Value.Id)).ToList();

        foreach (var path in missing.ToList())
        {
            var info = files[path];
            // Seen a moment ago under another name with the same size and time: renamed or moved by a file manager.
            var match = gone.Where(g => g.Value.Size == info.Length && g.Value.Stamp == info.LastWriteTimeUtc &&
                                        Ext(g.Key) == Ext(path)).ToList();
            string? from = match.Count == 1 ? match[0].Key : null;
            Guid? id = from is not null ? match[0].Value.Id : null;
            // Or a meta file left behind by an asset of the same name in another folder.
            if (id is null)
            {
                var same = orphans.Where(o => System.IO.Path.GetFileName(o).Equals(System.IO.Path.GetFileName(path), StringComparison.OrdinalIgnoreCase)).ToList();
                if (same.Count == 1 && ReadId(same[0] + MetaExtension) is { } orphanId && !owners.ContainsKey(orphanId))
                    (from, id) = (same[0], orphanId);
            }
            if (id is { } adopted && !owners.ContainsKey(adopted))
            {
                if (write)
                {
                    var oldMeta = Assets.Path(from! + MetaExtension);
                    var newMeta = Assets.Path(path + MetaExtension);
                    if (File.Exists(oldMeta)) MoveMeta(oldMeta, newMeta);
                    else WriteId(path, adopted);
                }
                orphans.RemoveAll(o => o.Equals(from, StringComparison.OrdinalIgnoreCase));
                gone.RemoveAll(g => g.Value.Id == adopted);
                owners[adopted] = path;
                ids[path] = new Known(adopted, info.Length, info.LastWriteTimeUtc);
                missing.Remove(path);
                moves.Add((from!, path));
                continue;
            }
            if (!write) continue;
            var fresh = Guid.NewGuid();
            WriteId(path, fresh);
            owners[fresh] = path;
            ids[path] = new Known(fresh, info.Length, info.LastWriteTimeUtc);
            missing.Remove(path);
        }

        if (write)
            foreach (var orphan in orphans)
            {
                try { File.Delete(Assets.Path(orphan + MetaExtension)); }
                catch (IOException) { }
            }

        lock (Gate)
        {
            Ids.Clear();
            Paths.Clear();
            foreach (var (path, known) in ids)
            {
                Ids[path] = known;
                Paths[known.Id] = path;
            }
        }
        foreach (var (a, b) in moves)
        {
            Log.Info($"Assets: {a} moved to {b}; references follow it");
            Moved?.Invoke(a, b);
        }
        return moves;
    }

    static string Ext(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant();

    static void MoveMeta(string from, string to)
    {
        try
        {
            if (File.Exists(to)) File.Delete(to);
            File.Move(from, to);
        }
        catch (IOException e) { Log.Warn($"Assets: could not move {from}: {e.Message}"); }
    }

    static void WriteId(string path, Guid id)
    {
        var meta = Assets.Path(path + MetaExtension);
        JsonObject data = [];
        if (File.Exists(meta))
        {
            try { data = JsonNode.Parse(File.ReadAllText(meta)) as JsonObject ?? []; }
            catch (JsonException) { }
        }
        var result = new JsonObject { ["id"] = id.ToString("N") };
        foreach (var (key, value) in data)
            if (key != "id") result[key] = value?.DeepClone();
        try { SafeFile.WriteAllText(meta, result.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n"); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"Assets: could not write {meta}: {e.Message}"); }
    }

    static Guid? ReadId(string metaPath)
    {
        try
        {
            var node = JsonNode.Parse(Assets.ReadText(metaPath));
            return node?["id"] is JsonValue v && v.TryGetValue<string>(out var s) &&
                   Guid.TryParse(s, CultureInfo.InvariantCulture, out var id) ? id : null;
        }
        catch (Exception e) when (e is JsonException or IOException or InvalidOperationException) { return null; }
    }

    static void Remember(string path, Guid id)
    {
        var full = Assets.IsPacked ? null : Assets.Path(path);
        var info = full is not null && File.Exists(full) ? new FileInfo(full) : null;
        if (Ids.Remove(path, out var old)) Paths.Remove(old.Id);
        Ids[path] = new Known(id, info?.Length ?? 0, info?.LastWriteTimeUtc ?? default);
        Paths[id] = path;
    }

    static string Normalize(string path) => AssetPack.Normalize(path.Replace('\\', '/'));
}
