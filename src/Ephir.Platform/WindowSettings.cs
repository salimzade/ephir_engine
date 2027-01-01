namespace Ephir.Platform;

public sealed record WindowSettings
{
    public string Title { get; init; } = "Ephir";
    public int Width { get; init; } = 1280;
    public int Height { get; init; } = 720;
    public bool Resizable { get; init; } = true;
    public bool VSync { get; init; } = true;

    /// <summary>Covers the screen, at the desktop's own resolution.</summary>
    public bool Fullscreen { get; init; }

    /// <summary>
    /// A full screen window minimizes when another window gets the focus, so players can switch to other programs.
    /// The game doesn't draw while minimized, until the player brings it back.
    /// </summary>
    public bool MinimizeOnFocusLoss { get; init; } = true;

    /// <summary>Asset path of the window's icon, or empty.</summary>
    public string Icon { get; init; } = "";

    /// <summary>The window described by the game's <c>Assets/Game.json</c>.</summary>
    public static WindowSettings From(GameSettings game) => new()
    {
        Title = game.Name,
        Width = game.Width,
        Height = game.Height,
        Resizable = game.Resizable,
        Fullscreen = game.Fullscreen,
        VSync = game.VSync,
        Icon = game.Icon,
    };
}
