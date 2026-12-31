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
        if (entity.IsDestroyed || entity.IsDestroying || entity.Scene != this) return;
        if (_updating)
        {
            _pendingDestroy.Add(entity);
            return;
        }
        // OnDestroy may destroy more, also this entity or a parent of it: whatever is on its way out already is left alone.
        var tree = entity.SelfAndDescendants().Where(e => !e.IsDestroying).Reverse().ToArray();
        foreach (var e in tree) e.IsDestroying = true;
        foreach (var e in tree)
        {
            foreach (var c in e.Components.Reverse().ToArray()) CallOnDestroy(c);
            e.IsDestroyed = true;
            _byId.Remove(e.Id);
        }
        if (entity.Parent is { } parent) parent.DetachChild(entity);
        else RootList.Remove(entity);
        Touch();
    }

    internal void CallOnDestroy(Component c)
    {
        if (c.IsRemoved) return;
        c.IsRemoved = true;
        SafeCall(c, c.OnDestroy, "OnDestroy");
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
        foreach (var e in Flat)
            if (!e.IsDestroyed) yield return e;
    }

    public T? FindComponent<T>() where T : class
    {
        foreach (var c in ComponentsOf<T>())
            if (c is Component { IsRemoved: false }) return c;
        return null;
    }

    /// <summary>Every component of a type (a class or an interface), in hierarchy order. Cheap to call every frame.</summary>
    public IEnumerable<T> FindComponents<T>() where T : class
    {
        foreach (var c in ComponentsOf<T>())
            if (c is Component { IsRemoved: false }) yield return c;
    }

    // Snapshots of the hierarchy, good until Version changes. An array is never modified once handed out, so code that
    // walks one may add and destroy entities meanwhile.
    Entity[] _flat = [];
    int _flatVersion = -1;
    readonly List<Entity> _walk = [];
    readonly Dictionary<Type, Array> _byType = [];

    /// <summary>Every entity, depth first in hierarchy order. Don't modify.</summary>
    internal Entity[] Flat
    {
        get
        {
            if (_flatVersion == Version) return _flat;
            _byType.Clear();
            _walk.Clear();
            foreach (var root in RootList) root.CollectTree(_walk);
            _flat = [.. _walk];
            _walk.Clear();
            _flatVersion = Version;
            return _flat;
        }
    }

    /// <summary>
    /// Every component of a type without allocating, inactive ones included. Don't modify. A component that is removed
    /// during the walk is still in it.
    /// </summary>
    internal T[] ComponentsOf<T>() where T : class
    {
        var entities = Flat;
        if (_byType.TryGetValue(typeof(T), out var known)) return (T[])known;
        var found = new List<T>();
        foreach (var e in entities)
        foreach (var c in e.ComponentList)
            if (c is T t) found.Add(t);
        var result = found.ToArray();
        _byType[typeof(T)] = result;
        return result;
    }

    /// <summary>The camera the game is seen through: the first enabled <see cref="SceneCamera"/> in an active entity.</summary>
    public SceneCamera? MainCamera
    {
        get
        {
            foreach (var cam in ComponentsOf<SceneCamera>())
                if (cam.IsActive && !cam.IsRemoved) return cam;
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
            if (c.IsRemoved) continue;
            if (!c.Started)
            {
                c.Started = true;
                SafeCall(c, c.Start, "Start");
                if (c.IsRemoved) continue;
            }
            // Not through SafeCall: a closure per component per frame is work for the garbage collector.
            try { c.Update(time); }
            catch (Exception e) { ReportError(c, e, "Update"); }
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
        Ephir.Scenes.Audio.AudioListener? listener = null;
        foreach (var l in ComponentsOf<Ephir.Scenes.Audio.AudioListener>())
            if (l.IsActive) { listener = l; break; }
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
        {
            if (!c.Started || c.IsRemoved) continue;
            try { c.FixedUpdate(dt); }
            catch (Exception e) { ReportError(c, e, "FixedUpdate"); }
        }
        // Physics steps after the scripts' FixedUpdate; collision callbacks run inside the step.
        Physics.Step(dt);
        Physics2D.Step(dt);
        _updating = false;
        FlushDestroyed();
    }

    void CollectActive()
    {
        _updateList.Clear();
        foreach (var e in Flat)
        {
            var components = e.ComponentList;
            if (components.Count == 1 || !e.ActiveInHierarchy) continue; // only a Transform: nothing to update
            foreach (var c in components)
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
            ReportError(component, e, what);
        }
    }

    internal void ReportError(Component component, Exception e, string what)
    {
        if (_reportedErrors.Add((component, e.Message)))
            Log.Error($"{component.GetType().Name}.{what} on '{component.Entity.Name}' threw {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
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
