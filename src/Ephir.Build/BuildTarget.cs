using System.Runtime.InteropServices;

namespace Ephir.Build;

/// <summary>A system a game can be built for.</summary>
/// <param name="Rid">.NET's name for it, such as "linux-x64".</param>
/// <param name="Name">For people: "Linux".</param>
public sealed record BuildTarget(string Rid, string Name)
{
    // Only systems that every native library of the engine exists for.
    public static readonly IReadOnlyList<BuildTarget> All =
    [
        new("win-x64", "Windows"),
        new("linux-x64", "Linux"),
        new("osx-arm64", "macOS (Apple silicon)"),
        new("osx-x64", "macOS (Intel)"),
    ];

    public bool IsWindows => Rid.StartsWith("win-", StringComparison.Ordinal);
    public bool IsMac => Rid.StartsWith("osx-", StringComparison.Ordinal);

    /// <summary>The system this program runs on, or null when games can't be built for it.</summary>
    public static BuildTarget? Current
    {
        get
        {
            var os = OperatingSystem.IsWindows() ? "win" : OperatingSystem.IsMacOS() ? "osx" : "linux";
            return Find($"{os}-{RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant()}");
        }
    }

    /// <summary>A target by its RID, or by a short name: windows, linux, macos. Null when there is none.</summary>
    public static BuildTarget? Find(string name)
    {
        var rid = name.ToLowerInvariant() switch
        {
            "windows" or "win" => "win-x64",
            "linux" => "linux-x64",
            "macos" or "mac" or "osx" => "osx-arm64",
            var other => other,
        };
        return All.FirstOrDefault(t => t.Rid == rid);
    }
}
