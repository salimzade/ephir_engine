using System.Numerics;
using System.Runtime.InteropServices;
using Ephir.Graphics;
using Ephir.Render2D;
using TextureFormat = Silk.NET.WebGPU.TextureFormat;

namespace Ephir.Scenes.Rendering;

[StructLayout(LayoutKind.Sequential)]
struct SkyGlobals
{
    /// <summary>xyz: middle of the view, w: 1 = panorama.</summary>
    public Vector4 Forward;
    /// <summary>From the middle to the right and the top edge.</summary>
    public Vector4 Right, Up;
    /// <summary>w: brightness.</summary>
    public Vector4 Top;
    /// <summary>w: how much the fog covers.</summary>
    public Vector4 Horizon;
    public Vector4 Ground;
    /// <summary>xyz: the way to the sun, w: cosine of half its width; 2 = no sun.</summary>
    public Vector4 Sun;
    public Vector4 SunColor;
    public Vector4 FogColor;
    /// <summary>x: turn, y: mip level.</summary>
    public Vector4 Panorama;
}

/// <summary>The sky of a <see cref="Components.SceneEnvironment"/>, where nothing solid is in front of it.</summary>
sealed class SkyFeature : RenderFeature
{
    const string Wgsl = """
        struct Globals {
            forward: vec4<f32>, right: vec4<f32>, up: vec4<f32>,
            top: vec4<f32>, horizon: vec4<f32>, ground: vec4<f32>,
            sun: vec4<f32>, sun_color: vec4<f32>,
            fog: vec4<f32>,
            panorama: vec4<f32>,
        };
        @group(0) @binding(0) var<uniform> g: Globals;
        @group(1) @binding(0) var image: texture_2d<f32>;
        @group(1) @binding(1) var smooth_repeat: sampler;

        struct VsOut { @builtin(position) position: vec4<f32>, @location(0) direction: vec3<f32> };

        // One triangle over the whole view, as far away as the depth buffer goes.
        @vertex fn vs_main(@builtin(vertex_index) k: u32) -> VsOut {
            let p = vec2<f32>(f32(k & 1u) * 4.0 - 1.0, f32(k >> 1u) * 4.0 - 1.0);
            var o: VsOut;
            o.position = vec4<f32>(p, 1.0, 1.0);
            o.direction = g.forward.xyz + g.right.xyz * p.x + g.up.xyz * p.y;
            return o;
        }

        fn gradient(y: f32) -> vec3<f32> {
            if (y >= 0.0) { return mix(g.top.rgb, g.horizon.rgb, (1.0 - y) * (1.0 - y)); }
            return mix(g.horizon.rgb, g.ground.rgb, smoothstep(0.0, 0.15, -y));
        }

        @fragment fn fs_main(i: VsOut) -> @location(0) vec4<f32> {
            let d = normalize(i.direction);
            var color: vec3<f32>;
            if (g.forward.w > 0.5) {
                let u = atan2(d.x, -d.z) / 6.2831853 + 0.5 + g.panorama.x;
                let half_row = 0.5 / f32(textureDimensions(image, i32(g.panorama.y)).y); // the top row must not blend into the bottom one
                let v = clamp(acos(clamp(d.y, -1.0, 1.0)) / 3.14159265, half_row, 1.0 - half_row);
                color = textureSampleLevel(image, smooth_repeat, vec2<f32>(u, v), g.panorama.y).rgb;
            } else {
                color = gradient(d.y);
            }
            color *= g.top.w;
            if (g.sun.w < 1.5) {
                let c = dot(d, g.sun.xyz);
                let edge = max(fwidth(c), (1.0 - g.sun.w) * 0.1);
                let disc = smoothstep(g.sun.w - edge, g.sun.w + edge, c);
                let glow = 0.25 * pow(max(c, 0.0), 200.0) + 0.12 * pow(max(c, 0.0), 12.0);
                color += g.sun_color.rgb * (disc * 1.5 + glow) * smoothstep(-0.02, 0.01, d.y); // the ground hides it
            }
            color = mix(color, g.fog.rgb, g.horizon.w * exp(-6.0 * max(d.y, 0.0)));
            // A little noise hides the steps between the 256 shades of a screen.
            let noise = fract(52.9829189 * fract(dot(i.position.xy, vec2<f32>(0.06711056, 0.00583715)))) - 0.5;
            return vec4<f32>(max(color + color * noise * 0.012, vec3<f32>(0.0)), 1.0);
        }
        """;

    GraphicsDevice _device = null!;
    Shader _shader = null!;
    readonly Dictionary<TextureFormat, RenderPipeline> _pipelines = [];
    UniformBuffer<SkyGlobals> _globals = null!;
    readonly BindGroupCache _globalGroups = new(), _imageGroups = new();
    Texture2D? _image;

    /// <summary>After solid things, which hide most of it, and before blended ones.</summary>
    public override int Order => 150;

    protected internal override void Initialize(GraphicsDevice device)
    {
        _device = device;
        _shader = Shader.FromWgsl(device, Wgsl, "sky") ?? throw new InvalidOperationException("Sky shader failed to compile.");
        _globals = new UniformBuffer<SkyGlobals>(device);
    }

    RenderPipeline PipelineFor(TextureFormat format)
    {
        if (_pipelines.TryGetValue(format, out var found)) return found;
        return _pipelines[format] = RenderPipeline.Create(_device, new RenderPipelineSettings
        {
            Shader = _shader,
            Label = "sky",
            Blend = BlendMode.Opaque,
            DepthWrite = false,
            TargetFormat = format,
        }) ?? throw new InvalidOperationException("Sky pipeline failed to build.");
    }

    protected internal override void Draw(RenderPass pass, RenderContext ctx)
    {
        var e = ctx.Environment;
        var camera = ctx.Camera;
        float tan = MathF.Tan(camera.FieldOfView * MathF.PI / 360f);
        var image = e.Panorama ?? ctx.Textures.White;
        // The mip level where a pixel of the image is about as big as one of the screen.
        float texels = image.Height / MathF.PI * 2 * tan / Math.Max(ctx.Frame.Height, 1);
        var (sun, color) = e.SunSize > 0 && !ctx.IsReflection && ctx.Lights.Sun is { } light ? (-light.Direction, light.Color) : default;
        float strongest = MathF.Max(MathF.Max(color.X, color.Y), MathF.Max(color.Z, 1e-4f));
        _globals.Write(new SkyGlobals
        {
            Forward = new Vector4(camera.Forward - (camera.Right * (camera.Shift.X * ctx.AspectRatio) + camera.Up * camera.Shift.Y) * tan, e.Panorama is null ? 0 : 1),
            Right = new Vector4(camera.Right * (tan * ctx.AspectRatio), 0),
            Up = new Vector4(camera.Up * tan, 0),
            Top = new Vector4(e.Gradient.Top, e.Brightness),
            Horizon = new Vector4(e.Gradient.Horizon, e.FogOnSky),
            Ground = new Vector4(e.Gradient.Ground, 0),
            Sun = new Vector4(sun.X, sun.Y, sun.Z, sun == default ? 2 : MathF.Cos(e.SunSize * MathF.PI / 360f)),
            SunColor = color / strongest,
            FogColor = e.Fog.Color,
            Panorama = new Vector4(e.PanoramaRotation, Math.Clamp(MathF.Log2(MathF.Max(texels, 1)), 0, image.LevelCount - 1), 0, 0),
        });
        if (_image != image)
        {
            _imageGroups.Clear();
            _image = image;
        }
        var pipeline = PipelineFor(pass.ColorFormat);
        pass.SetPipeline(pipeline);
        pass.SetBindGroup(0, _globalGroups.For(pipeline, p => BindGroup.ForUniform(_device, p, _globals)));
        pass.SetBindGroup(1, _imageGroups.For(pipeline, p => BindGroup.Create(_device, p, 1, BindingEntry.Texture(0, image), BindingEntry.SmoothSampler(1, image))));
        pass.Draw(3);
    }

    public override void Dispose()
    {
        _imageGroups.Dispose();
        _globalGroups.Dispose();
        _globals?.Dispose();
        foreach (var p in _pipelines.Values) p.Dispose();
        _shader?.Dispose();
    }
}
