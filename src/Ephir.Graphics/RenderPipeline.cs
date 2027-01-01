using System.Runtime.InteropServices;
using Silk.NET.Core.Native;
using Silk.NET.WebGPU;

namespace Ephir.Graphics;

public enum BlendMode { Opaque, Alpha, Additive }

public enum BindingKind { Uniform, Texture, Sampler, Depth, DepthArray, CubeArray, TextureArray, ComparisonSampler, ReadOnlyStorage }

/// <summary>What a shader finds at <c>@binding(Binding)</c> of a group (see <see cref="RenderPipelineSettings.Groups"/>).</summary>
public readonly record struct GroupBinding(uint Binding, BindingKind Kind);

/// <summary>Settings for building a <see cref="RenderPipeline"/>.</summary>
public sealed record RenderPipelineSettings
{
    public required Shader Shader { get; init; }
    public string VertexEntry { get; init; } = "vs_main";
    /// <summary>Null: no fragment shader, for <see cref="DepthOnly"/> pipelines of solid things.</summary>
    public string? FragmentEntry { get; init; } = "fs_main";
    /// <summary>Draws only depth, in a pass from <see cref="Frame.BeginDepthPass"/>. Colors that the shader returns are dropped.</summary>
    public bool DepthOnly { get; init; }
    public BlendMode Blend { get; init; } = BlendMode.Alpha;
    public PrimitiveTopology Topology { get; init; } = PrimitiveTopology.TriangleList;
    public CullMode Cull { get; init; } = CullMode.None;
    /// <summary>Vertex buffer layouts, one per slot. Empty when the shader generates its own vertices.</summary>
    public VertexLayout[] VertexBuffers { get; init; } = [];
    /// <summary>Hide fragments behind what is already drawn.</summary>
    public bool DepthTest { get; init; } = true;
    /// <summary>Record this draw's depth so later draws can be hidden behind it.</summary>
    public bool DepthWrite { get; init; } = true;
    /// <summary>Off for passes without a depth buffer (<see cref="Frame.BeginImagePass"/>).</summary>
    public bool DepthBuffer { get; init; } = true;
    /// <summary>Off: the alpha that the shader returns is dropped and the image keeps its own.</summary>
    public bool WriteAlpha { get; init; } = true;
    /// <summary>Format of the image drawn into (<see cref="RenderPass.ColorFormat"/>); defaults to the window's.</summary>
    public TextureFormat? TargetFormat { get; init; }
    public string Label { get; init; } = "pipeline";
    /// <summary>
    /// The bindings of each <c>@group</c>. Null: inferred from the shader, which leaves out what the shader declares but
    /// doesn't use. Give them when the same resources are bound for shaders that may use only some of them.
    /// </summary>
    public GroupBinding[][]? Groups { get; init; }
}

/// <summary>
/// The full GPU state for a draw: shaders, blending, primitive type.
/// Bind group layouts are derived from the shader unless <see cref="RenderPipelineSettings.Groups"/> gives them.
/// </summary>
public sealed unsafe class RenderPipeline : IDisposable
{
    readonly GraphicsDevice _device;
    internal Silk.NET.WebGPU.RenderPipeline* Handle { get; private set; }

    RenderPipeline(GraphicsDevice device, Silk.NET.WebGPU.RenderPipeline* handle)
    {
        _device = device;
        Handle = handle;
    }

    internal bool IsDisposed => Handle is null;

    /// <summary>A number that differs between pipelines, to sort draws by.</summary>
    public int Id { get; } = Interlocked.Increment(ref _nextId);
    static int _nextId;

    /// <summary>Creates a pipeline. Returns null (and logs why) if the GPU rejects it.</summary>
    public static RenderPipeline? Create(GraphicsDevice device, RenderPipelineSettings s)
    {
        var api = device.Api;
        var vsEntry = SilkMarshal.StringToPtr(s.VertexEntry);
        var fsEntry = SilkMarshal.StringToPtr(s.FragmentEntry ?? "");
        var label = SilkMarshal.StringToPtr(s.Label, NativeStringEncoding.UTF8);
        int errorsBefore = device.ErrorCount;
        var layout = s.Groups is null ? null : CreateLayout(device, s.Groups);
        var layouts = stackalloc VertexBufferLayout[Math.Max(1, s.VertexBuffers.Length)];
        int totalElements = s.VertexBuffers.Sum(l => l.Elements.Length);
        var attributes = (VertexAttribute*)NativeMemory.Alloc((nuint)Math.Max(1, totalElements), (nuint)sizeof(VertexAttribute));
        try
        {
            int next = 0;
            for (int i = 0; i < s.VertexBuffers.Length; i++)
            {
                var vl = s.VertexBuffers[i];
                var first = attributes + next;
                foreach (var e in vl.Elements)
                    attributes[next++] = new VertexAttribute { Format = e.Format.ToWgpu(), Offset = e.Offset, ShaderLocation = e.Location };
                layouts[i] = new VertexBufferLayout
                {
                    ArrayStride = vl.Stride,
                    StepMode = vl.StepMode.ToWgpu(),
                    AttributeCount = (nuint)vl.Elements.Length,
                    Attributes = first,
                };
            }

            var blend = s.Blend switch
            {
                BlendMode.Additive => new BlendState
                {
                    Color = new BlendComponent { SrcFactor = BlendFactor.SrcAlpha, DstFactor = BlendFactor.One, Operation = BlendOperation.Add },
                    Alpha = new BlendComponent { SrcFactor = BlendFactor.One, DstFactor = BlendFactor.One, Operation = BlendOperation.Add },
                },
                _ => new BlendState
                {
                    Color = new BlendComponent { SrcFactor = BlendFactor.SrcAlpha, DstFactor = BlendFactor.OneMinusSrcAlpha, Operation = BlendOperation.Add },
                    Alpha = new BlendComponent { SrcFactor = BlendFactor.One, DstFactor = BlendFactor.OneMinusSrcAlpha, Operation = BlendOperation.Add },
                },
            };
            var target = new ColorTargetState
            {
                Format = s.TargetFormat ?? device.SurfaceFormat,
                Blend = s.Blend == BlendMode.Opaque ? null : &blend,
                WriteMask = s.WriteAlpha ? ColorWriteMask.All : ColorWriteMask.Red | ColorWriteMask.Green | ColorWriteMask.Blue,
            };
            var fragment = new FragmentState
            {
                Module = s.Shader.Handle,
                EntryPoint = (byte*)fsEntry,
                TargetCount = s.DepthOnly ? 0u : 1u,
                Targets = &target,
            };
            var depthStencil = new DepthStencilState
            {
                Format = s.DepthOnly ? DepthTextureArray.Format : GraphicsDevice.DepthFormat,
                DepthWriteEnabled = s.DepthWrite,
                DepthCompare = s.DepthTest ? CompareFunction.LessEqual : CompareFunction.Always,
                StencilFront = new StencilFaceState { Compare = CompareFunction.Always, FailOp = StencilOperation.Keep, DepthFailOp = StencilOperation.Keep, PassOp = StencilOperation.Keep },
                StencilBack = new StencilFaceState { Compare = CompareFunction.Always, FailOp = StencilOperation.Keep, DepthFailOp = StencilOperation.Keep, PassOp = StencilOperation.Keep },
            };
            var desc = new RenderPipelineDescriptor
            {
                Label = (byte*)label,
                Layout = layout, // null is the "auto" layout: inferred from the shader's bindings
                Vertex = new VertexState
                {
                    Module = s.Shader.Handle,
                    EntryPoint = (byte*)vsEntry,
                    BufferCount = (nuint)s.VertexBuffers.Length,
                    Buffers = layouts,
                },
                Primitive = new PrimitiveState
                {
                    Topology = s.Topology.ToWgpu(),
                    StripIndexFormat = Silk.NET.WebGPU.IndexFormat.Undefined,
                    FrontFace = FrontFace.Ccw,
                    CullMode = s.Cull.ToWgpu(),
                },
                Multisample = new MultisampleState { Count = 1, Mask = ~0u },
                Fragment = s.FragmentEntry is null ? null : &fragment,
                DepthStencil = s.DepthBuffer ? &depthStencil : null,
            };

            var handle = api.DeviceCreateRenderPipeline(device.Device, &desc);
            if (handle is null || device.ErrorCount != errorsBefore)
            {
                if (handle is not null) api.RenderPipelineRelease(handle);
                Log.Error($"Pipeline '{s.Label}' could not be created.");
                return null;
            }
            return new RenderPipeline(device, handle);
        }
        finally
        {
            if (layout is not null) api.PipelineLayoutRelease(layout);
            NativeMemory.Free(attributes);
            SilkMarshal.Free(vsEntry);
            SilkMarshal.Free(fsEntry);
            SilkMarshal.Free(label);
        }
    }

    static PipelineLayout* CreateLayout(GraphicsDevice device, GroupBinding[][] groups)
    {
        var api = device.Api;
        var layouts = stackalloc BindGroupLayout*[Math.Max(1, groups.Length)];
        var entries = stackalloc BindGroupLayoutEntry[Math.Max(1, groups.Max(g => g.Length))];
        for (int g = 0; g < groups.Length; g++)
        {
            for (int i = 0; i < groups[g].Length; i++)
            {
                var entry = new BindGroupLayoutEntry { Binding = groups[g][i].Binding, Visibility = ShaderStage.Vertex | ShaderStage.Fragment };
                switch (groups[g][i].Kind)
                {
                    case BindingKind.Uniform: entry.Buffer = new BufferBindingLayout { Type = BufferBindingType.Uniform }; break;
                    case BindingKind.ReadOnlyStorage: entry.Buffer = new BufferBindingLayout { Type = BufferBindingType.ReadOnlyStorage }; break;
                    case BindingKind.Texture:
                        entry.Texture = new TextureBindingLayout { SampleType = TextureSampleType.Float, ViewDimension = TextureViewDimension.Dimension2D };
                        break;
                    case BindingKind.Depth:
                        entry.Texture = new TextureBindingLayout { SampleType = TextureSampleType.Depth, ViewDimension = TextureViewDimension.Dimension2D };
                        break;
                    case BindingKind.DepthArray:
                        entry.Texture = new TextureBindingLayout { SampleType = TextureSampleType.Depth, ViewDimension = TextureViewDimension.Dimension2DArray };
                        break;
                    case BindingKind.CubeArray:
                        entry.Texture = new TextureBindingLayout { SampleType = TextureSampleType.Float, ViewDimension = TextureViewDimension.DimensionCubeArray };
                        break;
                    case BindingKind.TextureArray:
                        entry.Texture = new TextureBindingLayout { SampleType = TextureSampleType.Float, ViewDimension = TextureViewDimension.Dimension2DArray };
                        break;
                    case BindingKind.ComparisonSampler: entry.Sampler = new SamplerBindingLayout { Type = SamplerBindingType.Comparison }; break;
                    default: entry.Sampler = new SamplerBindingLayout { Type = SamplerBindingType.Filtering }; break;
                }
                entries[i] = entry;
            }
            var groupDesc = new BindGroupLayoutDescriptor { EntryCount = (nuint)groups[g].Length, Entries = entries };
            layouts[g] = api.DeviceCreateBindGroupLayout(device.Device, &groupDesc);
        }
        var desc = new PipelineLayoutDescriptor { BindGroupLayoutCount = (nuint)groups.Length, BindGroupLayouts = layouts };
        var layout = api.DeviceCreatePipelineLayout(device.Device, &desc);
        for (int g = 0; g < groups.Length; g++) api.BindGroupLayoutRelease(layouts[g]); // the pipeline layout keeps them
        return layout;
    }

    internal BindGroupLayout* GetBindGroupLayout(uint index) =>
        _device.Api.RenderPipelineGetBindGroupLayout(Handle, index);

    public void Dispose()
    {
        if (Handle is null) return;
        _device.Api.RenderPipelineRelease(Handle);
        Handle = null;
    }
}
