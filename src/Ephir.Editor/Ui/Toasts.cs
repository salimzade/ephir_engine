using System.Collections.Concurrent;
using System.Diagnostics;
using System.Numerics;
using ImGuiNET;

namespace Ephir.Editor.Ui;

public enum ToastKind { Info, Success, Warning, Error }

/// <summary>Notification cards stacked in the bottom-right corner, each with a Dismiss button.</summary>
sealed class Toasts
{
    sealed class Toast
    {
        public int Id;
        public string Title = "", Body = "";
        public ToastKind Kind;
        public double Created, Lifetime;
        public float Height = 90;
    }

    readonly List<Toast> _active = [];
    readonly ConcurrentQueue<Toast> _incoming = new();
    readonly Stopwatch _clock = Stopwatch.StartNew();
    string _lastBody = "";
    double _lastTime;
    int _nextId;

    /// <summary>When true, new toasts are dropped (the "Off" notification setting).</summary>
    public bool Muted { get; set; }

    /// <summary>Thread-safe: may be called from any thread.</summary>
    public void Push(string title, string body, ToastKind kind = ToastKind.Info, double seconds = 6)
    {
        if (Muted) return;
        _incoming.Enqueue(new Toast { Title = title, Body = body, Kind = kind, Lifetime = seconds });
    }

    public void Draw(Vector2 bottomRight)
    {
        double now = _clock.Elapsed.TotalSeconds;
        while (_incoming.TryDequeue(out var t))
        {
            if (t.Body == _lastBody && now - _lastTime < 1.5) continue; // collapse bursts of the same message
            _lastBody = t.Body;
            _lastTime = now;
            t.Id = _nextId++;
            t.Created = now;
            _active.Add(t);
        }
        _active.RemoveAll(t => now - t.Created > t.Lifetime);
        while (_active.Count > 4) _active.RemoveAt(0);

        float width = Theme.S(380);
        float gap = Theme.S(10);
        float y = bottomRight.Y;
        for (int i = _active.Count - 1; i >= 0; i--)
        {
            var t = _active[i];
            float age = (float)(now - t.Created);
            float fade = Math.Clamp(MathF.Min(age / 0.18f, (float)(t.Lifetime - age) / 0.35f), 0f, 1f);

            ImGui.SetNextWindowPos(new Vector2(bottomRight.X, y), ImGuiCond.Always, new Vector2(1, 1));
            ImGui.SetNextWindowSizeConstraints(new Vector2(width, 0), new Vector2(width, 400));
            ImGui.SetNextWindowBgAlpha(fade);
            ImGui.PushStyleVar(ImGuiStyleVar.Alpha, fade);
            ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.S(16), Theme.S(14)));
            ImGui.PushStyleVar(ImGuiStyleVar.WindowRounding, Theme.S(12));
            ImGui.PushStyleColor(ImGuiCol.WindowBg, Theme.ToastBg);
            ImGui.PushStyleColor(ImGuiCol.Border, Theme.ToastBorder);
            const ImGuiWindowFlags flags = ImGuiWindowFlags.NoDecoration | ImGuiWindowFlags.NoMove | ImGuiWindowFlags.NoSavedSettings |
                                           ImGuiWindowFlags.NoFocusOnAppearing | ImGuiWindowFlags.NoNav | ImGuiWindowFlags.AlwaysAutoResize;
            if (ImGui.Begin($"##toast{t.Id}", flags))
            {
                var dl = ImGui.GetWindowDrawList();
                var dot = ImGui.GetCursorScreenPos() + new Vector2(Theme.S(4), Theme.S(10));
                var color = t.Kind switch
                {
                    ToastKind.Error => Theme.Danger,
                    ToastKind.Warning => Theme.Warning,
                    ToastKind.Success => Theme.Success,
                    _ => Theme.Accent,
                };
                dl.AddCircleFilled(dot, Theme.S(4), Theme.U32(color));
                ImGui.SetCursorPosX(ImGui.GetCursorPosX() + Theme.S(16));
                W.Text(t.Title, Theme.Text, Theme.Medium);
                W.Spacing(2);
                W.Wrapped(t.Body, Theme.TextSecondary, width - Theme.S(32), Theme.Regular);
                W.Spacing(6);
                if (W.Pill($"dismiss{t.Id}", "Dismiss", primary: false, height: Theme.S(28))) t.Lifetime = 0;
                t.Height = ImGui.GetWindowHeight();
            }
            ImGui.End();
            ImGui.PopStyleColor(2);
            ImGui.PopStyleVar(3);
            y -= t.Height + gap;
        }
    }
}
