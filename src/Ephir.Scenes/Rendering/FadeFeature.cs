using Ephir.Graphics;
using Ephir.Render2D;

namespace Ephir.Scenes.Rendering;

/// <summary>Covers the whole screen with a color, on top of everything (scene transitions).</summary>
public sealed class FadeFeature : RenderFeature
{
    QuadBatch _batch = null!;

    public Color Color { get; set; }

    public override int Order => 900;

    protected internal override void Initialize(GraphicsDevice device) => _batch = new QuadBatch(device);

    protected internal override void Draw(RenderPass pass, RenderContext ctx)
    {
        if (Color.A <= 0) return;
        _batch.Begin(ctx.Frame, QuadBatch.PixelProjection(ctx.Frame.Width, ctx.Frame.Height));
        _batch.DrawRect(ctx.Textures.White, System.Numerics.Vector2.Zero, new System.Numerics.Vector2(ctx.Frame.Width, ctx.Frame.Height), Color);
        _batch.End(pass);
    }

    public override void Dispose() => _batch?.Dispose();
}
