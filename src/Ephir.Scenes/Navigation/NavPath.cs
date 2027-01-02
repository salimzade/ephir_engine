using System.Numerics;

namespace Ephir.Scenes.Navigation;

/// <summary>
/// A point of a path. When <see cref="Link"/> is set, the way from this point to the next one is that off-mesh link
/// (a jump, a ladder) rather than a walk.
/// </summary>
public readonly record struct NavPathPoint(Vector3 Position, NavLink? Link = null);

/// <summary>What a <see cref="NavAgent"/> walks on: a <see cref="NavMesh"/> or a <see cref="NavGrid"/>.</summary>
interface INavSurface
{
    /// <summary>Times the surface changed (paths found before may be stale).</summary>
    int BuildCount { get; }

    bool FindPath(Vector3 from, Vector3 to, List<NavPathPoint> path);

    /// <summary>A straight walk between the two points stays on walkable ground.</summary>
    bool Raycast(Vector3 from, Vector3 to);

    /// <summary>The floor under <paramref name="position"/> (the one nearest its height on many-storey levels).</summary>
    float HeightAt(Vector3 position);
}
