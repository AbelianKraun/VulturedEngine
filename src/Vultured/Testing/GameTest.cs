using System.Runtime.CompilerServices;

namespace Vultured.Testing;

/// <summary>Marks a method of a <see cref="GameTest"/> as a test. It takes no parameters and returns nothing or a <see cref="Task"/>.</summary>
[AttributeUsage(AttributeTargets.Method)]
public sealed class TestAttribute : Attribute
{
    public const double DefaultTimeLimit = 60;

    /// <summary>The scene the test starts in. Without one it is the startup scene of the project.</summary>
    public string? Scene { get; init; }
    /// <summary>Real seconds the test may take once its scene has loaded. After them it fails as timed out.</summary>
    public double TimeLimit { get; init; } = DefaultTimeLimit;
    /// <summary>Width of the picture in pixels.</summary>
    public int Width { get; init; } = 1280;
    /// <summary>Height of the picture in pixels.</summary>
    public int Height { get; init; } = 720;
}

/// <summary>
/// The tests of a game, in the Tests folder of its project. Every method marked <see cref="TestAttribute"/> is one test, which
/// runs in a game of its own: a fresh scene, no save games and no window or sound. The game stands still until the test awaits
/// <see cref="Frames"/>, <see cref="Seconds"/> or <see cref="Until"/>, and every frame is 1/60 s, so a test does the same on every run.
/// <code>
/// public sealed class DoorTests : GameTest
/// {
///     [Test(Scene = "Main")]
///     public async Task The_door_opens()
///     {
///         await Input.Tap("Use");
///         await Until(() => Get&lt;Door&gt;(Find("Door")).Open);
///     }
/// }
/// </code>
/// </summary>
public abstract class GameTest
{
    internal IGameTestHost Host { get; set; } = null!;
    internal GameTestLoop Loop { get; set; } = null!;

    /// <summary>The active scene.</summary>
    public Scene Scene => Host.Scene;
    /// <summary>The services the scripts of the active scene have as <see cref="Behaviour.App"/>.</summary>
    public AppServices App => Host.App;
    /// <summary>The keyboard, mouse, touch screen and gamepads of the game.</summary>
    public TestInput Input => field ??= new(Host, Loop);

    /// <summary>Loads another scene and waits until it runs.</summary>
    public async Task LoadScene(string name, SceneLoadMode mode = SceneLoadMode.Replace)
    {
        await Host.Load(name, mode);
        await Frames(1);
    }

    /// <summary>Lets the game run for <paramref name="count"/> frames.</summary>
    public Task Frames(int count = 1) => Loop.Frames(count);

    /// <summary>Lets the game run for <paramref name="seconds"/>, at 60 frames each whatever the time scale of the game is.</summary>
    public Task Seconds(double seconds) => Loop.Frames(GameTestLoop.ToFrames(seconds));

    /// <summary>Lets the game run until <paramref name="condition"/> holds, checked before the first frame and after each one.</summary>
    /// <param name="timeout">Seconds of the game, as in <see cref="Seconds"/>, after which the test fails.</param>
    /// <param name="message">What did not happen, for the failure. Without it the failure shows the condition itself.</param>
    public Task Until(Func<bool> condition, double timeout = 10, string? message = null, [CallerArgumentExpression(nameof(condition))] string expression = "")
    {
        ArgumentNullException.ThrowIfNull(condition);
        return Loop.Until(condition, timeout, message ?? expression.Replace("() =>", "").Trim());
    }

    /// <summary>The first node of the active scene with this name. A path such as <c>Level/Door</c> starts at any node called Level.</summary>
    /// <exception cref="TestFailedException">There is none.</exception>
    public Node Find(string path) => FindAll(path).FirstOrDefault()
        ?? throw new TestFailedException($"There is no node '{path}' in the scene.");

    /// <summary>Every node of the active scene with this name or path, in the order of the hierarchy.</summary>
    public Node[] FindAll(string path)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        var names = path.Split('/');
        var found = new List<Node>();
        foreach (var child in Scene.Root.Children) Visit(child);
        return [.. found];

        void Visit(Node node)
        {
            var step = names.Length - 1;
            for (var at = node; step >= 0 && at is not null && at.Name == names[step]; at = at.Parent) step--;
            if (step < 0) found.Add(node);
            foreach (var child in node.Children) Visit(child);
        }
    }

    /// <summary>The behaviour of type <typeparamref name="T"/> that runs on <paramref name="node"/>.</summary>
    /// <exception cref="TestFailedException">There is none.</exception>
    public T Get<T>(Node node) where T : Behaviour => App.GetBehaviour<T>(node)
        ?? throw new TestFailedException($"The node '{node.Name}' runs no {typeof(T).Name}.");

    /// <summary>
    /// Starts the game over and plays a recording of a session, with the input, the length of every frame and the save files it
    /// has. The test goes on at its last frame. Afterwards every frame is 1/60 s again.
    /// </summary>
    /// <param name="file">The recording, relative to the Tests folder, such as <c>Recordings/Stuck door.session</c>.</param>
    /// <param name="eachFrame">Runs after every frame, to notice what happens on the way.</param>
    /// <returns>Whether the game did the same. <see cref="Assert.Matches"/> checks it.</returns>
    public async Task<SessionResult> PlayRecording(string file, Action? eachFrame = null)
    {
        ArgumentException.ThrowIfNullOrEmpty(file);
        var session = App.Session;
        session.Replay(Host.LoadRecording(file));
        await Frames(1);
        while (session.State == PlaySessionState.Replaying)
        {
            eachFrame?.Invoke();
            await Frames(1);
        }
        return session.Result!;
    }

    /// <summary>Lets the game run for one frame and saves its picture with the results of the test, as <c>name.png</c>.</summary>
    /// <returns>The path of the picture.</returns>
    public Task<string> Capture(string name) => Host.Capture(CheckName(name) + ".png");

    /// <summary>
    /// Lets the game run for one frame and compares its picture with <c>Tests/References/name.png</c>. A run that updates the
    /// references writes that file instead. When they differ the results of the test hold both pictures and their difference.
    /// </summary>
    /// <param name="tolerance">How far the pictures may differ. Graphics cards do not draw exactly the same.</param>
    public Task MatchImage(string name, ImageTolerance? tolerance = null) => Host.MatchImage(CheckName(name), tolerance ?? new());

    private static string CheckName(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.IndexOfAny(['<', '>', ':', '"', '/', '\\', '|', '?', '*']) >= 0 || name.Any(char.IsControl) || name.StartsWith('.'))
            throw new ArgumentException($"'{name}' cannot be the name of a picture.");
        return name;
    }
}

/// <summary>How far a picture may be from its reference.</summary>
/// <param name="Threshold">A pixel differs when a colour channel is off by more than this, from 0 to 255.</param>
/// <param name="MaxFraction">The largest share of differing pixels that still passes, from 0 to 1.</param>
/// <param name="MinPsnr">The lowest peak signal-to-noise ratio in dB that still passes. It catches a small change everywhere.</param>
public sealed record ImageTolerance(int Threshold = 8, double MaxFraction = 0.002, double MinPsnr = 35)
{
    public bool Accepts(ComparisonResult result) => result.DifferingFraction <= MaxFraction && result.Psnr >= MinPsnr;
}
