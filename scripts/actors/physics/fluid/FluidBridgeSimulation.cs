using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class FluidBridgeOperations
{
    private static readonly HashSet<string> FluidEmissionTiming = new(StringComparer.Ordinal)
    { "position", "rotation", "scale", "fluid_source_mode", "fluid_weather_emission", "fluid_emit_rate", "fluid_emit_start", "fluid_emit_end", "fluid_supply", "fluid_budget", "fluid_emit_shape",
      "fluid_emit_direction", "fluid_emit_radius", "fluid_emit_speed", "fluid_spread", "fluid_spacing", "fluid_quality", "fluid_density",
      "fluid_emission_mesh", "fluid_emission_mask", "fluid_emission_threshold", "fluid_emission_region",
      "fluid_region_center", "fluid_region_size", "fluid_mesh_normals" };
    private static bool WantsDeformableProxies(Settings settings) =>
        settings["fluid_deformables"].AsBool() || Get(settings, "fluid_deformable_reaction", false).AsBool();
    public void proxy(KiwiFluidBridge owner,string key,string actorId,Transform3D pose,double radius,int layer,int mask)
    {
        var owners=owner.proxy_owners;var proxies=owner.proxies;
        if (!pose.IsFinite() || !double.IsFinite(radius) || radius <= 0) return;
        float size = (float)Math.Clamp(radius, .001, 100);
        if(!owners.ContainsKey(key) || !proxies.bodies.ContainsKey(key))
        {
            _collision.AddOwnedShape(proxies,key,new SphereShape3D{Radius=size},Transform3D.Identity,layer,mask);
            owners[key]=actorId;
        }
        else
        {
            using var body = proxies.bodies[key].AsGodotDictionary();
            if (body["shape"].As<Shape3D>() is SphereShape3D sphere && !Mathf.IsEqualApprox(sphere.Radius,size)) sphere.Radius=size;
            var rid=body["rid"].AsRid();
            if (Get(body,"proxy_layer",int.MinValue).AsInt32()!=layer)
            { PhysicsServer3D.BodySetCollisionLayer(rid,unchecked((uint)layer)); body["proxy_layer"]=layer; }
            if (Get(body,"proxy_mask",int.MinValue).AsInt32()!=mask)
            { PhysicsServer3D.BodySetCollisionMask(rid,unchecked((uint)mask)); body["proxy_mask"]=mask; }
        }
        _collision.place(proxies,key,pose,true);
    }
    public void update_proxies(KiwiFluidBridge owner,KiwiTimelinePhysics controller,double time)
    {
        if (double.IsFinite(time) && (!double.IsFinite(owner.ProxyTime) || time != owner.ProxyTime))
        {
            owner.PreviousProxyPoses.Clear();
            owner.PreviousProxyTime = time > owner.ProxyTime ? owner.ProxyTime : double.NaN;
            if (double.IsFinite(owner.PreviousProxyTime))
                foreach (var pair in owner.proxies.bodies)
                {
                    using var body = pair.Value.AsGodotDictionary();
                    if (Get(body,"enabled",false).AsBool() && body.TryGetValue("pose",out var pose))
                        owner.PreviousProxyPoses[pair.Key.AsString()] = pose.AsTransform3D();
                }
            owner.ProxyTime = time;
        }
        // Keep inactive clips cached for seeking, but release proxies for
        // actors removed from the timeline so repeated editing cannot retain
        // their physics bodies indefinitely.
        if (controller._model is ActorTimeline timeline)
        {
            var live = new HashSet<string>(StringComparer.Ordinal);
            foreach (var actor in timeline.actors) live.Add(actor.id);
            var removed = new List<string>();
            foreach (var pair in owner.proxy_owners)
                if (!live.Contains(pair.Value.AsString())) removed.Add(pair.Key.AsString());
            foreach (string key in removed)
            {
                _collision.remove(owner.proxies,key);
                owner.proxy_owners.Remove(key);
            }
        }
        var proxies=owner.proxies;foreach(var id in owner.proxy_owners.Keys)_collision.place(proxies,id.AsString(),Transform3D.Identity,false);bool characters=false,deformables=false;var prototypes=controller.prototypes;var states=controller.states;foreach(var id in prototypes.Keys){int type=states[id].AsGodotDictionary()["type"].AsInt32();Settings config;if(type==9){var actor=Actor(controller,id.AsString());config=_animation.sampled_values(actor,controller._local(actor,time));characters|=Get(config,"fog_character_proxies",true).AsBool();deformables|=Get(config,"fog_character_proxies",true).AsBool();continue;}if(type==7){config=KiwiPowderBridge.values(controller,id.AsString(),time);characters|=Get(config,"powder_characters",true).AsBool();deformables|=Get(config,"powder_deformables",true).AsBool();continue;}if(type!=6)continue;config=values(controller,id.AsString(),time);characters|=config["fluid_characters"].AsBool();deformables|=WantsDeformableProxies(config);}
        if(characters&&controller._model is ActorTimeline model){foreach(var actor in model.actors){string id=actor.id;var clip=model.clip_for_actor_id(id);if(clip==null||!_clips.contains_time(clip,time))continue;var settings=_settings.sample(actor,_clips.local_time(clip,time));var bones=Get(actor.Get("values").AsGodotDictionary(),"rig_bones",new GArray()).AsGodotArray();for(int i=0;i<Math.Min(128,bones.Count);i++){var pose=controller.bone_world(id,bones[i].AsGodotDictionary()["name"].AsString(),time);proxy(owner,id+":"+i,id,pose,.08,settings["layer"].AsInt32(),settings["mask"].AsInt32());}}}
        if(deformables)foreach(var id in states.Keys){var state=states[id].AsGodotDictionary();int type=state["type"].AsInt32();if(!state["active"].AsBool()||type is not (1 or 4 or 5))continue;var actor=Actor(controller,id.AsString());var settings=_settings.sample(actor,controller._local(actor,time));double radius=type==4?Get(settings,"cloth_thickness",.06).AsDouble():type==5?Get(settings,"rope_radius",.06).AsDouble():.06;var points=state["points"].AsVector3Array();for(int i=0;i<points.Length;i++)proxy(owner,id.AsString()+":p"+i,id.AsString(),new Transform3D(Basis.Identity,points[i]),radius,settings["layer"].AsInt32(),settings["mask"].AsInt32());}
    }
    internal void Step(KiwiFluidBridge owner, KiwiTimelinePhysics controller, string id, Settings state,
        Settings config, double time, double dt)
    {
        if (!double.IsFinite(time) || !double.IsFinite(dt) || dt <= 0)
        { controller._warn("Fluid simulation needs a finite time and positive step."); return; }
        using var settings = values(controller, id, time);
        var compute = owner.compute;
        if (compute?.available() != true) settings["budget"] = Math.Min(settings["budget"].AsInt32(), 256);
        if (Get(state, "fluid_error", "").AsString().Length > 0) return;
        var pose = controller.source_transform(id, config, time);
        using var prototype = controller.prototypes[id].AsGodotDictionary();
        double clipSpeed = prototype["clip"].As<ActorClip>().playback_speed;
        if (!double.IsFinite(clipSpeed) || clipSpeed <= 0 || !pose.IsFinite() || Math.Abs(pose.Basis.Determinant()) < 1e-8f)
        { controller._warn("Fluid source needs a finite, non-degenerate transform and clip speed."); return; }
        double speed = clipSpeed;
        double previousSceneTime = time - dt / clipSpeed;
        if (!double.IsFinite(previousSceneTime)) { controller._warn("Fluid source timing is outside the supported range."); return; }
        var previous = controller.source_transform(id, config, previousSceneTime);
        double at = controller._local(prototype["actor"].As<ActorData>(), time);
        if (!previous.IsFinite() || Math.Abs(previous.Basis.Determinant()) < 1e-8f || !double.IsFinite(at))
        { controller._warn("Fluid source has an invalid previous transform or local time."); return; }
        state["fluid_time"] = at;
        var sourceActor = prototype["actor"].As<ActorData>();
        bool RelevantEmitterTrack(ActorAnimationTrack track) => track.path.Length > 0 &&
            (FluidEmissionTiming.Contains(track.path[0]) || track.path.Length > 1 && track.path[0] == "physics" &&
                (track.path[1] is "enabled" or "pivot" or "attachment" or "attachment_bone" or "velocity" or "inherit_velocity"));
        IEnumerable<double> cutTimes = sourceActor.animation_tracks.Where(RelevantEmitterTrack)
            .SelectMany(track => track.keys).Select(key => key.time);
        bool sourceAnimated = sourceActor.animation_tracks.Any(track => RelevantEmitterTrack(track) && track.keys.Count > 1);
        string meshId = Get(settings, "fluid_emission_mesh", "").AsString();
        int emitterShape = Get(settings, "fluid_emit_shape", 0).AsInt32();
        bool meshMayBeActive = emitterShape is 3 or 4 || sourceActor.animation_tracks.Any(track =>
            track.path.Length > 0 && track.path[0] == "fluid_emit_shape" && track.keys.Count > 0);
        if (meshMayBeActive && controller._model is ActorTimeline model && meshId.Length > 0 &&
            model.actor_for_id(meshId) is { } meshActor && model.clip_for_actor_id(meshId) is { } meshClip &&
            double.IsFinite(meshClip.playback_speed) && meshClip.playback_speed != 0)
        {
            bool Relevant(string property) => property is "position" or "rotation" or "scale" or "shape" or "flip_faces" ||
                property.StartsWith("box_", StringComparison.Ordinal) || property.StartsWith("sphere_", StringComparison.Ordinal) ||
                property.StartsWith("cylinder_", StringComparison.Ordinal) || property.StartsWith("capsule_", StringComparison.Ordinal) ||
                property.StartsWith("plane_", StringComparison.Ordinal) || property.StartsWith("prism_", StringComparison.Ordinal) ||
                property.StartsWith("torus_", StringComparison.Ordinal);
            var tracks = meshActor.animation_tracks.Where(track => track.path.Length > 0 && Relevant(track.path[0])).ToArray();
            sourceAnimated |= tracks.Any(track => track.keys.Count > 1);
            cutTimes = cutTimes.Concat(tracks.SelectMany(track => track.keys).Select(key =>
                controller._local(sourceActor, meshClip.start_time + (key.time - meshClip.source_offset) / meshClip.playback_speed)));
        }
        if (controller._model is ActorTimeline timeline)
        {
            var parentCuts = new SortedSet<double>();
            void AddParentCut(double localKey)
            {
                if (!double.IsFinite(localKey) || localKey <= at - dt || localKey >= at) return;
                parentCuts.Add(localKey);
                if (parentCuts.Count > 65) parentCuts.Remove(parentCuts.Max);
            }
            var visited = new HashSet<string>(StringComparer.Ordinal) { sourceActor.id };
            void IncludeParents(string parentId)
            {
                while (parentId.Length > 0 && visited.Add(parentId) && timeline.actor_for_id(parentId) is { } parent)
                {
                    if (timeline.clip_for_actor_id(parentId) is { } parentClip &&
                        double.IsFinite(parentClip.playback_speed) && parentClip.playback_speed != 0)
                    {
                        foreach (var track in parent.animation_tracks)
                        {
                            if (track.path.Length == 0 || track.path[0] is not ("position" or "rotation" or "scale")) continue;
                            sourceAnimated |= track.keys.Count > 1;
                            foreach (var key in track.keys)
                            {
                                double sceneKey = parentClip.start_time + (key.time - parentClip.source_offset) / parentClip.playback_speed;
                                if (!double.IsFinite(sceneKey)) continue;
                                double localKey = controller._local(sourceActor, sceneKey);
                                AddParentCut(localKey);
                            }
                        }
                    }
                    parentId = parent.parent_id;
                }
            }
            IncludeParents(sourceActor.parent_id);
            var attachmentIds = new HashSet<string>(StringComparer.Ordinal) { Get(config, "attachment", "").AsString() };
            var attachmentTracks = sourceActor.animation_tracks.Where(track => track.path.Length == 2 &&
                track.path[0] == "physics" && track.path[1] == "attachment").ToArray();
            if (attachmentTracks.Length > 0)
            {
                using var startPhysics = _settings.sample(sourceActor, at - dt);
                attachmentIds.Add(Get(startPhysics, "attachment", "").AsString());
                foreach (var track in attachmentTracks)
                    foreach (var key in track.keys)
                        if (key.time > at - dt && key.time < at && (key.value.VariantType is Variant.Type.String or Variant.Type.StringName))
                            attachmentIds.Add(key.value.AsString());
            }
            foreach (string attachmentId in attachmentIds)
            {
                if (attachmentId.Length == 0) continue;
                IncludeParents(attachmentId);
                if (timeline.actor_for_id(attachmentId) is not { } attachment ||
                    timeline.clip_for_actor_id(attachmentId) is not { } attachmentClip ||
                    !double.IsFinite(attachmentClip.playback_speed) || attachmentClip.playback_speed == 0) continue;
                foreach (var track in attachment.animation_tracks)
                {
                    if (track.path.Length == 0 || track.path[0] != "bone_poses") continue;
                    sourceAnimated |= track.keys.Count > 1;
                    foreach (var key in track.keys)
                    {
                        double sceneKey = attachmentClip.start_time + (key.time - attachmentClip.source_offset) / attachmentClip.playback_speed;
                        if (!double.IsFinite(sceneKey)) continue;
                        double localKey = controller._local(sourceActor, sceneKey);
                        AddParentCut(localKey);
                    }
                }
            }
            if (meshMayBeActive && timeline.actor_for_id(meshId) is { } meshParentSource)
                IncludeParents(meshParentSource.parent_id);
            cutTimes = cutTimes.Concat(parentCuts);
        }
        var earliestCuts = new SortedSet<double>();
        foreach (double key in cutTimes)
        {
            if (!double.IsFinite(key) || key <= at - dt || key >= at) continue;
            earliestCuts.Add(key);
            if (earliestCuts.Count > 65) earliestCuts.Remove(earliestCuts.Max);
        }
        var cuts = earliestCuts.ToArray();
        if (cuts.Length > 64)
        {
            controller._warn($"{sourceActor.display_name}: Fluid emission has more than 64 keyed changes in one physics step; later changes are approximated. Increase the simulation rate for accurate timing.");
            Array.Resize(ref cuts, 64);
        }
        void EmitSlice(Settings sourceValues, Settings sourceConfig, double end, double duration, double sceneEnd, Transform3D currentPose, Transform3D priorPose)
        {
            if (!sourceConfig["enabled"].AsBool()) return;
            int shape = Get(sourceValues, "fluid_emit_shape", 0).AsInt32();
            if (shape is 3 or 4)
                EmitFromMesh(owner, controller, id, state, sourceValues, sourceConfig, shape, end, sceneEnd, duration, clipSpeed, time);
            else
            {
                int channel=Get(sourceValues,"fluid_weather_emission",0).AsInt32();
                if(channel==0)
                    KiwiFluidSolver.EmitMoving(state,sourceValues,currentPose,priorPose,sourceConfig["velocity"].AsVector3(),end,duration,sourceConfig["inherit_velocity"].AsBool());
                else if(channel==1)
                {
                    double strength=controller.WeatherEmission(currentPose.Origin.Lerp(priorPose.Origin,.5f),
                        sceneEnd-duration/(2*clipSpeed),channel,id);
                    if(strength<=0)return;
                    using var modulated=sourceValues.Duplicate(false);
                    modulated["fluid_emit_rate"]=sourceValues["fluid_emit_rate"].AsDouble()*strength;
                    KiwiFluidSolver.EmitMoving(state,modulated,currentPose,priorPose,sourceConfig["velocity"].AsVector3(),end,duration,sourceConfig["inherit_velocity"].AsBool());
                }
            }
        }
        if (cuts.Length == 0 && !sourceAnimated) EmitSlice(settings, config, at, dt, time, pose, previous);
        else
        {
            double begin = at - dt;
            int subdivisions = sourceAnimated ? Math.Clamp(64 / (cuts.Length + 1), 1, 4) : 1;
            foreach (double end in cuts.Append(at))
            {
                double sliceStart = begin;
                for (int part = 1; part <= subdivisions; part++)
                {
                    double sliceEnd = begin + (end - begin) * part / subdivisions;
                    double sceneEnd = time - (at - sliceEnd) / clipSpeed;
                    double duration = sliceEnd - sliceStart;
                    if (!double.IsFinite(sceneEnd) || !double.IsFinite(sceneEnd - duration / clipSpeed))
                    { sliceStart = sliceEnd; continue; }
                    using var endConfig = _settings.sample(sourceActor, sliceEnd);
                    using var startConfig = _settings.sample(sourceActor, sliceStart);
                    using var sliceConfig = _settings.sample(sourceActor, (sliceStart + sliceEnd) * .5);
                    // Attachment targets are discrete. At a key boundary the
                    // end sample can already point at the next attachment;
                    // use this slice's target at both ends to avoid sweeping
                    // particles between two unrelated actors or bones.
                    foreach (string property in new[] { "attachment", "attachment_bone" })
                    {
                        endConfig[property] = sliceConfig[property];
                        startConfig[property] = sliceConfig[property];
                    }
                    var slicePose = controller.source_transform(id, endConfig, sceneEnd);
                    var priorPose = controller.source_transform(id, startConfig, sceneEnd - duration / clipSpeed);
                    using var sliceValues = values(controller, id, sceneEnd - duration / (2 * clipSpeed));
                    if (compute?.available() != true) sliceValues["budget"] = Math.Min(sliceValues["budget"].AsInt32(), 256);
                    if (slicePose.IsFinite() && priorPose.IsFinite()) EmitSlice(sliceValues, sliceConfig, sliceEnd, duration, sceneEnd, slicePose, priorPose);
                    if (Get(state, "fluid_error", "").AsString().Length > 0) break;
                    sliceStart = sliceEnd;
                }
                if (Get(state, "fluid_error", "").AsString().Length > 0) break;
                begin = end;
            }
        }
        if (Get(state, "fluid_error", "").AsString() is { Length: > 0 } emissionError)
        { controller._warn(emissionError); return; }
        if (dt / Math.Max(1, settings["substeps"].AsInt32()) <= 1e-8)
            controller._warn($"{sourceActor.display_name}: Fluid substeps are below the solver's time resolution; particle motion may pause. Increase the clip speed or reduce simulation substeps.");
        using var impulses = controller._events(config, at, dt);
        var gravity = controller._gravity(config);
        if (!gravity.IsFinite()) gravity = Vector3.Zero;
        var acceleration = gravity + impulses["force"].AsVector3() /
            (float)Math.Max(1, settings["fluid_density"].AsDouble());
        if (!acceleration.IsFinite()) acceleration = gravity;
        bool collision = config["collision"].AsBool();
        bool testProxies = settings["fluid_characters"].AsBool() || WantsDeformableProxies(settings);
        int layer = config["layer"].AsInt32(), mask = config["mask"].AsInt32();
        using var excluded = new GArray();
        bool bodyContacts = collision && Get(settings, "fluid_body_reaction", false).AsBool();
        bool surfaceCoupling = collision && (Get(settings, "fluid_flow_drag", 0.0).AsDouble() > 0 ||
            Get(settings, "fluid_buoyancy", 0.0).AsDouble() > 0);
        var feedback = bodyContacts || surfaceCoupling
            ? new RigidContactFeedback(controller, time, speed) : null;
        bool deformableReaction = collision && Get(settings, "fluid_deformable_reaction", false).AsBool();
        // Even one-way collisions need the point's velocity; reaction only
        // controls whether an opposite impulse is sent back to the actor.
        var deformables = collision && WantsDeformableProxies(settings)
            ? new FluidDeformableFeedback(controller, time, speed, deformableReaction) : null;
        var bonePoses = new Dictionary<string, (Transform3D Current, Transform3D Previous)>();

        Vector3 CharacterVelocity(string proxy, string actorId, Vector3 point)
        {
            if (dt <= 0 || !double.IsFinite(dt) || !point.IsFinite() ||
                !proxy.StartsWith(actorId + ":", StringComparison.Ordinal) ||
                !int.TryParse(proxy.AsSpan(actorId.Length + 1), out int boneIndex)) return Vector3.Zero;
            double span = time - owner.PreviousProxyTime;
            if (double.IsFinite(span) && span > 0 && owner.PreviousProxyPoses.TryGetValue(proxy, out var prior) &&
                owner.proxies.bodies.TryGetValue(proxy, out var bodyValue))
            {
                using var body = bodyValue.AsGodotDictionary();
                var current = Get(body,"pose",Transform3D.Identity).AsTransform3D();
                if (current.IsFinite() && prior.IsFinite() && Math.Abs(current.Basis.Determinant()) >= 1e-8f)
                {
                    var proxyVelocity = (point - prior * (current.AffineInverse() * point)) / (float)(span * speed);
                    if (proxyVelocity.IsFinite()) return proxyVelocity;
                }
            }
            if (!bonePoses.TryGetValue(proxy, out var poses))
            {
                ActorData? actor = null;
                if (controller._model is ActorTimeline timeline)
                    foreach (var candidate in timeline.actors)
                        if (candidate.id == actorId) { actor = candidate; break; }
                if (actor == null) return Vector3.Zero;
                using var boneList = Get(actor.Get("values").AsGodotDictionary(), "rig_bones", new GArray()).AsGodotArray();
                if ((uint)boneIndex >= (uint)boneList.Count) return Vector3.Zero;
                using var bone = boneList[boneIndex].AsGodotDictionary();
                string name = bone["name"].AsString();
                poses = (controller.bone_world(actorId, name, time), controller.bone_world(actorId, name, time - dt / speed));
                bonePoses[proxy] = poses;
            }
            if (!poses.Current.IsFinite() || !poses.Previous.IsFinite() ||
                Math.Abs(poses.Current.Basis.Determinant()) < 1e-8f) return Vector3.Zero;
            var localPoint = poses.Current.AffineInverse() * point;
            var velocity = (point - poses.Previous * localPoint) / (float)dt;
            return velocity.IsFinite() ? velocity : Vector3.Zero;
        }

        Settings Collide(Vector3 from, Vector3 to, float radius, Vector3 _)
        {
            if (!collision) return new Settings { ["position"] = to, ["hits"] = new GArray() };
            var result = controller.world.point_motion(id, from, to, radius, layer, mask, excluded);
            using var hits = result["hits"].AsGodotArray();
            foreach (var value in hits)
            {
                using var hit = value.AsGodotDictionary();
                using var other = controller.debris.lookup(controller, hit["actor"].AsString());
                if (bodyContacts && feedback?.Prepare(hit, other) == true) continue;
                var velocity = Get(other, "v", Vector3.Zero).AsVector3();
                if (other.Count > 0)
                {
                    velocity += Get(other, "w", Vector3.Zero).AsVector3().Cross(
                        hit["point"].AsVector3() - other["pose"].AsTransform3D().Origin);
                    // Body velocities are stored in their own clip's time.
                    // Convert to fluid clip time even for one-way contacts.
                    string bodyId = hit["actor"].AsString();
                    if (controller.debris.bodies.TryGetValue(bodyId, out var fragment))
                    {
                        using var entry = fragment.AsGodotDictionary();
                        bodyId = entry["owner"].AsString();
                    }
                    if (controller.prototypes.TryGetValue(bodyId, out var raw))
                    {
                        using var bodyPrototype = raw.AsGodotDictionary();
                        double bodySpeed = bodyPrototype["clip"].As<ActorClip>().playback_speed;
                        if (double.IsFinite(bodySpeed) && bodySpeed > 0)
                            velocity *= (float)(bodySpeed / speed);
                        else
                            velocity = Vector3.Zero;
                    }
                }
                if (!velocity.IsFinite()) velocity = Vector3.Zero;
                hit["velocity"] = velocity;
            }
            if (!testProxies) return result;
            using var secondary = owner.proxies.point_motion(id, from, result["position"].AsVector3(), radius, layer, mask, excluded);
            using var proxyHits = secondary["hits"].AsGodotArray();
            foreach (var value in proxyHits)
            {
                using var hit = value.AsGodotDictionary();
                string proxy = hit["actor"].AsString();
                string actor = Get(owner.proxy_owners, proxy, "").AsString();
                if (settings["fluid_characters"].AsBool())
                    hit["velocity"] = CharacterVelocity(proxy, actor, hit["point"].AsVector3());
                deformables?.Prepare(proxy, actor, hit);
                hit["actor"] = actor;
                hits.Add(hit);
            }
            result["position"] = secondary["position"];
            return result;
        }

        Vector3 React(string target, Vector3 point, Vector3 impulse)
        {
            if (deformables != null && deformables.Apply(target, impulse, out var deformableImpulse)) return deformableImpulse;
            if (bodyContacts && feedback != null && feedback.TryContact(target, point, out var contact) &&
                feedback.PreviewNet(target, impulse, contact.Arm.Cross(impulse), out var accepted, out var torque))
            {
                feedback.ApplyNet(target, accepted, torque);
                return accepted;
            }
            return Vector3.Zero;
        }
        FluidSolverOperations.BodyReaction? reaction = !bodyContacts && !deformableReaction ? null : React;
        var externalImpulse = impulses["impulse"].AsVector3();
        if (!externalImpulse.IsFinite()) externalImpulse = Vector3.Zero;
        TimelinePhysicsOperations.ApplyPendingFluidWaves(controller, id, state, config, at, dt);
        var absorption = collision ? FluidContactAbsorption.Create(state, settings) : null;
        KiwiFluidSolver.Solve(state, settings, acceleration, externalImpulse, dt, Collide, compute, reaction, absorption);
        deformables?.Commit();
        absorption?.Apply(dt);
        if (surfaceCoupling && feedback != null)
            FluidSurfaceCoupling.Apply(controller, id, state, settings, config, feedback, time, dt, gravity);
        var velocities = state["velocities"].AsVector3Array();
        double dampingValue = config["damping"].AsDouble();
        if (!double.IsFinite(dampingValue)) dampingValue = 0;
        var births = Get(state, "fluid_birth_times", Array.Empty<double>()).AsFloat64Array();
        for (int index = 0; index < velocities.Length; index++)
        {
            double activeTime = index < births.Length && double.IsFinite(births[index])
                ? Math.Clamp(at - births[index], 0, dt) : dt;
            velocities[index] *= (float)Math.Exp(-Math.Max(0, dampingValue) * activeTime);
        }
        state["velocities"] = velocities;
        state["pose"] = pose;
    }
}
