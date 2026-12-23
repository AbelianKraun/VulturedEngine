namespace Vultured.Editor;

internal readonly record struct AutosaveDocument(string Name, Scene Scene, string Revision, EditHistory History);

/// <summary>Decides when the open scenes get a recovery copy, and drops the copy once a scene has no unsaved changes.</summary>
internal sealed class SceneAutosave(SceneRecovery recovery, EditorPreferences preferences)
{
    private sealed class Track(EditHistory history)
    {
        public readonly EditHistory History = history;
        /// <summary>The <see cref="EditHistory.Version"/> on disk, in the scene file or in the copy; -1 for neither.</summary>
        public long Version = -1;
        public long Edits;
        /// <summary>When the changes missing from disk began.</summary>
        public double Since;
        public bool HasCopy;
        public Task? Write;
    }

    private readonly Dictionary<string, Track> _tracks = new(StringComparer.OrdinalIgnoreCase);

    /// <param name="editing">False during Play and background jobs: nothing is written then.</param>
    /// <param name="force">Copy every unsaved change now, whatever the interval.</param>
    public void Update(double now, bool editing, IReadOnlyList<AutosaveDocument> documents, bool force = false)
    {
        if (!editing) return;
        foreach (var name in _tracks.Keys.Where(name => !documents.Any(item => item.Name.Equals(name, StringComparison.OrdinalIgnoreCase))).ToArray())
        {
            if (_tracks[name].HasCopy) recovery.Remove(name);
            _tracks.Remove(name);
        }
        foreach (var document in documents)
        {
            var history = document.History;
            var track = TrackOf(document, now);
            if (track.Write is { IsFaulted: true } failed)
            {
                Log.Error($"Could not write the recovery copy of {document.Name}: {failed.Exception!.GetBaseException().Message}");
                track.Write = null;
                track.Version = -1;
                track.Since = now;
            }
            if (!history.IsDirty)
            {
                if (track.HasCopy) recovery.Remove(document.Name);
                track.HasCopy = false;
                MarkStored(track, now);
                continue;
            }
            if (history.Version == track.Version)
            {
                track.Since = now;
                continue;
            }
            if (!preferences.Autosave) continue;
            if (!force && now - track.Since < preferences.AutosaveSeconds && history.Edits - track.Edits < preferences.AutosaveEdits) continue;
            WriteCopy(track, document, now);
        }
    }

    /// <summary>
    /// Takes over a crashed editor's copy whose edits <paramref name="document"/> now holds, and replaces it: the old one may
    /// predate the scene file, and then no editor would offer it after another crash.
    /// </summary>
    public void Adopt(RecoveryCopy copy, AutosaveDocument document, double now)
    {
        recovery.Adopt(copy);
        var track = TrackOf(document, now);
        track.HasCopy = true;
        WriteCopy(track, document, now);
    }

    /// <summary>A scene that cannot be saved keeps its previous copy and is tried again after the next interval.</summary>
    private void WriteCopy(Track track, AutosaveDocument document, double now)
    {
        MarkStored(track, now);
        try
        {
            track.Write = recovery.Write(document.Name, SceneSerializer.Save(document.Scene), document.Revision);
            track.HasCopy = true;
        }
        // Whatever is wrong with one scene must not leave the others without a copy.
        catch (Exception error) when (error is not OutOfMemoryException)
        {
            Log.Error($"Could not write the recovery copy of {document.Name}: {error.Message}");
            track.Version = -1;
        }
    }

    private Track TrackOf(AutosaveDocument document, double now)
    {
        if (_tracks.TryGetValue(document.Name, out var track) && track.History == document.History) return track;
        return _tracks[document.Name] = new(document.History) { Since = now, HasCopy = track?.HasCopy == true };
    }

    private static void MarkStored(Track track, double now) =>
        (track.Version, track.Edits, track.Since) = (track.History.Version, track.History.Edits, now);
}
