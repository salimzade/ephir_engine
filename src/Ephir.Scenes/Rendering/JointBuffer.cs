using System.Numerics;
using System.Runtime.InteropServices;
using Ephir.Graphics;

namespace Ephir.Scenes.Rendering;

/// <summary>
/// The joint matrices of every skinned mesh in a frame, one after the other, as <c>ephir_joints</c> in the mesh shaders.
/// They are uploaded once, before shadows and meshes are drawn with them.
/// </summary>
sealed class JointBuffer(GraphicsDevice device) : IDisposable
{
    readonly List<Matrix4x4> _matrices = [];
    GpuBuffer _buffer = Make(device, 64);

    public GpuBuffer Buffer => _buffer;

    /// <summary>Goes up when the buffer is replaced: bind groups with it must be made again.</summary>
    public int Version { get; private set; }

    public void Begin() => _matrices.Clear();

    /// <returns>Where the matrices start, counted from 1: 0 means "no joints" to the shader.</returns>
    public int Add(ReadOnlySpan<Matrix4x4> joints)
    {
        int first = _matrices.Count + 1;
        _matrices.AddRange(joints);
        return first;
    }

    public void Upload()
    {
        if (_matrices.Count == 0) return;
        if (_buffer.Size < (ulong)(_matrices.Count * 64L))
        {
            _buffer.Dispose();
            _buffer = Make(device, _matrices.Count * 2);
            Version++;
        }
        _buffer.Write<Matrix4x4>(CollectionsMarshal.AsSpan(_matrices));
    }

    static GpuBuffer Make(GraphicsDevice device, int matrices) => new(device, BufferKind.Storage, (ulong)matrices * 64, "joints");

    public void Dispose() => _buffer.Dispose();
}
