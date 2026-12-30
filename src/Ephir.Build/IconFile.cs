using System.Buffers.Binary;
using StbImageSharp;

namespace Ephir.Build;

/// <summary>Turns the game's icon picture into the formats Windows (.ico) and macOS (.icns) use.</summary>
static class IconFile
{
    static readonly int[] IcoSizes = [16, 24, 32, 48, 64, 128, 256];
    static readonly (string Type, int Size)[] IcnsSizes = [("icp4", 16), ("icp5", 32), ("ic07", 128), ("ic08", 256), ("ic09", 512)];

    /// <summary>Reads a picture. Throws <see cref="BuildException"/> when it isn't one.</summary>
    public static ImageResult Read(string path)
    {
        try { return ImageResult.FromMemory(File.ReadAllBytes(path), ColorComponents.RedGreenBlueAlpha); }
        catch (Exception e) { throw new BuildException($"The icon {path} can't be read: {e.Message}"); }
    }

    public static byte[] Ico(ImageResult image)
    {
        var pictures = IcoSizes.Select(s => PngOf(image, s)).ToArray();
        using var output = new MemoryStream();
        using var w = new BinaryWriter(output);
        w.Write((short)0);
        w.Write((short)1); // an icon, not a cursor
        w.Write((short)pictures.Length);
        int offset = 6 + 16 * pictures.Length;
        for (int i = 0; i < pictures.Length; i++)
        {
            byte side = (byte)(IcoSizes[i] % 256); // 0 means 256
            w.Write(side);
            w.Write(side);
            w.Write((short)0);
            w.Write((short)1);
            w.Write((short)32); // bits per pixel
            w.Write(pictures[i].Length);
            w.Write(offset);
            offset += pictures[i].Length;
        }
        foreach (var p in pictures) w.Write(p);
        return output.ToArray();
    }

    public static byte[] Icns(ImageResult image)
    {
        using var output = new MemoryStream();
        output.Write(new byte[8]);
        Span<byte> number = stackalloc byte[4];
        foreach (var (type, size) in IcnsSizes)
        {
            var png = PngOf(image, size);
            output.Write(System.Text.Encoding.ASCII.GetBytes(type));
            BinaryPrimitives.WriteInt32BigEndian(number, png.Length + 8);
            output.Write(number);
            output.Write(png);
        }
        var bytes = output.ToArray();
        "icns"u8.CopyTo(bytes);
        BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(4), bytes.Length);
        return bytes;
    }

    static byte[] PngOf(ImageResult image, int size)
    {
        using var stream = new MemoryStream();
        Png.Write(stream, size, size, IconImage.Square(image.Width, image.Height, image.Data, size));
        return stream.ToArray();
    }
}
