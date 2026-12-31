using System.Numerics;
using Ephir.Audio;
using Ephir.Scenes;
using Ephir.Scenes.Audio;
using Xunit;

namespace Ephir.Tests;

[Collection("ComponentTypes")] // one test changes Assets.Root
public class AudioTests
{
    const int Rate = AudioMixer.SampleRate;

    /// <summary>A constant signal: every sample is <paramref name="value"/>.</summary>
    static AudioClip Dc(float value, float seconds = 1f, int channels = 1, int rate = Rate) =>
        AudioClip.FromSamples(Enumerable.Repeat(value, (int)(seconds * rate) * channels).ToArray(), channels, rate);

    /// <summary>Renders <paramref name="frames"/> frames and returns the last frame (after gain ramps settle).</summary>
    static (float L, float R) Last(AudioMixer mixer, int frames = 512)
    {
        var buffer = new float[frames * 2];
        mixer.Render(buffer);
        return (buffer[^2], buffer[^1]);
    }

    static (float L, float R) Settled(AudioMixer mixer)
    {
        Last(mixer); // first block ramps from the starting gains
        return Last(mixer);
    }

    [Fact]
    public void CenteredMonoPlaysAtFullVolumeInBothEars()
    {
        var mixer = new AudioMixer();
        mixer.Play(Dc(0.5f));
        var (l, r) = Settled(mixer);
        Assert.Equal(0.5f, l, 3);
        Assert.Equal(0.5f, r, 3);
    }

    [Fact]
    public void VolumeBusAndMasterMultiply()
    {
        var mixer = new AudioMixer();
        var voice = mixer.Play(Dc(1f), "Music");
        voice.Volume = 0.5f;
        mixer.Bus("Music").Volume = 0.5f;
        mixer.Master.Volume = 0.5f;
        Assert.Equal(0.125f, Settled(mixer).L, 3);
        mixer.Bus("Music").Muted = true;
        Assert.Equal(0f, Settled(mixer).L, 3);
    }

    [Fact]
    public void PanMovesTheSoundToOneSide()
    {
        var mixer = new AudioMixer();
        mixer.Play(Dc(0.5f)).Pan = 1f;
        var (l, r) = Settled(mixer);
        Assert.Equal(0f, l, 3);
        Assert.True(r > 0.6f, $"right {r}");
    }

    [Fact]
    public void AttenuationCurves()
    {
        Assert.Equal(1f, AudioMixer.Attenuation(1, 2, 20, AudioRolloff.Inverse));
        Assert.Equal(0.5f, AudioMixer.Attenuation(4, 2, 20, AudioRolloff.Inverse), 3);
        Assert.Equal(0f, AudioMixer.Attenuation(20, 2, 20, AudioRolloff.Inverse));
        Assert.Equal(0.5f, AudioMixer.Attenuation(11, 2, 20, AudioRolloff.Linear), 3);
        // Inverse keeps falling smoothly to zero near the max.
        float previous = 1;
        for (float d = 2; d <= 20; d += 0.25f)
        {
            float a = AudioMixer.Attenuation(d, 2, 20, AudioRolloff.Inverse);
            Assert.True(a <= previous + 1e-6f);
            previous = a;
        }
    }

    [Fact]
    public void SpatialVoicesFadeWithDistanceAndPanToTheirSide()
    {
        var mixer = new AudioMixer { ListenerPosition = Vector3.Zero, ListenerRight = Vector3.UnitX };
        var voice = mixer.Play(Dc(0.5f));
        voice.Spatial = true;
        voice.MinDistance = 1;
        voice.MaxDistance = 100;
        voice.Position = new Vector3(4, 0, 0); // to the right, a quarter of the volume
        var (l, r) = Settled(mixer);
        Assert.True(l < 0.01f, $"left {l}");
        Assert.Equal(0.5f * 0.25f * MathF.Sqrt(2), r, 3);

        voice.Position = new Vector3(0, 0, -0.5f); // inside min distance, straight ahead
        (l, r) = Settled(mixer);
        Assert.Equal(l, r, 3);
        Assert.Equal(0.5f, l, 3);

        voice.Position = new Vector3(-200, 0, 0); // out of range
        Assert.Equal(0f, Settled(mixer).R, 4);
    }

    [Fact]
    public void OneShotsFinishAndLoopsKeepGoing()
    {
        var mixer = new AudioMixer();
        var once = mixer.Play(Dc(0.5f, 0.01f));
        var loop = mixer.Play(Dc(0.5f, 0.01f));
        loop.Loop = true;
        mixer.Advance(0.1);
        Assert.False(once.IsPlaying);
        Assert.True(loop.IsPlaying);
        Assert.Equal(1, mixer.VoiceCount);
        loop.Stop();
        mixer.Advance(0.01);
        Assert.Equal(0, mixer.VoiceCount);
    }

    [Fact]
    public void PausedBusHoldsItsPlace()
    {
        var mixer = new AudioMixer();
        var voice = mixer.Play(Dc(0.5f));
        mixer.Bus("Effects").Paused = true;
        mixer.Advance(0.5);
        Assert.Equal(0, voice.Time, 6);
        Assert.Equal(0f, Settled(mixer).L);
        mixer.Bus("Effects").Paused = false;
        mixer.Advance(0.25);
        Assert.InRange(voice.Time, 0.24, 0.26);
    }

    [Fact]
    public void FadeOutStopsTheVoice()
    {
        var mixer = new AudioMixer();
        var voice = mixer.Play(Dc(0.5f, 5f));
        voice.Stop(0.1f);
        mixer.Advance(0.05);
        Assert.True(voice.IsPlaying);
        mixer.Advance(0.1);
        Assert.False(voice.IsPlaying);
    }

    [Fact]
    public void FadeInRisesFromSilence()
    {
        var audio = new AudioEngine(useDevice: false);
        audio.Play(Dc(0.5f, 5f), new SoundOptions { FadeIn = 0.5f });
        var buffer = new float[2400 * 2]; // 50 ms
        audio.Mixer.Render(buffer);
        Assert.True(MathF.Abs(buffer[0]) < 0.01f);
        Assert.InRange(buffer[^2], 0.02f, 0.06f); // ~10 % of the way after 50 ms
    }

    [Fact]
    public void PitchAndSampleRateChangeTheSpeed()
    {
        var mixer = new AudioMixer();
        var fast = mixer.Play(Dc(0.5f, 10f));
        fast.Pitch = 2f;
        var low = mixer.Play(Dc(0.5f, 10f, rate: 24000)); // half-rate clip: one second of clip per second
        mixer.Advance(1.0);
        Assert.InRange(fast.Time, 1.99, 2.01);
        Assert.InRange(low.Time, 0.99, 1.01);
    }

    [Fact]
    public void VoiceLimitDropsOneShotsFirst()
    {
        var mixer = new AudioMixer { MaxVoices = 2 };
        var music = mixer.Play(Dc(0.1f));
        music.Loop = true;
        var a = mixer.Play(Dc(0.1f));
        var b = mixer.Play(Dc(0.1f));
        mixer.Advance(0.001);
        Assert.True(music.IsPlaying);
        Assert.False(a.IsPlaying);
        Assert.True(b.IsPlaying);
    }

    [Fact]
    public void VoiceLimitHoldsBetweenRenders()
    {
        var mixer = new AudioMixer { MaxVoices = 8 };
        var voices = Enumerable.Range(0, 50).Select(_ => mixer.Play(Dc(0.1f))).ToArray();
        Assert.Equal(8, mixer.VoiceCount);
        Assert.Equal(8, voices.Count(v => v.IsPlaying));
        Assert.All(voices[^8..], v => Assert.True(v.IsPlaying)); // the newest stay
    }

    [Fact]
    public void MusicCrossfades()
    {
        var audio = new AudioEngine(useDevice: false);
        var first = audio.PlayMusic(Dc(0.2f, 10f), fade: 0.2f);
        audio.Update(0.5f);
        Assert.Same(first, audio.PlayMusic(first.Clip)); // same clip keeps playing
        var second = audio.PlayMusic(Dc(0.3f, 10f), fade: 0.2f);
        Assert.Equal("Music", second.Bus.Name);
        audio.Update(0.5f);
        Assert.False(first.IsPlaying);
        Assert.True(second.IsPlaying);
        Assert.Same(second, audio.Music);
    }

    [Theory]
    [InlineData(8, false)]
    [InlineData(16, false)]
    [InlineData(24, false)]
    [InlineData(32, false)]
    [InlineData(32, true)]
    public void WavFormatsDecode(int bits, bool isFloat)
    {
        float[] values = [0f, 0.5f, -0.5f, 0.25f, -1f, 0.75f];
        var wav = MakeWav(values, channels: 2, rate: 22050, bits, isFloat);
        var clip = AudioClip.FromWav(wav);
        Assert.Equal(2, clip.Channels);
        Assert.Equal(22050, clip.SampleRate);
        Assert.Equal(3, clip.Frames);
        float tolerance = bits == 8 ? 0.01f : 0.0002f;
        for (int i = 0; i < values.Length; i++) Assert.True(MathF.Abs(values[i] - clip.Samples![i]) <= tolerance, $"sample {i}: {clip.Samples[i]}");
    }

    [Fact]
    public void BrokenFilesAreRejectedClearly()
    {
        Assert.Throws<FormatException>(() => AudioClip.FromWav("not a wav file at all"u8.ToArray()));
        var ogg = Path.Combine(Path.GetTempPath(), $"ephir-{Guid.NewGuid():N}.ogg");
        File.WriteAllBytes(ogg, [1, 2, 3]);
        try
        {
            var e = Assert.Throws<FormatException>(() => AudioClip.Load(ogg));
            Assert.Contains("Ogg Vorbis", e.Message);
        }
        finally { File.Delete(ogg); }
    }

    /// <summary>1.5 s, 44.1 kHz, stereo: 440 Hz at 0.5 on the left, 660 Hz at 0.25 on the right.</summary>
    static string TonesOgg => Path.Combine(AppContext.BaseDirectory, "../../../Data/tones.ogg");

    [Fact]
    public void OggDecodes()
    {
        var clip = AudioClip.Load(TonesOgg);
        Assert.Equal((2, 44100, 66150L), (clip.Channels, clip.SampleRate, clip.Frames));
        double error = 0;
        for (int i = 0; i < clip.Frames; i++)
        {
            error += Math.Pow(clip.Samples![i * 2] - 0.5 * Math.Sin(2 * Math.PI * 440 * i / 44100), 2);
            error += Math.Pow(clip.Samples[i * 2 + 1] - 0.25 * Math.Sin(2 * Math.PI * 660 * i / 44100), 2);
        }
        Assert.True(Math.Sqrt(error / clip.Samples!.Length) < 0.01, $"rms error {Math.Sqrt(error / clip.Samples.Length)}");
    }

    [Fact]
    public void StreamedOggSeeksAndLoopsLikeMemory()
    {
        var memory = AudioClip.Load(TonesOgg);
        using (var reader = SoundReader.Open(TonesOgg))
        {
            var part = new float[3000 * 2];
            foreach (long at in new long[] { 50000, 0, 12345, 1, 66000, 30000, 66150, 5 })
            {
                reader.Seek(at);
                int read = reader.Read(part, 3000);
                Assert.Equal(Math.Min(3000, memory.Frames - at), read);
                for (int i = 0; i < read * 2; i++)
                    Assert.True(MathF.Abs(part[i] - memory.Samples![at * 2 + i]) < 1e-4f, $"from {at}, sample {i}: {part[i]} vs {memory.Samples[at * 2 + i]}");
            }
        }
        float[] Mix(AudioClip clip)
        {
            var mixer = new AudioMixer();
            var v = mixer.Play(clip);
            v.Loop = true;
            v.Pitch = 1.3f;
            var all = new float[1024 * 280]; // three seconds: wraps around the loop twice
            for (int at = 0; at < all.Length; at += 1024) mixer.Render(all.AsSpan(at, 1024));
            return all;
        }
        var a = Mix(memory);
        var b = Mix(AudioClip.Load(TonesOgg, stream: true));
        for (int i = 0; i < a.Length; i++) Assert.True(MathF.Abs(a[i] - b[i]) < 1e-4f, $"sample {i}: {a[i]} vs {b[i]}");
    }

    [Fact]
    public void JumpingAroundLongOggIsExactAndSkipsAhead()
    {
        var path = Path.Combine(AppContext.BaseDirectory, "../../../../../samples/Ephir.Sandbox/Assets/Sounds/music_town.ogg");
        var memory = AudioClip.Load(path);
        int channels = memory.Channels;
        using var reader = SoundReader.Open(path);
        var part = new float[2000 * channels];
        var rnd = new Random(7);
        var targets = Enumerable.Range(0, 60).Select(_ => rnd.NextInt64(memory.Frames)).Append(memory.Frames - 100).Append(memory.Frames - 1).Append(0);
        foreach (long at in targets)
        {
            reader.Seek(at);
            int read = reader.Read(part, 2000);
            Assert.Equal(Math.Min(2000, memory.Frames - at), read);
            for (int i = 0; i < read * channels; i++)
                Assert.True(MathF.Abs(part[i] - memory.Samples![at * channels + i]) < 1e-4f, $"from {at}, sample {i}: {part[i]} vs {memory.Samples[at * channels + i]}");
        }

        // The index brings the decoder close: at most a couple of seconds are left to skip.
        using var file = File.OpenRead(path);
        var pages = OggPages.Read(file)!;
        long target = memory.Frames * 3 / 4;
        var start = pages.Before(file, target);
        Assert.NotNull(start);
        Assert.InRange(target - start.Value.FirstFrame, 0, memory.SampleRate * 2);
    }

    [Fact]
    public void StreamingSoundsLikeMemory()
    {
        var rnd = new Random(4);
        var samples = new float[30000 * 2];
        for (int i = 0; i < samples.Length; i++) samples[i] = (float)Math.Round(rnd.NextDouble() * 2 - 1, 3);
        var path = Path.Combine(Path.GetTempPath(), $"ephir-{Guid.NewGuid():N}.wav");
        AudioClip.WriteWav(path, samples, 2, 44100);
        try
        {
            var memory = AudioClip.Load(path);
            var streamed = AudioClip.Load(path, stream: true);
            Assert.True(streamed.IsStreamed);
            Assert.Equal(memory.Frames, streamed.Frames);
            float[] Mix(AudioClip clip)
            {
                var mixer = new AudioMixer();
                var v = mixer.Play(clip);
                v.Loop = true;
                v.Pitch = 1.3f;
                var all = new float[1024 * 190]; // two seconds: wraps around the loop
                for (int at = 0; at < all.Length; at += 1024) mixer.Render(all.AsSpan(at, 1024));
                v.Stop();
                mixer.Render(new float[1024 * 16]); // closes the streamed file, so Windows can delete it
                return all;
            }
            var a = Mix(memory);
            var b = Mix(streamed);
            for (int i = 0; i < a.Length; i++) Assert.True(MathF.Abs(a[i] - b[i]) < 1e-5f, $"sample {i}: {a[i]} vs {b[i]}");
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void AudioSourcePlaysFromTheEntityAndStopsWhenDestroyed()
    {
        var dir = Path.Combine(Path.GetTempPath(), $"ephir-audio-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        AudioClip.WriteWav(Path.Combine(dir, "hum.wav"), Enumerable.Repeat(0.3f, 4800).ToArray(), 1, 48000);
        var previousRoot = Assets.Root;
        Assets.Root = dir;
        AudioClips.Forget();
        try
        {
            var audio = new AudioEngine(useDevice: false);
            var scene = new Scene("Audio") { IsPlaying = true, Audio = audio };
            var entity = scene.CreateEntity("Fire");
            entity.Transform.Position = new Vector3(3, 0, 0);
            var source = entity.AddComponent<AudioSource>();
            source.Clip = "hum.wav";
            source.Loop = true;
            scene.Update(new GameTime(0.016f, 0.016, 1, 60));
            Assert.True(source.IsPlaying);
            Assert.True(source.Voice!.Spatial);
            Assert.Equal(new Vector3(3, 0, 0), source.Voice.Position);
            entity.Transform.Position = new Vector3(5, 0, 0);
            scene.Update(new GameTime(0.016f, 0.032, 2, 60));
            Assert.Equal(new Vector3(5, 0, 0), source.Voice!.Position);
            var voice = source.Voice;
            scene.Destroy(entity);
            audio.Update(0.2f);
            Assert.False(voice.IsPlaying);
            Assert.Equal(0, audio.Mixer.VoiceCount);
        }
        finally
        {
            Assets.Root = previousRoot;
            AudioClips.Forget();
            Directory.Delete(dir, true);
        }
    }

    static byte[] MakeWav(float[] values, int channels, int rate, int bits, bool isFloat)
    {
        using var ms = new MemoryStream();
        using var w = new BinaryWriter(ms);
        int bytesPer = bits / 8, dataSize = values.Length * bytesPer;
        w.Write("RIFF"u8); w.Write(36 + dataSize); w.Write("WAVE"u8);
        w.Write("fmt "u8); w.Write(16); w.Write((short)(isFloat ? 3 : 1)); w.Write((short)channels); w.Write(rate);
        w.Write(rate * channels * bytesPer); w.Write((short)(channels * bytesPer)); w.Write((short)bits);
        w.Write("data"u8); w.Write(dataSize);
        foreach (var v in values)
        {
            if (isFloat) { w.Write(v); continue; }
            switch (bits)
            {
                case 8: w.Write((byte)Math.Clamp(Math.Round(v * 127 + 128), 0, 255)); break;
                case 16: w.Write((short)Math.Clamp(Math.Round(v * 32767), short.MinValue, short.MaxValue)); break;
                case 24:
                    int i24 = (int)Math.Clamp(Math.Round(v * 8388607), -8388608, 8388607);
                    w.Write((byte)i24); w.Write((byte)(i24 >> 8)); w.Write((byte)(i24 >> 16)); break;
                case 32: w.Write((int)Math.Clamp(Math.Round(v * 2147483647.0), int.MinValue, int.MaxValue)); break;
            }
        }
        return ms.ToArray();
    }
}
