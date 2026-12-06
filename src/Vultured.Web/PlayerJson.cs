using System.Text.Json;
using System.Text.Json.Serialization;
using Vultured.Player;

namespace Vultured.Web;

[JsonSourceGenerationOptions(JsonSerializerDefaults.Web, IncludeFields = true, UseStringEnumConverter = true)]
[JsonSerializable(typeof(PlayerSettings))]
[JsonSerializable(typeof(SurfaceSettings))]
[JsonSerializable(typeof(Dictionary<Guid, string>))]
internal sealed partial class PlayerJson : JsonSerializerContext;
