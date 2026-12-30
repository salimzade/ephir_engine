using System.Numerics;
using Ephir.Physics;
using Ephir.Scenes.Components;

namespace Ephir.Scenes;

/// <summary>
/// A tree of entities: a level, a menu, a test room. Scenes are saved as JSON files in the Assets folder.
/// In edit mode components only render; in play mode they also update.
/// </summary>
public sealed class Scene
{
    internal readonly List<Entity> RootList = [];
    readonly Dictionary<Guid, Entity> _byId = [];
    readonly List<Entity> _pendingDestroy = [];
    readonly HashSet<(Component, string)> _reportedErrors = [];
    readonly List<Component> _updateList = [];
    bool _updating;

    public Scene(string name = "Untitled") => Name = name;

    public string Name { get; set; }

    /// <summary>Asset-relative path the scene was loaded from or saved to, e.g. "Scenes/Town.scene".</summary>
    public string? Path { get; set; }

    /// <summary>The game running this scene, if any.</summary>
    public SceneGame? Game { get; internal set; }

    /// <summary>True in play mode: components receive Start, Update and FixedUpdate.</summary>
    public bool IsPlaying { get; internal set; }

    /// <summary>Changes whenever entities or components are added, removed or moved. Handy for caches.</summary>
    public int Version { get; private set; }

    PhysicsWorld? _physics;
    PhysicsWorld2D? _physics2D;
    Ephir.Audio.AudioEngine? _audio;

    /// <summary>The sound engine: the game's, or one set directly (tests, tools). Null without either.</summary>
    public Ephir.Audio.AudioEngine? Audio
    {
        get => _audio ?? Game?.Audio;
        set => _audio = value;
    }

    /// <summary>The scene's 3D physics: raycasts, overlap queries, gravity, layers. Created the first time it's needed.</summary>
    public PhysicsWorld Physics => _physics ??= new PhysicsWorld(this);

    /// <summary>The scene's 2D physics, in the XY plane. Created the first time it's needed.</summary>
    public PhysicsWorld2D Physics2D => _physics2D ??= new PhysicsWorld2D(this);

    /// <summary>The scene's running tweens (see <see cref="Animation.Tween"/>), advanced in play mode after Update.</summary>
    public Animation.TweenRunner Tweens { get; } = new();

    public IReadOnlyList<Entity> Roots => RootList;
    public int EntityCount => _byId.Count;

    internal void Touch() => Version++;

    // ---------------------------------------------------------------- entities

    public Entity CreateEntity(string name = "Entity", Entity? parent = null) => CreateEntity(Guid.NewGuid(), name, parent);

    internal Entity CreateEntity(Guid id, string name, Entity? parent, int index = -1)
    {
        if (parent is not null && parent.Scene != this) throw new ArgumentException("The parent belongs to another scene.", nameof(parent));
        var entity = new Entity(this, id, name);
        _byId[id] = entity;
        if (parent is null)
        {
            if (index < 0 || index > RootList.Count) RootList.Add(entity);
            else RootList.Insert(index, entity);
        }
        else parent.AttachChild(entity, index);
        Touch();
        return entity;
    }

    /// <summary>Removes the entity and its children. During an update this happens at the end of the frame.</summary>
    public void Destroy(Entity entity)
    {
        if (entity.IsDestroyed || entity.Scene != this) return;
        if (_updating)
        {
            _pendingDestroy.Add(entity);
            return;
        }
        foreach (var e in entity.SelfAndDescendants().Reverse())
        {
            foreach (var c in e.Components.Reverse()) SafeCall(c, c.OnDestroy, "OnDestroy");
            e.IsDestroyed = true;
            _byId.Remove(e.Id);
        }
        if (entity.Parent is { } parent) parent.DetachChild(entity);
        else RootList.Remove(entity);
        Touch();
    }

    /// <summary>Copies an entity and its children (components and values included) with new ids.</summary>
    public Entity Instantiate(Entity original, Entity? parent = null)
    {
        var data = SceneSerializer.SerializeEntities([original]);
        var copies = SceneSerializer.DeserializeEntities(this, data, parent ?? (original.Scene == this ? original.Parent : null), newIds: true);
        return copies[0];
    }

    /// <summary>Creates an instance of a prefab (under <paramref name="parent"/>, at its local <paramref name="position"/>).</summary>
    public Entity Instantiate(Prefab prefab, Vector3 position = default, Entity? parent = null) =>
        Prefabs.Instantiate(this, prefab.Path, parent, position);

    public Entity? FindById(Guid id) => _byId.GetValueOrDefault(id);

    /// <summary>The first entity with this name (depth first).</summary>
    public Entity? Find(string name) => All().FirstOrDefault(e => e.Name == name);

    /// <summary>Every entity, depth first in hierarchy order.</summary>
    public IEnumerable<Entity> All()
    {
        foreach (var root in RootList.ToArray())
        foreach (var e in root.SelfAndDescendants())
            yield return e;
    }

    public T? FindComponent<T>() where T : class
    {
        foreach (var e in All())
            if (e.GetComponent<T>() is { } c) return c;
        return null;
    }

    public IEnumerable<T> FindComponents<T>() where T : class => All().SelectMany(e => e.GetComponents<T>());

    /// <summary>The camera the game is seen through: the first enabled <see cref="SceneCamera"/> in an active entity.</summary>
    public SceneCamera? MainCamera
    {
        get
        {
            foreach (var cam in FindComponents<SceneCamera>())
                if (cam.IsActive) return cam;
            return null;
        }
    }

    /// <summary>The nearest entity whose bounds the ray hits, or null.</summary>
    public (Entity Entity, float Distance)? Raycast(Ray ray, Func<Entity, bool>? filter = null)
    {
        (Entity, float)? best = null;
        foreach (var e in All())
        {
            if (!e.ActiveInHierarchy || (filter is not null && !filter(e))) continue;
            foreach (var c in e.Components)
            {
                if (c is not IHasBounds b || !c.Enabled || b.GetBounds() is not { } box) continue;
                if (box.Intersect(ray) is { } t && (best is null || t < best.Value.Item2)) best = (e, t);
            }
        }
        return best;
    }

    // ---------------------------------------------------------------- play mode

    internal void Update(GameTime time)
    {
        if (!IsPlaying) return;
        _physics?.Interpolate(Game?.FixedAlpha ?? 1f);
        _physics2D?.Interpolate(Game?.FixedAlpha ?? 1f);
        CollectActive();
        _updating = true;
        foreach (var c in _updateList)
        {
            if (c.Entity.IsDestroyed) continue;
            if (!c.Started)
            {
                c.Started = true;
                SafeCall(c, c.Start, "Start");
            }
            SafeCall(c, () => c.Update(time), "Update");
        }
        Tweens.Update(time.DeltaTime);
        _updating = false;
        FlushDestroyed();
        UpdateListener();
    }

    /// <summary>Puts the audio listener at the AudioListener entity, or the main camera's focus point.</summary>
    void UpdateListener()
    {
        if (Audio is not { } audio) return;
        var listener = FindComponents<Ephir.Scenes.Audio.AudioListener>().FirstOrDefault(l => l.IsActive);
        var camera = MainCamera;
        var right = camera?.Camera.Right ?? System.Numerics.Vector3.UnitX;
        var position = listener?.Transform.Position ?? camera?.Transform.Position;
        if (position is { } p) audio.SetListener(p, right);
    }

    internal void FixedUpdate(float dt)
    {
        if (!IsPlaying) return;
        CollectActive();
        _updating = true;
        foreach (var c in _updateList)
            if (c.Started && !c.Entity.IsDestroyed) SafeCall(c, () => c.FixedUpdate(dt), "FixedUpdate");
        // Physics steps after the scripts' FixedUpdate; collision callbacks run inside the step.
        Physics.Step(dt);
        Physics2D.Step(dt);
        _updating = false;
        FlushDestroyed();
    }

    void CollectActive()
    {
        _updateList.Clear();
        foreach (var e in All())
        {
            if (!e.ActiveInHierarchy) continue;
            foreach (var c in e.Components)
                if (c.Enabled && c is not Transform) _updateList.Add(c);
        }
    }

    void FlushDestroyed()
    {
        if (_pendingDestroy.Count == 0) return;
        var list = _pendingDestroy.ToArray();
        _pendingDestroy.Clear();
        foreach (var e in list) Destroy(e);
    }

    /// <summary>Destroys every entity, calling OnDestroy on all components.</summary>
    public void Unload()
    {
        foreach (var root in RootList.ToArray()) Destroy(root);
        Tweens.Clear();
        _physics?.Dispose();
        _physics = null;
        _physics2D?.Dispose();
        _physics2D = null;
    }

    /// <summary>Runs a component callback, logging (once per message) instead of crashing when it throws.</summary>
    internal void SafeCall(Component component, Action action, string what)
    {
        try
        {
            action();
        }
        catch (Exception e)
        {
            if (_reportedErrors.Add((component, e.Message)))
                Log.Error($"{component.GetType().Name}.{what} on '{component.Entity.Name}' threw {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
        }
    }

    internal void AwakeAll(IEnumerable<Entity> entities)
    {
        foreach (var e in entities)
        foreach (var c in e.Components.ToArray())
        {
            SafeCall(c, c.OnValidate, "OnValidate");
            SafeCall(c, c.Awake, "Awake");
        }
    }
}
