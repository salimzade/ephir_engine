using System.Diagnostics;
using System.Formats.Tar;
using System.IO.Compression;
using System.Security;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace Ephir.Build;

/// <summary>What to build and where to.</summary>
public sealed record BuildOptions
{
    public required BuildTarget Target { get; init; }

    /// <summary>The folder for the finished game. Null: <c>Builds/&lt;target&gt;</c> in the project.</summary>
    public string? Output { get; init; }

    /// <summary>
    /// Also make one file to hand out: .zip for Windows, .tar.gz for the others. Builds for Linux and macOS made on
    /// Windows always get one, because Windows can't mark a file as a program.
    /// </summary>
    public bool Archive { get; init; }

    /// <summary>Compile to machine code ahead of time (experimental). Only for the system the build runs on.</summary>
    public bool Aot { get; init; }
}

/// <summary>A finished build.</summary>
/// <param name="Folder">The folder players need.</param>
/// <param name="Program">What to start in it.</param>
/// <param name="Archive">The same as one file, or null.</param>
/// <param name="Size">Bytes in the folder.</param>
/// <param name="Duration">How long it took.</param>
/// <param name="Warning">Something players may run into, or null.</param>
public sealed record BuildResult(string Folder, string Program, string? Archive, long Size, TimeSpan Duration, string? Warning = null);

/// <summary>
/// Builds a game for players: publishes it with .NET included and the editor left out, then packs its assets.
/// The output folder is only touched at the end, so a failed build leaves the previous one alone.
/// </summary>
public static partial class GameBuilder
{
    /// <param name="project">The game.</param>
    /// <param name="options">What to build.</param>
    /// <param name="progress">Gets a line for each step.</param>
    /// <param name="cancel">Stops the build.</param>
    /// <exception cref="BuildException">The build failed; the message says why.</exception>
    public static async Task<BuildResult> Build(GameProject project, BuildOptions options, Action<string>? progress = null, CancellationToken cancel = default)
    {
        var watch = Stopwatch.StartNew();
        var target = options.Target;
        var settings = project.ReadSettings();
        var output = Path.GetFullPath(options.Output ?? Path.Combine(project.BuildsFolder, target.Rid));
        var work = Path.Combine(project.WorkFolder, target.Rid + (options.Aot ? "-aot" : ""));
        var manifest = ManifestOf(project, output);
        Check(project, options, settings, output, manifest);

        var staging = Path.Combine(work, "game");
        if (Directory.Exists(staging)) Directory.Delete(staging, recursive: true);
        Directory.CreateDirectory(staging);

        var file = ProgramName(settings.Name, target);
        // macOS wants a folder of a given shape, which it shows as one program.
        var bundle = target.IsMac ? Path.Combine(staging, file + ".app", "Contents") : null;
        var programs = bundle is null ? staging : Path.Combine(bundle, "MacOS");
        Directory.CreateDirectory(programs);

        string? ico = null;
        if (settings.Icon.Length > 0)
        {
            var image = IconFile.Read(Path.Combine(project.AssetsFolder, settings.Icon));
            if (target.IsWindows) await File.WriteAllBytesAsync(ico = Path.Combine(work, "icon.ico"), IconFile.Ico(image), cancel);
            if (bundle is not null)
            {
                Directory.CreateDirectory(Path.Combine(bundle, "Resources"));
                await File.WriteAllBytesAsync(Path.Combine(bundle, "Resources", "icon.icns"), IconFile.Icns(image), cancel);
            }
        }
        if (bundle is not null) await File.WriteAllTextAsync(Path.Combine(bundle, "Info.plist"), InfoPlist(settings, file), cancel);

        progress?.Invoke($"Compiling {settings.Name} for {target.Name}…");
        await Publish(project, options, settings, file, ico, Path.Combine(work, "artifacts"), programs, cancel);
        var program = Path.Combine(programs, target.IsWindows ? file + ".exe" : file);
        if (!File.Exists(program)) throw new BuildException($"The compiler finished without making {Path.GetFileName(program)}.");

        // Debug information of native libraries, bigger than the game itself.
        foreach (var symbols in Directory.EnumerateFiles(programs, "*", SearchOption.AllDirectories)
                     .Where(f => Path.GetExtension(f) is ".pdb" or ".dbg" or ".dwarf").ToList()) File.Delete(symbols);

        string? warning = target.IsWindows && !VisualCppRuntime.CopyTo(programs) ? VisualCppRuntime.Missing : null;

        progress?.Invoke("Importing textures…");
        var packed = project.PackedFiles().ToList();
        packed.AddRange(await Task.Run(() => ImportTextures(project, packed, Path.Combine(work, "imported"), cancel), cancel));

        progress?.Invoke("Packing assets…");
        try { AssetPack.Create(Path.Combine(programs, AssetPack.FileName), packed); }
        catch (InvalidDataException e) { throw new BuildException(e.Message); }
        cancel.ThrowIfCancellationRequested();

        progress?.Invoke("Copying the game…");
        var files = Install(staging, output, manifest);
        string? archive = null;
        if (options.Archive || OperatingSystem.IsWindows() && !target.IsWindows)
        {
            progress?.Invoke("Making the archive…");
            var archiveFile = $"{Path.TrimEndingDirectorySeparator(output)}{(target.IsWindows ? ".zip" : ".tar.gz")}";
            await Task.Run(() => WriteArchive(archiveFile, output, files, file, target), cancel);
            archive = archiveFile;
        }
        return new BuildResult(output, Path.Combine(output, Path.GetRelativePath(staging, program)), archive,
            files.Sum(f => new FileInfo(Path.Combine(output, f)).Length), watch.Elapsed, warning);
    }

    /// <summary>
    /// Textures whose import settings change them (smaller, mipmaps, compressed), and the big ones inside models, go into the
    /// pack ready for the GPU, so the game doesn't import them at start. Uses the editor's cache when it's up to date.
    /// </summary>
    internal static List<(string Path, string Source)> ImportTextures(GameProject project, IEnumerable<(string Path, string Source)> files,
        string folder, CancellationToken cancel = default)
    {
        var result = new List<(string, string)>();
        using var root = Assets.UseRoot(project.AssetsFolder);
        Directory.CreateDirectory(folder);
        foreach (var (path, _) in files)
        {
            cancel.ThrowIfCancellationRequested();
            var extension = Path.GetExtension(path).ToLowerInvariant();
            if (extension is not (".png" or ".jpg" or ".jpeg" or ".bmp" or ".tga" or ".gif" or ".glb" or ".gltf")) continue;
            if (AssetDatabase.IdOf(path) is not { } id) continue;
            if (extension is ".glb" or ".gltf")
            {
                try
                {
                    foreach (var (packedPath, image) in Graphics.ModelTextures.ForPack(path, id))
                    {
                        var imported = Path.Combine(folder, Path.GetFileName(packedPath));
                        File.WriteAllBytes(imported, image);
                        result.Add((packedPath, imported));
                    }
                }
                // The editor shows a broken model as a magenta cube; the game does the same instead of not being built.
                catch (Exception e) when (e is not OperationCanceledException) { Log.Warn($"{path}: its textures could not be imported: {e.Message}"); }
                continue;
            }
            byte[]? bytes;
            try { bytes = TextureImporter.ForPack(path); }
            catch (Exception e) when (e is InvalidOperationException or IOException or ArgumentException)
            {
                throw new BuildException($"{path} could not be imported: {e.Message}");
            }
            if (bytes is null) continue;
            var file = Path.Combine(folder, $"{id:N}.etex");
            File.WriteAllBytes(file, bytes);
            result.Add((TextureImporter.PackedPath(id), file));
        }
        return result;
    }

    /// <summary>Finds mistakes before the slow part.</summary>
    internal static void Check(GameProject project, BuildOptions options, GameSettings settings, string output, string manifest)
    {
        if (options.Aot && options.Target != BuildTarget.Current)
            throw new BuildException($"Ahead-of-time compilation only works for the system it runs on. Build for {options.Target.Name} there, or without it.");
        if (settings.Icon.Length > 0 && !File.Exists(Path.Combine(project.AssetsFolder, settings.Icon)))
            throw new BuildException($"The icon {settings.Icon} doesn't exist in Assets.");
        if (!File.Exists(Path.Combine(project.AssetsFolder, settings.StartScene)))
            throw new BuildException($"The start scene {settings.StartScene} doesn't exist in Assets.");
        if (!VersionPattern().IsMatch(settings.Version))
            throw new BuildException($"\"{settings.Version}\" isn't a version. Use numbers such as 1.0.0.");
        var assets = Path.GetFullPath(project.AssetsFolder);
        if (IsInside(output, assets) || IsInside(project.Folder, output))
            throw new BuildException($"The game can't be built into {output}: choose a folder of its own.");
        // Never mix a game into a folder with something else in it.
        if (Directory.Exists(output) && Directory.EnumerateFileSystemEntries(output).Any() && InstalledFiles(output, manifest) is null)
            throw new BuildException($"{output} has files that aren't from an earlier build. Empty it or choose another folder.");
    }

    static bool IsInside(string path, string folder)
    {
        var relative = Path.GetRelativePath(folder, path);
        return relative == "." || !Path.IsPathRooted(relative) && relative.Split('/', '\\')[0] != "..";
    }

    [GeneratedRegex(@"^\d+(\.\d+){0,3}(-[0-9A-Za-z.-]+)?$")]
    private static partial Regex VersionPattern();

    /// <summary>The program's file name: the game's name without characters files can't have (and spaces, on Linux).</summary>
    internal static string ProgramName(string game, BuildTarget target)
    {
        // The same on every system, so a game built on Linux for Windows gets a name Windows allows.
        var name = string.Concat(game.Where(c => c >= ' ' && !"<>:\"/\\|?*".Contains(c))).Trim().TrimEnd('.');
        if (!target.IsWindows && !target.IsMac) name = name.Replace(' ', '-');
        return name.Length > 0 ? name : "Game";
    }

    // ---------------------------------------------------------------- compiling

    static async Task Publish(GameProject project, BuildOptions options, GameSettings settings, string file, string? icon,
        string artifacts, string output, CancellationToken cancel)
    {
        var info = new ProcessStartInfo(DotnetPath())
        {
            WorkingDirectory = project.Folder,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
        };
        foreach (var arg in (string[])["publish", project.File, "-c", "Release", "-r", options.Target.Rid, "--self-contained", "true",
            "--artifacts-path", artifacts, "-o", output, "--nologo", "-v", "quiet", "-nodeReuse:false"]) info.ArgumentList.Add(arg);
        void Property(string name, string value) => info.ArgumentList.Add($"-p:{name}={Escape(value)}");
        Property("EphirEditor", "false");
        Property("EphirGameName", settings.Name);
        Property("EphirGameFile", file);
        Property("EphirGameVersion", settings.Version);
        if (icon is not null) Property("EphirGameIcon", icon);
        if (options.Aot) Property("EphirAot", "true");
        // Nothing about the developer's computer or repository ends up in the game.
        Property("DebugType", "none");
        Property("DebugSymbols", "false");
        Property("IncludeSourceRevisionInInformationalVersion", "false");
        // Set by `dotnet run`, which may have started us; they would point the build at the wrong tools.
        foreach (var key in info.Environment.Keys.Where(k => k.StartsWith("MSBUILD", StringComparison.OrdinalIgnoreCase)).ToList()) info.Environment.Remove(key);
        info.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en"; // messages are searched for "error"
        if (options.Aot && OperatingSystem.IsWindows())
        {
            // The linker is found with vswhere, which Visual Studio installs but doesn't put on the PATH.
            var installer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "Microsoft Visual Studio", "Installer");
            info.Environment["PATH"] = $"{installer};{Environment.GetEnvironmentVariable("PATH")}";
        }

        using var process = new Process { StartInfo = info };
        var lines = new List<string>();
        void Collect(object _, DataReceivedEventArgs e)
        {
            if (e.Data is { Length: > 0 } line) lock (lines) lines.Add(line);
        }
        process.OutputDataReceived += Collect;
        process.ErrorDataReceived += Collect;
        try { process.Start(); }
        catch (System.ComponentModel.Win32Exception) { throw new BuildException("The .NET SDK isn't installed, or `dotnet` isn't on the PATH. Building a game needs it (playing one doesn't)."); }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        try { await process.WaitForExitAsync(cancel); }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
            }
            catch (InvalidOperationException) { } // it ended by itself just now
            throw;
        }
        if (process.ExitCode != 0) throw new BuildException(Errors(lines));
    }

    /// <summary>The compiler's errors, each once and without the project it came from; or its last lines when there are none.</summary>
    internal static string Errors(IReadOnlyList<string> lines)
    {
        var errors = lines.Where(l => ErrorLine().IsMatch(l)).Select(l => ProjectSuffix().Replace(l, "").Trim()).Distinct().ToList();
        if (errors.Count == 0) errors = lines.TakeLast(10).ToList();
        const int most = 20;
        var text = string.Join('\n', errors.Take(most));
        if (errors.Count > most) text += $"\n… and {errors.Count - most} more";
        return text.Length > 0 ? text : "The compiler failed without saying why.";
    }

    [GeneratedRegex(@"\berror\b[^:]*:")]
    private static partial Regex ErrorLine();

    [GeneratedRegex(@"\s*\[[^\[\]]+proj(::[^\]]*)?\]\s*$")]
    private static partial Regex ProjectSuffix();

    /// <summary>The characters MSBuild gives a meaning in property values.</summary>
    internal static string Escape(string value)
    {
        var text = new StringBuilder();
        foreach (var c in value)
            if ("%$@'();,?*\"".Contains(c)) text.Append($"%{(int)c:X2}");
            else text.Append(c);
        return text.ToString();
    }

    /// <summary>The dotnet program that runs us, or the one on the PATH.</summary>
    public static string DotnetPath() =>
        Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } path && File.Exists(path) ? path : "dotnet";

    // ---------------------------------------------------------------- output

    /// <summary>Where the list of a build's files is kept: one for each output folder.</summary>
    internal static string ManifestOf(GameProject project, string output)
    {
        if (OperatingSystem.IsWindows()) output = output.ToLowerInvariant(); // C:\ and c:\ are the same
        var hash = Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(output)))[..16];
        return Path.Combine(project.WorkFolder, $"{hash}.files");
    }

    /// <summary>The files an earlier build put into <paramref name="output"/> (relative), or null when none did.</summary>
    static List<string>? InstalledFiles(string output, string manifest)
    {
        if (!File.Exists(manifest)) return null;
        var lines = File.ReadAllLines(manifest);
        return lines.Length > 0 && string.Equals(lines[0], output, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal) ? lines[1..].ToList() : null;
    }

    /// <summary>Replaces the previous build with the new one. Files that aren't from a build stay. Returns the files, relative.</summary>
    internal static List<string> Install(string staging, string output, string manifest)
    {
        var files = Directory.EnumerateFiles(staging, "*", SearchOption.AllDirectories)
            .Select(f => Path.GetRelativePath(staging, f)).Order(StringComparer.Ordinal).ToList();
        var old = InstalledFiles(output, manifest) ?? [];
        try
        {
            Directory.CreateDirectory(output);
            // Written first, with both lists: if copying stops half way, the next build still knows its files.
            File.WriteAllLines(manifest, [output, .. files.Union(old)]);
            foreach (var f in files)
            {
                var to = Path.Combine(output, f);
                Directory.CreateDirectory(Path.GetDirectoryName(to)!);
                File.Move(Path.Combine(staging, f), to, overwrite: true);
            }
            foreach (var f in old.Except(files))
            {
                var path = Path.Combine(output, f);
                File.Delete(path);
                for (var dir = Path.GetDirectoryName(path)!; dir.Length > output.Length && Directory.Exists(dir) && !Directory.EnumerateFileSystemEntries(dir).Any(); dir = Path.GetDirectoryName(dir)!)
                    Directory.Delete(dir);
            }
            File.WriteAllLines(manifest, [output, .. files]);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            throw new BuildException($"The game can't be written to {output}: {e.Message} Is it still running?");
        }
        return files;
    }

    /// <summary>One file with the game in a folder of its name, with the program marked as one.</summary>
    static void WriteArchive(string archive, string output, List<string> files, string name, BuildTarget target)
    {
        using var stream = File.Create(archive);
        if (target.IsWindows)
        {
            using var zip = new ZipArchive(stream, ZipArchiveMode.Create);
            foreach (var f in files) zip.CreateEntryFromFile(Path.Combine(output, f), $"{name}/{f.Replace('\\', '/')}");
            return;
        }
        const UnixFileMode read = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead | UnixFileMode.OtherRead;
        const UnixFileMode run = read | UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
        using var gzip = new GZipStream(stream, CompressionLevel.Optimal);
        using var tar = new TarWriter(gzip, TarEntryFormat.Pax);
        foreach (var f in files)
        {
            using var data = File.OpenRead(Path.Combine(output, f));
            // A .app already is a folder of its own.
            var path = f.Replace('\\', '/');
            tar.WriteEntry(new PaxTarEntry(TarEntryType.RegularFile, target.IsMac ? path : $"{name}/{path}")
            {
                DataStream = data,
                Mode = Path.GetFileName(f) == name ? run : read,
            });
        }
    }

    static string InfoPlist(GameSettings settings, string file)
    {
        var id = string.Concat(settings.Name.ToLowerInvariant().Where(char.IsAsciiLetterOrDigit));
        string X(string s) => SecurityElement.Escape(s);
        return $"""
            <?xml version="1.0" encoding="UTF-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
            <dict>
                <key>CFBundleName</key><string>{X(settings.Name)}</string>
                <key>CFBundleDisplayName</key><string>{X(settings.Name)}</string>
                <key>CFBundleIdentifier</key><string>game.ephir.{(id.Length > 0 ? id : "game")}</string>
                <key>CFBundleExecutable</key><string>{X(file)}</string>
                <key>CFBundleShortVersionString</key><string>{X(settings.Version)}</string>
                <key>CFBundleVersion</key><string>{X(settings.Version)}</string>
                <key>CFBundlePackageType</key><string>APPL</string>
                <key>CFBundleIconFile</key><string>icon</string>
                <key>NSHighResolutionCapable</key><true/>
            </dict>
            </plist>

            """;
    }
}
