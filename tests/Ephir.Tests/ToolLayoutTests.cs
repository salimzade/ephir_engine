using System.Numerics;
using System.Text.Json;
using Ephir.Editor;
using Ephir.Editor.Ui;

namespace Ephir.Tests;

public class ToolLayoutTests
{
    static readonly DockRect Window = new(new Vector2(44, 44), new Vector2(1512, 830));

    static ToolLayout Standard()
    {
        var layout = new ToolLayout();
        layout.Register("hierarchy", DockSlot.LeftTop, true);
        layout.Register("inspector", DockSlot.RightTop, true);
        layout.Register("assets", DockSlot.BottomLeft, true);
        layout.Register("console", DockSlot.BottomRight, true);
        layout.Register("input", DockSlot.BottomLeft, false);
        return layout;
    }

    static bool Overlap(DockRect a, DockRect b) =>
        a.Min.X < b.Max.X - 0.01f && b.Min.X < a.Max.X - 0.01f && a.Min.Y < b.Max.Y - 0.01f && b.Min.Y < a.Max.Y - 0.01f;

    [Theory]
    [InlineData(1512, 830, 1f, false)]
    [InlineData(1512, 830, 1f, true)]
    [InlineData(1512, 830, 1.25f, false)]
    [InlineData(700, 400, 1f, true)]
    public void PanelsSurroundTheViewportWithoutOverlapping(float width, float height, float scale, bool tall)
    {
        var layout = Standard();
        layout.TallSides = tall;
        var area = new DockRect(new Vector2(44, 44), new Vector2(width, height));
        var a = layout.Arrange(area, scale);

        Assert.Equal(4, a.Slots.Count);
        var all = a.Slots.Values.Append(a.Center).ToArray();
        for (int i = 0; i < all.Length; i++)
        {
            Assert.True(all[i].Min.X >= area.Min.X - 0.01f && all[i].Min.Y >= area.Min.Y - 0.01f);
            Assert.True(all[i].Max.X <= area.Max.X + 0.01f && all[i].Max.Y <= area.Max.Y + 0.01f);
            for (int j = i + 1; j < all.Length; j++) Assert.False(Overlap(all[i], all[j]));
        }
        Assert.True(a.Center.Size.X >= ToolLayout.MinCenterWidth * scale - 0.01f);
        Assert.True(a.Center.Size.Y >= ToolLayout.MinCenterHeight * scale - 0.01f);
    }

    [Fact]
    public void OpeningAToolReplacesTheOneInItsSlotOnly()
    {
        var layout = Standard();
        layout.Open("input");
        Assert.False(layout.IsOpen("assets"));
        Assert.True(layout.IsOpen("input") && layout.IsOpen("console") && layout.IsOpen("hierarchy"));

        layout.Move("input", DockSlot.LeftBottom);
        layout.Open("assets");
        Assert.Equal(5, layout.Tools.Count(t => t.Value.Open));
    }

    [Fact]
    public void HidingEverythingGivesTheViewportTheWindowAndBringsItBack()
    {
        var layout = Standard();
        layout.ToggleAll();
        Assert.Equal(Window, layout.Arrange(Window, 1).Center);
        layout.ToggleAll();
        Assert.Equal(4, layout.Tools.Count(t => t.Value.Open));
    }

    [Fact]
    public void SplittersFollowTheMouseAndStopAtTheMinimum()
    {
        var layout = Standard();
        var now = layout.Arrange(Window, 1.25f);
        layout.Drag(DockSplitter.Left, new Vector2(500, 300), Window, 1.25f, now);
        now = layout.Arrange(Window, 1.25f);
        var left = now.Splitters.Single(s => s.Kind == DockSplitter.Left).Rect;
        Assert.Equal(500, left.Min.X + left.Size.X / 2, 1);

        layout.Drag(DockSplitter.BottomSplit, new Vector2(700, 800), Window, 1.25f, now);
        var split = layout.Arrange(Window, 1.25f).Splitters.Single(s => s.Kind == DockSplitter.BottomSplit).Rect;
        Assert.Equal(700, split.Min.X + split.Size.X / 2, 1);

        layout.Drag(DockSplitter.Left, new Vector2(0, 300), Window, 1.25f, now);
        Assert.Equal(ToolLayout.MinSide, layout.Left);
    }

    [Fact]
    public void TheLayoutIsSavedWithTheSettings()
    {
        var settings = new EditorSettings { Layout = Standard() };
        settings.Layout.Move("console", DockSlot.RightBottom);
        settings.Layout.Left = 300;
        var back = JsonSerializer.Deserialize<EditorSettings>(JsonSerializer.Serialize(settings))!.Layout;
        back.Register("console", DockSlot.BottomRight, false); // known already: keeps the saved place
        Assert.True(back.IsOpen("console"));
        Assert.Equal(DockSlot.RightBottom, back.Tools["console"].Slot);
        Assert.Equal(300, back.Left);

        // Settings written by an older editor have no layout.
        Assert.Empty(JsonSerializer.Deserialize<EditorSettings>("""{"LastPage":2,"ShowHierarchy":false}""")!.Layout.Tools);
    }

    [Fact]
    public void AToolInItsOwnWindowLeavesItsSlotAndComesBack()
    {
        var layout = Standard();
        layout.Float("hierarchy", 300, 500, (100, 200));

        Assert.True(layout.IsOpen("hierarchy"));
        Assert.Null(layout.OpenIn(DockSlot.LeftTop));
        Assert.DoesNotContain(DockSlot.LeftTop, layout.Arrange(Window, 1f).Slots.Keys);

        // Opening another tool in that slot doesn't close the window.
        layout.Register("game", DockSlot.LeftTop, false);
        layout.Open("game");
        Assert.True(layout.IsOpen("hierarchy"));
        Assert.Equal("game", layout.OpenIn(DockSlot.LeftTop));

        // Docked again it takes the slot back, and its window is remembered for next time.
        layout.Dock("hierarchy");
        Assert.False(layout.IsFloating("hierarchy"));
        Assert.Equal("hierarchy", layout.OpenIn(DockSlot.LeftTop));
        Assert.False(layout.IsOpen("game"));
        layout.Float("hierarchy", 999, 999);
        var t = layout.Tools["hierarchy"];
        Assert.Equal((300, 500, 100, 200), (t.WindowWidth, t.WindowHeight, t.WindowX, t.WindowY));

        // Moving it to a slot takes it out of its window.
        layout.Move("hierarchy", DockSlot.RightBottom);
        Assert.Equal("hierarchy", layout.OpenIn(DockSlot.RightBottom));
    }

    [Fact]
    public void WindowsAreNeverTooSmallAndHideWithEverythingElse()
    {
        var layout = Standard();
        layout.Float("console", 20, 10);
        Assert.Equal((ToolLayout.MinWindowWidth, ToolLayout.MinWindowHeight), (layout.Tools["console"].WindowWidth, layout.Tools["console"].WindowHeight));

        layout.ToggleAll();
        Assert.False(layout.IsOpen("console"));
        layout.ToggleAll();
        Assert.True(layout.IsOpen("console") && layout.IsFloating("console"));
    }

    [Theory]
    [InlineData(0.1f, 0.2f, DockSlot.LeftTop)]
    [InlineData(0.1f, 0.8f, DockSlot.LeftBottom)]
    [InlineData(0.9f, 0.2f, DockSlot.RightTop)]
    [InlineData(0.9f, 0.8f, DockSlot.RightBottom)]
    [InlineData(0.4f, 0.9f, DockSlot.BottomLeft)]
    [InlineData(0.6f, 0.9f, DockSlot.BottomRight)]
    [InlineData(0.5f, 0.4f, null)] // over the game: a window of its own
    [InlineData(0.5f, -0.02f, null)] // the top bar
    [InlineData(-0.1f, 0.3f, DockSlot.LeftTop)] // the stripe of icons
    public void DroppingAToolPicksThePlaceUnderTheMouse(float x, float y, DockSlot? expected)
    {
        var mouse = Window.Min + Window.Size * new Vector2(x, y);
        Assert.Equal(expected, ToolLayout.DropTarget(mouse, Window));
    }

    [Fact]
    public void ToolWindowsAreSavedWithTheSettings()
    {
        var settings = new EditorSettings { Layout = Standard() };
        settings.Layout.Float("inspector", 320, 480, (40, 60));
        var json = JsonSerializer.Serialize(settings);
        var back = JsonSerializer.Deserialize<EditorSettings>(json)!.Layout.Tools["inspector"];
        Assert.True(back.Floating && back.Open);
        Assert.Equal((320, 480, 40, 60), (back.WindowWidth, back.WindowHeight, back.WindowX, back.WindowY));

        // Docked tools write nothing about windows.
        Assert.DoesNotContain("\"WindowX\":null", json);
        Assert.Equal(1, json.Split("\"Floating\"").Length - 1);
    }

    [Fact]
    public void TryingAMoveLeavesTheLayoutAsItWas()
    {
        var layout = Standard();
        var trial = layout.Clone();
        trial.Move("hierarchy", DockSlot.BottomRight);
        trial.Float("console", 300, 300);
        Assert.Equal(DockSlot.LeftTop, layout.Tools["hierarchy"].Slot);
        Assert.False(layout.IsFloating("console"));
        Assert.Equal("console", layout.OpenIn(DockSlot.BottomRight));
    }
}
