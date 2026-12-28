using System.Text.Json.Nodes;

namespace Ephir.Scenes;

/// <summary>
/// Stands in for a component whose class no longer exists (renamed or deleted). Its saved data is kept,
/// so the scene round-trips unchanged and the component comes back when the class does.
/// </summary>
public sealed class MissingComponent : Component
{
    [NotSerialized] public string TypeName { get; internal set; } = "";
    [NotSerialized] internal JsonObject Data { get; set; } = [];
}
