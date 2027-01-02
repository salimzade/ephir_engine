using System.IO.Compression;
using System.Text;

namespace Ephir;

/// <summary>
/// The one file a built game keeps its assets in (<c>Assets.pak</c>). Text is compressed; sounds and images, which
/// already are, stay as they are so music can stream straight from the pack.
/// <para>
/// Layout: "EPAK", version, offset of the index, the files one after the other, then the index (path, offset, packed
/// size, size). Paths use '/' and ignore case, so a game runs the same on Windows and Linux.
/// </para>
/// </summary>
public sealed class AssetPack
{
    /// <summary>The pack's name next to the game.</summary>
    public const string FileName = "Assets.pak";

    const int Version = 1, HeaderSize = 4 + 4 + 8;
    static ReadOnlySpan<byte> Magic => "EPAK"u8;

    // Music streams from the pack, so sounds are never compressed; the images are compressed already.
    static readonly HashSet<string> Stored = new(StringComparer.OrdinalIgnoreCase) { ".wav", ".ogg", ".png", ".jpg", ".jpeg", ".gif", ".navmesh" };

    const long BigFile = 16 << 20;

    readonly record struct Entry(long Offset, long PackedSize, long Size)
    {
        public bool Compressed => PackedSize != Size;
    }

    readonly Dictionary<string, Entry> _entries = new(StringComparer.OrdinalIgnoreCase);

    AssetPack(string path) => FilePath = path;

    public string FilePath { get; }

    /// <summary>Every packed path, relative to Assets.</summary>
    public IReadOnlyCollection<string> Files => _entries.Keys;

    /// <summary>Reads a pack's index. Throws <see cref="InvalidDataException"/> when the file isn't a whole pack.</summary>
    public static AssetPack Open(string path)
    {
        using var file = OpenFile(path);
        using var reader = new BinaryReader(file, Encoding.UTF8);
        try
        {
            if (!reader.ReadBytes(4).AsSpan().SequenceEqual(Magic)) throw new InvalidDataException($"{path} is not an asset pack.");
            int version = reader.ReadInt32();
            if (version != Version) throw new InvalidDataException($"{path} is an asset pack of version {version}; this game reads version {Version}.");
            long index = reader.ReadInt64();
            if (index < HeaderSize || index > file.Length) throw new InvalidDataException($"{path} is damaged.");
            file.Position = index;
            var pack = new AssetPack(path);
            int count = reader.ReadInt32();
            for (int i = 0; i < count; i++)
            {
                var name = reader.ReadString();
                var entry = new Entry(reader.ReadInt64(), reader.ReadInt64(), reader.ReadInt64());
                if (entry.Offset < HeaderSize || entry.PackedSize < 0 || entry.Size < 0 || entry.PackedSize > index - entry.Offset)
                    throw new InvalidDataException($"{path} is damaged ({name}).");
                pack._entries[name] = entry;
            }
            return pack;
        }
        catch (EndOfStreamException)
        {
            throw new InvalidDataException($"{path} is damaged: it ends too early.");
        }
    }

    /// <summary>Writes a pack from files on disk: path inside the pack and the file it comes from.</summary>
    public static void Create(string path, IEnumerable<(string Path, string Source)> files)
    {
        var index = new List<(string Path, Entry Entry)>();
        var seen = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        using var output = File.Create(path);
        using var writer = new BinaryWriter(output, Encoding.UTF8);
        writer.Write(Magic);
        writer.Write(Version);
        writer.Write(0L); // the index's offset, known at the end
        // Sorted, so the same assets always give the same pack.
        foreach (var (name, source) in files.Select(f => (Path: Normalize(f.Path), f.Source)).OrderBy(f => f.Path, StringComparer.Ordinal))
        {
            if (!seen.TryAdd(name, name))
                throw new InvalidDataException($"Assets/{name} and Assets/{seen[name]} differ only in upper and lower case: rename one of them.");
            long offset = output.Position;
            using var input = File.OpenRead(source);
            long size = input.Length;
            if (Stored.Contains(Path.GetExtension(name))) input.CopyTo(output);
            else
            {
                // The best compression takes a minute for a big scan, and hardly makes it smaller.
                var level = size > BigFile ? CompressionLevel.Optimal : CompressionLevel.SmallestSize;
                using var packed = new MemoryStream();
                using (var deflate = new DeflateStream(packed, level, leaveOpen: true)) input.CopyTo(deflate);
                if (packed.Length < size) packed.WriteTo(output);
                else
                {
                    input.Position = 0;
                    input.CopyTo(output);
                }
            }
            index.Add((name, new Entry(offset, output.Position - offset, size)));
        }
        long at = output.Position;
        writer.Write(index.Count);
        foreach (var (name, e) in index)
        {
            writer.Write(name);
            writer.Write(e.Offset);
            writer.Write(e.PackedSize);
            writer.Write(e.Size);
        }
        writer.Flush();
        output.Position = 8;
        writer.Write(at);
    }

    /// <summary>"Sprites\hero.png", "./Sprites/hero.png" -> "Sprites/hero.png".</summary>
    internal static string Normalize(string path)
    {
        path = path.Replace('\\', '/');
        if (!path.Contains("./") && !path.Contains("//") && !path.StartsWith('/')) return path;
        var parts = new List<string>();
        foreach (var part in path.Split('/'))
        {
            if (part is "" or ".") continue;
            if (part == ".." && parts.Count > 0) parts.RemoveAt(parts.Count - 1);
            else parts.Add(part);
        }
        return string.Join('/', parts);
    }

    public bool Contains(string path) => _entries.ContainsKey(Normalize(path));

    /// <summary>Opens a packed file. The stream can seek, and any number can be open at once, on any thread.</summary>
    public Stream OpenRead(string path)
    {
        if (!_entries.TryGetValue(Normalize(path), out var entry)) throw new FileNotFoundException($"{path} is not in {Path.GetFileName(FilePath)}.", path);
        var file = OpenFile(FilePath);
        var part = new Part(file, entry.Offset, entry.PackedSize);
        if (!entry.Compressed) return part;
        using var deflate = new DeflateStream(part, CompressionMode.Decompress);
        var bytes = new byte[entry.Size];
        deflate.ReadExactly(bytes);
        return new MemoryStream(bytes, writable: false);
    }

    static FileStream OpenFile(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.Read);

    /// <summary>A stretch of the pack as a stream of its own.</summary>
    sealed class Part(FileStream file, long start, long length) : Stream
    {
        long _position;

        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => length;
        public override long Position { get => _position; set => Seek(value, SeekOrigin.Begin); }

        public override int Read(Span<byte> buffer)
        {
            long left = length - _position;
            if (left <= 0) return 0;
            if (buffer.Length > left) buffer = buffer[..(int)left];
            if (file.Position != start + _position) file.Position = start + _position;
            int read = file.Read(buffer);
            _position += read;
            return read;
        }

        public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

        public override long Seek(long offset, SeekOrigin origin)
        {
            long to = offset + origin switch { SeekOrigin.Current => _position, SeekOrigin.End => length, _ => 0 };
            if (to < 0) throw new IOException("Can't seek before the start of the file.");
            return _position = to;
        }

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

        protected override void Dispose(bool disposing)
        {
            if (disposing) file.Dispose();
            base.Dispose(disposing);
        }
    }
}
