using System.Diagnostics;
using System.Numerics;
using Ephir.Editor.ImGuiBackend;
using Ephir.Editor.Ui;
using Ephir.Graphics;
using Ephir.Scenes;
using ImGuiNET;

namespace Ephir.Editor.Panels;

/// <summary>
/// Manages the game's Assets folder: list and grid views, a folder tree,
/// an inspector with previews, drag-and-drop import, creating new assets (right-click › New), rename and move-to-trash.
/// Follows changes on disk.
/// </summary>
sealed partial class AssetBrowser : IDisposable
{
    /// <summary>
    /// A kind of asset the "New" menu can create. <see cref="Create"/> gets the target folder (full path) and the
    /// name typed by the user; it returns the created file to select (or null) and throws to show an error in the dialog.
    /// </summary>
    public sealed record CreateItem(string Label, Icon Icon, Vector4 Tint, string DefaultName, Func<string, string> Description,
        Func<string, string, string?> Create);

    enum AssetKind { Folder, Image, Shader, Script, Scene, Prefab, Model, Material, Sound, Text, Other }

    sealed class Thumbnail
    {
        public Texture2D? Texture;
        public nint Id;
        public DateTime Stamp;
        public bool Failed;
    }

    static readonly HashSet<string> ImageExt = [".png", ".jpg", ".jpeg", ".bmp", ".tga", ".gif", ".hdr"];
    static readonly HashSet<string> SoundExt = [".wav", ".ogg", ".mp3", ".flac"];
    static readonly HashSet<string> TextExt = [".txt", ".json", ".anim", ".md", ".cs", ".xml", ".ini", ".csv", ".yaml", ".yml", ".glsl", ".hlsl", ".slang"];
    const long MaxPreviewTextBytes = 512 * 1024;

    readonly GraphicsDevice _device;
    readonly ImGuiRenderer _renderer;
    readonly EditorSettings _settings;
    readonly Toasts _toasts;
    readonly string _root;
    readonly FileSystemWatcher _watcher;
    volatile bool _dirty = true;

    string _current;
    string? _selected;
    string[] _folders = [], _files = [];
    readonly Dictionary<string, string[]> _subfolders = [];
    readonly HashSet<string> _expanded = [];
    readonly Dictionary<string, Thumbnail> _thumbnails = [];
    readonly Queue<string> _thumbnailQueue = new();
    string _search = "";

    string? _textPath;
    DateTime _textStamp;
    string _text = "";

    string? _renameTarget, _deleteTarget, _menuTarget;
    string _nameBuffer = "";
    bool _requestRename, _requestDelete, _requestMenu, _requestCreateMenu, _requestCreate;
    string? _popupError;
    CreateItem? _createItem;
    string _createFolder = "";

    /// <summary>Gets first chance to open a double-clicked file (e.g. scenes). Return true when handled.</summary>
    public Func<string, bool>? OpenHandler { get; set; }

    /// <summary>
    /// What right-click › New offers, in menu order. Folder and shader are built in; the scene editor adds
    /// scripts, scenes and prefabs.
    /// </summary>
    public List<CreateItem> CreateItems { get; } = [];

    CreateItem FolderItem => new("Folder", Icon.Folder, TintOf(AssetKind.Folder), "New Folder",
        f => $"Created inside {Relative(f)}.", (folder, name) =>
        {
            var path = Path.Combine(folder, name);
            if (Directory.Exists(path) || File.Exists(path)) throw new IOException("Something with that name already exists.");
            Directory.CreateDirectory(path);
            return path;
        });

    /// <summary>When set, prefab assets get an "Add to scene" action that calls it with the full path.</summary>
    public Action<string>? PlacePrefabHandler { get; set; }

    /// <summary>Makes a variant of a prefab file.</summary>
    public Action<string>? PrefabVariantHandler { get; set; }

    public string Root => _root;
    public string CurrentFolder => _current;
    public string? Selected => _selected;
    public void ClearSelection() => _selected = null;

    public AssetBrowser(GraphicsDevice device, ImGuiRenderer renderer, EditorSettings settings, Toasts toasts, string root)
    {
        _device = device;
        _renderer = renderer;
        _settings = settings;
        _toasts = toasts;
        _root = Path.GetFullPath(root);
        Directory.CreateDirectory(_root);
        _current = _root;
        _expanded.Add(_root);
        _watcher = new FileSystemWatcher(_root)
        {
            IncludeSubdirectories = true,
            NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            EnableRaisingEvents = true,
        };
        FileSystemEventHandler changed = (_, _) => Touch();
        _watcher.Changed += changed;
        _watcher.Created += changed;
        _watcher.Deleted += changed;
        _watcher.Renamed += (_, _) => Touch();
        RefreshDatabase();

        CreateMaterialItem();
        CreateItems.Add(new CreateItem("Shader", Icon.Shader, TintOf(AssetKind.Shader), "NewShader",
            f => $"A WGSL shader for materials in {Relative(f)}.", (folder, name) =>
            {
                var path = Path.Combine(folder, Path.HasExtension(name) ? name : name + ".wgsl");
                if (File.Exists(path)) throw new IOException("A file with that name already exists.");
                File.WriteAllText(path, ShaderTemplate(Path.GetFileNameWithoutExtension(path)));
                return path;
            }));
        CreateItems.Add(new CreateItem("Screen Effect", Icon.Effects, TintOf(AssetKind.Shader), "NewEffect",
            f => $"A WGSL shader for the whole picture and a material with it in {Relative(f)}. Pick the material in a Screen Effect component.",
            (folder, name) =>
            {
                var shader = Path.Combine(folder, Path.GetFileNameWithoutExtension(name) + ".wgsl");
                var material = Path.ChangeExtension(shader, Material.Extension);
                if (File.Exists(shader) || File.Exists(material)) throw new IOException("A file with that name already exists.");
                File.WriteAllText(shader, ScreenEffectTemplate(Path.GetFileNameWithoutExtension(shader)));
                Materials.Save(new Material { Shader = AssetPath(shader) }, AssetPath(material));
                return material;
            }));
        CreateItems.Add(new CreateItem("Sprite Animation", Icon.Play, TintOf(AssetKind.Image), "NewAnimation",
            f => _selected is { } sel && KindOf(sel) == AssetKind.Image
                ? $"Clips and transitions for {Path.GetFileName(sel)} (a .anim file) in {Relative(f)}. Play it with a Sprite Animator."
                : $"Clips and transitions for a sprite sheet (a .anim file) in {Relative(f)}. Select the sheet image first to fill it in.",
            (folder, name) =>
            {
                var path = Path.Combine(folder, Path.HasExtension(name) ? name : name + ".anim");
                if (File.Exists(path)) throw new IOException("A file with that name already exists.");
                var texture = _selected is { } sel && KindOf(sel) == AssetKind.Image ? Path.GetRelativePath(_root, sel).Replace('\\', '/') : "";
                File.WriteAllText(path, Ephir.Scenes.Animation.SpriteAnimation.Template(texture) + "\n");
                return path;
            }));
    }

    static string ShaderTemplate(string name) => $$"""
        // {{name}}.wgsl: a shader for materials. Works on meshes and sprites; pick it in a material (.mat).
        //
        // fs_main gives the color of a pixel, vs_main moves vertices. Leave one out and the usual one is used:
        //   @vertex fn vs_main(v: VsIn) -> VsOut { var moved = v; moved.position.y += sin(time()); return project(moved); }
        //
        // In i: uv, color, normal, world (position in the world), position (in pixels), front.
        // Functions: base_color(i), base_color_at(i, uv), shade(i, color), surface_normal(i), clip_alpha(alpha),
        // apply_fog(i, color) (shade does it too), time() in seconds, camera_position().

        // What the material can set. Notes after a field: @color, @toggle, @range(min, max), @default(value), then a tooltip.
        struct Params {
            glow: vec4<f32>,  // @color @default(#4f8ef7) The color of the pulse
            speed: f32,       // @range(0, 10) @default(2) How fast it pulses
        };
        @group(2) @binding(0) var<uniform> params: Params;

        // Textures go here too:
        // @group(2) @binding(1) var noise: texture_2d<f32>;
        // @group(2) @binding(2) var noise_sampler: sampler;

        @fragment
        fn fs_main(i: FsIn) -> @location(0) vec4<f32> {
            let color = base_color(i);
            clip_alpha(color.a);
            let pulse = 0.5 + 0.5 * sin(time() * params.speed);
            return shade(i, vec4<f32>(mix(color.rgb, params.glow.rgb, pulse * 0.6), color.a));
        }

        """;

    internal static string ScreenEffectTemplate(string name) => $$"""
        // {{name}}.wgsl: draws the whole picture. Pick a material with it in a Screen Effect component.
        //
        // In i: uv (0..1, from the top left), position (in pixels).
        // Functions: screen_color(uv), screen_depth(uv) (distance from the camera in world units), screen_size() in pixels,
        // base_color(i) (the picture × the material's color), time() in seconds, camera_position().

        // What the material can set. Notes after a field: @color, @toggle, @range(min, max), @default(value), then a tooltip.
        struct Params {
            strength: f32,  // @range(0, 1) @default(0.3) How far the colors drift apart at the edges
        };
        @group(2) @binding(0) var<uniform> params: Params;

        // Textures go here too:
        // @group(2) @binding(1) var noise: texture_2d<f32>;
        // @group(2) @binding(2) var noise_sampler: sampler;

        @fragment
        fn fs_main(i: FsIn) -> @location(0) vec4<f32> {
            let away = (i.uv - 0.5) * params.strength * 0.03;
            let color = vec3<f32>(screen_color(i.uv + away).r, screen_color(i.uv).g, screen_color(i.uv - away).b);
            return vec4<f32>(color, 1.0);
        }

        """;

    public string Relative(string path) => path == _root ? "Assets" : Path.Combine("Assets", Path.GetRelativePath(_root, path));

    static AssetKind KindOf(string path)
    {
        if (Directory.Exists(path)) return AssetKind.Folder;
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ImageExt.Contains(ext)) return AssetKind.Image;
        if (SoundExt.Contains(ext)) return AssetKind.Sound;
        if (ext == ".wgsl") return AssetKind.Shader;
        if (ext == ".cs") return AssetKind.Script;
        if (ext == ".scene") return AssetKind.Scene;
        if (ext == ".prefab") return AssetKind.Prefab;
        if (Models.IsModel(path)) return AssetKind.Model;
        if (ext == Material.Extension) return AssetKind.Material;
        if (TextExt.Contains(ext)) return AssetKind.Text;
        return AssetKind.Other;
    }

    static Icon IconOf(AssetKind kind) => kind switch
    {
        AssetKind.Folder => Icon.Folder,
        AssetKind.Image => Icon.Image,
        AssetKind.Shader => Icon.Shader,
        AssetKind.Script => Icon.Script,
        AssetKind.Scene => Icon.Scene,
        AssetKind.Prefab => Icon.Prefab,
        AssetKind.Model => Icon.Cube,
        AssetKind.Material => Icon.Palette,
        AssetKind.Sound => Icon.Sound,
        _ => Icon.File,
    };

    static Vector4 TintOf(AssetKind kind) => kind switch
    {
        AssetKind.Folder => Theme.Hex(0xd9a441),
        AssetKind.Image => Theme.Hex(0x4cb782),
        AssetKind.Shader => Theme.Hex(0x9a7bff),
        AssetKind.Script => Theme.Hex(0x4fbf8a),
        AssetKind.Scene => Theme.Hex(0x4f8ef7),
        AssetKind.Prefab => Theme.Hex(0x6aa6ff),
        AssetKind.Model => Theme.Hex(0xe8a25c),
        AssetKind.Material => Theme.Hex(0xd77ad0),
        AssetKind.Text => Theme.Hex(0x5b9bd5),
        AssetKind.Sound => Theme.Hex(0xe0798a),
        _ => Theme.TextSecondary,
    };

    // ================================================================ data

    /// <summary>Call once per frame before drawing anything from the browser.</summary>
    public void Update()
    {
        // Ids for new files, and meta files that follow files moved outside the editor, once the folder is quiet.
        if (_databaseDirty && DateTime.UtcNow.Ticks - Interlocked.Read(ref _lastChange) > TimeSpan.TicksPerMillisecond * 400)
            RefreshDatabase();
        Refresh();
        LoadQueuedThumbnails();
        UpdateMaterial();
    }

    volatile bool _databaseDirty;
    long _lastChange;

    void Touch()
    {
        Interlocked.Exchange(ref _lastChange, DateTime.UtcNow.Ticks);
        _databaseDirty = true;
        _dirty = true;
    }

    void RefreshDatabase()
    {
        _databaseDirty = false;
        if (!Assets.IsSourceFolder && Path.GetFullPath(Assets.Root) != _root) return;
        try { AssetDatabase.Refresh(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"Assets: {e.Message}"); }
    }

    /// <summary>A full path as a path relative to Assets with '/'.</summary>
    string AssetPath(string full) => Path.GetRelativePath(_root, full).Replace('\\', '/');

    void Refresh()
    {
        if (!_dirty) return;
        _dirty = false;
        _subfolders.Clear();
        if (!Directory.Exists(_current)) _current = _root;
        if (_selected is not null && !File.Exists(_selected) && !Directory.Exists(_selected)) _selected = null;

        _folders = SafeList(() => Directory.GetDirectories(_current));
        _files = SafeList(() => Directory.GetFiles(_current));

        foreach (var (path, thumb) in _thumbnails.ToArray())
        {
            if (File.Exists(path) && File.GetLastWriteTimeUtc(path) == thumb.Stamp) continue;
            DisposeThumbnail(thumb);
            _thumbnails.Remove(path);
        }
        if (_textPath is not null && (!File.Exists(_textPath) || File.GetLastWriteTimeUtc(_textPath) != _textStamp)) _textPath = null;
    }

    static string[] SafeList(Func<string[]> list)
    {
        try
        {
            return list().Where(p => !Path.GetFileName(p).StartsWith('.') &&
                                     !p.EndsWith(AssetDatabase.MetaExtension, StringComparison.OrdinalIgnoreCase) &&
                                     !p.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                .OrderBy(p => Path.GetFileName(p), StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (IOException) { return []; }
        catch (UnauthorizedAccessException) { return []; }
    }

    string[] SubfoldersOf(string folder)
    {
        if (!_subfolders.TryGetValue(folder, out var list))
            _subfolders[folder] = list = SafeList(() => Directory.GetDirectories(folder));
        return list;
    }

    void LoadQueuedThumbnails()
    {
        for (int i = 0; i < 2 && _thumbnailQueue.Count > 0; i++)
        {
            var path = _thumbnailQueue.Dequeue();
            if (!_thumbnails.TryGetValue(path, out var thumb) || thumb.Texture is not null || thumb.Failed) continue;
            try
            {
                thumb.Stamp = File.GetLastWriteTimeUtc(path);
                thumb.Texture = Texture2D.Load(_device, path);
                thumb.Id = _renderer.GetTextureId(thumb.Texture);
            }
            catch (Exception e)
            {
                thumb.Failed = true;
                Log.Warn($"Assets: cannot preview {Relative(path)}: {e.Message}");
            }
        }
    }

    /// <summary>An image asset for drawing in other panels; null while it loads or when it doesn't exist.</summary>
    public (nint Id, int Width, int Height)? ImageFor(string assetPath)
    {
        if (assetPath.Length == 0) return null;
        var full = Path.GetFullPath(Path.Combine(_root, assetPath));
        return File.Exists(full) && ThumbnailFor(full) is { Texture: { } t } thumb ? (thumb.Id, t.Width, t.Height) : null;
    }

    Thumbnail? ThumbnailFor(string path)
    {
        if (!_thumbnails.TryGetValue(path, out var thumb))
        {
            _thumbnails[path] = thumb = new Thumbnail();
            _thumbnailQueue.Enqueue(path);
        }
        return thumb.Texture is null ? null : thumb;
    }

    void DisposeThumbnail(Thumbnail thumb)
    {
        if (thumb.Texture is null) return;
        _renderer.Unregister(thumb.Texture);
        thumb.Texture.Dispose();
        thumb.Texture = null;
    }

    public void Navigate(string folder)
    {
        _current = folder;
        _dirty = true;
        for (var f = folder; f.Length >= _root.Length; f = Path.GetDirectoryName(f)!)
        {
            _expanded.Add(f);
            if (f == _root) break;
        }
    }

    string Describe(string path, AssetKind kind)
    {
        try
        {
            if (kind == AssetKind.Folder)
            {
                int n = SafeList(() => Directory.GetFileSystemEntries(path)).Length;
                return n == 1 ? "1 item" : $"{n} items";
            }
            var size = FormatBytes(new FileInfo(path).Length);
            var ext = Path.GetExtension(path).TrimStart('.').ToUpperInvariant();
            if (kind == AssetKind.Image && _thumbnails.TryGetValue(path, out var t) && t.Texture is { } tex)
                return $"{ext} image · {tex.Width}×{tex.Height} · {size}";
            return kind switch
            {
                AssetKind.Shader => $"WGSL shader · {size}",
                AssetKind.Material => $"Material · {size}",
                AssetKind.Script => $"C# script · {size} · double-click to edit",
                AssetKind.Scene => $"Scene · {size} · double-click to open",
                AssetKind.Prefab => $"Prefab · {size} · double-click to edit",
                AssetKind.Model => Models.Get(AssetPath(path)) is { } model ? $"3D model · {GltfLoader.Describe(model)} · {size}" : $"3D model · can't be read · {size}",
                AssetKind.Image => $"{ext} image · {size}",
                AssetKind.Sound => SoundInfo(path) is { } clip ? $"{ext} sound · {clip.Duration:0.0} s · {size} · double-click to play" : $"{ext} sound · {size}",
                _ => $"{(ext.Length > 0 ? ext : "File")} · {size}",
            };
        }
        catch (IOException) { return ""; }
    }

    public static string FormatBytes(long bytes) => bytes switch
    {
        < 1024 => $"{bytes} B",
        < 1024 * 1024 => $"{bytes / 1024.0:0.0} KB",
        _ => $"{bytes / (1024.0 * 1024.0):0.0} MB",
    };

    // ================================================================ folder tree

    void DrawFolderTree() => DrawTreeNode(_root, 0);

    void DrawTreeNode(string folder, int depth)
    {
        var children = SubfoldersOf(folder);
        bool expanded = _expanded.Contains(folder);
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var size = new Vector2(ImGui.GetContentRegionAvail().X, Theme.D(26));
        float indent = Theme.S(12) + depth * Theme.S(14);

        ImGui.PushID(folder);
        bool clicked = ImGui.InvisibleButton("##row", size);
        bool hovered = ImGui.IsItemHovered();
        AcceptDrops(folder);
        if (hovered && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            Navigate(folder);
            RequestCreateMenu(folder);
        }
        bool current = folder == _current;
        if (current || hovered) dl.AddRectFilled(pos, pos + size, Theme.U32(current ? Theme.Selected : Theme.Hover), Theme.S(7));

        var chevronCenter = new Vector2(pos.X + indent, pos.Y + size.Y / 2);
        bool overChevron = children.Length > 0 && ImGui.GetMousePos().X < chevronCenter.X + Theme.S(8);
        if (children.Length > 0)
            Icons.Draw(dl, expanded ? Icon.ChevronDown : Icon.ChevronRight, chevronCenter, Theme.S(10), Theme.U32(Theme.TextMuted));
        if (clicked)
        {
            if (overChevron)
            {
                if (!_expanded.Remove(folder)) _expanded.Add(folder);
            }
            else Navigate(folder);
        }

        var textColor = current ? Theme.Text : Theme.TextSecondary;
        Icons.Draw(dl, Icon.Folder, new Vector2(pos.X + indent + Theme.S(16), pos.Y + size.Y / 2), Theme.S(15), Theme.U32(textColor));
        ImGui.PushFont(Theme.Regular);
        dl.AddText(new Vector2(pos.X + indent + Theme.S(30), pos.Y + (size.Y - ImGui.GetTextLineHeight()) / 2), Theme.U32(textColor),
            folder == _root ? "Assets" : Path.GetFileName(folder));
        ImGui.PopFont();
        ImGui.PopID();

        if (expanded)
            foreach (var child in children) DrawTreeNode(child, depth + 1);
    }

    // ================================================================ panel

    /// <summary>The Assets panel: folder tree on the left when there is room, a toolbar, and the folder's contents.</summary>
    public void DrawPanel()
    {
        float width = ImGui.GetContentRegionAvail().X;
        if (width > Theme.S(560))
        {
            float tree = MathF.Min(Theme.S(210), width * 0.3f);
            ImGui.BeginChild("##foldertree", new Vector2(tree, 0));
            DrawFolderTree();
            ImGui.EndChild();
            ImGui.SameLine(0, Theme.S(10));
        }
        ImGui.BeginChild("##contents", Vector2.Zero, ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        DrawToolbar();
        ImGui.BeginChild("##assetlist", Vector2.Zero);
        if (_settings.AssetView == 1) DrawGrid();
        else DrawList();
        // Pad the bottom so there is always empty space to right-click.
        ImGui.Dummy(new Vector2(MathF.Max(1, ImGui.GetContentRegionAvail().X), MathF.Max(Theme.S(30), ImGui.GetContentRegionAvail().Y)));
        AcceptDrops(_current);
        if (ImGui.IsWindowHovered() && !ImGui.IsAnyItemHovered())
        {
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Left)) _selected = null;
            if (ImGui.IsMouseClicked(ImGuiMouseButton.Right)) RequestCreateMenu(_current);
        }
        ImGui.EndChild();
        ImGui.EndChild();
    }

    /// <summary>Path, search, view switch, new and open-folder; the search moves to a second row in a narrow panel.</summary>
    void DrawToolbar()
    {
        var start = ImGui.GetCursorPos() + new Vector2(0, Theme.S(3)); // the search field is a little taller than the buttons
        ImGui.SetCursorPos(start);
        float width = ImGui.GetContentRegionAvail().X, button = Theme.S(28), gap = Theme.S(4);
        float buttons = button * 3 + gap * 2;
        bool narrow = width < Theme.S(460);
        float search = narrow ? width : MathF.Min(Theme.S(240), width * 0.4f);

        float crumbs = width - buttons - Theme.S(8) - (narrow ? 0 : search + Theme.S(8));
        ImGui.BeginChild("##crumbs", new Vector2(MathF.Max(1, crumbs), button), ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        DrawBreadcrumbs();
        ImGui.EndChild();

        if (!narrow)
        {
            ImGui.SetCursorPos(start + new Vector2(width - buttons - Theme.S(8) - search, -Theme.S(3)));
            W.SearchField("##search", "Search assets…", ref _search, search);
        }
        ImGui.SetCursorPos(start + new Vector2(width - buttons, 0));
        bool grid = _settings.AssetView == 1;
        if (W.IconButton("##view", grid ? Icon.List : Icon.Tiles, grid ? "Show as a list" : "Show as a grid"))
        {
            _settings.AssetView = grid ? 0 : 1;
            _settings.Save();
        }
        ImGui.SameLine(0, gap);
        if (W.IconButton("##new", Icon.Plus, "Create a folder, script, scene, prefab… here (or right-click empty space)")) RequestCreateMenu(_current);
        ImGui.SameLine(0, gap);
        if (W.IconButton("##openfolder", Icon.External, "Open this folder in your file manager. Drag files from there onto the editor to import them."))
            OpenExternally(_current);
        ImGui.SetCursorPos(start + new Vector2(0, button + Theme.S(6)));
        if (!narrow) return;
        W.SearchField("##search", "Search assets…", ref _search, search);
    }

    void DrawBreadcrumbs()
    {
        ImGui.BeginDisabled(_current == _root);
        if (W.IconButton("##up", Icon.Up, "Up one folder", Theme.S(24))) Navigate(Path.GetDirectoryName(_current)!);
        ImGui.EndDisabled();
        ImGui.SameLine(0, Theme.S(6));

        var parts = new List<(string Name, string Path)> { ("Assets", _root) };
        var acc = _root;
        foreach (var part in Path.GetRelativePath(_root, _current).Split(Path.DirectorySeparatorChar, StringSplitOptions.RemoveEmptyEntries))
        {
            if (part == ".") continue;
            acc = Path.Combine(acc, part);
            parts.Add((part, acc));
        }

        ImGui.PushFont(Theme.Regular);
        float y = ImGui.GetCursorPosY() + (Theme.S(24) - ImGui.GetTextLineHeight()) / 2;
        for (int i = 0; i < parts.Count; i++)
        {
            if (i > 0)
            {
                ImGui.SameLine(0, Theme.S(4));
                ImGui.SetCursorPosY(y);
                W.Text("/", Theme.TextMuted);
                ImGui.SameLine(0, Theme.S(4));
            }
            ImGui.SetCursorPosY(y);
            bool last = i == parts.Count - 1;
            var size = ImGui.CalcTextSize(parts[i].Name);
            var pos = ImGui.GetCursorScreenPos();
            ImGui.PushID(i);
            if (ImGui.InvisibleButton("##crumb", size)) Navigate(parts[i].Path);
            bool hovered = ImGui.IsItemHovered();
            AcceptDrops(parts[i].Path);
            ImGui.PopID();
            ImGui.GetWindowDrawList().AddText(pos, Theme.U32(last || hovered ? Theme.Text : Theme.TextMuted), parts[i].Name);
        }
        ImGui.PopFont();
    }

    IEnumerable<string> Filtered(IEnumerable<string> paths) =>
        paths.Where(p => _search.Length == 0 || Path.GetFileName(p).Contains(_search, StringComparison.OrdinalIgnoreCase));

    /// <summary>Folders first, then files by type; small rows in as many columns as fit.</summary>
    void DrawList()
    {
        AssetKind[] order = [AssetKind.Scene, AssetKind.Prefab, AssetKind.Model, AssetKind.Script, AssetKind.Image, AssetKind.Sound, AssetKind.Shader, AssetKind.Text, AssetKind.Other];
        var items = Filtered(_folders).Concat(Filtered(_files).OrderBy(f => Array.IndexOf(order, KindOf(f)))).ToArray();
        if (items.Length == 0)
        {
            EmptyState();
            return;
        }
        float width = ImGui.GetContentRegionAvail().X, gap = Theme.S(6);
        int columns = Math.Max(1, (int)((width + gap) / (Theme.S(250) + gap)));
        float column = (width - gap * (columns - 1)) / columns;
        ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, new Vector2(gap, Theme.S(2)));
        for (int i = 0; i < items.Length; i++)
        {
            if (i % columns != 0) ImGui.SameLine(0, gap);
            DrawListRow(items[i], column);
        }
        ImGui.PopStyleVar();
    }

    void DrawListRow(string path, float width)
    {
        var kind = KindOf(path);
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var size = new Vector2(width, Theme.D(42));

        ImGui.PushID(path);
        bool clicked = ImGui.InvisibleButton("##row", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight);
        bool hovered = ImGui.IsItemHovered();
        HandleItemInput(path, kind, clicked);
        if (_selected == path || hovered)
            dl.AddRectFilled(pos, pos + size, Theme.U32(_selected == path ? Theme.AccentTint : Theme.Hover), Theme.S(6));

        float thumb = Theme.D(32);
        var min = pos + new Vector2(Theme.S(5), (size.Y - thumb) / 2);
        DrawThumb(dl, path, kind, min, min + new Vector2(thumb, thumb));

        float x = min.X + thumb + Theme.S(10), textWidth = pos.X + width - x - Theme.S(6), mid = pos.Y + size.Y / 2;
        ImGui.PushFont(Theme.Regular);
        dl.AddText(new Vector2(x, mid - ImGui.GetTextLineHeight()), Theme.U32(Theme.Text), Truncate(Path.GetFileName(path), textWidth));
        ImGui.PopFont();
        ImGui.PushFont(Theme.Small);
        dl.AddText(new Vector2(x, mid + Theme.S(1)), Theme.U32(Theme.TextMuted), Truncate(Describe(path, kind), textWidth));
        ImGui.PopFont();
        ImGui.PopID();
    }

    void DrawGrid()
    {
        var entries = Filtered(_folders).Concat(Filtered(_files)).ToArray();
        if (entries.Length == 0)
        {
            EmptyState();
            return;
        }

        float cell = _settings.ThumbnailSize switch { 0 => Theme.S(84), 2 => Theme.S(150), _ => Theme.S(112) };
        float gap = Theme.S(12);
        float labelH = Theme.S(40);
        int columns = Math.Max(1, (int)((ImGui.GetContentRegionAvail().X + gap) / (cell + gap)));
        var dl = ImGui.GetWindowDrawList();

        for (int i = 0; i < entries.Length; i++)
        {
            var path = entries[i];
            var kind = KindOf(path);
            if (i % columns != 0) ImGui.SameLine(0, gap);

            ImGui.PushID(path);
            var pos = ImGui.GetCursorScreenPos();
            var size = new Vector2(cell, cell + labelH);
            bool clicked = ImGui.InvisibleButton("##cell", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight);
            bool hovered = ImGui.IsItemHovered();
            bool selected = _selected == path;
            HandleItemInput(path, kind, clicked);

            dl.AddRectFilled(pos, pos + size, Theme.U32(selected ? Theme.AccentTint : hovered ? Theme.Hover : Theme.Surface), Theme.S(10));
            dl.AddRect(pos, pos + size, Theme.U32(selected ? Theme.Accent : Theme.Border), Theme.S(10), ImDrawFlags.None, selected ? 1.5f : 1f);
            var pad = new Vector2(Theme.S(10), Theme.S(10));
            DrawThumb(dl, path, kind, pos + pad, pos + new Vector2(cell, cell) - pad);

            ImGui.PushFont(Theme.Small);
            var name = Truncate(Path.GetFileName(path), cell - Theme.S(16));
            var ns = ImGui.CalcTextSize(name);
            dl.AddText(new Vector2(pos.X + (cell - ns.X) / 2, pos.Y + cell + Theme.S(4)), Theme.U32(Theme.Text), name);
            ImGui.PopFont();
            ImGui.PopID();
        }
    }

    void DrawThumb(ImDrawListPtr dl, string path, AssetKind kind, Vector2 min, Vector2 max)
    {
        if (kind == AssetKind.Image && ThumbnailFor(path) is { Texture: { } tex } thumb)
        {
            dl.AddRectFilled(min, max, Theme.U32(Theme.Raised), Theme.S(8));
            var (a, b) = Fit(min + new Vector2(2, 2), max - new Vector2(2, 2), tex.Width, tex.Height);
            dl.AddImage(thumb.Id, a, b);
            return;
        }
        var tint = TintOf(kind);
        dl.AddRectFilled(min, max, Theme.U32(Theme.Mix(Theme.Raised, tint, 0.14f)), Theme.S(8));
        float iconSize = MathF.Min(max.X - min.X, max.Y - min.Y) * 0.42f;
        Icons.Draw(dl, IconOf(kind), (min + max) / 2, iconSize, Theme.U32(tint));
    }

    /// <summary>ImGui payload type of an asset dragged out of this panel; <see cref="Dragged"/> says which.</summary>
    public const string AssetPayload = "EPHIR_ASSET";

    /// <summary>The asset being dragged (full path).</summary>
    public string? Dragged { get; private set; }

    /// <summary>Called inside a drop target over a folder, to accept an entity dragged from the hierarchy.</summary>
    public Action<string>? EntityDropHandler { get; set; }

    /// <summary>Drops on a folder: an entity from the hierarchy becomes a prefab there, an asset moves there.</summary>
    void AcceptDrops(string folder)
    {
        if (!ImGui.BeginDragDropTarget()) return;
        EntityDropHandler?.Invoke(folder);
        if (Dragged is { } dragged && CanMoveInto(dragged, folder))
        {
            unsafe
            {
                if (ImGui.AcceptDragDropPayload(AssetPayload).NativePtr != null) MoveInto(dragged, folder);
            }
        }
        ImGui.EndDragDropTarget();
    }

    static bool CanMoveInto(string path, string folder) =>
        (File.Exists(path) || Directory.Exists(path)) && Directory.Exists(folder) &&
        !string.Equals(Path.GetDirectoryName(path), folder, StringComparison.Ordinal) &&
        !(folder + Path.DirectorySeparatorChar).StartsWith(path + Path.DirectorySeparatorChar, StringComparison.Ordinal);

    /// <summary>Moves an asset (with its meta file, so scenes still find it) into a folder.</summary>
    void MoveInto(string path, string folder)
    {
        var target = Path.Combine(folder, Path.GetFileName(path));
        try
        {
            if (File.Exists(target) || Directory.Exists(target)) throw new IOException($"{Relative(folder)} already has a {Path.GetFileName(path)}.");
            AssetDatabase.Move(AssetPath(path), AssetPath(target));
            if (_selected == path) _selected = target;
            if (_expanded.Remove(path)) _expanded.Add(target);
            _toasts.Push("Moved", $"{Path.GetFileName(path)} → {Relative(folder)}", ToastKind.Success, 4);
            Log.Info($"Assets: moved {Relative(path)} to {Relative(folder)}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _toasts.Push("Could not move", e.Message, ToastKind.Error, 6);
        }
        _dirty = true;
    }

    void HandleItemInput(string path, AssetKind kind, bool clicked)
    {
        if (ImGui.BeginDragDropSource())
        {
            Dragged = path;
            ImGui.SetDragDropPayload(AssetPayload, IntPtr.Zero, 0);
            W.Text(Path.GetFileName(path), Theme.Text, Theme.Regular);
            if (kind is AssetKind.Prefab or AssetKind.Model) W.Text("Drop in the scene view or the hierarchy to place a copy", Theme.TextMuted, Theme.Small);
            else if (kind != AssetKind.Folder) W.Text("Drop on a matching field in the Inspector, or on a folder to move it", Theme.TextMuted, Theme.Small);
            else W.Text("Drop on a folder to move it there", Theme.TextMuted, Theme.Small);
            ImGui.EndDragDropSource();
        }
        AcceptDrops(kind == AssetKind.Folder ? path : _current);
        if (clicked) _selected = path;
        if (ImGui.IsItemHovered() && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
        {
            if (kind == AssetKind.Folder) Navigate(path);
            else if (kind == AssetKind.Sound && Audio is not null) TogglePreview(path);
            else if (OpenHandler?.Invoke(path) != true) OpenExternally(path);
        }
        if (ImGui.IsItemHovered() && ImGui.IsMouseClicked(ImGuiMouseButton.Right)) OpenMenu(path);
    }

    void EmptyState()
    {
        W.Spacing(8);
        var text = _search.Length > 0 ? "No assets match your search." : "This folder is empty";
        W.Text(text, Theme.Text, Theme.Medium);
        if (_search.Length == 0)
            W.Wrapped("Right-click here (or press +) to create a script, scene, prefab or folder, or drag files from your " +
                      "file manager onto the editor window to import them.", Theme.TextMuted, MathF.Min(Theme.S(460), ImGui.GetContentRegionAvail().X));
    }

    static (Vector2, Vector2) Fit(Vector2 min, Vector2 max, int width, int height)
    {
        var box = max - min;
        float scale = MathF.Min(box.X / width, box.Y / height);
        var size = new Vector2(width, height) * scale;
        var offset = (box - size) * 0.5f;
        return (min + offset, min + offset + size);
    }

    static string Truncate(string text, float width)
    {
        if (width <= 0 || ImGui.CalcTextSize(text).X <= width) return text;
        for (int len = text.Length - 1; len > 1; len--)
        {
            var candidate = text[..len] + "…";
            if (ImGui.CalcTextSize(candidate).X <= width) return candidate;
        }
        return text[..1];
    }

    // ================================================================ inspector

    /// <summary>Details of the selected asset. Draws into the current region.</summary>
    public void DrawInspector(bool showClose)
    {
        var path = _selected;
        if (path is null || (!File.Exists(path) && !Directory.Exists(path)))
        {
            W.Text("Nothing selected", Theme.Text, Theme.Medium);
            W.Wrapped("Select an asset to see its details and preview here.", Theme.TextMuted, ImGui.GetContentRegionAvail().X);
            return;
        }

        var kind = KindOf(path);
        var dl = ImGui.GetWindowDrawList();
        var head = ImGui.GetCursorScreenPos();
        float badge = Theme.S(36);
        DrawThumb(dl, path, kind, head, head + new Vector2(badge, badge));
        ImGui.SetCursorScreenPos(head + new Vector2(badge + Theme.S(12), 0));
        ImGui.BeginGroup();
        ImGui.PushFont(Theme.Medium);
        W.Text(Truncate(Path.GetFileName(path), ImGui.GetContentRegionAvail().X - Theme.S(36)), Theme.Text);
        ImGui.PopFont();
        W.Text(kind == AssetKind.Folder ? "Folder" : Describe(path, kind).Split(" · ")[0], Theme.TextMuted, Theme.Small);
        ImGui.EndGroup();
        if (showClose)
        {
            ImGui.SetCursorScreenPos(new Vector2(ImGui.GetCursorScreenPos().X + ImGui.GetContentRegionAvail().X - Theme.S(28), head.Y));
            if (W.IconButton("##closeinspector", Icon.Close, "Close")) _selected = null;
        }
        ImGui.SetCursorScreenPos(head + new Vector2(0, badge + Theme.S(14)));

        if (kind == AssetKind.Material) // what it's selected for comes before the details of the file
        {
            DrawMaterial(path);
            W.SectionTitle("File");
            W.Spacing(4);
        }

        W.BeginRows();
        var info = kind == AssetKind.Folder ? null : new FileInfo(path);
        W.Row("Location", Relative(Path.GetDirectoryName(path)!), Vector2.Zero, () => { });
        if (info is not null)
        {
            W.Row("Size", FormatBytes(info.Length), Vector2.Zero, () => { });
            W.Row("Modified", info.LastWriteTime.ToString("d MMM yyyy, HH:mm"), Vector2.Zero, () => { });
        }
        else
        {
            W.Row("Contents", Describe(path, kind), Vector2.Zero, () => { });
        }
        if (kind == AssetKind.Image && ThumbnailFor(path) is { Texture: { } t })
            W.Row("Dimensions", $"{t.Width} × {t.Height} pixels", Vector2.Zero, () => { });
        if (kind != AssetKind.Folder && AssetDatabase.IdOf(AssetPath(path)) is { } id)
        {
            var shown = id.ToString("N")[..12] + "…";
            W.Row("ID", "Scenes find the asset by it, so it can be renamed and moved. Click to copy.", ImGui.CalcTextSize(shown), () =>
            {
                ImGui.PushFont(Theme.Small);
                if (ImGui.Selectable(shown, false, ImGuiSelectableFlags.None, ImGui.CalcTextSize(shown)))
                {
                    ImGui.SetClipboardText(id.ToString("N"));
                    _toasts.Push("ID copied", id.ToString("N"), ToastKind.Success, 3);
                }
                ImGui.PopFont();
            });
        }
        W.EndRows();
        W.Spacing(8);

        // Actions.
        float half = (ImGui.GetContentRegionAvail().X - Theme.S(8)) / 2;
        if (kind == AssetKind.Folder)
        {
            if (W.OutlineButton("##open", Icon.Folder, "Open", half)) Navigate(path);
        }
        else if (W.OutlineButton("##open", Icon.External, "Open", half) && OpenHandler?.Invoke(path) != true) OpenExternally(path);
        ImGui.SameLine(0, Theme.S(8));
        if (W.OutlineButton("##reveal", Icon.Folder, "Show in folder", half)) OpenExternally(Path.GetDirectoryName(path)!);
        if (W.OutlineButton("##rename", Icon.Pencil, "Rename", half)) RequestRename(path);
        ImGui.SameLine(0, Theme.S(8));
        if (W.OutlineButton("##trash", Icon.Trash, OperatingSystem.IsLinux() ? "Move to trash" : "Delete", half)) RequestDelete(path);
        if (kind is AssetKind.Prefab or AssetKind.Model && PlacePrefabHandler is { } place &&
            W.OutlineButton("##place", Icon.Plus, "Add to scene", ImGui.GetContentRegionAvail().X)) place(path);

        if (kind == AssetKind.Image) DrawImportSettings(path);

        if (kind == AssetKind.Image && ThumbnailFor(path) is { Texture: { } tex } thumb)
        {
            W.SectionTitle("Preview");
            W.Spacing(4);
            float width = ImGui.GetContentRegionAvail().X;
            float scale = MathF.Min(width / tex.Width, Theme.S(320) / tex.Height);
            var size = new Vector2(tex.Width, tex.Height) * scale;
            var min = ImGui.GetCursorScreenPos();
            DrawChecker(min, min + new Vector2(width, size.Y));
            ImGui.SetCursorScreenPos(min + new Vector2((width - size.X) / 2, 0));
            ImGui.Image(thumb.Id, size);
        }

        if (kind == AssetKind.Sound) DrawSoundPreview(path);

        if (kind is AssetKind.Shader or AssetKind.Script or AssetKind.Text)
        {
            W.SectionTitle(kind == AssetKind.Text ? "Contents" : "Source", kind switch
            {
                AssetKind.Shader => "Edit in your code editor; the game reloads the shader on save.",
                AssetKind.Script => "Double-click to edit in your code editor; saving reloads it in the editor.",
                _ => null,
            });
            W.Spacing(4);
            if (kind == AssetKind.Shader) DrawShaderError(AssetPath(path));
            if (_textPath != path)
            {
                _textPath = path;
                _textStamp = File.GetLastWriteTimeUtc(path);
                var length = new FileInfo(path).Length;
                _text = length <= MaxPreviewTextBytes ? File.ReadAllText(path) : $"(File is {FormatBytes(length)}; too large to preview.)";
            }
            ImGui.PushStyleColor(ImGuiCol.FrameBg, Theme.Canvas);
            ImGui.PushStyleVar(ImGuiStyleVar.FrameRounding, Theme.S(10));
            ImGui.PushFont(Theme.Small);
            ImGui.InputTextMultiline("##text", ref _text, (uint)_text.Length + 1,
                new Vector2(-1, MathF.Max(Theme.S(160), ImGui.GetContentRegionAvail().Y)), ImGuiInputTextFlags.ReadOnly);
            ImGui.PopStyleVar();
            ImGui.PopFont();
            ImGui.PopStyleColor();
        }
    }

    // ================================================================ import settings

    string? _importPath;
    DateTime _importStamp;
    TextureImportSettings _importSaved = TextureImportSettings.Default, _import = TextureImportSettings.Default;

    static readonly string[] FilterNames = ["Pixels", "Smooth"];
    static readonly string[] WrapNames = ["Clamp", "Repeat"];

    /// <summary>The texture's import settings: changes apply with "Apply", and the game reloads the texture.</summary>
    void DrawImportSettings(string path)
    {
        var asset = AssetPath(path);
        var stamp = AssetDatabase.MetaStamp(asset);
        if (_importPath != path || _importStamp != stamp && _import == _importSaved)
        {
            _importPath = path;
            _importStamp = stamp;
            _importSaved = _import = TextureImportSettings.For(asset);
        }

        W.SectionTitle("Import", "How the game loads this texture. Saved in its .meta file next to it.");
        W.Spacing(4);
        var s = _import;
        var thumb = ThumbnailFor(path)?.Texture;
        W.BeginRows();
        W.Row("Filter", "Pixels keeps pixel art crisp; Smooth blends painted art.", new Vector2(W.SegmentedWidth(FilterNames), Theme.S(28)), () =>
        {
            int filter = s.Smooth ? 1 : 0;
            if (W.Segmented("##filter", FilterNames, ref filter, Theme.S(28))) s = s with { Smooth = filter == 1 };
        });
        W.Row("Max size", "The longest side is scaled down to this.", new Vector2(Theme.S(120), 0), () =>
        {
            ImGui.SetNextItemWidth(Theme.S(120));
            if (W.BeginCombo("##maxsize", s.MaxSize == 0 ? "Original" : $"{s.MaxSize} px"))
            {
                foreach (var size in TextureImportSettings.Sizes)
                    if (ImGui.Selectable(size == 0 ? "Original" : $"{size} px", size == s.MaxSize)) s = s with { MaxSize = size };
                ImGui.EndCombo();
            }
        });
        W.Row("Mipmaps", "Smaller copies for zoomed-out views: no shimmer, a third more memory.", new Vector2(Theme.S(40), Theme.S(22)), () =>
        {
            bool on = s.Mipmaps;
            if (W.Switch("##mipmaps", ref on)) s = s with { Mipmaps = on };
        });
        bool fits = thumb is null || TextureImporter.CanCompress(thumb.Width, thumb.Height, s);
        bool gpu = _device.SupportsBlockCompression;
        W.Row("Compression", !gpu ? "This GPU can't read compressed textures; it gets the full image."
                : fits ? "BC1/BC3 blocks: 4–8× less memory, slightly blurrier detail."
                : "Needs a width and height that divide by 4; this size stays uncompressed.",
            new Vector2(Theme.S(40), Theme.S(22)), () =>
            {
                bool on = s.Compress;
                if (W.Switch("##compress", ref on)) s = s with { Compress = on };
            });
        W.Row("Wrap", "Repeat tiles the image outside its edges (scrolling backgrounds, ground).", new Vector2(W.SegmentedWidth(WrapNames), Theme.S(28)), () =>
        {
            int wrap = s.Repeat ? 1 : 0;
            if (W.Segmented("##wrap", WrapNames, ref wrap, Theme.S(28))) s = s with { Repeat = wrap == 1 };
        });
        if (thumb is not null) W.Row("In memory", Estimate(thumb.Width, thumb.Height, s, gpu), Vector2.Zero, () => { });
        W.EndRows();
        _import = s;

        if (_import == _importSaved) return;
        W.Spacing(4);
        float half = (ImGui.GetContentRegionAvail().X - Theme.S(8)) / 2;
        if (W.OutlineButton("##revertimport", Icon.Close, "Revert", half)) _import = _importSaved;
        ImGui.SameLine(0, Theme.S(8));
        if (W.Pill("##applyimport", "Apply", height: Theme.S(32)))
        {
            try
            {
                _import.Save(asset);
                _importSaved = _import;
                _importStamp = AssetDatabase.MetaStamp(asset);
                _toasts.Push("Import settings saved", $"{Path.GetFileName(path)} is imported again.", ToastKind.Success, 3);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _toasts.Push("Could not save", e.Message, ToastKind.Error, 6);
            }
        }
    }

    /// <summary>"512 × 256 · BC3 · 3 levels · 171 KB" for an image of this size with these settings.</summary>
    static string Estimate(int width, int height, TextureImportSettings s, bool gpu)
    {
        if (s.MaxSize > 0 && Math.Max(width, height) > s.MaxSize)
        {
            float scale = (float)s.MaxSize / Math.Max(width, height);
            (width, height) = (Math.Max(1, (int)MathF.Round(width * scale)), Math.Max(1, (int)MathF.Round(height * scale)));
        }
        bool compressed = s.Compress && gpu && width % 4 == 0 && height % 4 == 0;
        int levels = s.Mipmaps ? (int)Math.Floor(Math.Log2(Math.Max(width, height))) + 1 : 1;
        double bytes = 0;
        for (int i = 0; i < levels; i++)
        {
            int w = Math.Max(1, width >> i), h = Math.Max(1, height >> i);
            bytes += compressed ? (w + 3) / 4 * ((h + 3) / 4) * 16 : w * h * 4; // BC3 at most; BC1 is half
        }
        var format = compressed ? "BC1/BC3" : "RGBA";
        return $"{width} × {height} · {format} · {levels} level{(levels == 1 ? "" : "s")} · up to {FormatBytes((long)bytes)}";
    }

    // ================================================================ sounds

    /// <summary>Plays sound previews (set by the editor). Null: no preview buttons.</summary>
    public Ephir.Audio.AudioEngine? Audio { get; set; }

    readonly Dictionary<string, (DateTime Stamp, Ephir.Audio.AudioClip? Clip, float[]? Peaks, string? Error)> _sounds = [];
    Ephir.Audio.AudioVoice? _preview;
    string? _previewPath;

    (DateTime Stamp, Ephir.Audio.AudioClip? Clip, float[]? Peaks, string? Error) SoundEntry(string path)
    {
        var stamp = File.GetLastWriteTimeUtc(path);
        if (_sounds.TryGetValue(path, out var entry) && entry.Stamp == stamp) return entry;
        try
        {
            var clip = Ephir.Audio.AudioClip.Load(path);
            entry = (stamp, clip, Peaks(clip, 160), null);
        }
        catch (Exception e) when (e is FormatException or IOException)
        {
            entry = (stamp, null, null, e.Message);
        }
        return _sounds[path] = entry;
    }

    Ephir.Audio.AudioClip? SoundInfo(string path) => SoundEntry(path).Clip;

    static float[] Peaks(Ephir.Audio.AudioClip clip, int columns)
    {
        var peaks = new float[columns];
        var samples = clip.Samples!;
        int perColumn = Math.Max(1, samples.Length / columns);
        for (int c = 0; c < columns; c++)
        {
            float max = 0;
            for (int i = c * perColumn; i < Math.Min(samples.Length, (c + 1) * perColumn); i++) max = MathF.Max(max, MathF.Abs(samples[i]));
            peaks[c] = max;
        }
        return peaks;
    }

    /// <summary>Plays (or stops) a sound file on the UI bus.</summary>
    void TogglePreview(string path)
    {
        if (_preview is { IsPlaying: true } && _previewPath == path)
        {
            _preview.Stop(0.05f);
            _preview = null;
            return;
        }
        _preview?.Stop(0.05f);
        if (Audio is null || SoundInfo(path) is not { } clip) return;
        _preview = Audio.Play(clip, new Ephir.Audio.SoundOptions { Bus = "UI" });
        _previewPath = path;
    }

    void DrawSoundPreview(string path)
    {
        var (_, clip, peaks, error) = SoundEntry(path);
        W.SectionTitle("Sound", error ?? (Audio?.HasDevice == false ? "No audio device: previews are silent." : null));
        if (clip is null || peaks is null) return;
        W.Spacing(4);
        W.BeginRows();
        W.Row("Length", $"{clip.Duration:0.00} s", Vector2.Zero, () => { });
        W.Row("Format", $"{(clip.Channels == 1 ? "Mono" : "Stereo")} · {clip.SampleRate} Hz", Vector2.Zero, () => { });
        W.EndRows();
        W.Spacing(6);

        // Waveform, with the play position while previewing.
        var dl = ImGui.GetWindowDrawList();
        float width = ImGui.GetContentRegionAvail().X, height = Theme.S(64);
        var min = ImGui.GetCursorScreenPos();
        dl.AddRectFilled(min, min + new Vector2(width, height), Theme.U32(Theme.Canvas), Theme.S(6));
        uint wave = Theme.U32(TintOf(AssetKind.Sound));
        float mid = min.Y + height / 2, column = width / peaks.Length;
        for (int i = 0; i < peaks.Length; i++)
        {
            float h = MathF.Max(1, peaks[i] * (height / 2 - Theme.S(4)));
            dl.AddRectFilled(new Vector2(min.X + i * column, mid - h), new Vector2(min.X + (i + 1) * column - 1, mid + h), wave);
        }
        bool playing = _preview is { IsPlaying: true } && _previewPath == path;
        if (playing && clip.Duration > 0)
        {
            float x = min.X + width * (float)Math.Clamp(_preview!.Time / clip.Duration, 0, 1);
            dl.AddLine(new Vector2(x, min.Y), new Vector2(x, min.Y + height), Theme.U32(Theme.Text), 2);
        }
        ImGui.Dummy(new Vector2(width, height));
        W.Spacing(6);
        if (Audio is not null && W.OutlineButton("##playsound", playing ? Icon.Stop : Icon.Play, playing ? "Stop" : "Play", width))
            TogglePreview(path);
    }

    static void DrawChecker(Vector2 min, Vector2 max)
    {
        var dl = ImGui.GetWindowDrawList();
        float s = Theme.S(8);
        uint a = Theme.U32(Theme.Hex(0x1f1f22)), b = Theme.U32(Theme.Hex(0x29292d));
        dl.AddRectFilled(min, max, a, Theme.S(8));
        for (float y = min.Y; y < max.Y; y += s)
        for (float x = min.X; x < max.X; x += s)
            if (((int)((x - min.X) / s) + (int)((y - min.Y) / s)) % 2 == 1)
                dl.AddRectFilled(new Vector2(x, y), Vector2.Min(new Vector2(x + s, y + s), max), b);
    }

    // ================================================================ actions & popups

    public void RequestNewFolder() => RequestCreate(FolderItem, _current);

    /// <summary>Opens the "New" menu for <paramref name="folder"/> at the mouse.</summary>
    public void RequestCreateMenu(string folder)
    {
        _createFolder = folder;
        _requestCreateMenu = true;
    }

    /// <summary>Asks for a name, then creates <paramref name="item"/> in <paramref name="folder"/>.</summary>
    public void RequestCreate(CreateItem item, string folder)
    {
        _createItem = item;
        _createFolder = folder;
        _nameBuffer = item.DefaultName;
        _requestCreate = true;
    }

    /// <summary>The rows of the "New" menu; picking one opens the name dialog.</summary>
    void CreateMenuRows(string folder)
    {
        foreach (var item in CreateItems.Prepend(FolderItem))
            if (MenuRow(item.Icon, item.Label + "…", item.Tint)) RequestCreate(item, folder);
    }

    void RequestRename(string path)
    {
        _renameTarget = path;
        _nameBuffer = Path.GetFileName(path);
        _requestRename = true;
    }

    void RequestDelete(string path)
    {
        if (!_settings.ConfirmTrash)
        {
            try { Delete(path); }
            catch (Exception e) { _toasts.Push("Could not remove", e.Message, ToastKind.Error); }
            return;
        }
        _deleteTarget = path;
        _requestDelete = true;
    }

    void OpenMenu(string path)
    {
        _selected = path;
        _menuTarget = path;
        _requestMenu = true;
    }

    /// <summary>Menus and dialogs, for the panel and the inspector. Call once per frame from the window root.</summary>
    public void DrawPopups()
    {
        if (_requestMenu) { ImGui.OpenPopup("##assetmenu"); _requestMenu = false; }
        if (_requestCreateMenu) { ImGui.OpenPopup("##createmenu"); _requestCreateMenu = false; }
        if (_requestRename) { ImGui.OpenPopup("##rename"); _requestRename = false; _popupError = null; }
        if (_requestDelete) { ImGui.OpenPopup("##delete"); _requestDelete = false; _popupError = null; }

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.S(6), Theme.S(6)));
        if (ImGui.BeginPopup("##assetmenu") && _menuTarget is { } target)
        {
            var kind = KindOf(target);
            if (kind == AssetKind.Folder && MenuRow(Icon.Folder, "Open")) Navigate(target);
            if (kind == AssetKind.Scene && MenuRow(Icon.Scene, "Open scene")) OpenHandler?.Invoke(target);
            if (kind == AssetKind.Model && PlacePrefabHandler is { } placeModel && MenuRow(Icon.Plus, "Add to scene")) placeModel(target);
            if (kind == AssetKind.Prefab && PlacePrefabHandler is { } place)
            {
                if (MenuRow(Icon.Plus, "Add to scene")) place(target);
                if (MenuRow(Icon.Pencil, "Edit prefab")) OpenHandler?.Invoke(target);
                if (MenuRow(Icon.Prefab, "Create variant")) PrefabVariantHandler?.Invoke(target);
            }
            if (ImGui.BeginMenu(kind == AssetKind.Folder ? "New in this folder" : "New"))
            {
                CreateMenuRows(kind == AssetKind.Folder ? target : Path.GetDirectoryName(target)!);
                ImGui.EndMenu();
            }
            if (_requestCreate) ImGui.CloseCurrentPopup();
            ImGui.Separator();
            if (kind != AssetKind.Folder && MenuRow(Icon.External, "Open externally")) OpenExternally(target);
            if (MenuRow(Icon.Folder, "Show in file manager")) OpenExternally(Path.GetDirectoryName(target)!);
            if (MenuRow(Icon.Pencil, "Rename…")) RequestRename(target);
            if (MenuRow(Icon.Trash, OperatingSystem.IsLinux() ? "Move to trash" : "Delete…", Theme.Danger)) RequestDelete(target);
            ImGui.EndPopup();
        }
        if (ImGui.BeginPopup("##createmenu"))
        {
            ImGui.PushFont(Theme.Small);
            W.Text($"  New in {Relative(_createFolder)}", Theme.TextMuted);
            ImGui.PopFont();
            CreateMenuRows(_createFolder);
            ImGui.EndPopup();
        }
        ImGui.PopStyleVar();

        // Opened after the menus so a pick from a menu shows the dialog on the same frame.
        if (_requestCreate) { ImGui.OpenPopup("##create"); _requestCreate = false; _popupError = null; }
        if (Dialog.Begin("##create"))
        {
            var item = _createItem!;
            W.Text($"New {item.Label.ToLowerInvariant()}", Theme.Text, Theme.Title);
            W.Wrapped(item.Description(_createFolder), Theme.TextMuted, Theme.S(372));
            W.Spacing(8);
            bool submit = NameField();
            if (DialogButtons("Create", submit, null))
                Try(() =>
                {
                    var created = item.Create(_createFolder, ValidName(_nameBuffer));
                    if (created is null) return;
                    _selected = created;
                    if (Path.GetDirectoryName(created) is { } dir && Directory.Exists(dir) && dir != _current) Navigate(dir);
                    _toasts.Push($"{item.Label} created", Relative(created), ToastKind.Success, 4);
                });
            Dialog.End();
        }

        if (Dialog.Begin("##rename"))
        {
            W.Text("Rename", Theme.Text, Theme.Title);
            W.Text(Relative(_renameTarget ?? ""), Theme.TextMuted);
            W.Spacing(8);
            bool submit = NameField();
            if (DialogButtons("Rename", submit, null) && _renameTarget is not null)
                Try(() =>
                {
                    var path = Path.Combine(Path.GetDirectoryName(_renameTarget)!, ValidName(_nameBuffer));
                    if (path == _renameTarget) return;
                    if (Directory.Exists(path) || File.Exists(path)) throw new IOException("Something with that name already exists.");
                    // With its meta file, so scenes and prefabs that use it still find it.
                    AssetDatabase.Move(AssetPath(_renameTarget), AssetPath(path));
                    if (_expanded.Remove(_renameTarget)) _expanded.Add(path);
                    _toasts.Push("Renamed", $"{Path.GetFileName(_renameTarget)} → {Path.GetFileName(path)}", ToastKind.Success, 4);
                    _selected = path;
                });
            Dialog.End();
        }

        if (Dialog.Begin("##delete"))
        {
            var path = _deleteTarget ?? "";
            bool trash = OperatingSystem.IsLinux();
            W.Text(trash ? "Move to trash?" : "Delete permanently?", Theme.Text, Theme.Title);
            W.Wrapped(Relative(path) + (Directory.Exists(path) ? " and everything inside it" : "") +
                      (trash ? " will be moved to the trash. You can restore it from there." : " will be deleted. This cannot be undone."),
                Theme.TextMuted, Theme.S(380));
            W.Spacing(8);
            if (DialogButtons(trash ? "Move to trash" : "Delete", false, Theme.Danger)) Try(() => Delete(path));
            Dialog.End();
        }
    }

    static bool MenuRow(Icon icon, string label, Vector4? color = null)
    {
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        var size = new Vector2(Theme.S(210), Theme.S(32));
        bool clicked = ImGui.InvisibleButton(label, size);
        if (ImGui.IsItemHovered()) dl.AddRectFilled(pos, pos + size, Theme.U32(Theme.Hover), Theme.S(7));
        var fg = Theme.U32(color ?? Theme.Text);
        Icons.Draw(dl, icon, pos + new Vector2(Theme.S(18), size.Y / 2), Theme.S(13), fg);
        ImGui.PushFont(Theme.Regular);
        dl.AddText(pos + new Vector2(Theme.S(36), (size.Y - ImGui.GetTextLineHeight()) / 2), fg, label);
        ImGui.PopFont();
        if (clicked) ImGui.CloseCurrentPopup();
        return clicked;
    }

    bool NameField()
    {
        if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(Theme.S(372));
        ImGui.PushFont(Theme.Regular);
        bool submit = ImGui.InputText("##name", ref _nameBuffer, 128, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.PopFont();
        if (_popupError is not null) W.Text(_popupError, Theme.Danger, Theme.Small);
        return submit;
    }

    /// <summary>Cancel + confirm pills, right-aligned. Returns true when confirmed.</summary>
    bool DialogButtons(string confirm, bool submitted, Vector4? danger)
    {
        if (_popupError is not null && danger is not null) W.Text(_popupError, Theme.Danger, Theme.Small);
        W.Spacing(6);
        ImGui.PushFont(Theme.Small);
        float confirmWidth = ImGui.CalcTextSize(confirm).X + Theme.S(26);
        float cancelWidth = ImGui.CalcTextSize("Cancel").X + Theme.S(26);
        ImGui.PopFont();
        ImGui.SetCursorPosX((ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X) - confirmWidth - cancelWidth - Theme.S(8));
        if (W.Pill("##cancel", "Cancel", primary: false, height: Theme.S(30)) || ImGui.IsKeyPressed(ImGuiKey.Escape))
            ImGui.CloseCurrentPopup();
        ImGui.SameLine(0, Theme.S(8));
        return W.Pill("##confirm", confirm, primary: true, height: Theme.S(30), fill: danger) || submitted;
    }

    void Try(Action action)
    {
        try
        {
            action();
            _dirty = true;
            ImGui.CloseCurrentPopup();
        }
        catch (Exception e)
        {
            _popupError = e.Message;
        }
    }

    static string ValidName(string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name is "." or ".." || name.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
            throw new IOException("That is not a valid name.");
        return name;
    }

    void Delete(string path)
    {
        // The meta file goes too (to the trash with it, so restoring both brings the asset back with its id).
        var meta = path + AssetDatabase.MetaExtension;
        string[] targets = File.Exists(meta) ? [path, meta] : [path];
        if (OperatingSystem.IsLinux())
        {
            using var p = Process.Start(new ProcessStartInfo("gio", ["trash", .. targets]) { UseShellExecute = false, RedirectStandardError = true })
                          ?? throw new IOException("Could not start 'gio trash'.");
            p.WaitForExit(5000);
            if (p.ExitCode != 0) throw new IOException($"Could not move to trash: {p.StandardError.ReadToEnd().Trim()}");
        }
        else
        {
            if (Directory.Exists(path)) Directory.Delete(path, recursive: true);
            else File.Delete(path);
            if (File.Exists(meta)) File.Delete(meta);
        }
        AssetDatabase.Forget(AssetPath(path));

        _toasts.Push(OperatingSystem.IsLinux() ? "Moved to trash" : "Deleted", Relative(path), ToastKind.Success, 4);
        Log.Info($"Assets: removed {Relative(path)}");
        if (_selected == path) _selected = null;
        _dirty = true;
    }

    /// <summary>Copies files or folders dropped from the OS into the current folder.</summary>
    public void Import(string[] paths)
    {
        int count = 0;
        foreach (var source in paths)
        {
            try
            {
                var full = Path.GetFullPath(source);
                if (full.StartsWith(_root + Path.DirectorySeparatorChar) || full == _root) continue;
                var target = UniquePath(Path.Combine(_current, Path.GetFileName(full)));
                if (Directory.Exists(full)) CopyDirectory(full, target);
                else File.Copy(full, target);
                _selected = target;
                count++;
            }
            catch (Exception e)
            {
                _toasts.Push("Import failed", $"{Path.GetFileName(source)}: {e.Message}", ToastKind.Error, 8);
            }
        }
        if (count > 0)
        {
            _toasts.Push("Assets imported", $"{count} item{(count == 1 ? "" : "s")} added to {Relative(_current)}.", ToastKind.Success);
            Log.Info($"Assets: imported {count} item(s) into {Relative(_current)}");
        }
        _dirty = true;
    }

    static string UniquePath(string path)
    {
        if (!File.Exists(path) && !Directory.Exists(path)) return path;
        var dir = Path.GetDirectoryName(path)!;
        var name = Path.GetFileNameWithoutExtension(path);
        var ext = Path.GetExtension(path);
        for (int i = 1; ; i++)
        {
            var candidate = Path.Combine(dir, $"{name} ({i}){ext}");
            if (!File.Exists(candidate) && !Directory.Exists(candidate)) return candidate;
        }
    }

    static void CopyDirectory(string source, string target)
    {
        Directory.CreateDirectory(target);
        foreach (var file in Directory.GetFiles(source)) File.Copy(file, Path.Combine(target, Path.GetFileName(file)));
        foreach (var dir in Directory.GetDirectories(source)) CopyDirectory(dir, Path.Combine(target, Path.GetFileName(dir)));
    }

    public static void OpenExternally(string path)
    {
        try
        {
            Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
        }
        catch (Exception e)
        {
            Log.Warn($"Could not open {path}: {e.Message}");
        }
    }

    public void Dispose()
    {
        _watcher.Dispose();
        foreach (var t in _thumbnails.Values) DisposeThumbnail(t);
        _thumbnails.Clear();
    }
}
