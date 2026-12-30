using System.Numerics;
using Ephir.Audio;

namespace Ephir.Scenes.Audio;

/// <summary>
/// Plays a sound from the entity: a campfire's crackle, a door, the music. 3D sounds get quieter with distance from
/// the listener and pan to their side; turn <see cref="Spatial"/> off for music and UI. Plays in play mode.
/// </summary>
[ComponentMenu("Audio/Audio Source")]
public sealed class AudioSource : Component
{
    [Asset(".wav", ".ogg"), Tooltip("The sound file (WAV or OGG).")]
    public string Clip = "";

    [Range(0f, 2f)] public float Volume = 1f;

    [Range(0.1f, 3f), Tooltip("Speed and pitch: 1 normal, 2 an octave up.")]
    public float Pitch = 1f;

    [Range(0f, 0.5f), Tooltip("Each play picks a pitch this much higher or lower at random, so repeats don't sound identical.")]
    public float PitchVariation;

    public bool Loop;

    [Tooltip("Start playing when the game starts.")]
    public bool PlayOnStart = true;

    [Tooltip("Positioned in the world (fades with distance, pans left and right). Off for music and UI.")]
    public bool Spatial = true;

    [Tooltip("Full volume up to this distance.")]
    public float MinDistance = 2f;

    [Tooltip("Silent beyond this distance.")]
    public float MaxDistance = 25f;

    public AudioRolloff Rolloff = AudioRolloff.Inverse;

    [Tooltip("Volume group: Music, Effects, UI or your own (the mixer has a volume for each).")]
    public string Bus = "Effects";

    [Tooltip("Read the file while playing instead of loading it all (long music).")]
    public bool Stream;

    [Range(0f, 10f), Tooltip("Seconds to fade in when it starts.")]
    public float FadeIn;

    AudioVoice? _voice;
    static readonly Random Random = new();

    /// <summary>Playing right now.</summary>
    public bool IsPlaying => _voice is { IsPlaying: true };

    /// <summary>The voice playing the clip (to change it directly), if any.</summary>
    public AudioVoice? Voice => IsPlaying ? _voice : null;

    protected internal override void Start()
    {
        if (PlayOnStart) Play();
    }

    /// <summary>Plays <see cref="Clip"/> from the start (stopping it first if it's playing).</summary>
    public void Play()
    {
        _voice?.Stop(0.02f);
        _voice = Scene.Audio is { } audio && AudioClips.Get(Clip, Stream) is { } clip ? audio.Play(clip, Options()) : null;
    }

    /// <summary>Stops playing, fading out over <paramref name="fade"/> seconds.</summary>
    public void Stop(float fade = 0f)
    {
        _voice?.Stop(fade);
        _voice = null;
    }

    /// <summary>Plays another clip once from here, on top of whatever is playing (footsteps, hits).</summary>
    public AudioVoice? PlayOneShot(string clip, float volume = 1f)
    {
        if (Scene.Audio is not { } audio || AudioClips.Get(clip) is not { } c) return null;
        return audio.Play(c, Options() with { Loop = false, Volume = Volume * volume, FadeIn = 0 });
    }

    SoundOptions Options() => new()
    {
        Volume = Volume,
        Pitch = Pitch * (1f + (Random.NextSingle() * 2f - 1f) * PitchVariation),
        Loop = Loop,
        Bus = string.IsNullOrWhiteSpace(Bus) ? "Effects" : Bus,
        Position = Spatial ? Transform.Position : null,
        MinDistance = MinDistance,
        MaxDistance = MaxDistance,
        Rolloff = Rolloff,
        FadeIn = FadeIn,
    };

    protected internal override void Update(GameTime time)
    {
        if (_voice is not { IsPlaying: true } v) return;
        v.Volume = Volume;
        v.Loop = Loop;
        v.MinDistance = MinDistance;
        v.MaxDistance = MaxDistance;
        v.Rolloff = Rolloff;
        if (Spatial) v.Position = Transform.Position;
    }

    protected internal override void OnDestroy() => Stop(0.05f);
}

/// <summary>
/// The ears: 3D sounds are heard from this entity, with the camera's right as right. Without one the main camera's
/// focus point listens (in isometric views that's the spot the camera looks at, not the far-away lens).
/// </summary>
[ComponentMenu("Audio/Audio Listener")]
public sealed class AudioListener : Component
{
}
