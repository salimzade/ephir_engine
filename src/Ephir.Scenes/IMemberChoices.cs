namespace Ephir.Scenes;

/// <summary>
/// A component whose text fields have a list of sensible values (the meshes in a model, say). The Inspector shows them
/// in a drop-down next to the field; any other text can still be typed.
/// </summary>
public interface IMemberChoices
{
    /// <summary>The values for the field or property named <paramref name="member"/>, or null when it has no list.</summary>
    IReadOnlyList<string>? Choices(string member);
}
