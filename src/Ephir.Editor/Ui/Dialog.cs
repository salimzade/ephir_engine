using System.Numerics;
using ImGuiNET;

namespace Ephir.Editor.Ui;

/// <summary>Small centered modal dialogs in the editor's style.</summary>
static class Dialog
{
    public static bool Begin(string id)
    {
        ImGui.SetNextWindowPos(ImGui.GetMainViewport().GetCenter(), ImGuiCond.Appearing, new Vector2(0.5f, 0.5f));
        ImGui.SetNextWindowSizeConstraints(new Vector2(Theme.S(420), 0), new Vector2(Theme.S(520), 600));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.S(24), Theme.S(22)));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, Theme.S(14));
        ImGui.PushStyleColor(ImGuiCol.PopupBg, Theme.Canvas);
        ImGui.PushStyleColor(ImGuiCol.Border, Theme.Border);
        bool open = ImGui.BeginPopupModal(id, ImGuiWindowFlags.NoTitleBar | ImGuiWindowFlags.AlwaysAutoResize | ImGuiWindowFlags.NoSavedSettings);
        if (!open)
        {
            ImGui.PopStyleColor(2);
            ImGui.PopStyleVar(2);
        }
        return open;
    }

    public static void End()
    {
        ImGui.EndPopup();
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar(2);
    }

    /// <summary>
    /// Right-aligned pill buttons; the last one is the primary (accent) button. Returns the clicked index or -1.
    /// Esc picks a button labelled "Cancel".
    /// </summary>
    public static int Buttons(string[] labels, Vector4? primaryColor = null)
    {
        ImGui.PushFont(Theme.Small);
        float total = labels.Sum(l => ImGui.CalcTextSize(l).X + Theme.S(26)) + (labels.Length - 1) * Theme.S(8);
        ImGui.PopFont();
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X - total);
        int result = -1;
        for (int i = 0; i < labels.Length; i++)
        {
            if (i > 0) ImGui.SameLine(0, Theme.S(8));
            bool primary = i == labels.Length - 1;
            if (W.Pill($"##dlg{i}", labels[i], primary: primary, height: Theme.S(30), fill: primary ? primaryColor : null)) result = i;
        }
        if (result < 0 && ImGui.IsKeyPressed(ImGuiKey.Escape)) result = Array.IndexOf(labels, "Cancel");
        return result;
    }
}
