using System.Numerics;
using Silk.NET.Input;
using Vultured.Ui;
using Button = Vultured.Ui.Button;

namespace Vultured;

/// <summary>The fixed words of the <see cref="SettingsMenu"/>, for a game without string tables. A table translates them with
/// the keys <c>settings.title</c>, <c>settings.reset</c> and so on, a page with <c>settings.section.Display</c>, a row with
/// <c>settings.display.vsync</c>, its hint with <c>.hint</c> after that, and the choices of a list with <c>.0</c>, <c>.1</c>
/// and so on.</summary>
public sealed record SettingsMenuText
{
    public string Title { get; init; } = "Settings";
    public string Reset { get; init; } = "Reset page";
    public string Close { get; init; } = "Close";
    public string KeyboardAndMouse { get; init; } = "Keyboard and mouse";
    public string Gamepad { get; init; } = "Gamepad";
    /// <summary>{0} is the action.</summary>
    public string PressKey { get; init; } = "Press a key or mouse button for {0}";
    /// <summary>{0} is the action.</summary>
    public string PressPad { get; init; } = "Press a gamepad control for {0}";
    /// <summary>{0} is the time left in seconds.</summary>
    public string Waiting { get; init; } = "Esc cancels. {0}";
    /// <summary>{0} is the control, {1} the actions that use it.</summary>
    public string Conflict { get; init; } = "{0} is already used for {1}.";
    public string Swap { get; init; } = "Swap them";
    public string KeepBoth { get; init; } = "Use it for both";
    public string Undo { get; init; } = "Cancel";
}

/// <summary>
/// A ready-made settings screen, as <c>App.SettingsMenu</c>: <c>App.SettingsMenu.Open()</c> shows it over the game, with pages for
/// the display, the buses of the mixer, the bindings of the input actions and accessibility. What the player changes
/// applies at once and is kept in <see cref="AppServices.Settings"/>. A game adds rows and pages with <see cref="Section"/>,
/// reads them with <see cref="Get"/>, and restyles the screen through <see cref="Gui.Theme"/> and <see cref="Built"/>.
/// </summary>
public sealed partial class SettingsMenu
{
    /// <summary>The section of the player's settings with the values of the rows a game adds.</summary>
    internal const string SettingsKey = "vultured.menu";
    public const string Display = "Display", Audio = "Audio", Controls = "Controls", Accessibility = "Accessibility", Language = "Language";
    private const float RebindSeconds = 10;

    private readonly Gui? _gui;
    private readonly PlayerOptions _options;
    private readonly GameWindow _window;
    private readonly AudioMixer? _mixer;
    private readonly InputActions _input;
    private readonly Localization _localization;
    private readonly Func<SaveSection>? _settings;
    private readonly SaveSection _unsaved = new([]);
    private readonly bool _browser;
    private readonly List<SettingsSection> _sections = [];
    private readonly ScriptEvent<Dialog> _built = new();
    private readonly ScriptEvent<bool> _openChanged = new();
    private Dialog? _dialog;
    /// <summary>The menu's own buttons. A handler of <see cref="Built"/> may have taken them out.</summary>
    private Button? _reset, _close;
    private SettingsSection? _shown;
    private Stack? _tabs;
    private Stack? _page;
    private ScrollView? _scroll;
    private CursorMode? _cursor;
    private bool _refreshing;

    /// <param name="gui">Where it shows; null for a host without one, whose menu only keeps values.</param>
    /// <param name="settings">Where the values of the game's own rows are kept. Without it they last as long as the menu.</param>
    internal SettingsMenu(Gui? gui, PlayerOptions options, GameWindow window, AudioMixer? mixer, InputActions input,
        Func<SaveSection>? settings = null, bool browser = false, Localization? localization = null)
    {
        (_gui, _options, _window, _mixer, _input, _settings, _browser) = (gui, options, window, mixer, input, settings, browser);
        _localization = localization ?? new();
        AddOwnSections();
        // A resized window, a script and another menu change values too.
        options.Changed += OptionsChanged;
        window.Changed += WindowChanged;
        _localization.Changed += LanguageChanged;
    }

    /// <summary>Another menu over the same options, on the GUI of a <see cref="WorldCanvas"/>.</summary>
    internal SettingsMenu On(Gui gui)
    {
        var menu = new SettingsMenu(gui, _options, _window, _mixer, _input, _settings, _browser, _localization) { Text = Text, KeepsCursor = true };
        menu.HiddenActions.UnionWith(HiddenActions);
        return menu;
    }

    /// <summary>Leaves the mouse cursor as it is, also while the menu is open.</summary>
    private bool KeepsCursor { get; init; }

    private void OptionsChanged(PlayerOptions options) => Refresh();
    private void WindowChanged(GameWindow window) => Refresh();

    private void LanguageChanged(Localization texts)
    {
        if (_dialog is null) return;
        var words = Words;
        (_dialog.Title.Text, _reset!.Text, _close!.Text) = (words.Title, words.Reset, words.Close);
        Rebuild();
    }

    /// <summary>The text of the string tables under <c>settings.</c> and <paramref name="key"/>, or the menu's own.</summary>
    private string Translate(string key, string own) => _localization.Has("settings." + key) ? _localization.Text("settings." + key) : own;

    /// <summary><see cref="Text"/> in the language of the game.</summary>
    private SettingsMenuText Words => new()
    {
        Title = Translate("title", Text.Title), Reset = Translate("reset", Text.Reset), Close = Translate("close", Text.Close),
        KeyboardAndMouse = Translate("keyboardAndMouse", Text.KeyboardAndMouse), Gamepad = Translate("gamepad", Text.Gamepad),
        PressKey = Translate("pressKey", Text.PressKey), PressPad = Translate("pressPad", Text.PressPad), Waiting = Translate("waiting", Text.Waiting),
        Conflict = Translate("conflict", Text.Conflict), Swap = Translate("swap", Text.Swap), KeepBoth = Translate("keepBoth", Text.KeepBoth),
        Undo = Translate("undo", Text.Undo),
    };

    /// <summary>Lets go of the options and the window, which outlive the session the menu belongs to.</summary>
    internal void Detach()
    {
        _options.Changed -= OptionsChanged;
        _window.Changed -= WindowChanged;
        _localization.Changed -= LanguageChanged;
    }

    public SettingsMenuText Text { get; set; } = new();

    /// <summary>Width and height of the page at a text scale of 1. A small window makes it smaller.</summary>
    public Vector2 PageSize { get; set; } = new(760, 440);

    /// <summary>Names of input actions, or of whole action sets, that the Controls page leaves out.</summary>
    public ISet<string> HiddenActions { get; } = new HashSet<string>(StringComparer.Ordinal);

    /// <summary>The pages, in the order of their tabs.</summary>
    public IReadOnlyList<SettingsSection> Sections => _sections;

    /// <summary>The page of that name, added at the end when there is none.</summary>
    public SettingsSection Section(string name)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        if (_sections.Find(section => section.Name == name) is { } found) return found;
        var added = new SettingsSection(this, name);
        _sections.Add(added);
        Rebuild();
        return added;
    }

    /// <summary>Takes a page out, also one the menu came with.</summary>
    public bool RemoveSection(string name)
    {
        if (_sections.RemoveAll(section => section.Name == name) == 0) return false;
        Rebuild();
        return true;
    }

    /// <summary>The row of that key on any page, or null.</summary>
    public SettingsRow? Find(string key) => _sections.Select(section => section.Find(key)).FirstOrDefault(row => row is not null);

    /// <summary>
    /// The value the player gave the row a game added under <paramref name="key"/>, or <paramref name="fallback"/>. It
    /// works in every scene, also before a script adds the row. A list has the position of its choice, an <c>int</c>.
    /// </summary>
    public T Get<T>(string key, T fallback)
    {
        var all = _settings?.Invoke() ?? _unsaved;
        // Reading must not create the section.
        return all.Has(SettingsKey) ? all.Section(SettingsKey).Get(key, fallback) : fallback;
    }

    internal void Set<T>(string key, T value) => (_settings?.Invoke() ?? _unsaved).Section(SettingsKey).Set(key, value);

    internal void Forget(string key)
    {
        var all = _settings?.Invoke() ?? _unsaved;
        if (all.Has(SettingsKey)) all.Section(SettingsKey).Remove(key);
    }

    public bool IsOpen => _dialog is not null;
    /// <summary>The page shown now, or null while the menu is closed.</summary>
    public string? Shown => IsOpen ? _shown?.Name : null;

    /// <summary>The screen has just been made, before it shows: change its background, size or widgets here. A handler that a behaviour adds goes away with it.</summary>
    public event Action<Dialog> Built { add => _built.Add(value); remove => _built.Remove(value); }

    /// <summary>The menu opened (true) or closed (false), to pause the game. A handler that a behaviour adds goes away with it.</summary>
    public event Action<bool> OpenChanged { add => _openChanged.Add(value); remove => _openChanged.Remove(value); }

    /// <summary>Shows the menu over the game, on the page <paramref name="section"/> or the one it showed last. Shows the mouse cursor until it closes.</summary>
    /// <exception cref="ArgumentException">There is no such page.</exception>
    /// <exception cref="InvalidOperationException">The scene runs without a GUI.</exception>
    public void Open(string? section = null)
    {
        if (_gui is null) throw new InvalidOperationException("The settings menu needs a GUI, which this host does not have.");
        if (section is not null)
            _shown = _sections.Find(candidate => candidate.Name == section) ?? throw new ArgumentException($"The settings menu has no page '{section}'.", nameof(section));
        if (IsOpen)
        {
            Rebuild();
            return;
        }
        if (!KeepsCursor && _input.Devices.Mouse is { } mouse && mouse.Cursor.CursorMode != CursorMode.Normal)
        {
            _cursor = mouse.Cursor.CursorMode;
            mouse.Cursor.CursorMode = CursorMode.Normal;
        }
        _dialog = new Dialog(Words.Title);
        _dialog.Closed += Closed;
        _tabs = _dialog.Body.Add(new Stack(Orientation.Horizontal));
        _scroll = _dialog.Body.Add(new SettingsPage(() => PageSize));
        _page = _scroll.Add(new Stack { Padding = new(6, 4, 14, 4) });
        _reset = _dialog.Buttons.Add(new Button(Words.Reset, () => _shown?.Reset()));
        _close = _dialog.Buttons.Add(new Button(Words.Close, Close) { Primary = true });
        Build();
        _built.Raise(_dialog);
        _gui.ShowModal(_dialog);
        if (_input.ActiveDevice == InputDeviceKind.Gamepad) _gui.SetFocus(_gui.Focused, visible: true);
        _openChanged.Raise(true);
    }

    public void Close()
    {
        if (_dialog is { } dialog) _gui!.CloseModal(dialog);
    }

    public void Toggle()
    {
        if (IsOpen) Close();
        else Open();
    }

    private void Closed()
    {
        _dialog = null;
        (_tabs, _page, _scroll, _reset, _close) = (null, null, null, null, null);
        if (_cursor is { } mode && _input.Devices.Mouse is { } mouse) mouse.Cursor.CursorMode = mode;
        _cursor = null;
        _openChanged.Raise(false);
    }

    /// <summary>Fills the tabs and the page.</summary>
    private void Build()
    {
        FollowGame();
        var visible = _sections.Where(section => section.Visible).ToList();
        if (_shown is null || !visible.Contains(_shown)) _shown = visible.FirstOrDefault();
        _tabs!.Clear();
        foreach (var section in visible)
            _tabs.Add(new Button(Translate("section." + section.Name, section.Label), () =>
            {
                if (_shown == section) return;
                _shown = section;
                _scroll!.Offset = 0;
                Rebuild();
            }) { Primary = section == _shown });
        _page!.Clear();
        foreach (var row in _shown?.Rows ?? []) _page.Add(new SettingsRowView(row, wide: row is SettingsText));
    }

    /// <summary>Makes the open menu again after its rows changed, with the focus where it was.</summary>
    internal void Rebuild()
    {
        if (_dialog is null || _gui is null) return;
        var at = _gui.Focused is { } focused ? FocusNavigation.Focusables(_dialog).IndexOf(focused) : -1;
        var ring = _gui.FocusVisible;
        Build();
        var widgets = FocusNavigation.Focusables(_dialog);
        if (at >= 0 && widgets.Count > 0) _gui.SetFocus(widgets[Math.Min(at, widgets.Count - 1)], ring);
    }

    /// <summary>Shows the values as they are now.</summary>
    internal void Refresh()
    {
        if (_page is null || _refreshing) return;
        _refreshing = true;
        var fits = true;
        foreach (var child in _page.Children) fits &= ((SettingsRowView)child).Refresh();
        _refreshing = false;
        if (!fits) Rebuild();
    }
}
