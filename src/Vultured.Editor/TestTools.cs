namespace Vultured.Editor;

internal sealed partial class EditorTools
{
    private Operation[] TestOperations() =>
    [
        Async("tests_list", "List the tests of the game: the classes in the project's Tests folder that derive from GameTest. Compiles the scripts and the tests.", true, async (_, token) =>
        {
            var (tests, _) = await GameTestRunner.Discover(project, token);
            return new { tests = tests.Select(test => new { test.Name, scene = GameTestRunner.SceneOf(project, test), test.TimeLimit, test.Width, test.Height }).ToArray() };
        }),
        Async("tests_run", "Run tests of the game, each in a fresh game without a window, sound or save games. Writes results.json, junit.xml, and for each test its log and "
            + "the pictures of a failure. From the command line the exit code is 1 when a test does not pass. Requires a Vulkan device.", false, async (a, token) =>
            await GameTestRunner.Run(project, new(a.TextOrNull("filter"), a.TextOrNull("scene"), Output: a.TextOrNull("output"),
                Update: a.Flag("update") ?? false, Validation: a.Flag("validation") ?? false, TimeLimit: a.Number("timeLimit")), token,
                result => Log.Info($"{result.Outcome}: {result.Name}{(result.Message is null ? "" : $". {result.Message}")}")),
            [Value("filter", "Part of the name of the tests to run, in any case. Omit to run them all.", false),
                Value("scene", "Run only the tests that start in this scene.", false),
                Value("output", $"Folder for the results, absolute or relative to this project. Defaults to {GameTestRunner.DefaultOutput}.", false),
                Flag("update", "Write the reference pictures instead of comparing with them.", false),
                Flag("validation", "Enable the Vulkan validation layers when available, and fail a test that they report errors in.", false),
                new Parameter("timeLimit", "number", "Seconds each test may take, in place of the limit it sets.", false)]),
    ];
}
