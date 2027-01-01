using System.Diagnostics;
using System.Numerics;
using System.Runtime.InteropServices;
using Ephir.Graphics;
using Ephir.Render2D;
using TextureFormat = Silk.NET.WebGPU.TextureFormat;

namespace Ephir.Scenes.Rendering;

[StructLayout(LayoutKind.Sequential)]
struct LensGlobals
{
    /// <summary>Width and height in pixels, and 1 / each.</summary>
    public Vector4 Size;
    /// <summary>near, far, 1 = orthographic, a number that is different in each frame.</summary>
    public Vector4 Depth;
    /// <summary>xy: half the width and height of the view at a distance of 1 (orthographic: everywhere). zw: how far the picture is shifted.</summary>
    public Vector4 View;
    /// <summary>radius, strength.</summary>
    public Vector4 Occlusion;
    public Vector4 FogColor, Fog;
    /// <summary>focus distance, half the range that is sharp, widest blur in pixels, 1 = focus on the middle of the picture.</summary>
    public Vector4 Focus;
    /// <summary>darkest and brightest exposure in stops, and how much of the way there: of the exposure, and of the focus.</summary>
    public Vector4 Adapt;
    /// <summary>x: 1 = there is a history of this view.</summary>
    public Vector4 History;
    /// <summary>From a place in this picture to where it was in the last one, both from -1 to 1 and with depth.</summary>
    public Matrix4x4 Reproject;
}

/// <summary>
/// The steps of a <see cref="PostState"/> that work like an eye or a lens, on the scene's light and depth: soft shade in
/// corners (SSAO), smooth edges from several frames (TAA), depth of field, and exposure that adapts.
/// </summary>
sealed class LensEffects(GraphicsDevice device, Texture2D none) : IDisposable
{
    static readonly string Wgsl = FogSettings.Wgsl + """
        struct Globals {
            size: vec4<f32>, depth: vec4<f32>, view: vec4<f32>,
            occlusion: vec4<f32>, fog_color: vec4<f32>, fog: vec4<f32>,
            focus: vec4<f32>, adapt: vec4<f32>, history: vec4<f32>,
            reproject: mat4x4<f32>,
        };
        @group(0) @binding(0) var<uniform> g: Globals;
        @group(0) @binding(1) var source: texture_2d<f32>;
        @group(0) @binding(2) var smp: sampler;
        @group(0) @binding(3) var other: texture_2d<f32>;
        @group(0) @binding(4) var depth: texture_depth_2d;

        struct VsOut { @builtin(position) position: vec4<f32>, @location(0) uv: vec2<f32> };
        @vertex fn vs_main(@builtin(vertex_index) k: u32) -> VsOut {
            let p = vec2<f32>(f32(k & 1u) * 4.0 - 1.0, f32(k >> 1u) * 4.0 - 1.0);
            var o: VsOut;
            o.position = vec4<f32>(p, 0.0, 1.0);
            o.uv = vec2<f32>(p.x * 0.5 + 0.5, 0.5 - p.y * 0.5);
            return o;
        }
        fn tap(uv: vec2<f32>) -> vec4<f32> { return textureSampleLevel(source, smp, uv, 0.0); }

        fn depth_at(p: vec2<i32>) -> f32 { return textureLoad(depth, clamp(p, vec2<i32>(0), vec2<i32>(g.size.xy) - 1), 0); }
        // In world units along the view.
        fn distance_of(d: f32) -> f32 {
            if (g.depth.z > 0.5) { return g.depth.x + d * (g.depth.y - g.depth.x); }
            return g.depth.x * g.depth.y / (g.depth.y - d * (g.depth.y - g.depth.x));
        }
        // What a pixel shows, seen from the camera: x right, y up, z away.
        fn seen_at(p: vec2<i32>) -> vec3<f32> {
            let q = clamp(p, vec2<i32>(0), vec2<i32>(g.size.xy) - 1);
            let z = distance_of(textureLoad(depth, q, 0));
            let at = (vec2<f32>(q) + 0.5) * g.size.zw;
            let s = vec2<f32>(at.x * 2.0 - 1.0, 1.0 - at.y * 2.0) - g.view.zw;
            return vec3<f32>(s * g.view.xy * select(z, 1.0, g.depth.z > 0.5), z);
        }
        fn noise(p: vec2<f32>) -> f32 { return fract(52.9829189 * fract(dot(p, vec2<f32>(0.06711056, 0.00583715)))); }

        // ---- SSAO (after McGuire's "Alchemy"), in half the size: how much open there is, and the distance

        @fragment fn fs_ao(i: VsOut) -> @location(0) vec4<f32> {
            let at = vec2<i32>(i.position.xy) * 2;
            let d = depth_at(at);
            let c = seen_at(at);
            if (d >= 1.0) { return vec4<f32>(1.0, c.z, 0.0, 1.0); }
            // The surface's direction, from the neighbors that are on it too.
            let l = c - seen_at(at - vec2<i32>(1, 0)); let r = seen_at(at + vec2<i32>(1, 0)) - c;
            let u = c - seen_at(at - vec2<i32>(0, 1)); let b = seen_at(at + vec2<i32>(0, 1)) - c;
            var n = normalize(cross(select(r, l, abs(l.z) < abs(r.z)), select(b, u, abs(u.z) < abs(b.z))));
            if (dot(n, select(c, vec3<f32>(0.0, 0.0, 1.0), g.depth.z > 0.5)) > 0.0) { n = -n; }

            let radius = g.occlusion.x;
            let reach = min(radius * 0.5 * g.size.y / (g.view.y * select(c.z, 1.0, g.depth.z > 0.5)), g.size.y * 0.3);
            if (reach < 1.5) { return vec4<f32>(1.0, c.z, 0.0, 1.0); }
            let turn = noise(i.position.xy + 5.588238 * g.depth.w) * 6.2831853;
            let r2 = radius * radius;
            var sum = 0.0;
            for (var k = 0; k < 14; k++) {
                let a = (f32(k) + 0.5) / 14.0;
                let angle = turn + f32(k) * 2.3999632;
                let v = seen_at(at + vec2<i32>(vec2<f32>(cos(angle), sin(angle)) * (a * reach + 1.0))) - c;
                let vv = dot(v, v);
                // How far up it stands from the surface, less the small errors of the depth.
                sum += max(1.0 - vv / r2, 0.0) * max(dot(v, n) - 0.002 * c.z - 0.01 * radius, 0.0) / sqrt(vv + 0.0001 * r2);
            }
            return vec4<f32>(clamp(1.0 - sum / 14.0 * 3.2 * g.occlusion.y, 0.0, 1.0), c.z, 0.0, 1.0);
        }
        // Takes out the noise, but doesn't mix what is near with what is far behind it.
        fn ao_blurred(p: vec2<i32>, step: vec2<i32>) -> vec4<f32> {
            let size = vec2<i32>(textureDimensions(source)) - 1;
            let c = textureLoad(source, p, 0);
            var sum = c.r;
            var weight = 1.0;
            for (var k = -4; k <= 4; k++) {
                if (k == 0) { continue; }
                let s = textureLoad(source, clamp(p + step * k, vec2<i32>(0), size), 0);
                let w = exp(-0.1 * f32(k * k)) * max(1.0 - abs(s.g - c.g) / (0.03 * c.g), 0.0);
                sum += s.r * w;
                weight += w;
            }
            return vec4<f32>(sum / weight, c.g, 0.0, 1.0);
        }
        @fragment fn fs_ao_across(i: VsOut) -> @location(0) vec4<f32> { return ao_blurred(vec2<i32>(i.position.xy), vec2<i32>(1, 0)); }
        @fragment fn fs_ao_down(i: VsOut) -> @location(0) vec4<f32> { return ao_blurred(vec2<i32>(i.position.xy), vec2<i32>(0, 1)); }
        // other: the shade
        @fragment fn fs_ao_apply(i: VsOut) -> @location(0) vec4<f32> {
            let p = vec2<i32>(i.position.xy);
            let color = textureLoad(source, p, 0).rgb;
            let d = depth_at(p);
            if (d >= 1.0) { return vec4<f32>(color, 1.0); }
            let z = distance_of(d);
            let size = vec2<i32>(textureDimensions(other)) - 1;
            let at = vec2<f32>(p) * 0.5;
            let base = vec2<i32>(floor(at));
            let f = fract(at);
            var sum = 0.0;
            var weight = 0.0001;
            for (var k = 0; k < 4; k++) {
                let o = vec2<i32>(k & 1, k >> 1u);
                let s = textureLoad(other, clamp(base + o, vec2<i32>(0), size), 0);
                let near = mix(1.0 - f, f, vec2<f32>(o));
                let w = (near.x * near.y + 0.001) / (0.001 + abs(s.g - z) / z);
                sum += s.r * w;
                weight += w;
            }
            var open = sum / weight;
            // It is shade from the soft light all around: where a lamp or the sun shines there is less of it, and fog lies in front.
            let bright = max(color.r, max(color.g, color.b));
            open = mix(open, 1.0, 0.6 * smoothstep(0.5, 2.0, bright));
            open = mix(open, 1.0, ephir_fog_at(z, g.fog_color, g.fog));
            return vec4<f32>(color * open, 1.0);
        }

        // ---- TAA: each frame is shifted by a part of a pixel and mixed with the ones before. other: the history

        // Very bright pixels would flicker if they counted for all they are.
        fn calm(c: vec3<f32>) -> vec3<f32> { return c / (1.0 + max(c.r, max(c.g, c.b))); }
        fn wild(c: vec3<f32>) -> vec3<f32> { return c / max(1.0 - max(c.r, max(c.g, c.b)), 0.0001); }
        fn current(p: vec2<i32>) -> vec3<f32> {
            return calm(clamp(textureLoad(source, clamp(p, vec2<i32>(0), vec2<i32>(g.size.xy) - 1), 0).rgb, vec3<f32>(0.0), vec3<f32>(60000.0)));
        }
        fn past(uv: vec2<f32>) -> vec3<f32> { return calm(max(textureSampleLevel(other, smp, uv, 0.0).rgb, vec3<f32>(0.0))); }

        @fragment fn fs_taa(i: VsOut) -> @location(0) vec4<f32> {
            let p = vec2<i32>(i.position.xy);
            let now = current(p);
            if (g.history.x < 0.5) { return vec4<f32>(wild(now), 1.0); }
            var mean = vec3<f32>(0.0);
            var square = vec3<f32>(0.0);
            var low = now;
            var high = now;
            var nearest = vec3<f32>(0.0, 0.0, 1.0);
            for (var y = -1; y <= 1; y++) {
                for (var x = -1; x <= 1; x++) {
                    let o = vec2<i32>(x, y);
                    let c = current(p + o);
                    mean += c;
                    square += c * c;
                    low = min(low, c);
                    high = max(high, c);
                    let d = depth_at(p + o);
                    if (d < nearest.z) { nearest = vec3<f32>(vec2<f32>(o), d); }
                }
            }
            mean /= 9.0;
            let spread = sqrt(max(square / 9.0 - mean * mean, vec3<f32>(0.0)));
            low = max(low, mean - spread * 1.25);
            high = min(high, mean + spread * 1.25);

            // Where the nearest thing around here was in the last frame: its edge moves with it.
            let uv = i.uv + nearest.xy * g.size.zw;
            let s = vec2<f32>(uv.x * 2.0 - 1.0, 1.0 - uv.y * 2.0) - g.view.zw;
            let was = g.reproject * vec4<f32>(s, nearest.z, 1.0);
            let before = vec2<f32>(was.x / was.w * 0.5 + 0.5, 0.5 - was.y / was.w * 0.5);
            let here = vec2<f32>(s.x * 0.5 + 0.5, 0.5 - s.y * 0.5);
            let old_uv = i.uv + (before - here);
            if (was.w <= 0.0 || any(old_uv < vec2<f32>(0.0)) || any(old_uv > vec2<f32>(1.0))) { return vec4<f32>(wild(now), 1.0); }

            // Catmull-Rom in 5 reads (Jimenez): a plain one would blur the history more in every frame.
            let at = old_uv * g.size.xy;
            let c1 = floor(at - 0.5) + 0.5;
            let f = at - c1;
            let w0 = f * (-0.5 + f * (1.0 - 0.5 * f));
            let w1 = 1.0 + f * f * (-2.5 + 1.5 * f);
            let w2 = f * (0.5 + f * (2.0 - 1.5 * f));
            let w3 = f * f * (-0.5 + 0.5 * f);
            let w12 = w1 + w2;
            let t0 = (c1 - 1.0) * g.size.zw;
            let t3 = (c1 + 2.0) * g.size.zw;
            let t12 = (c1 + w2 / w12) * g.size.zw;
            let weights = vec4<f32>(w12.x * w0.y, w0.x * w12.y, w3.x * w12.y, w12.x * w3.y);
            let middle = w12.x * w12.y;
            var old = past(vec2<f32>(t12.x, t0.y)) * weights.x + past(vec2<f32>(t0.x, t12.y)) * weights.y + past(t12) * middle
                + past(vec2<f32>(t3.x, t12.y)) * weights.z + past(vec2<f32>(t12.x, t3.y)) * weights.w;
            old /= weights.x + weights.y + weights.z + weights.w + middle;

            // What can't be here now is gone: pull it to the colors around.
            let center = (low + high) * 0.5;
            let half = (high - low) * 0.5 + 0.0001;
            let away = abs((old - center) / half);
            let most = max(away.x, max(away.y, away.z));
            if (most > 1.0) { old = center + (old - center) / most; }
            return vec4<f32>(wild(clamp(mix(old, now, 0.1), vec3<f32>(0.0), vec3<f32>(0.9999))), 1.0);
        }

        // ---- depth of field. The blur of a pixel is below 0 in front of what is sharp, above behind it; in pixels of the full picture

        fn blur_of(z: f32, focus: f32) -> f32 {
            let off = z - focus;
            return sign(off) * clamp(max(abs(off) - g.focus.y, 0.0) / max(z, 0.01), 0.0, 1.0) * g.focus.z;
        }
        // other: exposure and focus (see fs_adapt)
        fn focus_now() -> f32 { return select(g.focus.x, textureLoad(other, vec2<i32>(0), 0).g, g.focus.w > 0.5); }
        // Half the size, with the blur in alpha: the one in front of the four pixels.
        @fragment fn fs_focus_half(i: VsOut) -> @location(0) vec4<f32> {
            let p = vec2<i32>(i.position.xy) * 2;
            let focus = focus_now();
            var sum = vec3<f32>(0.0);
            var weight = 0.0;
            var blur = 1000.0;
            for (var k = 0; k < 4; k++) {
                let q = min(p + vec2<i32>(k & 1, k >> 1u), vec2<i32>(g.size.xy) - 1);
                let c = clamp(textureLoad(source, q, 0).rgb, vec3<f32>(0.0), vec3<f32>(1000.0));
                let w = 1.0 / (1.0 + max(c.r, max(c.g, c.b)));
                sum += c * w;
                weight += w;
                blur = min(blur, blur_of(distance_of(depth_at(q)), focus));
            }
            return vec4<f32>(sum / weight, blur);
        }
        // Every point is a disc as big as its blur. In alpha: how much of the pixel discs from in front cover.
        @fragment fn fs_focus_blur(i: VsOut) -> @location(0) vec4<f32> {
            let size = vec2<f32>(textureDimensions(source));
            let here = textureSampleLevel(source, smp, i.uv, 0.0);
            let widest = g.focus.z * 0.5;
            var sum = here.rgb;
            var weight = 1.0;
            var front = 0.0;
            for (var k = 0; k < 64; k++) {
                let r = sqrt((f32(k) + 0.5) / 64.0) * widest;
                let angle = f32(k) * 2.3999632;
                let s = textureSampleLevel(source, smp, i.uv + vec2<f32>(cos(angle), sin(angle)) * r / size, 0.0);
                // What is behind doesn't spread over something sharp in front of it.
                let disc = select(min(s.a, max(here.a, 0.0)), -s.a, s.a < 0.0) * 0.5;
                let w = clamp(disc - r + 1.0, 0.0, 1.0);
                sum += s.rgb * w;
                weight += w;
                front += select(0.0, w, s.a < 0.0);
            }
            return vec4<f32>(sum / weight, clamp(front / 32.0, 0.0, 1.0));
        }
        // other: the blurred picture, which covers this one where something in front is out of focus.
        @fragment fn fs_focus_apply(i: VsOut) -> @location(0) vec4<f32> {
            let sharp = textureLoad(source, vec2<i32>(i.position.xy), 0).rgb;
            let soft = textureSampleLevel(other, smp, i.uv, 0.0);
            return vec4<f32>(mix(sharp, soft.rgb, soft.a), 1.0);
        }
        // source: the blurred picture. Drawn over the sharp one, as much as the pixel itself is out of focus.
        @fragment fn fs_focus_far(i: VsOut) -> @location(0) vec4<f32> {
            let blur = abs(blur_of(distance_of(depth_at(vec2<i32>(i.position.xy))), focus_now()));
            return vec4<f32>(tap(i.uv).rgb, smoothstep(0.5, 2.5, blur));
        }
        @fragment fn fs_copy(i: VsOut) -> @location(0) vec4<f32> { return textureLoad(source, vec2<i32>(i.position.xy), 0); }

        // ---- exposure: the average brightness in stops (r), weighted (g)

        @fragment fn fs_bright(i: VsOut) -> @location(0) vec4<f32> {
            var sum = vec2<f32>(0.0);
            for (var y = 0; y < 4; y++) {
                for (var x = 0; x < 4; x++) {
                    let uv = i.uv + (vec2<f32>(f32(x), f32(y)) - 1.5) / 256.0;
                    let light = dot(clamp(tap(uv).rgb, vec3<f32>(0.0), vec3<f32>(60000.0)), vec3<f32>(0.2126, 0.7152, 0.0722));
                    let off = uv * 2.0 - 1.0;
                    let w = exp(-1.5 * dot(off, off)); // the middle counts most
                    sum += vec2<f32>(log2(max(light, 0.0005)), 1.0) * w;
                }
            }
            return vec4<f32>(sum / 16.0, 0.0, 1.0);
        }
        @fragment fn fs_average(i: VsOut) -> @location(0) vec4<f32> {
            let o = 1.0 / vec2<f32>(textureDimensions(source));
            return (tap(i.uv + vec2<f32>(-o.x, -o.y)) + tap(i.uv + vec2<f32>(o.x, -o.y)) + tap(i.uv + vec2<f32>(-o.x, o.y)) + tap(i.uv + o)) * 0.25;
        }
        // r: what to multiply the light with, g: the distance of what is in the middle. other: the same of the last frame
        @fragment fn fs_adapt(i: VsOut) -> @location(0) vec4<f32> {
            let s = textureLoad(source, vec2<i32>(0), 0);
            let goal = clamp(log2(0.18) - s.r / max(s.g, 0.0001), g.adapt.x, g.adapt.y);
            let middle = vec2<i32>(g.size.xy * 0.5);
            var z = 1e9;
            for (var k = 0; k < 9; k++) { z = min(z, distance_of(depth_at(middle + vec2<i32>(k % 3 - 1, k / 3 - 1) * 4))); }
            let old = textureLoad(other, vec2<i32>(0), 0).rg;
            let stops = mix(log2(max(old.r, 0.00001)), goal, g.adapt.z);
            return vec4<f32>(exp2(stops), 1.0 / mix(1.0 / max(old.g, 0.001), 1.0 / max(z, 0.001), g.adapt.w), 0.0, 1.0);
        }
        """;

    static readonly GroupBinding[][] Groups =
        [[new(0, BindingKind.Uniform), new(1, BindingKind.Texture), new(2, BindingKind.Sampler), new(3, BindingKind.Texture), new(4, BindingKind.Depth)]];

    readonly Dictionary<(string Entry, TextureFormat Format, BlendMode Blend), RenderPipeline> _pipelines = [];
    readonly Dictionary<(Texture2D Source, Texture2D Other), BindGroupCache> _groups = [];
    Shader? _shader;
    UniformBuffer<LensGlobals>? _globals;

    readonly Dictionary<string, Texture2D> _images = [];
    RenderTarget _scene = null!;
    Camera? _camera;
    bool _editorView, _hasHistory, _hasAdapted;
    Matrix4x4 _lastView;
    int _frame;
    readonly Stopwatch _clock = new();

    /// <summary>What the light is multiplied with (red), as one pixel; white without auto exposure.</summary>
    public Texture2D Exposure { get; private set; } = none;
    readonly Texture2D white = none;

    /// <summary>Where the picture is shifted to in this frame, in parts of a pixel from the middle: 8 places around it.</summary>
    internal static Vector2 Shift(int frame)
    {
        static float Halton(int i, int b)
        {
            float f = 1, r = 0;
            for (; i > 0; i /= b) r += (f /= b) * (i % b);
            return r;
        }
        int k = frame % 8 + 1;
        return new Vector2(Halton(k, 2) - 0.5f, Halton(k, 3) - 0.5f);
    }

    /// <summary>Call before the scene is drawn with <paramref name="camera"/>.</summary>
    public void Prepare(Camera camera, PostState state, int width, int height)
    {
        _frame++;
        if (!state.Has(PostStepKind.Taa))
        {
            _hasHistory = false;
            return;
        }
        var shift = Shift(_frame);
        camera.Shift = new Vector2(shift.X * 2 / Math.Max(width, 1), shift.Y * 2 / Math.Max(height, 1));
    }

    /// <summary>Call before the steps of a frame.</summary>
    public void Begin(RenderContext ctx, PostState state, RenderTarget scene)
    {
        _scene = scene;
        var camera = ctx.Camera;
        if (_camera != camera || _editorView != ctx.IsEditorView) (_hasHistory, _hasAdapted) = (false, false); // another view
        (_camera, _editorView) = (camera, ctx.IsEditorView);

        bool ortho = camera.Projection == CameraProjection.Orthographic;
        float aspect = (float)scene.Width / scene.Height, tan = ortho ? camera.OrthoSize * 0.5f : MathF.Tan(camera.FieldOfView * MathF.PI / 360f);
        var shift = camera.Shift;
        camera.Shift = default;
        var view = camera.ViewProjection(aspect);
        camera.Shift = shift;
        Matrix4x4.Invert(view, out var back);

        float passed = _clock.IsRunning ? Math.Min((float)_clock.Elapsed.TotalSeconds, 0.1f) : 0;
        _clock.Restart();
        float Share(float speed) => _hasAdapted ? 1 - MathF.Exp(-passed * speed) : 1;
        bool taa = state.Has(PostStepKind.Taa);
        _globals ??= new UniformBuffer<LensGlobals>(device);
        _globals.Write(new LensGlobals
        {
            Size = new Vector4(scene.Width, scene.Height, 1f / scene.Width, 1f / scene.Height),
            Depth = new Vector4(camera.Near, camera.Far, ortho ? 1 : 0, taa ? _frame % 8 : 0), // noise that changes needs TAA to smooth it
            View = new Vector4(tan * aspect, tan, shift.X, shift.Y),
            Occlusion = new Vector4(state.OcclusionRadius, state.OcclusionIntensity, 0, 0),
            FogColor = ctx.Environment.Fog.Color,
            Fog = ctx.Environment.Fog.Params,
            Focus = new Vector4(state.FocusDistance, state.FocusRange * 0.5f, state.FocusBlur * scene.Height, state.AutoFocus ? 1 : 0),
            Adapt = new Vector4(state.MinExposure, state.MaxExposure, Share(state.AdaptationSpeed), Share(4)),
            History = new Vector4(_hasHistory ? 1 : 0, 0, 0, 0),
            Reproject = back * _lastView,
        });
        _lastView = view;
        Exposure = white;
    }

    Texture2D Image(string name, int width, int height)
    {
        if (_images.TryGetValue(name, out var image)) return image;
        return _images[name] = Texture2D.CreateRenderable(device, Math.Max(width, 1), Math.Max(height, 1), GraphicsDevice.HdrFormat, name);
    }

    int HalfWidth => (_scene.Width + 1) / 2;
    int HalfHeight => (_scene.Height + 1) / 2;

    public void Occlusion(Frame frame, Texture2D source, Texture2D target)
    {
        Texture2D one = Image("ssao 1", HalfWidth, HalfHeight), two = Image("ssao 2", HalfWidth, HalfHeight);
        Draw(frame, "fs_ao", source, white, one);
        Draw(frame, "fs_ao_across", one, white, two);
        Draw(frame, "fs_ao_down", two, white, one);
        Draw(frame, "fs_ao_apply", source, one, target);
    }

    /// <returns>The picture so far; the next step reads it.</returns>
    public Texture2D Smooth(Frame frame, Texture2D source)
    {
        var now = Image($"history {_frame % 2}", _scene.Width, _scene.Height);
        Draw(frame, "fs_taa", source, Image($"history {(_frame + 1) % 2}", _scene.Width, _scene.Height), now);
        _hasHistory = true;
        return now;
    }

    /// <summary>Looks how bright the picture is and how far away its middle, for <see cref="Exposure"/> and <see cref="Focus"/>.</summary>
    public void Adapt(Frame frame, Texture2D source, bool exposure)
    {
        Texture2D a = Image("brightness 64", 64, 64), b = Image("brightness 16", 16, 16), c = Image("brightness 4", 4, 4), d = Image("brightness 1", 1, 1);
        Draw(frame, "fs_bright", source, white, a);
        Draw(frame, "fs_average", a, white, b);
        Draw(frame, "fs_average", b, white, c);
        Draw(frame, "fs_average", c, white, d);
        var now = Image($"adapted {_frame % 2}", 1, 1);
        Draw(frame, "fs_adapt", d, Image($"adapted {(_frame + 1) % 2}", 1, 1), now);
        _hasAdapted = true;
        if (exposure) Exposure = now;
    }

    public void Focus(Frame frame, Texture2D source, Texture2D target, bool auto)
    {
        Texture2D half = Image("focus half", HalfWidth, HalfHeight), soft = Image("focus soft", HalfWidth, HalfHeight);
        var adapted = auto ? Image($"adapted {_frame % 2}", 1, 1) : white;
        Draw(frame, "fs_focus_half", source, adapted, half);
        Draw(frame, "fs_focus_blur", half, white, soft);
        // First what is soft behind the sharp things, by each pixel's own blur; then what is in front covers them.
        var mixed = Image("focus mixed", _scene.Width, _scene.Height);
        Draw(frame, "fs_copy", source, white, mixed);
        Draw(frame, "fs_focus_far", soft, adapted, mixed, BlendMode.Alpha);
        Draw(frame, "fs_focus_apply", mixed, soft, target);
    }

    void Draw(Frame frame, string entry, Texture2D source, Texture2D other, Texture2D target, BlendMode blend = BlendMode.Opaque)
    {
        using var pass = frame.BeginImagePass(target, keep: blend != BlendMode.Opaque);
        var pipeline = PipelineFor(entry, pass.ColorFormat, blend);
        if (!_groups.TryGetValue((source, other), out var groups)) _groups[(source, other)] = groups = new BindGroupCache();
        pass.SetPipeline(pipeline);
        pass.SetBindGroup(0, groups.For(pipeline, p => BindGroup.Create(device, p, 0, BindingEntry.Uniform(0, _globals!), BindingEntry.Texture(1, source),
            BindingEntry.Sampler(2, _scene.Color), BindingEntry.Texture(3, other), BindingEntry.Depth(4, _scene))));
        pass.Draw(3);
    }

    RenderPipeline PipelineFor(string entry, TextureFormat format, BlendMode blend)
    {
        if (_pipelines.TryGetValue((entry, format, blend), out var found)) return found;
        _shader ??= Shader.FromWgsl(device, Wgsl, "lens effects") ?? throw new InvalidOperationException("The lens effects' shader failed to compile.");
        return _pipelines[(entry, format, blend)] = RenderPipeline.Create(device, new RenderPipelineSettings
        {
            Shader = _shader,
            FragmentEntry = entry,
            Label = $"lens effects ({entry})",
            Blend = blend,
            DepthBuffer = false,
            TargetFormat = format,
            Groups = Groups,
        }) ?? throw new InvalidOperationException($"The lens effects' pipeline {entry} failed to build.");
    }

    /// <summary>Frees the images; call when the scene's target goes.</summary>
    public void Release()
    {
        foreach (var g in _groups.Values) g.Dispose();
        _groups.Clear();
        foreach (var t in _images.Values) t.Dispose();
        _images.Clear();
        (_hasHistory, _hasAdapted) = (false, false);
        Exposure = white;
    }

    public void Dispose()
    {
        Release();
        foreach (var p in _pipelines.Values) p.Dispose();
        _pipelines.Clear();
        _shader?.Dispose();
        _globals?.Dispose();
    }
}
