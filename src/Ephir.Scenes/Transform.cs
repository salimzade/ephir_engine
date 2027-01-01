using System.Numerics;
using Ephir.Graphics;

namespace Ephir.Scenes;

/// <summary>
/// Position, rotation and scale of an entity, relative to its parent. Y is up; the ground is the XZ plane.
/// Rotation is edited as Euler angles in degrees (Y = turn left/right, X = tilt, Z = roll).
/// </summary>
[ComponentMenu("Transform")]
public sealed class Transform : Component
{
    Vector3 _position, _euler, _scale = Vector3.One;
    Quaternion _rotation = Quaternion.Identity;
    bool _eulerChanged; // the angles are worked out when asked for: animated bones turn every frame

    // The matrices are kept until something they are made of changes. A parent's version tells its children that it moved.
    Matrix4x4 _local, _world;
    bool _localChanged = true, _worldChanged = true;
    Transform? _worldParent;
    int _worldParentVersion, _worldVersion;

    void Changed() => _localChanged = _worldChanged = true;

    /// <summary>
    /// Where the editor shows the entity while it previews an animation, instead of where it is. The values that are
    /// edited and saved stay as they are.
    /// </summary>
    internal NodePose? Preview
    {
        get;
        set
        {
            if (field is null && value is null) return;
            field = value;
            Changed();
        }
    }

    [Label("Position")]
    public Vector3 LocalPosition
    {
        get => _position;
        set
        {
            if (value != _position) Changed();
            _position = value;
        }
    }

    [Label("Rotation"), Tooltip("Degrees around Y (turn), X (tilt) and Z (roll).")]
    public Vector3 LocalEulerAngles
    {
        get
        {
            if (_eulerChanged) _euler = QuaternionToEuler(_rotation);
            _eulerChanged = false;
            return _euler;
        }
        set
        {
            _euler = value;
            _eulerChanged = false;
            _rotation = EulerToQuaternion(value);
            Changed();
        }
    }

    [Label("Scale")]
    public Vector3 LocalScale
    {
        get => _scale;
        set
        {
            if (value != _scale) Changed();
            _scale = value;
        }
    }

    [NotSerialized]
    public Quaternion LocalRotation
    {
        get => _rotation;
        set
        {
            _rotation = Quaternion.Normalize(value);
            _eulerChanged = true;
            Changed();
        }
    }

    public Matrix4x4 LocalMatrix
    {
        get
        {
            if (!_localChanged) return _local;
            _local = (Preview ?? new NodePose(_position, _rotation, _scale)).Matrix;
            _localChanged = false;
            return _local;
        }
    }

    public Matrix4x4 WorldMatrix
    {
        get
        {
            RefreshWorld();
            return _world;
        }
    }

    /// <summary>Brings <see cref="_world"/> up to date and returns its version, which changes whenever the matrix does.</summary>
    int RefreshWorld()
    {
        var parent = Entity.Parent?.Transform;
        int parentVersion = parent?.RefreshWorld() ?? 0;
        if (!_worldChanged && parent == _worldParent && parentVersion == _worldParentVersion) return _worldVersion;
        _world = parent is null ? LocalMatrix : LocalMatrix * parent._world;
        (_worldChanged, _worldParent, _worldParentVersion) = (false, parent, parentVersion);
        return ++_worldVersion;
    }

    [NotSerialized]
    public Vector3 Position
    {
        get => Entity.Parent is null ? _position : WorldMatrix.Translation;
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
