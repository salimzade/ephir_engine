using System.Numerics;
using Ephir.Editor.Ui;
using ImGuiNET;

namespace Ephir.Editor.Panels;

/// <summary>The engine log: level filter, search, clear, auto-scroll.</summary>
sealed class ConsolePanel : IDisposable
{
    readonly record struct Entry(LogLevel Level, string Text, DateTime Time);

    const int MaxEntries = 3000;
    static readonly string[] Filters = ["All", "Info", "Warnings", "Errors"];
    readonly List<Entry> _entries = [];
    readonly Lock _sync = new();
    int _filter;
    string _search = "";
    bool _autoScroll = true;

    public ConsolePanel() => Log.Logged += OnLogged;

    void OnLogged(LogLevel level, string message, DateTime time)
    {
        lock (_sync)
        {
            _entries.Add(new Entry(level, message, time));
            if (_entries.Count > MaxEntries) _entries.RemoveRange(0, MaxEntries / 4);
        }
    }

    public (int Warnings, int Errors) Counts()
    {
        lock (_sync)
            return (_entries.Count(e => e.Level == LogLevel.Warn), _entries.Count(e => e.Level == LogLevel.Error));
    }

    /// <summary>The last message, for the status bar.</summary>
    public (LogLevel Level, string Text)? Latest
    {
        get { lock (_sync) return _entries.Count == 0 ? null : (_entries[^1].Level, _entries[^1].Text); }
    }

    bool Passes(Entry e) => _filter switch
    {
        1 => e.Level is LogLevel.Info or LogLevel.Trace,
        2 => e.Level == LogLevel.Warn,
        3 => e.Level == LogLevel.Error,
        _ => true,
    } && (_search.Length == 0 || e.Text.Contains(_search, StringComparison.OrdinalIgnoreCase));

    public void DrawPanel()
    {
        Entry[] snapshot;
        lock (_sync) snapshot = [.. _entries];

        // One row: search, level filter, clear, auto-scroll. A narrow panel puts the filter on its own row.
        float width = ImGui.GetContentRegionAvail().X, filters = W.SegmentedWidth(Filters), buttons = Theme.S(28) * 2 + Theme.S(12);
        bool narrow = width < filters + buttons + Theme.S(160);
        W.SearchField("##consolesearch", "Filter messages…", ref _search, width - buttons - (narrow ? 0 : filters + Theme.S(8)));
        if (!narrow)
        {
            ImGui.SameLine(0, Theme.S(8));
            W.Segmented("##level", Filters, ref _filter);
        }
        ImGui.SameLine(0, Theme.S(8));
        if (W.IconButton("##clear", Icon.Trash, "Clear")) lock (_sync) _entries.Clear();
        ImGui.SameLine(0, Theme.S(4));
        if (W.IconButton("##autoscroll", Icon.ChevronDown, _autoScroll ? "Auto-scroll is on" : "Auto-scroll is off", active: _autoScroll))
            _autoScroll = !_autoScroll;
        if (narrow) W.Segmented("##level", Filters, ref _filter);

        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.Surface);
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.S(4), Theme.S(4)));
        ImGui.BeginChild("##log", Vector2.Zero, ImGuiChildFlags.AlwaysUseWindowPadding, ImGuiWindowFlags.HorizontalScrollbar);
        ImGui.PushFont(Theme.Small);
        var dl = ImGui.GetWindowDrawList();
        foreach (var e in snapshot)
        {
            if (!Passes(e)) continue;
            var (color, label) = e.Level switch
            {
                LogLevel.Error => (Theme.Danger, "ERROR"),
                LogLevel.Warn => (Theme.Warning, "WARN"),
                LogLevel.Trace => (Theme.TextMuted, "TRACE"),
                _ => (Theme.Accent, "INFO"),
            };
            W.Text(e.Time.ToString("HH:mm:ss"), Theme.TextMuted);
            ImGui.SameLine(0, Theme.S(12));

            // Level badge.
            ImGui.PushFont(Theme.Small);
            var ts = ImGui.CalcTextSize(label);
            var pos = ImGui.GetCursorScreenPos() + new Vector2(0, Theme.S(1));
            var size = new Vector2(Theme.S(52), ts.Y + Theme.S(4));
            dl.AddRectFilled(pos, pos + size, Theme.U32(color with { W = 0.16f }), Theme.S(5));
            dl.AddText(pos + (size - ts) / 2, Theme.U32(color), label);
            ImGui.Dummy(size);
            ImGui.PopFont();
            ImGui.SameLine(0, Theme.S(12));

            W.Text(e.Text, e.Level is LogLevel.Error or LogLevel.Warn ? color : Theme.Text);
        }
        if (_autoScroll && ImGui.GetScrollY() >= ImGui.GetScrollMaxY() - 4) ImGui.SetScrollHereY(1f);
        ImGui.PopFont();
        ImGui.EndChild();
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
    }

    public void Dispose() => Log.Logged -= OnLogged;
}
