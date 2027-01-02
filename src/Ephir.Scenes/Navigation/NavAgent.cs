using System.Numerics;
using Ephir.Physics;
using Ephir.Scenes.Rendering;

namespace Ephir.Scenes.Navigation;

/// <summary>
/// Walks the entity to a destination over the <see cref="NavMesh"/> or <see cref="NavGrid"/> under it, around walls,
/// obstacles and other agents, and across off-mesh links (<see cref="NavLink"/>: jumps, drops, ladders). With a
/// dynamic <see cref="Rigidbody"/> it steers the body's velocity (gravity and collisions still apply; the body turns
/// kinematic while crossing a link); without one it moves the transform and follows the floor height.
/// </summary>
/// <example><code>
/// var agent = GetComponent&lt;NavAgent&gt;()!;
/// agent.SetDestination(new Vector3(4, 0, 9));
/// agent.Arrived += () => Log.Info("here");
/// agent.Follow(hero, distance: 1.5f);   // keeps re-pathing as the hero moves
/// agent.LinkStarted += link => animator.Play(link.Kind == NavLinkKind.Climb ? "Climb" : "Jump");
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

    [Tooltip("Cross off-mesh links by itself (jump, climb, teleport). Off: the game moves the agent in LinkStarted and calls CompleteLink().")]
    public bool AutoTraverseLinks = true;

    readonly List<NavPathPoint> _path = [];
    int _next;
    Vector3 _destination;
    bool _hasDestination, _reachable;
    Entity? _follow;
    float _followDistance;
    float _repathTimer, _stuckTimer;
    Vector3 _lastPosition;

    NavLink? _link;
    Vector3 _linkFrom, _linkTo;
    float _linkTime, _linkDuration;
    int _nextAfterLink;
    bool _linkMadeKinematic;

    /// <summary>Current velocity the agent wants (world units/s).</summary>
    public Vector3 Velocity { get; private set; }

    /// <summary>The points still to walk through.</summary>
    public IReadOnlyList<Vector3> Path => _path.Count == 0 ? [] : _path.GetRange(_next, _path.Count - _next).ConvertAll(p => p.Position);

    /// <summary>The points still to walk through, with the off-mesh links between them.</summary>
    public IReadOnlyList<NavPathPoint> PathPoints => _path.Count == 0 ? [] : _path.GetRange(_next, _path.Count - _next);

    public bool HasPath => _hasDestination && _next < _path.Count;

    /// <summary>Crossing an off-mesh link right now.</summary>
    public bool IsOnLink => _link is not null;

    /// <summary>The link being crossed, if any.</summary>
    public NavLink? CurrentLink => _link;

    /// <summary>Where the link being crossed was entered and where it lands.</summary>
    public (Vector3 From, Vector3 To) CurrentLinkEnds => (_linkFrom, _linkTo);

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
            float d = Flat(_path[_next].Position - Transform.Position).Length();
            for (int i = _next + 1; i < _path.Count; i++) d += Flat(_path[i].Position - _path[i - 1].Position).Length();
            return d;
        }
    }

    /// <summary>Reached the destination (not raised while following).</summary>
    public event Action? Arrived;

    /// <summary>Stepped onto an off-mesh link (play a jump or climb animation here; with Custom links, move the agent and call <see cref="CompleteLink"/>).</summary>
    public event Action<NavLink>? LinkStarted;

    /// <summary>Landed at the far end of an off-mesh link.</summary>
    public event Action<NavLink>? LinkFinished;

    /// <summary>The grid under this agent, if any.</summary>
    public NavGrid? Grid => NavGrid.For(Scene, Transform.Position);

    /// <summary>The nav mesh this agent walks on (the one whose box holds it), if any.</summary>
    public NavMesh? Mesh => NavMesh.For(Scene, Transform.Position);

    /// <summary>What the agent walks on: a nav mesh covering it wins over a grid.</summary>
    INavSurface? Surface
    {
        get
        {
            var p = Transform.Position;
            if (NavMesh.For(Scene, p) is { } mesh) return mesh;
            if (NavGrid.For(Scene, p) is { } grid) return grid;
            foreach (var m in Scene.ComponentsOf<NavMesh>())
                if (m.IsActive && !m.IsRemoved) return m;
            return null;
        }
    }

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
        _next = _nextAfterLink = 0; // a link being crossed is still finished: no hanging in the air
    }

    /// <summary>Each agent waits a little differently, so a crowd that set off together doesn't search in the same frame.</summary>
    float NextLook => RepathInterval * (0.6f + 0.8f * (_order * 0.618034f % 1f));

    INavSurface? _pathSurface;
    int _pathBuild;

    /// <summary>
    /// A new search would find the path we have: nothing changed on the grid, and we can still walk straight to the next
    /// point (we weren't pushed behind a corner).
    /// </summary>
    bool PathStillGood(Vector3 destination) =>
        _reachable && HasPath && destination == _destination && Surface is { } surface && surface == _pathSurface &&
        surface.Raycast(Transform.Position, _path[_next].Position) && surface.BuildCount == _pathBuild;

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
        // Mid-link the new path starts where the link lands.
        var from = _link is not null ? _linkTo : Transform.Position;
        if (Surface is not { } surface)
        {
            _path.Clear();
            _path.Add(new NavPathPoint(destination));
            return _reachable = false;
        }
        _reachable = surface.FindPath(from, destination, _path);
        (_pathSurface, _pathBuild) = (surface, surface.BuildCount);
        if (_path.Count > 1 && _path[0].Link is null) _next = 1; // the first point is where we stand
        _nextAfterLink = _next;
        return _reachable;
    }

    static Vector3 Flat(Vector3 v) => v with { Y = 0 };

    protected internal override void Update(GameTime time)
    {
        float dt = time.DeltaTime;
        if (dt <= 0) return;
        if (_link is not null)
        {
            CrossLink(dt);
            return;
        }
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
        else if (_hasDestination && RepathInterval > 0 && (_repathTimer -= dt) <= 0 && (HasPath || _path.Count == 0))
            Refresh(_destination); // walls may have moved, or the nav mesh was still being built

        Vector3 desired = Vector3.Zero;
        if (HasPath)
        {
            // Skip points we're at, or that a straight walk can skip (after being pushed aside); never a link's start.
            while (_next < _path.Count - 1 && Flat(_path[_next].Position - position).Length() < MathF.Max(0.2f, Radius))
            {
                if (_path[_next].Link is { } link)
                {
                    StartLink(link, _next);
                    return;
                }
                _next++;
            }
            if (_next < _path.Count - 1 && _path[_next].Link is null && Surface is { } surface && surface.Raycast(position, _path[_next + 1].Position)) _next++;

            var toNext = Flat(_path[_next].Position - position);
            bool last = _next == _path.Count - 1;
            float distance = toNext.Length();
            float stopAt = _follow is null ? StoppingDistance : MathF.Max(StoppingDistance, _followDistance);
            if (last && (distance <= stopAt || (distance < Radius * 2.5f && GoalTaken(_path[^1].Position))))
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
        desired += AvoidObstacles(position);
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
        if (Surface is { } surface)
        {
            float floor = surface.HeightAt(next);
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

    // ---------------------------------------------------------------- off-mesh links

    void StartLink(NavLink link, int index)
    {
        _link = link;
        _linkFrom = Transform.Position;
        _linkTo = _path[index + 1].Position;
        _nextAfterLink = index + 1;
        _linkTime = 0;
        float distance = Vector3.Distance(_linkFrom, _linkTo);
        _linkDuration = link.Kind switch
        {
            NavLinkKind.Jump => MathF.Max(0.3f, distance / (link.Speed > 0 ? link.Speed : Speed)),
            NavLinkKind.Climb => distance / (link.Speed > 0 ? link.Speed : Speed * 0.5f),
            NavLinkKind.Teleport => 0,
            _ => float.PositiveInfinity,
        };
        if (!AutoTraverseLinks) _linkDuration = float.PositiveInfinity;
        Velocity = Vector3.Zero;
        if (Rigidbody is { Type: RigidbodyType.Dynamic } body)
        {
            body.Type = RigidbodyType.Kinematic; // carried along the link, not pushed by gravity and walls
            _linkMadeKinematic = true;
        }
        LinkStarted?.Invoke(link);
        if (_link == link && _linkDuration <= 0) CompleteLink();
    }

    void CrossLink(float dt)
    {
        var link = _link!;
        if (float.IsPositiveInfinity(_linkDuration)) return; // the game moves it and calls CompleteLink
        _linkTime += dt;
        float t = MathF.Min(1, _linkTime / _linkDuration);
        var before = Transform.Position;
        var p = link.Kind == NavLinkKind.Jump ? NavLink.ArcPoint(_linkFrom, _linkTo, link.JumpHeight, t) : Vector3.Lerp(_linkFrom, _linkTo, t);
        Transform.Position = p;
        Velocity = (p - before) / dt;
        if (t >= 1) CompleteLink();
    }

    /// <summary>Ends the off-mesh link being crossed: the agent goes on along its path from the far end.</summary>
    public void CompleteLink()
    {
        if (_link is not { } link) return;
        if (link.Kind != NavLinkKind.Custom && AutoTraverseLinks) Transform.Position = _linkTo;
        if (_linkMadeKinematic && Rigidbody is { } body)
        {
            body.Type = RigidbodyType.Dynamic;
            body.Velocity = Vector3.Zero;
        }
        _linkMadeKinematic = false;
        _link = null;
        Velocity = Vector3.Zero;
        _next = Math.Min(_nextAfterLink, Math.Max(0, _path.Count - 1));
        _stuckTimer = 0;
        _lastPosition = Transform.Position;
        LinkFinished?.Invoke(link);
    }

    /// <summary>Steps around obstacles that don't cut the mesh (moving ones, or any of them on a grid).</summary>
    Vector3 AvoidObstacles(Vector3 position)
    {
        var push = Vector3.Zero;
        bool onGrid = _pathSurface is NavGrid;
        foreach (var o in Scene.ComponentsOf<NavObstacle>())
        {
            if (!o.IsActive || (o.IsCarving && !onGrid)) continue;
            var f = o.WorldFootprint;
            var (lo, hi) = f.Heights;
            if (position.Y > hi || position.Y + 2f < lo) continue; // another floor
            float d = f.Distance(position), reach = Radius + 0.35f;
            if (d >= reach) continue;
            var away = Flat(position - f.Closest(position));
            if (away.LengthSquared() < 1e-6f) away = Flat(position - f.Center);
            if (away.LengthSquared() < 1e-6f) away = Vector3.UnitX;
            push += Vector3.Normalize(away) * (reach - d) / reach * Speed * 2f;
        }
        return push;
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
            var p = _path[i].Position + lift;
            if (i > _next && _path[i - 1].Link is { } link)
                NavLink.DrawArc(ctx, previous, p, link.Kind == NavLinkKind.Jump ? link.JumpHeight : 0, color, false);
            else ctx.DrawOverlayLine(previous, p, color);
            previous = p;
        }
    }
}
