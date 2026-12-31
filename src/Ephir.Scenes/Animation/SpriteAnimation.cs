using System.Globalization;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Ephir.Scenes.Animation;

/// <summary>
/// A sprite sheet with named clips and a small state machine, saved as a <c>.anim</c> JSON asset and played by a
/// <see cref="Components.SpriteAnimator"/>. Frames are numbered left to right, top to bottom, from 0.
/// </summary>
/// <example><code>
/// {
///   "texture": "Sprites/hero_sheet.png", "columns": 4, "rows": 2,
///   "clips": [
///     { "name": "Idle", "frames": [0, 1], "fps": 2 },
///     { "name": "Walk", "frames": [4, 5, 6, 7], "fps": 10, "events": [{ "frame": 1, "name": "Step" }] },
///     { "name": "Jump", "frames": [2], "loop": false }
///   ],
///   "start": "Idle",
///   "transitions": [
///     { "from": "Idle", "to": "Walk", "when": "Speed > 0.1" },
///     { "from": "Walk", "to": "Idle", "when": "Speed <= 0.1" },
///     { "from": "*",    "to": "Jump", "when": "!Grounded" },
///     { "from": "Jump", "to": "Idle", "when": "Grounded" }
///   ]
/// }
/// </code></example>
public sealed class SpriteAnimation
{
    public string Texture { get; set; } = "";
    public int Columns { get; set; } = 1;
    public int Rows { get; set; } = 1;
    public List<AnimationClip> Clips { get; set; } = [];

    /// <summary>The first clip to play. Empty: the first clip in the list.</summary>
    public string? Start { get; set; }

    /// <summary>Checked in order every frame; the first that matches switches the clip.</summary>
    public List<AnimationTransition> Transitions { get; set; } = [];

    /// <summary>Where the editor's transition graph shows each clip (and <c>*</c>), in units from its middle.</summary>
    public Dictionary<string, float[]>? Layout { get; set; }

    public AnimationClip? Clip(string? name) =>
        string.IsNullOrEmpty(name) ? null : Clips.FirstOrDefault(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase));

    /// <summary>The clip named <see cref="Start"/>, or the first clip.</summary>
    public AnimationClip? StartClip => Clip(Start) ?? Clips.FirstOrDefault();

    static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
        TypeInfoResolver = SceneJson.Resolver,
    };

    /// <summary>Reads and checks an animation. Throws <see cref="FormatException"/> with a readable message when it's wrong.</summary>
    public static SpriteAnimation Parse(string json)
    {
        SpriteAnimation anim;
        try
        {
            anim = JsonSerializer.Deserialize<SpriteAnimation>(json, Options) ?? throw new FormatException("The file is empty.");
        }
        catch (JsonException e)
        {
            throw new FormatException($"Not valid animation JSON: {e.Message}");
        }
        anim.Texture = AssetDatabase.Resolve(anim.Texture ?? "");
        anim.Validate();
        return anim;
    }

    static readonly JsonSerializerOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping, TypeInfoResolver = SceneJson.Resolver };

    /// <summary>The file's text: one clip and one transition per line, defaults left out, as you would write it by hand.</summary>
    public string ToJson()
    {
        static string V<T>(T value) => JsonSerializer.Serialize(value, Plain);
        static string Block(IEnumerable<string> lines) => "[\n    " + string.Join(",\n    ", lines) + "\n  ]";
        var parts = new List<string>
        {
            $"\"texture\": {V(AssetDatabase.Reference(Texture))}",
            $"\"columns\": {Columns}",
            $"\"rows\": {Rows}",
            "\"clips\": " + Block(Clips.Select(c =>
            {
                var s = new StringBuilder($"{{ \"name\": {V(c.Name)}, \"frames\": [{string.Join(", ", c.Frames)}], \"fps\": {V(c.Fps)}");
                if (!c.Loop) s.Append(", \"loop\": false");
                if (c.Events.Count > 0)
                    s.Append($", \"events\": [{string.Join(", ", c.Events.Select(e => $"{{ \"frame\": {e.Frame}, \"name\": {V(e.Name)} }}"))}]");
                return s.Append(" }").ToString();
            })),
        };
        if (!string.IsNullOrEmpty(Start)) parts.Add($"\"start\": {V(Start)}");
        if (Transitions.Count > 0)
            parts.Add("\"transitions\": " + Block(Transitions.Select(t => $"{{ \"from\": {V(t.From)}, \"to\": {V(t.To)}"
                + (string.IsNullOrWhiteSpace(t.When) ? "" : $", \"when\": {V(t.When)}") + (t.AfterClip ? ", \"afterClip\": true }" : " }"))));
        if (Layout is { Count: > 0 })
            parts.Add("\"layout\": { " + string.Join(", ", Layout.Select(l => $"{V(l.Key)}: [{string.Join(", ", l.Value.Select(V))}]")) + " }");
        return "{\n  " + string.Join(",\n  ", parts) + "\n}\n";
    }

    // ---------------------------------------------------------------- editing

    /// <summary>Renames a clip wherever the file mentions it. False when the name is empty or taken.</summary>
    public bool RenameClip(AnimationClip clip, string name)
    {
        name = name.Trim();
        if (name.Length == 0 || name == "*" || Clip(name) is { } other && other != clip) return false;
        bool Same(string? n) => string.Equals(n, clip.Name, StringComparison.OrdinalIgnoreCase);
        if (Same(Start)) Start = name;
        foreach (var t in Transitions)
        {
            if (Same(t.From)) t.From = name;
            if (Same(t.To)) t.To = name;
        }
        if (Layout?.Remove(clip.Name, out var at) == true) Layout[name] = at;
        clip.Name = name;
        return true;
    }

    /// <summary>Removes a clip and the transitions from and to it.</summary>
    public void RemoveClip(AnimationClip clip)
    {
        bool Same(string? n) => string.Equals(n, clip.Name, StringComparison.OrdinalIgnoreCase);
        Clips.Remove(clip);
        Transitions.RemoveAll(t => Same(t.From) || Same(t.To));
        Layout?.Remove(clip.Name);
        if (Same(Start)) Start = null;
    }

    void Validate()
    {
        Columns = Math.Max(1, Columns);
        Rows = Math.Max(1, Rows);
        int frameCount = Columns * Rows;
        foreach (var clip in Clips)
        {
            if (string.IsNullOrWhiteSpace(clip.Name)) throw new FormatException("Every clip needs a name.");
            if (clip.Frames.Count == 0) throw new FormatException($"Clip \"{clip.Name}\" has no frames.");
            foreach (int f in clip.Frames)
                if (f < 0 || f >= frameCount)
                    throw new FormatException($"Clip \"{clip.Name}\" uses frame {f}, but the sheet has {frameCount} (0–{frameCount - 1}).");
            if (clip.Fps <= 0) throw new FormatException($"Clip \"{clip.Name}\" needs fps above 0.");
        }
        if (!string.IsNullOrEmpty(Start) && Clip(Start) is null) throw new FormatException($"Start clip \"{Start}\" doesn't exist.");
        foreach (var t in Transitions)
        {
            if (t.From != "*" && Clip(t.From) is null) throw new FormatException($"Transition from unknown clip \"{t.From}\".");
            if (Clip(t.To) is null) throw new FormatException($"Transition to unknown clip \"{t.To}\".");
            t.Conditions = AnimationCondition.ParseAll(t.When);
        }
    }

    /// <summary>The text of a new animation asset, for the editor's New menu.</summary>
    public static string Template(string texture = "") => $$"""
        {
          "texture": "{{texture}}",
          "columns": 4,
          "rows": 1,
          "clips": [
            { "name": "Idle", "frames": [0], "fps": 4 },
            { "name": "Walk", "frames": [0, 1, 2, 3], "fps": 10 }
          ],
          "start": "Idle",
          "transitions": [
            { "from": "Idle", "to": "Walk", "when": "Speed > 0.1" },
            { "from": "Walk", "to": "Idle", "when": "Speed <= 0.1" }
          ]
        }
        """;
}

public sealed class AnimationClip
{
    public string Name { get; set; } = "";
    /// <summary>Sheet frame numbers, in play order. Repeat a number to hold a frame longer.</summary>
    public List<int> Frames { get; set; } = [];
    public float Fps { get; set; } = 10f;
    public bool Loop { get; set; } = true;
    /// <summary>Named moments, sent to scripts when the clip reaches a frame (footsteps, the hit frame of an attack).</summary>
    public List<AnimationEventMark> Events { get; set; } = [];

    /// <summary>Moves a frame within the clip; its events go with it.</summary>
    public void MoveFrame(int from, int to)
    {
        int frame = Frames[from];
        Frames.RemoveAt(from);
        Frames.Insert(to, frame);
        foreach (var e in Events)
        {
            if (e.Frame == from) e.Frame = to;
            else if (from < e.Frame && e.Frame <= to) e.Frame--;
            else if (to <= e.Frame && e.Frame < from) e.Frame++;
        }
    }

    /// <summary>Removes a frame with its events.</summary>
    public void RemoveFrame(int index)
    {
        Frames.RemoveAt(index);
        Events.RemoveAll(e => e.Frame == index);
        foreach (var e in Events)
            if (e.Frame > index) e.Frame--;
    }

    /// <summary>Length of one play-through in seconds.</summary>
    [JsonIgnore] public float Length => Frames.Count / Fps;
}

public sealed class AnimationEventMark
{
    /// <summary>Index into the clip's <see cref="AnimationClip.Frames"/> list (not the sheet frame number).</summary>
    public int Frame { get; set; }
    public string Name { get; set; } = "";
}

public sealed class AnimationTransition
{
    /// <summary>Clip name, or <c>*</c> for any clip.</summary>
    public string From { get; set; } = "*";
    public string To { get; set; } = "";
    /// <summary>
    /// Conditions joined by <c>&amp;&amp;</c>: <c>Speed &gt; 0.1</c>, <c>Grounded</c>, <c>!Grounded</c>, <c>Attack</c> (a trigger).
    /// Empty: always (with <see cref="AfterClip"/>: as soon as the clip ends).
    /// </summary>
    public string? When { get; set; }
    /// <summary>Wait until the current clip has played to its end (one-shot clips such as attacks).</summary>
    public bool AfterClip { get; set; }

    [JsonIgnore] internal AnimationCondition[] Conditions { get; set; } = [];
}

/// <summary>One test in a transition's <c>when</c>: a parameter compared to a number, or a bool/trigger.</summary>
public readonly record struct AnimationCondition(string Parameter, string? Op, float Value, bool Negate)
{
    static readonly string[] Ops = [">=", "<=", "==", "!=", ">", "<"];

    public static AnimationCondition[] ParseAll(string? when)
    {
        if (string.IsNullOrWhiteSpace(when)) return [];
        return when.Split("&&", StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(Parse).ToArray();
    }

    public static AnimationCondition Parse(string text)
    {
        text = text.Trim();
        foreach (var op in Ops)
        {
            int i = text.IndexOf(op, StringComparison.Ordinal);
            if (i <= 0) continue;
            var name = text[..i].Trim();
            var value = text[(i + op.Length)..].Trim();
            float v = value.ToLowerInvariant() switch
            {
                "true" => 1f,
                "false" => 0f,
                _ => float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out var f)
                    ? f
                    : throw new FormatException($"\"{value}\" in \"{text}\" is not a number, true or false."),
            };
            CheckName(name, text);
            return new AnimationCondition(name, op, v, false);
        }
        bool negate = text.StartsWith('!');
        var bare = negate ? text[1..].Trim() : text;
        CheckName(bare, text);
        return new AnimationCondition(bare, null, 0, negate);
    }

    static void CheckName(string name, string text)
    {
        if (name.Length == 0 || !name.All(c => char.IsLetterOrDigit(c) || c == '_'))
            throw new FormatException($"Can't read the condition \"{text}\". Use e.g. Speed > 0.1, Grounded, !Grounded.");
    }

    /// <summary>True when the condition holds for these parameter values.</summary>
    public bool Holds(Func<string, float> value, Func<string, bool> triggered)
    {
        if (Op is null)
        {
            bool on = value(Parameter) != 0f || triggered(Parameter);
            return Negate ? !on : on;
        }
        float v = value(Parameter);
        return Op switch
        {
            ">" => v > Value,
            "<" => v < Value,
            ">=" => v >= Value,
            "<=" => v <= Value,
            "==" => MathF.Abs(v - Value) < 1e-5f,
            _ => MathF.Abs(v - Value) >= 1e-5f,
        };
    }
}

/// <summary>Loads <c>.anim</c> assets once, shares them, and reloads them when the file changes.</summary>
public static class SpriteAnimations
{
    sealed class Entry
    {
        public SpriteAnimation? Animation;
        public DateTime Stamp;
        public long CheckedAt;
    }

    static readonly Dictionary<string, Entry> Cache = new(StringComparer.Ordinal);
    const long CheckIntervalMs = 500;

    /// <summary>The animation at an asset path, or null when it's empty, missing or invalid (the error is logged once).</summary>
    public static SpriteAnimation? Get(string? assetPath)
    {
        if (string.IsNullOrWhiteSpace(assetPath)) return null;
        var key = assetPath.Replace('\\', '/');
        long now = Environment.TickCount64;
        lock (Cache)
        {
            if (Cache.TryGetValue(key, out var entry) && now - entry.CheckedAt < CheckIntervalMs) return entry.Animation;
            entry ??= Cache[key] = new Entry();
            entry.CheckedAt = now;
            var stamp = Assets.Stamp(key);
            if (stamp == entry.Stamp) return entry.Animation;
            bool reload = entry.Stamp != default;
            entry.Stamp = stamp;
            if (stamp == DateTime.MinValue)
            {
                Log.Warn($"Animation not found: {key}");
                return entry.Animation = null;
            }
            try
            {
                entry.Animation = SpriteAnimation.Parse(Assets.ReadText(key));
                if (reload) Log.Info($"Animation reloaded: {key}");
            }
            catch (Exception e) when (e is FormatException or IOException)
            {
                Log.Error($"{key}: {e.Message}{(entry.Animation is null ? "" : " Keeping the previous version.")}");
            }
            return entry.Animation;
        }
    }

    /// <summary>Forget everything (tests, or after the asset folder changed).</summary>
    public static void Forget()
    {
        lock (Cache) Cache.Clear();
    }
}
