using System.Numerics;
using Vultured.Ui;

namespace Vultured;

/// <summary>A line of the <see cref="SettingsMenu"/> or the <see cref="PhotoMode"/>: a label on the left and a control on the right.</summary>
public abstract class SettingsRow
{
    private protected SettingsRow(ISettingsHost menu, string key, string label)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(key);
        (Menu, Key, Label) = (menu, key, label ?? "");
    }

    private protected ISettingsHost Menu { get; }

    /// <summary>The name of the row, unique in its section, such as <c>display.vsync</c>. A row of your own keeps its value under it.</summary>
    public string Key { get; }
    public string Label { get; set; }
    /// <summary>A second, smaller line under the label.</summary>
    public string? Hint { get; set; }
    /// <summary>A hidden row takes no space.</summary>
    public bool Visible { get; set; } = true;
    /// <summary>Gives the reason the row cannot be used now, which it shows with its control faded, or null when it can.</summary>
    public Func<string?>? Unavailable { get; set; }

    /// <summary>Puts back the value the row started with.</summary>
    public virtual void Reset() { }

    /// <summary>Makes the control. The menu calls it each time it shows the row.</summary>
    internal abstract Widget Build();
    /// <summary>Brings the control up to date. False when it needs to be built again.</summary>
    internal virtual bool Refresh() => true;

    /// <summary>A text of the row in the language of the game.</summary>
    internal string Translate(string part, string own) => Menu.Translate(Key + part, own);

    private protected void Follow() => Menu.Refresh();
}

/// <summary>A line of text, for a heading or an explanation.</summary>
public sealed class SettingsText : SettingsRow
{
    internal SettingsText(ISettingsHost menu, string key, string label) : base(menu, key, label) { }
    internal override Widget Build() => new Panel { Background = false };
}

/// <summary>A line with a button.</summary>
public sealed class SettingsButton : SettingsRow
{
    private readonly ScriptEvent<SettingsButton> _clicked = new();
    internal SettingsButton(ISettingsHost menu, string key, string label, string text) : base(menu, key, label) => Text = text;

    public string Text { get; set; }
    /// <summary>A handler that a behaviour adds goes away with it.</summary>
    public event Action<SettingsButton> Clicked { add => _clicked.Add(value); remove => _clicked.Remove(value); }

    internal override Widget Build() => new Button(Menu.Translate(Key + ".button", Text), () =>
    {
        _clicked.Raise(this);
        Follow();
    }) { HorizontalAlign = Align.Start };
}

/// <summary>A line with a value the player changes: a switch, a slider or a list.</summary>
public sealed class SettingsRow<T> : SettingsRow
{
    private readonly ScriptEvent<T> _changed = new();
    private readonly Func<T> _get;
    private readonly Action<T> _set;
    private readonly Action? _reset;
    private readonly Func<SettingsRow<T>, (Widget Widget, Action Refresh)> _build;
    private Action? _refresh;

    internal SettingsRow(ISettingsHost menu, string key, string label, Func<T> get, Action<T> set, Action? reset,
        Func<SettingsRow<T>, (Widget, Action)> build) : base(menu, key, label) =>
        (_get, _set, _reset, _build) = (get, set, reset, build);

    /// <summary>The value in effect. Setting it does what the player's change does.</summary>
    public T Value
    {
        get => _get();
        set
        {
            if (EqualityComparer<T>.Default.Equals(_get(), value)) return;
            _set(value);
            _changed.Raise(value);
            Follow();
        }
    }

    /// <summary>How a slider writes its value, such as <c>value => $"{value:P0}"</c>.</summary>
    public Func<T, string>? Format { get; set; }

    /// <summary>The value changed in the menu or through <see cref="Value"/>. A handler that a behaviour adds goes away with it.</summary>
    public event Action<T> Changed { add => _changed.Add(value); remove => _changed.Remove(value); }

    public override void Reset()
    {
        if (_reset is null) return;
        var before = _get();
        _reset();
        if (!EqualityComparer<T>.Default.Equals(before, _get())) _changed.Raise(_get());
        Follow();
    }

    internal override Widget Build()
    {
        (var widget, _refresh) = _build(this);
        return widget;
    }

    internal override bool Refresh()
    {
        _refresh?.Invoke();
        return true;
    }
}

/// <summary>A page of the <see cref="SettingsMenu"/> or the <see cref="PhotoMode"/>, with a tab of its own.</summary>
public sealed class SettingsSection
{
    private readonly ISettingsHost _menu;
    private readonly List<SettingsRow> _rows = [];
    /// <summary>Rows the game took out, which the menu must not put back when it follows the mixer and the actions.</summary>
    private readonly HashSet<string> _removed = new(StringComparer.Ordinal);

    internal SettingsSection(ISettingsHost menu, string name) => (_menu, Name, Label) = (menu, name, name);

    public string Name { get; }
    /// <summary>The text of the tab, the name at first.</summary>
    public string Label { get; set; }
    public bool Visible { get; set; } = true;
    public IReadOnlyList<SettingsRow> Rows => _rows;
    /// <summary>What <see cref="Reset"/> does besides resetting each row.</summary>
    internal Action? Resetting { get; init; }

    /// <summary>The row, or null.</summary>
    public SettingsRow? Find(string key)
    {
        _menu.FollowGame();
        return Row(key);
    }

    internal SettingsRow? Row(string key) => _rows.Find(row => row.Key == key);

    /// <summary>Takes a row out for good, also one the menu came with.</summary>
    public bool Remove(string key)
    {
        _removed.Add(key);
        var removed = _rows.RemoveAll(row => row.Key == key) > 0;
        if (removed) _menu.Rebuild();
        return removed;
    }

    /// <summary>Puts back the values every row started with.</summary>
    public void Reset()
    {
        Resetting?.Invoke();
        foreach (var row in _rows.ToArray()) row.Reset();
        _menu.Refresh();
    }

    // Rows of the game. They stay for the whole session, and adding a key again replaces its row and keeps the value.

    /// <summary>Adds a switch, or replaces the row of that key. The value is kept in the player's settings.</summary>
    /// <param name="value">What it shows until the player changes it.</param>
    public SettingsRow<bool> AddToggle(string key, string label, bool value = false) =>
        Add(_menu.ToggleRow(key, label, () => _menu.Get(key, value), on => _menu.Set(key, on), () => _menu.Forget(key)));

    /// <summary>Adds a slider. Otherwise as <see cref="AddToggle"/>.</summary>
    /// <param name="step">Values snap to multiples of it above <paramref name="min"/>; 0 is continuous.</param>
    public SettingsRow<float> AddSlider(string key, string label, float min, float max, float value, float step = 0)
    {
        if (!(min < max) || !float.IsFinite(max - min)) throw new ArgumentException("A slider needs a minimum below its maximum.");
        return Add(_menu.SliderRow(key, label, min, max, step, () => Math.Clamp(_menu.Get(key, value), min, max), chosen => _menu.Set(key, chosen), () => _menu.Forget(key)));
    }

    /// <summary>Adds a list to choose from. The value is the position of the choice. Otherwise as <see cref="AddToggle"/>.</summary>
    public SettingsRow<int> AddChoice(string key, string label, IReadOnlyList<string> options, int value = 0)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (value < 0 || value >= options.Count) throw new ArgumentOutOfRangeException(nameof(value), value, "The value must be the position of an option.");
        return Add(_menu.ChoiceRow(key, label, () => options, () => _menu.Get(key, value) is var index && index >= 0 && index < options.Count ? index : value,
            index => _menu.Set(key, index), () => _menu.Forget(key)));
    }

    /// <summary>Adds a line with a button.</summary>
    public SettingsButton AddButton(string key, string label, string text, Action clicked)
    {
        ArgumentNullException.ThrowIfNull(clicked);
        var row = Add(new SettingsButton(_menu, key, label, text));
        row.Clicked += _ => clicked();
        return row;
    }

    /// <summary>Adds a line of text.</summary>
    public SettingsText AddText(string key, string text) => Add(new SettingsText(_menu, key, text));

    private TRow Add<TRow>(TRow row) where TRow : SettingsRow
    {
        _removed.Remove(row.Key);
        Place(row);
        _menu.Rebuild();
        return row;
    }

    private void Place(SettingsRow row)
    {
        var index = _rows.FindIndex(other => other.Key == row.Key);
        if (index >= 0) _rows[index] = row;
        else _rows.Add(row);
    }

    /// <summary>Adds a row of the menu itself, unless it is there or the game took it out.</summary>
    internal void Offer(string key, Func<SettingsRow> make)
    {
        if (!_removed.Contains(key) && Row(key) is null) Place(make());
    }

    /// <summary>Drops the rows of the menu itself that start with <paramref name="prefix"/> and are not in <paramref name="keys"/>, and puts the others in that order.</summary>
    internal void Keep(string prefix, List<string> keys)
    {
        _rows.RemoveAll(row => row.Key.StartsWith(prefix, StringComparison.Ordinal) && !keys.Contains(row.Key));
        var own = _rows.Where(row => row.Key.StartsWith(prefix, StringComparison.Ordinal)).OrderBy(row => keys.IndexOf(row.Key)).ToArray();
        for (int index = 0, next = 0; index < _rows.Count; index++)
            if (_rows[index].Key.StartsWith(prefix, StringComparison.Ordinal)) _rows[index] = own[next++];
    }
}

/// <summary>Label and control side by side, the control taking a little more than half.</summary>
internal sealed class SettingsRowView : Container
{
    private const float LabelShare = 0.42f;
    private readonly bool _wide;

    /// <param name="wide">Gives the label the whole width.</param>
    public SettingsRowView(SettingsRow row, bool wide)
    {
        (Row, _wide) = (row, wide);
        var text = Add(new Stack { Spacing = 0, VerticalAlign = Align.Center });
        _label = text.Add(new Label { Wrap = true });
        _hint = text.Add(new Label { Wrap = true, Style = LabelStyle.Muted, FontSize = 13 });
        Control = Add(row.Build());
        Refresh();
    }

    private readonly Label _label, _hint;
    public SettingsRow Row { get; }
    public Widget Control { get; }

    /// <summary>False when the row needs a new control.</summary>
    public bool Refresh()
    {
        var reason = Row.Unavailable?.Invoke();
        (_label.Text, _hint.Text) = (Row.Translate("", Row.Label), reason ?? Row.Translate(".hint", Row.Hint ?? ""));
        _hint.Visible = _hint.Text.Length > 0;
        Visible = Row.Visible;
        Control.Enabled = reason is null;
        return Row.Refresh();
    }

    protected override Vector2 MeasureCore(Gui gui, Vector2 available)
    {
        var share = _wide ? 1 : LabelShare;
        var text = Children[0].Measure(gui, available with { X = available.X * share });
        var control = _wide ? Vector2.Zero : Control.Measure(gui, available with { X = available.X * (1 - share) });
        return new(available.X, MathF.Max(MathF.Max(text.Y, control.Y), gui.ActiveTheme.ControlHeight));
    }

    protected override void ArrangeCore(Rect bounds)
    {
        var split = bounds.Width * (_wide ? 1 : LabelShare);
        Children[0].Arrange(bounds with { Width = split - 8 });
        if (!_wide) Control.Arrange(new(bounds.X + split, bounds.Y, bounds.Width - split, bounds.Height));
    }
}
