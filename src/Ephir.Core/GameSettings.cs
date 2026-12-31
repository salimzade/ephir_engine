using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ephir;

/// <summary>
/// What the game is called and how its window opens: <c>Assets/Game.json</c>, edited in the editor's Build panel.
/// Building the game uses the same file for the program's name, icon and version.
/// </summary>
public sealed class GameSettings
{
    public const string FileName = "Game.json";

    static GameSettings? _current;

    /// <summary>The running game's settings, read from <see cref="FileName"/> on first use. Defaults without the file.</summary>
    public static GameSettings Current
    {
        get => _current ??= Load();
        set => _current = value;
    }

    /// <summary>Window title and program name. Saves are kept in a folder of this name, so choose it before players have some.</summary>
    public string Name { get; set; } = "Ephir Game";

    public string Version { get; set; } = "1.0.0";

    /// <summary>Asset path of the icon (a square PNG, 256 × 256 or larger), or empty.</summary>
    public string Icon { get; set; } = "";

    /// <summary>Asset path of the scene the game starts with.</summary>
    public string StartScene { get; set; } = "Scenes/Main.scene";

    /// <summary>What new scenes and cameras start as: see <see cref="GameStyle"/>.</summary>
    public GameStyle Style { get; set; } = GameStyle.SideView;

    public int Width { get; set; } = 1280;
    public int Height { get; set; } = 720;
    public bool Resizable { get; set; } = true;

    /// <summary>Covers the whole screen. The editor always opens a window.</summary>
    public bool Fullscreen { get; set; }

    public bool VSync { get; set; } = true;

    static GameSettings Load()
    {
        try
        {
            if (Assets.Exists(FileName)) return Parse(Assets.ReadText(FileName));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException)
        {
            Log.Error($"{FileName} could not be read: {e.Message}");
        }
        return new GameSettings();
    }

    /// <summary>Missing values keep their defaults. Throws <see cref="InvalidDataException"/> for anything unreadable.</summary>
    public static GameSettings Parse(string json)
    {
        try
        {
            var root = JsonNode.Parse(json) as JsonObject ?? throw new InvalidDataException("expected { … }");
            var s = new GameSettings();
            s.Name = Text(root, "name", s.Name);
            if (s.Name.Trim().Length == 0) s.Name = "Ephir Game";
            s.Version = Text(root, "version", s.Version);
            s.Icon = AssetDatabase.Resolve(Text(root, "icon", s.Icon));
            s.StartScene = AssetDatabase.Resolve(Text(root, "startScene", s.StartScene));
            if (GameStyles.Parse(Text(root, "style", "")) is { } style) s.Style = style;
            if (root["window"] is JsonObject window)
            {
                s.Width = Math.Clamp(window["width"]?.GetValue<int>() ?? s.Width, 160, 16384);
                s.Height = Math.Clamp(window["height"]?.GetValue<int>() ?? s.Height, 120, 16384);
                s.Resizable = window["resizable"]?.GetValue<bool>() ?? s.Resizable;
                s.Fullscreen = window["fullscreen"]?.GetValue<bool>() ?? s.Fullscreen;
                s.VSync = window["vsync"]?.GetValue<bool>() ?? s.VSync;
            }
            return s;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException or FormatException)
        {
            throw new InvalidDataException(e.Message, e);
        }
    }

    static string Text(JsonObject root, string key, string fallback) => root[key]?.GetValue<string>() ?? fallback;

    public string ToJson() => new JsonObject
    {
        ["name"] = Name,
        ["version"] = Version,
        ["icon"] = AssetDatabase.Reference(Icon),
        ["startScene"] = AssetDatabase.Reference(StartScene),
        ["style"] = Style.Key(),
        ["window"] = new JsonObject
        {
            ["width"] = Width,
            ["height"] = Height,
            ["resizable"] = Resizable,
            ["fullscreen"] = Fullscreen,
            ["vsync"] = VSync,
        },
    }.ToJsonString(Indented) + "\n";

    static readonly JsonSerializerOptions Indented = new() { WriteIndented = true, NewLine = "\n", Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public void Save() => SafeFile.WriteAllText(Assets.Path(FileName), ToJson());
}
