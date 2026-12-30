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
if (command.ShowHelp)
{
    Console.WriteLine(Command.Help);
    return 0;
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
