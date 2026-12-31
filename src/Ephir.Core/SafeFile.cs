namespace Ephir;

/// <summary>Writes files so that a crash or a full disk leaves the old version intact instead of half of the new one.</summary>
public static class SafeFile
{
    /// <summary>
    /// Writes <paramref name="text"/> to a temporary file next to <paramref name="path"/>, then puts it in its place.
    /// The file ends with a line break, as text files written by hand and by editors do: otherwise every save of a file
    /// that had one would show up in version control as a change.
    /// </summary>
    public static void WriteAllText(string path, string text)
    {
        if (text.Length > 0 && text[^1] != '\n') text += "\n";
        // Replacing a symbolic link would cut it off from its file: write to what it points at.
        var target = (File.Exists(path) ? File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName : null) ?? path;
        var temporary = target + ".tmp";
        try
        {
            File.WriteAllText(temporary, text);
            File.Move(temporary, target, overwrite: true);
        }
        catch
        {
            try { File.Delete(temporary); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } // the first problem is the one to report
            throw;
        }
    }

    /// <summary>Writes <paramref name="bytes"/> the same way: to a temporary file first, then into place.</summary>
    public static void WriteAllBytes(string path, byte[] bytes)
    {
        var temporary = path + ".tmp";
        try
        {
            File.WriteAllBytes(temporary, bytes);
            File.Move(temporary, path, overwrite: true);
        }
        catch
        {
            try { File.Delete(temporary); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }
}
