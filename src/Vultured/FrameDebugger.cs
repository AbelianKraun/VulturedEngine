#if !VULTURED_DISTRIBUTION
using ImGuiNET;

namespace Vultured;

/// <summary>Shared by the desktop stats overlay and the editor profiler.</summary>
internal sealed class FrameDebugger : IDisposable
{
    private readonly float[] _plot = new float[180];
    private FrameCapture? _capture;
    private GpuFrame? _baseline;
    private int _selected;
    private int _step;

    public void Draw(FrameTimings timings)
    {
        if (_capture is not { } capture)
        {
            if (ImGui.Button("Record GPU frames")) _capture = timings.Capture(_plot.Length);
            return;
        }
        if (ImGui.Button("Stop and clear"))
        {
            Dispose();
            return;
        }
        ImGui.SameLine();
        if (ImGui.Button(capture.Paused ? "Resume" : "Pause")) capture.Paused = !capture.Paused;
        if (capture.Count == 0)
        {
            ImGui.TextWrapped("Waiting for GPU timestamps. Some graphics queues do not expose them.");
            return;
        }
        for (var i = 0; i < capture.Count; i++) _plot[i] = capture[i].DurationMs;
        ImGui.PlotLines("##gpuHistory", ref _plot[0], capture.Count, 0, "GPU frame (ms)", 0, float.MaxValue, new(-1, 64));
        if (!capture.Paused) _selected = capture.Count - 1;
        if (ImGui.SliderInt("Frame", ref _selected, 0, capture.Count - 1)) capture.Paused = true;
        var frame = capture[_selected];
        if (ImGui.Button("Set baseline")) _baseline = frame;
        ImGui.SameLine();
        ImGui.TextUnformatted($"#{frame.Number}  {frame.DurationMs:F3} ms");
        if (_baseline is { } baseline)
        {
            ImGui.TextUnformatted($"vs #{baseline.Number}  {frame.DurationMs - baseline.DurationMs:+0.000;-0.000;0.000} ms");
            if (ImGui.SmallButton("Clear baseline")) _baseline = null;
        }
        if (frame.Events.Count == 0) return;
        _step = Math.Min(_step, frame.Events.Count - 1);
        if (ImGui.SliderInt("Event", ref _step, 0, frame.Events.Count - 1)) capture.Paused = true;
        var current = frame.Events[_step];
        ImGui.TextWrapped($"{current.Name} · {current.StartMs:F3} to {current.StartMs + current.DurationMs:F3} ms");
        if (!ImGui.BeginTable("##events", 4, ImGuiTableFlags.Resizable | ImGuiTableFlags.RowBg)) return;
        ImGui.TableSetupColumn("GPU event");
        ImGui.TableSetupColumn("Start (ms)");
        ImGui.TableSetupColumn("Time (ms)");
        ImGui.TableSetupColumn("Delta (ms)");
        ImGui.TableHeadersRow();
        for (var i = 0; i < frame.Events.Count; i++)
        {
            var item = frame.Events[i];
            ImGui.TableNextRow();
            ImGui.TableSetColumnIndex(0);
            if (ImGui.Selectable($"{i}  {item.Name}", _step == i, ImGuiSelectableFlags.SpanAllColumns))
            {
                _step = i;
                capture.Paused = true;
            }
            ImGui.TableSetColumnIndex(1);
            ImGui.TextUnformatted($"{item.StartMs:F3}");
            ImGui.TableSetColumnIndex(2);
            ImGui.TextUnformatted($"{item.DurationMs:F3}");
            ImGui.TableSetColumnIndex(3);
            if (_baseline is { } reference && reference.Events.Count > i && reference.Events[i].Name == item.Name)
                ImGui.TextUnformatted($"{item.DurationMs - reference.Events[i].DurationMs:+0.000;-0.000;0.000}");
        }
        ImGui.EndTable();
    }

    public void Dispose()
    {
        _capture?.Dispose();
        _capture = null;
        _baseline = null;
        _selected = _step = 0;
    }
}
#endif
