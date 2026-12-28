namespace Ephir.Scenes;

/// <summary>
/// A reference to a prefab asset (<c>.prefab</c> file), for script fields: <c>public Prefab? Enemy;</c>
/// shows a prefab picker in the Inspector, and <c>Instantiate(Enemy, position)</c> spawns it.
/// </summary>
public sealed record Prefab(string Path)
{
    public string Name => System.IO.Path.GetFileNameWithoutExtension(Path);
    public override string ToString() => Path;
}
