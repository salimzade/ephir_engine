using Ephir.Scenes;

namespace Ephir.Editor.Panels;

/// <summary>
/// A material file being edited. It changes the shared material, so the scene shows every step at once; <see cref="Commit"/>
/// writes the file and makes one undo step of everything since the last one.
/// </summary>
sealed class MaterialDocument
{
    readonly List<string> _undo = [], _redo = [];
    string _saved;
    bool _edited;

    public MaterialDocument(string path, Material material)
    {
        Path = path;
        Material = material;
        _saved = material.ToJson();
    }

    /// <summary>Relative to Assets.</summary>
    public string Path { get; }
    public Material Material { get; }
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public bool Edited => _edited;

    /// <summary>Changes the material; nothing is written yet, so that dragging a slider is one step.</summary>
    public void Edit(Action<Material> change)
    {
        // Changed by someone else in the meantime (the file in another program): that is where this step starts.
        if (!_edited) _saved = Material.ToJson();
        change(Material);
        _edited = true;
    }

    /// <summary>Writes the edits. Throws <see cref="IOException"/> or <see cref="UnauthorizedAccessException"/>.</summary>
    public void Commit()
    {
        if (!_edited) return;
        _edited = false;
        var now = Material.ToJson();
        if (now == _saved) return;
        _undo.Add(_saved);
        if (_undo.Count > 200) _undo.RemoveAt(0);
        _redo.Clear();
        _saved = now;
        Materials.Save(Material, Path);
    }

    public void Undo() => Step(_undo, _redo);
    public void Redo() => Step(_redo, _undo);

    void Step(List<string> from, List<string> to)
    {
        Commit();
        if (from.Count == 0) return;
        to.Add(Material.ToJson());
        _saved = from[^1];
        from.RemoveAt(from.Count - 1);
        Material.CopyFrom(Material.Parse(_saved));
        Materials.Save(Material, Path);
    }
}
