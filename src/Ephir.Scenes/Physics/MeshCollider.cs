using System.Numerics;
using Ephir.Graphics;
using Ephir.Scenes;
using Ephir.Scenes.Components;

namespace Ephir.Physics;

/// <summary>
/// Collides with the shape of a mesh: houses, terrain, ramps. Standing still it has the mesh's exact triangles, solid
/// from their front side only. Under a <see cref="Rigidbody"/>, as a trigger, or with <see cref="Convex"/> on, it is the
/// mesh's convex hull: the mesh as if wrapped in paper, without its holes and dents.
/// </summary>
[ComponentMenu("Physics/Mesh Collider")]
public sealed class MeshCollider : Collider, IMemberChoices
{
    [Asset(".glb", ".gltf"), Tooltip("A glTF or GLB model. Empty: the same as this entity's Mesh Renderer.")]
    public string Model = "";

    [Tooltip("Which mesh of the model to collide with, by name; a simpler one than what is drawn is faster. Empty: the one the Mesh Renderer draws.")]
    public string Mesh = "";

    [Tooltip("Use the convex hull, without holes and dents. Always so for triggers and under a Rigidbody.")]
    public bool Convex;

    bool UsesHull => Convex || IsTrigger || AttachedRigidbody is not null;

    ModelData? Data
    {
        get
        {
            var model = string.IsNullOrEmpty(Model) ? Entity.GetComponent<MeshRenderer>()?.Model : Model;
            return string.IsNullOrEmpty(model) ? Models.Primitives : Models.Get(model);
        }
    }

    CollisionMesh? Source
    {
        get
        {
            var name = Mesh;
            if (string.IsNullOrEmpty(name) && string.IsNullOrEmpty(Model))
            {
                if (Entity.GetComponent<MeshRenderer>() is not { } renderer) return null;
                name = renderer.Mesh;
            }
            if (Data is not { Meshes.Count: > 0 } data) return null;
            // An unknown name means the first mesh, as when drawing.
            return CollisionMesh.Of(data.Meshes[Math.Max(0, data.FindMesh(name))]);
        }
    }

    internal override bool HasShape => Source is not null;

    protected internal override void Start()
    {
        if (!HasShape) Log.Warn($"Mesh Collider on '{Entity.Name}' has no mesh to collide with: pick a model, or add a Mesh Renderer.");
    }

    /// <summary>The shape already is the mesh's.</summary>
    protected override void Fit(Vector3 min, Vector3 max) { }

    internal override ShapeSpec WorldShape(Vector3 scale)
    {
        if (Source is not { } mesh) return new(ShapeType.Box, new Vector3(0.001f)); // not simulated, see HasShape
        // Unlike other shapes a mesh shows when it is mirrored, so the signs of the scale matter.
        var signed = Transform.LossyScale;
        for (int i = 0; i < 3; i++) signed[i] = MathF.CopySign(MathF.Max(0.001f, scale[i]), signed[i]);
        return new(UsesHull ? ShapeType.Hull : ShapeType.Mesh, signed, mesh);
    }

    public IReadOnlyList<string>? Choices(string member) =>
        member == nameof(Mesh) && Data is { } data ? Enumerable.Range(0, data.Meshes.Count).Select(data.MeshKey).ToList() : null;
}
