using System.Text.Json.Nodes;

namespace Vultured;

/// <summary>Authoring information for a linked subtree. The baseline uses the asset's node IDs.</summary>
internal sealed record PrefabLink(string Asset, JsonObject Baseline, Dictionary<Guid, Guid> Ids);
