using Ephir.Editor.Ui;

namespace Ephir.Tests;

public class IconTests
{
    public static TheoryData<Icon> All => [.. Enum.GetValues<Icon>().Where(i => i != Icon.Logo)];

    [Theory]
    [MemberData(nameof(All))]
    public void EveryIconIsEmbeddedAndStaysInItsBox(Icon icon)
    {
        var shapes = Icons.ShapesOf(icon);
        Assert.NotEmpty(shapes);
        foreach (var p in shapes.SelectMany(s => s.Points))
            Assert.True(p.X is >= 0 and <= 24 && p.Y is >= 0 and <= 24, $"{icon}: {p}");
    }
}
