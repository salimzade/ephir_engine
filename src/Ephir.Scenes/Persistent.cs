namespace Ephir.Scenes;

/// <summary>
/// Keeps this entity (with its children) when another scene loads through <c>Game.Scenes.Change</c>: the hero, the
/// camera, the UI, the music. If the new scene has its own persistent entity with the same <see cref="Key"/>, that
/// copy is skipped and this one carries on, so every level can hold a hero for testing it on its own.
/// Put it on root entities.
/// </summary>
[ComponentMenu("Scene/Persistent")]
public sealed class Persistent : Component
{
    [Tooltip("Copies with the same key are the same object across scenes. Empty: the entity's name.")]
    public string Key = "";

    /// <summary><see cref="Key"/>, or the entity name when it's empty.</summary>
    public string EffectiveKey => string.IsNullOrWhiteSpace(Key) ? Entity.Name : Key;

    /// <summary>The persistent root entities of a scene, by key.</summary>
    internal static Dictionary<string, Entity> Roots(Scene scene)
    {
        var map = new Dictionary<string, Entity>(StringComparer.Ordinal);
        foreach (var root in scene.Roots)
            if (!root.IsDestroyed && root.GetComponent<Persistent>() is { } p) map.TryAdd(p.EffectiveKey, root);
        return map;
    }
}
