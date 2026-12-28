using System.Numerics;
using Ephir.Graphics;

namespace Ephir.Scenes.Components;

/// <summary>
/// The view the game is seen through. The camera looks at its entity's position from <see cref="Distance"/> away,
/// turned by <see cref="Yaw"/> and tilted by <see cref="Pitch"/>. The first active camera in the scene is the main one.
/// </summary>
[ComponentMenu("Rendering/Camera")]
public sealed class SceneCamera : Component
{
    readonly Camera _camera = new();

    public CameraProjection Projection = CameraProjection.Orthographic;

    [Range(-360, 360), Tooltip("Turn around the vertical axis, in degrees. 45 gives the classic isometric diamond.")]
    public float Yaw = 45f;

    [Range(1, 89), Tooltip("Tilt down, in degrees. 30 = 2:1 pixel-art isometric, 35.26 = true isometric.")]
    public float Pitch = Camera.TwoToOnePitch;

    [Tooltip("Height of the view in world units (orthographic).")]
    public float OrthoSize = 12f;

    [Tooltip("Distance from the camera to the entity it looks at.")]
    public float Distance = 100f;

    [Range(10, 120)] public float FieldOfView = 60f;
    public float Near = 0.1f;
    public float Far = 1000f;

    [Tooltip("Color behind everything.")]
    public Color Background = Color.FromSrgb(28, 32, 48);

    /// <summary>A camera with this component's settings, looking at the entity's current position.</summary>
    public Camera Camera
    {
        get
        {
            CopyTo(_camera);
            return _camera;
        }
    }

    public void CopyTo(Camera camera)
    {
        camera.Target = Transform.Position;
        camera.Projection = Projection;
        camera.Yaw = Yaw;
        camera.Pitch = Pitch;
        camera.OrthoSize = MathF.Max(0.01f, OrthoSize);
        camera.Distance = MathF.Max(0.01f, Distance);
        camera.FieldOfView = Math.Clamp(FieldOfView, 1f, 179f);
        camera.Near = MathF.Max(0.001f, Near);
        camera.Far = MathF.Max(camera.Near + 0.01f, Far);
    }

    /// <summary>The point the camera looks at.</summary>
    public Vector3 Target => Transform.Position;
}
