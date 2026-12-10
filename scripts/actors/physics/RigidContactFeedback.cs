using Godot;
using System;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

internal sealed class RigidContactFeedback(KiwiTimelinePhysics physics, double time, double sourceSpeed)
{
    private readonly record struct Body(float InverseMass, float InverseInertia, float SpeedRatio);
    private readonly Dictionary<string, Body> _bodies = new(StringComparer.Ordinal);
    internal readonly record struct Contact(Vector3 Velocity, Vector3 Arm, float InverseMass, float InverseInertia)
    {
        internal float EffectiveInverseMass(Vector3 direction) =>
            InverseMass + Arm.Cross(direction).LengthSquared() * InverseInertia;
    }

    internal bool Prepare(Settings hit, Settings state)
    {
        if (!TryContact(hit["actor"].AsString(), hit["point"].AsVector3(), state, out var contact)) return false;
        hit["velocity"] = contact.Velocity;
        hit["fluid_body_inverse_mass"] = contact.InverseMass;
        hit["fluid_body_inverse_inertia"] = contact.InverseInertia;
        hit["fluid_body_arm"] = contact.Arm;
        return true;
    }

    internal bool TryContact(string id, Vector3 point, out Contact contact)
    {
        using var state = physics.debris.lookup(physics, id);
        return TryContact(id, point, state, out contact);
    }

    private bool TryContact(string id, Vector3 point, Settings state, out Contact contact)
    {
        contact = default;
        if (!point.IsFinite() || !double.IsFinite(sourceSpeed) || sourceSpeed <= 0 ||
            state.Count == 0 || !state.GetValueOrDefault("responds", false).AsBool()) return false;
        if (!_bodies.TryGetValue(id, out var body))
        {
            string owner = id;
            Vector3 dimensions;
            if (physics.debris.bodies.TryGetValue(id, out var fragment))
            {
                using var entry = fragment.AsGodotDictionary();
                owner = entry["owner"].AsString();
                dimensions = state["mesh"].As<KiwiModelMesh>().bounds().Size;
            }
            else
            {
                if (!physics.prototypes.TryGetValue(owner, out var raw)) return false;
                using var authored = raw.AsGodotDictionary();
                using var geometry = authored["geometry"].AsGodotDictionary();
                dimensions = geometry.GetValueOrDefault("collision_bounds", geometry.GetValueOrDefault("bounds",new Aabb(-Vector3.One*.5f,Vector3.One))).AsAabb().Size;
            }
            if (!physics.prototypes.TryGetValue(owner, out var data)) return false;
            using var prototype = data.AsGodotDictionary();
            using var config = physics.debris.settings(physics, id, time);
            var pose = state["pose"].AsTransform3D();
            float mass = config["mass"].AsSingle();
            double clipSpeed = prototype["clip"].As<ActorClip>().playback_speed;
            if (!pose.IsFinite() || !dimensions.IsFinite() || !float.IsFinite(mass) || !double.IsFinite(clipSpeed) || clipSpeed <= 0) return false;
            float inverseMass = 1 / Math.Max(.001f, mass);
            float inverseInertia = 12 * inverseMass / Math.Max(.001f, (dimensions * pose.Basis.Scale.Abs()).LengthSquared());
            float ratio = (float)(clipSpeed / sourceSpeed);
            if (!float.IsFinite(inverseInertia) || !float.IsFinite(ratio) || ratio <= 0) return false;
            body = new Body(inverseMass, inverseInertia, ratio);
            _bodies.Add(id, body);
        }
        var arm = point - state["pose"].AsTransform3D().Origin;
        var velocity = (state["v"].AsVector3() + state["w"].AsVector3().Cross(arm)) * body.SpeedRatio;
        if (!arm.IsFinite() || !velocity.IsFinite()) return false;
        contact = new Contact(velocity, arm, body.InverseMass, body.InverseInertia);
        return true;
    }

    internal void Apply(string id, Vector3 point, Vector3 impulse)
    {
        if (!_bodies.TryGetValue(id, out var body) || !impulse.IsFinite()) return;
        using var state = physics.debris.lookup(physics, id);
        if (!state.GetValueOrDefault("responds", false).AsBool()) return;
        var arm = point - state["pose"].AsTransform3D().Origin;
        impulse /= body.SpeedRatio;
        if (!arm.IsFinite() || !impulse.IsFinite()) return;
        ApplyImpulses(state, body, impulse, arm.Cross(impulse));
    }

    internal void ApplyNet(string id, Vector3 impulse, Vector3 torqueImpulse)
    {
        if (!_bodies.TryGetValue(id, out var body) || !impulse.IsFinite() || !torqueImpulse.IsFinite()) return;
        using var state = physics.debris.lookup(physics, id);
        if (!state.GetValueOrDefault("responds", false).AsBool()) return;
        var linear = impulse / body.SpeedRatio;
        var torque = torqueImpulse / body.SpeedRatio;
        if (!linear.IsFinite() || !torque.IsFinite()) return;
        ApplyImpulses(state, body, linear, torque);
    }

    internal bool PreviewNet(string id, Vector3 impulse, Vector3 torqueImpulse, out Vector3 applied, out Vector3 appliedTorque)
    {
        applied = appliedTorque = Vector3.Zero;
        if (!_bodies.TryGetValue(id, out var body) || !impulse.IsFinite() || !torqueImpulse.IsFinite() ||
            body.InverseMass <= 0 || body.InverseInertia <= 0) return false;
        using var state = physics.debris.lookup(physics, id);
        if (!state.GetValueOrDefault("responds", false).AsBool()) return false;
        var velocity = state["v"].AsVector3();
        var spin = state["w"].AsVector3();
        if (!velocity.IsFinite() || !spin.IsFinite()) return false;
        var nextVelocity = velocity + impulse / body.SpeedRatio * body.InverseMass;
        var nextSpin = spin + torqueImpulse / body.SpeedRatio * body.InverseInertia;
        if (!nextVelocity.IsFinite() || !nextSpin.IsFinite()) return false;
        nextVelocity = nextVelocity.LimitLength(100);
        nextSpin = nextSpin.LimitLength(30);
        applied = (nextVelocity - velocity) / body.InverseMass * body.SpeedRatio;
        appliedTorque = (nextSpin - spin) / body.InverseInertia * body.SpeedRatio;
        return applied.IsFinite() && appliedTorque.IsFinite();
    }

    private static void ApplyImpulses(Settings state, Body body, Vector3 impulse, Vector3 torqueImpulse)
    {
        var velocity = state["v"].AsVector3() + impulse * body.InverseMass;
        var spin = state["w"].AsVector3() + torqueImpulse * body.InverseInertia;
        if (!velocity.IsFinite() || !spin.IsFinite()) return;
        state["v"] = velocity.LimitLength(100);
        state["w"] = spin.LimitLength(30);
        state["sleep"] = 0.0;
    }
}
