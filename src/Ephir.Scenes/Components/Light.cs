using System.Numerics;
using Ephir.Graphics;

namespace Ephir.Scenes.Components;

public enum LightType
{
    /// <summary>Parallel light from far away, such as the sun. Only the entity's rotation matters.</summary>
    Directional,
    /// <summary>Shines in every direction from the entity: a lamp, a fire.</summary>
    Point,
    /// <summary>A cone along the entity's <see cref="Transform.Forward"/>: a torch, a street light.</summary>
    Spot,
}

/// <summary>
/// Lights the meshes around it. Sprites aren't lit. A scene without any Light component has a fixed sun, so that new
/// meshes are visible; it goes away with the first light added, also when that one is switched off.
/// </summary>
[ComponentMenu("Rendering/Light")]
public sealed class Light : Component
{
    [Tooltip("Directional: the sun, from far away. Point: a lamp, in all directions. Spot: a cone along the entity's forward direction.")]
    public LightType Type = LightType.Point;

    public Color Color = Color.White;

    [Range(0, 10), Tooltip("Brightness. 1 shows a surface that faces the light in its own color.")]
    public float Intensity = 1f;

    [VisibleIf(nameof(Type), LightType.Point, LightType.Spot), Tooltip("How far the light reaches, in world units. It fades out towards that distance.")]
    public float Range = 8f;

    [VisibleIf(nameof(Type), LightType.Spot), Range(1, 179), Tooltip("Width of the cone, in degrees.")]
    public float SpotAngle = 50f;

    [VisibleIf(nameof(Type), LightType.Spot), Range(0, 1), Tooltip("How soft the edge of the cone is. 0 = sharp.")]
    public float Softness = 0.3f;

    [Tooltip("Things in the way of the light throw shadows. The brightest directional light can have them, and a limited number of others: 24 maps, of which a spot takes one and a point light six.")]
    public bool Shadows;

    [VisibleIf(nameof(Shadows), true), Range(0, 1), Tooltip("How much of this light the shadows take away. 1 = all of it.")]
    public float ShadowStrength = 1f;

    [VisibleIf(nameof(Shadows), true), VisibleIf(nameof(Type), LightType.Directional), Tooltip("How far from the camera there are shadows, in world units. Less is sharper.")]
    public float ShadowDistance = 80f;

    [Tooltip("With a Baked Light in the scene. Mixed: shines as always, and what walls send on of it is baked. Realtime: not in the baked light, for lamps that move or flicker. Baked: only in the baked light, which costs nothing in the game.")]
    public LightBaking Baking = LightBaking.Mixed;

    /// <summary>The direction of the built-in sun, and of a new one: from above and the front.</summary>
    internal static readonly Vector3 SunAngles = new(-55f, 36f, 0f);
    internal static readonly Color SunColor = new(0.95f, 0.9f, 0.8f);

    /// <summary>Adds an entity with a directional light like the sun of a scene without lights, and with shadows.</summary>
    public static Light CreateSun(Scene scene)
    {
        var entity = scene.CreateEntity("Sun");
        entity.Transform.LocalPosition = new Vector3(0, 5, 0); // only for its handle in the editor
        entity.Transform.LocalEulerAngles = SunAngles;
        var light = entity.AddComponent<Light>();
        light.Type = LightType.Directional;
        light.Color = SunColor;
        light.Shadows = true;
        return light;
    }
}
