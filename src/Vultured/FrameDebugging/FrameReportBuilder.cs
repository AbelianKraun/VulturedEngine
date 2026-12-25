namespace Vultured;

/// <summary>
/// Names a draw by the pass it is in and its place there, which stays the same in the next frame when an earlier pass
/// draws more or less.
/// </summary>
/// <param name="Pass">The name of the innermost pass.</param>
/// <param name="Occurrence">How many passes of that name began before it.</param>
/// <param name="Draw">Its place among the pass's own draws.</param>
internal readonly record struct FrameDrawKey(string Pass, int Occurrence, int Draw);

/// <summary>Puts the passes and draws together that a renderer reports in the order it records them.</summary>
internal sealed class FrameReportBuilder
{
    private sealed record Open(FramePass Pass, int Id, int Occurrence)
    {
        /// <summary>Made by a draw outside every pass. The next pass, or a draw with another name, ends it.</summary>
        public bool Implicit { get; init; }
    }

    private readonly List<FramePass> _roots = [];
    private readonly List<FramePass> _passes = [];
    private readonly Stack<Open> _open = new();
    private readonly Dictionary<string, int> _occurrences = new(StringComparer.Ordinal);
    private int _draws;

    /// <summary>Starts a pass inside the one that is open and returns its number.</summary>
    public int BeginPass(string name)
    {
        CloseImplicit();
        return Push(name, isImplicit: false);
    }

    /// <summary>Ends a pass and any left open inside it. Nothing when it ended already.</summary>
    public void EndPass(int id)
    {
        if (_open.All(open => open.Id != id)) return;
        while (_open.Pop().Id != id) { }
    }

    /// <summary>Adds a draw to the open pass, or to one named <paramref name="fallback"/> when none is open.</summary>
    public FrameDrawKey Add(FrameDraw draw, string fallback)
    {
        if (_open.TryPeek(out var top) && top.Implicit && top.Pass.Name != fallback) CloseImplicit();
        if (_open.Count == 0) Push(fallback, isImplicit: true);
        var (pass, _, occurrence) = _open.Peek();
        // The mips of a picture are a copy each; they read as one step.
        if (draw.Kind == FrameDrawKind.Copy && pass.Draws.Count > 0 && pass.Draws[^1] is { Kind: FrameDrawKind.Copy } last && last.Pipeline == draw.Pipeline)
            pass.ReplaceLast(last with { Instances = last.Instances + draw.Instances });
        else pass.Add(draw with { Index = _draws++ });
        return new(pass.Name, occurrence, pass.Draws.Count - 1);
    }

    public void SetTime(int id, float ms) => _passes[id].GpuMs = ms;

    public FrameReport Build(int width, int height) => new(_roots, width, height);

    /// <summary>The key that <see cref="Add"/> returned for a draw of a finished report.</summary>
    public static FrameDrawKey? KeyOf(FrameReport report, int draw)
    {
        var occurrences = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var pass in report.AllPasses)
        {
            var occurrence = occurrences.GetValueOrDefault(pass.Name);
            occurrences[pass.Name] = occurrence + 1;
            for (var index = 0; index < pass.Draws.Count; index++)
                if (pass.Draws[index].Index == draw) return new(pass.Name, occurrence, index);
        }
        return null;
    }

    private int Push(string name, bool isImplicit)
    {
        var pass = new FramePass(name);
        if (_open.TryPeek(out var parent)) parent.Pass.Add(pass);
        else _roots.Add(pass);
        var occurrence = _occurrences.GetValueOrDefault(name);
        _occurrences[name] = occurrence + 1;
        _open.Push(new(pass, _passes.Count, occurrence) { Implicit = isImplicit });
        _passes.Add(pass);
        return _passes.Count - 1;
    }

    private void CloseImplicit()
    {
        if (_open.TryPeek(out var top) && top.Implicit) _open.Pop();
    }
}
