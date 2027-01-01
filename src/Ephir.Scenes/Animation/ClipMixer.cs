using Ephir.Graphics;

namespace Ephir.Scenes.Animation;

/// <summary>
/// Plays the clips of a model and fades between them, without knowing about entities. What is played last is on top;
/// what was before stays below until the new motion has faded in, so an interrupted fade doesn't jump.
/// </summary>
sealed class ClipMixer(ModelData model)
{
    /// <summary>One clip, or two that are played in step; no clip at all is the resting pose.</summary>
    public sealed class Motion
    {
        public int Clip = -1, Other = -1;
        /// <summary>0: only <see cref="Clip"/>, 1: only <see cref="Other"/>.</summary>
        public float Amount;
        /// <summary>0 at the start and 1 at the end.</summary>
        public float Phase;
        public bool Loop = true;
        /// <summary>How much it covers what is below.</summary>
        public float Weight = 1;
        public float FadeTime;
        public bool Finished;
    }

    const int MaxMotions = 8;

    readonly List<Motion> _motions = [];
    readonly NodePose[] _pose = new NodePose[model.Nodes.Count], _top = new NodePose[model.Nodes.Count], _other = new NodePose[model.Nodes.Count];

    public ModelData Model => model;
    public IReadOnlyList<Motion> Motions => _motions;

    /// <summary>What plays now (or fades in), or null before anything was played.</summary>
    public Motion? Current => _motions.Count > 0 ? _motions[^1] : null;

    public float LengthOf(Motion m)
    {
        float length = m.Clip < 0 ? 0 : model.Clips[m.Clip].Length;
        return m.Other < 0 ? length : float.Lerp(length, model.Clips[m.Other].Length, m.Amount);
    }

    /// <summary>Puts a motion on top, covering the others after <paramref name="fade"/> seconds.</summary>
    public Motion Play(int clip, int other, float amount, bool loop, float fade, bool inStep)
    {
        var now = Current;
        if (now is null) fade = 0; // the first clip doesn't start from the resting pose
        // Walking on while starting to run: a clip that goes on in the new motion doesn't start over.
        bool shares = inStep && loop && now is { Loop: true, Clip: >= 0 } &&
            (clip == now.Clip || clip == now.Other || other >= 0 && (other == now.Clip || other == now.Other));
        var motion = new Motion
        {
            Clip = clip, Other = other, Amount = Math.Clamp(amount, 0, 1), Loop = loop,
            Phase = shares ? now!.Phase : 0, FadeTime = fade, Weight = fade > 0 ? 0 : 1,
        };
        if (fade <= 0) _motions.Clear();
        else if (_motions.Count == MaxMotions) _motions.RemoveAt(0);
        _motions.Add(motion);
        return motion;
    }

    public void Clear() => _motions.Clear();

    /// <returns>True when the current motion, a clip that doesn't loop, has just reached its end.</returns>
    public bool Advance(float dt, float speed)
    {
        int covered = 0;
        for (int i = 0; i < _motions.Count; i++)
        {
            var m = _motions[i];
            if (m.Weight < 1) m.Weight = m.FadeTime > 0 ? Math.Min(1, m.Weight + dt / m.FadeTime) : 1;
            if (m.Weight >= 1) covered = i;
            float length = LengthOf(m);
            m.Phase += length > 0 ? dt * speed / length : m.Loop ? 0 : 1;
            m.Phase = m.Loop ? m.Phase - MathF.Floor(m.Phase) : Math.Clamp(m.Phase, 0, 1);
        }
        _motions.RemoveRange(0, covered);
        if (Current is not { Loop: false, Finished: false, Phase: >= 1, Clip: >= 0 } done) return false;
        return done.Finished = true;
    }

    /// <summary>Every node's transform now; valid until the next call.</summary>
    public ReadOnlySpan<NodePose> Pose()
    {
        Rest(_pose);
        foreach (var m in _motions)
        {
            if (m.Weight <= 0) continue;
            if (m.Weight >= 1) Sample(m, _pose);
            else
            {
                Sample(m, _top);
                NodePose.Blend(_pose, _top, m.Weight);
            }
        }
        return _pose;
    }

    void Rest(NodePose[] pose)
    {
        for (int i = 0; i < pose.Length; i++) pose[i] = model.Nodes[i].Rest;
    }

    void Sample(Motion m, NodePose[] into)
    {
        Rest(into);
        if (m.Clip < 0) return;
        bool both = m.Other >= 0 && m.Amount > 0;
        if (!both || m.Amount < 1) Sample(m.Clip, into);
        if (!both) return;
        if (m.Amount >= 1)
        {
            Sample(m.Other, into);
            return;
        }
        Rest(_other);
        Sample(m.Other, _other);
        NodePose.Blend(into, _other, m.Amount);

        void Sample(int clip, NodePose[] pose) => model.Clips[clip].Sample(m.Phase * model.Clips[clip].Length, pose);
    }
}
