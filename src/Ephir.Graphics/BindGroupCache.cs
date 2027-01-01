namespace Ephir.Graphics;

/// <summary>
/// The same resources bound for several pipelines: a bind group works only with the pipeline it was made for, so this
/// keeps one for each. Groups of pipelines that are gone (a shader was reloaded) are freed when a new one is made.
/// </summary>
public sealed class BindGroupCache : IDisposable
{
    readonly Dictionary<RenderPipeline, BindGroup> _groups = [];

    public BindGroup For(RenderPipeline pipeline, Func<RenderPipeline, BindGroup> create)
    {
        if (_groups.TryGetValue(pipeline, out var group)) return group;
        foreach (var gone in _groups.Keys.Where(p => p.IsDisposed).ToList())
        {
            _groups[gone].Dispose();
            _groups.Remove(gone);
        }
        return _groups[pipeline] = create(pipeline);
    }

    /// <summary>Frees every group; the next use makes them again.</summary>
    public void Clear()
    {
        foreach (var g in _groups.Values) g.Dispose();
        _groups.Clear();
    }

    public void Dispose() => Clear();
}
