using System.Numerics;
using Ephir.Graphics;

namespace Ephir.Tests;

public class CameraTests
{
    const int W = 1280, H = 720;

    static void Near(float expected, float actual, float tol = 1e-3f) =>
        Assert.True(MathF.Abs(expected - actual) <= tol, $"expected {expected}, got {actual}");

    [Theory]
    [InlineData(IsometricStyle.TwoToOne, 2.0f)]
    [InlineData(IsometricStyle.True, 1.7320508f)]
    public void Isometric_ground_tile_has_expected_width_to_height_ratio(IsometricStyle style, float ratio)
    {
        var cam = Camera.Isometric(Vector3.Zero, 10f, style);
        // A 1x1 ground tile centered on the origin, seen from yaw 45°, is a diamond.
        var corners = new[] { new Vector3(-0.5f, 0, -0.5f), new Vector3(0.5f, 0, -0.5f), new Vector3(0.5f, 0, 0.5f), new Vector3(-0.5f, 0, 0.5f) }
            .Select(c => cam.WorldToScreen(c, W, H)).ToArray();
        float width = corners.Max(c => c.X) - corners.Min(c => c.X);
        float height = corners.Max(c => c.Y) - corners.Min(c => c.Y);
        Near(ratio, width / height);
    }

    [Theory]
    [InlineData(CameraProjection.Orthographic)]
    [InlineData(CameraProjection.Perspective)]
    public void Ray_through_screen_center_hits_the_target(CameraProjection projection)
    {
        var target = new Vector3(3, 0, 7);
        var cam = Camera.Perspective(target, 20f);
        cam.Projection = projection;
        var hit = cam.ScreenPointToRay(new Vector2(W / 2f, H / 2f), W, H).IntersectPlaneY(0);
        Assert.NotNull(hit);
        Near(target.X, hit.Value.X);
        Near(target.Z, hit.Value.Z);
    }

    [Fact]
    public void Picking_round_trips_through_WorldToScreen()
    {
        var cam = Camera.Isometric(new Vector3(10, 0, 10), 12f);
        var world = new Vector3(12.3f, 0, 8.6f);
        var screen = cam.WorldToScreen(world, W, H);
        var hit = cam.ScreenPointToRay(new Vector2(screen.X, screen.Y), W, H).IntersectPlaneY(0)!.Value;
        Near(world.X, hit.X);
        Near(world.Z, hit.Z);
    }

    [Fact]
    public void Screen_axes_point_right_and_up()
    {
        var cam = Camera.Isometric(Vector3.Zero, 10f);
        var center = cam.WorldToScreen(Vector3.Zero, W, H);
        var right = cam.WorldToScreen(cam.Right, W, H);
        var up = cam.WorldToScreen(Vector3.UnitY, W, H);
        Assert.True(right.X > center.X, "camera Right should move right on screen");
        Assert.True(up.Y < center.Y, "world up should move up on screen (smaller pixel Y)");
    }

    [Fact]
    public void Depth_is_in_zero_to_one_range_for_WebGPU()
    {
        var cam = Camera.Perspective(Vector3.Zero, 10f);
        var z = cam.WorldToScreen(Vector3.Zero, W, H).Z;
        Assert.InRange(z, 0f, 1f);
    }

    [Fact]
    public void Ray_box_intersection()
    {
        var ray = new Ray(new Vector3(0.5f, 5, 0.5f), -Vector3.UnitY);
        Near(3f, ray.IntersectBox(Vector3.Zero, new Vector3(1, 2, 1))!.Value);
        Assert.Null(new Ray(new Vector3(5, 5, 5), -Vector3.UnitY).IntersectBox(Vector3.Zero, Vector3.One));
    }
}
