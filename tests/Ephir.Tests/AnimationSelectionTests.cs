using Ephir.Editor.Panels;
using Ephir.Editor.SceneEditing;
using Ephir.Scenes;
using Ephir.Scenes.Components;

namespace Ephir.Tests;

public class AnimationSelectionTests
{
    static SpriteAnimator Character(Scene scene, string name, Entity? parent = null)
    {
        var root = scene.CreateEntity(name, parent);
        scene.CreateEntity("Shadow", root);
        return scene.CreateEntity("Sprite", root).AddComponent<SpriteAnimator>();
    }

    [Fact]
    public void A_character_stands_for_the_animator_of_its_sprite()
    {
        var scene = new Scene();
        var hero = Character(scene, "Hero");
        var root = hero.Entity.Parent!;
        Assert.Same(hero, SceneEditor.AnimatorOf(hero.Entity));
        Assert.Same(hero, SceneEditor.AnimatorOf(root));
        Assert.Same(hero, SceneEditor.AnimatorOf(root.Children[0])); // its shadow

        var crowd = scene.CreateEntity("Crowd");
        var a = Character(scene, "A", crowd);
        Character(scene, "B", crowd);
        Assert.Null(SceneEditor.AnimatorOf(crowd)); // which one?
        Assert.Same(a, SceneEditor.AnimatorOf(a.Entity.Parent));
        Assert.Null(SceneEditor.AnimatorOf(scene.CreateEntity("Tree")));
        Assert.Null(SceneEditor.AnimatorOf(null));
    }

    [Fact]
    public void The_panel_follows_the_selection_but_not_over_a_file_opened_by_hand()
    {
        var folder = Path.Combine(AppContext.BaseDirectory, "../../../../../samples/Ephir.Sandbox/Assets/Animations");
        string hero = Path.Combine(folder, "hero.anim"), slime = Path.Combine(folder, "slime.anim");
        (object?, string?) selected = ("tree", null);
        var panel = new AnimationPanel(_ => null, () => []) { Selection = () => selected };
        panel.Follow();
        Assert.Null(panel.Shown);
        selected = ("hero", hero);
        panel.Follow();
        Assert.Equal(hero, panel.Shown);
        selected = ("tree", null);
        panel.Follow();
        Assert.Equal(hero, panel.Shown);
        panel.Open(slime);
        panel.Follow();
        Assert.Equal(slime, panel.Shown);
        selected = ("hero", hero);
        panel.Follow();
        Assert.Equal(hero, panel.Shown);
    }
}
