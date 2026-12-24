using Vultured;

namespace Scripts;

/// <summary>Something to pick up. Edit Ember.prefab.json to change every ember of the level.</summary>
public sealed class Ember : Behaviour
{
    private bool _taken;

    public override void OnTriggerEnter(Node other)
    {
        // Crates enter triggers too.
        if (_taken || App.GetBehaviour<Player>(other) is null) return;
        _taken = true;
        App.GetBehaviour<Level>(Node.Parent!)?.Collect();
        App.GetSpriteAnimator(Node)!.Play("Collect");
    }

    public override void Update(Time time)
    {
        if (_taken && App.GetSpriteAnimator(Node)!.Finished) App.Destroy(Node);
    }
}
