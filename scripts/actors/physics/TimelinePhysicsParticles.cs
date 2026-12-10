using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class TimelinePhysicsOperations
{
    public Settings pin_positions(KiwiTimelinePhysics owner,string id,Settings state,Settings config,double time)
    {
        var pinned=new Settings();var target=animated_world(owner,id,time,true,new Settings());var prototype=owner.prototypes[id].AsGodotDictionary();var graph=prototype["graph"].AsGodotDictionary();int type=config["type"].AsInt32();var points=state["points"].AsVector3Array();
        if(type==8)return _growth.pins(owner,id,time);
        if(type==5){if(config["rope_start"].AsBool())pinned[0]=attachment(owner,config["attachment"].AsString(),config["attachment_bone"].AsString(),config["pivot"].AsVector3(),time,target);if(config["rope_end"].AsBool())pinned[points.Length-1]=attachment(owner,config["end_actor"].AsString(),config["end_bone"].AsString(),config["end_offset"].AsVector3(),time,target*new Transform3D(Basis.Identity,new Vector3(0,-config["rope_length"].AsSingle(),0)));}
        else if(graph.Count>0){var vertices=graph["local"].AsVector3Array();var bounds=prototype["geometry"].AsGodotDictionary()["bounds"].AsAabb();int vertical=bounds.Size.Y>.0001?1:2;int region=config["pin_region"].AsInt32();for(int i=0;i<vertices.Length;i++){var point=vertices[i];if((region==1&&point[vertical]>=bounds.End[vertical]-bounds.Size[vertical]*.08)||(region==2&&point[vertical]<=bounds.Position[vertical]+bounds.Size[vertical]*.08)||(region==3&&point.X<=bounds.Position.X+bounds.Size.X*.08))pinned[i]=attachment(owner,config["attachment"].AsString(),config["attachment_bone"].AsString(),point,time,target);}}
        foreach(var value in config["pins"].AsGodotArray()){var pin=value.AsGodotDictionary();int index=Get(pin,"point",-1).AsInt32();if(index<0||index>=points.Length){warn(owner,prototype["actor"].As<Resource>().Get("display_name").AsString()+": pinned point "+index+" is outside this simulation mesh.");continue;}pinned[index]=Get(pin,"follow",true).AsBool()?attachment(owner,Get(pin,"actor","").AsString(),Get(pin,"bone","").AsString(),Get(pin,"offset",Vector3.Zero).AsVector3(),time,target):Get(pin,"world",points[index]);}return pinned;
    }
    public void particles(KiwiTimelinePhysics owner,string id,Settings state,Settings config,double time,double h)
    {
        var points=state["points"].AsVector3Array();if(points.Length==0)return;int type=config["type"].AsInt32();if(type!=5&&type!=8)ensure_graph(owner,id,state,config);var prototype=owner.prototypes[id].AsGodotDictionary();var graph=prototype["graph"].AsGodotDictionary();var previous=(Vector3[])points.Clone();var velocities=state["velocities"].AsVector3Array();var pinned=pin_positions(owner,id,state,config,time);float dt=(float)h;float mass=Math.Max(.001f,config["mass"].AsSingle());var acceleration=gravity(config)+config["wind"].AsVector3()/Math.Max(.01f,config["mass"].AsSingle());var impulses=events(config,local(owner,prototype["actor"].As<Resource>(),time),h);acceleration+=impulses["force"].AsVector3()/mass;var targets=type==8?_growth.targets(owner,id,time):new Settings();var wind=config["environment_wind"].AsVector3();float damping=(float)Math.Exp(-config["damping"].AsDouble()*h);
        float pressure = type == 4 ? Get(config, "cloth_air_pressure", 0.0).AsSingle() : 0;
        bool facePressure = false;
        if (float.IsFinite(pressure) && pressure > 0)
        {
            var faces = Get(graph, "contact_faces", Array.Empty<int>()).AsInt32Array();
            var air = wind + Get(config, "cloth_air_velocity", Vector3.Zero).AsVector3();
            // Pressure sees attachment motion even before integration advances the pins.
            if (float.IsFinite(dt) && dt > 0)
                foreach (var key in pinned.Keys)
                {
                    int i = key.AsInt32();
                    if ((uint)i >= (uint)points.Length) continue;
                    var motion = (pinned[key].AsVector3() - points[i]) / dt;
                    if (motion.IsFinite()) velocities[i] = motion;
                }
            facePressure = ApplyClothAirPressure(points, velocities, faces, pinned, air, mass, dt, pressure);
            if (!facePressure)
                warn(owner, prototype["actor"].As<Resource>().Get("display_name").AsString() +
                    $": cloth pressure requires 1–{ClothSurfaceCollision.FaceLimit} mapped triangles. The existing wind response is active.");
        }
        for(int i=0;i<points.Length;i++){if(pinned.ContainsKey(i)){points[i]=pinned[i].AsVector3();continue;}velocities[i]+=impulses["impulse"].AsVector3()/mass;if(targets.ContainsKey(i))velocities[i]+=(targets[i].AsVector3()-points[i])*(config["mode"].AsInt32()==2?config["stiffness"].AsSingle()/mass:config["recovery"].AsSingle())*dt;var windAcceleration=facePressure||wind.IsZeroApprox()?Vector3.Zero:(wind-velocities[i])*.12f;velocities[i]=(velocities[i]+(acceleration+windAcceleration)*dt)*damping;points[i]+=velocities[i]*dt;}
        if(type==1){var center=Vector3.Zero;var restCenter=Vector3.Zero;var rest=graph["rest"].AsVector3Array();foreach(var point in points)center+=point;foreach(var point in rest)restCenter+=point;center/=points.Length;restCenter/=points.Length;for(int i=0;i<points.Length;i++)if(!pinned.ContainsKey(i))points[i]=points[i].Lerp(center+rest[i]-restCenter,Math.Clamp(config["recovery"].AsSingle()*dt,0,.3f));}
        int iterations = Math.Clamp(config["iterations"].AsInt32(), 1, 24);
        float Strength(string key)
        {
            double amount = Math.Clamp(config[key].AsDouble(), 0, 1);
            return (float)(type == 1 ? 1 - Math.Pow(1 - amount, 1.0 / iterations) : amount);
        }
        float bend = Strength("bend"), stretch = Strength("stretch");
        var edges = graph["edges"].AsGodotArray().Select(value =>
        {
            var edge = value.AsGodotArray();
            return (A: edge[0].AsInt32(), B: edge[1].AsInt32(), Length: edge[2].AsSingle(),
                Strength: edge[3].AsBool() ? bend : stretch);
        }).ToArray();
        var fixedPoints = new bool[points.Length];
        var pins = pinned.Select(entry => (Index: entry.Key.AsInt32(), Position: entry.Value.AsVector3())).ToArray();
        foreach (var pin in pins)
            fixedPoints[pin.Index] = true;
        ClothSelfCollision? selfCollision = type == 4 && Get(config, "cloth_self_collision", false).AsBool()
            ? new ClothSelfCollision(points.Length, Get(config, "cloth_thickness", .04).AsSingle(), edges.Select(edge => (edge.A, edge.B)))
            : null;
        ClothSurfaceCollision? surfaceContacts = null;
        ClothEdgeCollision? edgeContacts = null;
        bool checkSurface = Get(config, "cloth_surface_contacts", false).AsBool();
        bool checkEdges = Get(config, "cloth_edge_contacts", false).AsBool();
        if (type == 4 && selfCollision != null && (checkSurface || checkEdges))
        {
            var faces = Get(graph, "contact_faces", Array.Empty<int>()).AsInt32Array();
            float thickness = Get(config, "cloth_thickness", .04).AsSingle();
            if (faces.Length > 0)
            {
                if (checkSurface)
                    surfaceContacts = new ClothSurfaceCollision(points.Length, faces, edges.Select(edge => (edge.A, edge.B)), thickness);
                if (checkEdges)
                    edgeContacts = new ClothEdgeCollision(points.Length, faces, thickness);
            }
            else
                warn(owner, prototype["actor"].As<Resource>().Get("display_name").AsString() +
                    $": cloth surface and edge contacts require 1–{ClothSurfaceCollision.FaceLimit} mapped triangles. Point contacts are still active.");
        }
        bool guideSweep = type == 8 && Get(config, "growth_segment_collision", false).AsBool();
        bool guideSelfCollision = type == 8 && Get(config, "growth_self_collision", false).AsBool();
        int[]? guideGroups = null;
        if (guideSweep || guideSelfCollision)
        {
            using var growth = prototype["growth"].AsGodotDictionary();
            var groups = Get(growth, "groups", Array.Empty<int>()).AsInt32Array();
            if (groups.Length == points.Length)
                guideGroups = groups;
            if (guideSelfCollision && guideGroups != null)
            {
                float distance = Get(config, "growth_contact_distance", .012).AsSingle();
                selfCollision = new ClothSelfCollision(points.Length, distance,
                    Array.Empty<(int, int)>(), guideGroups);
                // A guide can cross another guide between two sampled
                // particles even when every particle is outside its radius.
                // Adjacent links are excluded; the bounded sweep also catches
                // fast crossings within a step and respects pinned roots.
                var links = Enumerable.Range(0, points.Length - 1)
                    .Where(i => groups[i] == groups[i + 1]).Select(i => (i, i + 1));
                edgeContacts = new ClothEdgeCollision(points.Length, links, distance);
            }
        }
        bool ropeContacts = type == 5 && edges.Length > 0 && Get(config, "rope_self_collision", false).AsBool();
        float ropeContactRadius = ropeContacts ? config["rope_radius"].AsSingle() : 0;
        for (int iteration = 0; iteration < iterations; iteration++)
        {
            foreach (var (a, b, restLength, strength) in edges)
            {
                Vector3 difference = points[b] - points[a];
                float length = difference.Length();
                if (length < .000001f || (fixedPoints[a] && fixedPoints[b]))
                    continue;
                float weight = fixedPoints[a] || fixedPoints[b] ? 1 : .5f;
                Vector3 correction = difference * ((length - restLength) / length) * strength * weight;
                if (!fixedPoints[a])
                    points[a] += correction;
                if (!fixedPoints[b])
                    points[b] -= correction;
            }
            selfCollision?.Project(points, previous, fixedPoints);
            if (iteration < 3 || iteration == iterations - 1)
            {
                surfaceContacts?.Project(points, previous, fixedPoints);
                edgeContacts?.Project(points, previous, fixedPoints);
                if (ropeContacts)
                    RopeSelfCollision.Project(points, previous, fixedPoints, ropeContactRadius, edges[0].Length);
            }
            foreach (var pin in pins)
                points[pin.Index] = pin.Position;
        }
        bool collides = config["collision"].AsBool();
        float friction = Math.Max(0, config["friction"].AsSingle());
        float contactDamping = (float)Math.Exp(-Math.Max(0, config["friction"].AsDouble()) * h * 10);
        float stepDuration = (float)Math.Max(.00001, h);
        float pointMass = mass / points.Length;
        RigidContactFeedback? feedback = type == 4 && collides && Get(config, "cloth_rigid_feedback", false).AsBool()
            ? new RigidContactFeedback(owner, time, Math.Max(.001, prototype["clip"].As<ActorClip>().playback_speed))
            : null;
        using var excluded = new GArray { config["attachment"].AsString() };
        List<ChainContact>? segmentContacts = null;
        bool ropeSweep = type == 5 && Get(config, "rope_segment_collision", false).AsBool();
        if (collides && (ropeSweep || guideSweep && guideGroups != null))
        {
            if (ropeSweep) excluded.Add(config["end_actor"].AsString());
            segmentContacts = ProjectChainSegments(owner, id, config, points, previous, fixedPoints, excluded, guideGroups, time);
            if (guideSweep && guideGroups != null)
                _growth.ProjectSourceContacts(owner, id, time, points, previous, fixedPoints, guideGroups, config["radius"].AsSingle());
        }
        Span<Vector3> fixedNormals = stackalloc Vector3[4];
        Span<float> fixedNormalSpeeds = stackalloc float[4];
        for (int i = 0; i < points.Length; i++)
        {
            Vector3 incoming = (points[i] - previous[i]) / stepDuration;
            velocities[i] = incoming;
            if (!collides || fixedPoints[i])
                continue;

            using var result = _collision.point_motion(owner.world, id, previous[i], points[i],
                config["radius"].AsDouble(), config["layer"].AsInt32(), config["mask"].AsInt32(), excluded);
            points[i] = result["position"].AsVector3();
            velocities[i] = (points[i] - previous[i]) / stepDuration;
            using var contacts = result["hits"].AsGodotArray();
            bool appliedFeedback = false;
            int fixedContactCount = 0;
            foreach (var value in contacts)
            {
                using var hit = value.AsGodotDictionary();
                var normal = hit["normal"].AsVector3();
                if (!normal.IsFinite() || normal.IsZeroApprox()) continue;
                normal = normal.Normalized();
                if (feedback != null && ApplyClothReaction(feedback, hit, normal, pointMass, friction, ref incoming))
                {
                    velocities[i] = incoming;
                    appliedFeedback = true;
                }
                else
                {
                    var colliderVelocity = ContactVelocity(owner, hit["actor"].AsString(), hit["point"].AsVector3(),
                        prototype["clip"].As<ActorClip>().playback_speed);
                    var relative = velocities[i] - colliderVelocity;
                    relative -= normal * Math.Min(relative.Dot(normal), 0);
                    velocities[i] = colliderVelocity + relative * contactDamping;
                    relative = incoming - colliderVelocity;
                    relative -= normal * Math.Min(relative.Dot(normal), 0);
                    incoming = colliderVelocity + relative * contactDamping;
                    if (fixedContactCount < fixedNormals.Length)
                    {
                        fixedNormals[fixedContactCount] = normal;
                        fixedNormalSpeeds[fixedContactCount++] = colliderVelocity.Dot(normal);
                    }
                }
            }
            if (appliedFeedback)
            {
                // Keep one-way contacts effective even when a dynamic body was visited later.
                for (int contact = 0; contact < fixedContactCount; contact++)
                {
                    var normal = fixedNormals[contact];
                    velocities[i] -= normal * Math.Min(velocities[i].Dot(normal) - fixedNormalSpeeds[contact], 0);
                }
            }
        }
        if (segmentContacts != null)
        {
            foreach (var contact in segmentContacts)
            {
                Vector3 velocity = velocities[contact.Start].Lerp(velocities[contact.Start + 1], contact.T) - contact.ColliderVelocity;
                float speed = velocity.Dot(contact.Normal);
                var tangent = velocity - contact.Normal * speed;
                float loss = 1 - (float)Math.Pow(contactDamping, 1.0 / contact.Samples);
                var change = (-contact.Normal * Math.Min(0, speed) - tangent * loss) /
                    (contact.StartWeight * contact.StartWeight + contact.EndWeight * contact.EndWeight);
                velocities[contact.Start] += change * contact.StartWeight;
                velocities[contact.Start + 1] += change * contact.EndWeight;
            }
        }
        state["points"]=points;state["velocities"]=velocities;
    }

    internal static bool ApplyClothAirPressure(Vector3[] points, Vector3[] velocities, int[] faces,
        Settings pinned, Vector3 air, float mass, float dt, float pressure)
    {
        if (points.Length > 256 || velocities.Length != points.Length || faces.Length < 3 ||
            !air.IsFinite() || !float.IsFinite(mass) || mass <= 0 || !float.IsFinite(dt) || dt <= 0 ||
            !float.IsFinite(pressure) || pressure <= 0)
            return false;
        Span<Vector3> delta = stackalloc Vector3[points.Length];
        delta.Clear();
        const float airDensity = 1.225f;
        // The cross product contains twice the face area. Each point receives a third of the face force.
        float velocityScale = .25f * airDensity * Math.Min(5, pressure) * dt * points.Length / (3 * mass);
        bool validFace = false;
        for (int index = 0; index + 2 < faces.Length; index += 3)
        {
            int a = faces[index], b = faces[index + 1], c = faces[index + 2];
            if ((uint)a >= (uint)points.Length || (uint)b >= (uint)points.Length || (uint)c >= (uint)points.Length)
                continue;
            var areaNormal = (points[b] - points[a]).Cross(points[c] - points[a]);
            float twiceArea = areaNormal.Length();
            if (!float.IsFinite(twiceArea) || twiceArea < .000001f) continue;
            var normal = areaNormal / twiceArea;
            var relative = air - (velocities[a] + velocities[b] + velocities[c]) / 3;
            float normalSpeed = relative.Dot(normal);
            if (!float.IsFinite(normalSpeed)) continue;
            validFace = true;
            float gain = Math.Min(1, Math.Abs(normalSpeed) * twiceArea * velocityScale);
            var step = normal * (normalSpeed * gain);
            delta[a] += step;
            delta[b] += step;
            delta[c] += step;
        }
        for (int index = 0; index < points.Length; index++)
        {
            if (pinned.ContainsKey(index) || !delta[index].IsFinite() || delta[index].IsZeroApprox()) continue;
            float relativeSpeed = air.DistanceTo(velocities[index]);
            if (float.IsFinite(relativeSpeed)) velocities[index] += delta[index].LimitLength(relativeSpeed);
        }
        return validFace;
    }

    private readonly record struct ChainContact(int Start, float T, float StartWeight, float EndWeight,
        Vector3 Normal, int Samples, Vector3 ColliderVelocity);

    private List<ChainContact>? ProjectChainSegments(KiwiTimelinePhysics owner, string id, Settings config,
        Vector3[] points, Vector3[] previous, bool[] fixedPoints, GArray excluded, int[]? groups, double time)
    {
        double radius = config["radius"].AsDouble();
        if (!double.IsFinite(radius) || points.Length < 2) return null;
        List<ChainContact>? contacts = null;
        radius = Math.Clamp(radius, .002, 10);
        int layer = config["layer"].AsInt32(), mask = config["mask"].AsInt32();
        using var sourcePrototype = owner.prototypes[id].AsGodotDictionary();
        double sourceSpeed = sourcePrototype["clip"].As<ActorClip>().playback_speed;
        const int budget = 96;
        int linkCount = points.Length - 1;
        if (groups != null)
        {
            linkCount = 0;
            for (int i = 0; i < points.Length - 1; i++)
                if (groups[i] == groups[i + 1]) linkCount++;
        }
        if (linkCount == 0) return null;
        // Sparse guide sets can spend more of the same bounded budget on
        // longer links, reducing gaps between their interior probes.
        const int maximumPerLink = 8;
        int baseLimit = Math.Clamp(budget / linkCount, 1, maximumPerLink);
        int extra = linkCount <= budget && baseLimit < maximumPerLink ? budget % linkCount : 0;
        int cadence = (linkCount + budget - 1) / budget, ordinal = 0;
        // Rotate the bounded sample budget deterministically. A fixed stride
        // otherwise leaves the same guides unchecked on every playback step.
        double step = (time - owner.origin) * Math.Max(1, owner.rate);
        int phase = double.IsFinite(step) ? (int)(Math.Abs(Math.Floor(step + 1e-6)) % cadence) : 0;
        int samplePhase = double.IsFinite(step) ? (int)(Math.Abs(Math.Floor(step + 1e-6)) % linkCount) : 0;
        for (int a = 0; a < points.Length - 1; a++)
        {
            int b = a + 1;
            if (groups != null && groups[a] != groups[b]) continue;
            int link = ordinal++;
            if (link % cadence != phase) continue;
            if (fixedPoints[a] && fixedPoints[b]) continue;
            float length = points[a].DistanceTo(points[b]);
            if (!float.IsFinite(length)) continue;
            int limit = baseLimit + (extra > 0 && (link + samplePhase) % linkCount < extra ? 1 : 0);
            int samples = (int)Math.Clamp(Math.Ceiling(length / (radius * 2)) - 1, 0, limit);
            int firstContact = contacts?.Count ?? 0;
            for (int sample = 1; sample <= samples; sample++)
            {
                float t = sample / (float)(samples + 1);
                var before = previous[a].Lerp(previous[b], t);
                var after = points[a].Lerp(points[b], t);
                using var contact = _collision.point_motion(owner.world, id, before, after, radius, layer, mask, excluded);
                var correction = contact["position"].AsVector3() - after;
                if (!correction.IsFinite() || correction.IsZeroApprox()) continue;
                float wa = fixedPoints[a] ? 0 : 1 - t;
                float wb = fixedPoints[b] ? 0 : t;
                var change = correction / (wa * wa + wb * wb);
                points[a] += change * wa;
                points[b] += change * wb;
                using var hits = contact["hits"].AsGodotArray();
                if (hits.Count == 0) continue;
                using var hit = hits[0].AsGodotDictionary();
                var normal = hit["normal"].AsVector3();
                if (normal.IsFinite() && !normal.IsZeroApprox())
                    (contacts ??= new()).Add(new ChainContact(a, t, wa, wb, normal.Normalized(), samples,
                        ContactVelocity(owner, hit["actor"].AsString(), hit["point"].AsVector3(), sourceSpeed)));
            }
            // Divide friction among actual contacts, not all probes. Most
            // probes on a partly touching segment do not hit anything.
            if (contacts != null)
            {
                int contactCount = contacts.Count - firstContact;
                for (int index = firstContact; index < contacts.Count; index++)
                    contacts[index] = contacts[index] with { Samples = contactCount };
            }
        }
        return contacts;
    }

    private static Vector3 ContactVelocity(KiwiTimelinePhysics owner, string targetId, Vector3 point, double sourceSpeed)
    {
        using var target = owner.debris.lookup(owner, targetId);
        if (target.Count == 0 || !point.IsFinite() || !double.IsFinite(sourceSpeed) || sourceSpeed <= 0) return Vector3.Zero;
        // Particle and guide stepping currently use this same lower playback
        // speed bound; convert contacts using the effective source time too.
        sourceSpeed = Math.Max(.001, sourceSpeed);
        var pose = target["pose"].AsTransform3D();
        var velocity = Get(target,"v",Vector3.Zero).AsVector3() +
            Get(target,"w",Vector3.Zero).AsVector3().Cross(point - pose.Origin);
        string sourceId = targetId;
        if (owner.debris.bodies.TryGetValue(targetId, out var fragment))
        { using var entry = fragment.AsGodotDictionary(); sourceId = entry["owner"].AsString(); }
        if (owner.prototypes.TryGetValue(sourceId, out var targetPrototype))
        {
            using var entry = targetPrototype.AsGodotDictionary();
            double targetSpeed = entry["clip"].As<ActorClip>().playback_speed;
            if (double.IsFinite(targetSpeed) && double.IsFinite(sourceSpeed) && sourceSpeed > 0)
                velocity *= (float)(Math.Max(.001, targetSpeed) / sourceSpeed);
        }
        return velocity.IsFinite() ? velocity : Vector3.Zero;
    }

    private static bool ApplyClothReaction(RigidContactFeedback feedback, Settings hit, Vector3 normal,
        float mass, float friction, ref Vector3 velocity)
    {
        string actor = hit["actor"].AsString();
        var point = hit["point"].AsVector3();
        if (!feedback.TryContact(actor, point, out var body)) return false;
        var relative = velocity - body.Velocity;
        float normalSpeed = relative.Dot(normal);
        if (normalSpeed >= 0) return false;
        float pointInverseMass = 1 / mass;
        float push = -normalSpeed / (pointInverseMass + body.EffectiveInverseMass(normal));
        var impulse = normal * push;
        var tangent = relative - normal * normalSpeed;
        if (!tangent.IsZeroApprox())
        {
            var direction = tangent.Normalized();
            float drag = tangent.Length() / (pointInverseMass + body.EffectiveInverseMass(direction));
            impulse -= direction * Math.Min(push * friction, drag);
        }
        if (!impulse.IsFinite()) return false;
        if (!feedback.PreviewNet(actor, -impulse, body.Arm.Cross(-impulse), out var accepted, out var torque)) return false;
        var next = velocity - accepted * pointInverseMass;
        if (!next.IsFinite()) return false;
        feedback.ApplyNet(actor, accepted, torque);
        velocity = next;
        return true;
    }
}
