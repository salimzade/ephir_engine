using System.Numerics;

namespace Ephir.TinySwords;

/// <summary>The island lies in the XY plane, one tile per unit. Things lower on the screen stand in front.</summary>
/// <remarks>Not in Assets/Scripts: the editor compiles those a second time, and extension methods would then exist twice.</remarks>
public static class Flat
{
    /// <summary>Depth for something whose feet are at <paramref name="y"/>.</summary>
    public static float Depth(float y) => -y * 0.1f;

    public static Vector2 Xy(this Vector3 v) => new(v.X, v.Y);

    public static Vector3 At(Vector2 p, float bias = 0) => new(p, Depth(p.Y) + bias);
}
