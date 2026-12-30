using NVorbis;

namespace Ephir.Audio;

/// <summary>Reads a sound file as interleaved floats, from the start or any frame.</summary>
internal abstract class SoundReader : IDisposable
{
    public int Channels { get; protected init; }
    public int SampleRate { get; protected init; }

    /// <summary>Length in sample frames.</summary>
    public long Frames { get; protected init; }

    public abstract void Seek(long frame);

    /// <summary>Reads up to <paramref name="frames"/> frames into <paramref name="dest"/> (interleaved). Returns the frames read.</summary>
    public abstract int Read(Span<float> dest, int frames);

    public abstract void Dispose();

    /// <summary>Opens a .wav or .ogg (Vorbis) file. Throws <see cref="FormatException"/> for anything it can't read.</summary>
    /// <param name="path">The file; its extension says what it is.</param>
    /// <param name="open">Opens it, for sounds that aren't files of their own (packed assets). The stream must seek.</param>
    public static SoundReader Open(string path, Func<Stream>? open = null)
    {
        var ext = Path.GetExtension(path).ToLowerInvariant();
        if (ext is ".mp3" or ".flac" or ".opus")
            throw new FormatException($"{ext} isn't supported: convert {Path.GetFileName(path)} to .ogg or .wav.");
        var stream = open is null ? File.OpenRead(path) : open();
        try
        {
            return ext == ".ogg" ? new OggReader(stream) : new WavReader(stream);
        }
        catch
        {
            stream.Dispose(); // don't keep a broken file locked
            throw;
        }
    }
}

/// <summary>
/// Decodes Ogg Vorbis with NVorbis. Its own seeking misses the frame, or throws, on ordinary files (0.10.5), so for a
/// jump this finds the page before the target (<see cref="OggPages"/>), starts a decoder there and skips the few frames
/// that are left.
/// </summary>
internal sealed class OggReader : SoundReader
{
    readonly Stream _stream;
    VorbisReader _vorbis;
    long _frame;   // where the next Read starts
    long _decoded; // where the decoder is
    float[] _skipped = [];
    OggPages? _pages;
    bool _indexed;
    bool _failed;

    public OggReader(Stream stream)
    {
        _stream = stream;
        try
        {
            _vorbis = new VorbisReader(stream, closeOnDispose: false);
            Channels = _vorbis.Channels;
            SampleRate = _vorbis.SampleRate;
            Frames = _vorbis.TotalSamples;
        }
        catch (Exception e) when (e is not IOException)
        {
            throw new FormatException("Not an Ogg Vorbis file, or it is damaged (Opus in .ogg isn't supported).", e);
        }
        if (Channels is not (1 or 2)) throw new FormatException($"OGG has {Channels} channels; only mono and stereo are supported.");
    }

    public override void Seek(long frame) => _frame = Math.Clamp(frame, 0, Frames);

    public override int Read(Span<float> dest, int frames)
    {
        frames = (int)Math.Min(frames, Frames - _frame);
        if (frames <= 0 || _failed) return 0;
        try
        {
            if (_frame < _decoded || _frame - _decoded > SampleRate) Jump();
            while (_decoded < _frame)
            {
                if (_skipped.Length == 0) _skipped = new float[4096 * Channels];
                if (Decode(_skipped, (int)Math.Min(4096, _frame - _decoded)) == 0) return 0;
            }
            int read = Decode(dest, frames);
            _frame += read;
            return read;
        }
        catch (Exception e)
        {
            // Damaged data goes silent: this may be the audio thread, which must not crash.
            _failed = true;
            Log.Error($"OGG decoding failed: {e.Message}");
            return 0;
        }
    }

    /// <summary>Restarts the decoder at a page shortly before the frame to read (or keeps it, if it is closer already).</summary>
    void Jump()
    {
        (long Offset, long FirstFrame)? start = null;
        if (_frame > SampleRate / 2) // near the beginning there is nothing to gain
        {
            if (!_indexed) _pages = OggPages.Read(_stream);
            _indexed = true;
            start = _pages?.Before(_stream, _frame);
        }
        if (_frame >= _decoded && (start is null || start.Value.FirstFrame <= _decoded)) return;
        _vorbis.Dispose();
        _stream.Position = 0;
        _vorbis = new VorbisReader(start is { } s ? new OggPages.Splice(_stream, _pages!.HeaderLength, s.Offset) : _stream, closeOnDispose: false);
        _decoded = start?.FirstFrame ?? 0;
    }

    int Decode(Span<float> dest, int frames)
    {
        int wanted = frames * Channels, got = 0;
        while (got < wanted) // one call may stop at a packet boundary
        {
            int n = _vorbis.ReadSamples(dest[got..wanted]);
            if (n <= 0) break;
            got += n;
        }
        _decoded += got / Channels;
        return got / Channels;
    }

    public override void Dispose()
    {
        _vorbis.Dispose();
        _stream.Dispose();
    }
}
