using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Ephir.Scenes.Components;

namespace Ephir.Scenes.Rendering;

/// <summary>A light as the mesh shader reads it.</summary>
[StructLayout(LayoutKind.Sequential)]
struct GpuLight
{
    /// <summary>xyz: world position, w: range.</summary>
    public Vector4 Position;
    /// <summary>xyz: the way it shines, w: a <see cref="LightType"/>.</summary>
    public Vector4 Direction;
    /// <summary>rgb: color × intensity.</summary>
    public Vector4 Color;
    /// <summary>x, y: scale and offset that turn the cosine of the angle from the middle of the cone into 0..1.</summary>
    public Vector4 Cone;
    /// <summary>x: its first shadow map or -1, y: how many it has, z: how dark the shadows are (see <see cref="ShadowPlan"/>).</summary>
    public Vector4 Shadow;
}

[InlineArray(LightSet.Max)]
struct GpuLights
{
    GpuLight _first;
}

/// <summary>The lights that a frame is drawn with.</summary>
sealed class LightSet
{
    /// <summary>More lights than this in one frame: the ones farthest from what the camera looks at are left out.</summary>
    public const int Max = 64;

    readonly List<(float Distance, int Order, GpuLight Light, Light? Source)> _found = [];

    public int Count { get; private set; }
    public GpuLights Lights;
    /// <summary>The component of each light; null for the fixed sun.</summary>
    public Light?[] Sources { get; } = new Light?[Max];
    public bool AnyShadows { get; private set; }

    /// <summary>The way the brightest directional light shines, and its color; null without one.</summary>
    public (Vector4 Direction, Vector4 Color)? Sun
    {
        get
        {
            (Vector4, Vector4)? sun = null;
            float best = 0;
            for (int i = 0; i < Count; i++)
            {
                var light = Lights[i];
                float bright = light.Color.X + light.Color.Y + light.Color.Z;
                if (light.Direction.W != (float)LightType.Directional || bright <= best) continue;
                (best, sun) = (bright, (light.Direction, light.Color));
            }
            return sun;
        }
    }

    /// <summary>Takes the active lights of a scene, or the fixed sun when it has no Light component at all.</summary>
    /// <param name="focus">What the camera looks at.</param>
    /// <param name="baked">There is baked light: the lamps in it are left out.</param>
    public void Collect(Scene scene, Vector3 focus, bool baked = false)
    {
        _found.Clear();
        var lights = scene.ComponentsOf<Light>();
        foreach (var light in lights)
        {
            if (!light.IsActive || light.IsRemoved || baked && light.Baking == LightBaking.Baked || Convert(light) is not { } gpu) continue;
            float distance = light.Type == LightType.Directional ? float.NegativeInfinity
                : Vector3.Distance(light.Transform.Position, focus) - light.Range;
            _found.Add((distance, _found.Count, gpu, light));
        }
        if (lights.Length == 0)
            _found.Add((0, 0, DefaultSun, null));
        if (_found.Count > Max) _found.Sort((a, b) => a.Distance != b.Distance ? a.Distance.CompareTo(b.Distance) : a.Order.CompareTo(b.Order));
        Count = Math.Min(_found.Count, Max);
        AnyShadows = false;
        for (int i = 0; i < Count; i++)
        {
            (Lights[i], Sources[i]) = (_found[i].Light, _found[i].Source);
            AnyShadows |= Sources[i] is { Shadows: true };
        }
    }

    /// <summary>The light of a scene without any.</summary>
    internal static GpuLight DefaultSun =>
        Directional(Vector3.Transform(-Vector3.UnitZ, Transform.EulerToQuaternion(Light.SunAngles)), Light.SunColor, 1f);

    static GpuLight Directional(Vector3 direction, Color color, float intensity) => new()
    {
        Direction = new Vector4(direction, (float)LightType.Directional),
        Color = new Vector4(color.R, color.G, color.B, 0) * intensity,
        Shadow = new Vector4(-1, 0, 0, 0),
    };

    /// <summary>Null for a light that doesn't light anything.</summary>
    internal static GpuLight? Convert(Light light)
    {
        if (!(light.Intensity > 0)) return null;
        var gpu = Directional(light.Transform.Forward, light.Color, light.Intensity);
        if (light.Type == LightType.Directional) return gpu;
        if (!(light.Range > 0)) return null;
        gpu.Position = new Vector4(light.Transform.Position, light.Range);
        gpu.Direction.W = (float)light.Type;
        if (light.Type == LightType.Spot)
        {
            float half = Math.Clamp(light.SpotAngle, 1f, 179f) * MathF.PI / 360f;
            float outer = MathF.Cos(half), inner = MathF.Cos(half * (1 - Math.Clamp(light.Softness, 0f, 1f)));
            float scale = 1f / MathF.Max(inner - outer, 1e-4f);
            gpu.Cone = new Vector4(scale, -outer * scale, 0, 0);
        }
        return gpu;
    }
}
