using System.Numerics;

namespace Vultured;

/// <summary>What a stretch of a frame describes.</summary>
internal enum StateKind : byte
{
    Transform, Body, Character, Vehicle, Ragdoll, Body2D, Character2D, Animator, SpriteAnimator, Follower, Tween, Agent, Breakable, CharacterRagdoll, Script,
    /// <summary>The scripts' clock, the timeline and the tile animation. It belongs to no node.</summary>
    Clock,
}

/// <param name="Node">Its number in the layout, or -1.</param>
/// <param name="Script">The behaviour whose state it is.</param>
internal readonly record struct StateSlot(StateKind Kind, int Node, int Offset, int Length, Behaviour? Script = null);

/// <param name="Parent">Its number in the layout, or -1.</param>
/// <param name="Live">The node of the running scene; null in a recording read from a file.</param>
/// <param name="Above">Its parent then, which need not be in the layout.</param>
/// <param name="IsMade">The engine made it for a component, so no scene file has it.</param>
internal sealed record StateNode(Guid Id, string Name, int Parent, Node? Live, Node? Above, bool IsMade);

/// <summary>What the words of a frame mean. Frames share it until something appears, goes or changes its size.</summary>
/// <param name="own">How many of the nodes no earlier layout describes, or null for all.</param>
internal sealed class StateLayout(StateNode[] nodes, StateSlot[] slots, int words, int? own = null)
{
    public StateNode[] Nodes { get; } = nodes;
    public StateSlot[] Slots { get; } = slots;
    public int Words { get; } = words;
    /// <summary>About how many bytes it takes in memory.</summary>
    public int Bytes => Nodes.Length * 8 + Slots.Length * 24 + (own ?? Nodes.Length) * 64;

    public HashSet<Guid> Ids => field ??= [.. Nodes.Select(static node => node.Id)];

    private Dictionary<Node, Guid> Live => field ??= Nodes.Where(static node => node.Live is not null).ToDictionary(static node => node.Live!, static node => node.Id);

    /// <summary>Whether a node was there. One that went to a pool and came back is another, which its ID tells.</summary>
    public bool Has(Node node) => Live.TryGetValue(node, out var id) && id == node.Id;

    private Dictionary<Guid, int> Transforms => field ??= Enumerable.Range(0, Slots.Length).Where(slot => Slots[slot].Kind == StateKind.Transform)
        .ToDictionary(slot => Nodes[Slots[slot].Node].Id);

    /// <summary>Where the transform of a node is, or null when it has none here.</summary>
    public StateSlot? TransformOf(Guid id) => Transforms.TryGetValue(id, out var slot) ? Slots[slot] : null;
}

/// <summary>
/// Frames of state in the order they happened. Each stretch of <see cref="KeyInterval"/> frames starts with a whole one; the
/// others hold how far each word is from where its last two values lead, which is 0 for all that rests or moves evenly. The
/// words are the bits of the values, so nothing is lost.
/// </summary>
internal sealed class StateLog(int keyInterval = StateLog.DefaultKeyInterval)
{
    public const int DefaultKeyInterval = 60;

    internal sealed class Segment(StateLayout layout, long first)
    {
        public StateLayout Layout { get; } = layout;
        public long First { get; } = first;
        public int Count => Ends.Count;
        public long Last => First + Count - 1;
        public byte[] Data = [];
        public int Length;
        public List<int> Ends { get; } = [];
        public bool Closed;
        /// <summary>What the scene had besides its nodes, from which frame on, and the memory that takes.</summary>
        public List<(long Frame, SceneMoment Scene, int Bytes)> Scenes { get; } = [];
        public int Bytes => Data.Length + Ends.Count * 4 + Scenes.Sum(static entry => entry.Bytes);
    }

    private readonly List<Segment> _segments = [];
    // The last two frames written, for the next prediction.
    private int[] _last = [], _before = [];
    private SceneMoment? _scene;
    private readonly (Segment? Segment, int Count, int[][] Frames)[] _read = [(null, 0, []), (null, 0, [])];
    private int _readNext;

    public int KeyInterval { get; } = keyInterval;
    public IReadOnlyList<Segment> Segments => _segments;
    public bool Empty => _segments.Count == 0;
    public long First => Empty ? 0 : _segments[0].First;
    public long Last => Empty ? -1 : _segments[^1].Last;
    public long Count => Last - First + 1;
    public long Bytes { get; private set; }

    /// <summary>Adds the frame after <see cref="Last"/>, or any first one.</summary>
    public void Append(StateLayout layout, ReadOnlySpan<int> words, long frame, SceneMoment? scene = null)
    {
        if (!Empty && frame != Last + 1) throw new InvalidOperationException("The frames of a recording follow each other.");
        var segment = Empty ? null : _segments[^1];
        if (segment is null || segment.Closed || segment.Count >= KeyInterval || segment.Layout != layout)
        {
            if (segment is not null) Close(segment);
            if (segment?.Layout != layout) Bytes += layout.Bytes;
            _segments.Add(segment = new(layout, frame));
            if (_last.Length != layout.Words) (_last, _before) = (new int[layout.Words], new int[layout.Words]);
        }
        var before = segment.Length > 0 ? segment.Bytes : 0;
        Encode(segment, words);
        if (scene is not null && (segment.Scenes.Count == 0 || segment.Scenes[^1].Scene != scene))
        {
            segment.Scenes.Add((frame, scene, scene.Bytes(_scene)));
            _scene = scene;
        }
        Bytes += segment.Bytes - before;
    }

    private void Close(Segment segment)
    {
        if (segment.Closed) return;
        segment.Closed = true;
        Bytes -= segment.Data.Length - segment.Length;
        Array.Resize(ref segment.Data, segment.Length);
    }

    private void Encode(Segment segment, ReadOnlySpan<int> words)
    {
        var index = segment.Count;
        // Five bytes a word and as much again for the runs is more than any frame takes.
        var most = segment.Length + words.Length * 6 + 16;
        if (segment.Data.Length < most) Array.Resize(ref segment.Data, Math.Max(most, segment.Data.Length * 2));
        var (data, at) = (segment.Data, segment.Length);
        for (var word = 0; word < words.Length;)
        {
            var start = word;
            while (word < words.Length && Off(words, word, index) == 0) word++;
            at = Put(data, at, (uint)(word - start));
            if (word == words.Length) break;
            start = word;
            // One 0 alone is cheaper among the others than as a run.
            while (word < words.Length && (Off(words, word, index) != 0 || word + 1 < words.Length && Off(words, word + 1, index) != 0)) word++;
            at = Put(data, at, (uint)(word - start));
            for (var each = start; each < word; each++)
            {
                var off = Off(words, each, index);
                at = Put(data, at, (uint)(off << 1 ^ off >> 31));
            }
        }
        segment.Length = at;
        segment.Ends.Add(at);
        words.CopyTo(_before);
        (_last, _before) = (_before, _last);
    }

    private int Off(ReadOnlySpan<int> words, int word, int index) => unchecked(words[word] - Predict(index, _last[word], _before[word]));

    private static int Predict(int index, int last, int before) => index switch { 0 => 0, 1 => last, _ => unchecked(2 * last - before) };

    private static int Put(byte[] data, int at, uint value)
    {
        for (; value >= 0x80; value >>= 7) data[at++] = (byte)(value | 0x80);
        data[at++] = (byte)value;
        return at;
    }

    private static uint Take(byte[] data, ref int at)
    {
        var (value, shift) = (0u, 0);
        while (true)
        {
            var next = data[at++];
            value |= (uint)(next & 0x7F) << shift;
            if (next < 0x80) return value;
            shift += 7;
            if (shift > 28) throw new InvalidDataException("The recording is damaged.");
        }
    }

    /// <summary>The words of a frame, which stay right until the log is cut there. Do not change them.</summary>
    public int[] Read(long frame, out StateLayout layout)
    {
        var segment = Find(frame) ?? throw new ArgumentOutOfRangeException(nameof(frame));
        layout = segment.Layout;
        for (var index = 0; index < _read.Length; index++)
            if (_read[index].Segment == segment && _read[index].Count >= frame - segment.First + 1) return _read[index].Frames[frame - segment.First];
        var frames = Decode(segment);
        _readNext = 1 - _readNext;
        _read[_readNext] = (segment, segment.Count, frames);
        return frames[frame - segment.First];
    }

    /// <summary>What the scene had besides its nodes at a frame, or null when nobody kept it.</summary>
    public SceneMoment? SceneAt(long frame) => Find(frame)?.Scenes.FindLast(entry => entry.Frame <= frame).Scene;

    private Segment? Find(long frame)
    {
        var (low, high) = (0, _segments.Count - 1);
        while (low <= high)
        {
            var middle = (low + high) / 2;
            var segment = _segments[middle];
            if (frame < segment.First) high = middle - 1;
            else if (frame > segment.Last) low = middle + 1;
            else return segment;
        }
        return null;
    }

    internal static int[][] Decode(Segment segment)
    {
        var frames = new int[segment.Count][];
        var words = segment.Layout.Words;
        var empty = new int[words];
        var at = 0;
        for (var index = 0; index < frames.Length; index++)
        {
            var (last, before) = (index > 0 ? frames[index - 1] : empty, index > 1 ? frames[index - 2] : empty);
            var frame = frames[index] = new int[words];
            for (var word = 0; word < words;)
            {
                var run = Take(segment.Data, ref at);
                if (run > words - word) throw new InvalidDataException("The recording is damaged.");
                for (; run > 0; run--, word++) frame[word] = Predict(index, last[word], before[word]);
                if (word == words) break;
                run = Take(segment.Data, ref at);
                if (run > words - word) throw new InvalidDataException("The recording is damaged.");
                for (; run > 0; run--, word++)
                {
                    var off = Take(segment.Data, ref at);
                    frame[word] = unchecked(Predict(index, last[word], before[word]) + ((int)(off >> 1) ^ -(int)(off & 1)));
                }
            }
            if (at != segment.Ends[index]) throw new InvalidDataException("The recording is damaged.");
        }
        return frames;
    }

    /// <summary>Drops the oldest stretches past a size or a number of frames. The last one stays.</summary>
    public void Trim(long bytes, long frames)
    {
        var count = 0;
        while (count < _segments.Count - 1 && (Bytes > bytes || Last - _segments[count].Last >= frames))
        {
            Bytes -= _segments[count].Bytes;
            if (_segments[count + 1].Layout != _segments[count].Layout) Bytes -= _segments[count].Layout.Bytes;
            count++;
        }
        _segments.RemoveRange(0, count);
    }

    /// <summary>Drops every frame after <paramref name="last"/>.</summary>
    public void Cut(long last)
    {
        while (!Empty && _segments[^1].First > last)
        {
            var gone = _segments[^1];
            Bytes -= gone.Bytes;
            _segments.RemoveAt(_segments.Count - 1);
            if (Empty || _segments[^1].Layout != gone.Layout) Bytes -= gone.Layout.Bytes;
        }
        if (Empty) return;
        var segment = _segments[^1];
        Close(segment);
        if (segment.Last == last) return;
        var before = segment.Bytes;
        var count = (int)(last - segment.First + 1);
        segment.Ends.RemoveRange(count, segment.Count - count);
        segment.Length = segment.Ends[^1];
        segment.Scenes.RemoveAll(entry => entry.Frame > last);
        Array.Resize(ref segment.Data, segment.Length);
        Bytes += segment.Bytes - before;
        for (var index = 0; index < _read.Length; index++)
            if (_read[index].Segment == segment) _read[index] = default;
    }

    public void Clear()
    {
        _segments.Clear();
        (Bytes, _scene) = (0, null);
        _read[0] = _read[1] = default;
    }

    internal void Load(Segment segment)
    {
        if (Empty || _segments[^1].Layout != segment.Layout) Bytes += segment.Layout.Bytes;
        _segments.Add(segment);
        Bytes += segment.Bytes;
    }
}
