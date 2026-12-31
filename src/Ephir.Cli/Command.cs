using Ephir.Build;

namespace Ephir.Cli;

enum Verb { Help, Hub, Build, New, Projects }

/// <summary>What the command line asks for.</summary>
sealed record Command
{
    public const string Help = """
        ephir [hub] [project]              Open the Project Hub: the list of projects, making new ones, opening them.

          project             Open this game's folder or .csproj in the editor at once

        ephir new NAME [options]           Make a new game in a folder of its own, outside the engine.

          NAME                The game's name ("Castle Keeper"); the code's names are made from it
          -o, --output DIR    The project's folder (default: the name without spaces, in the current folder)
          -s, --style STYLE   What its scenes start as: side (2D side view, the default), top (2D top-down),
                              iso (isometric) or 3d. Only the camera and gravity; change them any time
          --engine DIR        Use the engine from its source folder (default when this command runs from one)
          --package [VER]     Use the engine's NuGet packages, of this version (default: this engine's version)

        ephir build [project] [options]    Build a game that runs without .NET or the editor.

          project             The game's folder or .csproj (default: the current folder)
          -t, --target NAME   windows, linux, macos (Apple silicon), osx-x64 (Intel) or all.
                              Can be repeated. Default: this computer's system
          -o, --output DIR    Where to put it (default: Builds/<target> in the project)
          --archive           Also make a .zip (Windows) or .tar.gz (others) to hand out
          --aot               Compile to machine code ahead of time (experimental; this system only)

        ephir projects                     List the projects the Project Hub knows, last opened first.

        The game's name, version, icon and window come from Assets/Game.json.
        Open a game in the editor from the Project Hub, or with `dotnet run` in its folder.
        """;

    public Verb Verb { get; private init; }
    public bool ShowHelp => Verb == Verb.Help;

    // build, hub (null: no project to open)
    public string? Open { get; private init; }
    public string Project { get; private init; } = ".";
    public IReadOnlyList<BuildTarget> Targets { get; private init; } = [];
    public string? Output { get; private init; }
    public bool Archive { get; private init; }
    public bool Aot { get; private init; }

    // new
    public string Name { get; private init; } = "";
    /// <summary>How the new game gets the engine; null for the default.</summary>
    public EngineSource? Engine { get; private init; }
    public GameStyle Style { get; private init; } = GameStyle.SideView;

    /// <exception cref="BuildException">The command line makes no sense.</exception>
    public static Command Parse(IReadOnlyList<string> args)
    {
        if (args.Count == 0) return new Command { Verb = Verb.Hub };
        if (args.Any(a => a is "-h" or "--help" or "help")) return new Command { Verb = Verb.Help };
        return args[0] switch
        {
            "hub" when args.Count == 1 => new Command { Verb = Verb.Hub },
            "hub" when args.Count == 2 && !args[1].StartsWith('-') => new Command { Verb = Verb.Hub, Open = args[1] },
            "hub" => throw new BuildException("ephir hub takes one project at most."),
            "build" => ParseBuild(args),
            "new" => ParseNew(args),
            "projects" when args.Count == 1 => new Command { Verb = Verb.Projects },
            "projects" => throw new BuildException("ephir projects takes nothing more."),
            _ => throw new BuildException($"There is no command \"{args[0]}\"."),
        };
    }

    static Command ParseBuild(IReadOnlyList<string> args)
    {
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
        return new Command { Verb = Verb.Build, Project = project ?? ".", Output = output, Archive = archive, Aot = aot, Targets = targets.Distinct().ToList() };
    }

    static Command ParseNew(IReadOnlyList<string> args)
    {
        string? name = null, output = null;
        EngineSource? engine = null;
        var style = GameStyle.SideView;
        void SetEngine(EngineSource source) =>
            engine = engine is null ? source : throw new BuildException("Choose one of --engine and --package.");
        for (int i = 1; i < args.Count; i++)
        {
            string Value() => ++i < args.Count ? args[i] : throw new BuildException($"{args[i - 1]} needs a value.");
            switch (args[i])
            {
                case "-o" or "--output": output = Value(); break;
                case "-s" or "--style":
                    var key = Value();
                    style = GameStyles.Parse(key) ?? throw new BuildException($"\"{key}\" isn't a style: side, top, iso or 3d.");
                    break;
                case "--engine": SetEngine(new EngineSource.Folder(Path.GetFullPath(Value()))); break;
                case "--package":
                    // The version is optional: the next word is one when it starts with a digit.
                    bool version = i + 1 < args.Count && args[i + 1].Length > 0 && char.IsAsciiDigit(args[i + 1][0]);
                    SetEngine(new EngineSource.Packages(version ? args[++i] : Build.Engine.Version));
                    break;
                case var option when option.StartsWith('-'): throw new BuildException($"There is no option {option}.");
                case var word when name is null: name = word; break;
                default: throw new BuildException($"One name, in quotes if it has spaces: \"{name} {args[i]}\"?");
            }
        }
        if (name is null) throw new BuildException("Name the game: ephir new \"Castle Keeper\".");
        if (ProjectTemplate.CheckName(name) is { } problem) throw new BuildException(problem);
        return new Command { Verb = Verb.New, Name = name, Output = output, Engine = engine, Style = style };
    }
}
