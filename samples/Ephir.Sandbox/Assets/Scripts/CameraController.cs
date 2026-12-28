using System.Numerics;
using Ephir;
using Ephir.Graphics;
using Ephir.Scenes;
using Ephir.Scenes.Components;
using Ephir.Scenes.Rendering;

namespace Ephir.Sandbox;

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
        if (Input.Action("CameraStyle").Pressed)
        {
            Style = (CameraStyle)(((int)Style + 1) % 3);
            Log.Info($"Camera: {Members.Nicify(Style.ToString())}");
        }
        if (Input.Action("TurnLeft").Pressed) _targetYaw -= 90f;
        if (Input.Action("TurnRight").Pressed) _targetYaw += 90f;
        if (Input.Axis("Zoom") is var zoom and not 0) Zoom = Math.Clamp(Zoom * MathF.Pow(0.88f, zoom), 4f, 40f);
        cam.Yaw += (_targetYaw - cam.Yaw) * (1f - MathF.Exp(-12f * dt));
        Apply();

        if (Follow is not null)
            Transform.Position = Vector3.Lerp(Transform.Position, Follow.Transform.Position, 1f - MathF.Exp(-FollowSharpness * dt));
    }
}
