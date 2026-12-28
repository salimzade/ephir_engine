using System.Numerics;
using Ephir;
using Ephir.Graphics;
using Ephir.Scenes;
using Ephir.Scenes.Components;
using Ephir.Scenes.Rendering;

namespace Ephir.Sandbox;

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

        // "Move" is WASD, the arrow keys, the left stick or the d-pad (see Assets/Input.json).
        var input = Input.Axis2D("Move");
        var move = forward * input.Y + right * input.X;

        var bodyTransform = Body?.Transform;
        if (move == Vector3.Zero)
        {
            _walkTime = 0;
            if (bodyTransform is not null) bodyTransform.LocalPosition = bodyTransform.LocalPosition with { Y = 0 };
            return;
        }

        move *= Speed * time.DeltaTime; // a half-tilted stick walks at half speed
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
