using System.Numerics;
using Ephir.Graphics;
using Ephir.Physics;
using Ephir.Render2D;
using Ephir.Scenes.Rendering;

namespace Ephir.Scenes.Navigation;

/// <summary>
/// Polygon navigation for big open maps and levels with many floors. The box (from the entity's position over +X, +Y
/// and +Z) is scanned column by column from the top down, so floors above one another, bridges and balconies all
/// count; walkable floors become rectangles, and paths run over those with A* and are pulled tight through the
/// portals between them (a handful of polygons where a grid would have thousands of cells).
/// The map is split into tiles: a collider that moves rescans only the tiles around it; a <see cref="NavObstacle"/>
/// cuts a hole without any scanning; a <see cref="NavLink"/> adds a jump or a ladder. <see cref="NavAgent"/> walks it
/// (a nav mesh covering the agent wins over a <see cref="NavGrid"/>). Select it in the editor to see its polygons.
/// </summary>
[ComponentMenu("Navigation/Nav Mesh")]
public sealed partial class NavMesh : Component, IRenderer, IEditorPreview, INavSurface
{
    const int MaxCells = 4096;

    [Tooltip("Width (X), height (Y) and depth (Z) of the box in world units. Floors are looked for from its top down.")]
    public Vector3 Size = new(40, 10, 40);

    [Range(0.1f, 2f), Tooltip("Cell size in world units. Smaller finds narrower gaps but builds slower; the number of polygons barely changes.")]
    public float CellSize = 0.3f;

    [Range(8, 256), Tooltip("Cells along each side of a tile: the part that is rescanned or cut again when something changes in it.")]
    public int TileSize = 32;

    [Range(0.05f, 2f), Tooltip("How much room an agent needs around its center.")]
    public float AgentRadius = 0.3f;

    [Range(0.2f, 5f), Tooltip("How much headroom an agent needs: lower ceilings and the floor below a floor don't count.")]
    public float AgentHeight = 1.8f;

    [Range(0f, 2f), Tooltip("Highest step an agent walks up or down between neighboring cells.")]
    public float StepHeight = 0.4f;

    [Range(0f, 89f), Tooltip("Steepest floor that counts as walkable, in degrees.")]
    public float MaxSlope = 45f;

    [Tooltip("Only colliders on these layers make floors and walls (a bit mask; -1: all).")]
    public int LayerMask = Layers.All;

    [Tooltip("Seconds between looks at the colliders while playing: tiles around walls that were built, moved or broken are rescanned. 0: only on MarkDirty() or Build(). Obstacles and links are looked at every frame.")]
    public float RebuildInterval = 0.5f;

    [Tooltip("Show the polygons in the editor's Scene view all the time, not only while the nav mesh is selected.")]
    public bool AlwaysShow;

    [Tooltip("Scan on another thread, so the game doesn't stop: until the first build is done agents wait, and later rescans swap in when ready.")]
    public bool BuildInBackground = true;

    [Asset(Extension), Tooltip("The baked nav mesh (the Bake button makes it next to the scene). Loading it skips scanning; what was changed since is scanned again.")]
    public string Data = "";

    bool _selected, _dirty = true, _lookForChanges, _built;
    int _builtSettings, _editRefresh;
    string _loadedData = "";
    float _rebuildTimer;
    HashSet<NavSource> _builtFrom = [], _sources = [];

    void IEditorPreview.Preview(float dt) => _selected = true;
    void IEditorPreview.StopPreview() => _selected = false;

    /// <summary>Times the mesh has been built or changed (paths found before may be stale).</summary>
    public int BuildCount { get; private set; }

    /// <summary>Times obstacles cut or stopped cutting holes (tests and tools).</summary>
    public int CarveCount { get; private set; }

    /// <summary>Tiles scanned with physics so far: cutting holes and links don't add to it (tests and tools).</summary>
    public int TilesScanned { get; private set; }

    /// <summary>Built at least once since the settings last changed.</summary>
    public bool IsBuilt => _built;

    /// <summary>Walkable polygons now.</summary>
    public int PolygonCount => _polyCount;

    /// <summary>Tiles along X and Z.</summary>
    public (int X, int Z) Tiles => (_tilesX, _tilesZ);

    /// <summary>World position of the box's corner.</summary>
    public Vector3 Origin => Transform.Position;

    /// <summary>Asks for a full rebuild before the next query.</summary>
    public void MarkDirty() => _dirty = true;

    protected internal override void OnValidate() => _dirty = true;

    protected internal override void OnDestroy() => CancelJob();

    /// <summary>The first nav mesh in the scene whose box holds <paramref name="position"/>, or null.</summary>
    public static NavMesh? For(Scene scene, Vector3 position)
    {
        foreach (var m in scene.ComponentsOf<NavMesh>())
        {
            if (!m.IsActive || m.IsRemoved) continue;
            var local = position - m.Transform.Position;
            if (local.X >= 0 && local.Z >= 0 && local.X <= m.Size.X && local.Z <= m.Size.Z && local.Y >= -1f && local.Y <= m.Size.Y + 1f)
                return m;
        }
        return null;
    }

    protected internal override void Update(GameTime time)
    {
        if (RebuildInterval > 0 && (_rebuildTimer -= time.DeltaTime) <= 0)
        {
            _rebuildTimer = RebuildInterval;
            _lookForChanges = true;
        }
        EnsureUpToDate(); // obstacles every frame: agents should see a hole as soon as a crate settles
    }

    void EnsureUpToDate()
    {
        TakeFinishedJob();
        if (Data != _loadedData)
        {
            _loadedData = Data; // another baked file named (or none): start again from it
            _dirty = true;
        }
        if (_dirty || (!_built && _job is null)) StartBuild();
        if (!_built) return;
        if (_lookForChanges && _job is null)
        {
            _lookForChanges = false;
            ScanChanges();
        }
        CheckObstacles();
        if (LinksHash() != _linksHash)
        {
            ConnectLinks();
            BuildCount++;
        }
    }

    // ---------------------------------------------------------------- drawing

    public void Render(RenderContext ctx)
    {
        if (!ctx.IsEditorView || !(AlwaysShow || (_selected && !Scene.IsPlaying))) return;
        if (!Scene.IsPlaying)
        {
            if (++_editRefresh % 60 == 0) _lookForChanges = true; // pick up edits about once a second
            EnsureUpToDate();
        }
        if (!_built) return;
        var white = ctx.Textures.White;
        var edge = new Color(0.1f, 0.55f, 0.25f, 0.9f);
        foreach (var p in _polys)
        {
            if (p is null) continue;
            float shade = 0.8f + 0.2f * ((p.Id * 0.618034f) % 1f); // neighbors told apart by a little lightness
            var color = p.Cost > 1.01f ? new Color(0.95f * shade, 0.75f * shade, 0.1f, 0.3f)
                : p.Cost < 0.99f ? new Color(0.2f, 0.6f * shade, 1f * shade, 0.3f)
                : new Color(0.15f, 0.9f * shade, 0.3f, 0.25f);
            float y = p.MaxY + 0.04f;
            float x0 = _origin.X + p.X0 * _cell, x1 = _origin.X + p.X1 * _cell, z0 = _origin.Z + p.Z0 * _cell, z1 = _origin.Z + p.Z1 * _cell;
            float inset = MathF.Min(0.03f, _cell * 0.1f);
            ctx.DrawTransparentSprite(white, new Vector3((x0 + x1) * 0.5f, y, (z0 + z1) * 0.5f),
                new Vector2(x1 - x0 - inset * 2, z1 - z0 - inset * 2), SpriteFacing.Ground, color, origin: new Vector2(0.5f, 0.5f));
            Vector3 a = new(x0, y, z0), b = new(x1, y, z0), c = new(x1, y, z1), d = new(x0, y, z1);
            ctx.DrawLine(a, b, edge);
            ctx.DrawLine(b, c, edge);
            ctx.DrawLine(c, d, edge);
            ctx.DrawLine(d, a, edge);
        }
        var o = Origin;
        ctx.DrawBox(new Bounds(o, o + Size), new Color(0.2f, 0.9f, 0.4f, 0.6f));
    }
}
