using Godot;
using System;
using System.Collections.Generic;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class StructureBridgeOperations
{
    public void assess(KiwiStructureBridge owner,KiwiTimelinePhysics controller,Settings edge,double time,double dt)
    {
        if (!double.IsFinite(time) || !double.IsFinite(dt) || dt <= 0) return;
        if(Get(edge,"locked",false).AsBool())return;var link=edge["link"].AsGodotDictionary();var saved=edge["saved"].AsGodotDictionary();var nodes=owner.nodes;var endpointA=edge["a"].AsGodotDictionary();var endpointB=edge["b"].AsGodotDictionary();var a=nodes[endpointA["id"]].AsGodotDictionary();var b=nodes[endpointB["id"]].AsGodotDictionary();var stateA=a["state"].AsGodotDictionary();var stateB=b["state"].AsGodotDictionary();var force=edge["linear"].AsVector3()/(float)(dt*dt);var torque=edge["angular"].AsVector3()/(float)(dt*dt);var poseA=stateA["pose"].AsTransform3D();var poseB=stateB["pose"].AsTransform3D();if(!force.IsFinite()||!torque.IsFinite()||!poseA.IsFinite()||!poseB.IsFinite())return;var frame=poseB.Basis.Orthonormalized()*Basis.FromEuler(Get(link,"orientation",Vector3.Zero).AsVector3()*(Mathf.Pi/180));
        if (!frame.IsFinite() || !float.IsFinite(force.Length()) || !float.IsFinite(torque.Length()) ||
            !double.IsFinite(saved["damage"].AsDouble())) return;
        foreach (string key in new[] { "strength", "breaking_force", "breaking_torque", "bending", "torsion", "tension", "compression", "shear", "damage_rate", "fatigue_threshold", "damping", "stiffness" })
            if (link.TryGetValue(key, out var value) && !double.IsFinite(value.AsDouble())) return;
        bool cable = Get(link, "type", 0).AsInt32() == 3 && Get(link, "tension_only", true).AsBool();
        var loadAxis = cable
            ? (poseB * endpointB["local"].AsVector3() - poseA * endpointA["local"].AsVector3()).Normalized()
            : frame.Y;
        double component = force.Dot(loadAxis);
        double axial = cable ? Math.Max(0, component) : component * ((poseB.Origin - poseA.Origin).Dot(frame.Y) < 0 ? -1 : 1);
        double strength=Math.Max(.0001,Get(link,"strength",1).AsDouble()*(1-Math.Clamp(saved["damage"].AsDouble(),0,.999)));if(Get(link,"material_strength",false).AsBool())foreach(var node in new[]{a,b}){var endpoint=node["id"].AsString()==a["id"].AsString()?endpointA:endpointB;var point=endpoint["local"].AsVector3()+Get(node["state"].AsGodotDictionary(),"structure_origin",Vector3.Zero).AsVector3();var physical=_materials.resolve(Values(controller,node["owner"].AsString(),time),point,Get(node["state"].AsGodotDictionary(),"source_surface",-1).AsInt32());if(physical!=null){var values=physical.Get("values").AsGodotDictionary();strength*=Math.Sqrt(Math.Clamp((Get(values,"strength",10).AsDouble()+Get(values,"toughness",5).AsDouble())/20,.1,10));}}double breaking=Math.Max(.001,Get(link,"breaking_force",10000).AsDouble()*strength),bending=Math.Max(.001,Get(link,"breaking_torque",10000).AsDouble()*strength*Math.Max(.001,Get(link,"bending",1).AsDouble()));var leverA=poseA.Basis*endpointA["local"].AsVector3();var leverB=poseB.Basis*endpointB["local"].AsVector3();
        if (!double.IsFinite(strength) || !double.IsFinite(breaking) || !double.IsFinite(bending) ||
            !leverA.IsFinite() || !leverB.IsFinite()) return;
        double moment = cable ? 0 : Math.Max(torque.Length(), Math.Max(leverA.Cross(force).Length(), leverB.Cross(force).Length()));
        double shearForce = 0, bendingMoment = 0, torsionMoment = 0;
        double tensionRatio=Math.Max(0,axial)/(breaking*Math.Max(.001,Get(link,"tension",1).AsDouble()));
        double compressionRatio=Math.Max(0,-axial)/(breaking*Math.Max(.001,Get(link,"compression",1).AsDouble()));
        double shearRatio=0, momentRatio=0;
        double utilization=Math.Max(tensionRatio,compressionRatio);
        if (!cable)
        {
            shearForce = (force - frame.Y * (float)component).Length();
            shearRatio = shearForce / (breaking * Math.Max(.001, Get(link, "shear", 1).AsDouble()));
            utilization = Math.Max(utilization, shearRatio);
            double twistLimit = Math.Max(.001, Get(link, "breaking_torque", 10000).AsDouble() * strength *
                Math.Max(.001, Get(link, "torsion", Get(link, "bending", 1)).AsDouble()));
            var momentAxis = frame.Y.Normalized();
            if (!double.IsFinite(twistLimit) || !momentAxis.IsFinite() || momentAxis.IsZeroApprox()) return;
            double CombinedMoment(Vector3 value)
            {
                double twist = value.Dot(momentAxis);
                double bend = (value - momentAxis * (float)twist).Length();
                torsionMoment = Math.Max(torsionMoment, Math.Abs(twist));
                bendingMoment = Math.Max(bendingMoment, bend);
                return Math.Sqrt(bend * bend / (bending * bending) + twist * twist / (twistLimit * twistLimit));
            }
            momentRatio = Math.Max(CombinedMoment(torque),
                Math.Max(CombinedMoment(leverA.Cross(force)), CombinedMoment(leverB.Cross(force))));
            utilization = Math.Max(utilization, momentRatio);
        }
        if (!double.IsFinite(moment) || !double.IsFinite(utilization)) return;
        saved["tension_load"] = Math.Max(0, axial);
        saved["compression_load"] = Math.Max(0, -axial);
        saved["shear_load"] = shearForce;
        saved["bending_moment"] = bendingMoment;
        saved["torsion_moment"] = torsionMoment;
        saved["load"]=force.Length();saved["torque"]=moment;saved["utilization"]=utilization;saved["force"]=force;foreach(var node in new[]{a,b}){var structural=controller.states[node["owner"]].AsGodotDictionary()["structural"].AsGodotDictionary();structural["load"]=structural["load"].AsDouble()+force.Length();}if(!Get(link,"prevent_failure",false).AsBool()){double excess=Math.Max(0,utilization-Math.Clamp(Get(link,"fatigue_threshold",.35).AsDouble(),0,1));saved["damage"]=Math.Min(1,saved["damage"].AsDouble()+excess*excess*Math.Max(0,Get(link,"damage_rate",.05).AsDouble())*dt);if(utilization>=1||saved["damage"].AsDouble()>=1){saved["broken"]=true;owner.excluded_time=double.NaN;string cause=momentRatio>=utilization?"Bending / torsion":shearRatio>=utilization?"Shear":compressionRatio>=utilization?"Compression":"Tension";saved["reason"]=utilization>=1?cause+" overload":"Fatigue failure ("+cause.ToLowerInvariant()+")";controller.EmitSignal("connection_broken",edge["owner"],edge["key"],time);controller.debris.emit(controller,edge["owner"].AsString(),edge["key"].AsString(),"collapse",time,poseA*endpointA["local"].AsVector3(),frame.Y,stateA["v"].AsVector3(),.5*force.LengthSquared()/Math.Max(1,link["stiffness"].AsDouble()));}}double damping=Math.Clamp(Get(link,"damping",.15).AsDouble(),0,1),total=a["inv"].AsDouble()+b["inv"].AsDouble();var relative=stateA["v"].AsVector3()-stateB["v"].AsVector3();
        if (cable)
        {
            var anchorSpeed = relative + stateA["w"].AsVector3().Cross(leverA) - stateB["w"].AsVector3().Cross(leverB);
            // Dampen separation at the anchors, including their rotational motion.
            // A tension-only cable must never damp inward motion by pushing apart.
            float separation = component > 0 ? Math.Min(0, anchorSpeed.Dot(loadAxis)) : 0;
            var angularA = leverA.Cross(loadAxis);
            var angularB = leverB.Cross(loadAxis);
            double effectiveMass = total + a["inertia"].AsDouble() * angularA.LengthSquared()
                + b["inertia"].AsDouble() * angularB.LengthSquared();
            if (effectiveMass > 0 && !saved["broken"].AsBool())
            {
                float impulse = (float)(-separation * damping / effectiveMass);
                stateA["v"] = stateA["v"].AsVector3() + loadAxis * (float)(impulse * a["inv"].AsDouble());
                stateB["v"] = stateB["v"].AsVector3() - loadAxis * (float)(impulse * b["inv"].AsDouble());
                stateA["w"] = stateA["w"].AsVector3() + angularA * (float)(impulse * a["inertia"].AsDouble());
                stateB["w"] = stateB["w"].AsVector3() - angularB * (float)(impulse * b["inertia"].AsDouble());
            }
            relative = Vector3.Zero;
        }
        if(!cable&&!saved["broken"].AsBool())DampJoint(link,saved,frame,poseA,poseB,leverA,leverB,a,b,stateA,stateB,damping);foreach(var node in new[]{a,b}){var parent=controller.states[node["owner"]].AsGodotDictionary();if(node["id"].AsString()!=node["owner"].AsString()||Get(parent,"destruction_detached",false).AsBool())continue;var actor=Actor(controller,node["owner"].AsString());double local=controller._local(actor,time);if(!Get(actor.values,"destruction_enabled",false).AsBool()&&_data.animation_track(actor,new[]{"destruction_enabled"})==null)continue;if(local<Get(parent,"structure_damage_next",0).AsDouble())continue;double energy=.5*force.LengthSquared()/Math.Max(1,link["stiffness"].AsDouble())+.5*moment*moment/Math.Max(1,link["angular_stiffness"].AsDouble());if(axial<0){var dimensions=node["bounds"].AsAabb().Size*node["state"].AsGodotDictionary()["pose"].AsTransform3D().Basis.Scale.Abs();double slenderness=dimensions[(int)dimensions.MaxAxisIndex()]/Math.Max(.01,dimensions[(int)dimensions.MinAxisIndex()]);energy*=Math.Clamp(1+slenderness*slenderness*.005,1,6);}var values=ActorAnimation.sampled_values(actor,local);if(energy>.0001&&Get(values,"destruction_enabled",false).AsBool()&&Get(values,"destruction_mode",0).AsInt32()!=0){var localPoint=node["id"].AsString()==a["id"].AsString()?endpointA["local"].AsVector3():endpointB["local"].AsVector3();var point=node["state"].AsGodotDictionary()["pose"].AsTransform3D()*localPoint;var impacts=Get(parent,"structure_pending_impacts",new GArray()).AsGodotArray();parent["structure_pending_impacts"]=impacts;impacts.Add(new Settings{["point"]=point,["normal"]=force.Normalized(),["energy"]=energy});parent["structure_damage_next"]=local+.15;}}
    }
    private static void DampJoint(Settings link, Settings saved, Basis frame, Transform3D poseA, Transform3D poseB,
        Vector3 leverA, Vector3 leverB, Settings a, Settings b, Settings stateA, Settings stateB, double damping)
    {
        if (!(damping > 0)) return;
        var velocity = stateA["v"].AsVector3() + stateA["w"].AsVector3().Cross(leverA) -
            stateB["v"].AsVector3() - stateB["w"].AsVector3().Cross(leverB);
        var axis = frame.Y.Normalized();
        var difference = poseA.Origin + leverA - poseB.Origin - leverB;
        if (!velocity.IsFinite() || !axis.IsFinite() || axis.IsZeroApprox() || !difference.IsFinite()) return;
        int kind = Get(link, "type", 0).AsInt32();
        if (kind == 2)
        {
            // A slider is free along its axis until it reaches a travel stop.
            float position = difference.Dot(axis), speed = velocity.Dot(axis);
            double limit = Math.Max(0, Get(link, "limit", 1).AsDouble());
            if (!double.IsFinite(limit)) return;
            if (Math.Abs(position) < limit - 1e-5 || position > 0 && speed < 0 || position < 0 && speed > 0)
                velocity -= axis * speed;
        }
        else if (kind is 3 or 4)
        {
            // Distance and spring constraints do not resist tangential motion.
            if (difference.IsZeroApprox()) return;
            var radial = difference.Normalized();
            velocity = radial * velocity.Dot(radial);
        }
        double inertiaA = a["inertia"].AsDouble(), inertiaB = b["inertia"].AsDouble();
        void DampSpin()
        {
            if (kind is not (0 or 1 or 2)) return;
            var relativeSpin = stateA["w"].AsVector3() - stateB["w"].AsVector3();
            // Hinges leave rotation around the hinge axis free except when
            // angular velocity is carrying the joint past an active stop.
            if (kind == 1)
            {
                float axialSpin = relativeSpin.Dot(axis);
                bool atStop = false;
                if (Get(link, "angular_limits", false).AsBool() && saved.ContainsKey("rest"))
                {
                    float first = Get(link, "angular_min", -180).AsSingle();
                    float second = Get(link, "angular_max", 180).AsSingle();
                    var rest = saved["rest"].AsBasis();
                    if (float.IsFinite(first) && float.IsFinite(second) && rest.IsFinite())
                    {
                        var error = poseA.Basis.Orthonormalized().GetRotationQuaternion() *
                            (poseB.Basis.Orthonormalized().GetRotationQuaternion() * rest.GetRotationQuaternion()).Inverse();
                        float projection = new Vector3(error.X, error.Y, error.Z).Dot(axis);
                        float angle = Mathf.Wrap(2 * Mathf.Atan2(projection, error.W), -Mathf.Pi, Mathf.Pi);
                        float minimum = Mathf.DegToRad(Math.Clamp(Math.Min(first, second), -180, 180));
                        float maximum = Mathf.DegToRad(Math.Clamp(Math.Max(first, second), -180, 180));
                        atStop = float.IsFinite(angle) && (angle <= minimum + .001f && axialSpin < 0 ||
                            angle >= maximum - .001f && axialSpin > 0);
                    }
                }
                if (!atStop) relativeSpin -= axis * axialSpin;
            }
            double angularMass = inertiaA + inertiaB;
            if (relativeSpin.IsFinite() && double.IsFinite(angularMass) && angularMass > 0)
            {
                var angularImpulse = relativeSpin * (float)(-damping / angularMass);
                if (angularImpulse.IsFinite())
                {
                    stateA["w"] = stateA["w"].AsVector3() + angularImpulse * (float)inertiaA;
                    stateB["w"] = stateB["w"].AsVector3() - angularImpulse * (float)inertiaB;
                }
            }
        }
        float speedMagnitude = velocity.Length();
        if (!float.IsFinite(speedMagnitude)) return;
        if (speedMagnitude <= 1e-6f) { DampSpin(); return; }
        var direction = velocity / speedMagnitude;
        var angularA = leverA.Cross(direction);
        var angularB = leverB.Cross(direction);
        double invA = a["inv"].AsDouble(), invB = b["inv"].AsDouble();
        double effective = invA + invB + inertiaA * angularA.LengthSquared() + inertiaB * angularB.LengthSquared();
        if (!double.IsFinite(effective) || effective <= 0) return;
        float impulse = (float)(-speedMagnitude * damping / effective);
        if (!float.IsFinite(impulse)) return;
        stateA["v"] = stateA["v"].AsVector3() + direction * (float)(impulse * invA);
        stateB["v"] = stateB["v"].AsVector3() - direction * (float)(impulse * invB);
        stateA["w"] = stateA["w"].AsVector3() + angularA * (float)(impulse * inertiaA);
        stateB["w"] = stateB["w"].AsVector3() - angularB * (float)(impulse * inertiaB);
        DampSpin();
    }

    public void update_islands(KiwiStructureBridge owner, KiwiTimelinePhysics controller)
    {
        var nodes = owner.nodes;
        var adjacency = new Settings();
        var support = new Settings();
        var supported = new Settings();
        var queue = new List<string>();
        var stamp = new GArray();
        foreach (var entry in nodes)
        {
            adjacency[entry.Key] = new GArray();
            support[entry.Key] = new GArray();
            if (!entry.Value.AsGodotDictionary()["fixed"].AsBool()) continue;
            supported[entry.Key] = true;
            queue.Add(entry.Key.AsString());
        }
        foreach (var value in owner.edges)
        {
            var edge = value.AsGodotDictionary();
            var history = edge["saved"].AsGodotDictionary();
            if (history["broken"].AsBool()) continue;
            var endpointA = edge["a"].AsGodotDictionary();
            var endpointB = edge["b"].AsGodotDictionary();
            var a = endpointA["id"];
            var b = endpointB["id"];
            adjacency[a].AsGodotArray().Add(b);
            adjacency[b].AsGodotArray().Add(a);
            stamp.Add(new GArray { a, b });
            var link = edge["link"].AsGodotDictionary();
            if (Get(link, "type", 0).AsInt32() == 3 && Get(link, "tension_only", true).AsBool())
            {
                var poseA = nodes[a].AsGodotDictionary()["state"].AsGodotDictionary()["pose"].AsTransform3D();
                var poseB = nodes[b].AsGodotDictionary()["state"].AsGodotDictionary()["pose"].AsTransform3D();
                float distance = (poseA * endpointA["local"].AsVector3()).DistanceTo(poseB * endpointB["local"].AsVector3());
                double length = Get(link, "length", 0).AsDouble();
                if (!float.IsFinite(distance) || !double.IsFinite(length) ||
                    distance + .0001 < Math.Max(0, length)) continue;
            }
            support[a].AsGodotArray().Add(b);
            support[b].AsGodotArray().Add(a);
        }

        long graphKey = (long)GD.Hash(new GArray { new GArray(nodes.Keys), stamp });
        var islands = owner.islands;
        if (owner.graph_key != graphKey)
        {
            owner.graph_key = graphKey;
            owner.graph_builds++;
            islands.Clear();
            foreach (var id in nodes.Keys)
            {
                if (islands.ContainsKey(id)) continue;
                var pending = new List<Variant> { id };
                islands[id] = id;
                while (pending.Count > 0)
                {
                    var current = pending[^1];
                    pending.RemoveAt(pending.Count - 1);
                    foreach (var neighbor in adjacency[current].AsGodotArray())
                    {
                        if (islands.ContainsKey(neighbor)) continue;
                        islands[neighbor] = id;
                        pending.Add(neighbor);
                    }
                }
            }
        }

        var states = controller.states;
        foreach (var entry in nodes)
        {
            string actorId = entry.Value.AsGodotDictionary()["owner"].AsString();
            // Detached fragments have independent collisions; a parent actor's
            // last contact must not mark every fragment as supported.
            var node = entry.Value.AsGodotDictionary();
            var contactState = node["state"].AsGodotDictionary();
            var gravity = controller._gravity(node["config"].AsGodotDictionary());
            var supportDirection = gravity.IsFinite() && !gravity.IsZeroApprox() && float.IsFinite(gravity.LengthSquared())
                ? -gravity.Normalized() : Vector3.Up;
            foreach (var value in Get(contactState, "structure_contacts", new GArray()).AsGodotArray())
            {
                var hit = value.AsGodotDictionary();
                var normal = hit["normal"].AsVector3();
                if (!normal.IsFinite() || !float.IsFinite(normal.LengthSquared()) || normal.IsZeroApprox() ||
                    normal.Normalized().Dot(supportDirection) < .35f) continue;
                string target = hit["actor"].AsString();
                if (nodes.ContainsKey(target)) support[target].AsGodotArray().Add(entry.Key);
                else if (states.ContainsKey(target))
                {
                    var state = states[target].AsGodotDictionary();
                    if (!state["active"].AsBool() || Get(state, "responds", false).AsBool()) continue;
                    supported[entry.Key] = true;
                    queue.Add(entry.Key.AsString());
                }
            }
        }
        while (queue.Count > 0)
        {
            string id = queue[^1];
            queue.RemoveAt(queue.Count - 1);
            foreach (var neighbor in support[id].AsGodotArray())
            {
                if (supported.ContainsKey(neighbor)) continue;
                supported[neighbor] = true;
                queue.Add(neighbor.AsString());
            }
        }
        foreach (var entry in nodes)
        {
            var structural = states[entry.Value.AsGodotDictionary()["owner"].AsString()].AsGodotDictionary()["structural"].AsGodotDictionary();
            var island = islands.TryGetValue(entry.Key, out var root) ? root : entry.Key;
            bool hasSupport = supported.ContainsKey(entry.Key);
            structural["supported"] = structural["supported"].AsBool() || hasSupport;
            structural["island"] = island;
            structural["fragments"].AsGodotDictionary()[entry.Key] =
                new Settings { ["supported"] = hasSupport, ["island"] = island };
        }
    }
}
