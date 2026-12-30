using System.Numerics;
using Ephir.Render2D.Text;

namespace Ephir.Scenes.Ui;

/// <summary>
/// A UI part the player can focus and use with the mouse, keyboard or gamepad: buttons, sliders, text fields.
/// Tints a <see cref="UiPanel"/> on the same entity for hover, press and disabled states.
/// </summary>
public abstract class UiSelectable : UiComponent
{
    public bool Interactable = true;
    public Color NormalColor = Color.White;
    public Color HighlightColor = Color.FromSrgb(255, 224, 140);
    public Color PressedColor = Color.FromSrgb(200, 178, 128);
    public Color DisabledColor = Color.FromSrgb(140, 140, 140, 153);

    [Range(0f, 0.5f), Tooltip("Seconds to blend between state colors.")]
    public float FadeTime = 0.08f;

    Color _tint = Color.White;

    /// <summary>Has keyboard/gamepad focus (also follows the mouse).</summary>
    public bool IsFocused { get; internal set; }

    /// <summary>Held down by the mouse right now.</summary>
    public bool IsPressed { get; internal set; }

    /// <summary>The canvas this part was last laid out in.</summary>
    public UiCanvas? Canvas { get; internal set; }

    /// <summary>The current state color (blended).</summary>
    public Color StateColor => _tint;

    public override bool BlocksPointer => true;

    /// <summary>Wants typed characters while focused (text fields): Space then types instead of pressing.</summary>
    protected internal virtual bool WantsText => false;

    /// <summary>Enter, Space, gamepad A, or a click.</summary>
    protected internal virtual void OnSubmit() { }

    protected internal virtual void OnPointerDown(Vector2 point) { }
    protected internal virtual void OnPointerDrag(Vector2 point) { }

    /// <summary>The mouse was released; <paramref name="inside"/> when over this element (a click).</summary>
    protected internal virtual void OnPointerUp(Vector2 point, bool inside)
    {
        if (inside) OnSubmit();
    }

    /// <summary>Arrow keys or d-pad while focused. Return true to keep the input (sliders use left/right).</summary>
    protected internal virtual bool OnNavigate(Vector2 direction) => false;

    protected internal virtual void OnText(string text, bool backspace) { }

    /// <summary>Blends toward the color for the current state. Called by the canvas in real time.</summary>
    internal void UpdateVisual(float dt)
    {
        var target = !Interactable ? DisabledColor : IsPressed ? PressedColor : IsFocused ? HighlightColor : NormalColor;
        float k = FadeTime <= 0 ? 1f : Math.Clamp(dt / FadeTime, 0f, 1f);
        _tint = new Color(_tint.R + (target.R - _tint.R) * k, _tint.G + (target.G - _tint.G) * k,
            _tint.B + (target.B - _tint.B) * k, _tint.A + (target.A - _tint.A) * k);
        if (GetComponent<UiPanel>() is { } panel) panel.StateTint = _tint;
    }

    /// <summary>Back to the normal look (edit mode, or when the canvas is hidden).</summary>
    internal void ResetVisual()
    {
        _tint = Interactable ? NormalColor : DisabledColor;
        IsPressed = false;
        if (GetComponent<UiPanel>() is { } panel) panel.StateTint = _tint;
    }
}

/// <summary>A button: give it a <see cref="UiPanel"/> for looks and a child <see cref="UiText"/> for its label.</summary>
/// <example><code>
/// Scene.Find("Play")!.GetComponent&lt;UiButton&gt;()!.Clicked += StartGame;
/// </code></example>
[ComponentMenu("UI/Button")]
public sealed class UiButton : UiSelectable
{
    /// <summary>Clicked, or pressed with Enter/Space/gamepad A while focused.</summary>
    public event Action? Clicked;

    [Asset(".wav", ".ogg"), Tooltip("Played when pressed. Empty: the canvas's Click Sound.")]
    public string ClickSound = "";

    /// <summary>Presses the button from code.</summary>
    public void Click()
    {
        if (!Interactable) return;
        Canvas?.PlayUiSound(string.IsNullOrWhiteSpace(ClickSound) ? Canvas.ClickSound : ClickSound);
        Clicked?.Invoke();
    }

    protected internal override void OnSubmit() => Click();
}

/// <summary>A value picked by dragging a handle, or with left/right while focused.</summary>
[ComponentMenu("UI/Slider")]
public sealed class UiSlider : UiSelectable
{
    public float Value = 0.5f;
    public float Min;
    public float Max = 1f;
    [Tooltip("Snap to whole numbers.")] public bool WholeNumbers;
    [Tooltip("Change per arrow-key or d-pad press. 0: a tenth of the range.")] public float Step;

    public Color TrackColor = new(0f, 0f, 0f, 0.45f);
    public Color FillColor = Color.FromSrgb(242, 184, 77);
    public Color HandleColor = Color.White;
    [Tooltip("Track thickness in canvas units.")] public float TrackHeight = 8f;
    [Tooltip("Handle size in canvas units.")] public float HandleSize = 22f;

    /// <summary>Sent when the player changes the value.</summary>
    public event Action<float>? ValueChanged;

    public float Normalized => Max > Min ? Math.Clamp((Value - Min) / (Max - Min), 0f, 1f) : 0f;

    /// <summary>Sets the value (clamped and snapped) and tells listeners if it changed.</summary>
    public void SetValue(float value)
    {
        float lo = MathF.Min(Min, Max), hi = MathF.Max(Min, Max);
        value = Math.Clamp(value, lo, hi);
        if (WholeNumbers) value = MathF.Round(value);
        if (value == Value) return;
        Value = value;
        ValueChanged?.Invoke(value);
    }

    float Usable => MathF.Max(1f, Rect.Width - HandleSize);

    void SetFromPointer(Vector2 p)
    {
        float t = Math.Clamp((p.X - Rect.X - HandleSize * 0.5f) / Usable, 0f, 1f);
        SetValue(Min + (Max - Min) * t);
    }

    protected internal override void OnPointerDown(Vector2 point) => SetFromPointer(point);
    protected internal override void OnPointerDrag(Vector2 point) => SetFromPointer(point);
    protected internal override void OnPointerUp(Vector2 point, bool inside) { }

    protected internal override bool OnNavigate(Vector2 direction)
    {
        if (direction.X == 0) return false;
        float step = Step > 0 ? Step : (Max - Min) / 10f;
        if (WholeNumbers) step = MathF.Max(1f, MathF.Round(step));
        SetValue(Value + MathF.Sign(direction.X) * step);
        return true;
    }

    protected internal override void Draw(UiDrawContext ctx)
    {
        var r = Rect;
        float cy = r.Y + r.Height * 0.5f;
        var track = new UiRect(r.X + HandleSize * 0.5f, cy - TrackHeight * 0.5f, Usable, TrackHeight);
        ctx.Rect(track, TrackColor);
        ctx.Rect(track with { Width = track.Width * Normalized }, FillColor);
        float hx = r.X + Usable * Normalized;
        var tint = StateColor;
        var handle = new Color(HandleColor.R * tint.R, HandleColor.G * tint.G, HandleColor.B * tint.B, HandleColor.A * tint.A);
        if (IsFocused) ctx.Rect(new UiRect(hx - 3, cy - HandleSize * 0.5f - 3, HandleSize + 6, HandleSize + 6), new Color(1, 1, 1, 0.25f));
        ctx.Rect(new UiRect(hx, cy - HandleSize * 0.5f, HandleSize, HandleSize), handle);
    }
}

/// <summary>A one-line text box. Click or focus it and type; Enter submits. Give it a <see cref="UiPanel"/> as background.</summary>
[ComponentMenu("UI/Input Field")]
public sealed class UiInputField : UiSelectable
{
    public string Text = "";
    public string Placeholder = "Type here…";
    [Range(1, 256)] public int MaxLength = 32;

    [Asset(".ttf")] public string Font = "";
    public float FontSize = 22f;
    public Color TextColor = Color.White;
    public Color PlaceholderColor = new(1f, 1f, 1f, 0.4f);
    [Tooltip("Gap between the box's edge and the text, in canvas units.")] public float Padding = 10f;

    /// <summary>Sent on every edit.</summary>
    public event Action<string>? Changed;

    /// <summary>Sent when Enter is pressed.</summary>
    public event Action<string>? Submitted;

    TextLayout? _layout;
    (string, Render2D.Text.Font, float) _key;

    protected internal override bool WantsText => IsFocused;

    protected internal override void OnSubmit() => Submitted?.Invoke(Text);

    protected internal override void OnPointerUp(Vector2 point, bool inside) { } // clicking focuses; it doesn't submit

    protected internal override void OnText(string text, bool backspace)
    {
        var before = Text;
        if (backspace && Text.Length > 0)
            Text = char.IsLowSurrogate(Text[^1]) && Text.Length > 1 ? Text[..^2] : Text[..^1];
        foreach (char c in text)
            if (!char.IsControl(c) && Text.Length < MaxLength) Text += c;
        if (Text != before) Changed?.Invoke(Text);
    }

    protected internal override void Draw(UiDrawContext ctx)
    {
        var r = Rect;
        var inner = r.Inset(new Vector4(Padding, 0, Padding, 0));
        var font = ctx.Fonts.Get(Font);
        bool empty = string.IsNullOrEmpty(Text);
        var shown = empty ? Placeholder : Text;
        var key = (shown, font, FontSize * ctx.Scale);
        if (_layout is null || key != _key)
        {
            _layout = ctx.LayoutText(font, shown, FontSize, float.PositiveInfinity, TextAlign.Left);
            _key = key;
        }
        var size = _layout.Size / ctx.Scale;
        float textWidth = empty ? 0 : size.X;
        float x = inner.X - MathF.Max(0, textWidth + 4 - inner.Width); // keep the end (and the caret) in view
        float y = r.Y + (r.Height - size.Y) * 0.5f;

        ctx.PushClip(inner.Inset(new Vector4(-2, 0, -2, 0)));
        ctx.Text(font, _layout, new Vector2(x, y), FontSize, empty ? PlaceholderColor : TextColor);
        if (IsFocused && ctx.Time % 1.0 < 0.55)
            ctx.Rect(new UiRect(x + (empty ? 0 : _layout.EndX / ctx.Scale) + 1, r.Y + r.Height * 0.2f, 2, r.Height * 0.6f), TextColor);
        ctx.PopClip();
    }
}
