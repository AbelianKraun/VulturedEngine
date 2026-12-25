namespace Vultured.Editor;

/// <summary>What came of saving several documents.</summary>
internal sealed record SaveReport(IReadOnlyList<string> Saved, IReadOnlyList<string> Failures)
{
    /// <summary>Saves each document, also after one that fails.</summary>
    /// <param name="save">False when the document had nothing to save.</param>
    public static SaveReport Of(IEnumerable<string> names, Func<string, bool> save)
    {
        var (saved, failures) = (new List<string>(), new List<string>());
        foreach (var name in names)
        {
            try
            {
                if (save(name)) saved.Add(name);
            }
            catch (Exception error) when (error is not OutOfMemoryException) { failures.Add($"{EditorApp.DocumentTitle(name)} was not saved: {error.GetBaseException().Message}"); }
        }
        return new(saved, failures);
    }

    public string Summary => Saved switch
    {
        [] => "No changes to save",
        [var name] => $"Saved {name}",
        _ => $"Saved {Saved.Count} scenes",
    };

    public SaveReport ThrowIfFailed() => Failures.Count == 0 ? this : throw new IOException(string.Join(" ", Failures));
}
