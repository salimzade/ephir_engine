using Ephir.Graphics;
using Ephir.Scenes.Animation;

namespace Ephir.Scenes.Components;

/// <summary>
/// Plays the animations of a glTF model on the entities below it (the model's bones and other nodes) and fades from one
/// to the next. Placing a model with animations in a scene adds one. Bones are ordinary entities: put a sword under the
/// hand and it moves along.
/// </summary>
/// <example><code>
/// var anim = GetComponent&lt;ModelAnimator&gt;()!;
/// if (Input.Action("Jump").Pressed) anim.Play("Jump", loop: false);
/// else if (anim.CurrentClip != "Jump" || anim.IsClipFinished)
///     anim.Blend("Walk", "Run", speed / maxSpeed); // or anim.Play("Walk")
/// </code></example>
[ComponentMenu("Rendering/Model Animator")]
public sealed class ModelAnimator : Component, IEditorPreview, IMemberChoices
{
    [Asset(".glb", ".gltf"), Tooltip("The model with the animations. It can be another file than the meshes, when the bones have the same names.")]
    public string Model = "";

    [Tooltip("Played from the start, and in the editor while this is selected. Empty: the model rests until a script plays something.")]
    public string Clip = "";

    [Tooltip("Start over when the clip ends.")]
    public bool Loop = true;

    [Range(0f, 4f), Tooltip("Playback speed multiplier.")]
    public float Speed = 1f;

    [Range(0f, 2f), Tooltip("Seconds to change from one clip to the next, unless the script says otherwise.")]
    public float FadeTime = 0.2f;

    ClipMixer? _mixer;
    ModelRig? _rig;
    /// <summary>What the model's clips move, for each node. Everything else is left to others.</summary>
    NodeParts[] _moved = [];
    bool _previewing;

    /// <summary>Sent once when a clip that doesn't loop reaches its end, with the clip's name.</summary>
    public event Action<string>? ClipFinished;

    /// <summary>Sent after the bones were moved, to change them further: turn the head to the player, aim a gun.</summary>
    public event Action? Posed;

    /// <summary>The names of the model's animations.</summary>
    public IReadOnlyList<string> Clips => Models.Get(Model) is { } m ? Enumerable.Range(0, m.Clips.Count).Select(m.ClipKey).ToList() : [];

    /// <summary>The clip that plays now or fades in; the nearer one while two are blended. Null at rest.</summary>
    public string? CurrentClip => _mixer is { Current: { Clip: >= 0 } m } mixer
        ? mixer.Model.ClipKey(m.Other >= 0 && m.Amount > 0.5f ? m.Other : m.Clip) : null;

    /// <summary>0 at the start of the current clip, 1 at its end.</summary>
    public float NormalizedTime => _mixer?.Current?.Phase ?? 0;

    /// <summary>Seconds from the start of the current clip.</summary>
    public float ClipTime => _mixer is { Current: { } m } mixer ? m.Phase * mixer.LengthOf(m) : 0;

    /// <summary>True once a clip that doesn't loop has played to the end. It then stays in its last pose.</summary>
    public bool IsClipFinished => _mixer?.Current is { Loop: false, Finished: true };

    /// <summary>Changes to a clip. Does nothing if it is the current one already, unless <paramref name="restart"/>.</summary>
    /// <param name="fade">Seconds to change over; <see cref="FadeTime"/> by default, 0 for at once.</param>
    /// <param name="loop">False: play once and stay in the last pose.</param>
    /// <returns>False when the model has no such clip.</returns>
    public bool Play(string clip, float? fade = null, bool loop = true, bool restart = false)
    {
        if (Refresh() is not { } mixer || mixer.Model.FindClip(clip) is var index && index < 0) return false;
        if (!restart && mixer.Current is { Other: < 0 } now && now.Clip == index)
        {
            now.Loop = loop;
            return true;
        }
        mixer.Play(index, -1, 0, loop, fade ?? FadeTime, inStep: !restart);
        return true;
    }

    /// <summary>
    /// Plays a mix of two looping clips in step with each other, such as walking and running: 0 is only <paramref name="a"/>,
    /// 1 only <paramref name="b"/>. Call it every frame with the amount.
    /// </summary>
    /// <returns>False when the model doesn't have both clips.</returns>
    public bool Blend(string a, string b, float amount, float? fade = null)
    {
        if (Refresh() is not { } mixer) return false;
        int first = mixer.Model.FindClip(a), second = mixer.Model.FindClip(b);
        if (first < 0 || second < 0) return false;
        if (mixer.Current is { } now && now.Clip == first && now.Other == second) now.Amount = Math.Clamp(amount, 0, 1);
        else mixer.Play(first, second, amount, loop: true, fade ?? FadeTime, inStep: true);
        return true;
    }

    /// <summary>Goes back to the pose the model was made in.</summary>
    public void Stop(float? fade = null)
    {
        if (_mixer?.Current is { Clip: >= 0 }) _mixer.Play(-1, -1, 0, loop: true, fade ?? FadeTime, inStep: false);
    }

    /// <summary>Moves the animation on by <paramref name="dt"/> seconds (times <see cref="Speed"/>) and the bones with it.</summary>
    public void Advance(float dt)
    {
        if (Refresh() is not { } mixer) return;
        bool finished = mixer.Advance(Math.Max(0, dt), Speed);
        if (mixer.Current is null) return;
        Apply(mixer.Pose());
        Posed?.Invoke();
        if (finished && CurrentClip is { } clip) ClipFinished?.Invoke(clip);
    }

    void Apply(ReadOnlySpan<NodePose> pose)
    {
        if (_rig?.IsCurrent(Entity, _mixer!.Model) != true)
        {
            if (_previewing) EndPose();
            _rig = ModelRig.Under(Entity, _mixer!.Model);
        }
        for (int i = 0; i < pose.Length; i++)
        {
            var moved = _moved[i];
            if (moved == NodeParts.None || _rig[i]?.Transform is not { } t) continue;
            if (_previewing)
            {
                // Only for show: the scene keeps its own values.
                t.Preview = new NodePose(
                    moved.HasFlag(NodeParts.Translation) ? pose[i].Translation : t.LocalPosition,
                    moved.HasFlag(NodeParts.Rotation) ? pose[i].Rotation : t.LocalRotation,
                    moved.HasFlag(NodeParts.Scale) ? pose[i].Scale : t.LocalScale);
                continue;
            }
            if (moved.HasFlag(NodeParts.Translation)) t.LocalPosition = pose[i].Translation;
            if (moved.HasFlag(NodeParts.Rotation)) t.LocalRotation = pose[i].Rotation;
            if (moved.HasFlag(NodeParts.Scale)) t.LocalScale = pose[i].Scale;
        }
    }

    /// <summary>The mixer for the model as it is now; after the file was reloaded, the current clip goes on from its start.</summary>
    ClipMixer? Refresh()
    {
        var model = Models.Get(Model);
        if (model == _mixer?.Model) return _mixer;
        var (clip, loop) = (CurrentClip, _mixer?.Current?.Loop ?? true);
        _mixer = null;
        if (model is null) return null;
        _mixer = new ClipMixer(model);
        _moved = new NodeParts[model.Nodes.Count];
        foreach (var track in model.Clips.SelectMany(c => c.Tracks)) _moved[track.Node] |= track.Target;
        if (model.FindClip(clip) is >= 0 and var index) _mixer.Play(index, -1, 0, loop, 0, inStep: false);
        return _mixer;
    }

    void PlayStart()
    {
        if (string.IsNullOrEmpty(Clip) || Refresh() is not { } mixer) return;
        int index = mixer.Model.FindClip(Clip);
        if (index >= 0) mixer.Play(index, -1, 0, Loop, 0, inStep: false);
        else if (Scene.IsPlaying) Log.Warn($"Model Animator on '{Entity.Name}': the model has no animation '{Clip}'.");
    }

    // ---------------------------------------------------------------- lifecycle

    protected internal override void Start()
    {
        StopPreview();
        if (_mixer?.Current is null) PlayStart(); // unless another component's Start has played something
    }

    protected internal override void Update(GameTime time) => Advance(time.DeltaTime);

    /// <summary>After a change in the Inspector the preview starts over.</summary>
    protected internal override void OnValidate()
    {
        if (!Scene.IsPlaying) _mixer?.Clear();
    }

    void IEditorPreview.Preview(float dt)
    {
        _previewing = true;
        if (_mixer?.Current is null) PlayStart();
        if (_mixer?.Current is null) EndPose();
        else Advance(dt);
    }

    void IEditorPreview.StopPreview() => StopPreview();

    void StopPreview()
    {
        if (!_previewing) return; // the game has started and plays already
        _previewing = false;
        EndPose();
        _mixer?.Clear();
    }

    void EndPose()
    {
        for (int i = 0; _rig is not null && i < _rig.Model.Nodes.Count; i++)
            if (_rig[i] is { } e) e.Transform.Preview = null;
    }

    public IReadOnlyList<string>? Choices(string member) => member == nameof(Clip) ? Clips : null;
}
