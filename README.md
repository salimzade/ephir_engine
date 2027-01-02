# Ephir

A C# game engine for 2D, 3D and isometric games, built on .NET 10 and WebGPU.

## Run the sandbox

```bash
dotnet run --project samples/Ephir.Sandbox
```

An isometric playground (grass-and-stone grid, instanced 3D blocks, trees, a pixel-art hero) inside the
Ephir editor. A small splash window shows while the scene loads and the scripts compile. Add `--no-editor` to run the
bare game.

In VS Code, install the C# extension and press F5 (Run and Debug): it starts **Ephir: Project Hub**; pick a project
there and its editor opens. **Ephir: Open a project…** asks for a game's folder and opens it straight away. Games
opened through the Hub run without the debugger: for breakpoints in the engine and in `Assets/Scripts`, start
**Debug: Sandbox in the editor**, **Debug: Sandbox without the editor** or **Debug: Tiny Swords in the editor**.

## Make your own game

A game lives in a folder of its own, anywhere on disk; the engine's repository stays untouched. Make one in the
**Project Hub** or with the `ephir` command:

```bash
dotnet run --project src/Ephir.Cli                                   # the Project Hub (`ephir` with nothing more)
dotnet run --project src/Ephir.Cli -- hub ~/games/CastleKeeper       # the Hub, opening that game in the editor
dotnet run --project src/Ephir.Cli -- new "Castle Keeper" -o ~/games/CastleKeeper --style top
cd ~/games/CastleKeeper && dotnet run                                # opens it in the editor
```

The Hub lists the projects (the last opened first; the editor adds the one it opens, the engine's samples too), makes
new ones and opens them: it compiles the project, shows the compiler's errors if any, then starts its editor in a window
of its own. Drop a project's folder on the Hub to add it. `ephir projects` prints the same list.

A new project has a `.csproj`, `Program.cs`, a `SceneGame` class, `Assets/Game.json`, a first script in
`Assets/Scripts`, VS Code settings (F5 runs the editor) and a `.gitignore`. It gets the engine in one of two ways:

| | How | For |
|---|---|---|
| Engine folder (`--engine DIR`) | `<Import Project="$(EphirPath)/src/Ephir.Game.targets" />`; `EphirPath` is in the .csproj | Working on the engine and a game together: engine changes show up at once. The default when `ephir` runs from the engine's folder |
| Packages (`--package [VERSION]`) | `PackageReference` to `Ephir.Game` and `Ephir.Editor` (`EphirVersion` in the .csproj) | Games that only use the engine |

`dotnet pack -c Release` in the engine's folder puts its packages into the local feed `~/.ephir/packages`
(`EPHIR_HOME` moves `~/.ephir`), which a package project's `nuget.config` points at. NuGet keeps a package once it has
it, so raise `Version` in `Directory.Build.props` before packing changes again. `src/Ephir.Hub` and `src/Ephir.Cli`
pack as .NET tools too (`ephir-hub`, `ephir`).

The project's settings are in the editor's Settings (Ctrl+,) › Project: the game's name, version, icon and start scene,
its window (resolution, full screen, vsync), physics layers and gravity.

### Editor

The running game stays in the middle and panels are docked around it, as in JetBrains IDEs: the hierarchy on the left,
the inspector on the right, assets and console side by side below. Icons at the window's edges show and hide panels
(right-click one to move its panel to another side); drag the gaps between panels to resize them. The layout is
remembered, and Settings › General resets it. For scene games (`SceneGame`) it is a level editor:

| Area | What it does |
|---|---|
| Hierarchy | The scene's entities as a tree. Drag to re-parent, right-click for create, duplicate, copy, paste, align, move and delete; **+** creates entities. Ctrl+click adds to the selection, Shift+click selects a range |
| Viewport | **Scene** view has its own camera, moved as in Unreal Engine (right-drag look and WASD/QE fly while held, wheel while held sets the speed; left-drag moves forward and turns, a click still selects; left+right or middle-drag pan; Alt+left orbit, Alt+right dolly, Alt+middle pan; wheel zooms towards the cursor; F focus; in orthographic views every drag pans; numpad 1/3/7/5 and the axes in the corner snap views, grid). **Game** view shows the main camera. Click to select |
| Gizmos | Move (W), rotate (E) and scale (R) handles on the selection: arrows and plane squares, rotation rings, scale boxes. X switches local/world axes. Snapping (magnet button, or hold Ctrl) uses steps you set by right-clicking the magnet. Dragging the selected entity itself slides it across the ground |
| Inspector | The selected entity's components, generated from their public fields: numbers, vectors, colors, enums, asset pickers and entity references (drag from the hierarchy). **Add component** lists every component class |
| Play / Stop | Play runs the scene (`Start`, `Update`); Stop restores it exactly as before, so play-mode changes are temporary |
| Assets | Folder tree and a list or grid of `Assets/`. Double-click a `.scene` to open it; a selected file shows in the Inspector. Drag files onto the window to import |
| Console · Input · Stats | Engine log with filters; input actions; frame rate, renderer and memory (Input and Stats start hidden) |

Scene edits are undoable (Ctrl+Z / Ctrl+Y) and saved with Ctrl+S. Settings (Ctrl+,) are saved to `~/.config/ephir/editor.json`.

| Shortcut | Action |
|---|---|
| Ctrl+P · Ctrl+Shift+P | Play / stop · pause |
| Ctrl+S · Ctrl+Z · Ctrl+Y | Save scene · undo · redo |
| Ctrl+D · Del · F | Duplicate · delete · frame selected |
| Ctrl+C · Ctrl+V | Copy the selection (with children) to the clipboard · paste it, in this scene or another |
| Ctrl+click | Add to the selection or take out, in the hierarchy and the viewport. The last one picked is active: the Inspector and handles show it, the others move, turn and scale with it, and Inspector edits go to all of them that have the same component. Right-click a selection to align, distribute evenly or drop to ground |
| W · E · R · X | Move · rotate · scale tool · local/world axes |
| Ctrl (while dragging) · Shift+Q/E | Snap · turn the scene camera |
| Ctrl+1–9 · Ctrl+Shift+M | Show or hide a panel (its number is in the icon's tooltip) · hide or bring back all panels |
| F1 · Ctrl+, | Hide editor · settings |

### Build the game

**Build** in the editor's top bar, or the `ephir` command, makes a folder that runs on a computer without .NET:

```bash
dotnet run --project src/Ephir.Cli -- build samples/Ephir.Sandbox                  # for this system
dotnet run --project src/Ephir.Cli -- build samples/Ephir.Sandbox -t all --archive # for all, each also as one file
```

The result is in the project's `Builds/<system>`: one program with .NET inside, a few native libraries and `Assets.pak`.
The editor, Roslyn and script sources stay out; scripts are compiled into the program. Every system can build for
every other (`windows`, `linux`, `macos`, `osx-x64`). Building needs the .NET SDK. Build the Windows version on Windows
when you can: only there can the C++ runtime be added, which a fresh Windows lacks (otherwise the build warns).

`Assets/Game.json` (Settings › Project edits it) has the game's name, version, icon (a square PNG), start scene and window.
Saves are kept in a folder with the game's name, together with `log.txt`, which replaces the console.

A game project gets the engine through `src/Ephir.Game.targets` or the `Ephir.Game` package (see
[Make your own game](#make-your-own-game)) and creates the editor only under `#if EPHIR_EDITOR` (see the sandbox). In game code, read assets with `Assets.Exists`, `OpenRead`, `ReadText` and
`ReadBytes`: files at `Assets.Path(…)` don't exist in a built game.

`--aot` compiles to machine code ahead of time (experimental, only for the system it runs on, needs its C++ tools).
Saves of your own classes don't work there yet; numbers, text, vectors and common lists do.

The macOS app is only signed for local use: to give it to others, sign and notarize it with an Apple developer account.

### Scenes and scripts

A game is a set of scenes (`Assets/Scenes/*.scene`, readable JSON). A scene is a tree of entities; each entity
has a `Transform` and components. Game logic is written in C# as script components in `Assets/Scripts`:

1. In the Inspector, click **Add component → New script…** (or **New script** in the Assets panel) and give it a name.
   The file opens in VS Code (VSCodium or Rider if that's what you have), and the component is added to the entity.
2. Write the logic and save. The editor recompiles in the background and reloads the scripts in a fraction of a
   second, without restarting; field values in the scene are kept. While playing, the reload waits until you stop.
3. Compile errors appear in the Console and the scene toolbar with file and line; click to jump there. The
   previous scripts keep running until the code compiles again.

Scripts are also part of the game's own project, so IntelliSense works as usual and the game builds and ships
with them (`dotnet run` without the editor uses the compiled-in versions). Public fields and properties are saved
and editable; `[Range]`, `[Tooltip]`, `[Asset(".png")]` and `Entity` fields shape the Inspector. A field can also hold
another component (`public Health? Target;`), or an array or `List<T>` of any of these. Mark public state that
shouldn't be saved with `[NotSerialized]`:

```csharp
public sealed class Spinner : Component
{
    [Range(0, 360)] public float DegreesPerSecond = 90;
    public Entity? LookAt;   // drag an entity here in the inspector

    protected override void Update(GameTime time) =>
        Transform.LocalEulerAngles += new Vector3(0, DegreesPerSecond * time.DeltaTime, 0);
}
```

Hooks: `Awake`, `Start`, `Update`, `FixedUpdate`, `OnValidate` (after an Inspector edit), `OnDestroy`. Helpers:
`GetComponent<T>()`, `Input`, `MainCamera`, `MouseRay()`, `Instantiate`, `Destroy`, `Scene.Find(...)`.

### Input actions

Scripts read named actions instead of keys, so players can rebind them and gamepads just work:

```csharp
var move = Input.Axis2D("Move");             // WASD, arrows, left stick or d-pad; x right, y forward
if (Input.Action("Jump").Pressed) Jump();
Zoom *= MathF.Pow(0.9f, Input.Axis("Zoom")); // mouse wheel
```

Actions live in `Assets/Input.json` and are edited on the editor's **Input** panel (Ctrl+5): pick a type (Button, Axis,
Vector2), add bindings by pressing the key or button, and watch each action's live value. Bindings are paths such as
`Key/Space`, `Mouse/Left`, `Gamepad/A`, `Gamepad/LeftStick`, `Gamepad/RightTrigger`, `Mouse/Wheel`, `Key/A,Key/D`
(an axis from two keys) or `Key/W,Key/S,Key/A,Key/D` (a direction from four). Raw `Input.IsDown(Key.W)`,
`Input.LeftStick` and friends are still there; `Key`, `MouseButton` and `GamepadButton` are Ephir's own types.

Players can pick their own controls. Their choices are kept in the player's settings, never in `Input.json`, and win
over the game's bindings:

```csharp
var jump = Input.Action("Jump");
if (Input.ListenForControl() is { } control && Input.Actions.FindByControl(control, except: jump) is null)
    Input.Actions.ReplaceControl(jump, control);   // "Key/J" replaces the keyboard control, "Gamepad/B" the gamepad one
Input.Actions.ReplacePart(Input.Action("Move"), 0, "Key/Z");   // one key of WASD: up, down, left, right
Input.Actions.ResetPlayerBindings();               // back to the game's
var shown = jump.ActiveBindings;                   // what works now, for the options screen
```

**Several players.** `Input.Player(0)`, `Input.Player(1)`… give the same actions per player, each with their own devices.
At first player 0 has the first gamepad and the keyboard, player 1 the second gamepad, and so on; change `GamepadIndex` and
`UsesKeyboard` to seat them differently. `Input.Gamepads` are the pads themselves.

```csharp
var move = Input.Player(1).Axis2D("Move");
Input.Player(1).Vibrate(low: 0.6f, high: 0.2f, seconds: 0.2f);
if (Input.Gamepads.FirstOrDefault(g => g.AnyPressed) is { } pad) Join(pad.Index);
```

Vibration works for Xbox-compatible pads on Windows and for pads with force feedback on Linux. A **UI Control Icon** draws the
button for an action, as it looks on the player's own pad; `ControlNames.Of("Gamepad/A", style)` gives its name.

### Physics

3D physics runs on [BepuPhysics](https://github.com/bepu/bepuphysics2) in fixed steps while playing. Add a
**Box**, **Sphere** or **Capsule Collider** to give an entity a shape (static by default: ground, walls), and a
**Rigidbody** to make it move: gravity, collisions, forces. Colliders on a body's children join its shape.
Kinematic bodies follow their transform and push dynamic ones (doors, platforms).

```csharp
public sealed class Ball : Component
{
    protected override void Start() => Rigidbody!.AddImpulse(new Vector3(0, 5, 0));

    protected override void OnCollisionEnter(Collision c) => Log.Info($"hit {c.OtherEntity.Name} at {c.RelativeVelocity.Length():0.0} m/s");
    protected override void OnTriggerEnter(Collider other) => Log.Info($"{other.Owner.Name} entered");
}

if (Physics.Raycast(MouseRay()!.Value, out var hit)) Select(hit.Entity);
var nearby = Physics.OverlapSphere(Transform.Position, 3f);
```

Bodies are interpolated between steps, sleep when at rest, and can use layers (`Collider.Layer`,
layer masks in queries). The editor's **Physics** panel names the layers, picks which ones collide and sets gravity
(`Assets/Physics.json`). The scene view draws colliders (toggle next to the grid button); a new collider fits the entity's
sprite or block, and the collider tool (**C**) resizes it with handles.

A **Mesh Collider** has the shape of a model: houses, ramps, terrain. By default it takes the mesh that the entity's Mesh
Renderer draws; **Model** and **Mesh** pick another one, such as a simpler mesh made for collisions. Standing still it uses
the exact triangles, so characters walk through doorways; the triangles are solid from their front side only. Under a
Rigidbody, as a trigger, or with **Convex** on, it is the mesh's convex hull, without holes and dents.

A collider's **Bounciness** makes things bounce. Joints connect a body to another one or to the world: **Fixed**, **Ball**,
**Hinge** and **Slider** (with limits and a motor) and **Distance** (a rod, rope or spring). A **Character Controller** walks
without being a rigidbody: `Move(motion)` slides along walls, climbs steps up to **Step Height** and slopes up to
**Slope Limit**, and rides platforms.

**2D physics** runs on [Box2D](https://box2d.org) in the XY plane, next to the 3D world: **Rigidbody 2D** with **Box**,
**Circle** or **Capsule Collider 2D**, `OnCollisionEnter2D` and friends, and `Physics2D.Raycast`.

### Lights

A **Light** (Add component › Rendering, or **+ › Light** in the Hierarchy) lights the meshes around it; sprites aren't lit.

| Type | |
|---|---|
| Directional | The sun: parallel light along the entity's forward direction. Its position doesn't matter |
| Point | A lamp or a fire: in all directions, fading out towards **Range** |
| Spot | A cone along the entity's forward direction: **Spot Angle** is its width, **Softness** the blur of its edge |

**Intensity** 1 shows a surface that faces the light in its own color. In the Scene view every light has an icon to click; the
selected one shows its range or cone. A scene without any Light has a fixed sun, which goes away with the first light you add,
also when that one is switched off. New 3D scenes start with a sun of their own. Up to 64 lights are drawn at once; with more,
the ones farthest from what the camera looks at are left out.

Turn on **Shadows** and what stands in the way of the light throws one. New suns have it on, other lights off; the fixed sun
of a scene without lights has none.

- **Shadow Strength** is how much of the light a shadow takes away. **Shadow Distance** (directional lights) is how far from
  the camera there are shadows: less is sharper.
- The brightest directional light in the scene can have shadows, and a few others: there are 24 shadow maps, a spot takes one
  and a point light six. Those nearest to what the camera looks at come first, the rest shine without shadows.
- **Cast Shadows** on a Mesh Renderer turns off the shadow of that mesh, for example a lamp shade with the light inside.
- Cutout materials and shaders that `discard` have shadows with the same holes, and shaders that move vertices have shadows
  that move along. Transparent and additive surfaces and sprites throw none.
- Shadows cost drawing time, point lights the most: everything around them is drawn up to six more times. But a shadow map is
  kept for as long as the light and what it shines on stay as they are, and when a few things move in front of a big scene
  only those are drawn again. So lamps that hang still are cheap; a lamp that moves, and the sun of a camera that moves, are not.
- What is out of sight isn't drawn. That goes for parts of a big mesh too, such as a scanned building: it is split into blocks
  when it is loaded. Meshes with a shader that moves vertices (`vs_main`) are always drawn whole.
- Big meshes (from 1500 triangles in a part, such as scans and sculpts) get simpler versions, made in the background
  after the model loads, and far away, where they look small, those are drawn: about a half, a quarter and an eighth of
  the triangles. They share the vertices with the full mesh, so they take little memory; texture seams and open edges
  keep their place. **LOD Bias** on a Mesh Renderer keeps full detail farther away (over 1), goes simpler sooner (under
  1) or turns it off (0). 49 statues of 140,000 triangles each: 6.6 million triangles down to 0.9 million, 85 → 238 fps,
  and the picture looks the same. Small low-poly models don't need it and don't get it.
- **Static** on a Mesh Renderer says that it never moves. Static meshes that look the same (same material, tint and
  shadows, also from different model files) are merged into a few big ones, so a room of many small props is a handful of
  draw calls. Models whose files each carry a copy of one texture (a palette) share it on the GPU. While static things are
  being moved in the editor they are drawn one by one, and merged again a moment after. Transparent meshes, shaders of your
  own, bones, baked light and big meshes aren't merged. In Dungeon Hero, 71 static pieces took the frame from 444 draw calls
  to 317 (106 → 122 fps on a GTX 1050). The **Stats** panel shows draw calls and triangles.
- A **Light Flicker** with **Wander** moves its light, and a moving light with shadows draws them again every frame: leave
  Wander at 0 for lamps with shadows.

```csharp
var torch = GetComponent<Light>()!;
torch.Intensity = 3 + 0.5f * MathF.Sin((float)time.TotalTime * 12);   // flicker
```

### Baked light

Real light goes from wall to wall and doesn't get into corners. That takes too long to work out while a game runs, so it is
done beforehand, for everything that stands still:

1. Add a **Baked Light** (Add component › Rendering) to an entity. **Mark what stands still** turns on **Static** on every Mesh
   Renderer without anything that could move it (a script, a rigidbody, an animator); look through them, or set it by hand.
2. Press **Bake light**. The editor stays usable meanwhile.
   The light goes into a `.light` file next to the scene, which comes along into the built game.
3. Bake again after changes. A static thing that was moved since is lit by the probes until then.

Static meshes get the light in every spot: in lightmaps, or on the vertices of scans, which have enough of them. Everything
else, such as characters, takes it from a grid of light probes as it moves. Baked light replaces the even soft light of the
Environment, so a closed room is as dark as its windows and lamps leave it. Only materials with **PBR** shading show it.

- **Detail** is how many pixels of light there are for each unit of length, **Samples** how many rays for each: more is less
  blotchy. Start low and raise them at the end. A room takes seconds, a huge scan minutes.
- **Baking** on a Light: **Mixed** lamps shine as always, and only what walls send on of them is baked. **Realtime** ones aren't
  in the baked light: use it for lamps that move or flicker. **Baked** ones are only in it, with soft shadows, and cost
  nothing in the game, but they have no highlights and things that move throw no shadow in them.

### Sky, fog and soft light

An **Environment** (**+ › Environment** in the Hierarchy) says what surrounds a scene. New 3D scenes have one; the first active
one counts. Without any there is the camera's **Background** and a fixed soft light.

- **Sky**: **Gradient** goes from the sky's color over the horizon to the ground, with a sun where the brightest directional
  light comes from: turn the light and the sun moves. **Panorama** shows an equirectangular image, twice as wide as high (PNG,
  JPG, BMP or TGA, or HDR, whose sun is really bright). **Background** keeps the camera's color.
- **Ambient** is the soft light that reaches meshes also in the shade: from the colors of the **Sky**, or **Colors** of your own.
- **Reflections** shows the sky in metal and smooth surfaces, blurrier on rough ones. Off, they reflect an even color.
- A **Reflection Probe** (Add component › Rendering) does that for a room: it takes a picture of everything around it, and what
  is inside its box reflects that. **Box Projection** fits it to the walls of a room with straight ones. Where boxes overlap
  the smallest counts; up to 8 work. In the editor it looks again by itself when something changed, in a game call `Refresh()`.
  Characters with bones aren't in the picture.
- **Fog** hides what is far away: **Linear** between two distances, **Exponential** thicker and thicker. It covers meshes,
  sprites and particles, and the sky near the horizon (**Fog On Sky**); world text stays readable. Give it a color close to the
  horizon's. A shader of your own has it through `shade()`, or `apply_fog(i, color)` without the light.

Sky and fog need a perspective camera; orthographic and isometric ones only get the soft light. Scripts can change everything
while the game runs:

```csharp
var surroundings = GetComponent<SceneEnvironment>()!;
surroundings.FogDensity = 0.01f + 0.01f * MathF.Sin((float)time.TotalTime * 0.2f);   // mist that comes and goes
```

### Post-processing

**Post-Processing** (**+ › Post-processing** in the Hierarchy) works on the finished picture of a scene. New 3D scenes have one;
the first active one counts. It also works for 2D and isometric games.

- **Tone Mapping** fits light brighter than white onto the screen. **Neutral** keeps all other colors as they are, **Filmic**
  has more contrast and lets bright colors fade to white, **None** cuts them off.
- **Bloom** is a glow around what is brighter than **Bloom Threshold**: lamps, highlights, materials with an **Emissive** color
  above 1. **Bloom Spread** is how far it reaches.
- Colors: **Exposure** (+1 is twice as bright), **Temperature**, **Tint**, **Filter**, **Contrast**, **Saturation**.
- **Vignette** shades the corners. **FXAA** smooths jagged edges; turn it off for crisp pixel art.

For realistic scenes there is more, all off at first:

- **SSAO** darkens corners and where things touch, as far as **Occlusion Radius** reaches.
- **TAA** smooths edges and fine patterns over several frames: calmer than FXAA, which it replaces.
- **Depth Of Field** blurs what is nearer or farther than the middle of the picture (**Auto Focus**) or a **Focus Distance**. It
  needs a perspective camera.
- **Auto Exposure** gets used to dark and bright places like an eye, between **Min** and **Max Exposure**.
- **LUT** is a table of colors made in another program: a `.cube` file, or a strip image. **Lut Strength** mixes it in.

UI, **Always On Top** text and scene fades are drawn afterwards and keep their colors. The star button above the Scene view
shows the scene there without post-processing.

A **Screen Effect** (Add component › Rendering) adds a shader of your own to the chain. **Assets › New › Screen Effect** makes
the shader, with its parameters in the Inspector as for other materials, and a material to pick in the component:

```wgsl
@fragment
fn fs_main(i: FsIn) -> @location(0) vec4<f32> {
    let color = screen_color(i.uv);
    let far = clamp(screen_depth(i.uv) / 50.0, 0.0, 1.0);   // distance from the camera in world units
    return mix(color, vec4<f32>(vec3<f32>(dot(color.rgb, vec3<f32>(0.3, 0.6, 0.1))), 1.0), far);
}
```

**Before Bloom** runs on the light of the scene, and what it makes brighter than white glows; **After Colors** runs on the
finished colors. Several effects run in the order of the Hierarchy. Scripts change settings while the game runs:

```csharp
GetComponent<PostProcessing>()!.Saturation = health / maxHealth;
GetComponent<ScreenEffect>()!.OwnMaterial().Set("strength", 0.8f);
```

With post-processing a scene is drawn in another format than the window's. A `RenderFeature` of your own needs a pipeline for
it: `TargetFormat = pass.ColorFormat`. `Scenes/Village.scene` in the sandbox has a glowing lantern and ink lines.

### Materials and shaders

A material (`.mat`, **Assets › New › Material**) says how a surface looks: color, texture, tiling, blending (Opaque, Cutout,
Transparent, Additive), shading, glow, double-sided. Pick it in the **Material** field of a Mesh Renderer or Sprite Renderer.
Select the file to edit it in the Inspector: the scene follows at once, the file is saved by itself, Ctrl+Z takes changes back.
On a mesh it replaces all of the model's materials; without a texture of its own it keeps the model's texture and colors.

A Mesh Renderer lists the model's own materials under **All Parts**, and each part can have a material of its own (the blade
of a sword metal, the handle wood), which wins over All Parts there. The palette button next to each offers ready looks:
**Matte**, **Satin**, **Glossy**, **Metal**, **Worn Metal**, **Toon**, **Unlit**, **Glowing**, **Glass**. A look makes a new
`.mat` in `Assets/Materials` and opens it to tune. The same menu puts a material on that part of every copy of the model, or on
every part with the same name in the scene (models exported together often share one, a texture atlas). You can also drop a
`.mat` from Assets on an object in the viewport: the part under the mouse gets it. In scripts: `renderer.SetPartMaterial(slot,
"Materials/Steel.mat")`, `renderer.Parts`, `MaterialPresets.Create("Metal")`.

**Shading** decides how a mesh answers to light. **PBR** is realistic, from **Metallic** and **Roughness**; models bring their
own values, roughness, normal and occlusion textures from Blender. A material can have its own: **Normal Map** (OpenGL, green is
up), **Surface Map** (green roughness, blue metallic) and **Occlusion Map** (red), as in glTF. **Toon** has a few flat **Steps** of light. **Unlit** is always fully
bright. In a shader, `shade()` applies whichever the material has.

For a look of your own, give the material a WGSL shader (**New › Shader** makes one that explains itself). Write only the part
you need, `fs_main` for the color or `vs_main` to move vertices; Ephir adds the other one. A shader that doesn't read
anything special works on both meshes and sprites:

```wgsl
struct Params {
    glow: vec4<f32>,  // @color @default(#4f8ef7) The color of the pulse
    speed: f32,       // @range(0, 10) @default(2) How fast it pulses
};
@group(2) @binding(0) var<uniform> params: Params;

@fragment
fn fs_main(i: FsIn) -> @location(0) vec4<f32> {
    let color = base_color(i);   // texture × material color × tint
    clip_alpha(color.a);         // the holes of Cutout
    let pulse = 0.5 + 0.5 * sin(time() * params.speed);
    return shade(i, vec4<f32>(mix(color.rgb, params.glow.rgb, pulse), color.a));  // light
}
```

The fields of the struct show up in the Inspector, with the notes in their comments: `@color`, `@toggle`, `@range(min, max)`,
`@default(value)`, then a tooltip. Textures go in the same group: `@group(2) @binding(1) var noise: texture_2d<f32>;` and a
`sampler` after it. Saving the shader reloads it; if it doesn't compile, the last working version stays and the Inspector
shows the line and the error. Magenta means that a material is missing or its shader has never worked.

From scripts, `Materials.Get("Materials/Water.mat")` is the shared material. To change one object only, use its own copy:

```csharp
GetComponent<SpriteRenderer>()!.OwnMaterial().Set("amount", 0.5f);
```

`Scenes/Village.scene` in the sandbox has water, leaves in the wind, and a shader that dissolves a sphere and a sprite.

### Models and photo scans

Put a `.glb` or `.gltf` into `Assets` and drag it into the scene. Large models such as photo scans of halls and buildings work
too: compressed meshes (Draco, meshopt, quantized values) are unpacked by the engine itself, on every platform.

Color textures with a side of 2048 pixels or more are block-compressed, with mipmaps: an eighth of the memory (a quarter when
see-through). That takes a few seconds the first time; the result is kept in `.ephir/cache`, and a built game has it in its
pack. Normal and roughness maps are not compressed. To change this for a model, edit the `.meta` file next to it:

```json
"model": { "compressTextures": true, "maxTextureSize": 4096 }
```

`maxTextureSize` scales larger textures down (0, the default, keeps their size); textures larger than the GPU can take are
always scaled down. For a scan, which has its light in the texture already, a material with **Shading** Unlit shows it as it was.

Not supported: textures stored only as WebP or KTX2 (Basis), and shape keys. A model is loaded in one go while the game waits,
and a `MeshCollider` on millions of triangles takes many seconds: use a simplified mesh for collisions.

### Animated models

A model placed from a `.glb` with animations gets a **Model Animator**. It plays the file's animations (in Blender: actions)
on the model's nodes, and meshes with an armature bend with their bones. **Clip** is played from the start, and in the Scene
view while the model is selected; the scene itself isn't changed by that. Scripts choose what plays:

```csharp
var anim = GetComponent<ModelAnimator>()!;
anim.Play("Idle");                                    // fades over in Fade Time, or Play("Idle", fade: 0.5f)
anim.Blend("Walk", "Run", speed / maxSpeed);          // both in step; call it every frame with the amount
anim.Play("Wave", loop: false);                       // stays in the last pose, see IsClipFinished
anim.ClipFinished += clip => anim.Play("Idle");
anim.Posed += () => head.LocalRotation *= lookAround; // after the bones were moved, before they are drawn
```

- Bones are entities: put a sword under the hand and it moves along. They are found by name, so they may get other parents
  but shouldn't be renamed.
- **Model** may be another file than the meshes: one file with animations fits all characters with the same bone names.
- A clip starts at its first key. Animate walking on the spot and let a script move the entity; movement from the clip isn't
  passed on. Shape keys aren't read yet.
- Shadows, materials and shaders of your own work as for other meshes: `project(v)` bends the vertex.

`Scenes/Village.scene` has a villager that walks, runs and waves (`Stroller`).

### Prefabs

A prefab is a reusable entity tree saved as an asset (`Assets/Prefabs/*.prefab`). Right-click an entity in the
Hierarchy › **Create prefab**; place copies with **+ › Prefab** or **Add to scene** in the Assets panel; spawn them
from scripts with a `public Prefab? Enemy;` field and `Instantiate(Enemy, position)`.

Copies stay linked: double-click a prefab to edit it on its own (a back button returns to the scene), save, and every
copy updates. Values you change on a copy are overrides: shown with a blue bar in the Inspector (right-click to
revert), kept when the prefab changes, and saved with the scene. The prefab strip in the Inspector has **Apply**
(write the copy's changes into the prefab), **Revert** and **Unpack**. Position and rotation of a copy are its own.
You can also drag an entity from the Hierarchy into Assets to make a prefab, and a prefab into the scene view to place it.

Prefabs can hold other prefabs, which stay linked: change the door and every house with that door follows. A **variant**
(right-click a copy or a prefab file › **Create variant**) follows its base prefab except for its own changes.

### Particles

A **Particle System** (Add component › Effects) emits 2D sprite particles into the 3D world: dust, sparks, smoke,
fire, magic. Particles are textured quads that face the camera (or lie on the ground, or stand upright), play a sprite
sheet over their life or show a random frame, and are drawn with one instanced draw call per texture. Alpha particles
from every system are sorted back to front together; additive ones glow on top. Both are hidden behind walls.

| Group | Settings |
|---|---|
| Emission | Play on start, looping, duration, rate over time, rate over distance (trails, footstep dust), burst, max particles, destroy when done |
| Particles | Lifetime, speed, start size and end size, rotation and spin, gravity (negative rises), drag, start and end color, fade in; size, speed and color over life as curves and a gradient |
| Collisions | Collide (bounce, surface friction, life lost on hit), emit on hit, emit on death, inherit velocity |
| Shape | Point, sphere, hemisphere, circle (flat on the ground), cone, box; world or local space |
| Look | Texture or sheet (columns × rows, over lifetime or random frame), alpha or additive blend, softness, facing |

Select an entity in the editor and its particle systems (and its children's) play right there, without Play. For a
one-shot effect make a prefab with Looping off and Destroy When Done on, then spawn it:

```csharp
public Prefab? HitEffect = new("Prefabs/Hit.prefab");
Instantiate(HitEffect, enemy.Transform.Position);

var sparks = GetComponent<ParticleSystem>()!;
sparks.Emit(20);            // a burst now
sparks.Play(); sparks.Stop();
```

**Curves and gradients.** Click *None* next to **Size Over Life** or **Color Over Life** to start from the plain values
and open the editor: click to add a point, drag to move it, right-click to remove it. Your own components can have such
fields too: `public Curve? Falloff;`, `public Gradient? Tint;`, read with `Falloff.Evaluate(t)` for `t` in 0..1.

**Collisions.** **Collide** makes particles bounce off colliders (one raycast per particle and frame, so use it for
tens or hundreds of particles, not thousands). For sparks or splashes add a child with its own Particle System and
point **Emit On Hit** or **Emit On Death** at it: it emits its **Burst** there and no longer plays on its own.

**Soft particles.** **Softness** fades a particle out just in front of solid things, so smoke doesn't end in a hard line
where it meets the ground.

**Turbulence.** **Turbulence** gives particles a swirling push that differs from spot to spot and changes over time, so
flames lick, smoke curls and embers drift instead of rising in straight lines. **Turbulence Scale** is the size of the
swirls, **Turbulence Speed** how fast they change. It costs a few sines per particle.

**Built-in images.** Without a **Texture**, **Image** picks one drawn by the engine: **Soft Dot**, **Flame**, **Smoke** or
**Spark**. They are white; the colors over life tint them.

**Fire.** **Create › Effects** has a whole **Torch fire**, **Campfire** or **Candle flame**: flames, smoke and embers as
particle systems and a warm point light with a **Light Flicker**. The light wavers and drifts a little, so shadows quiver.
The same menu, and **Ready effects…** in a Particle System's Inspector, give single effects: Torch Flame, Campfire Flame,
Candle Flame, Smoke, Embers, Sparks and Magic. Tune them as you like afterwards. Fire is drawn with particles, not simulated:
a torch is about 30 of them. In scripts: `ParticlePresets.CreateFire(scene, FireKind.Torch, parent)` and
`ParticlePresets.Apply(system, "Smoke")`.

### Text and UI

**World text.** A **Text Renderer** draws text in the world: name tags, damage numbers, signs. Fonts are signed
distance fields, so text stays sharp at any zoom and can have an outline. The built-in font is Noto Sans Bold
(Latin, Cyrillic, common symbols); set **Font** to any `.ttf` in Assets for another. **Always On Top** draws it over
walls. Text is shaped with [HarfBuzz](https://harfbuzz.github.io): kerning, ligatures, joined Arabic letters and
right-to-left lines work when the font has them. Characters a font lacks are not taken from another font.

**Screen UI.** Put a **UI Canvas** on an entity; its children with UI parts form the menus and HUD. Each part has a
**UI Transform**: an **Anchor** (a corner, an edge, the middle, or stretched along an axis), an **Offset** and a
**Size** in canvas units. The canvas is 720 units tall by default whatever the window size (**Reference
Resolution**, **Scale Mode**). Select a part in the scene view to drag and resize it: edges snap to its neighbors, and
Ctrl snaps to a grid of 8 units.

| Part | What it does |
|---|---|
| UI Panel | Color or texture rectangle; nine-slice with **Border**; blocks clicks to the game |
| UI Image | A picture, aspect kept |
| UI Text | Text with alignment, wrapping, outline; **Auto Size** in layouts |
| UI Button | `Clicked` event; tints its panel for focus, press and disabled |
| UI Slider | Drag or left/right; `ValueChanged` |
| UI Input Field | One-line text box; `Changed`, `Submitted` |
| UI Progress Bar | Fills with **Value** |
| UI Control Icon | The key or gamepad button for an **Action** |
| UI Layout | Places children in a column, row or grid; **Fit Content** grows to hold them |
| UI Scroll View | Clips its children and scrolls with the wheel and with focus |

Mouse, keyboard and gamepad all work: arrows, d-pad or the stick move focus, Enter / Space / gamepad A press,
Esc / gamepad B raise `UiCanvas.Cancelled`. Games skip their own clicks with `UiCanvas.IsPointerOverUi(Scene)`.

```csharp
Scene.Find("Play")!.GetComponent<UiButton>()!.Clicked += () => Scene.Game!.TimeScale = 1;
var hp = Scene.Find("Health")!.GetComponent<UiProgressBar>()!;
hp.Value = health / maxHealth;
```

**Time.** `Game.TimeScale` slows or pauses game time (0 stops physics and fixed updates; `Update` still runs, and
`time.UnscaledDeltaTime` keeps menus moving). `Game.Freeze(0.06f)` is a short hitstop. Typed characters are in
`Input.TypedText`.

**Screenshots.** F12 saves `Screenshots/ephir-<time>.png`. `EPHIR_SCREENSHOT=out.png` saves frame 90
(`EPHIR_SCREENSHOT_FRAME`) and, with `EPHIR_SCREENSHOT_EXIT=1`, quits: handy for checking visuals from scripts.
Such a run keeps drawing when a full screen game loses the focus; otherwise the game minimizes and waits
(`WindowSettings.MinimizeOnFocusLoss`).

### Navigation

Add a **Nav Grid** to an entity: from its position it covers **Size** (x, z) in cells of **Cell Size**, and it builds
itself from the scene's colliders: a ray down finds each cell's floor, and a box checks an agent fits there. Steps up
to **Step Height** connect; taller blocks become islands of their own. Rigidbodies and triggers don't block it.
Select the grid in the editor to see its cells (green walkable, red blocked, blue cheaper, yellow dearer).

A **Nav Area** box blocks cells (a campfire) or changes their **Cost** (0.5: a road agents prefer; 5: mud they go
around). A **Nav Agent** walks its entity there, steering around walls and other agents. With a dynamic rigidbody it
sets the body's velocity, otherwise it moves the transform along the floor.

```csharp
var agent = GetComponent<NavAgent>()!;
agent.SetDestination(target);            // false: unreachable, but it still gets as close as it can
agent.Arrived += () => StartIdle();
agent.Follow(hero.Entity, distance: 1.3f);
var grid = agent.Grid!;
grid.RandomPoint(home, 5f, random, out var spot);   // somewhere reachable to wander to
grid.MarkDirty();                         // walls changed: rebuild before the next path
```

For big open maps and levels with several floors, use a **Nav Mesh** instead. Its box (from the entity's position,
**Size** in x, y and z) is scanned from the top down, so floors above one another, bridges and balconies all count;
the walkable floor becomes a few rectangles, and paths run over those with A* and are pulled tight through the portals
between them (a 200 × 200 map at 0.5 cells: 160 000 cells, about 500 polygons, a path across in 0.3 ms). The map is
cut into tiles of **Tile Size** cells: a wall that moves rescans only the tiles around it. An agent inside a nav mesh's
box walks the mesh; elsewhere it uses a grid.

With **Build In Background** (on by default) scanning runs on another thread over a copy of the standing colliders, so
a big map doesn't stop the game: until the first build is done agents wait (they look again by themselves), and later
rescans swap in when ready (`IsBuilding`, `BuildProgress`, the `Built` event; `WaitForBuild()` behind a loading screen).
**Bake nav mesh** in its inspector scans the whole box into `Level.navmesh` next to the scene and names it in **Data**:
the game then loads the file instead of scanning, and scans again only the tiles around what changed since baking. A
file made with other settings is left alone (with a warning) and the mesh is built as if there were none.

A **Nav Obstacle** (a box or an upright cylinder) is something that comes and goes: while it moves agents step around
it, and once it has stood still for **Time To Stationary** it cuts a hole in the nav mesh (**Carve**). Cutting only
redraws the polygons of the tiles it touches, with no physics, and only on its own floor. A **Nav Link** joins two
places walking can't: a jump over a gap, a drop from a ledge (one way), a ladder (**Kind** Climb), a portal
(Teleport). Select it to drag its **From** and **To** ends in the scene view (onto whatever is under the mouse; Shift
keeps the height). Agents cross it by themselves, or with **Kind** Custom the game does it:

```csharp
agent.LinkStarted += link =>
{
    if (link.Kind != NavLinkKind.Custom) { animator.Play("Jump"); return; }
    var (from, to) = agent.CurrentLinkEnds;
    Tween.Move(agent.Transform, to, 1.5f).OnComplete(agent.CompleteLink);   // e.g. ride a lift
};
var mesh = agent.Mesh!;
mesh.FindPath(a, b, points);              // List<NavPathPoint>: Link is set where the path takes a link
```

### Scenes and saves

`Game.Scenes.Change("Scenes/Cave.scene")` fades out, reads the file in the background, swaps the scene and fades back
in. Entities with a **Persistent** component (or `DontDestroyOnLoad(entity)`) come along: the hero, the camera, the UI,
the music. If the new scene has its own persistent copy with the same key (so it can be played on its own), that copy is
skipped and references to it point at the one that came along. `LoadAdditive` adds another scene's entities to the
current one and gives back a handle to `Unload` them.

```csharp
Game.Scenes.Change("Scenes/Cave.scene", scene =>
    hero.Transform.Position = scene.Find("Entrance")!.Transform.Position);   // once the new entities exist

Save.Set("coins", 12);                    // progress: numbers, text, vectors, lists, records
int coins = Save.Get("coins", 0);
Save.Write();                             // slot "save" (or Save.Write("slot2")); Save.Load() goes back to it
Settings.Set("musicVolume", 0.6f);        // player settings, kept apart from saves
```

A component that implements `ISaveable` (`OnSave(SaveData)` / `OnLoad(SaveData)`) has its state saved. While the game
runs, each scene's state is kept when you leave it, so coming back finds it as it was; `Save.Write` puts everything in
the slot file. Saves and settings.json go to the user's application data folder, named after the window title
(`EPHIR_SAVE_DIR` overrides it). In the editor, the scene menu shows that folder or deletes its saves, and Stop always
goes back to the scene that was open before Play.

### Audio

Put `.wav` or `.ogg` (Vorbis) files in Assets (the asset browser plays them: select one, or double-click). An **Audio Source** plays its
**Clip** from the entity: in 3D by default, full volume up to **Min Distance** and silent past **Max Distance**,
panned to its side of the listener. Turn **Spatial** off for music and UI, and **Stream** on for long music. Each
sound goes through a **Bus** (Master, Music, Effects, UI, or your own) with its own volume, mute and pause. The
listener is an **Audio Listener** entity, or else the point the main camera looks at. Edit a sound and it reloads.

```csharp
PlaySound("Sounds/hit.wav");                                  // once, here, with a little random pitch
PlaySound("Sounds/click.wav", spatial: false, bus: "UI");
var audio = Game.Audio;
audio.PlayMusic(AudioClips.Get("Sounds/boss.ogg", stream: true)!, fade: 2f);   // crossfades
audio.Bus("Music").Volume = 0.5f;
audio.Bus("Effects").Paused = true;                           // pause menu: the world goes quiet
```

A **UI Canvas** has a **Click Sound** and **Focus Sound** for its buttons (a button can override its click). Sound
goes out through OpenAL Soft, which comes with the engine (on Linux an installed `libopenal1` is used first); without an
audio device the game runs silently. `EPHIR_NO_AUDIO=1` turns sound off. MP3, FLAC and Opus
aren't decoded: convert them to OGG or WAV.

### Animation

**Sprite sheets.** A `SpriteRenderer` shows one frame of a sheet (`Columns`, `Rows`, `Frame`). A `.anim` file
(Assets › New › Sprite Animation, with the sheet image selected) names clips and the transitions between them, and a
**Sprite Animator** on the same entity plays it. Edit the file while the game runs and it reloads.

```json
{
  "texture": "Sprites/hero_sheet.png", "columns": 4, "rows": 2,
  "clips": [
    { "name": "Idle", "frames": [0, 1], "fps": 2 },
    { "name": "Walk", "frames": [4, 5, 6, 7], "fps": 9, "events": [{ "frame": 0, "name": "Step" }] },
    { "name": "Attack", "frames": [2, 3], "fps": 12, "loop": false, "events": [{ "frame": 1, "name": "Hit" }] }
  ],
  "start": "Idle",
  "transitions": [
    { "from": "*",      "to": "Attack", "when": "Attack" },
    { "from": "Attack", "to": "Idle",   "afterClip": true },
    { "from": "Idle",   "to": "Walk",   "when": "Speed > 0.1 && Grounded" },
    { "from": "Walk",   "to": "Idle",   "when": "Speed <= 0.1" }
  ]
}
```

Transitions are checked in order; `from: "*"` means any clip, `when` joins conditions with `&&` (`Speed > 0.1`,
`Grounded`, `!Grounded`, or a trigger name), and `afterClip` waits for the clip to end. Scripts set the parameters
and listen for events:

```csharp
var anim = GetComponent<SpriteAnimator>()!;
anim.SetFloat("Speed", velocity.Length());
anim.SetBool("Grounded", grounded);
if (Input.Action("Attack").Pressed) anim.SetTrigger("Attack");   // used up by the transition it fires
anim.Event += name => { if (name == "Hit") DealDamage(); };
```

Double-click a `.anim` file in Assets to edit it in the **Sprite Animation** panel: click the sheet to add frames to a
clip, drag them into order, right-click one for an event, and draw transitions between clips by dragging from the dot
on a clip. Changes are saved at once; Ctrl+Z works while the panel has focus.

Selecting an entity in the editor plays its animator's start clip (or **Start Clip**) right there.

**Timelines** animate fields of components with keys. Add a **Timeline Player** to an entity, open the **Timeline**
panel and pick fields of the entity or its children with **+ Field**. With the playhead where you want it, change the
field in the Inspector or move the entity in the scene view: that sets a key. The scene view shows the playhead's
moment, and the scene itself keeps its resting values. Double-click a line to add a key, or the Events line to add an
event:

```csharp
var door = GetComponent<TimelinePlayer>()!;   // Play On Start is off
door.Event += name => { if (name == "Slam") PlaySound("Sounds/slam.wav"); };
door.Play();                                  // Play(backwards: true) closes it
```

**Tweens** animate any value in play mode, with easing, delays, loops and chains. They belong to an entity and stop
when it's destroyed:

```csharp
Tween.Move(door.Transform, new Vector3(0, 3, 0), 1.2f).WithEase(Ease.InOutCubic).WithDelay(0.5f);
Tween.Scale(Transform, Vector3.One * 1.3f, 0.08f)
     .Then(Tween.Scale(Transform, Vector3.One, 0.3f).WithEase(Ease.OutBack))
     .OnComplete(() => Log.Info("popped"));
Tween.PunchScale(body, new Vector3(0.2f, -0.2f, 0), 0.3f);   // squash on landing
Tween.Tint(sprite, Color.White, 0.05f).Loop(2, yoyo: true);    // hit flash
Tween.Value(this, 0, 100, 1f, v => Score = (int)v);
```

**Camera shake**: `ShakeCamera(0.3f)` from any component (or `Scene.MainCamera?.Shake(...)`). Shakes add up to 1 and
fade at the camera's **Shake Recovery** rate; distance, angle and frequency are on the camera.

Built in: `SpriteRenderer`, `SpriteAnimator`, `TimelinePlayer`, `ParticleSystem`, `TextRenderer`, `SceneCamera`, `NavGrid`, `NavMesh`, `NavAgent`, `NavArea`, `NavObstacle`, `NavLink`, and the UI parts. Renderers implement `IRenderer` and draw through `RenderContext`
(sprites, lines, or your own `RenderFeature`, as the sandbox's instanced blocks do). The sandbox town
is made of `TileGround` and `BlockStack` (`samples/Ephir.Sandbox/Town.cs`) plus scripts in
`Assets/Scripts`: `HeroController`, `CameraController`, `BlockBuilder`, `GameMenu` (main menu, pause, options, HUD), `Villager`, `Pet` and `Stroller`. Edit one while the editor runs.
The trees are copies of `Assets/Prefabs/Tree.prefab`. The campfire is three particle systems (additive flames and embers, alpha smoke); raising a block puffs `Prefabs/Dust.prefab` and the block pops up with a tween; lowering one throws `Prefabs/Debris.prefab` and shakes the camera. The hero plays `Animations/hero.anim` (idle, walk with footstep dust, jump, land) and squashes on landing; its name floats above it, and every raised block pops up a "+1". The game opens on a main menu; the HUD counts blocks. Two villagers stroll the town (preferring the roads, a cheaper Nav Area) and greet the hero; a slime follows the hero around obstacles, and building walls changes their paths. The hero is a capsule rigidbody; blocks, trees, the ground
and invisible walls are colliders, and the builder aims with a physics raycast.

Play mode in the sandbox:

| Keyboard / mouse | Gamepad | Action |
|---|---|---|
| WASD or arrows | Left stick or d-pad | Walk (relative to the camera) |
| Space | X | Jump (onto low blocks) |
| Q / E | LB / RB | Rotate the camera 90° |
| Mouse wheel | | Zoom |
| Tab | Y | Cycle camera: isometric 2:1, true isometric, perspective |
| Left / right click | A / B | Raise / lower a block on the tile under the cursor |
| Esc | Start / Back | Pause menu (Resume, Options, Main Menu) |
| Arrows, Enter, Esc | D-pad, A, B | Move through menus, press, go back |
| F12 | | Screenshot |

Edit `samples/Ephir.Sandbox/Assets/Shaders/blocks.wgsl` while it runs: the shader reloads on save,
and a broken shader logs its error while the previous version keeps running.

## Tests

```bash
dotnet test
EPHIR_BUILD_TESTS=1 dotnet test --filter EndToEnd   # also builds and starts real games; opens a window
```

## Layout

| Project | Purpose |
|---|---|
| `Ephir.Core` | Time, colors, rays, logging, assets and the asset pack, `Game.json`, file watching, PNG writing |
| `Ephir.Platform` | Window and input (Silk.NET / GLFW) |
| `Ephir.Graphics` | WebGPU device, frames, passes, shaders, pipelines, buffers, textures, cameras |
| `Ephir.Render2D` | `SpriteBatch`: batched sprites in world space (flat, ground, billboard) |
| `Ephir.Audio` | Mixer (buses, 3D voices, streaming), WAV clips, OpenAL output loaded at run time |
| `Ephir` | `EphirGame`, the game loop (fixed-step `FixedUpdate`, then `Update`, then `Render`), overlay hooks |
| `Ephir.Scenes` | Scenes, entities, components, transforms, JSON scene files, scene renderer, `SceneGame`, 3D and 2D physics (BepuPhysics, Box2D), scene changes, saves and settings |
| `Ephir.Editor` | Dear ImGui editor: hierarchy, inspector, play mode, viewport, assets, console, stats |
| `Ephir.Build` · `Ephir.Cli` | Building a game for players, new projects and the list of projects; the `ephir` command |
| `Ephir.Game` | The package games reference: `Ephir.Scenes` and the build settings (`build/Ephir.Game.targets`) |
| `Ephir.Hub` | The Project Hub |
| `samples/Ephir.Sandbox` | Isometric test game |
| `samples/Ephir.TinySwords` | 2D castle defense; its art has to be [downloaded separately](samples/Ephir.TinySwords/README.md) |
| `tests/Ephir.Tests` | Unit tests |

## How 2D, isometric and 3D fit together

Everything is drawn in one 3D world (Y up, ground = XZ plane) through a `Camera`:

```csharp
var camera2D  = Camera.Orthographic2D(center, viewHeight: 10);          // classic 2D, XY plane
var cameraIso = Camera.Isometric(target, viewHeight: 12);               // 2:1 pixel-art isometric
var cameraTrue = Camera.Isometric(target, 12, IsometricStyle.True);     // true isometric
var camera3D  = Camera.Perspective(target, distance: 15);               // 3D
```

No style is built in: a project only picks what its scenes **start** as, its **kind of game** (Game.json `"style"`,
chosen in the Project Hub, with `ephir new --style side|top|iso|3d`, or later in Settings › Project › Game):

| Style | Camera | Gravity | For |
|---|---|---|---|
| `side` (default) | Orthographic, flat (XY plane) | Down | Platformers, runners |
| `top` | Orthographic, flat (XY plane) | None | Strategy, RPGs, top-down shooters |
| `iso` | Orthographic, yaw 45°, pitch 30° | Down | City builders, tactics |
| `3d` | Perspective over the ground (XZ) | Down | 3D games |

New scenes (Hierarchy › New scene lets you choose again) and new cameras follow it; `SceneCamera.ApplyStyle(style)`
and `Camera.ForStyle(style)` do the same from code. A camera component starts flat (2D). The editor's grid lies in
the XY plane under a flat camera and on the ground otherwise.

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

The detailed, step-by-step plan (in Russian) is in [plan.md](plan.md). Summary:

1. ~~Window, loop, WebGPU, first shader with hot reload~~
2. ~~Buffers, depth, textures, sprite batch, cameras (perspective / ortho / isometric), picking~~
3. ~~Scenes, entities and components; editor hierarchy, inspector, play/stop, undo; move/rotate/scale gizmos; C# scripts with hot reload; prefabs; input actions and gamepads; 3D physics; particles; sprite animation, tweens, camera shake; SDF text and game UI; grid pathfinding and agents; audio; scene changes and saves; building the game for players~~
4. Tilemaps, 2D physics (Box2D)
5. glTF meshes, lighting, shadows, 3D physics (BepuPhysics)
6. ~~Materials with custom WGSL shaders, post-processing~~
7. ~~ImGui editor: viewport, assets, console, stats, scene editing~~

## Credits

Editor icons: [Solar](https://icon-sets.iconify.design/solar/) by 480 Design, licensed under
[CC BY 4.0](https://creativecommons.org/licenses/by/4.0/) (files in `src/Ephir.Editor/Icons`).
