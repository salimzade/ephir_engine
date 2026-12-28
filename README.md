# Ephir

A C# game engine for 2D, 3D and isometric games, built on .NET 10 and WebGPU.

## Run the sandbox

```bash
dotnet run --project samples/Ephir.Sandbox
```

Space pauses, Esc quits. Edit `samples/Ephir.Sandbox/Assets/Shaders/triangle.wgsl`
while it runs: the shader reloads on save, and a broken shader logs its error
while the previous version keeps running.

## Layout

| Project | Purpose |
|---|---|
| `Ephir.Core` | Time, colors, logging, asset paths, file watching |
| `Ephir.Platform` | Window and input (Silk.NET / GLFW) |
| `Ephir.Graphics` | WebGPU device, frames, render passes, shaders, pipelines, uniform buffers |
| `Ephir` | `EphirGame`, the game loop (fixed-step `FixedUpdate`, then `Update`, then `Render`) |
| `samples/Ephir.Sandbox` | Test game |

## Writing a game

```csharp
public sealed class MyGame : EphirGame
{
    protected override void Init() { /* load shaders, build pipelines */ }
    protected override void FixedUpdate(float dt) { /* physics, 60 Hz */ }
    protected override void Update(GameTime time) { /* gameplay, input */ }
    protected override void Render(Frame frame)
    {
        using var pass = frame.BeginPass(ClearColor);
        // pass.SetPipeline(...); pass.SetBindGroup(...); pass.Draw(...);
    }
}
```

## Roadmap

1. ~~Window, loop, WebGPU, first shader with hot reload~~
2. Vertex/index buffers, textures, sprite batch, cameras (perspective / ortho / isometric)
3. ECS and scenes
4. Tilemaps, isometric grid and picking, 2D physics (Box2D)
5. glTF meshes, lighting, shadows, 3D physics (BepuPhysics)
6. Material system and post-processing
7. ImGui editor
