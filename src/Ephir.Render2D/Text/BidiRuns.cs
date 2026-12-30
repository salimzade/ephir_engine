using System.Globalization;

namespace Ephir.Render2D.Text;

/// <summary>A piece of a line with one direction and one script, in the order it's drawn from left to right.</summary>
internal readonly record struct TextRun(int Start, int Length, bool RightToLeft, bool IsTab);

/// <summary>
/// Splits a line into runs and puts them in visual order: the parts of the Unicode bidirectional algorithm that games
/// need. The line's direction comes from its first letter; numbers stay left-to-right inside Arabic and Hebrew; spaces and
/// punctuation follow their neighbors. Explicit embedding and isolate characters are ignored.
/// </summary>
internal static class BidiRuns
{
    enum Kind : byte { Left, Right, Number, Neutral, Tab }

    /// <summary>Whether a character belongs to a right-to-left script (Hebrew, Arabic, Syriac, N'Ko and others).</summary>
    public static bool IsRightToLeft(int c) =>
        c is (>= 0x590 and <= 0x8FF) or (>= 0xFB1D and <= 0xFDFF) or (>= 0xFE70 and <= 0xFEFE) or (>= 0x10800 and <= 0x10FFF)
            or (>= 0x1E800 and <= 0x1EFFF) or 0x200F;

    static bool IsDigit(int c) => c is (>= '0' and <= '9') or (>= 0x660 and <= 0x669) or (>= 0x6F0 and <= 0x6F9);

    static Kind KindOf(string s, int i, Kind previous)
    {
        int c = char.IsSurrogatePair(s, i) ? char.ConvertToUtf32(s, i) : s[i];
        if (c == '\t') return Kind.Tab;
        if (IsDigit(c)) return Kind.Number;
        var category = CharUnicodeInfo.GetUnicodeCategory(c);
        // Accents and vowel marks belong to the letter before them.
        if (category is UnicodeCategory.NonSpacingMark or UnicodeCategory.EnclosingMark)
            return previous == Kind.Tab ? Kind.Neutral : previous;
        if (c is 0x60C or 0x61B or 0x200C or 0x200D) return c is 0x200C or 0x200D ? previous : Kind.Neutral;
        if (IsRightToLeft(c)) return Kind.Right;
        return category is UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter
            or UnicodeCategory.ModifierLetter or UnicodeCategory.OtherLetter or UnicodeCategory.SpacingCombiningMark
            or UnicodeCategory.LetterNumber or UnicodeCategory.OtherNumber || c == 0x200E
            ? Kind.Left
            : Kind.Neutral;
    }

    /// <summary>
    /// The runs of <paramref name="line"/> from left to right, and whether the line as a whole reads right to left.
    /// <paramref name="scriptOf"/> names each character's script (0: shared by all scripts, such as spaces).
    /// </summary>
    public static (List<TextRun> Runs, bool RightToLeft) Split(string line, Func<int, uint> scriptOf)
    {
        int n = line.Length;
        var kinds = new Kind[n];
        var scripts = new uint[n];
        bool baseRight = false, anyRight = false, found = false;
        for (int i = 0; i < n; i++)
        {
            kinds[i] = KindOf(line, i, i > 0 ? kinds[i - 1] : Kind.Neutral);
            bool pair = char.IsSurrogatePair(line, i);
            scripts[i] = scriptOf(pair ? char.ConvertToUtf32(line, i) : line[i]);
            anyRight |= kinds[i] == Kind.Right;
            if (!found && kinds[i] is Kind.Left or Kind.Right) (found, baseRight) = (true, kinds[i] == Kind.Right);
            if (pair) { kinds[i + 1] = kinds[i]; scripts[i + 1] = scripts[i]; i++; }
        }

        var levels = new int[n];
        if (anyRight) ResolveLevels(line, kinds, levels, baseRight);

        // Characters without a script of their own join the text before them (or, at the start, after them).
        uint current = scripts.FirstOrDefault(s => s != 0);
        for (int i = 0; i < n; i++)
        {
            if (scripts[i] == 0) scripts[i] = current;
            else current = scripts[i];
        }

        var runs = new List<(TextRun Run, int Level)>();
        for (int start = 0; start < n;)
        {
            int end = start + 1;
            bool tab = kinds[start] == Kind.Tab;
            while (!tab && end < n && kinds[end] != Kind.Tab && levels[end] == levels[start] && scripts[end] == scripts[start]) end++;
            runs.Add((new TextRun(start, end - start, (levels[start] & 1) != 0, tab), levels[start]));
            start = end;
        }

        // Reverse every stretch of runs at each level, from the deepest down.
        for (int level = 2; level >= 1; level--)
            for (int i = 0; i < runs.Count; i++)
            {
                if (runs[i].Level < level) continue;
                int end = i;
                while (end < runs.Count && runs[end].Level >= level) end++;
                runs.Reverse(i, end - i);
                i = end;
            }
        return (runs.ConvertAll(r => r.Run), baseRight);
    }

    static void ResolveLevels(string line, Kind[] kinds, int[] levels, bool baseRight)
    {
        int n = kinds.Length;
        var side = baseRight ? Kind.Right : Kind.Left;

        // Separators inside a number ("3.14", "12:30") and signs next to one ("50%", "$5") are part of it.
        for (int i = 1; i + 1 < n; i++)
            if (line[i] is '.' or ',' or ':' or '/' or '+' or '-' && kinds[i - 1] == Kind.Number && kinds[i + 1] == Kind.Number)
                kinds[i] = Kind.Number;
        static bool IsSign(char c) => c is '%' or '$' or '#' or '€' or '£' or '°';
        for (int i = 1; i < n; i++) if (kinds[i] == Kind.Neutral && IsSign(line[i]) && kinds[i - 1] == Kind.Number) kinds[i] = Kind.Number;
        for (int i = n - 2; i >= 0; i--) if (kinds[i] == Kind.Neutral && IsSign(line[i]) && kinds[i + 1] == Kind.Number) kinds[i] = Kind.Number;

        // Numbers in left-to-right text are ordinary left-to-right text.
        var strong = side;
        for (int i = 0; i < n; i++)
        {
            if (kinds[i] is Kind.Left or Kind.Right) strong = kinds[i];
            else if (kinds[i] == Kind.Tab) strong = side;
            else if (kinds[i] == Kind.Number && strong == Kind.Left) kinds[i] = Kind.Left;
        }

        // Neutrals between two pieces of one direction take it; otherwise the line's. Numbers count as right-to-left here.
        for (int i = 0; i < n; i++)
        {
            if (kinds[i] != Kind.Neutral) continue;
            int end = i;
            while (end < n && kinds[end] == Kind.Neutral) end++;
            Kind Side(int k) => k < 0 || k >= n || kinds[k] == Kind.Tab ? side : kinds[k] == Kind.Left ? Kind.Left : Kind.Right;
            var before = Side(i - 1);
            // Spaces at the end of the line stay at the line's own end.
            var fill = before == Side(end) ? before : side;
            for (int k = i; k < end; k++) kinds[k] = fill;
            i = end - 1;
        }

        for (int i = 0; i < n; i++)
            levels[i] = kinds[i] switch
            {
                Kind.Right => 1,
                Kind.Number => 2,
                Kind.Left => baseRight ? 2 : 0,
                _ => baseRight ? 1 : 0,
            };
    }
}
