using Ephir.Sandbox;

using var game = new SandboxGame();
#if EPHIR_EDITOR
// The editor wraps the game by default; run with --no-editor for the bare game. A built game has no editor.
if (!args.Contains("--no-editor")) game.Overlay = new Ephir.Editor.EditorOverlay();
#endif
game.Run();
