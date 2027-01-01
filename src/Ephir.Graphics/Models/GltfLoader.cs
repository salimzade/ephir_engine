using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json.Nodes;

namespace Ephir.Graphics;

/// <summary>
/// Reads glTF 2.0 models: <c>.glb</c> (one binary file, what Blender exports by default) and <c>.gltf</c>
/// (JSON with embedded or separate buffers and images). Meshes, materials, textures, the node tree, skins and
/// animations of nodes are read, also from compressed files (Draco, meshopt); shape keys (morph targets) are not.
/// </summary>
public static class GltfLoader
{
    const uint GlbMagic = 0x46546C67, ChunkJson = 0x4E4F534A, ChunkBin = 0x004E4942;

    static readonly HashSet<string> SupportedRequired =
    [
        "KHR_materials_unlit", "KHR_texture_transform", "KHR_materials_emissive_strength", "KHR_mesh_quantization",
        "KHR_draco_mesh_compression", "EXT_meshopt_compression", "KHR_meshopt_compression",
    ];

    /// <summary>Reads files next to a model in the Assets folder (or the pack), for <see cref="Load"/>.</summary>
    public static Func<string, byte[]> Neighbors(string assetPath)
    {
        var folder = Path.GetDirectoryName(assetPath) ?? "";
        return uri => Assets.ReadBytes(Path.Combine(folder, uri).Replace('\\', '/'));
    }

    /// <param name="file">The .glb or .gltf file's bytes.</param>
    /// <param name="readRelative">Reads a file next to the model (a <c>.bin</c> buffer or an image), by its URI.</param>
    /// <param name="imagesOnly">Read only the materials and textures.</param>
    public static ModelData Load(byte[] file, Func<string, byte[]>? readRelative = null, bool imagesOnly = false)
    {
        readRelative ??= uri => throw new FileNotFoundException($"'{uri}' is a separate file; this model can't read files next to it.");
        JsonObject root;
        Memory<byte>? bin = null;
        if (file.Length >= 12 && BinaryPrimitives.ReadUInt32LittleEndian(file) == GlbMagic)
            (root, bin) = ReadGlb(file);
        else
            root = JsonNode.Parse(file) as JsonObject ?? throw new InvalidDataException("Not a glTF file: no JSON object.");

        if (root["asset"]?["version"]?.GetValue<string>() is { } version && !version.StartsWith('2'))
            throw new InvalidDataException($"glTF {version} is not supported, only 2.0.");
        foreach (var ext in Array(root, "extensionsRequired"))
        {
            var name = ext!.GetValue<string>();
            if (!SupportedRequired.Contains(name))
                throw new NotSupportedException($"The model needs the glTF extension {name}, which Ephir can't read yet.");
        }

        var reader = new Reader(root, bin, readRelative);
        var materials = Array(root, "materials").Select(m => Material((JsonObject)m!)).ToList();
        var textures = Array(root, "textures").Select((t, i) => reader.Texture((JsonObject)t!, i)).ToList();
        if (imagesOnly) return new ModelData { Textures = textures, Materials = materials };
        var model = new ModelData
        {
            Textures = textures,
            Materials = materials,
            Meshes = Array(root, "meshes").Select((m, i) => reader.Mesh((JsonObject)m!, i, materials)).ToList(),
            Nodes = Array(root, "nodes").Select((n, i) => Node((JsonObject)n!, i)).ToList(),
            Skins = Array(root, "skins").Select((s, i) => reader.Skin((JsonObject)s!, i)).ToList(),
            Clips = Array(root, "animations").Select((a, i) => reader.Clip((JsonObject)a!, i)).ToList(),
        };
        CheckSkins(model);
        int sceneIndex = root["scene"]?.GetValue<int>() ?? 0;
        var scenes = Array(root, "scenes");
        int[] roots;
        if (sceneIndex < scenes.Count)
            roots = Array((JsonObject)scenes[sceneIndex]!, "nodes").Select(n => n!.GetValue<int>()).ToArray();
        else
        {
            // No scene: every node that is nobody's child is a root.
            var children = model.Nodes.SelectMany(n => n.Children).ToHashSet();
            roots = Enumerable.Range(0, model.Nodes.Count).Where(i => !children.Contains(i)).ToArray();
        }
        return new ModelData { Nodes = model.Nodes, Roots = roots, Meshes = model.Meshes, Materials = model.Materials, Textures = model.Textures, Skins = model.Skins, Clips = model.Clips };
    }

    /// <summary>Joints that don't exist would be read past the end of arrays later.</summary>
    static void CheckSkins(ModelData model)
    {
        foreach (var skin in model.Skins)
            if (skin.Joints.Any(j => j < 0 || j >= model.Nodes.Count)) throw new InvalidDataException($"Skin '{skin.Name}' has a joint that isn't a node of the model.");
        foreach (var node in model.Nodes)
        {
            if (node.Skin < 0 || node.Mesh < 0 || node.Mesh >= model.Meshes.Count) continue;
            if (node.Skin >= model.Skins.Count) throw new InvalidDataException($"Node '{node.Name}' has a skin that isn't in the file.");
            int joints = model.Skins[node.Skin].Joints.Length;
            foreach (var part in model.Meshes[node.Mesh].Parts)
            foreach (var v in part.Skin ?? [])
                if (v.Joint0 >= joints || v.Joint1 >= joints || v.Joint2 >= joints || v.Joint3 >= joints)
                    throw new InvalidDataException($"Mesh '{model.Meshes[node.Mesh].Name}' uses a joint that its skin doesn't have.");
        }
    }

    static (JsonObject Json, Memory<byte>? Bin) ReadGlb(byte[] file)
    {
        uint version = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(4));
        if (version != 2) throw new InvalidDataException($"GLB version {version} is not supported, only 2.");
        int length = (int)Math.Min(BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(8)), (uint)file.Length);
        JsonObject? json = null;
        Memory<byte>? bin = null;
        int at = 12;
        while (at + 8 <= length)
        {
            int size = (int)BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(at));
            uint type = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(at + 4));
            at += 8;
            if (size < 0 || at + size > length) throw new InvalidDataException("The GLB file is cut short.");
            if (type == ChunkJson && json is null) json = JsonNode.Parse(file.AsSpan(at, size)) as JsonObject;
            else if (type == ChunkBin && bin is null) bin = file.AsMemory(at, size);
            at += (size + 3) & ~3;
        }
        return (json ?? throw new InvalidDataException("The GLB file has no JSON chunk."), bin);
    }

    static JsonArray Array(JsonObject o, string name) => o[name] as JsonArray ?? [];

    static float F(JsonNode? n, float fallback) => n is null ? fallback : n.GetValue<float>();

    static Vector2 V2(JsonNode? n, Vector2 fallback) =>
        n is JsonArray { Count: >= 2 } a ? new Vector2(a[0]!.GetValue<float>(), a[1]!.GetValue<float>()) : fallback;

    static Vector3 V3(JsonNode? n, Vector3 fallback) =>
        n is JsonArray { Count: >= 3 } a ? new Vector3(a[0]!.GetValue<float>(), a[1]!.GetValue<float>(), a[2]!.GetValue<float>()) : fallback;

    static Vector4 V4(JsonNode? n, Vector4 fallback) =>
        n is JsonArray { Count: >= 4 } a
            ? new Vector4(a[0]!.GetValue<float>(), a[1]!.GetValue<float>(), a[2]!.GetValue<float>(), a[3]!.GetValue<float>())
            : fallback;

    static ModelNode Node(JsonObject n, int index)
    {
        var name = n["name"]?.GetValue<string>() ?? $"Node {index}";
        int mesh = n["mesh"]?.GetValue<int>() ?? -1, skin = n["skin"]?.GetValue<int>() ?? -1;
        int[] children = Array(n, "children").Select(c => c!.GetValue<int>()).ToArray();
        if (n["matrix"] is JsonArray { Count: 16 } m)
        {
            // Column-major in the file; System.Numerics uses rows, so the file's columns are our rows.
            var v = m.Select(x => x!.GetValue<float>()).ToArray();
            var matrix = new Matrix4x4(v[0], v[1], v[2], v[3], v[4], v[5], v[6], v[7], v[8], v[9], v[10], v[11], v[12], v[13], v[14], v[15]);
            if (Matrix4x4.Decompose(matrix, out var scale, out var rotation, out var translation))
                return new ModelNode { Name = name, Mesh = mesh, Skin = skin, Children = children, Translation = translation, Rotation = rotation, Scale = scale };
            return new ModelNode { Name = name, Mesh = mesh, Skin = skin, Children = children, Translation = matrix.Translation };
        }
        var r = V4(n["rotation"], new Vector4(0, 0, 0, 1));
        return new ModelNode
        {
            Name = name,
            Mesh = mesh,
            Skin = skin,
            Children = children,
            Translation = V3(n["translation"], Vector3.Zero),
            Rotation = Quaternion.Normalize(new Quaternion(r.X, r.Y, r.Z, r.W)),
            Scale = V3(n["scale"], Vector3.One),
        };
    }

    /// <summary>
    /// KHR_texture_transform as a matrix: scale, then rotate, then move. The rotation is counter-clockwise as seen on the
    /// image (V points down), as in the extension's text and examples; its GLSL snippet turns the other way.
    /// </summary>
    static Matrix3x2 UvTransform(JsonNode? t)
    {
        if (t is null) return Matrix3x2.Identity;
        var offset = V2(t["offset"], Vector2.Zero);
        var scale = V2(t["scale"], Vector2.One);
        var (sin, cos) = MathF.SinCos(F(t["rotation"], 0f));
        return new Matrix3x2(cos * scale.X, -sin * scale.X, sin * scale.Y, cos * scale.Y, offset.X, offset.Y);
    }

    static ModelMaterial Material(JsonObject m)
    {
        var pbr = m["pbrMetallicRoughness"] as JsonObject;
        JsonNode? baseTexture = pbr?["baseColorTexture"], surface = pbr?["metallicRoughnessTexture"], normal = m["normalTexture"],
            occlusion = m["occlusionTexture"];
        // One set of coordinates and one transform for all of a material's textures: exporters nearly always write them so.
        // A texture on another set would land in the wrong places and is left out.
        static JsonNode? TransformOf(JsonNode? texture) => texture?["extensions"]?["KHR_texture_transform"];
        static int SetOf(JsonNode? texture) => (TransformOf(texture)?["texCoord"] ?? texture?["texCoord"])?.GetValue<int>() ?? 0;
        var first = baseTexture ?? surface ?? normal ?? occlusion;
        int Index(JsonNode? texture)
        {
            if (texture?["index"]?.GetValue<int>() is not { } index) return -1;
            if (SetOf(texture) == SetOf(first)) return index;
            Log.Warn($"Material '{m["name"]}': a texture with other texture coordinates than the first one is left out.");
            return -1;
        }
        var ext = m["extensions"] as JsonObject;
        float emissiveStrength = F(ext?["KHR_materials_emissive_strength"]?["emissiveStrength"], 1f);
        return new ModelMaterial
        {
            Name = m["name"]?.GetValue<string>() ?? "",
            BaseColor = V4(pbr?["baseColorFactor"], Vector4.One),
            BaseColorTexture = Index(baseTexture),
            UvTransform = UvTransform(TransformOf(first)),
            UvSet = SetOf(first),
            Metallic = F(pbr?["metallicFactor"], 1f),
            Roughness = F(pbr?["roughnessFactor"], 1f),
            MetallicRoughnessTexture = Index(surface),
            NormalTexture = Index(normal),
            NormalScale = F(normal?["scale"], 1f),
            OcclusionTexture = Index(occlusion),
            OcclusionStrength = F(occlusion?["strength"], 1f),
            Emissive = V3(m["emissiveFactor"], Vector3.Zero) * emissiveStrength,
            AlphaMode = m["alphaMode"]?.GetValue<string>() switch
            {
                "MASK" => MaterialAlphaMode.Mask,
                "BLEND" => MaterialAlphaMode.Blend,
                _ => MaterialAlphaMode.Opaque,
            },
            AlphaCutoff = F(m["alphaCutoff"], 0.5f),
            DoubleSided = m["doubleSided"]?.GetValue<bool>() ?? false,
            Unlit = ext?["KHR_materials_unlit"] is not null,
        };
    }

    /// <summary>Reads buffers, accessors and images; keeps the buffers it has loaded.</summary>
    sealed class Reader(JsonObject root, Memory<byte>? bin, Func<string, byte[]> readRelative)
    {
        readonly Dictionary<int, Memory<byte>> _buffers = [];
        readonly Dictionary<int, byte[]> _unpacked = [];

        Memory<byte> Buffer(int index)
        {
            if (_buffers.TryGetValue(index, out var data)) return data;
            var b = (JsonObject)Array(root, "buffers")[index]!;
            var uri = b["uri"]?.GetValue<string>();
            data = uri is null
                ? bin ?? throw new InvalidDataException($"Buffer {index} has no data (no URI and no GLB binary chunk).")
                : ReadUri(uri);
            return _buffers[index] = data;
        }

        byte[] ReadUri(string uri)
        {
            if (uri.StartsWith("data:", StringComparison.Ordinal))
            {
                int comma = uri.IndexOf(',');
                if (comma < 0 || !uri.AsSpan(0, comma).EndsWith(";base64")) throw new InvalidDataException("Only base64 data URIs are supported.");
                return Convert.FromBase64String(uri[(comma + 1)..]);
            }
            return readRelative(Uri.UnescapeDataString(uri));
        }

        ReadOnlySpan<byte> BufferView(int index, out int stride)
        {
            var v = (JsonObject)Array(root, "bufferViews")[index]!;
            // A compressed view's own buffer is only for readers that don't know the compression, and is often missing.
            if ((v["extensions"]?["EXT_meshopt_compression"] ?? v["extensions"]?["KHR_meshopt_compression"]) is JsonObject packed)
            {
                stride = v["byteStride"]?.GetValue<int>() ?? 0;
                if (_unpacked.TryGetValue(index, out var known)) return known;
                return _unpacked[index] = MeshoptDecoder.Decode(Part(packed, index), packed["count"]!.GetValue<int>(), packed["byteStride"]!.GetValue<int>(),
                    packed["mode"]!.GetValue<string>(), packed["filter"]?.GetValue<string>() ?? "NONE");
            }
            stride = v["byteStride"]?.GetValue<int>() ?? 0;
            return Part(v, index);
        }

        ReadOnlySpan<byte> Part(JsonObject v, int index)
        {
            var data = Buffer(v["buffer"]!.GetValue<int>()).Span;
            int offset = v["byteOffset"]?.GetValue<int>() ?? 0;
            int length = v["byteLength"]!.GetValue<int>();
            if (offset < 0 || length < 0 || offset > data.Length - length) throw new InvalidDataException($"Buffer view {index} is outside its buffer.");
            return data.Slice(offset, length);
        }

        static int Components(string type) => type switch
        {
            "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT2" => 4, "MAT3" => 9, "MAT4" => 16,
            _ => throw new InvalidDataException($"Unknown accessor type {type}."),
        };

        static int ComponentSize(int componentType) => componentType switch
        {
            5120 or 5121 => 1, 5122 or 5123 => 2, 5125 or 5126 => 4,
            _ => throw new InvalidDataException($"Unknown component type {componentType}."),
        };

        static float ReadComponent(ReadOnlySpan<byte> s, int componentType, bool normalized) => componentType switch
        {
            5126 => BinaryPrimitives.ReadSingleLittleEndian(s),
            5121 => normalized ? s[0] / 255f : s[0],
            5120 => normalized ? Math.Max((sbyte)s[0] / 127f, -1f) : (sbyte)s[0],
            5123 => normalized ? BinaryPrimitives.ReadUInt16LittleEndian(s) / 65535f : BinaryPrimitives.ReadUInt16LittleEndian(s),
            5122 => normalized ? Math.Max(BinaryPrimitives.ReadInt16LittleEndian(s) / 32767f, -1f) : BinaryPrimitives.ReadInt16LittleEndian(s),
            5125 => BinaryPrimitives.ReadUInt32LittleEndian(s),
            _ => 0,
        };

        /// <summary>An accessor's values as floats, <c>count × components</c> of them.</summary>
        public float[] Floats(int index, out int components)
        {
            var a = (JsonObject)Array(root, "accessors")[index]!;
            int count = a["count"]!.GetValue<int>();
            components = Components(a["type"]!.GetValue<string>());
            int componentType = a["componentType"]!.GetValue<int>();
            bool normalized = a["normalized"]?.GetValue<bool>() ?? false;
            var result = new float[count * components];
            int elementSize = ComponentSize(componentType) * components;

            if (a["bufferView"] is { } viewNode)
            {
                var view = BufferView(viewNode.GetValue<int>(), out int stride);
                int offset = a["byteOffset"]?.GetValue<int>() ?? 0;
                if (stride == 0) stride = elementSize;
                int size = ComponentSize(componentType);
                if (count > 0 && offset + (count - 1L) * stride + elementSize > view.Length)
                    throw new InvalidDataException($"Accessor {index} reads past its buffer view.");
                if (componentType == 5126 && stride == elementSize && BitConverter.IsLittleEndian)
                    view.Slice(offset, count * elementSize).CopyTo(MemoryMarshal.AsBytes(result.AsSpan()));
                else for (int i = 0; i < count; i++)
                for (int c = 0; c < components; c++)
                    result[i * components + c] = ReadComponent(view[(offset + i * stride + c * size)..], componentType, normalized);
            }

            if (a["sparse"] is JsonObject sparse)
            {
                int n = sparse["count"]!.GetValue<int>();
                var idx = (JsonObject)sparse["indices"]!;
                var vals = (JsonObject)sparse["values"]!;
                var idxView = BufferView(idx["bufferView"]!.GetValue<int>(), out _)[(idx["byteOffset"]?.GetValue<int>() ?? 0)..];
                var valView = BufferView(vals["bufferView"]!.GetValue<int>(), out _)[(vals["byteOffset"]?.GetValue<int>() ?? 0)..];
                int idxType = idx["componentType"]!.GetValue<int>();
                int idxSize = ComponentSize(idxType), size = ComponentSize(componentType);
                for (int i = 0; i < n; i++)
                {
                    int target = (int)ReadComponent(idxView[(i * idxSize)..], idxType, false);
                    if (target < 0 || target >= count) continue;
                    for (int c = 0; c < components; c++)
                        result[target * components + c] = ReadComponent(valView[((i * components + c) * size)..], componentType, normalized);
                }
            }
            return result;
        }

        uint[] Indices(int index)
        {
            var a = (JsonObject)Array(root, "accessors")[index]!;
            int componentType = a["componentType"]!.GetValue<int>();
            if (a["sparse"] is null && a["bufferView"] is { } viewNode && componentType is 5121 or 5123 or 5125)
            {
                // Not through floats, which can't hold every index of a mesh with more than 16 million vertices.
                int count = a["count"]!.GetValue<int>(), size = ComponentSize(componentType), offset = a["byteOffset"]?.GetValue<int>() ?? 0;
                var view = BufferView(viewNode.GetValue<int>(), out int stride);
                if (stride == 0) stride = size;
                if (count > 0 && offset + (count - 1L) * stride + size > view.Length) throw new InvalidDataException($"Accessor {index} reads past its buffer view.");
                var indices = new uint[count];
                view = view[offset..];
                if (size == 4 && stride == 4 && BitConverter.IsLittleEndian) view[..(count * 4)].CopyTo(MemoryMarshal.AsBytes(indices.AsSpan()));
                else
                    for (int i = 0; i < count; i++)
                        indices[i] = size switch
                        {
                            1 => view[i * stride],
                            2 => BinaryPrimitives.ReadUInt16LittleEndian(view[(i * stride)..]),
                            _ => BinaryPrimitives.ReadUInt32LittleEndian(view[(i * stride)..]),
                        };
                return indices;
            }
            var f = Floats(index, out _);
            var result = new uint[f.Length];
            for (int i = 0; i < f.Length; i++) result[i] = (uint)f[i];
            return result;
        }

        /// <summary>The triangles and attributes of a part that is compressed with Draco, or null for a plain one.</summary>
        DracoPart? Draco(JsonObject primitive)
        {
            if (primitive["extensions"]?["KHR_draco_mesh_compression"] is not JsonObject packed) return null;
            var mesh = DracoDecoder.Decode(BufferView(packed["bufferView"]!.GetValue<int>(), out _).ToArray());
            return new DracoPart(mesh, (JsonObject)packed["attributes"]!);
        }

        sealed record DracoPart(DracoMesh Mesh, JsonObject Attributes);

        /// <summary>An attribute's values as floats, from the accessor or, when the part is compressed and has it there, from Draco.</summary>
        float[] Attribute(JsonObject attributes, string name, DracoPart? draco, out int components)
        {
            int accessor = attributes[name]!.GetValue<int>();
            if (draco?.Attributes[name]?.GetValue<int>() is not { } id) return Floats(accessor, out components);
            if (!draco.Mesh.Attributes.TryGetValue(id, out var found)) throw new InvalidDataException($"The model's Draco data has no {name}.");
            components = found.Components;
            var a = (JsonObject)Array(root, "accessors")[accessor]!;
            if (components != Components(a["type"]!.GetValue<string>())) throw new InvalidDataException($"The model's Draco data has another kind of {name} than the model says.");
            if (a["normalized"]?.GetValue<bool>() != true) return found.Values;
            float one = a["componentType"]!.GetValue<int>() switch { 5120 => 127, 5121 => 255, 5122 => 32767, 5123 => 65535, _ => 1 };
            return one == 1 ? found.Values : System.Array.ConvertAll(found.Values, v => Math.Max(v / one, -1f));
        }

        public MeshData Mesh(JsonObject m, int meshIndex, List<ModelMaterial> materials)
        {
            var name = m["name"]?.GetValue<string>() ?? "";
            var parts = new List<MeshPart>();
            foreach (var p in Array(m, "primitives").Cast<JsonObject>())
            {
                int mode = p["mode"]?.GetValue<int>() ?? 4;
                if (mode is < 4 or > 6)
                {
                    Log.Warn($"Mesh '{name}': points and lines are skipped, only triangles are drawn.");
                    continue;
                }
                var attrs = (JsonObject)p["attributes"]!;
                int material = p["material"]?.GetValue<int>() ?? -1;
                if (attrs["POSITION"] is null) continue;
                var draco = Draco(p);
                var pos = Attribute(attrs, "POSITION", draco, out _);
                int count = pos.Length / 3;
                var vertices = new MeshVertex[count];
                for (int i = 0; i < count; i++)
                    vertices[i] = new MeshVertex(new Vector3(pos[i * 3], pos[i * 3 + 1], pos[i * 3 + 2]), Vector3.Zero, Vector2.Zero);

                bool hasNormals = attrs["NORMAL"] is not null;
                if (hasNormals)
                {
                    var n = Attribute(attrs, "NORMAL", draco, out _);
                    for (int i = 0; i < count && i * 3 + 2 < n.Length; i++) vertices[i].Normal = new Vector3(n[i * 3], n[i * 3 + 1], n[i * 3 + 2]);
                }
                int uvSet = material >= 0 && material < materials.Count ? materials[material].UvSet : 0;
                var uvName = attrs[$"TEXCOORD_{uvSet}"] is null ? "TEXCOORD_0" : $"TEXCOORD_{uvSet}";
                if (attrs[uvName] is not null)
                {
                    var uv = Attribute(attrs, uvName, draco, out _);
                    for (int i = 0; i < count && i * 2 + 1 < uv.Length; i++) vertices[i].Uv = new Vector2(uv[i * 2], uv[i * 2 + 1]);
                }
                if (attrs["COLOR_0"] is not null)
                {
                    var col = Attribute(attrs, "COLOR_0", draco, out int cc);
                    for (int i = 0; i < count && (i + 1) * cc <= col.Length; i++)
                        vertices[i].Color = new Vector4(col[i * cc], col[i * cc + 1], col[i * cc + 2], cc == 4 ? col[i * cc + 3] : 1f);
                }

                uint[] indices = draco is not null ? draco.Mesh.Indices : p["indices"] is { } iNode ? Indices(iNode.GetValue<int>()) : Enumerable.Range(0, count).Select(i => (uint)i).ToArray();
                if (draco is null) indices = mode switch // Draco always has separate triangles
                {
                    5 => FromStrip(indices),
                    6 => FromFan(indices),
                    _ => indices,
                };
                if (indices.Length % 3 != 0) indices = indices[..(indices.Length / 3 * 3)];
                foreach (var i in indices)
                    if (i >= count) throw new InvalidDataException($"Mesh '{name}' has an index past its vertices.");
                if (!hasNormals) ComputeNormals(vertices, indices);
                parts.Add(MeshPart.Create(vertices, indices, material, Influences(attrs, count, draco)));
            }
            return new MeshData { Name = name.Length > 0 ? name : $"Mesh {meshIndex}", Parts = parts };
        }

        /// <summary>Joints and weights, four per set; a file with more sets keeps the strongest four of each vertex.</summary>
        SkinVertex[]? Influences(JsonObject attrs, int count, DracoPart? draco)
        {
            var sets = new List<(float[] Joints, float[] Weights)>();
            while (attrs[$"JOINTS_{sets.Count}"] is not null && attrs[$"WEIGHTS_{sets.Count}"] is not null)
            {
                var set = (Joints: Attribute(attrs, $"JOINTS_{sets.Count}", draco, out int jc), Weights: Attribute(attrs, $"WEIGHTS_{sets.Count}", draco, out int wc));
                if (jc != 4 || wc != 4 || set.Joints.Length < count * 4 || set.Weights.Length < count * 4)
                    throw new InvalidDataException("A mesh has fewer joints or weights than vertices.");
                sets.Add(set);
            }
            if (sets.Count == 0) return null;
            var result = new SkinVertex[count];
            var joints = new int[sets.Count * 4];
            var weights = new float[sets.Count * 4];
            for (int v = 0; v < count; v++)
            {
                for (int i = 0; i < joints.Length; i++)
                    (joints[i], weights[i]) = ((int)sets[i / 4].Joints[v * 4 + i % 4], sets[i / 4].Weights[v * 4 + i % 4]);
                result[v] = SkinVertex.Create(joints, weights);
            }
            return result;
        }

        public ModelSkin Skin(JsonObject s, int index)
        {
            var joints = Array(s, "joints").Select(j => j!.GetValue<int>()).ToArray();
            var inverse = new Matrix4x4[joints.Length];
            System.Array.Fill(inverse, Matrix4x4.Identity);
            if (s["inverseBindMatrices"] is { } node)
            {
                var f = Floats(node.GetValue<int>(), out int components);
                if (components != 16 || f.Length < joints.Length * 16) throw new InvalidDataException($"Skin {index} has fewer matrices than joints.");
                // Column-major in the file: its columns are our rows, as for nodes.
                f.AsSpan(0, joints.Length * 16).CopyTo(System.Runtime.InteropServices.MemoryMarshal.Cast<Matrix4x4, float>(inverse.AsSpan()));
            }
            return new ModelSkin { Name = s["name"]?.GetValue<string>() ?? $"Skin {index}", Joints = joints, InverseBinds = inverse };
        }

        /// <summary>An animation. It starts at its first key, wherever that is on the timeline it was made on.</summary>
        public ModelClip Clip(JsonObject a, int index)
        {
            var name = a["name"]?.GetValue<string>() is { Length: > 0 } given ? given : $"Animation {index}";
            var samplers = Array(a, "samplers");
            var tracks = new List<ModelTrack>();
            bool shapeKeys = false;
            foreach (var c in Array(a, "channels").Cast<JsonObject>())
            {
                // A channel without a node is for extensions.
                if (c["target"]?["node"]?.GetValue<int>() is not { } node || node < 0 || node >= Array(root, "nodes").Count) continue;
                var target = c["target"]!["path"]?.GetValue<string>() switch
                {
                    "translation" => NodeParts.Translation,
                    "rotation" => NodeParts.Rotation,
                    "scale" => NodeParts.Scale,
                    _ => NodeParts.None,
                };
                if (target == NodeParts.None)
                {
                    shapeKeys = true;
                    continue;
                }
                var sampler = (JsonObject)samplers[c["sampler"]!.GetValue<int>()]!;
                var interpolation = sampler["interpolation"]?.GetValue<string>() switch
                {
                    "STEP" => TrackInterpolation.Step,
                    "CUBICSPLINE" => TrackInterpolation.CubicSpline,
                    _ => TrackInterpolation.Linear,
                };
                var times = Floats(sampler["input"]!.GetValue<int>(), out _);
                var f = Floats(sampler["output"]!.GetValue<int>(), out int components);
                int values = times.Length * (interpolation == TrackInterpolation.CubicSpline ? 3 : 1);
                if (times.Length == 0 || components != (target == NodeParts.Rotation ? 4 : 3) || f.Length < values * components)
                {
                    Log.Warn($"Animation '{name}': a track without the right number of values is left out.");
                    continue;
                }
                var v = new Vector4[values];
                for (int i = 0; i < values; i++)
                    v[i] = new Vector4(f[i * components], f[i * components + 1], f[i * components + 2], components == 4 ? f[i * components + 3] : 0);
                tracks.Add(new ModelTrack { Node = node, Target = target, Interpolation = interpolation, Times = times, Values = v });
            }
            if (shapeKeys) Log.Warn($"Animation '{name}': shape keys are left out, only movement, rotation and scale are played.");
            float start = tracks.Count == 0 ? 0 : tracks.Min(t => t.Times[0]), end = tracks.Count == 0 ? 0 : tracks.Max(t => t.Times[^1]);
            foreach (var t in tracks)
                for (int i = 0; i < t.Times.Length; i++) t.Times[i] -= start;
            return new ModelClip { Name = name, Length = end - start, Tracks = tracks };
        }

        public ModelTexture Texture(JsonObject t, int index)
        {
            int? source = t["source"]?.GetValue<int>();
            var samplerIndex = t["sampler"]?.GetValue<int>();
            var sampler = samplerIndex is { } si && si < Array(root, "samplers").Count ? (JsonObject)Array(root, "samplers")[si]! : null;
            int mag = sampler?["magFilter"]?.GetValue<int>() ?? 9729; // LINEAR
            int wrapS = sampler?["wrapS"]?.GetValue<int>() ?? 10497; // REPEAT
            byte[]? encoded = null;
            string name = $"Texture {index}";
            if (source is null && t["extensions"] is JsonObject { Count: > 0 } other)
                Log.Warn($"{name} is only there as {other.First().Key}; only PNG and JPEG images are read.");
            if (source is { } s && s < Array(root, "images").Count)
            {
                var image = (JsonObject)Array(root, "images")[s]!;
                name = image["name"]?.GetValue<string>() ?? image["uri"]?.GetValue<string>() ?? name;
                try
                {
                    var mime = image["mimeType"]?.GetValue<string>();
                    if (mime is not null and not ("image/png" or "image/jpeg"))
                        Log.Warn($"Texture '{name}' is {mime}; only PNG and JPEG images are read.");
                    else if (image["bufferView"] is { } bv) encoded = BufferView(bv.GetValue<int>(), out _).ToArray();
                    else if (image["uri"]?.GetValue<string>() is { } uri) encoded = ReadUri(uri);
                }
                catch (Exception e) when (e is IOException or InvalidDataException or FormatException)
                {
                    Log.Warn($"Texture '{name}' could not be read: {e.Message}");
                }
            }
            return new ModelTexture { Name = name, Encoded = encoded, Smooth = mag != 9728, Repeat = wrapS != 33071 };
        }
    }

    static uint[] FromStrip(uint[] s)
    {
        var list = new List<uint>();
        for (int i = 0; i + 2 < s.Length; i++)
            if (i % 2 == 0) list.AddRange([s[i], s[i + 1], s[i + 2]]);
            else list.AddRange([s[i + 1], s[i], s[i + 2]]);
        return list.ToArray();
    }

    static uint[] FromFan(uint[] s)
    {
        var list = new List<uint>();
        for (int i = 1; i + 1 < s.Length; i++) list.AddRange([s[0], s[i], s[i + 1]]);
        return list.ToArray();
    }

    /// <summary>Smooth normals from the triangles, for meshes exported without them.</summary>
    public static void ComputeNormals(MeshVertex[] vertices, uint[] indices)
    {
        var sum = new Vector3[vertices.Length];
        for (int i = 0; i + 2 < indices.Length; i += 3)
        {
            uint a = indices[i], b = indices[i + 1], c = indices[i + 2];
            var n = Vector3.Cross(vertices[b].Position - vertices[a].Position, vertices[c].Position - vertices[a].Position);
            sum[a] += n;
            sum[b] += n;
            sum[c] += n;
        }
        for (int i = 0; i < vertices.Length; i++)
            vertices[i].Normal = sum[i].LengthSquared() > 1e-20f ? Vector3.Normalize(sum[i]) : Vector3.UnitY;
    }

    /// <summary>A short description for the editor: "3 meshes · 2 materials · 1 texture".</summary>
    public static string Describe(ModelData model)
    {
        static string N(int n, string one, string many) => $"{n} {(n == 1 ? one : many)}";
        var sb = new StringBuilder(N(model.Meshes.Count, "mesh", "meshes"));
        sb.Append(" · ").Append(N(model.Materials.Count, "material", "materials"));
        if (model.Textures.Count > 0) sb.Append(" · ").Append(N(model.Textures.Count, "texture", "textures"));
        if (model.Skins.Count > 0) sb.Append(" · ").Append(N(model.Skins.Max(s => s.Joints.Length), "bone", "bones"));
        if (model.Clips.Count > 0) sb.Append(" · ").Append(N(model.Clips.Count, "animation", "animations"));
        return sb.ToString();
    }
}
