using System.Numerics;
using System.Text.Json.Serialization;

namespace Ephir.Editor.Ui;

/// <summary>A place for a tool window: two at each side, one above the other, and two side by side at the bottom.</summary>
public enum DockSlot { LeftTop, LeftBottom, RightTop, RightBottom, BottomLeft, BottomRight }

/// <summary>A rectangle in window units.</summary>
public readonly record struct DockRect(Vector2 Min, Vector2 Size)
{
    public Vector2 Max => Min + Size;
    public bool Contains(Vector2 p) => p.X >= Min.X && p.Y >= Min.Y && p.X < Max.X && p.Y < Max.Y;
}

/// <summary>What dragging a splitter changes.</summary>
public enum DockSplitter { Left, Right, Bottom, LeftSplit, RightSplit, BottomSplit }

/// <summary>Where everything goes in one frame: see <see cref="ToolLayout.Arrange"/>.</summary>
public sealed record DockArrangement(DockRect Center, IReadOnlyDictionary<DockSlot, DockRect> Slots,
    IReadOnlyList<(DockSplitter Kind, DockRect Rect)> Splitters);

/// <summary>
/// Which tool windows are open, where, and how big, in the manner of JetBrains IDEs: each slot shows one tool, slots
/// around the edges are open at the same time, and the viewport keeps the middle. Saved with the editor settings.
/// </summary>
public sealed class ToolLayout
{
    public sealed class Tool
    {
        /// <summary>Where it is docked, or goes back to from its own window.</summary>
        public DockSlot Slot { get; set; }
        public bool Open { get; set; }

        /// <summary>Shown in a window of its own instead of its slot.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool Floating { get; set; }
        /// <summary>That window, in screen coordinates; no position where the system places windows itself.</summary>
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int? WindowX { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int? WindowY { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int WindowWidth { get; set; }
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public int WindowHeight { get; set; }
    }

    public Dictionary<string, Tool> Tools { get; set; } = [];

    // Sizes at 100 % interface scale.
    public float Left { get; set; } = 250;
    public float Right { get; set; } = 330;
    public float Bottom { get; set; } = 230;

    // The share of a side that its first slot gets.
    public float LeftSplit { get; set; } = 0.6f;
    public float RightSplit { get; set; } = 0.6f;
    public float BottomSplit { get; set; } = 0.55f;

    /// <summary>Side tools reach the bottom of the window and the bottom tools fit between them.</summary>
    public bool TallSides { get; set; }

    /// <summary>What was open before <see cref="ToggleAll"/> hid it.</summary>
    public List<string> Hidden { get; set; } = [];

    public const float Gap = 6, MinSide = 180, MinBottom = 110, MinCenterWidth = 360, MinCenterHeight = 220;

    /// <summary>Adds a tool the saved layout doesn't know yet, at its default place.</summary>
    public void Register(string id, DockSlot slot, bool open)
    {
        if (!Tools.ContainsKey(id)) Tools[id] = new Tool { Slot = slot, Open = open && OpenIn(slot) is null };
    }

    public const int MinWindowWidth = 240, MinWindowHeight = 160;

    public bool IsOpen(string id) => Tools.TryGetValue(id, out var t) && t.Open;

    public bool IsFloating(string id) => Tools.TryGetValue(id, out var t) && t.Floating;

    /// <summary>The docked tool a slot shows (tools in windows of their own don't take it).</summary>
    public string? OpenIn(DockSlot slot, Func<string, bool>? available = null) =>
        Tools.FirstOrDefault(t => t.Value.Open && !t.Value.Floating && t.Value.Slot == slot && available?.Invoke(t.Key) != false).Key;

    /// <summary>Any open tool, or null when the viewport has the window to itself.</summary>
    public string? OpenIn(Func<string, bool> available) => Tools.FirstOrDefault(t => t.Value.Open && available(t.Key)).Key;

    /// <summary>Opens a tool, in place of the one its slot shows; or its own window.</summary>
    public void Open(string id)
    {
        if (!Tools.TryGetValue(id, out var tool)) return;
        if (!tool.Floating)
            foreach (var other in Tools.Values)
                if (other != tool && other.Slot == tool.Slot && !other.Floating) other.Open = false;
        tool.Open = true;
        Hidden.Clear();
    }

    public void Close(string id)
    {
        if (Tools.TryGetValue(id, out var tool)) tool.Open = false;
    }

    public void Toggle(string id)
    {
        if (IsOpen(id)) Close(id);
        else Open(id);
    }

    /// <summary>Moves a tool to another slot (out of its window, if it has one) and opens it there.</summary>
    public void Move(string id, DockSlot slot)
    {
        if (!Tools.TryGetValue(id, out var tool)) return;
        tool.Slot = slot;
        tool.Floating = false;
        Open(id);
    }

    /// <summary>Puts a tool back into its slot.</summary>
    public void Dock(string id)
    {
        if (Tools.TryGetValue(id, out var tool)) Move(id, tool.Slot);
    }

    /// <summary>
    /// Opens a tool in a window of its own. The size and position are used when given, otherwise the window keeps the
    /// ones it had last time (or gets <paramref name="width"/> × <paramref name="height"/> the first time).
    /// </summary>
    public void Float(string id, int width, int height, (int X, int Y)? position = null)
    {
        if (!Tools.TryGetValue(id, out var tool)) return;
        bool had = tool.WindowWidth > 0 && tool.WindowHeight > 0;
        if (!had || position is not null)
        {
            tool.WindowWidth = Math.Max(width, MinWindowWidth);
            tool.WindowHeight = Math.Max(height, MinWindowHeight);
            (tool.WindowX, tool.WindowY) = (position?.X, position?.Y);
        }
        tool.Floating = true;
        Open(id);
    }

    /// <summary>
    /// Where a tool dropped at <paramref name="mouse"/> goes, or null for a window of its own: the outer quarters of
    /// <paramref name="area"/> are the sides (upper or lower half), the lower part between them is the bottom (left or
    /// right half), and the middle, where the game is, takes the tool out of the window.
    /// </summary>
    public static DockSlot? DropTarget(Vector2 mouse, DockRect area)
    {
        if (area.Size.X <= 0 || area.Size.Y <= 0) return null;
        var rel = (mouse - area.Min) / area.Size;
        if (rel.Y < 0 || rel.Y > 1.05f) return null; // the top bar, or below the window
        bool upper = rel.Y < 0.5f;
        if (rel.X < 0.25f) return rel.X < -0.2f ? null : upper ? DockSlot.LeftTop : DockSlot.LeftBottom;
        if (rel.X > 0.75f) return rel.X > 1.2f ? null : upper ? DockSlot.RightTop : DockSlot.RightBottom;
        if (rel.Y > 0.65f) return rel.X < 0.5f ? DockSlot.BottomLeft : DockSlot.BottomRight;
        return null;
    }

    /// <summary>A copy to try changes on, such as where a dragged tool would go.</summary>
    public ToolLayout Clone()
    {
        var copy = (ToolLayout)MemberwiseClone();
        copy.Tools = Tools.ToDictionary(t => t.Key, t => new Tool
        {
            Slot = t.Value.Slot, Open = t.Value.Open, Floating = t.Value.Floating,
            WindowX = t.Value.WindowX, WindowY = t.Value.WindowY, WindowWidth = t.Value.WindowWidth, WindowHeight = t.Value.WindowHeight,
        });
        copy.Hidden = [..Hidden];
        return copy;
    }

    /// <summary>Hides every tool so the viewport fills the window; again brings them back.</summary>
    public void ToggleAll()
    {
        var open = Tools.Where(t => t.Value.Open).Select(t => t.Key).ToList();
        if (open.Count > 0)
        {
            foreach (var id in open) Tools[id].Open = false;
            Hidden = open;
            return;
        }
        foreach (var id in Hidden.ToArray())
            if (Tools.TryGetValue(id, out var tool)) tool.Open = true;
        Hidden.Clear();
    }

    /// <summary>
    /// Splits <paramref name="area"/> between the open tools and the viewport. When the window is small the tools give
    /// way first, so the viewport keeps a usable size.
    /// </summary>
    /// <param name="available">Tools that exist for this game (others are saved but not shown).</param>
    public DockArrangement Arrange(DockRect area, float scale, Func<string, bool>? available = null)
    {
        float gap = Gap * scale;
        bool Has(DockSlot s) => OpenIn(s, available) is not null;
        bool left = Has(DockSlot.LeftTop) || Has(DockSlot.LeftBottom);
        bool right = Has(DockSlot.RightTop) || Has(DockSlot.RightBottom);
        bool bottom = Has(DockSlot.BottomLeft) || Has(DockSlot.BottomRight);

        float l = left ? MathF.Max(Left, MinSide) * scale : 0, r = right ? MathF.Max(Right, MinSide) * scale : 0;
        float sideRoom = MathF.Max(0, area.Size.X - MinCenterWidth * scale - (left ? gap : 0) - (right ? gap : 0));
        if (l + r > sideRoom) (l, r) = (l * sideRoom / (l + r), r * sideRoom / (l + r));
        float bottomRoom = MathF.Max(0, area.Size.Y - MinCenterHeight * scale - gap);
        float b = bottom ? MathF.Min(MathF.Max(Bottom, MinBottom) * scale, bottomRoom) : 0;

        float upper = area.Size.Y - (bottom ? b + gap : 0);
        float sideHeight = TallSides ? area.Size.Y : upper;
        float centerX = area.Min.X + (left ? l + gap : 0);
        float centerWidth = area.Size.X - (left ? l + gap : 0) - (right ? r + gap : 0);

        var slots = new Dictionary<DockSlot, DockRect>();
        var splitters = new List<(DockSplitter, DockRect)>();

        void Pair(DockRect side, DockSlot first, DockSlot second, float share, DockSplitter splitter, bool vertical)
        {
            if (!Has(first) || !Has(second))
            {
                slots[Has(first) ? first : second] = side;
                return;
            }
            var axis = vertical ? Vector2.UnitY : Vector2.UnitX;
            var cross = Vector2.One - axis;
            float total = Vector2.Dot(side.Size, axis) - gap;
            float a = total * Math.Clamp(share, 0.15f, 0.85f);
            slots[first] = new DockRect(side.Min, side.Size * cross + axis * a);
            slots[second] = new DockRect(side.Min + axis * (a + gap), side.Size * cross + axis * (total - a));
            splitters.Add((splitter, new DockRect(side.Min + axis * a, side.Size * cross + axis * gap)));
        }

        if (left)
        {
            Pair(new DockRect(area.Min, new Vector2(l, sideHeight)), DockSlot.LeftTop, DockSlot.LeftBottom, LeftSplit, DockSplitter.LeftSplit, true);
            splitters.Add((DockSplitter.Left, new DockRect(area.Min + new Vector2(l, 0), new Vector2(gap, sideHeight))));
        }
        if (right)
        {
            var min = new Vector2(area.Max.X - r, area.Min.Y);
            Pair(new DockRect(min, new Vector2(r, sideHeight)), DockSlot.RightTop, DockSlot.RightBottom, RightSplit, DockSplitter.RightSplit, true);
            splitters.Add((DockSplitter.Right, new DockRect(min - new Vector2(gap, 0), new Vector2(gap, sideHeight))));
        }
        if (bottom)
        {
            var min = new Vector2(TallSides ? centerX : area.Min.X, area.Max.Y - b);
            float width = TallSides ? centerWidth : area.Size.X;
            Pair(new DockRect(min, new Vector2(width, b)), DockSlot.BottomLeft, DockSlot.BottomRight, BottomSplit, DockSplitter.BottomSplit, false);
            splitters.Add((DockSplitter.Bottom, new DockRect(min - new Vector2(0, gap), new Vector2(width, gap))));
        }
        return new DockArrangement(new DockRect(new Vector2(centerX, area.Min.Y), new Vector2(centerWidth, upper)), slots, splitters);
    }

    /// <summary>Resizes so that a splitter follows the mouse.</summary>
    public void Drag(DockSplitter splitter, Vector2 mouse, DockRect area, float scale, DockArrangement now)
    {
        float maxSide = MathF.Max(MinSide, area.Size.X / scale - MinCenterWidth - MinSide);
        float maxBottom = MathF.Max(MinBottom, area.Size.Y / scale - MinCenterHeight - Gap);
        float half = Gap / 2;
        float Share(DockSlot a, DockSlot b, bool vertical)
        {
            var (first, second) = (now.Slots[a], now.Slots[b]);
            return Math.Clamp(vertical
                ? (mouse.Y - half * scale - first.Min.Y) / (first.Size.Y + second.Size.Y)
                : (mouse.X - half * scale - first.Min.X) / (first.Size.X + second.Size.X), 0.15f, 0.85f);
        }
        switch (splitter)
        {
            case DockSplitter.Left: Left = Math.Clamp((mouse.X - area.Min.X) / scale - half, MinSide, maxSide); break;
            case DockSplitter.Right: Right = Math.Clamp((area.Max.X - mouse.X) / scale - half, MinSide, maxSide); break;
            case DockSplitter.Bottom: Bottom = Math.Clamp((area.Max.Y - mouse.Y) / scale - half, MinBottom, maxBottom); break;
            case DockSplitter.LeftSplit: LeftSplit = Share(DockSlot.LeftTop, DockSlot.LeftBottom, true); break;
            case DockSplitter.RightSplit: RightSplit = Share(DockSlot.RightTop, DockSlot.RightBottom, true); break;
            case DockSplitter.BottomSplit: BottomSplit = Share(DockSlot.BottomLeft, DockSlot.BottomRight, false); break;
        }
    }
}
