using System.Text.Json;

namespace Vultured.Player;

internal static class CookedDocument
{
    public static void WriteScene(Stream stream, Scene scene)
    {
        using var document = JsonDocument.Parse(SceneSerializer.Save(scene));
        NativeDocument.Write(stream, document.RootElement);
    }

    public static Scene ReadScene(Stream stream) => SceneDocument.ReadCooked(stream);

    public static void WriteModel(Stream stream, ImportedModel model) => NativeDocument.WriteModel(stream, model);

    public static ImportedModel ReadModel(Stream stream) => NativeDocument.ReadModel(stream);
}
