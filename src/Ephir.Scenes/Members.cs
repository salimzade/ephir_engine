using System.Collections.Concurrent;
using System.Numerics;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Ephir.Scenes;

/// <summary>A saved, editable value on a component: a public field/property or one marked <see cref="SerializeAttribute"/>.</summary>
public sealed class ComponentMember
{
    readonly MemberInfo _member;

    internal ComponentMember(MemberInfo member, Type type)
    {
        _member = member;
        Type = type;
        Name = member.Name;
        Label = member.GetCustomAttribute<LabelAttribute>()?.Text ?? Members.Nicify(member.Name);
        Tooltip = member.GetCustomAttribute<TooltipAttribute>()?.Text;
        Range = member.GetCustomAttribute<RangeAttribute>();
        Asset = member.GetCustomAttribute<AssetAttribute>();
        Hidden = member.GetCustomAttribute<HideInInspectorAttribute>() is not null;
    }

    public string Name { get; }
    public string Label { get; }
    public Type Type { get; }
    public string? Tooltip { get; }
    public RangeAttribute? Range { get; }
    public AssetAttribute? Asset { get; }
    public bool Hidden { get; }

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
        typeof(bool), typeof(int), typeof(float), typeof(double), typeof(string),
        typeof(Vector2), typeof(Vector3), typeof(Vector4), typeof(Color), typeof(Entity),
    ];

    public static bool IsSupported(Type type) => Simple.Contains(type) || type.IsEnum;

    /// <summary>Saved members in declaration order, base classes first.</summary>
    public static IReadOnlyList<ComponentMember> Of(Type type) => Cache.GetOrAdd(type, Build);

    static ComponentMember[] Build(Type type)
    {
        var chain = new List<Type>();
        for (var t = type; t is not null && t != typeof(object); t = t.BaseType) chain.Insert(0, t);

        var result = new List<ComponentMember>();
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        foreach (var t in chain)
        {
            foreach (var m in t.GetMembers(flags).OrderBy(m => m.MetadataToken))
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

    public static IReadOnlyList<Type> All => _all ??= AppDomain.CurrentDomain.GetAssemblies()
        .Where(a => !a.IsDynamic)
        .SelectMany(SafeTypes)
        .Where(t => t.IsSubclassOf(typeof(Component)) && !t.IsAbstract && !t.IsGenericType &&
                    t != typeof(Transform) && t != typeof(MissingComponent) && t.GetConstructor(Type.EmptyTypes) is not null)
        .OrderBy(t => MenuPath(t), StringComparer.OrdinalIgnoreCase)
        .ToArray();

    /// <summary>Forget the cached list (after loading new assemblies).</summary>
    public static void Refresh()
    {
        _all = null;
        ByName.Clear();
    }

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
