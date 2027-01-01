using System.Collections;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Ephir.Graphics;
using Ephir.Scenes.Components;

namespace Ephir.Scenes.Rendering;

/// <summary>One layer of a shadow map as the mesh shader reads it.</summary>
[StructLayout(LayoutKind.Sequential)]
struct GpuShadowView
{
    public Matrix4x4 ViewProjection;
    /// <summary>
    /// x: size of a texel in the world (for spot and point lights: at a distance of 1), y: size of a texel in the map (0..1).
    /// </summary>
    public Vector4 Texel;
}

[InlineArray(ShadowPlan.MaxViews)]
struct GpuShadowViews
{
    GpuShadowView _first;
}

/// <summary>
/// Decides which shadow maps a frame needs and what each one sees. The sun has up to four (cascades): small ones with fine
/// shadows near the camera, large ones farther away. A spot light has one, a point light six, like the sides of a cube.
/// </summary>
sealed class ShadowPlan
{
    public const int MaxCascades = 4;
    /// <summary>Maps for spot and point lights together. Lights that find no room shine without shadows.</summary>
    public const int MaxLocal = 24;
    public const int MaxViews = MaxCascades + MaxLocal;
    public const int SunSize = 2048, LocalSize = 1024;

    /// <summary>Widest cone of a spot light that gets shadows; the rest of a wider one has none.</summary>
    const float MaxSpotAngle = 150f;

    public GpuShadowViews Views;
    /// <summary>How many of the first <see cref="MaxCascades"/> views are used.</summary>
    public int Cascades { get; private set; }
    /// <summary>So many of the views after the cascades may be used; see <see cref="Uses"/>.</summary>
    public int Local { get; private set; }

    /// <summary>Whether a light has this view.</summary>
    public bool Uses(int view) => view < MaxCascades ? view < Cascades : _taken[view - MaxCascades];

    readonly List<(float Distance, int Index, Light Light)> _candidates = [];
    readonly BitArray _taken = new(MaxLocal);
    /// <summary>Where the maps of each light were, to leave them there: a map that stays needn't be drawn again.</summary>
    readonly ConditionalWeakTable<Light, StrongBox<int>> _places = [];

    /// <summary>Plans the maps and writes into each of the <paramref name="lights"/> where its maps are.</summary>
    /// <param name="objects">The boxes of everything solid.</param>
    public void Build(LightSet lights, Camera camera, float aspect, ReadOnlySpan<Bounds> objects)
    {
        Cascades = Local = 0;
        _candidates.Clear();
        _taken.SetAll(false);
        if (objects.Length == 0) return;
        var visible = new Frustum(camera.ViewProjection(aspect));
        int sun = -1;
        for (int i = 0; i < lights.Count; i++)
        {
            if (lights.Sources[i] is not { Shadows: true, ShadowStrength: > 0 } light) continue;
            if (light.Type == LightType.Directional)
            {
                // Only one sun has shadows: the brightest.
                if (sun < 0 || Brightness(lights.Lights[i]) > Brightness(lights.Lights[sun])) sun = i;
            }
            else if (visible.Intersects(light.Transform.Position, light.Range))
                _candidates.Add((Vector3.Distance(light.Transform.Position, camera.Target) - light.Range, i, light));
        }
        if (sun >= 0)
        {
            Cascades = PlanSun(lights.Sources[sun]!, camera, aspect, visible, objects);
            if (Cascades > 0) lights.Lights[sun].Shadow = new Vector4(0, Cascades, lights.Sources[sun]!.ShadowStrength, 0);
        }

        _candidates.Sort((a, b) => a.Distance != b.Distance ? a.Distance.CompareTo(b.Distance) : a.Index.CompareTo(b.Index));
        int room = MaxLocal;
        _candidates.RemoveAll(c =>
        {
            int count = MapsOf(c.Light);
            if (count > room) return true;
            room -= count;
            return false;
        });
        if (!Place(stay: true)) Place(stay: false);
        foreach (var (_, index, light) in _candidates)
        {
            int count = MapsOf(light), place = _places.GetOrCreateValue(light).Value, first = MaxCascades + place;
            if (count == 6) PlanPoint(light, first);
            else PlanSpot(light, first);
            Local = Math.Max(Local, place + count);
            lights.Lights[index].Shadow = new Vector4(first, count, light.ShadowStrength, 0);
        }
    }

    static int MapsOf(Light light) => light.Type == LightType.Point ? 6 : 1;

    /// <summary>Gives each of the lights its maps. False when there are only gaps left that are too small.</summary>
    bool Place(bool stay)
    {
        _taken.SetAll(false);
        bool Take(int place, int count)
        {
            if (place + count > MaxLocal) return false;
            for (int i = 0; i < count; i++) if (_taken[place + i]) return false;
            for (int i = 0; i < count; i++) _taken[place + i] = true;
            return true;
        }
        Span<bool> placed = stackalloc bool[_candidates.Count]; // no more than there are maps
        for (int c = 0; stay && c < placed.Length; c++)
            placed[c] = _places.TryGetValue(_candidates[c].Light, out var old) && Take(old.Value, MapsOf(_candidates[c].Light));
        for (int c = 0; c < placed.Length; c++)
        {
            if (placed[c]) continue;
            int count = MapsOf(_candidates[c].Light), place = 0;
            while (place < MaxLocal && !Take(place, count)) place++;
            if (place == MaxLocal) return false;
            _places.GetOrCreateValue(_candidates[c].Light).Value = place;
        }
        return true;
    }

    static float Brightness(in GpuLight light) => light.Color.X + light.Color.Y + light.Color.Z;

    // ---------------------------------------------------------------- the sun

    int PlanSun(Light sun, Camera camera, float aspect, in Frustum visible, ReadOnlySpan<Bounds> objects)
    {
        // Only as deep as there is something to see.
        Vector3 eye = camera.Position, forward = camera.Forward;
        bool perspective = camera.Projection == CameraProjection.Perspective;
        float near = float.MaxValue, far = float.MinValue, bottom = float.MaxValue, top = float.MinValue;
        foreach (ref readonly var box in objects)
        {
            if (!visible.Intersects(box)) continue;
            float middle = Vector3.Dot(box.Center - eye, forward), half = Vector3.Dot(Vector3.Abs(forward), box.Size * 0.5f);
            near = MathF.Min(near, middle - half);
            far = MathF.Max(far, middle + half);
            bottom = MathF.Min(bottom, box.Min.Y);
            top = MathF.Max(top, box.Max.Y);
        }
        if (near > far) return 0;
        var (lowest, highest) = DepthsBetween(camera, aspect, bottom, top); // a big ground is mostly out of sight
        (near, far) = (MathF.Max(near, lowest), MathF.Min(far, highest));
        if (near > far) return 0;
        float reach = MathF.Max(sun.ShadowDistance, 1f);
        int count;
        Span<float> splits = stackalloc float[MaxCascades + 1];
        if (perspective)
        {
            // In steps, so that the maps (and the edges of shadows) keep still while things move a little.
            near = MathF.Max(StepDown(MathF.Max(near, 0.01f)), MathF.Max(camera.Near, reach / 100f));
            far = MathF.Min(StepUp(MathF.Max(far, 0.01f)), MathF.Min(camera.Far, reach));
            if (far <= camera.Near) return 0;
            near = MathF.Min(near, far * 0.5f);
            count = MaxCascades;
            for (int i = 1; i <= count; i++)
            {
                float t = (float)i / count;
                splits[i] = float.Lerp(near + (far - near) * t, near * MathF.Pow(far / near, t), 0.8f);
            }
            splits[0] = camera.Near;
        }
        else
        {
            // Everything has the same size on screen: one map for all.
            count = 1;
            near = MathF.Max(camera.Near, MathF.Max(MathF.Floor(near), camera.Distance - reach));
            far = MathF.Min(camera.Far, MathF.Min(MathF.Ceiling(far), camera.Distance + reach));
            if (near >= far) return 0;
            (splits[0], splits[1]) = (near, far);
        }

        var direction = sun.Transform.Forward;
        var right = Vector3.Normalize(Vector3.Cross(direction, MathF.Abs(direction.Y) > 0.99f ? Vector3.UnitZ : Vector3.UnitY));
        var up = Vector3.Cross(right, direction);
        for (int i = 0; i < count; i++)
        {
            var (center, radius) = Around(camera, aspect, splits[i], splits[i + 1]);
            radius = MathF.Ceiling(radius * 16f) / 16f;
            // Whole texels: otherwise the edges of shadows would crawl when the camera moves.
            float texel = 2f * radius / SunSize;
            float x = MathF.Round(Vector3.Dot(center, right) / texel) * texel, y = MathF.Round(Vector3.Dot(center, up) / texel) * texel;
            float z = Vector3.Dot(center, direction), first = z - radius;
            foreach (ref readonly var box in objects) // also what is out of sight but throws its shadow here
            {
                Vector3 c = box.Center, half = box.Size * 0.5f;
                if (MathF.Abs(Vector3.Dot(c, right) - x) > radius + Vector3.Dot(Vector3.Abs(right), half)) continue;
                if (MathF.Abs(Vector3.Dot(c, up) - y) > radius + Vector3.Dot(Vector3.Abs(up), half)) continue;
                first = MathF.Min(first, Vector3.Dot(c, direction) - Vector3.Dot(Vector3.Abs(direction), half));
            }
            first -= 0.1f;
            var from = right * x + up * y + direction * first;
            Views[i] = new GpuShadowView
            {
                ViewProjection = Matrix4x4.CreateLookAt(from, from + direction, up) * Matrix4x4.CreateOrthographic(2 * radius, 2 * radius, 0, z + radius - first),
                Texel = new Vector4(texel, 1f / SunSize, 0, 0),
            };
        }
        return count;
    }

    /// <summary>
    /// Between which distances along the view direction the camera sees points of these heights. Found at the corners of
    /// the view: every other ray lies between them, unless some look up and others down. Then there is no end.
    /// </summary>
    internal static (float Near, float Far) DepthsBetween(Camera camera, float aspect, float bottom, float top)
    {
        Vector3 eye = camera.Position, forward = camera.Forward, right = camera.Right, up = camera.Up;
        bool perspective = camera.Projection == CameraProjection.Perspective;
        float height = perspective ? MathF.Tan(camera.FieldOfView * MathF.PI / 360f) : camera.OrthoSize * 0.5f, width = height * aspect;
        float near = float.MaxValue, far = float.MinValue, side = 0;
        for (int i = 0; i < 4; i++)
        {
            var corner = right * ((i & 1) == 0 ? -width : width) + up * ((i & 2) == 0 ? -height : height);
            float start = eye.Y + (perspective ? 0 : corner.Y), slope = forward.Y + (perspective ? corner.Y : 0);
            if (MathF.Abs(slope) < 1e-4f || slope * side < 0) return (0, float.MaxValue); // along the ground
            side = slope;
            float a = (bottom - start) / slope, b = (top - start) / slope;
            if (MathF.Max(a, b) < 0) return (0, float.MaxValue);
            near = MathF.Min(near, MathF.Min(a, b));
            far = MathF.Max(far, MathF.Max(a, b));
        }
        return (MathF.Max(near, 0), far);
    }

    /// <summary>The next of a row of numbers that grow by 19% each.</summary>
    static float StepUp(float v) => MathF.Pow(2, MathF.Ceiling(MathF.Log2(v) * 4) / 4);
    static float StepDown(float v) => MathF.Pow(2, MathF.Floor(MathF.Log2(v) * 4) / 4);

    /// <summary>The smallest sphere around what the camera sees between two depths: it stays the same when the camera turns.</summary>
    internal static (Vector3 Center, float Radius) Around(Camera camera, float aspect, float near, float far)
    {
        float middle, radius;
        if (camera.Projection == CameraProjection.Perspective)
        {
            float tan = MathF.Tan(camera.FieldOfView * MathF.PI / 360f);
            float k2 = tan * tan * (1 + aspect * aspect); // (corner / depth)²
            middle = MathF.Min((near + far) * 0.5f * (1 + k2), far);
            radius = MathF.Sqrt((far - middle) * (far - middle) + far * far * k2);
        }
        else
        {
            middle = (near + far) * 0.5f;
            float height = camera.OrthoSize * 0.5f, width = height * aspect, depth = (far - near) * 0.5f;
            radius = MathF.Sqrt(height * height + width * width + depth * depth);
        }
        return (camera.Position + camera.Forward * middle, radius);
    }

    // ---------------------------------------------------------------- lamps

    void PlanSpot(Light light, int view)
    {
        var t = light.Transform;
        float half = Math.Clamp(light.SpotAngle, 1f, MaxSpotAngle) * MathF.PI / 360f;
        PlanLamp(view, light, t.Forward, t.Up, MathF.Tan(half));
    }

    void PlanPoint(Light light, int first)
    {
        ReadOnlySpan<Vector3> sides = [Vector3.UnitX, -Vector3.UnitX, Vector3.UnitY, -Vector3.UnitY, Vector3.UnitZ, -Vector3.UnitZ];
        for (int i = 0; i < 6; i++) PlanLamp(first + i, light, sides[i], i is 2 or 3 ? Vector3.UnitZ : Vector3.UnitY, 1f);
    }

    /// <param name="tan">Half the width of the view at a distance of 1.</param>
    void PlanLamp(int view, Light light, Vector3 direction, Vector3 up, float tan)
    {
        tan *= 1f + 8f / LocalSize; // room for the blur at the edges
        var from = light.Transform.Position;
        float near = MathF.Min(0.05f, light.Range * 0.1f);
        Views[view] = new GpuShadowView
        {
            ViewProjection = Matrix4x4.CreateLookAt(from, from + direction, up) *
                Matrix4x4.CreatePerspective(2 * near * tan, 2 * near * tan, near, MathF.Max(light.Range, near * 2)),
            Texel = new Vector4(2f * tan / LocalSize, 1f / LocalSize, 0, 0),
        };
    }
}
