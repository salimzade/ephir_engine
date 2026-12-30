using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Ephir.Platform;

/// <summary>The motors of one gamepad. GLFW, which reads the pads, can't vibrate them, so this talks to the system.</summary>
internal interface IRumble : IDisposable
{
    /// <summary>Runs the heavy and light motors at 0..1 until told otherwise.</summary>
    void Set(float low, float high);
}

internal static class Rumble
{
    /// <summary>
    /// Finds the motors of a pad from its GLFW identifier. <paramref name="twin"/> counts the pads with the same identifier
    /// before it, to tell two equal pads apart. Null when it can't vibrate here.
    /// </summary>
    public static IRumble? Open(string guid, int twin)
    {
        try
        {
            if (OperatingSystem.IsWindows()) return XInputRumble.Open(guid, twin);
            if (OperatingSystem.IsLinux()) return EvdevRumble.Open(guid, twin);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException)
        {
            Log.Warn($"Gamepad vibration is not available: {e.Message}");
        }
        return null;
    }

    /// <summary>
    /// The bus, vendor, product and version in a GLFW identifier (SDL's format: four little-endian numbers, each followed
    /// by two zero bytes). Null for identifiers made from a name.
    /// </summary>
    internal static (int Bus, int Vendor, int Product, int Version)? Ids(string guid)
    {
        if (guid.Length < 32) return null;
        int Part(int at) => int.TryParse(guid.AsSpan(at + 2, 2).ToString() + guid.Substring(at, 2), NumberStyles.HexNumber,
            CultureInfo.InvariantCulture, out int v) ? v : 0;
        var ids = (Part(0), Part(8), Part(16), Part(24));
        return ids.Item2 == 0 ? null : ids;
    }
}

/// <summary>Xbox-compatible pads on Windows.</summary>
internal sealed class XInputRumble : IRumble
{
    [StructLayout(LayoutKind.Sequential)]
    struct Vibration { public ushort Low, High; }

    [StructLayout(LayoutKind.Sequential)]
    struct State { public uint Packet; public ushort Buttons; public byte LT, RT; public short LX, LY, RX, RY; }

    [DllImport("xinput1_4.dll")] static extern uint XInputSetState(uint user, ref Vibration vibration);
    [DllImport("xinput1_4.dll")] static extern uint XInputGetState(uint user, out State state);

    readonly uint _user;
    XInputRumble(uint user) => _user = user;

    public static XInputRumble? Open(string guid, int twin)
    {
        // GLFW marks XInput pads with "xinput" in hex and lists them in the order of their user numbers.
        if (!guid.StartsWith("78696e707574", StringComparison.OrdinalIgnoreCase)) return null;
        for (uint user = 0; user < 4; user++)
            if (XInputGetState(user, out _) == 0 && twin-- == 0) return new XInputRumble(user);
        return null;
    }

    public void Set(float low, float high)
    {
        var v = new Vibration { Low = (ushort)(low * ushort.MaxValue), High = (ushort)(high * ushort.MaxValue) };
        XInputSetState(_user, ref v);
    }

    public void Dispose() => Set(0, 0);
}

/// <summary>Pads with force feedback on Linux, through their event device.</summary>
internal sealed class EvdevRumble : IRumble
{
    const int EventForceFeedback = 0x15, RumbleEffect = 0x50;
    const ulong UploadEffect = 0x40304580; // EVIOCSFF: _IOW('E', 0x80, struct ff_effect), 48 bytes on 64-bit systems

    /// <summary>struct ff_effect with the rumble member of its union.</summary>
    [StructLayout(LayoutKind.Explicit, Size = 48)]
    internal struct Effect
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(2)] public short Id;
        [FieldOffset(10)] public ushort Length;
        [FieldOffset(16)] public ushort Strong;
        [FieldOffset(18)] public ushort Weak;
    }

    /// <summary>struct input_event on 64-bit systems.</summary>
    [StructLayout(LayoutKind.Sequential)]
    internal struct InputEvent { public long Seconds, Microseconds; public ushort Type, Code; public int Value; }

    [DllImport("libc", EntryPoint = "ioctl", SetLastError = true)] static extern int UploadTo(int fd, ulong request, ref Effect effect);
    [DllImport("libc", EntryPoint = "write", SetLastError = true)] static extern nint Write(int fd, ref InputEvent data, nint length);

    readonly SafeFileHandle _device;
    short _effect = -1;

    EvdevRumble(SafeFileHandle device) => _device = device;

    public static EvdevRumble? Open(string guid, int twin)
    {
        if (!Environment.Is64BitProcess || Rumble.Ids(guid) is not { } ids || FindDevice("/sys/class/input", ids, twin) is not { } name) return null;
        return new EvdevRumble(File.OpenHandle("/dev/input/" + name, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite));
    }

    /// <summary>The event device ("event7") with these ids and force feedback, in the order GLFW lists them.</summary>
    internal static string? FindDevice(string root, (int Bus, int Vendor, int Product, int Version) ids, int twin)
    {
        if (!Directory.Exists(root)) return null;
        foreach (var dir in Directory.GetDirectories(root, "event*").Order(StringComparer.Ordinal))
        {
            int Id(string name)
            {
                var file = Path.Combine(dir, "device", "id", name);
                return File.Exists(file) && int.TryParse(File.ReadAllText(file).Trim(), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int v) ? v : -1;
            }
            if ((Id("bustype"), Id("vendor"), Id("product"), Id("version")) != ids) continue;
            var ff = Path.Combine(dir, "device", "capabilities", "ff");
            // Other parts of the same pad (touchpad, motion sensor) have no force feedback.
            if (!File.Exists(ff) || File.ReadAllText(ff).Trim().Trim('0', ' ').Length == 0) continue;
            if (twin-- == 0) return Path.GetFileName(dir);
        }
        return null;
    }

    public void Set(float low, float high)
    {
        // The longest effect the kernel accepts is 32 s; the pad's own timer stops it earlier.
        var effect = new Effect
        {
            Type = RumbleEffect, Id = _effect, Length = 0x7FFF,
            Strong = (ushort)(low * ushort.MaxValue), Weak = (ushort)(high * ushort.MaxValue),
        };
        if (UploadTo((int)_device.DangerousGetHandle(), UploadEffect, ref effect) < 0) return; // unplugged
        _effect = effect.Id;
        var play = new InputEvent { Type = EventForceFeedback, Code = (ushort)_effect, Value = low > 0 || high > 0 ? 1 : 0 };
        Write((int)_device.DangerousGetHandle(), ref play, Marshal.SizeOf<InputEvent>());
    }

    public void Dispose()
    {
        if (_effect >= 0) Set(0, 0);
        _device.Dispose();
    }
}
