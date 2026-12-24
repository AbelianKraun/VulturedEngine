using System.IO.Compression;
using System.Numerics;
using System.Text;

namespace Vultured;

/// <summary>A node at a moment of a <see cref="Recording"/>, relative to its parent.</summary>
public readonly record struct RecordedPose(Vector3 Position, Quaternion Rotation, Vector3 Scale, bool Visible);

/// <summary>
/// A stretch of the game that <see cref="Recorder.Capture"/> copied out: play it with <see cref="AppServices.Replay"/>, save
/// it as a replay file or an animation clip, or turn it into a timeline. It holds what the nodes looked like and how their
/// bodies moved, but not the state of behaviours.
/// </summary>
public sealed class Recording
{
    private const uint Magic = 0x4C505256;
    private const int Version = 1;
    /// <summary>The extension of a replay file.</summary>
    public const string Extension = ".replay";

    private Recording(StateLog log, RecordNames names, double frameSeconds) => (Log, Names, FrameSeconds) = (log, names, frameSeconds);

    internal StateLog Log { get; }
    internal RecordNames Names { get; }
    /// <summary>Seconds from one frame to the next.</summary>
    public double FrameSeconds { get; }

    /// <summary>Its length in seconds.</summary>
    public double Duration => (Log.Count - 1) * FrameSeconds;
    public int Frames => (int)Log.Count;
    /// <summary>The memory it takes.</summary>
    public long Bytes => Log.Bytes;

    /// <summary>The names of the nodes at its start, each parent before its children.</summary>
    public IReadOnlyList<string> Nodes => field ??= [.. First.Nodes.Select(static node => node.Name)];
    internal StateLayout First => Log.Segments[0].Layout;

    /// <summary>
    /// Where a node was at a moment, blended between the two nearest frames. Null for one that was gone by then, and for the
    /// bones of a model that an animator moved.
    /// </summary>
    /// <param name="node">Its number in <see cref="Nodes"/>.</param>
    public RecordedPose? PoseAt(int node, double seconds)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(node);
        ArgumentOutOfRangeException.ThrowIfGreaterThanOrEqual(node, First.Nodes.Length);
        if (!double.IsFinite(seconds)) throw new ArgumentOutOfRangeException(nameof(seconds));
        return PoseAt(First.Nodes[node].Id, seconds / FrameSeconds);
    }

    internal RecordedPose? PoseAt(Guid id, double frame)
    {
        var moment = new StateMoment(Log, frame);
        if (moment.Layout.TransformOf(id) is not { } slot) return null;
        var pose = Read(moment.Words, slot);
        if (moment.Next is null) return pose;
        var next = Read(moment.Next, slot);
        return new(Vector3.Lerp(pose.Position, next.Position, moment.Blend), Quaternion.Slerp(pose.Rotation, next.Rotation, moment.Blend),
            Vector3.Lerp(pose.Scale, next.Scale, moment.Blend), pose.Visible);
    }

    private RecordedPose Read(int[] words, StateSlot slot)
    {
        var state = new RecordReader(words, slot.Offset, slot.Length, Names);
        return new(state.ReadVector3(), state.ReadQuaternion(), state.ReadVector3(), (state.ReadInt() & 1) != 0);
    }

    internal static Recording Copy(StateLog source, RecordNames names, long first, long last, double frameSeconds, Node[] chosen)
    {
        var log = new StateLog(source.KeyInterval);
        var layouts = new Dictionary<StateLayout, (StateLayout Layout, List<(int From, int To, int Length)> Parts)>();
        var words = Array.Empty<int>();
        var any = false;
        for (var frame = first; frame <= last; frame++)
        {
            var from = source.Read(frame, out var layout);
            if (!layouts.TryGetValue(layout, out var made)) layouts[layout] = made = Select(layout, chosen);
            any |= made.Layout.Nodes.Length > 0;
            if (words.Length != made.Layout.Words) words = new int[made.Layout.Words];
            foreach (var (start, to, length) in made.Parts) Array.Copy(from, start, words, to, length);
            log.Append(made.Layout, words, frame - first);
        }
        return any ? new(log, names, frameSeconds) : throw new ArgumentException("None of the nodes was recorded in this stretch.", nameof(chosen));
    }

    /// <summary>The part of a layout for some nodes and what is below them, without the state of scripts.</summary>
    private static (StateLayout Layout, List<(int, int, int)> Parts) Select(StateLayout layout, Node[] chosen)
    {
        var numbers = new int[layout.Nodes.Length];
        var nodes = new List<StateNode>();
        for (var index = 0; index < numbers.Length; index++)
        {
            var node = layout.Nodes[index];
            var above = node.Parent >= 0 ? numbers[node.Parent] : -1;
            // The root of the scene has nothing but the state of its scripts.
            numbers[index] = node.Live is { Parent: null } && node.Above is null ? -1 : above >= 0 || chosen.Length == 0 || node.Live is { } live && chosen.Contains(live) ? nodes.Count : -1;
            if (numbers[index] >= 0) nodes.Add(node with { Parent = above });
        }
        var (slots, parts, words) = (new List<StateSlot>(), new List<(int, int, int)>(), 0);
        foreach (var slot in layout.Slots)
        {
            if (slot.Node < 0 || slot.Kind == StateKind.Script || numbers[slot.Node] < 0) continue;
            slots.Add(slot with { Node = numbers[slot.Node], Offset = words });
            parts.Add((slot.Offset, words, slot.Length));
            words += slot.Length;
        }
        return (new([.. nodes], [.. slots], words), parts);
    }

    // ---- Timelines ---------------------------------------------------------------------------------------------

    /// <summary>
    /// The movement as transform tracks for <see cref="Scene.Timeline"/>, with only the keys it needs to stay within half a
    /// millimetre and a twentieth of a degree. Nodes that the engine makes for a component, such as the wheels of a vehicle,
    /// and visibility have no tracks.
    /// </summary>
    public SceneSequence ToSequence(bool loop = false, bool autoPlay = true)
    {
        var tracks = new List<TransformTrack>();
        foreach (var (id, poses) in Poses(First.Nodes.Where(static node => !node.IsMade).Select(static node => node.Id)))
        {
            var keep = KeyReduction.Union(poses);
            tracks.Add(new(id, [.. keep.Select(frame => new TransformKey((float)(frame * FrameSeconds), poses[frame].Position, poses[frame].Rotation, poses[frame].Scale))]));
        }
        return new([.. tracks], loop, autoPlay);
    }

    /// <summary>
    /// Some nodes at every frame, without those that no frame has. Where one is missing it stays where it was. The recording is
    /// unpacked once for many nodes, and not for all at a time, which would take too much memory.
    /// </summary>
    internal IEnumerable<(Guid Id, RecordedPose[] Poses)> Poses(IEnumerable<Guid> ids)
    {
        foreach (var some in ids.Chunk(256))
        {
            var poses = Array.ConvertAll(some, _ => new RecordedPose[Frames]);
            var found = new bool[some.Length];
            for (var frame = 0; frame < Frames; frame++)
            {
                var words = Log.Read(frame, out var layout);
                for (var index = 0; index < some.Length; index++)
                {
                    if (layout.TransformOf(some[index]) is { } slot)
                    {
                        poses[index][frame] = Read(words, slot);
                        if (!found[index]) Array.Fill(poses[index], poses[index][frame] with { Visible = false }, 0, frame);
                        found[index] = true;
                    }
                    else if (found[index]) poses[index][frame] = poses[index][frame - 1] with { Visible = false };
                }
            }
            for (var index = 0; index < some.Length; index++)
                if (found[index]) yield return (some[index], poses[index]);
        }
    }

    // ---- Files -------------------------------------------------------------------------------------------------

    /// <summary>Writes it as a replay file, which <see cref="Load"/> reads.</summary>
    public void Save(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        using (var head = new BinaryWriter(stream, Encoding.UTF8, leaveOpen: true))
        {
            head.Write(Magic);
            head.Write(Version);
        }
        using var packed = new DeflateStream(stream, CompressionLevel.Optimal, leaveOpen: true);
        using var file = new BinaryWriter(packed, Encoding.UTF8);
        file.Write(FrameSeconds);
        file.Write(Names.All.Count);
        foreach (var name in Names.All) file.Write(name);
        file.Write(Log.Segments.Count);
        StateLayout? last = null;
        foreach (var segment in Log.Segments)
        {
            file.Write(segment.Layout != last);
            if (segment.Layout != last) Write(file, last = segment.Layout);
            file.Write(segment.Count);
            foreach (var end in segment.Ends) file.Write(end);
            file.Write(segment.Length);
            file.Write(segment.Data, 0, segment.Length);
        }
    }

    private static void Write(BinaryWriter file, StateLayout layout)
    {
        file.Write(layout.Nodes.Length);
        foreach (var node in layout.Nodes)
        {
            file.Write(node.Id.ToByteArray());
            file.Write(node.Name);
            file.Write(node.Parent);
            file.Write(node.IsMade);
        }
        file.Write(layout.Slots.Length);
        foreach (var slot in layout.Slots)
        {
            file.Write((byte)slot.Kind);
            file.Write(slot.Node);
            file.Write(slot.Length);
        }
    }

    /// <summary>Reads a replay file. The nodes it plays on are found by their IDs, so it fits the scene it was recorded in, or a node you name.</summary>
    /// <exception cref="InvalidDataException">It is not a replay file, a newer version made it, or it is damaged.</exception>
    public static Recording Load(Stream stream)
    {
        ArgumentNullException.ThrowIfNull(stream);
        try
        {
            using (var head = new BinaryReader(stream, Encoding.UTF8, leaveOpen: true))
            {
                if (head.ReadUInt32() != Magic) throw new InvalidDataException("This is not a replay file.");
                if (head.ReadInt32() is var version && version != Version) throw new InvalidDataException($"This replay file has version {version}, and this engine reads version {Version}.");
            }
            using var packed = new DeflateStream(stream, CompressionMode.Decompress, leaveOpen: true);
            using var file = new BinaryReader(packed, Encoding.UTF8);
            var seconds = file.ReadDouble();
            Check(double.IsFinite(seconds) && seconds is > 0 and < 60);
            var names = new RecordNames();
            for (var count = Size(file, 1 << 20); count > 0; count--) names.Id(file.ReadString());
            var log = new StateLog();
            StateLayout? layout = null;
            var first = 0L;
            for (var count = Size(file, 1 << 24); count > 0; count--)
            {
                if (file.ReadBoolean()) layout = ReadLayout(file);
                var segment = new StateLog.Segment(layout ?? throw new InvalidDataException("The replay file is damaged."), first) { Closed = true };
                for (var frames = Size(file, 1 << 16); frames > 0; frames--) segment.Ends.Add(file.ReadInt32());
                segment.Length = Size(file, 1 << 28);
                Check(segment.Count > 0 && segment.Ends[^1] == segment.Length);
                segment.Data = file.ReadBytes(segment.Length);
                Check(segment.Data.Length == segment.Length);
                // Now, so that a damaged file does not fail in the middle of the game.
                StateLog.Decode(segment);
                log.Load(segment);
                first += segment.Count;
            }
            Check(!log.Empty);
            return new(log, names, seconds);
        }
        catch (Exception error) when (error is EndOfStreamException or IndexOutOfRangeException or FormatException or ArgumentException or OverflowException)
        {
            throw new InvalidDataException("The replay file is damaged.", error);
        }
    }

    private static StateLayout ReadLayout(BinaryReader file)
    {
        var nodes = new StateNode[Size(file, 1 << 20)];
        for (var index = 0; index < nodes.Length; index++)
        {
            nodes[index] = new(new(file.ReadBytes(16)), file.ReadString(), file.ReadInt32(), null, null, file.ReadBoolean());
            Check(nodes[index].Parent >= -1 && nodes[index].Parent < index);
        }
        var slots = new StateSlot[Size(file, 1 << 24)];
        var words = 0;
        for (var index = 0; index < slots.Length; index++)
        {
            var (kind, node, length) = ((StateKind)file.ReadByte(), file.ReadInt32(), Size(file, 1 << 20));
            Check(kind < StateKind.Script && node >= 0 && node < nodes.Length && (kind != StateKind.Transform || length == 11));
            slots[index] = new(kind, node, words, length);
            words = checked(words + length);
        }
        Check(words < 1 << 26);
        return new(nodes, slots, words);
    }

    private static int Size(BinaryReader file, int most)
    {
        var size = file.ReadInt32();
        Check(size >= 0 && size <= most);
        return size;
    }

    private static void Check(bool holds)
    {
        if (!holds) throw new InvalidDataException("The replay file is damaged.");
    }
}

/// <summary>Leaves out the keys that lie on the way between their neighbours.</summary>
internal static class KeyReduction
{
    private const float Distance = 0.0005f;
    private const float Angle = 0.00087f;

    public static int[] Positions(IReadOnlyList<Vector3> values) => Keep(values.Count, (from, to, at, t) => Vector3.Distance(values[at], Vector3.Lerp(values[from], values[to], t)) / Distance);

    public static int[] Rotations(IReadOnlyList<Quaternion> values) => Keep(values.Count, (from, to, at, t) => Between(values[at], Quaternion.Slerp(values[from], values[to], t)) / Angle);

    /// <summary>The keys that position, rotation or scale needs.</summary>
    public static int[] Union(RecordedPose[] poses) =>
        [.. Positions([.. poses.Select(static pose => pose.Position)]).Union(Rotations([.. poses.Select(static pose => pose.Rotation)]))
            .Union(Positions([.. poses.Select(static pose => pose.Scale)])).Order()];

    private static float Between(Quaternion a, Quaternion b)
    {
        var turn = Quaternion.Conjugate(a) * b;
        return 2 * MathF.Atan2(new Vector3(turn.X, turn.Y, turn.Z).Length(), MathF.Abs(turn.W));
    }

    /// <param name="off">How far the value at a frame is from the line between two others, in tolerances.</param>
    private static int[] Keep(int count, Func<int, int, int, float, float> off)
    {
        if (count == 0) return [];
        // One key is enough for what never moves.
        var still = true;
        for (var index = 1; index < count && still; index++) still = off(0, 0, index, 0) <= 1;
        if (still) return [0];
        var kept = new SortedSet<int> { 0, count - 1 };
        var open = new Stack<(int From, int To)>([(0, count - 1)]);
        while (open.TryPop(out var span))
        {
            var (worst, at) = (1f, -1);
            for (var index = span.From + 1; index < span.To; index++)
                if (off(span.From, span.To, index, (index - span.From) / (float)(span.To - span.From)) is var error && error > worst) (worst, at) = (error, index);
            if (at < 0) continue;
            kept.Add(at);
            open.Push((span.From, at));
            open.Push((at, span.To));
        }
        return [.. kept];
    }
}
