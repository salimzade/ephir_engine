using System.Numerics;
using Ephir;
using Ephir.Graphics;
using Ephir.Physics;
using Ephir.Render2D;
using Ephir.Scenes;
using Ephir.Scenes.Rendering;

namespace Ephir.TinySwords;

/// <summary>
/// The island, drawn from rows of letters: <c>.</c> water, <c>g</c> grass, <c>s</c> sand, <c>H</c> high ground,
/// <c>S</c> stairs up to it, <c>b</c> bridge. Picks the right edge tiles by itself, and while playing puts colliders
/// around the water and the cliffs. The entity's position is the bottom-left corner.
/// </summary>
[ComponentMenu("Tiny Swords/Tile Map")]
public sealed class TileMap : Component, IRenderer, IHasBounds
{
    const int Tile = 64;
    const float WaterDepth = -20f;

    public List<string> Rows = ["ggg", "ggg"];
    [Range(0f, 20f)] public float FoamFps = 8f;

    float _time;

    public int Width => Rows.Count == 0 ? 0 : Rows.Max(r => r.Length);
    public int Height => Rows.Count;

    /// <summary>The letter at a tile, counted from the bottom left. Water outside the map.</summary>
    public char this[int x, int y]
    {
        get
        {
            int row = Rows.Count - 1 - y;
            return row >= 0 && row < Rows.Count && x >= 0 && x < Rows[row].Length ? Rows[row][x] : '.';
        }
    }

    bool Land(int x, int y) => this[x, y] is not ('.' or 'b');
    bool High(int x, int y) => this[x, y] == 'H';
    bool Stairs(int x, int y) => this[x, y] == 'S';

    /// <summary>The wall under the front edge of the high ground.</summary>
    bool Cliff(int x, int y) => High(x, y + 1) && !High(x, y) && !Stairs(x, y);

    protected override void Start() => AddColliders();

    protected override void Update(GameTime time) => _time += time.DeltaTime;

    // ---------------------------------------------------------------- collisions

    void AddColliders()
    {
        void Box(float x0, float y0, float x1, float y1)
        {
            var box = Entity.AddComponent<BoxCollider2D>();
            box.Offset = new Vector2(x0 + x1, y0 + y1) / 2;
            box.Size = new Vector2(x1 - x0, y1 - y0);
            box.Friction = 0;
        }

        bool Shore(int x, int y)
        {
            if (this[x, y] != '.') return false;
            for (int dy = -1; dy <= 1; dy++)
            for (int dx = -1; dx <= 1; dx++)
                if (this[x + dx, y + dy] != '.') return true;
            return false;
        }

        // One box per run of tiles in a row. The water's boxes are a little smaller, so bridges aren't too tight.
        void Runs(Func<int, int, bool> solid, float inset)
        {
            for (int y = -1; y <= Height; y++)
                for (int x = -1; x <= Width; x++)
                {
                    if (!solid(x, y)) continue;
                    int start = x;
                    while (solid(x + 1, y)) x++;
                    Box(start + inset, y + inset, x + 1 - inset, y + 1 - inset);
                }
        }

        Runs(Shore, 0.1f);
        Runs(Cliff, 0);
        const float rim = 0.1f;
        for (int y = 0; y < Height; y++)
        for (int x = 0; x < Width; x++)
        {
            if (!High(x, y)) continue;
            if (!High(x - 1, y)) Box(x - rim, y, x + rim, y + 1);
            if (!High(x + 1, y)) Box(x + 1 - rim, y, x + 1 + rim, y + 1);
            if (!High(x, y + 1)) Box(x, y + 1 - rim, x + 1, y + 1 + rim);
        }
    }

    // ---------------------------------------------------------------- drawing

    public void Render(RenderContext ctx)
    {
        var flat = ctx.Textures.Get("Sprites/flat.png");
        var elevation = ctx.Textures.Get("Sprites/elevation.png");
        var foam = ctx.Textures.Get("Sprites/foam.png");
        var shadow = ctx.Textures.Get("Sprites/ground_shadow.png");
        var bridge = ctx.Textures.Get("Sprites/bridge.png");
        if (flat is null || elevation is null || foam is null || shadow is null || bridge is null) return;
        var origin = Transform.Position;

        void Put(Texture2D texture, float x, float y, float depth, int column, int row) =>
            ctx.DrawSprite(texture, origin + new Vector3(x + 0.5f, y + 0.5f, WaterDepth + depth), Vector2.One,
                source: new SourceRect(column * Tile, row * Tile, Tile, Tile));
        void Big(Texture2D texture, float x, float y, float depth, int column) =>
            ctx.DrawTransparentSprite(texture, origin + new Vector3(x + 0.5f, y + 0.5f, WaterDepth + depth), new Vector2(3),
                source: new SourceRect(column * Tile * 3, 0, Tile * 3, Tile * 3));

        for (int y = 0; y < Height; y++)
        for (int x = 0; x < Width; x++)
        {
            char c = this[x, y];
            if (c == 'b')
            {
                Put(bridge, x, y, 5f, 1, 0);
                // The ends rest on the land.
                if (Land(x - 1, y)) Put(bridge, x - 1, y, 5f, 0, 0);
                if (Land(x + 1, y)) Put(bridge, x + 1, y, 5f, 2, 0);
                continue;
            }
            if (!Land(x, y)) continue;

            if (!Land(x - 1, y) || !Land(x + 1, y) || !Land(x, y - 1) || !Land(x, y + 1))
                Big(foam, x, y, 1f, ((int)(_time * FoamFps) + x * 3 + y * 5) % 8);
            Put(flat, x, y, 2f, Edge(Land(x - 1, y), Land(x + 1, y)), Edge(Land(x, y + 1), Land(x, y - 1)));
            if (c == 's')
                Put(flat, x, y, 3f, 5 + Edge(this[x - 1, y] == 's', this[x + 1, y] == 's'), Edge(this[x, y + 1] is 's' or 'S', this[x, y - 1] == 's'));

            if (c == 'H')
            {
                int column = Edge(High(x - 1, y), High(x + 1, y));
                Put(elevation, x, y, 5f, column, Edge(High(x, y + 1), High(x, y - 1)) switch { 3 => 4, var row => row });
                Put(flat, x, y, 6f, column, Edge(High(x, y + 1), High(x, y - 1)));
            }
            else if (c == 'S') Put(elevation, x, y, 5.5f, Edge(Stairs(x - 1, y), Stairs(x + 1, y)), 7);
            else if (Cliff(x, y))
            {
                Put(elevation, x, y, 5f, Edge(High(x - 1, y + 1), High(x + 1, y + 1)), 3);
                Big(shadow, x, y, 4f, 0);
            }
        }
    }

    /// <summary>Which of a tile set's four columns (or rows) fits: start, middle, end, or on its own.</summary>
    static int Edge(bool before, bool after) => before ? after ? 1 : 2 : after ? 0 : 3;

    public Bounds? GetBounds()
    {
        var o = Transform.Position + new Vector3(0, 0, WaterDepth);
        return new Bounds(o, o + new Vector3(Width, Height, 0.01f));
    }
}
