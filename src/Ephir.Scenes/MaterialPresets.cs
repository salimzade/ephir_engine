namespace Ephir.Scenes;

/// <summary>A ready look to start a material from: what it is for and the material itself.</summary>
/// <param name="Name">Short, for menus ("Matte").</param>
/// <param name="Description">What surfaces it suits.</param>
public sealed record MaterialPreset(string Name, string Description, Func<Material> Create);

/// <summary>
/// Ready looks for materials: matte, glossy, metal, toon… None has a texture, so on a model each keeps the model's own
/// texture and colors and changes only how the surface answers to light.
/// </summary>
public static class MaterialPresets
{
    public static IReadOnlyList<MaterialPreset> All { get; } =
    [
        new("Matte", "Stone, wood, cloth, bone: no shine", () => new Material { Roughness = 0.92f }),
        new("Satin", "Painted wood, leather: a soft sheen", () => new Material { Roughness = 0.6f }),
        new("Glossy", "Plastic, lacquer, wet surfaces: small sharp highlights", () => new Material { Roughness = 0.22f }),
        new("Metal", "Polished steel, gold: mirrors its surroundings in its own color", () => new Material { Metallic = 1f, Roughness = 0.3f }),
        new("Worn Metal", "Old iron, brushed steel: metal with a dull shine", () => new Material { Metallic = 1f, Roughness = 0.62f }),
        new("Toon", "Cartoon: a few flat steps of light", () => new Material { Shading = MaterialShading.Toon, ToonSteps = 3, Roughness = 0.7f }),
        new("Unlit", "Full brightness, no light and shade: stylized games, screens", () => new Material { Shading = MaterialShading.Unlit }),
        new("Glowing", "Gives off light: crystals, magic, lamps (shows with Bloom)", () => new Material { Roughness = 0.5f, Emissive = new Color(0.6f, 0.6f, 0.6f, 1f) }),
        new("Glass", "See-through: windows, bottles, ice", () => new Material
        {
            Blend = MaterialBlend.Transparent, Roughness = 0.08f, Color = new Color(1f, 1f, 1f, 0.35f), DoubleSided = true,
        }),
    ];

    /// <summary>A new material with the look of the preset named so (case ignored), or null when there is none.</summary>
    public static Material? Create(string name) =>
        All.FirstOrDefault(p => string.Equals(p.Name, name, StringComparison.OrdinalIgnoreCase))?.Create();
}
