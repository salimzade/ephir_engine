using System.Numerics;
using Ephir.Graphics;
using Ephir.Scenes.Animation;
using Ephir.Scenes.Rendering;

namespace Ephir.Scenes.Components;

/// <summary>
/// Draws a mesh at the entity's transform: one from a model file (glTF/GLB, e.g. exported from Blender),
/// or a built-in shape (Cube, Sphere, Cylinder, Plane) when no model is set. A mesh with bones follows the entities that
/// stand for them, which a <see cref="ModelAnimator"/> moves.
/// </summary>
[ComponentMenu("Rendering/Mesh Renderer")]
public sealed class MeshRenderer : Component, IRenderer, IHasBounds, IMemberChoices
{
    [Asset(".glb", ".gltf"), Tooltip("A glTF or GLB model. Empty: a built-in shape.")]
    public string Model = "";

    [Tooltip("Which mesh of the model to draw, by name (or #index when names repeat). Without a model: Cube, Sphere, Cylinder or Plane.")]
    public string Mesh = "Cube";

    [Asset(Scenes.Material.Extension), HideInInspector, Tooltip("Replaces all of the model's own materials. One without a texture keeps the model's texture and colors. Empty: the model as it is.")]
    public string Material = "";

    /// <summary>
    /// A material for each of the model's own ones, by their place in the model ("" keeps it): paints one part, such as the
    /// blade of a sword, and wins over <see cref="Material"/> there. Set them with <see cref="SetPartMaterial"/>.
    /// </summary>
    [Asset(Scenes.Material.Extension), HideInInspector]
    public List<string> PartMaterials = [];

    [Tooltip("Multiplies the material's color.")]
    public Color Tint = Color.White;

    [Tooltip("Big meshes get simpler versions that are drawn when they look small, far away. Over 1 keeps full detail farther, under 1 goes simpler sooner; 0: always full detail.")]
    [Range(0f, 4f)] public float LodBias = 1f;

    [Tooltip("Throw shadows from lights that have them. Turn it off for a lamp shade with the light inside.")]
    public bool CastShadows = true;

    [Tooltip("It never moves: it is drawn merged with the other static meshes that look the same (fewer draw calls), and a Baked Light works out the light in every spot of it. Everything else takes its light from the probes.")]
    public bool Static;

    /// <summary>The mesh it draws and its model, or null when the model is missing.</summary>
    internal (ModelData Model, MeshData Mesh)? Source
    {
        get
        {
            if (Data is not { Meshes.Count: > 0 } data) return null;
            return (data, data.Meshes[Math.Max(data.FindMesh(Mesh), 0)]);
        }
    }

    internal Material? OwnOrNull => _own;

    /// <summary>The model's data (or the built-in shapes), or null when the model file is missing or broken.</summary>
    ModelData? Data => string.IsNullOrEmpty(Model) ? Models.Primitives : Models.Get(Model);

    public void Render(RenderContext ctx)
    {
        var model = string.IsNullOrEmpty(Model) ? ctx.Models.Primitives : ctx.Models.Get(Model);
        if (model?.Mesh(Mesh) is { } mesh)
        {
            var world = Transform.WorldMatrix;
            SkinnedPose pose = default;
            if (Skeleton(model.Data, mesh.Source) is { } skeleton) pose = skeleton.Pose(ctx.Joints, ref world);
            var baked = Static && pose.FirstJoint == 0 ? ctx.Baked.PartsOf(Entity.Id, mesh, world) : null;
            var slots = _own is null ? SlotMaterials() : null;
            // It never moves: merged with the other static meshes that look the same, for fewer draw calls.
            if (Static && pose.FirstJoint == 0 && baked is null && _own is null &&
                ctx.StaticBatches.Take(Entity.Id, mesh, world, Tint, Materials.Pick(null, Material), slots, CastShadows, LodBias)) return;
            ctx.DrawMesh(mesh, world, Tint, Materials.Pick(_own, Material), CastShadows, pose, baked, slots, LodBias);
        }
        else if (ctx.IsEditorView || model is null) // magenta = missing model, as for textures
            ctx.DrawMesh(ctx.Models.Primitives.Mesh("Cube")!, Transform.WorldMatrix, new Color(1f, 0f, 1f, 1f));
    }

    Material?[]? _slots;

    /// <summary>The materials of <see cref="PartMaterials"/>, or null when none is set.</summary>
    Material?[]? SlotMaterials()
    {
        var parts = PartMaterials;
        if (parts is null || parts.Count == 0) return null;
        if (_slots?.Length != parts.Count) _slots = new Material?[parts.Count];
        for (int i = 0; i < parts.Count; i++)
            _slots[i] = string.IsNullOrWhiteSpace(parts[i]) ? null : Materials.Get(parts[i]) ?? Scenes.Material.Missing;
        return _slots;
    }

    // ---------------------------------------------------------------- parts

    /// <summary>
    /// The model's own materials that the drawn mesh has, by their place in the model: the parts that can each have
    /// their own material. None for a built-in shape.
    /// </summary>
    public IReadOnlyList<int> Parts
    {
        get
        {
            if (string.IsNullOrEmpty(Model) || Source is not { } source) return [];
            return source.Mesh.Parts.Select(p => p.Material).Where(m => m >= 0 && m < source.Model.Materials.Count).Distinct().Order().ToList();
        }
    }

    /// <summary>The name the model gives one of its materials, or "Part N" when it gives none.</summary>
    public string PartName(int slot) =>
        Data is { } data && slot >= 0 && slot < data.Materials.Count && data.Materials[slot].Name.Length > 0 ? data.Materials[slot].Name : $"Part {slot + 1}";

    /// <summary>The material in the place of one of the model's own, or "" when it keeps it.</summary>
    public string PartMaterial(int slot) => PartMaterials is { } list && slot >= 0 && slot < list.Count ? list[slot] ?? "" : "";

    /// <summary>Puts a material (a .mat asset, or "" for the model's own) in the place of one of the model's materials.</summary>
    public void SetPartMaterial(int slot, string assetPath)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(slot);
        var list = new List<string>(PartMaterials ?? []);
        while (list.Count <= slot) list.Add("");
        list[slot] = assetPath ?? "";
        while (list.Count > 0 && string.IsNullOrEmpty(list[^1])) list.RemoveAt(list.Count - 1);
        PartMaterials = list;
    }

    /// <summary>
    /// Which part of the mesh a ray hits first, by its triangles: the slot of its material (see <see cref="Parts"/>), or
    /// -1 for a mesh without materials. Null when the ray misses, and for meshes that bones move.
    /// </summary>
    public (int Slot, float Distance)? RaycastPart(Ray ray)
    {
        if (Source is not { } source || Skeleton(source.Model, source.Mesh) is not null) return null;
        if (!Matrix4x4.Invert(Transform.WorldMatrix, out var inverse)) return null;
        var origin = Vector3.Transform(ray.Origin, inverse);
        var direction = Vector3.TransformNormal(ray.Direction, inverse); // not normalized: distances stay the world's
        (int, float)? best = null;
        foreach (var part in source.Mesh.Parts)
        {
            var (v, idx) = (part.Vertices, part.Indices);
            for (int i = 0; i + 2 < idx.Length; i += 3)
            {
                if (idx[i] >= v.Length || idx[i + 1] >= v.Length || idx[i + 2] >= v.Length) continue;
                if (HitTriangle(origin, direction, v[idx[i]].Position, v[idx[i + 1]].Position, v[idx[i + 2]].Position) is { } t &&
                    (best is null || t < best.Value.Item2))
                    best = (part.Material >= 0 && part.Material < source.Model.Materials.Count ? part.Material : -1, t);
            }
        }
        return best;
    }

    /// <summary>Möller–Trumbore, both sides: how far along the ray it hits the triangle, or null.</summary>
    static float? HitTriangle(Vector3 origin, Vector3 direction, Vector3 a, Vector3 b, Vector3 c)
    {
        Vector3 ab = b - a, ac = c - a, p = Vector3.Cross(direction, ac);
        float det = Vector3.Dot(ab, p);
        if (MathF.Abs(det) < 1e-12f) return null;
        float inv = 1f / det;
        var s = origin - a;
        float u = Vector3.Dot(s, p) * inv;
        if (u < 0 || u > 1) return null;
        var q = Vector3.Cross(s, ab);
        float w = Vector3.Dot(direction, q) * inv;
        if (w < 0 || u + w > 1) return null;
        float t = Vector3.Dot(ac, q) * inv;
        return t >= 0 ? t : null;
    }

    Skeleton? _skeleton;
    (MeshData Mesh, int Version) _noSkeleton;

    /// <summary>The bones that move the mesh, or null when it has none or they aren't in the scene.</summary>
    Skeleton? Skeleton(ModelData model, MeshData mesh)
    {
        if (_skeleton?.IsCurrent(Entity, model, mesh) == true) return _skeleton;
        if (_noSkeleton == (mesh, Scene.Version)) return null;
        _skeleton = Animation.Skeleton.Find(Entity, model, mesh);
        if (_skeleton is null) _noSkeleton = (mesh, Scene.Version);
        return _skeleton;
    }

    Material? _own;

    /// <summary>
    /// A copy of the material for this renderer alone, made on the first call: change it to flash, dissolve or recolor one
    /// object. It isn't saved with the scene.
    /// </summary>
    public Material OwnMaterial() => _own ??= (Materials.Get(Material) ?? new Material()).Clone();

    public Bounds? GetBounds()
    {
        var data = Data;
        int index = data?.FindMesh(Mesh) ?? -1;
        if (data is not null && index < 0 && data.Meshes.Count > 0) index = 0;
        Vector3 min = new(-0.5f), max = new(0.5f); // the magenta cube of a missing model
        if (data is not null && index >= 0)
        {
            if (Skeleton(data, data.Meshes[index]) is { } skeleton) return skeleton.WorldBounds();
            min = data.Meshes[index].Min;
            max = data.Meshes[index].Max;
        }
        return Transformed(min, max, Transform.WorldMatrix);
    }

    /// <summary>The world-space box around a local box.</summary>
    internal static Bounds Transformed(Vector3 min, Vector3 max, in Matrix4x4 world)
    {
        var lo = new Vector3(float.MaxValue);
        var hi = new Vector3(float.MinValue);
        for (int i = 0; i < 8; i++)
        {
            var corner = new Vector3((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z);
            var p = Vector3.Transform(corner, world);
            lo = Vector3.Min(lo, p);
            hi = Vector3.Max(hi, p);
        }
        return new Bounds(lo, hi);
    }

    public IReadOnlyList<string>? Choices(string member)
    {
        if (member != nameof(Mesh)) return null;
        if (Data is not { } data) return null;
        return Enumerable.Range(0, data.Meshes.Count).Select(data.MeshKey).ToList();
    }
}
