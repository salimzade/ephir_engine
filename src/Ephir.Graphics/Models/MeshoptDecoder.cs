using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Ephir.Graphics;

/// <summary>
/// Unpacks the buffer views of <c>EXT_meshopt_compression</c> and <c>KHR_meshopt_compression</c>, which gltfpack and other
/// tools write with the meshoptimizer library: vertex data, triangle lists, index sequences, and the filters on top.
/// </summary>
static class MeshoptDecoder
{
    /// <summary>A whole compressed buffer view: <paramref name="count"/> elements of <paramref name="stride"/> bytes.</summary>
    public static byte[] Decode(ReadOnlySpan<byte> data, int count, int stride, string mode, string filter)
    {
        if (count < 0 || stride <= 0 || (long)count * stride > int.MaxValue) throw Broken();
        var output = new byte[count * stride];
        try
        {
            switch (mode)
            {
                case "ATTRIBUTES":
                    if (stride % 4 != 0 || stride > 256) throw Broken();
                    Vertices(data, output, count, stride);
                    break;
                case "TRIANGLES" or "INDICES":
                    if (stride is not (2 or 4)) throw Broken();
                    var indices = new uint[count];
                    if (mode == "TRIANGLES") Triangles(data, indices);
                    else Sequence(data, indices);
                    for (int i = 0; i < count; i++)
                        if (stride == 2) BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(i * 2), (ushort)indices[i]);
                        else BinaryPrimitives.WriteUInt32LittleEndian(output.AsSpan(i * 4), indices[i]);
                    break;
                default: throw new InvalidDataException($"Unknown mesh compression mode {mode}.");
            }
        }
        catch (Exception e) when (e is IndexOutOfRangeException or ArgumentOutOfRangeException) { throw Broken(); }
        switch (filter)
        {
            case "NONE": break;
            case "OCTAHEDRAL" when stride == 4: OctahedralFilter(MemoryMarshal.Cast<byte, sbyte>(output.AsSpan())); break;
            case "OCTAHEDRAL" when stride == 8: OctahedralFilter(MemoryMarshal.Cast<byte, short>(output.AsSpan())); break;
            case "QUATERNION" when stride == 8: QuaternionFilter(MemoryMarshal.Cast<byte, short>(output.AsSpan())); break;
            case "EXPONENTIAL" when stride % 4 == 0: ExponentialFilter(output); break;
            case "COLOR" when stride == 4: ColorFilter(output.AsSpan()); break;
            case "COLOR" when stride == 8: ColorFilter(MemoryMarshal.Cast<byte, ushort>(output.AsSpan())); break;
            default: throw new InvalidDataException($"Unknown mesh compression filter {filter} for {stride} bytes.");
        }
        return output;
    }

    static InvalidDataException Broken() => new("The model's compressed mesh data is broken.");

    // ---------------------------------------------------------------- vertices

    /// <summary>
    /// Vertices come in blocks. In a block the first bytes of all vertices are together, then the second ones, and so on;
    /// each is the difference from the vertex before, packed in groups of 16 with as few bits as the group needs.
    /// </summary>
    static void Vertices(ReadOnlySpan<byte> data, byte[] output, int count, int stride)
    {
        if (data.Length == 0 || (data[0] & 0xF0) != 0xA0 || (data[0] & 0x0F) > 1) throw Broken();
        int version = data[0] & 0x0F;
        int tail = stride + (version == 0 ? 0 : stride / 4), paddedTail = Math.Max(tail, version == 0 ? 32 : 24);
        if (data.Length < 1 + paddedTail) throw Broken();
        var last = data.Slice(data.Length - tail, stride).ToArray();
        var channels = data[(data.Length - tail + stride)..]; // empty for version 0
        var body = data[1..^paddedTail];

        int blockSize = Math.Min(8192 / stride & ~15, 256);
        Span<byte> bytes = stackalloc byte[256 * 4];
        int at = 0;
        for (int first = 0; first < count; first += blockSize)
        {
            int n = Math.Min(blockSize, count - first), aligned = (n + 15) & ~15;
            var control = version == 0 ? default : body.Slice(at, stride / 4);
            at += control.Length;
            for (int k = 0; k < stride; k += 4)
            {
                for (int j = 0; j < 4; j++)
                {
                    var to = bytes.Slice(j * aligned, aligned);
                    int how = version == 0 ? 0 : control[k / 4] >> (j * 2) & 3;
                    if (how == 3)
                    {
                        body.Slice(at, n).CopyTo(to);
                        at += n;
                    }
                    else if (how == 2) to.Clear();
                    else at = Groups(body, at, to, version == 0 ? [0, 2, 4, 8] : how == 0 ? [0, 1, 2, 4] : [1, 2, 4, 8]);
                }
                int channel = version == 0 ? 0 : channels[k / 4];
                Undo(bytes, aligned, output.AsSpan(first * stride + k), n, stride, last.AsSpan(k, 4), channel);
            }
        }
        if (at != body.Length) throw Broken();
    }

    /// <summary>Turns differences back into values, four bytes of each vertex.</summary>
    static void Undo(ReadOnlySpan<byte> bytes, int plane, Span<byte> to, int count, int stride, Span<byte> last, int channel)
    {
        switch (channel & 3)
        {
            case 0:
                for (int j = 0; j < 4; j++)
                {
                    byte p = last[j];
                    for (int i = 0; i < count; i++)
                    {
                        int v = bytes[j * plane + i];
                        to[i * stride + j] = p = (byte)((-(v & 1) ^ v >> 1) + p);
                    }
                    last[j] = p;
                }
                break;
            case 1:
                for (int j = 0; j < 4; j += 2)
                {
                    ushort p = BinaryPrimitives.ReadUInt16LittleEndian(last[j..]);
                    for (int i = 0; i < count; i++)
                    {
                        int v = bytes[j * plane + i] | bytes[(j + 1) * plane + i] << 8;
                        BinaryPrimitives.WriteUInt16LittleEndian(to[(i * stride + j)..], p = (ushort)((-(v & 1) ^ v >> 1) + p));
                    }
                    BinaryPrimitives.WriteUInt16LittleEndian(last[j..], p);
                }
                break;
            case 2:
            {
                int turn = 32 - (channel >> 4) & 31;
                uint p = BinaryPrimitives.ReadUInt32LittleEndian(last);
                for (int i = 0; i < count; i++)
                {
                    uint v = (uint)(bytes[i] | bytes[plane + i] << 8 | bytes[2 * plane + i] << 16 | bytes[3 * plane + i] << 24);
                    BinaryPrimitives.WriteUInt32LittleEndian(to[(i * stride)..], p ^= BitOperations.RotateLeft(v, turn));
                }
                BinaryPrimitives.WriteUInt32LittleEndian(last, p);
                break;
            }
            default: throw Broken();
        }
    }

    /// <summary>Groups of 16 bytes; two bits for each at the start say how many bits its values have.</summary>
    static int Groups(ReadOnlySpan<byte> data, int at, Span<byte> to, ReadOnlySpan<int> sizes)
    {
        int groups = to.Length / 16;
        var header = data.Slice(at, (groups + 3) / 4);
        at += header.Length;
        for (int g = 0; g < groups; g++)
        {
            int bits = sizes[header[g / 4] >> (g % 4 * 2) & 3];
            var group = to.Slice(g * 16, 16);
            if (bits == 0) group.Clear();
            else if (bits == 8)
            {
                data.Slice(at, 16).CopyTo(group);
                at += 16;
            }
            else
            {
                // A value of all ones means that the real one didn't fit and is after the group.
                int perByte = 8 / bits, full = (1 << bits) - 1, extra = at + 2 * bits;
                for (int i = 0; i < 16; i++)
                {
                    int place = i % perByte * bits;
                    int v = data[at + i / perByte] >> (bits == 1 ? place : 8 - bits - place) & full;
                    group[i] = v == full ? data[extra++] : (byte)v;
                }
                at = extra;
            }
        }
        return at;
    }

    // ---------------------------------------------------------------- indices

    static uint Number(ReadOnlySpan<byte> data, ref int at)
    {
        uint result = 0;
        for (int shift = 0; shift < 35; shift += 7)
        {
            byte b = data[at++];
            result |= (uint)(b & 127) << shift;
            if (b < 128) break;
        }
        return result;
    }

    static uint Delta(uint v) => v >> 1 ^ (uint)-(int)(v & 1);

    /// <summary>One byte per triangle says which recent edge it continues and where its third corner is.</summary>
    static void Triangles(ReadOnlySpan<byte> data, uint[] to)
    {
        if (to.Length % 3 != 0 || data.Length < 1 + to.Length / 3 + 16 || (data[0] & 0xF0) != 0xE0 || (data[0] & 0x0F) > 1) throw Broken();
        int nearCodes = (data[0] & 0x0F) >= 1 ? 13 : 15;
        Span<(uint A, uint B)> edges = stackalloc (uint, uint)[16];
        Span<uint> corners = stackalloc uint[16];
        edges.Fill((uint.MaxValue, uint.MaxValue));
        corners.Fill(uint.MaxValue);
        int edgeAt = 0, cornerAt = 0;
        uint next = 0, last = 0;
        int end = data.Length - 16, at = 1 + to.Length / 3;
        var common = data[end..];
        for (int t = 0; t < to.Length; t += 3)
        {
            if (at > end) throw Broken();
            int code = data[1 + t / 3];
            uint a, b, c;
            if (code < 0xF0)
            {
                (a, b) = edges[edgeAt - 1 - (code >> 4) & 15];
                int third = code & 15;
                bool keep = true;
                if (third == 0) c = next++;
                else if (third < nearCodes) (c, keep) = (corners[cornerAt - 1 - third & 15], false);
                else c = last = third == 15 ? last + Delta(Number(data, ref at)) : last + (uint)(third - (third ^ 3));
                if (keep) Corner(corners, ref cornerAt, c);
            }
            else
            {
                int others = code < 0xFE ? common[code & 15] : data[at++];
                int second = others >> 4, third = others & 15;
                if (code >= 0xFE && others == 0) next = 0;
                a = code == 0xFF ? 0 : next++;
                // 15 is a place in the list of corners for the common codes, and an index of its own for the others.
                bool own = code >= 0xFE;
                b = second == 0 ? next++ : corners[cornerAt - second & 15];
                c = third == 0 ? next++ : corners[cornerAt - third & 15];
                if (code == 0xFF) a = last += Delta(Number(data, ref at));
                if (own && second == 15) b = last += Delta(Number(data, ref at));
                if (own && third == 15) c = last += Delta(Number(data, ref at));
                Corner(corners, ref cornerAt, a);
                if (second == 0 || own && second == 15) Corner(corners, ref cornerAt, b);
                if (third == 0 || own && third == 15) Corner(corners, ref cornerAt, c);
                Edge(edges, ref edgeAt, b, a);
            }
            Edge(edges, ref edgeAt, c, b);
            Edge(edges, ref edgeAt, a, c);
            (to[t], to[t + 1], to[t + 2]) = (a, b, c);
        }
        if (at != end) throw Broken();

        static void Corner(Span<uint> corners, ref int at, uint v)
        {
            corners[at] = v;
            at = at + 1 & 15;
        }

        static void Edge(Span<(uint, uint)> edges, ref int at, uint a, uint b)
        {
            edges[at] = (a, b);
            at = at + 1 & 15;
        }
    }

    /// <summary>Each index is a difference from one of the two before it.</summary>
    static void Sequence(ReadOnlySpan<byte> data, uint[] to)
    {
        if (data.Length < 1 + to.Length + 4 || (data[0] & 0xF0) != 0xD0 || (data[0] & 0x0F) > 1) throw Broken();
        Span<uint> last = [0, 0];
        int at = 1, end = data.Length - 4;
        for (int i = 0; i < to.Length; i++)
        {
            if (at >= end) throw Broken();
            uint v = Number(data, ref at);
            to[i] = last[(int)(v & 1)] += Delta(v >> 1);
        }
        if (at != end) throw Broken();
    }

    // ---------------------------------------------------------------- filters

    static int Round(float v) => (int)(v + (v >= 0 ? 0.5f : -0.5f));

    /// <summary>Unit vectors folded onto a square; the third number is what 1 is.</summary>
    static void OctahedralFilter<T>(Span<T> v) where T : struct, IBinaryInteger<T>, IMinMaxValue<T>
    {
        float max = float.CreateChecked(T.MaxValue);
        for (int i = 0; i + 3 < v.Length; i += 4)
        {
            float x = float.CreateChecked(v[i]), y = float.CreateChecked(v[i + 1]);
            float z = float.CreateChecked(v[i + 2]) - MathF.Abs(x) - MathF.Abs(y);
            float fold = MathF.Min(z, 0);
            x += x >= 0 ? fold : -fold;
            y += y >= 0 ? fold : -fold;
            float scale = max / MathF.Sqrt(x * x + y * y + z * z);
            v[i] = T.CreateSaturating(Round(x * scale));
            v[i + 1] = T.CreateSaturating(Round(y * scale));
            v[i + 2] = T.CreateSaturating(Round(z * scale));
        }
    }

    /// <summary>Quaternions without their biggest part; the last number says which one that is, and the scale.</summary>
    static void QuaternionFilter(Span<short> v)
    {
        for (int i = 0; i + 3 < v.Length; i += 4)
        {
            float scale = 1 / MathF.Sqrt(2) / (v[i + 3] | 3);
            float x = v[i] * scale, y = v[i + 1] * scale, z = v[i + 2] * scale;
            float w = MathF.Sqrt(MathF.Max(0, 1 - x * x - y * y - z * z));
            int biggest = v[i + 3] & 3;
            v[i + (biggest + 1 & 3)] = (short)Round(x * 32767);
            v[i + (biggest + 2 & 3)] = (short)Round(y * 32767);
            v[i + (biggest + 3 & 3)] = (short)Round(z * 32767);
            v[i + biggest] = (short)Round(w * 32767);
        }
    }

    /// <summary>Floats as a 24-bit number times a power of two.</summary>
    static void ExponentialFilter(Span<byte> bytes)
    {
        for (int i = 0; i + 3 < bytes.Length; i += 4)
        {
            int v = BinaryPrimitives.ReadInt32LittleEndian(bytes[i..]);
            BinaryPrimitives.WriteSingleLittleEndian(bytes[i..], MathF.ScaleB(v << 8 >> 8, v >> 24));
        }
    }

    /// <summary>Colors as brightness and two differences; the highest bit of alpha tells how many bits they have.</summary>
    static void ColorFilter<T>(Span<T> v) where T : struct, IBinaryInteger<T>, IMinMaxValue<T>
    {
        int max = int.CreateChecked(T.MaxValue), size = max == 255 ? 8 : 16;
        for (int i = 0; i + 3 < v.Length; i += 4)
        {
            int alpha = int.CreateChecked(v[i + 3]), full = alpha;
            for (int s = 1; s < size; s *= 2) full |= full >> s;
            int y = int.CreateChecked(v[i]), co = Signed(v[i + 1]), cg = Signed(v[i + 2]);
            float scale = full == 0 ? 0 : (float)max / full;
            v[i] = To(y + co - cg);
            v[i + 1] = To(y + cg);
            v[i + 2] = To(y - co - cg);
            v[i + 3] = To(alpha << 1 & full | alpha & 1);

            T To(int c) => T.CreateSaturating((int)(c * scale + 0.5f));
            int Signed(T c) => int.CreateChecked(c) << 32 - size >> 32 - size;
        }
    }
}
