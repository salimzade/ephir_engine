using System.Numerics;
using Ephir.Platform;
using Ephir.Render2D;
using Ephir.Scenes;
using Ephir.Scenes.Components;

namespace Ephir.Sandbox;

/// <summary>
/// Isometric playground built from scene components (see Town.cs): tile ground, block stacks, trees, a hero
/// and a follow camera. The scene lives in Assets/Scenes/Town.scene; edit it in the editor or by hand.
/// Play mode: WASD move · Q/E rotate · scroll zoom · Tab camera style · LMB raise block · RMB lower block.
/// </summary>
public sealed class SandboxGame : SceneGame
{
    const int GridSize = 20;

    public override string StartScene => "Scenes/Town.scene";

    protected override WindowSettings ConfigureWindow() => new() { Title = "Ephir Sandbox", Width = 1600, Height = 900 };

    protected override void OnInit()
    {
        Procedural.EnsureSprites();
        Log.Info("Play mode: WASD or left stick move · Q/E rotate · scroll zoom · Tab camera style · LMB raise · RMB lower (actions in Assets/Input.json)");
    }

    protected override void Update(GameTime time)
    {
        if (Overlay is null && Input.Action("Quit").Pressed) Exit();
        base.Update(time);
    }

    /// <summary>The town as it was in phase 2, built once and saved to Town.scene.</summary>
    protected override void BuildDefaultScene(Scene scene)
    {
        var ground = scene.CreateEntity("Ground").AddComponent<TileGround>();
        ground.Width = ground.Depth = GridSize;

        // Hero: a controller with a bobbing sprite and a soft shadow as children.
        var hero = scene.CreateEntity("Hero");
        hero.Transform.Position = new Vector3(GridSize / 2f + 0.5f, 0, GridSize / 2f + 2.5f);
        var body = scene.CreateEntity("Sprite", hero);
        var heroSprite = body.AddComponent<SpriteRenderer>();
        heroSprite.Texture = "Sprites/hero.png";
        heroSprite.Facing = SpriteFacing.Billboard;
        heroSprite.Size = new Vector2(0.75f, 1.125f);
        AddShadow(scene, hero, new Vector2(0.7f, 0.35f));
        hero.AddComponent<HeroController>().Body = body;

        // Buildings: block stacks under a builder that adds and removes blocks in play mode.
        var buildings = scene.CreateEntity("Buildings");
        var builder = buildings.AddComponent<BlockBuilder>();
        builder.KeepClear = hero;
        (int x, int z, int w, int d, int h)[] houses =
        [
            (3, 3, 3, 2, 2), (13, 3, 2, 3, 3), (3, 13, 2, 2, 1), (14, 14, 3, 3, 2), (7, 15, 1, 1, 4), (15, 9, 1, 1, 1),
        ];
        var occupied = new HashSet<(int, int)>();
        foreach (var (bx, bz, w, d, h) in houses)
            for (int x = bx; x < bx + w; x++)
            for (int z = bz; z < bz + d; z++)
            {
                var block = scene.CreateEntity($"Block {x},{z}", buildings);
                block.Transform.Position = new Vector3(x, 0, z);
                block.AddComponent<BlockStack>().Height = h;
                occupied.Add((x, z));
            }

        // Trees on free grass tiles: copies of one prefab, so changing Prefabs/Tree.prefab changes them all.
        var trees = scene.CreateEntity("Trees");
        var treePrefab = EnsureTreePrefab(scene);
        var rng = new Random(42);
        for (int i = 0; i < 26; i++)
        {
            int x = rng.Next(GridSize), z = rng.Next(GridSize);
            if (ground.IsPath(x, z) || occupied.Contains((x, z)) || Math.Abs(x - 10) + Math.Abs(z - 12) <= 2) continue;
            occupied.Add((x, z));
            scene.Instantiate(treePrefab, new Vector3(x + 0.5f, 0, z + 0.5f), trees);
        }

        var camera = scene.CreateEntity("Main Camera");
        camera.Transform.Position = hero.Transform.Position;
        camera.AddComponent<SceneCamera>();
        camera.AddComponent<CameraController>().Follow = hero;
    }

    static Prefab EnsureTreePrefab(Scene scene)
    {
        var prefab = new Prefab("Prefabs/Tree.prefab");
        if (File.Exists(Assets.Path(prefab.Path))) return prefab;
        var tree = scene.CreateEntity("Tree");
        var sprite = tree.AddComponent<SpriteRenderer>();
        sprite.Texture = "Sprites/tree.png";
        sprite.Size = new Vector2(1.2f, 1.8f);
        tree.AddComponent<Obstacle>();
        AddShadow(scene, tree, new Vector2(1.1f, 0.55f));
        Prefabs.Save(tree, prefab.Path);
        scene.Destroy(tree);
        return prefab;
    }

    static void AddShadow(Scene scene, Entity owner, Vector2 size)
    {
        var shadow = scene.CreateEntity("Shadow", owner);
        shadow.Transform.LocalPosition = new Vector3(0, 0.01f, 0);
        var sprite = shadow.AddComponent<SpriteRenderer>();
        sprite.Texture = "Sprites/shadow.png";
        sprite.Facing = SpriteFacing.Ground;
        sprite.Size = size;
        sprite.Pivot = new Vector2(0.5f, 0.5f);
        sprite.Transparent = true;
    }
}
