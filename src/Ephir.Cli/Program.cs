using Ephir;
using Ephir.Build;
using Ephir.Cli;

Console.OutputEncoding = System.Text.Encoding.UTF8;
Command command;
try { command = Command.Parse(args); }
catch (BuildException e)
{
    Console.Error.WriteLine($"{e.Message}\n\n{Command.Help}");
    return 2;
}

switch (command.Verb)
{
    case Verb.Help:
        Console.WriteLine(Command.Help);
        return 0;
    case Verb.Hub:
        return Hub(command.Open);
    case Verb.New:
        return New(command);
    case Verb.Projects:
        return Projects();
}

using var cancel = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true; // stop the compiler first
    cancel.Cancel();
};
try
{
    var project = GameProject.Open(command.Project);
    foreach (var target in command.Targets)
    {
        var output = command.Output is null ? null : command.Targets.Count == 1 ? command.Output : Path.Combine(command.Output, target.Rid);
        var result = await GameBuilder.Build(project,
            new BuildOptions { Target = target, Output = output, Archive = command.Archive, Aot = command.Aot }, Console.WriteLine, cancel.Token);
        Console.WriteLine($"Done in {result.Duration.TotalSeconds:0} s, {result.Size / 1e6:0} MB: {result.Program}");
        if (result.Warning is not null) Console.WriteLine($"Warning: {result.Warning}");
        if (result.Archive is not null) Console.WriteLine($"To hand out: {result.Archive}");
    }
    return 0;
}
catch (BuildException e)
{
    Console.Error.WriteLine($"Build failed.\n{e.Message}");
    return 1;
}
catch (OperationCanceledException)
{
    Console.Error.WriteLine("Build cancelled.");
    return 1;
}

// The Hub is a program of its own (it carries the editor; this command doesn't): from the engine's source when this
// command was built there, else the installed ephir-hub tool. Waits for it, so its messages stay in this terminal.
static int Hub(string? open)
{
    var source = Engine.SourceFolder;
    var info = source is not null
        ? new System.Diagnostics.ProcessStartInfo(GameBuilder.DotnetPath()) { ArgumentList = { "run", "--project", Path.Combine(source, "src", "Ephir.Hub"), "--" } }
        : new System.Diagnostics.ProcessStartInfo("ephir-hub");
    info.UseShellExecute = false;
    if (open is not null)
    {
        info.ArgumentList.Add("--open");
        info.ArgumentList.Add(Path.GetFullPath(open));
    }
    try
    {
        using var process = System.Diagnostics.Process.Start(info)!;
        process.WaitForExit();
        return process.ExitCode;
    }
    catch (System.ComponentModel.Win32Exception)
    {
        Console.Error.WriteLine(source is not null
            ? "The .NET SDK isn't installed, or `dotnet` isn't on the PATH."
            : "The Project Hub isn't installed: dotnet tool install -g Ephir.Hub (or run it from the engine's folder).");
        return 1;
    }
}

static int New(Command command)
{
    var engine = command.Engine ?? EngineSource.Default;
    var folder = Path.GetFullPath(command.Output ?? ProjectTemplate.FolderFor(".", command.Name));
    try
    {
        var project = ProjectTemplate.Create(new NewProject { Name = command.Name, Folder = folder, Engine = engine, Style = command.Style });
        new ProjectList().Touch(project);
        Console.WriteLine($"Made {command.Name} ({command.Style.Title()}) in {project.Folder}");
        Console.WriteLine(engine switch
        {
            EngineSource.Folder f => $"The engine comes from {f.Path}.",
            EngineSource.Packages p => $"The engine comes from its {p.Version} packages.",
            _ => "",
        });
        if (engine is EngineSource.Packages { Version: var version } && !Engine.FeedHas(version))
            Console.WriteLine($"Warning: the local feed ({Engine.PackageFeed}) has no Ephir {version} packages yet. " +
                              "Run `dotnet pack -c Release` in the engine's folder first, or restoring the game fails.");
        var relative = Path.GetRelativePath(Environment.CurrentDirectory, project.Folder);
        Console.WriteLine($"\nOpen it in the editor:\n  cd \"{relative}\"\n  dotnet run");
        return 0;
    }
    catch (BuildException e)
    {
        Console.Error.WriteLine($"The project wasn't made.\n{e.Message}");
        return 1;
    }
}

static int Projects()
{
    var list = new ProjectList();
    if (list.Entries.Count == 0)
    {
        Console.WriteLine("No projects yet. Make one with `ephir new NAME`.");
        return 0;
    }
    foreach (var p in list.Entries)
        Console.WriteLine($"{p.Name,-28} {(p.Exists ? "" : "(missing) ")}{p.Folder}");
    return 0;
}
