using System.Runtime.InteropServices;
using Silk.NET.Core.Native;
using Silk.NET.WebGPU;
using WgpuBuffer = Silk.NET.WebGPU.Buffer;

namespace Ephir.Graphics;

public enum BufferKind { Vertex, Index, Uniform, Storage }

/// <summary>A block of GPU memory holding vertices, indices or shader data.</summary>
public sealed unsafe class GpuBuffer : IDisposable
{
    readonly GraphicsDevice _device;
    internal WgpuBuffer* Handle { get; private set; }

    public BufferKind Kind { get; }
    public ulong Size { get; }

    public GpuBuffer(GraphicsDevice device, BufferKind kind, ulong size, string label = "buffer")
    {
        _device = device;
        Kind = kind;
        Size = Math.Max(4, (size + 3) & ~3ul); // WebGPU wants sizes in multiples of 4 bytes
        var usage = BufferUsage.CopyDst | kind switch
        {
            BufferKind.Vertex => BufferUsage.Vertex,
            BufferKind.Index => BufferUsage.Index,
            BufferKind.Uniform => BufferUsage.Uniform,
            _ => BufferUsage.Storage,
        };
        var labelPtr = SilkMarshal.StringToPtr(label);
        var desc = new BufferDescriptor { Label = (byte*)labelPtr, Size = Size, Usage = usage };
        Handle = device.Api.DeviceCreateBuffer(device.Device, &desc);
        SilkMarshal.Free(labelPtr);
    }

    /// <summary>Creates a buffer sized for <paramref name="data"/> and uploads it.</summary>
    public static GpuBuffer Create<T>(GraphicsDevice device, BufferKind kind, ReadOnlySpan<T> data, string label = "buffer")
        where T : unmanaged
    {
        var buffer = new GpuBuffer(device, kind, (ulong)(data.Length * sizeof(T)), label);
        buffer.Write(data);
        return buffer;
    }

    /// <summary>
    /// Uploads data at a byte offset. The copy happens on the GPU timeline before the next submitted frame,
    /// so writing the same range twice in one frame means only the last write is seen by that frame's draws.
    /// </summary>
    public void Write<T>(ReadOnlySpan<T> data, ulong offset = 0) where T : unmanaged
    {
        var bytes = MemoryMarshal.AsBytes(data);
        if (bytes.IsEmpty) return;
        if ((ulong)bytes.Length + offset > Size)
            throw new ArgumentOutOfRangeException(nameof(data), $"Write of {bytes.Length} bytes at {offset} overflows buffer of {Size} bytes.");

        int padded = (bytes.Length + 3) & ~3;
        if (padded == bytes.Length)
        {
            fixed (byte* p = bytes)
                _device.Api.QueueWriteBuffer(_device.Queue, Handle, offset, p, (nuint)bytes.Length);
            return;
        }

        // Pad odd sizes (e.g. three 16-bit indices) up to a multiple of 4.
        Span<byte> tmp = padded <= 1024 ? stackalloc byte[padded] : new byte[padded];
        bytes.CopyTo(tmp);
        fixed (byte* p = tmp)
            _device.Api.QueueWriteBuffer(_device.Queue, Handle, offset, p, (nuint)padded);
    }

    public void Dispose()
    {
        if (Handle is null) return;
        _device.Api.BufferRelease(Handle);
        Handle = null;
    }
}
