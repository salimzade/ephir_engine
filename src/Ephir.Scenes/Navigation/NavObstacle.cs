using System.Numerics;
using Ephir.Scenes.Rendering;

namespace Ephir.Scenes.Navigation;

public enum NavObstacleShape
{
    Box,
    Cylinder,
}

/// <summary>
/// Something in the way that comes and goes: a crate, a cart, a closed door. While it moves, agents step around it;
/// once it stands still (with <see cref="Carve"/>) it cuts a hole in the <see cref="NavMesh"/> and paths go around it.
/// Cutting only redraws the polygons of the tiles it touches, from what was scanned already, so it is cheap enough to
/// happen every few frames. Its own colliders are left out of the scan (a <see cref="NavGrid"/> still sees them).
/// </summary>
[ComponentMenu("Navigation/Nav Obstacle")]
public sealed class NavObstacle : Component, IRenderer
{
    public NavObstacleShape Shape = NavObstacleShape.Box;

    [Tooltip("Size in world units before the entity's scale: a cylinder takes its diameter from X and Z.")]
    public Vector3 Size = new(1, 1, 1);

    public Vector3 Center = new(0, 0.5f, 0);

    [Tooltip("Cut a hole in the nav mesh, so paths go around. Off: agents only step aside when they get close.")]
    public bool Carve = true;

    [Tooltip("Cut only after standing still; while it moves, agents step aside instead.")]
    public bool CarveOnlyStationary = true;

    [Range(0.01f, 2f), Tooltip("Moving less than this counts as standing still.")]
    public float MoveThreshold = 0.1f;

    [Range(0f, 5f), Tooltip("Seconds of standing still before it cuts.")]
    public float TimeToStationary = 0.5f;

    Vector3 _anchor;
    Quaternion _anchorRotation = Quaternion.Identity;
    float _still;
    bool _started;

    /// <summary>Cutting a hole in the nav mesh right now.</summary>
    public bool IsCarving => Carve && IsActive && (!CarveOnlyStationary || !Scene.IsPlaying || _still >= TimeToStationary);

    protected internal override void Update(GameTime time)
    {
        var p = Transform.Position;
        var r = Transform.Rotation;
        if (!_started || Vector3.Distance(p, _anchor) > MoveThreshold || MathF.Abs(Quaternion.Dot(r, _anchorRotation)) < 0.9995f)
        {
            (_anchor, _anchorRotation, _still, _started) = (p, r, 0, true);
            return;
        }
        _still += time.DeltaTime;
    }

    /// <summary>The shape in the world: where it was when it came to rest while playing, where it is otherwise.</summary>
    internal Footprint WorldFootprint
    {
        get
        {
            bool held = Scene.IsPlaying && _started && CarveOnlyStationary;
            var position = held ? _anchor : Transform.Position;
            var rotation = held ? _anchorRotation : Transform.Rotation;
            var scale = Vector3.Abs(Transform.LossyScale);
            var half = Vector3.Abs(Size) * scale * 0.5f;
            var center = position + Vector3.Transform(Center * scale, rotation);
            return new Footprint(Shape, center, half, rotation);
        }
    }

    /// <summary>A box or an upright cylinder in world space.</summary>
    internal readonly record struct Footprint(NavObstacleShape Shape, Vector3 Center, Vector3 Half, Quaternion Rotation)
    {
        float Radius => MathF.Max(Half.X, Half.Z);

        /// <summary>Vertical extent (a cylinder stays upright).</summary>
        public (float Min, float Max) Heights
        {
            get
            {
                if (Shape == NavObstacleShape.Cylinder) return (Center.Y - Half.Y, Center.Y + Half.Y);
                float h = MathF.Abs(Vector3.Transform(new Vector3(Half.X, 0, 0), Rotation).Y) +
                          MathF.Abs(Vector3.Transform(new Vector3(0, Half.Y, 0), Rotation).Y) +
                          MathF.Abs(Vector3.Transform(new Vector3(0, 0, Half.Z), Rotation).Y);
                return (Center.Y - h, Center.Y + h);
            }
        }

        /// <summary>The XZ rectangle it covers, grown by <paramref name="margin"/>.</summary>
        public (Vector2 Min, Vector2 Max) Area(float margin)
        {
            Vector2 half;
            if (Shape == NavObstacleShape.Cylinder) half = new Vector2(Radius);
            else
            {
                var x = Vector3.Abs(Vector3.Transform(new Vector3(Half.X, 0, 0), Rotation));
                var y = Vector3.Abs(Vector3.Transform(new Vector3(0, Half.Y, 0), Rotation));
                var z = Vector3.Abs(Vector3.Transform(new Vector3(0, 0, Half.Z), Rotation));
                half = new Vector2(x.X + y.X + z.X, x.Z + y.Z + z.Z);
            }
            var c = new Vector2(Center.X, Center.Z);
            return (c - half - new Vector2(margin), c + half + new Vector2(margin));
        }

        /// <summary>How far (in XZ) a point is outside the shape; 0 inside.</summary>
        public float Distance(Vector3 p)
        {
            if (Shape == NavObstacleShape.Cylinder)
                return MathF.Max(0, Vector2.Distance(new Vector2(p.X, p.Z), new Vector2(Center.X, Center.Z)) - Radius);
            // Only the turn about the up axis counts: a box tipped over still stands on the ground.
            var local = Vector3.Transform(p - Center, Quaternion.Conjugate(Rotation));
            var d = new Vector2(MathF.Max(0, MathF.Abs(local.X) - Half.X), MathF.Max(0, MathF.Abs(local.Z) - Half.Z));
            return d.Length();
        }

        /// <summary>The point of the shape's outline nearest <paramref name="p"/>, in XZ (p's height).</summary>
        public Vector3 Closest(Vector3 p)
        {
            if (Shape == NavObstacleShape.Cylinder)
            {
                var away = new Vector2(p.X - Center.X, p.Z - Center.Z);
                if (away.Length() <= Radius) return p;
                away = Vector2.Normalize(away) * Radius;
                return new Vector3(Center.X + away.X, p.Y, Center.Z + away.Y);
            }
            var local = Vector3.Transform(p - Center, Quaternion.Conjugate(Rotation));
            local = Vector3.Clamp(local, -Half, Half);
            var w = Center + Vector3.Transform(local, Rotation);
            return new Vector3(w.X, p.Y, w.Z);
        }
    }

    public void Render(RenderContext ctx)
    {
        if (!ctx.IsEditorView) return;
        var f = WorldFootprint;
        var color = IsCarving ? new Color(1f, 0.45f, 0.1f, 0.9f) : new Color(0.75f, 0.75f, 0.8f, 0.8f);
        var (lo, hi) = f.Heights;
        if (f.Shape == NavObstacleShape.Cylinder)
        {
            float r = MathF.Max(f.Half.X, f.Half.Z);
            const int n = 24;
            for (int i = 0; i < n; i++)
            {
                float a0 = i * MathF.Tau / n, a1 = (i + 1) * MathF.Tau / n;
                var p0 = new Vector3(f.Center.X + MathF.Cos(a0) * r, 0, f.Center.Z + MathF.Sin(a0) * r);
                var p1 = new Vector3(f.Center.X + MathF.Cos(a1) * r, 0, f.Center.Z + MathF.Sin(a1) * r);
                ctx.DrawLine(p0 with { Y = lo }, p1 with { Y = lo }, color);
                ctx.DrawLine(p0 with { Y = hi }, p1 with { Y = hi }, color);
                if (i % 6 == 0) ctx.DrawLine(p0 with { Y = lo }, p0 with { Y = hi }, color);
            }
            return;
        }
        Span<Vector3> c = stackalloc Vector3[8];
        for (int i = 0; i < 8; i++)
            c[i] = f.Center + Vector3.Transform(new Vector3((i & 1) != 0 ? f.Half.X : -f.Half.X,
                (i & 2) != 0 ? f.Half.Y : -f.Half.Y, (i & 4) != 0 ? f.Half.Z : -f.Half.Z), f.Rotation);
        for (int i = 0; i < 8; i++)
        for (int bit = 1; bit < 8; bit <<= 1)
            if ((i & bit) == 0) ctx.DrawLine(c[i], c[i | bit], color);
    }
}
