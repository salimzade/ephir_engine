using System.Diagnostics;
using System.Numerics;
using Ephir.Graphics;
using Ephir.Platform;
using Ephir.Render2D;
using Ephir.Scenes.Rendering;

namespace Ephir.Scenes.Ui;

public enum UiScaleMode
{
    /// <summary>The canvas is <see cref="UiCanvas.ReferenceResolution"/>.y units tall at any window size (the usual choice).</summary>
    MatchHeight,
    /// <summary>The canvas is <see cref="UiCanvas.ReferenceResolution"/>.x units wide.</summary>
    MatchWidth,
    /// <summary>The reference resolution always fits inside the window.</summary>
    Fit,
    /// <summary>One canvas unit is one pixel.</summary>
    ConstantPixelSize,
}

/// <summary>One frame of UI input, gathered from the mouse, keyboard and gamepads (or made up in tests).</summary>
public struct UiInput
{
    /// <summary>Pointer position in canvas units, or null when it's outside the game view.</summary>
    public Vector2? Pointer;
    public bool PointerPressed, PointerDown, PointerReleased;
    /// <summary>Mouse wheel steps (positive: away from the player, scrolls up).</summary>
    public float Scroll;
    /// <summary>A navigation step this frame: x right, y down, each -1, 0 or 1.</summary>
    public Vector2 Navigate;
    public bool Submit, Cancel, Backspace;
    public string Text;
    /// <summary>Real seconds since the last frame.</summary>
    public float DeltaTime;
}

/// <summary>
/// The root of a screen-space UI: menus, HUDs, dialogs. UI entities below it (with a <see cref="UiTransform"/>) are
/// laid out against the canvas, drawn on top of the game in hierarchy order, and get mouse, keyboard and gamepad input.
/// The canvas is drawn in the Game view (not the editor's Scene view).
/// </summary>
[ComponentMenu("UI/Canvas")]
public sealed class UiCanvas : Component, IRenderer
{
    [Tooltip("The screen size the UI is designed for, in canvas units.")]
    public Vector2 ReferenceResolution = new(1280, 720);

    public UiScaleMode ScaleMode = UiScaleMode.MatchHeight;

    [Tooltip("Canvases with higher numbers draw on top and get clicks first.")]
    public int SortOrder;

    [Tooltip("Focused first for keyboard and gamepad (and when the canvas appears with Auto Focus on).")]
    public Entity? FirstSelected;

    [Tooltip("Focus the first selectable as soon as the canvas is shown, so a gamepad can use it right away.")]
    public bool AutoFocus = true;

    [Tooltip("Handle mouse, keyboard and gamepad input. Off for HUDs that only show things.")]
    public bool Interactive = true;

    [Asset(".wav", ".ogg"), Tooltip("Played when a button is pressed (buttons can override it).")]
    public string ClickSound = "";

    [Asset(".wav", ".ogg"), Tooltip("Played when focus moves to another element.")]
    public string FocusSound = "";

    [Range(0f, 2f)] public float SoundVolume = 1f;

    /// <summary>Plays a UI sound on the UI bus (flat, not 3D).</summary>
    internal void PlayUiSound(string clip)
    {
        if (string.IsNullOrWhiteSpace(clip) || Scene.Audio is not { } audio || Audio.AudioClips.Get(clip) is not { } c) return;
        audio.Play(c, new Ephir.Audio.SoundOptions { Bus = "UI", Volume = SoundVolume });
    }

    readonly List<(UiSelectable Item, UiRect Clip, UiScrollView? Scroll)> _selectables = [];
    readonly List<(UiRect Rect, UiRect Clip)> _blockers = [];
    readonly List<(UiScrollView View, UiRect Clip)> _scrollViews = [];
    UiSelectable? _pressed;
    Vector2? _lastPointer;
    Vector2 _navHeld;
    float _navRepeat;
    bool _laidOut;

    /// <summary>Set by the editor while part of this canvas is selected, so its settings can be tuned in the scene view too.</summary>
    [NotSerialized] public bool ShowInSceneView { get; set; }

    /// <summary>Pixels per canvas unit, from the last layout.</summary>
    public float Scale { get; private set; } = 1f;

    /// <summary>The canvas area in canvas units (0, 0 at the top-left).</summary>
    public UiRect Bounds { get; private set; }

    /// <summary>The element with keyboard/gamepad focus.</summary>
    public UiSelectable? Focused { get; private set; }

    /// <summary>True while the pointer is over a part that blocks clicks (a panel or button).</summary>
    public bool PointerOverUi { get; private set; }

    /// <summary>Escape or gamepad B was pressed (close a dialog, go back).</summary>
    public event Action? Cancelled;

    /// <summary>True when the pointer is over a blocking UI part of any active canvas in the scene: games skip their own clicks then.</summary>
    public static bool IsPointerOverUi(Scene scene)
    {
        foreach (var c in scene.FindComponents<UiCanvas>())
            if (c.IsActive && c.PointerOverUi) return true;
        return false;
    }

    /// <summary>The selectables in draw order, from the last layout.</summary>
    public IEnumerable<UiSelectable> Selectables => _selectables.Select(s => s.Item);

    // ---------------------------------------------------------------- focus

    /// <summary>Moves keyboard/gamepad focus (null: nothing focused). Scrolls the element into view.</summary>
    public void Focus(UiSelectable? item)
    {
        if (item == Focused) return;
        if (Focused is not null) Focused.IsFocused = false;
        Focused = item;
        if (item is null) return;
        item.IsFocused = true;
        foreach (var (s, _, scroll) in _selectables)
            if (s == item) scroll?.Reveal(item.Rect);
    }

    UiSelectable? DefaultSelectable()
    {
        var first = FirstSelected?.GetComponent<UiSelectable>();
        if (first is not null && _selectables.Any(s => s.Item == first && first.Interactable)) return first;
        return _selectables.Select(s => s.Item).FirstOrDefault(s => s.Interactable);
    }

    /// <summary>The nearest interactable element from <paramref name="from"/> in a direction (x right, y down).</summary>
    UiSelectable? FindNext(UiSelectable from, Vector2 direction)
    {
        var origin = from.Rect.Center;
        UiSelectable? best = null;
        float bestScore = float.MaxValue;
        foreach (var (s, _, _) in _selectables)
        {
            if (s == from || !s.Interactable) continue;
            var v = s.Rect.Center - origin;
            float along = Vector2.Dot(v, direction);
            if (along <= 1f) continue;
            float across = MathF.Abs(v.X * direction.Y - v.Y * direction.X);
            float score = along + across * 2f;
            if (score < bestScore) (best, bestScore) = (s, score);
        }
        return best;
    }

    // ---------------------------------------------------------------- layout

    /// <summary>The topmost visible element at a point (canvas units), whatever it does with clicks. For tools.</summary>
    public UiTransform? ElementAt(Vector2 point)
    {
        UiTransform? found = null;
        void Visit(Entity e, UiRect clip)
        {
            if (!e.ActiveInHierarchy || e.GetComponent<UiCanvas>() is not null) return;
            if (e.GetComponent<UiTransform>() is { } ui)
            {
                // Bare containers have nothing to see, so they don't get in the way of what's behind them.
                if (clip.Contains(point) && ui.Rect.Contains(point) && e.Components.Any(c => c is UiComponent && c.Enabled)) found = ui;
                if (e.GetComponent<UiScrollView>() is { Enabled: true }) clip = clip.Intersect(ui.Rect);
            }
            foreach (var child in e.Children) Visit(child, clip);
        }
        foreach (var child in Entity.Children) Visit(child, Bounds);
        return found;
    }

    float ScaleFor(Vector2 frame) => ScaleMode switch
    {
        UiScaleMode.MatchWidth => frame.X / MathF.Max(1, ReferenceResolution.X),
        UiScaleMode.Fit => MathF.Min(frame.X / MathF.Max(1, ReferenceResolution.X), frame.Y / MathF.Max(1, ReferenceResolution.Y)),
        UiScaleMode.ConstantPixelSize => 1f,
        _ => frame.Y / MathF.Max(1, ReferenceResolution.Y),
    };

    /// <summary>Places every element for a frame of <paramref name="frameSize"/> pixels. Done each frame before drawing.</summary>
    public void Layout(Vector2 frameSize, FontCache? fonts = null)
    {
        Scale = MathF.Max(0.01f, ScaleFor(frameSize));
        Bounds = new UiRect(0, 0, frameSize.X / Scale, frameSize.Y / Scale);
        _selectables.Clear();
        _blockers.Clear();
        _scrollViews.Clear();
        var ctx = new UiLayoutContext(fonts);
        foreach (var child in Entity.Children) LayoutEntity(child, Bounds, Bounds, null, ctx);
        if (Focused is not null && !_selectables.Any(s => s.Item == Focused)) Focus(null); // hidden or removed
        _laidOut = true;
    }

    void LayoutEntity(Entity e, UiRect parent, UiRect clip, UiScrollView? scroll, UiLayoutContext ctx)
    {
        if (!e.ActiveInHierarchy || e.GetComponent<UiCanvas>() is not null) return; // nested canvases lay out themselves
        var rect = parent;
        var layout = e.GetComponent<UiLayout>();
        bool arranges = layout is { Enabled: true };
        if (e.GetComponent<UiTransform>() is { } ui)
        {
            Vector2? fit = arranges && layout!.FitContent ? layout.ContentSize(ctx) : null;
            if (!ui.PlacedByLayout)
            {
                var size = ui.Size;
                if (fit is { } f)
                {
                    if (layout!.Direction == UiLayoutDirection.Row) size.X = f.X;
                    else size.Y = f.Y;
                }
                ui.Rect = ui.Place(parent, size);
            }
            else if (fit is { } f)
                ui.Rect = layout!.Direction == UiLayoutDirection.Row ? ui.Rect with { Width = f.X } : ui.Rect with { Height = f.Y };
            ui.InLayout = ui.PlacedByLayout;
            ui.ParentRect = parent;
            ui.PlacedByLayout = false;
            rect = ui.Rect;

            foreach (var c in e.Components)
            {
                if (!c.Enabled) continue;
                if (c is UiSelectable s)
                {
                    s.Canvas = this;
                    _selectables.Add((s, clip, scroll));
                }
                if (c is UiComponent part && part.BlocksPointer && c is not UiScrollView) _blockers.Add((rect, clip));
            }
        }
        if (arranges) layout!.Arrange(rect, ctx);

        if (e.GetComponent<UiScrollView>() is { Enabled: true } view)
        {
            _scrollViews.Add((view, clip));
            _blockers.Add((rect, clip));
            var inner = clip.Intersect(rect);
            int blockersBefore = _blockers.Count;
            foreach (var child in e.Children) LayoutEntity(child, rect, inner, view, ctx);
            float bottom = rect.Y;
            foreach (var child in e.Children) bottom = MathF.Max(bottom, Bottom(child));
            view.ContentHeight = bottom - rect.Y;
            view.Scroll = Math.Clamp(view.Scroll, 0, view.MaxScroll);
            view.LaidOutScroll = view.Scroll;
            var shift = new Vector2(0, -view.Scroll);
            foreach (var child in e.Children) Shift(child, shift);
            for (int i = blockersBefore; i < _blockers.Count; i++) _blockers[i] = (_blockers[i].Rect.Offset(shift), _blockers[i].Clip);
        }
        else
            foreach (var child in e.Children) LayoutEntity(child, rect, clip, scroll, ctx);
    }

    static float Bottom(Entity e)
    {
        if (!e.ActiveInHierarchy) return float.MinValue;
        float b = e.GetComponent<UiTransform>()?.Rect.Bottom ?? float.MinValue;
        foreach (var c in e.Children) b = MathF.Max(b, Bottom(c));
        return b;
    }

    static void Shift(Entity e, Vector2 by)
    {
        if (e.GetComponent<UiTransform>() is { } ui) (ui.Rect, ui.ParentRect) = (ui.Rect.Offset(by), ui.ParentRect.Offset(by));
        foreach (var c in e.Children) Shift(c, by);
    }

    // ---------------------------------------------------------------- drawing

    public void Render(RenderContext ctx)
    {
        if (ctx.IsEditorView && !ShowInSceneView) return; // screen-space UI belongs to the Game view
        Layout(new Vector2(ctx.Frame.Width, ctx.Frame.Height), ctx.Fonts);
        if (!Scene.IsPlaying)
            foreach (var (s, _, _) in _selectables) s.ResetVisual();
        ctx.Feature<UiFeature>().Add(this);
    }

    internal void Paint(UiDrawContext ctx)
    {
        foreach (var child in Entity.Children) PaintEntity(child, ctx, 1f);
    }

    static void PaintEntity(Entity e, UiDrawContext ctx, float alpha)
    {
        if (!e.ActiveInHierarchy || e.GetComponent<UiCanvas>() is not null) return;
        var ui = e.GetComponent<UiTransform>();
        if (ui is not null) alpha *= Math.Clamp(ui.Opacity, 0f, 1f);
        if (alpha <= 0.001f) return;
        ctx.Alpha = alpha;
        foreach (var c in e.Components)
            if (c is UiComponent part && c.Enabled) part.Draw(ctx);

        var view = e.GetComponent<UiScrollView>();
        bool clip = view is { Enabled: true } && ui is not null;
        if (clip) ctx.PushClip(ui!.Rect);
        foreach (var child in e.Children) PaintEntity(child, ctx, alpha);
        if (clip) ctx.PopClip();

        ctx.Alpha = alpha;
        foreach (var c in e.Components)
            if (c is UiComponent part && c.Enabled) part.DrawAfterChildren(ctx);
    }

    // ---------------------------------------------------------------- input

    protected internal override void Update(GameTime time)
    {
        if (!Interactive || Scene.Game is not { } game || !_laidOut) return;
        HandleInput(ReadInput(game, time.UnscaledDeltaTime));
    }

    UiInput ReadInput(SceneGame game, float dt)
    {
        var input = game.Input;
        var input2 = new UiInput { Text = input.TypedText, DeltaTime = dt };

        var viewport = game.Viewport.Size;
        var mouse = game.ViewportMouse;
        if (viewport.X >= 1 && viewport.Y >= 1 && mouse.X >= 0 && mouse.Y >= 0 && mouse.X < viewport.X && mouse.Y < viewport.Y && !input.BlockMouse)
        {
            // Viewport pixels → frame pixels → canvas units.
            var frame = Bounds.Size * Scale;
            input2.Pointer = mouse * new Vector2(frame.X / viewport.X, frame.Y / viewport.Y) / Scale;
        }
        input2.PointerPressed = input.WasPressed(MouseButton.Left);
        input2.PointerDown = input.IsDown(MouseButton.Left);
        input2.PointerReleased = input.WasReleased(MouseButton.Left);
        input2.Scroll = input.ScrollDelta;

        bool typing = Focused is { WantsText: true };
        input2.Submit = input.WasPressed(Key.Enter) || input.WasPressed(Key.KeypadEnter) || input.WasPressed(GamepadButton.A) ||
                        (!typing && input.WasPressed(Key.Space));
        input2.Cancel = input.WasPressed(Key.Escape) || input.WasPressed(GamepadButton.B);
        input2.Backspace = input.WasPressed(Key.Backspace);

        // Arrows, d-pad or left stick; held directions repeat after a short delay.
        var held = Vector2.Zero;
        if (input.IsDown(Key.Left) || input.IsDown(GamepadButton.DPadLeft)) held.X -= 1;
        if (input.IsDown(Key.Right) || input.IsDown(GamepadButton.DPadRight)) held.X += 1;
        if (input.IsDown(Key.Up) || input.IsDown(GamepadButton.DPadUp)) held.Y -= 1;
        if (input.IsDown(Key.Down) || input.IsDown(GamepadButton.DPadDown)) held.Y += 1;
        var stick = input.LeftStick;
        if (held == Vector2.Zero && stick.Length() > 0.5f)
            held = MathF.Abs(stick.X) > MathF.Abs(stick.Y) ? new Vector2(MathF.Sign(stick.X), 0) : new Vector2(0, -MathF.Sign(stick.Y));
        if (held.X != 0 && held.Y != 0) held.X = 0; // one axis at a time
        if (held != _navHeld)
        {
            _navHeld = held;
            _navRepeat = 0.4f;
            input2.Navigate = held;
        }
        else if (held != Vector2.Zero && (_navRepeat -= dt) <= 0)
        {
            _navRepeat = 0.09f;
            input2.Navigate = held;
        }
        return input2;
    }

    /// <summary>Applies one frame of input: hover, clicks, drags, wheel scrolling, navigation, typing. Uses the last layout.</summary>
    public void HandleInput(UiInput input)
    {
        var focusedBefore = Focused;
        PointerOverUi = false;
        if (Focused is null && AutoFocus) Focus(DefaultSelectable());

        if (input.Pointer is { } p)
        {
            UiSelectable? hover = null;
            for (int i = _selectables.Count - 1; i >= 0; i--)
            {
                var (s, clip, _) = _selectables[i];
                if (s.Interactable && clip.Contains(p) && s.Rect.Contains(p)) { hover = s; break; }
            }
            foreach (var (r, clip) in _blockers)
                if (clip.Contains(p) && r.Contains(p)) { PointerOverUi = true; break; }

            bool moved = _lastPointer is not { } last || Vector2.DistanceSquared(last, p) > 0.25f;
            if (moved && hover is not null && Focused is not { WantsText: true }) Focus(hover);

            if (input.PointerPressed)
            {
                if (hover is not null)
                {
                    Focus(hover);
                    _pressed = hover;
                    hover.IsPressed = true;
                    hover.OnPointerDown(p);
                }
                else if (Focused is { WantsText: true }) Focus(null); // click outside a text field: stop typing
            }
            if (input.PointerDown && _pressed is not null) _pressed.OnPointerDrag(p);

            if (input.Scroll != 0)
                for (int i = _scrollViews.Count - 1; i >= 0; i--)
                {
                    var (view, clip) = _scrollViews[i];
                    if (!clip.Contains(p) || !view.Rect.Contains(p)) continue;
                    view.Scroll = Math.Clamp(view.Scroll - input.Scroll * view.WheelStep, 0, view.MaxScroll);
                    break;
                }
            _lastPointer = p;
        }
        if (input.PointerReleased && _pressed is { } pressed)
        {
            _pressed = null;
            pressed.IsPressed = false;
            var at = input.Pointer ?? new Vector2(float.NaN);
            pressed.OnPointerUp(at, input.Pointer is not null && pressed.Rect.Contains(at));
        }

        if (Focused is { WantsText: true } field && (!string.IsNullOrEmpty(input.Text) || input.Backspace))
            field.OnText(input.Text ?? "", input.Backspace);

        if (input.Navigate != Vector2.Zero)
        {
            if (Focused is not { Interactable: true } current) Focus(DefaultSelectable());
            else if (!current.OnNavigate(input.Navigate) && FindNext(current, input.Navigate) is { } next) Focus(next);
        }

        if (input.Submit)
        {
            if (Focused is { Interactable: true } target) target.OnSubmit();
            else Focus(DefaultSelectable());
        }
        if (input.Cancel) Cancelled?.Invoke();

        foreach (var (s, _, _) in _selectables) s.UpdateVisual(input.DeltaTime);
        // A tick when the player moves focus (not when a screen opens and focuses its first button).
        if (Focused is not null && focusedBefore is not null && Focused != focusedBefore) PlayUiSound(FocusSound);
    }
}

/// <summary>Draws every visible <see cref="UiCanvas"/> on top of the scene, by sort order.</summary>
public sealed class UiFeature : RenderFeature
{
    readonly List<UiCanvas> _canvases = [];
    QuadBatch _batch = null!;
    static readonly Stopwatch Clock = Stopwatch.StartNew();

    public override int Order => 500;

    internal void Add(UiCanvas canvas) => _canvases.Add(canvas);

    protected internal override void Initialize(GraphicsDevice device) => _batch = new QuadBatch(device);

    protected internal override void Begin(RenderContext ctx) => _canvases.Clear();

    protected internal override void Draw(RenderPass pass, RenderContext ctx)
    {
        if (_canvases.Count == 0) return;
        _batch.Begin(ctx.Frame, QuadBatch.PixelProjection(ctx.Frame.Width, ctx.Frame.Height));
        double time = Clock.Elapsed.TotalSeconds;
        foreach (var canvas in _canvases.OrderBy(c => c.SortOrder))
            canvas.Paint(new UiDrawContext(_batch, ctx.Textures, ctx.Fonts, canvas.Scale, time));
        _batch.End(pass);
    }

    public override void Dispose() => _batch?.Dispose();
}
