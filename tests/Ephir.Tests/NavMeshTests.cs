using System.Diagnostics;
using System.Numerics;
using Ephir;
using Ephir.Physics;
using Ephir.Scenes;
using Ephir.Scenes.Navigation;
using Xunit;
using Xunit.Abstractions;

namespace Ephir.Tests;

[Collection("ComponentTypes")] // changes Assets.Root
public class NavMeshTests(ITestOutputHelper output)
{
    /// <summary>A floor with its top at y = 0 and a nav mesh box over it.</summary>
    static (Scene Scene, NavMesh Mesh) Floor(float size = 10, bool playing = true)
    {
        var scene = new Scene("NavMesh") { IsPlaying = playing };
        Box(scene, new Vector3(0, -1, 0), new Vector3(size, 0, size), "Floor");
        var mesh = scene.CreateEntity("Nav Mesh").AddComponent<NavMesh>();
        mesh.Transform.Position = new Vector3(0, -0.5f, 0);
        mesh.Size = new Vector3(size, 8, size);
        mesh.CellSize = 0.25f;
        mesh.TileSize = 16;
        mesh.AgentRadius = 0.25f;
        mesh.AgentHeight = 1.6f;
        mesh.RebuildInterval = 0;
        mesh.BuildInBackground = false;
        return (scene, mesh);
    }

    static Entity Box(Scene scene, Vector3 min, Vector3 max, string name = "Wall")
    {
        var e = scene.CreateEntity(name);
        e.Transform.Position = (min + max) * 0.5f;
        e.AddComponent<BoxCollider>().Size = max - min;
        return e;
    }

    static float Length(List<Vector3> path)
    {
        float d = 0;
        for (int i = 1; i < path.Count; i++) d += Vector3.Distance(path[i - 1], path[i]);
        return d;
    }

    static void Tick(Scene scene, float seconds, float dt = 1 / 60f)
    {
        for (float t = 0; t < seconds; t += dt) scene.Update(new GameTime(dt, 0, 0, 60));
    }

    [Fact]
    public void Open_floor_is_a_few_rectangles_and_a_straight_path_has_no_corners()
    {
        var (_, mesh) = Floor();
        mesh.Build();
        // 40 × 40 cells in 3 × 3 tiles: a rectangle or so per tile, not 1600 cells.
        Assert.InRange(mesh.PolygonCount, 1, 30);
        Assert.True(mesh.IsWalkable(new Vector3(3, 0, 3)));
        Assert.False(mesh.IsWalkable(new Vector3(12, 0, 3)));
        Assert.Equal(0f, mesh.HeightAt(new Vector3(3, 0, 3)), 3);

        var path = new List<Vector3>();
        Assert.True(mesh.FindPath(new Vector3(1, 0, 1), new Vector3(8.1f, 0, 7.3f), path));
        Assert.Equal(2, path.Count);
        Assert.Equal(8.1f, path[^1].X, 3);
        Assert.Equal(7.3f, path[^1].Z, 3);
    }

    [Fact]
    public void Paths_go_through_the_gap_in_a_wall_and_are_pulled_tight()
    {
        var (scene, mesh) = Floor();
        Box(scene, new Vector3(4.8f, 0, 0), new Vector3(5.2f, 2, 8));
        Box(scene, new Vector3(4.8f, 0, 9), new Vector3(5.2f, 2, 10));
        var path = new List<Vector3>();
        Assert.True(mesh.FindPath(new Vector3(2, 0, 2), new Vector3(8, 0, 2), path));
        Assert.Contains(path, p => p.Z > 7.9f && p.Z < 9.1f && MathF.Abs(p.X - 5) < 0.8f);
        // Tight: about the two straight legs through the gap, not a staircase of cells.
        float best = Vector2.Distance(new(2, 2), new(5, 8.25f)) + Vector2.Distance(new(5, 8.25f), new(8, 2));
        Assert.InRange(Length(path), best - 0.5f, best + 1f);
        Assert.InRange(path.Count, 3, 5);
        for (int i = 1; i < path.Count; i++) Assert.True(mesh.Raycast(path[i - 1], path[i]), $"leg {i}: {string.Join(" ", path)}");
        Assert.False(mesh.Raycast(new Vector3(2, 0, 2), new Vector3(8, 0, 2)));
        Assert.False(mesh.IsWalkable(new Vector3(5, 0, 3)));
    }

    [Fact]
    public void An_unreachable_goal_leads_as_close_as_possible()
    {
        var (scene, mesh) = Floor();
        Box(scene, new Vector3(4.8f, 0, 0), new Vector3(5.2f, 2, 10));
        var path = new List<Vector3>();
        Assert.False(mesh.FindPath(new Vector3(2, 0, 5), new Vector3(8, 0, 5), path));
        Assert.NotEmpty(path);
        Assert.InRange(path[^1].X, 4f, 4.6f);
        Assert.False(mesh.IsReachable(new Vector3(2, 0, 5), new Vector3(8, 0, 5)));
    }

    /// <summary>A second storey (top at y = 3) over x 0..10, z 6..10, with stairs up along +Z at x 8..10.</summary>
    static void Storey(Scene scene)
    {
        Box(scene, new Vector3(0, 2.8f, 6), new Vector3(10, 3, 10), "Upper floor");
        // Stairs from z = 0.5 to z = 6: 10 steps of 0.3.
        for (int i = 0; i < 10; i++)
        {
            float top = 0.3f * (i + 1);
            float z = 0.5f + i * 0.55f;
            Box(scene, new Vector3(8, 0, z), new Vector3(10, top, z + 0.55f), $"Step {i}");
        }
    }

    [Fact]
    public void Floors_above_one_another_are_both_walkable_and_stairs_join_them()
    {
        var (scene, mesh) = Floor();
        Storey(scene);
        mesh.Build();
        // Under the upper floor there's still the ground, with headroom.
        Assert.Equal(0f, mesh.HeightAt(new Vector3(3, 0, 8)), 2);
        Assert.Equal(3f, mesh.HeightAt(new Vector3(3, 3, 8)), 2);
        Assert.True(mesh.IsWalkable(new Vector3(3, 0, 8)));
        Assert.True(mesh.IsWalkable(new Vector3(3, 3, 8)));

        // Ground to ground under the floor: stays low.
        var path = new List<Vector3>();
        Assert.True(mesh.FindPath(new Vector3(1, 0, 1), new Vector3(3, 0, 8), path));
        Assert.All(path, p => Assert.True(p.Y < 0.5f));

        // Ground to the upper floor: up the stairs.
        Assert.True(mesh.FindPath(new Vector3(1, 0, 1), new Vector3(3, 3, 8), path));
        Assert.Equal(3f, path[^1].Y, 2);
        Assert.Contains(path, p => p.X > 7.9f && p.Z < 6 && p.Y > 0.2f && p.Y < 2.9f);
        Assert.True(mesh.IsReachable(new Vector3(1, 0, 1), new Vector3(3, 3, 8)));
    }

    [Fact]
    public void An_agent_climbs_the_stairs_to_the_upper_floor()
    {
        var (scene, mesh) = Floor();
        Storey(scene);
        var agent = scene.CreateEntity("Agent").AddComponent<NavAgent>();
        agent.Transform.Position = new Vector3(1, 0, 1);
        agent.Speed = 4;
        bool arrived = false;
        agent.Arrived += () => arrived = true;
        Assert.True(agent.SetDestination(new Vector3(2, 3, 8)));
        Tick(scene, 12);
        Assert.True(arrived);
        Assert.Equal(3f, agent.Transform.Position.Y, 1);
    }

    [Fact]
    public void A_standing_obstacle_cuts_the_mesh_without_rescanning()
    {
        var (scene, mesh) = Floor();
        Box(scene, new Vector3(4.8f, 0, 0), new Vector3(5.2f, 2, 8));
        Box(scene, new Vector3(4.8f, 0, 9), new Vector3(5.2f, 2, 10));
        mesh.Build();
        int scanned = mesh.TilesScanned, builds = mesh.BuildCount;

        var crate = scene.CreateEntity("Crate");
        crate.Transform.Position = new Vector3(5, 0, 8.5f);
        var obstacle = crate.AddComponent<NavObstacle>();
        obstacle.Size = new Vector3(1.2f, 1, 1.2f);
        crate.AddComponent<BoxCollider>().Size = new Vector3(1.2f, 1, 1.2f); // its collider is left to the obstacle
        Tick(scene, 0.2f); // still moving as far as it knows: not cut yet
        Assert.False(obstacle.IsCarving);
        Tick(scene, 0.5f);
        Assert.True(obstacle.IsCarving);

        var path = new List<Vector3>();
        Assert.False(mesh.FindPath(new Vector3(2, 0, 2), new Vector3(8, 0, 2), path));
        Assert.Equal(scanned, mesh.TilesScanned);
        Assert.True(mesh.BuildCount > builds);
        Assert.Equal(1, mesh.CarveCount);

        // Moved out of the way: the hole closes again (as soon as it moves), still without scanning.
        crate.Transform.Position = new Vector3(2, 0, 9.3f);
        Tick(scene, 0.05f);
        Assert.True(mesh.FindPath(new Vector3(2, 0, 2), new Vector3(8, 0, 2), path));
        Assert.Equal(scanned, mesh.TilesScanned);
    }

    [Fact]
    public void An_obstacle_only_cuts_the_floor_it_stands_on()
    {
        var (scene, mesh) = Floor();
        Storey(scene);
        var crate = scene.CreateEntity("Crate");
        crate.Transform.Position = new Vector3(3, 3, 8);
        crate.AddComponent<NavObstacle>().Size = new Vector3(2, 1, 2);
        Tick(scene, 0.6f);
        Assert.False(mesh.IsWalkable(new Vector3(3, 3, 8)));
        Assert.True(mesh.IsWalkable(new Vector3(3, 0, 8)));
    }

    [Fact]
    public void Agents_walk_around_a_carved_obstacle()
    {
        var (scene, mesh) = Floor();
        var crate = scene.CreateEntity("Crate");
        crate.Transform.Position = new Vector3(5, 0, 5);
        crate.AddComponent<NavObstacle>().Size = new Vector3(2, 1, 6);
        Tick(scene, 0.6f);
        var agent = scene.CreateEntity("Agent").AddComponent<NavAgent>();
        agent.Transform.Position = new Vector3(2, 0, 5);
        agent.Speed = 4;
        agent.SetDestination(new Vector3(8, 0, 5));
        Assert.True(agent.Path.Count >= 3); // around, not through
        float closest = float.MaxValue;
        for (int i = 0; i < 300 && agent.HasPath; i++)
        {
            Tick(scene, 1 / 60f);
            var p = agent.Transform.Position;
            if (MathF.Abs(p.Z - 5) < 3) closest = MathF.Min(closest, MathF.Abs(p.X - 5));
        }
        Assert.False(agent.HasPath);
        Assert.True(closest > 1f, $"went {closest} from the middle of the crate");
    }

    /// <summary>Two platforms (tops at y = 0 and y = 2) with a gap between them that can't be walked.</summary>
    static (Scene Scene, NavMesh Mesh) Platforms()
    {
        var scene = new Scene("Links") { IsPlaying = true };
        Box(scene, new Vector3(0, -1, 0), new Vector3(4, 0, 6), "Low");
        Box(scene, new Vector3(6, -1, 0), new Vector3(10, 2, 6), "High");
        var mesh = scene.CreateEntity("Nav Mesh").AddComponent<NavMesh>();
        mesh.Transform.Position = new Vector3(0, -0.5f, 0);
        mesh.Size = new Vector3(10, 6, 6);
        mesh.CellSize = 0.25f;
        mesh.AgentRadius = 0.25f;
        mesh.RebuildInterval = 0;
        mesh.BuildInBackground = false;
        return (scene, mesh);
    }

    static NavLink Link(Scene scene, Vector3 from, Vector3 to, NavLinkKind kind, bool bothWays = true)
    {
        var link = scene.CreateEntity("Link").AddComponent<NavLink>();
        link.Transform.Position = from;
        link.To = to - from;
        link.Kind = kind;
        link.Bidirectional = bothWays;
        return link;
    }

    [Fact]
    public void Off_mesh_links_join_places_walking_cannot()
    {
        var (scene, mesh) = Platforms();
        var points = new List<NavPathPoint>();
        Assert.False(mesh.FindPath(new Vector3(1, 0, 3), new Vector3(9, 2, 3), points));

        var link = Link(scene, new Vector3(3.6f, 0, 3), new Vector3(6.4f, 2, 3), NavLinkKind.Jump, bothWays: false);
        Tick(scene, 1 / 60f); // the nav mesh notices the new link
        Assert.True(link.IsConnected);
        Assert.True(mesh.FindPath(new Vector3(1, 0, 1), new Vector3(9, 2, 5), points));
        int at = points.FindIndex(p => p.Link == link);
        Assert.True(at >= 0 && at < points.Count - 1);
        Assert.Equal(3.6f, points[at].Position.X, 2);
        Assert.Equal(6.4f, points[at + 1].Position.X, 2);
        Assert.Equal(2f, points[at + 1].Position.Y, 2);
        Assert.Equal(9f, points[^1].Position.X, 2);

        // One way only: no way back.
        Assert.False(mesh.FindPath(new Vector3(9, 2, 3), new Vector3(1, 0, 3), points));
        link.Bidirectional = true;
        Tick(scene, 1 / 60f);
        Assert.True(mesh.FindPath(new Vector3(9, 2, 3), new Vector3(1, 0, 3), points));
    }

    [Fact]
    public void Agents_jump_and_climb_across_links()
    {
        foreach (var kind in new[] { NavLinkKind.Jump, NavLinkKind.Climb, NavLinkKind.Teleport })
        {
            var (scene, _) = Platforms();
            var link = Link(scene, new Vector3(3.6f, 0, 3), new Vector3(6.4f, 2, 3), kind);
            var agent = scene.CreateEntity("Agent").AddComponent<NavAgent>();
            agent.Transform.Position = new Vector3(1, 0, 3);
            agent.Speed = 4;
            int started = 0, finished = 0;
            float highest = 0;
            bool arrived = false;
            agent.LinkStarted += l => started += l == link ? 1 : 0;
            agent.LinkFinished += _ => finished++;
            agent.Arrived += () => arrived = true;
            Assert.True(agent.SetDestination(new Vector3(9, 2, 3)));
            for (int i = 0; i < 600 && !arrived; i++)
            {
                Tick(scene, 1 / 60f);
                highest = MathF.Max(highest, agent.Transform.Position.Y);
            }
            Assert.True(arrived, kind.ToString());
            Assert.Equal(1, started);
            Assert.Equal(1, finished);
            Assert.Equal(2f, agent.Transform.Position.Y, 1);
            Assert.InRange(agent.Transform.Position.X, 8.7f, 9.3f);
            if (kind == NavLinkKind.Jump) Assert.True(highest > 2.5f, $"arc peaked at {highest}");
        }
    }

    [Fact]
    public void Custom_links_wait_for_the_game()
    {
        var (scene, _) = Platforms();
        Link(scene, new Vector3(3.6f, 0, 3), new Vector3(6.4f, 2, 3), NavLinkKind.Custom);
        var agent = scene.CreateEntity("Agent").AddComponent<NavAgent>();
        agent.Transform.Position = new Vector3(1, 0, 3);
        agent.Speed = 4;
        agent.SetDestination(new Vector3(9, 2, 3));
        Tick(scene, 3);
        Assert.True(agent.IsOnLink);
        agent.Transform.Position = agent.CurrentLinkEnds.To; // e.g. after a lift animation
        agent.CompleteLink();
        Tick(scene, 3);
        Assert.False(agent.HasPath);
        Assert.InRange(agent.Transform.Position.X, 8.7f, 9.3f);
    }

    [Fact]
    public void A_moved_wall_rescans_only_its_tiles_and_matches_a_full_build()
    {
        var (scene, mesh) = Floor(size: 20);
        mesh.RebuildInterval = 0.1f;
        var wall = Box(scene, new Vector3(2, 0, 2), new Vector3(3, 2, 3));
        mesh.Build();
        int tiles = mesh.Tiles.X * mesh.Tiles.Z, scanned = mesh.TilesScanned;
        wall.Transform.Position = new Vector3(15.5f, 1, 15.5f);
        Tick(scene, 0.2f);
        int rescanned = mesh.TilesScanned - scanned;
        Assert.InRange(rescanned, 1, tiles / 2);
        Assert.False(mesh.IsWalkable(new Vector3(15.5f, 0, 15.5f)));
        Assert.True(mesh.IsWalkable(new Vector3(2.5f, 0, 2.5f)));
        int incremental = mesh.PolygonCount;
        mesh.Build();
        Assert.Equal(mesh.PolygonCount, incremental);
    }

    [Fact]
    public void A_big_open_map_needs_few_polygons()
    {
        var (scene, mesh) = Floor(size: 200);
        mesh.CellSize = 0.5f;
        mesh.TileSize = 64;
        var random = new Random(3);
        for (int i = 0; i < 120; i++)
        {
            var c = new Vector3(random.NextSingle() * 190 + 5, 0, random.NextSingle() * 190 + 5);
            Box(scene, c - new Vector3(1.5f, 0, 0.5f), c + new Vector3(1.5f, 2, 0.5f), $"Rock {i}");
        }
        var watch = Stopwatch.StartNew();
        mesh.Build();
        var build = watch.Elapsed;
        var path = new List<Vector3>();
        watch.Restart();
        for (int i = 0; i < 100; i++) mesh.FindPath(new Vector3(1, 0, 1), new Vector3(198, 0, 197), path);
        var search = watch.Elapsed / 100;
        output.WriteLine($"160000 cells → {mesh.PolygonCount} polygons in {build.TotalMilliseconds:F0} ms; a path across in {search.TotalMilliseconds:F2} ms, {path.Count} points");
        Assert.True(mesh.PolygonCount < 4000);
        Assert.Equal(198f, path[^1].X, 2);
        Assert.InRange(Length(path), 279, 300);
    }

    [Fact]
    public void Edit_mode_builds_without_playing()
    {
        var (_, mesh) = Floor(playing: false);
        Assert.True(mesh.IsWalkable(new Vector3(5, 0, 5)));
        Assert.True(mesh.PolygonCount > 0);
    }

    static void TickUntil(Scene scene, Func<bool> done, float seconds = 20)
    {
        var watch = Stopwatch.StartNew();
        while (!done() && watch.Elapsed.TotalSeconds < seconds)
        {
            scene.Update(new GameTime(1 / 60f, 0, 0, 60));
            Thread.Sleep(1);
        }
    }

    [Fact]
    public void Building_in_the_background_leaves_the_game_running_and_agents_wait_for_it()
    {
        var (scene, mesh) = Floor(size: 120);
        mesh.CellSize = 0.2f;
        mesh.BuildInBackground = true;
        Box(scene, new Vector3(59, 0, 0), new Vector3(61, 2, 100));
        var agent = scene.CreateEntity("Agent").AddComponent<NavAgent>();
        agent.Transform.Position = new Vector3(50, 0, 50);
        agent.Speed = 20;
        agent.RepathInterval = 0.1f;

        var watch = Stopwatch.StartNew();
        Assert.False(agent.SetDestination(new Vector3(70, 0, 50))); // nothing to walk on yet
        Assert.True(watch.ElapsedMilliseconds < 200, $"the first query waited {watch.ElapsedMilliseconds} ms");
        Assert.True(mesh.IsBuilding);
        Assert.False(mesh.IsBuilt);

        int frames = 0;
        TickUntil(scene, () => { frames++; return mesh.IsBuilt; });
        output.WriteLine($"built in the background over {frames} frames, {watch.ElapsedMilliseconds} ms");
        Assert.True(mesh.IsBuilt);
        Assert.True(frames > 1);
        Assert.Equal(1f, mesh.BuildProgress);

        bool arrived = false;
        agent.Arrived += () => arrived = true;
        TickUntil(scene, () => arrived);
        Assert.True(arrived); // it found its way around the wall once the mesh was there
    }

    [Fact]
    public void A_background_rescan_keeps_the_old_mesh_until_the_new_tiles_are_ready()
    {
        var (scene, mesh) = Floor(size: 20);
        mesh.Build();
        mesh.BuildInBackground = true;
        mesh.RebuildInterval = 0.05f;
        Box(scene, new Vector3(9, 0, 9), new Vector3(11, 2, 11));
        Assert.True(mesh.IsWalkable(new Vector3(10, 0, 10))); // not seen yet
        TickUntil(scene, () => !mesh.IsWalkable(new Vector3(10, 0, 10)), 5);
        Assert.False(mesh.IsWalkable(new Vector3(10, 0, 10)));
        Assert.False(mesh.IsBuilding);
    }

    [Fact]
    public async Task A_baked_nav_mesh_loads_without_scanning_and_rescans_only_what_changed_since()
    {
        var dir = Directory.CreateTempSubdirectory("ephir-navmesh");
        try
        {
            using var root = Assets.UseRoot(dir.FullName);
            var (scene, mesh) = Floor(size: 20);
            Storey(scene);
            var wall = Box(scene, new Vector3(2, 0, 2), new Vector3(3, 2, 3));
            var bytes = await mesh.BakeAsync();
            File.WriteAllBytes(Path.Combine(dir.FullName, "Level.navmesh"), bytes);
            output.WriteLine($"baked: {bytes.Length / 1024.0:0.0} KB");

            mesh.Build();
            int polygons = mesh.PolygonCount;
            var path = new List<Vector3>();
            mesh.FindPath(new Vector3(1, 0, 1), new Vector3(3, 3, 8), path);

            // A fresh copy of the level that names the file: nothing is scanned.
            mesh.Data = "Level.navmesh";
            int scanned = mesh.TilesScanned;
            mesh.Build();
            Assert.True(mesh.LoadedFromBake);
            Assert.Equal(scanned, mesh.TilesScanned);
            Assert.Equal(polygons, mesh.PolygonCount);
            var again = new List<Vector3>();
            Assert.True(mesh.FindPath(new Vector3(1, 0, 1), new Vector3(3, 3, 8), again));
            Assert.Equal(path, again);

            // The wall moved after baking: only the tiles around its old and new place are scanned on loading.
            wall.Transform.Position = new Vector3(17.5f, 1, 17.5f);
            scanned = mesh.TilesScanned;
            mesh.Build();
            Assert.True(mesh.LoadedFromBake);
            int tiles = mesh.Tiles.X * mesh.Tiles.Z;
            Assert.InRange(mesh.TilesScanned - scanned, 1, tiles - 1);
            Assert.False(mesh.IsWalkable(new Vector3(17.5f, 0, 17.5f)));
            Assert.True(mesh.IsWalkable(new Vector3(2.5f, 0, 2.5f)));

            // Other settings than it was baked with: it is built as if there were no file.
            mesh.CellSize = 0.3f;
            mesh.Build();
            Assert.False(mesh.LoadedFromBake);
            Assert.True(mesh.IsWalkable(new Vector3(5, 0, 5)));
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task A_baked_nav_mesh_loads_in_the_background_too()
    {
        var dir = Directory.CreateTempSubdirectory("ephir-navmesh");
        try
        {
            using var root = Assets.UseRoot(dir.FullName);
            var (scene, mesh) = Floor();
            File.WriteAllBytes(Path.Combine(dir.FullName, "L.navmesh"), await mesh.BakeAsync());
            mesh.Data = "L.navmesh";
            mesh.BuildInBackground = true;
            scene.Update(new GameTime(1 / 60f, 0, 0, 60));
            Assert.True(mesh.IsBuilt); // ready in the first frame: nothing to scan
            Assert.False(mesh.IsBuilding);
            Assert.True(mesh.LoadedFromBake);
        }
        finally
        {
            dir.Delete(recursive: true);
        }
    }
}
