using System.Runtime.CompilerServices;
using Silk.NET.WebGPU;
using WgpuBuffer = Silk.NET.WebGPU.Buffer;

namespace Ephir.Graphics;

/// <summary>
/// A GPU buffer holding one value of <typeparamref name="T"/> for shaders to read (<c>var&lt;uniform&gt;</c>).
/// Remember WGSL alignment rules: pad structs to multiples of 16 bytes.
/// </summary>
public sealed unsafe class UniformBuffer<T> : IDisposable where T : unmanaged
{
    readonly GraphicsDevice _device;
    internal WgpuBuffer* Handle { get; private set; }
    public ulong Size { get; }

    public UniformBuffer(GraphicsDevice device)
    {
        _device = device;
        Size = (ulong)((Unsafe.SizeOf<T>() + 15) & ~15);
        var desc = new BufferDescriptor
        {
            Size = Size,
            Usage = BufferUsage.Uniform | BufferUsage.CopyDst,
        };
        Handle = device.Api.DeviceCreateBuffer(device.Device, &desc);
    }

    /// <summary>Uploads a new value. Takes effect for draws submitted after this call.</summary>
    public void Write(in T value)
    {
        fixed (T* ptr = &value)
            _device.Api.QueueWriteBuffer(_device.Queue, Handle, 0, ptr, (nuint)Unsafe.SizeOf<T>());
    }

    public void Dispose()
    {
        if (Handle is null) return;
        _device.Api.BufferRelease(Handle);
        Handle = null;
    }
}
