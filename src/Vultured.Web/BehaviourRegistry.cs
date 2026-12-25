namespace Vultured.Web;

internal static partial class BehaviourRegistry
{
    internal static Behaviour Create(string name)
    {
        Behaviour? script = null;
        CreatePublished(name, ref script);
        return script ?? throw new InvalidDataException($"Behaviour '{name}' is missing from the published player.");
    }

    static partial void CreatePublished(string name, ref Behaviour? script);

    /// <summary>A task or condition class of the project for its state machines and behaviour trees, or null.</summary>
    internal static Logic.LogicPart? CreateLogic(string name)
    {
        Logic.LogicPart? part = null;
        CreatePublishedLogic(name, ref part);
        return part;
    }

    static partial void CreatePublishedLogic(string name, ref Logic.LogicPart? part);
}
