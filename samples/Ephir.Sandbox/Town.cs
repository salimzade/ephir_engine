using System.Numerics;
using Ephir.Graphics;
using Ephir.Physics;
using Ephir.Render2D;
using Ephir.Scenes;
using Ephir.Scenes.Components;
using Ephir.Scenes.Rendering;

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

/// <summary>
/// A column of blocks standing on one tile. The entity's position is the tile's corner.
/// A <see cref="BoxCollider"/> on the same entity is kept the size of the column.
/// </summary>
[ComponentMenu("Town/Block Stack")]
public sealed class BlockStack : Component, IRenderer, IHasBounds
{
    [Range(1, 8)] public int Height = 1;
    [Tooltip("Multiplied with the color picked from the height. White keeps the default palette.")]
    public Color Tint = Color.White;

    /// <summary>Height drawn while a tween animates the stack (NaN: draw <see cref="Height"/>). Not saved.</summary>
    [NotSerialized] public float ShownHeight = float.NaN;

    public (int X, int Z) Cell => ((int)MathF.Floor(Transform.Position.X + 0.001f), (int)MathF.Floor(Transform.Position.Z + 0.001f));

    protected override void Awake() => FitCollider();
    protected override void OnValidate() => FitCollider();
    protected override void FixedUpdate(float dt) => FitCollider(); // the builder changes Height while playing

    void FitCollider()
    {
        if (GetComponent<BoxCollider>() is not { } box) return;
        box.Size = new Vector3(1, Height, 1);
        box.Center = new Vector3(0.5f, Height / 2f, 0.5f);
    }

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
        ctx.Feature<BlockFeature>().Add(Transform.Position, float.IsNaN(ShownHeight) ? Height : MathF.Max(0f, ShownHeight), color);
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

/// <summary>Who stands where on the town grid, gathered from the scene's components. Scripts use it for collisions and building.</summary>
public sealed class TownGrid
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
