using System.Numerics;

namespace Ephir.Tests;

public class GizmoMathTests
{
    [Fact]
    public void Closest_point_on_an_axis_follows_the_mouse_ray()
    {
        // A ray coming straight down at x = 3 is closest to the X axis at 3.
        var ray = new Ray(new Vector3(3, 10, 0), -Vector3.UnitY);
        Assert.Equal(3f, ray.ClosestPointOnLine(Vector3.Zero, Vector3.UnitX)!.Value, 4);
        // Skewed ray: closest point is still where it passes over the axis.
        var skew = new Ray(new Vector3(-2, 5, 5), Vector3.Normalize(new Vector3(1, -1, -1)));
        Assert.Equal(3f, skew.ClosestPointOnLine(Vector3.Zero, Vector3.UnitX)!.Value, 3);
        // Parallel: undefined.
        Assert.Null(new Ray(new Vector3(0, 1, 0), Vector3.UnitX).ClosestPointOnLine(Vector3.Zero, Vector3.UnitX));
    }

    [Fact]
    public void Rays_hit_arbitrary_planes()
    {
        var ray = new Ray(new Vector3(0, 0, 10), -Vector3.UnitZ);
        Assert.Equal(new Vector3(0, 0, 2), ray.IntersectPlane(new Vector3(5, 5, 2), Vector3.UnitZ));
        Assert.Null(ray.IntersectPlane(new Vector3(0, 0, 20), Vector3.UnitZ)); // behind
        Assert.Null(ray.IntersectPlane(Vector3.Zero, Vector3.UnitX));          // parallel
    }

    [Fact]
    public void Signed_angles_are_right_handed()
    {
        Assert.Equal(MathF.PI / 2, MathUtil.SignedAngle(Vector3.UnitX, -Vector3.UnitZ, Vector3.UnitY), 4);
        Assert.Equal(-MathF.PI / 2, MathUtil.SignedAngle(Vector3.UnitX, Vector3.UnitZ, Vector3.UnitY), 4);
    }

    [Theory]
    [InlineData(0.74f, 0.5f, 0.5f)]
    [InlineData(0.76f, 0.5f, 1f)]
    [InlineData(22f, 15f, 15f)]
    [InlineData(23f, 15f, 30f)]
    [InlineData(1.234f, 0f, 1.234f)]
    public void Snapping_rounds_to_the_step(float value, float step, float expected) =>
        Assert.Equal(expected, MathUtil.Snap(value, step), 4);

    [Fact]
    public void Distance_to_segment_clamps_at_the_ends()
    {
        Assert.Equal(1f, MathUtil.DistanceToSegment(new Vector2(5, 1), Vector2.Zero, new Vector2(10, 0)), 4);
        Assert.Equal(5f, MathUtil.DistanceToSegment(new Vector2(-3, 4), Vector2.Zero, new Vector2(10, 0)), 4);
    }
}
