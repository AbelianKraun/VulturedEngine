using System.Globalization;
using Vultured;

if (!SandboxOptions.TryParse(args, out var options, out var error))
{
    Console.Error.WriteLine(error);
    return 2;
}

SceneBatch? batch = null;
if (options.Batch is { } list && (batch = SceneBatch.TryRead(list, out error)) is null)
{
    Console.Error.WriteLine(error);
    return 2;
}
using (batch)
{
    using var app = new Sandbox(batch?.First ?? options, batch);
    try { return app.Run(); }
    catch (Exception failure) when (batch is not null)
    {
        // The device or the renderer is beyond use, so the rest of the batch needs another process.
        batch.Finish(app.Time.FrameCount, app.Device.ValidationErrorCount, app.Device.Allocator.LiveAllocations, failure);
        Console.Error.WriteLine($"The batch ends here: {failure}");
        return 3;
    }
}

/// <summary>Command line of the Sandbox. Old per-feature flags still work and pick their scene.</summary>
internal sealed record SandboxOptions
{
    /// <summary>Scene to start with (<c>--scene</c>).</summary>
    public string Scene { get; init; } = "showcase";

    public int? Frames { get; init; }
    public int Width { get; init; } = 1280;
    public int Height { get; init; } = 720;
    public bool Borderless { get; init; }
    public string? Screenshot { get; init; }
    public string? InputScript { get; init; }
    public bool Deterministic { get; init; }
    public bool VSync { get; init; } = true;
    public bool NoRayQuery { get; init; }
    public bool RtGeometry { get; init; }
    public bool TextureBenchmark { get; init; }
    public bool DecalStress { get; init; }
    public bool ElectricArcStress { get; init; }
    public bool NoDecals { get; init; }
    public bool NoProjectors { get; init; }

    /// <summary>Turns FXAA off, to compare edges with and without it.</summary>
    public bool NoFxaa { get; init; }
    public string? CustomShaderDirectory { get; init; }
    public bool CustomPostHdr { get; init; }

    /// <summary>Overrides the renderer's exposure, e.g. to check that the render test notices a change.</summary>
    public float? Exposure { get; init; }

    /// <summary><c>--debug-view &lt;name&gt;</c>: shows normals, overdraw and so on in place of the lit picture.</summary>
    public DebugView? DebugView { get; init; }

    /// <summary><c>--look-at-sun</c>: the post scene aims at the sun to show god rays and the lens flare.</summary>
    public bool LookAtSun { get; init; }

    /// <summary><c>--shadow-shimmer &lt;metres&gt;</c>: the lighting scene starts in daylight at the sun-shadow view and nudges its still camera sideways by this much.</summary>
    public float? ShimmerOffset { get; init; }

    /// <summary><c>--walk-test</c>: the terrain scene scripts a walk and logs the character's ground clearance.</summary>
    public bool WalkTest { get; init; }

    /// <summary><c>--cycle-scenes &lt;frames&gt;</c>: switches to the next scene every this many frames.</summary>
    public int? CycleScenes { get; init; }

    /// <summary><c>--batch &lt;file&gt;</c>: plays the runs the file lists, one after another (<see cref="SceneBatch"/>).</summary>
    public string? Batch { get; init; }

    /// <summary>Whether one process can play both: the window and the device are made once.</summary>
    public bool SharesProcessWith(SandboxOptions other) => (Width, Height, Borderless, VSync, NoRayQuery, Deterministic)
        == (other.Width, other.Height, other.Borderless, other.VSync, other.NoRayQuery, other.Deterministic);

    public ApplicationOptions ToApplication() => new()
    {
        Title = "Vultured Sandbox",
        Width = Width,
        Height = Height,
        Borderless = Borderless,
        FrameLimit = Frames,
        // Reproducible run for tools/render-test.ps1: fixed time step, no fly camera, no stats window.
        Deterministic = Deterministic,
        ScreenshotPath = Screenshot,
        VSync = VSync,
        EnableRayQuery = !NoRayQuery,
        InputScript = InputScript,
        DebugView = DebugView,
#if DEBUG
        Validation = true,
#endif
    };

    public static bool TryParse(string[] args, out SandboxOptions options, out string? error)
    {
        string? Value(string flag) => Array.IndexOf(args, flag) is >= 0 and var i && i + 1 < args.Length ? args[i + 1] : null;
        static float? Number(string? text) => text is null ? null : float.Parse(text, CultureInfo.InvariantCulture);

        var script = Value("--input-script");
        options = new SandboxOptions
        {
            Frames = Value("--frames") is { } frames ? int.Parse(frames, CultureInfo.InvariantCulture) : null,
            Width = Value("--width") is { } width ? int.Parse(width, CultureInfo.InvariantCulture) : 1280,
            Height = Value("--height") is { } height ? int.Parse(height, CultureInfo.InvariantCulture) : 720,
            Borderless = args.Contains("--borderless"),
            Screenshot = Value("--screenshot"),
            InputScript = script is not null && File.Exists(script) ? File.ReadAllText(script) : script,
            Deterministic = args.Contains("--deterministic"),
            VSync = !args.Contains("--no-vsync"),
            NoRayQuery = args.Contains("--no-ray-query"),
            RtGeometry = args.Contains("--rt-geometry"),
            TextureBenchmark = args.Contains("--texture-benchmark"),
            DecalStress = args.Contains("--decal-stress"),
            ElectricArcStress = args.Contains("--electric-arc-stress"),
            NoDecals = args.Contains("--no-decals"),
            NoProjectors = args.Contains("--no-projectors"),
            NoFxaa = args.Contains("--no-fxaa"),
            CustomShaderDirectory = Value("--custom-shader-dir"),
            CustomPostHdr = args.Contains("--custom-post-hdr"),
            Exposure = Number(Value("--exposure")),
            DebugView = Value("--debug-view") is { } debugView ? DebugViews.Parse(debugView) : null,
            LookAtSun = args.Contains("--look-at-sun"),
            ShimmerOffset = Number(Value("--shadow-shimmer")),
            WalkTest = args.Contains("--walk-test"),
            Batch = Value("--batch"),
            CycleScenes = Value("--cycle-scenes") is { } cycle ? int.Parse(cycle, CultureInfo.InvariantCulture) : null,
        };

        // The flags from before the scene split imply their scene; --scene wins when both are given.
        var implied = options switch
        {
            { WalkTest: true } => "terrain",
            _ when args.Contains("--terrain") => "terrain",
            { ShimmerOffset: not null } => "lighting",
            { LookAtSun: true } => "post",
            _ => "showcase",
        };
        options = options with { Scene = Value("--scene") ?? implied };

        error = null;
        if (SceneRegistry.IndexOf(options.Scene) < 0)
            error = $"Unknown scene '{options.Scene}'. Scenes: {string.Join(", ", SceneRegistry.Entries.Select(e => e.Name))}.";
        else if (args.Contains("--input-script") && script is null)
            error = "--input-script needs a file or inline steps.";
        else if (args.Contains("--custom-shader-dir") && options.CustomShaderDirectory is null)
            error = "--custom-shader-dir needs a directory.";
        else if (args.Contains("--batch") && options.Batch is null)
            error = "--batch needs a file.";
        else if (options.CycleScenes is <= 0)
            error = "--cycle-scenes needs a positive number of frames.";
        else if (options.Width <= 0 || options.Height <= 0)
            error = "--width and --height need positive pixel counts.";
        return error is null;
    }
}
