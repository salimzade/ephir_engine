using System.Runtime.InteropServices;

namespace Ephir.Build;

/// <summary>
/// Microsoft's C++ runtime. GLFW, wgpu-native and OpenAL Soft need it on Windows, where many computers have it but a
/// fresh one doesn't. Its files may be shipped next to a program.
/// </summary>
static class VisualCppRuntime
{
    public static readonly string[] Files = ["vcruntime140.dll", "vcruntime140_1.dll", "msvcp140.dll"];

    public const string Missing = "Microsoft's C++ runtime isn't in the game, because this computer doesn't have it. " +
        "The game won't start on a Windows without it: build on Windows, or tell players to install https://aka.ms/vs/17/release/vc_redist.x64.exe";

    /// <summary>Puts the runtime (x64) next to the game. False when this computer doesn't have it.</summary>
    public static bool CopyTo(string folder)
    {
        if (!OperatingSystem.IsWindows() || RuntimeInformation.OSArchitecture != Architecture.X64) return false;
        if (Folders().FirstOrDefault(dir => Files.All(f => File.Exists(Path.Combine(dir, f)))) is not { } source) return false;
        foreach (var f in Files) File.Copy(Path.Combine(source, f), Path.Combine(folder, f), overwrite: true);
        return true;
    }

    /// <summary>Visual Studio's folder of files to ship, newest first, then the installed runtime.</summary>
    static IEnumerable<string> Folders()
    {
        var studio = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "Microsoft Visual Studio");
        foreach (var version in Sub(studio).SelectMany(year => Sub(year)).SelectMany(edition => Sub(Path.Combine(edition, "VC", "Redist", "MSVC")))
                     .OrderByDescending(d => Version.TryParse(Path.GetFileName(d), out var v) ? v : new Version()))
            foreach (var crt in Sub(Path.Combine(version, "x64")).Where(d => d.EndsWith(".CRT", StringComparison.OrdinalIgnoreCase)))
                yield return crt;
        yield return Environment.SystemDirectory;
    }

    static string[] Sub(string folder) => Directory.Exists(folder) ? Directory.GetDirectories(folder) : [];
}
