using System.Numerics;
using Ephir.Scenes.Rendering;

namespace Ephir.Scenes.Navigation;

/// <summary>
/// A box that changes the <see cref="NavGrid"/> cells inside it: blocks them (a campfire, deep water) or changes how
/// much walking there costs (roads below 1 are preferred, mud above 1 avoided). Needs no collider.
/// </summary>
[ComponentMenu("Navigation/Nav Area")]
public sealed class NavArea : Component, IRenderer
{
    [Tooltip("Size of the box in world units, centered on the entity (rotation is ignored).")]
    public Vector3 Size = new(1, 1, 1);

    public Vector3 Center;

    [Tooltip("Agents can't walk here at all.")]
    public bool Blocked;

    [Range(0.1f, 20f), Tooltip("Walking cost: 1 normal, 0.5 a road agents prefer, 5 a swamp they go around.")]
    public float Cost = 0.5f;

    internal float ClampedCost => Math.Clamp(Cost, 0.1f, 1000f);

    /// <summary>The box in world space.</summary>
    public Bounds WorldBounds
    {
        get
        {
            var scale = Transform.LossyScale;
            var half = Vector3.Abs(Size * scale) * 0.5f;
            var c = Transform.Position + Center * scale;
            return new Bounds(c - half, c + half);
        }
    }

    public bool Contains(Vector3 p)
    {
        var b = WorldBounds;
        return p.X >= b.Min.X && p.X <= b.Max.X && p.Y >= b.Min.Y && p.Y <= b.Max.Y && p.Z >= b.Min.Z && p.Z <= b.Max.Z;
    }

    public void Render(RenderContext ctx)
    {
        if (!ctx.IsEditorView) return;
        var color = Blocked ? new Color(1f, 0.25f, 0.2f, 0.8f) : Cost < 1 ? new Color(0.3f, 0.7f, 1f, 0.8f) : new Color(1f, 0.8f, 0.2f, 0.8f);
        ctx.DrawBox(WorldBounds, color);
    }
}
