using System.Runtime.InteropServices;

namespace Ephir.Audio;

/// <summary>
/// Plays the mixer through OpenAL (OpenAL Soft on Linux and Windows, the system framework on macOS), loaded at run
/// time: one streaming source fed with small buffers from a background thread. No library, no sound: the game runs on.
/// </summary>
internal sealed unsafe class OpenAlOutput : IDisposable
{
    const int AL_FORMAT_STEREO16 = 0x1103, AL_BUFFERS_PROCESSED = 0x1016, AL_SOURCE_STATE = 0x1010, AL_PLAYING = 0x1012;
    const int ALC_FREQUENCY = 0x1007;
    const int BufferCount = 4, BufferFrames = 1024; // about 85 ms queued at 48 kHz

    static readonly string[] LibraryNames =
    [
        "libopenal.so.1", "libopenal.so", "soft_oal.dll", "OpenAL32.dll",
        "/System/Library/Frameworks/OpenAL.framework/OpenAL", "libopenal.dylib", "libopenal.1.dylib",
    ];

    readonly nint _library, _device, _context;
    readonly uint _source;
    readonly uint[] _buffers = new uint[BufferCount];
    readonly AudioMixer _mixer;
    readonly Thread _thread;
    volatile bool _running = true;

    // OpenAL entry points (cdecl everywhere).
    readonly delegate* unmanaged[Cdecl]<byte*, nint> alcOpenDevice;
    readonly delegate* unmanaged[Cdecl]<nint, int*, nint> alcCreateContext;
    readonly delegate* unmanaged[Cdecl]<nint, byte> alcMakeContextCurrent;
    readonly delegate* unmanaged[Cdecl]<nint, void> alcDestroyContext;
    readonly delegate* unmanaged[Cdecl]<nint, byte> alcCloseDevice;
    readonly delegate* unmanaged[Cdecl]<nint, int, byte*> alcGetString;
    readonly delegate* unmanaged[Cdecl]<int, uint*, void> alGenSources, alGenBuffers, alDeleteSources, alDeleteBuffers;
    readonly delegate* unmanaged[Cdecl]<uint, int, void*, int, int, void> alBufferData;
    readonly delegate* unmanaged[Cdecl]<uint, int, uint*, void> alSourceQueueBuffers, alSourceUnqueueBuffers;
    readonly delegate* unmanaged[Cdecl]<uint, int, int*, void> alGetSourcei;
    readonly delegate* unmanaged[Cdecl]<uint, void> alSourcePlay, alSourceStop;

    public string DeviceName { get; } = "default";

    OpenAlOutput(nint library, AudioMixer mixer)
    {
        _library = library;
        _mixer = mixer;
        alcOpenDevice = (delegate* unmanaged[Cdecl]<byte*, nint>)NativeLibrary.GetExport(library, "alcOpenDevice");
        alcCreateContext = (delegate* unmanaged[Cdecl]<nint, int*, nint>)NativeLibrary.GetExport(library, "alcCreateContext");
        alcMakeContextCurrent = (delegate* unmanaged[Cdecl]<nint, byte>)NativeLibrary.GetExport(library, "alcMakeContextCurrent");
        alcDestroyContext = (delegate* unmanaged[Cdecl]<nint, void>)NativeLibrary.GetExport(library, "alcDestroyContext");
        alcCloseDevice = (delegate* unmanaged[Cdecl]<nint, byte>)NativeLibrary.GetExport(library, "alcCloseDevice");
        alcGetString = (delegate* unmanaged[Cdecl]<nint, int, byte*>)NativeLibrary.GetExport(library, "alcGetString");
        alGenSources = (delegate* unmanaged[Cdecl]<int, uint*, void>)NativeLibrary.GetExport(library, "alGenSources");
        alGenBuffers = (delegate* unmanaged[Cdecl]<int, uint*, void>)NativeLibrary.GetExport(library, "alGenBuffers");
        alDeleteSources = (delegate* unmanaged[Cdecl]<int, uint*, void>)NativeLibrary.GetExport(library, "alDeleteSources");
        alDeleteBuffers = (delegate* unmanaged[Cdecl]<int, uint*, void>)NativeLibrary.GetExport(library, "alDeleteBuffers");
        alBufferData = (delegate* unmanaged[Cdecl]<uint, int, void*, int, int, void>)NativeLibrary.GetExport(library, "alBufferData");
        alSourceQueueBuffers = (delegate* unmanaged[Cdecl]<uint, int, uint*, void>)NativeLibrary.GetExport(library, "alSourceQueueBuffers");
        alSourceUnqueueBuffers = (delegate* unmanaged[Cdecl]<uint, int, uint*, void>)NativeLibrary.GetExport(library, "alSourceUnqueueBuffers");
        alGetSourcei = (delegate* unmanaged[Cdecl]<uint, int, int*, void>)NativeLibrary.GetExport(library, "alGetSourcei");
        alSourcePlay = (delegate* unmanaged[Cdecl]<uint, void>)NativeLibrary.GetExport(library, "alSourcePlay");
        alSourceStop = (delegate* unmanaged[Cdecl]<uint, void>)NativeLibrary.GetExport(library, "alSourceStop");

        _device = alcOpenDevice(null);
        if (_device == 0) throw new InvalidOperationException("no audio device");
        int* attributes = stackalloc int[] { ALC_FREQUENCY, AudioMixer.SampleRate, 0 };
        _context = alcCreateContext(_device, attributes);
        if (_context == 0 || alcMakeContextCurrent(_context) == 0)
        {
            alcCloseDevice(_device);
            throw new InvalidOperationException("could not create an audio context");
        }
        const int ALC_DEVICE_SPECIFIER = 0x1005;
        var name = alcGetString(_device, ALC_DEVICE_SPECIFIER);
        if (name is not null) DeviceName = Marshal.PtrToStringUTF8((nint)name) ?? DeviceName;

        uint source;
        alGenSources(1, &source);
        _source = source;
        fixed (uint* b = _buffers) alGenBuffers(BufferCount, b);
        var pcm = new short[BufferFrames * 2];
        var mix = new float[BufferFrames * 2];
        foreach (var buffer in _buffers) Fill(buffer, mix, pcm);
        fixed (uint* b = _buffers) alSourceQueueBuffers(_source, BufferCount, b);
        alSourcePlay(_source);

        _thread = new Thread(Run) { IsBackground = true, Name = "Ephir audio", Priority = ThreadPriority.AboveNormal };
        _thread.Start();
    }

    /// <summary>Opens the default device, or returns null (with the reason) when there's no OpenAL or no device.</summary>
    public static OpenAlOutput? TryCreate(AudioMixer mixer, out string? error)
    {
        error = null;
        nint library = 0;
        foreach (var name in LibraryNames)
            if (NativeLibrary.TryLoad(name, typeof(OpenAlOutput).Assembly, null, out library)) break;
        if (library == 0)
        {
            error = "OpenAL not found (install OpenAL Soft: libopenal1 on Linux, soft_oal.dll / OpenAL32.dll on Windows)";
            return null;
        }
        try
        {
            return new OpenAlOutput(library, mixer);
        }
        catch (Exception e) when (e is InvalidOperationException or EntryPointNotFoundException)
        {
            error = e.Message;
            NativeLibrary.Free(library);
            return null;
        }
    }

    void Fill(uint buffer, float[] mix, short[] pcm)
    {
        _mixer.Render(mix);
        for (int i = 0; i < mix.Length; i++) pcm[i] = (short)Math.Clamp((int)(mix[i] * 32767f), -32768, 32767);
        fixed (short* p = pcm) alBufferData(buffer, AL_FORMAT_STEREO16, p, pcm.Length * 2, AudioMixer.SampleRate);
    }

    void Run()
    {
        var pcm = new short[BufferFrames * 2];
        var mix = new float[BufferFrames * 2];
        while (_running)
        {
            int processed;
            alGetSourcei(_source, AL_BUFFERS_PROCESSED, &processed);
            while (processed-- > 0)
            {
                uint buffer;
                alSourceUnqueueBuffers(_source, 1, &buffer);
                try { Fill(buffer, mix, pcm); }
                catch (Exception e) { Log.Error($"Audio mixing failed: {e.Message}"); Array.Clear(pcm); }
                alSourceQueueBuffers(_source, 1, &buffer);
            }
            int state;
            alGetSourcei(_source, AL_SOURCE_STATE, &state);
            if (state != AL_PLAYING) alSourcePlay(_source); // ran dry (a long frame): start again
            Thread.Sleep(4);
        }
    }

    public void Dispose()
    {
        _running = false;
        _thread.Join(500);
        alSourceStop(_source);
        uint source = _source;
        alDeleteSources(1, &source);
        fixed (uint* b = _buffers) alDeleteBuffers(BufferCount, b);
        alcMakeContextCurrent(0);
        alcDestroyContext(_context);
        alcCloseDevice(_device);
        NativeLibrary.Free(_library);
    }
}
