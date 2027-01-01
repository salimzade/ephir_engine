using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Ephir.Graphics;

/// <summary>Which joints move a vertex (indices into <see cref="ModelSkin.Joints"/>) and how much: the weights add up to 1.</summary>
[StructLayout(LayoutKind.Sequential)]
public struct SkinVertex : IVertex
{
    public ushort Joint0, Joint1, Joint2, Joint3;
    /// <summary>65535 is 1.</summary>
    public ushort Weight0, Weight1, Weight2, Weight3;

    public const int Size = 16;

    public static VertexLayout Layout { get; } = new(Size,
    [
        new(12, VertexFormat.Uint16x4, 0),
        new(13, VertexFormat.Unorm16x4, 8),
    ]);

    /// <summary>Keeps the four strongest influences and makes them add up to exactly 1. Without any, the first joint moves the vertex.</summary>
    public static SkinVertex Create(ReadOnlySpan<int> joints, ReadOnlySpan<float> weights)
    {
        Span<int> best = stackalloc int[4];
        int count = 0;
        float sum = 0;
        for (; count < 4; count++)
        {
            int strongest = -1;
            for (int i = 0; i < weights.Length; i++)
                if (weights[i] > 0 && !best[..count].Contains(i) && (strongest < 0 || weights[i] > weights[strongest])) strongest = i;
            if (strongest < 0) break;
            best[count] = strongest;
            sum += weights[strongest];
        }
        if (count == 0) return new SkinVertex { Joint0 = (ushort)(joints.Length > 0 ? joints[0] : 0), Weight0 = ushort.MaxValue };

        var v = new SkinVertex();
        var j = MemoryMarshal.CreateSpan(ref v.Joint0, 4);
        var w = MemoryMarshal.CreateSpan(ref v.Weight0, 4);
        int left = ushort.MaxValue;
        for (int i = count - 1; i > 0; i--)
        {
            j[i] = (ushort)joints[best[i]];
            w[i] = (ushort)MathF.Round(weights[best[i]] / sum * ushort.MaxValue);
            left -= w[i];
        }
        j[0] = (ushort)joints[best[0]];
        w[0] = (ushort)left; // what rounding lost goes to the strongest, which hides it best
        return v;
    }

    public readonly (int Joint, float Weight) this[int i] => i switch
    {
        0 => (Joint0, Weight0 / 65535f),
        1 => (Joint1, Weight1 / 65535f),
        2 => (Joint2, Weight2 / 65535f),
        _ => (Joint3, Weight3 / 65535f),
    };
}

/// <summary>The bones of a skinned mesh: nodes of the model that its vertices follow.</summary>
public sealed class ModelSkin
{
    public string Name { get; init; } = "";
    /// <summary>Indices into <see cref="ModelData.Nodes"/>.</summary>
    public int[] Joints { get; init; } = [];
    /// <summary>For each joint, from the mesh as it was modeled to the joint's own space.</summary>
    public Matrix4x4[] InverseBinds { get; init; } = [];

    /// <summary>A box around the vertices that a joint moves, in the joint's space.</summary>
    public readonly record struct JointBox(int Joint, Vector3 Min, Vector3 Max);

    readonly ConcurrentDictionary<MeshData, JointBox[]> _boxes = [];

    /// <summary>
    /// A box for every joint that moves something of <paramref name="mesh"/>. In any pose the mesh is inside these boxes
    /// taken together, each moved by its joint.
    /// </summary>
    public JointBox[] Boxes(MeshData mesh) => _boxes.GetOrAdd(mesh, static (mesh, skin) =>
    {
        var boxes = new Dictionary<int, JointBox>();
        foreach (var part in mesh.Parts)
        {
            if (part.Skin is null) continue;
            for (int i = 0; i < part.Skin.Length; i++)
            for (int k = 0; k < 4; k++)
            {
                var (joint, weight) = part.Skin[i][k];
                if (weight <= 0 || joint >= skin.Joints.Length) continue;
                var p = Vector3.Transform(part.Vertices[i].Position, skin.InverseBinds[joint]);
                boxes[joint] = boxes.TryGetValue(joint, out var b)
                    ? new JointBox(joint, Vector3.Min(b.Min, p), Vector3.Max(b.Max, p))
                    : new JointBox(joint, p, p);
            }
        }
        return [.. boxes.Values];
    }, this);
}

/// <summary>A node's transform relative to its parent.</summary>
public struct NodePose(Vector3 translation, Quaternion rotation, Vector3 scale)
{
    public Vector3 Translation = translation;
    public Quaternion Rotation = rotation;
    public Vector3 Scale = scale;

    public readonly Matrix4x4 Matrix =>
        Matrix4x4.CreateScale(Scale) * Matrix4x4.CreateFromQuaternion(Rotation) * Matrix4x4.CreateTranslation(Translation);

    /// <summary>Between two poses; rotations turn the short way around.</summary>
    public static NodePose Blend(in NodePose a, in NodePose b, float amount) => new(
        Vector3.Lerp(a.Translation, b.Translation, amount),
        Quaternion.Normalize(Quaternion.Slerp(a.Rotation, b.Rotation, amount)),
        Vector3.Lerp(a.Scale, b.Scale, amount));

    public static void Blend(Span<NodePose> pose, ReadOnlySpan<NodePose> other, float amount)
    {
        for (int i = 0; i < pose.Length; i++) pose[i] = Blend(pose[i], other[i], amount);
    }
}

[Flags]
public enum NodeParts { None = 0, Translation = 1, Rotation = 2, Scale = 4 }

public enum TrackInterpolation
{
    Linear,
    /// <summary>Keeps each key's value until the next one.</summary>
    Step,
    /// <summary>A smooth curve; each key has three values: the tangent coming in, the value, the tangent going out.</summary>
    CubicSpline,
}

/// <summary>How one part of a node's transform changes during a clip.</summary>
public sealed class ModelTrack
{
    /// <summary>Index into <see cref="ModelData.Nodes"/>.</summary>
    public required int Node { get; init; }
    /// <summary>One of the parts.</summary>
    public required NodeParts Target { get; init; }
    public TrackInterpolation Interpolation { get; init; }
    /// <summary>The keys' times in seconds, growing.</summary>
    public required float[] Times { get; init; }
    /// <summary>A value per key (three with <see cref="TrackInterpolation.CubicSpline"/>): xyz, or a rotation as xyzw.</summary>
    public required Vector4[] Values { get; init; }

    /// <summary>The value at a time; before the first key and after the last one it is theirs.</summary>
    public Vector4 Sample(float time)
    {
        bool cubic = Interpolation == TrackInterpolation.CubicSpline;
        int last = Times.Length - 1;
        if (!(time > Times[0])) return Value(0);
        if (time >= Times[last]) return Value(last);
        int a = Array.BinarySearch(Times, time);
        if (a < 0) a = ~a - 1;
        if (Interpolation == TrackInterpolation.Step) return Value(a);

        float span = Times[a + 1] - Times[a];
        if (span <= 0) return Value(a + 1);
        float t = (time - Times[a]) / span;
        Vector4 from = Value(a), to = Value(a + 1);
        if (cubic)
        {
            float t2 = t * t, t3 = t2 * t;
            var v = from * (2 * t3 - 3 * t2 + 1) + Values[a * 3 + 2] * (span * (t3 - 2 * t2 + t))
                + to * (3 * t2 - 2 * t3) + Values[(a + 1) * 3] * (span * (t3 - t2));
            return Target == NodeParts.Rotation ? Vector4.Normalize(v) : v;
        }
        if (Target != NodeParts.Rotation) return Vector4.Lerp(from, to, t);
        var q = Quaternion.Slerp(Rotation(from), Rotation(to), t);
        return new Vector4(q.X, q.Y, q.Z, q.W);

        Vector4 Value(int key) => Values[cubic ? key * 3 + 1 : key];
    }

    static Quaternion Rotation(Vector4 v) => new(v.X, v.Y, v.Z, v.W);

    internal void Apply(float time, ref NodePose pose)
    {
        var v = Sample(time);
        switch (Target)
        {
            case NodeParts.Translation: pose.Translation = v.AsVector3(); break;
            case NodeParts.Scale: pose.Scale = v.AsVector3(); break;
            case NodeParts.Rotation: pose.Rotation = Quaternion.Normalize(Rotation(v)); break;
        }
    }
}

/// <summary>An animation of a model's nodes, such as "Walk". Made in the modeling program (in Blender: an action).</summary>
public sealed class ModelClip
{
    public string Name { get; init; } = "";
    /// <summary>In seconds.</summary>
    public float Length { get; init; }
    public List<ModelTrack> Tracks { get; init; } = [];

    /// <summary>Puts the nodes that the clip moves where they are at a time (in seconds); leaves the others as they are.</summary>
    /// <param name="pose">A pose for each of the model's nodes.</param>
    public void Sample(float time, Span<NodePose> pose)
    {
        foreach (var track in Tracks) track.Apply(time, ref pose[track.Node]);
    }
}
