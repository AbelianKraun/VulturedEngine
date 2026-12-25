namespace Vultured.Editor;

internal static class WorkFolder
{
    /// <summary>
    /// Deletes a folder that held the files of a job. One that cannot go, such as while a virus scanner reads it, is only logged:
    /// the job has its own result or error to give.
    /// </summary>
    public static void Delete(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, recursive: true); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { Log.Warning($"Could not delete '{path}': {error.Message}"); }
    }
}
