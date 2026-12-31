namespace Ephir;

/// <summary>Writes files so that a crash or a full disk leaves the old version intact instead of half of the new one.</summary>
public static class SafeFile
{
    /// <summary>Writes <paramref name="text"/> to a temporary file next to <paramref name="path"/>, then puts it in its place.</summary>
    public static void WriteAllText(string path, string text)
    {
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
}
