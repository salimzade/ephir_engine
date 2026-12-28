using System.Numerics;
using Ephir.Editor;
using Ephir.Graphics;
using ImGuiNET;
using Ephir.Platform;
using Ephir.Render2D;
using Silk.NET.Input;

namespace Ephir.Sandbox;

/// <summary>
/// Isometric playground: sprite tiles, instanced 3D blocks, billboard characters, mouse picking.
/// WASD move · Q/E rotate · scroll zoom · Tab camera mode · LMB raise block · RMB lower block · Esc quit
/// </summary>
public sealed class SandboxGame : EphirGame, IEditorPanel
{
    const int GridSize = 20;
    float _heroSpeed = 3.5f;
    bool _showHover = true;
    static readonly string[] ModeNames = ["Isometric 2:1", "True isometric", "Perspective"];

    SpriteBatch _sprites = null!;
    Blocks _blocks = null!;
    Texture2D _grassA = null!, _grassB = null!, _stone = null!, _tree = null!, _shadow = null!, _hero = null!, _white = null!;
    readonly HashSet<(int X, int Z)> _trees = [];

    readonly Camera _camera = Camera.Isometric(Vector3.Zero, 12f);
    int _mode;
    float _targetYaw = 45f;
    float _zoom = 12f;

    Vector3 _heroPos = new(GridSize / 2f + 0.5f, 0, GridSize / 2f + 2.5f);
    bool _heroFlip;
    float _walkTime;
    (int X, int Z)? _hovered;

    protected override WindowSettings ConfigureWindow() => new() { Title = "Ephir Sandbox" };

    protected override void Init()
    {
        ClearColor = Color.FromSrgb(28, 32, 48);
        _sprites = new SpriteBatch(Graphics);
        _blocks = new Blocks(Graphics, capacity: GridSize * GridSize);

        _grassA = Procedural.Grass(Graphics, 1);
        _grassB = Procedural.Grass(Graphics, 2);
        _stone = Procedural.Stone(Graphics);
        _tree = Procedural.Tree(Graphics);
        _shadow = Procedural.Shadow(Graphics);
        _white = Texture2D.White(Graphics);
        _hero = Texture2D.Load(Graphics, "Sprites/hero.png");

        BuildWorld();
        _camera.Target = _heroPos;
        Log.Info("WASD move · Q/E rotate · scroll zoom · Tab camera mode · LMB raise · RMB lower · Esc quit");
    }

    void BuildWorld()
    {
        _blocks.Clear();
        _trees.Clear();
        // A small "town": a few buildings around a stone crossroads, trees elsewhere.
        (int x, int z, int w, int d, int h)[] buildings =
        [
            (3, 3, 3, 2, 2), (13, 3, 2, 3, 3), (3, 13, 2, 2, 1), (14, 14, 3, 3, 2), (7, 15, 1, 1, 4), (15, 9, 1, 1, 1),
        ];
        foreach (var (bx, bz, w, d, h) in buildings)
            for (int x = bx; x < bx + w; x++)
            for (int z = bz; z < bz + d; z++)
                _blocks.Set(x, z, h);

        var rng = new Random(42);
        for (int i = 0; i < 26; i++)
        {
            int x = rng.Next(GridSize), z = rng.Next(GridSize);
            if (!IsPath(x, z) && _blocks.HeightAt(x, z) == 0 && Math.Abs(x - 10) + Math.Abs(z - 12) > 2) _trees.Add((x, z));
        }
    }

    static bool IsPath(int x, int z) => x is 9 or 10 || z is 9 or 10;

    bool IsBlocked(int x, int z) =>
        x < 0 || z < 0 || x >= GridSize || z >= GridSize || _blocks.HeightAt(x, z) > 0 || _trees.Contains((x, z));

    protected override void Update(GameTime time)
    {
        float dt = time.DeltaTime;
        if (Input.WasPressed(Key.Escape)) Exit();

        // Camera mode / rotation / zoom.
        if (Input.WasPressed(Key.Tab)) ApplyMode((_mode + 1) % ModeNames.Length);
        if (Input.WasPressed(Key.Q)) _targetYaw -= 90f;
        if (Input.WasPressed(Key.E)) _targetYaw += 90f;
        if (Input.ScrollDelta != 0) _zoom = Math.Clamp(_zoom * MathF.Pow(0.88f, Input.ScrollDelta), 4f, 40f);
        _camera.Yaw += (_targetYaw - _camera.Yaw) * (1f - MathF.Exp(-12f * dt));
        _camera.OrthoSize = _zoom;
        _camera.Distance = _camera.Projection == CameraProjection.Perspective ? _zoom * 1.4f : 100f;

        MoveHero(dt);
        _camera.Target = Vector3.Lerp(_camera.Target, _heroPos, 1f - MathF.Exp(-6f * dt));

        PickAndEdit();
        _blocks.Update();

        if (time.FrameCount % 30 == 0)
        {
            var tile = _hovered is { } h ? $"tile {h.X},{h.Z}" : "no tile";
            Window.Title = $"Ephir Sandbox  |  {ModeNames[_mode]}  |  {time.Fps:0} fps  |  {_sprites.LastDrawCalls} sprite draws  |  {tile}";
        }
    }

    void ApplyMode(int mode)
    {
        _mode = mode;
        _camera.Projection = mode == 2 ? CameraProjection.Perspective : CameraProjection.Orthographic;
        _camera.Pitch = mode switch { 0 => Camera.TwoToOnePitch, 1 => Camera.TrueIsometricPitch, _ => 40f };
        Log.Info($"Camera: {ModeNames[mode]}");
    }

    void MoveHero(float dt)
    {
        // Movement is relative to the camera, so "up" on the keyboard is always "up" on screen.
        var forward = _camera.Forward with { Y = 0 };
        forward = Vector3.Normalize(forward);
        var right = Vector3.Normalize(_camera.Right with { Y = 0 });

        var move = Vector3.Zero;
        if (Input.IsDown(Key.W)) move += forward;
        if (Input.IsDown(Key.S)) move -= forward;
        if (Input.IsDown(Key.D)) move += right;
        if (Input.IsDown(Key.A)) move -= right;

        if (move == Vector3.Zero) { _walkTime = 0; return; }
        move = Vector3.Normalize(move) * _heroSpeed * dt;
        _walkTime += dt;
        if (MathF.Abs(Vector3.Dot(move, right)) > 1e-4f) _heroFlip = Vector3.Dot(move, right) < 0;

        // Axis-separated collision against the grid (real physics arrives in phase 4).
        const float r = 0.25f;
        var next = _heroPos with { X = _heroPos.X + move.X };
        if (!Collides(next, r)) _heroPos = next;
        next = _heroPos with { Z = _heroPos.Z + move.Z };
        if (!Collides(next, r)) _heroPos = next;
    }

    bool Collides(Vector3 p, float r) =>
        IsBlocked((int)MathF.Floor(p.X - r), (int)MathF.Floor(p.Z - r)) ||
        IsBlocked((int)MathF.Floor(p.X + r), (int)MathF.Floor(p.Z - r)) ||
        IsBlocked((int)MathF.Floor(p.X - r), (int)MathF.Floor(p.Z + r)) ||
        IsBlocked((int)MathF.Floor(p.X + r), (int)MathF.Floor(p.Z + r));

    void PickAndEdit()
    {
        // Picking works in viewport space, so it also works inside the editor's Viewport panel.
        _hovered = null;
        var size = Viewport.Size;
        var mouse = ViewportMouse;
        if (size.X < 1 || size.Y < 1 || mouse.X < 0 || mouse.Y < 0 || mouse.X >= size.X || mouse.Y >= size.Y) return;
        var ray = _camera.ScreenPointToRay(mouse, (int)size.X, (int)size.Y);

        // Blocks first (nearest hit wins), then the ground plane.
        float best = float.MaxValue;
        foreach (var ((x, z), height) in _blocks.All)
        {
            if (ray.IntersectBox(new Vector3(x, 0, z), new Vector3(x + 1, height, z + 1)) is { } t && t < best)
            {
                best = t;
                _hovered = (x, z);
            }
        }
        if (_hovered is null && ray.IntersectPlaneY(0) is { } ground)
        {
            int gx = (int)MathF.Floor(ground.X), gz = (int)MathF.Floor(ground.Z);
            if (gx >= 0 && gz >= 0 && gx < GridSize && gz < GridSize) _hovered = (gx, gz);
        }

        if (_hovered is not { } tile) return;
        bool heroOnTile = (int)MathF.Floor(_heroPos.X) == tile.X && (int)MathF.Floor(_heroPos.Z) == tile.Z;
        if (Input.WasPressed(MouseButton.Left) && !heroOnTile && !_trees.Contains(tile))
            _blocks.Set(tile.X, tile.Z, _blocks.HeightAt(tile.X, tile.Z) + 1);
        if (Input.WasPressed(MouseButton.Right))
            _blocks.Set(tile.X, tile.Z, _blocks.HeightAt(tile.X, tile.Z) - 1);
    }

    protected override void Render(Frame frame)
    {
        using var pass = frame.BeginPass(ClearColor);

        // 1. Opaque 3D blocks.
        _blocks.Draw(pass, _camera, frame.AspectRatio);

        // 2. Alpha-tested sprites (write depth, so draw order doesn't matter among them).
        _sprites.Begin(frame, _camera, SpriteBatchSettings.Default with { SortMode = SpriteSortMode.Texture });
        for (int x = 0; x < GridSize; x++)
        for (int z = 0; z < GridSize; z++)
        {
            var tex = IsPath(x, z) ? _stone : ((x * 7 + z * 13) % 5 == 0 ? _grassB : _grassA);
            _sprites.Draw(tex, new Vector3(x + 0.5f, 0, z + 0.5f), Vector2.One, SpriteFacing.Ground);
        }
        foreach (var (x, z) in _trees)
            _sprites.Draw(_tree, new Vector3(x + 0.5f, 0, z + 0.5f), new Vector2(1.2f, 1.8f), SpriteFacing.UprightBillboard, origin: new Vector2(0.5f, 0));

        float bob = _walkTime > 0 ? MathF.Abs(MathF.Sin(_walkTime * 12f)) * 0.06f : 0f;
        _sprites.Draw(_hero, _heroPos + new Vector3(0, bob, 0), new Vector2(0.75f, 1.125f), SpriteFacing.Billboard,
            origin: new Vector2(0.5f, 0), flipX: _heroFlip);
        _sprites.End(pass);

        // 3. Soft transparent sprites on top: shadows and the hover highlight (sorted, no depth writes).
        _sprites.Begin(frame, _camera, SpriteBatchSettings.Transparent);
        _sprites.Draw(_shadow, _heroPos + new Vector3(0, 0.01f, 0), new Vector2(0.7f, 0.35f), SpriteFacing.Ground);
        foreach (var (x, z) in _trees)
            _sprites.Draw(_shadow, new Vector3(x + 0.5f, 0.01f, z + 0.5f), new Vector2(1.1f, 0.55f), SpriteFacing.Ground);
        if (_showHover && _hovered is { } t)
        {
            float top = _blocks.HeightAt(t.X, t.Z) + 0.02f;
            _sprites.Draw(_white, new Vector3(t.X + 0.5f, top, t.Z + 0.5f), Vector2.One, SpriteFacing.Ground,
                tint: new Color(1f, 0.85f, 0.2f, 0.35f));
        }
        _sprites.End(pass);
    }

    /// <summary>The sandbox's settings in the editor's Game panel.</summary>
    public void DrawEditorPanel()
    {
        ImGui.SeparatorText("Camera");
        int mode = _mode;
        if (ImGui.Combo("Mode", ref mode, ModeNames, ModeNames.Length)) ApplyMode(mode);
        ImGui.SliderFloat("Zoom", ref _zoom, 4f, 40f, "%.1f");
        float yaw = _targetYaw;
        if (ImGui.DragFloat("Yaw", ref yaw, 0.5f, -720f, 720f, "%.0f°")) _targetYaw = _camera.Yaw = yaw;
        float pitch = _camera.Pitch;
        if (ImGui.SliderFloat("Pitch", ref pitch, 5f, 89f, "%.1f°")) _camera.Pitch = pitch;

        ImGui.SeparatorText("Hero");
        var pos = _heroPos;
        if (ImGui.DragFloat3("Position", ref pos, 0.05f)) _heroPos = pos with { Y = 0 };
        ImGui.SliderFloat("Speed", ref _heroSpeed, 0.5f, 12f, "%.1f");

        ImGui.SeparatorText("World");
        ImGui.TextUnformatted($"Blocks: {_blocks.Count}   Trees: {_trees.Count}");
        if (ImGui.Button("Clear blocks")) _blocks.Clear();
        ImGui.SameLine();
        if (ImGui.Button("Rebuild town")) BuildWorld();
        ImGui.Checkbox("Highlight hovered tile", ref _showHover);
        ImGui.TextUnformatted(_hovered is { } h ? $"Hovered tile: {h.X}, {h.Z}" : "Hovered tile: none");

        ImGui.SeparatorText("Rendering");
        var c = new Vector3(ClearColor.R, ClearColor.G, ClearColor.B);
        if (ImGui.ColorEdit3("Background", ref c, ImGuiColorEditFlags.Float)) ClearColor = new Color(c.X, c.Y, c.Z);
        ImGui.TextUnformatted($"Sprite draw calls (last batch): {_sprites.LastDrawCalls}");
    }

    public override void Dispose()
    {
        _sprites?.Dispose();
        _blocks?.Dispose();
        foreach (var t in new[] { _grassA, _grassB, _stone, _tree, _shadow, _hero, _white }) t?.Dispose();
        base.Dispose();
    }
}
