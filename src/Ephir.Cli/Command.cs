using Ephir.Build;

namespace Ephir.Cli;

/// <summary>What the command line asks for.</summary>
sealed record Command
{
    public const string Help = """
        ephir build [project] [options]    Build a game that runs without .NET or the editor.

          project             The game's folder or .csproj (default: the current folder)
          -t, --target NAME   windows, linux, macos (Apple silicon), osx-x64 (Intel) or all.
                              Can be repeated. Default: this computer's system
          -o, --output DIR    Where to put it (default: Builds/<target> in the project)
          --archive           Also make a .zip (Windows) or .tar.gz (others) to hand out
          --aot               Compile to machine code ahead of time (experimental; this system only)

        The game's name, version, icon and window come from Assets/Game.json.
        """;

    public string Project { get; private init; } = ".";
    public IReadOnlyList<BuildTarget> Targets { get; private init; } = [];
    public string? Output { get; private init; }
    public bool Archive { get; private init; }
    public bool Aot { get; private init; }
    public bool ShowHelp { get; private init; }

    /// <exception cref="BuildException">The command line makes no sense.</exception>
    public static Command Parse(IReadOnlyList<string> args)
    {
        if (args.Count == 0 || args.Any(a => a is "-h" or "--help" or "help")) return new Command { ShowHelp = true };
        if (args[0] != "build") throw new BuildException($"There is no command \"{args[0]}\".");
        string? project = null, output = null;
        bool archive = false, aot = false;
        var targets = new List<BuildTarget>();
        for (int i = 1; i < args.Count; i++)
        {
            string Value() => ++i < args.Count ? args[i] : throw new BuildException($"{args[i - 1]} needs a value.");
            switch (args[i])
            {
                case "-t" or "--target":
                    var name = Value();
                    if (name == "all") targets.AddRange(BuildTarget.All);
                    else targets.Add(BuildTarget.Find(name) ?? throw new BuildException($"\"{name}\" isn't a target."));
                    break;
                case "-o" or "--output": output = Value(); break;
                case "--archive": archive = true; break;
                case "--aot": aot = true; break;
                case var option when option.StartsWith('-'): throw new BuildException($"There is no option {option}.");
                case var path when project is null: project = path; break;
                default: throw new BuildException($"One project at a time: {project} or {args[i]}?");
            }
        }
        if (targets.Count == 0)
            targets.Add(BuildTarget.Current ?? throw new BuildException("Games can't be built for this computer's system; name one with --target."));
        return new Command { Project = project ?? ".", Output = output, Archive = archive, Aot = aot, Targets = targets.Distinct().ToList() };
    }
}
