namespace Ephir.Scenes;

/// <summary>
/// An object in a <see cref="Scene"/>: a name, a <see cref="Scenes.Transform"/>, child entities and components.
/// Create entities with <see cref="Scene.CreateEntity"/>.
/// </summary>
public sealed class Entity
{
    readonly List<Entity> _children = [];
    readonly List<Component> _components = [];
    string _name;

    public Guid Id { get; internal set; }
    public Scene Scene { get; }
    public Transform Transform { get; }
    public Entity? Parent { get; private set; }
    public IReadOnlyList<Entity> Children => _children;
    public IReadOnlyList<Component> Components => _components;

    /// <summary><see cref="Components"/> as the list itself, which loops without allocating.</summary>
    internal List<Component> ComponentList => _components;
    public bool IsDestroyed { get; internal set; }

    /// <summary>Its OnDestroy calls are running: destroying it again must do nothing.</summary>
    internal bool IsDestroying;

    public string Name
    {
        get => _name;
        set
        {
            if (value == _name) return;
            _name = string.IsNullOrWhiteSpace(value) ? "Entity" : value;
            Scene.Touch(); // animated bones are found by name
        }
    }

    /// <summary>Inactive entities (and their children) don't update or render.</summary>
    public bool Active { get; set; } = true;

    public bool ActiveInHierarchy
    {
        get
        {
            for (var e = this; e is not null; e = e.Parent)
                if (!e.Active) return false;
            return true;
        }
    }

    // ---------------------------------------------------------------- prefabs

    /// <summary>On the root of a prefab instance: the prefab's asset path. Null everywhere else.</summary>
    public string? PrefabPath { get; internal set; }

    /// <summary>On every entity of a prefab instance: the id of the matching entity inside the prefab file.</summary>
    public Guid? PrefabSource { get; internal set; }

    /// <summary>Overrides read from the scene file, used once when the instance is first synced with its prefab.</summary>
    internal HashSet<string>? LoadedOverrides { get; set; }

    /// <summary>True on the root entity of a prefab instance.</summary>
    public bool IsPrefabRoot => PrefabPath is not null;

    /// <summary>The root of the prefab instance this entity belongs to (itself included), or null.</summary>
    public Entity? PrefabRoot
    {
        get
        {
            for (var e = this; e is not null; e = e.Parent)
            {
                if (e.PrefabPath is not null) return e;
                if (e.PrefabSource is null) return null; // an entity added to an instance by hand
            }
            return null;
        }
    }

    internal Entity(Scene scene, Guid id, string name)
    {
        Scene = scene;
        Id = id;
        _name = string.IsNullOrWhiteSpace(name) ? "Entity" : name;
        Transform = new Transform { Entity = this };
        _components.Add(Transform);
    }

    // ---------------------------------------------------------------- components

    public T AddComponent<T>() where T : Component, new() => (T)AddComponent(typeof(T));

    public Component AddComponent(Type type)
    {
        if (!typeof(Component).IsAssignableFrom(type) || type.IsAbstract)
            throw new ArgumentException($"{type.Name} is not a component type.", nameof(type));
        if (type == typeof(Transform)) throw new InvalidOperationException("Every entity already has a Transform.");
        var component = (Component)Activator.CreateInstance(type)!;
        AttachComponent(component, awake: true);
        return component;
    }

    internal void AttachComponent(Component component, bool awake)
    {
        component.Entity = this;
        _components.Add(component);
        Scene.Touch();
        if (awake) Scene.SafeCall(component, component.Awake, "Awake");
    }

    /// <summary>First component of type <typeparamref name="T"/> (a class or an interface), or null.</summary>
    public T? GetComponent<T>() where T : class
    {
        foreach (var c in _components)
            if (c is T t) return t;
        return null;
    }

    public IEnumerable<T> GetComponents<T>() where T : class => _components.OfType<T>();

    public T? GetComponentInChildren<T>() where T : class
    {
        if (GetComponent<T>() is { } own) return own;
        foreach (var child in _children)
            if (child.GetComponentInChildren<T>() is { } found) return found;
        return null;
    }

    public bool RemoveComponent(Component component)
    {
        if (component is Transform || !_components.Remove(component)) return false;
        Scene.Touch();
        Scene.CallOnDestroy(component);
        return true;
    }

    /// <summary>Moves a component up or down in the list (the Transform always stays first).</summary>
    public void MoveComponent(Component component, int delta)
    {
        int i = _components.IndexOf(component);
        int j = Math.Clamp(i + delta, 1, _components.Count - 1);
        if (i <= 0 || i == j) return;
        _components.RemoveAt(i);
        _components.Insert(j, component);
        Scene.Touch();
    }

    // ---------------------------------------------------------------- hierarchy

    public int SiblingIndex => Parent is null ? Scene.RootList.IndexOf(this) : Parent._children.IndexOf(this);

    /// <summary>True if <paramref name="other"/> is this entity or one of its ancestors.</summary>
    public bool IsSelfOrDescendantOf(Entity other)
    {
        for (var e = this; e is not null; e = e.Parent)
            if (e == other) return true;
        return false;
    }

    /// <summary>
    /// Moves this entity under <paramref name="parent"/> (or to the scene root when null).
    /// With <paramref name="keepWorldPosition"/> it stays where it is on screen.
    /// </summary>
    public void SetParent(Entity? parent, bool keepWorldPosition = true, int index = -1)
    {
        if (parent is not null && (parent.Scene != Scene || parent.IsSelfOrDescendantOf(this)))
            throw new InvalidOperationException($"Cannot parent '{Name}' to '{parent.Name}'.");

        var world = Transform.WorldMatrix;
        var oldList = Parent is null ? Scene.RootList : Parent._children;
        var newList = parent is null ? Scene.RootList : parent._children;
        int oldIndex = oldList.IndexOf(this);
        oldList.RemoveAt(oldIndex);
        if (oldList == newList && index > oldIndex) index--;
        Parent = parent;
        if (index < 0 || index > newList.Count) newList.Add(this);
        else newList.Insert(index, this);

        if (keepWorldPosition) Transform.SetWorldMatrix(world);
        Scene.Touch();
    }

    /// <summary>Called by the scene while building the hierarchy; skips the bookkeeping of <see cref="SetParent"/>.</summary>
    internal void AttachChild(Entity child, int index = -1)
    {
        child.Parent = this;
        if (index < 0 || index > _children.Count) _children.Add(child);
        else _children.Insert(index, child);
    }

    internal void DetachChild(Entity child) => _children.Remove(child);

    /// <summary>Adds this entity and all of its descendants to <paramref name="list"/>, depth first.</summary>
    internal void CollectTree(List<Entity> list)
    {
        list.Add(this);
        foreach (var child in _children) child.CollectTree(list);
    }

    /// <summary>This entity and all of its descendants, depth first.</summary>
    public IEnumerable<Entity> SelfAndDescendants()
    {
        yield return this;
        foreach (var child in _children.ToArray())
        foreach (var e in child.SelfAndDescendants())
            yield return e;
    }

    public Entity? FindChild(string name) => _children.FirstOrDefault(c => c.Name == name);

    public override string ToString() => $"{Name} ({Id.ToString()[..8]})";
}
