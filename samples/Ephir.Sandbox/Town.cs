using System.Numerics;
using Ephir.Graphics;
using Ephir.Render2D;
using Ephir.Scenes;
using Ephir.Scenes.Components;
using Ephir.Scenes.Rendering;
using Silk.NET.Input;

namespace Ephir.Sandbox;

/// <summary>A grid of ground tiles with optional stone crossroads.</summary>
[ComponentMenu("Town/Tile Ground")]
public sealed class TileGround : Component, IRenderer, IHasBounds
{
    [Range(1, 128)] public int Width = 20;
    [Range(1, 128)] public int Depth = 20;
    [Asset(".png")] public string Grass = "Sprites/grass_a.png";
    [Asset(".png"), Tooltip("Mixed in for variety.")] public string GrassVariant = "Sprites/grass_b.png";
    [Asset(".png")] public string PathTexture = "Sprites/stone.png";
    [Tooltip("Stone paths crossing the middle of the ground.")] public bool Crossroads = true;

    public bool IsPath(int x, int z)
    {
        if (!Crossroads) return false;
        int cx = Width / 2 - 1, cz = Depth / 2 - 1;
        return x == cx || x == cx + 1 || z == cz || z == cz + 1;
    }

    public void Render(RenderContext ctx)
    {
        var origin = Transform.Position;
        var grass = ctx.Textures.Get(Grass) ?? ctx.Textures.White;
        var variant = ctx.Textures.Get(GrassVariant) ?? grass;
        var path = ctx.Textures.Get(PathTexture) ?? grass;
        for (int x = 0; x < Width; x++)
        for (int z = 0; z < Depth; z++)
        {
            var tex = IsPath(x, z) ? path : (x * 7 + z * 13) % 5 == 0 ? variant : grass;
            ctx.DrawSprite(tex, origin + new Vector3(x + 0.5f, 0, z + 0.5f), Vector2.One, SpriteFacing.Ground);
        }
    }

    public Bounds? GetBounds()
    {
        var o = Transform.Position;
        return new Bounds(o - new Vector3(0, 0.02f, 0), o + new Vector3(Width, 0, Depth));
    }
}

/// <summary>A column of blocks standing on one tile. The entity's position is the tile's corner.</summary>
[ComponentMenu("Town/Block Stack")]
public sealed class BlockStack : Component, IRenderer, IHasBounds
{
    [Range(1, 8)] public int Height = 1;
    [Tooltip("Multiplied with the color picked from the height. White keeps the default palette.")]
    public Color Tint = Color.White;

    public (int X, int Z) Cell => ((int)MathF.Floor(Transform.Position.X + 0.001f), (int)MathF.Floor(Transform.Position.Z + 0.001f));

    public void Render(RenderContext ctx)
    {
        var (x, z) = Cell;
        float variation = Math.Abs((x * 73856093) ^ (z * 19349663)) % 100 / 100f * 0.12f;
        var color = Height switch
        {
            1 => new Vector4(0.80f, 0.70f, 0.55f, 1),
            2 => new Vector4(0.72f, 0.56f, 0.46f, 1),
            3 => new Vector4(0.60f, 0.62f, 0.70f, 1),
            _ => new Vector4(0.86f, 0.84f, 0.80f, 1),
        } - new Vector4(variation, variation, variation, 0);
        color *= new Vector4(Tint.R, Tint.G, Tint.B, 1);
        ctx.Feature<BlockFeature>().Add(Transform.Position, Height, color);
    }

    public Bounds? GetBounds()
    {
        var p = Transform.Position;
        return new Bounds(p, p + new Vector3(1, Height, 1));
    }
}

/// <summary>Marks the entity's tile as blocked for walking and building (trees, rocks, signs).</summary>
[ComponentMenu("Town/Obstacle")]
public sealed class Obstacle : Component
{
    public (int X, int Z) Cell => ((int)MathF.Floor(Transform.Position.X), (int)MathF.Floor(Transform.Position.Z));
}

/// <summary>Who stands where on the town grid, gathered from the scene's components.</summary>
sealed class TownGrid
{
    public readonly Dictionary<(int X, int Z), BlockStack> Blocks = [];
    public readonly HashSet<(int X, int Z)> Obstacles = [];
    public TileGround? Ground;

    public static TownGrid Build(Scene scene)
    {
        var grid = new TownGrid { Ground = scene.FindComponent<TileGround>() };
        foreach (var e in scene.All())
        {
            if (!e.ActiveInHierarchy) continue;
            foreach (var c in e.Components)
            {
                if (!c.Enabled) continue;
                if (c is BlockStack b) grid.Blocks[b.Cell] = b;
                else if (c is Obstacle o) grid.Obstacles.Add(o.Cell);
            }
        }
        return grid;
    }

    public bool OnGround(int x, int z)
    {
        if (Ground is null) return true;
        var o = Ground.Transform.Position;
        return x >= o.X && z >= o.Z && x < o.X + Ground.Width && z < o.Z + Ground.Depth;
    }

    public bool IsBlocked(int x, int z) => !OnGround(x, z) || Blocks.ContainsKey((x, z)) || Obstacles.Contains((x, z));
}

/// <summary>Walks the entity with WASD relative to the camera, colliding with blocks and obstacles.</summary>
[ComponentMenu("Town/Hero Controller")]
public sealed class HeroController : Component
{
    [Range(0.5f, 12f)] public float Speed = 3.5f;
    [Range(0.05f, 0.45f), Tooltip("Collision radius on the ground.")] public float Radius = 0.25f;
    [Tooltip("Child that bobs while walking and flips to face the direction of travel.")] public Entity? Body;
    [Range(0f, 0.3f)] public float BobHeight = 0.06f;

    float _walkTime;

    protected override void Update(GameTime time)
    {
        var camera = MainCamera;
        if (camera is null) return;
        var forward = Vector3.Normalize(camera.Forward with { Y = 0 });
        var right = Vector3.Normalize(camera.Right with { Y = 0 });

        var move = Vector3.Zero;
        if (Input.IsDown(Key.W)) move += forward;
        if (Input.IsDown(Key.S)) move -= forward;
        if (Input.IsDown(Key.D)) move += right;
        if (Input.IsDown(Key.A)) move -= right;

        var bodyTransform = Body?.Transform;
        if (move == Vector3.Zero)
        {
            _walkTime = 0;
            if (bodyTransform is not null) bodyTransform.LocalPosition = bodyTransform.LocalPosition with { Y = 0 };
            return;
        }

        move = Vector3.Normalize(move) * Speed * time.DeltaTime;
        _walkTime += time.DeltaTime;
        if (Body?.GetComponent<SpriteRenderer>() is { } sprite && MathF.Abs(Vector3.Dot(move, right)) > 1e-4f)
            sprite.FlipX = Vector3.Dot(move, right) < 0;
        if (bodyTransform is not null)
            bodyTransform.LocalPosition = bodyTransform.LocalPosition with { Y = MathF.Abs(MathF.Sin(_walkTime * 12f)) * BobHeight };

        // Axis-separated collision against the grid (real physics arrives in a later phase).
        var grid = TownGrid.Build(Scene);
        var pos = Transform.Position;
        var next = pos with { X = pos.X + move.X };
        if (!Collides(grid, next)) pos = next;
        next = pos with { Z = pos.Z + move.Z };
        if (!Collides(grid, next)) pos = next;
        Transform.Position = pos;
    }

    bool Collides(TownGrid grid, Vector3 p) =>
        grid.IsBlocked((int)MathF.Floor(p.X - Radius), (int)MathF.Floor(p.Z - Radius)) ||
        grid.IsBlocked((int)MathF.Floor(p.X + Radius), (int)MathF.Floor(p.Z - Radius)) ||
        grid.IsBlocked((int)MathF.Floor(p.X - Radius), (int)MathF.Floor(p.Z + Radius)) ||
        grid.IsBlocked((int)MathF.Floor(p.X + Radius), (int)MathF.Floor(p.Z + Radius));
}

public enum CameraStyle { Isometric2To1, TrueIsometric, Perspective }

/// <summary>Follows a target; Q/E rotate in 90° steps, the mouse wheel zooms, Tab switches camera style.</summary>
[ComponentMenu("Town/Camera Controller")]
public sealed class CameraController : Component
{
    public Entity? Follow;
    [Range(0.5f, 20f)] public float FollowSharpness = 6f;
    public CameraStyle Style = CameraStyle.Isometric2To1;
    [Range(4f, 40f)] public float Zoom = 12f;

    float _targetYaw;

    protected override void OnValidate() => Apply();
    protected override void Awake() => Apply();

    protected override void Start()
    {
        if (GetComponent<SceneCamera>() is { } cam) _targetYaw = cam.Yaw;
        if (Follow is not null) Transform.Position = Follow.Transform.Position;
    }

    void Apply()
    {
        if (GetComponent<SceneCamera>() is not { } cam) return;
        cam.Projection = Style == CameraStyle.Perspective ? CameraProjection.Perspective : CameraProjection.Orthographic;
        cam.Pitch = Style switch
        {
            CameraStyle.Isometric2To1 => Camera.TwoToOnePitch,
            CameraStyle.TrueIsometric => Camera.TrueIsometricPitch,
            _ => 40f,
        };
        cam.OrthoSize = Zoom;
        cam.Distance = Style == CameraStyle.Perspective ? Zoom * 1.4f : 100f;
    }

    protected override void Update(GameTime time)
    {
        if (GetComponent<SceneCamera>() is not { } cam) return;
        float dt = time.DeltaTime;
        if (Input.WasPressed(Key.Tab))
        {
            Style = (CameraStyle)(((int)Style + 1) % 3);
            Log.Info($"Camera: {Members.Nicify(Style.ToString())}");
        }
        if (Input.WasPressed(Key.Q)) _targetYaw -= 90f;
        if (Input.WasPressed(Key.E)) _targetYaw += 90f;
        if (Input.ScrollDelta != 0) Zoom = Math.Clamp(Zoom * MathF.Pow(0.88f, Input.ScrollDelta), 4f, 40f);
        cam.Yaw += (_targetYaw - cam.Yaw) * (1f - MathF.Exp(-12f * dt));
        Apply();

        if (Follow is not null)
            Transform.Position = Vector3.Lerp(Transform.Position, Follow.Transform.Position, 1f - MathF.Exp(-FollowSharpness * dt));
    }
}

/// <summary>Left click raises a block on the hovered tile, right click lowers it. New blocks become children of this entity.</summary>
[ComponentMenu("Town/Block Builder")]
public sealed class BlockBuilder : Component, IRenderer
{
    [Range(1, 8)] public int MaxHeight = 4;
    public bool HighlightHoveredTile = true;
    [Asset(".png")] public string Highlight = "Sprites/highlight.png";
    public Color HighlightColor = new(1f, 0.85f, 0.2f, 0.6f);
    [Tooltip("Entity whose tile can't be built on (usually the hero).")] public Entity? KeepClear;

    (int X, int Z)? _hovered;
    float _hoverTop;

    protected override void Update(GameTime time)
    {
        _hovered = null;
        if (MouseRay() is not { } ray) return;
        var grid = TownGrid.Build(Scene);

        float best = float.MaxValue;
        foreach (var (cell, block) in grid.Blocks)
        {
            if (block.GetBounds() is { } box && box.Intersect(ray) is { } t && t < best)
            {
                best = t;
                _hovered = cell;
            }
        }
        if (_hovered is null && ray.IntersectPlaneY(0) is { } ground)
        {
            var cell = ((int)MathF.Floor(ground.X), (int)MathF.Floor(ground.Z));
            if (grid.OnGround(cell.Item1, cell.Item2)) _hovered = cell;
        }
        if (_hovered is not { } tile) return;

        grid.Blocks.TryGetValue(tile, out var stack);
        _hoverTop = stack?.Height ?? 0;

        if (Input.WasPressed(MouseButton.Left) && !grid.Obstacles.Contains(tile) && !IsKeptClear(tile))
        {
            if (stack is null)
            {
                var e = Scene.CreateEntity($"Block {tile.X},{tile.Z}", Entity);
                e.Transform.Position = new Vector3(tile.X, 0, tile.Z);
                e.AddComponent<BlockStack>();
            }
            else stack.Height = Math.Min(stack.Height + 1, MaxHeight);
        }
        if (Input.WasPressed(MouseButton.Right) && stack is not null)
        {
            if (stack.Height > 1) stack.Height--;
            else Destroy(stack.Entity);
        }
    }

    bool IsKeptClear((int X, int Z) tile)
    {
        if (KeepClear is null) return false;
        var p = KeepClear.Transform.Position;
        return (int)MathF.Floor(p.X) == tile.X && (int)MathF.Floor(p.Z) == tile.Z;
    }

    public void Render(RenderContext ctx)
    {
        if (!HighlightHoveredTile || !Scene.IsPlaying || ctx.IsEditorView || _hovered is not { } t) return;
        var tex = ctx.Textures.Get(Highlight) ?? ctx.Textures.White;
        ctx.DrawTransparentSprite(tex, new Vector3(t.X + 0.5f, _hoverTop + 0.02f, t.Z + 0.5f), Vector2.One, SpriteFacing.Ground, HighlightColor);
    }
}
