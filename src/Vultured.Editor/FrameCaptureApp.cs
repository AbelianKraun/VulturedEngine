using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Vultured.Editor;

/// <summary>What a process that captures a frame gets from the one that started it, as a JSON file.</summary>
/// <param name="Result">The file it writes the frame to, as JSON.</param>
internal sealed record FrameCaptureSpec(string Scene, string[] Additive, int Frames, bool Validation, string Result)
{
    /// <summary>The file it writes the reason to when it cannot do what was asked.</summary>
    public string Problem => Result + ".problem";
    public string? Language { get; init; }
    public DebugView? DebugView { get; init; }
    /// <summary>Lists the passes only.</summary>
    public bool PassesOnly { get; init; }
    /// <summary>The picture to write, or null for none.</summary>
    public string? Output { get; init; }
    public int? Draw { get; init; }
    public string? Pass { get; init; }
    public string? Target { get; init; }
    public string? Texture { get; init; }
    public int Slice { get; init; }
    public PictureChannel Channel { get; init; }
    public float? Min { get; init; }
    public float? Max { get; init; }
    public bool? Gamma { get; init; }
    /// <summary>Whether it chooses what the picture shows, which needs an <see cref="Output"/>.</summary>
    [JsonIgnore]
    public bool AsksForPicture => (Draw, Pass, Target, Texture) != (null, null, null, null) || (Min, Max, Gamma) != (null, null, null)
        || (Slice, Channel) != (0, PictureChannel.Rgb);
}

/// <summary>Plays a scene to a frame, holds it there, captures it and writes an image of it.</summary>
internal sealed class FrameCaptureApp : PlayerApp
{
    /// <summary>Frames the held scene is drawn before its capture, for what builds up over several, such as exposure.</summary>
    private const int SettleFrames = 4;

    private readonly FrameCaptureSpec _spec;
    private int _held = -1;
    private bool _failed;

    public static async Task<int> RunSpec(Workspace workspace, string file)
    {
        var spec = JsonSerializer.Deserialize<FrameCaptureSpec>(await File.ReadAllTextAsync(file), Workspace.Json)!;
        var artifact = await new ScriptSources(workspace).Compile(CancellationToken.None);
        using var app = new FrameCaptureApp(workspace, spec, artifact.Assembly, workspace.Settings, new ProjectAssets(workspace.Assets));
        var code = app.Run();
        return app._failed ? 1 : code;
    }

    private FrameCaptureApp(Workspace workspace, FrameCaptureSpec spec, byte[]? assembly, ProjectSettings settings, ProjectAssets assets) : base(assets, spec.Scene,
        workspace.ListScenes(), name => PlayableScene.Load(workspace, assets, name), assembly,
        new ApplicationOptions
        {
            Title = settings.Name, Width = (settings.Window ?? new()).Width, Height = (settings.Window ?? new()).Height, Samples = (settings.Window ?? new()).Samples,
            Deterministic = true, Visible = false, VSync = false, Validation = spec.Validation, InputScript = "", DebugView = spec.DebugView,
            FrameDebugger = true, DebugOverlay = false,
        },
        EditorTools.SaveStorage(settings), layers: settings.Layers, additive: spec.Additive, input: settings.Input, actions: workspace.ReadInputMap(settings),
        audio: settings.Audio, playerOptions: settings.StartOptions(), quality: settings.Quality?.Tiers, localization: workspace.ReadLocalization(settings, spec.Language)) => _spec = spec;

    internal override float? SimulationDelta => _held < 0 ? base.SimulationDelta : null;

    protected override void OnBeforeUpdate()
    {
        if (_held < 0)
        {
            base.OnBeforeUpdate();
            if (Time.FrameCount >= _spec.Frames) _held = 0;
        }
        else if (++_held == SettleFrames) Renderer.CaptureFrame(report => Try(() => Captured(report)));
    }

    protected override void OnUpdate()
    {
        if (_held < 0) base.OnUpdate();
    }

    private void Captured(FrameReport report)
    {
        if (_spec.Output is not { } output)
        {
            Finish(report, null);
            return;
        }
        var choice = FrameChoice.Find(report, _spec.Draw, _spec.Pass, _spec.Target, _spec.Texture);
        Renderer.InspectFrame(choice.Inspection(report, _spec.Slice, picture => Try(() =>
        {
            var view = picture.View(_spec.Channel, _spec.Min, _spec.Max, _spec.Gamma);
            PngEncoder.Save(output, picture.Width, picture.Height, picture.ToRgba(view));
            Finish(report, new(choice.Draw.Index, report.PassOf(choice.Draw)!.Name, picture.Name, picture.Format, picture.Width, picture.Height, view.Min, view.Max, view.Gamma));
        }), problem => Abort(new InvalidOperationException(problem))));
    }

    private void Finish(FrameReport report, FrameImageJson? image)
    {
        File.WriteAllText(_spec.Result, JsonSerializer.Serialize(FrameJson.From(report, image, _spec.PassesOnly), Workspace.Json));
        Window.Close();
    }

    private void Try(Action action)
    {
        try { action(); }
        catch (Exception error) when (error is ArgumentException or InvalidOperationException or IOException or UnauthorizedAccessException) { Abort(error); }
    }

    private void Abort(Exception error)
    {
        _failed = true;
        File.WriteAllText(_spec.Problem, error.Message);
        Window.Close();
    }
}

/// <summary>The image that was written, and the range of values it shows from black to white.</summary>
internal sealed record FrameImageJson(int Draw, string Pass, string Name, string Format, int Width, int Height, float Min, float Max, bool Gamma);

/// <summary>A node by the id that other commands take.</summary>
internal sealed record FrameNodeJson(Guid Id, string Name);

internal sealed record FrameDrawJson(int Index, FrameDrawKind Kind, string Pipeline, string[] Targets, string? Mesh, string? Material, FrameNodeJson[]? Nodes, int Instances,
    long Triangles, bool Indirect, string? SplitReason, FrameDrawState? State, FrameTexture[]? Textures);

internal sealed record FramePassJson(string Name, float? GpuMs, int DrawCalls, long Triangles, FramePassJson[]? Passes, FrameDrawJson[]? Draws);

/// <summary>A <see cref="FrameReport"/> for the command line.</summary>
/// <param name="Images">Every image the frame wrote, with its size.</param>
internal sealed record FrameJson(int Width, int Height, float? GpuMs, int DrawCalls, long Triangles, FrameTarget[] Images, FramePassJson[] Passes, FrameImageJson? Image)
{
    /// <summary>Files are easier to read, and to compare, without the last digits of a clock.</summary>
    private static float? Round(float? ms) => ms is { } value ? MathF.Round(value, 4) : null;

    /// <remarks>The state and textures, which most draws of a pass share, are only given for the draw of <paramref name="image"/>.</remarks>
    public static FrameJson From(FrameReport report, FrameImageJson? image, bool passesOnly)
    {
        return new(report.Width, report.Height, Round(report.GpuMs), report.DrawCalls, report.Triangles, [.. report.Draws.SelectMany(draw => draw.Targets).Distinct()],
            [.. report.Passes.Select(Pass)], image);

        FramePassJson Pass(FramePass pass) => new(pass.Name, Round(pass.GpuMs), pass.DrawCalls, pass.Triangles,
            pass.Passes.Count == 0 ? null : [.. pass.Passes.Select(Pass)], passesOnly || pass.Draws.Count == 0 ? null : [.. pass.Draws.Select(Draw)]);

        FrameDrawJson Draw(FrameDraw draw)
        {
            var full = draw.Index == image?.Draw;
            return new(draw.Index, draw.Kind, draw.Pipeline, [.. draw.Targets.Select(target => target.Name)], draw.Mesh, draw.Material,
                draw.Nodes.Count == 0 ? null : [.. draw.Nodes.Select(node => new FrameNodeJson(node.Id, node.Name))], draw.Instances, draw.Triangles, draw.IsIndirect, draw.SplitReason,
                full ? draw.State : null, full ? [.. draw.Textures] : null);
        }
    }
}

/// <summary>The <c>frame_capture</c> command: a frame captured in a process of its own, so that an open editor stays as it is.</summary>
internal static class FrameCaptureCommand
{
    public static async Task<object> Run(Workspace workspace, FrameCaptureSpec spec, CancellationToken token)
    {
        if (spec.Frames is < 1 or > 600) throw new ArgumentException("Capture requires 1–600 frames.");
        foreach (var name in spec.Additive.Prepend(spec.Scene)) workspace.CheckScene(name);
        var output = spec.Output is { } asked ? Path.GetFullPath(asked, workspace.PathOnDisk) : null;
        if (output is null && spec.AsksForPicture) throw new ArgumentException("Give output, a .png file for the image.");
        if (output is not null)
        {
            if (!Path.GetExtension(output).Equals(".png", StringComparison.OrdinalIgnoreCase)) throw new ArgumentException("Capture output must end with .png.");
            if (File.Exists(output) || Directory.Exists(output)) throw new IOException($"Capture output already exists: {output}");
            Directory.CreateDirectory(Path.GetDirectoryName(output)!);
        }
        var folder = Directory.CreateTempSubdirectory("vultured-frame-").FullName;
        try
        {
            spec = spec with { Output = output, Result = Path.Combine(folder, "frame.json") };
            var file = Path.Combine(folder, "spec.json");
            await File.WriteAllTextAsync(file, JsonSerializer.Serialize(spec, Workspace.Json), token);
            var (exitCode, log) = await EditorProcess.Run(workspace.PathOnDisk, ["capture-frame", workspace.PathOnDisk, file], token, muted: true);
            if (File.Exists(spec.Problem)) throw new ArgumentException(await File.ReadAllTextAsync(spec.Problem, token));
            if (exitCode != 0 || !File.Exists(spec.Result)) throw new InvalidOperationException(log.Length == 0 ? $"The renderer ended with code {exitCode} before it captured the frame." : log);
            var frame = JsonSerializer.Deserialize<JsonElement>(await File.ReadAllTextAsync(spec.Result, token));
            var stats = log.Split('\n').Select(line => line.Trim()).Where(line => line.Contains("validation errors:", StringComparison.Ordinal));
            return new { spec.Scene, spec.Frames, output, renderStats = stats.ToArray(), frame };
        }
        finally { Directory.Delete(folder, recursive: true); }
    }
}
