using System.Text.Json.Nodes;

namespace Ephir.Scenes;

/// <summary>A point of a <see cref="Curve"/>.</summary>
public readonly record struct CurveKey(float Time, float Value);

/// <summary>
/// A value that changes over 0..1 (a particle's life, a fade), drawn in the inspector. Use it as a field of any
/// component: <c>public Curve? Falloff;</c>. Curves never change once made; assign a new one instead.
/// </summary>
public sealed class Curve : IEquatable<Curve>
{
    readonly CurveKey[] _keys;
    readonly float[] _slopes;

    /// <param name="smooth">Rounded instead of straight between keys. It never swings past the keys' values.</param>
    public Curve(IEnumerable<CurveKey> keys, bool smooth = false)
    {
        _keys = [.. keys.Select(k => k with { Time = Math.Clamp(k.Time, 0f, 1f) }).OrderBy(k => k.Time)];
        if (_keys.Length == 0) throw new ArgumentException("A curve needs at least one key.", nameof(keys));
        Smooth = smooth;
        _slopes = smooth ? Slopes(_keys) : [];
    }

    public IReadOnlyList<CurveKey> Keys => _keys;
    public bool Smooth { get; }

    /// <summary>From <paramref name="start"/> at 0 to <paramref name="end"/> at 1.</summary>
    public static Curve Line(float start, float end, bool smooth = false) => new([new(0, start), new(1, end)], smooth);

    /// <summary>The value at <paramref name="t"/>; flat before the first key and after the last.</summary>
    public float Evaluate(float t)
    {
        if (!(t > _keys[0].Time)) return _keys[0].Value;
        for (int i = 1; i < _keys.Length; i++)
        {
            if (t > _keys[i].Time) continue;
            var (a, b) = (_keys[i - 1], _keys[i]);
            float width = b.Time - a.Time;
            if (width <= 0) return b.Value;
            float u = (t - a.Time) / width;
            if (!Smooth) return a.Value + (b.Value - a.Value) * u;
            float u2 = u * u, u3 = u2 * u; // cubic Hermite
            return (2 * u3 - 3 * u2 + 1) * a.Value + (u3 - 2 * u2 + u) * width * _slopes[i - 1]
                 + (3 * u2 - 2 * u3) * b.Value + (u3 - u2) * width * _slopes[i];
        }
        return _keys[^1].Value;
    }

    /// <summary>Slopes at the keys that keep the curve monotone between them (Fritsch–Butland).</summary>
    static float[] Slopes(CurveKey[] k)
    {
        var slopes = new float[k.Length];
        float Secant(int i) => k[i + 1].Time > k[i].Time ? (k[i + 1].Value - k[i].Value) / (k[i + 1].Time - k[i].Time) : 0f;
        for (int i = 1; i < k.Length - 1; i++)
        {
            float a = Secant(i - 1), b = Secant(i);
            slopes[i] = a * b <= 0 ? 0 : 2 * a * b / (a + b);
        }
        return slopes; // flat at both ends: an ease in and out
    }

    public bool Equals(Curve? other) => other is not null && Smooth == other.Smooth && _keys.AsSpan().SequenceEqual(other._keys);
    public override bool Equals(object? obj) => Equals(obj as Curve);
    public override int GetHashCode() => _keys.Aggregate(Smooth ? 1 : 0, HashCode.Combine);

    internal JsonNode ToJson() => new JsonObject
    {
        ["smooth"] = Smooth,
        ["keys"] = new JsonArray([.. _keys.Select(k => (JsonNode)new JsonArray(k.Time, k.Value))]),
    };
}

/// <summary>A color of a <see cref="Gradient"/>.</summary>
public readonly record struct GradientStop(float Time, Color Color);

/// <summary>
/// Colors (with opacity) blended over 0..1, edited in the inspector. Like <see cref="Curve"/>, any component can have
/// one as a field, and it never changes once made.
/// </summary>
public sealed class Gradient : IEquatable<Gradient>
{
    readonly GradientStop[] _stops;

    public Gradient(IEnumerable<GradientStop> stops)
    {
        _stops = [.. stops.Select(s => s with { Time = Math.Clamp(s.Time, 0f, 1f) }).OrderBy(s => s.Time)];
        if (_stops.Length == 0) throw new ArgumentException("A gradient needs at least one color.", nameof(stops));
    }

    public Gradient(Color start, Color end) : this([new(0, start), new(1, end)]) { }

    public IReadOnlyList<GradientStop> Stops => _stops;

    public Color Evaluate(float t)
    {
        if (!(t > _stops[0].Time)) return _stops[0].Color;
        for (int i = 1; i < _stops.Length; i++)
        {
            if (t > _stops[i].Time) continue;
            var (a, b) = (_stops[i - 1], _stops[i]);
            float width = b.Time - a.Time;
            return width <= 0 ? b.Color : Lerp(a.Color, b.Color, (t - a.Time) / width);
        }
        return _stops[^1].Color;
    }

    internal static Color Lerp(Color a, Color b, float t) =>
        new(a.R + (b.R - a.R) * t, a.G + (b.G - a.G) * t, a.B + (b.B - a.B) * t, a.A + (b.A - a.A) * t);

    public bool Equals(Gradient? other) => other is not null && _stops.AsSpan().SequenceEqual(other._stops);
    public override bool Equals(object? obj) => Equals(obj as Gradient);
    public override int GetHashCode() => _stops.Aggregate(0, HashCode.Combine);

    /// <summary>One [time, r, g, b, a] per color.</summary>
    internal JsonNode ToJson() =>
        new JsonArray([.. _stops.Select(s => (JsonNode)new JsonArray(s.Time, s.Color.R, s.Color.G, s.Color.B, s.Color.A))]);
}
