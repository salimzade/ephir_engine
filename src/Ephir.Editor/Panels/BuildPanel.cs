using System.Diagnostics;
using System.Numerics;
using Ephir.Build;
using Ephir.Editor.Ui;
using ImGuiNET;

namespace Ephir.Editor.Panels;

/// <summary>
/// The Build panel: the game's name, icon and window (Assets/Game.json), and building it for players. Building runs in
/// the background, so the editor stays usable.
/// </summary>
/// <param name="assetFiles">Asset paths with the given extensions.</param>
/// <param name="whenSaved">Runs an action once the open scene is saved, asking first when it has changes.</param>
sealed class BuildPanel(Toasts toasts, Func<string[], IReadOnlyList<string>> assetFiles, Action<Action> whenSaved) : IDisposable
{
    readonly HashSet<string> _targets = [.. BuildTarget.Current is { } t ? [t.Rid] : Array.Empty<string>()];
    readonly List<BuildResult> _results = [];
    bool _archive, _dirty;

    // Written by the build, read by the panel.
    volatile string _status = "", _error = "";
    Task<List<BuildResult>>? _build;
    CancellationTokenSource? _cancel;

    public bool IsBuilding => _build is not null;

    public void DrawPanel()
    {
        Finish();
        var settings = GameSettings.Current;
        W.Wrapped($"Makes a game that runs without .NET or this editor. Settings are saved in Assets/{GameSettings.FileName}.", Theme.TextMuted,
            ImGui.GetContentRegionAvail().X, Theme.Small);
        W.Spacing(10);
        DrawTargets();
        W.Spacing(10);
        DrawBuild();
        W.Spacing(14);
        DrawSettings(settings);

        if (!_dirty || ImGui.IsAnyItemActive()) return;
        _dirty = false;
        try { settings.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            toasts.Push("Build", $"Couldn't save {GameSettings.FileName}: {e.Message}", ToastKind.Error, 8);
        }
    }

    static void Label(string text, string tooltip)
    {
        ImGui.AlignTextToFramePadding();
        W.Text(text, Theme.TextSecondary, Theme.Regular);
        if (ImGui.IsItemHovered()) W.Tooltip(tooltip);
        ImGui.SameLine(Theme.S(110));
        ImGui.SetNextItemWidth(MathF.Min(Theme.S(260), ImGui.GetContentRegionAvail().X));
    }

    void DrawSettings(GameSettings settings)
    {
        W.Text("Game", Theme.Text, Theme.Medium);
        W.Spacing(4);

        Label("Name", "The window's title and the program's name. Saves are kept in a folder of this name:\nchanging it later hides the saves players already have.");
        var name = settings.Name;
        if (ImGui.InputText("##name", ref name, 64) && name.Trim().Length > 0) (settings.Name, _dirty) = (name, true);

        Label("Version", "Numbers with dots, such as 1.0.0.");
        var version = settings.Version;
        if (ImGui.InputText("##version", ref version, 32)) (settings.Version, _dirty) = (version, true);

        Label("Icon", "A square PNG from Assets, 256 × 256 or larger.");
        if (Choice("##icon", settings.Icon, "No icon", [".png"], allowNone: true) is { } icon) (settings.Icon, _dirty) = (icon, true);

        Label("Start scene", "The scene the game opens with.");
        if (Choice("##scene", settings.StartScene, "Choose a scene", [".scene"], allowNone: false) is { } scene) (settings.StartScene, _dirty) = (scene, true);

        Label("Window size", "In pixels. Used when the game starts next.");
        int[] size = [settings.Width, settings.Height];
        if (ImGui.InputInt2("##size", ref size[0])) (settings.Width, settings.Height, _dirty) = (size[0], size[1], true);
        if (ImGui.IsItemDeactivatedAfterEdit())
            (settings.Width, settings.Height) = (Math.Clamp(settings.Width, 160, 16384), Math.Clamp(settings.Height, 120, 16384));

        W.Spacing(4);
        bool resizable = settings.Resizable, fullscreen = settings.Fullscreen, vsync = settings.VSync;
        if (Tick("Resizable", "Players can change the window's size.", ref resizable)) (settings.Resizable, _dirty) = (resizable, true);
        if (Tick("Full screen", "The game covers the screen. Give players a way to quit: there is no window to close.", ref fullscreen)) (settings.Fullscreen, _dirty) = (fullscreen, true);
        if (Tick("VSync", "Draw in step with the screen: no tearing, and no more frames than it can show.", ref vsync)) (settings.VSync, _dirty) = (vsync, true);
    }

    static bool Tick(string label, string tooltip, ref bool value)
    {
        bool changed = ImGui.Checkbox(label, ref value);
        if (ImGui.IsItemHovered()) W.Tooltip(tooltip);
        return changed;
    }

    string? Choice(string id, string current, string empty, string[] extensions, bool allowNone)
    {
        string? picked = null;
        if (W.BeginCombo(id, current.Length == 0 ? empty : Path.GetFileName(current), ImGuiComboFlags.HeightLarge))
        {
            if (allowNone && ImGui.Selectable(empty, current.Length == 0)) picked = "";
            foreach (var file in assetFiles(extensions))
                if (ImGui.Selectable(file, file == current)) picked = file;
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered() && current.Length > 0) W.Tooltip(current);
        return picked;
    }

    void DrawTargets()
    {
        W.Text("Build for", Theme.Text, Theme.Medium);
        W.Spacing(4);
        foreach (var target in BuildTarget.All)
        {
            bool on = _targets.Contains(target.Rid);
            if (!ImGui.Checkbox(target.Name, ref on)) continue;
            if (on) _targets.Add(target.Rid);
            else _targets.Remove(target.Rid);
        }
        W.Spacing(4);
        Tick("Make an archive", "Also makes one file to hand out: .zip for Windows, .tar.gz for Linux and macOS.\n" +
                                "Built on Windows, Linux and macOS games always get one: only it can mark the game as a program.", ref _archive);
    }

    void DrawBuild()
    {
        if (IsBuilding)
        {
            if (W.Pill("##cancel", "Cancel", Icon.Stop, primary: false, height: Theme.S(28))) _cancel?.Cancel();
            W.Spacing(4);
            W.Wrapped(_status, Theme.TextSecondary, ImGui.GetContentRegionAvail().X, Theme.Small);
            return;
        }
        ImGui.BeginDisabled(_targets.Count == 0);
        if (W.Pill("##build", "Build", Icon.Build, height: Theme.S(28))) whenSaved(Start);
        ImGui.EndDisabled();
        if (_targets.Count == 0)
        {
            ImGui.SameLine();
            W.Text("Tick a system to build for.", Theme.TextMuted, Theme.Small);
        }
        if (_error.Length > 0)
        {
            W.Spacing(6);
            W.Text("The build failed", Theme.Danger, Theme.Medium);
            W.Wrapped(_error, Theme.TextSecondary, ImGui.GetContentRegionAvail().X, Theme.Small);
        }
        foreach (var result in _results)
        {
            W.Spacing(8);
            ImGui.PushID(result.Folder);
            W.Text($"{Path.GetFileName(result.Program)}  ·  {result.Size / 1e6:0} MB", Theme.Text, Theme.Regular);
            W.Wrapped(result.Folder, Theme.TextMuted, ImGui.GetContentRegionAvail().X, Theme.Small);
            if (result.Warning is { } warning) W.Wrapped(warning, Theme.Warning, ImGui.GetContentRegionAvail().X, Theme.Small);
            if (W.Pill("##show", "Show files", Icon.Folder, primary: false)) AssetBrowser.OpenExternally(result.Archive is null ? result.Folder : Path.GetDirectoryName(result.Archive)!);
            if (CanRun(result))
            {
                ImGui.SameLine();
                if (W.Pill("##run", "Run", Icon.Play, primary: false)) Run(result);
            }
            ImGui.PopID();
        }
    }

    static bool CanRun(BuildResult result) => BuildTarget.Current is { } here && Path.GetFileName(result.Folder) == here.Rid;

    void Run(BuildResult result)
    {
        try { Process.Start(new ProcessStartInfo(result.Program) { WorkingDirectory = Path.GetDirectoryName(result.Program)!, UseShellExecute = false })?.Dispose(); }
        catch (Exception e) when (e is System.ComponentModel.Win32Exception or IOException)
        {
            toasts.Push("Couldn't start the game", e.Message, ToastKind.Error, 8);
        }
    }

    /// <summary>Starts building for the ticked systems, one after the other.</summary>
    public void Start()
    {
        if (IsBuilding || _targets.Count == 0) return;
        if (_dirty)
        {
            GameSettings.Current.Save();
            _dirty = false;
        }
        _error = "";
        _results.Clear();
        var targets = BuildTarget.All.Where(t => _targets.Contains(t.Rid)).ToList();
        var folder = Path.GetDirectoryName(Path.GetFullPath(Assets.Root))!;
        bool archive = _archive;
        _cancel = new CancellationTokenSource();
        var cancel = _cancel.Token;
        _status = "Starting…";
        _build = Task.Run(async () =>
        {
            var project = GameProject.Open(folder);
            var results = new List<BuildResult>();
            foreach (var target in targets)
                results.Add(await GameBuilder.Build(project, new BuildOptions { Target = target, Archive = archive }, s => _status = s, cancel));
            return results;
        });
    }

    /// <summary>Takes in a build that ended. Runs every frame, also with the panel closed.</summary>
    public void Finish()
    {
        if (_build is not { IsCompleted: true } build) return;
        _build = null;
        _cancel?.Dispose();
        _cancel = null;
        if (build.IsCanceled)
        {
            toasts.Push("Build cancelled", "The previous build is unchanged.", ToastKind.Info, 4);
            return;
        }
        if (build.Exception?.GetBaseException() is { } error)
        {
            _error = error.Message;
            Log.Error($"Build failed: {error.Message}");
            return;
        }
        _results.AddRange(build.Result);
        foreach (var r in build.Result) Log.Info($"Built {r.Program} in {r.Duration.TotalSeconds:0} s ({r.Size / 1e6:0} MB)");
        toasts.Push("The game is built", "The Build panel shows where it is.", ToastKind.Success, 6);
    }

    public void Dispose()
    {
        if (_build is not { } build) return;
        _cancel?.Cancel(); // or the compiler would go on after the editor closed
        try { build.Wait(TimeSpan.FromSeconds(5)); }
        catch (AggregateException) { }
    }
}
