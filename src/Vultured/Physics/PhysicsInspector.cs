using System.Numerics;
using ImGuiNET;

namespace Vultured.Physics;

/// <summary>
/// Immediate-mode property panels for physics objects. Call them between <see cref="Application"/> update calls
/// inside a window the caller opened; every edit is applied to the live body or joint at once. Each method
/// returns true when something changed this frame.
/// </summary>
public static class PhysicsInspector
{
    private static readonly string[] DetectionNames = Enum.GetNames<CollisionDetection>();
    private static readonly string[] ShapeNames = ["Box", "Sphere", "Capsule", "Convex (read only)"];

    /// <summary>Body type, mass, and one section per collider: shape, size, offset, trigger flag and material.</summary>
    public static bool DrawBody(PhysicsBody body)
    {
        if (body.IsDestroyed)
        {
            ImGui.TextDisabled("Destroyed");
            return false;
        }

        var changed = false;
        ImGui.Text(body.IsStatic ? "Static body" : body.IsKinematic ? "Kinematic body" : "Dynamic body");

        if (body.IsDynamic)
        {
            var kinematic = body.IsKinematic;
            if (ImGui.Checkbox("Kinematic", ref kinematic)) { body.IsKinematic = kinematic; changed = true; }

            var density = body.Density;
            if (Drag("Density (kg/m3)", ref density, 5f, 1f, 20000f)) { body.Density = density; changed = true; }

            var mass = body.Mass;
            if (Drag("Mass (kg)", ref mass, 0.1f, 0.001f, 100000f)) { body.Mass = mass; changed = true; }

            var damping = body.AngularDamping;
            if (Drag("Angular damping", ref damping, 0.01f, 0f, 100f)) { body.AngularDamping = damping; changed = true; }
            changed |= DrawMotion(body);
        }

        var colliders = body.Colliders.ToArray();
        for (var i = 0; i < colliders.Length; i++)
        {
            ImGui.PushID(i);
            if (ImGui.TreeNodeEx($"Collider {i}: {ShapeNames[ShapeIndex(colliders[i].Shape)]}", ImGuiTreeNodeFlags.DefaultOpen))
            {
                changed |= DrawCollider(colliders[i]);
                if (ImGui.Button("Remove collider")) { colliders[i].Destroy(); changed = true; }
                ImGui.TreePop();
            }
            ImGui.PopID();
        }

        if (ImGui.Button("Add box collider")) { body.AddCollider(new ColliderShape.Box(Vector3.One)); changed = true; }
        return changed;
    }

    // Without the flag a number typed after Ctrl+click skips the range, and the setters throw on most of those.
    private static bool Drag(string label, ref float value, float speed, float min, float max) =>
        ImGui.DragFloat(label, ref value, speed, min, max, "%.3f", ImGuiSliderFlags.AlwaysClamp);

    private static bool Slider(string label, ref float value, float min, float max) =>
        ImGui.SliderFloat(label, ref value, min, max, "%.3f", ImGuiSliderFlags.AlwaysClamp);

    private static bool DrawMotion(PhysicsBody body)
    {
        var changed = false;
        var linearDamping = body.LinearDamping;
        if (Drag("Linear damping", ref linearDamping, 0.01f, 0f, 100f)) { body.LinearDamping = linearDamping; changed = true; }

        var gravityScale = body.GravityScale;
        if (Drag("Gravity scale", ref gravityScale, 0.01f, -10f, 10f)) { body.GravityScale = gravityScale; changed = true; }

        var detection = (int)body.CollisionDetection;
        if (ImGui.Combo("Collision detection", ref detection, DetectionNames, DetectionNames.Length))
        {
            body.CollisionDetection = (CollisionDetection)detection;
            changed = true;
        }

        var locked = (int)body.LockedAxes;
        var before = locked;
        DrawAxes("Lock position", 0);
        DrawAxes("Lock rotation", 3);
        if (locked != before) { body.LockedAxes = (BodyAxes)locked; changed = true; }

        var maxLinear = body.MaxLinearVelocity;
        if (Drag("Max speed (m/s, 0 = none)", ref maxLinear, 0.5f, 0f, 10000f)) { body.MaxLinearVelocity = maxLinear; changed = true; }
        var maxAngular = body.MaxAngularVelocity;
        if (Drag("Max spin (rad/s, 0 = none)", ref maxAngular, 0.5f, 0f, 10000f)) { body.MaxAngularVelocity = maxAngular; changed = true; }
        var sleepThreshold = body.SleepThreshold;
        if (Drag("Sleep threshold (m2/s2)", ref sleepThreshold, 0.001f, 0f, 10f)) { body.SleepThreshold = sleepThreshold; changed = true; }

        int position = body.SolverPositionIterations, velocity = body.SolverVelocityIterations;
        var iterations = ImGui.SliderInt("Position iterations", ref position, 1, 255);
        iterations |= ImGui.SliderInt("Velocity iterations", ref velocity, 1, 255);
        if (iterations) { body.SetSolverIterations(Math.Clamp(position, 1, 255), Math.Clamp(velocity, 1, 255)); changed = true; }

        var customCenter = body.CenterOfMassOffset is not null;
        var center = body.CenterOfMassOffset ?? Vector3.Zero;
        if (ImGui.Checkbox("Override centre of mass", ref customCenter)) { body.CenterOfMassOffset = customCenter ? center : null; changed = true; }
        if (customCenter && ImGui.DragFloat3("Centre of mass (m)", ref center, 0.01f)) { body.CenterOfMassOffset = center; changed = true; }

        if (!body.IsKinematic && ImGui.Button(body.IsSleeping ? "Wake up" : "Put to sleep"))
        {
            if (body.IsSleeping) body.WakeUp();
            else body.Sleep();
            changed = true;
        }
        return changed;

        void DrawAxes(string label, int firstBit)
        {
            for (var axis = 0; axis < 3; axis++)
            {
                ImGui.CheckboxFlags($"{"XYZ"[axis]}##{label}", ref locked, 1 << (firstBit + axis));
                ImGui.SameLine();
            }
            ImGui.TextUnformatted(label);
        }
    }

    /// <summary>Shape type and dimensions, local offset and rotation, trigger toggle and the shared material.</summary>
    public static bool DrawCollider(PhysicsCollider collider)
    {
        var changed = false;
        var kind = ShapeIndex(collider.Shape);
        if (kind == 3)
            ImGui.TextDisabled("Convex hull: shape cannot be edited here");
        else
        {
            if (ImGui.Combo("Shape", ref kind, ShapeNames, 3)) { collider.Shape = Convert(collider.Shape, kind); changed = true; }
            changed |= DrawDimensions(collider);
        }

        var offset = collider.Offset;
        if (ImGui.DragFloat3("Offset", ref offset, 0.01f)) { collider.Offset = offset; changed = true; }

        var euler = ToEulerDegrees(collider.OffsetRotation);
        if (ImGui.DragFloat3("Rotation (deg)", ref euler, 0.5f))
        {
            collider.OffsetRotation = Quaternion.CreateFromYawPitchRoll(
                float.DegreesToRadians(euler.Y), float.DegreesToRadians(euler.X), float.DegreesToRadians(euler.Z));
            changed = true;
        }

        var trigger = collider.IsTrigger;
        if (ImGui.Checkbox("Trigger", ref trigger)) { collider.IsTrigger = trigger; changed = true; }

        var material = collider.Material;
        var staticFriction = material.StaticFriction;
        if (Slider("Static friction", ref staticFriction, 0f, 2f)) { material.StaticFriction = staticFriction; changed = true; }
        var dynamicFriction = material.DynamicFriction;
        if (Slider("Dynamic friction", ref dynamicFriction, 0f, 2f)) { material.DynamicFriction = dynamicFriction; changed = true; }
        var restitution = material.Restitution;
        if (Slider("Restitution", ref restitution, 0f, 1f)) { material.Restitution = restitution; changed = true; }
        ImGui.TextWrapped("Material values apply to every collider sharing it.");
        return changed;
    }

    /// <summary>Break limits, collision between the connected bodies, and the controls of the joint's own type.</summary>
    public static bool DrawJoint(PhysicsJoint joint)
    {
        if (joint.IsDestroyed)
        {
            ImGui.TextDisabled("Destroyed");
            return false;
        }

        var changed = false;
        ImGui.Text(joint.IsBroken ? $"{joint.GetType().Name} (broken)" : joint.GetType().Name);

        var collide = joint.CollideConnected;
        if (ImGui.Checkbox("Collide connected bodies", ref collide)) { joint.CollideConnected = collide; changed = true; }

        var force = Math.Min(joint.BreakForce, 1e7f);
        var torque = Math.Min(joint.BreakTorque, 1e7f);
        var breakable = joint.BreakForce < PhysicsJoint.Unbreakable || joint.BreakTorque < PhysicsJoint.Unbreakable;
        if (ImGui.Checkbox("Breakable", ref breakable))
        {
            if (breakable) joint.SetBreakLimits(1000f, 1000f);
            else joint.SetBreakLimits(PhysicsJoint.Unbreakable, PhysicsJoint.Unbreakable);
            changed = true;
        }
        if (breakable)
        {
            var edited = Drag("Break force (N)", ref force, 10f, 0f, 1e7f);
            edited |= Drag("Break torque (Nm)", ref torque, 10f, 0f, 1e7f);
            if (edited) { joint.SetBreakLimits(force, torque); changed = true; }
        }

        switch (joint)
        {
            case RevoluteJoint hinge:
                ImGui.Text($"Angle {float.RadiansToDegrees(hinge.Angle):0.0} deg, speed {hinge.Velocity:0.00} rad/s");
                changed |= DrawAngleRange("Limit", hinge.LimitEnabled, hinge.LowerLimit, hinge.UpperLimit,
                    (lo, hi) => hinge.SetLimit(lo, hi), hinge.ClearLimit);
                var motor = hinge.MotorEnabled;
                var speed = hinge.MotorVelocity;
                var maxTorque = Math.Min(hinge.MotorMaxTorque, 1e6f);
                var motorChanged = ImGui.Checkbox("Motor", ref motor);
                if (motor)
                {
                    motorChanged |= Drag("Target speed (rad/s)", ref speed, 0.05f, -100f, 100f);
                    motorChanged |= Drag("Max torque (Nm)", ref maxTorque, 1f, 0f, 1e6f);
                }
                if (motorChanged)
                {
                    if (motor) hinge.SetMotor(speed, maxTorque); else hinge.DisableMotor();
                    changed = true;
                }
                break;

            case PrismaticJoint slider:
                ImGui.Text($"Position {slider.Position:0.000} m");
                var limit = slider.LimitEnabled;
                var lower = slider.LowerLimit;
                var upper = slider.UpperLimit;
                var sliderChanged = ImGui.Checkbox("Limit", ref limit);
                if (limit)
                {
                    sliderChanged |= ImGui.DragFloat("Lower (m)", ref lower, 0.01f);
                    sliderChanged |= ImGui.DragFloat("Upper (m)", ref upper, 0.01f);
                }
                if (sliderChanged)
                {
                    if (limit && lower < upper) slider.SetLimit(lower, upper); else if (!limit) slider.ClearLimit();
                    changed = true;
                }
                break;

            case SphericalJoint ball:
                ImGui.Text($"Swing {float.RadiansToDegrees(ball.SwingY):0.0}, {float.RadiansToDegrees(ball.SwingZ):0.0} deg");
                var cone = ball.LimitEnabled;
                var y = float.RadiansToDegrees(ball.YLimitAngle == 0 ? 0.5f : ball.YLimitAngle);
                var z = float.RadiansToDegrees(ball.ZLimitAngle == 0 ? 0.5f : ball.ZLimitAngle);
                var coneChanged = ImGui.Checkbox("Cone limit", ref cone);
                if (cone)
                {
                    coneChanged |= Slider("Y half-angle (deg)", ref y, 1f, 179f);
                    coneChanged |= Slider("Z half-angle (deg)", ref z, 1f, 179f);
                }
                if (coneChanged)
                {
                    if (cone) ball.SetConeLimit(float.DegreesToRadians(y), float.DegreesToRadians(z)); else ball.ClearLimit();
                    changed = true;
                }
                break;

            case DistanceJoint rope:
                ImGui.Text($"Distance {rope.Distance:0.000} m");
                var min = rope.MinDistance;
                var max = rope.MaxDistance ?? 0f;
                var hasMax = rope.MaxDistance is not null;
                var rangeChanged = Drag("Min (m)", ref min, 0.01f, 0f, 1000f);
                rangeChanged |= ImGui.Checkbox("Max", ref hasMax);
                if (hasMax)
                {
                    if (rope.MaxDistance is null) max = Math.Max(min, rope.Distance);
                    rangeChanged |= Drag("Max (m)", ref max, 0.01f, 0f, 1000f);
                }
                if (rangeChanged) { rope.SetRange(min, hasMax ? Math.Max(min, max) : null); changed = true; }
                var spring = rope.SpringEnabled;
                var stiffness = rope.Stiffness;
                var damping = rope.Damping;
                var springChanged = ImGui.Checkbox("Spring", ref spring);
                if (spring)
                {
                    springChanged |= Drag("Stiffness", ref stiffness, 1f, 0f, 100000f);
                    springChanged |= Drag("Damping", ref damping, 0.1f, 0f, 10000f);
                }
                if (springChanged)
                {
                    if (spring) rope.SetSpring(stiffness, damping); else rope.DisableSpring();
                    changed = true;
                }
                break;

            case D6Joint d6:
                string[] motions = ["Locked", "Limited", "Free"];
                foreach (var axis in Enum.GetValues<D6Axis>())
                {
                    var motion = (int)d6.GetMotion(axis);
                    if (ImGui.Combo(axis.ToString(), ref motion, motions, motions.Length))
                    {
                        d6.SetMotion(axis, (JointMotion)motion);
                        changed = true;
                    }
                }
                ImGui.TextDisabled("Set the ranges of limited axes from code (SetLinearLimit, SetTwistLimit, SetSwingLimit).");
                break;
        }
        return changed;
    }

    private static bool DrawAngleRange(string label, bool enabled, float lower, float upper, Action<float, float> set, Action clear)
    {
        var lo = float.RadiansToDegrees(lower);
        var hi = float.RadiansToDegrees(upper);
        var edited = ImGui.Checkbox(label, ref enabled);
        if (enabled)
        {
            edited |= Drag("Lower (deg)", ref lo, 0.5f, -179f, 179f);
            edited |= Drag("Upper (deg)", ref hi, 0.5f, -179f, 179f);
        }
        if (!edited) return false;
        if (!enabled) clear();
        else if (lo < hi) set(float.DegreesToRadians(lo), float.DegreesToRadians(hi));
        return true;
    }

    private static bool DrawDimensions(PhysicsCollider collider)
    {
        switch (collider.Shape)
        {
            case ColliderShape.Box box:
            {
                var size = box.Size;
                if (!ImGui.DragFloat3("Size", ref size, 0.01f, 0.01f, 1000f)) return false;
                collider.Shape = new ColliderShape.Box(Vector3.Max(size, new Vector3(0.01f)));
                return true;
            }
            case ColliderShape.Sphere sphere:
            {
                var radius = sphere.Radius;
                if (!Drag("Radius", ref radius, 0.01f, 0.01f, 1000f)) return false;
                collider.Shape = new ColliderShape.Sphere(Math.Max(radius, 0.01f));
                return true;
            }
            case ColliderShape.Capsule capsule:
            {
                var radius = capsule.Radius;
                var height = capsule.Height;
                var edited = Drag("Radius", ref radius, 0.01f, 0.01f, 1000f);
                edited |= Drag("Height", ref height, 0.01f, 0.02f, 1000f);
                if (!edited) return false;
                collider.Shape = new ColliderShape.Capsule(Math.Max(radius, 0.01f), Math.Max(height, 2 * Math.Max(radius, 0.01f)));
                return true;
            }
            default:
                return false;
        }
    }

    private static int ShapeIndex(ColliderShape shape) => shape switch
    {
        ColliderShape.Box => 0,
        ColliderShape.Sphere => 1,
        ColliderShape.Capsule => 2,
        _ => 3,
    };

    /// <summary>A shape of the chosen kind with about the same extent as the old one.</summary>
    private static ColliderShape Convert(ColliderShape from, int kind)
    {
        var extent = from switch
        {
            ColliderShape.Box b => b.Size,
            ColliderShape.Sphere s => new Vector3(s.Radius * 2),
            ColliderShape.Capsule c => new Vector3(c.Radius * 2, c.Height, c.Radius * 2),
            _ => Vector3.One,
        };
        var radius = Math.Max(0.01f, Math.Min(extent.X, extent.Z) / 2);
        return kind switch
        {
            0 => new ColliderShape.Box(extent),
            1 => new ColliderShape.Sphere(radius),
            _ => new ColliderShape.Capsule(radius, Math.Max(extent.Y, radius * 2 + 0.01f)),
        };
    }

    private static Vector3 ToEulerDegrees(Quaternion q)
    {
        // Inverse of Quaternion.CreateFromYawPitchRoll: X is pitch, Y is yaw, Z is roll.
        var sinPitch = 2 * (q.W * q.X - q.Y * q.Z);
        var pitch = MathF.Abs(sinPitch) >= 1 ? MathF.CopySign(MathF.PI / 2, sinPitch) : MathF.Asin(sinPitch);
        var yaw = MathF.Atan2(2 * (q.W * q.Y + q.X * q.Z), 1 - 2 * (q.X * q.X + q.Y * q.Y));
        var roll = MathF.Atan2(2 * (q.W * q.Z + q.X * q.Y), 1 - 2 * (q.X * q.X + q.Z * q.Z));
        return new Vector3(float.RadiansToDegrees(pitch), float.RadiansToDegrees(yaw), float.RadiansToDegrees(roll));
    }
}
