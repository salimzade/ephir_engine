using System.Buffers.Binary;

namespace Ephir.Audio;

/// <summary>
/// A sound: decoded into memory (short effects), or streamed from its file while it plays (music, long ambience).
/// Load WAV (8/16/24/32-bit PCM or 32-bit float) and Ogg Vorbis files, mono or stereo, with <see cref="Load"/>.
/// </summary>
public sealed class AudioClip
{
    AudioClip(string name, int channels, int sampleRate, long frames, float[]? samples, string? streamPath, Func<Stream>? open = null)
    {
        Name = name;
        Channels = channels;
        SampleRate = sampleRate;
        Frames = frames;
        Samples = samples;
        StreamPath = streamPath;
        _open = open;
    }

    public string Name { get; }

    /// <summary>1 (mono) or 2 (stereo).</summary>
    public int Channels { get; }

    public int SampleRate { get; }

    /// <summary>Length in sample frames (one sample per channel).</summary>
    public long Frames { get; }

    public double Duration => SampleRate > 0 ? Frames / (double)SampleRate : 0;

    /// <summary>Interleaved samples in -1..1, or null for a streamed clip.</summary>
    internal float[]? Samples { get; }

    /// <summary>The file a streamed clip plays from.</summary>
    internal string? StreamPath { get; }

    readonly Func<Stream>? _open;

    /// <summary>A new reader for a streamed clip, from its start.</summary>
    internal SoundReader OpenStream() => SoundReader.Open(StreamPath!, _open);

    public bool IsStreamed => StreamPath is not null;

    /// <summary>A clip from samples in -1..1 (interleaved when stereo): generated sounds, tests.</summary>
    public static AudioClip FromSamples(float[] interleaved, int channels, int sampleRate, string name = "generated")
    {
        if (channels is not (1 or 2)) throw new ArgumentOutOfRangeException(nameof(channels), "Clips are mono or stereo.");
        if (sampleRate <= 0) throw new ArgumentOutOfRangeException(nameof(sampleRate));
        return new AudioClip(name, channels, sampleRate, interleaved.Length / channels, interleaved, null);
    }

    /// <summary>
    /// Reads a sound file. With <paramref name="stream"/> only the header is read now and the samples come from the
    /// file while it plays (for music). Throws <see cref="FormatException"/> for files it can't read.
    /// </summary>
    public static AudioClip Load(string path, bool stream = false) => Load(path, stream, null);

    /// <summary>Like <see cref="Load(string, bool)"/> for a sound in the game's Assets, packed or not.</summary>
    public static AudioClip LoadAsset(string assetPath, bool stream = false) => Load(assetPath, stream, () => Assets.OpenRead(assetPath));

    static AudioClip Load(string path, bool stream, Func<Stream>? open)
    {
        var name = System.IO.Path.GetFileNameWithoutExtension(path);
        using var reader = SoundReader.Open(path, open);
        if (stream) return new AudioClip(name, reader.Channels, reader.SampleRate, reader.Frames, null, path, open);
        var samples = new float[reader.Frames * reader.Channels];
        int read = reader.Read(samples, (int)reader.Frames);
        if (read < reader.Frames) Array.Resize(ref samples, read * reader.Channels);
        return new AudioClip(name, reader.Channels, reader.SampleRate, read, samples, null);
    }

    /// <summary>A WAV file's samples as interleaved floats, for tools and tests.</summary>
    public static AudioClip FromWav(byte[] wav, string name = "wav")
    {
        using var reader = new WavReader(new MemoryStream(wav));
        var samples = new float[reader.Frames * reader.Channels];
        int read = reader.Read(samples, (int)reader.Frames);
        return new AudioClip(name, reader.Channels, reader.SampleRate, read, samples, null);
    }

    /// <summary>Writes 16-bit PCM WAV (for generated sounds and tools).</summary>
    public static void WriteWav(string path, ReadOnlySpan<float> interleaved, int channels, int sampleRate)
    {
        int dataBytes = interleaved.Length * 2;
        var bytes = new byte[44 + dataBytes];
        var s = bytes.AsSpan();
        "RIFF"u8.CopyTo(s);
        BinaryPrimitives.WriteInt32LittleEndian(s[4..], 36 + dataBytes);
        "WAVEfmt "u8.CopyTo(s[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(s[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(s[20..], 1);
        BinaryPrimitives.WriteInt16LittleEndian(s[22..], (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(s[24..], sampleRate);
        BinaryPrimitives.WriteInt32LittleEndian(s[28..], sampleRate * channels * 2);
        BinaryPrimitives.WriteInt16LittleEndian(s[32..], (short)(channels * 2));
        BinaryPrimitives.WriteInt16LittleEndian(s[34..], 16);
        "data"u8.CopyTo(s[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(s[40..], dataBytes);
        for (int i = 0; i < interleaved.Length; i++)
            BinaryPrimitives.WriteInt16LittleEndian(s[(44 + i * 2)..], (short)Math.Clamp(MathF.Round(interleaved[i] * 32767f), -32768, 32767));
        File.WriteAllBytes(path, bytes);
    }
}

/// <summary>Reads PCM or float WAV data as interleaved floats, from the start or any frame.</summary>
internal sealed class WavReader : SoundReader
{
    readonly Stream _stream;
    readonly long _dataStart;
    readonly int _bytesPerSample, _blockAlign;
    readonly bool _float;
    byte[] _raw = [];

    long _frame;

    public WavReader(Stream stream)
    {
        _stream = stream;
        Span<byte> head = stackalloc byte[12];
        ReadExactly(head);
        if (!head[..4].SequenceEqual("RIFF"u8) || !head[8..12].SequenceEqual("WAVE"u8)) throw new FormatException("Not a WAV file.");

        int format = 0, bits = 0;
        long dataSize = -1;
        Span<byte> chunk = stackalloc byte[8];
        while (dataSize < 0)
        {
            if (_stream.Read(chunk) < 8) throw new FormatException("WAV file has no data chunk.");
            int size = BinaryPrimitives.ReadInt32LittleEndian(chunk[4..]);
            if (chunk[..4].SequenceEqual("fmt "u8))
            {
                var fmt = new byte[size];
                ReadExactly(fmt);
                format = BinaryPrimitives.ReadUInt16LittleEndian(fmt);
                Channels = BinaryPrimitives.ReadUInt16LittleEndian(fmt.AsSpan(2));
                SampleRate = BinaryPrimitives.ReadInt32LittleEndian(fmt.AsSpan(4));
                _blockAlign = BinaryPrimitives.ReadUInt16LittleEndian(fmt.AsSpan(12));
                bits = BinaryPrimitives.ReadUInt16LittleEndian(fmt.AsSpan(14));
                if (format == 0xFFFE && size >= 26) format = BinaryPrimitives.ReadUInt16LittleEndian(fmt.AsSpan(24)); // extensible
            }
            else if (chunk[..4].SequenceEqual("data"u8))
            {
                dataSize = (uint)size;
                _dataStart = _stream.Position;
            }
            else _stream.Seek(size + (size & 1), SeekOrigin.Current); // chunks are padded to even sizes
            if (size % 2 == 1 && chunk[..4].SequenceEqual("fmt "u8)) _stream.Seek(1, SeekOrigin.Current);
        }

        if (Channels is not (1 or 2)) throw new FormatException($"WAV has {Channels} channels; only mono and stereo are supported.");
        _float = format == 3;
        if (!(format == 1 && bits is 8 or 16 or 24 or 32) && !(_float && bits == 32))
            throw new FormatException($"WAV format {format} with {bits}-bit samples isn't supported (use PCM or 32-bit float).");
        _bytesPerSample = bits / 8;
        if (_blockAlign == 0) _blockAlign = _bytesPerSample * Channels;
        long available = _stream.CanSeek ? _stream.Length - _dataStart : dataSize;
        Frames = Math.Min(dataSize, available) / _blockAlign;
    }

    void ReadExactly(Span<byte> buffer)
    {
        if (_stream.ReadAtLeast(buffer, buffer.Length, throwOnEndOfStream: false) < buffer.Length) throw new FormatException("WAV file is cut short.");
    }

    public override void Seek(long frame)
    {
        _frame = Math.Clamp(frame, 0, Frames);
        _stream.Position = _dataStart + _frame * _blockAlign;
    }

    public override int Read(Span<float> dest, int frames)
    {
        frames = (int)Math.Min(frames, Frames - _frame);
        if (frames <= 0) return 0;
        int bytes = frames * _blockAlign;
        if (_raw.Length < bytes) _raw = new byte[bytes];
        int got = _stream.ReadAtLeast(_raw.AsSpan(0, bytes), bytes, throwOnEndOfStream: false);
        frames = got / _blockAlign;
        int n = frames * Channels;
        var raw = _raw.AsSpan();
        for (int i = 0; i < n; i++)
        {
            int o = (i / Channels) * _blockAlign + (i % Channels) * _bytesPerSample;
            dest[i] = _bytesPerSample switch
            {
                1 => (raw[o] - 128) / 128f,
                2 => BinaryPrimitives.ReadInt16LittleEndian(raw[o..]) / 32768f,
                3 => ((raw[o] | raw[o + 1] << 8 | (sbyte)raw[o + 2] << 16)) / 8388608f,
                _ => _float ? BinaryPrimitives.ReadSingleLittleEndian(raw[o..]) : BinaryPrimitives.ReadInt32LittleEndian(raw[o..]) / 2147483648f,
            };
        }
        _frame += frames;
        return frames;
    }

    public override void Dispose() => _stream.Dispose();
}
