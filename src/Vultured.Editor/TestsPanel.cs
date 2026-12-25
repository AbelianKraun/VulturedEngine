using System.Collections.Concurrent;
using System.Numerics;
using ImGuiNET;
using Vultured.Testing;

namespace Vultured.Editor;

internal sealed partial class EditorApp
{
    private const string TestsWindow = "Tests";

    private bool _testsOpen;
    private string _testSearch = "";
    private string? _selectedTest;
    /// <summary>The tests by name, or null before the first look.</summary>
    private volatile GameTestCase[]? _tests;
    private readonly ConcurrentDictionary<string, GameTestResult> _testResults = new(StringComparer.Ordinal);
    private string _testError = "";
    /// <summary>What the running job has still to run.</summary>
    private readonly ConcurrentDictionary<string, bool> _testQueue = new(StringComparer.Ordinal);
    private (string Text, bool Failed)? _testSummary;
    private Task? _testJob;
    private CancellationTokenSource? _testCancel;
    private TestPictures? _testPictures;

    private string TestOutput => Path.Combine(_project.PathOnDisk, GameTestRunner.DefaultOutput);

    private void FindTests() => StartTestJob(async token => _tests = (await GameTestRunner.Discover(_project, token)).Tests);

    /// <param name="names">The tests to run, or null for all.</param>
    private void RunTests(string[]? names, bool update = false) => StartTestJob(async token =>
    {
        var found = await GameTestRunner.Discover(_project, token);
        _tests = found.Tests;
        if (found.Tests.Length == 0) return;
        if (names is not null && Array.Find(names, name => found.Tests.All(test => test.Name != name)) is { } gone)
            throw new InvalidOperationException($"The project no longer has the test {gone}.");
        var options = new GameTestOptions(Names: names, Update: update);
        foreach (var test in GameTestRunner.Select(found.Tests, _project.Settings.StartupScene, options)) _testQueue[test.Name] = true;
        var report = await GameTestRunner.Run(_project, options, token, result =>
        {
            _testResults[result.Name] = result;
            _testQueue.TryRemove(result.Name, out _);
        }, found);
        _testSummary = (report.Failed == 0 ? $"{Count(report.Total)} passed" : $"{report.Failed} of {Count(report.Total)} did not pass. See Tests.", report.Failed > 0);

        static string Count(int tests) => tests == 1 ? "1 test" : $"{tests} tests";
    });

    private void StartTestJob(Func<CancellationToken, Task> work)
    {
        if (_testJob is not null) return;
        _testError = "";
        _testCancel = CancellationTokenSource.CreateLinkedTokenSource(_shutdown.Token);
        var token = _testCancel.Token;
        _testJob = Task.Run(() => work(token), token);
    }

    private void FinishTestJob()
    {
        if (_testJob is not { IsCompleted: true } done) return;
        try { done.GetAwaiter().GetResult(); }
        catch (OperationCanceledException) { }
        catch (Exception error) when (error is not OutOfMemoryException) { _testError = error.Message; }
        if (_testSummary is { } summary) Report(summary.Text, error: summary.Failed);
        _testSummary = null;
        _testJob = null;
        _testCancel?.Dispose();
        _testCancel = null;
        _testQueue.Clear();
        _testPictures?.Forget();
    }

    private void CloseTests()
    {
        _testCancel?.Cancel();
        try { _testJob?.Wait(); }
        catch (AggregateException) { }
        _testPictures?.Dispose();
    }

    private void DrawTests()
    {
        FinishTestJob();
        if (!_testsOpen) return;
        if (_assetsDockId != 0) ImGui.SetNextWindowDockID(_assetsDockId, ImGuiCond.FirstUseEver);
        else ImGui.SetNextWindowSize(new Vector2(820, 320) * Scale, ImGuiCond.FirstUseEver);
        if (EditorWidgets.BeginPanel(TestsWindow, ref _testsOpen))
        {
            if (_tests is null && _testJob is null && _testError.Length == 0)
            {
                foreach (var result in GameTestReport.Read(TestOutput)?.Tests ?? []) _testResults[result.Name] = result;
                FindTests();
            }
            DrawTestToolbar();
            ImGui.Separator();
            var tests = _tests ?? [];
            if (_testError.Length > 0)
            {
                // The errors of a compiler can be long, and must not push the tests out of the panel.
                var room = ImGui.GetContentRegionAvail();
                var height = tests.Length == 0 ? 0 : MathF.Min(ImGui.CalcTextSize(_testError, false, room.X).Y + ImGui.GetStyle().ItemSpacing.Y, room.Y * .4f);
                if (ImGui.BeginChild("##testError", new(0, height))) EditorWidgets.ErrorText(_testError);
                ImGui.EndChild();
            }
            if (tests.Length == 0)
            {
                if (_testError.Length == 0) EditorWidgets.EmptyState(_testJob is not null ? "Looking for tests…" : $"No tests yet. Add a class that derives from GameTest to the {ScriptSources.TestRoot} folder of the project.");
            }
            else
            {
                var width = ImGui.GetContentRegionAvail().X;
                ImGui.BeginChild("##testRows", new(width * .42f, 0));
                foreach (var group in tests.Where(test => TextFilter.Matches(test.Name, _testSearch)).GroupBy(test => test.Class))
                {
                    ImGui.SetNextItemOpen(true, ImGuiCond.Once);
                    if (!EditorWidgets.TreeSection(EditorIcon.FileCode, $"{group.Key[(group.Key.LastIndexOf('.') + 1)..]} ({group.Count()})###{group.Key}")) continue;
                    foreach (var test in group) DrawTest(test);
                    ImGui.TreePop();
                }
                ImGui.EndChild();
                ImGui.SameLine();
                ImGui.BeginChild("##testDetails");
                if (Array.Find(tests, test => test.Name == _selectedTest) is { } selected) DrawTestDetails(selected);
                else EditorWidgets.EmptyState("Select a test to see its result.");
                ImGui.EndChild();
            }
        }
        EditorWidgets.EndPanel();
    }

    private void DrawTestToolbar()
    {
        var idle = _testJob is null;
        if (idle)
        {
            if (EditorWidgets.Toolbar(EditorIcon.Play, "Run all", enabled: _tests is { Length: > 0 })) RunTests(null);
            ImGui.SameLine();
            if (EditorWidgets.Toolbar(EditorIcon.SkipForward, "Run selected", enabled: _tests?.Any(test => test.Name == _selectedTest) == true)) RunTests([_selectedTest!]);
        }
        else if (EditorWidgets.Toolbar(EditorIcon.Square, "Stop")) _testCancel?.Cancel();
        ImGui.SameLine();
        if (EditorWidgets.Toolbar(EditorIcon.RotateCw, "Look for tests again", enabled: idle)) FindTests();
        ImGui.SameLine();
        var known = (_tests ?? []).Select(test => _testResults.GetValueOrDefault(test.Name)).OfType<GameTestResult>().ToArray();
        ImGui.AlignTextToFramePadding();
        EditorWidgets.ColoredText(Muted, _testQueue.IsEmpty ? $"{known.Count(result => result.Passed)} passed, {known.Count(result => !result.Passed)} failed" : $"Running, {_testQueue.Count} to go");
        if (_dirty)
        {
            ImGui.SameLine();
            ImGui.TextColored(Warning, "Unsaved changes are not tested");
        }
        if (ImGui.GetContentRegionAvail().X >= 700 * Scale) ImGui.SameLine();
        EditorWidgets.Search("##testSearch", "Search tests", ref _testSearch, 256);
    }

    private void DrawTest(GameTestCase test)
    {
        var result = _testResults.GetValueOrDefault(test.Name);
        var (icon, color) = _testQueue.ContainsKey(test.Name) ? (EditorIcon.Clock, Accent) : result is null ? (EditorIcon.CircleDashed, Muted)
            : result.Passed ? (EditorIcon.Check, EditorPalette.Green) : (EditorIcon.CircleX, Error);
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        if (EditorWidgets.SelectionRow(EditorWidgets.Label(icon, test.Method.Replace('_', ' ')) + "###" + test.Name, _selectedTest == test.Name)) _selectedTest = test.Name;
        ImGui.PopStyleColor();
        if (result?.Message is { } message && ImGui.IsItemHovered(ImGuiHoveredFlags.DelayShort)) EditorWidgets.SetTooltip(message);
        if (!EditorWidgets.BeginPopupContextItem()) return;
        if (ImGui.MenuItem("Run", "", false, _testJob is null)) RunTests([test.Name]);
        if (ImGui.MenuItem("Copy name")) ImGui.SetClipboardText(test.Name);
        ImGui.EndPopup();
    }

    private void DrawTestDetails(GameTestCase test)
    {
        if (_testResults.GetValueOrDefault(test.Name) is not { } result)
        {
            EditorWidgets.ColoredText(Muted, $"Not run yet. Starts in {test.Scene ?? _projectHeader.StartupScene}.");
            return;
        }
        EditorWidgets.ColoredText(result.Passed ? EditorPalette.Green : Error,
            FormattableString.Invariant($"{result.Outcome} in {result.Seconds:0.0} s, {result.Frames} frames. Started in {result.Scene}."));
        if (result.Message is { } message) EditorWidgets.WrappedText(message);
        foreach (var (frame, index) in result.Trace.Select((frame, index) => (frame, index)))
        {
            if (EditorWidgets.TextButton($"{DisplayName(frame.File)}:{frame.Line}##{index}", Accent, "Open in the code editor"))
                Try(() => OpenSource(frame.File, frame.Line));
            ImGui.SameLine();
        }
        if (EditorWidgets.TextButton("Log", Accent, "Open in the code editor")) Try(() => OpenSource(Path.Combine(TestOutput, result.Log), 1));
        if (result.Passed) return;

        var image = Array.Find(result.Images, image => !image.Passed);
        if (image is not null && _testJob is null)
        {
            ImGui.SameLine();
            if (EditorWidgets.TextButton("Keep the new picture", Accent, "Run the test again and make its pictures the references")) RunTests([test.Name], update: true);
        }
        (string Title, string? File)[] pictures = image is null ? [("When it failed", result.Capture)]
            : [("Now", image.Actual), ("Reference", image.Reference), ("Difference", image.Diff)];
        // The files of a test that runs again are being replaced.
        if (_testQueue.ContainsKey(test.Name)) return;
        _testPictures ??= new(Device, Ui);
        _testPictures.Draw([.. pictures.Where(picture => picture.File is not null).Select(picture => (picture.Title, Path.Combine(TestOutput, picture.File!)))], Muted, 8 * Scale);
    }
}

/// <summary>The pictures of the selected test, side by side in one texture.</summary>
internal sealed class TestPictures(GraphicsDevice device, DebugUi ui) : IDisposable
{
    private const int Width = 640;
    private const int Height = 360;

    private string _shown = "";
    private Texture? _texture;
    private nint _image;

    /// <summary>Reads the files again at the next <see cref="Draw"/>.</summary>
    public void Forget() => _shown = "";

    public void Draw(IReadOnlyList<(string Title, string File)> pictures, Vector4 color, float gap)
    {
        if (pictures.Count == 0) return;
        var key = string.Join('|', pictures.Select(picture => picture.File));
        if (key != _shown)
        {
            _shown = key;
            Read(pictures);
        }
        if (_texture is null) return;
        // As large as fits, three in a row or fewer.
        var width = MathF.Min(Width, MathF.Max(120, (ImGui.GetContentRegionAvail().X - gap * (pictures.Count - 1)) / pictures.Count));
        for (var index = 0; index < pictures.Count; index++)
        {
            if (index > 0) ImGui.SameLine(0, gap);
            ImGui.BeginGroup();
            EditorWidgets.ColoredText(color, pictures[index].Title);
            ImGui.Image(_image, new(width, width * Height / Width), new((float)index / pictures.Count, 0), new((index + 1f) / pictures.Count, 1));
            ImGui.EndGroup();
        }
    }

    private void Read(IReadOnlyList<(string Title, string File)> pictures)
    {
        var stride = pictures.Count * Width;
        var pixels = new byte[stride * Height * 4];
        for (var index = 0; index < pictures.Count; index++)
        {
            byte[] small;
            try
            {
                var picture = Picture.Load(pictures[index].File);
                small = Contain(picture);
            }
            catch (Exception error) when (error is not OutOfMemoryException)
            {
                Log.Warning($"Test picture '{pictures[index].File}': {error.Message}");
                continue;
            }
            for (var row = 0; row < Height; row++) small.AsSpan(row * Width * 4, Width * 4).CopyTo(pixels.AsSpan((row * stride + index * Width) * 4));
        }
        var previous = _texture;
        _texture = new Texture(device, stride, Height, pixels, name: "Test pictures");
        if (previous is null) _image = ui.RegisterTexture(_texture);
        else
        {
            device.WaitIdle();
            ui.ReplaceTexture(_image, _texture);
            previous.Dispose();
        }
    }

    /// <summary>The whole picture in the middle of a cell, which stays clear around it.</summary>
    private static byte[] Contain(Picture picture)
    {
        var scale = Math.Min((double)Width / picture.Width, (double)Height / picture.Height);
        var (width, height) = (Math.Max(1, (int)(picture.Width * scale)), Math.Max(1, (int)(picture.Height * scale)));
        var small = TemplatePreviews.Fit(picture.Rgba, picture.Width, picture.Height, width, height);
        if (width == Width && height == Height) return small;
        var cell = new byte[Width * Height * 4];
        for (var row = 0; row < height; row++)
            small.AsSpan(row * width * 4, width * 4).CopyTo(cell.AsSpan((((Height - height) / 2 + row) * Width + (Width - width) / 2) * 4));
        return cell;
    }

    public void Dispose() => _texture?.Dispose();
}
