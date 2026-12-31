using System.Numerics;
using Ephir.Editor.ImGuiBackend;
using Ephir.Editor.Ui;
using Ephir.Graphics;
using Ephir.Platform;
using ImGuiNET;

namespace Ephir.Editor;

/// <summary>
/// Tools in windows of their own. Each window has its own ImGui context (sharing the fonts) and its own surface on the
/// game's graphics device, so it works where the system places windows itself and doesn't tell where they are (Wayland),
/// which ImGui's multi-viewport mode needs. Dragging between windows isn't possible; menus and dialogs a panel opens
/// show in the window it's in.
/// </summary>
public sealed unsafe partial class EditorOverlay
{
    sealed class Detached(ToolWindow tool, SecondaryWindow window, WindowSurface surface, nint context, ImGuiInput input,
        ImGuiRenderer.Target target) : IDisposable
    {
        public readonly ToolWindow Tool = tool;
        public readonly SecondaryWindow Window = window;
        public readonly WindowSurface Surface = surface;
        public readonly nint Context = context;
        public readonly ImGuiInput Input = input;
        public readonly ImGuiRenderer.Target Target = target;

        /// <summary>When the window was last moved or resized (0: it wasn't), for saving that once it settles.</summary>
        public long ChangedAt;

        public void Dispose()
        {
            var current = ImGui.GetCurrentContext();
            Input.Dispose();
            ImGui.DestroyContext(Context);
            if (current != Context) ImGui.SetCurrentContext(current);
            Target.Dispose();
            Surface.Dispose();
            Window.Dispose();
        }
    }

    readonly Dictionary<string, Detached> _detached = [];

    /// <summary>Opens and closes windows so they match the layout, and remembers where they were moved. Once per frame.</summary>
    void SyncWindows()
    {
        foreach (var d in _detached.Values)
        {
            if (d.Input.ConsumeToggle()) _visible = !_visible;
            if (d.Window.IsClosing)
            {
                d.Window.CancelClose();
                Layout.Close(d.Tool.Id); // like Hide: the tool opens in its window again next time
                if (_focus == d.Tool.Id) _focus = null;
                _settings.Save();
            }
            else if (d.ChangedAt != 0 && Environment.TickCount64 - d.ChangedAt > 400) RememberWindow(d, save: true);
        }

        foreach (var tool in _tools)
        {
            bool want = _visible && Layout.Tools.TryGetValue(tool.Id, out var t) && t is { Floating: true, Open: true };
            bool has = _detached.TryGetValue(tool.Id, out var d);
            if (want && !has) OpenWindow(tool);
            else if (!want && has) CloseWindow(d!);
        }
    }

    void RememberWindow(Detached d, bool save)
    {
        d.ChangedAt = 0;
        if (!Layout.Tools.TryGetValue(d.Tool.Id, out var t) || !t.Floating) return;
        var (w, h) = d.Window.Size;
        if (w > 0 && h > 0) (t.WindowWidth, t.WindowHeight) = (w, h);
        if (d.Window.Position is { } p) (t.WindowX, t.WindowY) = (p.X, p.Y);
        if (save) _settings.Save();
    }

    void OpenWindow(ToolWindow tool)
    {
        var t = Layout.Tools[tool.Id];
        var main = ImGui.GetCurrentContext();
        SecondaryWindow? window = null;
        WindowSurface? surface = null;
        nint context = 0;
        try
        {
            int width = t.WindowWidth > 0 ? t.WindowWidth : (int)Theme.S(340), height = t.WindowHeight > 0 ? t.WindowHeight : (int)Theme.S(420);
            (int, int)? position = t.WindowX is { } x && t.WindowY is { } y ? (x, y) : null;
            window = new SecondaryWindow($"{tool.Name} — {_game.Window.Title}", width, height, position);
            window.Initialize();
            var (fw, fh) = window.FramebufferSize;
            surface = new WindowSurface(_game.Graphics, window.NativeSource, fw, fh);

            context = ImGui.CreateContext(ImGui.GetIO().Fonts);
            ImGui.SetCurrentContext(context);
            var io = ImGui.GetIO();
            io.BackendFlags |= ImGuiBackendFlags.RendererHasVtxOffset;
            io.NativePtr->IniFilename = null;
            var input = new ImGuiInput(window.Input);
            ImGui.SetCurrentContext(main);

            var d = new Detached(tool, window, surface, context, input, _renderer.CreateTarget());
            window.Changed += () => d.ChangedAt = Environment.TickCount64;
            _detached[tool.Id] = d;
        }
        catch (Exception e)
        {
            ImGui.SetCurrentContext(main);
            if (context != 0) ImGui.DestroyContext(context);
            ImGui.SetCurrentContext(main);
            surface?.Dispose();
            window?.Dispose();
            Log.Warn($"{tool.Name} can't open in a window of its own ({e.Message}); it stays in the editor.");
            Layout.Dock(tool.Id);
            _settings.Save();
        }
    }

    void CloseWindow(Detached d)
    {
        if (d.ChangedAt != 0) RememberWindow(d, save: true);
        _detached.Remove(d.Tool.Id);
        d.Dispose();
    }

    void CloseAllWindows()
    {
        foreach (var d in _detached.Values.ToArray())
        {
            if (d.ChangedAt != 0) RememberWindow(d, save: false);
            d.Dispose();
        }
        _detached.Clear();
    }

    /// <summary>Draws every tool window: a frame of its own each, after the game's window.</summary>
    void RenderWindows()
    {
        if (_detached.Count == 0) return;
        var main = ImGui.GetCurrentContext();
        var style = *ImGui.GetStyle().NativePtr;
        var font = ImGui.GetIO().NativePtr->FontDefault;
        float delta = ImGui.GetIO().DeltaTime;
        try
        {
            foreach (var d in _detached.Values)
            {
                if (d.Window.IsMinimized) continue;
                var (ww, wh) = d.Window.Size;
                var (fw, fh) = d.Window.FramebufferSize;
                if (ww <= 0 || wh <= 0 || fw <= 0 || fh <= 0) continue;
                d.Surface.Resize(fw, fh);

                ImGui.SetCurrentContext(d.Context);
                *ImGui.GetStyle().NativePtr = style; // the theme, as it is now
                var io = ImGui.GetIO();
                io.NativePtr->FontDefault = font;
                io.DisplaySize = new Vector2(ww, wh);
                io.DisplayFramebufferScale = new Vector2((float)fw / ww, (float)fh / wh);
                io.DeltaTime = delta;

                ImGui.NewFrame();
                DrawWindow(d.Tool, io.DisplaySize);
                d.Input.UpdateCursor(false);
                ImGui.Render();
                var data = ImGui.GetDrawData();
                d.Surface.Draw(Color.FromSrgb(0x07, 0x07, 0x08), pass => _renderer.Render(pass, data, fw, fh, d.Target));
            }
        }
        finally { ImGui.SetCurrentContext(main); }
    }

    void DrawWindow(ToolWindow tool, Vector2 display)
    {
        ImGui.SetNextWindowPos(Vector2.Zero);
        ImGui.SetNextWindowSize(display);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, Vector2.Zero);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, 0f);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowBorderSize, 0f);
        ImGui.PushStyleColor(ImGuiCol.WindowBg, Theme.Canvas);
        ImGui.Begin("##toolwindow", ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings |
                                    ImGuiWindowFlags.NoBringToFrontOnFocus | ImGuiWindowFlags.NoScrollWithMouse | ImGuiWindowFlags.NoNav);
        ImGui.PopStyleColor();
        ImGui.PopStyleVar(3);

        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left) || ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            _focus = tool.Id;
            _gameHasInput = false;
        }
        float margin = Theme.S(4);
        DrawTool(tool, new DockRect(new Vector2(margin), display - new Vector2(margin * 2)), floating: true);

        // What the panel asked for this frame opens here, next to it.
        _assets.DrawPopups();
        _scene?.DrawDialogs();
        if (_focus == tool.Id) HandleShortcuts();
        ImGui.End();
    }
}
