using System.Numerics;
using Ephir.Build;
using Ephir.Editor.ImGuiBackend;
using Ephir.Editor.Panels;
using Ephir.Editor.Ui;
using Ephir.Graphics;
using ImGuiNET;

namespace Ephir.Editor;

/// <summary>
/// The Project Hub: the list of games, making a new one anywhere on disk, and opening one in the editor. Each game opens
/// as a program of its own (its editor is part of it), so the hub can stay open beside them.
/// </summary>
/// <example><code>
/// using var hub = new HubWindow { Overlay = new ProjectHub() };
/// hub.Run();
/// </code></example>
public sealed class ProjectHub : IGameOverlay
{
    enum Page { Projects, New }

    readonly EditorSettings _settings = EditorSettings.Load();
    readonly ProjectList _list = new();
    EphirGame _game = null!;
    ImGuiRenderer _renderer = null!;
    ImGuiInput _input = null!;
    Toasts _toasts = null!;
    Action<string[]> _onDrop = null!;
    Page _page;
    string _search = "", _openPath = "";
    double _nextRefresh;

    // New project form.
    string _name = "", _location = Engine.DefaultProjectsFolder, _enginePath = Engine.SourceFolder ?? "", _version = Engine.Version;
    int _engineKind = Engine.SourceFolder is null ? 1 : 0; // 0: engine folder, 1: packages
    GameStyle _style;
    string _formError = "";

    // Opening: the project being compiled and how it ended. Written by the compile task, read by the frame.
    Task? _opening;
    CancellationTokenSource? _cancel;
    string _openingName = "", _openError = "", _openErrorName = "";

    // The system's folder dialog while it is open, and what to do with the folder chosen in it.
    Task<string?>? _picking;
    Action<string>? _picked;

    /// <summary>A game's folder or .csproj to open in the editor as soon as the Hub is up.</summary>
    public string? OpenAtStart { get; init; }

    public void Attach(EphirGame game)
    {
        _game = game;
        ImGui.CreateContext();
        var io = ImGui.GetIO();
        io.BackendFlags |= ImGuiBackendFlags.RendererHasVtxOffset;
        unsafe { io.NativePtr->IniFilename = null; }
        Theme.LoadFonts(EditorSettings.UiScales[Math.Clamp(_settings.UiScale, 0, EditorSettings.UiScales.Length - 1)]);
        Theme.Apply(_settings);
        _renderer = new ImGuiRenderer(game.Graphics);
        _renderer.RebuildFontAtlas();
        _input = new ImGuiInput(game.Input.Raw);
        _toasts = new Toasts();
        _onDrop = paths =>
        {
            if (paths.Length > 0) Open(paths[0]);
        };
        game.Window.FilesDropped += _onDrop;
        if (_list.Entries.Count == 0) _page = Page.New;
        if (OpenAtStart is { Length: > 0 } path) Open(path);
    }

    public void BeginFrame(GameTime time)
    {
        // Other programs (an editor that opened, `ephir new`) add projects: look again now and then.
        if (time.TotalTime >= _nextRefresh && !ImGui.IsAnyItemActive())
        {
            _list.Load();
            _nextRefresh = time.TotalTime + 3;
        }
        if (_opening is { IsCompleted: true } done) Finished(done);
        if (_picking is { IsCompleted: true } picked) Picked(picked);
    }

    public bool ShouldUpdateGame() => true;

    public void Render(Frame frame, Action<Frame> renderGame)
    {
        var io = ImGui.GetIO();
        var (ww, wh) = _game.Window.Size;
        var (fw, fh) = _game.Window.FramebufferSize;
        io.DisplaySize = new Vector2(ww, wh);
        io.DisplayFramebufferScale = ww > 0 && wh > 0 ? new Vector2((float)fw / ww, (float)fh / wh) : Vector2.One;
        io.DeltaTime = MathF.Max(_game.Time.UnscaledDeltaTime, 1e-4f);

        ImGui.NewFrame();
        Draw(io.DisplaySize);
        _input.UpdateCursor(false);
        ImGui.Render();
        using var pass = frame.BeginPass(Color.FromSrgb(0x07, 0x07, 0x08));
        _renderer.Render(pass, ImGui.GetDrawData(), fw, fh);
    }

    // ---------------------------------------------------------------- layout

    void Draw(Vector2 display)
    {
        ImGui.SetNextWindowPos(Vector2.Zero);
        ImGui.SetNextWindowSize(display);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Theme.Canvas);
        ImGui.Begin("##hub", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings |
                             ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoScrollWithMouse);
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(3);

        float side = Theme.S(240);
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(Vector2.Zero, new Vector2(side, display.Y), Theme.U32(Theme.Chrome));
        dl.AddLine(new Vector2(side, 0), new Vector2(side, display.Y), Theme.U32(Theme.BorderSubtle));
        DrawSide(side, display.Y);
        ImGui.SameLine(0, 0);
        DrawContent(display.X - side, display.Y);
        _toasts.Draw(display - new Vector2(Theme.S(16), Theme.S(16)));
        ImGui.End();
    }

    void DrawSide(float width, float height)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.S(12), Theme.S(16)));
        ImGui.BeginChild("##side", new Vector2(width, height), ImGuiChildFlags.AlwaysUseWindowPadding, ImGuiWindowFlags.NoScrollbar);
        var dl = ImGui.GetWindowDrawList();
        var at = ImGui.GetCursorScreenPos();
        float s = Theme.S(34);
        dl.AddRectFilled(at, at + new Vector2(s, s), Theme.U32(Theme.Mix(Theme.Raised, Theme.Accent, 0.35f)), Theme.S(9));
        Icons.Draw(dl, Icon.Logo, at + new Vector2(s, s) / 2, Theme.S(18), Theme.U32(Theme.Text));
        ImGui.SetCursorScreenPos(at + new Vector2(s + Theme.S(10), Theme.S(1)));
        ImGui.BeginGroup();
        W.Text("Ephir", Theme.Text, Theme.Medium);
        W.Text("Project Hub", Theme.TextMuted, Theme.Small);
        ImGui.EndGroup();
        ImGui.SetCursorScreenPos(at + new Vector2(0, s + Theme.S(22)));

        if (W.NavItem("##navprojects", Icon.List, "Projects", _page == Page.Projects)) _page = Page.Projects;
        if (W.NavItem("##navnew", Icon.Plus, "New project", _page == Page.New)) OpenForm();
        if (W.NavItem("##navopen", Icon.Folder, "Open project", false)) BrowseForProject();

        ImGui.SetCursorPosY(height - Theme.S(62));
        W.Text($"Ephir {Engine.Version}", Theme.TextSecondary, Theme.Small);
        W.Wrapped(Engine.SourceFolder is { } src ? $"From {src}" : "From packages", Theme.TextMuted, width - Theme.S(24), Theme.Small);
        ImGui.EndChild();
        ImGui.PopStyleVar();
    }

    void DrawContent(float width, float height)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.S(40), Theme.S(28)));
        ImGui.BeginChild("##content", new Vector2(width, height), ImGuiChildFlags.AlwaysUseWindowPadding);
        float max = MathF.Min(ImGui.GetContentRegionAvail().X, Theme.S(820));
        ImGui.BeginChild("##page", new Vector2(max, 0), ImGuiChildFlags.AutoResizeY, ImGuiWindowFlags.NoScrollbar);
        DrawOpening();
        if (_page == Page.Projects) DrawProjects();
        else DrawNew();
        ImGui.EndChild();
        ImGui.EndChild();
        ImGui.PopStyleVar();
    }

    // ---------------------------------------------------------------- projects

    void DrawProjects()
    {
        W.PageHeader("Projects", "Click a game to open it in the editor. Open a project's folder, or drop it on this window, to add it.");
        W.Spacing(10);
        float pills = W.PillWidth("Open project", icon: true) + W.PillWidth("New project", icon: true) + Theme.S(8);
        W.SearchField("##search", "Search projects", ref _search, ImGui.GetContentRegionAvail().X - pills - Theme.S(10));
        ImGui.SameLine(0, Theme.S(10));
        ImGui.BeginDisabled(_picking is not null || _opening is not null);
        if (W.Pill("##open", "Open project", Icon.Folder, primary: false, height: ImGui.GetFrameHeight())) BrowseForProject();
        ImGui.EndDisabled();
        ImGui.SameLine(0, Theme.S(8));
        if (W.Pill("##new", "New project", Icon.Plus, height: ImGui.GetFrameHeight())) OpenForm();
        W.Spacing(10);

        var shown = _list.Entries.Where(e => _search.Length == 0 || e.Name.Contains(_search, StringComparison.OrdinalIgnoreCase) ||
                                            e.Folder.Contains(_search, StringComparison.OrdinalIgnoreCase)).ToList();
        if (_list.Entries.Count == 0) W.Wrapped("No projects yet. Make one, or add one that exists below.", Theme.TextMuted, ImGui.GetContentRegionAvail().X);
        else if (shown.Count == 0) W.Wrapped("No project matches.", Theme.TextMuted, ImGui.GetContentRegionAvail().X);
        foreach (var entry in shown) DrawEntry(entry);

        W.SectionTitle("Add a project", "A folder with a game's .csproj, such as one made with `ephir new` or the engine's samples.");
        W.Spacing(4);
        float open = W.PillWidth("Open"), browse = W.PillWidth("Browse…");
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X - open - browse - Theme.S(18));
        bool enter = ImGui.InputTextWithHint("##openpath", "Folder or .csproj", ref _openPath, 1024, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.SameLine(0, Theme.S(8));
        BrowseButton("##browseopen", _openPath, folder => _openPath = folder);
        ImGui.SameLine(0, Theme.S(10));
        ImGui.BeginDisabled(_openPath.Trim().Length == 0);
        if ((W.Pill("##openbutton", "Open", primary: false, height: ImGui.GetFrameHeight()) || enter) && _openPath.Trim().Length > 0) Open(_openPath.Trim());
        ImGui.EndDisabled();
    }

    void DrawEntry(ProjectEntry entry)
    {
        ImGui.PushID(entry.File);
        var start = ImGui.GetCursorScreenPos();
        float width = ImGui.GetContentRegionAvail().X, height = Theme.D(64);
        bool exists = entry.Exists, busy = _opening is not null;
        // The row is one button; its icon buttons are drawn over it afterwards.
        ImGui.SetNextItemAllowOverlap();
        bool clicked = ImGui.InvisibleButton("##row", new Vector2(width, height));
        bool hovered = ImGui.IsItemHovered();
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(start, start + new Vector2(width, height), Theme.U32(hovered && exists ? Theme.Hover : Theme.Canvas), Theme.S(12));
        dl.AddRect(start, start + new Vector2(width, height), Theme.U32(Theme.Border), Theme.S(12));

        float s = Theme.S(36);
        var badge = start + new Vector2(Theme.S(14), (height - s) / 2);
        dl.AddRectFilled(badge, badge + new Vector2(s, s), Theme.U32(Theme.Mix(Theme.Raised, Theme.Accent, exists ? 0.3f : 0.05f)), Theme.S(9));
        var letter = entry.Name.FirstOrDefault(char.IsLetterOrDigit);
        var initial = letter == default ? "?" : char.ToUpperInvariant(letter).ToString();
        ImGui.PushFont(Theme.Medium);
        dl.AddText(badge + (new Vector2(s, s) - ImGui.CalcTextSize(initial)) / 2, Theme.U32(Theme.Text), initial);
        ImGui.PopFont();

        ImGui.SetCursorScreenPos(start + new Vector2(Theme.S(64), Theme.D(12)));
        ImGui.BeginGroup();
        W.Text(entry.Name, exists ? Theme.Text : Theme.TextMuted, Theme.Medium);
        W.Text(exists ? entry.Folder : $"Missing: {entry.Folder}", exists ? Theme.TextMuted : Theme.Warning, Theme.Small);
        ImGui.EndGroup();

        var when = Ago(entry.Opened);
        ImGui.PushFont(Theme.Small);
        float buttons = Theme.S(76);
        dl.AddText(start + new Vector2(width - buttons - ImGui.CalcTextSize(when).X - Theme.S(16), (height - ImGui.GetTextLineHeight()) / 2),
            Theme.U32(Theme.TextMuted), when);
        ImGui.PopFont();

        ImGui.SetCursorScreenPos(start + new Vector2(width - buttons, (height - Theme.S(28)) / 2));
        bool remove = false;
        if (exists)
        {
            if (W.IconButton("##files", Icon.Folder, "Show the project's files")) AssetBrowser.OpenExternally(entry.Folder);
            ImGui.SameLine(0, Theme.S(6));
        }
        else ImGui.SetCursorScreenPos(ImGui.GetCursorScreenPos() + new Vector2(Theme.S(34), 0));
        if (W.IconButton("##remove", Icon.Close, "Take it off the list (its files stay)")) remove = true;

        ImGui.SetCursorScreenPos(start + new Vector2(0, height + Theme.D(8)));
        ImGui.Dummy(Vector2.Zero);
        ImGui.PopID();

        if (remove) _list.Remove(entry.File);
        else if (clicked && exists && !busy) Open(entry.File);
    }

    static string Ago(DateTime utc)
    {
        if (utc == DateTime.MinValue) return "";
        var age = DateTime.UtcNow - utc;
        if (age.TotalMinutes < 1) return "just now";
        if (age.TotalHours < 1) return $"{(int)age.TotalMinutes} min ago";
        if (age.TotalDays < 1) return $"{(int)age.TotalHours} h ago";
        if (age.TotalDays < 2) return "yesterday";
        if (age.TotalDays < 30) return $"{(int)age.TotalDays} days ago";
        return utc.ToLocalTime().ToString("d MMM yyyy");
    }

    // ---------------------------------------------------------------- new project

    void OpenForm()
    {
        _page = Page.New;
        _formError = "";
    }

    void DrawNew()
    {
        W.PageHeader("New project", "A game in a folder of its own, anywhere on disk. It opens in the editor when it's made.");
        W.Spacing(8);
        var field = new Vector2(Theme.S(340), ImGui.GetFrameHeight());

        W.SectionTitle("Game");
        W.Spacing(4);
        W.BeginRows();
        W.Row("Name", "As players see it. The code's names are made from it.", field, () =>
        {
            ImGui.SetNextItemWidth(field.X);
            if (ImGui.InputTextWithHint("##name", "Castle Keeper", ref _name, 64)) _formError = "";
        });
        W.Row("Location", "The project gets a folder of its own in here.", field, () =>
        {
            ImGui.SetNextItemWidth(field.X - W.PillWidth("Browse…") - Theme.S(8));
            ImGui.InputText("##location", ref _location, 1024);
            ImGui.SameLine(0, Theme.S(8));
            BrowseButton("##browselocation", _location, folder => _location = folder);
        });
        W.EndRows();
        var name = _name.Trim();
        var problem = name.Length == 0 ? null : ProjectTemplate.CheckName(name);
        string? folder = name.Length > 0 && problem is null && _location.Trim().Length > 0 ? SafeFolder() : null;
        if (problem is not null) W.Wrapped(problem, Theme.Warning, ImGui.GetContentRegionAvail().X, Theme.Small);
        else if (folder is not null) W.Wrapped($"Folder: {folder}", Theme.TextMuted, ImGui.GetContentRegionAvail().X, Theme.Small);

        W.SectionTitle("Kind of game", "Where its scenes start: the camera and gravity. Any scene can change them later.");
        W.Spacing(4);
        SceneEditing.SceneEditor.StylePicker("##style", ref _style, ImGui.GetContentRegionAvail().X, Theme.S(88));

        W.SectionTitle("Engine", "Where the game gets Ephir from.");
        W.Spacing(4);
        float w = (ImGui.GetContentRegionAvail().X - Theme.S(12)) / 2;
        var card = new Vector2(w, Theme.S(104));
        ImGui.BeginDisabled(Engine.SourceFolder is null && _enginePath.Length == 0);
        if (W.ChoiceCard("##enginefolder", Icon.Folder, "Engine folder", "Builds the engine from its source: changes to it show up at once. For engine work.", _engineKind == 0, card))
            _engineKind = 0;
        ImGui.EndDisabled();
        ImGui.SameLine(0, Theme.S(12));
        if (W.ChoiceCard("##enginepackages", Icon.Cube, "Packages", "Uses a released version from NuGet packages. The game doesn't need the engine's source.", _engineKind == 1, card))
            _engineKind = 1;
        W.Spacing(6);
        W.BeginRows();
        if (_engineKind == 0)
            W.Row("Engine folder", "The folder with src/Ephir.Game.targets.", field, () =>
            {
                ImGui.SetNextItemWidth(field.X - W.PillWidth("Browse…") - Theme.S(8));
                ImGui.InputText("##enginepath", ref _enginePath, 1024);
                ImGui.SameLine(0, Theme.S(8));
                BrowseButton("##browseengine", _enginePath, folder => _enginePath = folder);
            });
        else
            W.Row("Version", Engine.FeedHas(_version.Trim())
                    ? "Found in the local feed."
                    : $"Not in the local feed ({Engine.PackageFeed}) yet: run `dotnet pack -c Release` in the engine's folder.",
                field, () =>
                {
                    ImGui.SetNextItemWidth(field.X);
                    ImGui.InputText("##version", ref _version, 32);
                });
        W.EndRows();

        W.Spacing(14);
        bool ready = folder is not null && _opening is null;
        ImGui.BeginDisabled(!ready);
        if (W.Pill("##create", "Make and open", Icon.Play, height: Theme.S(32)) && ready) Create(name, folder!);
        ImGui.EndDisabled();
        if (_formError.Length > 0)
        {
            W.Spacing(8);
            W.Wrapped(_formError, Theme.Danger, ImGui.GetContentRegionAvail().X, Theme.Small);
        }
    }

    string? SafeFolder()
    {
        try { return ProjectTemplate.FolderFor(Expand(_location.Trim()), _name.Trim()); }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException) { return null; }
    }

    /// <summary>~ means the home folder, as in a terminal.</summary>
    static string Expand(string path) =>
        path == "~" || path.StartsWith("~/") || path.StartsWith("~\\")
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path.Length > 2 ? path[2..] : "")
            : path;

    void Create(string name, string folder)
    {
        EngineSource engine = _engineKind == 0 ? new EngineSource.Folder(Path.GetFullPath(Expand(_enginePath.Trim()))) : new EngineSource.Packages(_version.Trim());
        try
        {
            var project = ProjectTemplate.Create(new NewProject { Name = name, Folder = folder, Engine = engine, Style = _style });
            _list.Touch(project);
            _name = "";
            _page = Page.Projects;
            _toasts.Push("Project made", project.Folder, ToastKind.Success);
            Open(project.File);
        }
        catch (BuildException e)
        {
            _formError = e.Message;
        }
    }

    // ---------------------------------------------------------------- folder dialog

    /// <summary>"Open project": the system's folder dialog, and the folder chosen in it opens in the editor.</summary>
    void BrowseForProject()
    {
        var last = _list.Entries.FirstOrDefault(e => e.Exists)?.Folder;
        var start = last is null ? Engine.DefaultProjectsFolder : Path.GetDirectoryName(last);
        Browse("Open a project", start, Open);
    }

    /// <summary>A "Browse…" button beside a path field: starts in the field's folder and fills the field in.</summary>
    void BrowseButton(string id, string current, Action<string> picked)
    {
        ImGui.BeginDisabled(_picking is not null);
        if (W.Pill(id, "Browse…", primary: false, height: ImGui.GetFrameHeight()))
        {
            var start = Expand(current.Trim());
            if (File.Exists(start)) start = Path.GetDirectoryName(start);
            Browse("Choose a folder", start, picked);
        }
        ImGui.EndDisabled();
    }

    void Browse(string title, string? start, Action<string> picked)
    {
        if (_picking is not null) return;
        while (start is { Length: > 0 } && !Directory.Exists(start)) start = Path.GetDirectoryName(start);
        _picked = picked;
        _picking = FolderPicker.Pick(title, start);
    }

    void Picked(Task<string?> done)
    {
        var picked = _picked;
        (_picking, _picked) = (null, null);
        if (done.Exception?.GetBaseException() is { } error)
        {
            _toasts.Push("Couldn't show the folder dialog", error.Message, ToastKind.Error, 8);
            return;
        }
        if (done.Result is { Length: > 0 } folder) picked?.Invoke(folder);
    }

    // ---------------------------------------------------------------- opening

    /// <summary>Compiles the project in the background, then starts it with its editor.</summary>
    void Open(string path)
    {
        if (_opening is not null) return;
        GameProject project;
        try { project = GameProject.Open(Expand(path)); }
        catch (Exception e) when (e is BuildException or IOException or UnauthorizedAccessException or ArgumentException)
        {
            _toasts.Push("That isn't a project", e.Message, ToastKind.Error, 8);
            return;
        }
        var entry = _list.Touch(project);
        _openPath = "";
        _openError = "";
        _openingName = entry.Name;
        _cancel = new CancellationTokenSource();
        var cancel = _cancel.Token;
        _opening = Task.Run(async () =>
        {
            await ProjectRunner.Compile(project, cancel);
            ProjectRunner.Start(project);
        });
    }

    void Finished(Task done)
    {
        _opening = null;
        _cancel?.Dispose();
        _cancel = null;
        if (done.IsCanceled) return;
        if (done.Exception?.GetBaseException() is { } error)
        {
            (_openError, _openErrorName) = (error.Message, _openingName);
            Log.Error($"{_openingName} couldn't be opened: {error.Message}");
            return;
        }
        _toasts.Push($"{_openingName} is starting", "The editor opens in a window of its own.", ToastKind.Success, 5);
    }

    void DrawOpening()
    {
        if (_opening is not null)
        {
            W.BeginCard("##openingcard");
            W.Text($"Compiling {_openingName}…", Theme.Text, Theme.Medium);
            W.Text("The editor opens when it's done. The first time takes longest.", Theme.TextMuted, Theme.Small);
            W.Spacing(6);
            if (W.Pill("##cancelopen", "Cancel", Icon.Stop, primary: false)) _cancel?.Cancel();
            W.EndCard();
            W.Spacing(14);
        }
        else if (_openError.Length > 0)
        {
            W.BeginCard("##errorcard");
            W.Text($"{_openErrorName} didn't compile", Theme.Danger, Theme.Medium);
            W.Spacing(4);
            W.Wrapped(_openError, Theme.TextSecondary, ImGui.GetContentRegionAvail().X, Theme.Small);
            W.Spacing(6);
            if (W.Pill("##dismiss", "Dismiss", primary: false)) _openError = "";
            W.EndCard();
            W.Spacing(14);
        }
    }

    public void Dispose()
    {
        if (_renderer is null) return;
        _cancel?.Cancel();
        if (_game is not null) _game.Window.FilesDropped -= _onDrop;
        _input?.Dispose();
        _renderer.Dispose();
        ImGui.DestroyContext();
        _renderer = null!;
    }
}

/// <summary>The window the <see cref="ProjectHub"/> runs in.</summary>
public sealed class HubWindow : EphirGame
{
    protected override Platform.WindowSettings ConfigureWindow() => new() { Title = "Ephir Projects", Width = 1120, Height = 740 };
}
