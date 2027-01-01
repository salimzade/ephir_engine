namespace Ephir.Graphics;

/// <summary>Counts what is drawn: <see cref="DrawCalls"/> and <see cref="Triangles"/> are those of the last whole frame.</summary>
public sealed class RenderStats
{
    int _calls, _instances;
    long _triangles;

    /// <summary>Draw commands sent to the GPU in the last frame, all passes together.</summary>
    public int DrawCalls { get; private set; }
    /// <summary>Copies drawn: one call draws many with instancing.</summary>
    public int Instances { get; private set; }
    public long Triangles { get; private set; }

    internal void Count(uint triangles, uint instances)
    {
        _calls++;
        _instances += (int)instances;
        _triangles += (long)triangles * instances;
    }

    internal void NextFrame()
    {
        (DrawCalls, Instances, Triangles) = (_calls, _instances, _triangles);
        (_calls, _instances, _triangles) = (0, 0, 0);
    }
}
