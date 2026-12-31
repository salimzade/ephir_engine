using System.Numerics;
using System.Text.Json.Nodes;

namespace Ephir.Scenes.Animation;

/// <summary>A value at a moment of a <see cref="TimelineTrack"/>.</summary>
/// <param name="Json">The value as scene files store it, so a track survives while its script is missing or doesn't compile.</param>
/// <param name="Ease">How the value moves from this key to the next.</param>
/// <param name="Hold">Keep the value until the next key instead of moving toward it.</param>
public readonly record struct TimelineKey(float Time, string Json, Ease Ease = Ease.Linear, bool Hold = false)
{
    public static TimelineKey Of(float time, object? value, Ease ease = Ease.Linear, bool hold = false) =>
        new(time, SceneSerializer.WriteValue(value)?.ToJsonString() ?? "null", ease, hold);

    internal object? Read(Type type) => SceneSerializer.ReadValue(JsonNode.Parse(Json), type);
}

/// <summary>The keys of one field: which entity (by name, below the player's), which component, which member.</summary>
public sealed class TimelineTrack : IEquatable<TimelineTrack>
{
    /// <summary>In place of a component: the entity itself, whose only member is <c>Active</c>.</summary>
    public const string EntityItself = "";
    public const string ActiveMember = "Active";

    readonly TimelineKey[] _keys;

    /// <param name="entity">Names from the player's entity down, joined by '/'. Empty: the player's own entity.</param>
    /// <param name="component">Full type name of the component, or <see cref="EntityItself"/>.</param>
    public TimelineTrack(string entity, string component, string member, IEnumerable<TimelineKey> keys)
    {
        (Entity, Component, Member) = (entity, component, member);
        _keys = [.. keys.OrderBy(k => k.Time)];
        if (_keys.Length == 0) throw new ArgumentException("A track needs at least one key.", nameof(keys));
    }

    public string Entity { get; }
    public string Component { get; }
    public string Member { get; }
    public IReadOnlyList<TimelineKey> Keys => _keys;

    public TimelineTrack With(IEnumerable<TimelineKey> keys) => new(Entity, Component, Member, keys);
    public TimelineTrack At(string entity) => new(entity, Component, Member, _keys);
    public bool SameField(TimelineTrack other) => Entity == other.Entity && Component == other.Component && Member == other.Member;

    /// <summary>This track with a key at <paramref name="time"/>: a new one, or the one there with a new value.</summary>
    public TimelineTrack SetKey(float time, object? value)
    {
        var keys = _keys.ToList();
        int at = keys.FindIndex(k => MathF.Abs(k.Time - time) < 0.005f);
        if (at >= 0) keys[at] = TimelineKey.Of(keys[at].Time, value, keys[at].Ease, keys[at].Hold);
        else
        {
            var previous = keys.LastOrDefault(k => k.Time < time, keys[0]);
            keys.Add(TimelineKey.Of(time, value, previous.Ease, previous.Hold));
        }
        return With(keys);
    }

    public bool Equals(TimelineTrack? other) => other is not null && SameField(other) && _keys.AsSpan().SequenceEqual(other._keys);
    public override bool Equals(object? obj) => Equals(obj as TimelineTrack);
    public override int GetHashCode() => HashCode.Combine(Entity, Component, Member, _keys.Length);
}

/// <summary>A named moment, sent to scripts when the playhead passes it.</summary>
public readonly record struct TimelineEvent(float Time, string Name);

/// <summary>
/// Keys for any fields of an entity's components and its children's: doors, cutscenes, menus. Made in the editor's
/// Timeline panel, saved with the scene or prefab, played by a <see cref="Components.TimelinePlayer"/>. Never changes
/// once made; assign a new one instead.
/// </summary>
public sealed class Timeline : IEquatable<Timeline>
{
    public const float MinLength = 0.05f;

    readonly TimelineTrack[] _tracks;
    readonly TimelineEvent[] _events;

    public Timeline(float length, IEnumerable<TimelineTrack>? tracks = null, IEnumerable<TimelineEvent>? events = null)
    {
        Length = float.IsFinite(length) ? MathF.Max(MinLength, length) : 1f;
        _tracks = [.. tracks ?? []];
        _events = [.. (events ?? []).OrderBy(e => e.Time)];
    }

    /// <summary>Seconds. Keys after it are kept but not reached.</summary>
    public float Length { get; }
    public IReadOnlyList<TimelineTrack> Tracks => _tracks;
    public IReadOnlyList<TimelineEvent> Events => _events;

    public Timeline With(float? length = null, IEnumerable<TimelineTrack>? tracks = null, IEnumerable<TimelineEvent>? events = null) =>
        new(length ?? Length, tracks ?? _tracks, events ?? _events);

    public Timeline Replace(int track, TimelineTrack with) => With(tracks: _tracks.Select((t, i) => i == track ? with : t));

    public bool Equals(Timeline? other) => other is not null && Length == other.Length
        && _tracks.AsSpan().SequenceEqual(other._tracks) && _events.AsSpan().SequenceEqual(other._events);
    public override bool Equals(object? obj) => Equals(obj as Timeline);
    public override int GetHashCode() => HashCode.Combine(Length, _tracks.Length, _events.Length);

    // ---------------------------------------------------------------- finding entities

    /// <summary>Where <paramref name="entity"/> is below <paramref name="root"/>, as tracks store it.</summary>
    public static string PathOf(Entity root, Entity entity)
    {
        var path = "";
        for (var e = entity; e is not null && e != root; e = e.Parent) path = path.Length == 0 ? e.Name : $"{e.Name}/{path}";
        return path;
    }

    /// <summary>The first entity below <paramref name="root"/> at a path, or null.</summary>
    public static Entity? Find(Entity root, string path)
    {
        if (path.Length == 0) return root;
        foreach (var child in root.Children)
        {
            if (child.Name == path) return child;
            if (path.StartsWith(child.Name + "/", StringComparison.Ordinal) && Find(child, path[(child.Name.Length + 1)..]) is { } found) return found;
        }
        return null;
    }

    // ---------------------------------------------------------------- JSON

    internal JsonNode ToJson()
    {
        var node = new JsonObject
        {
            ["length"] = Length,
            ["tracks"] = new JsonArray([.. _tracks.Select(t => (JsonNode)new JsonObject
            {
                ["entity"] = t.Entity,
                ["component"] = t.Component,
                ["member"] = t.Member,
                ["keys"] = new JsonArray([.. t.Keys.Select(KeyJson)]),
            })]),
        };
        if (_events.Length > 0)
            node["events"] = new JsonArray([.. _events.Select(e => (JsonNode)new JsonObject { ["time"] = e.Time, ["name"] = e.Name })]);
        return node;
    }

    static JsonNode KeyJson(TimelineKey k)
    {
        var node = new JsonObject { ["time"] = k.Time, ["value"] = JsonNode.Parse(k.Json) };
        if (k.Hold) node["hold"] = true;
        else if (k.Ease != Ease.Linear) node["ease"] = k.Ease.ToString();
        return node;
    }

    internal static Timeline FromJson(JsonNode node)
    {
        static string Text(JsonNode? n, string name) => n?[name]?.GetValue<string>() ?? "";
        static float Time(JsonNode? n) => (float)SceneSerializer.Number(n?["time"]);
        return new Timeline((float)SceneSerializer.Number(node["length"]),
            (node["tracks"] as JsonArray ?? []).Where(t => t?["keys"] is JsonArray { Count: > 0 }).Select(t =>
                new TimelineTrack(Text(t, "entity"), Text(t, "component"), Text(t, "member"),
                    t!["keys"]!.AsArray().Select(k => new TimelineKey(Time(k), k?["value"]?.ToJsonString() ?? "null",
                        k?["ease"] is { } ease ? Enum.Parse<Ease>(ease.GetValue<string>(), ignoreCase: true) : Ease.Linear,
                        k?["hold"]?.GetValue<bool>() ?? false)))),
            (node["events"] as JsonArray ?? []).Select(e => new TimelineEvent(Time(e), Text(e, "name"))));
    }
}

/// <summary>A track connected to the live field it drives.</summary>
sealed class TimelineBinding
{
    readonly TimelineTrack _track;
    readonly Component? _component;
    readonly ComponentMember? _member; // null: the entity's Active switch
    readonly object?[] _values;

    TimelineBinding(TimelineTrack track, Entity entity, Component? component, ComponentMember? member, object?[] values) =>
        (_track, Entity, _component, _member, _values) = (track, entity, component, member, values);

    public TimelineTrack Track => _track;
    public Entity Entity { get; }
    public Component? Component => _component;
    public ComponentMember? Member => _member;
    public Type Type => _member?.Type ?? typeof(bool);
    public bool IsAlive => !Entity.IsDestroyed && (_component is null || Entity.Components.Contains(_component));

    /// <summary>Finds the track's field, or explains why it can't be animated.</summary>
    public static TimelineBinding? Bind(Entity root, TimelineTrack track, out string? problem)
    {
        problem = null;
        if (Timeline.Find(root, track.Entity) is not { } entity) problem = $"There is no entity \"{track.Entity}\" below \"{root.Name}\".";
        else
        {
            Component? component = null;
            ComponentMember? member = null;
            if (track.Component != TimelineTrack.EntityItself)
            {
                component = entity.Components.FirstOrDefault(c => c.GetType().FullName == track.Component);
                member = component is null ? null : Members.Of(component.GetType()).FirstOrDefault(m => m.Name == track.Member);
                if (component is null) problem = $"\"{entity.Name}\" has no {track.Component.Split('.')[^1]}.";
                else if (member is null || !CanAnimate(member)) problem = $"{track.Component.Split('.')[^1]} has no {track.Member} to animate.";
            }
            if (problem is null)
            {
                var type = member?.Type ?? typeof(bool);
                try { return new TimelineBinding(track, entity, component, member, [.. track.Keys.Select(k => k.Read(type))]); }
                catch (Exception e) when (e is FormatException or InvalidOperationException or ArgumentException or System.Text.Json.JsonException)
                {
                    problem = $"{track.Member} changed its type: {e.Message}";
                }
            }
        }
        return null;
    }

    /// <summary>Entity references are ids inside one scene, which a timeline in a prefab couldn't follow; timelines don't nest.</summary>
    public static bool CanAnimate(ComponentMember m) =>
        m.Type != typeof(Timeline) && !MemberValues.HoldsReferences(m.Type) && MemberValues.ElementType(m.Type) is null;

    public object? Current
    {
        get => _member is null ? Entity.Active : _member.GetValue(_component!);
        set
        {
            if (_member is null) Entity.Active = value is true;
            else
            {
                _member.SetValue(_component!, value);
                Entity.Scene.SafeCall(_component!, _component!.OnValidate, "OnValidate");
            }
        }
    }

    public object? Sample(float time)
    {
        var keys = _track.Keys;
        if (time <= keys[0].Time) return _values[0];
        for (int i = 1; i < keys.Count; i++)
        {
            if (time >= keys[i].Time) continue;
            var from = keys[i - 1];
            if (from.Hold) return _values[i - 1];
            return Blend(_values[i - 1], _values[i], Easing.Evaluate(from.Ease, (time - from.Time) / (keys[i].Time - from.Time)));
        }
        return _values[^1];
    }

    /// <summary>Numbers, vectors and colors move; anything else (switches, texts, assets) changes at the next key.</summary>
    static object? Blend(object? a, object? b, float t) => (a, b) switch
    {
        (float x, float y) => x + (y - x) * t,
        (double x, double y) => x + (y - x) * t,
        (int x, int y) => (int)MathF.Round(x + (y - x) * t),
        (Vector2 x, Vector2 y) => x + (y - x) * t,
        (Vector3 x, Vector3 y) => x + (y - x) * t,
        (Vector4 x, Vector4 y) => x + (y - x) * t,
        (Color x, Color y) => Positive(Gradient.Lerp(x, y, t)),
        _ => a,
    };

    static Color Positive(Color c) => new(MathF.Max(0, c.R), MathF.Max(0, c.G), MathF.Max(0, c.B), Math.Clamp(c.A, 0, 1)); // back and elastic overshoot
}
