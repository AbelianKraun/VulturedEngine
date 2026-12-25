namespace Vultured.Editor;

/// <summary>An image of a captured frame, as it is right after a draw.</summary>
/// <param name="Texture">False for a target of the draw, true for a texture it reads.</param>
/// <param name="Image">Its place among them.</param>
internal sealed record FrameChoice(FrameDraw Draw, bool Texture, int Image)
{
    public string Name => Texture ? Draw.Textures[Image].Name : Draw.Targets[Image].Name;

    /// <summary>
    /// Finds what a command asks for. Without <paramref name="draw"/> it is the last one of <paramref name="pass"/>, or of the
    /// frame, that wrote the target.
    /// </summary>
    public static FrameChoice Find(FrameReport report, int? draw, string? pass, string? target, string? texture)
    {
        if (target is not null && texture is not null) throw new ArgumentException("Give target or texture, not both.");
        IEnumerable<FrameDraw> draws = report.Draws;
        if (pass is not null)
        {
            var passes = report.AllPasses.Where(found => Same(found.Name, pass)).ToArray();
            if (passes.Length == 0) throw new ArgumentException($"The frame has no pass '{pass}'. It has {Names(report.AllPasses.Select(found => found.Name))}.");
            draws = passes.SelectMany(found => found.AllDraws);
        }
        if (draw is { } index)
        {
            if (index < 0 || index >= report.Draws.Count) throw new ArgumentException($"The frame has the draws 0 to {report.Draws.Count - 1}.");
            draws = [report.Draws[index]];
        }
        FrameChoice? choice = null;
        var names = new List<string>();
        foreach (var candidate in draws)
        {
            var images = texture is null ? candidate.Targets.Select(image => (Slot: image.Name, image.Name)) : candidate.Textures.Select(image => (image.Slot, image.Name));
            var asked = texture ?? target;
            var place = 0;
            foreach (var (slot, name) in images)
            {
                names.Add(name);
                if (asked is null ? place == 0 : Same(name, asked) || Same(slot, asked))
                {
                    choice = new(candidate, texture is not null, place);
                    break;
                }
                place++;
            }
        }
        return choice ?? throw new ArgumentException(names.Count == 0 ? "Nothing chosen there has an image to show."
            : $"No image there is called '{texture ?? target}'. There are {Names(names)}.");

        static bool Same(string a, string b) => a.Equals(b, StringComparison.OrdinalIgnoreCase);
        static string Names(IEnumerable<string> names) => string.Join(", ", names.Distinct());
    }

    public FrameInspection Inspection(FrameReport report, int slice, Action<FramePicture> taken, Action<string> failed) =>
        new(FrameReportBuilder.KeyOf(report, Draw.Index)!.Value, Texture ? Draw.Textures[Image].Slot : null, Image, slice, taken, failed);
}
