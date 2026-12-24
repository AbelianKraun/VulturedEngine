using System.Numerics;

namespace Vultured.Physics2D;

public sealed partial class PhysicsWorld2D
{
    private readonly Dictionary<(object A, object B, bool Trigger), Touch> _touches = [];
    // Touches a destroyed body ended; the scripts of the other one still get their exit.
    private readonly List<Touch> _endedTouches = [];
    private readonly List<Touch> _stepTouches = [];

    /// <summary>
    /// Sends what touched in the last step to the collision and trigger callbacks of <paramref name="scripts"/>, by the same
    /// rules as the 3D physics.
    /// </summary>
    internal void Report(ScriptSession scripts)
    {
        if (!scripts.HasContactScripts && _touches.Count == 0 && _endedTouches.Count == 0) return;
        foreach (var body in _bodies)
        {
            var listens = body.Tag is Node node && scripts.ListensToContacts(node);
            if (listens && !body.Listens)
            {
                // A script that arrives later still hears of what already rests there.
                body.WakeUp();
                foreach (var contact in body.Contacts) contact.Other(body).WakeUp();
            }
            body.Listens = listens;
        }
        foreach (var contact in _active)
        {
            if (!contact.Touching)
            {
                Release(contact);
                continue;
            }
            if (!contact.BodyA.Listens && !contact.BodyB.Listens) continue;
            var touch = contact.Touch ??= Touch(contact);
            touch.Reported = true;
            if (contact.Sensor) continue;
            ref var manifold = ref contact.Manifold;
            // The normal goes from A to B, and a contact is seen from the touch's first body.
            var normal = contact.BodyA == touch.A ? -manifold.Normal : manifold.Normal;
            var (own, other) = (contact.A.Collider.Surface, contact.B.Collider.Surface);
            if (contact.BodyA != touch.A) (own, other) = (other, own);
            if (manifold.Count > 0) touch.Contacts.Add(Point(manifold.P0, normal) with { OwnSurface = own, Surface = other });
            if (manifold.Count > 1) touch.Contacts.Add(Point(manifold.P1, normal) with { OwnSurface = own, Surface = other });
        }

        _stepTouches.Clear();
        _stepTouches.AddRange(_endedTouches);
        _endedTouches.Clear();
        _stepTouches.AddRange(_touches.Values);
        foreach (var touch in _stepTouches)
        {
            touch.NodeA = ((PhysicsBody2D)touch.A).Tag as Node;
            touch.NodeB = ((PhysicsBody2D)touch.B).Tag as Node;
            if (touch.Shapes.Count == 0 && !touch.Reported) _touches.Remove((touch.A, touch.B, touch.IsTrigger));
        }
        try { scripts.Dispatch(_stepTouches); }
        finally
        {
            foreach (var touch in _stepTouches) touch.Contacts.Clear();
        }

        static ContactPoint Point(in ManifoldPoint point, Vector2 normal) =>
            new(new(point.Point, 0), new(normal, 0), point.Separation, new(normal * point.TotalImpulse, 0));
    }

    private Touch Touch(Contact2D contact)
    {
        var (a, b) = (contact.BodyA, contact.BodyB);
        if (!_touches.TryGetValue((a, b, contact.Sensor), out var touch) && !_touches.TryGetValue((b, a, contact.Sensor), out touch))
            _touches.Add((a, b, contact.Sensor), touch = new(a, b, contact.Sensor));
        touch.Shapes.Add((contact.A.Id, contact.B.Id));
        return touch;
    }

    private static void Release(Contact2D contact)
    {
        contact.Touch?.Shapes.Remove((contact.A.Id, contact.B.Id));
        contact.Touch = null;
    }

    private void EndTouches(PhysicsBody2D body)
    {
        foreach (var (key, touch) in _touches)
        {
            if (touch.A != body && touch.B != body) continue;
            touch.Shapes.Clear();
            touch.Reported = false;
            _touches.Remove(key);
            _endedTouches.Add(touch);
        }
    }
}
