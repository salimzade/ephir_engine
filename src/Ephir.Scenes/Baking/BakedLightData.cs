using System.IO.Compression;
using System.Numerics;
using System.Runtime.InteropServices;

namespace Ephir.Scenes.Baking;

/// <summary>The light on one part of a mesh.</summary>
/// <param name="Values">
/// For each vertex. Without <paramref name="Sources"/>: the light on it (<see cref="BakedLightData.Pack"/>). Else its
/// place in the lightmap (<see cref="BakedLightData.Place"/>).
/// </param>
/// <param name="Sources">The part was cut into flat pieces, which have vertices of their own: which one of the mesh each is a copy of. Null: the mesh as it is.</param>
/// <param name="Indices">The triangles between them.</param>
sealed record BakedPart(uint[] Values, int[]? Sources, uint[]? Indices);

/// <summary>A renderer that light was baked into, as it stood then.</summary>
/// <param name="Parts">For each part of its mesh; null for one that takes its light from the probes.</param>
sealed record BakedObject(Guid Entity, Matrix4x4 World, BakedPart?[] Parts);

/// <summary>The light around points of a grid, for what moves.</summary>
sealed class BakedProbes
{
    public required Vector3 Origin { get; init; }
    public required float Spacing { get; init; }
    public required int CountX { get; init; }
    public required int CountY { get; init; }
    public required int CountZ { get; init; }
    /// <summary>Three for each probe, one per color: x, y, z: how much more light comes from that side, w: from everywhere.</summary>
    public required Vector4[] Values { get; init; }

    /// <summary>The light around a place, smoothly between the probes; outside of the grid as at its edge.</summary>
    public (Vector4 R, Vector4 G, Vector4 B) At(Vector3 point)
    {
        var p = Vector3.Clamp((point - Origin) / Spacing, Vector3.Zero, new Vector3(CountX - 1, CountY - 1, CountZ - 1));
        int x = Math.Min((int)p.X, Math.Max(CountX - 2, 0)), y = Math.Min((int)p.Y, Math.Max(CountY - 2, 0)), z = Math.Min((int)p.Z, Math.Max(CountZ - 2, 0));
        var f = p - new Vector3(x, y, z);
        Vector4 r = default, g = default, b = default;
        for (int k = 0; k < 8; k++)
        {
            int dx = k & 1, dy = k >> 1 & 1, dz = k >> 2;
            float w = (dx == 0 ? 1 - f.X : f.X) * (dy == 0 ? 1 - f.Y : f.Y) * (dz == 0 ? 1 - f.Z : f.Z);
            if (w <= 0) continue;
            int i = (((z + dz) * CountY + y + dy) * CountX + x + dx) * 3;
            (r, g, b) = (r + Values[i] * w, g + Values[i + 1] * w, b + Values[i + 2] * w);
        }
        return (r, g, b);
    }
}

/// <summary>What <see cref="LightBaker"/> worked out for a scene: a .light file.</summary>
sealed class BakedLightData
{
    public const string Extension = ".light";

    /// <summary>More pages don't fit into <see cref="Place"/>.</summary>
    public const int MaxPages = 16;

    public int PageSize { get; init; } = 1;
    /// <summary>The lightmaps: <see cref="PageSize"/>² pixels each, made with <see cref="Pack"/>.</summary>
    public uint[][] Pages { get; init; } = [];
    public BakedObject[] Objects { get; init; } = [];
    public BakedProbes? Probes { get; init; }

    /// <summary>Light in 32 bits: 9 for each color and 5 for how bright they are together (rgb9e5, as GPUs read it).</summary>
    public static uint Pack(Vector3 light)
    {
        const float most = 65408;
        float r = light.X > 0 ? MathF.Min(light.X, most) : 0, g = light.Y > 0 ? MathF.Min(light.Y, most) : 0, b = light.Z > 0 ? MathF.Min(light.Z, most) : 0;
        float brightest = MathF.Max(r, MathF.Max(g, b));
        if (brightest < 1e-7f) return 0;
        int e = Math.Max(-16, (int)MathF.Floor(MathF.Log2(brightest))) + 16;
        float unit = MathF.Pow(2, e - 24);
        if ((int)(brightest / unit + 0.5f) == 512) (e, unit) = (e + 1, unit * 2);
        return (uint)(r / unit + 0.5f) | (uint)(g / unit + 0.5f) << 9 | (uint)(b / unit + 0.5f) << 18 | (uint)e << 27;
    }

    public static Vector3 Unpack(uint v) => new Vector3(v & 511, v >> 9 & 511, v >> 18 & 511) * MathF.Pow(2, (int)(v >> 27) - 24);

    /// <summary>A place on a page (0 to 1) in 32 bits.</summary>
    public static uint Place(Vector2 uv, int page) =>
        (uint)(Math.Clamp(uv.X, 0, 1) * 16383 + 0.5f) | (uint)(Math.Clamp(uv.Y, 0, 1) * 16383 + 0.5f) << 14 | (uint)page << 28;

    const int Magic = 0x4C485045; // "EPHL"
    const int Version = 1;

    public byte[] ToBytes()
    {
        using var stream = new MemoryStream();
        using (var w = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            w.Write(Magic);
            w.Write(Version);
        }
        using (var packed = new BrotliStream(stream, CompressionLevel.Fastest, leaveOpen: true))
        using (var w = new BinaryWriter(packed))
        {
            w.Write(PageSize);
            w.Write(Pages.Length);
            foreach (var page in Pages) w.Write(MemoryMarshal.AsBytes<uint>(page));
            w.Write(Objects.Length);
            foreach (var o in Objects)
            {
                w.Write(o.Entity.ToByteArray());
                w.Write(MemoryMarshal.AsBytes<Matrix4x4>(new[] { o.World }));
                w.Write(o.Parts.Length);
                foreach (var part in o.Parts)
                {
                    w.Write((byte)(part is null ? 0 : part.Sources is null ? 1 : 2));
                    if (part is null) continue;
                    Array<uint>(part.Values);
                    if (part.Sources is null) continue;
                    Array<int>(part.Sources);
                    Array<uint>(part.Indices!);
                }
            }
            w.Write(Probes is not null);
            if (Probes is { } p)
            {
                w.Write(p.Origin.X);
                w.Write(p.Origin.Y);
                w.Write(p.Origin.Z);
                w.Write(p.Spacing);
                w.Write(p.CountX);
                w.Write(p.CountY);
                w.Write(p.CountZ);
                Array<Vector4>(p.Values);
            }
            void Array<T>(T[] values) where T : unmanaged
            {
                w.Write(values.Length);
                w.Write(MemoryMarshal.AsBytes<T>(values));
            }
        }
        return stream.ToArray();
    }

    /// <exception cref="InvalidDataException">It is no such file, or was written by another version of the engine.</exception>
    public static BakedLightData Read(byte[] bytes)
    {
        try
        {
            if (bytes.Length < 8 || BitConverter.ToInt32(bytes, 0) != Magic) throw new InvalidDataException("it isn't a file with baked light");
            if (BitConverter.ToInt32(bytes, 4) != Version) throw new InvalidDataException("it was baked by another version of the engine; bake again");
            using var r = new BinaryReader(new BrotliStream(new MemoryStream(bytes, 8, bytes.Length - 8), CompressionMode.Decompress));
            int pageSize = r.ReadInt32(), pageCount = r.ReadInt32();
            if (pageSize is < 1 or > 8192 || pageCount is < 0 or > MaxPages) throw new InvalidDataException("it is damaged");
            var pages = new uint[pageCount][];
            for (int i = 0; i < pageCount; i++) pages[i] = Some<uint>(pageSize * pageSize);
            var objects = new BakedObject[Count()];
            for (int i = 0; i < objects.Length; i++)
            {
                var id = new Guid(r.ReadBytes(16));
                var world = Some<Matrix4x4>(1)[0];
                var parts = new BakedPart?[Count()];
                for (int k = 0; k < parts.Length; k++)
                {
                    byte kind = r.ReadByte();
                    if (kind == 0) continue;
                    var values = Some<uint>(Count());
                    parts[k] = kind == 1 ? new BakedPart(values, null, null) : new BakedPart(values, Some<int>(Count()), Some<uint>(Count()));
                }
                objects[i] = new BakedObject(id, world, parts);
            }
            BakedProbes? probes = null;
            if (r.ReadBoolean())
            {
                probes = new BakedProbes
                {
                    Origin = new Vector3(r.ReadSingle(), r.ReadSingle(), r.ReadSingle()),
                    Spacing = r.ReadSingle(),
                    CountX = r.ReadInt32(),
                    CountY = r.ReadInt32(),
                    CountZ = r.ReadInt32(),
                    Values = Some<Vector4>(Count()),
                };
                if (probes.Values.Length != (long)probes.CountX * probes.CountY * probes.CountZ * 3 || probes.Values.Length == 0) throw new InvalidDataException("it is damaged");
            }
            return new BakedLightData { PageSize = pageSize, Pages = pages, Objects = objects, Probes = probes };

            int Count() => r.ReadInt32() is var n and >= 0 and < 1 << 28 ? n : throw new InvalidDataException("it is damaged");
            T[] Some<T>(int count) where T : unmanaged
            {
                var values = new T[count];
                r.BaseStream.ReadExactly(MemoryMarshal.AsBytes(values.AsSpan()));
                return values;
            }
        }
        catch (Exception e) when (e is EndOfStreamException or InvalidOperationException or OutOfMemoryException) { throw new InvalidDataException("it is damaged", e); }
    }
}
