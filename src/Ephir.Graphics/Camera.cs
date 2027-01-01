using System.Numerics;

namespace Ephir.Graphics;

public enum CameraProjection { Perspective, Orthographic }

public enum IsometricStyle
{
    /// <summary>Pitch 30°: ground tiles come out exactly twice as wide as tall. The classic pixel-art look.</summary>
    TwoToOne,
    /// <summary>Pitch ≈35.26°: the three world axes appear equally foreshortened (mathematically true isometric).</summary>
    True,
}

/// <summary>
/// An orbit camera looking at <see cref="Target"/>. The same camera covers 2D (orthographic, pitch 0),
/// isometric (orthographic, yaw 45°, pitch 30° or 35.26°) and 3D (perspective).
/// World space is right-handed with Y up; the ground is the XZ plane.
/// </summary>
public sealed class Camera
{
    public const float TwoToOnePitch = 30f;
    public static readonly float TrueIsometricPitch = MathF.Atan(1f / MathF.Sqrt(2f)) * 180f / MathF.PI;

    public Vector3 Target { get; set; }
    /// <summary>Rotation around the vertical axis, in degrees.</summary>
    public float Yaw { get; set; }
    /// <summary>Angle looking down at the target, in degrees (0 = straight ahead, 90 = straight down).</summary>
    public float Pitch { get; set; }
    /// <summary>Distance from target. For orthographic cameras it only affects clipping, not size.</summary>
    public float Distance { get; set; } = 50f;

    public CameraProjection Projection { get; set; } = CameraProjection.Perspective;
    /// <summary>Vertical field of view in degrees (perspective only).</summary>
    public float FieldOfView { get; set; } = 60f;
    /// <summary>World units visible from the bottom to the top of the screen (orthographic only).</summary>
    public float OrthoSize { get; set; } = 10f;
    /// <summary>
    /// Moves the picture by parts of its size (x right, y up; 2 is all of it) without turning the camera. The renderer uses
    /// it to smooth edges over several frames, and sets it back to 0.
    /// </summary>
    public Vector2 Shift { get; set; }
    public float Near { get; set; } = 0.1f;
    public float Far { get; set; } = 1000f;

    /// <summary>A 2D camera: looks straight down -Z at the XY plane, Y up.</summary>
    public static Camera Orthographic2D(Vector2 center, float viewHeight) => new()
    {
        Target = new Vector3(center, 0),
        Projection = CameraProjection.Orthographic,
        OrthoSize = viewHeight,
    };

    /// <summary>An isometric camera looking at a point on the ground.</summary>
    public static Camera Isometric(Vector3 target, float viewHeight, IsometricStyle style = IsometricStyle.TwoToOne) => new()
    {
        Target = target,
        Yaw = 45f,
        Pitch = style == IsometricStyle.True ? TrueIsometricPitch : TwoToOnePitch,
        Distance = 100f,
        Projection = CameraProjection.Orthographic,
        OrthoSize = viewHeight,
    };

    /// <summary>The camera a <see cref="GameStyle"/> starts with, looking at <paramref name="target"/>.</summary>
    public static Camera ForStyle(GameStyle style, Vector3 target = default)
    {
        var camera = style switch
        {
            GameStyle.SideView => Orthographic2D(new Vector2(target.X, target.Y), 10f),
            GameStyle.TopDown => Orthographic2D(new Vector2(target.X, target.Y), 12f),
            GameStyle.Isometric => Isometric(target, 12f),
            _ => Perspective(target, 14f, yaw: 30f, pitch: 25f),
        };
        if (camera.Projection == CameraProjection.Orthographic) camera.Distance = 100f;
        return camera;
    }

    public static Camera Perspective(Vector3 target, float distance, float yaw = 45f, float pitch = 35f, float fov = 60f) => new()
    {
        Target = target,
        Distance = distance,
        Yaw = yaw,
        Pitch = pitch,
        FieldOfView = fov,
        Projection = CameraProjection.Perspective,
    };

    /// <summary>Unit vector from the camera towards the target.</summary>
    public Vector3 Forward
    {
        get
        {
            float yaw = Rad(Yaw), pitch = Rad(Math.Clamp(Pitch, -89.9f, 89.9f));
            return new Vector3(-MathF.Cos(pitch) * MathF.Sin(yaw), -MathF.Sin(pitch), -MathF.Cos(pitch) * MathF.Cos(yaw));
        }
    }

    public Vector3 Right => Vector3.Normalize(Vector3.Cross(Forward, Vector3.UnitY));
    public Vector3 Up => Vector3.Cross(Right, Forward);
    public Vector3 Position => Target - Forward * Distance;

    public Matrix4x4 View => Matrix4x4.CreateLookAt(Position, Target, Vector3.UnitY);

    public Matrix4x4 ProjectionMatrix(float aspect)
    {
        if (Projection == CameraProjection.Orthographic)
        {
            var m = Matrix4x4.CreateOrthographic(OrthoSize * aspect, OrthoSize, Near, Far);
            (m.M41, m.M42) = (m.M41 + Shift.X, m.M42 + Shift.Y);
            return m;
        }
        var p = Matrix4x4.CreatePerspectiveFieldOfView(Rad(FieldOfView), aspect, Near, Far);
        (p.M31, p.M32) = (p.M31 - Shift.X, p.M32 - Shift.Y); // w is -z
        return p;
    }

    /// <summary>World → clip space. Upload as-is; in WGSL write <c>view_proj * vec4(pos, 1.0)</c>.</summary>
    public Matrix4x4 ViewProjection(float aspect) => View * ProjectionMatrix(aspect);

    /// <summary>The ray from the camera through a pixel (origin top-left), for picking.</summary>
    public Ray ScreenPointToRay(Vector2 pixel, int screenWidth, int screenHeight)
    {
        float x = 2f * pixel.X / screenWidth - 1f;
        float y = 1f - 2f * pixel.Y / screenHeight;
        Matrix4x4.Invert(ViewProjection((float)screenWidth / screenHeight), out var inv);
        var near = Unproject(new Vector4(x, y, 0f, 1f), inv);
        var far = Unproject(new Vector4(x, y, 1f, 1f), inv);
        return new Ray(near, Vector3.Normalize(far - near));
    }

    /// <summary>World position → pixel (origin top-left). Z is depth (0 = near plane, 1 = far plane).</summary>
    public Vector3 WorldToScreen(Vector3 world, int screenWidth, int screenHeight)
    {
        var clip = Vector4.Transform(new Vector4(world, 1f), ViewProjection((float)screenWidth / screenHeight));
        var ndc = new Vector3(clip.X, clip.Y, clip.Z) / clip.W;
        return new Vector3((ndc.X + 1f) * 0.5f * screenWidth, (1f - ndc.Y) * 0.5f * screenHeight, ndc.Z);
    }

    static Vector3 Unproject(Vector4 ndc, Matrix4x4 inverseViewProjection)
    {
        var p = Vector4.Transform(ndc, inverseViewProjection);
        return new Vector3(p.X, p.Y, p.Z) / p.W;
    }

    static float Rad(float degrees) => degrees * MathF.PI / 180f;
}
