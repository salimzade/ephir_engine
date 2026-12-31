using System.Numerics;

namespace Ephir.Audio;

/// <summary>Settings for one sound; every field has a sensible default.</summary>
public record struct SoundOptions()
{
    public float Volume { get; init; } = 1f;
    public float Pitch { get; init; } = 1f;
    public float Pan { get; init; }
    public bool Loop { get; init; }
    public string Bus { get; init; } = "Effects";
    /// <summary>World position for a 3D sound; null plays it flat (UI, music).</summary>
    public Vector3? Position { get; init; }
    public float MinDistance { get; init; } = 2f;
    public float MaxDistance { get; init; } = 25f;
    public AudioRolloff Rolloff { get; init; } = AudioRolloff.Inverse;
    /// <summary>Seconds to fade in from silence.</summary>
    public float FadeIn { get; init; }
}

/// <summary>
/// The game's sound: plays clips through a mixer with buses (Master, Music, Effects, UI) and a 3D listener, and
/// sends the mix to the speakers through OpenAL. Without an audio device it stays silent but keeps time, so sounds
/// still start and finish. Use it as <c>Game.Audio</c>.
/// </summary>
public sealed class AudioEngine : IDisposable
{
    readonly OpenAlOutput? _output;
    AudioVoice? _music;

    /// <param name="useDevice">False: no speakers (tests, servers); call <see cref="Update"/> to keep time.</param>
    public AudioEngine(bool useDevice = true)
    {
        if (!useDevice) return;
        _output = OpenAlOutput.TryCreate(Mixer, out var error);
        if (_output is null) Log.Warn($"Audio: {error}; running without sound.");
        else Log.Info($"Audio: {_output.DeviceName}, {AudioMixer.SampleRate} Hz");
    }

    public AudioMixer Mixer { get; } = new();

    /// <summary>True when sound reaches the speakers.</summary>
    public bool HasDevice => _output is not null;

    public AudioBus Master => Mixer.Master;
    public AudioBus Bus(string name) => Mixer.Bus(name);

    /// <summary>The listener's position and right-hand direction (set from the camera or an AudioListener each frame).</summary>
    public void SetListener(Vector3 position, Vector3 right)
    {
        Mixer.ListenerPosition = position;
        Mixer.ListenerRight = right;
    }

    /// <summary>Plays a clip once (or looping) with <paramref name="options"/>.</summary>
    public AudioVoice Play(AudioClip clip, SoundOptions options = default)
    {
        if (options == default) options = new SoundOptions();
        // Set up first, started last: the output thread must never catch it at the wrong volume, place or fade.
        var voice = new AudioVoice(clip, Mixer.Bus(options.Bus))
        {
            Volume = options.Volume,
            Pitch = options.Pitch,
            Pan = options.Pan,
            Loop = options.Loop,
        };
        if (options.Position is { } p)
        {
            voice.Spatial = true;
            voice.Position = p;
            voice.MinDistance = options.MinDistance;
            voice.MaxDistance = options.MaxDistance;
            voice.Rolloff = options.Rolloff;
        }
        voice.FadeIn(options.FadeIn);
        return Mixer.Start(voice);
    }

    /// <summary>The music playing now, if any.</summary>
    public AudioVoice? Music => _music is { IsPlaying: true } ? _music : null;

    /// <summary>
    /// Plays <paramref name="clip"/> as the music on the Music bus, looping, crossfading from what was playing over
    /// <paramref name="fade"/> seconds. The same clip already playing just continues.
    /// </summary>
    public AudioVoice PlayMusic(AudioClip clip, float fade = 1.5f, float volume = 1f)
    {
        if (_music is { IsPlaying: true } current && current.Clip == clip)
        {
            current.Volume = volume;
            current.FadeTo(1, fade);
            return current;
        }
        _music?.Stop(fade);
        _music = Play(clip, new SoundOptions { Bus = "Music", Loop = true, Volume = volume, FadeIn = fade });
        return _music;
    }

    public void StopMusic(float fade = 1.5f)
    {
        _music?.Stop(fade);
        _music = null;
    }

    /// <summary>Stops every sound (leaving play mode, loading another scene).</summary>
    public void StopAll(float fade = 0.05f)
    {
        Mixer.StopAll(fade);
        _music = null;
    }

    /// <summary>Call once a frame with real seconds. Without a device it advances the mix so sounds still end.</summary>
    public void Update(float realSeconds)
    {
        if (_output is null) Mixer.Advance(realSeconds);
    }

    public void Dispose() => _output?.Dispose();
}
