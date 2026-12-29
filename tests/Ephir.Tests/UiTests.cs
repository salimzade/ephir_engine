using System.Numerics;
using Ephir.Scenes;
using Ephir.Scenes.Ui;
using Xunit;

namespace Ephir.Tests;

public class UiTests
{
    static readonly Vector2 Screen = new(1280, 720);

    static (Scene Scene, UiCanvas Canvas) MakeCanvas()
    {
        var scene = new Scene("UI") { IsPlaying = true };
        var canvas = scene.CreateEntity("Canvas").AddComponent<UiCanvas>();
        return (scene, canvas);
    }

    static T Add<T>(Scene scene, Entity parent, string name, UiAnchor anchor, Vector2 size, Vector2 offset = default)
        where T : Component, new()
    {
        var e = scene.CreateEntity(name, parent);
        var part = e.AddComponent<T>();
        var t = e.GetComponent<UiTransform>() ?? e.AddComponent<UiTransform>();
        t.Anchor = anchor;
        t.Size = size;
        t.Offset = offset;
        return part;
    }

    static void Frame(UiCanvas canvas, UiInput input)
    {
        canvas.Layout(Screen);
        input.DeltaTime = 1 / 60f;
        canvas.HandleInput(input);
    }

    static void Click(UiCanvas canvas, Vector2 at)
    {
        Frame(canvas, new UiInput { Pointer = at, PointerPressed = true, PointerDown = true });
        Frame(canvas, new UiInput { Pointer = at, PointerReleased = true });
    }

    [Theory]
    [InlineData(UiAnchor.TopLeft, 10, 20, 100, 50)]
    [InlineData(UiAnchor.Center, 590, 335, 100, 50)]
    [InlineData(UiAnchor.BottomRight, 1180, 670, 100, 50)]
    [InlineData(UiAnchor.StretchTop, 5, 0, 1265, 50)]
    [InlineData(UiAnchor.Fill, 5, 10, 1265, 690)]
    public void Anchors_place_elements_in_the_parent(UiAnchor anchor, float x, float y, float w, float h)
    {
        var t = new UiTransform { Anchor = anchor, Size = new Vector2(100, 50), Margin = new Vector4(5, 10, 10, 20) };
        if (anchor == UiAnchor.TopLeft) t.Offset = new Vector2(10, 20);
        var r = t.Place(new UiRect(0, 0, 1280, 720), t.Size);
        Assert.Equal(new UiRect(x, y, w, h), r);
    }

    [Fact]
    public void Canvas_scales_to_match_height()
    {
        var (_, canvas) = MakeCanvas();
        canvas.Layout(new Vector2(2560, 1440));
        Assert.Equal(2f, canvas.Scale);
        Assert.Equal(new UiRect(0, 0, 1280, 720), canvas.Bounds);
        canvas.Layout(new Vector2(1000, 360)); // wide window: more canvas units across
        Assert.Equal(0.5f, canvas.Scale);
        Assert.Equal(2000, canvas.Bounds.Width);
    }

    [Fact]
    public void Children_are_placed_inside_their_parent()
    {
        var (scene, canvas) = MakeCanvas();
        var panel = Add<UiPanel>(scene, canvas.Entity, "Panel", UiAnchor.TopLeft, new Vector2(400, 300), new Vector2(100, 50));
        var inner = Add<UiPanel>(scene, panel.Entity, "Inner", UiAnchor.BottomRight, new Vector2(40, 30));
        canvas.Layout(Screen);
        Assert.Equal(new UiRect(460, 320, 40, 30), inner.Rect);
    }

    [Fact]
    public void Column_layout_stacks_children_and_fits_its_height()
    {
        var (scene, canvas) = MakeCanvas();
        var col = scene.CreateEntity("Column", canvas.Entity);
        var t = col.AddComponent<UiTransform>();
        t.Anchor = UiAnchor.TopLeft;
        t.Size = new Vector2(200, 0);
        var layout = col.AddComponent<UiLayout>();
        layout.Spacing = 10;
        layout.Padding = new Vector4(4);
        layout.FitContent = true;
        var a = Add<UiButton>(scene, col, "A", UiAnchor.Center, new Vector2(100, 40));
        var b = Add<UiButton>(scene, col, "B", UiAnchor.Center, new Vector2(100, 60));
        canvas.Layout(Screen);

        Assert.Equal(new UiRect(4, 4, 192, 40), a.Rect); // expanded across the column
        Assert.Equal(new UiRect(4, 54, 192, 60), b.Rect);
        Assert.Equal(4 + 40 + 10 + 60 + 4, t.Rect.Height);
    }

    [Fact]
    public void Row_and_grid_layouts_place_children_side_by_side()
    {
        var (scene, canvas) = MakeCanvas();
        var row = scene.CreateEntity("Row", canvas.Entity);
        var t = row.AddComponent<UiTransform>();
        t.Anchor = UiAnchor.TopLeft;
        t.Size = new Vector2(500, 50);
        var layout = row.AddComponent<UiLayout>();
        layout.Direction = UiLayoutDirection.Row;
        layout.Spacing = 5;
        var items = Enumerable.Range(0, 4).Select(i => Add<UiPanel>(scene, row, $"I{i}", UiAnchor.Center, new Vector2(30, 20))).ToList();
        canvas.Layout(Screen);
        Assert.Equal(new[] { 0f, 35f, 70f, 105f }, items.Select(i => i.Rect.X));

        layout.Direction = UiLayoutDirection.Grid;
        layout.GridColumns = 2;
        layout.Align = UiAlign.Start;
        canvas.Layout(Screen);
        Assert.Equal(new UiRect(35, 25, 30, 20), items[3].Rect);
    }

    [Fact]
    public void Clicking_a_button_raises_clicked_only_when_released_over_it()
    {
        var (scene, canvas) = MakeCanvas();
        var button = Add<UiButton>(scene, canvas.Entity, "Play", UiAnchor.Center, new Vector2(200, 60));
        int clicks = 0;
        button.Clicked += () => clicks++;

        Click(canvas, new Vector2(640, 360));
        Assert.Equal(1, clicks);

        // Press on the button, release outside: no click.
        Frame(canvas, new UiInput { Pointer = new Vector2(640, 360), PointerPressed = true, PointerDown = true });
        Frame(canvas, new UiInput { Pointer = new Vector2(10, 10), PointerReleased = true });
        Assert.Equal(1, clicks);

        button.Interactable = false;
        Click(canvas, new Vector2(640, 360));
        Assert.Equal(1, clicks);
    }

    [Fact]
    public void Keyboard_navigation_moves_focus_and_submits()
    {
        var (scene, canvas) = MakeCanvas();
        var top = Add<UiButton>(scene, canvas.Entity, "Top", UiAnchor.Center, new Vector2(200, 50), new Vector2(0, -60));
        var middle = Add<UiButton>(scene, canvas.Entity, "Middle", UiAnchor.Center, new Vector2(200, 50));
        var bottom = Add<UiButton>(scene, canvas.Entity, "Bottom", UiAnchor.Center, new Vector2(200, 50), new Vector2(0, 60));
        string? clicked = null;
        foreach (var b in new[] { top, middle, bottom }) b.Clicked += () => clicked = b.Entity.Name;

        Frame(canvas, default);
        Assert.Same(top, canvas.Focused); // auto focus: the first selectable

        Frame(canvas, new UiInput { Navigate = new Vector2(0, 1) });
        Frame(canvas, new UiInput { Navigate = new Vector2(0, 1) });
        Assert.Same(bottom, canvas.Focused);
        Assert.True(bottom.IsFocused && !top.IsFocused);

        Frame(canvas, new UiInput { Navigate = new Vector2(0, 1) }); // nothing below: stays
        Assert.Same(bottom, canvas.Focused);

        Frame(canvas, new UiInput { Navigate = new Vector2(0, -1), Submit = true });
        Assert.Equal("Middle", clicked);
    }

    [Fact]
    public void Navigation_skips_disabled_buttons_and_hidden_ones_lose_focus()
    {
        var (scene, canvas) = MakeCanvas();
        var a = Add<UiButton>(scene, canvas.Entity, "A", UiAnchor.Center, new Vector2(100, 40), new Vector2(0, -50));
        var b = Add<UiButton>(scene, canvas.Entity, "B", UiAnchor.Center, new Vector2(100, 40));
        var c = Add<UiButton>(scene, canvas.Entity, "C", UiAnchor.Center, new Vector2(100, 40), new Vector2(0, 50));
        b.Interactable = false;
        Frame(canvas, default);
        Frame(canvas, new UiInput { Navigate = new Vector2(0, 1) });
        Assert.Same(c, canvas.Focused);

        c.Entity.Active = false;
        Frame(canvas, default);
        Assert.Same(a, canvas.Focused);
        Assert.False(c.IsFocused);
    }

    [Fact]
    public void Slider_follows_the_pointer_and_arrow_keys()
    {
        var (scene, canvas) = MakeCanvas();
        var slider = Add<UiSlider>(scene, canvas.Entity, "Volume", UiAnchor.TopLeft, new Vector2(220, 30));
        slider.HandleSize = 20;
        slider.Min = 0;
        slider.Max = 10;
        slider.Value = 0;
        slider.WholeNumbers = true;
        float? changed = null;
        slider.ValueChanged += v => changed = v;

        Frame(canvas, new UiInput { Pointer = new Vector2(110, 15), PointerPressed = true, PointerDown = true });
        Assert.Equal(5, slider.Value);
        Frame(canvas, new UiInput { Pointer = new Vector2(500, 15), PointerDown = true }); // dragged past the end
        Assert.Equal(10, slider.Value);
        Assert.Equal(10, changed);
        Frame(canvas, new UiInput { Pointer = new Vector2(500, 15), PointerReleased = true });

        Frame(canvas, new UiInput { Navigate = new Vector2(-1, 0) });
        Assert.Equal(9, slider.Value);
        Assert.Same(slider, canvas.Focused); // left/right adjust instead of moving focus
    }

    [Fact]
    public void Input_field_takes_typed_text_while_focused()
    {
        var (scene, canvas) = MakeCanvas();
        var field = Add<UiInputField>(scene, canvas.Entity, "Name", UiAnchor.Center, new Vector2(300, 40));
        field.MaxLength = 6;
        string? submitted = null;
        field.Submitted += t => submitted = t;
        canvas.AutoFocus = false;

        Frame(canvas, new UiInput { Text = "ignored" });
        Assert.Equal("", field.Text);

        Click(canvas, new Vector2(640, 360));
        Assert.Same(field, canvas.Focused);
        Frame(canvas, new UiInput { Text = "Ephir " });
        Frame(canvas, new UiInput { Text = "rocks" }); // max length 6
        Assert.Equal("Ephir ", field.Text);
        Frame(canvas, new UiInput { Backspace = true });
        Frame(canvas, new UiInput { Submit = true });
        Assert.Equal("Ephir", submitted);

        Click(canvas, new Vector2(10, 10)); // clicking elsewhere stops typing
        Assert.Null(canvas.Focused);
    }

    [Fact]
    public void Scroll_view_scrolls_with_the_wheel_and_reveals_focus()
    {
        var (scene, canvas) = MakeCanvas();
        var view = Add<UiScrollView>(scene, canvas.Entity, "List", UiAnchor.TopLeft, new Vector2(300, 200));
        var content = scene.CreateEntity("Content", view.Entity);
        var ct = content.AddComponent<UiTransform>();
        ct.Anchor = UiAnchor.StretchTop;
        var layout = content.AddComponent<UiLayout>();
        layout.Spacing = 0;
        layout.FitContent = true;
        var items = Enumerable.Range(0, 10).Select(i => Add<UiButton>(scene, content, $"Item {i}", UiAnchor.Center, new Vector2(300, 50))).ToList();

        Frame(canvas, default);
        Assert.Equal(500, view.ContentHeight);
        Assert.Equal(300, view.MaxScroll);

        Frame(canvas, new UiInput { Pointer = new Vector2(100, 100), Scroll = -2 });
        canvas.Layout(Screen);
        Assert.Equal(2 * view.WheelStep, view.Scroll);
        Assert.Equal(-2 * view.WheelStep, items[0].Rect.Y);

        Frame(canvas, new UiInput { Pointer = new Vector2(100, 100), Scroll = -100 });
        Assert.Equal(300, view.Scroll); // clamped

        canvas.Focus(items[1]); // item 1 is above the view: scroll up to it
        Assert.Equal(50, view.Scroll);
        canvas.Focus(items[9]); // reveal again before the next layout: works from the content position
        Assert.Equal(300, view.Scroll);
        canvas.Focus(items[0]);
        Assert.Equal(0, view.Scroll);

        // Items scrolled out of the view can't be clicked through its edge.
        canvas.Layout(Screen);
        int clicks = 0;
        items[5].Clicked += () => clicks++;
        Click(canvas, new Vector2(100, 275)); // item 5 is at 250..300, below the 200-unit view
        Assert.Equal(0, clicks);
    }

    [Fact]
    public void Pointer_over_panels_blocks_the_game_but_text_does_not()
    {
        var (scene, canvas) = MakeCanvas();
        Add<UiPanel>(scene, canvas.Entity, "Panel", UiAnchor.TopLeft, new Vector2(200, 100));
        Add<UiText>(scene, canvas.Entity, "Label", UiAnchor.BottomRight, new Vector2(200, 100));
        Frame(canvas, new UiInput { Pointer = new Vector2(50, 50) });
        Assert.True(canvas.PointerOverUi);
        Assert.True(UiCanvas.IsPointerOverUi(scene));
        Frame(canvas, new UiInput { Pointer = new Vector2(1200, 700) });
        Assert.False(canvas.PointerOverUi);

        canvas.Entity.Active = false;
        Frame(canvas, new UiInput { Pointer = new Vector2(50, 50) });
        Assert.False(UiCanvas.IsPointerOverUi(scene));
    }

    [Fact]
    public void Cancel_raises_cancelled()
    {
        var (_, canvas) = MakeCanvas();
        int cancelled = 0;
        canvas.Cancelled += () => cancelled++;
        Frame(canvas, new UiInput { Cancel = true });
        Assert.Equal(1, cancelled);
    }

    [Fact]
    public void Button_tints_its_panel_for_focus()
    {
        var (scene, canvas) = MakeCanvas();
        var button = Add<UiButton>(scene, canvas.Entity, "B", UiAnchor.Center, new Vector2(100, 40));
        var panel = button.Entity.AddComponent<UiPanel>();
        button.FadeTime = 0;
        Frame(canvas, default);
        Assert.Equal(button.HighlightColor, panel.StateTint);
        canvas.Focus(null);
        canvas.AutoFocus = false;
        Frame(canvas, default);
        Assert.Equal(button.NormalColor, panel.StateTint);
    }
}
