using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

namespace Ephir.Scenes;

/// <summary>
/// JSON code made at compile time for the engine's own types and common collections in saves. Ahead-of-time compiled
/// games need it; other types still work through reflection, where the game has that.
/// </summary>
[JsonSourceGenerationOptions(GenerationMode = JsonSourceGenerationMode.Metadata)]
[JsonSerializable(typeof(Animation.SpriteAnimation))]
[JsonSerializable(typeof(string))]
[JsonSerializable(typeof(float))]
[JsonSerializable(typeof(int[]))]
[JsonSerializable(typeof(float[]))]
[JsonSerializable(typeof(string[]))]
[JsonSerializable(typeof(List<int>))]
[JsonSerializable(typeof(List<float>))]
[JsonSerializable(typeof(List<string>))]
[JsonSerializable(typeof(List<int[]>))]
[JsonSerializable(typeof(List<float[]>))]
[JsonSerializable(typeof(Dictionary<string, int>))]
[JsonSerializable(typeof(Dictionary<string, float>))]
[JsonSerializable(typeof(Dictionary<string, bool>))]
[JsonSerializable(typeof(Dictionary<string, string>))]
[JsonSerializable(typeof(Dictionary<string, string[]>))]
sealed partial class SceneJson : JsonSerializerContext
{
    static IJsonTypeInfoResolver? _resolver;

    /// <summary>For <see cref="JsonSerializerOptions.TypeInfoResolver"/>: the types above, then anything by reflection.</summary>
    // Made when first used: a static field here could be set before the generated Default, and miss it.
    public static IJsonTypeInfoResolver Resolver => _resolver ??= JsonTypeInfoResolver.Combine(Default, new DefaultJsonTypeInfoResolver());
}
