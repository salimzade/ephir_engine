namespace Ephir.Editor;

/// <summary>
/// Implement on your game to show its own settings in the editor's "Game" panel.
/// Draw with ImGui calls (ImGuiNET.ImGui.SliderFloat, Checkbox, ...).
/// </summary>
public interface IEditorPanel
{
    void DrawEditorPanel();
}
