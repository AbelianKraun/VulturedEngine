namespace Vultured.Web;

/// <summary>Ripple components drop a ring every interval on their water, as <c>SceneRuntime.EmitRipples</c> does on desktop.</summary>
internal sealed class WebRipples
{
    private readonly Dictionary<Node, double> _next = [];

    internal void Forget(Node node) => _next.Remove(node);

    internal void Update(Scene scene, double total)
    {
        Emit(scene.Root);

        void Emit(Node node)
        {
            if (!node.Visible) return;
            if (node.Components?.Ripple is { } ripple && total >= _next.GetValueOrDefault(node))
            {
                var position = node.WorldMatrix.Translation;
                var water = ripple.WaterNode is { } id ? Find(id) : WaterBody.At(scene.Root, position);
                if (water is not null && ripple.Radius > 0 && float.IsFinite(ripple.Strength))
                    water.Splash(position, ripple.Radius, ripple.Strength);
                _next[node] = total + Math.Max(ripple.Interval, 0.05f);
            }
            foreach (var child in node.Children) Emit(child);
        }

        WaterBody? Find(string id) =>
            Guid.TryParse(id, out var guid) ? Scene.AuthoredNodes(scene.Root).FirstOrDefault(node => node.Id == guid)?.Runtime.Water : null;
    }
}
