using System.Diagnostics;
using System.Numerics;
using Ephir.Build;
using Ephir.Editor.Ui;
using ImGuiNET;

namespace Ephir.Editor.Panels;

/// <summary>
/// The Build panel: building the game for players. Building runs in the background, so the editor stays usable. The
/// game's name, icon and window are project settings (Assets/Game.json), edited in the settings dialog.
/// </summary>
/// <param name="whenSaved">Runs an action once the open scene is saved, asking first when it has changes.</param>
/// <param name="openSettings">Opens the project settings.</param>
sealed class BuildPanel(Toasts toasts, Action<Action> whenSaved, Action openSettings) : IDisposable
{
    readonly HashSet<string> _targets = [.. BuildTarget.Current is { } t ? [t.Rid] : Array.Empty<string>()];
    readonly List<BuildResult> _results = [];
    bool _archive;

    // Written by the build, read by the panel.
    volatile string _status = "", _error = "";
    Task<List<BuildResult>>? _build;
    CancellationTokenSource? _cancel;

    public bool IsBuilding => _build is not null;

    public void DrawPanel()
    {
        Finish();
        W.Wrapped("Makes a game that runs without .NET or this editor.", Theme.TextMuted, ImGui.GetContentRegionAvail().X, Theme.Small);
        W.Spacing(10);
        DrawGame(GameSettings.Current);
        W.Spacing(12);
        DrawTargets();
        W.Spacing(10);
        DrawBuild();
    }

    /// <summary>What the build will be called and how it opens, with a way to change it.</summary>
    void DrawGame(GameSettings settings)
    {
        W.Text("Game", Theme.Text, Theme.Medium);
        W.Spacing(4);
        W.Text($"{settings.Name}  ·  {settings.Version}", Theme.TextSecondary, Theme.Regular);
        var window = $"{settings.Width} × {settings.Height}{(settings.Fullscreen ? ", full screen" : "")}";
        var start = settings.StartScene.Length > 0 ? Path.GetFileNameWithoutExtension(settings.StartScene) : "no start scene";
        W.Text($"Starts with {start}  ·  {window}", Theme.TextMuted, Theme.Small);
        W.Spacing(4);
        if (W.Pill("##projectsettings", "Project settings", Icon.Gear, primary: false)) openSettings();
        if (ImGui.IsItemHovered()) W.Tooltip("Name, version, icon, start scene and window");
    }

    static bool Tick(string label, string tooltip, ref bool value)
    {
        bool changed = ImGui.Checkbox(label, ref value);
        if (ImGui.IsItemHovered()) W.Tooltip(tooltip);
        return changed;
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
