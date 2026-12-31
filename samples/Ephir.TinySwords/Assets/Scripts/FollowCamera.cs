using System.Numerics;
using Ephir;
using Ephir.Scenes;
using Ephir.Scenes.Components;

namespace Ephir.TinySwords;

/// <summary>Follows the hero without showing much beyond the map. The mouse wheel zooms.</summary>
[ComponentMenu("Tiny Swords/Follow Camera")]
public sealed class FollowCamera : Component
{
    public Entity? Follow;
    [Range(1f, 20f)] public float Sharpness = 6f;
    public Vector2 ZoomLimits = new(7f, 16f);

    protected override void Update(GameTime time)
    {
        if (Follow is null || GetComponent<SceneCamera>() is not { } camera) return;
        if (Input.Axis("Zoom") is var zoom and not 0) camera.OrthoSize = Math.Clamp(camera.OrthoSize * MathF.Pow(0.9f, zoom), ZoomLimits.X, ZoomLimits.Y);

        var goal = Follow.Transform.Position.Xy();
        if (Scene.FindComponent<TileMap>() is { } map && Game.Viewport.Size is { Y: > 1 } view)
        {
            var half = new Vector2(camera.OrthoSize * view.X / view.Y, camera.OrthoSize) / 2;
            var size = new Vector2(map.Width, map.Height);
            var low = Vector2.Min(half, size / 2);
            goal = map.Transform.Position.Xy() + Vector2.Clamp(goal - map.Transform.Position.Xy(), low, size - low);
        }
        var here = Transform.Position.Xy();
        Transform.Position = new Vector3(Vector2.Lerp(here, goal, 1 - MathF.Exp(-Sharpness * time.UnscaledDeltaTime)), 0);
    }
}
