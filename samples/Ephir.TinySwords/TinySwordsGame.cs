using System.Numerics;
using Ephir.Graphics;
using Ephir.Physics;
using Ephir.Render2D;
using Ephir.Scenes;
using Ephir.Scenes.Audio;
using Ephir.Scenes.Components;
using Ephir.Scenes.Ui;

namespace Ephir.TinySwords;

/// <summary>
/// A 2D castle defense with Pixel Frog's "Tiny Swords" art. The scene is Assets/Scenes/Island.scene and the goblins,
/// gold and effects are prefabs: edit them in the editor. The code here only made their first versions, and makes them
/// again if the files are deleted. The gameplay is in Assets/Scripts.
/// </summary>
public sealed class TinySwordsGame : SceneGame
{
    // . water   g grass   s sand   H high ground   S stairs   b bridge
    static readonly string[] Island =
    [
        "........................................",
        "........................................",
        ".............gggggggggggggg.............",
        "...........gggggggggggggggggg...........",
        "..........gggHHHHHHHHHHHHHHggg..........",
        ".........ggggHHHHHHHHHHHHHHgggg.........",
        ".........ggggHHHHHHHHHHHHHHgggg.........",
        "..gggg...ggggHHHHHHHHHHHHHHgggg...gggg..",
        ".gggggg..ggggHHHHHHHHHHHHHHgggg..gggggg.",
        ".gssssg..gggggggggSSSSggggggggg..gssssg.",
        ".gssssg..gggggggggssssggggggggg..gssssg.",
        ".gsssssbbssssssssssssssssssssssbbsssssg.",
        ".gssssg..ssssssssssssssssssssss..gssssg.",
        ".gssssg..gggggggggssssggggggggg..gssssg.",
        ".gggggg..gggggggggssssggggggggg..gggggg.",
        "..gggg...gggggggggggggggggggggg...gggg..",
        ".........gggg...ggggggggggggggg.........",
        ".........ggg.....gggggggggggggg.........",
        ".........gggg...ggggggggggggggg.........",
        "..........gggggggggggggggggggg..........",
        "...........gggggggggggggggggg...........",
        ".............gggggggggggggg.............",
        "........................................",
        "........................................",
    ];

    protected override void BuildDefaultScene(Scene scene)
    {
        MakePrefabs(scene);

        var map = scene.CreateEntity("Island");
        map.AddComponent<TileMap>().Rows = [.. Island];
        map.AddComponent<Paths>();

        var hero = Actor(scene, "Hero", "warrior", 0.36f, layer: GameLayers.Hero);
        hero.Transform.Position = Flat.At(new(20, 11.6f));
        var heroHealth = hero.AddComponent<Health>();
        (heroHealth.Max, heroHealth.Side, heroHealth.BarHeight) = (100, Side.Knights, 0);
        hero.AddComponent<Hero>();

        var castle = Picture(scene, "Castle", "castle", new(20, 16.6f), new(5, 4), 0.08f);
        var walls = castle.AddComponent<BoxCollider2D>();
        (walls.Size, walls.Offset) = (new(4.3f, 1.3f), new(0, 0.65f));
        var castleHealth = castle.AddComponent<Health>();
        (castleHealth.Max, castleHealth.Side, castleHealth.BarHeight, castleHealth.Middle) = (500, Side.Knights, 0, new(0, 1));
        var keep = castle.AddComponent<Castle>();
        foreach (var at in new Vector2[] { new(-1.6f, 1.5f), new(1.7f, 1.3f), new(0.2f, 2.1f), new(-0.7f, 0.7f) })
        {
            var fire = Loop(scene, "Fire", "fire", castle.Transform.Position.Xy() + at, new(1.6f), 0.18f, 7, 1, 7, 12, castle);
            fire.GetComponent<SortByY>()!.Bias = 0.6f;
            keep.Fires.Add(fire);
        }

        var sites = scene.CreateEntity("Tower Sites");
        foreach (var at in new Vector2[] { new(15.5f, 10.2f), new(24.5f, 10.2f), new(11.4f, 9.3f), new(28.6f, 9.3f) }) TowerSite(scene, sites, at);

        AddCamps(scene, out var camps);
        var director = scene.CreateEntity("Wave Director").AddComponent<WaveDirector>();
        director.Waves = ["TTTT", "TTTTTTT", "TTDTTDTT", "TTBTTBTTDD", "DTTDTTBBTTDTT", "TTTTBBDDTTTTBBDDTTTT"];
        director.Camps = camps;

        Decorate(scene);

        var camera = scene.CreateEntity("Main Camera");
        camera.Transform.Position = new(20, 12, 0);
        var view = camera.AddComponent<SceneCamera>();
        (view.Yaw, view.Pitch, view.OrthoSize, view.Background) = (0, 0, 11.25f, Color.FromSrgb(71, 171, 169));
        view.ShakeAngle = 0.4f;
        camera.AddComponent<FollowCamera>().Follow = hero;

        var music = scene.CreateEntity("Music").AddComponent<AudioSource>();
        (music.Clip, music.Volume, music.Loop, music.Spatial, music.Bus, music.Stream) = ("Sounds/music_town.ogg", 0.4f, true, false, "Music", true);

        new Interface(scene).Build();
    }

    // ---------------------------------------------------------------- scenery

    static void AddCamps(Scene scene, out List<Entity?> camps)
    {
        camps = [];
        foreach (var (side, x) in new[] { ("West", 3f), ("East", 37f) })
        {
            int dir = x < 20 ? 1 : -1;
            var camp = scene.CreateEntity($"{side} Camp");
            Solid(Picture(scene, "Goblin House", "goblin_house", new(x, 14.6f), new(2, 3), 0.14f, camp), new(1.5f, 0.8f));
            Solid(Loop(scene, "Goblin Tower", "goblin_tower", new(x + 1.3f * dir, 9.7f), new(4, 3), 0.14f, 4, 1, 4, 6, camp), new(1.5f, 0.6f));
            Picture(scene, "Skull Sign", "deco_16", new(x + 3.1f * dir, 13.35f), new(1, 2), 0.17f, camp);
            Picture(scene, "Bone", "deco_14", new(x - 0.9f * dir, 11.2f), Vector2.One, 0.4f, camp);
            Picture(scene, "Pumpkin", "deco_13", new(x - 1.2f * dir, 10.1f), Vector2.One, 0.25f, camp);
            var gate = scene.CreateEntity("Spawn", camp);
            gate.Transform.Position = Flat.At(new(x, 12.4f));
            camps.Add(gate);
        }
    }

    static void Decorate(Scene scene)
    {
        var scenery = scene.CreateEntity("Scenery");
        Vector2[] trees =
        [
            new(10.8f, 18.4f), new(12, 19.4f), new(12.1f, 16.7f), new(10.3f, 16), new(27.9f, 19.3f), new(29.2f, 18), new(28, 16.6f), new(29.6f, 15.4f),
            new(9.8f, 4.4f), new(11.4f, 3.7f), new(13.2f, 3), new(26.4f, 3), new(28, 3.6f), new(29.5f, 5), new(28.4f, 5.6f), new(14.5f, 21), new(25.6f, 21),
            new(10.2f, 14.1f), new(29.9f, 13.6f),
        ];
        foreach (var at in trees) Solid(Loop(scene, "Tree", "tree", at, new(3), 0.12f, 4, 3, 4, 6, scenery), new(0.5f, 0.35f));

        foreach (var (name, at) in new[] { ("West House", new Vector2(14.6f, 16.7f)), ("East House", new Vector2(25.4f, 16.7f)) })
            Solid(Picture(scene, name, "house", at, new(2, 3), 0.12f, scenery), new(1.5f, 0.7f));
        Solid(Picture(scene, "Gold Mine", "gold_mine", new(26.8f, 6.4f), new(3, 2), 0.2f, scenery), new(2.3f, 0.8f));
        Solid(Picture(scene, "Scarecrow", "deco_18", new(18.6f, 6.3f), new(3), 0.17f, scenery), new(0.4f, 0.3f));
        Picture(scene, "Signpost", "deco_17", new(17.2f, 13.3f), new(1, 2), 0.17f, scenery);

        (int Picture, float X, float Y)[] small =
        [
            (1, 11.6f, 6.6f), (2, 12.3f, 6.1f), (3, 24.2f, 3.6f), (5, 17.2f, 4.4f), (6, 23.8f, 8.3f), (7, 14.2f, 8.4f), (8, 22.4f, 4.4f), (9, 16.4f, 9.2f),
            (10, 20.6f, 5.2f), (11, 25.6f, 8.8f), (12, 19.6f, 5.6f), (13, 17.7f, 5.4f), (4, 21.4f, 7.7f), (8, 13.6f, 15.6f), (11, 26.2f, 15.8f), (7, 12.2f, 13.9f),
            (9, 27.6f, 13.8f), (10, 23.2f, 15.4f), (1, 29.4f, 7.8f), (5, 10.4f, 7.7f),
        ];
        foreach (var (picture, x, y) in small) Picture(scene, "Plant", $"deco_{picture:00}", new(x, y), Vector2.One, 0.25f, scenery);

        (int Picture, float X, float Y)[] rocks = [(1, 7.6f, 16.6f), (2, 32.4f, 17.2f), (3, 8, 6.4f), (4, 31.8f, 5.6f), (1, 14.5f, 6.5f), (2, 6.5f, 20.5f), (4, 34.5f, 20), (3, 35, 4.5f), (2, 5, 4)];
        foreach (var (picture, x, y) in rocks)
        {
            var rock = Loop(scene, "Rock", $"rocks_{picture}", new(x, y), new(2), 0.5f, 8, 1, 8, 9, scenery);
            rock.RemoveComponent(rock.GetComponent<SortByY>()!);
            rock.Transform.Position = new(x, y, -18);
        }

        foreach (var at in new Vector2[] { new(20.4f, 6.6f), new(21.8f, 5.6f), new(23, 6.8f), new(16, 5.2f) })
        {
            var sheep = Actor(scene, "Sheep", "sheep", 0.36f, frame: 2, parent: scenery);
            sheep.Transform.Position = Flat.At(at);
            var health = sheep.AddComponent<Health>();
            (health.Max, health.Side, health.BarHeight) = (20, Side.Nature, 0.8f);
            sheep.AddComponent<Sheep>();
        }
    }

    static void TowerSite(Scene scene, Entity parent, Vector2 at)
    {
        var tower = Picture(scene, "Tower", "tower_site", at, new(2, 4), 0.14f, parent);
        Solid(tower, new(1.5f, 0.7f));
        var site = tower.AddComponent<TowerSite>();

        var archer = Animated(scene, "Archer", "archer", new(3), 0.345f, tower);
        archer.Transform.LocalPosition = new(0, 2.15f, 0.05f);
        site.Archer = archer;

        int side = at.X < 20 ? -1 : 1;
        var pawn = Animated(scene, "Pawn", "pawn", new(3), 0.36f, tower);
        pawn.Transform.Position = Flat.At(at + new Vector2(1.15f * side, -0.1f));
        pawn.GetComponent<SpriteRenderer>()!.FlipX = side > 0;
        site.Pawn = pawn;

        var prompt = scene.CreateEntity("Prompt", tower);
        prompt.Transform.LocalPosition = new(0, -0.75f, 6);
        var text = prompt.AddComponent<TextRenderer>();
        (text.Text, text.Size, text.AlwaysOnTop, text.OutlineWidth) = ("Build", 0.36f, true, 0.14f);
        site.Prompt = prompt;
    }

    // ---------------------------------------------------------------- building blocks

    static Entity Picture(Scene scene, string name, string sprite, Vector2 at, Vector2 size, float feet, Entity? parent = null)
    {
        var e = scene.CreateEntity(name, parent);
        e.Transform.Position = Flat.At(at);
        var renderer = e.AddComponent<SpriteRenderer>();
        renderer.Texture = $"Sprites/{sprite}.png";
        renderer.Facing = SpriteFacing.Flat;
        renderer.Size = size;
        renderer.Pivot = new(0.5f, feet);
        renderer.Transparent = true; // the pictures have soft shadows, so they are drawn back to front
        e.AddComponent<SortByY>();
        return e;
    }

    static Entity Loop(Scene scene, string name, string sprite, Vector2 at, Vector2 size, float feet, int columns, int rows, int frames, float fps, Entity? parent = null)
    {
        var e = Picture(scene, name, sprite, at, size, feet, parent);
        var renderer = e.GetComponent<SpriteRenderer>()!;
        (renderer.Columns, renderer.Rows) = (columns, rows);
        var book = e.AddComponent<FlipBook>();
        (book.Count, book.Fps) = (frames, fps);
        return e;
    }

    static Entity Animated(Scene scene, string name, string animation, Vector2 size, float feet, Entity? parent = null)
    {
        var e = Picture(scene, name, animation, Vector2.Zero, size, feet, parent);
        e.RemoveComponent(e.GetComponent<SortByY>()!);
        e.AddComponent<SpriteAnimator>().Animation = $"Animations/{animation}.anim";
        return e;
    }

    /// <summary>Something that walks: an animated picture on a body that doesn't fall.</summary>
    static Entity Actor(Scene scene, string name, string animation, float feet, int layer = GameLayers.World, float frame = 3, Entity? parent = null)
    {
        var e = Animated(scene, name, animation, new(frame), feet, parent);
        e.AddComponent<SortByY>();
        var body = e.AddComponent<Rigidbody2D>();
        (body.GravityScale, body.FreezeRotation) = (0, true);
        var circle = e.AddComponent<CircleCollider2D>();
        (circle.Radius, circle.Friction, circle.Layer) = (0.26f, 0, layer);
        return e;
    }

    static void Solid(Entity e, Vector2 size)
    {
        var box = e.AddComponent<BoxCollider2D>();
        (box.Size, box.Offset, box.Friction) = (size, new(0, size.Y / 2), 0);
    }

    // ---------------------------------------------------------------- prefabs

    static void MakePrefabs(Scene scene)
    {
        void Make(string name, Func<Entity> build)
        {
            var path = $"Prefabs/{name}.prefab";
            if (Assets.Exists(path)) return;
            var e = build();
            e.Name = name;
            e.Transform.Position = Vector3.Zero;
            Prefabs.Save(e, path);
            scene.Destroy(e);
        }

        Entity Goblin(string animation, GoblinKind kind, float health, float speed, float damage, float range, float cooldown, int gold, float feet = 0.36f, float frame = 3)
        {
            var e = Actor(scene, animation, animation, feet, GameLayers.Goblins, frame);
            var h = e.AddComponent<Health>();
            (h.Max, h.Side) = (health, Side.Goblins);
            var g = e.AddComponent<Goblin>();
            (g.Kind, g.Speed, g.Damage, g.Range, g.Cooldown, g.Gold) = (kind, speed, damage, range, cooldown, gold);
            return e;
        }

        Entity Effect(string sprite, float size, float feet, int columns, int rows, int frames, float fps)
        {
            var e = Loop(scene, sprite, sprite, Vector2.Zero, new(size), feet, columns, rows, frames, fps);
            var book = e.GetComponent<FlipBook>()!;
            (book.Loop, book.DestroyWhenDone) = (false, true);
            e.RemoveComponent(e.GetComponent<SortByY>()!);
            return e;
        }

        Entity Drop(string sprite, int gold, float healing)
        {
            var e = Effect(sprite, 2, 0.3f, 7, 1, 7, 12);
            e.GetComponent<FlipBook>()!.DestroyWhenDone = false;
            e.AddComponent<SortByY>();
            var pickup = e.AddComponent<Pickup>();
            (pickup.Gold, pickup.Healing) = (gold, healing);
            if (healing > 0) pickup.CollectAfter = 0;
            return e;
        }

        Make("Torch", () => Goblin("torch", GoblinKind.Torch, 30, 1.9f, 8, 1.0f, 1.2f, 1));
        Make("Thrower", () => Goblin("tnt", GoblinKind.Thrower, 22, 1.7f, 16, 4.2f, 2.6f, 2));
        Make("Barrel", () => Goblin("barrel", GoblinKind.Barrel, 24, 2.5f, 30, 0.9f, 0, 2, 0.25f, 2));
        Make("Gold", () => Drop("gold", 10, 0));
        Make("Meat", () => Drop("meat", 0, 35));
        Make("Dead", () => Effect("dead", 2, 0.31f, 7, 2, 14, 11));
        Make("Explosion", () =>
        {
            var e = Effect("explosion", 4.2f, 0.5f, 9, 1, 9, 14);
            e.AddComponent<Explosion>();
            return e;
        });
        Make("Dynamite", () =>
        {
            var e = Loop(scene, "Dynamite", "dynamite", Vector2.Zero, Vector2.One, 0.5f, 6, 1, 6, 12);
            e.RemoveComponent(e.GetComponent<SortByY>()!);
            e.AddComponent<Dynamite>();
            return e;
        });
        Make("Arrow", () =>
        {
            var e = Picture(scene, "Arrow", "arrow", Vector2.Zero, Vector2.One, 0.5f);
            e.GetComponent<SpriteRenderer>()!.Rows = 2;
            e.RemoveComponent(e.GetComponent<SortByY>()!);
            e.AddComponent<Arrow>();
            return e;
        });
        Make("Dust", () =>
        {
            var e = scene.CreateEntity("Dust");
            var p = e.AddComponent<ParticleSystem>();
            (p.Looping, p.Duration, p.RateOverTime, p.Burst, p.DestroyWhenDone, p.MaxParticles) = (false, 0.1f, 0, 10, true, 32);
            (p.Lifetime, p.Speed, p.StartSize, p.EndSize, p.Drag) = (new(0.3f, 0.6f), new(0.8f, 1.8f), new(0.25f, 0.4f), 1.8f, 3);
            (p.Shape, p.Radius, p.Texture, p.SheetColumns) = (ParticleShape.Sphere, 0.3f, "Sprites/puff.png", 4);
            (p.StartColor, p.EndColor) = (new(1, 0.95f, 0.8f, 0.9f), new(1, 0.95f, 0.8f, 0));
            return e;
        });
    }
}
