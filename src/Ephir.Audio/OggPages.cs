using System.Buffers.Binary;

namespace Ephir.Audio;

/// <summary>
/// An index of an Ogg Vorbis file's pages, for jumping into the middle: which byte to start decoding at for a given
/// sample, and which sample the decoder then produces first.
/// </summary>
internal sealed class OggPages
{
    /// <param name="Granule">Position after the last packet that ends on the page, in sample frames; -1 when none does.</param>
    readonly record struct Page(long Offset, long Granule, bool Continued);

    readonly List<Page> _pages = [];
    readonly int _short, _long, _modeBits;
    readonly bool[] _modeIsLong;

    /// <summary>Bytes from the start of the file that hold the three Vorbis headers.</summary>
    public long HeaderLength { get; }

    /// <summary>Reads the index, or returns null for files that need decoding from the start (several streams, damage).</summary>
    public static OggPages? Read(Stream stream)
    {
        try { return new OggPages(stream); }
        catch (Exception e) when (e is FormatException or EndOfStreamException or IndexOutOfRangeException) { return null; }
    }

    OggPages(Stream stream)
    {
        stream.Position = 0;
        var head = new byte[27];
        var lacing = new byte[255];
        var headers = new List<byte[]>();
        var packet = new MemoryStream();
        int? serial = null;
        while (stream.ReadAtLeast(head, 27, throwOnEndOfStream: false) == 27)
        {
            long offset = stream.Position - 27;
            if (!head.AsSpan(0, 4).SequenceEqual("OggS"u8)) throw new FormatException("Lost the page structure.");
            int id = BinaryPrimitives.ReadInt32LittleEndian(head.AsSpan(14));
            if (id != (serial ??= id)) throw new FormatException("More than one stream.");
            int segments = head[26], size = 0;
            stream.ReadExactly(lacing, 0, segments);
            for (int i = 0; i < segments; i++) size += lacing[i];
            if (headers.Count < 3)
            {
                for (int i = 0; i < segments; i++)
                {
                    if (headers.Count == 3) throw new FormatException("Audio on a header page."); // the format forbids it
                    var part = new byte[lacing[i]];
                    stream.ReadExactly(part);
                    packet.Write(part);
                    if (lacing[i] == 255) continue;
                    headers.Add(packet.ToArray());
                    packet.SetLength(0);
                }
                HeaderLength = stream.Position;
                continue;
            }
            _pages.Add(new Page(offset, BinaryPrimitives.ReadInt64LittleEndian(head.AsSpan(6)), (head[5] & 1) != 0));
            stream.Position = offset + 27 + segments + size;
        }
        if (headers.Count < 3 || headers[0].Length < 29) throw new FormatException("The Vorbis headers are incomplete.");
        _short = 1 << (headers[0][28] & 15);
        _long = 1 << (headers[0][28] >> 4);
        (_modeIsLong, _modeBits) = ReadModes(headers[2]);
    }

    /// <summary>
    /// Which modes use long blocks. They are at the very end of the setup header, after codebooks that would take a whole
    /// decoder to read, so this goes backwards: a mode is a block flag, 32 zero bits and a mapping number.
    /// </summary>
    static (bool[] IsLong, int Bits) ReadModes(byte[] setup)
    {
        int end = setup.Length * 8;
        int Bit(int i) => (setup[i >> 3] >> (i & 7)) & 1;
        int Bits(int at, int count)
        {
            int v = 0;
            for (int i = 0; i < count; i++) v |= Bit(at + i) << i;
            return v;
        }
        do end--; while (end > 0 && Bit(end) == 0); // the framing bit, before the padding

        // Several counts can look right; the one the header itself states (6 bits, count - 1) wins.
        int found = 0;
        for (int count = 1; count <= 64; count++)
        {
            int start = end - count * 41;
            if (start < 97) break;
            if (Bits(start + 1, 16) != 0 || Bits(start + 17, 16) != 0 || Bits(start + 33, 8) > 63) break;
            if (Bits(start - 6, 6) == count - 1) found = count;
        }
        if (found == 0) throw new FormatException("No modes in the setup header.");
        var isLong = new bool[found];
        for (int i = 0; i < found; i++) isLong[i] = Bit(end - (found - i) * 41) == 1;
        int bits = 0;
        while (1 << bits < found) bits++;
        return (isLong, bits);
    }

    /// <summary>
    /// A page to start decoding at so that <paramref name="frame"/> is still ahead, and the first frame that comes out.
    /// Null: decode from the start.
    /// </summary>
    public (long Offset, long FirstFrame)? Before(Stream stream, long frame)
    {
        // The first page ending after the target; from there back to one that starts with a fresh packet.
        int lo = 0, hi = _pages.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            int known = mid;
            while (known < hi && _pages[known].Granule < 0) known++; // pages inside one huge packet say nothing
            if (known == hi || _pages[known].Granule > frame) hi = mid;
            else lo = known + 1;
        }
        // The last page may be cut short, which hides where it begins: never start there. Page 0 is the plain start.
        for (int i = Math.Min(lo, _pages.Count - 2); i > 0; i--)
        {
            var page = _pages[i];
            if (page.Continued || page.Granule < 0) continue;
            long first = page.Granule - FramesAfterFirstPacket(stream, page.Offset);
            if (first <= frame) return (page.Offset, first);
        }
        return null;
    }

    /// <summary>Frames that come out of the packets ending on a page; its first packet only primes the decoder.</summary>
    long FramesAfterFirstPacket(Stream stream, long offset)
    {
        stream.Position = offset + 26;
        int segments = stream.ReadByte();
        var lacing = new byte[segments];
        stream.ReadExactly(lacing);
        long at = stream.Position, frames = 0;
        int previous = 0, packets = 0;
        for (int i = 0; i < segments;)
        {
            int length = 0, lace;
            do length += lace = lacing[i++]; while (lace == 255 && i < segments);
            if (lace == 255) break; // goes on on the next page
            if (length > 0)
            {
                stream.Position = at;
                int first = stream.ReadByte();
                int block = _modeIsLong[(first >> 1) & ((1 << _modeBits) - 1)] ? _long : _short;
                // Half of each neighbor. Right after a start NVorbis leaves out the flat part of a long block before a
                // short one, so only the overlap itself comes out.
                if (previous > 0) frames += packets == 1 && previous > block ? block / 2 : (previous + block) / 4;
                previous = block;
                packets++;
            }
            at += length;
        }
        return frames;
    }

    /// <summary>The file with everything between the headers and <paramref name="offset"/> left out.</summary>
    internal sealed class Splice(Stream inner, long headerLength, long offset) : Stream
    {
        long _position;

        long Skipped => offset - headerLength;
        public override bool CanRead => true;
        public override bool CanSeek => true;
        public override bool CanWrite => false;
        public override long Length => inner.Length - Skipped;
        public override long Position { get => _position; set => _position = value; }

        public override int Read(byte[] buffer, int start, int count) => Read(buffer.AsSpan(start, count));

        public override int Read(Span<byte> buffer)
        {
            bool header = _position < headerLength;
            if (header) buffer = buffer[..(int)Math.Min(buffer.Length, headerLength - _position)];
            long at = header ? _position : _position + Skipped;
            if (inner.Position != at) inner.Position = at;
            int n = inner.Read(buffer);
            _position += n;
            return n;
        }

        public override long Seek(long to, SeekOrigin origin) => _position = origin switch
        {
            SeekOrigin.Begin => to,
            SeekOrigin.Current => _position + to,
            _ => Length + to,
        };

        public override void Flush() { }
        public override void SetLength(long value) => throw new NotSupportedException();
        public override void Write(byte[] buffer, int start, int count) => throw new NotSupportedException();
    }
}
