using System.Numerics;
using Ephir;
using Ephir.Graphics;
using Ephir.Physics;
using Ephir.Render2D;
using Ephir.Scenes;
using Ephir.Scenes.Animation;
using Ephir.Scenes.Components;
using Ephir.Scenes.Rendering;
using Ephir.Scenes.Navigation;
using Ephir.Scenes.Saving;
using Ephir.Scenes.Ui;

namespace Ephir.Sandbox;

/// <summary>
/// Left click raises a block on the hovered tile, right click lowers it. New blocks become children of this entity.
/// The hovered tile comes from a physics raycast; tiles where a rigidbody stands (the hero) can't be built on.
/// </summary>
[ComponentMenu("Town/Block Builder")]
public sealed class BlockBuilder : Component, IRenderer, ISaveable
{
    [Range(1, 8)] public int MaxHeight = 4;
    public bool HighlightHoveredTile = true;
    [Asset(".png")] public string Highlight = "Sprites/highlight.png";
    public Color HighlightColor = new(1f, 0.85f, 0.2f, 0.6f);
    [Tooltip("Spawned where a block is raised (a one-shot particle prefab).")]
    public Prefab? BuildEffect = new("Prefabs/Dust.prefab");
    [Tooltip("Spawned where a block is lowered or removed.")]
    public Prefab? DemolishEffect = new("Prefabs/Debris.prefab");

    (int X, int Z)? _hovered;
    float _hoverTop;
    int _navDirtyFrames;

    protected override void Update(GameTime time)
    {
        if (_navDirtyFrames > 0)
        {
            // Walls changed: villagers and the pet find new paths. Twice, since removed blocks go at the end of the frame.
            _navDirtyFrames--;
            foreach (var nav in Scene.FindComponents<NavGrid>()) nav.MarkDirty();
        }
        _hovered = null;
        if (UiCanvas.IsPointerOverUi(Scene)) return; // clicks on menus and the HUD aren't for the world
        if (MouseRay() is not { } ray) return;
        var grid = TownGrid.Build(Scene);

        // Blocks and the ground both have colliders: the ray finds whichever is in front.
        if (!Physics.Raycast(ray, out var hit)) return;
        if (hit.Entity.GetComponent<BlockStack>() is { } hitBlock) _hovered = hitBlock.Cell;
        else
        {
            var cell = ((int)MathF.Floor(hit.Point.X), (int)MathF.Floor(hit.Point.Z));
            if (hit.Point.Y < 0.05f && grid.OnGround(cell.Item1, cell.Item2)) _hovered = cell;
        }
        if (_hovered is not { } tile) return;

        grid.Blocks.TryGetValue(tile, out var stack);
        _hoverTop = stack?.Height ?? 0;

        if (Input.Action("Build").Pressed && !grid.Obstacles.Contains(tile) && !IsKeptClear(tile))
        {
            _navDirtyFrames = 2;
            if (stack is null)
            {
                var e = Scene.CreateEntity($"Block {tile.X},{tile.Z}", Entity);
                e.Transform.Position = new Vector3(tile.X, 0, tile.Z);
                e.AddComponent<BoxCollider>();
                Grow(e.AddComponent<BlockStack>(), 0f, 1f);
                Spawn(BuildEffect, tile, 0f);
                BuildSound(tile, 1);
                PopUp("+1", tile, 1f);
            }
            else if (stack.Height < MaxHeight)
            {
                Spawn(BuildEffect, tile, stack.Height);
                BuildSound(tile, stack.Height + 1);
                stack.Height++;
                Grow(stack, stack.Height - 1, stack.Height);
                PopUp("+1", tile, stack.Height);
            }
        }
        if (Input.Action("Demolish").Pressed && stack is not null)
        {
            _navDirtyFrames = 2;
            Spawn(DemolishEffect, tile, stack.Height - 0.5f);
            if (Input.UsingGamepad) Input.LastGamepad?.Vibrate(0.6f, 0.2f, 0.18f); // a heavy thud in the hand
            PlaySound("Sounds/demolish.wav", 0.8f, position: new Vector3(tile.X + 0.5f, stack.Height - 0.5f, tile.Z + 0.5f));
            ShakeCamera(stack.Height > 1 ? 0.25f : 0.35f);
            if (stack.Height > 1)
            {
                stack.Height--;
                Grow(stack, stack.Height + 1, stack.Height, Ease.OutBounce);
            }
            else Destroy(stack.Entity);
        }
    }

    /// <summary>Animates the drawn height (the collider changes at once): new blocks pop up with an overshoot.</summary>
    static void Grow(BlockStack stack, float from, float to, Ease ease = Ease.OutBack)
    {
        Tween.KillAll(stack.Entity);
        Tween.Value(stack, from, to, 0.35f, h => stack.ShownHeight = h)
            .WithEase(ease)
            .OnComplete(() => stack.ShownHeight = float.NaN);
    }

    /// <summary>The knock of a new block, a step higher in pitch for each level.</summary>
    void BuildSound((int X, int Z) tile, int level)
    {
        var voice = PlaySound("Sounds/build.wav", 0.8f, position: new Vector3(tile.X + 0.5f, level - 0.5f, tile.Z + 0.5f));
        if (voice is not null) voice.Pitch *= MathF.Pow(2f, (level - 1) * 2 / 12f); // whole tones up
    }

    /// <summary>Floating text that rises and fades above a tile, like a damage number.</summary>
    void PopUp(string text, (int X, int Z) tile, float y)
    {
        var e = Scene.CreateEntity("PopUp");
        e.Transform.Position = new Vector3(tile.X + 0.5f, y + 0.2f, tile.Z + 0.5f);
        var label = e.AddComponent<TextRenderer>();
        label.Text = text;
        label.Size = 0.45f;
        label.Color = Color.FromSrgb(255, 217, 77);
        label.AlwaysOnTop = true;
        Tween.MoveBy(e.Transform, new Vector3(0, 0.9f, 0), 0.8f).WithEase(Ease.OutCubic);
        Tween.Value(label, 1f, 0f, 0.35f, a =>
            {
                label.Color = label.Color with { A = a };
                label.OutlineColor = label.OutlineColor with { A = 0.85f * a };
            })
            .WithDelay(0.45f)
            .OnComplete(() => Scene.Destroy(e));
    }

    void Spawn(Prefab? effect, (int X, int Z) tile, float y)
    {
        if (effect is not null) Instantiate(effect, new Vector3(tile.X + 0.5f, y, tile.Z + 0.5f));
    }

    /// <summary>True when a rigidbody (the hero, a crate) stands on the tile: building there would trap it.</summary>
    bool IsKeptClear((int X, int Z) tile)
    {
        var center = new Vector3(tile.X + 0.5f, 0.5f + _hoverTop, tile.Z + 0.5f);
        foreach (var c in Physics.OverlapBox(center, new Vector3(0.9f, 0.9f, 0.9f)))
            if (c.AttachedRigidbody is not null) return true;
        return false;
    }

    public void Render(RenderContext ctx)
    {
        if (!HighlightHoveredTile || !Scene.IsPlaying || ctx.IsEditorView || _hovered is not { } t) return;
        var tex = ctx.Textures.Get(Highlight) ?? ctx.Textures.White;
        ctx.DrawTransparentSprite(tex, new Vector3(t.X + 0.5f, _hoverTop + 0.02f, t.Z + 0.5f), Vector2.One, SpriteFacing.Ground, HighlightColor);
    }

    // Saves: every column of blocks under this builder, as [x, z, height, r, g, b, a].
    public void OnSave(SaveData data)
    {
        var blocks = new List<float[]>();
        foreach (var child in Entity.Children)
            if (child.GetComponent<BlockStack>() is { } s)
                blocks.Add([s.Cell.X, s.Cell.Z, s.Height, s.Tint.R, s.Tint.G, s.Tint.B, s.Tint.A]);
        data.Set("blocks", blocks);
    }

    public void OnLoad(SaveData data)
    {
        if (data.Get<List<float[]>?>("blocks", null) is not { } blocks) return;
        foreach (var child in Entity.Children.ToArray())
            if (child.GetComponent<BlockStack>() is not null) Scene.Destroy(child);
        foreach (var b in blocks)
        {
            if (b.Length < 3) continue;
            var e = Scene.CreateEntity($"Block {(int)b[0]},{(int)b[1]}", Entity);
            e.Transform.Position = new Vector3(b[0], 0, b[1]);
            e.AddComponent<BoxCollider>();
            var stack = e.AddComponent<BlockStack>();
            stack.Height = (int)b[2];
            if (b.Length >= 7) stack.Tint = new Color(b[3], b[4], b[5], b[6]);
        }
        _navDirtyFrames = 2;
    }
}
