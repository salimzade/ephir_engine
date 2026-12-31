using System.Diagnostics;
using System.Text;

namespace Ephir.Build;

/// <summary>
/// Opens a project in the editor the way <c>dotnet run</c> would, in two steps: compile it (so compiler errors can be
/// shown), then start it. The editor runs as a program of its own and stays open when whoever started it closes.
/// </summary>
public static class ProjectRunner
{
    /// <summary>Compiles the project with its editor. Throws <see cref="BuildException"/> with the compiler's errors.</summary>
    public static async Task Compile(GameProject project, CancellationToken cancel = default)
    {
        var info = Dotnet(project, "build", project.File, "--nologo", "-v", "quiet", "-nodeReuse:false");
        info.RedirectStandardOutput = info.RedirectStandardError = true;
        info.StandardOutputEncoding = info.StandardErrorEncoding = Encoding.UTF8;
        info.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en"; // messages are searched for "error"

        using var process = new Process { StartInfo = info };
        var lines = new List<string>();
        void Collect(object _, DataReceivedEventArgs e)
        {
            if (e.Data is { Length: > 0 } line) lock (lines) lines.Add(line);
        }
        process.OutputDataReceived += Collect;
        process.ErrorDataReceived += Collect;
        try { process.Start(); }
        catch (System.ComponentModel.Win32Exception) { throw NoSdk(); }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try { await process.WaitForExitAsync(cancel); }
        catch (OperationCanceledException)
        {
            try { process.Kill(entireProcessTree: true); }
            catch (InvalidOperationException) { } // it had just ended
            throw;
        }
        if (process.ExitCode != 0)
            lock (lines) throw new BuildException(GameBuilder.Errors(lines));
    }

    /// <summary>Starts the compiled project with its editor. Its output goes where ours does.</summary>
    public static void Start(GameProject project)
    {
        var info = Dotnet(project, "run", "--no-build", "--project", project.File);
        try { Process.Start(info)?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { throw NoSdk(); }
    }

    static ProcessStartInfo Dotnet(GameProject project, params string[] args)
    {
        var info = new ProcessStartInfo(GameBuilder.DotnetPath()) { WorkingDirectory = project.Folder, UseShellExecute = false };
        foreach (var arg in args) info.ArgumentList.Add(arg);
        // Set by `dotnet run`, which may have started us; they would point the build at the wrong tools.
        foreach (var key in info.Environment.Keys.Where(k => k.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase)).ToList())
            info.Environment.Remove(key);
        return info;
    }

    static BuildException NoSdk() => new("The .NET SDK isn't installed, or `dotnet` isn't on the PATH. Opening a project needs it.");
}
