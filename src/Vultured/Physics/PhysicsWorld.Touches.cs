using System.Numerics;
using MagicPhysX;
using static MagicPhysX.NativeMethods;

namespace Vultured.Physics;

public sealed unsafe partial class PhysicsWorld
{
    private readonly Dictionary<(object A, object B, bool Trigger), Touch> _touches = [];
    // Touches that a destroyed body or character ended; its behaviours still get their exit.
    private readonly List<Touch> _endedTouches = [];
    private readonly List<Touch> _stepTouches = [];

    private ScriptSession? _listener;
    private (int Scripts, int Bodies) _reported;

    /// <summary>
    /// Sends what touches in each step to the collision and trigger callbacks of <paramref name="scripts"/>. Call it before
    /// every step: it makes PhysX report the contacts of the bodies whose scripts listen, and nothing before one does.
    /// </summary>
    internal void ReportTouches(ScriptSession scripts)
    {
        var current = (scripts.ContactScriptsVersion, BodyVersion);
        if (!scripts.HasContactScripts || (_listener == scripts && _reported == current)) return;
        (_listener, _reported) = (scripts, current);
        foreach (var body in _bodies)
            if (body.Tag is Node node && scripts.ListensToContacts(node) && (!body.ReportCollisions || scripts.NewContactNodes.Contains(node)))
                body.EnableCollisionReports();
        scripts.NewContactNodes.Clear();
    }

    /// <summary>Changes when a body is created or its <see cref="PhysicsBody.Tag"/> is set.</summary>
    internal int BodyVersion { get; set; }

    private Touch TouchOf(object a, object b, bool isTrigger)
    {
        if (_touches.TryGetValue((a, b, isTrigger), out var touch) || _touches.TryGetValue((b, a, isTrigger), out touch)) return touch;
        touch = new Touch(a, b, isTrigger);
        _touches.Add((a, b, isTrigger), touch);
        return touch;
    }

    private void TrackTrigger(in PxTriggerPair pair)
    {
        if (!_byActor.TryGetValue((nint)pair.triggerActor, out var trigger) || !_byActor.TryGetValue((nint)pair.otherActor, out var other)) return;
        var key = ((nint)pair.triggerShape, (nint)pair.otherShape);
        if ((pair.status & PxPairFlag.NotifyTouchFound) != 0) TouchOf(trigger, other, isTrigger: true).Shapes.Add(key);
        else if (_touches.TryGetValue((trigger, other, true), out var touch)) touch.Shapes.Remove(key);
    }

    /// <summary>Ends every touch of a body or character that is going away.</summary>
    private void EndTouches(object participant)
    {
        foreach (var (key, touch) in _touches)
        {
            if (touch.A != participant && touch.B != participant) continue;
            touch.Shapes.Clear();
            touch.Reported = false;
            _touches.Remove(key);
            _endedTouches.Add(touch);
        }
    }

    /// <summary>Forgets a native shape that was replaced or became, or stopped being, a trigger. PhysX reports the new one afresh.</summary>
    internal void ForgetShape(PxShape* shape)
    {
        foreach (var touch in _touches.Values)
            touch.Shapes.RemoveWhere(pair => pair.Item1 == (nint)shape || pair.Item2 == (nint)shape);
    }

    private void DispatchTouches()
    {
        if (_listener is not null) SampleCharacterTouches();
        _stepTouches.Clear();
        _stepTouches.AddRange(_endedTouches);
        _endedTouches.Clear();
        _stepTouches.AddRange(_touches.Values);
        foreach (var touch in _stepTouches)
        {
            touch.NodeA = NodeOf(touch.A);
            touch.NodeB = NodeOf(touch.B);
            if (touch.Shapes.Count > 0) touch.Reported |= touch.IsTrigger;
            else if (!touch.Reported) _touches.Remove((touch.A, touch.B, touch.IsTrigger));
        }
        try { _listener?.Dispatch(_stepTouches); }
        finally
        {
            foreach (var touch in _stepTouches) touch.Contacts.Clear();
        }
    }

    private static Node? NodeOf(object participant) =>
        (participant is PhysicsBody body ? body.Tag : ((CharacterController)participant).Tag) as Node;

    /// <summary>
    /// PhysX moves a character by sweeping and reports no contacts for it, so what its capsule touches is asked for after
    /// each step: solid colliders within its contact offset, and triggers that reach the capsule itself.
    /// </summary>
    private void SampleCharacterTouches()
    {
        foreach (var touch in _touches.Values)
            if (touch.A is CharacterController) touch.Shapes.Clear();

        foreach (var character in _characters)
        {
            var capsule = character.TouchCapsule;
            var inflation = capsule.Radius - character.Options.Radius;
            var geometry = PxCapsuleGeometry_new(capsule.Radius, capsule.HalfHeight);
            var pose = MakePose(capsule.Center, Quaternion.CreateFromAxisAngle(Vector3.UnitZ, MathF.PI / 2));
            foreach (var hit in OverlapEverything(&geometry, &pose))
            {
                if (GetBody(hit.actor) is not { } body) continue;
                var isTrigger = IsTriggerShape(hit.shape);
                if (isTrigger)
                {
                    // Characters count as the default layer.
                    var data = PxShape_getSimulationFilterData(hit.shape);
                    if (data.word3 != 0 && (data.word2 & 1) == 0) continue;
                }
                var shapePose = PxShapeExt_getGlobalPose(hit.shape, hit.actor);
                PxVec3 direction;
                float depth;
                var separated = PxGeometryQuery_computePenetration(&direction, &depth, (PxGeometry*)&geometry, &pose,
                    PxShape_getGeometry(hit.shape), &shapePose, default);
                if (isTrigger && (!separated || depth < inflation)) continue;

                var touch = TouchOf(character, body, isTrigger);
                touch.Shapes.Add(((nint)character.Native, (nint)hit.shape));
                touch.Reported = true;
                if (isTrigger) continue;
                Vector3 normal = separated ? direction : Vector3.UnitY;
                var side = Vector3.UnitY * (normal.Y > 0.5f ? -capsule.HalfHeight : normal.Y < -0.5f ? capsule.HalfHeight : 0);
                var point = capsule.Center + side - normal * character.Options.Radius;
                touch.Contacts.Add(new(point, normal, separated ? inflation - depth : 0, Vector3.Zero) { Surface = SurfaceOf(body, (nint)hit.shape, point) });
            }
        }
    }

    private PxOverlapHit[] _overlaps = new PxOverlapHit[32];

    /// <summary>The shapes that overlap; valid until the next call.</summary>
    private ReadOnlySpan<PxOverlapHit> OverlapEverything(PxCapsuleGeometry* geometry, PxTransform* pose)
    {
        // Every body shape has a layer bit; the shapes of the characters themselves have none.
        var data = new PxFilterData { word0 = uint.MaxValue };
        var filter = PxQueryFilterData_new_1(&data, PxQueryFlags.Static | PxQueryFlags.Dynamic);
        while (true)
        {
            int count;
            fixed (PxOverlapHit* buffer = _overlaps)
                count = PxSceneQueryExt_overlapMultiple(_scene, (PxGeometry*)geometry, pose, buffer, (uint)_overlaps.Length, &filter, null);
            if (count >= 0 && count < _overlaps.Length) return _overlaps.AsSpan(0, count);
            _overlaps = new PxOverlapHit[_overlaps.Length * 2];
        }
    }
}
