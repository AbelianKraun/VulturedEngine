using System.Text.Json.Nodes;

namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    /// <summary>The same folder as the exported player's, so Play continues its saves and the other way round.</summary>
    public static FileSaveStorage SaveStorage(ProjectSettings settings) =>
        FileSaveStorage.ForGame(settings.Build?.Company, settings.Build?.Name ?? settings.Name);

    private Operation[] SaveTools() =>
    [
        Sync("save_game_list", "List the save slots and the player settings this project's game wrote on this computer, in Play or in an exported build.", true, _ =>
        {
            var storage = SaveStorage(project.Settings);
            return new
            {
                folder = storage.Location,
                slots = new SaveGames(storage).List().Select(save => new
                {
                    save.Slot, save.Title, save.SavedAt, playSeconds = save.PlayTime.TotalSeconds, save.Scene, save.Version, save.Error,
                }).ToArray(),
                settings = SettingsOf(storage),
            };
        }),
        Sync("save_game_read", "Read one save slot: its data and the saved state of each scene's nodes. The thumbnail is left out.", true, a =>
        {
            var slot = a.Text("slot");
            var text = new SaveGames(SaveStorage(project.Settings)).ReadText(slot) ?? throw new ArgumentException($"There is no save '{slot}'.");
            try
            {
                var save = JsonNode.Parse(text);
                (save as JsonObject)?.Remove("thumbnail");
                return new { save, text = (string?)null };
            }
            catch (System.Text.Json.JsonException) { return new { save = (JsonNode?)null, text = (string?)text }; }
        }, [Value("slot", "Slot name from save_game_list.")]),
        Sync("save_game_clear", "Delete one save slot, or every slot of this project's game when 'slot' is left out. This cannot be undone.", false, a =>
        {
            var storage = SaveStorage(project.Settings);
            var saves = new SaveGames(storage);
            return new
            {
                // Every slot goes by its file, so a stray one no game could load goes too.
                deleted = a.TextOrNull("slot") is { } slot ? saves.Delete(slot).GetAwaiter().GetResult() ? [slot] : []
                    : storage.List(SaveGames.Folder).Where(name => storage.Delete(SaveGames.Folder + name)).ToArray(),
                settingsDeleted = (a.Flag("settings") ?? false) && saves.DeleteSettings(),
            };
        }, [Value("slot", "Slot name from save_game_list.", false), Flag("settings", "Also delete the player settings.", false)], destructive: true),
    ];

    private static JsonNode? SettingsOf(FileSaveStorage storage)
    {
        try { return storage.Read("settings") is { } text ? JsonNode.Parse(text) : null; }
        catch (System.Text.Json.JsonException error) { return $"Damaged: {error.Message}"; }
    }
}
