namespace Ephir.Scenes;

/// <summary>Saves a non-public field or property with the scene and shows it in the inspector.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class SerializeAttribute : Attribute;

/// <summary>Keeps a public field or property out of scene files and the inspector.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class NotSerializedAttribute : Attribute;

/// <summary>Saved with the scene but not shown in the inspector.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class HideInInspectorAttribute : Attribute;

/// <summary>Shows a number as a slider between <paramref name="min"/> and <paramref name="max"/>.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class RangeAttribute(float min, float max) : Attribute
{
    public float Min { get; } = min;
    public float Max { get; } = max;
}

/// <summary>Marks a string as a path inside the Assets folder, e.g. <c>[Asset(".png")]</c>. The inspector offers a picker.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class AssetAttribute(params string[] extensions) : Attribute
{
    public string[] Extensions { get; } = extensions;
}

/// <summary>
/// Shows the field in the inspector only while another member of the component has one of these values, e.g.
/// <c>[VisibleIf(nameof(Type), LightType.Spot)]</c>. Several of them must all
/// be true. It is saved either way.
/// </summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property, AllowMultiple = true)]
public sealed class VisibleIfAttribute(string member, params object[] values) : Attribute
{
    public string Member { get; } = member;
    public object[] Values { get; } = values;
}

/// <summary>Help text shown when hovering the field's label in the inspector.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class TooltipAttribute(string text) : Attribute
{
    public string Text { get; } = text;
}

/// <summary>Overrides the label shown in the inspector.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class LabelAttribute(string text) : Attribute
{
    public string Text { get; } = text;
}

/// <summary>Where the component appears in the editor's "Add component" menu, e.g. <c>"Rendering/Sprite Renderer"</c>.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class ComponentMenuAttribute(string path) : Attribute
{
    public string Path { get; } = path;
}

/// <summary>Marks an int as a collision layer: the inspector shows the project's layer names.</summary>
[AttributeUsage(AttributeTargets.Field | AttributeTargets.Property)]
public sealed class LayerAttribute : Attribute;
