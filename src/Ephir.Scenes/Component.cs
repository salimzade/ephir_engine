using System.Numerics;
using Ephir.Graphics;
using Ephir.Physics;
using Ephir.Platform;

namespace Ephir.Scenes;

/// <summary>
/// A piece of behavior or data on an <see cref="Entity"/>. Subclass it for your game's scripts.
/// Public fields and properties of supported types are saved with the scene and shown in the inspector.
/// </summary>
/// <remarks>
/// Lifecycle: <see cref="Awake"/> when the component joins a scene (edit and play mode),
/// <see cref="Start"/> before its first update in play mode, then <see cref="Update"/> every frame and
/// <see cref="FixedUpdate"/> at a fixed rate, and <see cref="OnDestroy"/> when it is removed.
/// </remarks>
/// <example><code>
/// public sealed class Spinner : Component
/// {
///     [Range(0, 360)] public float DegreesPerSecond = 90;
///     protected override void Update(GameTime time) =>
///         Transform.LocalEulerAngles += new Vector3(0, DegreesPerSecond * time.DeltaTime, 0);
/// }
/// </code></example>
public abstract class Component
{
    /// <summary>Disabled components don't update or render.</summary>
    [HideInInspector] public bool Enabled { get; set; } = true;

    public Entity Entity { get; internal set; } = null!;
    public Transform Transform => Entity.Transform;
    public Scene Scene => Entity.Scene;

    /// <summary>True while the component and its entity (and all parents) are enabled and active.</summary>
    public bool IsActive => Enabled && Entity.ActiveInHierarchy;

    internal bool Started;

    /// <summary>OnDestroy was called (or is running): it never is again, and neither is Update.</summary>
    internal bool IsRemoved;

    // ---------------------------------------------------------------- lifecycle

    /// <summary>Called when the component joins a scene, in edit and play mode, after the scene's references are resolved.</summary>
    protected internal virtual void Awake() { }

    /// <summary>Called once before the first <see cref="Update"/> in play mode.</summary>
    protected internal virtual void Start() { }

    protected internal virtual void Update(GameTime time) { }

    protected internal virtual void FixedUpdate(float dt) { }

    /// <summary>Called after a value was changed in the inspector or loaded from a file.</summary>
    protected internal virtual void OnValidate() { }

    /// <summary>Called when the component or its entity is destroyed, or the scene is unloaded.</summary>
    protected internal virtual void OnDestroy() { }

    // ---------------------------------------------------------------- physics callbacks (sent to the entity with the rigidbody)

    /// <summary>This entity's collider started touching another one.</summary>
    protected internal virtual void OnCollisionEnter(Collision collision) { }

    /// <summary>This entity's collider stopped touching another one.</summary>
    protected internal virtual void OnCollisionExit(Collision collision) { }

    /// <summary>Something entered a trigger: this entity's, or the trigger we entered is <paramref name="other"/>.</summary>
    protected internal virtual void OnTriggerEnter(Collider other) { }

    protected internal virtual void OnTriggerExit(Collider other) { }

    /// <summary>This entity's 2D collider started touching another one.</summary>
    protected internal virtual void OnCollisionEnter2D(Collision2D collision) { }

    /// <summary>This entity's 2D collider stopped touching another one.</summary>
    protected internal virtual void OnCollisionExit2D(Collision2D collision) { }

    /// <summary>Something entered a 2D trigger: this entity's, or the trigger we entered is <paramref name="other"/>.</summary>
    protected internal virtual void OnTriggerEnter2D(Collider2D other) { }

    protected internal virtual void OnTriggerExit2D(Collider2D other) { }

    // ---------------------------------------------------------------- helpers for scripts

    public T? GetComponent<T>() where T : class => Entity.GetComponent<T>();

    /// <summary>The running game. Throws when the scene isn't attached to one (for example in unit tests).</summary>
    protected SceneGame Game => Scene.Game ?? throw new InvalidOperationException("This scene is not running in a game.");

    protected Input Input => Game.Input;

    /// <summary>The scene's physics: <c>Physics.Raycast(...)</c>, <c>Physics.OverlapSphere(...)</c>, <c>Physics.Gravity</c>.</summary>
    protected PhysicsWorld Physics => Scene.Physics;

    /// <summary>The scene's 2D physics, in the XY plane: <c>Physics2D.Raycast(...)</c>, <c>Physics2D.Gravity</c>.</summary>
    protected PhysicsWorld2D Physics2D => Scene.Physics2D;

    /// <summary>The rigidbody on this entity, or null.</summary>
    protected Rigidbody? Rigidbody => Entity.GetComponent<Rigidbody>();

    /// <summary>The 2D rigidbody on this entity, or null.</summary>
    protected Rigidbody2D? Rigidbody2D => Entity.GetComponent<Rigidbody2D>();

    /// <summary>The camera the game is seen through (the scene's main camera).</summary>
    protected Camera? MainCamera => Scene.MainCamera?.Camera;

    /// <summary>A ray from the main camera through the mouse cursor, or null when the cursor is outside the game view.</summary>
    protected Ray? MouseRay() => Game.MouseRay();

    /// <summary>Shakes the main camera (see <see cref="Components.SceneCamera.Shake"/>): 0.2 for a hit, 0.5 for an explosion.</summary>
    protected void ShakeCamera(float amount) => Scene.MainCamera?.Shake(amount);

    /// <summary>
    /// Plays a sound file once at a world position (this entity's by default), with a little random pitch so repeats
    /// differ: <c>PlaySound("Sounds/hit.wav")</c>. Pass <paramref name="spatial"/> false for flat UI sounds.
    /// </summary>
    protected Ephir.Audio.AudioVoice? PlaySound(string clip, float volume = 1f, float pitchVariation = 0.06f,
        Vector3? position = null, bool spatial = true, string bus = "Effects")
    {
        if (Scene.Audio is not { } audio || Audio.AudioClips.Get(clip) is not { } c) return null;
        return audio.Play(c, new Ephir.Audio.SoundOptions
        {
            Volume = volume,
            Pitch = 1f + (Random.Shared.NextSingle() * 2f - 1f) * pitchVariation,
            Position = spatial ? position ?? Transform.Position : null,
            Bus = bus,
        });
    }

    /// <summary>Keeps <paramref name="entity"/>'s root alive when the scene changes (adds a <see cref="Persistent"/> to it).</summary>
    protected void DontDestroyOnLoad(Entity entity)
    {
        var root = entity;
        while (root.Parent is not null) root = root.Parent;
        if (root.GetComponent<Persistent>() is null) root.AddComponent<Persistent>();
    }

    protected Entity Instantiate(Entity original, Entity? parent = null) => Scene.Instantiate(original, parent);

    /// <summary>Creates an instance of a prefab, e.g. <c>Instantiate(Enemy, new Vector3(3, 0, 5))</c>.</summary>
    protected Entity Instantiate(Prefab prefab, Vector3 position = default, Entity? parent = null) => Scene.Instantiate(prefab, position, parent);

    protected void Destroy(Entity entity) => Scene.Destroy(entity);

    protected static Vector3 V(float x, float y, float z) => new(x, y, z);
}
