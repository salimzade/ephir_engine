using System.Diagnostics;
using Ephir.Editor.Ui;
using Ephir.Scenes;
using Ephir.Scenes.Navigation;
using ImGuiNET;

namespace Ephir.Editor.SceneEditing;

// Baking a NavMesh into a .navmesh file, in the background: the editor stays usable.
sealed partial class SceneEditor
{
    sealed record NavBake(Task<byte[]> Task, CancellationTokenSource Cancel, string Path, string ScenePath, Guid Entity, Stopwatch Watch)
    {
        public volatile float Progress;
    }

    NavBake? _navBake;

    void DrawNavBake(NavMesh mesh, float width)
    {
        string state = mesh.IsBuilding ? $"Building… {mesh.BuildProgress * 100:0} %"
            : !mesh.IsBuilt ? "Not built yet (select it to see it)"
            : $"{mesh.PolygonCount} polygons, {mesh.Tiles.X * mesh.Tiles.Z} tiles" + (mesh.LoadedFromBake ? ", from the baked file" : "");
        W.Text(state, Theme.TextSecondary, Theme.Small);
        if (_navBake is { } running)
        {
            W.Text($"Baking… {running.Progress * 100:0} %", Theme.TextSecondary, Theme.Small);
            if (W.OutlineButton("##cancelnavbake", Icon.Stop, "Cancel", width)) running.Cancel.Cancel();
            return;
        }
        ImGui.BeginDisabled(IsPlaying);
        if (W.OutlineButton("##navbake", Icon.Build, "Bake nav mesh", width)) StartNavBake(mesh);
        if (ImGui.IsItemHovered()) W.Tooltip("Scans the whole box into a file next to the scene: the game loads it instead of scanning, and scans again only what changed since.");
        ImGui.EndDisabled();
    }

    void StartNavBake(NavMesh mesh)
    {
        if (string.IsNullOrEmpty(Scene.Path))
        {
            _toasts.Push("Save the scene first", "The baked nav mesh is kept in a file next to it.", ToastKind.Info, 5);
            return;
        }
        var path = mesh.Data.Length > 0 ? mesh.Data : BakePath(mesh);
        var cancel = new CancellationTokenSource();
        NavBake? bake = null;
        var task = mesh.BakeAsync(p => { if (bake is not null) bake.Progress = p; }, cancel.Token);
        _navBake = bake = new NavBake(task, cancel, path, Scene.Path, mesh.Entity.Id, Stopwatch.StartNew());
    }

    /// <summary>Next to the scene: Level.navmesh, or Level-Name.navmesh when the scene has more than one nav mesh.</summary>
    string BakePath(NavMesh mesh)
    {
        var path = Path.ChangeExtension(Scene.Path, null)!.Replace('\\', '/');
        if (Scene.ComponentsOf<NavMesh>().Count() > 1)
            path += "-" + string.Concat(mesh.Entity.Name.Select(ch => char.IsLetterOrDigit(ch) ? ch : '_'));
        return path + NavMesh.Extension;
    }

    /// <summary>Saves a nav mesh that is baked. Runs every frame, also when the inspector shows something else.</summary>
    void FinishNavBake()
    {
        if (_navBake is not { Task.IsCompleted: true } bake || IsPlaying) return;
        _navBake = null;
        bake.Cancel.Dispose();
        if (bake.Task.IsCanceled || bake.Task.Exception?.GetBaseException() is OperationCanceledException)
        {
            _toasts.Push("Baking cancelled", "The nav mesh is as it was.", ToastKind.Info, 4);
            return;
        }
        try
        {
            var bytes = bake.Task.GetAwaiter().GetResult();
            SafeFile.WriteAllBytes(Assets.Path(bake.Path), bytes);
            if (Scene.Path == bake.ScenePath && Scene.FindById(bake.Entity)?.GetComponent<NavMesh>() is { } mesh)
            {
                if (mesh.Data != bake.Path)
                {
                    RecordChange();
                    mesh.Data = bake.Path;
                }
                mesh.MarkDirty(); // load what was just written
            }
            Log.Info($"Baked nav mesh into {bake.Path} in {bake.Watch.Elapsed.TotalSeconds:0.0} s ({bytes.Length / 1024.0:0} KB)");
            _toasts.Push("The nav mesh is baked", $"{bake.Path}, {bake.Watch.Elapsed.TotalSeconds:0.0} s", ToastKind.Success, 5);
        }
        catch (Exception e)
        {
            Log.Error($"Baking the nav mesh failed: {e.Message}");
            _toasts.Push("Baking failed", e.Message, ToastKind.Error, 8);
        }
    }

    void StopNavBake()
    {
        if (_navBake is not { } bake) return;
        bake.Cancel.Cancel();
        try { bake.Task.Wait(TimeSpan.FromSeconds(5)); }
        catch (AggregateException) { }
    }
}
