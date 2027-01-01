using Ephir.Scenes.Baking;

namespace Ephir.Scenes.Components;

/// <summary>How a <see cref="Light"/> takes part in <see cref="BakedLight"/>.</summary>
public enum LightBaking
{
    /// <summary>The light itself shines as always; what walls and floors send on of it is baked.</summary>
    Mixed,
    /// <summary>Not in the baked light: for lamps that move, flicker or are switched.</summary>
    Realtime,
    /// <summary>All of it is baked, with its shadows: it costs nothing in the game, but things that move throw no shadow in it.</summary>
    Baked,
}

/// <summary>
/// Soft light that was worked out beforehand: how light goes from wall to wall, comes in through windows and doesn't get
/// into corners. Renderers marked as <see cref="MeshRenderer.Static"/> get it in every spot (lightmaps), everything else
/// from a grid of light probes. It takes the place of the even soft light of the <see cref="SceneEnvironment"/>. Bake it
/// with the button in the inspector, and again after changes; until then things that were moved are lit by the probes.
/// Only materials lit as <see cref="MaterialShading.Pbr"/> show it.
/// </summary>
[ComponentMenu("Rendering/Baked Light")]
public sealed class BakedLight : Component
{
    [Range(0.5f, 64), Tooltip("Pixels of light for each unit of length. More shows smaller shadows, and takes longer to bake.")]
    public float Detail = 6f;

    [Range(16, 1024), Tooltip("Rays for each pixel. More is less blotchy, and takes longer to bake.")]
    public int Samples = 256;

    [Range(1, 8), Tooltip("How often light is sent on from wall to wall.")]
    public int Bounces = 4;

    [Range(0.25f, 10), Tooltip("Distance between light probes, in world units. They light what moves.")]
    public float ProbeSpacing = 1.5f;

    [Range(0, 4), Tooltip("Brightness of the baked light.")]
    public float Intensity = 1f;

    [Asset(BakedLightData.Extension), Tooltip("The file with the baked light. Baking makes it, next to the scene.")]
    public string Data = "";
}
