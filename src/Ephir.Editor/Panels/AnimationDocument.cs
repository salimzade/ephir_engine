using System.Text;
using System.Text.Json;
using Ephir.Scenes.Animation;

namespace Ephir.Editor.Panels;

/// <summary>
/// A <c>.anim</c> file being edited. Change <see cref="Animation"/>, then <see cref="Commit"/>: a valid animation is
/// written at once (the running game reloads it), a broken one stays in memory with its <see cref="Error"/>.
/// </summary>
sealed class AnimationDocument
{
    readonly List<string> _undo = [], _redo = [];
    string _saved; // the last valid state, as SpriteAnimation writes it
    DateTime _stamp;

    /// <summary>Opens a file. Throws <see cref="FormatException"/> or <see cref="IOException"/>.</summary>
    public AnimationDocument(string path)
    {
        Path = path;
        _saved = "";
        Read();
    }

    public string Path { get; }
    public SpriteAnimation Animation { get; private set; } = null!;
    public string? Error { get; private set; }

    /// <summary>The file has comments, which writing it would lose. Set to false to go ahead.</summary>
    public bool HasComments { get; set; }

    void Read()
    {
        _stamp = File.GetLastWriteTimeUtc(Path);
        var text = File.ReadAllText(Path);
        Animation = SpriteAnimation.Parse(text);
        _saved = Animation.ToJson();
        HasComments = ContainsComments(text);
        Error = null;
        _undo.Clear();
        _redo.Clear();
    }

    /// <summary>Picks up changes made by another program. False when the file is gone.</summary>
    public bool Refresh()
    {
        if (!File.Exists(Path)) return false;
        if (File.GetLastWriteTimeUtc(Path) == _stamp) return true;
        try { Read(); }
        catch (Exception e) when (e is FormatException or IOException) { Error = e.Message; }
        return true;
    }

    /// <summary>Writes the changes since the last commit as one undo step.</summary>
    public void Commit()
    {
        var text = Animation.ToJson();
        if (text == _saved)
        {
            Error = null;
            return;
        }
        var before = _saved;
        try
        {
            SpriteAnimation.Parse(text);
            Write(text);
        }
        catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
        {
            Error = e.Message;
            return;
        }
        _undo.Add(before);
        _redo.Clear();
    }

    public bool Undo() => Swap(_undo, _redo);
    public bool Redo() => Swap(_redo, _undo);

    bool Swap(List<string> from, List<string> to)
    {
        if (from.Count == 0) return false;
        var (text, current) = (from[^1], _saved);
        try { Write(text); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            Error = e.Message;
            return false;
        }
        Animation = SpriteAnimation.Parse(text);
        from.RemoveAt(from.Count - 1);
        to.Add(current);
        return true;
    }

    /// <summary>Through a temporary file, so the game never reads half of it.</summary>
    void Write(string text)
    {
        var temporary = Path + ".tmp";
        File.WriteAllText(temporary, text);
        File.Move(temporary, Path, overwrite: true);
        _stamp = File.GetLastWriteTimeUtc(Path);
        _saved = text;
        Error = null;
    }

    static bool ContainsComments(string json)
    {
        var reader = new Utf8JsonReader(Encoding.UTF8.GetBytes(json), new JsonReaderOptions { CommentHandling = JsonCommentHandling.Allow, AllowTrailingCommas = true });
        while (reader.Read())
            if (reader.TokenType == JsonTokenType.Comment) return true;
        return false;
    }
}
