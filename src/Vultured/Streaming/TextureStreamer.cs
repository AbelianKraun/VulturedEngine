using System.Diagnostics;
using Silk.NET.Vulkan;

namespace Vultured;

/// <summary>
/// Keeps the levels of the streamed textures of a device within the budget. The renderer says what the cameras see
/// (<see cref="See"/>), <see cref="TextureBudget"/> decides, a thread of the pool reads the package into memory the graphics card
/// copies from, and each frame records a limited amount of those copies.
/// </summary>
internal sealed unsafe class TextureStreamer : TextureStreaming.IBackend, IDisposable
{
    private const int MaxLoads = 4, MaxFailures = 3, RetryFrames = 300, PlanEvery = 8;
    private const long MaxLoading = 64L << 20;

    private readonly GraphicsDevice _gd;
    private readonly List<Texture> _streamed = [];
    private readonly Dictionary<Texture, string> _resident = new(ReferenceEqualityComparer.Instance);
    private readonly List<TextureLoad> _loads = [];
    // Neither goes before the copies that need it are recorded.
    private readonly List<((Image, GpuAllocation, ImageView) Image, TextureLoad? After)> _retired = [];
    private readonly List<(GpuBuffer Buffer, TextureLoad After)> _retiredStaging = [];
    private readonly List<(string Texture, string Message)> _problems = [];
    private TextureDemand[] _demands = [];
    private int[] _targets = [];
    private long _frame;
    private bool _changed;
    private bool _disposed;

    public TextureStreamer(GraphicsDevice gd)
    {
        _gd = gd;
        Api = new(this);
        gd.Vk.GetPhysicalDeviceMemoryProperties(gd.PhysicalDevice, out var memory);
        ulong local = 0;
        for (var heap = 0; heap < memory.MemoryHeapCount; heap++)
            if ((memory.MemoryHeaps[heap].Flags & MemoryHeapFlags.DeviceLocalBit) != 0) local = Math.Max(local, memory.MemoryHeaps[heap].Size);
        Api.AutomaticBudget = DeviceBudget = (long)(local / 2);
    }

    public TextureStreaming Api { get; }
    internal long DeviceBudget { get; }
    internal bool Streams => _streamed.Count > 0;

    /// <summary>What went wrong with the files of textures since the last call.</summary>
    internal (string Texture, string Message)[] TakeProblems()
    {
        if (_problems.Count == 0) return [];
        var problems = _problems.ToArray();
        _problems.Clear();
        return problems;
    }

    // Textures come and go

    /// <param name="obstacle">Why it stays whole; null for a texture that streams.</param>
    public void Add(Texture texture, string? obstacle)
    {
        if (obstacle is null)
        {
            _streamed.Add(texture);
            Api.IsSharp = false; // Until a frame has looked.
        }
        else _resident[texture] = obstacle;
        _changed = true;
    }

    public void Remove(Texture texture)
    {
        _resident.Remove(texture);
        if (texture.Streaming is not { } streamed) return;
        _streamed.Remove(texture);
        Cancel(streamed);
        // Its image goes with the texture. A frame that is not drawn, as in a minimized window, leaves the copies into it waiting.
        if (streamed.Load is { Recorded: false } shown) shown.Abandoned = true;
        foreach (var request in streamed.Requests.ToArray()) request.Finish(whole: false);
        streamed.Requests.Clear();
        _changed = true;
    }

    /// <summary>Loads the rest of a texture now and streams it no more.</summary>
    public void Keep(Texture texture, string reason)
    {
        var streamed = texture.Streaming!;
        streamed.Kept = reason;
        _streamed.Remove(texture);
        _resident[texture] = reason;
        Cancel(streamed);
        try
        {
            if (streamed.Loaded > 0) Replace(texture, 0);
            texture.KeepBlitData();
        }
        catch (Exception error) when (error is not OutOfMemoryException) { Fail(texture, error); }
        foreach (var request in streamed.Requests) request.Finish(streamed.Loaded == 0);
        streamed.Requests.Clear();
        _changed = true;
    }

    public void Request(TextureRequest request)
    {
        var texture = request.Texture;
        if (texture.IsDisposed) request.Finish(whole: false);
        else if (texture.Streaming is { Active: true } streamed)
        {
            streamed.Requests.Add(request);
            streamed.RetryAt = 0;
            _changed = true;
        }
        else request.Finish(whole: texture.Streaming is not { Loaded: > 0 });
    }

    public void Release(TextureRequest request)
    {
        request.Texture.Streaming?.Requests.Remove(request);
        _changed = true;
    }

    // What the cameras see

    /// <summary>Whether this frame plans, which starts what is seen anew. Not every frame does: planning looks at everything drawn.</summary>
    public bool BeginPlan()
    {
        if (_streamed.Count == 0) return false;
        if (!_changed && !Api.Synchronous && !Api.IsWaiting && _frame % PlanEvery != 0) return false;
        foreach (var texture in _streamed)
        {
            var streamed = texture.Streaming!;
            streamed.Visible = streamed.Near = streamed.Tail;
        }
        return true;
    }

    /// <param name="texels">Texture sizes per pixel where the texture is seen closest, in the direction with fewest; 0 for all of it.</param>
    public static void See(StreamedLevels streamed, float texels, bool visible)
    {
        var level = TextureBudget.Level(texels, streamed.Tail);
        if (visible) streamed.Visible = Math.Min(streamed.Visible, level);
        else streamed.Near = Math.Min(streamed.Near, level);
    }

    /// <summary>Moves the loads on and starts new ones. Once a frame, before the descriptor sets of the materials are written.</summary>
    /// <param name="planned">What <see cref="BeginPlan"/> said.</param>
    /// <param name="seen">False when something in view has not been measured yet.</param>
    public void Update(QualityTier tier, bool planned, bool seen)
    {
        var start = Stopwatch.GetTimestamp();
        FreeRetired();
        Api.Uploaded = 0;
        Api.AutomaticBudget = tier.TextureMemory >= QualityTier.MaxTextureMemory ? DeviceBudget : Math.Min(DeviceBudget, (long)tier.TextureMemory << 20);
        Advance();
        if (planned)
        {
            // What could not be measured in time is looked at again in the next frame.
            _changed = !seen;
            Plan();
            if (Api.Synchronous) ApplyNow();
        }
        if (!Api.Synchronous) StartLoads();
        Report(planned, seen);
        Api.EndFrame();
        _frame++;
        Api.Milliseconds = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Api.PeakMilliseconds = Math.Max(Api.PeakMilliseconds, Api.Milliseconds);
    }

    private long ResidentBytes()
    {
        long bytes = 0;
        foreach (var texture in _resident.Keys) bytes += (long)texture.GpuBytes;
        return bytes;
    }

    private void Plan()
    {
        if (_demands.Length < _streamed.Count) (_demands, _targets) = (new TextureDemand[_streamed.Count * 2], new int[_streamed.Count * 2]);
        for (var i = 0; i < _streamed.Count; i++)
        {
            var streamed = _streamed[i].Streaming!;
            _demands[i] = new(streamed.Bytes, streamed.Tail, streamed.Loaded, streamed.Visible, streamed.Near, streamed.Priority, streamed.Requests.Count > 0);
        }
        TextureBudget.Plan(_demands.AsSpan(0, _streamed.Count), Api.Enabled ? Math.Max(0, Api.Budget - ResidentBytes()) : long.MaxValue, _targets);
        for (var i = 0; i < _streamed.Count; i++) _streamed[i].Streaming!.Target = _targets[i];
    }

    /// <summary>Does the whole plan before the frame is drawn.</summary>
    private void ApplyNow()
    {
        foreach (var texture in _streamed)
        {
            var streamed = texture.Streaming!;
            if (streamed.Loaded == streamed.Target || _frame < streamed.RetryAt) continue;
            Cancel(streamed);
            try
            {
                Replace(texture, streamed.Target);
                Api.Uploaded += streamed.Bytes[streamed.Target];
            }
            catch (Exception error) when (error is not OutOfMemoryException) { Fail(texture, error); }
        }
    }

    private void Replace(Texture texture, int first)
    {
        var old = texture.LoadNow(first);
        // A change the last frame showed may not have been recorded yet, and its copies still need the image.
        _retired.Add((old, texture.Streaming!.Load));
        texture.Streaming.Load = null;
    }

    private void StartLoads()
    {
        long used = ResidentBytes(), staged = 0;
        foreach (var texture in _streamed)
        {
            var streamed = texture.Streaming!;
            used += streamed.Bytes[streamed.Load is { Shown: false } load ? Math.Min(load.First, streamed.Loaded) : streamed.Loaded];
        }
        foreach (var load in _loads) staged += (long)(load.Staging?.Size ?? (ulong)Math.Max(0, load.Texture.Streaming!.Bytes[load.First] - load.Texture.Streaming.Bytes[load.Texture.Streaming.Loaded]));
        var budget = Api.Enabled ? Api.Budget : long.MaxValue;
        while (_loads.Count < MaxLoads && Next(used, budget) is { } texture)
        {
            var streamed = texture.Streaming!;
            var added = streamed.Bytes[streamed.Target] - streamed.Bytes[streamed.Loaded];
            if (added > 0 && staged > 0 && staged + added > MaxLoading) return;
            if (added > 0) (used, staged) = (used + added, staged + added);
            Start(texture, streamed.Target);
        }
    }

    /// <summary>What to change next: first what frees memory, then the texture in view that is blurred most, then the others.</summary>
    private Texture? Next(long used, long budget)
    {
        Texture? best = null;
        var bestRank = int.MinValue;
        foreach (var texture in _streamed)
        {
            var streamed = texture.Streaming!;
            if (streamed.Target == streamed.Loaded || streamed.Load is { Recorded: false } || _frame < streamed.RetryAt) continue;
            int rank;
            if (streamed.Target > streamed.Loaded) rank = 1000;
            else
            {
                var added = streamed.Bytes[streamed.Target] - streamed.Bytes[streamed.Loaded];
                if (used + added > budget && streamed.Requests.Count == 0) continue;
                rank = (streamed.Requests.Count > 0 ? 500 : streamed.Loaded > streamed.Visible ? 200 + (streamed.Loaded - streamed.Visible) * 4
                    : streamed.Loaded > streamed.Near ? 100 + streamed.Loaded - streamed.Near : 0) + streamed.Priority;
            }
            if (rank > bestRank) (best, bestRank) = (texture, rank);
        }
        return best;
    }

    private void Start(Texture texture, int first)
    {
        var streamed = texture.Streaming!;
        var load = streamed.Load = new(texture, first);
        var end = streamed.Loaded;
        _loads.Add(load);
        load.Work = Task.Run(() =>
        {
            (load.Image, load.Allocation, load.View) = texture.MakeLevels(first);
            if (first >= end) return;
            load.Staging = texture.StagingFor(first, end);
            streamed.Read(first, end, (byte*)load.Staging.Map());
        });
    }

    // Loads on their way

    /// <summary>Records the copies of the loads that were read, up to the limit of a frame.</summary>
    private void Advance()
    {
        long left = Api.UploadBytesPerFrame;
        for (var i = 0; i < _loads.Count; i++)
        {
            var load = _loads[i];
            if (!load.Work!.IsCompleted) continue;
            if (load.Cancelled || load.Work.IsFaulted)
            {
                if (load.Work.Exception is { } error && !load.Cancelled) Fail(load.Texture, error.InnerException ?? error);
                if (ReferenceEquals(load.Texture.Streaming!.Load, load)) load.Texture.Streaming.Load = null;
                load.Cancelled = true;
                Retire(load);
                _loads.RemoveAt(i--);
                continue;
            }
            if (left <= 0) continue;
            left -= Upload(load, left);
            if (load.Shown) _loads.RemoveAt(i--);
        }
        Api.Uploaded = Api.UploadBytesPerFrame - left;
    }

    /// <summary>Queues up to <paramref name="limit"/> bytes of copies, at least one row, and shows the image once all of it is there.</summary>
    private long Upload(TextureLoad load, long limit)
    {
        var texture = load.Texture;
        var streamed = texture.Streaming!;
        var end = Math.Max(streamed.Loaded, load.First);
        var copies = new List<(ulong Offset, int Level, int Row, int Rows)>();
        long copied = 0;
        while (load.Level < end && (copied < limit || copies.Count == 0))
        {
            var rows = texture.RowsOf(load.Level);
            var rowBytes = streamed.LevelBytes(load.Level) / rows;
            var count = (int)Math.Clamp((limit - copied) / rowBytes, copied == 0 ? 1 : 0, rows - load.Rows);
            if (count == 0) break;
            copies.Add(((ulong)(streamed.Bytes[load.First] - streamed.Bytes[load.Level]), load.Level, load.Rows, count));
            copied += count * rowBytes;
            if ((load.Rows += count) == rows) (load.Level, load.Rows) = (load.Level + 1, 0);
        }
        var begins = !load.Begun;
        load.Begun = true;
        if (load.Level < end)
        {
            _gd.QueueTextureUpdate((cmd, _) => Record(cmd));
            return copied;
        }
        var from = streamed.Loaded;
        var old = texture.Swap(load.Image, load.Allocation, load.View, load.First);
        load.Shown = true;
        streamed.Failures = 0;
        _retired.Add((old, load));
        if (load.Staging is { } staging) _retiredStaging.Add((staging, load));
        _gd.QueueTextureUpdate((cmd, _) =>
        {
            if (!load.Abandoned)
            {
                Record(cmd);
                texture.CopyShared(cmd, old.Item1, from, load.Image, load.First);
                texture.Finish(cmd, load.Image, load.First);
            }
            load.Recorded = true;
        });
        return copied;

        void Record(CommandBuffer cmd)
        {
            if (load.Cancelled || load.Abandoned) return;
            if (begins) texture.Prepare(cmd, load.Image, load.First);
            foreach (var (offset, level, row, rows) in copies) texture.CopyRows(cmd, load.Staging!, offset, load.Image, level, load.First, row, rows);
        }
    }

    /// <summary>Gives up a load that no frame shows yet. One that is shown is recorded as planned.</summary>
    private static void Cancel(StreamedLevels streamed)
    {
        if (streamed.Load is { Shown: false } load)
        {
            load.Cancelled = true;
            streamed.Load = null;
        }
    }

    private void Retire(TextureLoad load)
    {
        if (load.View.Handle != 0) _retired.Add(((load.Image, load.Allocation, load.View), null));
        if (load.Staging is { } staging) _retiredStaging.Add((staging, load));
    }

    private static bool Waits(TextureLoad? load) => load is { Shown: true, Recorded: false };

    /// <summary>
    /// Hands what the last frame may still have used to the device, which frees it when the graphics card is done. Not sooner:
    /// waiting for the queue frees what the device holds, and that can happen while the frame that uses it is being recorded.
    /// </summary>
    private void FreeRetired()
    {
        for (var i = _retired.Count - 1; i >= 0; i--)
        {
            var (image, after) = _retired[i];
            if (Waits(after)) continue;
            _gd.DeferDestroy(() => Texture.Free(_gd, image));
            _retired.RemoveAt(i);
        }
        for (var i = _retiredStaging.Count - 1; i >= 0; i--)
        {
            if (Waits(_retiredStaging[i].After)) continue;
            _retiredStaging[i].Buffer.Dispose();
            _retiredStaging.RemoveAt(i);
        }
    }

    private void Fail(Texture texture, Exception error)
    {
        var streamed = texture.Streaming!;
        streamed.RetryAt = ++streamed.Failures >= MaxFailures ? long.MaxValue : _frame + RetryFrames;
        if (streamed.Failures > 1) return;
        var name = texture.Key ?? "An image of a model";
        var message = $"The texture cannot stream and stays at {CookedTexture.Dimension(texture.Width, streamed.Loaded)} x {CookedTexture.Dimension(texture.Height, streamed.Loaded)}: {error.Message}";
        Log.Warning($"{name}: {message}");
        _problems.Add((name, message));
    }

    // Reports

    private void Report(bool planned, bool seen)
    {
        long streamedBytes = 0, wanted = 0;
        int loading = 0;
        var sharp = seen;
        foreach (var texture in _streamed)
        {
            var streamed = texture.Streaming!;
            streamedBytes += streamed.Bytes[streamed.Loaded];
            wanted += streamed.Bytes[streamed.Requests.Count > 0 ? 0 : streamed.Visible];
            if (streamed.Load is { Shown: false }) loading++;
            // Better is not coming for a file that cannot be read.
            if (streamed.Loaded > streamed.Target && streamed.Loaded > streamed.Visible && streamed.RetryAt <= _frame) sharp = false;
            if (streamed.Loaded == 0 || streamed.RetryAt > _frame)
                foreach (var request in streamed.Requests) if (!request.Ready.IsCompleted) request.Finish(streamed.Loaded == 0);
        }
        var resident = ResidentBytes();
        (Api.Streamed, Api.Used, Api.Wanted) = (streamedBytes, streamedBytes + resident, wanted + resident);
        (Api.StreamedCount, Api.ResidentCount, Api.Loading) = (_streamed.Count, _resident.Count, loading);
        if (planned || _streamed.Count == 0) Api.IsSharp = sharp;
    }

    /// <summary>The lines of the statistics windows.</summary>
    internal IEnumerable<string> Describe()
    {
        yield return FormattableString.Invariant($"Texture memory: {Api.Used / 1048576d:N1} of {Api.Budget / 1048576d:N0} MiB, {Api.Wanted / 1048576d:N1} wanted");
        yield return FormattableString.Invariant($"Streamed: {Api.StreamedCount} in {Api.Streamed / 1048576d:N1} MiB, {Api.Loading} loading, {Api.ResidentCount} whole");
        yield return FormattableString.Invariant($"Streaming: {Api.Milliseconds:F2} ms, at most {Api.PeakMilliseconds:F2} ms, {Api.Uploaded / 1048576d:N1} MiB copied");
    }

    public IReadOnlyList<TextureResidency> List()
    {
        var list = new List<TextureResidency>(_streamed.Count + _resident.Count);
        foreach (var texture in _streamed)
        {
            var streamed = texture.Streaming!;
            list.Add(new(texture.Key, texture.Width, texture.Height, (int)texture.MipLevels, streamed.Loaded, streamed.Visible, streamed.Target,
                streamed.Bytes[streamed.Loaded], streamed.Bytes[0], streamed.Priority, null));
        }
        foreach (var (texture, reason) in _resident)
            list.Add(new(texture.Key, texture.Width, texture.Height, (int)texture.MipLevels, texture.Streaming?.Loaded ?? 0, 0, 0,
                (long)texture.GpuBytes, (long)texture.GpuBytes, texture.Streaming?.Priority ?? 0, reason));
        return list;
    }

    /// <summary>The graphics card must be idle.</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Api.Reset(Api.Synchronous);
        foreach (var load in _loads)
        {
            try { load.Work!.Wait(); }
            catch (AggregateException) { } // It is thrown away either way.
            Retire(load);
        }
        _loads.Clear();
        foreach (var (image, _) in _retired) Texture.Free(_gd, image);
        foreach (var (buffer, _) in _retiredStaging) buffer.Dispose();
        _retired.Clear();
        _retiredStaging.Clear();
    }
}
