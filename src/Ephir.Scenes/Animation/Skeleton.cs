using System.Numerics;
using Ephir.Graphics;
using Ephir.Scenes.Rendering;

namespace Ephir.Scenes.Animation;

/// <summary>A skinned mesh and the entities that are its bones.</summary>
sealed class Skeleton
{
    readonly ModelSkin _skin;
    readonly MeshData _mesh;
    readonly ModelRig _rig;
    readonly Matrix4x4[] _matrices;

    Skeleton(ModelSkin skin, MeshData mesh, ModelRig rig) =>
        (_skin, _mesh, _rig, _matrices) = (skin, mesh, rig, new Matrix4x4[skin.Joints.Length]);

    /// <summary>Null when the mesh has no bones, or the scene has no entities for them: then it is drawn as it was modeled.</summary>
    public static Skeleton? Find(Entity entity, ModelData model, MeshData mesh)
    {
        int index = model.Meshes.IndexOf(mesh);
        if (!mesh.Parts.Any(p => p.Skin is not null) || index < 0 || model.SkinOf(index) is not { } skin) return null;
        return ModelRig.ForSkin(entity, model, skin) is { } rig ? new Skeleton(skin, mesh, rig) : null;
    }

    public bool IsCurrent(Entity entity, ModelData model, MeshData mesh) => mesh == _mesh && _rig.IsCurrent(entity, model);

    /// <summary>The box around the mesh in its pose.</summary>
    public Bounds WorldBounds()
    {
        var lo = new Vector3(float.MaxValue);
        var hi = new Vector3(float.MinValue);
        foreach (var box in _skin.Boxes(_mesh))
        {
            var b = Components.MeshRenderer.Transformed(box.Min, box.Max, _rig.World(_skin.Joints[box.Joint]));
            lo = Vector3.Min(lo, b.Min);
            hi = Vector3.Max(hi, b.Max);
        }
        return lo.X > hi.X ? default : new Bounds(lo, hi);
    }

    /// <summary>
    /// The joint matrices: from a vertex as modeled to where its joint puts it, seen from <paramref name="world"/>, which the
    /// shader applies after them. So the mesh is where its bones are, wherever its own entity is.
    /// </summary>
    public ReadOnlySpan<Matrix4x4> Matrices(ref Matrix4x4 world)
    {
        if (!Matrix4x4.Invert(world, out var toMesh)) world = toMesh = Matrix4x4.Identity;
        for (int i = 0; i < _matrices.Length; i++) _matrices[i] = _skin.InverseBinds[i] * _rig.World(_skin.Joints[i]) * toMesh;
        return _matrices;
    }

    public SkinnedPose Pose(JointBuffer joints, ref Matrix4x4 world)
    {
        var matrices = Matrices(ref world);
        return new SkinnedPose(joints.Add(matrices), matrices.Length > 0 && matrices[0].GetDeterminant() < 0, WorldBounds());
    }
}
