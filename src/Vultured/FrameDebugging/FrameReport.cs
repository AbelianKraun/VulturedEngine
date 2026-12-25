using System.Globalization;
using System.Text;

namespace Vultured;

/// <summary>What a <see cref="FrameDraw"/> asked of the graphics card.</summary>
public enum FrameDrawKind
{
    /// <summary>Triangles or lines into the targets of a render pass.</summary>
    Draw,
    /// <summary>A compute shader.</summary>
    Dispatch,
    /// <summary>One or more copies from an image to another, such as the mips of a picture.</summary>
    Copy,
}

/// <summary>An image that a draw wrote to.</summary>
/// <param name="Format">The pixel format, or empty when the renderer does not know it.</param>
/// <param name="Samples">Samples per pixel; more than 1 with multisampling.</param>
public sealed record FrameTarget(string Name, int Width, int Height, string Format = "", bool IsDepth = false, int Samples = 1);

/// <summary>An image that a draw could read.</summary>
/// <param name="Slot">Where the shader finds it, such as <c>Base colour</c> or <c>set 0, binding 13</c>.</param>
/// <param name="MissingLevels">How many of its larger mip levels are not in memory while it streams; 0 when it is whole.</param>
public sealed record FrameTexture(string Slot, string Name, int Width, int Height, string Format = "", int MissingLevels = 0);

/// <summary>The fixed state of the pipeline a draw used.</summary>
/// <param name="Shaders">The shader files.</param>
/// <param name="Blend">How its colour joins what the target holds: Opaque, Alpha, Additive or WeightedTransparency.</param>
/// <param name="DepthTest">The comparison with the depth target, or None.</param>
/// <param name="Cull">The faces it leaves out: None, Front or Back.</param>
/// <param name="Topology">What its vertices make, such as TriangleList.</param>
public sealed record FrameDrawState(string Shaders, string Blend, string DepthTest, bool DepthWrite, string Cull, string Topology, bool Wireframe = false);

/// <summary>One draw call, compute dispatch or copy of a frame.</summary>
public sealed record FrameDraw
{
    /// <summary>Its place in the whole frame, from 0.</summary>
    public int Index { get; internal init; }
    public FrameDrawKind Kind { get; init; }
    /// <summary>The name of the pipeline, or what was copied.</summary>
    public string Pipeline { get; init; } = "";
    /// <summary>The images it wrote: the colours first and then the depth.</summary>
    public IReadOnlyList<FrameTarget> Targets { get; init; } = [];
    /// <summary>The asset key of the mesh when a node of the scene issued the draw; null otherwise or when a script made the mesh.</summary>
    public string? Mesh { get; init; }
    /// <summary>The asset key of the material, as <see cref="Mesh"/>.</summary>
    public string? Material { get; init; }
    /// <summary>The nodes it drew, one per instance. Empty for what no node issued, and always in the browser.</summary>
    public IReadOnlyList<Node> Nodes { get; init; } = [];
    public int Instances { get; init; } = 1;
    /// <summary>Triangles over all the instances. 0 when only the graphics card knows (<see cref="IsIndirect"/>).</summary>
    public long Triangles { get; init; }
    /// <summary>Whether the graphics card itself decided how much to draw, as for grass.</summary>
    public bool IsIndirect { get; init; }
    /// <summary>Null for dispatches and copies, and in the browser.</summary>
    public FrameDrawState? State { get; init; }
    /// <summary>
    /// The images bound for its shaders. A game sees the material's; the editor's Frame Debugger, which tracks every
    /// binding, sees all of them.
    /// </summary>
    public IReadOnlyList<FrameTexture> Textures { get; init; } = [];
    /// <summary>Why it is not part of the draw before it in the pass, such as <c>another material</c>; null for the first one.</summary>
    public string? SplitReason { get; init; }

    /// <summary>The first node it drew, or null.</summary>
    public Node? Node => Nodes.Count > 0 ? Nodes[0] : null;
    /// <summary>The name of the first image it wrote.</summary>
    public string Target => Targets.Count > 0 ? Targets[0].Name : "";
}

/// <summary>A step of the renderer, such as a shadow cascade or the bloom, with its draws and the passes inside it.</summary>
public sealed class FramePass
{
    private readonly List<FramePass> _passes = [];
    private readonly List<FrameDraw> _draws = [];
    // Read only once the frame is complete.
    private FrameDraw[]? _allDraws;

    internal FramePass(string name) => Name = name;

    public string Name { get; }
    /// <summary>Milliseconds of the graphics card, with the passes inside; null when it was not measured.</summary>
    public float? GpuMs { get; internal set; }
    /// <summary>The passes inside, in order.</summary>
    public IReadOnlyList<FramePass> Passes => _passes;
    /// <summary>Its own draws, in order, without those of <see cref="Passes"/>.</summary>
    public IReadOnlyList<FrameDraw> Draws => _draws;

    /// <summary>The draws of the pass and of the passes inside it, in the order of the frame.</summary>
    public IReadOnlyList<FrameDraw> AllDraws => _allDraws ??= [.. _draws.Concat(_passes.SelectMany(pass => pass.AllDraws)).OrderBy(draw => draw.Index)];
    /// <summary>How many of <see cref="AllDraws"/> are draw calls, without dispatches and copies.</summary>
    public int DrawCalls => _draws.Count(draw => draw.Kind == FrameDrawKind.Draw) + _passes.Sum(pass => pass.DrawCalls);
    public long Triangles => _draws.Sum(draw => draw.Triangles) + _passes.Sum(pass => pass.Triangles);

    internal void Add(FramePass pass) => _passes.Add(pass);
    internal void Add(FrameDraw draw) => _draws.Add(draw);
    /// <summary>For a copy that joins the one before it.</summary>
    internal void ReplaceLast(FrameDraw draw) => _draws[^1] = draw;
}

/// <summary>
/// One frame as the renderer drew it: its passes and draws in order, with the time each pass took on the graphics card.
/// Ask for one with <c>await App.CaptureFrame()</c>. It keeps the nodes it names alive, so drop it when you are done.
/// </summary>
public sealed class FrameReport
{
    internal FrameReport(IReadOnlyList<FramePass> passes, int width, int height)
    {
        (Passes, Width, Height) = (passes, width, height);
        Draws = [.. passes.SelectMany(pass => pass.AllDraws)];
    }

    /// <summary>The size of the window in pixels.</summary>
    public int Width { get; }
    public int Height { get; }
    /// <summary>Milliseconds the graphics card worked on the frame; null without a clock.</summary>
    public float? GpuMs { get; internal set; }
    /// <summary>The outermost passes, in order.</summary>
    public IReadOnlyList<FramePass> Passes { get; }
    /// <summary>Everything the frame drew, dispatched and copied; <see cref="FrameDraw.Index"/> is the place in this list.</summary>
    public IReadOnlyList<FrameDraw> Draws { get; }
    /// <summary>Every pass with the ones inside, outer ones first.</summary>
    public IEnumerable<FramePass> AllPasses => Passes.SelectMany(Walk);
    public int DrawCalls => Passes.Sum(pass => pass.DrawCalls);
    public long Triangles => Passes.Sum(pass => pass.Triangles);

    /// <summary>The first pass called <paramref name="name"/> at any depth, or null.</summary>
    public FramePass? Find(string name) => AllPasses.FirstOrDefault(pass => pass.Name == name);

    /// <summary>The pass that <paramref name="draw"/> belongs to.</summary>
    public FramePass? PassOf(FrameDraw draw) => AllPasses.FirstOrDefault(pass => pass.Draws.Any(own => own.Index == draw.Index));

    private static IEnumerable<FramePass> Walk(FramePass pass) => pass.Passes.SelectMany(Walk).Prepend(pass);

    /// <summary>The frame as text, a line per pass: name, milliseconds, draw calls and triangles.</summary>
    public override string ToString()
    {
        var text = new StringBuilder();
        text.Append(CultureInfo.InvariantCulture, $"Frame {Width}x{Height}: {Passes.Count} passes, {DrawCalls} draw calls, {Triangles} triangles");
        if (GpuMs is { } total) text.Append(CultureInfo.InvariantCulture, $", {total:F3} ms");
        foreach (var pass in Passes) Write(pass, 1);
        return text.ToString();

        void Write(FramePass pass, int depth)
        {
            text.Append('\n').Append(' ', depth * 2).Append(pass.Name).Append(": ");
            if (pass.GpuMs is { } ms) text.Append(CultureInfo.InvariantCulture, $"{ms:F3} ms, ");
            var draws = pass.DrawCalls;
            var other = pass.AllDraws.Count - draws;
            text.Append(CultureInfo.InvariantCulture, $"{draws} draw calls, {pass.Triangles} triangles");
            if (other > 0) text.Append(CultureInfo.InvariantCulture, $", {other} dispatches and copies");
            foreach (var inner in pass.Passes) Write(inner, depth + 1);
        }
    }
}
