using System.Numerics;
using System.Runtime.InteropServices;
using Ephir.Graphics;
using TextureFormat = Silk.NET.WebGPU.TextureFormat;

namespace Ephir.Scenes.Rendering;

[StructLayout(LayoutKind.Sequential)]
struct PostGlobals
{
    /// <summary>What each of red, green and blue turns into.</summary>
    public Vector4 Red, Green, Blue;
    /// <summary>contrast, saturation, tone mapping, strength of the glow.</summary>
    public Vector4 Grade;
    /// <summary>threshold, spread.</summary>
    public Vector4 Bloom;
    /// <summary>w: intensity.</summary>
    public Vector4 Vignette;
    /// <summary>x: where the vignette starts, 0 middle .. 1 corner. y: size of the table of colors, 0 = none. z: its strength.</summary>
    public Vector4 VignetteShape;
}

/// <summary>Runs the steps of a <see cref="PostState"/>: the scene is drawn into <see cref="Begin"/>'s target, and <see cref="Run"/> puts the result where it belongs.</summary>
sealed class PostProcessor(GraphicsDevice device, MaterialCache materials, TextureCache textures) : IDisposable
{
    const string Wgsl = """
        struct Globals {
            red: vec4<f32>, green: vec4<f32>, blue: vec4<f32>,
            grade: vec4<f32>,
            bloom: vec4<f32>,
            vignette: vec4<f32>, vignette_shape: vec4<f32>,
        };
        @group(0) @binding(0) var<uniform> g: Globals;
        @group(0) @binding(1) var source: texture_2d<f32>;
        @group(0) @binding(2) var smp: sampler;
        @group(0) @binding(3) var glow: texture_2d<f32>;
        @group(0) @binding(4) var exposure: texture_2d<f32>;
        @group(0) @binding(5) var lut: texture_2d<f32>;

        struct VsOut { @builtin(position) position: vec4<f32>, @location(0) uv: vec2<f32> };

        // One triangle over the whole view.
        @vertex fn vs_main(@builtin(vertex_index) k: u32) -> VsOut {
            let p = vec2<f32>(f32(k & 1u) * 4.0 - 1.0, f32(k >> 1u) * 4.0 - 1.0);
            var o: VsOut;
            o.position = vec4<f32>(p, 0.0, 1.0);
            o.uv = vec2<f32>(p.x * 0.5 + 0.5, 0.5 - p.y * 0.5);
            return o;
        }

        fn tap(uv: vec2<f32>) -> vec3<f32> { return textureSampleLevel(source, smp, uv, 0.0).rgb; }
        fn pixel() -> vec2<f32> { return 1.0 / vec2<f32>(textureDimensions(source)); }

        // ---- glow: blurred while it is made smaller, and again while it is made bigger (Jimenez, "Next Generation Post Processing in Call of Duty")

        // What the eye or the camera has adapted to: 1 without auto exposure.
        fn adapted() -> f32 { return textureLoad(exposure, vec2<i32>(0), 0).r; }

        // What light has above the threshold. Broken and endless values would spread over the whole picture.
        fn bright(uv: vec2<f32>) -> vec3<f32> {
            let c = clamp(tap(uv), vec3<f32>(0.0), vec3<f32>(1000.0));
            let level = max(c.r, max(c.g, c.b)) * adapted();
            return c * max(level - g.bloom.x, 0.0) / max(level, 0.0001);
        }
        // The average of 4, where a single very bright pixel counts less: it would flicker as it moves.
        fn calm(a: vec3<f32>, b: vec3<f32>, c: vec3<f32>, d: vec3<f32>) -> vec4<f32> {
            let w = 1.0 / (1.0 + vec4<f32>(max(a.r, max(a.g, a.b)), max(b.r, max(b.g, b.b)), max(c.r, max(c.g, c.b)), max(d.r, max(d.g, d.b))));
            return vec4<f32>(a * w.x + b * w.y + c * w.z + d * w.w, w.x + w.y + w.z + w.w);
        }
        @fragment fn fs_bright(i: VsOut) -> @location(0) vec4<f32> {
            let p = pixel();
            let a = bright(i.uv + p * vec2<f32>(-2.0, -2.0)); let b = bright(i.uv + p * vec2<f32>(0.0, -2.0)); let c = bright(i.uv + p * vec2<f32>(2.0, -2.0));
            let d = bright(i.uv + p * vec2<f32>(-2.0, 0.0)); let e = bright(i.uv); let f = bright(i.uv + p * vec2<f32>(2.0, 0.0));
            let h = bright(i.uv + p * vec2<f32>(-2.0, 2.0)); let j = bright(i.uv + p * vec2<f32>(0.0, 2.0)); let k = bright(i.uv + p * vec2<f32>(2.0, 2.0));
            let l = bright(i.uv + p * vec2<f32>(-1.0, -1.0)); let m = bright(i.uv + p * vec2<f32>(1.0, -1.0));
            let n = bright(i.uv + p * vec2<f32>(-1.0, 1.0)); let o = bright(i.uv + p * vec2<f32>(1.0, 1.0));
            let sum = calm(l, m, n, o) * 0.5 + (calm(a, b, d, e) + calm(b, c, e, f) + calm(d, e, h, j) + calm(e, f, j, k)) * 0.125;
            return vec4<f32>(sum.rgb / sum.w, 1.0);
        }
        @fragment fn fs_smaller(i: VsOut) -> @location(0) vec4<f32> {
            let p = pixel();
            var sum = tap(i.uv) * 0.125;
            sum += (tap(i.uv + p * vec2<f32>(-1.0, -1.0)) + tap(i.uv + p * vec2<f32>(1.0, -1.0)) + tap(i.uv + p * vec2<f32>(-1.0, 1.0)) + tap(i.uv + p * vec2<f32>(1.0, 1.0))) * 0.125;
            sum += (tap(i.uv + p * vec2<f32>(0.0, -2.0)) + tap(i.uv + p * vec2<f32>(-2.0, 0.0)) + tap(i.uv + p * vec2<f32>(2.0, 0.0)) + tap(i.uv + p * vec2<f32>(0.0, 2.0))) * 0.0625;
            sum += (tap(i.uv + p * vec2<f32>(-2.0, -2.0)) + tap(i.uv + p * vec2<f32>(2.0, -2.0)) + tap(i.uv + p * vec2<f32>(-2.0, 2.0)) + tap(i.uv + p * vec2<f32>(2.0, 2.0))) * 0.03125;
            return vec4<f32>(sum, 1.0);
        }
        // Blended over the next bigger image, by the spread.
        @fragment fn fs_bigger(i: VsOut) -> @location(0) vec4<f32> {
            let p = pixel();
            var sum = tap(i.uv) * 4.0;
            sum += (tap(i.uv + vec2<f32>(-p.x, 0.0)) + tap(i.uv + vec2<f32>(p.x, 0.0)) + tap(i.uv + vec2<f32>(0.0, -p.y)) + tap(i.uv + vec2<f32>(0.0, p.y))) * 2.0;
            sum += tap(i.uv - p) + tap(i.uv + p) + tap(i.uv + vec2<f32>(p.x, -p.y)) + tap(i.uv + vec2<f32>(-p.x, p.y));
            return vec4<f32>(sum / 16.0, g.bloom.y);
        }

        // ---- colors

        // Colors up to 0.8 stay exactly as they are. Above, the brightest channel comes closer and closer to 1, and very
        // bright colors fade to white (after the Khronos PBR Neutral tone mapper).
        fn neutral(color: vec3<f32>) -> vec3<f32> {
            let peak = max(color.r, max(color.g, color.b));
            if (peak <= 0.8) { return color; }
            let rolled = 1.0 - 0.04 / (peak - 0.6);
            return mix(vec3<f32>(rolled), color * (rolled / peak), 1.0 / (0.15 * (peak - rolled) + 1.0));
        }
        // The curves of ACES, as fitted by Stephen Hill. White is where it would be without tone mapping, give or take.
        fn filmic(color: vec3<f32>) -> vec3<f32> {
            let into = mat3x3<f32>(0.59719, 0.07600, 0.02840, 0.35458, 0.90834, 0.13383, 0.04823, 0.01566, 0.83777);
            let out = mat3x3<f32>(1.60475, -0.10208, -0.00327, -0.53108, 1.10813, -0.07276, -0.07367, -0.00605, 1.07602);
            let v = into * (color / 0.6);
            return out * ((v * (v + 0.0245786) - 0.000090537) / (v * (0.983729 * v + 0.4329510) + 0.238081));
        }
        // The table goes by the screen's shades and gives them. Its slices of blue lie side by side.
        fn looked_up(color: vec3<f32>) -> vec3<f32> {
            let n = g.vignette_shape.y;
            let shade = select(1.055 * pow(color, vec3<f32>(1.0 / 2.4)) - 0.055, color * 12.92, color <= vec3<f32>(0.0031308));
            let at = clamp(shade, vec3<f32>(0.0), vec3<f32>(1.0)) * (n - 1.0);
            let slice = min(floor(at.b), n - 2.0);
            let uv = vec2<f32>((at.r + 0.5) / (n * n), (at.g + 0.5) / n);
            let one = textureSampleLevel(lut, smp, uv + vec2<f32>(slice / n, 0.0), 0.0).rgb;
            let two = textureSampleLevel(lut, smp, uv + vec2<f32>((slice + 1.0) / n, 0.0), 0.0).rgb;
            let c = clamp(mix(one, two, at.b - slice), vec3<f32>(0.0), vec3<f32>(1.0));
            return select(pow((c + 0.055) / 1.055, vec3<f32>(2.4)), c / 12.92, c <= vec3<f32>(0.04045));
        }
        @fragment fn fs_colors(i: VsOut) -> @location(0) vec4<f32> {
            var c = clamp(tap(i.uv), vec3<f32>(0.0), vec3<f32>(60000.0));
            if (g.grade.w > 0.0) { c += textureSampleLevel(glow, smp, i.uv, 0.0).rgb * g.grade.w; }
            c *= adapted();
            c = max(c.r * g.red.rgb + c.g * g.green.rgb + c.b * g.blue.rgb, vec3<f32>(0.0));
            if (g.grade.x != 1.0) { c = 0.18 * pow(c / 0.18, vec3<f32>(g.grade.x)); } // middle gray stays
            if (g.grade.y != 1.0) { c = max(mix(vec3<f32>(dot(c, vec3<f32>(0.2126, 0.7152, 0.0722))), c, g.grade.y), vec3<f32>(0.0)); }
            if (g.grade.z > 1.5) { c = filmic(c); } else if (g.grade.z > 0.5) { c = neutral(c); }
            c = clamp(c, vec3<f32>(0.0), vec3<f32>(1.0));
            if (g.vignette_shape.y > 1.5) { c = mix(c, looked_up(c), g.vignette_shape.z); }
            if (g.vignette.w > 0.0) {
                let corner = length(i.uv * 2.0 - 1.0) / 1.41421356;
                c = mix(c, g.vignette.rgb, g.vignette.w * smoothstep(g.vignette_shape.x, 1.0001, corner));
            }
            // Noise of half a step of the screen's 256 shades, so that soft glows and corners don't show rings.
            let noise = fract(52.9829189 * fract(dot(i.position.xy, vec2<f32>(0.06711056, 0.00583715)))) - 0.5;
            return vec4<f32>(c + noise * 0.008 * pow(c, vec3<f32>(0.55)), 1.0);
        }

        // ---- FXAA (after Timothy Lottes, "FXAA 3.11"): finds edges by brightness and blends along them

        fn luma(uv: vec2<f32>) -> f32 { return sqrt(dot(tap(uv), vec3<f32>(0.299, 0.587, 0.114))); }

        @fragment fn fs_fxaa(i: VsOut) -> @location(0) vec4<f32> {
            let p = pixel();
            let uv = i.uv;
            let m = luma(uv);
            let n = luma(uv - vec2<f32>(0.0, p.y));
            let s = luma(uv + vec2<f32>(0.0, p.y));
            let w = luma(uv - vec2<f32>(p.x, 0.0));
            let e = luma(uv + vec2<f32>(p.x, 0.0));
            let high = max(m, max(max(n, s), max(w, e)));
            let range = high - min(m, min(min(n, s), min(w, e)));
            if (range < max(0.0312, high * 0.125)) { return vec4<f32>(tap(uv), 1.0); }

            let nw = luma(uv - p);
            let se = luma(uv + p);
            let ne = luma(uv + vec2<f32>(p.x, -p.y));
            let sw = luma(uv + vec2<f32>(-p.x, p.y));
            // How much the pixel stands out from all around it: single pixels and thin lines are blurred a little.
            let around = (2.0 * (n + s + w + e) + nw + ne + sw + se) / 12.0;
            let out = smoothstep(0.0, 1.0, clamp(abs(around - m) / range, 0.0, 1.0));
            let alone = out * out * 0.75;

            let across = abs(nw + sw - 2.0 * w) + 2.0 * abs(n + s - 2.0 * m) + abs(ne + se - 2.0 * e);
            let down = abs(nw + ne - 2.0 * n) + 2.0 * abs(w + e - 2.0 * m) + abs(sw + se - 2.0 * s);
            let horizontal = across >= down;

            // The side of the pixel that the edge is on.
            let one = select(w, n, horizontal);
            let two = select(e, s, horizontal);
            let first = abs(one - m) >= abs(two - m);
            let gradient = 0.25 * max(abs(one - m), abs(two - m));
            let middle = 0.5 * (m + select(two, one, first));
            var side = select(vec2<f32>(p.x, 0.0), vec2<f32>(0.0, p.y), horizontal);
            if (first) { side = -side; }
            let along = select(vec2<f32>(0.0, p.y), vec2<f32>(p.x, 0.0), horizontal);

            // Walk both ways along the edge until it ends.
            let start = uv + side * 0.5;
            var steps = array<f32, 9>(1.0, 1.0, 1.0, 1.5, 2.0, 2.0, 2.0, 4.0, 8.0);
            var reach_a = 0.0;
            var reach_b = 0.0;
            var end_a = 0.0;
            var end_b = 0.0;
            var done_a = false;
            var done_b = false;
            for (var k = 0; k < 9; k++) {
                if (!done_a) {
                    reach_a += steps[k];
                    end_a = luma(start - along * reach_a) - middle;
                    done_a = abs(end_a) >= gradient;
                }
                if (!done_b) {
                    reach_b += steps[k];
                    end_b = luma(start + along * reach_b) - middle;
                    done_b = abs(end_b) >= gradient;
                }
                if (done_a && done_b) { break; }
            }
            // The nearer end says how far the edge is through this pixel, if it bends to this side there.
            let nearer = select(end_b, end_a, reach_a < reach_b);
            let bends = (nearer < 0.0) != (m < middle);
            let share = select(0.0, 0.5 - min(reach_a, reach_b) / (reach_a + reach_b), bends);
            return vec4<f32>(tap(uv + side * max(share, alone)), 1.0);
        }
        """;

    static readonly GroupBinding[][] Groups =
        [[new(0, BindingKind.Uniform), new(1, BindingKind.Texture), new(2, BindingKind.Sampler), new(3, BindingKind.Texture),
            new(4, BindingKind.Texture), new(5, BindingKind.Texture)]];

    readonly Dictionary<(string Entry, TextureFormat Format), RenderPipeline> _pipelines = [];
    readonly Dictionary<(Texture2D Source, Texture2D Glow, Texture2D Exposure, Texture2D Lut), BindGroupCache> _groups = [];
    readonly Dictionary<Texture2D, BindGroupCache> _effectGroups = [];
    readonly Texture2D white = textures.White;
    Shader? _shader;
    Texture2D _lut = textures.White;

    public LensEffects Lens { get; } = new(device, textures.White);
    UniformBuffer<PostGlobals>? _globals;
    UniformBuffer<ScreenGlobals>? _screen;

    RenderTarget? _scene;
    /// <summary>In turns: one is read while the other is drawn. Light (HDR) and finished colors.</summary>
    Texture2D? _light;
    readonly Texture2D?[] _colors = new Texture2D?[2];
    Texture2D[] _bloom = [];
    Texture2D? _glow;

    /// <summary>Where to draw the scene instead of the frame's own target.</summary>
    public RenderTarget Begin(int width, int height)
    {
        if (_scene is { } s && s.Width == Math.Max(1, width) && s.Height == Math.Max(1, height)) return s;
        Release();
        return _scene = new RenderTarget(device, width, height, "scene light", GraphicsDevice.HdrFormat);
    }

    /// <summary>Frees the images, which are made again when they are needed.</summary>
    public void Release()
    {
        if (_scene is null) return;
        Lens.Release();
        foreach (var g in _groups.Values) g.Dispose();
        foreach (var g in _effectGroups.Values) g.Dispose();
        _groups.Clear();
        _effectGroups.Clear();
        foreach (var t in _bloom) t.Dispose();
        _light?.Dispose();
        for (int i = 0; i < 2; i++)
        {
            _colors[i]?.Dispose();
            _colors[i] = null;
        }
        _scene.Dispose();
        (_scene, _light, _bloom) = (null, null, []);
    }

    /// <summary>Takes the scene from <see cref="Begin"/>'s target through all steps into the frame's current one.</summary>
    public void Run(RenderContext ctx, PostState state)
    {
        var frame = ctx.Frame;
        var scene = _scene!;
        _globals ??= new UniformBuffer<PostGlobals>(device);
        Lens.Begin(ctx, state, scene);
        var lut = state.LutStrength > 0 ? textures.Lut(state.Lut) : null;
        if (_lut != (lut ?? white))
        {
            // The old one may be gone.
            foreach (var g in _groups.Values) g.Dispose();
            _groups.Clear();
            _lut = lut ?? white;
        }
        var m = state.ColorMatrix;
        _globals.Write(new PostGlobals
        {
            Red = new Vector4(m.M11, m.M12, m.M13, 0),
            Green = new Vector4(m.M21, m.M22, m.M23, 0),
            Blue = new Vector4(m.M31, m.M32, m.M33, 0),
            Grade = new Vector4(state.Contrast, state.Saturation, (float)state.ToneMapping, state.BloomIntensity),
            Bloom = new Vector4(state.BloomThreshold, state.BloomSpread, 0, 0),
            Vignette = state.Vignette,
            VignetteShape = new Vector4(MathF.Min(1 - state.VignetteSoftness, 0.99f), lut?.Height ?? 0, state.LutStrength, 0),
        });
        var camera = ctx.Camera;
        _screen ??= new UniformBuffer<ScreenGlobals>(device);
        _screen.Write(new ScreenGlobals
        {
            Size = new Vector4(scene.Width, scene.Height, 1f / scene.Width, 1f / scene.Height),
            Depth = new Vector4(camera.Near, camera.Far, camera.Projection == CameraProjection.Orthographic ? 1 : 0, ctx.Time),
            Camera = new Vector4(camera.Position, 0),
        });

        _glow = null;
        var source = scene.Color;
        bool finished = false; // from light to colors
        for (int i = 0; i < state.Steps.Count; i++)
        {
            var step = state.Steps[i];
            if (step.Kind == PostStepKind.Bloom)
            {
                Bloom(frame, source);
                continue;
            }
            if (step.Kind == PostStepKind.Taa)
            {
                source = Lens.Smooth(frame, source);
                continue;
            }
            if (step.Kind == PostStepKind.Adapt)
            {
                Lens.Adapt(frame, source, state.AutoExposure);
                continue;
            }
            if (step.Kind is PostStepKind.Occlusion or PostStepKind.DepthOfField)
            {
                var next = NextLight(source);
                if (step.Kind == PostStepKind.Occlusion) Lens.Occlusion(frame, source, next);
                else Lens.Focus(frame, source, next, state.AutoFocus);
                source = next;
                continue;
            }
            finished |= step.Kind == PostStepKind.Colors;
            var target = i == state.Steps.Count - 1 ? null : finished ? NextColors(source) : NextLight(source);
            using (var pass = frame.BeginImagePass(target))
            {
                if (step.Kind == PostStepKind.Effect) Effect(pass, source, step.Material!);
                else Draw(pass, step.Kind == PostStepKind.Colors ? "fs_colors" : "fs_fxaa", source, step.Kind == PostStepKind.Colors ? _glow ?? white : white);
            }
            source = target!;
        }
    }

    Texture2D NextLight(Texture2D source) => source != _scene!.Color ? _scene.Color
        : _light ??= Texture2D.CreateRenderable(device, _scene.Width, _scene.Height, GraphicsDevice.HdrFormat, "scene light 2");

    Texture2D NextColors(Texture2D source)
    {
        int i = source == _colors[0] ? 1 : 0;
        return _colors[i] ??= Texture2D.CreateRenderable(device, _scene!.Width, _scene.Height, device.SurfaceFormat, $"scene colors {i + 1}");
    }

    void Bloom(Frame frame, Texture2D source)
    {
        if (_bloom.Length == 0)
            _bloom = PostState.BloomSizes(source.Width, source.Height)
                .Select((s, i) => Texture2D.CreateRenderable(device, s.Width, s.Height, GraphicsDevice.HdrFormat, $"bloom {i + 1}")).ToArray();
        for (int i = 0; i < _bloom.Length; i++)
            using (var pass = frame.BeginImagePass(_bloom[i])) Draw(pass, i == 0 ? "fs_bright" : "fs_smaller", i == 0 ? source : _bloom[i - 1], white);
        for (int i = _bloom.Length - 1; i > 0; i--)
            using (var pass = frame.BeginImagePass(_bloom[i - 1], keep: true)) Draw(pass, "fs_bigger", _bloom[i], white);
        _glow = _bloom[0];
    }

    void Draw(RenderPass pass, string entry, Texture2D source, Texture2D glow)
    {
        var pipeline = PipelineFor(entry, pass.ColorFormat);
        if (!_groups.TryGetValue((source, glow, Lens.Exposure, _lut), out var groups)) _groups[(source, glow, Lens.Exposure, _lut)] = groups = new BindGroupCache();
        pass.SetPipeline(pipeline);
        pass.SetBindGroup(0, groups.For(pipeline, p => BindGroup.Create(device, p, 0,
            BindingEntry.Uniform(0, _globals!), BindingEntry.Texture(1, source), BindingEntry.Sampler(2, _scene!.Color), BindingEntry.Texture(3, glow),
            BindingEntry.Texture(4, Lens.Exposure), BindingEntry.Texture(5, _lut))));
        pass.Draw(3);
    }

    RenderPipeline PipelineFor(string entry, TextureFormat format)
    {
        if (_pipelines.TryGetValue((entry, format), out var found)) return found;
        _shader ??= Shader.FromWgsl(device, Wgsl, "post-processing") ?? throw new InvalidOperationException("The post-processing shader failed to compile.");
        return _pipelines[(entry, format)] = RenderPipeline.Create(device, new RenderPipelineSettings
        {
            Shader = _shader,
            FragmentEntry = entry,
            Label = $"post-processing ({entry})",
            Blend = entry == "fs_bigger" ? BlendMode.Alpha : BlendMode.Opaque,
            DepthBuffer = false,
            WriteAlpha = false,
            TargetFormat = format,
            Groups = Groups,
        }) ?? throw new InvalidOperationException($"The post-processing pipeline {entry} failed to build.");
    }

    void Effect(RenderPass pass, Texture2D source, Material material)
    {
        // A broken one leaves the picture as it is: the console and the inspector say why.
        if (materials.ForScreen(material) is not { } look || look.Program.ImagePipeline(pass.ColorFormat) is not { } pipeline)
        {
            look = materials.PlainScreen;
            pipeline = look.Program.ImagePipeline(pass.ColorFormat) ?? throw new InvalidOperationException("The screen shader's pipeline failed to build.");
        }
        if (!_effectGroups.TryGetValue(source, out var groups)) _effectGroups[source] = groups = new BindGroupCache();
        pass.SetPipeline(pipeline);
        pass.SetBindGroup(0, groups.For(pipeline, p => BindGroup.Create(device, p, 0,
            BindingEntry.Uniform(0, _screen!), BindingEntry.Texture(1, source), BindingEntry.Sampler(2, _scene!.Color), BindingEntry.Depth(3, _scene))));
        look.Bind(pass, pipeline);
        pass.Draw(3);
    }

    public void Dispose()
    {
        Release();
        Lens.Dispose();
        foreach (var p in _pipelines.Values) p.Dispose();
        _pipelines.Clear();
        _shader?.Dispose();
        _globals?.Dispose();
        _screen?.Dispose();
    }
}
