using System.Numerics;
using Ephir.Graphics;
using Ephir.Render2D;

namespace Ephir.Scenes.Rendering;

/// <summary>Components that draw something. Called every frame in edit and play mode.</summary>
public interface IRenderer
{
    void Render(RenderContext ctx);
}

/// <summary>
/// A batch of similar things drawn together (sprites, lines, instanced meshes). Components add items through
/// <see cref="RenderContext.Feature{T}"/>; the renderer draws every feature used this frame, ordered by <see cref="Order"/>.
/// </summary>
public abstract class RenderFeature : IDisposable
{
    /// <summary>
    /// Lower draws first. Opaque geometry ~0–99, alpha-tested sprites 100, transparent 200, overlays 300+. Overlays come after
    /// the post-processing: they keep their colors and find an empty depth buffer. Everything before them may be drawn in
    /// another format than the window's (<see cref="RenderPass.ColorFormat"/>).
    /// </summary>
    public virtual int Order => 0;

    /// <summary>
    /// True when this frame's drawing reads the depth of what was drawn before. The feature then gets a pass of its own
    /// where <see cref="BindingEntry.Depth"/> may be used and depth can't be written.
    /// </summary>
    protected internal virtual bool ReadsDepth => false;

    /// <summary>The <see cref="Order"/> where overlays begin.</summary>
    internal const int Overlays = 300;

    /// <summary>Called once, the first time the feature is used.</summary>
    protected internal virtual void Initialize(GraphicsDevice device) { }

    /// <summary>Called the first time the feature is used in a frame, before any items are added.</summary>
    protected internal virtual void Begin(RenderContext ctx) { }

    /// <summary>Records the frame's draw calls.</summary>
    protected internal abstract void Draw(RenderPass pass, RenderContext ctx);

    public virtual void Dispose() { }
}

/// <summary>What renderers get each frame: the camera, textures, and the features to draw with.</summary>
public sealed class RenderContext
{
    readonly SceneRenderer _renderer;

    internal RenderContext(SceneRenderer renderer) => _renderer = renderer;

    public GraphicsDevice Graphics => _renderer.Device;
    public TextureCache Textures => _renderer.Textures;
    public FontCache Fonts => _renderer.Fonts;
    public ModelCache Models => _renderer.Models;
    public MaterialCache Materials => _renderer.Materials;
    public Frame Frame { get; internal set; } = null!;
    public Camera Camera { get; internal set; } = null!;
    public Scene Scene { get; internal set; } = null!;
    public float AspectRatio => Frame.AspectRatio;

    /// <summary>What <c>time()</c> returns in shaders: game time in seconds, starting over every hour to stay precise.</summary>
    public float Time => (float)(_renderer.Time % 3600);

    internal LightSet Lights { get; } = new();
    internal EnvironmentState Environment { get; } = new();
    internal PostState Post { get; } = new();
    internal ShadowMaps Shadows => _renderer.Shadows;
    internal JointBuffer Joints => _renderer.Joints;
    internal ReflectionMaps Reflections => _renderer.Reflections;
    internal BakedMaps Baked => _renderer.Baked;
    internal StaticBatches StaticBatches => _renderer.StaticBatches;
    /// <summary>What is being drawn is a picture for the <see cref="ReflectionMaps"/>.</summary>
    internal bool IsReflection { get; set; }

    /// <summary>True when rendering through the editor's scene camera (not the game's camera).</summary>
    public bool IsEditorView { get; internal set; }

    /// <summary>The feature of type <typeparamref name="T"/>, created on first use.</summary>
    public T Feature<T>() where T : RenderFeature, new() => _renderer.Use<T>(this);

    /// <summary>An alpha-tested sprite: crisp edges, writes depth, any draw order.</summary>
    public void DrawSprite(Texture2D texture, Vector3 position, Vector2 size, SpriteFacing facing = SpriteFacing.Flat,
        Color? tint = null, Vector2? origin = null, float rotation = 0f, bool flipX = false, SourceRect? source = null) =>
        Feature<SpriteFeature>().Batch.Draw(texture, position, size, facing, tint, source, origin, rotation, flipX);

    /// <summary>A sprite with a material, which decides about blending. Its color multiplies <paramref name="tint"/>.</summary>
    public void DrawSprite(Material material, Texture2D texture, Vector3 position, Vector2 size, SpriteFacing facing = SpriteFacing.Flat,
        Color? tint = null, Vector2? origin = null, float rotation = 0f, bool flipX = false, SourceRect? source = null)
    {
        if (Materials.ForSprite(material) is not { } effect)
        {
            DrawSprite(Textures.White, position, size, facing, new Color(1f, 0f, 1f), origin, rotation); // magenta = broken material
            return;
        }
        Color t = tint ?? Color.White, m = material.Color;
        var feature = material.Blend is MaterialBlend.Transparent or MaterialBlend.Additive ? Feature<TransparentSpriteFeature>() : Feature<SpriteFeature>();
        feature.Batch.Draw(texture, position, size, facing, new Color(t.R * m.R, t.G * m.G, t.B * m.B, t.A * m.A), source, origin, rotation, flipX, effect);
    }

    /// <summary>A soft, blended sprite (shadows, glows, highlights), drawn after opaque things, back to front.</summary>
    public void DrawTransparentSprite(Texture2D texture, Vector3 position, Vector2 size, SpriteFacing facing = SpriteFacing.Flat,
        Color? tint = null, Vector2? origin = null, float rotation = 0f, bool flipX = false, SourceRect? source = null) =>
        Feature<TransparentSpriteFeature>().Batch.Draw(texture, position, size, facing, tint, source, origin, rotation, flipX);

    /// <summary>A mesh at a world transform. Its blended parts are drawn after solid things, far to near.</summary>
    /// <param name="material">Takes the place of the materials of all parts (see <see cref="Material.Texture"/>).</param>
    /// <param name="castShadows">Blended parts never do.</param>
    public void DrawMesh(RenderMesh mesh, in Matrix4x4 world, Color? tint = null, Material? material = null, bool castShadows = true) =>
        DrawMesh(mesh, world, tint, material, castShadows, default);

    /// <param name="slots">For each of the model's materials, one in its place, or null for <paramref name="material"/>.</param>
    /// <param name="lodBias">Over 1 keeps full detail farther away, under 1 goes simpler sooner; 0: always full detail.</param>
    internal void DrawMesh(RenderMesh mesh, in Matrix4x4 world, Color? tint, Material? material, bool castShadows, in SkinnedPose pose,
        RenderPart?[]? baked = null, Material?[]? slots = null, float lodBias = 1f)
    {
        var color = tint ?? Color.White;
        int light = -1;
        for (int i = 0; i < mesh.Parts.Count; i++)
        {
            var part = baked?[i] ?? mesh.Parts[i];
            if (part.HasLods && lodBias > 0)
                part = part.ForScreenSize(ScreenSize(pose.FirstJoint > 0 ? pose.Bounds : part.WorldBounds(world)) * lodBias);
            if (light < 0 && part.LightKind == 0)
                light = Baked.Add(pose.FirstJoint > 0 ? (pose.Bounds.Min + pose.Bounds.Max) * 0.5f : Vector3.Transform(mesh.Center, world));
            var chosen = slots is not null && (uint)part.Slot < (uint)slots.Length ? slots[part.Slot] ?? material : material;
            var look = chosen is null ? part.Material : Materials.ForMesh(chosen, part.Material);
            MeshFeatureBase feature = look.Transparent ? Feature<TransparentMeshFeature>() : Feature<MeshFeature>();
            feature.Add(part, world, color, look, castShadows, pose, Math.Max(light, 0));
        }
    }

    /// <summary>How big a box looks: its radius over half the view's height (1 fills the view from the middle to the edge).</summary>
    internal float ScreenSize(Bounds box)
    {
        float radius = (box.Max - box.Min).Length() * 0.5f;
        if (Camera.Projection == CameraProjection.Orthographic) return radius / MathF.Max(Camera.OrthoSize * 0.5f, 1e-4f);
        float distance = MathF.Max(Vector3.Distance((box.Min + box.Max) * 0.5f, Camera.Position) - radius, 1e-3f);
        return radius / (distance * MathF.Tan(Camera.FieldOfView * MathF.PI / 360f));
    }

    /// <summary>One part with a material already on the GPU.</summary>
    internal void DrawPart(RenderPart part, in Matrix4x4 world, Color tint, RenderMaterial look, bool castShadows, float lodBias = 1f)
    {
        if (part.HasLods && lodBias > 0) part = part.ForScreenSize(ScreenSize(part.WorldBounds(world)) * lodBias);
        int light = part.LightKind == 0 ? Baked.Add(Vector3.Transform(part.Center, world)) : 0;
        MeshFeatureBase feature = look.Transparent ? Feature<TransparentMeshFeature>() : Feature<MeshFeature>();
        feature.Add(part, world, tint, look, castShadows, default, Math.Max(light, 0));
    }

    /// <summary>A line hidden behind solid geometry.</summary>
    public void DrawLine(Vector3 a, Vector3 b, Color color) => Feature<LineFeature>().Add(a, b, color);

    /// <summary>A line drawn on top of everything (selection outlines, gizmos).</summary>
    public void DrawOverlayLine(Vector3 a, Vector3 b, Color color) => Feature<OverlayLineFeature>().Add(a, b, color);

    public void DrawBox(Bounds box, Color color, bool overlay = false)
    {
        LineFeatureBase f = overlay ? Feature<OverlayLineFeature>() : Feature<LineFeature>();
        f.AddBox(box, color);
    }
}

/// <summary>Draws a scene through a camera: collects <see cref="IRenderer"/> components, then draws each feature in order.</summary>
public sealed class SceneRenderer : IDisposable
{
    readonly Dictionary<Type, RenderFeature> _features = [];
    readonly List<RenderFeature> _active = [];
    readonly RenderContext _ctx;
    readonly PostProcessor _post;

    public SceneRenderer(GraphicsDevice device, TextureCache textures)
    {
        Device = device;
        Textures = textures;
        Fonts = new FontCache(device);
        Materials = new MaterialCache(device, textures);
        Models = new ModelCache(device, textures, Materials);
        Joints = new JointBuffer(device);
        Reflections = new ReflectionMaps(device);
        Baked = new BakedMaps(device);
        Shadows = new ShadowMaps(device, Joints, Reflections, Baked);
        StaticBatches = new StaticBatches(device, Materials);
        _post = new PostProcessor(device, Materials, textures);
        _ctx = new RenderContext(this);
    }

    public GraphicsDevice Device { get; }
    public TextureCache Textures { get; }
    public FontCache Fonts { get; }
    public ModelCache Models { get; }
    public MaterialCache Materials { get; }
    internal ShadowMaps Shadows { get; }
    internal JointBuffer Joints { get; }
    internal ReflectionMaps Reflections { get; }
    internal BakedMaps Baked { get; }
    /// <summary>Merges static meshes that look the same, for fewer draw calls.</summary>
    public StaticBatches StaticBatches { get; }
    /// <summary>Game time in seconds, for shaders that move.</summary>
    public double Time { get; set; }
    /// <summary>Whether the editor's scene view shows <see cref="Components.PostProcessing"/> and screen effects.</summary>
    public bool EffectsInEditorView { get; set; } = true;

    internal T Use<T>(RenderContext ctx) where T : RenderFeature, new()
    {
        var feature = Find<T>();
        if (!_active.Contains(feature))
        {
            _active.Add(feature);
            feature.Begin(ctx);
        }
        return feature;
    }

    T Find<T>() where T : RenderFeature, new()
    {
        if (_features.TryGetValue(typeof(T), out var feature)) return (T)feature;
        var made = new T();
        made.Initialize(Device);
        _features[typeof(T)] = made;
        return made;
    }

    /// <summary>Draws the sky and, with <paramref name="things"/>, the meshes of this frame as the context's camera sees them.</summary>
    void DrawReflection(Color clear, bool things)
    {
        var solid = _active.OfType<MeshFeature>().FirstOrDefault();
        var blended = _active.OfType<TransparentMeshFeature>().FirstOrDefault();
        if (things)
        {
            _ctx.Lights.Collect(_ctx.Scene, _ctx.Camera.Position, Baked.IsActive);
            solid?.DrawShadows(_ctx);
        }
        using var pass = _ctx.Frame.BeginPass(clear);
        if (things) solid?.Draw(pass, _ctx);
        if (_ctx.Environment.DrawsSky) Find<SkyFeature>().Draw(pass, _ctx);
        if (things) blended?.Draw(pass, _ctx);
    }

    /// <param name="extra">Called after the scene's renderers, e.g. for editor grids and outlines.</param>
    public void Render(Frame frame, Scene scene, Camera camera, Color clear, bool editorView = false, Action<RenderContext>? extra = null)
    {
        _ctx.Post.Collect(scene, !editorView || EffectsInEditorView, camera.Projection == CameraProjection.Perspective);
        if (!_ctx.Post.IsActive)
        {
            _post.Release();
            Draw(frame, scene, camera, clear, editorView, extra, null);
            return;
        }
        // The scene is drawn into an image of its own, and the last step of the post-processing into the real target.
        var target = frame.Target;
        _post.Lens.Prepare(camera, _ctx.Post, frame.Width, frame.Height);
        frame.SetTarget(_post.Begin(frame.Width, frame.Height));
        try { Draw(frame, scene, camera, clear, editorView, extra, () => frame.SetTarget(target)); }
        finally
        {
            frame.SetTarget(target);
            camera.Shift = default;
        }
    }

    void Draw(Frame frame, Scene scene, Camera camera, Color clear, bool editorView, Action<RenderContext>? extra, Action? backToTarget)
    {
        _active.Clear();
        Joints.Begin();
        Baked.Begin(scene, Time);
        _ctx.Frame = frame;
        _ctx.Camera = camera;
        _ctx.Scene = scene;
        _ctx.IsEditorView = editorView;
        _ctx.Environment.Collect(scene, clear, camera.Projection == CameraProjection.Perspective, Textures);

        StaticBatches.Begin();
        foreach (var r in scene.ComponentsOf<IRenderer>())
        {
            if (r is not Component { IsActive: true, IsRemoved: false } c) continue;
            try { r.Render(_ctx); }
            catch (Exception e) { scene.ReportError(c, e, "Render"); }
        }
        StaticBatches.Finish(_ctx);
        extra?.Invoke(_ctx);
        if (_ctx.Environment.DrawsSky) _ctx.Feature<SkyFeature>();

        Joints.Upload();
        Baked.Upload();
        _ctx.IsReflection = true;
        try { Reflections.Update(_ctx, scene, clear, things => DrawReflection(clear, things)); }
        finally { _ctx.IsReflection = false; }
        _ctx.Lights.Collect(scene, camera.Target, Baked.IsActive);
        foreach (var feature in _active)
            if (feature is MeshFeature solid) solid.DrawShadows(_ctx);

        var pass = frame.BeginPass(clear);
        bool readsDepth = false;
        int count = _active.Count;
        for (int i = 1; i < count; i++) // the few features by order; equal ones stay as they came
        for (int j = i; j > 0 && _active[j].Order < _active[j - 1].Order; j--)
            (_active[j], _active[j - 1]) = (_active[j - 1], _active[j]);
        for (int i = 0; i < count; i++)
        {
            var feature = _active[i];
            if (backToTarget is not null && feature.Order >= RenderFeature.Overlays)
            {
                pass.Dispose();
                Finish();
                pass = frame.BeginPass();
                readsDepth = false;
            }
            if (feature.ReadsDepth != readsDepth)
            {
                readsDepth = feature.ReadsDepth;
                pass.Dispose();
                pass = frame.BeginPass(clearDepth: false, readDepth: readsDepth);
            }
            feature.Draw(pass, _ctx);
        }
        pass.Dispose();
        if (backToTarget is not null) Finish();

        void Finish()
        {
            backToTarget();
            backToTarget = null;
            _post.Run(_ctx, _ctx.Post);
            _ctx.Camera.Shift = default; // overlays aren't smoothed
        }
    }

    public void Dispose()
    {
        foreach (var f in _features.Values) f.Dispose();
        _features.Clear();
        Fonts.Dispose();
        Models.Dispose();
        Materials.Dispose();
        Shadows.Dispose();
        Reflections.Dispose();
        Baked.Dispose();
        StaticBatches.Dispose();
        _post.Dispose();
        Joints.Dispose();
    }
}
