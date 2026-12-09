using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using Settings = Godot.Collections.Dictionary;

internal sealed class FluidDeformableFeedback(KiwiTimelinePhysics physics, double time, double fluidSpeed, bool reactionEnabled)
{
    private sealed class Body(string id, Vector3[] velocities, HashSet<int> pins, float inverseMass, float speedRatio)
    {
        internal string Id { get; } = id;
        internal Vector3[] Velocities { get; } = velocities;
        internal HashSet<int> Pins { get; } = pins;
        internal float InverseMass { get; } = inverseMass;
        internal float SpeedRatio { get; } = speedRatio;
        internal bool Changed { get; set; }
    }

    private readonly Dictionary<string, Body?> _bodies = new(StringComparer.Ordinal);
    private readonly Dictionary<string, (Body Owner, int Point)> _contacts = new(StringComparer.Ordinal);

    internal void Prepare(string proxy, string id, Settings hit)
    {
        int split = proxy.LastIndexOf(":p", StringComparison.Ordinal);
        if (split != id.Length || !int.TryParse(proxy.AsSpan(split + 2), NumberStyles.None, CultureInfo.InvariantCulture, out int point)) return;
        if (!_bodies.TryGetValue(id, out var body)) _bodies[id] = body = ReadBody(id);
        if (body == null || (uint)point >= (uint)body.Velocities.Length) return;
        if (!body.Velocities[point].IsFinite()) return;
        var velocity = body.Velocities[point] * body.SpeedRatio;
        if (!velocity.IsFinite()) return;
        hit["velocity"] = velocity;
        if (!reactionEnabled || body.InverseMass <= 0 || body.Pins.Contains(point)) return;
        _contacts[proxy] = (body, point);
        hit["fluid_body_target"] = proxy;
        hit["fluid_body_inverse_mass"] = body.InverseMass;
        hit["fluid_body_inverse_inertia"] = 0f;
        hit["fluid_body_arm"] = Vector3.Zero;
    }

    private Body? ReadBody(string id)
    {
        if (!physics.states.TryGetValue(id, out var raw) || !physics.prototypes.TryGetValue(id, out var authored)) return null;
        using var state = raw.AsGodotDictionary();
        if (!state["active"].AsBool() || !state["initialized"].AsBool() || state["type"].AsInt32() is not (1 or 4 or 5)) return null;
        using var prototype = authored.AsGodotDictionary();
        var actor = prototype["actor"].As<ActorData>();
        double localTime = physics._local(actor, time);
        using var config = KiwiPhysicsSettings.sample(actor, localTime);
        var velocities = state["velocities"].AsVector3Array();
        if (velocities.Length == 0) return null;
        using var pins = physics._pin_positions(id, state, config, time);
        var fixedPoints = new HashSet<int>();
        foreach (var key in pins.Keys) fixedPoints.Add(key.AsInt32());
        double end = config["end"].AsDouble();
        bool live = config["mode"].AsInt32() is 1 or 2 && (end < 0 || localTime < end);
        float mass = config["mass"].AsSingle();
        double bodySpeed = prototype["clip"].As<ActorClip>().playback_speed;
        if (!float.IsFinite(mass) || !double.IsFinite(bodySpeed) || bodySpeed <= 0 || !double.IsFinite(fluidSpeed) || fluidSpeed <= 0) return null;
        // The authored mass is the mass of the whole deformable, while each
        // collision proxy represents one solver point.
        float inverseMass = live ? velocities.Length / Math.Max(.001f, mass) : 0;
        float ratio = (float)(bodySpeed / fluidSpeed);
        if (!float.IsFinite(inverseMass) || !float.IsFinite(ratio) || ratio <= 0) return null;
        return new Body(id, velocities, fixedPoints, inverseMass, ratio);
    }

    internal bool Apply(string proxy, Vector3 impulse, out Vector3 accepted)
    {
        accepted = Vector3.Zero;
        if (!impulse.IsFinite() || !_contacts.TryGetValue(proxy, out var contact)) return false;
        var body = contact.Owner;
        int point = contact.Point;
        var prior = body.Velocities[point];
        var next = (prior + impulse * (body.InverseMass / body.SpeedRatio)).LimitLength(100);
        if (!next.IsFinite()) return false;
        accepted = (next - prior) / body.InverseMass * body.SpeedRatio;
        if (!accepted.IsFinite()) { accepted = Vector3.Zero; return false; }
        body.Velocities[point] = next;
        body.Changed = true;
        return true;
    }

    internal void Commit()
    {
        foreach (var body in _bodies.Values)
        {
            if (body is not { Changed: true }) continue;
            using var state = physics.states[body.Id].AsGodotDictionary();
            state["velocities"] = body.Velocities;
        }
    }
}
