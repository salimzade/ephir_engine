using System.Numerics;
using System.Runtime.InteropServices;

namespace Ephir.Scenes.Rendering;

/// <summary>What has to be drawn for a shadow map to be up to date.</summary>
enum ShadowWork
{
    /// <summary>Nothing: it already shows exactly this.</summary>
    Keep,
    /// <summary>Everything that the light sees.</summary>
    All,
    /// <summary>A copy of the map of still things, and what moves on top of it.</summary>
    Moving,
    /// <summary>The map of still things, for the frames to come; then as <see cref="Moving"/>.</summary>
    StillAndMoving,
}

/// <summary>What a light sees, in short: two views with the same numbers give the same map.</summary>
struct ShadowContent
{
    /// <summary>Sums of the signatures: the order that things are drawn in makes no difference.</summary>
    public ulong Still, Moving;
    public int StillCount, MovingCount;
    /// <summary>Triangles of what stands still.</summary>
    public long StillTriangles;
    /// <summary>Something here looks different in every frame, without a signature that tells.</summary>
    public bool Restless;
}

/// <summary>
/// Remembers what each shadow map shows, to leave it alone for as long as that stays the same. Nobody has to say what moves:
/// a thing that was the same for a while counts as still, until it isn't.
/// </summary>
sealed class ShadowCache
{
    /// <summary>After so many frames without a change a thing is still.</summary>
    public const int StillAfter = 20;

    struct Map
    {
        public ulong? Shown, Still, LastStill;
    }

    readonly Map[] _maps = new Map[ShadowPlan.MaxViews];
    Dictionary<ulong, int> _ages = [], _before = [];

    /// <summary>Call before the <see cref="IsStill"/> of a frame.</summary>
    public void Begin()
    {
        (_ages, _before) = (_before, _ages);
        _ages.Clear();
    }

    /// <summary>Whether a thing with this signature has been there for a while. Ask once per thing and frame.</summary>
    /// <param name="signature">0 for what is never still.</param>
    public bool IsStill(ulong signature)
    {
        if (signature == 0) return false;
        int age = _before.TryGetValue(signature, out int before) ? Math.Min(before + 1, StillAfter) : 0;
        _ages[signature] = age;
        return age >= StillAfter;
    }

    /// <summary>What to do for a map; afterwards it counts as done.</summary>
    /// <param name="worthCopying">From how many still triangles on a copy of the map is cheaper than drawing them again.</param>
    public ShadowWork Update(int view, in Matrix4x4 viewProjection, in ShadowContent content, long worthCopying)
    {
        ref var map = ref _maps[view];
        ulong camera = Mix(0, viewProjection);
        ulong still = Mix(camera, content.Still + (ulong)content.StillCount), all = Mix(camera, content.Still + content.Moving + (ulong)(content.StillCount + content.MovingCount));
        if (!content.Restless && map.Shown == all) return ShadowWork.Keep;
        bool lasts = map.LastStill == still; // or else the map of still things would be drawn for a single frame
        map.LastStill = still;
        map.Shown = content.Restless ? null : all;
        if (content.StillTriangles < worthCopying) return ShadowWork.All;
        if (map.Still == still) return ShadowWork.Moving;
        if (!lasts || content.MovingCount == 0) return ShadowWork.All;
        map.Still = still;
        return ShadowWork.StillAndMoving;
    }

    /// <summary>The textures of these maps are new.</summary>
    public void Forget(int first, int count) => Array.Clear(_maps, first, count);

    public static ulong Mix(ulong hash, ulong value)
    {
        hash = (hash ^ value) * 0x9E3779B97F4A7C15;
        hash = (hash ^ hash >> 32) * 0xD6E8FEB86659FD93;
        return hash ^ hash >> 29;
    }

    public static ulong Mix(ulong hash, in Matrix4x4 m)
    {
        foreach (ulong v in MemoryMarshal.Cast<Matrix4x4, ulong>(MemoryMarshal.CreateReadOnlySpan(in m, 1))) hash = Mix(hash, v);
        return hash;
    }
}
