using System.Numerics;
using Vultured.Animation;
using Vultured.Ui;

namespace Vultured;

public sealed partial class SceneRuntime
{
    private readonly Dictionary<Node, Widget> _widgets = [];

    private void AddWidget(Node node, UiWidgetSettings value, SceneRuntimeResources assets)
    {
        var widget = CreateWidget(node, value, key => ResolveTexture(key, assets));
        AttachWidget(node, widget, _application.Gui.Root, _widgets);
    }

    internal static Widget CreateWidget(Node node, UiWidgetSettings value, Func<string, Texture?> resolve)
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
            _ => throw new ArgumentOutOfRangeException(nameof(value.Kind)),
        };
        widget.Width = value.Width > 0 ? value.Width : float.NaN;
        widget.Height = value.Height > 0 ? value.Height : float.NaN;
        widget.Margin = Thickness(value.Margin);
        widget.Grow = value.Grow;
        widget.HorizontalAlign = value.Horizontal;
        widget.VerticalAlign = value.Vertical;
        widget.Enabled = value.Enabled;
        widget.Visible = Visible(node);
        widget.Tooltip = value.Tooltip;
        return widget;

        static Thickness Thickness(Vector4 v) => new(v.X, v.Y, v.Z, v.W);
    }

    internal static void AttachWidget(Node node, Widget widget, Container root, Dictionary<Node, Widget> widgets)
    {
        var container = root;
        for (var parent = node.Parent; parent is not null; parent = parent.Parent)
            if (widgets.TryGetValue(parent, out var ancestor) && ancestor is Container group)
            {
                container = group;
                break;
            }
        container.Add(widget);
        widgets.Add(node, widget);
    }

    private void AddTween(Node node, TweenSettings value)
    {
        var ease = value.Curve.Length > 0 ? new AnimationCurve(value.Curve).AsEasing() : Easing.Get(value.Ease);
        if (value.Target == TweenTarget.Rotation)
        {
            var angles = value.To * (MathF.PI / 180);
            var rotation = Quaternion.CreateFromYawPitchRoll(angles.Y, angles.X, angles.Z);
            Run(node.TweenRotation(rotation, value.Duration));
        }
        else
        {
            var tween = value.Target == TweenTarget.Scale ? node.TweenScale(value.To, value.Duration) : node.TweenPosition(value.To, value.Duration);
            Run(tween);
        }

        void Run<T>(Tween<T> tween) =>
            _services.Tweens.Run(tween.SetDelay(value.Delay).SetEase(ease).SetRepeat(value.Repeat, value.Yoyo));
    }
}
