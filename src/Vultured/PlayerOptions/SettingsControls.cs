using System.Numerics;
using Vultured.Ui;

namespace Vultured;

/// <summary>A menu made of <see cref="SettingsSection"/> pages: what their rows need of it.</summary>
internal interface ISettingsHost
{
    /// <summary>Shows the values as they are now.</summary>
    void Refresh();
    /// <summary>Makes the open menu again after its rows changed.</summary>
    void Rebuild();
    /// <summary>Brings the rows up to date that stand for something of the game.</summary>
    void FollowGame();

    // The values of the rows a game adds.
    T Get<T>(string key, T fallback);
    void Set<T>(string key, T value);
    void Forget(string key);

    /// <summary>The text of a row in the language of the game, or <paramref name="own"/> when there is none.</summary>
    string Translate(string key, string own);
}

/// <summary>The controls of the rows.</summary>
internal static class SettingsControls
{
    public static SettingsRow<bool> ToggleRow(this ISettingsHost menu, string key, string label, Func<bool> get, Action<bool> set, Action? reset = null) => new(menu, key, label, get, set, reset, row =>
    {
        var toggle = new Toggle("", row.Value) { HorizontalAlign = Align.Start };
        toggle.ValueChanged += on => row.Value = on;
        return (toggle, () => toggle.Checked = row.Value);
    });

    public static SettingsRow<float> SliderRow(this ISettingsHost menu, string key, string label, float min, float max, float step, Func<float> get, Action<float> set, Action? reset = null, Func<float>? upTo = null) => new(menu, key, label, get, set, reset, row =>
    {
        var line = new Stack(Orientation.Horizontal);
        var slider = line.Add(new Slider(min, upTo?.Invoke() ?? max, row.Value, step) { Grow = 1 });
        var value = line.Add(new Label { TextAlign = TextAlign.Right, MinSize = new(56, 0), VerticalAlign = Align.Center });
        slider.ValueChanged += chosen => row.Value = chosen;
        Show();
        return (line, Show);

        void Show()
        {
            if (upTo is not null) slider.Max = upTo();
            slider.Value = row.Value;
            value.Text = row.Format?.Invoke(row.Value) ?? FormattableString.Invariant($"{row.Value:0.##}");
        }
    });

    public static SettingsRow<int> ChoiceRow(this ISettingsHost menu, string key, string label, Func<IReadOnlyList<string>> options, Func<int> get, Action<int> set, Action? reset = null) => new(menu, key, label, get, set, reset, row =>
    {
        var list = new Select();
        list.ValueChanged += index => row.Value = index;
        Show();
        return (list, Show);

        void Show()
        {
            var texts = options().Select((option, index) => menu.Translate($"{key}.{index}", option)).ToList();
            if (!list.Options.SequenceEqual(texts))
            {
                list.SelectedIndex = -1;
                list.Options.Clear();
                list.Options.AddRange(texts);
            }
            list.SelectedIndex = Math.Clamp(row.Value, -1, list.Options.Count - 1);
        }
    });
}

/// <summary>The scrolling page, as large as its menu asks and the window allows, whatever is on it.</summary>
internal sealed class SettingsPage(Func<Vector2> wanted) : ScrollView
{
    protected override Vector2 MeasureCore(Gui gui, Vector2 available)
    {
        var theme = gui.ActiveTheme;
        // Title, tabs, buttons, the space between them and a margin around the dialog.
        var rest = gui.LineHeight(theme.TitleFontSize) + theme.ControlHeight * 2 + theme.Spacing + 24 + theme.PanelPadding.Vertical + 32;
        var most = Vector2.Max(gui.ScreenSize - gui.SafeArea.Total - new Vector2(theme.PanelPadding.Horizontal + 32, rest), new(160, 80));
        var size = Vector2.Min(wanted() * gui.TextScale, most);
        base.MeasureCore(gui, size);
        return size;
    }
}
