using System.Text.Json;

namespace Ephir.Editor;

/// <summary>Editor preferences, saved to the user's config folder (shared by every Ephir game).</summary>
public sealed class EditorSettings
{
    public bool Compact { get; set; }
    public int Accent { get; set; }
    /// <summary>Index into <see cref="UiScales"/>.</summary>
    public int UiScale { get; set; } = 1;
    public bool StartPaused { get; set; }
    public bool ShowEditorOnLaunch { get; set; } = true;
    public bool ShowFpsInTopBar { get; set; } = true;
    public bool ShowPausedBadge { get; set; } = true;
    public bool ShowInputOutline { get; set; } = true;
    public bool ShowGrid { get; set; } = true;
    public bool ShowColliders { get; set; } = true;
    /// <summary>Post-processing and screen effects in the scene view; the game view always has them.</summary>
    public bool ShowEffects { get; set; } = true;
    /// <summary>Viewport transform tool: 0 = move, 1 = rotate, 2 = scale, 3 = resize colliders.</summary>
    public int GizmoTool { get; set; }
    /// <summary>Move and rotate along the entity's own axes instead of the world's.</summary>
    public bool GizmoLocal { get; set; }
    /// <summary>Snap while dragging handles (Ctrl inverts it).</summary>
    public bool Snap { get; set; }
    public float MoveSnap { get; set; } = 0.5f;
    public float RotateSnap { get; set; } = 15f;
    public float ScaleSnap { get; set; } = 0.1f;
    /// <summary>Which tool windows are open, where and how big.</summary>
    public Ui.ToolLayout Layout { get; set; } = new();
    /// <summary>0 = list, 1 = grid.</summary>
    public int AssetView { get; set; }
    /// <summary>0 = small, 1 = medium, 2 = large.</summary>
    public int ThumbnailSize { get; set; } = 1;
    public bool ConfirmTrash { get; set; } = true;
    /// <summary>0 = all, 1 = important (warnings, errors, asset changes), 2 = off.</summary>
    public int Toasts { get; set; } = 1;

    public static readonly float[] UiScales = [0.9f, 1f, 1.1f, 1.25f];

    static string FilePath => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "ephir", "editor.json");

    public static EditorSettings Load()
    {
        try
        {
            if (File.Exists(FilePath))
                return JsonSerializer.Deserialize<EditorSettings>(File.ReadAllText(FilePath)) ?? new();
        }
        catch (Exception e)
        {
            Log.Warn($"Editor settings could not be read ({e.Message}); using defaults.");
        }
        return new EditorSettings();
    }

    public void Save()
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!);
            SafeFile.WriteAllText(FilePath, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
        }
        catch (Exception e)
        {
            Log.Warn($"Editor settings could not be saved: {e.Message}");
        }
    }
}
