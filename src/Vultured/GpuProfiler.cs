using System.Diagnostics;
using System.Globalization;
using System.Text;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>Per-frame durations in milliseconds, by name: GPU passes and CPU phases.</summary>
public sealed class FrameTimings
{
    /// <summary>Samples kept per series; the summary covers at most this many recent frames.</summary>
    private const int Capacity = 16384;

    /// <summary>Frames ignored at start-up, while pipelines, caches and clocks settle.</summary>
    private const int WarmupFrames = 60;

    public sealed class Series(string group, string name, bool includeWarmup = false)
    {
        private readonly float[] _samples = new float[Capacity];
        private readonly int _warmupFrames = includeWarmup ? 0 : WarmupFrames;
        private int _added;

        public string Group { get; } = group;
        public string Name { get; } = name;

        /// <summary>Exponential moving average, for display.</summary>
        public float Recent { get; private set; }
        internal float Last { get; private set; }

        /// <summary>Samples kept, warm-up excluded.</summary>
        public int Count => Math.Clamp(_added - _warmupFrames, 0, Capacity);

        /// <summary>Copies the newest samples, oldest first. Warm-up follows this series' percentile policy.</summary>
        public int CopyRecent(Span<float> destination)
        {
            var count = Math.Min(destination.Length, Count);
            if (count == 0) return 0;
            var start = (_added - _warmupFrames - count) % Capacity;
            var first = Math.Min(count, Capacity - start);
            _samples.AsSpan(start, first).CopyTo(destination);
            _samples.AsSpan(0, count - first).CopyTo(destination[first..]);
            return count;
        }

        internal void Add(float ms)
        {
            Last = ms;
            Recent = _added == 0 ? ms : Recent + (ms - Recent) * 0.05f;
            if (_added >= _warmupFrames) _samples[(_added - _warmupFrames) % Capacity] = ms;
            _added++;
        }

        /// <summary>The value below which <paramref name="fraction"/> of the kept samples fall.</summary>
        public float Percentile(float fraction)
        {
            if (Count == 0) return 0;
            var sorted = _samples[..Count];
            Array.Sort(sorted);
            return sorted[(int)Math.Round(fraction * (Count - 1))];
        }
    }

    private readonly Dictionary<string, Series> _byName = [];
    private readonly List<Series> _all = [];
    private readonly List<FrameCapture> _captures = [];

    /// <summary>Record completed GPU frames without waiting for the renderer. Dispose to stop recording.</summary>
    public FrameCapture Capture(int capacity = 180)
    {
        var capture = new FrameCapture(this, capacity);
        _captures.Add(capture);
        return capture;
    }

    internal bool Recording => _captures.Exists(static capture => !capture.Paused);
    internal void StopCapture(FrameCapture capture) => _captures.Remove(capture);
    internal void Publish(GpuFrame frame)
    {
        foreach (var capture in _captures) capture.Record(frame);
    }

    /// <summary>Series in the order they were first reported.</summary>
    public IReadOnlyList<Series> All => _all;

    /// <summary>Milliseconds the graphics card worked on the last frame it finished, or null when it has no clock.</summary>
    internal float? LastGpuFrame => _byName.TryGetValue("Frame", out var frame) ? frame.Last : null;

    internal void Add(string group, string name, double ms, bool includeWarmup = false)
    {
        if (!_byName.TryGetValue(name, out var series))
        {
            series = new Series(group, name, includeWarmup);
            _byName.Add(name, series);
            _all.Add(series);
        }
        series.Add((float)ms);
    }

    /// <summary>Forgets every series, so the summary covers the frames from here on.</summary>
    internal void Restart()
    {
        _byName.Clear();
        _all.Clear();
    }

    /// <summary>Records the CPU time since <paramref name="start"/> under <paramref name="name"/> and returns now.</summary>
    public long Lap(string name, long start)
    {
        var now = Stopwatch.GetTimestamp();
        Add("CPU", name, Stopwatch.GetElapsedTime(start, now).TotalMilliseconds);
        return now;
    }

    /// <summary>One line per series: median and 95th percentile. tools/perf.ps1 parses the "timing:" lines.</summary>
    public string Summary()
    {
        var text = new StringBuilder();
        foreach (var s in _all)
            text.AppendLine(string.Create(CultureInfo.InvariantCulture,
                $"timing: {s.Group} | {s.Name} | {s.Percentile(0.5f):F3} | {s.Percentile(0.95f):F3} | {s.Count}"));
        return text.ToString().TrimEnd();
    }
}

/// <summary>
/// Times GPU passes with timestamp queries. Each frame slot owns a range of queries, read back when the slot
/// comes round again: its fence has been waited on by then, so the read never stalls.
/// Scopes must not nest; their sum against <c>Frame</c> shows what the barriers between them cost.
/// </summary>
internal sealed unsafe class GpuProfiler : IDisposable
{
    private const int MaxScopes = 255; // Plus the whole-frame scope: 512 queries per slot.
    private const uint QueriesPerSlot = (MaxScopes + 1) * 2;

    private sealed class Slot
    {
        public readonly List<(string Name, bool IncludeInTotal, bool IncludeWarmup, bool CaptureOnly)> Scopes = [];
        /// <summary>The capture of the frame, which gets the times.</summary>
        public FrameRecorder? Recorder;
        public bool Pending;
        public long Number;
    }

    private readonly Vk _vk;
    private readonly Device _device;
    private readonly QueryPool _pool;
    private readonly double _msPerTick;
    private readonly ulong _validMask;
    private readonly Slot[] _slots;
    private readonly FrameTimings _timings;
    private readonly ulong[] _results = new ulong[QueriesPerSlot];
    private readonly Dictionary<(string Name, bool IncludeWarmup), double> _passTotals = [];
    private uint _base; // First query of the slot being recorded.
    private long _submitted;
    private Slot? _recording;
    public bool SuppressPasses { get; set; }

    /// <summary>Hears of every pass of the frame, also of suppressed ones, which are then timed for it alone.</summary>
    public FrameRecorder? Recorder { get; set; }

    public GpuProfiler(GraphicsDevice gd, int slots, FrameTimings timings)
    {
        _vk = gd.Vk;
        _device = gd.Device;
        _timings = timings;
        _slots = new Slot[slots];
        for (var i = 0; i < slots; i++) _slots[i] = new Slot();

        _vk.GetPhysicalDeviceProperties(gd.PhysicalDevice, out var properties);
        _msPerTick = properties.Limits.TimestampPeriod / 1e6;
        uint familyCount = 0;
        _vk.GetPhysicalDeviceQueueFamilyProperties(gd.PhysicalDevice, ref familyCount, null);
        var families = stackalloc QueueFamilyProperties[(int)familyCount];
        _vk.GetPhysicalDeviceQueueFamilyProperties(gd.PhysicalDevice, ref familyCount, families);
        var validBits = families[gd.QueueFamily].TimestampValidBits;
        if (validBits == 0)
        {
            Log.Warning("The graphics queue has no timestamps: GPU pass times are off.");
            return;
        }
        _validMask = validBits >= 64 ? ulong.MaxValue : (1UL << (int)validBits) - 1;

        var info = new QueryPoolCreateInfo
        {
            SType = StructureType.QueryPoolCreateInfo,
            QueryType = QueryType.Timestamp,
            QueryCount = QueriesPerSlot * (uint)slots,
        };
        _vk.CreateQueryPool(_device, in info, null, out _pool).ThrowOnError("vkCreateQueryPool");
        gd.SetName(ObjectType.QueryPool, _pool.Handle, "GPU profiler");
    }

    private bool Enabled => _pool.Handle != 0;

    /// <summary>Reads the slot's previous frame. Call after waiting on the slot's fence.</summary>
    public void Collect(int slot)
    {
        var s = _slots[slot];
        if (!s.Pending) return;
        s.Pending = false;
        var count = 2 + 2 * (uint)s.Scopes.Count;
        fixed (ulong* results = _results)
        {
            var read = _vk.GetQueryPoolResults(_device, _pool, (uint)slot * QueriesPerSlot, count,
                count * sizeof(ulong), results, sizeof(ulong), QueryResultFlags.Result64Bit);
            if (read != Result.Success) return; // Not ready: cannot happen after the fence, but never block on it.
        }
        _timings.Add("GPU", "Frame", Ms(0));
        s.Recorder?.Measured((float)Ms(0), scope => (float)Ms(2 + 2 * scope));
        s.Recorder = null;
        var events = _timings.Recording ? new List<GpuEvent>(s.Scopes.Count) : null;
        _passTotals.Clear();
        var sum = 0.0;
        for (var i = 0; i < s.Scopes.Count; i++)
        {
            var ms = Ms(2 + 2 * i);
            var (name, includeInTotal, includeWarmup, captureOnly) = s.Scopes[i];
            if (captureOnly) continue;
            if (events is not null)
            {
                var offset = ((_results[2 + 2 * i] - _results[0]) & _validMask) * _msPerTick;
                events.Add(new(name, (float)offset, (float)ms));
            }
            if (includeInTotal) sum += ms;
            var pass = (name, includeWarmup);
            _passTotals[pass] = _passTotals.GetValueOrDefault(pass) + ms;
        }
        foreach (var (pass, ms) in _passTotals) _timings.Add("GPU", pass.Name, ms, pass.IncludeWarmup);
        _timings.Add("GPU", "Sum of passes", sum);
        if (events is not null) _timings.Publish(new(s.Number, (float)Ms(0), events.AsReadOnly()));
    }

    private double Ms(int begin) => ((_results[begin + 1] - _results[begin]) & _validMask) * _msPerTick;

    /// <summary>Resets the slot's queries and starts the whole-frame scope. Call first in the command buffer.</summary>
    public void BeginFrame(CommandBuffer cmd, int slot)
    {
        if (!Enabled) return;
        _recording = _slots[slot];
        _recording.Number = ++_submitted;
        _recording.Scopes.Clear();
        _recording.Recorder = Recorder;
        _recording.Pending = true;
        _base = (uint)slot * QueriesPerSlot;
        _vk.CmdResetQueryPool(cmd, _pool, _base, QueriesPerSlot);
        _vk.CmdWriteTimestamp2(cmd, PipelineStageFlags2.AllCommandsBit, _pool, _base);
    }

    /// <summary>Ends the whole-frame scope. Call last in the command buffer.</summary>
    public void EndFrame(CommandBuffer cmd)
    {
        if (_recording is null) return;
        _vk.CmdWriteTimestamp2(cmd, PipelineStageFlags2.AllCommandsBit, _pool, _base + 1);
        _recording = null;
    }

    /// <summary>Starts a pass. Returns the handle for <see cref="End"/>, or -1 when not timed.</summary>
    /// <param name="listed">False keeps it out of a capture, for a pass that only adds up others.</param>
    public int Begin(CommandBuffer cmd, string name, bool includeInTotal = true, bool includeWarmup = false, bool listed = true)
    {
        var scope = SuppressPasses && Recorder is null ? -1 : Time(cmd, name, includeInTotal, includeWarmup, captureOnly: SuppressPasses);
        return Recorder is { } recorder && listed ? FirstRecorded - recorder.BeginPass(name, scope) : scope;
    }

    /// <summary>Starts a pass that only a capture shows, such as the view that the passes in it belong to.</summary>
    public int BeginGroup(CommandBuffer cmd, string name) => Recorder is { } recorder
        ? FirstRecorded - recorder.BeginPass(name, Time(cmd, name, includeInTotal: false, includeWarmup: false, captureOnly: true)) : -1;

    /// <summary>Handles from here down are passes of the capture.</summary>
    private const int FirstRecorded = -2;

    private int Time(CommandBuffer cmd, string name, bool includeInTotal, bool includeWarmup, bool captureOnly)
    {
        if (_recording is not { } slot || slot.Scopes.Count == MaxScopes) return -1;
        slot.Scopes.Add((name, includeInTotal, includeWarmup, captureOnly));
        var scope = slot.Scopes.Count - 1;
        _vk.CmdWriteTimestamp2(cmd, PipelineStageFlags2.AllCommandsBit, _pool, _base + 2 + 2 * (uint)scope);
        return scope;
    }

    public void End(CommandBuffer cmd, int scope)
    {
        if (scope <= FirstRecorded && Recorder is { } recorder)
        {
            recorder.EndPass(FirstRecorded - scope);
            scope = recorder.ScopeOf(FirstRecorded - scope);
        }
        if (scope < 0 || _recording is null) return;
        _vk.CmdWriteTimestamp2(cmd, PipelineStageFlags2.AllCommandsBit, _pool, _base + 3 + 2 * (uint)scope);
    }

    public void Dispose()
    {
        if (Enabled) _vk.DestroyQueryPool(_device, _pool, null);
    }
}
