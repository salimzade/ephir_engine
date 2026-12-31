using System.Numerics;
using Ephir.Physics;
using Ephir.Scenes;
using Ephir.Scenes.Navigation;
using Xunit;

namespace Ephir.Tests;

public class NavigationTests
{
    /// <summary>A 10 × 10 floor with its top at y = 0 and a nav grid of 0.5 cells over it.</summary>
    static (Scene Scene, NavGrid Grid) Floor(bool playing = true)
    {
        var scene = new Scene("Nav") { IsPlaying = playing };
        var floor = scene.CreateEntity("Floor").AddComponent<BoxCollider>();
        floor.Size = new Vector3(10, 1, 10);
        floor.Center = new Vector3(5, -0.5f, 5);
        var grid = scene.CreateEntity("Grid").AddComponent<NavGrid>();
        grid.Size = new Vector2(10, 10);
        grid.CellSize = 0.5f;
        grid.RebuildInterval = 0;
        return (scene, grid);
    }

    static Entity Box(Scene scene, Vector3 min, Vector3 max, string name = "Wall")
    {
        var e = scene.CreateEntity(name);
        e.Transform.Position = (min + max) * 0.5f;
        e.AddComponent<BoxCollider>().Size = max - min;
        return e;
    }

    /// <summary>A wall across x = 5 from z = 0 to 10, with an optional gap.</summary>
    static void WallWithGap(Scene scene, float gapFrom = 8, float gapTo = 9)
    {
        Box(scene, new Vector3(4.8f, 0, 0), new Vector3(5.2f, 2, gapFrom));
        if (gapTo < 10) Box(scene, new Vector3(4.8f, 0, gapTo), new Vector3(5.2f, 2, 10));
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
    public void Open_floor_is_walkable_and_a_straight_path_needs_no_corners()
    {
        var (_, grid) = Floor();
        grid.Build();
        Assert.Equal(20, grid.Width);
        Assert.True(grid.IsWalkable(new Vector3(3, 0, 3)));
        Assert.False(grid.IsWalkable(new Vector3(12, 0, 3))); // off the grid
        Assert.Equal(0f, grid.HeightAt(new Vector3(3, 0, 3)), 3);

        var path = new List<Vector3>();
        Assert.True(grid.FindPath(new Vector3(1, 0, 1), new Vector3(8.1f, 0, 7.3f), path));
        Assert.Equal(2, path.Count);
        Assert.Equal(new Vector3(8.1f, 0, 7.3f), path[^1]); // ends on the exact goal
    }

    [Fact]
    public void Paths_go_through_the_gap_in_a_wall()
    {
        var (scene, grid) = Floor();
        WallWithGap(scene);
        var path = new List<Vector3>();
        Assert.True(grid.FindPath(new Vector3(2, 0, 2), new Vector3(8, 0, 2), path));
        Assert.Contains(path, p => p.Z > 7.9f && p.Z < 9.1f && MathF.Abs(p.X - 5) < 1.2f);
        Assert.True(Length(path) > 12);

        // Every leg of the smoothed path is a straight walk on open cells.
        for (int i = 1; i < path.Count; i++) Assert.True(grid.Raycast(path[i - 1], path[i]));
        Assert.False(grid.IsWalkable(new Vector3(5, 0, 3))); // in the wall (too thin to stand on)
    }

    [Fact]
    public void An_unreachable_goal_leads_as_close_as_possible()
    {
        var (scene, grid) = Floor();
        WallWithGap(scene, gapFrom: 10, gapTo: 10); // solid wall
        var path = new List<Vector3>();
        Assert.False(grid.FindPath(new Vector3(2, 0, 5), new Vector3(8, 0, 5), path));
        Assert.NotEmpty(path);
        Assert.True(path[^1].X < 5 && path[^1].X > 4, $"ends at {path[^1]}");
        Assert.False(grid.IsReachable(new Vector3(2, 0, 5), new Vector3(8, 0, 5)));
    }

    [Fact]
    public void Rigidbodies_and_triggers_do_not_block_the_grid()
    {
        var (scene, grid) = Floor();
        var crate = Box(scene, new Vector3(2, 0, 2), new Vector3(3, 1, 3), "Crate");
        crate.AddComponent<Rigidbody>();
        var zone = Box(scene, new Vector3(6, 0, 6), new Vector3(7, 1, 7), "Zone");
        zone.GetComponent<BoxCollider>()!.IsTrigger = true;
        Box(scene, new Vector3(6, 0, 2), new Vector3(7, 1, 3), "Pillar");
        grid.Build();
        Assert.True(grid.IsWalkable(new Vector3(2.5f, 0, 2.5f)));
        Assert.True(grid.IsWalkable(new Vector3(6.5f, 0, 6.5f)));
        Assert.Equal(1f, grid.HeightAt(new Vector3(6.5f, 0, 2.5f)), 3); // the pillar is solid: its top is the floor
        Assert.False(grid.IsReachable(new Vector3(1, 0, 1), new Vector3(6.5f, 1, 2.5f)));
    }

    [Fact]
    public void Low_steps_connect_but_tall_blocks_are_islands()
    {
        var (scene, grid) = Floor();
        Box(scene, new Vector3(2, 0, 2), new Vector3(4, 0.3f, 4), "Step");
        Box(scene, new Vector3(6, 0, 6), new Vector3(8, 1f, 8), "Block");
        grid.Build();
        Assert.Equal(0.3f, grid.HeightAt(new Vector3(3, 0, 3)), 3);
        Assert.True(grid.IsReachable(new Vector3(1, 0, 1), new Vector3(3, 0.3f, 3)));
        Assert.True(grid.IsWalkable(new Vector3(7, 1, 7)));
        Assert.False(grid.IsReachable(new Vector3(1, 0, 1), new Vector3(7, 1, 7)));
    }

    [Fact]
    public void Nav_areas_block_cells_and_cheap_roads_attract_paths()
    {
        var (scene, grid) = Floor();
        var fire = scene.CreateEntity("Fire");
        fire.Transform.Position = new Vector3(5, 0, 5);
        var blocked = fire.AddComponent<NavArea>();
        blocked.Blocked = true;
        blocked.Size = new Vector3(1, 1, 1);
        grid.Build();
        Assert.False(grid.IsWalkable(new Vector3(5, 0, 5)));
        Assert.Equal(1f, grid.CostAt(2, 2));

        // A road along z = 9: walking from (1, 1) to (9, 1) is cheaper by the road only if it's cheap enough.
        var road = scene.CreateEntity("Road");
        road.Transform.Position = new Vector3(5, 0.5f, 9);
        var area = road.AddComponent<NavArea>();
        area.Size = new Vector3(10, 1, 1);
        area.Cost = 0.1f;
        grid.MarkDirty();
        var path = new List<Vector3>();
        Assert.True(grid.FindPath(new Vector3(1, 0, 7.5f), new Vector3(9, 0, 7.5f), path));
        Assert.Contains(path, p => p.Z > 8.5f); // detours over the road
        area.Cost = 5f;
        grid.MarkDirty();
        grid.FindPath(new Vector3(1, 0, 7.5f), new Vector3(9, 0, 7.5f), path);
        Assert.DoesNotContain(path, p => p.Z > 8.5f);
    }

    [Fact]
    public void Marking_dirty_picks_up_new_walls()
    {
        var (scene, grid) = Floor();
        var path = new List<Vector3>();
        grid.FindPath(new Vector3(2, 0, 5), new Vector3(8, 0, 5), path);
        Assert.Equal(2, path.Count);
        int builds = grid.BuildCount;
        WallWithGap(scene, gapFrom: 9, gapTo: 10);
        grid.FindPath(new Vector3(2, 0, 5), new Vector3(8, 0, 5), path);
        Assert.Equal(builds, grid.BuildCount); // not rebuilt yet: the old grid
        grid.MarkDirty();
        grid.FindPath(new Vector3(2, 0, 5), new Vector3(8, 0, 5), path);
        Assert.True(path.Count > 2);
    }

    [Fact]
    public void The_grid_is_only_scanned_again_when_something_changed()
    {
        var (scene, grid) = Floor();
        grid.RebuildInterval = 0.1f;
        var mover = Box(scene, new Vector3(1, 0, 1), new Vector3(2, 1, 2), "Mover");
        mover.AddComponent<Rigidbody>().Type = RigidbodyType.Kinematic; // bodies don't block the grid
        int Builds()
        {
            Tick(scene, 0.3f);
            grid.IsWalkable(new Vector3(5, 0, 5));
            grid.IsReachable(new Vector3(5, 0, 5), new Vector3(6, 0, 6));
            return grid.BuildCount;
        }
        int before = Builds();
        mover.Transform.Position += new Vector3(1, 0, 0);
        Assert.Equal(before, Builds());
        var wall = Box(scene, new Vector3(4, 0, 4), new Vector3(6, 2, 6));
        Assert.Equal(before + 1, Builds());
        Assert.Equal(2f, grid.HeightAt(new Vector3(5, 0, 5)), 3); // on top of the wall
        wall.Active = false;
        Assert.Equal(before + 2, Builds());
        Assert.Equal(0f, grid.HeightAt(new Vector3(5, 0, 5)), 3);
        grid.AgentRadius = 0.4f;
        Assert.Equal(before + 3, Builds());
    }

    [Fact]
    public void Scanning_only_what_changed_gives_the_same_grid_as_a_full_build()
    {
        var (scene, grid) = Floor();
        grid.RebuildInterval = 0.01f;
        var fresh = scene.CreateEntity("Fresh").AddComponent<NavGrid>();
        (fresh.Size, fresh.CellSize, fresh.RebuildInterval) = (grid.Size, grid.CellSize, 0);
        var random = new Random(5);
        float R(float min, float max) => min + random.NextSingle() * (max - min);
        var things = new List<Entity>();
        grid.Build();
        for (int step = 0; step < 60; step++)
        {
            if (things.Count > 12 || (things.Count > 0 && random.Next(3) == 0))
            {
                var old = things[random.Next(things.Count)];
                if (random.Next(2) == 0)
                {
                    things.Remove(old);
                    scene.Destroy(old);
                }
                else old.Transform.Position += new Vector3(R(-2, 2), 0, R(-2, 2));
            }
            else
            {
                var e = scene.CreateEntity("Thing");
                e.Transform.Position = new Vector3(R(-1, 11), R(0, 1), R(-1, 11));
                e.Transform.LocalEulerAngles = new Vector3(R(-60, 60), R(0, 360), R(-60, 60));
                e.Transform.LocalScale = new Vector3(R(0.5f, 2));
                switch (random.Next(4))
                {
                    case 0: e.AddComponent<BoxCollider>().Size = new Vector3(R(0.1f, 3), R(0.1f, 2), R(0.1f, 3)); break;
                    case 1: e.AddComponent<SphereCollider>().Radius = R(0.1f, 1); break;
                    case 2: e.AddComponent<CapsuleCollider>().Height = R(1, 4); break;
                    default: e.AddComponent<NavArea>().Blocked = random.Next(2) == 0; break;
                }
                things.Add(e);
            }
            Tick(scene, 0.02f);
            fresh.Build();
            grid.IsReachable(default, default);
            for (int z = 0; z < grid.Depth; z++)
            for (int x = 0; x < grid.Width; x++)
                Assert.True(fresh.CostAt(x, z) == grid.CostAt(x, z) && fresh.CellCenter(x, z) == grid.CellCenter(x, z), $"step {step}, cell {x}, {z}");
        }
        Assert.True(grid.BuildCount > 30);
    }

    [Fact]
    public void Random_points_are_reachable_and_within_the_radius()
    {
        var (scene, grid) = Floor();
        WallWithGap(scene, gapFrom: 10, gapTo: 10);
        var random = new Random(3);
        for (int i = 0; i < 40; i++)
        {
            Assert.True(grid.RandomPoint(new Vector3(3, 0, 5), 4, random, out var p));
            Assert.True(p.X < 5, $"{p} is past the wall");
            Assert.True(Vector2.Distance(new Vector2(p.X, p.Z), new Vector2(3, 5)) < 4.5f);
        }
    }

    [Fact]
    public void Agent_walks_around_a_wall_and_arrives()
    {
        var (scene, _) = Floor();
        WallWithGap(scene);
        var walker = scene.CreateEntity("Walker");
        walker.Transform.Position = new Vector3(2, 0, 2);
        var agent = walker.AddComponent<NavAgent>();
        agent.Speed = 4;
        int arrived = 0;
        agent.Arrived += () => arrived++;
        Assert.True(agent.SetDestination(new Vector3(8, 0, 2)));
        Assert.True(agent.HasPath);
        Assert.True(agent.RemainingDistance > 12);

        float maxX = 0;
        for (int i = 0; i < 60 * 8 && arrived == 0; i++)
        {
            Tick(scene, 1 / 60f);
            var p = walker.Transform.Position;
            if (p.Z < 7.5f && p.X > 4.6f && p.X < 5.4f) Assert.Fail($"walked through the wall at {p}");
            maxX = MathF.Max(maxX, p.X);
        }
        Assert.Equal(1, arrived);
        Assert.False(agent.HasPath);
        Assert.True(Vector3.Distance(walker.Transform.Position, new Vector3(8, 0, 2)) < 0.3f);
        Tick(scene, 1f);
        Assert.False(agent.IsMoving);
    }

    [Fact]
    public void Following_keeps_a_distance_and_moves_again_when_the_target_does()
    {
        var (scene, _) = Floor();
        var target = scene.CreateEntity("Target");
        target.Transform.Position = new Vector3(8, 0, 8);
        var pet = scene.CreateEntity("Pet");
        pet.Transform.Position = new Vector3(1, 0, 1);
        var agent = pet.AddComponent<NavAgent>();
        agent.Speed = 5;
        agent.Follow(target, 1.5f);
        Tick(scene, 4);
        float d = Vector2.Distance(new Vector2(pet.Transform.Position.X, pet.Transform.Position.Z), new Vector2(8, 8));
        Assert.InRange(d, 1.2f, 1.8f);

        target.Transform.Position = new Vector3(2, 0, 8);
        Tick(scene, 4);
        d = Vector2.Distance(new Vector2(pet.Transform.Position.X, pet.Transform.Position.Z), new Vector2(2, 8));
        Assert.InRange(d, 1.2f, 1.8f);
        Assert.Same(target, agent.Target);

        scene.Destroy(target);
        Tick(scene, 0.1f);
        Assert.Null(agent.Target);
    }

    [Fact]
    public void Agents_keep_apart_when_sent_to_the_same_spot()
    {
        var (scene, _) = Floor();
        var agents = new List<NavAgent>();
        for (int i = 0; i < 2; i++)
        {
            var e = scene.CreateEntity($"A{i}");
            e.Transform.Position = new Vector3(2, 0, 3 + i * 4);
            var a = e.AddComponent<NavAgent>();
            a.Radius = 0.3f;
            a.SetDestination(new Vector3(7, 0, 5));
            agents.Add(a);
        }
        Tick(scene, 5);
        float d = Vector3.Distance(agents[0].Transform.Position, agents[1].Transform.Position);
        Assert.True(d > 0.55f, $"agents overlap: {d} at {agents[0].Transform.Position} {agents[1].Transform.Position} paths {agents[0].HasPath} {agents[1].HasPath}");
        Assert.True(d > 0.55f, $"agents overlap: {d}");
    }

    [Fact]
    public void Agent_with_a_dynamic_body_steers_its_velocity()
    {
        var (scene, _) = Floor();
        var e = scene.CreateEntity("Body");
        e.Transform.Position = new Vector3(2, 0.5f, 2);
        var body = e.AddComponent<Rigidbody>();
        body.FreezeRotation = true;
        e.AddComponent<SphereCollider>().Radius = 0.25f;
        var agent = e.AddComponent<NavAgent>();
        agent.Acceleration = 1000;
        agent.SetDestination(new Vector3(8, 0, 2));
        Tick(scene, 0.1f);
        Assert.True(body.Velocity.X > 1f, $"velocity {body.Velocity}");
    }

    [Fact]
    public void Edit_mode_builds_without_playing()
    {
        var (scene, grid) = Floor(playing: false);
        Box(scene, new Vector3(4, 0, 4), new Vector3(6, 2, 6));
        grid.Build();
        Assert.Equal(2f, grid.HeightAt(new Vector3(5, 0, 5)), 3); // the box's top is a floor of its own
        Assert.False(grid.IsReachable(new Vector3(1, 0, 1), new Vector3(5, 2, 5)));
        Assert.True(grid.NearestWalkable(new Vector3(-1, 0, 5.1f), out var near)); // off the grid: snaps onto it
        Assert.True(grid.IsWalkable(near));
        Assert.Equal(new Vector3(0.25f, 0, 5.25f), near);
    }
}
