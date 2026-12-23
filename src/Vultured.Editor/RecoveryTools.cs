using System.Text.Json;

namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private SceneRecovery Recovery => new(project, SceneRecovery.ResolveFolder(project,
        EditorPreferences.Read(Path.Combine(project.PathOnDisk, EditorPreferences.FileName)).RecoveryFolder));

    private Operation[] RecoveryTools() =>
    [
        Sync("scene_recovery_list", "List recovery copies of unsaved scene edits. 'offered' copies come from an editor that crashed and are newer than the scene file.", true, a =>
        {
            var recovery = Recovery;
            var compare = a.Flag("compare") ?? false;
            return new
            {
                copies = recovery.List().Where(copy => a.TextOrNull("scene") is not { } scene || copy.Scene.Equals(scene, StringComparison.OrdinalIgnoreCase))
                    .Select(copy => new
                    {
                        copy = copy.Id, copy.Scene, copy.SavedAt, copy.FileSavedAt, copy.Newer, copy.Offered, copy.FileChanged,
                        openInEditor = copy.Live, copy.Error,
                        changes = compare && copy.Error is null ? recovery.Compare(copy) : null,
                    }).ToArray(),
            };
        }, [Scene(required: false), Flag("compare", "Include the nodes and settings that restoring would change.", false)]),
        Sync("scene_recovery_restore", "Write a recovery copy to its scene file and remove the copy. Picks the newest offered copy of the scene unless 'copy' is given.", false, a =>
        {
            var recovery = Recovery;
            var id = a.TextOrNull("copy");
            var scene = a.Text("scene");
            var copy = recovery.List().FirstOrDefault(copy => copy.Scene.Equals(scene, StringComparison.OrdinalIgnoreCase)
                    && (id is null ? copy.Offered : copy.Id == id))
                ?? throw new ArgumentException(id is null
                    ? $"Scene '{scene}' has no recovery copy to restore. Use scene_recovery_list to see older copies."
                    : $"Scene '{scene}' has no recovery copy '{id}'.");
            return new { copy.Scene, copy = copy.Id, copy.SavedAt, revision = recovery.Restore(copy, a.Flag("overwrite") ?? false) };
        }, [Scene(), Value("copy", "Copy ID from scene_recovery_list.", false),
            Flag("overwrite", "Replace a scene file that changed after these edits began.", false)], destructive: true),
        Sync("scene_recovery_discard", "Delete a recovery copy left by an editor that crashed.", false, a =>
        {
            var recovery = Recovery;
            var id = a.Text("copy");
            recovery.Discard(recovery.List().FirstOrDefault(copy => copy.Id == id) ?? throw new ArgumentException($"No recovery copy '{id}'."));
            return new { discarded = id };
        }, [Value("copy", "Copy ID from scene_recovery_list.")], destructive: true),
    ];
}
