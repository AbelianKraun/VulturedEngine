using System.Numerics;
using Vultured.Animation;
using Vultured.Ui;

namespace Vultured;

public sealed partial class SceneRuntime
{
    private readonly Dictionary<Node, Widget> _widgets = [];

    private void AddWidget(Node node, UiWidgetSettings value, SceneRuntimeResources assets)
    {
        SceneWidgets.Attach(node, CreateWidget(node, value, assets), _application?.Gui.Root, _widgets);
    }

    private Widget CreateWidget(Node node, UiWidgetSettings value, SceneRuntimeResources assets)
    {
        // A canvas in the world opens a menu of its own, on itself.
        var canvas = _services.WorldUi.CanvasOf(node, _scene, _services);
        var menu = canvas is null || value.Kind != WidgetKind.SettingsButton ? _services.SettingsMenu : canvas.SettingsMenu;
        return SceneWidgets.Create(node, value, key => ResolveTexture(key, assets), menu, _services.Localization);
    }

    /// <summary>The language of the game changed: the components with keys show their texts in it.</summary>
    private void ShowLanguage(Localization texts)
    {
        foreach (var (node, widget) in _widgets)
            if (node.Components?.Widget is { HasKeys: true } settings) SceneWidgets.Localize(widget, settings, key => ResolveTexture(key, _assets), texts);
        foreach (var (node, text) in _authoredTexts)
            if (node.Components?.WorldText?.TextKey is { } key) text.Text = texts.Text(key);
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

        void Run<T>(Tween<T> tween) => _authoredTweens.Add((node,
            _services.Tweens.Run(tween.SetDelay(value.Delay).SetEase(ease).SetRepeat(value.Repeat, value.Yoyo))));
    }
}
