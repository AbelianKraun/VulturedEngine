using System.Numerics;
using Silk.NET.Input;
using Vultured.Ui;
using Button = Vultured.Ui.Button;

namespace Vultured;

/// <summary>The words of the <see cref="PhotoMode"/> panel that belong to no row, to translate them.</summary>
public sealed record PhotoModeText
{
    public string Title { get; init; } = "Photo mode";
    public string Reset { get; init; } = "Reset";
    public string Hide { get; init; } = "Hide";
    public string Picture { get; init; } = "Take picture";
    public string Close { get; init; } = "Close";
    public string Saving { get; init; } = "Saving...";
    /// <summary>{0} is the file.</summary>
    public string Saved { get; init; } = "Saved {0}";
    /// <summary>{0} is the reason.</summary>
    public string Failed { get; init; } = "Not saved: {0}";
    public string KeyboardHelp { get; init; } = "Drag to look, W A S D and Q E to move, Shift for speed, wheel to zoom. Click to focus. H hides this panel, P takes the picture.";
    public string GamepadHelp { get; init; } = "Sticks to move and look, triggers for height, D-pad for this panel. Y hides it, X takes the picture.";
    public string TouchHelp { get; init; } = "Drag to look, tap to focus.";
}

/// <summary>
/// The photo mode's layer over the game, which <see cref="PhotoMode.Built"/> hands to the game to restyle: the picture under
/// the pointer and the <see cref="Side"/> panel with the title, the pages and the buttons.
/// </summary>
public sealed class PhotoModeScreen : Dialog
{
    private const float DragDistance = 5;
    private readonly PhotoMode _photo;
    private Vector2 _from, _last;
    private bool _dragging;

    internal PhotoModeScreen(PhotoMode photo, string title) : base(title)
    {
        _photo = photo;
        (Background, DimsScreen, TakesSticks) = (false, false, true);
        (HorizontalAlign, VerticalAlign) = (Align.Stretch, Align.Stretch);
        var column = Children[0];
        Remove(column);
        Side = Add(new Panel { HorizontalAlign = Align.End, VerticalAlign = Align.Center, Margin = new(16) });
        Side.Add(column);
    }

    /// <summary>The panel with the rows. Hidden while the player looks at the picture alone.</summary>
    public Panel Side { get; }

    protected internal override bool HitTestVisible => true;

    protected internal override void OnPointerDown(Gui gui, Vector2 position) => (_from, _last, _dragging) = (position, position, false);

    protected internal override void OnPointerMove(Gui gui, Vector2 position)
    {
        _dragging |= Vector2.Distance(position, _from) > DragDistance;
        if (_dragging) _photo.Drag((position - _last) / MathF.Max(1, Bounds.Height));
        _last = position;
    }

    protected internal override void OnPointerUp(Gui gui, Vector2 position, bool inside)
    {
        if (!_dragging && inside) _photo.Click((position - Bounds.Position) / Vector2.Max(Bounds.Size, Vector2.One));
    }

    protected internal override bool OnWheel(Gui gui, float amount)
    {
        _photo.Zoom(amount);
        return true;
    }

    protected override void DrawBackground(Gui gui, IGuiCanvas canvas) => _photo.DrawFrame(canvas, gui.ScreenSize);
}

public sealed partial class PhotoMode : ISettingsHost
{
    public const string CameraPage = "Camera", LookPage = "Look", FramePage = "Frame", PicturePage = "Picture";
    private const float LookSpeed = 2.2f, NoteSeconds = 4;

    private readonly List<SettingsSection> _sections = [];
    private readonly ScriptEvent<PhotoModeScreen> _built = new();
    private readonly SaveSection _values = new([]);
    private PhotoLook _start = new();
    private PhotoModeScreen? _screen;
    private SettingsSection? _shown;
    private Stack? _tabs, _page;
    private ScrollView? _scroll;
    private Label? _note;
    private Button? _take;
    private CursorMode? _cursor;
    private float _noteLeft;
    private bool _refreshing, _hidden;
    /// <summary>Rows without anything they apply to.</summary>
    private readonly HashSet<string> _unneeded = [];
    private readonly HashSet<Key> _held = [];
    private readonly HashSet<ButtonName> _heldButtons = [];

    public PhotoModeText Text { get; set; } = new();

    /// <summary>Width and height of the page of rows at a text scale of 1. A small window makes it smaller.</summary>
    public Vector2 PageSize { get; set; } = new(400, 340);

    /// <summary>The panel has just been made, before it shows. A handler that a behaviour adds goes away with it.</summary>
    public event Action<PhotoModeScreen> Built { add => _built.Add(value); remove => _built.Remove(value); }

    /// <summary>The pages, in the order of their tabs.</summary>
    public IReadOnlyList<SettingsSection> Sections => _sections;

    /// <summary>The page of that name, added at the end when there is none. The values of rows a game adds last as long as the session.</summary>
    public SettingsSection Section(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (_sections.Find(section => section.Name == name) is { } found) return found;
        var added = new SettingsSection(this, name);
        _sections.Add(added);
        Rebuild();
        return added;
    }

    /// <summary>Takes a page out, also one it came with.</summary>
    public bool RemoveSection(string name)
    {
        if (_sections.RemoveAll(section => section.Name == name) == 0) return false;
        Rebuild();
        return true;
    }

    /// <summary>The row of that key on any page, or null.</summary>
    public SettingsRow? Find(string key) => _sections.Select(section => section.Row(key)).FirstOrDefault(row => row is not null);

    /// <summary>Shows the panel over the picture. The player hides it to look at the picture alone, and scripts to work the photo mode themselves.</summary>
    public bool PanelVisible
    {
        get => !_hidden;
        set
        {
            _hidden = !value;
            if (_screen is null || _screen.Side.Visible == value) return;
            _screen.Side.Visible = value;
            if (!value) _gui!.SetFocus(null);
        }
    }

    private void AddOwnSections()
    {
        const float degrees = MathF.PI / 180;
        var camera = Section(CameraPage);
        Offer(camera, this.ChoiceRow("camera.mode", "Movement", () => ["Fly", "Orbit"], () => (int)Camera.Mode, mode => Camera.Mode = (PhotoCameraMode)mode));
        Offer(camera, this.SliderRow("camera.distance", "Distance", 0.3f, 10, 0, () => Camera.Distance, metres => Camera.Distance = metres, upTo: () => Camera.MaxDistance), metres => $"{metres:0.0} m");
        Offer(camera, this.SliderRow("camera.fov", "Field of view", 10, 110, 1, () => MathF.Round(Camera.FieldOfView / degrees), angle => Camera.FieldOfView = angle * degrees), angle => $"{angle:0}°");
        Offer(camera, this.SliderRow("camera.zoom", "Zoom", 0.25f, 8, 0, () => Camera.Magnification, zoom => Camera.Magnification = zoom), zoom => $"{zoom:0.0}x");
        Offer(camera, this.SliderRow("camera.roll", "Roll", -90, 90, 1, () => MathF.Round(Camera.Roll / degrees), angle => Camera.Roll = angle * degrees), angle => $"{angle:0}°");
        Offer(camera, this.ToggleRow("subject.hide", "Hide the player", () => HideSubject, on => HideSubject = on, () => HideSubject = false));
        camera.AddButton("subject.pose", "Pose", "Next", StepPose);
        camera.AddButton("camera.reset", "Camera", "Back to the start", Camera.Reset);

        var look = Section(LookPage);
        Offer(look, this.SliderRow("look.exposure", "Exposure", -4, 4, 0.1f, () => Look.Exposure, stops => Look = Look with { Exposure = stops }, () => Look = Look with { Exposure = 0 }),
            stops => $"{stops:+0.0;-0.0;0} EV");
        Offer(look, this.ChoiceRow("look.filter", "Filter", () => ["None", .. Filters.Select(filter => filter.Name)],
            () => Look.Filter is { } name ? 1 + Filters.ToList().FindIndex(filter => filter.Name == name) : 0,
            index => Look = Look with { Filter = index > 0 ? Filters[index - 1].Name : null }, () => Look = Look with { Filter = null }));
        Offer(look, this.SliderRow("look.strength", "Filter strength", 0, 1, 0.05f, () => Look.FilterStrength, share => Look = Look with { FilterStrength = share },
            () => Look = Look with { FilterStrength = 1 }), share => $"{share * 100:0}%", () => Look.Filter is null ? "Choose a filter first." : null);
        Offer(look, this.SliderRow("look.vignette", "Vignette", 0, 1, 0.05f, () => Look.Vignette, share => Look = Look with { Vignette = share },
            () => Look = Look with { Vignette = _start.Vignette }), share => $"{share * 100:0}%");
        Offer(look, this.ToggleRow("focus.on", "Depth of field", () => Look.DepthOfField, on => Look = Look with { DepthOfField = on }, () => Look = Look with { DepthOfField = _start.DepthOfField }), unavailable: () => _browser ? NoFocus : null);
        // Metres in even steps would leave no room for what is near.
        Offer(look, this.SliderRow("focus.distance", "Focus", 0, 1, 0, () => MathF.Log(Math.Clamp(Look.FocusDistance, 0.1f, FarFocus) / 0.1f) / MathF.Log(FarFocus / 0.1f),
            share => Look = Look with { FocusDistance = 0.1f * MathF.Pow(FarFocus / 0.1f, share) }, () => Look = Look with { FocusDistance = _start.FocusDistance }),
            _ => $"{Look.FocusDistance:0.0} m", Unfocused);
        Offer(look, this.SliderRow("focus.aperture", "Aperture", 0.7f, 22, 0.1f, () => Look.Aperture, stop => Look = Look with { Aperture = stop }, () => Look = Look with { Aperture = _start.Aperture }),
            stop => $"f/{stop:0.0}", Unfocused);

        var frame = Section(FramePage);
        Offer(frame, this.ChoiceRow("frame.style", "Frame", () => ["None", "Border", "Cinema", "Instant photo"], () => (int)Look.Frame.Style,
            style => Frame(Look.Frame with { Style = (PhotoFrameStyle)style }), () => Frame(new() { Logo = Look.Frame.Logo })));
        Offer(frame, this.SliderRow("frame.width", "Width", 0.005f, 0.15f, 0.005f, () => Look.Frame.Width, width => Frame(Look.Frame with { Width = width })), width => $"{width * 100:0.0}%",
            () => Look.Frame.Style is PhotoFrameStyle.Border or PhotoFrameStyle.Instant ? null : "The border and the instant photo have a width.");
        Offer(frame, this.ToggleRow("frame.logo", "Logo", () => Look.Frame.Logo is not null, on => Frame(Look.Frame with { Logo = on ? Settings.Logo : null }), () => Frame(Look.Frame with { Logo = null })));
        Offer(frame, this.ChoiceRow("frame.corner", "Logo corner", () => ["Top left", "Top right", "Bottom left", "Bottom right"], () => (int)Look.Frame.LogoCorner,
            corner => Frame(Look.Frame with { LogoCorner = (PhotoCorner)corner })), unavailable: () => Look.Frame.Logo is null ? "Turn the logo on first." : null);

        var picture = Section(PicturePage);
        Offer(picture, this.ChoiceRow("picture.size", "Size", () => ["Screen", "2x", "4x"], () => Picture.Scale switch { >= 4 => 2, >= 2 => 1, _ => 0 },
            size => Picture = Picture with { Width = null, Height = null, Scale = size switch { 2 => 4, 1 => 2, _ => 1 } }, () => Picture = Picture with { Scale = 1 }));
        Offer(picture, this.ToggleRow("picture.smooth", "Extra smooth edges", () => Picture.Supersampled, on => Picture = Picture with { Supersampled = on }, () => Picture = Picture with { Supersampled = false }));
        var clip = picture.AddButton("clip.record", "Video", "Record", () =>
        {
            if (_captures.IsRecording) _ = Tell(_captures.StopClip());
            else _captures.StartClip(new() { IncludeHud = false, Folder = Settings.Folder });
        });
        clip.Unavailable = () =>
        {
            var text = _captures.IsRecording ? "Stop and save" : "Record";
            if (clip.Text != text) (clip.Text, _pageOutdated) = (text, true);
            return null;
        };

        string? Unfocused() => _browser ? NoFocus : Look.DepthOfField ? null : "Turn depth of field on, or click the picture.";
        void Frame(PhotoFrame changed) => Look = Look with { Frame = changed };
        static void Offer<T>(SettingsSection section, SettingsRow<T> row, Func<T, FormattableString>? format = null, Func<string?>? unavailable = null)
        {
            (row.Format, row.Unavailable) = (format is null ? null : value => FormattableString.Invariant(format(value)), unavailable);
            section.Offer(row.Key, () => row);
        }
    }

    /// <summary>A row changed something its control does not show by itself.</summary>
    private bool _pageOutdated;

    private void ShowPanel()
    {
        Show("camera.zoom", Camera.IsOrthographic);
        foreach (var key in new[] { "camera.mode", "camera.fov", "camera.roll" }) Show(key, !Camera.IsOrthographic);
        Show("subject.hide", Settings.AllowHideSubject && _subject is not null);
        Show("subject.pose", Settings.AllowPoses && Settings.TimeScale == 0 && _app!.Animators.Count > 0);
        Show("frame.logo", Settings.Logo is not null);
        Show("frame.corner", Settings.Logo is not null);
        Show("clip.record", Settings.AllowClips);
        if (_gui is null) return;

        if (_input.Devices.Mouse is { } mouse && mouse.Cursor.CursorMode != CursorMode.Normal)
        {
            _cursor = mouse.Cursor.CursorMode;
            mouse.Cursor.CursorMode = CursorMode.Normal;
        }
        _gui.OnlyDialogs = true;
        _screen = new PhotoModeScreen(this, Text.Title);
        _screen.Closed += Close;
        _tabs = _screen.Body.Add(new Stack(Orientation.Horizontal));
        _scroll = _screen.Body.Add(new SettingsPage(() => PageSize));
        _page = _scroll.Add(new Stack { Padding = new(6, 4, 14, 4) });
        _note = _screen.Body.Add(new Label { Wrap = true, Width = 1, Style = LabelStyle.Muted, FontSize = 13 });
        _screen.Buttons.Add(new Button(Text.Reset, () => _shown?.Reset()));
        _screen.Buttons.Add(new Button(Text.Hide, () => PanelVisible = false));
        _screen.Buttons.Add(new Button(Text.Close, Close));
        _take = _screen.Buttons.Add(new Button(Text.Picture, () => _ = Tell(TakePicture())) { Primary = true });
        _screen.Side.Visible = !_hidden;
        _noteLeft = 0;
        Build();
        _built.Raise(_screen);
        _gui.ShowModal(_screen);
        if (_input.ActiveDevice == InputDeviceKind.Gamepad) _gui.SetFocus(_gui.Focused, visible: true);

        void Show(string key, bool visible)
        {
            // A row the game hid stays hidden.
            if (Find(key) is not { } row) return;
            if (!visible && row.Visible) _unneeded.Add(key);
            else if (!visible || !_unneeded.Remove(key)) return;
            row.Visible = visible;
        }
    }

    private void HidePanel()
    {
        if (_screen is not { } screen) return;
        _screen = null;
        (_tabs, _page, _scroll, _note, _take) = (null, null, null, null, null);
        _gui!.OnlyDialogs = false;
        _gui.CloseModal(screen);
        if (_cursor is { } mode && _input.Devices.Mouse is { } mouse) mouse.Cursor.CursorMode = mode;
        _cursor = null;
        _held.Clear();
        _heldButtons.Clear();
    }

    private void Build()
    {
        var visible = _sections.Where(section => section.Visible).ToList();
        if (_shown is null || !visible.Contains(_shown)) _shown = visible.FirstOrDefault();
        _tabs!.Clear();
        foreach (var section in visible)
            _tabs.Add(new Button(section.Label, () =>
            {
                if (_shown == section) return;
                _shown = section;
                _scroll!.Offset = 0;
                Rebuild();
            }) { Primary = section == _shown });
        _page!.Clear();
        foreach (var row in _shown?.Rows ?? []) _page.Add(new SettingsRowView(row, wide: row is SettingsText));
    }

    private void Rebuild()
    {
        if (_screen is null) return;
        var at = _gui!.Focused is { } focused ? FocusNavigation.Focusables(_screen).IndexOf(focused) : -1;
        var ring = _gui.FocusVisible;
        Build();
        var widgets = FocusNavigation.Focusables(_screen);
        if (at >= 0 && widgets.Count > 0) _gui.SetFocus(widgets[Math.Min(at, widgets.Count - 1)], ring);
    }

    private void Refresh()
    {
        if (_page is null || _refreshing) return;
        _refreshing = true;
        foreach (var child in _page.Children) ((SettingsRowView)child).Refresh();
        _refreshing = false;
        if (!_pageOutdated) return;
        _pageOutdated = false;
        Rebuild();
    }

    /// <summary>Follows what the pointer, the pad and the scripts changed.</summary>
    private void UpdatePanel()
    {
        if (_screen is null) return;
        // Its lines break where the page ends, so that long words leave the picture free.
        _note!.Width = _scroll!.DesiredSize.X;
        _take!.Enabled = !_captures.TakingPicture;
        _note.Text = _noteLeft > 0 ? _said! : _captures.TakingPicture ? Text.Saving : _input.ActiveDevice switch
        {
            InputDeviceKind.Gamepad => Text.GamepadHelp,
            InputDeviceKind.Touch => Text.TouchHelp,
            _ => Text.KeyboardHelp,
        };
        Refresh();
    }

    /// <summary>Says on the panel what became of a file.</summary>
    private async Task Tell(Task<CaptureResult> saving)
    {
        string text;
        try { text = string.Format(Text.Saved, Path.GetFileName((await saving).Path)); }
        catch (IOException error) { text = string.Format(Text.Failed, error.Message); }
        (_said, _noteLeft) = (text, NoteSeconds);
    }

    private string _said = "";

    internal void DrawFrame(IGuiCanvas canvas, Vector2 screen)
    {
        // The picture being saved gets its own, in its own size.
        if (_captures.TakingPicture) return;
        var frame = Look.Frame;
        if (frame.Draws) PhotoFrameArt.Draw(canvas, screen, frame, frame.Logo is { } key ? _captures.Logo(key) : null);
    }

    // The player's hands

    /// <summary>The panel is on top, so the keys are for it.</summary>
    private bool HasKeys => _gui is null || _screen is not null && _gui.Modals.Count > 0 && _gui.Modals[^1] == _screen && _gui.Focused is not TextInput;

    /// <param name="amount">In heights of the screen, Y down.</param>
    internal void Drag(Vector2 amount)
    {
        if (!_captures.TakingPicture) Camera.Turn(new Vector2(-amount.X, amount.Y) * (Camera.IsOrthographic ? 1 : Camera.FieldOfView));
    }

    internal void Click(Vector2 point)
    {
        if (_hidden) PanelVisible = true;
        else if (!_captures.TakingPicture && !_browser) FocusAt(point);
    }

    internal void Zoom(float steps)
    {
        if (_captures.TakingPicture) return;
        if (Camera.IsOrthographic) Camera.Magnification *= MathF.Pow(1.1f, steps);
        else if (Camera.Mode == PhotoCameraMode.Orbit) Camera.Distance *= MathF.Pow(0.9f, steps);
        else Camera.FieldOfView -= steps * MathF.PI / 90;
    }

    private void ReadControls(AppServices app, float seconds)
    {
        _noteLeft -= seconds;
        if (_screen is null || !HasKeys) return;

        if (Pressed(Key.H)) PanelVisible = _hidden;
        if (Pressed(Key.P)) _ = Tell(TakePicture());
        var move = new Vector3(Axis(Key.D, Key.A), Axis(Key.E, Key.Q), Axis(Key.W, Key.S));
        var look = Vector2.Zero;
        var fast = Down(Key.ShiftLeft) || Down(Key.ShiftRight);
        var (hide, take) = (false, false);
        foreach (var slot in _input.Devices.Pads)
        {
            if (slot?.Device is not { IsConnected: true } pad) continue;
            var (left, right) = (GamepadActions.Stick(pad, 0), GamepadActions.Stick(pad, 1));
            left = GamepadActions.RadialDeadZone(left, GamepadActions.StickDeadZone);
            right = GamepadActions.RadialDeadZone(right, GamepadActions.StickDeadZone);
            var height = GamepadActions.ApplyDeadZone(GamepadActions.Trigger(pad, 1), GamepadActions.TriggerDeadZone)
                - GamepadActions.ApplyDeadZone(GamepadActions.Trigger(pad, 0), GamepadActions.TriggerDeadZone);
            // Pads report stick Y growing downwards.
            move += new Vector3(left.X, height, -left.Y);
            look += new Vector2(right.X, -right.Y);
            fast |= GamepadActions.Pressed(pad, ButtonName.LeftStick);
            hide |= GamepadActions.Pressed(pad, ButtonName.Y);
            take |= GamepadActions.Pressed(pad, ButtonName.X);
        }
        if (First(ButtonName.Y, hide)) PanelVisible = _hidden;
        if (First(ButtonName.X, take)) _ = Tell(TakePicture());
        if (look != Vector2.Zero) Camera.Turn(look * (LookSpeed * seconds));
        Camera.Move(Vector3.Clamp(move, -Vector3.One, Vector3.One), Settings.MoveSpeed * (fast ? 4 : 1) * seconds);

        bool Down(Key key) => app.InputBindings.IsDown(key);
        float Axis(Key more, Key less) => (Down(more) ? 1 : 0) - (Down(less) ? 1 : 0);
        bool Pressed(Key key)
        {
            if (Down(key)) return _held.Add(key);
            _held.Remove(key);
            return false;
        }
        bool First(ButtonName button, bool down)
        {
            if (down) return _heldButtons.Add(button);
            _heldButtons.Remove(button);
            return false;
        }
    }

    void ISettingsHost.Refresh() => Refresh();
    void ISettingsHost.Rebuild() => Rebuild();
    void ISettingsHost.FollowGame() { }
    T ISettingsHost.Get<T>(string key, T fallback) => _values.Get(key, fallback);
    void ISettingsHost.Set<T>(string key, T value) => _values.Set(key, value);
    void ISettingsHost.Forget(string key) => _values.Remove(key);
    string ISettingsHost.Translate(string key, string own) => own;
}
