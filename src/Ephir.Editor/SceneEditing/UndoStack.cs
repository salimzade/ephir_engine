using Ephir.Scenes;
using ImGuiNET;

namespace Ephir.Editor.SceneEditing;

/// <summary>
/// Snapshot-based undo: before a change the whole scene is saved as JSON. One mouse drag or one typing session
/// in a field (while an ImGui item stays active) counts as a single step.
/// </summary>
sealed class UndoStack
{
    const int Limit = 100;
    readonly List<string> _undo = [];
    readonly List<string> _redo = [];
    bool _groupOpen;

    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;

    /// <summary>Call right before changing the scene.</summary>
    public void Changing(Scene scene)
    {
        if (_groupOpen) return;
        _groupOpen = true;
        _undo.Add(SceneSerializer.ToJson(scene));
        if (_undo.Count > Limit) _undo.RemoveAt(0);
        _redo.Clear();
    }

    /// <summary>Call once per frame: closes the current step when no widget is being edited.</summary>
    public void EndFrame()
    {
        if (!ImGui.IsAnyItemActive()) _groupOpen = false;
    }

    public string? Undo(Scene current) => Swap(_undo, _redo, current);
    public string? Redo(Scene current) => Swap(_redo, _undo, current);

    string? Swap(List<string> from, List<string> to, Scene current)
    {
        if (from.Count == 0) return null;
        to.Add(SceneSerializer.ToJson(current));
        var json = from[^1];
        from.RemoveAt(from.Count - 1);
        _groupOpen = false;
        return json;
    }

    public void Clear()
    {
        _undo.Clear();
        _redo.Clear();
        _groupOpen = false;
    }
}
