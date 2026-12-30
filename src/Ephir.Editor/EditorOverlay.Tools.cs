using System.Numerics;
using Ephir.Editor.Ui;
using ImGuiNET;

namespace Ephir.Editor;

/// <summary>The tool windows around the viewport: stripes of icons at the edges, panels, and splitters between them.</summary>
public sealed unsafe partial class EditorOverlay
{
    const string Hierarchy = "hierarchy", Inspector = "inspector", AssetsTool = "assets", Console = "console",
        InputTool = "input", Stats = "stats", GameTool = "game",
        TimelineTool = "timeline", AnimationTool = "animation", PhysicsTool = "physics", BuildTool = "build";

    /// <param name="Scrolls">The panel's body scrolls as a whole (others scroll a list inside).</param>
    /// <param name="Actions">Buttons in the header, drawn right-aligned in <paramref name="ActionsWidth"/>.</param>
    sealed record ToolWindow(string Id, string Name, Icon Icon, Action Draw, bool Scrolls = true, Action? Actions = null, float ActionsWidth = 0);

    static readonly (DockSlot Slot, string Name)[] SlotNames =
    [
        (DockSlot.LeftTop, "Left, top"), (DockSlot.LeftBottom, "Left, bottom"), (DockSlot.RightTop, "Right, top"),
        (DockSlot.RightBottom, "Right, bottom"), (DockSlot.BottomLeft, "Bottom, left"), (DockSlot.BottomRight, "Bottom, right"),
    ];

    readonly List<ToolWindow> _tools = [];
    DockSplitter? _dragging;

    /// <summary>The tool clicked last (null: the viewport). Scene keys such as Delete only work where they make sense.</summary>
    string? _focus;

    ToolLayout Layout => _settings.Layout;

    void CreateTools()
    {
        if (_scene is { } scene)
            _tools.Add(new(Hierarchy, "Hierarchy", Icon.Tree, scene.DrawHierarchy, Scrolls: false, scene.DrawHierarchyActions, 56));
        _tools.Add(new(Inspector, "Inspector", Icon.Sliders, DrawInspectorTool));
        _tools.Add(new(AssetsTool, "Assets", Icon.Folder, _assets.DrawPanel, Scrolls: false));
        _tools.Add(new(Console, "Console", Icon.Terminal, _console.DrawPanel, Scrolls: false));
        _tools.Add(new(InputTool, "Input", Icon.Keyboard, _inputPage.DrawPanel));
        _tools.Add(new(Stats, "Stats", Icon.Chart, () => _stats.DrawPanel(_game, _viewportSize * ImGui.GetIO().DisplayFramebufferScale)));
        if (_scene is null || _game is IEditorPanel) _tools.Add(new(GameTool, "Game", Icon.Cube, DrawGamePanel));
        if (_scene is { } s)
        {
            _tools.Add(new(TimelineTool, "Timeline", Icon.Timeline, s.DrawTimeline, Scrolls: false));
            _tools.Add(new(AnimationTool, "Sprite Animation", Icon.Animation, _animation.Draw, Scrolls: false));
            _tools.Add(new(PhysicsTool, "Physics", Icon.Collider, _physicsPage.DrawPanel));
            _tools.Add(new(BuildTool, "Build", Icon.Build, _buildPage!.DrawPanel));
        }
        RegisterTools();
    }

    void RegisterTools()
    {
        Layout.Register(Hierarchy, DockSlot.LeftTop, open: true);
        Layout.Register(Inspector, DockSlot.RightTop, open: true);
        Layout.Register(AssetsTool, DockSlot.BottomLeft, open: true);
        Layout.Register(Console, DockSlot.BottomRight, open: true);
        Layout.Register(InputTool, DockSlot.BottomLeft, open: false);
        Layout.Register(Stats, DockSlot.RightBottom, open: false);
        Layout.Register(GameTool, DockSlot.LeftBottom, open: _scene is null);
        Layout.Register(TimelineTool, DockSlot.BottomRight, open: false);
        Layout.Register(AnimationTool, DockSlot.BottomRight, open: false);
        Layout.Register(PhysicsTool, DockSlot.BottomLeft, open: false);
        Layout.Register(BuildTool, DockSlot.RightTop, open: false);
    }

    bool Exists(string id) => _tools.Exists(t => t.Id == id);

    void OpenTool(string id)
    {
        if (!Layout.IsOpen(id))
        {
            Layout.Open(id);
            _settings.Save();
        }
        _focus = id;
    }

    void ToggleTool(string id)
    {
        Layout.Toggle(id);
        _focus = Layout.IsOpen(id) ? id : null;
        _settings.Save();
    }

    void ToggleAllTools()
    {
        Layout.ToggleAll();
        _focus = null;
        _settings.Save();
    }

    float StripeWidth => Theme.S(44);

    void DrawWorkspace(Vector2 min, Vector2 max)
    {
        DrawStripe("##leftstripe", min, max.Y - min.Y, [DockSlot.LeftTop, DockSlot.LeftBottom], DockSlot.BottomLeft);
        DrawStripe("##rightstripe", new Vector2(max.X - StripeWidth, min.Y), max.Y - min.Y, [DockSlot.RightTop, DockSlot.RightBottom], DockSlot.BottomRight);

        var area = new DockRect(min + new Vector2(StripeWidth, 0), max - min - new Vector2(StripeWidth * 2, 0));
        if (area.Size.X < 50 || area.Size.Y < 50)
        {
            _viewportHovered = false;
            return;
        }
        var arranged = Layout.Arrange(area, Theme.Scale, Exists);
        HandleSplitters(arranged, area);
        if (_dragging is not null) arranged = Layout.Arrange(area, Theme.Scale, Exists);

        // The last click decides which panel keys belong to.
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) || ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            var mouse = ImGui.GetMousePos();
            if (arranged.Center.Contains(mouse)) _focus = null;
            foreach (var (slot, rect) in arranged.Slots)
                if (rect.Contains(mouse)) _focus = Layout.OpenIn(slot, Exists);
        }

        DrawViewport(arranged.Center);
        foreach (var (slot, rect) in arranged.Slots)
            if (_tools.Find(t => t.Id == Layout.OpenIn(slot, Exists)) is { } tool) DrawTool(tool, rect);
    }

    void HandleSplitters(DockArrangement arranged, DockRect area)
    {
        var dl = ImGui.GetWindowDrawList();
        foreach (var (kind, rect) in arranged.Splitters)
        {
            if (rect.Size.X < 1 || rect.Size.Y < 1) continue;
            ImGui.SetCursorScreenPos(rect.Min);
            ImGui.InvisibleButton($"##split{kind}", rect.Size);
            bool active = ImGui.IsItemActive();
            bool sideways = rect.Size.Y > rect.Size.X;
            if (active || ImGui.IsItemHovered())
            {
                ImGui.SetMouseCursor(sideways ? ImGuiMouseCursor.ResizeEW : ImGuiMouseCursor.ResizeNS);
                var c = rect.Min + rect.Size / 2;
                var half = sideways ? new Vector2(Theme.S(1), rect.Size.Y / 2) : new Vector2(rect.Size.X / 2, Theme.S(1));
                dl.AddRectFilled(c - half, c + half, Theme.U32(active ? Theme.Accent : Theme.Accent with { W = 0.5f }));
            }
            if (active && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 1f))
            {
                _dragging = kind;
                Layout.Drag(kind, ImGui.GetMousePos(), area, Theme.Scale, arranged);
            }
        }
        if (_dragging is not null && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            _dragging = null;
            _settings.Save();
        }
    }

    /// <summary>One edge of icons: side tools from the top, bottom tools from the bottom. Click toggles, right-click moves.</summary>
    void DrawStripe(string id, Vector2 min, float height, DockSlot[] side, DockSlot bottom)
    {
        float s = Theme.S(32), x = (StripeWidth - s) / 2, step = s + Theme.S(4);
        ImGui.PushID(id);
        float y = Theme.S(2);
        bool any = false;
        foreach (var slot in side)
        {
            var tools = _tools.Where(t => Layout.Tools[t.Id].Slot == slot).ToArray();
            if (tools.Length == 0) continue;
            if (any)
            {
                var at = min + new Vector2(x + Theme.S(4), y + Theme.S(2));
                ImGui.GetWindowDrawList().AddLine(at, at + new Vector2(s - Theme.S(8), 0), Theme.U32(Theme.Border));
                y += Theme.S(8);
            }
            any = true;
            foreach (var tool in tools)
            {
                DrawStripeButton(tool, min + new Vector2(x, y), s);
                y += step;
            }
        }
        var low = _tools.Where(t => Layout.Tools[t.Id].Slot == bottom).ToArray();
        y = height - low.Length * step;
        foreach (var tool in low)
        {
            DrawStripeButton(tool, min + new Vector2(x, y), s);
            y += step;
        }
        ImGui.PopID();
    }

    void DrawStripeButton(ToolWindow tool, Vector2 pos, float size)
    {
        bool open = Layout.IsOpen(tool.Id);
        ImGui.SetCursorScreenPos(pos);
        bool clicked = W.IconButton("##" + tool.Id, tool.Icon, size: size, active: open);
        bool hovered = ImGui.IsItemHovered();

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.S(10), Theme.S(8)));
        if (ImGui.BeginPopupContextItem("##move" + tool.Id))
        {
            W.Text($"Move {tool.Name} to", Theme.TextMuted, Theme.Small);
            foreach (var (slot, name) in SlotNames)
                if (ImGui.MenuItem(name, "", Layout.Tools[tool.Id].Slot == slot))
                {
                    Layout.Move(tool.Id, slot);
                    _settings.Save();
                }
            ImGui.EndPopup();
        }
        ImGui.PopStyleVar();

        if (tool.Id == Console)
        {
            var (warnings, errors) = _console.Counts();
            if (warnings + errors > 0)
                ImGui.GetWindowDrawList().AddCircleFilled(pos + new Vector2(size - Theme.S(7), Theme.S(7)), Theme.S(3.5f),
                    Theme.U32(errors > 0 ? Theme.Danger : Theme.Warning));
        }
        int number = _tools.IndexOf(tool) + 1;
        if (hovered) W.Tooltip(number <= 9 ? $"{tool.Name} (Ctrl+{number})" : tool.Name);
        if (clicked) ToggleTool(tool.Id);
    }

    void DrawTool(ToolWindow tool, DockRect rect)
    {
        const ImGuiWindowFlags still = ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse;
        ImGui.SetCursorScreenPos(rect.Min);
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.Surface);
        ImGui.PushStyleColor(ImGuiCol.Border, Theme.Border);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, Theme.S(8));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.BeginChild("##tool" + tool.Id, rect.Size, ImGuiChildFlags.Borders | ImGuiChildFlags.AlwaysUseWindowPadding, still);
        ImGui.PopStyleVar(2);
        ImGui.PopStyleColor(2);

        // Header: name, the tool's own buttons, hide.
        float header = Theme.S(34), button = Theme.S(26), pad = Theme.S(10);
        ImGui.PushFont(Theme.Medium);
        ImGui.GetWindowDrawList().AddText(rect.Min + new Vector2(pad + Theme.S(2), (header - ImGui.GetTextLineHeight()) / 2),
            Theme.U32(_focus == tool.Id ? Theme.Text : Theme.TextSecondary), tool.Name);
        ImGui.PopFont();
        float right = rect.Size.X - button - Theme.S(5);
        ImGui.SetCursorPos(new Vector2(right, (header - button) / 2));
        if (W.IconButton("##hide", Icon.Close, "Hide", button)) ToggleTool(tool.Id);
        if (tool.Actions is { } actions)
        {
            ImGui.SetCursorPos(new Vector2(right - Theme.S(tool.ActionsWidth) - Theme.S(4), (header - Theme.S(28)) / 2));
            actions();
        }

        ImGui.SetCursorPos(new Vector2(0, header));
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(pad, Theme.S(4)));
        ImGui.BeginChild("##body", Vector2.Max(rect.Size - new Vector2(1, header + Theme.S(6)), Vector2.One),
            ImGuiChildFlags.AlwaysUseWindowPadding, tool.Scrolls ? ImGuiWindowFlags.None : still);
        ImGui.PopStyleVar();
        tool.Draw();
        ImGui.EndChild();
        ImGui.EndChild();
    }

    /// <summary>The selected asset, or else the selected entity: whichever was picked last.</summary>
    void DrawInspectorTool()
    {
        if (_scene is null || _assets.Selected is not null) _assets.DrawInspector(showClose: _assets.Selected is not null);
        else _scene.DrawInspector();
    }

    void DrawGamePanel()
    {
        if (_game is IEditorPanel panel)
        {
            ImGui.PushFont(Theme.Regular);
            ImGui.PushItemWidth(-Theme.S(110));
            panel.DrawEditorPanel();
            ImGui.PopItemWidth();
            ImGui.PopFont();
        }
        else
        {
            W.Text("No game settings", Theme.Text, Theme.Medium);
            W.Wrapped("Implement IEditorPanel on your game to show its controls here.", Theme.TextMuted, ImGui.GetContentRegionAvail().X);
        }
    }
}
