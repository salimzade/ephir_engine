using System.Numerics;
using Ephir.Graphics;

namespace Ephir.Scenes.Components;

/// <summary>
/// The view the game is seen through. The camera looks at its entity's position from <see cref="Distance"/> away,
/// turned by <see cref="Yaw"/> and tilted by <see cref="Pitch"/>. The first active camera in the scene is the main one.
/// It starts flat (2D, the XY plane); <see cref="ApplyStyle"/> sets it up for top-down, isometric or 3D games.
/// </summary>
[ComponentMenu("Rendering/Camera")]
public sealed class SceneCamera : Component
{
    readonly Camera _camera = new();

    public CameraProjection Projection = CameraProjection.Orthographic;

    [Range(-360, 360), Tooltip("Turn around the vertical axis, in degrees. 45 gives the classic isometric diamond.")]
    public float Yaw;

    [Range(0, 89), Tooltip("Tilt down, in degrees. 0 = 2D (the XY plane), 30 = 2:1 pixel-art isometric, 35.26 = true isometric.")]
    public float Pitch;

    [Tooltip("Height of the view in world units (orthographic).")]
    public float OrthoSize = 10f;

    [Tooltip("Distance from the camera to the entity it looks at.")]
    public float Distance = 100f;

    [Range(10, 120)] public float FieldOfView = 60f;
    public float Near = 0.1f;
    public float Far = 1000f;

    [Tooltip("Color behind everything.")]
    public Color Background = Color.FromSrgb(28, 32, 48);

    [Tooltip("How far a full-strength shake moves the view, in world units.")]
    [Range(0f, 2f)] public float ShakeDistance = 0.35f;

    [Tooltip("How far a full-strength shake turns the view, in degrees.")]
    [Range(0f, 15f)] public float ShakeAngle = 1.5f;

    [Tooltip("How fast the shake jitters.")]
    [Range(1f, 60f)] public float ShakeFrequency = 22f;

    [Tooltip("How much shake fades per second (1 = a full-strength shake calms down in a second).")]
    [Range(0.1f, 10f)] public float ShakeRecovery = 1.6f;

    float _shakeTime;

    /// <summary>Current shake strength, 0..1. The view moves by its square, so small shakes stay subtle.</summary>
    public float Trauma { get; private set; }

    /// <summary>
    /// Shakes the view (play mode). Amounts add up and are capped at 1: 0.2 for a hit, 0.5 for an explosion, 1 for an earthquake.
    /// From any script: <c>Scene.MainCamera?.Shake(0.3f)</c>.
    /// </summary>
    public void Shake(float amount) => Trauma = Math.Clamp(Trauma + amount, 0f, 1f);

    /// <summary>Stops shaking at once.</summary>
    public void StopShake() => Trauma = 0f;

    protected internal override void Update(GameTime time)
    {
        _shakeTime += time.DeltaTime;
        Trauma = MathF.Max(0f, Trauma - ShakeRecovery * time.DeltaTime);
    }

    /// <summary>Smooth noise in -1..1 from a few sine waves at unrelated rates.</summary>
    static float Noise(float t, float seed) =>
        MathF.Sin(t * 1.00f + seed) * 0.5f + MathF.Sin(t * 2.31f + seed * 1.7f) * 0.3f + MathF.Sin(t * 4.13f + seed * 2.9f) * 0.2f;

    /// <summary>A camera with this component's settings, looking at the entity's current position.</summary>
    public Camera Camera
    {
        get
        {
            CopyTo(_camera);
            return _camera;
        }
    }

    /// <summary>The projection, angles and size a <see cref="GameStyle"/> starts with. The rest stays as it is.</summary>
    public SceneCamera ApplyStyle(GameStyle style)
    {
        var c = Camera.ForStyle(style);
        (Projection, Yaw, Pitch, OrthoSize, Distance, FieldOfView) = (c.Projection, c.Yaw, c.Pitch, c.OrthoSize, c.Distance, c.FieldOfView);
        return this;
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

        if (Trauma > 0f && Scene.IsPlaying)
        {
            float strength = Trauma * Trauma;
            float t = _shakeTime * ShakeFrequency;
            var right = camera.Right;
            var up = camera.Up;
            camera.Target += (right * Noise(t, 1.3f) + up * Noise(t, 7.9f)) * (ShakeDistance * strength);
            camera.Yaw += Noise(t, 4.2f) * ShakeAngle * strength;
        }
    }

    /// <summary>The point the camera looks at.</summary>
    public Vector3 Target => Transform.Position;
}
