using System.Collections.Immutable;
using System.Diagnostics;
using System.Reflection;
using System.Runtime.Loader;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Emit;

namespace Ephir.Editor.Scripting;

/// <summary>One compile error or warning, with a path relative to the assets folder.</summary>
public sealed record ScriptMessage(string File, int Line, int Column, string Id, string Text, bool IsError)
{
    public override string ToString() => $"{File}({Line},{Column}): {(IsError ? "error" : "warning")} {Id}: {Text}";
}

/// <summary>The outcome of compiling every script file.</summary>
public sealed class ScriptBuild
{
    public bool Success => Image is not null;
    public byte[]? Image { get; init; }
    public byte[]? Symbols { get; init; }
    public IReadOnlyList<ScriptMessage> Messages { get; init; } = [];
    public int FileCount { get; init; }
    public TimeSpan Duration { get; init; }
    /// <summary>Full type name → source file (absolute), for "Edit script".</summary>
    public IReadOnlyDictionary<string, string> Sources { get; init; } = new Dictionary<string, string>();
}

/// <summary>
/// Compiles the C# files under a folder into an in-memory assembly with Roslyn. The assembly can reference
/// everything the running game has loaded (the engine, the game's own code, the .NET libraries).
/// </summary>
public sealed class ScriptCompiler
{
    /// <summary>The name every script assembly gets; a game can grant it access with InternalsVisibleTo("Ephir.Scripts").</summary>
    public const string AssemblyName = "Ephir.Scripts";

    // The same global usings as an SDK project with ImplicitUsings, plus the engine's namespaces.
    static readonly string[] GlobalUsings =
    [
        "System", "System.Collections.Generic", "System.IO", "System.Linq", "System.Threading", "System.Threading.Tasks",
        "System.Numerics", "Ephir", "Ephir.Graphics", "Ephir.Render2D", "Ephir.Scenes", "Ephir.Scenes.Components", "Ephir.Scenes.Rendering", "Ephir.Physics",
    ];

    // Warnings that only add noise for scripts.
    static readonly string[] Quiet = ["CS0436", "CS8933", "CS1701", "CS1702", "CS8019"];

    readonly string _folder;
    readonly string _displayRoot;
    ImmutableArray<MetadataReference> _references;

    public ScriptCompiler(string folder, string displayRoot)
    {
        _folder = Path.GetFullPath(folder);
        _displayRoot = Path.GetFullPath(displayRoot);
    }

    public string Folder => _folder;

    /// <summary>Every .cs file in the folder (sub-folders included, build output excluded).</summary>
    public IEnumerable<string> Files() => !Directory.Exists(_folder) ? [] :
        Directory.EnumerateFiles(_folder, "*.cs", SearchOption.AllDirectories)
            .Where(f => !f.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}") &&
                        !f.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}"))
            .Order(StringComparer.Ordinal);

    /// <summary>Collects reference paths. Call on the main thread before the first <see cref="Compile"/>.</summary>
    public void PrepareReferences()
    {
        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        // .NET itself.
        if (AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") is string tpa)
            foreach (var p in tpa.Split(Path.PathSeparator))
                paths[Path.GetFileNameWithoutExtension(p)] = p;
        // The engine, the game and their packages, as loaded right now (old script assemblies excluded).
        foreach (var a in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (a.IsDynamic || a.IsCollectible || string.IsNullOrEmpty(a.Location)) continue;
            paths[a.GetName().Name!] = a.Location;
        }
        // Libraries next to the game that are not loaded yet.
        foreach (var p in Directory.EnumerateFiles(AppContext.BaseDirectory, "*.dll"))
            paths.TryAdd(Path.GetFileNameWithoutExtension(p), p);
        paths.Remove(AssemblyName);
        _references = [.. paths.Values.Where(IsManaged).Select(p => (MetadataReference)MetadataReference.CreateFromFile(p))];
    }

    static bool IsManaged(string path)
    {
        try { System.Reflection.AssemblyName.GetAssemblyName(path); return true; }
        catch { return false; }
    }

    /// <summary>What <c>dotnet run</c> defines for a game with the editor, so <c>#if</c> means the same after a reload.</summary>
    static readonly string[] Symbols =
    [
        "EPHIR_EDITOR", "DEBUG", "TRACE", "NET", "NETCOREAPP", $"NET{Environment.Version.Major}_0",
        .. Enumerable.Range(5, Environment.Version.Major - 4).Select(v => $"NET{v}_0_OR_GREATER"),
    ];

    /// <summary>Compiles every script. Safe to call from a background thread.</summary>
    public ScriptBuild Compile()
    {
        var watch = Stopwatch.StartNew();
        var parse = new CSharpParseOptions(LanguageVersion.Latest, preprocessorSymbols: Symbols);
        var trees = new List<SyntaxTree>();
        int fileCount = 0;
        foreach (var file in Files())
        {
            string text;
            try { text = File.ReadAllText(file); }
            catch (IOException) { Thread.Sleep(50); text = File.ReadAllText(file); } // the editor may still be writing
            trees.Add(CSharpSyntaxTree.ParseText(text, parse, file, Encoding.UTF8));
            fileCount++;
        }
        var usings = string.Join('\n', GlobalUsings.Select(u => $"global using global::{u};"));
        trees.Add(CSharpSyntaxTree.ParseText(usings, parse, "<global usings>", Encoding.UTF8));

        var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary)
            .WithNullableContextOptions(NullableContextOptions.Enable)
            .WithAllowUnsafe(true)
            .WithOptimizationLevel(OptimizationLevel.Debug)
            .WithConcurrentBuild(true)
            .WithSpecificDiagnosticOptions(Quiet.ToDictionary(id => id, _ => ReportDiagnostic.Suppress));
        // A unique name per build would break InternalsVisibleTo; each build loads into its own context instead.
        var compilation = CSharpCompilation.Create(AssemblyName, trees, _references, options);

        using var pe = new MemoryStream();
        using var pdb = new MemoryStream();
        var result = compilation.Emit(pe, pdb, options: new EmitOptions(debugInformationFormat: DebugInformationFormat.PortablePdb));
        var messages = result.Diagnostics
            .Where(d => d.Severity >= DiagnosticSeverity.Warning)
            .OrderByDescending(d => d.Severity)
            .Select(ToMessage)
            .ToList();

        return new ScriptBuild
        {
            Image = result.Success ? pe.ToArray() : null,
            Symbols = result.Success ? pdb.ToArray() : null,
            Messages = messages,
            FileCount = fileCount,
            Duration = watch.Elapsed,
            Sources = result.Success ? IndexSources(compilation) : new Dictionary<string, string>(),
        };
    }

    ScriptMessage ToMessage(Diagnostic d)
    {
        var span = d.Location.GetMappedLineSpan();
        var file = span.Path is { Length: > 0 } p && Path.IsPathRooted(p) ? Path.GetRelativePath(_displayRoot, p) : span.Path;
        return new ScriptMessage(file, span.StartLinePosition.Line + 1, span.StartLinePosition.Character + 1, d.Id,
            d.GetMessage(), d.Severity == DiagnosticSeverity.Error);
    }

    static Dictionary<string, string> IndexSources(CSharpCompilation compilation)
    {
        var map = new Dictionary<string, string>();
        foreach (var tree in compilation.SyntaxTrees)
        {
            if (!Path.IsPathRooted(tree.FilePath)) continue;
            var model = compilation.GetSemanticModel(tree);
            foreach (var decl in tree.GetRoot().DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
                if (model.GetDeclaredSymbol(decl) is { } symbol)
                    map.TryAdd(MetadataName(symbol), tree.FilePath);
        }
        return map;
    }

    /// <summary>The name reflection reports as Type.FullName (nested types use '+').</summary>
    static string MetadataName(ISymbol symbol)
    {
        var parts = new Stack<string>();
        for (var t = symbol as INamedTypeSymbol; t is not null; t = t.ContainingType) parts.Push(t.MetadataName);
        var name = string.Join('+', parts);
        var ns = symbol.ContainingNamespace;
        return ns is null || ns.IsGlobalNamespace ? name : $"{ns.ToDisplayString()}.{name}";
    }

    /// <summary>Loads a successful build into a new collectible context, so the previous one can be unloaded.</summary>
    public static (Assembly Assembly, AssemblyLoadContext Context) Load(ScriptBuild build, int generation)
    {
        var context = new AssemblyLoadContext($"Ephir scripts #{generation}", isCollectible: true);
        using var pe = new MemoryStream(build.Image!);
        using var pdb = new MemoryStream(build.Symbols!);
        return (context.LoadFromStream(pe, pdb), context);
    }
}
