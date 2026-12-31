using Ephir.Editor;

// The list of games, making new ones and opening them in the editor. See ProjectHub.
// `--open PATH` (or just PATH) opens that game's folder or .csproj in the editor at once.
string? open = null;
for (int i = 0; i < args.Length; i++)
{
    if (args[i] == "--open" && i + 1 < args.Length) open = args[++i];
    else if (!args[i].StartsWith('-')) open = args[i];
}
using var hub = new HubWindow { Overlay = new ProjectHub { OpenAtStart = open } };
hub.Run();
