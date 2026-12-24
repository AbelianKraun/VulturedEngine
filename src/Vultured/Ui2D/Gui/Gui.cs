using System.Numerics;

namespace Vultured.Ui;

/// <summary>A floating layer owned by a widget, drawn and hit-tested above everything else (a drop-down list).</summary>
internal interface IPopup
{
    /// <summary>The popup's area on screen. Pointer presses outside it close the popup.</summary>
    Rect PopupBounds { get; }

    void DrawPopup(Gui gui, IGuiCanvas canvas);
    void PopupPointerMove(Gui gui, Vector2 position);
    void PopupPointerUp(Gui gui, Vector2 position);
    void PopupWheel(Gui gui, float amount);

    /// <summary>The popup was closed from outside (a press elsewhere, a modal opening).</summary>
    void PopupClosed(Gui gui);
}

/// <summary>
/// The in-game GUI: a retained tree of widgets under <see cref="Root"/>, a stack of modal dialogs, and at most one
/// open popup. <see cref="Update"/> lays everything out and routes a frame's <see cref="GuiInput"/> to it;
/// <see cref="Draw"/> paints it. <see cref="WantsPointer"/> and <see cref="WantsKeyboard"/> tell the game which input
/// the GUI used. Needs no GPU: give it any <see cref="IFontMetrics"/> and <see cref="IGuiCanvas"/>.
/// </summary>
public sealed class Gui
{
    private readonly TextBlock _measureBlock = new();
    private readonly List<Dialog> _modals = [];
    private IPopup? _popup;
    private bool _pointerOnPopup; // The current press started on the popup.
    private Vector2 _pointer;
    private bool _pointerInside;
    private Widget? _tooltipWidget;
    private float _tooltipTimer;
    private Vector2 _screen;

    public Gui(IFontMetrics font, Theme? theme = null, IClipboard? clipboard = null)
    {
        Font = font;
        Theme = theme ?? Theme.Dark();
        Clipboard = clipboard ?? new MemoryClipboard();
    }

    /// <summary>The screen: a panel without background that fills the window. Add widgets here and anchor them with alignment and margin.</summary>
    public Panel Root { get; } = new() { Background = false };

    /// <summary>
    /// The edges <see cref="Root"/> and the dialogs keep clear of, in logical units. The browser player sets it when the notch
    /// and the system bars of a phone move, before <see cref="GameWindow.Changed"/>: a GUI that wants the whole screen sets
    /// it to zero there, and Canvas2D always draws on all of it.
    /// </summary>
    public Thickness SafeArea { get; set; }

    /// <summary>The look the game gives the GUI. It is drawn with <see cref="ActiveTheme"/>.</summary>
    public Theme Theme
    {
        get;
        set
        {
            ArgumentNullException.ThrowIfNull(value);
            field = value;
            _activeTheme = null;
        }
    }

    /// <summary>
    /// <see cref="Theme"/> with <see cref="TextScale"/> and <see cref="HighContrast"/> on top, which the widgets measure and
    /// draw with. A widget of your own should read it too.
    /// </summary>
    public Theme ActiveTheme => _activeTheme ??= (HighContrast ? Theme.WithHighContrast() : Theme).Scaled(TextScale);
    private Theme? _activeTheme;

    /// <summary>Multiplies the text sizes, control heights and spacing of the theme, from 0.5 to 4. <c>App.Options.TextScale</c> sets it.</summary>
    public float TextScale
    {
        get;
        set
        {
            if (!(value is >= 0.5f and <= 4)) throw new ArgumentOutOfRangeException(nameof(value), value, "The text scale must be from 0.5 to 4.");
            field = value;
            _activeTheme = null;
        }
    } = 1;

    /// <summary>Replaces the colours of the theme with <see cref="Theme.WithHighContrast"/>. <c>App.Options.HighContrast</c> sets it.</summary>
    public bool HighContrast
    {
        get;
        set
        {
            field = value;
            _activeTheme = null;
        }
    }

    /// <summary>
    /// Lets gamepads move the focus and press widgets all the time. Off, the default, they do so only while a dialog or a
    /// list is open, since the same buttons play the game.
    /// </summary>
    public bool GamepadNavigation { get; set; }

    /// <summary>The gamepads work the GUI now: the game's input actions read them as untouched.</summary>
    public bool WantsGamepad => WorldClaims.Gamepad || GamepadNavigation || _popup is not null || _modals.Count > 0;

    /// <summary>A rebind waits for the next key or button, which must not also press a widget or close a dialog.</summary>
    internal bool KeysTaken { get; set; }
    public IFontMetrics Font { get; set; }
    public IClipboard Clipboard { get; set; }

    /// <summary>White rounded-square mask (<see cref="RoundedMask"/>) for rounded boxes; null draws square ones.</summary>
    public Texture? RoundedMaskTexture { get; set; }

    /// <summary>Seconds a pointer must rest on a widget before its tooltip shows.</summary>
    public float TooltipDelay { get; set; } = 0.5f;

    /// <summary>Seconds since the GUI was created, advanced by <see cref="Update"/>. Drives caret blinking.</summary>
    public float Time { get; private set; }

    public Widget? Focused { get; private set; }

    /// <summary>True when the focus was moved by keyboard or gamepad, so the focus ring shows; pointer clicks focus without it.</summary>
    public bool FocusVisible { get; private set; }

    /// <summary>The widget under the pointer that takes pointer input.</summary>
    public Widget? Hovered { get; private set; }

    /// <summary>The widget the primary button went down on; it gets all pointer events until the button goes up.</summary>
    public Widget? Captured { get; private set; }

    public IReadOnlyList<Dialog> Modals => _modals;

    /// <summary>Leaves out what the game shows, <see cref="Root"/> and its Canvas2D drawing, while the photo mode is open.</summary>
    internal bool OnlyDialogs { get; set; }

    /// <summary>
    /// The GUI used the pointer this frame: it is over a widget or open popup, a modal dialog is up, or a drag that
    /// started on the GUI is going on. The game should then ignore mouse buttons and wheel. On the screen's GUI it also
    /// says so while the pointer is on a <see cref="WorldCanvas"/>, and <see cref="WantsKeyboard"/> and
    /// <see cref="WantsGamepad"/> while one of them has the keys.
    /// </summary>
    public bool WantsPointer => WorldClaims.Pointer || _wantsPointer;
    private bool _wantsPointer;

    /// <summary>A text field has focus, a list is open or a modal is up: the game should ignore the keyboard.</summary>
    public bool WantsKeyboard => WorldClaims.Keyboard || OwnsKeyboard;
    /// <summary><see cref="WantsKeyboard"/> without the canvases in the world.</summary>
    internal bool OwnsKeyboard { get; private set; }

    /// <summary>What the canvases in the world use, on the GUI of the screen; <see cref="WorldUi"/> sets it.</summary>
    internal (bool Pointer, bool Keyboard, bool Gamepad) WorldClaims { get; set; }

    /// <summary>Whether a press at a point of the screen is for this GUI, as it was laid out last.</summary>
    internal bool Covers(Vector2 point) => _popup is not null || _modals.Count > 0 || Captured is not null || HitTest(point) is not null;
    /// <summary>A dialog or a list is open, which takes every press.</summary>
    internal bool HoldsPointer => _popup is not null || _modals.Count > 0 || Captured is not null;

    /// <summary>Lays out, routes the queued events in order, and lays out again so the frame draws the result.</summary>
    /// <param name="screenSize">Window size in logical units.</param>
    public void Update(GuiInput input, Vector2 screenSize, float deltaSeconds)
    {
        Time += deltaSeconds;
        _screen = screenSize;
        Layout();
        foreach (var e in input.Events) Dispatch(e);
        input.SticksTaken = _modals.Count > 0 && _modals[^1].TakesSticks;
        Layout();
        if (Focused is not null && !IsInTree(Focused)) SetFocus(null);
        Hovered = _pointerInside ? HitTest(_pointer) : null;
        UpdateTooltip(deltaSeconds);
        _wantsPointer = Captured is not null || _popup is not null || _modals.Count > 0
            || (_pointerInside && Hovered is not null);
        OwnsKeyboard = _popup is not null || _modals.Count > 0 || Focused is TextInput;
    }

    private void Layout()
    {
        var screen = new Rect(0, 0, _screen.X, _screen.Y).Deflate(SafeArea);
        Root.Measure(this, screen.Size);
        Root.Arrange(screen);
        foreach (var modal in _modals)
        {
            modal.Measure(this, screen.Size);
            modal.Arrange(screen);
        }
    }

    private bool IsInTree(Widget widget)
    {
        for (var w = widget; w is not null; w = w.Parent)
        {
            if (!w.Visible || !w.Enabled) return false;
            if (w == Root || (w is Dialog d && _modals.Contains(d))) return true;
        }
        return false;
    }

    /// <summary>The top layer that takes input: the newest modal dialog, or the root.</summary>
    private Widget Scope => _modals.Count > 0 ? _modals[^1] : Root;

    /// <summary>The widget at a point in the active layer, ignoring popups. Under a modal, only the dialog can be hit.</summary>
    public Widget? HitTest(Vector2 point) => Scope.HitTest(point);

    private void Dispatch(GuiEvent e)
    {
        switch (e.Kind)
        {
            case GuiEventKind.PointerMove: PointerMove(e.Position); break;
            case GuiEventKind.PointerDown: PointerDown(e.Position); break;
            case GuiEventKind.PointerUp: PointerUp(e.Position); break;
            case GuiEventKind.PointerLeave: _pointerInside = false; break;
            case GuiEventKind.Wheel: Wheel(e.Wheel); break;
            case GuiEventKind.Text or GuiEventKind.Key when KeysTaken: break;
            case GuiEventKind.Text: if (Focused?.IsEnabled == true) Focused.OnText(this, e.Character); break;
            case GuiEventKind.Key: Key(e.Key, e.Shift); break;
        }
    }

    /// <summary>The pointer is a finger, which drags the page of a scroll view where a mouse has its wheel.</summary>
    internal bool PointerIsFinger { get; set; }
    private const float PanDistance = 10;
    private ScrollView? _panned;
    private Vector2 _panStart;
    private bool _panning;

    private void Pan(Vector2 position)
    {
        if (_panned is not { } view) return;
        if (!_panning)
        {
            var travel = Vector2.Abs(position - _panStart);
            if (travel.Y < PanDistance || travel.Y < travel.X) return;
            _panning = true;
            // What the finger came down on is not pressed after all.
            var pressed = Captured;
            Captured = view;
            if (pressed != view) pressed?.OnPointerUp(this, position, inside: false);
        }
        view.Offset -= position.Y - _panStart.Y;
        _panStart = position;
    }

    private static ScrollView? Scrollable(Widget? widget)
    {
        for (; widget is not null; widget = widget.Parent)
            if (widget is ScrollView { MaxOffset: > 0 } view) return view.BarHeld ? null : view;
        return null;
    }

    private void PointerMove(Vector2 position)
    {
        _pointer = position;
        _pointerInside = true;
        if (_popup is not null && (_pointerOnPopup || _popup.PopupBounds.Contains(position)))
            _popup.PopupPointerMove(this, position);
        Pan(position);
        Captured?.OnPointerMove(this, position);
    }

    private void PointerDown(Vector2 position)
    {
        PointerMove(position);
        if (_popup is not null)
        {
            if (_popup.PopupBounds.Contains(position))
            {
                _pointerOnPopup = true;
                return;
            }
            ClosePopup(); // A press outside closes the popup and does nothing else.
            return;
        }
        var target = HitTest(position);
        if (target is null || !target.IsEnabled)
        {
            if (target is null) SetFocus(null);
            return;
        }
        SetFocus(Focusable(target), visible: false);
        Captured = target;
        target.OnPointerDown(this, position);
        if (PointerIsFinger) (_panned, _panStart, _panning) = (Scrollable(target), position, false);
    }

    /// <summary>The widget itself or its nearest focusable ancestor; null when neither can take focus.</summary>
    private static Widget? Focusable(Widget widget)
    {
        for (var w = widget; w is not null; w = w.Parent)
            if (w.Focusable) return w;
        return null;
    }

    private void PointerUp(Vector2 position)
    {
        PointerMove(position);
        if (_pointerOnPopup)
        {
            _pointerOnPopup = false;
            _popup?.PopupPointerUp(this, position);
            return;
        }
        _panned = null;
        if (Captured is not { } captured) return;
        Captured = null;
        captured.OnPointerUp(this, position, HitTest(position) == captured);
    }

    private void Wheel(float amount)
    {
        if (!_pointerInside) return;
        if (_popup is not null)
        {
            if (_popup.PopupBounds.Contains(_pointer)) _popup.PopupWheel(this, amount);
            return;
        }
        for (var w = HitTest(_pointer); w is not null; w = w.Parent)
            if (w.IsEnabled && w.OnWheel(this, amount)) return;
    }

    private void Key(GuiKey key, bool shift)
    {
        if (Focused is { } focused && focused.IsEnabled && focused.OnKey(this, key, shift)) return;
        switch (key)
        {
            case GuiKey.Next or GuiKey.Prev:
                SetFocus(FocusNavigation.Step(FocusNavigation.Focusables(Scope), Focused, key == GuiKey.Next), visible: true);
                break;
            case GuiKey.Up or GuiKey.Down or GuiKey.Left or GuiKey.Right:
                var order = FocusNavigation.Focusables(Scope);
                if (Focused is null) SetFocus(FocusNavigation.Step(order, null, forward: true), visible: true);
                else if (FocusNavigation.Spatial(order, Focused, key) is { } next) SetFocus(next, visible: true);
                else FocusVisible = true;
                break;
            case GuiKey.Accept:
                // First press of a gamepad's A with nothing focused enters the GUI.
                if (Focused is null) SetFocus(FocusNavigation.Step(FocusNavigation.Focusables(Scope), null, forward: true), visible: true);
                break;
            case GuiKey.Cancel:
                if (_modals.Count > 0 && _modals[^1].CloseOnCancel) CloseModal(_modals[^1]);
                else SetFocus(null);
                break;
        }
    }

    /// <summary>Moves the keyboard focus. <paramref name="visible"/> shows the focus ring, as keyboard and gamepad navigation do.</summary>
    public void SetFocus(Widget? widget, bool visible = true)
    {
        if (widget is not null && (!widget.Focusable || !IsInTree(widget))) return;
        if (widget != Focused)
        {
            var previous = Focused;
            Focused = widget;
            previous?.OnFocusLost(this);
        }
        FocusVisible = widget is not null && visible;
        if (widget is not null)
            for (var w = widget.Parent; w is not null; w = w.Parent)
                if (w is ScrollView scroll) scroll.ScrollIntoView(widget.Bounds);
    }

    /// <summary>Shows a dialog above everything, centred unless its alignment says otherwise, and moves the focus into it.</summary>
    public void ShowModal(Dialog dialog)
    {
        if (_modals.Contains(dialog)) return;
        if (dialog.Parent is not null) throw new InvalidOperationException("A modal dialog cannot also be in the widget tree.");
        ClosePopup();
        Captured = null;
        _modals.Add(dialog);
        dialog.ReturnFocus = Focused;
        Layout();
        SetFocus(FocusNavigation.Step(FocusNavigation.Focusables(dialog), null, forward: true), FocusVisible);
    }

    public void CloseModal(Dialog dialog)
    {
        if (!_modals.Remove(dialog)) return;
        ClosePopup();
        Captured = null;
        var restore = dialog.ReturnFocus;
        dialog.ReturnFocus = null;
        Focused = null;
        if (restore is not null && IsInTree(restore)) SetFocus(restore, FocusVisible);
        dialog.RaiseClosed();
    }

    internal void OpenPopup(IPopup popup)
    {
        if (_popup == popup) return;
        ClosePopup();
        _popup = popup;
        _pointerOnPopup = false;
    }

    /// <summary>Closes the open popup, if any.</summary>
    public void ClosePopup()
    {
        if (_popup is not { } popup) return;
        _popup = null;
        _pointerOnPopup = false;
        popup.PopupClosed(this);
    }

    /// <summary>Forgets the pointer, the focus and the time, and closes what floats over <see cref="Root"/>, whose widgets stay.</summary>
    internal void Restart()
    {
        ClosePopup();
        foreach (var dialog in _modals.ToArray()) CloseModal(dialog);
        SetFocus(null, visible: false);
        (Time, _pointer, _pointerInside, _pointerOnPopup, PointerIsFinger) = (0, default, false, false, false);
        (Hovered, Captured, _tooltipWidget, _tooltipTimer) = (null, null, null, 0);
        (_panned, _panStart, _panning) = (null, default, false);
        (_wantsPointer, OwnsKeyboard, KeysTaken, GamepadNavigation, OnlyDialogs) = (false, false, false, false, false);
        WorldClaims = default;
    }

    internal bool IsPopupOpen(IPopup popup) => _popup == popup;

    /// <summary>Screen size in logical units as of the last update.</summary>
    public Vector2 ScreenSize => _screen;

    private void UpdateTooltip(float deltaSeconds)
    {
        var candidate = Hovered;
        while (candidate is not null && candidate.Tooltip is null) candidate = candidate.Parent;
        if (candidate != _tooltipWidget || Captured is not null || _popup is not null)
        {
            _tooltipWidget = candidate;
            _tooltipTimer = 0;
        }
        else _tooltipTimer += deltaSeconds;
    }

    /// <summary>The tooltip shown this frame, or null.</summary>
    public string? ActiveTooltip =>
        _tooltipWidget is { Tooltip: { } text } && _tooltipTimer >= TooltipDelay && _pointerInside ? text : null;

    public bool IsHovered(Widget widget) => Hovered == widget && (Captured is null || Captured == widget);
    public bool IsPressed(Widget widget) => Captured == widget && Hovered == widget;
    public bool IsFocused(Widget widget) => Focused == widget;

    /// <summary>Draws the tree, the modal dialogs, the popup, the focus ring and the tooltip, in that order.</summary>
    public void Draw(IGuiCanvas canvas)
    {
        if (Root.Visible && !OnlyDialogs) Root.Draw(this, canvas);
        foreach (var modal in _modals)
        {
            if (modal.DimsScreen) canvas.DrawRect(Vector2.Zero, _screen, ActiveTheme.Overlay);
            modal.Draw(this, canvas);
        }
        _popup?.DrawPopup(this, canvas);
        if (FocusVisible && Focused is { } focused) DrawFocusRing(canvas, focused.Bounds);
        if (ActiveTooltip is { } tip) DrawTooltip(canvas, tip);
    }

    private void DrawFocusRing(IGuiCanvas canvas, Rect bounds)
    {
        var w = ActiveTheme.FocusRingWidth;
        var r = bounds.Inflate(w + 1);
        var color = ActiveTheme.FocusRing;
        canvas.DrawRect(r.Position, new Vector2(r.Width, w), color);
        canvas.DrawRect(new Vector2(r.X, r.Bottom - w), new Vector2(r.Width, w), color);
        canvas.DrawRect(new Vector2(r.X, r.Y + w), new Vector2(w, r.Height - 2 * w), color);
        canvas.DrawRect(new Vector2(r.Right - w, r.Y + w), new Vector2(w, r.Height - 2 * w), color);
    }

    private void DrawTooltip(IGuiCanvas canvas, string text)
    {
        var size = ActiveTheme.SmallFontSize;
        var maxWidth = MathF.Min(320, _screen.X - 16);
        var textSize = MeasureText(text, size, maxWidth);
        var padding = new Vector2(8, 5);
        var box = textSize + padding * 2;
        var position = _pointer + new Vector2(14, 22);
        position = Vector2.Clamp(position, Vector2.Zero, Vector2.Max(Vector2.Zero, _screen - box));
        DrawBox(canvas, new Rect(position.X, position.Y, box.X, box.Y), ActiveTheme.TooltipBackground, default);
        canvas.DrawText(text, position + padding, size, ActiveTheme.TooltipText, TextAlign.Left, maxWidth);
    }

    /// <summary>Width and height of text laid out as <see cref="IGuiCanvas.DrawText"/> would.</summary>
    public Vector2 MeasureText(string text, float size, float maxWidth = float.PositiveInfinity)
    {
        TextLayout.Layout(_measureBlock, Font, text, size, maxWidth);
        return new Vector2(_measureBlock.Width, MathF.Max(_measureBlock.Height, LineHeight(size)));
    }

    public float LineHeight(float size) => (Font.Ascent + Font.Descent + Font.LineGap) * size;

    /// <summary>The colour faded for a disabled widget.</summary>
    public Vector4 Fade(Vector4 color, Widget widget) =>
        widget.IsEnabled ? color : color with { W = color.W * ActiveTheme.DisabledAlpha };

    /// <summary>
    /// A box with a border: rounded with <see cref="RoundedMaskTexture"/>, square without. The border is drawn as the
    /// full box and the fill as the box inset by the border width, so a translucent fill shows the border colour
    /// beneath it. A zero-alpha border draws only the fill.
    /// </summary>
    public void DrawBox(IGuiCanvas canvas, Rect box, Vector4 fill, Vector4 border, float? cornerRadius = null)
    {
        var radius = MathF.Min(cornerRadius ?? ActiveTheme.CornerRadius, MathF.Min(box.Width, box.Height) / 2);
        var borderWidth = border.W > 0 ? ActiveTheme.BorderWidth : 0;
        if (borderWidth > 0) FillRounded(canvas, box, border, radius);
        if (fill.W > 0) FillRounded(canvas, box.Deflate(new Thickness(borderWidth)), fill, MathF.Max(0, radius - borderWidth));
    }

    private void FillRounded(IGuiCanvas canvas, Rect box, Vector4 color, float radius)
    {
        if (box.Width <= 0 || box.Height <= 0) return;
        if (RoundedMaskTexture is { } mask && radius > 0.5f) RoundedMask.Skin(mask, radius).Draw(canvas, box, color);
        else canvas.DrawRect(box.Position, box.Size, color);
    }
}
