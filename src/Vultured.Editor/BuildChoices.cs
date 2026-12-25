namespace Vultured.Editor;

/// <summary>How the choices of the Build settings dialog follow from what is saved and typed.</summary>
internal static class BuildChoices
{
    /// <summary>The scene a build starts in: the first saved one that is still <paramref name="included"/>, else that of the project, or "" when it is not included either.</summary>
    public static string Startup(IReadOnlyList<string>? saved, IReadOnlySet<string> included, string project) =>
        saved?.FirstOrDefault(included.Contains) ?? (included.Contains(project) ? project : "");

    /// <summary>Those of <paramref name="additive"/> that the build can load beside its startup scene, the first of <paramref name="scenes"/>.</summary>
    public static string[] Additive(IReadOnlyList<string> scenes, IEnumerable<string> additive) =>
        [.. additive.Where(name => scenes.Skip(1).Contains(name, StringComparer.Ordinal))];

    /// <summary>
    /// A pixel ratio limit after an edit. Between 0, for no limit, and the least limit nothing is allowed, so a drag goes
    /// from one to the other in the direction it moves.
    /// </summary>
    public static float PixelRatio(float before, float edited)
    {
        edited = Math.Clamp(edited, 0, WebSettings.MaximumRatio);
        return edited is <= 0 or >= WebSettings.MinimumRatio ? edited : before == WebSettings.MinimumRatio ? 0 : WebSettings.MinimumRatio;
    }
}
