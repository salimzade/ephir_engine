# Ephir

A C# game engine for 2D, 3D and isometric games, built on .NET 10 and WebGPU.

## Run the sandbox

```bash
dotnet run --project samples/Ephir.Sandbox
```

An isometric playground (grass-and-stone grid, instanced 3D blocks, trees, a pixel-art hero) inside the
Ephir editor. Add `--no-editor` to run the bare game.

### Editor

The editor is a dark sidebar app around the running game.

| Page | What it does |
|---|---|
| Viewport | The running game. Click it to give the game keyboard and mouse. The side panel shows Game (settings from `IEditorPanel`), Inspector or Stats |
| Assets | List or grid view of `Assets/` grouped by type, with search and breadcrumbs. Drag files onto the window to import. Use ⋯ or right-click to rename, move to trash or open |
| Console | Engine log with level filter and search |
| Stats | Frame rate, frame-time graph, renderer and memory cards |

The top bar has Play / Pause, Step (while paused), FPS and Settings. The sidebar has the pages and the asset folder tree,
and the ▯ button collapses it. Settings (Ctrl+,) covers layout density, accent color, UI scale, viewport overlays,
notifications, shortcuts and asset browser defaults. They are saved to `~/.config/ephir/editor.json`.
Warnings, errors and asset changes show as notifications in the corner.

| Shortcut | Action |
|---|---|
| F1 | Hide / show the editor |
| Ctrl+P · Ctrl+Shift+P | Play / pause · step one frame |
| Ctrl+1–4 | Viewport · Assets · Console · Stats |
| Ctrl+, | Settings |

To use the editor with your own game: `game.Overlay = new EditorOverlay();` before `game.Run()`.

| Input | Action |
|---|---|
| WASD | Walk (relative to the camera) |
| Q / E | Rotate the camera 90° |
| Mouse wheel | Zoom |
| Tab | Cycle camera: isometric 2:1, true isometric, perspective |
| Left / right click | Raise / lower a block on the tile under the cursor |
| Esc | Quit |

Edit `samples/Ephir.Sandbox/Assets/Shaders/blocks.wgsl` while it runs: the shader reloads on save,
and a broken shader logs its error while the previous version keeps running.

## Tests

```bash
dotnet test
```

## Layout

| Project | Purpose |
|---|---|
| `Ephir.Core` | Time, colors, rays, logging, asset paths, file watching |
| `Ephir.Platform` | Window and input (Silk.NET / GLFW) |
| `Ephir.Graphics` | WebGPU device, frames, passes, shaders, pipelines, buffers, textures, cameras |
| `Ephir.Render2D` | `SpriteBatch`: batched sprites in world space (flat, ground, billboard) |
| `Ephir` | `EphirGame`, the game loop (fixed-step `FixedUpdate`, then `Update`, then `Render`), overlay hooks |
| `Ephir.Editor` | Dear ImGui editor: docking panels, viewport, asset browser, console, stats |
| `samples/Ephir.Sandbox` | Isometric test game |
| `tests/Ephir.Tests` | Unit tests |

## How 2D, isometric and 3D fit together

Everything is drawn in one 3D world (Y up, ground = XZ plane) through a `Camera`:

```csharp
var camera2D  = Camera.Orthographic2D(center, viewHeight: 10);          // classic 2D, XY plane
var cameraIso = Camera.Isometric(target, viewHeight: 12);               // 2:1 pixel-art isometric
var cameraTrue = Camera.Isometric(target, 12, IsometricStyle.True);     // true isometric
var camera3D  = Camera.Perspective(target, distance: 15);               // 3D
```

Sprites are quads in that world, so tiles, characters and 3D meshes share the depth buffer
and sort correctly without painter's-algorithm tricks:

```csharp
sprites.Begin(frame, camera);
sprites.Draw(tile, new Vector3(x + 0.5f, 0, z + 0.5f), Vector2.One, SpriteFacing.Ground);
sprites.Draw(hero, heroPos, new Vector2(0.75f, 1.125f), SpriteFacing.Billboard, origin: new(0.5f, 0));
sprites.End(pass);
```

Mouse picking: `camera.ScreenPointToRay(mouse, width, height).IntersectPlaneY(0)` gives the ground point under the cursor.

## Roadmap

1. ~~Window, loop, WebGPU, first shader with hot reload~~
2. ~~Buffers, depth, textures, sprite batch, cameras (perspective / ortho / isometric), picking~~
3. ECS and scenes
4. Tilemaps, 2D physics (Box2D)
5. glTF meshes, lighting, shadows, 3D physics (BepuPhysics)
6. Material system and post-processing
7. ~~ImGui editor (first version: viewport, assets, inspector, console, stats)~~ — scene/entity panels follow phase 3
