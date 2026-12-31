using System.Numerics;

namespace Ephir;

/// <summary>
/// The kind of game a project or scene starts as. It only picks starting values (the camera, gravity): the world is
/// always 3D, and any scene can mix styles or change its camera later.
/// </summary>
public enum GameStyle
{
    /// <summary>2D seen from the side, such as a platformer: the XY plane, gravity down.</summary>
    SideView,
    /// <summary>2D seen from above, such as a strategy game or an RPG: the XY plane, no gravity.</summary>
    TopDown,
    /// <summary>The ground (XZ) seen at an angle from a fixed direction, with an orthographic camera.</summary>
    Isometric,
    /// <summary>A perspective camera over the ground (XZ).</summary>
    ThreeD,
}

public static class GameStyles
{
    public static readonly GameStyle[] All = [GameStyle.SideView, GameStyle.TopDown, GameStyle.Isometric, GameStyle.ThreeD];

    public static string Title(this GameStyle style) => style switch
    {
        GameStyle.SideView => "2D side view",
        GameStyle.TopDown => "2D top-down",
        GameStyle.Isometric => "Isometric",
        _ => "3D",
    };

    public static string Description(this GameStyle style) => style switch
    {
        GameStyle.SideView => "Platformers, runners, fighting games. Flat camera, gravity pulls down.",
        GameStyle.TopDown => "Strategy, RPGs, shooters seen from above. Flat camera, no gravity.",
        GameStyle.Isometric => "The ground seen at an angle, as in city builders and tactics games.",
        _ => "A perspective camera in a 3D world.",
    };

    /// <summary>The name in Game.json and on the command line.</summary>
    public static string Key(this GameStyle style) => style switch
    {
        GameStyle.SideView => "side",
        GameStyle.TopDown => "top",
        GameStyle.Isometric => "iso",
        _ => "3d",
    };

    public static GameStyle? Parse(string key) => key.Trim().ToLowerInvariant() switch
    {
        "side" or "sideview" or "platformer" or "2d" => GameStyle.SideView,
        "top" or "topdown" => GameStyle.TopDown,
        "iso" or "isometric" => GameStyle.Isometric,
        "3d" or "threed" => GameStyle.ThreeD,
        _ => null,
    };

    /// <summary>Gravity for the physics settings: none for top-down games, else down along Y.</summary>
    public static Vector3 Gravity(this GameStyle style) => style == GameStyle.TopDown ? Vector3.Zero : new Vector3(0, -9.81f, 0);
}
