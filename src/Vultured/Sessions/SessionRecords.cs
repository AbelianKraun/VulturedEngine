using System.Numerics;
using System.Text;
using Silk.NET.Input;

namespace Vultured;

/// <summary>What the host keeps away from the game in a frame, such as the keys typed into a panel of the editor.</summary>
[Flags]
internal enum SessionBlocks : byte
{
    None = 0,
    GuiPointer = 1,
    GuiKeyboard = 2,
    GuiGamepad = 4,
    ActionKeyboard = 8,
    ActionPointer = 16,
    DebugKeyboard = 32,
}

/// <summary>An answer that depends on the computer and not on the game, so a replay takes the recorded one.</summary>
internal enum SessionDecision : byte
{
    /// <summary>The scene that loads in the background is ready.</summary>
    SceneRead = 1,
    /// <summary>The new scene waits for its textures.</summary>
    WaitsForTextures = 2,
    /// <summary>That wait is over.</summary>
    TexturesReady = 3,
    /// <summary>The frame could not be shown, as with a minimized window, so it does not count.</summary>
    NotPresented = 4,
}

/// <summary>One entry of a session recording. They stand in the file in the order they happened.</summary>
internal abstract record SessionRecord
{
    /// <summary>Something the player did, before the <see cref="Frame"/> that sees it.</summary>
    public sealed record Input(InputStep Step) : SessionRecord;
    /// <summary>A frame begins that lasts so many microseconds, before the time scale.</summary>
    public sealed record Frame(int Microseconds) : SessionRecord;
    public sealed record Blocked(SessionBlocks Blocks) : SessionRecord;
    public sealed record Size(int Width, int Height) : SessionRecord;
    /// <summary>The answer was the unusual one.</summary>
    public sealed record Decided(SessionDecision Decision) : SessionRecord;
    /// <summary>The checksum of the state after a frame.</summary>
    public sealed record Check(ushort Sum) : SessionRecord;
    /// <summary>Where nodes were that moved since the last sample, by their number among the checked ones.</summary>
    public sealed record Sample(int Nodes, (int Index, Vector3 Position)[] Moved) : SessionRecord;
    public sealed record Mark(string Text) : SessionRecord;
    /// <summary>What a save slot or the settings held when the game first read it.</summary>
    public sealed record Saved(string Name, string? Text) : SessionRecord;
    public sealed record SavedNames(string Folder, string[] Names) : SessionRecord;
    /// <summary>The exception that ended the game.</summary>
    public sealed record Failure(string Text) : SessionRecord;
    /// <summary>The next frame is the first after a pause in the editor, which forgets the taps and the mouse movement before it.</summary>
    public sealed record Resumed : SessionRecord;
    public sealed record End : SessionRecord;
}

/// <summary>Bytes of a session recording being written.</summary>
internal sealed class SessionBuffer
{
    private byte[] _bytes = new byte[256];

    public int Count { get; private set; }
    public ReadOnlySpan<byte> Bytes => _bytes.AsSpan(0, Count);
    public void Clear() => Count = 0;

    public void Byte(byte value)
    {
        if (Count == _bytes.Length) Array.Resize(ref _bytes, Count * 2);
        _bytes[Count++] = value;
    }

    public void Flag(bool value) => Byte(value ? (byte)1 : (byte)0);

    public void Number(int value)
    {
        var rest = (uint)value;
        for (; rest >= 0x80; rest >>= 7) Byte((byte)(rest | 0x80));
        Byte((byte)rest);
    }

    public void Float(float value)
    {
        var bits = BitConverter.SingleToUInt32Bits(value);
        for (var shift = 0; shift < 32; shift += 8) Byte((byte)(bits >> shift));
    }

    public void Vector(Vector2 value)
    {
        Float(value.X);
        Float(value.Y);
    }

    public void Text(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        Number(bytes.Length);
        Raw(bytes);
    }

    public void Raw(ReadOnlySpan<byte> bytes)
    {
        if (Count + bytes.Length > _bytes.Length) Array.Resize(ref _bytes, Math.Max(_bytes.Length * 2, Count + bytes.Length));
        bytes.CopyTo(_bytes.AsSpan(Count));
        Count += bytes.Length;
    }

    /// <summary>Writes an entry, its kind first.</summary>
    public void Add(SessionRecord record)
    {
        switch (record)
        {
            case SessionRecord.Frame frame:
                Byte(1);
                Number(frame.Microseconds);
                break;
            case SessionRecord.Blocked blocked:
                Byte(2);
                Byte((byte)blocked.Blocks);
                break;
            case SessionRecord.Size size:
                Byte(3);
                Number(size.Width);
                Number(size.Height);
                break;
            case SessionRecord.Decided decided:
                Byte(4);
                Byte((byte)decided.Decision);
                break;
            case SessionRecord.Check check:
                Byte(5);
                Byte((byte)check.Sum);
                Byte((byte)(check.Sum >> 8));
                break;
            case SessionRecord.Sample sample:
                Byte(6);
                Number(sample.Nodes);
                Number(sample.Moved.Length);
                foreach (var (index, position) in sample.Moved)
                {
                    Number(index);
                    Float(position.X);
                    Float(position.Y);
                    Float(position.Z);
                }
                break;
            case SessionRecord.Mark mark:
                Byte(7);
                Text(mark.Text);
                break;
            case SessionRecord.Saved saved:
                Byte(8);
                Text(saved.Name);
                Flag(saved.Text is not null);
                if (saved.Text is not null) Text(saved.Text);
                break;
            case SessionRecord.SavedNames names:
                Byte(9);
                Text(names.Folder);
                Number(names.Names.Length);
                foreach (var name in names.Names) Text(name);
                break;
            case SessionRecord.Failure failure:
                Byte(10);
                Text(failure.Text);
                break;
            case SessionRecord.Resumed: Byte(11); break;
            case SessionRecord.End: Byte(13); break;
            case SessionRecord.Input input: Add(input.Step); break;
            default: throw new ArgumentException($"A session does not hold {record}.");
        }
    }

    private void Add(InputStep step)
    {
        switch (step)
        {
            case InputStep.KeyChange key:
                Byte(key.Down ? (byte)32 : (byte)33);
                Number((int)key.Key);
                break;
            case InputStep.KeyRepeat repeat:
                Byte(34);
                Number((int)repeat.Key);
                break;
            case InputStep.MouseMove { Relative: false } move:
                Byte(35);
                Vector(move.Position);
                break;
            case InputStep.ButtonChange button:
                Byte(button.Down ? (byte)36 : (byte)37);
                Number((int)button.Button);
                break;
            case InputStep.Scroll scroll:
                Byte(38);
                Float(scroll.Notches);
                break;
            case InputStep.Text text:
                Byte(39);
                Text(text.Characters);
                break;
            case InputStep.StickMove stick:
                Byte(40);
                Number(stick.Pad);
                Number(stick.Index);
                Vector(stick.Position);
                break;
            case InputStep.TriggerMove trigger:
                Byte(41);
                Number(trigger.Pad);
                Number(trigger.Index);
                Float(trigger.Value);
                break;
            case InputStep.PadButtonChange pad:
                Byte(pad.Down ? (byte)42 : (byte)43);
                Number(pad.Pad);
                Number((int)pad.Button);
                break;
            case InputStep.PadConnection { Name: { } name } connection:
                Byte(44);
                Number(connection.Pad);
                Text(name);
                Flag(connection.Motors);
                break;
            case InputStep.PadConnection connection:
                Byte(45);
                Number(connection.Pad);
                break;
            case InputStep.Finger { Position: { } position } finger:
                Byte(46);
                Number(finger.Id);
                Byte((byte)finger.Phase);
                Vector(position);
                break;
            case InputStep.CursorChange cursor:
                Byte(48);
                Number((int)cursor.Mode);
                break;
            case InputStep.Clipboard clipboard:
                Byte(49);
                Text(clipboard.Content);
                break;
            case InputStep.TouchScreen touch:
                Byte(50);
                Flag(touch.Present);
                break;
            default: throw new ArgumentException($"A session does not hold {step}.");
        }
    }
}

/// <summary>Reads a session recording entry by entry. One that breaks off in the middle, as a crash leaves it, ends the file.</summary>
internal sealed class SessionCursor(byte[] bytes, int at)
{
    private readonly byte[] _bytes = bytes;

    public int At { get; private set; } = at;

    /// <summary>The next entry, or null at the end of what was written.</summary>
    /// <exception cref="InvalidDataException">The bytes are no recording.</exception>
    public SessionRecord? Next()
    {
        var start = At;
        if (start >= _bytes.Length) return null;
        try { return Read(); }
        catch (EndOfStreamException)
        {
            At = start;
            return null;
        }
    }

    /// <summary>The next entry without taking it.</summary>
    public SessionRecord? Peek()
    {
        var start = At;
        var next = Next();
        At = start;
        return next;
    }

    private SessionRecord Read()
    {
        var kind = Byte();
        switch (kind)
        {
            case 1: return new SessionRecord.Frame(Number());
            case 2: return new SessionRecord.Blocked((SessionBlocks)Byte());
            case 3: return new SessionRecord.Size(Number(), Number());
            case 4: return new SessionRecord.Decided((SessionDecision)Byte());
            case 5: return new SessionRecord.Check((ushort)(Byte() | Byte() << 8));
            case 6:
                var nodes = Number();
                var moved = new (int, Vector3)[Count(13)];
                for (var index = 0; index < moved.Length; index++) moved[index] = (Number(), new(Float(), Float(), Float()));
                return new SessionRecord.Sample(nodes, moved);
            case 7: return new SessionRecord.Mark(Text());
            case 8: return new SessionRecord.Saved(Text(), Flag() ? Text() : null);
            case 9:
                var folder = Text();
                var names = new string[Count(1)];
                for (var index = 0; index < names.Length; index++) names[index] = Text();
                return new SessionRecord.SavedNames(folder, names);
            case 10: return new SessionRecord.Failure(Text());
            case 11: return new SessionRecord.Resumed();
            case 13: return new SessionRecord.End();
            default: return new SessionRecord.Input(Step(kind));
        }
    }

    private InputStep Step(byte kind) => kind switch
    {
        32 or 33 => new InputStep.KeyChange((Key)Number(), kind == 32),
        34 => new InputStep.KeyRepeat((Key)Number()),
        35 => new InputStep.MouseMove(Vector(), Relative: false),
        36 or 37 => new InputStep.ButtonChange((MouseButton)Number(), kind == 36),
        38 => new InputStep.Scroll(Float()),
        39 => new InputStep.Text(Text()),
        40 => Stick(Number(), Side(Number())),
        41 => Trigger(Number(), Side(Number())),
        42 or 43 => PadButton(Number(), kind == 42),
        44 => new InputStep.PadConnection(Number(), Text(), Flag()),
        45 => new InputStep.PadConnection(Number(), null),
        46 => new InputStep.Finger(Number(), Phase(Byte()), Vector()),
        48 => new InputStep.CursorChange((CursorMode)Number()),
        49 => new InputStep.Clipboard(Text()),
        50 => new InputStep.TouchScreen(Flag()),
        _ => throw Damaged(),
    };

    private InputStep Stick(int pad, int side) => new InputStep.StickMove(side, Vector(), pad);
    private InputStep Trigger(int pad, int side) => new InputStep.TriggerMove(side, Float(), pad);

    private InputStep PadButton(int pad, bool down)
    {
        var button = (ButtonName)Number();
        return Enum.IsDefined(button) && button != ButtonName.Unknown ? new InputStep.PadButtonChange(button, down, pad) : throw Damaged();
    }

    private static int Side(int side) => side is 0 or 1 ? side : throw Damaged();
    private static TouchPhase Phase(byte phase) => phase <= (byte)TouchPhase.Ended ? (TouchPhase)phase : throw Damaged();
    private static InvalidDataException Damaged() => new("The session recording is damaged.");

    public byte Byte() => At < _bytes.Length ? _bytes[At++] : throw new EndOfStreamException();
    public bool Flag() => Byte() != 0;

    public int Number()
    {
        uint value = 0;
        for (var shift = 0; shift < 35; shift += 7)
        {
            var part = Byte();
            value |= (uint)(part & 0x7f) << shift;
            if (part < 0x80) return (int)value;
        }
        throw Damaged();
    }

    /// <summary>A number of items that each take at least so many bytes, so a damaged one does not ask for all the memory.</summary>
    private int Count(int size)
    {
        var count = Number();
        if (count < 0) throw Damaged();
        return count <= (_bytes.Length - At) / size ? count : throw new EndOfStreamException();
    }

    public float Float()
    {
        uint bits = 0;
        for (var shift = 0; shift < 32; shift += 8) bits |= (uint)Byte() << shift;
        return BitConverter.UInt32BitsToSingle(bits);
    }

    public Vector2 Vector() => new(Float(), Float());

    public string Text() => Encoding.UTF8.GetString(Raw(Count(1)));

    public ReadOnlySpan<byte> Raw(int count)
    {
        if (count < 0) throw Damaged();
        if (count > _bytes.Length - At) throw new EndOfStreamException();
        At += count;
        return _bytes.AsSpan(At - count, count);
    }
}
