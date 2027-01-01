using System.Numerics;
using Ephir.Graphics;

namespace Ephir.Scenes.Components;

/// <summary>
/// What metal and smooth surfaces reflect inside a room: a picture of everything around the entity, taken when the scene
/// starts. It counts for surfaces inside the box; outside of all boxes the sky is reflected, if the
/// <see cref="SceneEnvironment"/> has <see cref="SceneEnvironment.Reflections"/>. Only materials lit as
/// <see cref="MaterialShading.Pbr"/> reflect it.
/// </summary>
[ComponentMenu("Rendering/Reflection Probe")]
public sealed class ReflectionProbe : Component
{
    /// <summary>More than this in a scene: the last ones are left out.</summary>
    public const int Max = 8;

    [Tooltip("The room, in world units along the world's axes, with the entity in its middle. Where boxes overlap, the smaller one counts.")]
    public Vector3 Size = new(10, 4, 10);

    [Tooltip("Where the picture is taken, from the middle of the box. Keep it away from walls and furniture.")]
    public Vector3 Offset;

    [Tooltip("Fits the reflection to the walls of the box, so that it lies still on a floor as you walk. Turn it off outdoors, where everything is far away.")]
    public bool BoxProjection = true;

    [Range(0, 10), Tooltip("Width of the edge inside the box where the reflection fades into the one outside.")]
    public float Blend = 0.5f;

    [Range(0, 4)]
    public float Intensity = 1f;

    internal int Requests { get; private set; }

    /// <summary>Takes the picture again: call it after something big has changed, such as a light that went out.</summary>
    public void Refresh() => Requests++;

    internal Bounds Box
    {
        get
        {
            var half = Vector3.Abs(Size) * 0.5f;
            return new Bounds(Transform.Position - half, Transform.Position + half);
        }
    }
}
