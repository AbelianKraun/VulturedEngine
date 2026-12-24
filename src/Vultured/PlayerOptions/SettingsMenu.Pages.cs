using Vultured.Ui;

namespace Vultured;

// The pages the menu comes with.
public sealed partial class SettingsMenu
{
    private const string BusPrefix = "audio.", BindingPrefix = "controls.bind.";
    private static readonly float[] TextScales = [0.75f, 1, 1.25f, 1.5f, 1.75f, 2];
    private static readonly int[] TargetRates = [30, 45, 60, 90, 120, 144];
    private static readonly int[] FrameCaps = [0, 30, 60, 90, 120, 144, 165, 240];

    private void AddOwnSections()
    {
        var display = new SettingsSection(this, Display) { Resetting = _window.Reset };
        _sections.AddRange([display, new(this, Audio), new(this, Controls), new(this, Accessibility)]);
        AddDisplay(display);

        var controls = Section(Controls);
        controls.Offer("controls.mouseSensitivity", () => Sensitivity("controls.mouseSensitivity", "Mouse sensitivity",
            () => _options.MouseSensitivity, value => _options.MouseSensitivity = value, () => _options.MouseSensitivity = _options.Defaults.MouseSensitivity));
        controls.Offer("controls.gamepadSensitivity", () => Sensitivity("controls.gamepadSensitivity", "Gamepad sensitivity",
            () => _options.GamepadSensitivity, value => _options.GamepadSensitivity = value, () => _options.GamepadSensitivity = _options.Defaults.GamepadSensitivity));
        controls.Offer("controls.invertY", () => this.ToggleRow("controls.invertY", "Invert vertical look",
            () => _options.InvertLookY, on => _options.InvertLookY = on, () => _options.InvertLookY = _options.Defaults.InvertLookY));
        controls.Offer("controls.toggleHolds", () => Hinted(this.ToggleRow("controls.toggleHolds", "Toggle held actions",
            () => _options.ToggleHolds, on => _options.ToggleHolds = on, () => _options.ToggleHolds = _options.Defaults.ToggleHolds), "One press holds, the next one lets go"));

        AddAccessibility(Section(Accessibility));
        AddSubtitles(Section(Accessibility));
    }

    private void AddDisplay(SettingsSection display)
    {
        WindowMode[] modes = _browser ? [WindowMode.Windowed, WindowMode.Borderless] : [WindowMode.Windowed, WindowMode.Borderless, WindowMode.Exclusive];
        string[] names = _browser ? ["In the page", "Fullscreen"] : ["Windowed", "Borderless fullscreen", "Exclusive fullscreen"];
        display.Offer("display.mode", () =>
        {
            var row = this.ChoiceRow("display.mode", "Window mode", () => names, () => Array.IndexOf(modes, _window.Mode), index => _window.Mode = modes[index]);
            if (_browser) row.Hint = "Fullscreen starts at your next click or key press";
            return row;
        });
        display.Offer("display.resolution", () =>
        {
            var row = this.ChoiceRow("display.resolution", "Resolution", () => [.. Resolutions().Select(size => size.ToString())],
                () => Resolutions().IndexOf(Plain(_window.Resolution)), index => _window.Resolution = Resolutions()[index]);
            row.Unavailable = () => _browser ? "The game fills its page in the browser"
                : _window.Mode == WindowMode.Borderless ? "Borderless uses the resolution of the desktop" : null;
            return row;
        });
        display.Offer("display.monitor", () =>
        {
            var row = this.ChoiceRow("display.monitor", "Monitor", () => [.. _window.Displays.Select(shown => $"{shown.Index + 1}: {shown.Name}")],
                () => _window.Displays.ToList().FindIndex(shown => shown.Index == _window.Display.Index), index => _window.Display = _window.Displays[index]);
            row.Unavailable = () => _browser ? "The browser decides the monitor" : _window.Displays.Count < 2 ? "Only one monitor is connected" : null;
            return row;
        });
        display.Offer("display.vsync", () =>
        {
            var row = this.ToggleRow("display.vsync", "VSync", () => _window.VSync, on => _window.VSync = on);
            if (_browser) row.Unavailable = () => "Always on in the browser";
            return row;
        });
        display.Offer("display.frameRateCap", () => this.ChoiceRow("display.frameRateCap", "Frame-rate limit",
            () => [.. Caps().Select(cap => cap == 0 ? "No limit" : $"{cap} fps")], () => Caps().IndexOf(_window.FrameRateCap), index => _window.FrameRateCap = Caps()[index]));
        var quality = _options.Graphics;
        display.Offer("display.quality", () => this.ChoiceRow("display.quality", "Graphics quality", () => [.. quality.Tiers.Select(tier => tier.Name)],
            () => quality.Tiers.ToList().IndexOf(quality.Chosen), index => _options.Quality = quality.Tiers[index].Name,
            () => _options.Quality = _options.Defaults.Quality));
        display.Offer("display.autoQuality", () => Hinted(this.ToggleRow("display.autoQuality", "Automatic quality",
            () => _options.AutoQuality, on => _options.AutoQuality = on, () => _options.AutoQuality = _options.Defaults.AutoQuality),
            "Lowers the resolution, then the quality, when frames take too long"));
        display.Offer("display.targetFrameRate", () =>
        {
            var row = this.ChoiceRow("display.targetFrameRate", "Frame rate to hold", () => [.. Targets().Select(rate => $"{rate} fps")],
                () => Targets().IndexOf(_options.TargetFrameRate), index => _options.TargetFrameRate = Targets()[index],
                () => _options.TargetFrameRate = _options.Defaults.TargetFrameRate);
            row.Unavailable = () => _options.AutoQuality ? null : "Turn automatic quality on first";
            return row;
        });

        display.Offer("display.language", () => this.ChoiceRow("display.language", "Language", () => [.. _localization.Languages.Select(_localization.NameOf)],
            () => _localization.Languages.ToList().IndexOf(_localization.Language), index => _localization.Language = _localization.Languages[index]));

        List<int> Targets() => TargetRates.Contains(_options.TargetFrameRate) ? [.. TargetRates] : [.. TargetRates.Append(_options.TargetFrameRate).Order()];

        List<int> Caps() => FrameCaps.Contains(_window.FrameRateCap) ? [.. FrameCaps] : [.. FrameCaps.Append(_window.FrameRateCap).Order()];

        // Refresh rates are left to the display: only the sizes differ in what the player sees.
        List<Resolution> Resolutions()
        {
            var now = Plain(_window.Resolution);
            return [.. _window.Display.Resolutions.Select(Plain).Append(now).Distinct().OrderBy(size => size.Width).ThenBy(size => size.Height)];
        }

        static Resolution Plain(Resolution size) => size with { RefreshRate = 0 };
    }

    private void AddAccessibility(SettingsSection page)
    {
        page.Offer("accessibility.textScale", () => this.ChoiceRow("accessibility.textScale", "Text size",
            () => [.. Scales().Select(scale => FormattableString.Invariant($"{scale * 100:0} %"))],
            () => Scales().IndexOf(_options.TextScale), index => _options.TextScale = Scales()[index], () => _options.TextScale = _options.Defaults.TextScale));
        page.Offer("accessibility.highContrast", () => this.ToggleRow("accessibility.highContrast", "High-contrast interface",
            () => _options.HighContrast, on => _options.HighContrast = on, () => _options.HighContrast = _options.Defaults.HighContrast));
        page.Offer("accessibility.colorFilter", () => Hinted(this.ChoiceRow("accessibility.colorFilter", "Colour filter",
            () => ["Off", "Protanopia (little red)", "Deuteranopia (little green)", "Tritanopia (little blue)"],
            () => (int)_options.ColorFilter, index => _options.ColorFilter = (ColorFilter)index, () => _options.ColorFilter = _options.Defaults.ColorFilter),
            "Shifts colours that are hard to tell apart"));
        page.Offer("accessibility.colorFilterStrength", () =>
        {
            var row = Percent("accessibility.colorFilterStrength", "Colour filter strength", () => _options.ColorFilterStrength,
                value => _options.ColorFilterStrength = value, () => _options.ColorFilterStrength = _options.Defaults.ColorFilterStrength);
            row.Unavailable = () => _options.ColorFilter == ColorFilter.None ? "Choose a colour filter first" : null;
            return row;
        });
        page.Offer("accessibility.cameraShake", () => Percent("accessibility.cameraShake", "Camera shake", () => _options.CameraShake,
            value => _options.CameraShake = value, () => _options.CameraShake = _options.Defaults.CameraShake));
        page.Offer("accessibility.motionBlur", () =>
        {
            var row = Percent("accessibility.motionBlur", "Motion blur", () => _options.MotionBlur,
                value => _options.MotionBlur = value, () => _options.MotionBlur = _options.Defaults.MotionBlur);
            if (_browser) row.Unavailable = () => "The browser player draws no motion blur";
            return row;
        });

        List<float> Scales() => TextScales.Contains(_options.TextScale) ? [.. TextScales] : [.. TextScales.Append(_options.TextScale).Order()];
    }

    private SettingsRow<float> Percent(string key, string label, Func<float> get, Action<float> set, Action? reset)
    {
        var row = this.SliderRow(key, label, 0, 1, 0.05f, get, set, reset);
        row.Format = static value => $"{MathF.Round(value * 100):0} %";
        return row;
    }

    private SettingsRow<float> Sensitivity(string key, string label, Func<float> get, Action<float> set, Action reset)
    {
        var row = this.SliderRow(key, label, PlayerOptionSettings.MinSensitivity, 3, 0.1f, () => MathF.Min(get(), 3), set, reset);
        row.Format = static value => FormattableString.Invariant($"{value:0.0}");
        return row;
    }

    private static SettingsRow Hinted(SettingsRow row, string hint)
    {
        row.Hint = hint;
        return row;
    }

    /// <summary>Gives every bus and every action of the game its row, before the menu shows them.</summary>
    internal void FollowGame()
    {
        if (_sections.Find(section => section.Name == Audio) is { } audio)
        {
            var keys = new List<string>();
            foreach (var bus in _mixer?.Buses ?? [])
            {
                var (key, name) = (BusPrefix + bus.Name, bus.Name);
                keys.Add(key);
                audio.Offer(key, () => Percent(key, name, () => MathF.Min(_mixer!.Find(name)?.UserVolume ?? 1, 1), value =>
                {
                    if (_mixer!.Find(name) is { } found) found.UserVolume = value;
                }, () =>
                {
                    if (_mixer!.Find(name) is { } found) found.UserVolume = 1;
                }));
            }
            audio.Keep(BusPrefix, keys);
        }
        if (_sections.Find(section => section.Name == Controls) is { } controls) FollowActions(controls);
        if (_sections.Find(section => section.Name == Display) is { } display) Show(display, "display.language", _localization.Languages.Count > 1);
    }

    /// <summary>Shows a row while it applies to something. One the game hid stays hidden.</summary>
    private void Show(SettingsSection page, string key, bool wanted)
    {
        if (page.Row(key) is not { } row) return;
        if (!wanted && row.Visible) _unneeded.Add(key);
        else if (!wanted || !_unneeded.Remove(key)) return;
        row.Visible = wanted;
    }

    private void FollowActions(SettingsSection controls)
    {
        var sets = _input.Map.Sets.Where(set => !HiddenActions.Contains(set.Name));
        var actions = sets.SelectMany(set => set.Actions).Where(action => !HiddenActions.Contains(action.Name)).ToList();
        Show(controls, "controls.mouseSensitivity", actions.Any(action => action.Role == InputActionRole.Look));
        Show(controls, "controls.gamepadSensitivity", actions.Any(action => action.Role == InputActionRole.Look));
        Show(controls, "controls.invertY", actions.Any(action => action is { Role: InputActionRole.Look, Type: InputActionType.Vector }));
        Show(controls, "controls.toggleHolds", actions.Any(action => action.Role == InputActionRole.Hold));

        var keys = new List<string>();
        if (actions.Count > 0) Offer(BindingPrefix + "heading", () => new BindingHeading(this, BindingPrefix + "heading"));
        foreach (var action in actions)
        {
            var bindings = _input.Action(action.Name).Bindings;
            if (action.Type == InputActionType.Button || bindings.Any(binding => !binding.IsComposite)) Bind(action, null);
            foreach (var part in InputActionMap.Parts(action.Type))
                // A part whose control went to another action keeps its row.
                if (bindings.Concat(action.Bindings).Any(binding => !string.IsNullOrEmpty(binding.Part(part)))) Bind(action, part);
        }
        controls.Keep(BindingPrefix, keys);

        void Bind(InputActionSettings action, string? part)
        {
            var key = BindingPrefix + (part is null ? action.Name : $"{action.Name}.{part}");
            Offer(key, () => new BindingRow(this, key, action.Name, part));
        }

        void Offer(string key, Func<SettingsRow> make)
        {
            keys.Add(key);
            controls.Offer(key, make);
        }
    }

    /// <summary>Rows hidden because they apply to nothing the game has.</summary>
    private readonly HashSet<string> _unneeded = [];

    // Bindings

    /// <summary>The names of the two columns of controls.</summary>
    private sealed class BindingHeading(SettingsMenu menu, string key) : SettingsRow(menu, key, "")
    {
        internal override Widget Build()
        {
            var columns = new BindingColumns();
            columns.Add(new Label(menu.Words.KeyboardAndMouse) { Style = LabelStyle.Muted, VerticalAlign = Align.Center });
            columns.Add(new Label(menu.Words.Gamepad) { Style = LabelStyle.Muted, VerticalAlign = Align.Center });
            return columns;
        }
    }

    /// <summary>The controls of an action, or of one part of its composites, per device. Pressing one listens for another.</summary>
    private sealed class BindingRow : SettingsRow
    {
        private readonly SettingsMenu _menu;
        private readonly string _action;
        private readonly string? _part;
        private readonly List<(Button Button, int Binding)> _buttons = [];
        private int[] _shape = [];

        internal BindingRow(SettingsMenu menu, string key, string action, string? part)
            : base(menu, key, part is null ? action : $"{action}: {part}") => (_menu, _action, _part) = (menu, action, part);

        private List<(int Binding, string? Path)> Slots(InputDeviceKind device)
        {
            var action = _menu._input.Action(_action);
            var authored = _menu._input.Map.Sets.SelectMany(set => set.Actions).First(candidate => candidate.Name == _action).Bindings;
            var slots = new List<(int, string?)>();
            for (var index = 0; index < action.Bindings.Count; index++)
            {
                var path = action.Bindings[index].Part(_part);
                if (On(path)) slots.Add((index, path));
                // Its control went to another action.
                else if (string.IsNullOrEmpty(path) && index < authored.Length && On(authored[index].Part(_part))) slots.Add((index, null));
            }
            // A new binding needs a control of the whole action. The keyboard has none for a direction.
            if (slots.Count == 0 && _part is null && (action.Type == InputActionType.Button || device == InputDeviceKind.Gamepad)) slots.Add((action.Bindings.Count, null));
            return slots;

            bool On(string? path) => !string.IsNullOrEmpty(path) && InputControl.TryParse(path, out var control) && control.Device == device;
        }

        internal override Widget Build()
        {
            _buttons.Clear();
            var columns = new BindingColumns();
            var (keyboard, pad) = (Slots(InputDeviceKind.KeyboardMouse), Slots(InputDeviceKind.Gamepad));
            columns.Add(Column(keyboard, InputDeviceKind.KeyboardMouse));
            columns.Add(Column(pad, InputDeviceKind.Gamepad));
            _shape = [.. keyboard.Select(slot => slot.Binding), -1, .. pad.Select(slot => slot.Binding)];
            return columns;
        }

        private Stack Column(List<(int Binding, string? Path)> slots, InputDeviceKind device)
        {
            var column = new Stack { Spacing = 4, VerticalAlign = Align.Center };
            foreach (var (binding, path) in slots)
            {
                var button = column.Add(new Button(_menu.NameOf(path)));
                button.Clicked += () => _menu.Listen(_action, binding, _part, device);
                // The movement of the mouse is not something to press.
                button.Enabled = path is null || InputControl.Parse(path).CanListen;
                _buttons.Add((button, binding));
            }
            return column;
        }

        internal override bool Refresh()
        {
            if (_menu._input.Find(_action) is null) return true;
            var (keyboard, pad) = (Slots(InputDeviceKind.KeyboardMouse), Slots(InputDeviceKind.Gamepad));
            int[] shape = [.. keyboard.Select(slot => slot.Binding), -1, .. pad.Select(slot => slot.Binding)];
            if (!shape.SequenceEqual(_shape)) return false;
            var paths = keyboard.Concat(pad).ToList();
            for (var index = 0; index < _buttons.Count; index++) _buttons[index].Button.Text = _menu.NameOf(paths[index].Path);
            return true;
        }

        public override void Reset()
        {
            if (_menu._input.Find(_action) is not null) _menu._input.ResetBindings(_action);
        }
    }

    /// <summary>Two children side by side, each half as wide.</summary>
    private sealed class BindingColumns : Container
    {
        private const float Gap = 8;

        protected override System.Numerics.Vector2 MeasureCore(Gui gui, System.Numerics.Vector2 available)
        {
            var half = available with { X = MathF.Max(0, (available.X - Gap) / 2) };
            var height = 0f;
            foreach (var child in Children) height = MathF.Max(height, child.Measure(gui, half).Y);
            return available with { Y = height };
        }

        protected override void ArrangeCore(Rect bounds)
        {
            var half = MathF.Max(0, (bounds.Width - Gap) / 2);
            for (var index = 0; index < Children.Count; index++)
                Children[index].Arrange(new(bounds.X + index * (half + Gap), bounds.Y, half, bounds.Height));
        }
    }

    private string NameOf(string? path) => string.IsNullOrEmpty(path) ? "-"
        : InputControl.Parse(path).DisplayName(_input.Gamepads.FirstOrDefault()?.Family ?? GamepadFamily.Generic);

    /// <summary>Asks for the next key or gamepad control and binds it.</summary>
    private void Listen(string action, int binding, string? part, InputDeviceKind device)
    {
        var name = part is null ? action : $"{action}: {part}";
        var rebind = _input.Rebind(action, binding, part, device, timeout: RebindSeconds);
        var prompt = new Dialog(string.Format(device == InputDeviceKind.Gamepad ? Words.PressPad : Words.PressKey, name)) { CloseOnCancel = false };
        prompt.Body.Add(new Countdown(rebind, Words.Waiting));
        // Closed from outside, such as by the end of the game.
        prompt.Closed += rebind.Cancel;
        rebind.Completed += _ =>
        {
            _gui!.CloseModal(prompt);
            Refresh();
            if (rebind.State == InputRebindState.Bound && rebind.Conflicts.Count > 0) AskAboutConflict(rebind);
        };
        _gui!.ShowModal(prompt);
    }

    private void AskAboutConflict(InputRebind rebind)
    {
        var others = string.Join(", ", rebind.Conflicts.Select(other => other.Part is null ? other.Action : $"{other.Action}: {other.Part}").Distinct());
        var question = new Dialog(string.Format(Words.Conflict, NameOf(rebind.Path), others));
        question.Buttons.Add(new Button(Words.Swap, () => Answer(() => Swap(rebind))) { Primary = true });
        question.Buttons.Add(new Button(Words.KeepBoth, () => Answer(null)));
        question.Buttons.Add(new Button(Words.Undo, () => Answer(rebind.Undo)));
        var answered = false;
        // Escape or a gamepad's B declines, as the last button does.
        question.Closed += () =>
        {
            if (!answered) rebind.Undo();
            Refresh();
        };
        _gui!.ShowModal(question);

        void Answer(Action? change)
        {
            answered = true;
            change?.Invoke();
            _gui!.CloseModal(question);
        }
    }

    /// <summary>Gives the control's other place what the action had before, and takes it from any further ones.</summary>
    private void Swap(InputRebind rebind)
    {
        var first = rebind.Conflicts[0];
        // From the last binding down, since taking the control from an added one removes it.
        foreach (var other in rebind.Conflicts.OrderByDescending(other => other.Binding))
        {
            var path = other == first && !string.IsNullOrEmpty(rebind.Previous) ? rebind.Previous : null;
            try { _input.Bind(other.Action, other.Binding, path, other.Part); }
            catch (ArgumentException) { _input.Bind(other.Action, other.Binding, null, other.Part); } // It does not suit that action.
        }
    }

    private sealed class Countdown(InputRebind rebind, string text) : Label
    {
        protected internal override void Draw(Gui gui, IGuiCanvas canvas)
        {
            Text = string.Format(text, MathF.Ceiling(MathF.Max(0, rebind.SecondsLeft)));
            base.Draw(gui, canvas);
        }
    }
}
