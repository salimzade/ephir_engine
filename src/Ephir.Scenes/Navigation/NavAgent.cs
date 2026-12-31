using System.Numerics;
using Ephir.Physics;
using Ephir.Scenes.Rendering;

namespace Ephir.Scenes.Navigation;

/// <summary>
/// Walks the entity to a destination over the <see cref="NavGrid"/>, around walls and other agents. With a dynamic
/// <see cref="Rigidbody"/> it steers the body's velocity (gravity and collisions still apply); without one it moves
/// the transform and follows the floor height.
/// </summary>
/// <example><code>
/// var agent = GetComponent&lt;NavAgent&gt;()!;
/// agent.SetDestination(new Vector3(4, 0, 9));
/// agent.Arrived += () => Log.Info("here");
/// agent.Follow(hero, distance: 1.5f);   // keeps re-pathing as the hero moves
/// </code></example>
[ComponentMenu("Navigation/Nav Agent")]
public sealed class NavAgent : Component, IRenderer
{
    [Range(0.1f, 20f)] public float Speed = 2.5f;

    [Range(0.5f, 100f), Tooltip("How fast the agent speeds up, slows down and turns (units/s²).")]
    public float Acceleration = 12f;

    [Range(0.01f, 3f), Tooltip("Close enough to the destination to stop.")]
    public float StoppingDistance = 0.15f;

    [Range(0.05f, 2f), Tooltip("Personal space, for keeping apart from other agents.")]
    public float Radius = 0.3f;

    [Tooltip("Step aside for other agents instead of walking through them.")]
    public bool AvoidOthers = true;

    [Range(0.1f, 5f), Tooltip("Seconds between path updates while following or when walls change.")]
    public float RepathInterval = 0.4f;

    [Tooltip("Draw the current path in the editor's Scene view while playing.")]
    public bool ShowPath = true;

    readonly List<Vector3> _path = [];
    int _next;
    Vector3 _destination;
    bool _hasDestination, _reachable;
    Entity? _follow;
    float _followDistance;
    float _repathTimer, _stuckTimer;
    Vector3 _lastPosition;

    /// <summary>Current velocity the agent wants (world units/s).</summary>
    public Vector3 Velocity { get; private set; }

    /// <summary>The points still to walk through.</summary>
    public IReadOnlyList<Vector3> Path => _path.Count == 0 ? [] : _path.GetRange(_next, _path.Count - _next);

    public bool HasPath => _hasDestination && _next < _path.Count;

    /// <summary>Walking somewhere, or still slowing down.</summary>
    public bool IsMoving => Velocity.LengthSquared() > 0.0025f;

    /// <summary>The goal can be reached (false: the path only leads as close as possible).</summary>
    public bool PathComplete => _reachable;

    public Vector3 Destination => _destination;

    /// <summary>The entity being followed, if any.</summary>
    public Entity? Target => _follow;

    /// <summary>Length of the rest of the path.</summary>
    public float RemainingDistance
    {
        get
        {
            if (!HasPath) return 0;
            float d = Flat(_path[_next] - Transform.Position).Length();
            for (int i = _next + 1; i < _path.Count; i++) d += Flat(_path[i] - _path[i - 1]).Length();
            return d;
        }
    }

    /// <summary>Reached the destination (not raised while following).</summary>
    public event Action? Arrived;

    /// <summary>The grid this agent walks on (the one under it).</summary>
    public NavGrid? Grid => NavGrid.For(Scene, Transform.Position);

    /// <summary>Walks to <paramref name="destination"/>. False when it can't be reached (the agent still gets as close as it can).</summary>
    public bool SetDestination(Vector3 destination)
    {
        _follow = null;
        return Repath(destination);
    }

    /// <summary>Keeps walking toward <paramref name="target"/>, stopping <paramref name="distance"/> away from it.</summary>
    public void Follow(Entity target, float distance = 1.2f)
    {
        _follow = target;
        _followDistance = distance;
        _repathTimer = 0;
    }

    /// <summary>Stops walking (and following) and slows to a halt.</summary>
    public void Stop()
    {
        _follow = null;
        _hasDestination = false;
        _path.Clear();
        _next = 0;
    }

    /// <summary>Each agent waits a little differently, so a crowd that set off together doesn't search in the same frame.</summary>
    float NextLook => RepathInterval * (0.6f + 0.8f * (_order * 0.618034f % 1f));

    NavGrid? _pathGrid;
    int _pathBuild;

    /// <summary>
    /// A new search would find the path we have: nothing changed on the grid, and we can still walk straight to the next
    /// point (we weren't pushed behind a corner).
    /// </summary>
    bool PathStillGood(Vector3 destination) =>
        _reachable && HasPath && destination == _destination && Grid is { } grid && grid == _pathGrid &&
        grid.Raycast(Transform.Position, _path[_next]) && grid.BuildCount == _pathBuild;

    /// <summary>Looks for the way again when it may have changed.</summary>
    void Refresh(Vector3 destination)
    {
        if (PathStillGood(destination)) _repathTimer = NextLook;
        else Repath(destination);
    }

    bool Repath(Vector3 destination)
    {
        _destination = destination;
        _hasDestination = true;
        _repathTimer = NextLook;
        _stuckTimer = 0;
        _next = 0;
        if (Grid is not { } grid)
        {
            _path.Clear();
            _path.Add(destination);
            return _reachable = false;
        }
        _reachable = grid.FindPath(Transform.Position, destination, _path);
        (_pathGrid, _pathBuild) = (grid, grid.BuildCount);
        if (_path.Count > 1) _next = 1; // the first point is the cell we're standing in
        return _reachable;
    }

    static Vector3 Flat(Vector3 v) => v with { Y = 0 };

    protected internal override void Update(GameTime time)
    {
        float dt = time.DeltaTime;
        if (dt <= 0) return;
        var position = Transform.Position;

        if (_follow is { IsDestroyed: false } target)
        {
            var goal = target.Transform.Position;
            bool close = Flat(goal - position).Length() <= _followDistance;
            if (close)
            {
                _hasDestination = false;
                _path.Clear();
            }
            else if (!_hasDestination || (_repathTimer -= dt) <= 0 || Flat(goal - _destination).Length() > 0.75f)
                Refresh(goal);
        }
        else if (_follow is not null) Stop(); // the target was destroyed
        else if (_hasDestination && RepathInterval > 0 && (_repathTimer -= dt) <= 0 && HasPath)
            Refresh(_destination); // walls may have moved

        Vector3 desired = Vector3.Zero;
        if (HasPath)
        {
            // Skip points we're at, or that a straight walk can skip (after being pushed aside).
            while (_next < _path.Count - 1 && Flat(_path[_next] - position).Length() < MathF.Max(0.2f, Radius))
                _next++;
            if (_next < _path.Count - 1 && Grid is { } grid && grid.Raycast(position, _path[_next + 1])) _next++;

            var toNext = Flat(_path[_next] - position);
            bool last = _next == _path.Count - 1;
            float distance = toNext.Length();
            float stopAt = _follow is null ? StoppingDistance : MathF.Max(StoppingDistance, _followDistance);
            if (last && (distance <= stopAt || (distance < Radius * 2.5f && GoalTaken(_path[^1]))))
            {
                _hasDestination = false;
                _path.Clear();
                _next = 0;
                if (_follow is null) Arrived?.Invoke();
            }
            else if (distance > 1e-4f)
            {
                // Slow down for the last point instead of overshooting it.
                float speed = last ? MathF.Min(Speed, MathF.Sqrt(2 * Acceleration * MathF.Max(0, distance - stopAt))) : Speed;
                desired = toNext / distance * speed;
            }
        }

        if (AvoidOthers) desired += Separation(position);
        if (desired.Length() > Speed) desired = Vector3.Normalize(desired) * Speed;

        var change = desired - Velocity;
        float maxChange = Acceleration * dt;
        Velocity = change.Length() <= maxChange ? desired : Velocity + Vector3.Normalize(change) * maxChange;
        Move(position, dt);
        Unstick(position, dt);
    }

    void Move(Vector3 position, float dt)
    {
        if (Rigidbody is { Type: RigidbodyType.Dynamic } body)
        {
            body.Velocity = new Vector3(Velocity.X, body.Velocity.Y, Velocity.Z);
            return;
        }
        var next = position + Velocity * dt;
        if (Grid is { } grid)
        {
            float floor = grid.HeightAt(next);
            next.Y = position.Y + (floor - position.Y) * MathF.Min(1f, dt * 15f); // ease over steps
        }
        Transform.Position = next;
    }

    /// <summary>Pushed into a corner by others or a wall that appeared? Look for a new way after a second.</summary>
    void Unstick(Vector3 position, float dt)
    {
        if (!HasPath)
        {
            _stuckTimer = 0;
            return;
        }
        float moved = Flat(position - _lastPosition).Length();
        _lastPosition = position;
        _stuckTimer = moved < Speed * dt * 0.1f ? _stuckTimer + dt : 0;
        if (_stuckTimer > 1f) Repath(_destination);
    }

    /// <summary>Another agent already stands at the goal: stop beside it instead of pushing into it.</summary>
    bool GoalTaken(Vector3 goal)
    {
        float mine = Flat(Transform.Position - goal).Length();
        foreach (var other in Scene.ComponentsOf<NavAgent>())
        {
            if (other == this || !other.IsActive) continue;
            float theirs = Flat(other.Transform.Position - goal).Length();
            if (theirs >= Radius + other.Radius + 0.1f) continue;
            // It's there already, or nearer; a dead heat goes to a fixed order so both don't wait for each other.
            if (!other.HasPath || theirs < mine - 0.01f || (MathF.Abs(theirs - mine) <= 0.01f && other._order < _order)) return true;
        }
        return false;
    }

    static int s_nextOrder;
    readonly int _order = Interlocked.Increment(ref s_nextOrder);

    Vector3 Separation(Vector3 position)
    {
        var push = Vector3.Zero;
        foreach (var other in Scene.ComponentsOf<NavAgent>())
        {
            if (other == this) continue;
            var away = Flat(position - other.Transform.Position);
            float d = away.Length(), reach = Radius + other.Radius + 0.1f;
            if (d >= reach || !other.IsActive || !other.AvoidOthers) continue;
            if (d < 1e-4f) away = new Vector3(MathF.Cos(GetHashCode()), 0, MathF.Sin(GetHashCode())); // same spot: pick a side
            else away /= d;
            push += away * (reach - d) / reach * Speed * 1.5f;
        }
        return push;
    }

    public void Render(RenderContext ctx)
    {
        if (!ShowPath || !ctx.IsEditorView || !Scene.IsPlaying || !HasPath) return;
        var color = _reachable ? new Color(0.3f, 0.8f, 1f, 1f) : new Color(1f, 0.5f, 0.2f, 1f);
        var lift = new Vector3(0, 0.08f, 0);
        var previous = Transform.Position + lift;
        for (int i = _next; i < _path.Count; i++)
        {
            ctx.DrawOverlayLine(previous, _path[i] + lift, color);
            previous = _path[i] + lift;
        }
    }
}
