using System.Numerics;
using Ephir.Editor.Ui;
using Ephir.Scenes;
using Ephir.Scenes.Animation;
using ImGuiNET;

namespace Ephir.Editor.Panels;

/// <summary>Edits a <c>.anim</c> file: clips by clicking frames on the sheet, and the transitions between them as a graph.</summary>
sealed class AnimationPanel(Func<string, (nint Id, int Width, int Height)?> image, Func<string[]> images)
{
    const string Any = "*";

    AnimationDocument? _document;
    string? _path, _openError;
    double _checkedAt;
    bool _touched;
    int _tab;

    int _clip, _frame = -1;
    string _name = "";
    int _nameOf = -1;
    float _time;

    int _transition = -1;
    string? _dragNode, _linkFrom;
    Vector2 _pan;

    /// <summary>The clip playing now on the selected entity, given the asset path, to light it up in the graph.</summary>
    public Func<string, string?>? LiveClip { get; set; }

    /// <summary>
    /// What's selected in the editor: a key that changes with the selection, and its .anim file (full path), if it has one.
    /// </summary>
    public Func<(object? Key, string? Path)>? Selection { get; set; }
    object? _followed;

    /// <summary>
    /// Shows the animation of what was just selected. Something without one leaves the panel as it is, and so does a
    /// file opened by hand until the selection changes.
    /// </summary>
    internal void Follow()
    {
        if (Selection?.Invoke() is not { } selection || Equals(selection.Key, _followed)) return;
        _followed = selection.Key;
        if (selection.Path is not { } path || _path is not null && Path.GetFullPath(path) == Path.GetFullPath(_path)) return;
        if (_touched) _document?.Commit(); // an edit that was still going on
        Open(path);
    }

    /// <summary>The file shown now, or null.</summary>
    internal string? Shown => _path;

    public void Open(string path)
    {
        _path = path;
        _document = null;
        _openError = null;
        _touched = false;
        (_clip, _frame, _nameOf, _transition) = (0, -1, -1, -1);
        _pan = default;
        try { _document = new AnimationDocument(path); }
        catch (Exception e) when (e is FormatException or IOException) { _openError = e.Message; }
    }

    public void Undo() => Step(_document?.Undo());
    public void Redo() => Step(_document?.Redo());

    void Step(bool? done)
    {
        if (done != true) return;
        _touched = false;
        (_frame, _nameOf, _transition) = (-1, -1, -1);
    }

    public void Draw()
    {
        Follow();
        if (_path is null)
        {
            W.Text("No animation open", Theme.Text, Theme.Medium);
            W.Wrapped("Select an animated entity, such as the hero, or a .anim file in Assets. Assets > + > Sprite Animation makes a new one.",
                Theme.TextMuted, ImGui.GetContentRegionAvail().X);
            return;
        }
        if (ImGui.GetTime() - _checkedAt > 0.5 && !_touched)
        {
            _checkedAt = ImGui.GetTime();
            if (_document is null) Open(_path); // it may have been repaired
            else if (!_document.Refresh())
            {
                _path = null;
                _document = null;
                return;
            }
        }
        if (_document is not { } doc)
        {
            W.Text(Path.GetFileName(_path), Theme.Text, Theme.Medium);
            W.Wrapped(_openError ?? "", Theme.Danger, ImGui.GetContentRegionAvail().X);
            W.Spacing(6);
            if (W.OutlineButton("##astext", Icon.External, "Open as text", Theme.S(160))) AssetBrowser.OpenExternally(_path);
            return;
        }

        ImGui.PushFont(Theme.Regular);
        DrawHeader(doc);
        if (doc.HasComments)
        {
            W.Text("This file has comments. Editing it here removes them.", Theme.Warning, Theme.Small);
            ImGui.SameLine(0, Theme.S(10));
            if (W.Pill("##accept", "Edit anyway", primary: false, height: Theme.S(24))) doc.HasComments = false;
        }
        if (doc.Error is { } error) W.Text($"Not saved: {error}", Theme.Danger, Theme.Small);

        ImGui.BeginDisabled(doc.HasComments);
        if (_tab == 0) DrawFrames(doc.Animation);
        else DrawTransitions(doc.Animation);
        ImGui.EndDisabled();
        ImGui.PopFont();

        // One step per gesture: a drag or a typed text is written when it ends.
        if (_touched && !ImGui.IsAnyItemActive())
        {
            _touched = false;
            doc.Commit();
        }
    }

    void DrawHeader(AnimationDocument doc)
    {
        var anim = doc.Animation;
        float gap = Theme.S(8);
        W.Segmented("##tab", ["Frames", "Transitions"], ref _tab, Theme.S(28));
        ImGui.SameLine(0, gap);
        ImGui.AlignTextToFramePadding();
        W.Text(Path.GetFileName(doc.Path), Theme.TextSecondary, Theme.Medium);
        ImGui.BeginDisabled(doc.HasComments);
        if (_tab == 0)
        {
            ImGui.SameLine(0, gap);
            ImGui.SetNextItemWidth(Theme.S(150));
            if (W.BeginCombo("##texture", anim.Texture.Length == 0 ? "Choose a sheet" : Path.GetFileName(anim.Texture), ImGuiComboFlags.HeightLarge))
            {
                foreach (var file in images())
                    if (ImGui.Selectable(file, file == anim.Texture))
                    {
                        anim.Texture = file;
                        _touched = true;
                    }
                ImGui.EndCombo();
            }
            ImGui.SameLine(0, gap);
            int columns = anim.Columns, rows = anim.Rows;
            ImGui.SetNextItemWidth(Theme.S(86));
            if (ImGui.DragInt("##columns", ref columns, 0.05f, 1, 64, "%d columns", ImGuiSliderFlags.AlwaysClamp)) { anim.Columns = columns; _touched = true; }
            ImGui.SameLine(0, gap);
            ImGui.SetNextItemWidth(Theme.S(70));
            if (ImGui.DragInt("##rows", ref rows, 0.05f, 1, 64, "%d rows", ImGuiSliderFlags.AlwaysClamp)) { anim.Rows = rows; _touched = true; }
        }
        ImGui.EndDisabled();
        ImGui.SameLine(0, gap);
        if (W.IconButton("##text", Icon.External, "Open as text")) AssetBrowser.OpenExternally(doc.Path);
    }

    // ---------------------------------------------------------------- frames

    void DrawFrames(SpriteAnimation anim)
    {
        _clip = Math.Clamp(_clip, 0, Math.Max(0, anim.Clips.Count - 1));
        W.Spacing(2);
        var area = ImGui.GetContentRegionAvail();
        float gap = Theme.S(10);
        ImGui.BeginChild("##clips", new Vector2(Theme.S(130), area.Y));
        DrawClipList(anim);
        ImGui.EndChild();
        ImGui.SameLine(0, gap);
        float width = Math.Clamp(area.X * 0.34f, Theme.S(110), Theme.S(360));
        if (image(anim.Texture) is { } sheet) width = MathF.Min(width, area.Y * sheet.Width / sheet.Height); // no wider than the picture gets
        ImGui.BeginChild("##sheet", new Vector2(width, area.Y), ImGuiChildFlags.None, ImGuiWindowFlags.NoScrollbar);
        DrawSheet(anim);
        ImGui.EndChild();
        ImGui.SameLine(0, gap);
        ImGui.BeginChild("##clip", new Vector2(0, area.Y));
        if (_clip < anim.Clips.Count) DrawClip(anim, anim.Clips[_clip]);
        ImGui.EndChild();
    }

    void DrawClipList(SpriteAnimation anim)
    {
        for (int i = 0; i < anim.Clips.Count; i++)
        {
            var clip = anim.Clips[i];
            ImGui.PushID(i);
            if (ImGui.Selectable(clip.Name, i == _clip)) (_clip, _frame, _time) = (i, -1, 0);
            if (clip == anim.StartClip)
            {
                var c = new Vector2(ImGui.GetItemRectMax().X - Theme.S(8), (ImGui.GetItemRectMin().Y + ImGui.GetItemRectMax().Y) / 2);
                ImGui.GetWindowDrawList().AddCircleFilled(c, Theme.S(3), Theme.U32(Theme.Accent));
                if (ImGui.IsItemHovered()) W.Tooltip("Plays first");
            }
            ImGui.PopID();
        }
        W.Spacing(2);
        if (W.OutlineButton("##addclip", Icon.Plus, "Clip", ImGui.GetContentRegionAvail().X, Theme.S(28)))
        {
            int n = 1;
            while (anim.Clip($"Clip {n}") is not null) n++;
            anim.Clips.Add(new AnimationClip { Name = $"Clip {n}", Frames = [0] });
            (_clip, _frame, _time) = (anim.Clips.Count - 1, -1, 0);
            _touched = true;
        }
    }

    void DrawSheet(SpriteAnimation anim)
    {
        var area = ImGui.GetContentRegionAvail();
        if (image(anim.Texture) is not { } sheet)
        {
            W.Wrapped(anim.Texture.Length == 0 ? "Choose a sheet image above." : $"{anim.Texture} isn't loaded or doesn't exist.", Theme.TextMuted, area.X);
            return;
        }
        float scale = MathF.Min(area.X / sheet.Width, area.Y / sheet.Height);
        var size = new Vector2(sheet.Width, sheet.Height) * scale;
        var min = ImGui.GetCursorScreenPos();
        bool clicked = ImGui.InvisibleButton("##sheet", size);
        bool hovered = ImGui.IsItemHovered();
        var dl = ImGui.GetWindowDrawList();
        dl.AddRectFilled(min, min + size, Theme.U32(Theme.Raised));
        dl.AddImage(sheet.Id, min, min + size);

        var cell = size / new Vector2(anim.Columns, anim.Rows);
        var clip = _clip < anim.Clips.Count ? anim.Clips[_clip] : null;
        for (int f = 0; f < anim.Columns * anim.Rows; f++)
        {
            var a = min + cell * new Vector2(f % anim.Columns, f / anim.Columns);
            bool used = clip?.Frames.Contains(f) == true;
            dl.AddRect(a, a + cell, Theme.U32(used ? Theme.Accent : Theme.TextMuted with { W = 0.35f }), 0, ImDrawFlags.None, used ? Theme.S(1.5f) : 1);
        }
        if (!hovered || clip is null) return;
        var at = (ImGui.GetIO().MousePos - min) / cell;
        int frame = Math.Clamp((int)at.Y, 0, anim.Rows - 1) * anim.Columns + Math.Clamp((int)at.X, 0, anim.Columns - 1);
        var corner = min + cell * new Vector2(frame % anim.Columns, frame / anim.Columns);
        dl.AddRectFilled(corner, corner + cell, Theme.U32(Theme.Accent with { W = 0.25f }));
        W.Tooltip($"Frame {frame}: click to add it to {clip.Name}");
        if (!clicked) return;
        clip.Frames.Add(frame);
        _touched = true;
    }

    void DrawClip(SpriteAnimation anim, AnimationClip clip)
    {
        float gap = Theme.S(8);
        if (_nameOf != _clip) (_nameOf, _name) = (_clip, clip.Name);
        ImGui.SetNextItemWidth(Theme.S(96));
        ImGui.InputText("##name", ref _name, 64);
        if (ImGui.IsItemDeactivated())
        {
            if (anim.RenameClip(clip, _name)) _touched = true;
            _name = clip.Name;
        }
        ImGui.SameLine(0, gap);
        float fps = clip.Fps;
        ImGui.SetNextItemWidth(Theme.S(74));
        if (ImGui.DragFloat("##fps", ref fps, 0.1f, 0.1f, 120, "%.1f fps", ImGuiSliderFlags.AlwaysClamp)) { clip.Fps = MathF.Round(fps, 2); _touched = true; }
        ImGui.SameLine(0, gap);
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("Loop");
        ImGui.SameLine(0, Theme.S(6));
        float line = ImGui.GetCursorPosY();
        ImGui.SetCursorPosY(line + Theme.S(3)); // a switch is lower than the fields beside it
        bool loop = clip.Loop;
        if (W.Switch("##loop", ref loop)) { clip.Loop = loop; _touched = true; }
        ImGui.SameLine(0, gap);
        ImGui.SetCursorPosY(line);
        if (clip != anim.StartClip)
        {
            if (W.IconButton("##start", Icon.Play, "Play this clip first")) { anim.Start = clip.Name; _touched = true; }
            ImGui.SameLine(0, 0);
        }
        if (W.IconButton("##deleteclip", Icon.Trash, "Delete the clip and its transitions"))
        {
            anim.RemoveClip(clip);
            (_nameOf, _frame, _transition) = (-1, -1, -1);
            _touched = true;
            return;
        }
        if (image(anim.Texture) is not { } sheet) return;

        // The clip playing, then its frames.
        _time += ImGui.GetIO().DeltaTime;
        if (_time > clip.Length + (clip.Loop ? 0 : 0.6f)) _time = 0; // a clip that plays once rests a moment before it repeats
        int now = Math.Clamp((int)(_time * clip.Fps), 0, clip.Frames.Count - 1);
        W.Spacing(2);
        var aspect = new Vector2((float)sheet.Width / anim.Columns, (float)sheet.Height / anim.Rows);
        float room = ImGui.GetContentRegionAvail().Y;
        bool hint = room > Theme.S(90);
        float preview = Math.Clamp(room - Theme.S(hint ? 26 : 2), Theme.S(40), Theme.S(120));
        var dl = ImGui.GetWindowDrawList();
        var pos = ImGui.GetCursorScreenPos();
        ImGui.Dummy(new Vector2(preview));
        dl.AddRectFilled(pos, pos + new Vector2(preview), Theme.U32(Theme.Canvas), Theme.S(6));
        DrawFrame(dl, anim, sheet, clip.Frames[now], aspect, pos, pos + new Vector2(preview));
        ImGui.SameLine(0, gap);

        ImGui.BeginChild("##strip", new Vector2(0, preview), ImGuiChildFlags.None, ImGuiWindowFlags.HorizontalScrollbar);
        float box = Theme.S(44);
        int remove = -1, duplicate = -1;
        for (int i = 0; i < clip.Frames.Count; i++)
        {
            ImGui.PushID(i);
            if (i > 0) ImGui.SameLine(0, Theme.S(4));
            var p = ImGui.GetCursorScreenPos();
            ImGui.InvisibleButton("##frame", new Vector2(box));
            dl = ImGui.GetWindowDrawList();
            dl.AddRectFilled(p, p + new Vector2(box), Theme.U32(ImGui.IsItemHovered() ? Theme.Selected : Theme.Raised), Theme.S(4));
            DrawFrame(dl, anim, sheet, clip.Frames[i], aspect, p, p + new Vector2(box));
            dl.AddRect(p, p + new Vector2(box), Theme.U32(i == _frame ? Theme.Accent : i == now ? Theme.TextMuted : Theme.Border), Theme.S(4));
            var events = clip.Events.Where(e => e.Frame == i).ToArray();
            if (events.Length > 0) dl.AddCircleFilled(p + new Vector2(box - Theme.S(7), Theme.S(7)), Theme.S(3.5f), Theme.U32(Theme.Warning));
            if (ImGui.IsItemHovered() && !ImGui.IsItemActive())
                W.Tooltip($"Frame {clip.Frames[i]}{(events.Length > 0 ? $"  ·  event {string.Join(", ", events.Select(e => e.Name))}" : "")}");
            if (ImGui.IsItemActivated()) _frame = i;
            if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 4f))
            {
                int to = Math.Clamp(i + (int)MathF.Round((ImGui.GetIO().MousePos.X - p.X - box / 2) / (box + Theme.S(4))), 0, clip.Frames.Count - 1);
                (_moveFrom, _moveTo) = (i, to);
            }
            if (ImGui.BeginPopupContextItem("##frameactions"))
            {
                _frame = i;
                var name = events.Length > 0 ? events[0].Name : "";
                ImGui.SetNextItemWidth(Theme.S(150));
                if (ImGui.InputTextWithHint("##event", "Event name", ref name, 64))
                {
                    if (events.Length == 0) clip.Events.Add(new AnimationEventMark { Frame = i, Name = name });
                    else if (name.Length == 0) clip.Events.Remove(events[0]);
                    else events[0].Name = name;
                    _touched = true;
                }
                if (SceneEditing.SceneEditor.MenuRow(Icon.Plus, "Duplicate")) duplicate = i;
                if (clip.Frames.Count > 1 && SceneEditing.SceneEditor.MenuRow(Icon.Trash, "Remove", null, Theme.Danger)) remove = i;
                ImGui.EndPopup();
            }
            ImGui.PopID();
        }
        if (_moveFrom >= 0 && !ImGui.IsMouseDown(ImGuiMouseButton.Left))
        {
            if (_moveTo >= 0 && _moveFrom < clip.Frames.Count && _moveTo != _moveFrom)
            {
                clip.MoveFrame(_moveFrom, _moveTo);
                _frame = _moveTo;
                _touched = true;
            }
            _moveFrom = _moveTo = -1;
        }
        else if (_moveTo != _moveFrom)
        {
            // Where the dragged frame will land.
            var origin = ImGui.GetWindowPos() - new Vector2(ImGui.GetScrollX(), 0);
            float x = origin.X + (_moveTo + (_moveTo > _moveFrom ? 1 : 0)) * (box + Theme.S(4)) - Theme.S(2);
            ImGui.GetWindowDrawList().AddLine(new(x, origin.Y), new(x, origin.Y + box), Theme.U32(Theme.Accent), Theme.S(2));
        }
        if (duplicate >= 0)
        {
            clip.Frames.Add(clip.Frames[duplicate]);
            clip.MoveFrame(clip.Frames.Count - 1, duplicate + 1);
            _touched = true;
        }
        if (remove >= 0)
        {
            clip.RemoveFrame(remove);
            _frame = -1;
            _touched = true;
        }
        ImGui.EndChild();
        if (hint) W.Text("Click the sheet to add frames, drag to reorder, right-click for events.", Theme.TextMuted, Theme.Small);
    }

    int _moveFrom = -1, _moveTo = -1;

    static void DrawFrame(ImDrawListPtr dl, SpriteAnimation anim, (nint Id, int Width, int Height) sheet, int frame, Vector2 aspect, Vector2 min, Vector2 max)
    {
        var room = max - min - new Vector2(Theme.S(6));
        var size = aspect * MathF.Min(room.X / aspect.X, room.Y / aspect.Y);
        var a = (min + max - size) / 2;
        var grid = new Vector2(anim.Columns, anim.Rows);
        var uv = new Vector2(frame % anim.Columns, frame / anim.Columns) / grid;
        dl.AddImage(sheet.Id, a, a + size, uv, uv + Vector2.One / grid);
    }

    // ---------------------------------------------------------------- transitions

    void DrawTransitions(SpriteAnimation anim)
    {
        W.Spacing(2);
        var area = ImGui.GetContentRegionAvail();
        float list = Math.Clamp(area.X * 0.4f, Theme.S(170), Theme.S(300));
        DrawGraph(anim, new Vector2(area.X - list - Theme.S(10), area.Y));
        ImGui.SameLine(0, Theme.S(10));
        ImGui.BeginChild("##transitions", new Vector2(list, area.Y));
        DrawTransitionList(anim);
        ImGui.EndChild();
    }

    static string Title(string clip) => clip == Any ? "Any clip" : clip;

    /// <summary>A node's middle: where the user put it, or on an oval in the order of the clips.</summary>
    static Vector2 PlaceOf(SpriteAnimation anim, string clip, Vector2 canvas)
    {
        if (anim.Layout?.FirstOrDefault(l => string.Equals(l.Key, clip, StringComparison.OrdinalIgnoreCase)).Value is { Length: >= 2 } at)
            return new Vector2(at[0], at[1]) * Theme.Scale;
        int count = anim.Clips.Count + 1, i = clip == Any ? 0 : 1 + anim.Clips.FindIndex(c => string.Equals(c.Name, clip, StringComparison.OrdinalIgnoreCase));
        float angle = MathF.PI + MathF.Tau * i / count;
        return new Vector2(MathF.Cos(angle) * MathF.Max(Theme.S(90), canvas.X / 2 - Theme.S(70)), MathF.Sin(angle) * MathF.Max(Theme.S(34), canvas.Y / 2 - Theme.S(26)));
    }

    void DrawGraph(SpriteAnimation anim, Vector2 size)
    {
        ImGui.PushStyleColor(ImGuiCol.ChildBg, Theme.Canvas);
        ImGui.PushStyleVar(ImGuiStyleVar.ChildRounding, Theme.S(8));
        ImGui.BeginChild("##graph", size, ImGuiChildFlags.Borders, ImGuiWindowFlags.NoScrollbar | ImGuiWindowFlags.NoScrollWithMouse);
        ImGui.PopStyleVar();
        ImGui.PopStyleColor();
        var dl = ImGui.GetWindowDrawList();
        var origin = ImGui.GetWindowPos();
        var center = origin + size / 2 + _pan;
        var io = ImGui.GetIO();
        var half = new Vector2(Theme.S(48), Theme.S(15));
        string[] names = [Any, .. anim.Clips.Select(c => c.Name)];
        var places = names.ToDictionary(n => n, n => center + PlaceOf(anim, n, size), StringComparer.OrdinalIgnoreCase);

        ImGui.SetCursorScreenPos(origin);
        ImGui.SetNextItemAllowOverlap();
        bool background = ImGui.InvisibleButton("##background", size, ImGuiButtonFlags.MouseButtonLeft | ImGuiButtonFlags.MouseButtonRight | ImGuiButtonFlags.MouseButtonMiddle);
        bool overBackground = ImGui.IsItemHovered();
        if (ImGui.IsItemActive() && (ImGui.IsMouseDragging(ImGuiMouseButton.Right) || ImGui.IsMouseDragging(ImGuiMouseButton.Middle))) _pan += io.MouseDelta;

        // Arrows. A pair in both directions runs side by side.
        int nearest = -1;
        float distance = Theme.S(8);
        var lines = new List<(Vector2 A, Vector2 B)>();
        foreach (var t in anim.Transitions)
        {
            if (!places.TryGetValue(t.From, out var from) || !places.TryGetValue(t.To, out var to)) { lines.Add(default); continue; }
            var dir = to - from;
            dir = dir.LengthSquared() < 1 ? Vector2.UnitX : Vector2.Normalize(dir);
            var side = new Vector2(-dir.Y, dir.X) * Theme.S(6);
            lines.Add((Edge(from, dir, half) + side, Edge(to, -dir, half) + side));
        }
        for (int i = 0; i < lines.Count; i++)
        {
            float d = MathUtil.DistanceToSegment(io.MousePos, lines[i].A, lines[i].B);
            if (overBackground && d < distance) (nearest, distance) = (i, d);
        }
        if (background && ImGui.IsMouseReleased(ImGuiMouseButton.Left)) _transition = nearest;
        for (int i = 0; i < lines.Count; i++)
        {
            var color = Theme.U32(i == _transition ? Theme.Accent : i == nearest ? Theme.Text : Theme.TextMuted);
            Arrow(dl, lines[i].A, lines[i].B, color, Theme.S(i == _transition ? 2 : 1.3f));
        }
        if (nearest >= 0) W.Tooltip(Describe(anim.Transitions[nearest]));

        var live = _path is null ? null : LiveClip?.Invoke(Path.GetRelativePath(Assets.Root, _path).Replace('\\', '/'));
        string? over = null;
        foreach (var name in names)
        {
            var p = places[name];
            ImGui.PushID(name);
            if (MathF.Abs(io.MousePos.X - p.X) < half.X + Theme.S(6) && MathF.Abs(io.MousePos.Y - p.Y) < half.Y) over = name;
            // The dot on the right edge starts a transition; the rest moves the node.
            var port = p + new Vector2(half.X, 0);
            ImGui.SetCursorScreenPos(p - half);
            ImGui.InvisibleButton("##node", half * 2 - new Vector2(Theme.S(10), 0));
            bool hovered = ImGui.IsItemHovered();
            if (ImGui.IsItemActive() && ImGui.IsMouseDragging(ImGuiMouseButton.Left, 3f))
            {
                if (_dragNode != name) _dragNode = name;
                var moved = (p - center + io.MouseDelta) / Theme.Scale;
                anim.Layout ??= [];
                anim.Layout[name] = [MathF.Round(moved.X, 1), MathF.Round(moved.Y, 1)];
                _touched = true;
            }
            else if (ImGui.IsItemDeactivated() && _dragNode is null && name != Any)
            {
                (_clip, _frame, _time) = (anim.Clips.FindIndex(c => c.Name == name), -1, 0);
            }
            if (ImGui.IsItemDeactivated()) _dragNode = null;
            ImGui.SetCursorScreenPos(port - new Vector2(Theme.S(10), half.Y));
            ImGui.InvisibleButton("##port", new Vector2(Theme.S(18), half.Y * 2));
            bool overPort = ImGui.IsItemHovered();
            if (ImGui.IsItemActivated()) _linkFrom = name;
            if (overPort && _linkFrom is null) W.Tooltip("Drag to another clip to add a transition");

            bool isLive = live is not null && string.Equals(live, name, StringComparison.OrdinalIgnoreCase);
            bool start = anim.StartClip?.Name == name;
            dl.AddRectFilled(p - half, p + half, Theme.U32(isLive ? Theme.Accent : hovered ? Theme.Selected : Theme.Raised), Theme.S(8));
            dl.AddRect(p - half, p + half, Theme.U32(start ? Theme.Accent : Theme.InputBorder), Theme.S(8));
            var ts = ImGui.CalcTextSize(Title(name));
            dl.PushClipRect(p - half, p + half - new Vector2(Theme.S(8), 0), true);
            dl.AddText(new Vector2(MathF.Max(p.X - ts.X / 2, p.X - half.X + Theme.S(6)), p.Y - ts.Y / 2), Theme.U32(name == Any ? Theme.TextSecondary : Theme.Text), Title(name));
            dl.PopClipRect();
            dl.AddCircleFilled(port, Theme.S(overPort || _linkFrom == name ? 5 : 3.5f), Theme.U32(overPort || _linkFrom == name ? Theme.Accent : Theme.TextMuted));
            ImGui.PopID();
        }

        if (_linkFrom is { } source)
        {
            bool valid = over is not null && over != Any && over != source;
            if (places.TryGetValue(source, out var from)) Arrow(dl, from + new Vector2(half.X, 0), io.MousePos, Theme.U32(valid ? Theme.Accent : Theme.TextMuted), Theme.S(1.5f));
            if (!ImGui.IsMouseDown(ImGuiMouseButton.Left))
            {
                if (valid)
                {
                    anim.Transitions.Add(new AnimationTransition { From = source, To = over!, AfterClip = true });
                    _transition = anim.Transitions.Count - 1;
                    _touched = true;
                }
                _linkFrom = null;
            }
        }
        ImGui.EndChild();
    }

    /// <summary>Where a line from the middle of a box leaves it.</summary>
    static Vector2 Edge(Vector2 center, Vector2 dir, Vector2 half)
    {
        float x = MathF.Abs(dir.X) < 1e-4f ? float.MaxValue : half.X / MathF.Abs(dir.X), y = MathF.Abs(dir.Y) < 1e-4f ? float.MaxValue : half.Y / MathF.Abs(dir.Y);
        return center + dir * MathF.Min(x, y);
    }

    static void Arrow(ImDrawListPtr dl, Vector2 a, Vector2 b, uint color, float thickness)
    {
        var d = b - a;
        if (d.LengthSquared() < 4) return;
        d = Vector2.Normalize(d);
        var n = new Vector2(-d.Y, d.X) * Theme.S(4);
        var neck = b - d * Theme.S(8);
        dl.AddLine(a, neck, color, thickness);
        dl.AddTriangleFilled(b, neck + n, neck - n, color);
    }

    static string Describe(AnimationTransition t) =>
        $"{Title(t.From)} → {t.To}{(t.AfterClip ? "  ·  after the clip" : "")}{(string.IsNullOrWhiteSpace(t.When) ? "" : $"  ·  {t.When}")}";

    void DrawTransitionList(SpriteAnimation anim)
    {
        if (anim.Transitions.Count == 0)
        {
            W.Wrapped("Drag from the dot on a clip to another clip to add a transition.", Theme.TextMuted, ImGui.GetContentRegionAvail().X, Theme.Small);
            return;
        }
        W.Text("The first that matches wins", Theme.TextMuted, Theme.Small);
        for (int i = 0; i < anim.Transitions.Count; i++)
        {
            var t = anim.Transitions[i];
            ImGui.PushID(i);
            if (ImGui.Selectable($"{Title(t.From)} → {t.To}", i == _transition)) _transition = i;
            if (i == _transition && DrawTransition(anim, t, i))
            {
                ImGui.PopID();
                break;
            }
            ImGui.PopID();
        }
    }

    /// <summary>Settings of the chosen transition. True when the list changed.</summary>
    bool DrawTransition(SpriteAnimation anim, AnimationTransition t, int index)
    {
        var when = t.When ?? "";
        ImGui.SetNextItemWidth(ImGui.GetContentRegionAvail().X);
        if (ImGui.InputTextWithHint("##when", "When, e.g. Speed > 0.1 && Grounded", ref when, 256))
        {
            t.When = when.Length == 0 ? null : when;
            _touched = true;
        }
        bool after = t.AfterClip;
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted("After the clip");
        ImGui.SameLine(0, Theme.S(6));
        float line = ImGui.GetCursorPosY();
        ImGui.SetCursorPosY(line + Theme.S(3));
        if (W.Switch("##after", ref after)) { t.AfterClip = after; _touched = true; }
        ImGui.SameLine(0, Theme.S(8));
        ImGui.SetCursorPosY(line);
        ImGui.BeginDisabled(index == 0);
        bool up = W.IconButton("##up", Icon.Up, "Check it earlier");
        ImGui.EndDisabled();
        ImGui.SameLine(0, 0);
        bool delete = W.IconButton("##delete", Icon.Trash, "Delete the transition");
        W.Spacing(4);
        if (!up && !delete) return false;
        anim.Transitions.RemoveAt(index);
        if (up) anim.Transitions.Insert(index - 1, t);
        _transition = up ? index - 1 : -1;
        _touched = true;
        return true;
    }
}
