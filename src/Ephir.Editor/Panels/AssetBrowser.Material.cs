using System.Numerics;
using Ephir.Editor.SceneEditing;
using Ephir.Editor.Ui;
using Ephir.Scenes;
using ImGuiNET;

namespace Ephir.Editor.Panels;

/// <summary>Materials and their shaders in the inspector.</summary>
sealed partial class AssetBrowser
{
    /// <summary>A field that picks an asset with one of these extensions (set by the scene editor). Returns the new path, or null.</summary>
    public Func<string, string[], string, string?>? AssetField { get; set; }

    /// <summary>Why the GPU doesn't take a shader, or null (set by the editor).</summary>
    public Func<string, string?>? ShaderError { get; set; }

    static readonly string[] TextureExtensions = [".png", ".jpg", ".jpeg", ".bmp", ".tga"];
    static readonly (MaterialBlend Blend, string Description)[] Blends =
    [
        (MaterialBlend.Opaque, "Solid. Sprites still leave out their see-through pixels"),
        (MaterialBlend.Cutout, "Solid with holes where alpha is low: leaves, pixel art"),
        (MaterialBlend.Transparent, "Mixed with what is behind: glass, water"),
        (MaterialBlend.Additive, "Added to what is behind: fire, light"),
    ];

    static readonly (MaterialShading Shading, string Name, string Description)[] Shadings =
    [
        (MaterialShading.Pbr, "PBR", "Realistic: wood, stone, metal"),
        (MaterialShading.Toon, "Toon", "A few flat steps of light, as in a cartoon"),
        (MaterialShading.Unlit, "Unlit", "Full brightness everywhere, without light and shade"),
    ];

    MaterialDocument? _material;

    /// <summary>Shows an asset (full path) in the panel and the inspector.</summary>
    public void Select(string path)
    {
        if (!File.Exists(path)) return;
        Navigate(Path.GetDirectoryName(path)!);
        _selected = path;
    }

    /// <summary>Undoes the last change of the material in the inspector. False when none is shown.</summary>
    public bool Undo() => StepMaterial(d => d.Undo());
    public bool Redo() => StepMaterial(d => d.Redo());

    bool StepMaterial(Action<MaterialDocument> step)
    {
        if (_material is not { } doc || _selected is null || AssetPath(_selected) != doc.Path) return false;
        TryMaterial(() => step(doc));
        return true;
    }

    void TryMaterial(Action action)
    {
        try { action(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { _toasts.Push("Could not save the material", e.Message, ToastKind.Error, 6); }
    }

    /// <summary>Writes finished edits: when nothing is being dragged or typed in, or another asset was picked.</summary>
    void UpdateMaterial()
    {
        if (_material is not { } doc) return;
        bool shown = _selected is not null && AssetPath(_selected) == doc.Path;
        if (doc.Edited && (!shown || !ImGui.IsAnyItemActive()))
        {
            if (File.Exists(Assets.Path(doc.Path))) TryMaterial(doc.Commit); // else it was deleted or moved: don't bring it back
        }
        if (!shown && _selected is not null) _material = null;
    }

    void CreateMaterialItem() => CreateItems.Add(new CreateItem("Material", Icon.Palette, TintOf(AssetKind.Material), "NewMaterial",
        f => _selected is { } s && KindOf(s) == AssetKind.Shader
            ? $"A material with {Path.GetFileName(s)} (a .mat file) in {Relative(f)}."
            : $"Colors, a texture and optionally a shader (a .mat file) in {Relative(f)}. Pick it in a Mesh or Sprite Renderer.",
        (folder, name) =>
        {
            var path = Path.Combine(folder, name.EndsWith(Material.Extension, StringComparison.OrdinalIgnoreCase) ? name : name + Material.Extension);
            if (File.Exists(path)) throw new IOException("A file with that name already exists.");
            var material = new Material { Shader = _selected is { } s && KindOf(s) == AssetKind.Shader ? AssetPath(s) : "" };
            Materials.Save(material, AssetPath(path));
            return path;
        }));

    void DrawMaterial(string path)
    {
        var asset = AssetPath(path);
        if (Materials.Get(asset) is not { } material)
        {
            W.SectionTitle("Material");
            W.Wrapped("The file can't be read as a material; the console says why. Fix it in a text editor and it shows up here.", Theme.Danger,
                ImGui.GetContentRegionAvail().X, Theme.Small);
            return;
        }
        if (_material is null || _material.Path != asset || _material.Material != material) _material = new MaterialDocument(asset, material);
        var doc = _material;

        ImGui.PushID(asset);
        W.SectionTitle("Material", "Changes show in the scene at once and are saved by themselves. Ctrl+Z takes them back.");
        W.Spacing(4);
        Field("Shader", "A .wgsl file that draws the surface. None: the built-in look.", () =>
        {
            if (PickAsset("##shader", [".wgsl"], material.Shader) is { } picked) doc.Edit(m => m.Shader = picked);
        });
        Field("Blend", "How it covers what is behind it.", () =>
        {
            if (!W.BeginCombo("##blend", material.Blend.ToString())) return;
            foreach (var (blend, description) in Blends)
            {
                if (ImGui.Selectable(blend.ToString(), blend == material.Blend)) doc.Edit(m => m.Blend = blend);
                if (ImGui.IsItemHovered()) W.Tooltip(description);
            }
            ImGui.EndCombo();
        });
        if (material.Blend == MaterialBlend.Cutout)
            Field("Alpha Cutoff", "Pixels with less alpha are left out.", () =>
            {
                float cutoff = material.AlphaCutoff;
                if (ImGui.SliderFloat("##cutoff", ref cutoff, 0, 1, "%.2f", ImGuiSliderFlags.AlwaysClamp)) doc.Edit(m => m.AlphaCutoff = cutoff);
            });
        Field("Color", "Multiplies the texture.", () =>
        {
            if (ColorField("##color", material.Color, alpha: true) is { } c) doc.Edit(m => m.Color = c);
        });

        W.Spacing(4);
        W.Caption("On meshes");
        Field("Shading", "How it answers to light.", () =>
        {
            if (!W.BeginCombo("##shading", Shadings.First(s => s.Shading == material.Shading).Name)) return;
            foreach (var (shading, name, description) in Shadings)
            {
                if (ImGui.Selectable(name, shading == material.Shading)) doc.Edit(m => m.Shading = shading);
                if (ImGui.IsItemHovered()) W.Tooltip(description);
            }
            ImGui.EndCombo();
        });
        if (material.Shading == MaterialShading.Pbr)
            Field("Metallic", "0: wood, stone, plastic. 1: bare metal.", () =>
            {
                float metallic = material.Metallic;
                if (ImGui.SliderFloat("##metallic", ref metallic, 0, 1, "%.2f", ImGuiSliderFlags.AlwaysClamp)) doc.Edit(m => m.Metallic = metallic);
            });
        if (material.Shading != MaterialShading.Unlit)
            Field("Roughness", "0: polished, with small sharp highlights. 1: matte.", () =>
            {
                float roughness = material.Roughness;
                if (ImGui.SliderFloat("##roughness", ref roughness, 0, 1, "%.2f", ImGuiSliderFlags.AlwaysClamp)) doc.Edit(m => m.Roughness = roughness);
            });
        if (material.Shading == MaterialShading.Toon)
            Field("Steps", "Steps of brightness between shadow and full light.", () =>
            {
                int steps = material.ToonSteps;
                if (ImGui.SliderInt("##steps", ref steps, 1, 6, "%d", ImGuiSliderFlags.AlwaysClamp)) doc.Edit(m => m.ToonSteps = steps);
            });
        Field("Texture", "None: the model's own texture and colors stay. Sprites always show their own image.", () =>
        {
            if (PickAsset("##texture", TextureExtensions, material.Texture) is { } picked) doc.Edit(m => m.Texture = picked);
        });
        Field("Normal Map", "Small bumps as directions: a bluish image (OpenGL style, green is up). None: the model's own, unless Texture is set.", () =>
        {
            if (PickAsset("##normalmap", TextureExtensions, material.NormalMap) is { } picked) doc.Edit(m => m.NormalMap = picked);
        });
        Field("Strength", "How strong the bumps are, the model's own too.", () =>
        {
            float v = material.NormalStrength;
            if (ImGui.SliderFloat("##normalstrength", ref v, 0, 2, "%.2f")) doc.Edit(m => m.NormalStrength = v);
        });
        if (material.Shading == MaterialShading.Pbr)
        {
            Field("Surface Map", "Green multiplies Roughness and blue Metallic, as in glTF. Set both to 1 to take them from the image.", () =>
            {
                if (PickAsset("##surfacemap", TextureExtensions, material.SurfaceMap) is { } picked) doc.Edit(m => m.SurfaceMap = picked);
            });
            Field("Occlusion Map", "Red is how much soft light reaches corners and cracks. It may be the same image as the Surface Map.", () =>
            {
                if (PickAsset("##occlusionmap", TextureExtensions, material.OcclusionMap) is { } picked) doc.Edit(m => m.OcclusionMap = picked);
            });
            Field("Occlusion", "How much the occlusion map darkens, the model's own too.", () =>
            {
                float v = material.OcclusionStrength;
                if (ImGui.SliderFloat("##occlusion", ref v, 0, 1, "%.2f", ImGuiSliderFlags.AlwaysClamp)) doc.Edit(m => m.OcclusionStrength = v);
            });
        }
        Field("Tiling", "How often the texture repeats. Turn on Repeat in the image's import settings.", () =>
        {
            var v = material.Tiling;
            if (ImGui.DragFloat2("##tiling", ref v, 0.02f, 0, 0, "%.2f")) doc.Edit(m => m.Tiling = v);
        });
        Field("Offset", "Moves the texture.", () =>
        {
            var v = material.Offset;
            if (ImGui.DragFloat2("##offset", ref v, 0.01f, 0, 0, "%.2f")) doc.Edit(m => m.Offset = v);
        });
        Field("Emissive", "Light the surface gives off by itself.", () =>
        {
            if (ColorField("##emissive", material.Emissive, alpha: false) is { } c) doc.Edit(m => m.Emissive = c);
        });
        Field("Double Sided", "Show the back of faces too: leaves, cloth, paper.", () =>
        {
            bool on = material.DoubleSided;
            if (W.Switch("##doublesided", ref on)) doc.Edit(m => m.DoubleSided = on);
        });

        if (material.Shader.Length > 0) DrawShaderParameters(doc);
        ImGui.PopID();
    }

    void DrawShaderParameters(MaterialDocument doc)
    {
        var material = doc.Material;
        W.SectionTitle("Shader parameters", "Bold: set in this material. Right-click a name for the shader's default.");
        W.Spacing(4);
        bool broken = DrawShaderError(material.Shader);
        var info = Materials.Shader(material.Shader)?.Info;
        if (!broken && info is { Parameters.Count: 0 })
            W.Wrapped("This shader has none. Declare them in a struct at @group(2).", Theme.TextMuted, ImGui.GetContentRegionAvail().X, Theme.Small);
        foreach (var p in info?.Parameters ?? [])
        {
            bool set = p.Kind == ShaderParameterKind.Texture ? material.Textures.ContainsKey(p.Name)
                : material.Numbers.TryGetValue(p.Name, out var own) && own.Length == p.Components;
            ImGui.PushID(p.Name);
            Field(p.Label, p.Tooltip, () => ParameterField(doc, p), set, () => doc.Edit(m => m.Reset(p.Name)));
            ImGui.PopID();
        }
        W.Spacing(6);
        if (W.OutlineButton("##editshader", Icon.Shader, "Edit shader", ImGui.GetContentRegionAvail().X)) OpenExternally(Assets.Path(material.Shader));
    }

    /// <summary>The compile error of a shader in red, if it has one.</summary>
    bool DrawShaderError(string asset)
    {
        var error = ShaderError?.Invoke(asset) ?? Materials.Shader(asset)?.Error ?? (File.Exists(Assets.Path(asset)) ? null : "The file is missing.");
        if (error is null) return false;
        W.Wrapped(error.Trim(), Theme.Danger, ImGui.GetContentRegionAvail().X, Theme.Small);
        W.Spacing(6);
        return true;
    }

    void ParameterField(MaterialDocument doc, ShaderParameter p)
    {
        if (p.Kind == ShaderParameterKind.Texture)
        {
            if (PickAsset("##value", TextureExtensions, doc.Material.Textures.GetValueOrDefault(p.Name, "")) is { } picked)
                doc.Edit(m => m.SetTexture(p.Name, picked));
            return;
        }
        float[] v = [.. MaterialShader.ValueOf(doc.Material, p)]; // the widgets write into it
        bool changed = false;
        switch (p.Kind)
        {
            case ShaderParameterKind.Toggle:
                bool on = v[0] != 0;
                changed = W.Switch("##value", ref on);
                v[0] = on ? 1 : 0;
                break;
            case ShaderParameterKind.Color:
                if (ColorField("##value", new Color(v[0], v[1], v[2], v.Length > 3 ? v[3] : 1), alpha: v.Length > 3) is { } c)
                {
                    float[] rgba = [c.R, c.G, c.B, c.A];
                    v = rgba[..v.Length];
                    changed = true;
                }
                break;
            case ShaderParameterKind.Int or ShaderParameterKind.UInt:
                int n = (int)v[0];
                int min = p.Kind == ShaderParameterKind.UInt ? 0 : int.MinValue;
                changed = p.Range is { } r
                    ? ImGui.SliderInt("##value", ref n, (int)r.Min, (int)r.Max, "%d", ImGuiSliderFlags.AlwaysClamp)
                    : ImGui.DragInt("##value", ref n, 0.1f);
                v[0] = Math.Max(n, min);
                break;
            default:
                var flags = ImGuiSliderFlags.None;
                if (p.Range is { } range)
                    changed = v.Length switch
                    {
                        1 => ImGui.SliderFloat("##value", ref v[0], range.Min, range.Max, "%.2f", flags),
                        2 => ImGui.SliderFloat2("##value", ref AsVector2(v), range.Min, range.Max, "%.2f", flags),
                        3 => ImGui.SliderFloat3("##value", ref AsVector3(v), range.Min, range.Max, "%.2f", flags),
                        _ => ImGui.SliderFloat4("##value", ref AsVector4(v), range.Min, range.Max, "%.2f", flags),
                    };
                else
                    changed = v.Length switch
                    {
                        1 => ImGui.DragFloat("##value", ref v[0], 0.02f, 0, 0, "%.2f"),
                        2 => ImGui.DragFloat2("##value", ref AsVector2(v), 0.02f, 0, 0, "%.2f"),
                        3 => ImGui.DragFloat3("##value", ref AsVector3(v), 0.02f, 0, 0, "%.2f"),
                        _ => ImGui.DragFloat4("##value", ref AsVector4(v), 0.02f, 0, 0, "%.2f"),
                    };
                break;
        }
        if (changed) doc.Edit(m => m.SetNumbers(p.Name, v));
    }

    static ref Vector2 AsVector2(float[] v) => ref System.Runtime.InteropServices.MemoryMarshal.Cast<float, Vector2>(v.AsSpan())[0];
    static ref Vector3 AsVector3(float[] v) => ref System.Runtime.InteropServices.MemoryMarshal.Cast<float, Vector3>(v.AsSpan())[0];
    static ref Vector4 AsVector4(float[] v) => ref System.Runtime.InteropServices.MemoryMarshal.Cast<float, Vector4>(v.AsSpan())[0];

    static Color? ColorField(string id, Color color, bool alpha)
    {
        var srgb = SceneEditor.ToSrgb(color);
        var flags = alpha ? ImGuiColorEditFlags.AlphaBar | ImGuiColorEditFlags.AlphaPreviewHalf : ImGuiColorEditFlags.NoAlpha;
        return ImGui.ColorEdit4(id, ref srgb, flags | ImGuiColorEditFlags.DisplayHex) ? SceneEditor.FromSrgb(srgb) : null;
    }

    string? PickAsset(string id, string[] extensions, string current)
    {
        if (AssetField is not null) return AssetField(id, extensions, current);
        var text = current;
        return ImGui.InputText(id, ref text, 1024) ? text : null;
    }

    /// <summary>A name on the left and a control on the right, like the fields of components.</summary>
    static void Field(string label, string? tooltip, Action control, bool bold = false, Action? reset = null)
    {
        float width = ImGui.GetContentRegionAvail().X, labelWidth = MathF.Min(width * 0.4f, Theme.S(130));
        float start = ImGui.GetCursorPosX();
        ImGui.AlignTextToFramePadding();
        W.Text(label, bold ? Theme.Text : Theme.TextSecondary, bold ? Theme.Medium : Theme.Regular);
        if (tooltip is not null && ImGui.IsItemHovered()) W.Tooltip(tooltip);
        if (bold && reset is not null && ImGui.BeginPopupContextItem($"##reset{label}"))
        {
            if (MenuRow(Icon.Pencil, "Use the shader's default")) reset();
            ImGui.EndPopup();
        }
        ImGui.SameLine(start + labelWidth);
        ImGui.SetNextItemWidth(width - labelWidth);
        ImGui.PushFont(Theme.Regular);
        control();
        ImGui.PopFont();
    }
}
