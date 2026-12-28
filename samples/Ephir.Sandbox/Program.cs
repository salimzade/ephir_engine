using Ephir.Sandbox;

using Ephir.Editor;

// The editor wraps the game by default; run with --no-editor for the bare game.
using var game = new SandboxGame();
if (!args.Contains("--no-editor")) game.Overlay = new EditorOverlay();
game.Run();
