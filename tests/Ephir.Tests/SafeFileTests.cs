namespace Ephir.Tests;

public sealed class SafeFileTests : IDisposable
{
    readonly string _dir = Directory.CreateTempSubdirectory("ephir-files-").FullName;

    public void Dispose() => Directory.Delete(_dir, recursive: true);

    [Fact]
    public void Writes_new_files_and_replaces_old_ones_without_leftovers()
    {
        var file = Path.Combine(_dir, "a.json");
        SafeFile.WriteAllText(file, "one");
        SafeFile.WriteAllText(file, "two");
        Assert.Equal("two\n", File.ReadAllText(file));
        Assert.Single(Directory.GetFileSystemEntries(_dir));
    }

    [Fact]
    public void Text_ends_with_one_line_break()
    {
        var file = Path.Combine(_dir, "a.json");
        SafeFile.WriteAllText(file, "{}\n");
        Assert.Equal("{}\n", File.ReadAllText(file));
        SafeFile.WriteAllText(file, "{}");
        Assert.Equal("{}\n", File.ReadAllText(file));
        SafeFile.WriteAllText(file, "");
        Assert.Equal("", File.ReadAllText(file));
    }

    [Fact]
    public void A_link_keeps_pointing_at_its_file()
    {
        string file = Path.Combine(_dir, "real.json"), link = Path.Combine(_dir, "link.json");
        File.WriteAllText(file, "one");
        try { File.CreateSymbolicLink(link, file); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; } // Windows without developer mode
        SafeFile.WriteAllText(link, "two");
        Assert.Equal("two\n", File.ReadAllText(file));
        Assert.NotNull(new FileInfo(link).LinkTarget);
    }

    [Fact]
    public void A_screenshot_that_cannot_be_written_does_not_throw()
    {
        var blocked = Path.Combine(_dir, "file");
        File.WriteAllText(blocked, "");
        Assert.False(EphirGame.SaveScreenshot(Path.Combine(blocked, "shot.png"), 1, 1, new byte[4]));
        Assert.True(EphirGame.SaveScreenshot(Path.Combine(_dir, "new", "shot.png"), 1, 1, new byte[4]));
    }
}
