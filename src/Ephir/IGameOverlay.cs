using Ephir.Graphics;

namespace Ephir;

/// <summary>
/// Something that wraps a running game: the editor, a debug HUD, a profiler.
/// Assign it to <see cref="EphirGame.Overlay"/> before calling <see cref="EphirGame.Run"/>.
/// </summary>
public interface IGameOverlay : IDisposable
{
    /// <summary>
    /// Size of a small borderless window to show while the game loads; the game's own window opens when
    /// <see cref="IsLoading"/> turns false. Null opens the game's window right away.
    /// </summary>
    (int Width, int Height)? SplashSize => null;

    /// <summary>Called before each step of loading, with the splash window open: draw a frame that says what comes next.</summary>
    void Loading(EphirGame game, string step, float progress) { }

    /// <summary>True while the overlay is still getting ready after <see cref="Attach"/>. It draws the splash itself meanwhile.</summary>
    bool IsLoading => false;

    /// <summary>Called once, after the game's <c>Init</c>.</summary>
    void Attach(EphirGame game);

    /// <summary>Called every frame after input is polled, before the game updates.</summary>
    void BeginFrame(GameTime time);

    /// <summary>Whether the game should run its update this frame (false while paused).</summary>
    bool ShouldUpdateGame();

    /// <summary>
    /// Called when the window is about to close (its close button, or <see cref="EphirGame.Exit"/>). Return false to keep
    /// it open, for example to ask about unsaved work first; call <see cref="EphirGame.Exit"/> again once that's settled.
    /// </summary>
    bool AllowClose() => true;

    /// <summary>Renders the frame. Call <paramref name="renderGame"/> to draw the game wherever the overlay wants it.</summary>
    void Render(Frame frame, Action<Frame> renderGame);
}
