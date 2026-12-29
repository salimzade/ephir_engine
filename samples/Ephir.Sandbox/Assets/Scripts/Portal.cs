using System.Numerics;
using Ephir;
using Ephir.Physics;
using Ephir.Render2D;
using Ephir.Scenes;
using Ephir.Scenes.Navigation;
using Ephir.Scenes.Rendering;

namespace Ephir.Sandbox;

/// <summary>
/// Step on it and the game moves to another scene, putting the hero (and the pet and camera with it) at the
/// <see cref="Spawn"/> entity there. The hero, camera, UI and music are Persistent, so they come along.
/// </summary>
[ComponentMenu("Town/Portal")]
public sealed class Portal : Component, IRenderer
{
    [Asset(".scene")] public string TargetScene = "";
    [Tooltip("Name of the entity in the target scene where the hero appears.")]
    public string Spawn = "";
    [Range(0.3f, 3f)] public float Radius = 0.6f;
    [Asset(".png")] public string Ring = "Sprites/highlight.png";
    public Color Color = new(0.35f, 0.75f, 1f, 0.85f);

    bool _armed;
    float _time;

    protected override void Start() => _armed = HeroDistance() is not { } d || d > Radius; // arriving here doesn't send you back

    protected override void Update(GameTime time)
    {
        _time += time.DeltaTime;
        if (HeroDistance() is not { } distance || Game.Scenes.IsChanging) return;
        if (distance > Radius + 0.4f) _armed = true;
        if (!_armed || distance > Radius || string.IsNullOrEmpty(TargetScene)) return;
        _armed = false;
        PlaySound("Sounds/portal.wav", 0.8f, spatial: false);
        var spawn = Spawn;
        Game.Scenes.Change(TargetScene, scene => Arrive(scene, spawn));
    }

    float? HeroDistance()
    {
        if (Scene.FindComponent<HeroController>() is not { } hero) return null;
        var d = hero.Transform.Position - Transform.Position;
        return new Vector2(d.X, d.Z).Length();
    }

    /// <summary>Puts the hero, its pet and the camera at the spawn point of the scene that just loaded.</summary>
    static void Arrive(Scene scene, string spawn)
    {
        if (scene.Find(spawn) is not { } point)
        {
            Log.Warn($"Portal: no entity named '{spawn}' in {scene.Path}.");
            return;
        }
        var at = point.Transform.Position;
        foreach (var hero in scene.FindComponents<HeroController>())
        {
            hero.Transform.Position = at;
            if (hero.Entity.GetComponent<Rigidbody>() is { } body) body.Velocity = Vector3.Zero;
        }
        foreach (var pet in scene.FindComponents<Pet>())
        {
            pet.Transform.Position = at + new Vector3(-0.8f, 0, 0.6f);
            pet.Refollow();
        }
        foreach (var camera in scene.FindComponents<CameraController>()) camera.Transform.Position = at;
    }

    public void Render(RenderContext ctx)
    {
        if (ctx.Textures.Get(Ring) is not { } ring) return;
        var p = Transform.Position + new Vector3(0, 0.03f, 0);
        float pulse = 1f + 0.08f * MathF.Sin(_time * 4f);
        ctx.DrawTransparentSprite(ring, p, new Vector2(Radius * 2.4f * pulse), SpriteFacing.Ground, Color);
        ctx.DrawTransparentSprite(ring, p, new Vector2(Radius * 1.4f / pulse), SpriteFacing.Ground, Color with { A = Color.A * 0.6f },
            rotation: _time * 1.5f);
    }
}
