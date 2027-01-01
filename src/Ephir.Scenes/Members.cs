using System.Collections.Concurrent;
using System.Numerics;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Ephir.Scenes;

/// <summary>A saved, editable value on a component: a public field/property or one marked <see cref="SerializeAttribute"/>.</summary>
public sealed class ComponentMember
{
    readonly MemberInfo _member;
    readonly VisibleIfAttribute[] _visibleIf;

    internal ComponentMember(MemberInfo member, Type type)
    {
        _member = member;
        Type = type;
        Name = member.Name;
        Label = member.GetCustomAttribute<LabelAttribute>()?.Text ?? Members.Nicify(member.Name);
        Tooltip = member.GetCustomAttribute<TooltipAttribute>()?.Text;
        Range = member.GetCustomAttribute<RangeAttribute>();
        Asset = member.GetCustomAttribute<AssetAttribute>();
        IsLayer = type == typeof(int) && member.GetCustomAttribute<LayerAttribute>() is not null;
        Hidden = member.GetCustomAttribute<HideInInspectorAttribute>() is not null;
        _visibleIf = member.GetCustomAttributes<VisibleIfAttribute>().ToArray();
    }

    public string Name { get; }
    public string Label { get; }
    public Type Type { get; }
    public string? Tooltip { get; }
    public RangeAttribute? Range { get; }
    public AssetAttribute? Asset { get; }
    public bool Hidden { get; }
    /// <summary>A collision layer index, picked by name.</summary>
    public bool IsLayer { get; }

    /// <summary>Whether the inspector shows it for this component (see <see cref="HideInInspectorAttribute"/> and <see cref="VisibleIfAttribute"/>).</summary>
    public bool IsVisible(object target) => !Hidden &&
        _visibleIf.All(rule => Members.Of(target.GetType()).FirstOrDefault(m => m.Name == rule.Member) is not { } other ||
            rule.Values.Contains(other.GetValue(target)));

    public object? GetValue(object target) => _member switch
    {
        FieldInfo f => f.GetValue(target),
        PropertyInfo p => p.GetValue(target),
        _ => null,
    };

    public void SetValue(object target, object? value)
    {
        switch (_member)
        {
            case FieldInfo f: f.SetValue(target, value); break;
            case PropertyInfo p: p.SetValue(target, value); break;
        }
    }
}

/// <summary>Finds the saved members of component types.</summary>
public static partial class Members
{
    static readonly ConcurrentDictionary<Type, ComponentMember[]> Cache = new();

    static readonly HashSet<Type> Simple =
    [
        typeof(bool), typeof(int), typeof(long), typeof(float), typeof(double), typeof(string),
        typeof(Vector2), typeof(Vector3), typeof(Vector4), typeof(Color), typeof(Entity),
    ];

    /// <summary>Single values, references to entities and components, and arrays and lists of those.</summary>
    public static bool IsSupported(Type type) => type == typeof(Animation.Timeline) || IsValue(MemberValues.ElementType(type) ?? type);

    static bool IsValue(Type type) => Simple.Contains(type) || type.IsEnum || type == typeof(Prefab) || type == typeof(Curve) || type == typeof(Gradient)
        || typeof(Component).IsAssignableFrom(type);

    /// <summary>Saved members in declaration order, base classes first.</summary>
    public static IReadOnlyList<ComponentMember> Of(Type type) => Cache.GetOrAdd(type, Build);

    /// <summary>Forget cached member lists (after scripts were reloaded, so old types can be unloaded).</summary>
    public static void ClearCache() => Cache.Clear();

    static ComponentMember[] Build(Type type)
    {
        var chain = new List<Type>();
        for (var t = type; t is not null && t != typeof(object); t = t.BaseType) chain.Insert(0, t);

        var result = new List<ComponentMember>();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        foreach (var t in chain)
        {
            foreach (var m in t.GetMembers(flags).OrderBy(m => m.HasMetadataToken() ? m.MetadataToken : 0))
            {
                if (m.GetCustomAttribute<NotSerializedAttribute>() is not null) continue;
                bool marked = m.GetCustomAttribute<SerializeAttribute>() is not null;
                switch (m)
                {
                    case FieldInfo f when !f.IsInitOnly && !f.IsLiteral && !f.IsDefined(typeof(System.Runtime.CompilerServices.CompilerGeneratedAttribute)):
                        if ((f.IsPublic || marked) && IsSupported(f.FieldType)) result.Add(new ComponentMember(f, f.FieldType));
                        break;
                    case PropertyInfo p when p.GetIndexParameters().Length == 0 && p.GetMethod is { } get && p.SetMethod is { } set:
                        bool visible = (get.IsPublic && set.IsPublic) || marked;
                        if (visible && IsSupported(p.PropertyType)) result.Add(new ComponentMember(p, p.PropertyType));
                        break;
                }
            }
        }
        return result.ToArray();
    }

    /// <summary>"LocalPosition" → "Local Position", "maxHP" → "Max HP".</summary>
    public static string Nicify(string name)
    {
        name = name.TrimStart('_');
        if (name.Length == 0) return name;
        var spaced = SplitWords().Replace(name, " ");
        return char.ToUpperInvariant(spaced[0]) + spaced[1..];
    }

    [GeneratedRegex("(?<=[a-z0-9])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])")]
    private static partial Regex SplitWords();
}

/// <summary>All component types in the loaded assemblies, for the editor's "Add component" menu and for loading scenes.</summary>
public static class ComponentTypes
{
    static readonly ConcurrentDictionary<string, Type?> ByName = new();
    static Type[]? _all;
    static Assembly? _scripts;

    /// <summary>
    /// The hot-reloaded script assembly (set by the editor), or null. Its types replace compiled-in types with the
    /// same full name, so a game's scripts can be built into the game and still be edited while the editor runs.
    /// </summary>
    public static Assembly? ScriptAssembly => _scripts;

    /// <summary>Switches to a new script assembly (or back to the compiled-in types with null).</summary>
    public static void UseScriptAssembly(Assembly? scripts)
    {
        _scripts = scripts;
        Members.ClearCache();
        Refresh();
    }

    public static IReadOnlyList<Type> All => _all ??= BuildAll();

    static Type[] BuildAll()
    {
        static bool IsComponent(Type t) =>
            t.IsSubclassOf(typeof(Component)) && !t.IsAbstract && !t.IsGenericType &&
            t != typeof(Transform) && t != typeof(MissingComponent) && t.GetConstructor(Type.EmptyTypes) is not null;

        var scripts = _scripts is null ? [] : SafeTypes(_scripts).Where(IsComponent).ToArray();
        var replaced = scripts.Select(t => t.FullName).ToHashSet();
        // Old script assemblies may linger until the GC unloads them: only non-collectible ones count.
        var builtIn = AppDomain.CurrentDomain.GetAssemblies()
            .Where(a => !a.IsDynamic && !a.IsCollectible)
            .SelectMany(SafeTypes)
            .Where(t => IsComponent(t) && !replaced.Contains(t.FullName));
        return builtIn.Concat(scripts)
            .OrderBy(t => MenuPath(t), StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    /// <summary>Forget the cached list (after loading new assemblies).</summary>
    public static void Refresh()
    {
        _all = null;
        ByName.Clear();
    }

    /// <summary>True when <paramref name="t"/> comes from the hot-reloaded script assembly.</summary>
    public static bool IsScript(Type t) => _scripts is not null && t.Assembly == _scripts;

    static IEnumerable<Type> SafeTypes(Assembly a)
    {
        try { return a.GetTypes(); }
        catch (ReflectionTypeLoadException e) { return e.Types.Where(t => t is not null)!; }
    }

    public static Type? Find(string fullName) => ByName.GetOrAdd(fullName, n =>
        n == typeof(Transform).FullName ? typeof(Transform) : All.FirstOrDefault(t => t.FullName == n));

    /// <summary>Menu path such as "Rendering/Sprite Renderer" or "Scripts/Hero Controller".</summary>
    public static string MenuPath(Type t) =>
        t.GetCustomAttribute<ComponentMenuAttribute>()?.Path ?? $"Scripts/{Members.Nicify(t.Name)}";

    public static string DisplayName(Type t)
    {
        var path = MenuPath(t);
        int slash = path.LastIndexOf('/');
        return slash < 0 ? path : path[(slash + 1)..];
    }
}
