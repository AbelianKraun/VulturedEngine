using System.Numerics;
using Vultured;

namespace Scripts;

/// <summary>A lamp the player lights by walking past. After that the player comes back here instead of to the start.</summary>
public sealed class Checkpoint : Behaviour
{
    private bool _lit;

    public override void OnTriggerEnter(Node other)
    {
        if (_lit || App.GetBehaviour<Player>(other) is not { } player) return;
        _lit = true;
        var place = Node.Transform.Position;
        player.SetStart(new Vector2(place.X, place.Y + 0.1f));
        App.GetSpriteAnimator(Node)!.Play("Lit");
        // The light is a child of the lamp, switched off in the scene.
        foreach (var child in Node.Children) App.GetBehaviour<Flicker>(child)?.TurnOn();
    }
}
