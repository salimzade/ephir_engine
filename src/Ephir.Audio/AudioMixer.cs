using System.Numerics;

namespace Ephir.Audio;

/// <summary>A volume group: Master, Music, Effects, UI, or your own. Voices play through one bus.</summary>
public sealed class AudioBus
{
    internal AudioBus(string name) => Name = name;

    public string Name { get; }

    /// <summary>0..1 (higher amplifies). Multiplied with the Master bus for every bus but Master itself.</summary>
    public float Volume { get; set; } = 1f;

    public bool Muted { get; set; }

    /// <summary>Voices on a paused bus hold their place and stay silent (game paused, effects stop; music plays on).</summary>
    public bool Paused { get; set; }
}

/// <summary>How a 3D sound gets quieter with distance.</summary>
public enum AudioRolloff
{
    /// <summary>Natural: full volume up to MinDistance, then min/distance, silent past MaxDistance.</summary>
    Inverse,
    /// <summary>Straight fade from MinDistance to silence at MaxDistance.</summary>
    Linear,
}

/// <summary>
/// One playing sound. Change its volume, pitch or position while it plays; <see cref="Stop"/> ends it (with a fade if
/// you like). One-shots end by themselves.
/// </summary>
public sealed class AudioVoice
{
    internal AudioVoice(AudioClip clip, AudioBus bus)
    {
        Clip = clip;
        Bus = bus;
    }

    public AudioClip Clip { get; }
    public AudioBus Bus { get; }

    public float Volume { get; set; } = 1f;

    /// <summary>Playback speed and pitch: 1 normal, 2 an octave up.</summary>
    public float Pitch { get; set; } = 1f;

    /// <summary>Left/right balance for non-3D sounds: -1 left, 0 center, 1 right.</summary>
    public float Pan { get; set; }

    public bool Loop { get; set; }

    /// <summary>Positioned in the world: gets quieter with distance and pans toward its side of the listener.</summary>
    public bool Spatial { get; set; }

    public Vector3 Position { get; set; }
    public float MinDistance { get; set; } = 2f;
    public float MaxDistance { get; set; } = 25f;
    public AudioRolloff Rolloff { get; set; } = AudioRolloff.Inverse;

    /// <summary>Holds its place, silent.</summary>
    public bool Paused { get; set; }

    /// <summary>Still playing (or fading out).</summary>
    public bool IsPlaying => !_finished;

    /// <summary>Seconds into the clip.</summary>
    public double Time => _position / Clip.SampleRate;

    /// <summary>Ends the sound, fading out over <paramref name="fade"/> seconds.</summary>
    public void Stop(float fade = 0f)
    {
        if (fade <= 0) _finished = true;
        else FadeTo(0, fade, stopAtEnd: true);
    }

    /// <summary>Fades the fade gain (separate from <see cref="Volume"/>) to <paramref name="gain"/> over <paramref name="seconds"/>.</summary>
    public void FadeTo(float gain, float seconds, bool stopAtEnd = false)
    {
        _fadeTarget = Math.Clamp(gain, 0f, 1f);
        _fadeRate = seconds <= 0 ? float.PositiveInfinity : MathF.Abs(_fadeTarget - _fade) / seconds;
        _stopAfterFade = stopAtEnd;
        if (seconds <= 0) _fade = _fadeTarget;
        if (stopAtEnd && _fade == _fadeTarget) _finished = true; // already there (e.g. stopping a silenced voice)
    }

    // ---------------------------------------------------------------- mixer state (audio thread)

    internal double _position;
    internal bool _finished;
    internal float _fade = 1f, _fadeTarget = 1f, _fadeRate;
    internal bool _stopAfterFade;
    internal float _lastLeft = -1, _lastRight = -1; // gains of the last block, for smooth changes
    internal StreamCursor? _stream;

    /// <summary>Starts at zero volume and fades in.</summary>
    internal void FadeIn(float seconds)
    {
        if (seconds <= 0) return;
        _fade = 0;
        FadeTo(1, seconds);
    }
}

/// <summary>Reads a streamed clip in chunks for one voice, keeping a window of decoded frames around the play position.</summary>
internal sealed class StreamCursor : IDisposable
{
    const int ChunkFrames = 8192;
    readonly SoundReader _reader;
    readonly int _channels;
    float[] _buffer;
    long _start; // first frame in the buffer
    int _count;  // frames in the buffer

    public StreamCursor(AudioClip clip)
    {
        _reader = clip.OpenStream();
        _channels = _reader.Channels;
        _buffer = new float[ChunkFrames * 2 * _channels];
        _first = new float[_channels];
        _reader.Read(_first, 1); // a loop's last frame blends into the first
        _reader.Seek(0);
    }

    readonly float[] _first;

    /// <summary>The clip's first frame, for interpolating across a loop.</summary>
    public float First(int channel) => _first[channel];

    /// <summary>Makes frames <paramref name="frame"/> and the next one available; false past the end.</summary>
    public bool Ensure(long frame)
    {
        if (frame >= _start && frame + 1 < _start + _count) return true;
        if (frame < _start || frame >= _start + _count)
        {
            _reader.Seek(frame); // jumped (loop or seek): refill from there
            _start = frame;
            _count = _reader.Read(_buffer, ChunkFrames * 2);
            return _count > 0;
        }
        // Keep the frames from `frame` on, then read more behind them.
        int keep = (int)(_start + _count - frame);
        Array.Copy(_buffer, (frame - _start) * _channels, _buffer, 0, keep * _channels);
        _start = frame;
        _count = keep;
        _reader.Seek(_start + _count);
        _count += _reader.Read(_buffer.AsSpan(_count * _channels), ChunkFrames * 2 - _count);
        return _count > 0;
    }

    public float Sample(long frame, int channel) =>
        frame - _start < _count ? _buffer[(frame - _start) * _channels + channel] : 0f;

    public void Dispose() => _reader.Dispose();
}

/// <summary>
/// Mixes playing voices into a stereo stream at <see cref="SampleRate"/>: resampling and pitch, buses, fades,
/// distance and panning for 3D voices. Thread-safe: the game changes voices while the output thread renders.
/// </summary>
public sealed class AudioMixer
{
    public const int SampleRate = 48000;

    readonly List<AudioVoice> _voices = [];
    readonly List<AudioVoice> _rendering = [];
    readonly Dictionary<string, AudioBus> _buses = new(StringComparer.OrdinalIgnoreCase);
    readonly object _lock = new();

    public AudioMixer()
    {
        foreach (var name in new[] { "Master", "Music", "Effects", "UI" }) _buses[name] = new AudioBus(name);
    }

    public AudioBus Master => _buses["Master"];

    /// <summary>The bus with this name, created on first use.</summary>
    public AudioBus Bus(string name)
    {
        lock (_lock)
        {
            if (!_buses.TryGetValue(name, out var bus)) _buses[name] = bus = new AudioBus(name);
            return bus;
        }
    }

    public IReadOnlyCollection<AudioBus> Buses
    {
        get { lock (_lock) return _buses.Values.ToList(); }
    }

    /// <summary>Where the listener (the player's ears) is, and which way is right for it.</summary>
    public Vector3 ListenerPosition { get; set; }
    public Vector3 ListenerRight { get; set; } = Vector3.UnitX;

    /// <summary>Voices playing now.</summary>
    public int VoiceCount
    {
        get { lock (_lock) return _voices.Count; }
    }

    /// <summary>Most voices at once; when full, the oldest one-shot makes room (or the oldest loop when there are only loops).</summary>
    public int MaxVoices { get; set; } = 64;

    public AudioVoice Play(AudioClip clip, string bus = "Effects") => Start(new AudioVoice(clip, Bus(bus)));

    /// <summary>Starts a voice that is already set up: from here on the output thread may be playing it.</summary>
    internal AudioVoice Start(AudioVoice voice)
    {
        lock (_lock)
        {
            while (_voices.Count > 0 && _voices.Count >= MaxVoices)
            {
                int victim = _voices.FindIndex(v => v._finished);
                if (victim < 0) victim = Math.Max(0, _voices.FindIndex(v => !v.Loop));
                var dropped = _voices[victim];
                dropped._finished = true;
                _voices.RemoveAt(victim);
                if (dropped.Clip.Samples is null) _dropped.Add(dropped);
            }
            _voices.Add(voice);
        }
        return voice;
    }

    readonly List<AudioVoice> _dropped = []; // streamed voices that made room; Render may still be reading them

    public void StopAll(float fade = 0f)
    {
        lock (_lock)
            foreach (var v in _voices) v.Stop(fade);
    }

    /// <summary>Fills <paramref name="output"/> (interleaved stereo) with the next frames of the mix.</summary>
    public void Render(Span<float> output)
    {
        output.Clear();
        int frames = output.Length / 2;
        lock (_lock)
        {
            _rendering.Clear();
            _rendering.AddRange(_voices);
        }
        float master = Master.Muted ? 0 : Master.Volume;
        foreach (var v in _rendering)
        {
            if (v._finished) continue;
            if (v.Paused || v.Bus.Paused) continue;
            float busGain = v.Bus == Master ? 1f : v.Bus.Muted ? 0 : v.Bus.Volume;
            var (left, right) = Gains(v);
            float gain = master * busGain * MathF.Max(0, v.Volume);
            MixVoice(v, output, frames, left * gain, right * gain);
        }
        lock (_lock)
        {
            for (int i = _voices.Count - 1; i >= 0; i--)
            {
                if (!_voices[i]._finished) continue;
                _voices[i]._stream?.Dispose();
                _voices[i]._stream = null;
                _voices.RemoveAt(i);
            }
            foreach (var v in _dropped)
            {
                v._stream?.Dispose();
                v._stream = null;
            }
            _dropped.Clear();
        }
    }

    /// <summary>Advances voices by <paramref name="seconds"/> without output (no audio device).</summary>
    public void Advance(double seconds)
    {
        int frames = (int)Math.Min(seconds * SampleRate, SampleRate);
        if (frames <= 0) return;
        Span<float> scratch = frames <= 4096 ? stackalloc float[frames * 2] : new float[frames * 2];
        Render(scratch);
    }

    /// <summary>Left and right gains from panning and, for 3D voices, distance and direction.</summary>
    (float Left, float Right) Gains(AudioVoice v)
    {
        float pan = Math.Clamp(v.Pan, -1f, 1f), attenuation = 1f;
        if (v.Spatial)
        {
            var offset = v.Position - ListenerPosition;
            float distance = offset.Length();
            attenuation = Attenuation(distance, v.MinDistance, v.MaxDistance, v.Rolloff);
            if (distance > 1e-4f)
            {
                var right = ListenerRight.LengthSquared() > 1e-8f ? Vector3.Normalize(ListenerRight) : Vector3.UnitX;
                // Sounds right at the ears are centered; farther ones pan fully to their side.
                float closeness = Math.Clamp(distance / MathF.Max(0.01f, v.MinDistance), 0f, 1f);
                pan = Vector3.Dot(offset / distance, right) * closeness;
            }
            else pan = 0;
        }
        // Equal-power panning, scaled so the center is at full volume in both ears.
        float angle = (pan + 1f) * MathF.PI / 4f;
        return (MathF.Cos(angle) * MathF.Sqrt(2f) * attenuation, MathF.Sin(angle) * MathF.Sqrt(2f) * attenuation);
    }

    /// <summary>Volume of a 3D sound at a distance (0..1).</summary>
    public static float Attenuation(float distance, float min, float max, AudioRolloff rolloff)
    {
        min = MathF.Max(0.01f, min);
        max = MathF.Max(min + 0.01f, max);
        if (distance <= min) return 1f;
        if (distance >= max) return 0f;
        if (rolloff == AudioRolloff.Linear) return 1f - (distance - min) / (max - min);
        // min/d, faded the last 20% to reach zero at max without a click
        float inverse = min / distance;
        float edge = Math.Clamp((max - distance) / (0.2f * (max - min)), 0f, 1f);
        return inverse * edge;
    }

    static void MixVoice(AudioVoice v, Span<float> output, int frames, float left, float right)
    {
        var clip = v.Clip;
        if (clip.Frames <= 0) { v._finished = true; return; }
        double step = clip.SampleRate / (double)SampleRate * Math.Clamp(v.Pitch, 0.01f, 8f);
        if (v._lastLeft < 0) (v._lastLeft, v._lastRight) = (left, right);
        float startLeft = v._lastLeft, startRight = v._lastRight;
        float inv = 1f / frames;
        bool stereo = clip.Channels == 2;
        var samples = clip.Samples;
        if (samples is null && v._stream is null) v._stream = new StreamCursor(clip);
        var stream = v._stream;
        float fadeStep = float.IsInfinity(v._fadeRate) ? 1f : v._fadeRate / SampleRate;

        for (int i = 0; i < frames; i++)
        {
            long frame = (long)v._position;
            if (frame >= clip.Frames)
            {
                if (!v.Loop) { v._finished = true; break; }
                v._position -= clip.Frames * Math.Floor(v._position / clip.Frames);
                frame = (long)v._position;
            }
            float t = (float)(v._position - frame);
            long nextFrame = frame + 1 < clip.Frames ? frame + 1 : v.Loop ? 0 : frame;
            float l, r;
            if (samples is not null)
            {
                if (stereo)
                {
                    l = samples[frame * 2] + (samples[nextFrame * 2] - samples[frame * 2]) * t;
                    r = samples[frame * 2 + 1] + (samples[nextFrame * 2 + 1] - samples[frame * 2 + 1]) * t;
                }
                else l = r = samples[frame] + (samples[nextFrame] - samples[frame]) * t;
            }
            else
            {
                if (!stream!.Ensure(frame)) { if (!v.Loop) { v._finished = true; break; } }
                float a0 = stream.Sample(frame, 0);
                float a1 = nextFrame == frame + 1 ? stream.Sample(nextFrame, 0) : nextFrame == 0 ? stream.First(0) : a0;
                l = a0 + (a1 - a0) * t;
                if (stereo)
                {
                    float b0 = stream.Sample(frame, 1);
                    float b1 = nextFrame == frame + 1 ? stream.Sample(nextFrame, 1) : nextFrame == 0 ? stream.First(1) : b0;
                    r = b0 + (b1 - b0) * t;
                }
                else r = l;
            }
            if (v.Spatial && stereo) l = r = (l + r) * 0.5f; // a point in space is mono

            if (v._fade != v._fadeTarget)
            {
                v._fade = v._fade < v._fadeTarget ? MathF.Min(v._fadeTarget, v._fade + fadeStep) : MathF.Max(v._fadeTarget, v._fade - fadeStep);
                if (v._fade == v._fadeTarget && v._stopAfterFade) { v._finished = true; break; }
            }
            float k = i * inv;
            float gl = (startLeft + (left - startLeft) * k) * v._fade;
            float gr = (startRight + (right - startRight) * k) * v._fade;
            output[i * 2] += l * gl;
            output[i * 2 + 1] += r * gr;
            v._position += step;
        }
        v._lastLeft = left;
        v._lastRight = right;
    }
}
