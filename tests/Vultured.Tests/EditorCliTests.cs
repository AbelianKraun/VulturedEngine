using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Vultured.Editor;

namespace Vultured.Tests;

/// <summary>What the commands of the editor accept, and how they say what is wrong.</summary>
public sealed class EditorCliTests : IDisposable
{
    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("vultured-cli-");
    private readonly Workspace _project;

    public EditorCliTests()
    {
        _project = new(Path.Combine(_root.FullName, "Game"));
        _project.Initialize("Game", demo: false);
    }

    public void Dispose() => _root.Delete(recursive: true);

    private static Process Start(params string[] arguments)
    {
        var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet")
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardInput = true, RedirectStandardOutput = true, RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8, StandardErrorEncoding = Encoding.UTF8,
        };
        start.Environment["VULTURED_MUTE"] = "1";
        foreach (var argument in arguments.Prepend(typeof(EditorTools).Assembly.Location)) start.ArgumentList.Add(argument);
        return Process.Start(start)!;
    }

    private static async Task<(int Code, string Output, string Error)> Run(params string[] arguments)
    {
        using var process = Start(arguments);
        process.StandardInput.Close();
        var (output, error) = (process.StandardOutput.ReadToEndAsync(), process.StandardError.ReadToEndAsync());
        await process.WaitForExitAsync();
        return (process.ExitCode, await output, await error);
    }

    private Task<object> Call(string name, object arguments) => new EditorTools(_project).Execute(name, JsonSerializer.SerializeToElement(arguments), CancellationToken.None);
    private async Task<string> Refusal(string name, object arguments) => (await Assert.ThrowsAnyAsync<Exception>(() => Call(name, arguments))).Message;

    [Fact]
    public async Task An_argument_of_the_wrong_type_is_named()
    {
        Assert.Equal("Expected a string for 'scene'.", await Refusal("scene_inspect", new { scene = 5 }));
        Assert.Equal("Expected an integer for 'width'.", await Refusal("project_configure", new { width = 1.5 }));
        Assert.Equal("Expected an integer for 'width'.", await Refusal("project_configure", new { width = 5_000_000_000 }));
        Assert.Equal("Expected a boolean for 'vsync'.", await Refusal("project_configure", new { vsync = "yes" }));
        Assert.Equal("Expected an array for 'scenes'.", await Refusal("build_web_check", new { scenes = "Main" }));
        Assert.Equal("Expected only string values in 'scenes'.", await Refusal("build_web_check", new { scenes = new[] { 1 } }));
        Assert.Equal("Expected a string or integer for 'tile'.", await Refusal("tilemap_fill", new { scene = "Main", nodeId = Guid.NewGuid(), tile = true, from = new[] { 0, 0 } }));
        Assert.Equal("Expected a UUID for 'nodeId'.", await Refusal("node_remove", new { scene = "Main", nodeId = "Cube" }));
        // Leaving a value out and null are the same.
        await Call("project_configure", new { width = (int?)null, height = 700 });
        Assert.Equal(700, _project.Settings.Window!.Height);
    }

    [Fact]
    public void Every_argument_has_a_type_of_json_schema()
    {
        string[] types = ["string", "boolean", "integer", "number", "array", "object"];
        foreach (var tool in new EditorTools(_project).Schemas())
            foreach (var argument in tool.InputSchema.GetProperty("properties").EnumerateObject())
            {
                var type = argument.Value.GetProperty("type");
                var named = type.ValueKind == JsonValueKind.Array ? type.EnumerateArray().Select(one => one.GetString()) : [type.GetString()];
                Assert.True(named.All(types.Contains), $"{tool.Name}.{argument.Name}: {type}");
            }
    }

    [Fact]
    public async Task A_choice_lists_its_values_and_takes_no_number()
    {
        foreach (var mode in new[] { "foo", "1" })
            Assert.Equal("Set mode to Windowed, Borderless, Exclusive.", await Refusal("project_configure", new { mode }));
        Assert.Equal("Set textureQuality to Fast, Balanced, High.", await Refusal("build_export", new { output = "Build", textureQuality = "7" }));
        await Call("project_configure", new { mode = "borderless" });
        Assert.Equal(WindowMode.Borderless, _project.Settings.Window!.Mode);
    }

    [Fact]
    public async Task A_refused_configuration_changes_nothing()
    {
        var before = File.ReadAllText(_project.ProjectFile);
        await Refusal("project_configure", new { sceneView2D = true, width = 10 });
        Assert.Equal(before, File.ReadAllText(_project.ProjectFile));
        var saved = Assert.IsType<ProjectSettings>(await Call("project_configure", new { sceneView2D = true, width = 900 }));
        Assert.Equal((true, 900), (saved.SceneView2D, saved.Window!.Width));
    }

    [Fact]
    public async Task An_unknown_scene_is_refused_with_the_ones_there_are()
    {
        const string message = "There is no scene 'Nope'. Scenes: Main.";
        foreach (var (name, arguments) in new (string, object)[]
        {
            ("scene_inspect", new { scene = "Nope" }), ("build_web_check", new { scenes = new[] { "Nope" } }), ("build_export", new { output = "Build", scene = "Nope" }),
            ("render_capture", new { output = "a.png", scene = "Nope" }), ("render_capture", new { output = "a.png", additive = new[] { "Nope" } }),
            ("render_capture", new { output = "a.png", scene = "Nope", angles = new[] { "front" } }), ("frame_capture", new { scene = "Nope" }),
        }) Assert.Equal(message, await Refusal(name, arguments));
        Assert.Equal("There is no prefab 'Nope.prefab.json'.", await Refusal("render_capture", new { output = "a.png", scene = "Nope.prefab.json" }));
        Assert.Equal("'Crate.prefab.json' is a prefab, and this needs a scene. Scenes: Main.", await Refusal("frame_capture", new { scene = "Crate.prefab.json" }));

        var play = await Run("play", _project.PathOnDisk, "Nope", "--frames", "1");
        Assert.Equal((1, message), (play.Code, play.Error.Trim()));
    }

    [Fact]
    public async Task What_to_show_in_a_picture_needs_a_file_for_it()
    {
        foreach (var choice in new object[] { new { pass = "Opaque" }, new { slice = 3 }, new { channel = "R" }, new { min = 0.5 }, new { gamma = true }, new { draw = 3 } })
            Assert.Equal("Give output, a .png file for the image.", await Refusal("frame_capture", choice));
    }

    [Fact]
    public async Task Wrong_options_are_named()
    {
        async Task Refused(string message, params string[] options)
        {
            var (code, output, error) = await Run(["play", _project.PathOnDisk, .. options]);
            Assert.Equal((1, "", message), (code, output, error.Trim()));
        }
        await Refused("--frames needs a value.", "--frames");
        await Refused("--frames is given twice.", "--frames", "10", "--frames", "20");
        await Refused("--validation is given twice.", "--validation", "--validation");
        await Refused("Unexpected option '--play-on-start'.", "--play-on-start");
        await Refused("Use either --record or --replay.", "--replay", "a.session", "--record", "b.session");
    }

    [Fact]
    public async Task Usage_is_an_error_unless_it_was_asked_for()
    {
        var wrong = await Run("call", _project.PathOnDisk);
        Assert.Equal((2, ""), (wrong.Code, wrong.Output));
        Assert.StartsWith("Vultured Editor", wrong.Error);
        var asked = await Run("help");
        Assert.Equal((0, ""), (asked.Code, asked.Error));
        Assert.StartsWith("Vultured Editor", asked.Output);
    }

    [Fact]
    public async Task Captured_output_is_utf8()
    {
        var result = await Run("call", _project.PathOnDisk, "project_configure", "{\"width\":10}");
        Assert.Equal("Window size must be from 480×320 to 7680×4320.", result.Error.Trim());
        // The process that the editor starts for a capture or a test, too.
        Assert.Contains("480×320", (await EditorProcess.Run(_project.PathOnDisk, ["call", _project.PathOnDisk, "project_configure", "{\"width\":10}"], CancellationToken.None)).Log);
    }

    [Fact]
    public async Task The_mcp_server_has_the_version_of_the_editor_and_answers_with_objects()
    {
        using var server = Start("mcp", _project.PathOnDisk);
        try
        {
            async Task<JsonElement> Ask(int id, string method, object parameters)
            {
                await server.StandardInput.WriteLineAsync(JsonSerializer.Serialize(new { jsonrpc = "2.0", id, method, @params = parameters }));
                await server.StandardInput.FlushAsync();
                while (await server.StandardOutput.ReadLineAsync().WaitAsync(TimeSpan.FromSeconds(60)) is { } line)
                    if (JsonSerializer.Deserialize<JsonElement>(line) is var answer && answer.TryGetProperty("id", out var of) && of.GetInt32() == id) return answer.GetProperty("result");
                throw new InvalidOperationException("The server ended.");
            }
            var hello = await Ask(1, "initialize", new { protocolVersion = "2025-06-18", capabilities = new { }, clientInfo = new { name = "test", version = "1" } });
            Assert.Equal(PortableUpdateInstaller.CurrentVersion.ToString(3), hello.GetProperty("serverInfo").GetProperty("version").GetString());
            await server.StandardInput.WriteLineAsync("{\"jsonrpc\":\"2.0\",\"method\":\"notifications/initialized\"}");
            var nodes = (await Ask(2, "tools/call", new { name = "logic_nodes", arguments = new { } })).GetProperty("structuredContent");
            Assert.NotEmpty(nodes.GetProperty("nodes").EnumerateArray());
        }
        finally { server.Kill(entireProcessTree: true); }
    }
}
