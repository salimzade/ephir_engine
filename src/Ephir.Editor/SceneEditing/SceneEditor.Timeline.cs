using System.Numerics;
using Ephir.Editor.Ui;
using Ephir.Scenes;
using Ephir.Scenes.Animation;
using Ephir.Scenes.Components;
using ImGuiNET;

namespace Ephir.Editor.SceneEditing;

/// <summary>
/// The Timeline panel: keys for fields of the selected entity's <see cref="TimelinePlayer"/>. The scene itself never
/// holds the animated values: they are put in place to draw a frame or to handle the mouse in the viewport, and taken
/// back right after, so saving and undo only ever see the resting scene.
/// </summary>
sealed partial class SceneEditor
{
    const int EventsRow = -1, NoRow = -2;

    int _playerIndex; // of the entity's timeline players
    (Guid Entity, int Player) _timelineOwner;
    float _timelineTime;
    int _timelineDirection = 1;
    bool _timelineRuns, _timelinePreview = true;
    int _keyRow = NoRow, _key;
    (int Index, TimelineBinding Binding)[]? _bindings;
    Pose? _pose;

    /// <summary>The panel is on screen, so the scene view shows the playhead's moment.</summary>
    public bool TimelineOpen { get; set; }

    /// <summary>Raised when a timeline should be shown in its panel.</summary>
    public event Action? TimelineRequested;

    /// <summary>Raised with an asset path when a sprite animation should be shown in its panel.</summary>
    public event Action<string>? AnimationRequested;

    /// <summary>"Edit material" was pressed on a renderer (asset-relative path).</summary>
    public event Action<string>? MaterialRequested;

    /// <summary>The players of the selected entity or of the closest parent that has some.</summary>
    TimelinePlayer[] TimelinePlayers()
    {
        for (var e = Selected; e is not null; e = e.Parent)
            if (e.GetComponents<TimelinePlayer>().ToArray() is { Length: > 0 } players) return players;
        return [];
    }

    TimelinePlayer? CurrentPlayer()
    {
        var players = TimelinePlayers();
        if (players.Length == 0) return null;
        _playerIndex = Math.Clamp(_playerIndex, 0, players.Length - 1);
        var player = players[_playerIndex];
        if (_timelineOwner != (player.Entity.Id, _playerIndex))
        {
            _timelineOwner = (player.Entity.Id, _playerIndex);
            _timelineTime = 0;
            _timelineRuns = false;
            _keyRow = NoRow;
        }
        return player;
    }

    TimelinePlayer? PreviewedPlayer() =>
        TimelineOpen && _timelinePreview && !IsPlaying && CurrentPlayer() is { Timeline: not null } player ? player : null;

    (int Index, TimelineBinding Binding)[] Bindings(TimelinePlayer player) => _bindings ??=
        [.. player.Timeline!.Tracks.Select((t, i) => (i, TimelineBinding.Bind(player.Entity, t, out _)!)).Where(b => b.Item2 is not null)];

    void UpdateTimeline(float dt)
    {
        _bindings = null; // entities and components may have changed since the last frame
        if (!_timelineRuns) return;
        if (IsPlaying || !TimelineOpen || CurrentPlayer() is not { Timeline: { } timeline } player)
        {
            _timelineRuns = false;
            return;
        }
        _timelineTime += dt * player.Speed * _timelineDirection;
        if (_timelineTime >= 0 && _timelineTime <= timeline.Length) return;
        switch (player.Wrap)
        {
            case TimelineWrap.Loop:
                _timelineTime %= timeline.Length;
                break;
            case TimelineWrap.PingPong:
                _timelineDirection = _timelineTime > 0 ? -1 : 1;
                _timelineTime = Math.Clamp(_timelineTime, 0, timeline.Length);
                break;
            default:
                _timelineTime = timeline.Length;
                _timelineRuns = false;
                break;
        }
    }

    // ---------------------------------------------------------------- posing the scene

    /// <summary>Animated values in the scene until disposed. Fields that were changed meanwhile become keys.</summary>
    sealed class Pose : IDisposable
    {
        readonly SceneEditor _editor;
        readonly bool _capture;
        readonly (int Index, TimelineBinding Binding, object? Resting, object? Shown)[] _fields;

        public Pose(SceneEditor editor, (int Index, TimelineBinding Binding)[] bindings, float time, bool capture)
        {
            (_editor, _capture) = (editor, capture);
            _fields = [.. bindings.Select(b =>
            {
                var resting = b.Binding.Current;
                b.Binding.Current = b.Binding.Sample(time);
                return (b.Index, b.Binding, resting, b.Binding.Current);
            })];
        }

        void Rest()
        {
            foreach (var f in _fields)
                if (f.Binding.IsAlive) f.Binding.Current = f.Resting;
        }

        /// <summary>Runs <paramref name="action"/> with the scene as it is saved.</summary>
        public void Suspend(Action action)
        {
            var now = _fields.Select(f => f.Binding.Current).ToArray();
            Rest();
            action();
            for (int i = 0; i < now.Length; i++) _fields[i].Binding.Current = now[i];
        }

        public void Dispose()
        {
            _editor._pose = null;
            var edits = _capture
                ? _fields.Where(f => f.Binding.IsAlive && !Equals(f.Binding.Current, f.Shown)).Select(f => (f.Index, f.Binding.Current)).ToArray()
                : [];
            Rest();
            foreach (var (index, value) in edits) _editor.SetTimelineKey(index, value);
        }
    }

    /// <summary>Puts the playhead's moment into the scene for the length of a <c>using</c>. Null when there is nothing to show.</summary>
    public IDisposable? PoseTimeline(bool capture = false) =>
        _pose is null && PreviewedPlayer() is { } player ? _pose = new Pose(this, Bindings(player), _timelineTime, capture) : null;

    /// <summary>The track that drives a field right now, so the inspector shows and edits its keys.</summary>
    (int Index, TimelineBinding Binding)? TrackOf(Component c, ComponentMember m)
    {
        if (PreviewedPlayer() is not { } player) return null;
        foreach (var b in Bindings(player))
            if (b.Binding.Component == c && b.Binding.Member?.Name == m.Name) return b;
        return null;
    }

    // ---------------------------------------------------------------- editing

    void SetTimeline(TimelinePlayer player, Timeline? timeline)
    {
        RecordChange();
        player.Timeline = timeline;
        _bindings = null;
    }

    void SetTimelineKey(int track, object? value)
    {
        if (CurrentPlayer() is not { Timeline: { } timeline } player || track >= timeline.Tracks.Count) return;
        _timelineRuns = false;
        var changed = timeline.Tracks[track].SetKey(_timelineTime, value);
        SetTimeline(player, timeline.Replace(track, changed));
        SelectKeyAt(track, changed, _timelineTime);
    }

    void SelectKeyAt(int row, TimelineTrack track, float time)
    {
        _keyRow = row;
        _key = 0;
        for (int i = 1; i < track.Keys.Count; i++)
            if (MathF.Abs(track.Keys[i].Time - time) < MathF.Abs(track.Keys[_key].Time - time)) _key = i;
    }

    /// <summary>Starts a track for a field with its present value at the playhead.</summary>
    void AddTrack(TimelinePlayer player, Entity entity, Component? component, string member, object? value)
    {
        var timeline = player.Timeline ?? new Timeline(1f);
        var track = new TimelineTrack(Timeline.PathOf(player.Entity, entity), component?.GetType().FullName ?? TimelineTrack.EntityItself, member,
            [TimelineKey.Of(_timelineTime, value, Ease.InOutSine)]);
        int at = timeline.Tracks.ToList().FindIndex(t => t.SameField(track));
        if (at < 0)
        {
            SetTimeline(player, timeline.With(tracks: timeline.Tracks.Append(track)));
            at = timeline.Tracks.Count;
        }
        _keyRow = at;
        _key = 0;
    }

    public void DeleteTimelineKey()
    {
        if (IsPlaying || CurrentPlayer() is not { Timeline: { } timeline } player) return;
        if (_keyRow == EventsRow && _key < timeline.Events.Count)
            SetTimeline(player, timeline.With(events: timeline.Events.Where((_, i) => i != _key)));
        else if (_keyRow >= 0 && _keyRow < timeline.Tracks.Count)
        {
            var track = timeline.Tracks[_keyRow];
            SetTimeline(player, track.Keys.Count == 1
                ? timeline.With(tracks: timeline.Tracks.Where((_, i) => i != _keyRow))
                : timeline.Replace(_keyRow, track.With(track.Keys.Where((_, i) => i != _key))));
        }
        _keyRow = NoRow;
    }

    /// <summary>Renames or moves entities with <paramref name="action"/> and lets timelines that point at them follow.</summary>
    void KeepTimelineTargets(Action action)
    {
        var targets = Scene.FindComponents<TimelinePlayer>().Where(p => p.Timeline is not null)
            .Select(p => (Player: p, Entities: p.Timeline!.Tracks.Select(t => Timeline.Find(p.Entity, t.Entity)).ToArray())).ToArray();
        action();
        foreach (var (player, entities) in targets)
        {
            var tracks = player.Timeline!.Tracks.Select((t, i) =>
                entities[i] is { } e && e.IsSelfOrDescendantOf(player.Entity) ? t.At(Timeline.PathOf(player.Entity, e)) : t).ToArray();
            var followed = player.Timeline.With(tracks: tracks);
            if (!followed.Equals(player.Timeline)) player.Timeline = followed;
        }
    }

    // ---------------------------------------------------------------- the panel

    public void DrawTimeline()
    {
        if (Selected is not { } selected)
        {
            W.Text("Nothing selected", Theme.Text, Theme.Medium);
            W.Wrapped("Select an entity to animate its fields and its children's.", Theme.TextMuted, ImGui.GetContentRegionAvail().X);
            return;
        }
        var players = TimelinePlayers();
        if (CurrentPlayer() is not { } player)
        {
            W.Text("No timeline", Theme.Text, Theme.Medium);
            W.Wrapped($"A Timeline Player animates any fields of \"{selected.Name}\" and its children.", Theme.TextMuted, ImGui.GetContentRegionAvail().X);
            W.Spacing(6);
            ImGui.BeginDisabled(IsPlaying);
            if (W.OutlineButton("##addplayer", Icon.Plus, "Add Timeline Player", Theme.S(220)))
            {
                RecordChange();
                selected.AddComponent<TimelinePlayer>().Timeline = new Timeline(1f);
            }
            ImGui.EndDisabled();
            return;
        }
        var timeline = player.Timeline ?? new Timeline(1f);
        if (IsPlaying) _timelineTime = player.Time;
        else _timelineTime = Math.Clamp(_timelineTime, 0, timeline.Length);

        ImGui.PushFont(Theme.Regular);
        DrawTimelineToolbar(player, timeline, players);
        timeline = player.Timeline ?? timeline;

        float strip = Theme.S(34);
        var area = ImGui.GetContentRegionAvail();
        float names = Math.Clamp(area.X * 0.32f, Theme.S(120), Theme.S(240));
        var origin = ImGui.GetCursorScreenPos();
        float left = origin.X + names + Theme.S(10), right = origin.X + area.X - Theme.S(18);
        if (right - left > Theme.S(60))
        {
            DrawRuler(player, timeline, left, right);
            var rows = new Vector2(area.X, MathF.Max(Theme.S(30), area.Y - Theme.S(24) - strip));
            ImGui.PushStyleVar(ImGuiStyleVar.ItemSpacing, Vector2.Zero);
            ImGui.BeginChild("##rows", rows);
            DrawRows(player, timeline, names, left, right);
            ImGui.EndChild();
            ImGui.PopStyleVar();
            DrawKeyStrip(player);
        }
        ImGui.PopFont();
    }

    void DrawTimelineToolbar(TimelinePlayer player, Timeline timeline, TimelinePlayer[] players)
    {
        float gap = Theme.S(8);
        void Next()
        {
            ImGui.SameLine(0, gap);
        }
        bool runs = IsPlaying ? player.IsPlaying : _timelineRuns;
        if (W.IconButton("##run", runs ? Icon.Pause : Icon.Play, runs ? "Pause" : "Play", active: runs))
        {
            if (IsPlaying && runs) player.Pause();
            else if (IsPlaying) player.Play();
            else
            {
                _timelineRuns = !runs;
                _timelinePreview = true;
                if (_timelineTime >= timeline.Length) _timelineTime = 0;
                _timelineDirection = 1;
            }
        }
        Next();
        ImGui.SetNextItemWidth(Theme.S(74));
        float time = _timelineTime;
        if (ImGui.DragFloat("##time", ref time, 0.01f, 0, timeline.Length, "%.2f s", ImGuiSliderFlags.AlwaysClamp)) MovePlayhead(player, time);
        if (ImGui.IsItemHovered()) W.Tooltip("The playhead");
        Next();
        ImGui.BeginDisabled(IsPlaying);
        ImGui.SetNextItemWidth(Theme.S(104));
        float length = timeline.Length;
        if (ImGui.DragFloat("##length", ref length, 0.02f, Timeline.MinLength, 600, "Length %.2f s", ImGuiSliderFlags.AlwaysClamp))
            SetTimeline(player, timeline.With(length: length));
        Next();
        ImGui.SetNextItemWidth(Theme.S(110));
        if (EnumCombo("##wrap", player.Wrap, out var wrap))
        {
            RecordChange();
            player.Wrap = (TimelineWrap)wrap;
        }
        Next();
        if (W.Pill("##addtrack", "Field", Icon.Plus, primary: false, height: Theme.S(28))) ImGui.OpenPopup("##trackmenu");
        if (ImGui.IsItemHovered()) W.Tooltip("Animate a field of this entity or a child");
        DrawTrackMenu(player);
        ImGui.EndDisabled();
        if (players.Length > 1)
        {
            Next();
            ImGui.SetNextItemWidth(Theme.S(130));
            string Title(int i) => players[i].Name.Length > 0 ? players[i].Name : $"Timeline {i + 1}";
            if (W.BeginCombo("##player", Title(_playerIndex)))
            {
                for (int i = 0; i < players.Length; i++)
                    if (ImGui.Selectable($"{Title(i)}##{i}", i == _playerIndex)) _playerIndex = i;
                ImGui.EndCombo();
            }
        }
        if (IsPlaying) return;
        Next();
        ImGui.SetCursorPosY(ImGui.GetCursorPosY() + Theme.S(3));
        W.Switch("##preview", ref _timelinePreview);
        if (ImGui.IsItemHovered())
            W.Tooltip(_timelinePreview
                ? "The scene view shows the playhead's moment. Changing an animated field sets a key."
                : "The scene view shows the scene at rest.");
    }

    void MovePlayhead(TimelinePlayer player, float time)
    {
        _timelineRuns = false;
        _timelineTime = time;
        if (!IsPlaying) return;
        player.Pause();
        player.Time = time;
    }

    void DrawTrackMenu(TimelinePlayer player)
    {
        ImGui.PushStyleVar(ImGuiStyleVar.WindowPadding, new Vector2(Theme.S(10), Theme.S(8)));
        if (ImGui.BeginPopup("##trackmenu"))
        {
            foreach (var e in player.Entity.SelfAndDescendants())
            {
                ImGui.PushID(e.Id.ToString());
                int depth = Timeline.PathOf(player.Entity, e).Length == 0 ? 0 : 1;
                for (var p = e.Parent; p is not null && p != player.Entity && e != player.Entity; p = p.Parent) depth++;
                if (ImGui.BeginMenu(new string(' ', depth * 3) + e.Name))
                {
                    if (ImGui.MenuItem("Active")) AddTrack(player, e, null, TimelineTrack.ActiveMember, e.Active);
                    foreach (var c in e.Components)
                    {
                        if (c is MissingComponent) continue;
                        ImGui.PushID(c.GetHashCode());
                        if (ImGui.BeginMenu(ComponentTypes.DisplayName(c.GetType())))
                        {
                            foreach (var m in Members.Of(c.GetType()))
                            {
                                if (!TimelineBinding.CanAnimate(m) || m.Hidden && m.Name != nameof(Component.Enabled) || c is Transform && m.Hidden) continue;
                                if (ImGui.MenuItem(m.Label)) AddTrack(player, e, c, m.Name, m.GetValue(c));
                            }
                            ImGui.EndMenu();
                        }
                        ImGui.PopID();
                    }
                    ImGui.EndMenu();
                }
                ImGui.PopID();
            }
            ImGui.EndPopup();
        }
        ImGui.PopStyleVar();
    }

    /// <summary>Dragged times land on steps of 0.05 s; Ctrl frees them.</summary>
    static float SnapTime(float t) => ImGui.GetIO().KeyCtrl ? t : MathF.Round(t * 20) / 20;

    static float TimeAt(float x, float left, float right, float length) => Math.Clamp((x - left) / (right - left), 0, 1) * length;

    void DrawRuler(TimelinePlayer player, Timeline timeline, float left, float right)
    {
        float height = Theme.S(24), grab = Theme.S(8);
        var y = ImGui.GetCursorScreenPos().Y;
        var start = ImGui.GetCursorScreenPos();
        ImGui.SetCursorScreenPos(new Vector2(left - grab, y));
        ImGui.InvisibleButton("##ruler", new Vector2(right - left + grab * 2, height));
        if (ImGui.IsItemActive()) MovePlayhead(player, MathF.Min(timeline.Length, SnapTime(TimeAt(ImGui.GetIO().MousePos.X, left, right, timeline.Length))));
        var dl = ImGui.GetWindowDrawList();
        ImGui.PushFont(Theme.Small);
        float perSecond = (right - left) / timeline.Length;
        float step = 0.05f;
        foreach (float s in new[] { 0.05f, 0.1f, 0.25f, 0.5f, 1, 2, 5, 10, 30, 60, 120 })
        {
            step = s;
            if (s * perSecond >= Theme.S(46)) break;
        }
        for (int i = 0; i * step <= timeline.Length + 1e-4f; i++)
        {
            float x = left + i * step * perSecond;
            dl.AddLine(new(x, y + height - Theme.S(6)), new(x, y + height), Theme.U32(Theme.TextMuted));
            var label = (i * step).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
            dl.AddText(new Vector2(x - ImGui.CalcTextSize(label).X / 2, y + Theme.S(1)), Theme.U32(Theme.TextMuted), label);
        }
        ImGui.PopFont();
        float head = left + _timelineTime * perSecond;
        float w = Theme.S(5);
        dl.AddTriangleFilled(new(head - w, y + height - w * 2), new(head + w, y + height - w * 2), new(head, y + height), Theme.U32(Theme.Accent));
        ImGui.SetCursorScreenPos(start + new Vector2(0, height));
    }

    void DrawRows(TimelinePlayer player, Timeline timeline, float names, float left, float right)
    {
        var dl = ImGui.GetWindowDrawList();
        var top = ImGui.GetCursorScreenPos();
        float height = Theme.S(26);
        int hoveredRow = NoRow, hoveredKey = -1;
        Timeline? changed = null;

        for (int row = EventsRow; row < timeline.Tracks.Count; row++)
        {
            ImGui.PushID(row);
            var pos = ImGui.GetCursorScreenPos();
            var track = row >= 0 ? timeline.Tracks[row] : null;
            float mid = pos.Y + height / 2;
            if (row == _keyRow) dl.AddRectFilled(pos, new(right + Theme.S(10), pos.Y + height), Theme.U32(Theme.Hover), Theme.S(5));

            // Name.
            ImGui.InvisibleButton("##name", new Vector2(names, height));
            string? problem = null;
            if (track is not null) TimelineBinding.Bind(player.Entity, track, out problem);
            string field = track is null ? "Events" : Members.Nicify(track.Member);
            string of = track is null ? "" : track.Entity.Length == 0 ? player.Entity.Name : track.Entity.Split('/')[^1];
            dl.PushClipRect(pos, pos + new Vector2(names, height), true);
            float textY = mid - ImGui.GetTextLineHeight() / 2;
            dl.AddText(new(pos.X + Theme.S(6), textY), Theme.U32(problem is null ? Theme.Text : Theme.Warning), field);
            dl.AddText(new(pos.X + Theme.S(14) + ImGui.CalcTextSize(field).X, textY), Theme.U32(Theme.TextMuted), of);
            dl.PopClipRect();
            if (track is not null && ImGui.IsItemHovered())
                W.Tooltip(problem ?? $"{(track.Entity.Length == 0 ? player.Entity.Name : track.Entity)} · {(track.Component.Length == 0 ? "Entity" : Members.Nicify(track.Component.Split('.')[^1]))} · {field}");
            if (track is not null && !IsPlaying && ImGui.BeginPopupContextItem("##trackactions"))
            {
                if (MenuRow(Icon.Trash, "Remove", null, Theme.Danger))
                {
                    int removed = row;
                    changed = timeline.With(tracks: timeline.Tracks.Where((_, i) => i != removed));
                    _keyRow = NoRow;
                }
                if (ImGui.BeginMenu("Point at another entity"))
                {
                    foreach (var e in player.Entity.SelfAndDescendants())
                        if (ImGui.MenuItem($"{e.Name}##{e.Id}")) changed = timeline.Replace(row, track.At(Timeline.PathOf(player.Entity, e)));
                    ImGui.EndMenu();
                }
                ImGui.EndPopup();
            }

            // Keys.
            float grab = Theme.S(8);
            ImGui.SetCursorScreenPos(new Vector2(left - grab, pos.Y));
            ImGui.InvisibleButton("##lane", new Vector2(right - left + grab * 2, height));
            bool hovered = ImGui.IsItemHovered();
            float mouseX = ImGui.GetIO().MousePos.X;
            float X(float t) => left + (right - left) * t / timeline.Length;
            var times = track is null ? [.. timeline.Events.Select(e => e.Time)] : track.Keys.Select(k => k.Time).ToArray();
            int near = -1;
            for (int i = 0; i < times.Length; i++)
                if (MathF.Abs(X(times[i]) - mouseX) < Theme.S(7) && (near < 0 || row != _keyRow || near != _key)) near = i;
            float at = MathF.Min(timeline.Length, SnapTime(TimeAt(mouseX, left, right, timeline.Length)));

            if (hovered && near >= 0) (hoveredRow, hoveredKey) = (row, near);
            if (ImGui.IsItemActivated())
            {
                (_keyRow, _key) = near >= 0 ? (row, near) : (NoRow, 0);
                MovePlayhead(player, near >= 0 ? MathF.Min(times[near], timeline.Length) : at);
            }
            if (!IsPlaying)
            {
                if (hovered && near < 0 && ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                {
                    if (track is null)
                    {
                        changed = timeline.With(events: timeline.Events.Append(new TimelineEvent(at, "Event")));
                        (_keyRow, _key) = (EventsRow, timeline.Events.Count(e => e.Time <= at));
                    }
                    else if (TimelineBinding.Bind(player.Entity, track, out _) is { } binding)
                    {
                        var with = track.SetKey(at, binding.Sample(at));
                        changed = timeline.Replace(row, with);
                        SelectKeyAt(row, with, at);
                    }
                }
                else if (ImGui.IsItemActive() && _keyRow == row && _key < times.Length && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 3f))
                {
                    // Keys keep their order: one stops just before its neighbor.
                    float low = _key > 0 ? times[_key - 1] + 0.01f : 0, high = _key < times.Length - 1 ? times[_key + 1] - 0.01f : timeline.Length;
                    float to = Math.Clamp(at, low, MathF.Max(low, high));
                    if (to != times[_key])
                    {
                        changed = MoveKey(timeline, row, _key, to);
                        MovePlayhead(player, to);
                    }
                }
                if (hovered && near >= 0 && ImGui.IsMouseClicked(ImGuiMouseButton.Right))
                {
                    (_keyRow, _key) = (row, near);
                    ImGui.OpenPopup("##keyactions");
                }
                if (ImGui.BeginPopup("##keyactions"))
                {
                    if (MenuRow(Icon.Trash, track is null ? "Delete event" : "Delete key", "Del", Theme.Danger)) DeleteTimelineKey();
                    ImGui.EndPopup();
                }
            }

            dl.AddLine(new(left, mid), new(right, mid), Theme.U32(Theme.Border));
            if (track is not null && times.Length > 1)
                dl.AddLine(new(X(times[0]), mid), new(MathF.Min(right, X(times[^1])), mid), Theme.U32(Theme.Accent with { W = 0.35f }), Theme.S(2));
            for (int i = 0; i < times.Length; i++)
            {
                if (times[i] > timeline.Length + 1e-4f) continue;
                bool chosen = row == _keyRow && i == _key;
                var c = new Vector2(X(times[i]), mid);
                float r = Theme.S(chosen || hoveredRow == row && hoveredKey == i ? 6 : 5);
                uint color = Theme.U32(chosen ? Theme.Text : track is null ? Theme.Warning : problem is null ? Theme.Accent : Theme.TextMuted);
                if (track is not null && track.Keys[i].Hold) dl.AddRectFilled(c - new Vector2(r * 0.8f), c + new Vector2(r * 0.8f), color);
                else dl.AddQuadFilled(c - new Vector2(r, 0), c - new Vector2(0, r), c + new Vector2(r, 0), c + new Vector2(0, r), color);
            }
            if (hoveredRow == row && !ImGui.IsItemActive())
                W.Tooltip(track is null ? $"{timeline.Events[hoveredKey].Name}  ·  {times[hoveredKey]:0.##} s" : $"{track.Keys[hoveredKey].Json}  ·  {times[hoveredKey]:0.##} s");

            ImGui.SetCursorScreenPos(pos + new Vector2(0, height));
            ImGui.PopID();
        }
        ImGui.Dummy(new Vector2(1, 1));
        if (timeline.Tracks.Count == 0)
            W.Text("  Press + Field to animate something. Double-click a line to add a key or an event.", Theme.TextMuted, Theme.Small);

        float head = left + (right - left) * _timelineTime / timeline.Length;
        dl.AddLine(new(head, top.Y), new(head, MathF.Max(top.Y + (timeline.Tracks.Count + 1) * height, ImGui.GetWindowPos().Y + ImGui.GetWindowHeight())),
            Theme.U32(Theme.Accent), Theme.S(1));
        if (changed is not null) SetTimeline(player, changed);
    }

    static Timeline MoveKey(Timeline timeline, int row, int key, float time) => row == EventsRow
        ? timeline.With(events: timeline.Events.Select((e, i) => i == key ? e with { Time = time } : e))
        : timeline.Replace(row, timeline.Tracks[row].With(timeline.Tracks[row].Keys.Select((k, i) => i == key ? k with { Time = time } : k)));

    /// <summary>The selected key's or event's settings, in one line at the bottom.</summary>
    void DrawKeyStrip(TimelinePlayer player)
    {
        W.Spacing(4);
        if (player.Timeline is not { } timeline || IsPlaying || _keyRow == NoRow) return;
        float gap = Theme.S(8);
        if (_keyRow == EventsRow)
        {
            if (_key >= timeline.Events.Count) return;
            var e = timeline.Events[_key];
            ImGui.AlignTextToFramePadding();
            ImGui.TextUnformatted("Event");
            ImGui.SameLine(0, gap);
            ImGui.SetNextItemWidth(Theme.S(200));
            var name = e.Name;
            if (ImGui.InputText("##eventname", ref name, 64))
                SetTimeline(player, timeline.With(events: timeline.Events.Select((x, i) => i == _key ? x with { Name = name } : x)));
            ImGui.SameLine(0, gap);
            if (W.IconButton("##deleteevent", Icon.Trash, "Delete event (Del)")) DeleteTimelineKey();
            return;
        }
        if (_keyRow >= timeline.Tracks.Count || _key >= timeline.Tracks[_keyRow].Keys.Count) return;
        var track = timeline.Tracks[_keyRow];
        var key = track.Keys[_key];
        void Set(TimelineKey with) => SetTimeline(player, timeline.Replace(_keyRow, track.With(track.Keys.Select((k, i) => i == _key ? with : k))));

        if (TimelineBinding.Bind(player.Entity, track, out _) is { } binding)
        {
            var value = key.Read(binding.Type);
            ImGui.SetNextItemWidth(Theme.S(210));
            if (binding.Member is null)
            {
                bool on = value is true;
                if (W.Switch("##value", ref on)) Set(TimelineKey.Of(key.Time, on, key.Ease, key.Hold));
            }
            else if (ValueField("##value", binding.Component!, binding.Member, binding.Member.Type, value, out var result)) Set(TimelineKey.Of(key.Time, result, key.Ease, key.Hold));
            ImGui.SameLine(0, gap);
        }
        ImGui.SetNextItemWidth(Theme.S(130));
        if (W.BeginCombo("##ease", key.Hold ? "Hold" : Members.Nicify(key.Ease.ToString()), ImGuiComboFlags.HeightLarge))
        {
            if (ImGui.Selectable("Hold", key.Hold)) Set(key with { Hold = true });
            foreach (var ease in Enum.GetValues<Ease>())
                if (ImGui.Selectable(Members.Nicify(ease.ToString()), !key.Hold && key.Ease == ease)) Set(key with { Ease = ease, Hold = false });
            ImGui.EndCombo();
        }
        if (ImGui.IsItemHovered()) W.Tooltip("How the value moves from this key to the next");
        ImGui.SameLine(0, gap);
        if (W.IconButton("##deletekey", Icon.Trash, "Delete key (Del)")) DeleteTimelineKey();
    }

    /// <summary>The inspector's field for a timeline: opens the panel.</summary>
    bool TimelineField(string id, Component c, Timeline? value, out Timeline? result)
    {
        result = value;
        var label = value is null ? "Create" : $"{value.Tracks.Count} field{(value.Tracks.Count == 1 ? "" : "s")}, {value.Length:0.##} s";
        if (!W.OutlineButton(id, value is null ? Icon.Plus : Icon.Timeline, label, ImGui.CalcItemWidth())) return false;
        if (c is TimelinePlayer player) _playerIndex = Math.Max(0, c.Entity.GetComponents<TimelinePlayer>().ToList().IndexOf(player));
        TimelineRequested?.Invoke();
        if (value is not null) return false;
        result = new Timeline(1f);
        return true;
    }
}
