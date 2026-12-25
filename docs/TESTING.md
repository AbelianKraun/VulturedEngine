# Test your game

A test plays a scene by itself and checks what happens: the door opens, the car reaches the gate, the menu looks as it did yesterday. Tests are C# classes in the `Tests` folder of your project, next to `Assets`. They compile together with your scripts, but only to run the tests. Exported games, on desktop and on the web, never contain them.

Tests run on the desktop. They need a graphics card with Vulkan 1.3, like the editor, and show no window.

## Write a test

Every new project has one example in `Tests`. Add a class that derives from `GameTest`, and mark its tests with `[Test]`:

```csharp
using Silk.NET.Input;
using Vultured.Testing;

namespace MyGame;

public sealed class DoorTests : GameTest
{
    [Test(Scene = "Main")]
    public async Task The_door_opens()
    {
        var door = Get<Door>(Find("House/Door"));
        Assert.False(door.Open);

        await Input.Tap("Use");
        await Until(() => door.Open, timeout: 2);
        await MatchImage("door open");
    }
}
```

Each test starts a game of its own: a fresh scene, no save games, no player settings, no sound. The scene has loaded and its scripts have started when the test begins. Then the game stands still until the test awaits something, and every frame lasts 1/60 of a second. A test does the same on every run, usually faster than real time.

`[Test]` takes the `Scene` to start in (the startup scene without one), a `TimeLimit` in real seconds (60 without one), and the `Width` and `Height` of the picture (1280 by 720 without them).

| Call | What it does |
| --- | --- |
| `await Frames(3)`, `await Seconds(1.5)` | Lets the game run. Seconds are 60 frames each, also when the game changes its time scale. |
| `await Until(() => ..., timeout: 10)` | Lets the game run until the condition holds. The test fails after the timeout, in seconds of the game. |
| `await LoadScene("Cellar")` | Loads another scene, or adds one with `SceneLoadMode.Additive`. |
| `Find("House/Door")`, `FindAll("Coin")` | Finds nodes of the active scene by name or by the end of their path. `Find` fails the test when there is none. |
| `Get<Door>(node)` | The behaviour that runs on a node. |
| `Scene`, `App` | The active scene, and the services its scripts use. |
| `Assert.True`, `False`, `Equal`, `NotEqual`, `Near`, `InRange`, `NotNull`, `Fail` | Checks a value. The failure shows the expression and both values. |
| `await MatchImage("name")` | Compares the picture with a [reference](#compare-pictures). |
| `await Capture("name")` | Saves the picture with the results. |

A test also fails when a script of the game throws, or when the game quits before the test ends.

### Press keys and buttons

`Input` stands for the player. What you press stays down until you release it, and `Tap` does both.

| Call | What it does |
| --- | --- |
| `Press("Jump")`, `Release("Jump")`, `await Tap("Jump")` | An [input action](INPUT.md), whatever it is bound to. |
| `Set("Move", 1)`, `Set("Look", new Vector2(0, 1))` | Holds the value of an axis or a vector action until `Release`. |
| `Press(Key.W)`, `await Tap(Key.Space)`, `Type("Ada")` | The keyboard, for scripts and named keys that read it, and for text fields. |
| `MoveMouse(position)`, `await Click(position)`, `Scroll(-1)`, `Press(MouseButton.Right)` | The mouse, in pixels from the top left corner. |
| `Touch(1, TouchPhase.Began, position)` | A finger on the screen. |
| `Press(ButtonName.A)`, `Stick(GamepadSide.Left, new(0, 1))`, `Trigger(GamepadSide.Right, 1)` | A gamepad. Number 0 is connected from the start, and up on a stick is +Y. |

The real keyboard, mouse and gamepads of the computer have no effect on a test.

### Play a recorded session

`await PlayRecording("Recordings/StuckDoor.session")` starts the game over and plays what somebody did in it, with the same input and the same length of every frame. The test goes on at the last frame. `Assert.Matches(replay)` checks that the game did the same as when it was recorded, and `Assert.NoProblems(App)` that no script reported a problem. The editor and `session_test` write such a test for you. See [Turn a bug into a test](SESSIONS.md#turn-a-bug-into-a-test).

### Compare pictures

`MatchImage("door open")` compares the picture with `Tests/References/door open.png`. Commit that file with your project. The first run fails, because there is no reference yet. Look at the picture in the results, and if it is right, run the test again with **Keep the new picture** in the editor or `"update":true` on the command line.

Two graphics cards do not draw exactly the same picture. Pass an `ImageTolerance` to allow for more or less than usual:

```csharp
await MatchImage("sunset", new ImageTolerance(Threshold: 12, MaxFraction: 0.01, MinPsnr: 30));
```

A pixel differs when a colour channel is off by more than `Threshold`, from 0 to 255. The test passes when at most `MaxFraction` of the pixels differ and the signal-to-noise ratio is at least `MinPsnr` decibels. Particles and animations are the same on every run, so you can compare a moving scene too. A script that uses `Random` needs a fixed seed, such as `new Random(7)`.

## Run tests in the editor

Open **View → Tests**. **Run all** and **Run selected** compile the project and run the tests in the background, so you can go on working. The tests play the saved project: save the scene first.

Select a test to see why it failed, the lines of your code that led there and the picture of the game at that moment. For a picture that does not match, the panel shows the new one, the reference and the difference, where the pixels that differ are red.

## Run tests from the command line

```powershell
& $editor call $project tests_list
& $editor call $project tests_run
& $editor call $project tests_run '{"filter":"door"}'
& $editor call $project tests_run '{"scene":"Main","output":"artifacts/tests"}'
```

`filter` is a part of the test's name with its namespace and class, in any case. `scene` keeps the tests that start in that scene. `timeLimit` replaces the time limit of every test, `update` writes the reference pictures, and `validation` turns on the Vulkan validation layers and fails a test in which they report an error. The same tools are in the [MCP server](EDITOR.md#use-the-cli-and-connect-mcp).

The exit code is 0 when every test passed and 1 otherwise, also when the project does not compile or no test matches.

The results go to `Library/TestResults`, or to the folder in `output`:

- `results.json`, which `tests_run` also prints: the outcome of each test, its message, the lines of code, the time and the files.
- `junit.xml`, which most CI services can read.
- A folder for each test with `log.txt`, `failure.png` and the pictures that did not match.

The outcome is `Passed`, `Failed`, `TimedOut`, or `Error` when the scene did not start or the game crashed. Every test runs in a process of its own, so a crash or an endless loop ends only that test.

## Run tests on GitHub

Copy this file to `.github/workflows/tests.yml` in the repository of your game. Vultured does not add it for you.

```yaml
name: Game tests

on:
  push:
  pull_request:

jobs:
  tests:
    # A computer of your own with a graphics card, the .NET 11 SDK and Vultured Editor.
    runs-on: [self-hosted, windows]
    timeout-minutes: 30
    steps:
      - uses: actions/checkout@v7
      - name: Run the tests
        shell: pwsh
        # The repository variable VULTURED_EDITOR holds the full path of Vultured.Editor.exe.
        run: |
          & "${{ vars.VULTURED_EDITOR }}" call . tests_run '{"output":"TestResults"}'
          exit $LASTEXITCODE
      - name: Keep the results
        if: always()
        uses: actions/upload-artifact@v4
        with:
          name: test-results
          path: TestResults
```

The tests need a Vulkan 1.3 graphics card, and the runners that GitHub hosts for free have none. Whether a software renderer can take its place has not been tried. In a public repository, do not let pull requests from strangers run on a computer of your own: they could run any code on it.
