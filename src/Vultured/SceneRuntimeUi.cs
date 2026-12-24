using System.Numerics;
using Vultured.Animation;
using Vultured.Ui;

namespace Vultured;

public sealed partial class SceneRuntime
{
    private readonly Dictionary<Node, Widget> _widgets = [];

    private void AddWidget(Node node, UiWidgetSettings value, SceneRuntimeResources assets)
    {
        // A canvas in the world opens a menu of its own, on itself.
        var canvas = _services.WorldUi.CanvasOf(node, _scene, _services);
        var menu = canvas is null || value.Kind != WidgetKind.SettingsButton ? _services.SettingsMenu : canvas.SettingsMenu;
        var widget = SceneWidgets.Create(node, value, key => ResolveTexture(key, assets), menu);
        SceneWidgets.Attach(node, widget, _application?.Gui.Root, _widgets);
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
