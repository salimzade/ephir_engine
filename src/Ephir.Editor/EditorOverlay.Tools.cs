using System.Numerics;
using Ephir.Editor.Ui;
using ImGuiNET;

namespace Ephir.Editor;

/// <summary>
/// The tool windows around the viewport: stripes of icons at the edges, panels, and splitters between them. A panel is
/// moved by dragging its header or its icon to another place, or out of the game into a window of its own.
/// </summary>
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

    /// <summary>The tool being dragged to another place, and its size as it was (for its window, if it gets one).</summary>
    string? _moving;
    Vector2 _movingSize;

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

    /// <summary>Takes a tool out into a window of its own, or puts it back into its slot.</summary>
    void ToggleFloating(string id, Vector2 size)
    {
        if (Layout.IsFloating(id)) Layout.Dock(id);
        else Layout.Float(id, (int)size.X, (int)size.Y, WindowPositionAt(ImGui.GetMousePos()));
        _focus = id;
        _settings.Save();
    }

    /// <summary>The screen position for a window whose top left corner goes near <paramref name="mouse"/> in the game's window.</summary>
    (int X, int Y)? WindowPositionAt(Vector2 mouse) =>
        _game.Window.Position is { } p ? (p.X + (int)mouse.X - (int)Theme.S(60), p.Y + (int)mouse.Y - (int)Theme.S(16)) : null;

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
        DragTool(area);
    }

    void StartMoving(ToolWindow tool, Vector2 size)
    {
        if (_moving is not null || _dragging is not null) return;
        _moving = tool.Id;
        _movingSize = size;
    }

    /// <summary>While a tool is dragged: shows where it would go, and puts it there when the mouse is let go.</summary>
    void DragTool(DockRect area)
    {
        if (_moving is not { } id || _tools.Find(t => t.Id == id) is not { } tool) return;
        if (ImGui.IsKeyPressed(ImGuiKey.Escape, false) || ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            _moving = null;
            return;
        }
        var mouse = ImGui.GetMousePos();
        var display = ImGui.GetIO().DisplaySize;
        bool outside = !ImGui.IsMousePosValid() || mouse.X < 0 || mouse.Y < 0 || mouse.X >= display.X || mouse.Y >= display.Y;
        var target = outside ? null : ToolLayout.DropTarget(mouse, area);

        var dl = ImGui.GetForegroundDrawList();
        DockRect preview;
        string label;
        if (target is { } slot)
        {
            var trial = Layout.Clone();
            trial.Move(id, slot);
            preview = trial.Arrange(area, Theme.Scale, Exists).Slots[slot];
            label = SlotNames.First(n => n.Slot == slot).Name;
        }
        else
        {
            var t = Layout.Tools[id];
            var size = t.WindowWidth > 0 ? new Vector2(t.WindowWidth, t.WindowHeight) : Vector2.Max(_movingSize, new Vector2(320, 240));
            preview = new DockRect(mouse - new Vector2(Theme.S(60), Theme.S(16)), size);
            label = "Own window";
        }
        float r = Theme.S(8);
        dl.AddRectFilled(preview.Min, preview.Max, Theme.U32(Theme.Accent with { W = 0.16f }), r);
        dl.AddRect(preview.Min, preview.Max, Theme.U32(Theme.Accent), r, ImDrawFlags.None, Theme.S(2));
        ImGui.PushFont(Theme.Medium);
        var text = $"{tool.Name} — {label}";
        var ts = ImGui.CalcTextSize(text);
        var at = Vector2.Clamp(preview.Min + (preview.Size - ts) / 2, preview.Min, Vector2.Max(preview.Min, preview.Max - ts));
        dl.AddRectFilled(at - new Vector2(Theme.S(8), Theme.S(4)), at + ts + new Vector2(Theme.S(8), Theme.S(4)), Theme.U32(Theme.Surface), Theme.S(6));
        dl.AddText(at, Theme.U32(Theme.Text), text);
        ImGui.PopFont();

        if (ImGui.IsMouseDown(ImGuiMouseButton.Left)) return;
        _moving = null;
        if (target is { } to) Layout.Move(id, to);
        else
        {
            var t = Layout.Tools[id];
            var size = t.WindowWidth > 0 ? new Vector2(t.WindowWidth, t.WindowHeight) : _movingSize;
            Layout.Float(id, (int)size.X, (int)size.Y, outside ? null : WindowPositionAt(mouse));
        }
        _focus = id;
        _settings.Save();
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
        if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, Theme.S(6)))
        {
            var t = Layout.Tools[tool.Id];
            StartMoving(tool, t.WindowWidth > 0 ? new Vector2(t.WindowWidth, t.WindowHeight) : new Vector2(Theme.S(340), Theme.S(420)));
        }
        if (_moving == tool.Id) clicked = false; // let go after dragging: a move, not a click

        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.S(10), Theme.S(8)));
        if (ImGui.BeginPopupContextItem("##move" + tool.Id))
        {
            DrawMoveMenu(tool, new Vector2(Theme.S(340), Theme.S(420)));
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
        if (Layout.IsFloating(tool.Id))
            ImGui.GetWindowDrawList().AddRect(pos + new Vector2(size - Theme.S(11), size - Theme.S(11)),
                pos + new Vector2(size - Theme.S(4), size - Theme.S(4)), Theme.U32(open ? Theme.Accent : Theme.TextMuted), Theme.S(1.5f));
        string tip = number <= 9 ? $"{tool.Name} (Ctrl+{number})" : tool.Name;
        if (hovered && _moving is null) W.Tooltip(Layout.IsFloating(tool.Id) ? tip + ", in its own window" : tip + ". Drag to move it");
        if (clicked) ToggleTool(tool.Id);
    }

    /// <summary>The places a tool can go: slots, and a window of its own.</summary>
    void DrawMoveMenu(ToolWindow tool, Vector2 windowSize)
    {
        var t = Layout.Tools[tool.Id];
        W.Text($"Move {tool.Name} to", Theme.TextMuted, Theme.Small);
        foreach (var (slot, name) in SlotNames)
            if (ImGui.MenuItem(name, "", !t.Floating && t.Slot == slot))
            {
                Layout.Move(tool.Id, slot);
                _focus = tool.Id;
                _settings.Save();
            }
        ImGui.Separator();
        if (ImGui.MenuItem("Own window", "", t.Floating)) ToggleFloating(tool.Id, windowSize);
    }

    /// <param name="floating">Drawn as the whole of its own window.</param>
    void DrawTool(ToolWindow tool, DockRect rect, bool floating = false)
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
        float actionsLeft = right - button - Theme.S(2) - (tool.Actions is null ? 0 : Theme.S(tool.ActionsWidth) + Theme.S(4));

        // The header, but its buttons, is the handle for moving the panel (a window of its own is moved by its frame).
        ImGui.SetCursorPos(Vector2.Zero);
        ImGui.SetNextItemAllowOverlap();
        ImGui.InvisibleButton("##grab", new Vector2(MathF.Max(actionsLeft, 1), header));
        if (!floating && ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, Theme.S(6))) StartMoving(tool, rect.Size);
        if (ImGui.IsItemHovered() && _moving is null && !floating) ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.S(10), Theme.S(8)));
        if (ImGui.BeginPopupContextItem("##toolmenu"))
        {
            DrawMoveMenu(tool, rect.Size);
            ImGui.EndPopup();
        }
        ImGui.PopStyleVar();

        ImGui.SetCursorPos(new Vector2(right, (header - button) / 2));
        if (W.IconButton("##hide", Icon.Close, "Hide", button)) ToggleTool(tool.Id);
        ImGui.SetCursorPos(new Vector2(right - button - Theme.S(2), (header - button) / 2));
        if (floating ? W.IconButton("##dock", Icon.Layout, "Put back into the editor", button)
                     : W.IconButton("##float", Icon.External, "Open in its own window", button))
            ToggleFloating(tool.Id, rect.Size);
        if (tool.Actions is { } actions)
        {
            ImGui.SetCursorPos(new Vector2(actionsLeft, (header - Theme.S(28)) / 2));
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
