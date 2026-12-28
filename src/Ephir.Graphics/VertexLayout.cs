namespace Ephir.Graphics;

/// <summary>One attribute of a vertex: which <c>@location</c> it feeds, its format, and its byte offset.</summary>
public readonly record struct VertexElement(uint Location, VertexFormat Format, uint Offset);

/// <summary>Describes how a vertex buffer's bytes map to shader inputs.</summary>
public sealed record VertexLayout(uint Stride, VertexElement[] Elements, VertexStepMode StepMode = VertexStepMode.Vertex)
{
    /// <summary>The same layout, advanced once per instance instead of once per vertex.</summary>
    public VertexLayout PerInstance() => this with { StepMode = VertexStepMode.Instance };
}

/// <summary>Implement on vertex structs so pipelines can read their layout: <c>VertexLayout.Of&lt;MyVertex&gt;()</c>.</summary>
public interface IVertex
{
    static abstract VertexLayout Layout { get; }
}
