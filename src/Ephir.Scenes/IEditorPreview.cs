namespace Ephir.Scenes;

/// <summary>
/// A component that can play in edit mode while its entity (or a parent) is selected in the editor, e.g. particles and
/// sprite animations, so they can be tuned without pressing Play.
/// </summary>
public interface IEditorPreview
{
    /// <summary>Called every editor frame while selected, with the frame's seconds.</summary>
    void Preview(float dt);

    /// <summary>Called once when the selection moves away: go back to the resting look.</summary>
    void StopPreview();
}
