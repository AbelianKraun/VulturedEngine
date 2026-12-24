using System.Numerics;

namespace Vultured;

/// <summary>What the joints of a cable run into. One instance belongs to one cable.</summary>
internal interface ICableContacts
{
    /// <summary>Collects what the chain may reach in a step of <paramref name="seconds"/>.</summary>
    void Gather(CableChain chain, float seconds);
    /// <summary>Changes when what the last <see cref="Gather"/> found moves, comes or goes.</summary>
    int Signature { get; }
    /// <summary>
    /// Pushes the free joints out, with friction, and notes in <see cref="CableChain.Normals"/> and <see cref="CableChain.Touched"/>
    /// what each one lies on.
    /// </summary>
    void Resolve(CableChain chain, float h);
    /// <summary>Gives the bodies the chain touched their share: the pushes, and <see cref="CableChain.Pressed"/>.</summary>
    void End(CableChain chain);
}

/// <summary>
/// The solver of a simulated cable: joints between links that pull and never push. Extended position-based dynamics with
/// small steps, where the links of a cable are solved together as one tridiagonal system instead of one after the other, so
/// a light rope holds a heavy load without stretching. Arrays are sized once and a step allocates nothing.
/// </summary>
internal sealed class CableChain
{
    public const int Substeps = 8;
    // A held joint can be elsewhere than the last step left it: the body's world moves it a little differently, or an end was
    // put on another anchor. A substep takes back this share of that jump, as taking all of it would give the bodies its speed.
    private const float Recovery = 0.06f, RecoverySpeed = 1;
    // Metres per second above which an anchor jumped instead of moving.
    private const float FastestAnchor = 50;
    // Seconds of stretching speed that pull like stretch: what keeps a load from bobbing on the rope.
    private const float StretchDamping = 0.04f;
    // Share of a link's compression that a substep takes back.
    private const float Unfold = 0.2f;
    private const float AirDensity = 1.2f, DragCoefficient = 1.1f;
    /// <summary>How far above a surface a joint still lies on it, in metres.</summary>
    public const float Skin = 0.002f;

    public readonly Vector3[] X, Previous, V, StepStart;
    /// <summary>Inverse mass of a joint that nothing holds.</summary>
    public readonly float[] InverseMass;
    /// <summary>Inverse of a joint's inertia, with what <see cref="Steady"/> adds: zero for a held joint.</summary>
    public readonly float[] W;
    /// <summary>The surface normal under a joint, or zero.</summary>
    public readonly Vector3[] Normals;
    /// <summary>The collider under a joint as <see cref="ICableContacts"/> counts them, or -1.</summary>
    public readonly int[] Touched;
    /// <summary>The impulse with which the tension presses each joint on its collider, over the step.</summary>
    public readonly Vector3[] Pressed;
    public readonly float[] Rest;
    /// <summary>Pull in each link in newtons, averaged over the last step.</summary>
    public readonly float[] Tension;

    private readonly CableLoad?[] _loads;
    private readonly Vector3[] _arms, _from, _to, _wind;
    private readonly bool[] _held, _slides, _idle;
    private readonly Vector3[] _directions, _first, _second;
    private readonly double[] _lambda, _change, _waiting, _strain, _diagonal, _offDiagonal, _right, _sweep;

    public float Radius, Friction, Damping, Bend, Stiffness;
    public Vector3 Gravity;
    /// <summary>What each substep multiplies the lengths of the links with, to wind the cable in or out.</summary>
    public float Reel = 1;
    /// <summary>The chain stays in the XY plane it is in.</summary>
    public bool Planar;
    public uint LayerMask;
    /// <summary>Bodies the chain does not collide with, because they hold it.</summary>
    public readonly List<ICableBody> Holders = [];

    public CableChain(int links)
    {
        var joints = links + 1;
        (X, Previous, V, StepStart, Normals, Pressed) = (new Vector3[joints], new Vector3[joints], new Vector3[joints], new Vector3[joints], new Vector3[joints], new Vector3[joints]);
        (InverseMass, W, Touched) = (new float[joints], new float[joints], new int[joints]);
        (Rest, Tension) = (new float[links], new float[links]);
        _loads = new CableLoad?[joints];
        (_arms, _from, _to, _wind) = (new Vector3[joints], new Vector3[joints], new Vector3[joints], new Vector3[joints]);
        (_held, _slides, _idle) = (new bool[joints], new bool[joints], new bool[links]);
        (_directions, _first, _second) = (new Vector3[links], new Vector3[links], new Vector3[links]);
        (_lambda, _change, _waiting, _strain) = (new double[links], new double[links], new double[links], new double[links]);
        (_diagonal, _offDiagonal, _right, _sweep) = (new double[links], new double[links], new double[links], new double[links]);
        Array.Fill(_directions, -Vector3.UnitY);
    }

    public int Links => Rest.Length;
    public int Joints => X.Length;

    /// <summary>Puts the chain at rest on <paramref name="points"/>.</summary>
    public void Place(ReadOnlySpan<Vector3> points)
    {
        foreach (var target in new[] { X, Previous, StepStart }) points.CopyTo(target);
        Array.Clear(V);
        Array.Clear(_waiting);
        Array.Clear(_strain);
        Array.Clear(Tension);
        Array.Clear(Normals);
    }

    /// <summary>Takes over a part of <paramref name="source"/> as it moves, from its joint <paramref name="first"/> on.</summary>
    public void TakeFrom(CableChain source, int first)
    {
        foreach (var (from, to) in new[] { (source.X, X), (source.Previous, Previous), (source.StepStart, StepStart), (source.V, V), (source.Normals, Normals) })
            Array.Copy(from, first, to, 0, Joints);
        Array.Copy(source.Rest, first, Rest, 0, Links);
        Array.Copy(source.Tension, first, Tension, 0, Links);
        Array.Copy(source._waiting, first, _waiting, 0, Links);
        Array.Copy(source._strain, first, _strain, 0, Links);
    }

    public void SetMass(float massPerMeter)
    {
        for (var joint = 0; joint < Joints; joint++)
        {
            var length = (joint > 0 ? Rest[joint - 1] : 0) + (joint < Links ? Rest[joint] : 0);
            InverseMass[joint] = 1 / (massPerMeter * MathF.Max(length * 0.5f, 1e-4f));
        }
    }

    // ---- A step ------------------------------------------------------------------------------------------------

    public void Release(int joint) => (_held[joint], _loads[joint], W[joint]) = (false, null, InverseMass[joint]);

    /// <summary>Holds a joint at a point that arrives at <paramref name="position"/> at the end of the step.</summary>
    public void Hold(int joint, Vector3 position, float seconds)
    {
        if (Vector3.Distance(X[joint], position) > FastestAnchor * seconds) Jump(joint, position);
        (_held[joint], _loads[joint], W[joint], _from[joint], _to[joint]) = (true, null, 0, X[joint], position);
    }

    /// <summary>Holds a joint at a point of a body.</summary>
    public void Hold(int joint, CableLoad load, Vector3 point)
    {
        (_held[joint], _loads[joint], W[joint], _arms[joint]) = (true, load, 0, point - load.Body.CenterOfMass);
        Jump(joint, point);
    }

    private void Jump(int joint, Vector3 to)
    {
        for (var link = Math.Max(0, joint - 1); link <= Math.Min(joint, Links - 1); link++)
        {
            var other = X[link == joint ? joint + 1 : joint - 1];
            _waiting[link] += Vector3.Distance(to, other) - Vector3.Distance(X[joint], other);
        }
        X[joint] = to;
    }

    public bool IsHeld(int joint) => _held[joint];

    public void Begin(IWind? wind, float windInfluence, bool globalWind, Vector3 ownWind, uint layers)
    {
        X.CopyTo(StepStart, 0);
        Array.Clear(Tension);
        Array.Clear(Pressed);
        Array.Fill(Touched, -1);
        for (var joint = 0; joint < Joints; joint++)
        {
            var air = wind is null || windInfluence == 0 ? ownWind : ownWind + wind.At(X[joint], layers, globalWind) * windInfluence;
            _wind[joint] = Planar ? air with { Z = 0 } : air;
        }
    }

    /// <param name="end">Share of the step that is over after the substep.</param>
    public void Predict(float h, float end)
    {
        for (var link = 0; link < Links; link++)
        {
            _waiting[link] -= Math.CopySign(Math.Min(Math.Abs(_waiting[link]) * Recovery, RecoverySpeed * h), _waiting[link]);
            _strain[link] = Math.Max(_lambda[link], _strain[link] * 0.9);
            _lambda[link] = 0;
            Rest[link] *= Reel;
        }
        Steady();
        var slowed = 1 / (1 + Damping * h);
        for (var joint = 0; joint < Joints; joint++)
        {
            Previous[joint] = X[joint];
            if (_loads[joint] is { } load) X[joint] += load.VelocityAt(_arms[joint]) * h;
            else if (_held[joint]) X[joint] = Vector3.Lerp(_from[joint], _to[joint], end);
            else
            {
                var share = W[joint] / InverseMass[joint];
                var velocity = V[joint] * slowed + Gravity * (h * share);
                var air = _wind[joint] - velocity;
                var length = (joint > 0 ? Rest[joint - 1] : 0) + (joint < Links ? Rest[joint] : 0);
                var drag = AirDensity * DragCoefficient * Radius * 0.5f * length * W[joint] * air.Length() * h;
                X[joint] += (velocity + air * (drag / (1 + drag))) * h;
            }
        }
    }

    /// <summary>
    /// Taut links swing their joints sideways at a rate that grows with the pull and as the links get short and light. Past
    /// what a substep can follow the chain would shake and give, so joints get enough inertia, without weight, to stay below.
    /// </summary>
    private void Steady()
    {
        for (var joint = 0; joint < Joints; joint++)
        {
            if (_held[joint]) continue;
            var (inertia, before, after) = (1.0 / InverseMass[joint], joint > 0 ? joint - 1 : joint, joint < Links ? joint : joint - 1);
            inertia = Math.Max(inertia, 4 * Math.Max(_strain[before] / Rest[before], _strain[after] / Rest[after]));
            W[joint] = (float)(1 / inertia);
        }
    }

    /// <summary>
    /// Pulls the links that are too long back to their length, all at once: finds the impulses that do it with every link
    /// taut, then lets go of links that would have to push and of joints that the pull lifts off a surface, and repeats.
    /// </summary>
    public void Pull(float h)
    {
        var links = Links;
        var taut = false;
        for (var link = 0; link < links; link++)
        {
            var way = X[link + 1] - X[link];
            var length = way.Length();
            if (length > 1e-7f) _directions[link] = way / length;
            var stretch = length - Rest[link] - _waiting[link];
            var growth = Math.Clamp(length - Vector3.Distance(Previous[link], Previous[link + 1]), 0, Math.Max(0, stretch));
            if (stretch > 0) stretch = (stretch + growth * StretchDamping / h) / Stiffening(h);
            _right[link] = stretch - Give(link, h) * _lambda[link];
            taut |= _right[link] > 1e-6 || _lambda[link] > 0;
            _idle[link] = _right[link] < -0.01 * Rest[link];
        }
        if (!taut) return;
        for (var joint = 0; joint < Joints; joint++) _slides[joint] = !_held[joint] && Normals[joint] != Vector3.Zero;

        for (var pass = 0; pass < 8; pass++)
        {
            Assemble(h);
            Solve();
            if (!Revise()) break;
        }

        for (var link = 0; link < links; link++)
        {
            var change = Math.Max(_change[link], -_lambda[link]);
            _change[link] = change;
            if (change == 0) continue;
            _lambda[link] += change;
            X[link] += _first[link] * (float)change;
            X[link + 1] -= _second[link] * (float)change;
            var impulse = _directions[link] * (float)(change / h);
            _loads[link]?.Apply(_arms[link], impulse);
            _loads[link + 1]?.Apply(_arms[link + 1], -impulse);
        }
        for (var joint = 0; joint < Joints; joint++)
            if (_slides[joint] && Vector3.Dot(Net(joint), Normals[joint]) is var press && press < 0) Pressed[joint] += Normals[joint] * (press / h);
    }

    /// <summary>Stretch per unit of the solver's multiplier, which is the pull times h².</summary>
    private double Give(int link, float h) => Math.Max(Rest[link] / ((double)Stiffness * h * h), 1e-9) / Stiffening(h);

    private static double Stiffening(float h) => 1 + StretchDamping / h;

    private void Assemble(float h)
    {
        for (var link = 0; link < Links; link++)
        {
            var direction = _directions[link];
            _first[link] = Move(link, direction);
            _second[link] = Move(link + 1, direction);
            _diagonal[link] = Vector3.Dot(direction, _first[link]) + Vector3.Dot(direction, _second[link]) + Give(link, h);
            if (link > 0) _offDiagonal[link - 1] = -Vector3.Dot(_second[link - 1], direction);
        }
    }

    /// <summary>How far a pull along <paramref name="direction"/> moves a joint. One that lies on a surface moves along it.</summary>
    private Vector3 Move(int joint, Vector3 direction)
    {
        if (_loads[joint] is { } load) return load.Give(_arms[joint], direction);
        if (_held[joint]) return Vector3.Zero;
        if (_slides[joint]) direction -= Normals[joint] * Vector3.Dot(direction, Normals[joint]);
        return direction * W[joint];
    }

    /// <summary>Gauss elimination of the tridiagonal system, where an idle link drops the pull it had.</summary>
    private void Solve()
    {
        double before = 0, beforeChange = 0;
        for (var link = 0; link < Links; link++)
        {
            if (_idle[link])
            {
                (_sweep[link], _change[link]) = (0, -_lambda[link]);
                (before, beforeChange) = (0, _change[link]);
                continue;
            }
            var side = link > 0 ? _offDiagonal[link - 1] : 0;
            var right = _right[link] - side * beforeChange;
            if (link + 1 < Links && _idle[link + 1]) right += _offDiagonal[link] * _lambda[link + 1];
            var pivot = _diagonal[link] - side * before;
            _sweep[link] = link + 1 < Links && !_idle[link + 1] ? _offDiagonal[link] / pivot : 0;
            _change[link] = right / pivot;
            (before, beforeChange) = (_sweep[link], _change[link]);
        }
        for (var link = Links - 2; link >= 0; link--) _change[link] -= _sweep[link] * _change[link + 1];
    }

    private bool Revise()
    {
        var changed = false;
        for (var link = 0; link < Links; link++)
        {
            if (!_idle[link])
            {
                if (_lambda[link] + _change[link] >= 0) continue;
                _idle[link] = changed = true;
                continue;
            }
            var left = _right[link] - _diagonal[link] * _change[link];
            if (link > 0) left -= _offDiagonal[link - 1] * _change[link - 1];
            if (link + 1 < Links) left -= _offDiagonal[link] * _change[link + 1];
            if (left <= 1e-7) continue;
            _idle[link] = false;
            changed = true;
        }
        if (changed) return true;
        for (var joint = 0; joint < Joints; joint++)
            if (_slides[joint] && Vector3.Dot(Net(joint), Normals[joint]) > 0)
            {
                _slides[joint] = false;
                changed = true;
            }
        return changed;
    }

    /// <summary>What the links beside a joint pull it with, together.</summary>
    private Vector3 Net(int joint) => (joint < Links ? _directions[joint] * (float)_change[joint] : default)
        - (joint > 0 ? _directions[joint - 1] * (float)_change[joint - 1] : default);

    public void Finish(ICableContacts? contacts, float h)
    {
        var straighten = Bend * Bend * 0.5f;
        if (straighten > 0)
            for (var joint = 1; joint < Links; joint++)
            {
                // Shares by mass keep the momentum of the three joints.
                var (before, at, after) = (W[joint - 1] * 0.5f, W[joint], W[joint + 1] * 0.5f);
                var total = (before + after) * 0.5f + at;
                if (total == 0) continue;
                var way = ((X[joint - 1] + X[joint + 1]) * 0.5f - X[joint]) * (straighten / total);
                X[joint] += way * at;
                X[joint - 1] -= way * before;
                X[joint + 1] -= way * after;
            }
        for (var link = 0; link < Links; link++)
        {
            if (W[link] + W[link + 1] == 0) continue;
            var way = X[link + 1] - X[link];
            var length = way.Length();
            var missing = Rest[link] - length;
            if (missing <= 0.02f * Rest[link]) continue;
            // Folded links leave the line they are on: always to the same side, so that a run repeats.
            var side = Planar ? new Vector3(-_directions[link].Y, _directions[link].X, 0) * ((link & 1) == 0 ? 1 : -1)
                : Vector3.Cross(_directions[link], (link & 1) == 0 ? Vector3.UnitX : Vector3.UnitZ);
            var push = (length > 1e-7f ? way / length : _directions[link]) * (missing * Unfold) + side * (missing * 0.05f);
            var share = W[link] / (W[link] + W[link + 1]);
            X[link] -= push * share;
            X[link + 1] += push * (1 - share);
        }
        contacts?.Resolve(this, h);
        for (var joint = 0; joint < Joints; joint++) V[joint] = (X[joint] - Previous[joint]) / h;
        for (var link = 0; link < Links; link++)
        {
            Tension[link] += (float)(_lambda[link] / ((double)h * h)) / Substeps;
        }
    }

    /// <summary>Metres per second of the fastest joint.</summary>
    public float Speed
    {
        get
        {
            var most = 0f;
            foreach (var velocity in V) most = MathF.Max(most, velocity.LengthSquared());
            return MathF.Sqrt(most);
        }
    }

    /// <summary>Stops every joint where it is.</summary>
    public void Settle()
    {
        Array.Clear(V);
        X.CopyTo(StepStart, 0);
    }

    public bool IsFinite
    {
        get
        {
            var sum = 0f;
            foreach (var joint in X) sum += joint.LengthSquared();
            return float.IsFinite(sum);
        }
    }
}
