namespace Vultured;

/// <summary>A bounded producer queue. A seek replaces queued data and invalidates any in-flight decode.</summary>
internal sealed class VideoDecodeQueue<T> : IDisposable where T : class
{
    private readonly object _gate = new();
    private readonly Queue<T> _frames = new();
    private readonly int _capacity;
    private double _target;
    private double _duration;
    private long _revision;
    private bool _end;
    private Exception? _error;
    private TaskCompletionSource? _ready;
    private bool _disposed;

    internal VideoDecodeQueue(string path, bool audio, int capacity, Func<VideoDecoder, T?> read)
    {
        _capacity = capacity;
        _ = Task.Factory.StartNew(() => Decode(path, audio, read), CancellationToken.None,
            TaskCreationOptions.LongRunning, TaskScheduler.Default);
    }

    internal int Count { get { lock (_gate) return _frames.Count; } }
    internal double Duration { get { lock (_gate) return _duration; } }
    internal bool Drained { get { lock (_gate) return _end && _frames.Count == 0; } }
    internal Exception? Error { get { lock (_gate) return _error; } }

    internal Task PrepareAsync(CancellationToken cancellationToken)
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_error is { } error) return Task.FromException(error);
            if (_frames.Count > 0) return Task.CompletedTask;
            if (_end) return Task.FromException(new InvalidDataException("The selected stream contains no frame at this position."));
            _ready ??= new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            return _ready.Task.WaitAsync(cancellationToken);
        }
    }

    internal T? Peek()
    {
        lock (_gate) return _frames.TryPeek(out var frame) ? frame : null;
    }

    internal T? Take()
    {
        lock (_gate)
        {
            if (!_frames.TryDequeue(out var frame)) return null;
            Monitor.Pulse(_gate);
            return frame;
        }
    }

    internal void Seek(double target)
    {
        lock (_gate)
        {
            _ready?.TrySetCanceled();
            _ready = null;
            _target = target;
            _revision++;
            _end = false;
            ClearFrames();
            Monitor.Pulse(_gate);
        }
    }

    private void Decode(string path, bool audio, Func<VideoDecoder, T?> read)
    {
        try
        {
            using var decoder = new VideoDecoder(path, audio);
            lock (_gate) _duration = decoder.Duration;
            long activeRevision = 0;
            while (true)
            {
                double target;
                long revision;
                lock (_gate)
                {
                    while (!_disposed && activeRevision == _revision && (_end || _frames.Count >= _capacity))
                        Monitor.Wait(_gate);
                    if (_disposed) return;
                    target = _target;
                    revision = _revision;
                }
                if (activeRevision != revision)
                {
                    decoder.Seek(decoder.Duration > 0 ? Math.Min(target, decoder.Duration) : target);
                    activeRevision = revision;
                }
                var frame = read(decoder);
                lock (_gate)
                {
                    if (_disposed || revision != _revision)
                    {
                        (frame as IDisposable)?.Dispose();
                        if (_disposed) return;
                        continue;
                    }
                    if (frame is null)
                    {
                        _end = true;
                        _ready?.TrySetException(new InvalidDataException("The selected stream contains no frame at this position."));
                    }
                    else
                    {
                        _frames.Enqueue(frame);
                        _ready?.TrySetResult();
                    }
                    _ready = null;
                }
            }
        }
        catch (Exception error)
        {
            lock (_gate)
            {
                _error = error;
                _end = true;
                _ready?.TrySetException(error);
                _ready = null;
            }
        }
    }

    private void ClearFrames()
    {
        while (_frames.TryDequeue(out var frame)) (frame as IDisposable)?.Dispose();
    }

    public void Dispose()
    {
        lock (_gate)
        {
            _disposed = true;
            _ready?.TrySetCanceled();
            _ready = null;
            ClearFrames();
            Monitor.Pulse(_gate);
        }
    }
}
