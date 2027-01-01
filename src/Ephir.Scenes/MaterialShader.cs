using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;
using Ephir.Graphics;

namespace Ephir.Scenes;

public enum ShaderParameterKind { Float, Int, UInt, Toggle, Vector, Color, Texture }

/// <summary>A value that a shader takes from the material: a field of its parameter struct, or a texture.</summary>
/// <param name="Components">How many numbers it has (1–4); 0 for a texture.</param>
/// <param name="Offset">Where it is in the parameter struct, in bytes. For a texture: its <c>@binding</c>.</param>
public sealed record ShaderParameter(string Name, ShaderParameterKind Kind, int Components, uint Offset)
{
    /// <summary>The value when the material doesn't set one.</summary>
    public float[] Default { get; init; } = [];
    /// <summary>From <c>@range(min, max)</c>: shown as a slider.</summary>
    public RangeAttribute? Range { get; init; }
    public string? Tooltip { get; init; }
    /// <summary>Stored as i32 or u32 rather than f32.</summary>
    internal bool IsInteger { get; init; }
    internal bool IsUnsigned { get; init; }

    /// <summary>"wave_speed" → "Wave Speed".</summary>
    public string Label => Members.Nicify(string.Concat(Name.Split('_', StringSplitOptions.RemoveEmptyEntries).Select(w => char.ToUpperInvariant(w[0]) + w[1..])));
}

/// <summary>
/// The parameters a WGSL shader offers to materials, found by reading its <c>@group(2)</c> declarations:
/// <code>
/// struct Params {
///     speed: f32,            // @range(0, 5) @default(1) How fast the waves move
///     foam: vec4&lt;f32&gt;,       // @color @default(#ffffff)
/// };
/// @group(2) @binding(0) var&lt;uniform&gt; params: Params;
/// @group(2) @binding(1) var noise: texture_2d&lt;f32&gt;; // Gray clouds
/// @group(2) @binding(2) var noise_sampler: sampler;
/// </code>
/// </summary>
public sealed partial class MaterialShader
{
    /// <summary>In the order they are declared, textures last.</summary>
    public IReadOnlyList<ShaderParameter> Parameters { get; private init; } = [];

    /// <summary>What the shader declares in <c>@group(2)</c>, by binding number.</summary>
    public GroupBinding[] Bindings { get; private init; } = [];

    /// <summary>For each sampler binding, the binding of the texture it samples: the one declared before it.</summary>
    internal Dictionary<uint, uint> SamplerTextures { get; private init; } = [];

    /// <summary>The size of the parameter struct in bytes, 0 without one.</summary>
    public int UniformSize { get; private init; }

    public ShaderParameter? Find(string name) => Parameters.FirstOrDefault(p => p.Name == name);

    /// <summary>Reads the declarations. Throws <see cref="FormatException"/> for ones that a material can't fill in.</summary>
    public static MaterialShader Parse(string wgsl)
    {
        // Comments hold the annotations: take them out of the code, but remember which line each was on.
        wgsl = BlockComment().Replace(wgsl.Replace("\r\n", "\n"), m => new string('\n', m.Value.Count(c => c == '\n')) + " ");
        var lines = wgsl.Split('\n');
        var notes = new string[lines.Length];
        for (int i = 0; i < lines.Length; i++)
        {
            int at = lines[i].IndexOf("//", StringComparison.Ordinal);
            notes[i] = at < 0 ? "" : lines[i][(at + 2)..].Trim(' ', '/', '\t');
            if (at >= 0) lines[i] = lines[i][..at];
        }
        var code = string.Join('\n', lines);
        int LineOf(int index) => code.AsSpan(0, index).Count('\n');

        var parameters = new List<ShaderParameter>();
        var textures = new List<ShaderParameter>();
        var bindings = new SortedDictionary<uint, GroupBinding>();
        var samplers = new Dictionary<uint, uint>();
        int size = 0;
        uint? lastTexture = null;
        foreach (Match m in Declaration().Matches(code))
        {
            int line = LineOf(m.Index);
            var attributes = m.Groups["attributes"].Value;
            string name = m.Groups["name"].Value, space = m.Groups["space"].Value.Trim(), type = Plain(m.Groups["type"].Value);
            uint group = Attribute(attributes, "group", line), binding = Attribute(attributes, "binding", line);
            if (group != 2)
                throw Error(line, $"'{name}' is in @group({group}): a material's own bindings go in @group(2), the others belong to the engine");
            GroupBinding entry;
            if (space == "uniform")
            {
                if (size > 0) throw Error(line, $"'{name}' is a second uniform: put all parameters in one struct");
                parameters = ReadStruct(code, type, notes, LineOf, line, out size);
                entry = new GroupBinding(binding, BindingKind.Uniform);
            }
            else if (type is "texture_2d<f32>")
            {
                textures.Add(new ShaderParameter(name, ShaderParameterKind.Texture, 0, binding) { Tooltip = Notes(notes[LineOf(m.Index + m.Length - 1)]).Text });
                lastTexture = binding;
                entry = new GroupBinding(binding, BindingKind.Texture);
            }
            else if (type == "sampler")
            {
                samplers[binding] = lastTexture ?? throw Error(line, $"declare the texture that '{name}' samples before it");
                entry = new GroupBinding(binding, BindingKind.Sampler);
            }
            else throw Error(line, $"'{name}' is a {(space.Length > 0 ? $"var<{space}> " : "")}{type}: materials offer a uniform struct, texture_2d<f32> and sampler");
            if (!bindings.TryAdd(binding, entry)) throw Error(line, $"@binding({binding}) is used twice");
        }
        foreach (var twice in parameters.Concat(textures).GroupBy(p => p.Name).Where(g => g.Count() > 1))
            throw new FormatException($"Two parameters are called '{twice.Key}'.");
        return new MaterialShader
        {
            Parameters = [.. parameters, .. textures],
            Bindings = [.. bindings.Values],
            SamplerTextures = samplers,
            UniformSize = size,
        };
    }

    static FormatException Error(int line, string message) => new($"Line {line + 1}: {message}.");

    static uint Attribute(string attributes, string name, int line) =>
        Regex.Match(attributes, $@"@{name}\s*\(\s*(\d+)u?\s*\)") is { Success: true } m && uint.TryParse(m.Groups[1].Value, CultureInfo.InvariantCulture, out var n)
            ? n : throw Error(line, $"a binding needs @{name}(number)");

    /// <summary>A type without spaces, and the short names (<c>vec4f</c>) in full.</summary>
    static string Plain(string type)
    {
        type = Spaces().Replace(type, "");
        return ShortVector().Replace(type, m => $"vec{m.Groups[1].Value}<f32>");
    }

    static List<ShaderParameter> ReadStruct(string code, string type, string[] notes, Func<int, int> lineOf, int usedAt, out int size)
    {
        var found = Regex.Match(code, $@"\bstruct\s+{Regex.Escape(type)}\s*\{{([^}}]*)\}}");
        if (!found.Success) throw Error(usedAt, $"the parameters must be a struct of this file, and '{type}' isn't one");
        var fields = new List<ShaderParameter>();
        int offset = 0, align = 4;
        foreach (Match f in Field().Matches(found.Groups[1].Value))
        {
            int line = lineOf(found.Groups[1].Index + f.Groups["name"].Index);
            string name = f.Groups["name"].Value, fieldType = Plain(f.Groups["type"].Value);
            if (f.Groups["attributes"].Value.Trim().Length > 0) throw Error(line, $"'{name}': attributes such as @align aren't supported here");
            // Sizes and alignments of the uniform address space (WGSL §14.4.1).
            var (kind, components, fieldAlign) = fieldType switch
            {
                "f32" => (ShaderParameterKind.Float, 1, 4),
                "i32" => (ShaderParameterKind.Int, 1, 4),
                "u32" => (ShaderParameterKind.UInt, 1, 4),
                "vec2<f32>" => (ShaderParameterKind.Vector, 2, 8),
                "vec3<f32>" => (ShaderParameterKind.Vector, 3, 16),
                "vec4<f32>" => (ShaderParameterKind.Vector, 4, 16),
                _ => throw Error(line, $"'{name}' is a {fieldType}: parameters can be f32, i32, u32, vec2<f32>, vec3<f32> or vec4<f32>"),
            };
            var note = Notes(notes[line]);
            if (note.Color)
                kind = components >= 3 ? ShaderParameterKind.Color : throw Error(line, $"'{name}': @color needs a vec3<f32> or vec4<f32>");
            if (note.Toggle)
                kind = components == 1 ? ShaderParameterKind.Toggle : throw Error(line, $"'{name}': @toggle needs an f32, i32 or u32");
            var value = new float[components];
            if (kind == ShaderParameterKind.Color) Array.Fill(value, 1);
            if (note.Default is { } given) ReadDefault(given, value, kind, name, line);
            RangeAttribute? range = null;
            if (note.Range is { } text)
            {
                if (Numbers(text) is not [var min, var max] || min >= max) throw Error(line, $"'{name}': write a range as @range(0, 1)");
                range = new RangeAttribute(min, max);
                if (note.Default is null) for (int i = 0; i < components; i++) value[i] = Math.Clamp(value[i], min, max);
            }
            offset = (offset + fieldAlign - 1) & ~(fieldAlign - 1);
            fields.Add(new ShaderParameter(name, kind, components, (uint)offset)
            {
                Default = value, Range = range, Tooltip = note.Text, IsInteger = fieldType is "i32" or "u32", IsUnsigned = fieldType is "u32",
            });
            offset += components * 4;
            align = Math.Max(align, fieldAlign);
        }
        if (fields.Count == 0) throw Error(usedAt, $"the struct '{type}' has no fields");
        size = (offset + align - 1) & ~(align - 1);
        return fields;
    }

    static void ReadDefault(string text, float[] value, ShaderParameterKind kind, string name, int line)
    {
        if (text.StartsWith('#') && kind == ShaderParameterKind.Color && text.Length is 7 or 9 &&
            uint.TryParse(text.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out var hex))
        {
            if (text.Length == 7) hex = hex << 8 | 0xff;
            var c = Color.FromSrgb((byte)(hex >> 24), (byte)(hex >> 16), (byte)(hex >> 8), (byte)hex);
            float[] rgba = [c.R, c.G, c.B, c.A];
            rgba.AsSpan(0, value.Length).CopyTo(value);
            return;
        }
        if (kind == ShaderParameterKind.Toggle && text is "true" or "false")
        {
            value[0] = text == "true" ? 1 : 0;
            return;
        }
        var numbers = Numbers(text);
        if (numbers?.Length == value.Length) numbers.CopyTo(value, 0);
        else if (numbers is [var all]) Array.Fill(value, all);
        else throw Error(line, $"'{name}': @default({text}) should have {value.Length} number{(value.Length == 1 ? "" : "s")}");
    }

    static float[]? Numbers(string text)
    {
        var parts = text.Split(',', StringSplitOptions.TrimEntries);
        var numbers = new float[parts.Length];
        for (int i = 0; i < parts.Length; i++)
            if (!float.TryParse(parts[i], NumberStyles.Float, CultureInfo.InvariantCulture, out numbers[i]) || !float.IsFinite(numbers[i])) return null;
        return numbers;
    }

    /// <summary>The annotations of a comment and the text that is left, which is the tooltip.</summary>
    static (bool Color, bool Toggle, string? Range, string? Default, string? Text) Notes(string comment)
    {
        string? range = null, value = null;
        bool color = false, toggle = false;
        var text = Note().Replace(comment, m =>
        {
            var argument = m.Groups[2].Value.Trim();
            switch (m.Groups[1].Value)
            {
                case "color": color = true; break;
                case "toggle": toggle = true; break;
                case "range": range = argument; break;
                case "default": value = argument; break;
            }
            return "";
        }).Trim();
        return (color, toggle, range, value, text.Length == 0 ? null : text);
    }

    /// <summary>The bytes of the parameter struct with the values of <paramref name="material"/>, defaults where it has none.</summary>
    public byte[] Pack(Material material)
    {
        var bytes = new byte[(UniformSize + 15) & ~15];
        foreach (var p in Parameters)
        {
            if (p.Kind == ShaderParameterKind.Texture) continue;
            var value = ValueOf(material, p);
            for (int i = 0; i < p.Components; i++)
            {
                var target = bytes.AsSpan((int)p.Offset + i * 4);
                if (p.IsUnsigned) BinaryPrimitives.WriteUInt32LittleEndian(target, (uint)Math.Max(0, MathF.Round(value[i])));
                else if (p.IsInteger) BinaryPrimitives.WriteInt32LittleEndian(target, (int)MathF.Round(value[i]));
                else BinaryPrimitives.WriteSingleLittleEndian(target, value[i]);
            }
        }
        return bytes;
    }

    /// <summary>A number parameter's value in a material: its own if it fits the parameter, else the default.</summary>
    public static float[] ValueOf(Material material, ShaderParameter p) =>
        material.Numbers.TryGetValue(p.Name, out var own) && own.Length == p.Components ? own : p.Default;

    [GeneratedRegex(@"/\*.*?\*/", RegexOptions.Singleline)]
    private static partial Regex BlockComment();
    [GeneratedRegex(@"(?<attributes>(?:@\w+\s*\([^)]*\)\s*)+)var\s*(?:<(?<space>[^>]*)>)?\s*(?<name>\w+)\s*:\s*(?<type>[^;]+);")]
    private static partial Regex Declaration();
    [GeneratedRegex(@"(?<attributes>(?:@\w+\s*\([^)]*\)\s*)*)(?<name>\w+)\s*:\s*(?<type>\w+\s*(?:<[^>]*(?:<[^>]*>[^>]*)?>)?)\s*,?")]
    private static partial Regex Field();
    [GeneratedRegex(@"@(color|toggle|range|default)\b\s*(?:\(([^)]*)\))?")]
    private static partial Regex Note();
    [GeneratedRegex(@"\s+")]
    private static partial Regex Spaces();
    [GeneratedRegex(@"\bvec([234])f\b")]
    private static partial Regex ShortVector();
}
