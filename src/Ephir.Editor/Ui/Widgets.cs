using System.Numerics;
using ImGuiNET;

namespace Ephir.Editor.Ui;

/// <summary>
/// The editor's custom controls, drawn on ImGui's draw list: menu items, pill buttons, segmented controls,
/// switches, choice cards and grouped settings rows.
/// </summary>
static class W
{
    static readonly Dictionary<uint, float> Anim = [];

    static ImDrawListPtr Dl => ImGui.GetWindowDrawList();
    static uint U(Vector4 c) => Theme.U32(c);

    static float Animate(uint id, float target, float speed = 14f)
    {
        float v = Anim.GetValueOrDefault(id, target);
        v += (target - v) * (1f - MathF.Exp(-speed * ImGui.GetIO().DeltaTime));
        Anim[id] = v;
        return v;
    }

    // ------------------------------------------------------------------ text

    public static void Text(string text, Vector4? color = null, ImFontPtr? font = null)
    {
        if (font is { } f) ImGui.PushFont(f);
        if (color is { } c) ImGui.PushStyleColor(ImGuiCol.Text, c);
        ImGui.TextUnformatted(text);
        if (color is not null) ImGui.PopStyleColor();
        if (font is not null) ImGui.PopFont();
    }

    public static void Wrapped(string text, Vector4 color, float width, ImFontPtr? font = null)
    {
        if (font is { } f) ImGui.PushFont(f);
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.PushTextWrapPos(ImGui.GetCursorPosX() + width);
        ImGui.TextUnformatted(text);
        ImGui.PopTextWrapPos();
        ImGui.PopStyleColor();
        if (font is not null) ImGui.PopFont();
    }

    /// <summary>Page title with an optional muted description underneath.</summary>
    public static void PageHeader(string title, string? description = null)
    {
        Text(title, Theme.Text, Theme.Title);
        if (description is not null)
        {
            ImGui.SetCursorPosY(ImGui.GetCursorPosY() - Theme.D(2));
            Wrapped(description, Theme.TextMuted, ImGui.GetContentRegionAvail().X);
        }
    }

    /// <summary>A section heading such as "Interface Layout".</summary>
    public static void SectionTitle(string title, string? description = null)
    {
        ImGui.Dummy(new Vector2(0, Theme.D(6)));
        Text(title, Theme.Text, Theme.Medium);
        if (description is not null) Wrapped(description, Theme.TextMuted, ImGui.GetContentRegionAvail().X, Theme.Small);
    }

    /// <summary>Small uppercase label, e.g. "PREFERENCES".</summary>
    public static void Caption(string text)
    {
        ImGui.Dummy(new Vector2(0, Theme.D(4)));
        ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Theme.S(8));
        Text(text.ToUpperInvariant(), Theme.TextMuted, Theme.SmallMedium);
    }

    public static void Spacing(float px) => ImGui.Dummy(new Vector2(0, Theme.D(px)));

    // ------------------------------------------------------------------ buttons

    /// <summary>Sidebar navigation row.</summary>
    public static bool NavItem(string id, Icon icon, string label, bool selected, bool dimUnselected = false, float indent = 0)
    {
        var pos = ImGui.GetCursorScreenPos();
        var size = new Vector2(ImGui.GetContentRegionAvail().X, Theme.D(32));
        bool clicked = ImGui.InvisibleButton(id, size);
        bool hovered = ImGui.IsItemHovered();
        if (selected || hovered)
            Dl.AddRectFilled(pos, pos + size, U(selected ? Theme.Selected : Theme.Hover), Theme.S(8));
        var textColor = selected || !dimUnselected ? Theme.Text : (hovered ? Theme.Text : Theme.TextSecondary);
        float iconX = pos.X + Theme.S(12) + indent;
        Icons.Draw(Dl, icon, new Vector2(iconX + Theme.S(7), pos.Y + size.Y / 2), Theme.S(16), U(textColor));
        ImGui.PushFont(Theme.Regular);
        Dl.AddText(new Vector2(iconX + Theme.S(24), pos.Y + (size.Y - ImGui.GetTextLineHeight()) / 2), U(textColor), label);
        ImGui.PopFont();
        return clicked;
    }

    /// <summary>Bordered button with an icon, such as Add component.</summary>
    public static bool OutlineButton(string id, Icon icon, string label, float width = 0, float height = 0)
    {
        ImGui.PushFont(Theme.Regular);
        var textSize = ImGui.CalcTextSize(label);
        var size = new Vector2(width > 0 ? width : textSize.X + Theme.S(44), height > 0 ? height : Theme.D(32));
        var pos = ImGui.GetCursorScreenPos();
        bool clicked = ImGui.InvisibleButton(id, size);
        bool hovered = ImGui.IsItemHovered();
        Dl.AddRectFilled(pos, pos + size, U(hovered ? Theme.Selected : Theme.Raised), size.Y / 2);
        Dl.AddRect(pos, pos + size, U(Theme.InputBorder), size.Y / 2);
        Icons.Draw(Dl, icon, new Vector2(pos.X + Theme.S(18), pos.Y + size.Y / 2), Theme.S(14), U(Theme.Text));
        Dl.AddText(new Vector2(pos.X + Theme.S(32), pos.Y + (size.Y - textSize.Y) / 2), U(Theme.Text), label);
        ImGui.PopFont();
        return clicked;
    }

    public static float PillWidth(string label, bool icon = false)
    {
        ImGui.PushFont(Theme.Small);
        float w = ImGui.CalcTextSize(label).X + (icon ? Theme.S(18) : 0) + Theme.S(26);
        ImGui.PopFont();
        return w;
    }

    /// <summary>Rounded pill. Primary = accent filled (e.g. Play); otherwise a quiet gray pill.</summary>
    public static bool Pill(string id, string label, Icon? icon = null, bool primary = true, float height = 0, Vector4? fill = null)
    {
        ImGui.PushFont(Theme.Small);
        var textSize = ImGui.CalcTextSize(label);
        float h = height > 0 ? height : Theme.S(26);
        float iconSpace = icon is null ? 0 : Theme.S(18);
        var size = new Vector2(textSize.X + iconSpace + Theme.S(26), h);
        var pos = ImGui.GetCursorScreenPos();
        bool clicked = ImGui.InvisibleButton(id, size);
        bool hovered = ImGui.IsItemHovered(), active = ImGui.IsItemActive();
        var bg = fill ?? (primary ? Theme.Accent : Theme.Pill);
        if (hovered) bg = Theme.Mix(bg, Theme.Text, active ? 0.05f : 0.1f);
        Dl.AddRectFilled(pos, pos + size, U(bg), h / 2);
        if (!primary && fill is null) Dl.AddRect(pos, pos + size, U(Theme.SegmentBorder), h / 2);
        float x = pos.X + Theme.S(13);
        var fg = primary || fill is not null ? Vector4.One : Theme.TextSecondary;
        if (icon is { } ic)
        {
            Icons.Draw(Dl, ic, new Vector2(x + Theme.S(6), pos.Y + h / 2), Theme.S(10), U(fg));
            x += iconSpace;
        }
        Dl.AddText(new Vector2(x, pos.Y + (h - textSize.Y) / 2), U(fg), label);
        ImGui.PopFont();
        return clicked;
    }

    public static bool IconButton(string id, Icon icon, string? tooltip = null, float size = 0, bool active = false, Vector4? color = null)
    {
        float s = size > 0 ? size : Theme.S(28);
        var pos = ImGui.GetCursorScreenPos();
        bool clicked = ImGui.InvisibleButton(id, new Vector2(s, s));
        bool hovered = ImGui.IsItemHovered();
        if (hovered || active) Dl.AddRectFilled(pos, pos + new Vector2(s, s), U(active ? Theme.Selected : Theme.Hover), Theme.S(8));
        var fg = color ?? (hovered || active ? Theme.Text : Theme.TextSecondary);
        Icons.Draw(Dl, icon, pos + new Vector2(s, s) / 2, s * 0.57f, U(fg));
        if (hovered && tooltip is not null) Tooltip(tooltip);
        return clicked;
    }

    public static void Tooltip(string text)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.S(10), Theme.S(6)));
        ImGui.BeginTooltip();
        Text(text, Theme.Text, Theme.Small);
        ImGui.EndTooltip();
        ImGui.PopStyleVar();
    }

    // ------------------------------------------------------------------ inputs

    /// <summary>A pill-shaped segmented control (e.g. "Queue | Send immediately").</summary>
    public static bool Segmented(string id, string[] options, ref int index, float height = 0)
    {
        ImGui.PushFont(Theme.Regular);
        float h = height > 0 ? height : Theme.D(32);
        float pad = Theme.S(3);
        var widths = options.Select(o => ImGui.CalcTextSize(o).X + Theme.S(24)).ToArray();
        float total = widths.Sum() + pad * 2;
        var pos = ImGui.GetCursorScreenPos();
        var dl = Dl;
        dl.AddRectFilled(pos, pos + new Vector2(total, h), U(Theme.SegmentTrack), h / 2);
        dl.AddRect(pos, pos + new Vector2(total, h), U(Theme.Border), h / 2);

        bool changed = false;
        float x = pos.X + pad;
        for (int i = 0; i < options.Length; i++)
        {
            var min = new Vector2(x, pos.Y + pad);
            var size = new Vector2(widths[i], h - pad * 2);
            ImGui.SetCursorScreenPos(min);
            if (ImGui.InvisibleButton($"{id}##{i}", size) && index != i)
            {
                index = i;
                changed = true;
            }
            bool hovered = ImGui.IsItemHovered();
            bool active = index == i;
            if (active)
            {
                dl.AddRectFilled(min, min + size, U(Theme.SegmentActive), size.Y / 2);
                dl.AddRect(min, min + size, U(Theme.SegmentBorder), size.Y / 2);
            }
            var ts = ImGui.CalcTextSize(options[i]);
            dl.AddText(min + (size - ts) / 2, U(active || hovered ? Theme.Text : Theme.TextSecondary), options[i]);
            x += widths[i];
        }
        ImGui.SetCursorScreenPos(pos);
        ImGui.Dummy(new Vector2(total, h));
        ImGui.PopFont();
        return changed;
    }

    public static float SegmentedWidth(string[] options)
    {
        ImGui.PushFont(Theme.Regular);
        float w = options.Sum(o => ImGui.CalcTextSize(o).X + Theme.S(24)) + Theme.S(6);
        ImGui.PopFont();
        return w;
    }

    /// <summary>An iOS-style toggle switch.</summary>
    public static bool Switch(string id, ref bool value)
    {
        var size = new Vector2(Theme.S(40), Theme.S(22));
        var pos = ImGui.GetCursorScreenPos();
        bool clicked = ImGui.InvisibleButton(id, size);
        if (clicked) value = !value;
        float t = Animate(ImGui.GetItemID(), value ? 1f : 0f);
        var track = Vector4.Lerp(Theme.SwitchOff, Theme.Accent, t);
        if (ImGui.IsItemHovered()) track = Theme.Mix(track, Theme.Text, 0.06f);
        Dl.AddRectFilled(pos, pos + size, U(track), size.Y / 2);
        float r = size.Y / 2 - Theme.S(3.5f);
        var knob = new Vector2(pos.X + size.Y / 2 + t * (size.X - size.Y), pos.Y + size.Y / 2);
        Dl.AddCircleFilled(knob, r, 0xFFFFFFFF, 24);
        return clicked;
    }

    public static Vector2 SwitchSize => new(Theme.S(40), Theme.S(22));

    /// <summary>A search box with a magnifier, full rounded field.</summary>
    public static bool SearchField(string id, string hint, ref string text, float width = 0)
    {
        float w = width > 0 ? width : ImGui.GetContentRegionAvail().X;
        float h = Theme.D(34);
        var pos = ImGui.GetCursorScreenPos();
        Dl.AddRectFilled(pos, pos + new Vector2(w, h), U(Theme.Raised), h / 2);
        Dl.AddRect(pos, pos + new Vector2(w, h), U(Theme.InputBorder), h / 2);
        Icons.Draw(Dl, Icon.Search, new Vector2(pos.X + Theme.S(16), pos.Y + h / 2), Theme.S(15), U(Theme.TextMuted));

        ImGui.PushStyleColor(ImGuiCol.FrameBg, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.FrameBgHovered, Vector4.Zero);
        ImGui.PushStyleColor(ImGuiCol.FrameBgActive, Vector4.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.FrameBorderSize, 0f);
        ImGui.PushFont(Theme.Regular);
        float fh = ImGui.GetFrameHeight();
        ImGui.SetCursorScreenPos(new Vector2(pos.X + Theme.S(28), pos.Y + (h - fh) / 2));
        ImGui.SetNextItemWidth(w - Theme.S(36));
        bool changed = ImGui.InputTextWithHint(id, hint, ref text, 256);
        ImGui.PopFont();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor(3);
        ImGui.SetCursorScreenPos(pos);
        ImGui.Dummy(new Vector2(w, h));
        return changed;
    }

    /// <summary>A selectable card with icon, title and description (e.g. interface layout choices).</summary>
    public static bool ChoiceCard(string id, Icon icon, string title, string description, bool selected, Vector2 size)
    {
        var pos = ImGui.GetCursorScreenPos();
        bool clicked = ImGui.InvisibleButton(id, size);
        bool hovered = ImGui.IsItemHovered();
        var bg = selected ? Theme.AccentTint : hovered ? Theme.Mix(Theme.Canvas, Theme.Text, 0.03f) : Theme.Canvas;
        Dl.AddRectFilled(pos, pos + size, U(bg), Theme.S(12));
        Dl.AddRect(pos, pos + size, U(selected ? Theme.Accent : Theme.Border), Theme.S(12), ImDrawFlags.None, selected ? 1.5f : 1f);
        var p = pos + new Vector2(Theme.S(16), Theme.S(16));
        Icons.Draw(Dl, icon, p + new Vector2(Theme.S(8), Theme.S(8)), Theme.S(18), U(Theme.Text));
        ImGui.PushFont(Theme.Medium);
        Dl.AddText(p + new Vector2(0, Theme.S(26)), U(Theme.Text), title);
        ImGui.PopFont();
        ImGui.PushFont(Theme.Small);
        Dl.AddText(ImGui.GetFont(), ImGui.GetFontSize(), p + new Vector2(0, Theme.S(48)), U(Theme.TextMuted), description, size.X - Theme.S(32));
        ImGui.PopFont();
        return clicked;
    }

    /// <summary>ImGui's combo box with a chevron in place of its arrow button. Call <c>ImGui.EndCombo</c> when true.</summary>
    public static bool BeginCombo(string id, string preview, ImGuiComboFlags flags = ImGuiComboFlags.None)
    {
        var dl = Dl;
        float h = ImGui.GetFrameHeight();
        var chevron = ImGui.GetCursorScreenPos() + new Vector2(ImGui.CalcItemWidth() - h * 0.55f, h / 2);
        bool open = ImGui.BeginCombo(id, preview, flags | ImGuiComboFlags.NoArrowButton);
        Icons.Draw(dl, Icon.ChevronDown, chevron, Theme.S(9), U(Theme.TextSecondary));
        return open;
    }

    public static void KeyCap(string key)
    {
        ImGui.PushFont(Theme.Small);
        var ts = ImGui.CalcTextSize(key);
        var size = new Vector2(MathF.Max(ts.X + Theme.S(14), Theme.S(24)), Theme.S(24));
        var pos = ImGui.GetCursorScreenPos();
        ImGui.Dummy(size);
        Dl.AddRectFilled(pos, pos + size, U(Theme.Raised), Theme.S(6));
        Dl.AddRect(pos, pos + size, U(Theme.Border), Theme.S(6));
        Dl.AddText(pos + (size - ts) / 2, U(Theme.TextSecondary), key);
        ImGui.PopFont();
    }

    // ------------------------------------------------------------------ grouped rows

    static Vector2 _rowsStart;
    static float _rowsWidth;
    static readonly List<float> _dividers = [];
    static bool _firstRow;

    /// <summary>Starts a bordered group of rows (settings style). End with <see cref="EndRows"/>.</summary>
    public static void BeginRows()
    {
        var dl = Dl;
        dl.ChannelsSplit(2);
        dl.ChannelsSetCurrent(1);
        _rowsStart = ImGui.GetCursorScreenPos();
        _rowsWidth = ImGui.GetContentRegionAvail().X;
        _dividers.Clear();
        _firstRow = true;
    }

    /// <summary>One row: title and description on the left, a control on the right.</summary>
    public static void Row(string title, string? description, Vector2 controlSize, Action control)
    {
        var start = ImGui.GetCursorScreenPos();
        if (!_firstRow) _dividers.Add(start.Y);
        _firstRow = false;

        float padX = Theme.S(14), padY = Theme.D(12);
        float textWidth = _rowsWidth - controlSize.X - padX * 3;
        ImGui.SetCursorScreenPos(start + new Vector2(padX, padY));
        ImGui.BeginGroup();
        Text(title, Theme.Text, Theme.Regular);
        if (description is not null) Wrapped(description, Theme.TextMuted, textWidth, Theme.Small);
        ImGui.EndGroup();
        float rowHeight = MathF.Max(ImGui.GetItemRectMax().Y - start.Y + padY, controlSize.Y + padY * 2);

        ImGui.SetCursorScreenPos(new Vector2(start.X + _rowsWidth - padX - controlSize.X, start.Y + (rowHeight - controlSize.Y) / 2));
        ImGui.BeginGroup();
        control();
        ImGui.EndGroup();

        ImGui.SetCursorScreenPos(new Vector2(start.X, start.Y + rowHeight));
    }

    public static void EndRows()
    {
        var dl = Dl;
        var end = new Vector2(_rowsStart.X + _rowsWidth, ImGui.GetCursorScreenPos().Y);
        dl.ChannelsSetCurrent(0);
        dl.AddRectFilled(_rowsStart, end, U(Theme.Canvas), Theme.S(14));
        dl.AddRect(_rowsStart, end, U(Theme.Border), Theme.S(14));
        foreach (var y in _dividers)
            dl.AddLine(new Vector2(_rowsStart.X + 1, y), new Vector2(end.X - 1, y), U(Theme.Border));
        dl.ChannelsMerge();
        ImGui.Dummy(new Vector2(_rowsWidth, Theme.D(4)));
    }

    /// <summary>A rounded card background around custom content. Call <see cref="EndCard"/> after.</summary>
    public static void BeginCard(string id, float height = 0, float padding = 16)
    {
        var p = Theme.D(padding);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(p, p));
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.Canvas);
        ImGui.PushStyleColor(ImGuiCol.Border, Theme.Border);
        ImGui.BeginChild(id, new Vector2(0, height), ImGuiChildFlags.Borders | ImGuiChildFlags.AlwaysUseWindowPadding |
            (height <= 0 ? ImGuiChildFlags.AutoResizeY : ImGuiChildFlags.None), ImGuiWindowFlags.NoScrollbar);
    }

    public static void EndCard()
    {
        ImGui.EndChild();
        ImGui.PopStyleColor(2);
        ImGui.PopStyleVar();
    }

    /// <summary>"Label ........ value" line inside cards.</summary>
    public static void KeyValue(string label, string value)
    {
        Text(label, Theme.TextMuted, Theme.Regular);
        ImGui.SameLine();
        ImGui.PushFont(Theme.Regular);
        float w = ImGui.CalcTextSize(value).X;
        ImGui.SetCursorPosX(MathF.Max(ImGui.GetCursorPosX(), (ImGui.GetCursorPosX() + ImGui.GetContentRegionAvail().X) - w));
        ImGui.PopFont();
        Text(value, Theme.Text, Theme.Regular);
    }
}
