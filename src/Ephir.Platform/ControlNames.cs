using System.Text.RegularExpressions;

namespace Ephir.Platform;

/// <summary>What controls are called for the player: "Key/Space" is Space, "Gamepad/A" is A on Xbox and Cross on PlayStation.</summary>
public static partial class ControlNames
{
    [GeneratedRegex("(?<=[a-z])(?=[A-Z0-9])")]
    private static partial Regex WordBreaks();

    /// <summary>The name of a binding path. Sets of controls are joined with "/": "W/S/A/D".</summary>
    public static string Of(string binding, GamepadStyle style = GamepadStyle.Xbox)
    {
        if (binding.Contains(','))
            return string.Join("/", binding.Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries).Select(b => Of(b, style)));
        int slash = binding.IndexOf('/');
        if (slash < 0) return binding;
        var (device, control) = (binding[..slash].Trim().ToLowerInvariant(), binding[(slash + 1)..].Trim());
        return device switch
        {
            "gamepad" => Button(control, style),
            "mouse" => control.ToLowerInvariant() is "wheel" or "wheelup" or "wheeldown" or "delta"
                ? "Mouse " + WordBreaks().Replace(control, " ").Replace("Delta", "Move")
                : "Mouse " + WordBreaks().Replace(control, " "),
            _ => Key(control),
        };
    }

    static string Key(string key) => key.ToLowerInvariant() switch
    {
        "apostrophe" => "'",
        "comma" => ",",
        "minus" => "-",
        "period" => ".",
        "slash" => "/",
        "semicolon" => ";",
        "equal" => "=",
        "leftbracket" => "[",
        "rightbracket" => "]",
        "backslash" => "\\",
        "graveaccent" => "`",
        var k when k.StartsWith("number") && k.Length == 7 => k[6..],
        _ => WordBreaks().Replace(key, " "),
    };

    static string Button(string control, GamepadStyle style)
    {
        // Xbox, PlayStation, Nintendo. Buttons are positions, so A is the bottom one everywhere.
        string[]? names = control.ToLowerInvariant() switch
        {
            "a" => ["A", "Cross", "B"],
            "b" => ["B", "Circle", "A"],
            "x" => ["X", "Square", "Y"],
            "y" => ["Y", "Triangle", "X"],
            "leftbumper" => ["LB", "L1", "L"],
            "rightbumper" => ["RB", "R1", "R"],
            "lefttrigger" => ["LT", "L2", "ZL"],
            "righttrigger" => ["RT", "R2", "ZR"],
            "back" => ["View", "Create", "-"],
            "start" => ["Menu", "Options", "+"],
            "leftstickpress" => ["LS", "L3", "LS"],
            "rightstickpress" => ["RS", "R3", "RS"],
            _ => null,
        };
        return names?[(int)style] ?? WordBreaks().Replace(control.Replace("DPad", "D-pad "), " ").Replace("  ", " ").Trim();
    }
}
