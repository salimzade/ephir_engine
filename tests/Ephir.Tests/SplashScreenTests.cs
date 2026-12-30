using System.Numerics;
using Ephir.Editor;

namespace Ephir.Tests;

public sealed class SplashScreenTests
{
    [Theory]
    [InlineData(600, 400)]
    [InlineData(1200, 300)]
    [InlineData(200, 900)]
    public void The_logo_keeps_its_proportions_and_stays_inside(float width, float height)
    {
        var picture = new Vector2(803, 600);
        var (min, max) = SplashScreen.Fit(picture, Vector2.Zero, new Vector2(width, height));
        var size = max - min;
        Assert.Equal(picture.X / picture.Y, size.X / size.Y, 3);
        Assert.True(min.X >= -0.01f && min.Y >= -0.01f && max.X <= width + 0.01f && max.Y <= height + 0.01f);
    }

    [Fact]
    public void The_logo_is_in_the_assembly()
    {
        using var stream = typeof(SplashScreen).Assembly.GetManifestResourceStream("images/splash.png");
        Assert.NotNull(stream);
    }
}
