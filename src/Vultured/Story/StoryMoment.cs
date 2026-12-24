using System.Text.Json.Nodes;

namespace Vultured;

/// <summary>What a recorder keeps of the story of a scene: the variables, the conversation, and which nodes had their say.</summary>
internal sealed record StoryMoment(JsonObject? Variables, TalkMoment? Talk, Node[] Began, Node[] Done);

/// <summary>A conversation at a moment, as <see cref="Conversation.Moment"/> gives it.</summary>
/// <param name="Texts">The version of the translations that <paramref name="Line"/> and <paramref name="Choices"/> are in.</param>
internal sealed record TalkMoment(Conversation Talk, ConversationState State, DialogueNode Node, int Next, SpokenLine? Line, IReadOnlyList<SpokenChoice> Choices,
    double Shown, double Age, (DialogueLine Line, string Shot)? Shot, int Texts);
