using System.Numerics;
using Ephir.Scenes.Rendering;

namespace Ephir.Scenes.Navigation;

/// <summary>How an agent gets along an off-mesh link.</summary>
public enum NavLinkKind
{
    /// <summary>An arc through the air: a gap, a jump up onto a ledge, a drop down from one.</summary>
    Jump,

    /// <summary>A straight climb at <see cref="NavLink.Speed"/>: a ladder, a rope, a vine.</summary>
    Climb,

    /// <summary>Straight to the other end: a portal, a lift that is always there.</summary>
    Teleport,

    /// <summary>The game moves the agent itself (in <see cref="NavAgent.LinkStarted"/>) and calls <see cref="NavAgent.CompleteLink"/>.</summary>
    Custom,
}

/// <summary>
/// A way between two places of a <see cref="NavMesh"/> that isn't a walk: a jump over a gap, a drop from a ledge, a
/// ladder between floors. Paths use it when it's shorter, and a <see cref="NavAgent"/> crosses it by itself (or hands
/// it to the game with <see cref="NavLinkKind.Custom"/>). Both ends must be near walkable ground.
/// </summary>
[ComponentMenu("Navigation/Nav Link")]
public sealed class NavLink : Component, IRenderer
{
    [Tooltip("Where the link starts (From), relative to the entity.")]
    public Vector3 From;

    [Tooltip("Where it ends, relative to the entity (when To Entity is empty).")]
    public Vector3 To = new(0, 0, 2);

    [Tooltip("An entity to end at instead of To: move it in the scene to place the far end.")]
    public Entity? ToEntity;

    [Tooltip("Agents can cross both ways. Off: only from From to To (a drop).")]
    public bool Bidirectional = true;

    public NavLinkKind Kind = NavLinkKind.Jump;

    [Range(0.1f, 50f), Tooltip("How paths weigh the link against walking: its length times this. Above 1 only when it saves a long way round.")]
    public float CostScale = 1f;

    [Range(0f, 10f), Tooltip("Jump: how high the arc rises above the higher end.")]
    public float JumpHeight = 0.8f;

    [Range(0f, 20f), Tooltip("Climbing and jumping speed; 0: the agent's own speed (half of it for climbing).")]
    public float Speed;

    [Range(0.1f, 5f), Tooltip("How far from walkable ground each end may be.")]
    public float SnapDistance = 1f;

    /// <summary>The start (From) in world space.</summary>
    public Vector3 WorldFrom => Vector3.Transform(From, Transform.WorldMatrix);

    /// <summary>The end (To) in world space.</summary>
    public Vector3 WorldTo => ToEntity is { IsDestroyed: false } e ? e.Transform.Position : Vector3.Transform(To, Transform.WorldMatrix);

    /// <summary>Both ends found walkable ground on the last build of the nav mesh.</summary>
    public bool IsConnected { get; internal set; }

    internal int Hash => HashCode.Combine(WorldFrom, WorldTo, Bidirectional, CostScale, SnapDistance, IsActive);

    public void Render(RenderContext ctx)
    {
        if (!ctx.IsEditorView) return;
        var color = !IsConnected && ctx.IsEditorView && Scene.ComponentsOf<NavMesh>().Any(m => m.IsBuilt)
            ? new Color(1f, 0.2f, 0.2f, 1f)
            : Bidirectional ? new Color(0.3f, 0.9f, 1f, 1f) : new Color(1f, 0.85f, 0.2f, 1f);
        DrawArc(ctx, WorldFrom, WorldTo, Kind == NavLinkKind.Jump ? JumpHeight : 0, color, Bidirectional);
    }

    internal static void DrawArc(RenderContext ctx, Vector3 a, Vector3 b, float height, Color color, bool bothWays)
    {
        const int n = 12;
        var previous = a;
        for (int i = 1; i <= n; i++)
        {
            var p = ArcPoint(a, b, height, i / (float)n);
            ctx.DrawOverlayLine(previous, p, color);
            previous = p;
        }
        Arrow(ctx, ArcPoint(a, b, height, 0.9f), b, color);
        if (bothWays) Arrow(ctx, ArcPoint(a, b, height, 0.1f), a, color);
        Ring(ctx, a, color);
        Ring(ctx, b, color);
    }

    static void Arrow(RenderContext ctx, Vector3 from, Vector3 tip, Color color)
    {
        var dir = tip - from;
        var flat = new Vector3(dir.X, 0, dir.Z);
        if (flat.LengthSquared() < 1e-6f) flat = Vector3.UnitX;
        var side = Vector3.Normalize(new Vector3(-flat.Z, 0, flat.X)) * 0.12f;
        var back = tip - Vector3.Normalize(dir.LengthSquared() > 1e-8f ? dir : Vector3.UnitX) * 0.25f;
        ctx.DrawOverlayLine(tip, back + side, color);
        ctx.DrawOverlayLine(tip, back - side, color);
    }

    static void Ring(RenderContext ctx, Vector3 c, Color color)
    {
        const int n = 12;
        for (int i = 0; i < n; i++)
        {
            float a0 = i * MathF.Tau / n, a1 = (i + 1) * MathF.Tau / n;
            ctx.DrawOverlayLine(c + new Vector3(MathF.Cos(a0), 0.03f, MathF.Sin(a0)) * new Vector3(0.2f, 1, 0.2f),
                c + new Vector3(MathF.Cos(a1), 0.03f, MathF.Sin(a1)) * new Vector3(0.2f, 1, 0.2f), color);
        }
    }

    /// <summary>A point along a jump from <paramref name="a"/> to <paramref name="b"/> that rises <paramref name="height"/> above the higher end.</summary>
    public static Vector3 ArcPoint(Vector3 a, Vector3 b, float height, float t)
    {
        var p = Vector3.Lerp(a, b, t);
        if (height <= 0) return p;
        // A parabola through both ends whose top is `height` above the higher one.
        float top = MathF.Max(a.Y, b.Y) + height;
        float y0 = a.Y - top, y1 = b.Y - top; // both ≤ 0
        // y(t) = top + k (t - m)², with y(0) = a.Y and y(1) = b.Y: m from the ratio of the roots.
        float s0 = MathF.Sqrt(-y0), s1 = MathF.Sqrt(-y1);
        float m = s0 / (s0 + s1);
        float k = m > 1e-5f ? y0 / (m * m) : y1 / ((1 - m) * (1 - m));
        p.Y = top + k * (t - m) * (t - m);
        return p;
    }
}
