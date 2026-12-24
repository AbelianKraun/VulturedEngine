using Vultured;

namespace Scripts;

/// <summary>The beacon at the end. Reaching it lights the fire and completes the level.</summary>
public sealed class Goal : Behaviour
{
    [Tooltip("The node with the Level script.")]
    public Node? Level;

    public override void OnTriggerEnter(Node other)
    {
        if (Level is null || App.GetBehaviour<Player>(other) is not { } player || App.GetBehaviour<Level>(Level) is not { IsComplete: false } level) return;
        player.HasControl = false;
        App.GetSpriteAnimator(Node)!.Play("Lit");
        foreach (var child in Node.Children) App.GetBehaviour<Flicker>(child)?.TurnOn();
        level.Complete();
    }
}
