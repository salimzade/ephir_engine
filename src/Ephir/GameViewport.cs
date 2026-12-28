using System.Numerics;

namespace Ephir;

/// <summary>
/// The rectangle of the window the game is shown in, in window coordinates.
/// Normally the whole window; inside the editor, the Viewport panel.
/// </summary>
public readonly record struct GameViewport(Vector2 Position, Vector2 Size)
{
    public bool Contains(Vector2 point) =>
        point.X >= Position.X && point.Y >= Position.Y && point.X < Position.X + Size.X && point.Y < Position.Y + Size.Y;
}
