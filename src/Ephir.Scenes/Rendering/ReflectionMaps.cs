using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Ephir.Graphics;
using Ephir.Scenes.Components;

namespace Ephir.Scenes.Rendering;

/// <summary>A <see cref="ReflectionProbe"/> as the mesh shader reads it.</summary>
[StructLayout(LayoutKind.Sequential)]
struct GpuProbe
{
    /// <summary>xyz: the middle of the box, w: which cube.</summary>
    public Vector4 Center;
    /// <summary>xyz: half the box, w: width of the edge where it fades.</summary>
    public Vector4 Half;
    /// <summary>xyz: where the picture was taken, w: brightness, below 0 = fitted to the box.</summary>
    public Vector4 Eye;
}

[InlineArray(ReflectionProbe.Max)]
struct GpuProbes
{
    GpuProbe _first;
}

/// <summary>
/// Pictures of the surroundings that surfaces reflect: one of the sky and one for each <see cref="ReflectionProbe"/>, with
/// blurrier copies for rougher surfaces. They are made when they are needed first, and again when what they show is known
/// to have changed.
/// </summary>
sealed class ReflectionMaps(GraphicsDevice device) : IDisposable
{
    const int Size = 256;
    /// <summary>From a mirror (256 pixels) to the roughest surface (8 pixels).</summary>
    internal const int Levels = 6;

    readonly CubeTextureArray _none = new(device, 1, 1, 1);
    /// <summary>The sky is the first one.</summary>
    CubeTextureArray? _maps;
    /// <summary>What was seen, before it is blurred.</summary>
    CubeTextureArray? _seen;
    RenderTarget? _face;
    readonly CubeFilter _filter = new(device);

    sealed class Taken
    {
        public int Slot;
        public Vector3 Eye;
        public int Requests;
        public ulong Around;
    }

    readonly Dictionary<ReflectionProbe, Taken> _taken = [];
    readonly List<ReflectionProbe> _probes = [];
    SkyLook? _sky;
    int _frame, _skyFrame;
    ulong _around;
    bool _warned;
    Scene? _scene;

    /// <summary>What decides how the sky looks.</summary>
    readonly record struct SkyLook(SkyGradient Gradient, Texture2D? Panorama, int Version, float Rotation, float Brightness, Vector4 Fog, float FogOnSky);

    public CubeTextureArray Maps => _maps ?? _none;
    /// <summary>Goes up when <see cref="Maps"/> is replaced: bind groups with it must be made again.</summary>
    public int Version { get; private set; }

    /// <summary>Brightness of the sky's reflection; 0 = there is none.</summary>
    public float Sky { get; private set; }
    public int Count { get; private set; }
    public GpuProbes Probes;

    /// <summary>Takes what is missing or old. Call it when everything to draw is known and nothing of it has been drawn.</summary>
    /// <param name="draw">Draws what the context's camera sees into the frame's target: the sky, and with true also solid things.</param>
    public void Update(RenderContext ctx, Scene scene, Color clear, Action<bool> draw)
    {
        _frame++;
        if (_scene != scene)
        {
            // The editor's play mode has another copy of the scene.
            _taken.Clear();
            (_scene, _sky, _around) = (scene, null, 0);
        }
        _probes.Clear();
        foreach (var probe in scene.ComponentsOf<ReflectionProbe>())
            if (probe.IsActive && !probe.IsRemoved && probe.Intensity > 0) _probes.Add(probe);
        if (_probes.Count > ReflectionProbe.Max)
        {
            if (!_warned) Log.Warn($"The scene has {_probes.Count} reflection probes; only {ReflectionProbe.Max} work.");
            _warned = true;
            _probes.RemoveRange(ReflectionProbe.Max, _probes.Count - ReflectionProbe.Max);
        }
        foreach (var gone in _taken.Keys.Where(p => !_probes.Contains(p)).ToList()) _taken.Remove(gone);

        var main = (ctx.Camera, ctx.Frame.Target);
        bool wantsSky = ctx.Environment.ReflectsSky, moved = false;
        if (!wantsSky) _sky = null;
        (Sky, Count) = (_sky is null ? 0 : ctx.Environment.ReflectionIntensity, 0);
        if (wantsSky || _probes.Count > 0)
        {
            int room = 1;
            while (room < _probes.Count + 1) room *= 2;
            if (_maps is null || _maps.Count < room)
            {
                _maps?.Dispose();
                _maps = new CubeTextureArray(device, Size, room, Levels);
                Version++;
                _taken.Clear();
                _sky = null;
            }
            if (wantsSky)
            {
                // With the sky of a perspective camera: an orthographic one shows none, but things reflect it all the same.
                ctx.Environment.Collect(scene, clear, perspective: true, ctx.Textures);
                moved = true;
                var e = ctx.Environment;
                var look = new SkyLook(e.Gradient, e.Panorama, e.Panorama?.Version ?? 0, e.PanoramaRotation, e.Brightness, e.Fog.Color, e.FogOnSky);
                if (_sky is null || _sky != look && _frame - _skyFrame >= 10) // a day that goes by needs no new one in each frame
                {
                    (_sky, _skyFrame) = (look, _frame);
                    Take(ctx, Vector3.Zero, clear, 0, things: false, draw);
                }
                Sky = e.ReflectionIntensity;
            }

            // In the editor things are moved around, so the rooms are looked at again when something has changed and stands still.
            bool settled = true;
            if (ctx.IsEditorView && _probes.Count > 0 && _frame % 30 == 0)
            {
                ulong around = ShadowCache.Mix(Signature(scene), (ulong)ctx.Baked.Changes);
                (settled, _around) = (around == _around, around);
            }
            bool tookOne = false;
            foreach (var probe in _probes)
            {
                var eye = probe.Transform.Position + probe.Offset;
                bool first = !_taken.TryGetValue(probe, out var taken);
                bool old = !first && (taken!.Requests != probe.Requests || taken.Eye != eye || ctx.IsEditorView && settled && _around != 0 && taken.Around != _around);
                if (first) _taken[probe] = taken = new Taken { Slot = Enumerable.Range(1, ReflectionProbe.Max).First(s => _taken.Values.All(t => t.Slot != s)) };
                if (!first && (!old || tookOne)) continue; // one in a frame, except at the start
                (taken!.Eye, taken.Requests, taken.Around) = (eye, probe.Requests, _around);
                if (!moved) ctx.Environment.Collect(scene, clear, perspective: true, ctx.Textures);
                (moved, tookOne) = (true, true);
                Take(ctx, eye, clear, taken.Slot, things: true, draw);
            }
            if (moved)
            {
                ctx.Camera = main.Camera;
                ctx.Frame.SetTarget(main.Target);
                ctx.Environment.Collect(scene, clear, main.Camera.Projection == CameraProjection.Perspective, ctx.Textures);
            }
        }

        // The smallest first: the shader takes the first box a point is in.
        _probes.Sort((a, b) => Volume(a).CompareTo(Volume(b)));
        foreach (var probe in _probes)
        {
            var box = probe.Box;
            Probes[Count++] = new GpuProbe
            {
                Center = new Vector4((box.Min + box.Max) * 0.5f, _taken[probe].Slot),
                Half = new Vector4((box.Max - box.Min) * 0.5f, MathF.Max(probe.Blend, 0.001f)),
                Eye = new Vector4(_taken[probe].Eye, probe.BoxProjection ? -probe.Intensity : probe.Intensity),
            };
        }
    }

    static float Volume(ReflectionProbe p) => MathF.Abs(p.Size.X * p.Size.Y * p.Size.Z);

    void Take(RenderContext ctx, Vector3 eye, Color clear, int slot, bool things, Action<bool> draw)
    {
        _seen ??= new CubeTextureArray(device, Size, 1, CubeFilter.LevelsOf(Size));
        _face ??= new RenderTarget(device, Size, Size, "reflection", GraphicsDevice.HdrFormat);
        for (int face = 0; face < 6; face++)
        {
            var (yaw, pitch) = CubeTextureArray.LookInto(face);
            var camera = new Camera { Yaw = yaw, Pitch = pitch, Distance = 1, FieldOfView = 90, Near = 0.05f, Far = 1000 };
            camera.Target = eye + camera.Forward;
            ctx.Camera = camera;
            ctx.Frame.SetTarget(_face);
            draw(things);
            _filter.Copy(ctx.Frame, _face.Color, _seen, face);
            ctx.Frame.Flush(); // the next face is drawn with other numbers in the same buffers
        }
        _filter.Blur(ctx.Frame, _seen, _maps!, slot);
    }

    /// <summary>A number for how things stand and how they are lit.</summary>
    static ulong Signature(Scene scene)
    {
        ulong hash = 1;
        static ulong Number(float a, float b) => (ulong)BitConverter.SingleToUInt32Bits(a) << 32 | BitConverter.SingleToUInt32Bits(b);
        foreach (var r in scene.ComponentsOf<MeshRenderer>())
        {
            if (!r.IsActive) continue;
            hash = ShadowCache.Mix(hash, r.Transform.WorldMatrix);
            hash = ShadowCache.Mix(hash, (ulong)string.GetHashCode(r.Mesh) << 32 ^ (uint)string.GetHashCode(r.Model) ^ (ulong)(Materials.Get(r.Material)?.Version ?? 0) << 16);
            hash = ShadowCache.Mix(hash, (ulong)string.GetHashCode(r.Material));
            hash = ShadowCache.Mix(ShadowCache.Mix(hash, Number(r.Tint.R, r.Tint.G)), Number(r.Tint.B, r.Tint.A));
        }
        foreach (var l in scene.ComponentsOf<Light>())
        {
            if (!l.IsActive) continue;
            hash = ShadowCache.Mix(hash, l.Transform.WorldMatrix);
            hash = ShadowCache.Mix(ShadowCache.Mix(hash, Number(l.Color.R, l.Color.G)), Number(l.Color.B, l.Intensity));
            hash = ShadowCache.Mix(ShadowCache.Mix(hash, Number(l.Range, l.SpotAngle)), (ulong)l.Type << 1 | (l.Shadows ? 1u : 0));
        }
        return Math.Max(hash, 1);
    }

    public void Dispose()
    {
        _none.Dispose();
        _maps?.Dispose();
        _seen?.Dispose();
        _face?.Dispose();
        _filter.Dispose();
    }
}
