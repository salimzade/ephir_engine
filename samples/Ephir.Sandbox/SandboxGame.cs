using System.Runtime.InteropServices;
using Ephir;
using Ephir.Graphics;
using Ephir.Platform;
using Silk.NET.Input;

namespace Ephir.Sandbox;

/// <summary>Matches <c>struct Globals</c> in triangle.wgsl (16 bytes).</summary>
[StructLayout(LayoutKind.Sequential)]
struct Globals
{
    public float Time;
    public float Aspect;
    float _pad0, _pad1;
}

public sealed class SandboxGame : EphirGame
{
    const string ShaderPath = "Shaders/triangle.wgsl";

    Shader? _shader;
    RenderPipeline? _pipeline;
    BindGroup? _bindGroup;
    UniformBuffer<Globals> _globals = null!;
    FileWatcher? _shaderWatcher;
    float _animTime;
    bool _paused;

    protected override WindowSettings ConfigureWindow() => new() { Title = "Ephir Sandbox" };

    protected override void Init()
    {
        _globals = new UniformBuffer<Globals>(Graphics);
        if (!TryBuildPipeline()) throw new InvalidOperationException("Sandbox shader failed to load.");
        _shaderWatcher = new FileWatcher(Assets.Path(ShaderPath));
        Log.Info("Controls: Space = pause, Esc = quit. Edit Assets/Shaders/triangle.wgsl to hot-reload.");
    }

    /// <summary>Compiles the shader and builds the pipeline; keeps the old one if anything fails.</summary>
    bool TryBuildPipeline()
    {
        var shader = Shader.Load(Graphics, ShaderPath);
        if (shader is null) return false;

        var pipeline = RenderPipeline.Create(Graphics, new RenderPipelineSettings { Shader = shader, Label = "triangle" });
        if (pipeline is null)
        {
            shader.Dispose();
            return false;
        }

        _bindGroup?.Dispose();
        _pipeline?.Dispose();
        _shader?.Dispose();
        _shader = shader;
        _pipeline = pipeline;
        _bindGroup = BindGroup.ForUniform(Graphics, pipeline, _globals);
        return true;
    }

    protected override void Update(GameTime time)
    {
        if (Input.WasPressed(Key.Escape)) Exit();
        if (Input.WasPressed(Key.Space)) _paused = !_paused;
        if (!_paused) _animTime += time.DeltaTime;

        if (_shaderWatcher?.PollChanged() == true)
            Log.Info(TryBuildPipeline() ? "Shader reloaded." : "Shader reload failed; keeping the previous version.");

        if (time.FrameCount % 60 == 0)
            Window.Title = $"Ephir Sandbox  |  {time.Fps:0} fps  |  {Graphics.AdapterName}";
    }

    protected override void Render(Frame frame)
    {
        _globals.Write(new Globals { Time = _animTime, Aspect = Graphics.AspectRatio });

        using var pass = frame.BeginPass(ClearColor);
        pass.SetPipeline(_pipeline!);
        pass.SetBindGroup(0, _bindGroup!);
        pass.Draw(3);
    }

    public override void Dispose()
    {
        _shaderWatcher?.Dispose();
        _bindGroup?.Dispose();
        _pipeline?.Dispose();
        _shader?.Dispose();
        _globals?.Dispose();
        base.Dispose();
    }
}
