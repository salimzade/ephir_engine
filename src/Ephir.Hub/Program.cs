using Ephir.Editor;

// The list of games, making new ones and opening them in the editor. See ProjectHub.
using var hub = new HubWindow { Overlay = new ProjectHub() };
hub.Run();
