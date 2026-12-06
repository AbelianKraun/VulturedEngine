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
}
