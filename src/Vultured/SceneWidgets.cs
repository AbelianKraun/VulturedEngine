using System.Numerics;
using Vultured.Ui;

namespace Vultured;

/// <summary>The GUI widgets of a scene's Widget components, as the desktop and browser players and the editor build them.</summary>
internal static class SceneWidgets
{
    internal static Widget Create(Node node, UiWidgetSettings value, Func<string, Texture?> resolve, SettingsMenu? settings = null, Localization? texts = null)
    {
        var text = value.Text ?? node.Name;
        var skin = value.Skin is { } key && resolve(key) is { } texture
            ? new NineSlice(texture, Thickness(value.SkinBorders)) : null;
        var widget = value.Kind switch
        {
            WidgetKind.Panel => (Widget)new Panel { Background = value.Background, Skin = skin },
            WidgetKind.Stack => new Stack(value.Orientation) { Spacing = value.Spacing },
            WidgetKind.Grid => new Grid(value.Columns) { ColumnSpacing = value.Spacing, RowSpacing = value.Spacing },
            WidgetKind.ScrollView => new ScrollView(),
            WidgetKind.Label => new Label(text) { Style = value.LabelStyle, Wrap = value.Wrap },
            WidgetKind.Button => new Button(text) { Primary = value.Primary, Skin = skin },
            WidgetKind.Checkbox => new Checkbox(text, value.Checked),
            WidgetKind.Toggle => new Toggle(text, value.Checked),
            WidgetKind.Select => new Select(value.Options) { SelectedIndex = value.Selected, Placeholder = value.Placeholder ?? "" },
            WidgetKind.TextInput => new TextInput(value.Text ?? "") { Placeholder = value.Placeholder ?? "" },
            WidgetKind.Slider => new Slider(value.Min, value.Max, value.Value, value.Step),
            WidgetKind.Progress => new ProgressBar { Value = value.Value, Text = value.Text },
            WidgetKind.Image => new Image { Texture = value.Image is { } image ? resolve(image) : null, Tint = value.Tint },
            WidgetKind.TouchStick => new TouchStick { Control = value.Control ?? node.Name, TouchOnly = value.TouchOnly },
            WidgetKind.TouchButton => new TouchButton { Control = value.Control ?? node.Name, TouchOnly = value.TouchOnly, Text = text },
            // The editor's preview has no menu to open.
            WidgetKind.SettingsButton => new Button(value.Text ?? "Settings", settings is null ? null : () => settings.Open()) { Primary = value.Primary, Skin = skin },
            _ => throw new ArgumentOutOfRangeException(nameof(value.Kind)),
        };
        widget.Width = value.Width > 0 ? value.Width : float.NaN;
        widget.Height = value.Height > 0 ? value.Height : float.NaN;
        widget.Margin = Thickness(value.Margin);
        widget.Grow = value.Grow;
        widget.HorizontalAlign = value.Horizontal;
        widget.VerticalAlign = value.Vertical;
        widget.Enabled = value.Enabled;
        widget.Visible = node.VisibleInHierarchy;
        widget.Tooltip = value.Tooltip;
        if (texts is not null) Localize(widget, value, resolve, texts);
        return widget;

        static Thickness Thickness(Vector4 v) => new(v.X, v.Y, v.Z, v.W);
    }

    /// <summary>Gives a widget the texts and the picture of its keys in the language of the game.</summary>
    internal static void Localize(Widget widget, UiWidgetSettings value, Func<string, Texture?> resolve, Localization texts)
    {
        if (value.TextKey is { } key)
        {
            var text = texts.Text(key);
            switch (widget)
            {
                case Label label: label.Text = text; break;
                case Button button: button.Text = text; break;
                case Checkbox checkbox: checkbox.Text = text; break;
                case ProgressBar progress: progress.Text = text; break;
            }
        }
        if (value.TooltipKey is { } tooltip) widget.Tooltip = texts.Text(tooltip);
        if (value.PlaceholderKey is { } placeholder)
        {
            if (widget is TextInput input) input.Placeholder = texts.Text(placeholder);
            else if (widget is Select select) select.Placeholder = texts.Text(placeholder);
        }
        if (value.ImageKey is { } picture && widget is Image image && texts.FindAsset(picture) is { } asset) image.Texture = resolve(asset);
    }

    /// <summary>
    /// Adds the widget to the widget of its nearest ancestor node that is a container, or to the World canvas it comes to
    /// first, else to <paramref name="root"/>, which is null for a scene without a screen. A node with both is a widget on its own canvas.
    /// </summary>
    internal static void Attach(Node node, Widget widget, Container? root, Dictionary<Node, Widget> widgets)
    {
        var container = root;
        for (var parent = node; parent is not null; parent = parent.Parent)
        {
            if (parent != node && widgets.TryGetValue(parent, out var ancestor) && ancestor is Container group)
            {
                container = group;
                break;
            }
            if (parent.Runtime.WorldCanvas is not { } canvas) continue;
            container = canvas.Gui.Root;
            break;
        }
        container?.Add(widget);
        widgets.Add(node, widget);
    }
}
