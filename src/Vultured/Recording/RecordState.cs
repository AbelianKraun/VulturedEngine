using System.Numerics;
using System.Runtime.InteropServices;

namespace Vultured;

/// <summary>
/// State a behaviour keeps outside its node, such as health or a countdown, that a <see cref="Recorder"/> takes along. Both
/// methods must read and write the same values in the same order.
/// </summary>
public interface IRecordable
{
    /// <summary>Writes the state of this moment. It runs after every recorded fixed step, so keep it short.</summary>
    void Record(RecordWriter state);

    /// <summary>
    /// Takes back what <see cref="Record"/> wrote. It runs for each moment that is shown while time runs back, and once more
    /// where the game goes on, so it should only put values back.
    /// </summary>
    void Restore(RecordReader state);
}

/// <summary>Names a recording mentions, by number, so that a frame holds the number only.</summary>
internal sealed class RecordNames
{
    private readonly Dictionary<string, int> _ids = new(StringComparer.Ordinal);
    private readonly List<string> _names = [];

    public IReadOnlyList<string> All => _names;

    public int Id(string? name)
    {
        if (name is null) return -1;
        if (_ids.TryGetValue(name, out var id)) return id;
        _ids.Add(name, id = _names.Count);
        _names.Add(name);
        return id;
    }

    public string? Name(int id) => id < 0 || id >= _names.Count ? null : _names[id];
}

/// <summary>Takes the values of one moment, for <see cref="IRecordable.Record"/>. A value that stays the same costs next to nothing.</summary>
public sealed class RecordWriter
{
    private int[] _words = new int[256];

    internal RecordWriter(RecordNames names) => Names = names;

    internal RecordNames Names { get; }
    internal int Count { get; private set; }
    internal ReadOnlySpan<int> Words => _words.AsSpan(0, Count);
    internal void Clear() => Count = 0;

    public void Write(int value)
    {
        if (Count == _words.Length) Array.Resize(ref _words, Count * 2);
        _words[Count++] = value;
    }

    public void Write(float value) => Write(BitConverter.SingleToInt32Bits(value));
    public void Write(bool value) => Write(value ? 1 : 0);

    public void Write(long value)
    {
        Write((int)value);
        Write((int)(value >> 32));
    }

    public void Write(double value) => Write(BitConverter.DoubleToInt64Bits(value));

    public void Write(Vector2 value)
    {
        Write(value.X);
        Write(value.Y);
    }

    public void Write(Vector3 value)
    {
        Write(value.X);
        Write(value.Y);
        Write(value.Z);
    }

    public void Write(Vector4 value)
    {
        Write(value.X);
        Write(value.Y);
        Write(value.Z);
        Write(value.W);
    }

    public void Write(Quaternion value) => Write(new Vector4(value.X, value.Y, value.Z, value.W));

    /// <summary>Writes a text, such as the name of a state. Each different one is kept as long as the recording, so do not write texts that count.</summary>
    public void Write(string? value) => Write(Names.Id(value));
}

/// <summary>Gives back the values of one moment in the order they were written, for <see cref="IRecordable.Restore"/>.</summary>
public sealed class RecordReader
{
    private readonly int[] _words;
    private readonly RecordNames _names;
    private readonly int _end;
    private int _at;

    internal RecordReader(int[] words, int offset, int length, RecordNames names) => (_words, _at, _end, _names) = (words, offset, offset + length, names);

    public int ReadInt() => _at < _end ? _words[_at++] : throw new InvalidOperationException("A Restore reads more than its Record wrote.");
    public float ReadFloat() => BitConverter.Int32BitsToSingle(ReadInt());
    public bool ReadBool() => ReadInt() != 0;
    public long ReadLong() => (uint)ReadInt() | (long)ReadInt() << 32;
    public double ReadDouble() => BitConverter.Int64BitsToDouble(ReadLong());
    public Vector2 ReadVector2() => new(ReadFloat(), ReadFloat());
    public Vector3 ReadVector3() => new(ReadFloat(), ReadFloat(), ReadFloat());
    public Vector4 ReadVector4() => new(ReadFloat(), ReadFloat(), ReadFloat(), ReadFloat());
    public Quaternion ReadQuaternion() => new(ReadFloat(), ReadFloat(), ReadFloat(), ReadFloat());
    internal (Vector3 Position, Quaternion Rotation) ReadPose() => (ReadVector3(), ReadQuaternion());
    public string? ReadString() => _names.Name(ReadInt());
}
