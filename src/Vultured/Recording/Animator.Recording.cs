namespace Vultured;

public sealed partial class Animator
{
    /// <summary>Whether the clips, and not the game, say where <paramref name="node"/> is.</summary>
    internal bool Moves(Node node) => Playing && Model.Animates(node);

    /// <summary>What the layers play, with their fades and the parameters.</summary>
    internal void Write(RecordWriter state)
    {
        state.Write(Playing);
        state.Write(Speed);
        state.Write(Time);
        state.Write(_parameters.Count);
        foreach (var (name, value) in _parameters)
        {
            state.Write(name);
            state.Write(value);
        }
        state.Write(_layers.Count);
        foreach (var layer in _layers)
        {
            state.Write(layer.Name);
            layer.Write(state);
        }
    }

    /// <summary>Goes back to a recorded moment and poses the model. No events are raised for it.</summary>
    /// <param name="next">The moment after it, to stand <paramref name="blend"/> of the way to it.</param>
    /// <param name="runs">Whether it plays on from there when the game does; false leaves it to whoever shows the recording.</param>
    internal void Read(RecordReader state, RecordReader? next, float blend, bool runs)
    {
        ReadHead(state, set: true);
        if (next is not null) ReadHead(next, set: false);
        var count = state.ReadInt();
        next?.ReadInt();
        for (var index = 0; index < count; index++)
        {
            var layer = FindLayer(state.ReadString() ?? "");
            next?.ReadString();
            AnimatorLayer.Read(layer, state, next, blend);
        }
        _coming.Clear();
        if (!runs) Playing = false;
        Evaluate();
    }

    private void ReadHead(RecordReader state, bool set)
    {
        var (playing, speed, time, count) = (state.ReadBool(), state.ReadFloat(), state.ReadDouble(), state.ReadInt());
        if (set) (Playing, Speed, Time) = (playing, speed, time);
        for (var index = 0; index < count; index++)
        {
            var (name, value) = (state.ReadString(), state.ReadFloat());
            if (set && name is not null) _parameters[name] = value;
        }
    }

    internal int NumberOf(BlendSpace space) => _blendSpaces.IndexOf(space);
    internal BlendSpace? SpaceOf(int number) => number >= 0 && number < _blendSpaces.Count ? _blendSpaces[number] : null;
}

public sealed partial class AnimatorLayer
{
    internal void Write(RecordWriter state)
    {
        state.Write(_weight);
        state.Write(Speed);
        state.Write(_loop);
        state.Write(_count);
        for (var index = 0; index < _count; index++)
        {
            var item = _states[index];
            state.Write(item.Clip);
            state.Write(item.Space is { } space ? _animator.NumberOf(space) : -1);
            state.Write((item.Loop ? 1 : 0) | (item.Synced ? 2 : 0) | (item.Fresh ? 4 : 0));
            state.Write(item.Time);
            state.Write(item.Fade);
            state.Write(item.FadeSeconds);
            state.Write(item.Speaker);
            state.Write(item.Speed);
            state.Write(item.Passes);
            state.Write(item.Name);
        }
        AnimatorStateMachine.Write(Machine, state);
    }

    /// <param name="layer">Null when the animator has no such layer any more, which only passes over it.</param>
    internal static void Read(AnimatorLayer? layer, RecordReader state, RecordReader? next, float blend)
    {
        var (weight, speed, loop, count) = (state.ReadFloat(), state.ReadFloat(), state.ReadBool(), state.ReadInt());
        if (next is not null)
        {
            weight = float.Lerp(weight, next.ReadFloat(), blend);
            _ = (next.ReadFloat(), next.ReadBool(), next.ReadInt());
        }
        if (layer is not null) (layer._weight, layer.Speed, layer._loop, layer._count) = (weight, speed, loop, Math.Min(count, MaxStates));
        for (var index = 0; index < count; index++)
        {
            var from = ReadState(state);
            var to = next is null ? from : ReadState(next);
            if (layer is null || index >= MaxStates) continue;
            var item = layer._states[index];
            var space = layer._animator.SpaceOf(from.Space) ?? layer.Machine?.SpaceOf(from.Name);
            (item.Clip, item.Space) = (from.Clip < layer._animator.Model.Clips.Count ? from.Clip : -1, space);
            (item.Loop, item.Synced, item.Fresh) = ((from.Flags & 1) != 0, (from.Flags & 2) != 0, (from.Flags & 4) != 0);
            (item.Time, item.Fade, item.FadeSeconds, item.Speaker) = (from.Time, from.Fade, from.FadeSeconds, from.Speaker);
            (item.Speed, item.Passes, item.Name) = (from.Speed, from.Passes, from.Name);
            space?.Update(layer._animator);
            if ((from.Clip, from.Space, from.Name) != (to.Clip, to.Space, to.Name)) continue;
            var length = layer.Length(item);
            var way = to.Time - from.Time;
            // A clip that started again went on over its end.
            if (item.Loop && MathF.Abs(way) > length / 2) way -= MathF.CopySign(length, way);
            (item.Time, item.Fade) = (Wrap(from.Time + way * blend, length, item.Loop), float.Lerp(from.Fade, to.Fade, next is null ? 0 : blend));
        }
        AnimatorStateMachine.Read(layer?.Machine, state);
        if (next is not null) AnimatorStateMachine.Read(null, next);
        layer?.UpdateWeights();
    }

    private static (int Clip, int Space, int Flags, float Time, float Fade, float FadeSeconds, int Speaker, float Speed, float Passes, string? Name) ReadState(RecordReader state) =>
        (state.ReadInt(), state.ReadInt(), state.ReadInt(), state.ReadFloat(), state.ReadFloat(), state.ReadFloat(), state.ReadInt(), state.ReadFloat(), state.ReadFloat(), state.ReadString());
}

public sealed partial class AnimatorStateMachine
{
    /// <summary>The state and the blend into it, in as many words for a layer without a machine.</summary>
    internal static void Write(AnimatorStateMachine? machine, RecordWriter state)
    {
        var blend = machine?._blend;
        state.Write(machine?._state?.Index ?? -1);
        state.Write(blend is not null);
        state.Write(blend?.From?.Index ?? -1);
        // A blend that another state interrupted goes from there, so its transition is not one of the state it left.
        state.Write(blend?.Rank ?? -1);
        state.Write(blend?.Duration ?? 0);
        state.Write(blend?.Elapsed ?? 0);
    }

    internal static void Read(AnimatorStateMachine? machine, RecordReader state)
    {
        var (index, blends, from, rank, duration, elapsed) = (state.ReadInt(), state.ReadBool(), state.ReadInt(), state.ReadInt(), state.ReadFloat(), state.ReadFloat());
        if (machine is null) return;
        machine._state = At(index);
        var left = At(from);
        machine._blend = blends && machine._state is { } to
            ? new(left, to, left is not null && rank >= 0 && rank < left.Transitions.Length ? left.Transitions[rank] : null, rank, duration) { Elapsed = elapsed } : null;

        AnimatorGraph.State? At(int number) => number >= 0 && number < machine._graph.States.Length ? machine._graph.States[number] : null;
    }

    /// <summary>The blend space of a state, which only its machine knows.</summary>
    internal BlendSpace? SpaceOf(string? state) => state is not null && _graph.Resolve(state) is { } found ? _motions[found.Index].Space : null;
}
