using System.Collections;
using System.Globalization;
using System.Text.Json.Nodes;

namespace Ephir.Scenes;

/// <summary>
/// Saves and reads the values of component members, including the ones that need the scene around them: references to
/// entities and components, and lists. A component is stored as its entity's id, with "/1" for the second one that fits.
/// </summary>
static class MemberValues
{
    /// <summary>The element type of a <c>T[]</c> or <c>List&lt;T&gt;</c>, or null for any other type.</summary>
    public static Type? ElementType(Type type) =>
        type.IsSZArray ? type.GetElementType()
        : type.IsGenericType && type.GetGenericTypeDefinition() == typeof(List<>) ? type.GetGenericArguments()[0]
        : null;

    static bool IsReference(Type type) => type == typeof(Entity) || typeof(Component).IsAssignableFrom(type);

    /// <summary>The type refers to entities or components, so it can only be read once all of them exist.</summary>
    public static bool HoldsReferences(Type type) => IsReference(ElementType(type) ?? type);

    public static JsonNode? Write(object? value, Type type, Func<Entity, Guid?> idOf)
    {
        if (value is null) return null;
        if (ElementType(type) is { } element)
        {
            var array = new JsonArray();
            foreach (var item in (IEnumerable)value) array.Add(Write(item, element, idOf));
            return array;
        }
        if (value is Entity e) return idOf(e)?.ToString("N");
        if (value is not Component c) return SceneSerializer.WriteValue(value);
        if (c.IsRemoved || idOf(c.Entity) is not { } id) return null;
        int index = c.Entity.ComponentList.Where(type.IsInstanceOfType).TakeWhile(other => other != c).Count();
        return index == 0 ? id.ToString("N") : $"{id:N}/{index}";
    }

    /// <param name="find">The entity that a saved id stands for, or null when it's gone.</param>
    public static object? Read(JsonNode? node, Type type, Func<Guid, Entity?> find)
    {
        if (ElementType(type) is { } element)
            return node is null ? null : Collection(node.AsArray().Select(n => Read(n, element, find)).ToList(), type);
        if (!IsReference(type)) return SceneSerializer.ReadValue(node, type);
        if (node is not JsonValue v || !v.TryGetValue<string>(out var text)) return null;
        var parts = text.Split('/');
        if (!Guid.TryParse(parts[0], CultureInfo.InvariantCulture, out var id) || find(id) is not { } entity) return null;
        if (type == typeof(Entity)) return entity;
        int index = parts.Length > 1 && int.TryParse(parts[1], CultureInfo.InvariantCulture, out var n) ? n : 0;
        return entity.ComponentList.Where(type.IsInstanceOfType).ElementAtOrDefault(index);
    }

    /// <summary>Makes a <c>T[]</c> or <c>List&lt;T&gt;</c> from its elements.</summary>
    public static object Collection(IReadOnlyList<object?> items, Type type)
    {
        var array = Array.CreateInstance(ElementType(type)!, items.Count);
        for (int i = 0; i < items.Count; i++) array.SetValue(items[i], i);
        return type.IsArray ? array : Activator.CreateInstance(type, array)!;
    }

    /// <summary>Something in the value was destroyed.</summary>
    public static bool HoldsDead(object? value, Type type) =>
        HoldsReferences(type) && (ElementType(type) is null ? [value] : Items(value)).Any(v => v is not null && Alive(v) is null);

    /// <summary>Equal as saved values: lists by their elements, and what was destroyed is the same as nothing.</summary>
    public static bool Same(object? a, object? b, Type type)
    {
        if (ElementType(type) is { } element)
        {
            var (x, y) = (Items(a), Items(b));
            return x.Count == y.Count && x.Zip(y).All(p => Same(p.First, p.Second, element));
        }
        return Equals(Alive(a), Alive(b));
    }

    public static List<object?> Items(object? collection) => collection is IEnumerable items ? items.Cast<object?>().ToList() : [];

    static object? Alive(object? value) => value is Entity { IsDestroyed: true } or Component { IsRemoved: true } ? null : value;
}
