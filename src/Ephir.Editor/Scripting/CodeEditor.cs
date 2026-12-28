using System.ComponentModel;
using System.Diagnostics;
using Ephir.Editor.Panels;

namespace Ephir.Editor.Scripting;

/// <summary>Opens source files in the user's code editor (VS Code, VSCodium, Rider), at a line when possible.</summary>
static class CodeEditor
{
    /// <summary>The game's project folder (the folder that holds Assets and a .csproj), so the editor gets IntelliSense.</summary>
    static string? ProjectFolder()
    {
        var parent = Directory.GetParent(Assets.Root)?.FullName;
        return parent is not null && Directory.EnumerateFiles(parent, "*.csproj").Any() ? parent : null;
    }

    public static void Open(string file, int line = 1)
    {
        var project = ProjectFolder();
        foreach (var vsCode in new[] { "code", "codium", "code-insiders" })
        {
            List<string> args = project is null ? [] : [project];
            args.AddRange(["-g", $"{file}:{Math.Max(1, line)}"]);
            if (TryStart(vsCode, args)) return;
        }
        if (TryStart("rider", ["--line", Math.Max(1, line).ToString(), file])) return;
        AssetBrowser.OpenExternally(file);
    }

    static bool TryStart(string command, List<string> args)
    {
        var exe = FindOnPath(command);
        if (exe is null) return false;
        try
        {
            var info = new ProcessStartInfo(exe) { UseShellExecute = false };
            foreach (var a in args) info.ArgumentList.Add(a);
            Process.Start(info)?.Dispose();
            return true;
        }
        catch (Win32Exception) { return false; }
    }

    static string? FindOnPath(string command)
    {
        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        string[] exts = OperatingSystem.IsWindows() ? [".cmd", ".exe", ".bat"] : [""];
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        foreach (var ext in exts)
        {
            var candidate = Path.Combine(dir, command + ext);
            if (File.Exists(candidate)) return candidate;
        }
        return null;
    }
}
