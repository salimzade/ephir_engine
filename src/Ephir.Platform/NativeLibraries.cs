using System.Runtime.InteropServices;
using Silk.NET.Core.Loader;

namespace Ephir.Platform;

/// <summary>
/// Makes Silk.NET find the native libraries bundled under <c>runtimes/&lt;rid&gt;/native</c>.
/// <para>
/// Silk.NET maps the OS to a runtime identifier with an old lookup table, which fails on newer
/// distros (for example Ubuntu 26.04), so it never looks in the folder that holds GLFW and
/// wgpu-native. This adds a resolver that checks the portable RID folder (e.g. linux-x64) first.
/// </para>
/// </summary>
public static class NativeLibraries
{
    static bool _installed;

    public static void Install()
    {
        if (_installed) return;
        _installed = true;

        var dir = Path.Combine(AppContext.BaseDirectory, "runtimes", PortableRid(), "native");
        if (!Directory.Exists(dir) || PathResolver.Default is not DefaultPathResolver resolver) return;

        var bundled = Directory.GetFiles(dir);
        resolver.Resolvers.Insert(0, name =>
        {
            // Silk may ask for a different version suffix than what is bundled
            // (e.g. libglfw.so.3.3 vs libglfw.so.3), so match on the base name.
            var stem = BaseName(Path.GetFileName(name));
            return bundled.Where(f => BaseName(Path.GetFileName(f)) == stem);
        });
    }

    /// <summary>"libglfw.so.3.3" -> "libglfw", "glfw3.dll" -> "glfw3", "libwgpu_native.dylib" -> "libwgpu_native".</summary>
    static string BaseName(string file)
    {
        foreach (var ext in new[] { ".so", ".dylib", ".dll" })
        {
            int i = file.IndexOf(ext, StringComparison.OrdinalIgnoreCase);
            if (i > 0) return file[..i];
        }
        return file;
    }

    static string PortableRid()
    {
        string os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
        string arch = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "x64",
            Architecture.X86 => "x86",
            Architecture.Arm64 => "arm64",
            Architecture.Arm => "arm",
            var other => other.ToString().ToLowerInvariant(),
        };
        return $"{os}-{arch}";
    }
}
