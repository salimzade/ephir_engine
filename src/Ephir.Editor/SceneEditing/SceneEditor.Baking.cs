using System.Diagnostics;
using Ephir.Editor.Ui;
using Ephir.Scenes;
using Ephir.Scenes.Baking;
using Ephir.Scenes.Components;
using ImGuiNET;

namespace Ephir.Editor.SceneEditing;

// Baking light for a BakedLight, in the background: the editor stays usable.
sealed partial class SceneEditor
{
    sealed record LightBake(Task<byte[]> Task, CancellationTokenSource Cancel, string Path, string ScenePath, Guid Entity, Stopwatch Watch)
    {
        public volatile float Progress;
    }

    LightBake? _bake;

    void DrawBake(BakedLight baked, float width)
    {
        if (_bake is { } running)
        {
            W.Text($"Baking… {running.Progress * 100:0} %", Theme.TextSecondary, Theme.Small);
            if (W.OutlineButton("##cancelbake", Icon.Stop, "Cancel", width)) running.Cancel.Cancel();
            return;
        }
        ImGui.BeginDisabled(IsPlaying);
        if (W.OutlineButton("##markstill", Icon.Cube, "Mark what stands still", width)) MarkStill();
        if (ImGui.IsItemHovered()) W.Tooltip("Turns on Static on every mesh that nothing could move: no script, rigidbody or animator on it or above it.");
        if (W.OutlineButton("##bake", Icon.Build, "Bake light", width)) StartBake(baked);
        ImGui.EndDisabled();
    }

    void MarkStill()
    {
        var found = Scene.All().Select(e => e.GetComponent<MeshRenderer>()).OfType<MeshRenderer>().Where(r => !r.Static && LightBaker.StandsStill(r)).ToList();
        if (found.Count > 0) RecordChange();
        foreach (var r in found) r.Static = true;
        _toasts.Push(found.Count > 0 ? $"{found.Count} meshes are static now" : "Nothing new to mark", "Bake the light to see them in it.", ToastKind.Info, 5);
    }

    void StartBake(BakedLight baked)
    {
        if (string.IsNullOrEmpty(Scene.Path))
        {
            _toasts.Push("Save the scene first", "The baked light is kept in a file next to it.", ToastKind.Info, 5);
            return;
        }
        LightBaker baker;
        try { baker = LightBaker.Prepare(Scene, baked); }
        catch (InvalidOperationException e)
        {
            _toasts.Push("Nothing to bake", e.Message, ToastKind.Info, 8);
            return;
        }
        var path = baked.Data.Length > 0 ? baked.Data : Path.ChangeExtension(Scene.Path, BakedLightData.Extension).Replace('\\', '/');
        var cancel = new CancellationTokenSource();
        LightBake? bake = null;
        var start = new TaskCompletionSource();
        var task = Task.Run(async () =>
        {
            await start.Task;
            return baker.Bake(p => bake!.Progress = p, cancel.Token);
        });
        _bake = bake = new LightBake(task, cancel, path, Scene.Path, baked.Entity.Id, Stopwatch.StartNew());
        start.SetResult();
    }

    /// <summary>Takes in light that is ready. Runs every frame, also when the inspector shows something else.</summary>
    void FinishBake()
    {
        if (_bake is not { Task.IsCompleted: true } bake || IsPlaying) return;
        _bake = null;
        bake.Cancel.Dispose();
        if (bake.Task.IsCanceled || bake.Task.Exception?.GetBaseException() is OperationCanceledException)
        {
            _toasts.Push("Baking cancelled", "The light is as it was.", ToastKind.Info, 4);
            return;
        }
        try
        {
            var bytes = bake.Task.GetAwaiter().GetResult();
            SafeFile.WriteAllBytes(Assets.Path(bake.Path), bytes);
            // Another scene may be open by now: it finds the file when it names it already.
            if (Scene.Path == bake.ScenePath && Scene.FindById(bake.Entity)?.GetComponent<BakedLight>() is { } baked && baked.Data != bake.Path)
            {
                RecordChange();
                baked.Data = bake.Path;
            }
            Log.Info($"Baked light into {bake.Path} in {bake.Watch.Elapsed.TotalSeconds:0} s ({bytes.Length / 1e6:0.0} MB)");
            _toasts.Push("The light is baked", $"{bake.Path}, {bake.Watch.Elapsed.TotalSeconds:0} s", ToastKind.Success, 5);
        }
        catch (Exception e)
        {
            Log.Error($"Baking light failed: {e.Message}");
            _toasts.Push("Baking failed", e.Message, ToastKind.Error, 8);
        }
    }

    /// <summary>Ends a bake that is still running, when the editor closes.</summary>
    void StopBake()
    {
        if (_bake is not { } bake) return;
        bake.Cancel.Cancel();
        try { bake.Task.Wait(TimeSpan.FromSeconds(5)); }
        catch (AggregateException) { }
    }
}
