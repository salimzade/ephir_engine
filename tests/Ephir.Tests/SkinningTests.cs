using System.Numerics;
using System.Text;
using System.Text.Json.Nodes;
using Ephir.Graphics;
using Ephir.Scenes;
using Ephir.Scenes.Animation;
using Ephir.Scenes.Components;

namespace Ephir.Tests;

/// <summary>Skins and clips from glTF, fading between clips, and bones as entities.</summary>
[Collection("ComponentTypes")]
public sealed class SkinningTests : IDisposable
{
    readonly string _root = Directory.CreateTempSubdirectory("ephir-skins-").FullName;
    readonly string _previousRoot = Assets.Root;

    public SkinningTests()
    {
        Assets.Root = _root;
        Models.Forget();
    }

    public void Dispose()
    {
        Models.Forget();
        Assets.Root = _previousRoot;
        Directory.Delete(_root, recursive: true);
    }

    const float Quarter = MathF.PI / 2;
    static readonly float Half = MathF.Sqrt(0.5f);

    /// <summary>
    /// An arm along Y: "Upper" at the origin and "Lower" one up, both bones; a triangle with a corner on each bone and one
    /// shared by both. "Bend" turns Lower by 90° around Z in a second, "Lift" moves Upper up by 2 in two seconds.
    /// </summary>
    static JsonObject Arm()
    {
        var bin = new List<byte>();
        var views = new JsonArray();
        var accessors = new JsonArray();
        int Add(string type, int component, int count, IEnumerable<byte> data)
        {
            while (bin.Count % 4 != 0) bin.Add(0);
            var bytes = data.ToArray();
            views.Add(new JsonObject { ["buffer"] = 0, ["byteOffset"] = bin.Count, ["byteLength"] = bytes.Length });
            bin.AddRange(bytes);
            accessors.Add(new JsonObject { ["bufferView"] = views.Count - 1, ["componentType"] = component, ["count"] = count, ["type"] = type });
            return accessors.Count - 1;
        }
        int Floats(string type, int count, params float[] f) => Add(type, 5126, count, f.SelectMany(BitConverter.GetBytes));
        static float[] Matrix(Matrix4x4 m) => [m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44];

        int position = Floats("VEC3", 3, 0, 0.5f, 0, 0, 2, 0, 1, 1, 0);
        int joints = Add("VEC4", 5121, 3, [0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0]);
        int weights = Floats("VEC4", 3, 1, 0, 0, 0, 1, 0, 0, 0, 0.5f, 0.5f, 0, 0);
        int inverse = Floats("MAT4", 2, [.. Matrix(Matrix4x4.Identity), .. Matrix(Matrix4x4.CreateTranslation(0, -1, 0))]);
        int second = Floats("SCALAR", 2, 0, 1), later = Floats("SCALAR", 2, 1, 3);
        int bend = Floats("VEC4", 2, 0, 0, 0, 1, 0, 0, Half, Half), lift = Floats("VEC3", 2, 0, 0, 0, 0, 2, 0);
        JsonObject Clip(string name, int input, int output, int node, string path) => new()
        {
            ["name"] = name,
            ["samplers"] = new JsonArray(new JsonObject { ["input"] = input, ["output"] = output }),
            ["channels"] = new JsonArray(new JsonObject { ["sampler"] = 0, ["target"] = new JsonObject { ["node"] = node, ["path"] = path } }),
        };
        return new JsonObject
        {
            ["asset"] = new JsonObject { ["version"] = "2.0" },
            ["scene"] = 0,
            ["scenes"] = new JsonArray(new JsonObject { ["nodes"] = new JsonArray(0) }),
            ["nodes"] = new JsonArray(
                new JsonObject { ["name"] = "Armature", ["children"] = new JsonArray(1, 3) },
                new JsonObject { ["name"] = "Upper", ["children"] = new JsonArray(2) },
                new JsonObject { ["name"] = "Lower", ["translation"] = new JsonArray(0, 1, 0) },
                new JsonObject { ["name"] = "Sleeve", ["mesh"] = 0, ["skin"] = 0 }),
            ["skins"] = new JsonArray(new JsonObject { ["joints"] = new JsonArray(1, 2), ["inverseBindMatrices"] = inverse }),
            ["meshes"] = new JsonArray(new JsonObject
            {
                ["name"] = "Sleeve",
                ["primitives"] = new JsonArray(new JsonObject
                {
                    ["attributes"] = new JsonObject { ["POSITION"] = position, ["JOINTS_0"] = joints, ["WEIGHTS_0"] = weights },
                }),
            }),
            ["animations"] = new JsonArray(Clip("Bend", second, bend, 2, "rotation"), Clip("Lift", later, lift, 1, "translation")),
            ["accessors"] = accessors,
            ["bufferViews"] = views,
            ["buffers"] = new JsonArray(new JsonObject
            {
                ["byteLength"] = bin.Count,
                ["uri"] = "data:application/octet-stream;base64," + Convert.ToBase64String(bin.ToArray()),
            }),
        };
    }

    static ModelData Load(JsonObject json) => GltfLoader.Load(Encoding.UTF8.GetBytes(json.ToJsonString()));

    (Scene Scene, Entity Arm, ModelAnimator Animator) Place(Scene? scene = null, Vector3 at = default)
    {
        File.WriteAllText(Path.Combine(_root, "Arm.gltf"), Arm().ToJsonString());
        scene ??= new Scene { IsPlaying = true };
        var arm = Models.Instantiate(scene, "Arm.gltf", null, at);
        return (scene, arm, arm.GetComponent<ModelAnimator>()!);
    }

    static Entity Bone(Entity root, string name) => root.SelfAndDescendants().First(e => e.Name == name);

    /// <summary>The mesh's corners as the shader places them.</summary>
    static Vector3[] Skinned(Entity root)
    {
        var model = Models.Get("Arm.gltf")!;
        var e = Bone(root, "Sleeve");
        var skeleton = Skeleton.Find(e, model, model.Meshes[0])!;
        var world = e.Transform.WorldMatrix;
        var matrices = skeleton.Matrices(ref world).ToArray();
        var part = model.Meshes[0].Parts[0];
        return part.Vertices.Select((v, i) =>
        {
            var sum = Vector3.Zero;
            for (int k = 0; k < 4; k++) sum += Vector3.Transform(v.Position, matrices[part.Skin![i][k].Joint]) * part.Skin[i][k].Weight;
            return Vector3.Transform(sum, world);
        }).ToArray();
    }

    static void Near(Vector3 expected, Vector3 actual, float tolerance = 1e-3f) =>
        Assert.True(Vector3.Distance(expected, actual) < tolerance, $"Expected {expected}, got {actual}");

    // ---------------------------------------------------------------- reading

    [Fact]
    public void Reads_skins_and_clips()
    {
        var model = Load(Arm());
        var skin = Assert.Single(model.Skins);
        Assert.Equal([1, 2], skin.Joints);
        Assert.Equal(new Vector3(0, -1, 0), skin.InverseBinds[1].Translation);
        Assert.Same(skin, model.SkinOf(0));
        var shared = model.Meshes[0].Parts[0].Skin![2];
        Assert.Equal(1f, shared[0].Weight + shared[1].Weight, 6);
        Assert.Equal(0.5f, shared[0].Weight, 1e-4f);
        Assert.Equal(["Bend", "Lift"], model.Clips.Select(c => c.Name));
        Assert.Equal("1 mesh · 0 materials · 2 bones · 2 animations", GltfLoader.Describe(model));
    }

    [Fact]
    public void Reads_the_sandbox_villager_exported_from_Blender()
    {
        var file = Path.Combine(AppContext.BaseDirectory, "../../../../../samples/Ephir.Sandbox/Assets/Models/Villager.glb");
        var model = GltfLoader.Load(File.ReadAllBytes(file));
        Assert.Equal(11, Assert.Single(model.Skins).Joints.Length);
        Assert.Equal(["Idle", "Run", "Walk", "Wave"], model.Clips.Select(c => c.Name).Order());
        Assert.All(model.Clips.SelectMany(c => c.Tracks), t => Assert.Equal(TrackInterpolation.CubicSpline, t.Interpolation));
        foreach (var clip in model.Clips)
        {
            // Made to loop: the last pose is the first one.
            NodePose[] first = [.. model.Nodes.Select(n => n.Rest)], last = [.. first];
            clip.Sample(0, first);
            clip.Sample(clip.Length, last);
            for (int i = 0; i < first.Length; i++)
            {
                Near(first[i].Translation, last[i].Translation);
                Assert.Equal(1, MathF.Abs(Quaternion.Dot(first[i].Rotation, last[i].Rotation)), 1e-4f);
            }
        }
    }

    [Fact]
    public void A_clip_starts_at_its_first_key()
    {
        var lift = Load(Arm()).Clips[1]; // its keys are at 1 and 3 seconds
        Assert.Equal(2, lift.Length);
        Assert.Equal(1, lift.Tracks[0].Sample(1).Y, 1e-5f);
    }

    [Fact]
    public void A_joint_that_does_not_exist_is_refused()
    {
        var json = Arm();
        json["skins"]![0]!["joints"] = new JsonArray(1); // the mesh uses two
        Assert.Throws<InvalidDataException>(() => Load(json));
        json["skins"]![0]!["joints"] = new JsonArray(1, 99);
        Assert.Throws<InvalidDataException>(() => Load(json));
    }

    [Fact]
    public void Keeps_the_four_strongest_influences()
    {
        var v = SkinVertex.Create([1, 2, 3, 4, 5, 6], [0.05f, 0.3f, 0.1f, 0.2f, 0.3f, 0.1f]);
        var all = Enumerable.Range(0, 4).Select(i => v[i]).ToList();
        Assert.Equal(new HashSet<int> { 2, 5, 4 }, all.Take(3).Select(x => x.Joint).ToHashSet());
        Assert.Equal(65535, v.Weight0 + v.Weight1 + v.Weight2 + v.Weight3);
        var none = SkinVertex.Create([7, 0, 0, 0], [0, 0, 0, 0]);
        Assert.Equal((7, 1f), none[0]);
    }

    // ---------------------------------------------------------------- keys

    static ModelTrack Track(NodeParts target, TrackInterpolation interpolation, params Vector4[] values) =>
        new() { Node = 0, Target = target, Interpolation = interpolation, Times = [0, 2], Values = values };

    [Fact]
    public void Step_and_linear_keys()
    {
        Vector4 a = new(1, 0, 0, 0), b = new(3, 0, 0, 0);
        var step = Track(NodeParts.Translation, TrackInterpolation.Step, a, b);
        Assert.Equal(1, step.Sample(1.99f).X);
        Assert.Equal(3, step.Sample(2).X);
        var linear = Track(NodeParts.Translation, TrackInterpolation.Linear, a, b);
        Assert.Equal(1, linear.Sample(-5).X);
        Assert.Equal(1.5f, linear.Sample(0.5f).X, 1e-5f);
        Assert.Equal(3, linear.Sample(50).X);
        Assert.Equal(1, linear.Sample(float.NaN).X);
    }

    [Fact]
    public void Cubic_keys_follow_their_tangents()
    {
        // The curve x = t² from 0 to 2: slope 0 at the start, 4 at the end.
        var track = Track(NodeParts.Translation, TrackInterpolation.CubicSpline,
            default, default, default, new(4, 0, 0, 0), new(4, 0, 0, 0), default);
        foreach (float t in (float[])[0, 0.5f, 1, 1.7f, 2]) Assert.Equal(t * t, track.Sample(t).X, 1e-4f);
    }

    [Fact]
    public void Rotations_turn_the_short_way()
    {
        // The same small turn, written with the opposite sign.
        var q = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.4f);
        var track = Track(NodeParts.Rotation, TrackInterpolation.Linear, new(0, 0, 0, 1), new(-q.X, -q.Y, -q.Z, -q.W));
        var v = track.Sample(1);
        Assert.Equal(1, MathF.Abs(Quaternion.Dot(new(v.X, v.Y, v.Z, v.W), Quaternion.CreateFromAxisAngle(Vector3.UnitZ, 0.2f))), 1e-5f);
    }

    // ---------------------------------------------------------------- mixing

    static float Height(ClipMixer mixer) => mixer.Pose()[1].Translation.Y;
    static float Angle(ClipMixer mixer) => 2 * MathF.Asin(Math.Clamp(mixer.Pose()[2].Rotation.Z, -1, 1));

    [Fact]
    public void Fades_from_one_clip_to_the_next()
    {
        var mixer = new ClipMixer(Load(Arm()));
        mixer.Play(0, -1, 0, loop: false, fade: 1, inStep: false);
        mixer.Advance(1, 1);
        Assert.Equal(Quarter, Angle(mixer), 1e-3f); // the first clip is there at once, whatever the fade
        mixer.Play(1, -1, 0, loop: false, fade: 1, inStep: false);
        Assert.Equal(Quarter, Angle(mixer), 1e-3f);
        mixer.Advance(0.5f, 1);
        Assert.Equal(Quarter / 2, Angle(mixer), 1e-3f);
        Assert.Equal(0.25f, Height(mixer), 1e-3f); // half of the 0.5 it has risen
        mixer.Advance(0.5f, 1);
        Assert.Single(mixer.Motions);
        Assert.Equal(0, Angle(mixer), 1e-3f);
        Assert.Equal(1, Height(mixer), 1e-3f);
    }

    [Fact]
    public void An_interrupted_fade_does_not_jump()
    {
        var mixer = new ClipMixer(Load(Arm()));
        mixer.Play(0, -1, 0, loop: false, fade: 0, inStep: false);
        mixer.Advance(1, 1);
        mixer.Play(1, -1, 0, loop: false, fade: 1, inStep: false);
        mixer.Advance(0.5f, 1);
        float before = Angle(mixer);
        mixer.Play(-1, -1, 0, loop: true, fade: 1, inStep: false);
        Assert.Equal(before, Angle(mixer), 1e-4f);
        for (int i = 0; i < 100; i++)
        {
            mixer.Advance(0.01f, 1);
            float now = Angle(mixer);
            Assert.InRange(now, before - 0.05f, before + 1e-4f);
            before = now;
        }
        Assert.Equal(0, before, 1e-3f);
    }

    [Fact]
    public void Blended_clips_play_in_step()
    {
        var mixer = new ClipMixer(Load(Arm()));
        mixer.Play(0, 1, 0.5f, loop: true, fade: 0, inStep: true);
        mixer.Advance(0.75f, 1); // one clip is 1 s long and the other 2, so the blend is 1.5
        Assert.Equal(0.5f, mixer.Current!.Phase, 1e-4f);
        Assert.Equal(Quarter / 4, Angle(mixer), 1e-3f);
        Assert.Equal(0.5f, Height(mixer), 1e-3f);
        mixer.Play(1, -1, 0, loop: true, fade: 0.2f, inStep: true);
        Assert.Equal(0.5f, mixer.Current!.Phase, 1e-4f); // goes on in the same stride
    }

    // ---------------------------------------------------------------- entities

    [Fact]
    public void Placing_an_animated_model_adds_an_animator()
    {
        var (_, _, animator) = Place();
        Assert.Equal(["Bend", "Lift"], animator.Clips);
        Assert.Equal("Bend", animator.Clip);
        Assert.Equal(["Bend", "Lift"], ((IMemberChoices)animator).Choices(nameof(ModelAnimator.Clip)));
    }

    [Fact]
    public void The_mesh_follows_its_bones()
    {
        var (_, arm, animator) = Place(at: new(10, 0, 0));
        Assert.Collection(Skinned(arm), v => Near(new(10, 0.5f, 0), v), v => Near(new(10, 2, 0), v), v => Near(new(11, 1, 0), v));
        animator.Play("Bend", loop: false);
        animator.Advance(1);
        // Lower turned a quarter to the left around (0, 1): up becomes left, right becomes up; the shared corner goes half the way.
        Assert.Collection(Skinned(arm), v => Near(new(10, 0.5f, 0), v), v => Near(new(9, 1, 0), v), v => Near(new(10.5f, 1.5f, 0), v));

        // Only the bones count, not where the mesh's own entity is.
        var before = Skinned(arm);
        var sleeve = Bone(arm, "Sleeve").Transform;
        (sleeve.LocalPosition, sleeve.LocalEulerAngles, sleeve.LocalScale) = (new(3, 4, 5), new(20, 30, 40), new(2, 1, -1));
        foreach (var (a, b) in before.Zip(Skinned(arm))) Near(a, b);
        sleeve.LocalScale = Vector3.Zero; // can't be inverted
        foreach (var (a, b) in before.Zip(Skinned(arm))) Near(a, b);
    }

    [Fact]
    public void Bounds_hold_the_mesh_in_every_pose()
    {
        var (_, arm, animator) = Place();
        arm.Transform.LocalEulerAngles = new(10, 20, 30);
        animator.Play("Bend", loop: false);
        for (int i = 0; i < 10; i++)
        {
            animator.Advance(0.1f);
            var box = Bone(arm, "Sleeve").GetComponent<MeshRenderer>()!.GetBounds()!.Value;
            foreach (var v in Skinned(arm))
                for (int k = 0; k < 3; k++) Assert.InRange(v[k], box.Min[k] - 1e-3f, box.Max[k] + 1e-3f);
            Assert.True((box.Max - box.Min).Length() < 5);
        }
    }

    [Fact]
    public void Two_copies_keep_their_own_bones()
    {
        var (scene, a, first) = Place();
        var (_, b, _) = Place(scene, new(5, 0, 0));
        var group = scene.CreateEntity("Group");
        a.SetParent(group);
        b.SetParent(group);
        first.Play("Bend", loop: false);
        first.Advance(1);
        Near(new(-1, 1, 0), Skinned(a)[1]);
        Near(new(5, 2, 0), Skinned(b)[1]);
        // Even without a bone of its own, a copy doesn't take its neighbor's.
        scene.Destroy(Bone(b, "Lower"));
        Near(new(5, 2, 0), Skinned(b)[1]);
        scene.Destroy(Bone(b, "Upper"));
        Assert.Null(Skeleton.Find(Bone(b, "Sleeve"), Models.Get("Arm.gltf")!, Models.Get("Arm.gltf")!.Meshes[0]));
    }

    [Fact]
    public void A_rider_with_the_same_bones_is_left_alone()
    {
        var (scene, horse, animator) = Place();
        var (_, rider, _) = Place(scene);
        rider.SetParent(Bone(horse, "Upper"), index: 0); // comes before the horse's own Lower
        animator.Play("Bend", loop: false);
        animator.Advance(1);
        Assert.Equal(0, Bone(rider, "Lower").Transform.LocalEulerAngles.Z, 1e-3f);
        Assert.Equal(90, horse.Children[0].Children[0].Children.First(e => e.Name == "Lower").Transform.LocalEulerAngles.Z, 1e-2f);
    }

    [Fact]
    public void Moves_only_what_the_clips_animate()
    {
        var (_, arm, animator) = Place();
        Bone(arm, "Lower").Transform.LocalScale = new(3);
        Bone(arm, "Armature").Transform.LocalPosition = new(7, 0, 0);
        animator.Play("Bend");
        animator.Advance(0.5f);
        Assert.Equal(new(3), Bone(arm, "Lower").Transform.LocalScale);
        Assert.Equal(new(7, 0, 0), Bone(arm, "Armature").Transform.LocalPosition);
    }

    [Fact]
    public void Reports_the_end_of_a_clip_once()
    {
        var (_, _, animator) = Place();
        var ended = new List<string>();
        int posed = 0;
        animator.ClipFinished += name =>
        {
            ended.Add(name);
            if (name == "Bend") animator.Play("Lift", fade: 0);
        };
        animator.Posed += () => posed++;
        Assert.False(animator.Play("Nope"));
        Assert.True(animator.Play("Bend", loop: false));
        animator.Advance(0.6f);
        animator.Play("Bend", loop: false); // already playing
        Assert.False(animator.IsClipFinished);
        animator.Advance(0.6f);
        Assert.Equal("Lift", animator.CurrentClip);
        for (int i = 0; i < 50; i++) animator.Advance(0.1f);
        Assert.Equal(["Bend"], ended); // Lift loops
        Assert.Equal(52, posed);
        Assert.False(animator.IsClipFinished);
        animator.Stop(0);
        animator.Advance(0);
        Assert.Null(animator.CurrentClip);
    }

    [Fact]
    public void Starts_with_its_clip_unless_a_script_was_faster()
    {
        var (_, _, animator) = Place();
        animator.Clip = "Lift";
        animator.Start();
        Assert.Equal("Lift", animator.CurrentClip);
        var (_, _, other) = Place();
        other.Play("Lift");
        other.Start();
        Assert.Equal("Lift", other.CurrentClip);
    }

    [Fact]
    public void The_preview_does_not_change_the_scene()
    {
        var (scene, arm, animator) = Place(new Scene());
        IEditorPreview preview = animator;
        var before = SceneSerializer.ToJson(scene);
        preview.Preview(0.5f);
        Near(new(-Half, 1 + Half, 0), Skinned(arm)[1]);
        Assert.Equal(before, SceneSerializer.ToJson(scene));
        preview.StopPreview();
        Near(new(0, 2, 0), Skinned(arm)[1]);

        // Play pressed while it is selected.
        preview.Preview(0.5f);
        scene.IsPlaying = true;
        animator.Start();
        animator.Advance(0.25f);
        Assert.Equal(22.5f, Bone(arm, "Lower").Transform.LocalEulerAngles.Z, 1e-2f);
        preview.StopPreview();
        Assert.Equal("Bend", animator.CurrentClip);
        Assert.Null(Bone(arm, "Lower").Transform.Preview);
    }

    [Fact]
    public void Copies_of_an_animated_entity_work()
    {
        var (scene, arm, _) = Place();
        var copy = scene.Instantiate(arm);
        copy.Transform.Position = new(0, 0, 4);
        var animator = copy.GetComponent<ModelAnimator>()!;
        animator.Play("Bend", loop: false);
        animator.Advance(1);
        Near(new(-1, 1, 4), Skinned(copy)[1]);
        Near(new(0, 2, 0), Skinned(arm)[1]);
    }
}
