using System.Numerics;
using System.Text;
using Ephir.Editor.Scripting;
using Ephir.Editor.Ui;
using Ephir.Scenes;
using ImGuiNET;

namespace Ephir.Editor.SceneEditing;

/// <summary>
/// Game scripts: C# components in <c>Assets/Scripts</c>. The editor compiles them in the background whenever a file
/// is saved and swaps them in without restarting (the scene goes through its JSON form, so field values survive).
/// </summary>
sealed partial class SceneEditor
{
    ScriptHost? _scripts;
    (Guid Entity, string Type)? _pendingAdd;
    bool _reloadWaitNotified, _firstScriptBuild = true;
    bool _openNewScript;
    string _newScriptName = "";
    Entity? _newScriptTarget;

    /// <summary>Script hot reload is available while assets come from the game's source folder.</summary>
    public bool ScriptsEnabled => _scripts is not null;

    public ScriptStatus ScriptStatus => _scripts?.Status ?? ScriptStatus.Idle;

    void InitScripts()
    {
        if (!Assets.IsSourceFolder) return;
        try { _scripts = new ScriptHost(Assets.Path("Scripts"), Assets.Root); }
        catch (Exception e) { Log.Warn($"Script hot reload is off: {e.Message}"); }
    }

    void UpdateScripts()
    {
        if (_scripts is null) return;
        var before = _scripts.Status;
        _scripts.Poll();
        if (before == ScriptStatus.Compiling && _scripts.Status == ScriptStatus.Failed)
        {
            var first = _scripts.Errors.FirstOrDefault();
            _toasts.Push("Script errors", first is null ? "See the Console." : $"{first.File}({first.Line}): {first.Text}", ToastKind.Error, 8);
        }
        if (!_scripts.HasPendingBuild) return;
        if (IsPlaying)
        {
            if (!_reloadWaitNotified) _toasts.Push("Scripts compiled", "They reload when you stop playing.", ToastKind.Info, 5);
            _reloadWaitNotified = true;
            return;
        }
        ReloadScripts();
    }

    void ReloadScripts()
    {
        _reloadWaitNotified = false;
        var json = SceneSerializer.ToJson(Scene);
        var path = Scene.Path;
        var build = _scripts!.LastBuild!;
        var assembly = _scripts.TakePendingAssembly();
        ComponentTypes.UseScriptAssembly(assembly);
        // Drop editor state that points at old components/types.
        _collapsed.Clear();
        _componentMenuTarget = null;
        Replace(SceneSerializer.FromJson(json, path));

        int types = ComponentTypes.All.Count(ComponentTypes.IsScript);
        Log.Info($"Scripts reloaded: {build.FileCount} file{(build.FileCount == 1 ? "" : "s")}, {types} component{(types == 1 ? "" : "s")} in {build.Duration.TotalMilliseconds:0} ms");
        if (!_firstScriptBuild) _toasts.Push("Scripts reloaded", $"{types} script component{(types == 1 ? "" : "s")} · {build.Duration.TotalMilliseconds:0} ms", ToastKind.Success, 3);
        _firstScriptBuild = false;

        if (_pendingAdd is { } add && ComponentTypes.Find(add.Type) is { } type)
        {
            _pendingAdd = null;
            if (Scene.FindById(add.Entity) is { } e)
            {
                RecordChange();
                e.AddComponent(type);
                Select(e);
            }
        }
    }

    /// <summary>The source file of a script component type, if it is one.</summary>
    public string? ScriptSource(Type type) =>
        _scripts is not null && type.FullName is { } n && _scripts.Sources.TryGetValue(n, out var file) ? file : null;

    public void OpenScript(string file, int line = 1) => CodeEditor.Open(file, line);

    public void RequestNewScript(Entity? addTo)
    {
        _newScriptTarget = addTo;
        _newScriptName = "";
        _openNewScript = true;
    }

    /// <summary>"my cool thing" → "MyCoolThing"; null when nothing usable is left.</summary>
    static string? ScriptClassName(string input)
    {
        var sb = new StringBuilder();
        bool upper = true;
        foreach (var ch in input.Trim())
        {
            if (char.IsLetterOrDigit(ch) || ch == '_')
            {
                sb.Append(upper ? char.ToUpperInvariant(ch) : ch);
                upper = false;
            }
            else upper = true;
        }
        if (sb.Length == 0) return null;
        if (char.IsDigit(sb[0])) sb.Insert(0, '_');
        return sb.ToString();
    }

    public void CreateScript(string input, Entity? addTo)
    {
        if (_scripts is null) return;
        if (ScriptClassName(input) is not { } name)
        {
            _toasts.Push("Name needed", "Use letters and digits, e.g. Spinner or EnemyAI.", ToastKind.Warning, 4);
            return;
        }
        var file = Path.Combine(_scripts.Folder, name + ".cs");
        var ns = _game.GetType().Namespace ?? "Game";
        if (File.Exists(file) || ComponentTypes.Find($"{ns}.{name}") is not null)
        {
            _toasts.Push("Script exists", $"{name} is already a script; opening it.", ToastKind.Warning, 4);
            if (File.Exists(file)) OpenScript(file);
            return;
        }
        File.WriteAllText(file, ScriptTemplate(ns, name));
        if (addTo is not null) _pendingAdd = (addTo.Id, $"{ns}.{name}");
        _scripts.MarkChanged();
        _toasts.Push("Script created", $"Scripts/{name}.cs · compiling…", ToastKind.Success, 4);
        OpenScript(file, 18);
    }

    static string ScriptTemplate(string ns, string name) => $$"""
        using System.Numerics;
        using Ephir;
        using Ephir.Scenes;

        namespace {{ns}};

        /// <summary>Describe what {{name}} does.</summary>
        public sealed class {{name}} : Component
        {
            // Public fields are saved with the scene and can be edited in the Inspector.
            public float Speed = 1f;

            // Runs once when play mode starts (or when the entity is created while playing).
            protected override void Start()
            {
            }

            // Runs every frame while playing. time.DeltaTime is the frame's length in seconds.
            protected override void Update(GameTime time)
            {
            }
        }

        """;

    void DrawNewScriptDialog()
    {
        if (_openNewScript)
        {
            ImGui.OpenPopup("##newscript");
            _openNewScript = false;
        }
        if (!Dialog.Begin("##newscript")) return;
        W.Text("New script", Theme.Text, Theme.Title);
        W.Wrapped(_newScriptTarget is { } t
                ? $"A C# component in Assets/Scripts, added to '{t.Name}' once it compiles."
                : "A C# component in Assets/Scripts. It opens in your code editor; saving reloads it here.",
            Theme.TextMuted, Theme.S(372));
        W.Spacing(8);
        if (ImGui.IsWindowAppearing()) ImGui.SetKeyboardFocusHere();
        ImGui.SetNextItemWidth(Theme.S(372));
        ImGui.PushFont(Theme.Regular);
        bool submit = ImGui.InputTextWithHint("##scriptname", "e.g. Spinner, EnemyAI, Coin", ref _newScriptName, 64, ImGuiInputTextFlags.EnterReturnsTrue);
        ImGui.PopFont();
        if (ScriptClassName(_newScriptName) is { } preview && preview != _newScriptName.Trim())
            W.Text($"Class name: {preview}", Theme.TextMuted, Theme.Small);
        W.Spacing(6);
        int choice = Dialog.Buttons(["Cancel", "Create"]);
        if (submit) choice = 1;
        if (choice >= 0)
        {
            ImGui.CloseCurrentPopup();
            if (choice == 1) CreateScript(_newScriptName, _newScriptTarget);
        }
        Dialog.End();
    }

    /// <summary>A compact status for the scene toolbar: compiling, or errors you can click to open.</summary>
    void DrawScriptStatus()
    {
        if (_scripts is null) return;
        switch (_scripts.Status)
        {
            case ScriptStatus.Compiling:
                ImGui.SameLine(0, Theme.S(12));
                W.Text("Compiling scripts…", Theme.TextMuted, Theme.Small);
                break;
            case ScriptStatus.Failed:
            {
                ImGui.SameLine(0, Theme.S(12));
                var errors = _scripts.Errors;
                W.Text($"● {errors.Count} script error{(errors.Count == 1 ? "" : "s")}", Theme.Danger, Theme.Small);
                if (ImGui.IsItemHovered())
                {
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                    W.Tooltip(string.Join("\n", errors.Take(5).Select(e => e.ToString())) + "\n\nClick to open the first error.");
                }
                if (ImGui.IsItemClicked() && errors.FirstOrDefault() is { } first)
                    OpenScript(Path.Combine(Assets.Root, first.File), first.Line);
                break;
            }
        }
    }
}
