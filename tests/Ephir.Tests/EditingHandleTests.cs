using System.Numerics;
using Ephir.Editor.SceneEditing;
using Ephir.Physics;
using Ephir.Scenes;
using Ephir.Scenes.Navigation;
using Ephir.Scenes.Ui;

namespace Ephir.Tests;

public class EditingHandleTests
{
    static void Near(Vector3 a, Vector3 b) => Assert.True(Vector3.Distance(a, b) < 1e-3f, $"{a} vs {b}");

    [Fact]
    public void Dragging_a_link_end_puts_it_at_the_world_point_whatever_the_entity_turn_and_scale()
    {
        var scene = new Scene();
        var e = scene.CreateEntity("Ladder");
        e.Transform.Position = new Vector3(3, 1, 2);
        e.Transform.LocalEulerAngles = new Vector3(0, 90, 0);
        e.Transform.LocalScale = new Vector3(2, 1, 0.5f);
        var link = e.AddComponent<NavLink>();
        SceneEditor.MoveLinkEnd(link, isTo: false, new Vector3(4, 0, 5));
        SceneEditor.MoveLinkEnd(link, isTo: true, new Vector3(-1, 3, 2));
        Near(new Vector3(4, 0, 5), link.WorldFrom);
        Near(new Vector3(-1, 3, 2), link.WorldTo);
        Near(new Vector3(3, 1, 2), e.Transform.Position); // the entity stays

        // With a To Entity, that entity is moved instead.
        var target = scene.CreateEntity("Top");
        link.ToEntity = target;
        var to = link.To;
        SceneEditor.MoveLinkEnd(link, isTo: true, new Vector3(7, 2, 7));
        Near(new Vector3(7, 2, 7), target.Transform.Position);
        Near(new Vector3(7, 2, 7), link.WorldTo);
        Assert.Equal(to, link.To);
    }

    [Theory]
    [InlineData(typeof(BoxCollider))]
    [InlineData(typeof(BoxCollider2D))]
    [InlineData(typeof(CapsuleCollider))]
    [InlineData(typeof(CapsuleCollider2D))]
    public void Dragging_a_side_moves_only_that_side(Type type)
    {
        var e = new Scene().CreateEntity();
        e.Transform.Position = new Vector3(3, 1, 2);
        e.Transform.LocalEulerAngles = new Vector3(0, 0, 30);
        e.Transform.LocalScale = new Vector3(2, -3, 1); // flipped entities too
        var c = e.AddComponent(type);
        ColliderHandle Side(int sign) => ColliderEditing.Handles(e).Single(h => h.Axis == 1 && h.Sign == sign);
        foreach (int sign in new[] { 1, -1 })
        {
            var (side, opposite) = (Side(sign), Side(-sign));
            ColliderEditing.Drag(side, ColliderEditing.Read(c), 1.5f, symmetric: false);
            Near(side.Position + side.Direction * 1.5f, Side(sign).Position);
            Near(opposite.Position, Side(-sign).Position);
        }
        var before = Side(1);
        var other = Side(-1);
        ColliderEditing.Drag(before, ColliderEditing.Read(c), 0.5f, symmetric: true);
        Near(before.Position + before.Direction * 0.5f, Side(1).Position);
        Near(other.Position + other.Direction * 0.5f, Side(-1).Position);
    }

    [Fact]
    public void Radii_follow_the_mouse_and_never_vanish()
    {
        var e = new Scene().CreateEntity();
        e.Transform.LocalScale = new Vector3(2);
        var ball = e.AddComponent<SphereCollider>();
        var handle = ColliderEditing.Handles(e)[0];
        ColliderEditing.Drag(handle, ColliderEditing.Read(ball), 1, false);
        Assert.Equal(1f, ball.Radius, 4); // 0.5 + 1 world unit at scale 2
        ColliderEditing.Drag(handle, ColliderEditing.Read(ball), -50, false);
        Assert.True(ball.Radius > 0);
    }

    public static TheoryData<UiAnchor> Anchors => [.. Enum.GetValues<UiAnchor>()];

    [Theory]
    [MemberData(nameof(Anchors))]
    public void Ui_rectangles_can_be_set_under_any_anchor(UiAnchor anchor)
    {
        var scene = new Scene();
        var canvas = scene.CreateEntity("Canvas").AddComponent<UiCanvas>();
        var panel = scene.CreateEntity("Panel", canvas.Entity).AddComponent<UiTransform>();
        (panel.Size, panel.Offset) = (new Vector2(600, 400), new Vector2(30, -20));
        var child = scene.CreateEntity("Child", panel.Entity).AddComponent<UiTransform>();
        (child.Offset, child.Margin) = (new Vector2(7, 9), new Vector4(5));
        canvas.Layout(new Vector2(1280, 720));

        var wanted = new UiRect(400, 200, 123, 45);
        child.SetRect(wanted, anchor);
        canvas.Layout(new Vector2(1280, 720));
        Assert.Equal(anchor, child.Anchor);
        Assert.True(Vector2.Distance(wanted.Min, child.Rect.Min) < 1e-2f && Vector2.Distance(wanted.Max, child.Rect.Max) < 1e-2f, $"{child.Rect}");
        Assert.Equal(anchor, AnchorAt(SceneEditor.AnchorCell(anchor)));
    }

    static UiAnchor AnchorAt((int Row, int Column) cell) => Enum.GetValues<UiAnchor>().Single(a => SceneEditor.AnchorCell(a) == cell);

    [Fact]
    public void Picking_finds_the_topmost_visible_element()
    {
        var scene = new Scene();
        var canvas = scene.CreateEntity("Canvas").AddComponent<UiCanvas>();
        var back = scene.CreateEntity("Back", canvas.Entity).AddComponent<UiPanel>();
        back.UiTransform.Size = new Vector2(500, 500);
        var front = scene.CreateEntity("Front", back.Entity).AddComponent<UiPanel>();
        front.UiTransform.Size = new Vector2(100, 100);
        var group = scene.CreateEntity("Group", canvas.Entity).AddComponent<UiTransform>(); // draws nothing
        group.Anchor = UiAnchor.Fill;
        canvas.Layout(new Vector2(1280, 720));
        Assert.Same(front.UiTransform, canvas.ElementAt(new Vector2(640, 360)));
        Assert.Same(back.UiTransform, canvas.ElementAt(new Vector2(500, 360)));
        Assert.Null(canvas.ElementAt(new Vector2(20, 20)));
    }

    [Fact]
    public void Alignment_picks_the_nearest_line_in_reach()
    {
        Assert.Equal(-2, SceneEditor.Align([102, 152, 202], [100, 160, 500], 5, out var guide));
        Assert.Equal(100, guide);
        Assert.Equal(0, SceneEditor.Align([120], [100], 5, out guide));
        Assert.Null(guide);
    }
}
