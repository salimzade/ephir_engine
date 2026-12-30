using System.Text.Json;
using System.Text.Json.Nodes;

namespace Ephir.Scenes.Saving;

/// <summary>
/// Named values in a save: numbers, text, bools, vectors, colors, enums, and lists or records of them.
/// <c>data.Set("coins", 12)</c>, <c>data.Get("coins", 0)</c>; <see cref="Section"/> groups values.
/// </summary>
public sealed class SaveData
{
    static readonly JsonSerializerOptions Options = new() { TypeInfoResolver = SceneJson.Resolver, IncludeFields = true };

    public SaveData() : this([]) { }

    internal SaveData(JsonObject node) => Node = node;

    internal JsonObject Node { get; }

    public int Count => Node.Count;
    public IEnumerable<string> Keys => Node.Select(p => p.Key).ToArray();
    public bool Has(string key) => Node.ContainsKey(key);
    public bool Remove(string key) => Node.Remove(key);
    public void Clear() => Node.Clear();

    public void Set<T>(string key, T value) => Node[key] = Write(value);

    /// <summary>The value saved under <paramref name="key"/>, or <paramref name="fallback"/> when there's none (or it doesn't fit <typeparamref name="T"/>).</summary>
    public T Get<T>(string key, T fallback = default!)
    {
        if (!Node.TryGetPropertyValue(key, out var node) || node is null) return fallback;
        try
        {
            return Read<T>(node);
        }
        catch (Exception e) when (e is FormatException or InvalidOperationException or JsonException or NotSupportedException or ArgumentException)
        {
            Log.Warn($"Saved value '{key}' is not a {typeof(T).Name}: {e.Message}");
            return fallback;
        }
    }

    /// <summary>A group of values inside this one, created when first used.</summary>
    public SaveData Section(string key)
    {
        if (Node[key] is JsonObject o) return new SaveData(o);
        var created = new JsonObject();
        Node[key] = created;
        return new SaveData(created);
    }

    static JsonNode? Write<T>(T value)
    {
        if (value is null) return null;
        try
        {
            return SceneSerializer.WriteValue(value);
        }
        catch (NotSupportedException)
        {
            return JsonSerializer.SerializeToNode(value, Options);
        }
    }

    static T Read<T>(JsonNode node)
    {
        var type = typeof(T);
        var simple = type == typeof(bool) || type == typeof(int) || type == typeof(float) || type == typeof(double) ||
                     type == typeof(string) || type.IsEnum || type == typeof(System.Numerics.Vector2) ||
                     type == typeof(System.Numerics.Vector3) || type == typeof(System.Numerics.Vector4) || type == typeof(Color);
        if (simple) return (T)SceneSerializer.ReadValue(node, type)!;
        return node.Deserialize<T>(Options)!;
    }
}
