using System.Numerics;

namespace Ephir.Scenes;

/// <summary>
/// Position, rotation and scale of an entity, relative to its parent. Y is up; the ground is the XZ plane.
/// Rotation is edited as Euler angles in degrees (Y = turn left/right, X = tilt, Z = roll).
/// </summary>
[ComponentMenu("Transform")]
public sealed class Transform : Component
{
    Vector3 _euler;
    Quaternion _rotation = Quaternion.Identity;

    [Label("Position")] public Vector3 LocalPosition { get; set; }

    [Label("Rotation"), Tooltip("Degrees around Y (turn), X (tilt) and Z (roll).")]
    public Vector3 LocalEulerAngles
    {
        get => _euler;
        set
        {
            _euler = value;
            _rotation = EulerToQuaternion(value);
        }
    }

    [Label("Scale")] public Vector3 LocalScale { get; set; } = Vector3.One;

    [NotSerialized]
    public Quaternion LocalRotation
    {
        get => _rotation;
        set
        {
            _rotation = Quaternion.Normalize(value);
            _euler = QuaternionToEuler(_rotation);
        }
    }

    public Matrix4x4 LocalMatrix =>
        Matrix4x4.CreateScale(LocalScale) * Matrix4x4.CreateFromQuaternion(_rotation) * Matrix4x4.CreateTranslation(LocalPosition);

    public Matrix4x4 WorldMatrix => Entity.Parent is { } p ? LocalMatrix * p.Transform.WorldMatrix : LocalMatrix;

    [NotSerialized]
    public Vector3 Position
    {
        get => WorldMatrix.Translation;
        set
        {
            if (Entity.Parent is { } p && Matrix4x4.Invert(p.Transform.WorldMatrix, out var inv))
                LocalPosition = Vector3.Transform(value, inv);
            else
                LocalPosition = value;
        }
    }

    [NotSerialized]
    public Quaternion Rotation
    {
        // Hamilton order: (a * b) rotates by b first, then a.
        get => Entity.Parent is { } p ? p.Transform.Rotation * _rotation : _rotation;
        set => LocalRotation = Entity.Parent is { } p ? Quaternion.Inverse(p.Transform.Rotation) * value : value;
    }

    public Vector3 Forward => Vector3.Transform(-Vector3.UnitZ, Rotation);
    public Vector3 Right => Vector3.Transform(Vector3.UnitX, Rotation);
    public Vector3 Up => Vector3.Transform(Vector3.UnitY, Rotation);

    /// <summary>World-space scale (ignoring rotation skew).</summary>
    public Vector3 LossyScale => Entity.Parent is { } p ? LocalScale * p.Transform.LossyScale : LocalScale;

    internal void SetWorldMatrix(Matrix4x4 world)
    {
        var local = world;
        if (Entity.Parent is { } p && Matrix4x4.Invert(p.Transform.WorldMatrix, out var inv)) local = world * inv;
        if (!Matrix4x4.Decompose(local, out var scale, out var rotation, out var translation)) return;
        LocalPosition = translation;
        LocalScale = scale;
        // Keep the current Euler angles when the rotation didn't actually change (avoids 180°-flip surprises).
        if (MathF.Abs(Quaternion.Dot(Quaternion.Normalize(rotation), _rotation)) < 0.99999f) LocalRotation = rotation;
    }

    public static Quaternion EulerToQuaternion(Vector3 degrees)
    {
        const float r = MathF.PI / 180f;
        return Quaternion.CreateFromYawPitchRoll(degrees.Y * r, degrees.X * r, degrees.Z * r);
    }

    public static Vector3 QuaternionToEuler(Quaternion q)
    {
        const float d = 180f / MathF.PI;
        float sinPitch = 2f * (q.W * q.X - q.Y * q.Z);
        float pitch = MathF.Abs(sinPitch) >= 1f ? MathF.CopySign(MathF.PI / 2f, sinPitch) : MathF.Asin(sinPitch);
        float yaw = MathF.Atan2(2f * (q.W * q.Y + q.X * q.Z), 1f - 2f * (q.X * q.X + q.Y * q.Y));
        float roll = MathF.Atan2(2f * (q.W * q.Z + q.X * q.Y), 1f - 2f * (q.X * q.X + q.Z * q.Z));
        return new Vector3(pitch * d, yaw * d, roll * d);
    }
}
