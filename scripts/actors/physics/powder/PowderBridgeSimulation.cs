using Godot;
using System;
using System.Collections.Generic;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class PowderBridgeOperations
{
    private readonly PowderSettingsOperations _powderSettings=new();private readonly PhysicsCollisionWorldOperations _collision=new();
    private static int ParticleProxyIndex(string proxy)
    {
        int marker = proxy.LastIndexOf(":p", StringComparison.Ordinal);
        return marker >= 0 && int.TryParse(proxy.AsSpan(marker + 2), out int index) && index >= 0 ? index : -1;
    }
    public void simulate(KiwiPowderBridge owner,KiwiTimelinePhysics controller,Settings steps,double time,double dt,Settings oldPoses,Settings? stepConfigs=null)
    {
        var batches=new Godot.Collections.Array<Settings>();var reactions=owner.reactions;reactions.Clear();var configs=new Settings();var authored=new Settings();var exclusions=new Settings();var motions=new Settings();var prototypes=controller.prototypes;var states=controller.states;var world=controller.world;foreach(var id in prototypes.Keys){var actor=Actor(controller,id.AsString());var state=states[id].AsGodotDictionary();configs[id]=_settings.sample(actor,controller._local(actor,time));if(actor.type_id=="powder"){authored[id]=values(controller,id.AsString(),time);using var sampled=configs[id].AsGodotDictionary();if(stepConfigs!=null&&stepConfigs.TryGetValue(id,out var stepValue)){using var step=stepValue.AsGodotDictionary();sampled["wind"]=step["wind"];}else sampled["wind"]=sampled["wind"].AsVector3()+controller._environment_wind(actor,time);}var pose=state["pose"].AsTransform3D();var before=Get(oldPoses,id.AsString(),pose).AsTransform3D();var rotation=(pose.Basis.Orthonormalized().GetRotationQuaternion()*before.Basis.Orthonormalized().GetRotationQuaternion().Inverse()).Normalized();motions[id]=new Settings{["linear"]=(pose.Origin-before.Origin)/(float)Math.Max(.000001,dt),["angular"]=rotation.GetAxis()*(float)(Mathf.Wrap(rotation.GetAngle(),-Mathf.Pi,Mathf.Pi)/Math.Max(.000001,dt))};}
        foreach(var id in prototypes.Keys){var state=states[id].AsGodotDictionary();if(state["type"].AsInt32()!=7||!state["active"].AsBool()||!state["initialized"].AsBool()||!state.ContainsKey("powder_ids"))continue;var values=authored[id].AsGodotDictionary();var settings=_powderSettings.effective(values);if(!Get(values,"powder_simulate",true).AsBool())continue;var actor=Actor(controller,id.AsString());var config=configs[id].AsGodotDictionary();var excluded=new GArray();foreach(var other in prototypes.Keys)if((config["layer"].AsInt32()&configs[other].AsGodotDictionary()["mask"].AsInt32())==0)excluded.Add(other);exclusions[id]=excluded;double h=Get(steps,id.AsString(),0).AsDouble();var impulses=controller._events(config,controller._local(actor,time),h);batches.Add(new Settings{["id"]=id,["state"]=state,["settings"]=settings,["config"]=config,["clip_speed"]=prototypes[id].AsGodotDictionary()["clip"].As<ActorClip>().playback_speed,["h"]=h,["moving"]=steps.ContainsKey(id)&&h>0,["gravity"]=controller._gravity(config),["wind"]=config["wind"],["force"]=impulses["force"],["impulse"]=impulses["impulse"]});if(state["points"].AsVector3Array().Length>4096)controller._warn(actor.display_name+": more than 4,096 grains is expensive on the CPU contact solver; use baking or increase source spacing.");}if(batches.Count==0)return;var fluid=controller.fluid;fluid.update_proxies(controller,time);var packed=(GArray)batches;foreach(var batchValue in batches){var batch=batchValue;using var waveState=batch["state"].AsGodotDictionary();using var waveConfig=batch["config"].AsGodotDictionary();double waveStep=batch["h"].AsDouble();if(batch["moving"].AsBool()&&waveStep>0)TimelinePhysicsOperations.ApplyPendingPowderWaves(controller,batch["id"],waveState,waveConfig,Get(waveState,"powder_time",0.0).AsDouble(),waveStep);}KiwiPowderTransport.before(controller,packed,time,motions);KiwiPowderFluid.forces(controller,packed,time);var proxyOwners=fluid.proxy_owners;var ignoredProxies=new Dictionary<string,GArray>(StringComparer.Ordinal);var debris=controller.debris;var fragmentBodies=debris.bodies;
        var characterBones = new Dictionary<string, (Transform3D Current, Transform3D Previous)>(StringComparer.Ordinal);
        Vector3 CharacterVelocity(string proxy, string actorId, Vector3 point, double sourceSpeed)
        {
            if (controller._model is not ActorTimeline timeline || dt <= 0 || !double.IsFinite(dt) ||
                sourceSpeed <= 0 || !double.IsFinite(sourceSpeed) || !point.IsFinite() ||
                !proxy.StartsWith(actorId + ":", StringComparison.Ordinal) ||
                !int.TryParse(proxy.AsSpan(actorId.Length + 1), out int index)) return Vector3.Zero;
            double span=time-fluid.PreviousProxyTime;
            if(double.IsFinite(span)&&span>0&&fluid.PreviousProxyPoses.TryGetValue(proxy,out var prior)&&
                fluid.proxies.bodies.TryGetValue(proxy,out var bodyValue))
            {
                using var body=bodyValue.AsGodotDictionary();
                var current=Get(body,"pose",Transform3D.Identity).AsTransform3D();
                if(current.IsFinite()&&prior.IsFinite()&&Math.Abs(current.Basis.Determinant())>=1e-8f)
                {
                    var proxyVelocity=(point-prior*(current.AffineInverse()*point))/(float)(span*sourceSpeed);
                    if(proxyVelocity.IsFinite())return proxyVelocity;
                }
            }
            if (!characterBones.TryGetValue(proxy, out var poses))
            {
                ActorData? actor = null;
                foreach (var candidate in timeline.actors) if (candidate.id == actorId) { actor = candidate; break; }
                if (actor == null) return Vector3.Zero;
                using var values = actor.Get("values").AsGodotDictionary();
                using var bones = Get(values,"rig_bones",new GArray()).AsGodotArray();
                if ((uint)index >= (uint)bones.Count) return Vector3.Zero;
                using var bone = bones[index].AsGodotDictionary();
                string name = bone["name"].AsString();
                poses = (controller.bone_world(actorId,name,time),controller.bone_world(actorId,name,time-dt));
                characterBones[proxy] = poses;
            }
            if (!poses.Current.IsFinite() || !poses.Previous.IsFinite() || Math.Abs(poses.Current.Basis.Determinant()) < 1e-8f) return Vector3.Zero;
            var local = poses.Current.AffineInverse() * point;
            var velocity = (point - poses.Previous * local) / (float)(dt * sourceSpeed);
            return velocity.IsFinite() ? velocity : Vector3.Zero;
        }
        void Prepare(double fraction){foreach(var id in prototypes.Keys){var state=states[id].AsGodotDictionary();if(state["type"].AsInt32() is not (0 or 2)||!state["active"].AsBool())continue;var config=configs[id].AsGodotDictionary();var pose=state["pose"].AsTransform3D();_collision.place(world,id.AsString(),Get(oldPoses,id.AsString(),pose).AsTransform3D().InterpolateWith(pose,(float)fraction),config["collision"].AsBool()&&!Get(state,"destruction_detached",false).AsBool());}}
        Settings Collide(string id, Vector3 from, Vector3 to, float radius, double h)
        {
            var config=configs[id].AsGodotDictionary();double speed=prototypes[id].AsGodotDictionary()["clip"].As<ActorClip>().playback_speed;if(!double.IsFinite(speed)||speed<=0)return new Settings{["position"]=to,["hits"]=new GArray()};var excluded=exclusions[id].AsGodotArray();var result=_collision.point_motion(world,id,from,to,radius,config["layer"].AsInt32(),config["mask"].AsInt32(),excluded);var values=authored[id].AsGodotDictionary();if(proxyOwners.Count>0&&(Get(values,"powder_characters",true).AsBool()||Get(values,"powder_deformables",true).AsBool())){if(!ignoredProxies.TryGetValue(id,out var ignored)){ignored=new GArray();foreach(var key in proxyOwners.Keys){string proxy=key.AsString(),actorId=proxyOwners[key].AsString();var defaults=KiwiPhysicsSettings.Defaults;var settings=Get(configs,actorId,defaults).AsGodotDictionary();if(excluded.Contains(actorId)||!settings["collision"].AsBool()||(proxy.Contains(":p",StringComparison.Ordinal)&&!Get(values,"powder_deformables",true).AsBool())||(!proxy.Contains(":p",StringComparison.Ordinal)&&!Get(values,"powder_characters",true).AsBool()))ignored.Add(key);}ignoredProxies[id]=ignored;}var proxyResult=_collision.point_motion(fluid.proxies,id,from,result["position"].AsVector3(),radius,config["layer"].AsInt32(),config["mask"].AsInt32(),ignored);result["position"]=proxyResult["position"];foreach(var hit in proxyResult["hits"].AsGodotArray())result["hits"].AsGodotArray().Add(hit);}
            foreach(var value in result["hits"].AsGodotArray()){var hit=value.AsGodotDictionary();string proxy=hit["actor"].AsString();hit["proxy"]=proxy;hit["actor"]=Get(proxyOwners,proxy,proxy);string otherId=hit["actor"].AsString();var other=Get(states,otherId,new Settings()).AsGodotDictionary();hit["source_speed"]=speed;hit["velocity"]=Get(other,"v",Vector3.Zero);if(fragmentBodies.ContainsKey(otherId)){var body=fragmentBodies[otherId].AsGodotDictionary()["state"].AsGodotDictionary();var surface=debris.settings(controller,otherId,time);hit["velocity"]=(body["v"].AsVector3()+body["w"].AsVector3().Cross(hit["point"].AsVector3()-body["pose"].AsTransform3D().Origin))/(float)speed;hit["friction"]=surface["friction"];hit["restitution"]=surface["bounce"];}if(other.Count>0){var settings=configs[otherId].AsGodotDictionary();double otherSpeed=prototypes[otherId].AsGodotDictionary()["clip"].As<ActorClip>().playback_speed;var motion=motions[otherId].AsGodotDictionary();hit["velocity"]=(motion["linear"].AsVector3()+motion["angular"].AsVector3().Cross(hit["point"].AsVector3()-other["pose"].AsTransform3D().Origin))/(float)speed;if(ParticleProxyIndex(proxy) is int index && index >= 0){var velocities=other["velocities"].AsVector3Array();if(index<velocities.Length)hit["velocity"]=velocities[index]*(float)((double.IsFinite(otherSpeed)&&otherSpeed>0?otherSpeed/speed:0));}hit["friction"]=settings["friction"];hit["restitution"]=settings["bounce"];if(PowderSurfaceWear.Eligible(settings)&&proxy==otherId)hit["powder_erodible"]=true;}if(proxy!=otherId&&ParticleProxyIndex(proxy)<0)hit["velocity"]=CharacterVelocity(proxy,otherId,hit["point"].AsVector3(),speed);if(!hit["velocity"].AsVector3().IsFinite())hit["velocity"]=Vector3.Zero;}return result;
        }
        void React(Settings hit, Vector3 impulse, Vector3 displacement)
        {
            string id=hit["actor"].AsString();if(fragmentBodies.ContainsKey(id)){var fragment=fragmentBodies[id].AsGodotDictionary()["state"].AsGodotDictionary();double mass=Math.Max(.001,fragment["mass"].AsDouble());double radius=Math.Max(.01,fragment["mesh"].As<KiwiModelMesh>().bounds().Size.Length()*.5);var worldImpulse=impulse*Get(hit,"source_speed",1).AsSingle();if(!Get(fragment,"responds",false).AsBool())return;fragment["v"]=fragment["v"].AsVector3()+worldImpulse/(float)mass;fragment["w"]=(fragment["w"].AsVector3()+(hit["point"].AsVector3()-fragment["pose"].AsTransform3D().Origin).Cross(worldImpulse)/(float)(.4*mass*radius*radius)).LimitLength(30);fragment["sleep"]=0.0;return;}string key=Get(hit,"proxy",hit["actor"]).AsString();var body=Get(states,id,new Settings()).AsGodotDictionary();if(body.Count==0)return;if(!reactions.ContainsKey(key))reactions[key]=new Settings{["actor"]=id,["linear"]=Vector3.Zero,["torque"]=Vector3.Zero,["displacement"]=Vector3.Zero,["point"]=hit["point"],["grains"]=new Settings(),["mass"]=0.0,["grain_velocity"]=Vector3.Zero};impulse*=Get(hit,"source_speed",1).AsSingle();var response=reactions[key].AsGodotDictionary();response["linear"]=response["linear"].AsVector3()+impulse;response["torque"]=response["torque"].AsVector3()+(hit["point"].AsVector3()-body["pose"].AsTransform3D().Origin).Cross(impulse);response["displacement"]=response["displacement"].AsVector3()+displacement;var grains=response["grains"].AsGodotDictionary();if(hit.ContainsKey("grain_key")&&!grains.ContainsKey(hit["grain_key"])){grains[hit["grain_key"]]=true;response["mass"]=response["mass"].AsDouble()+hit["grain_mass"].AsDouble();response["grain_velocity"]=response["grain_velocity"].AsVector3()+hit["grain_velocity"].AsVector3()*hit["grain_mass"].AsSingle();}
        }
        var pinnedPoints = new Dictionary<string, HashSet<int>>(StringComparer.Ordinal);
        var solver = owner.solver;
        solver.Solve(packed, Collide, React, Prepare);
        foreach (var ignored in ignoredProxies.Values) ignored.Dispose();
        string error = solver.error;
        if (error.Length > 0) controller._warn(error);
        else owner.SurfaceWear.Collect(controller, packed, configs);
        foreach (var key in reactions.Keys)
        {
            var response = reactions[key].AsGodotDictionary();
            string id = response["actor"].AsString();
            var state = states[id].AsGodotDictionary();
            var actor = Actor(controller, id);
            var config = _settings.sample(actor, controller._local(actor, time));
            double speed = prototypes[id].AsGodotDictionary()["clip"].As<ActorClip>().playback_speed;
            if (!double.IsFinite(speed) || speed <= 0) continue;
            if (Get(state, "responds", false).AsBool())
            {
                double mass = Math.Max(.001, config["mass"].AsDouble());
                double effective = mass + response["mass"].AsDouble();
                var impulse = response["linear"].AsVector3();
                var normal = impulse.Normalized();
                var grainVelocity = response["grain_velocity"].AsVector3() / (float)Math.Max(.001, response["mass"].AsDouble());
                double closing = Math.Max(0, (grainVelocity - state["v"].AsVector3() * (float)speed).Dot(normal));
                double maximum = closing * (1 + Math.Clamp(config["bounce"].AsDouble(), 0, .5));
                if (!double.IsFinite(effective) || effective <= 0 || !double.IsFinite(maximum) || !impulse.IsFinite()) continue;
                var change = (impulse / (float)effective).LimitLength((float)maximum);
                var velocity = state["v"].AsVector3() + change / (float)speed;
                var angular = state["w"].AsVector3() + response["torque"].AsVector3() * (float)(.1 / effective / speed);
                var displacement = response["displacement"].AsVector3() / (float)effective;
                if (!velocity.IsFinite() || !angular.IsFinite() || !displacement.IsFinite()) continue;
                state["v"] = velocity.LimitLength(40);
                state["w"] = angular.LimitLength(5);
                var pose = state["pose"].AsTransform3D();
                pose.Origin += displacement.LimitLength(.05f);
                state["pose"] = pose;
                state["sleep"] = 0;
            }
            else if (ParticleProxyIndex(key.AsString()) is int index && index >= 0 &&
                (config["mode"].AsInt32() is 1 or 2) && (state["type"].AsInt32() is 1 or 4 or 5))
            {
                var points = state["points"].AsVector3Array();
                var velocities = state["velocities"].AsVector3Array();
                double mass = Math.Max(.001, config["mass"].AsDouble() / Math.Max(1, points.Length));
                if (!double.IsFinite(mass)) continue;
                if (!pinnedPoints.TryGetValue(id, out var pinned))
                {
                    using var pinPositions = controller._pin_positions(id, state, config, time);
                    pinned = new HashSet<int>();
                    foreach (var pin in pinPositions.Keys) pinned.Add(pin.AsInt32());
                    pinnedPoints[id] = pinned;
                }
                if (index < velocities.Length && index < points.Length && !pinned.Contains(index))
                {
                    var velocity = velocities[index] + response["linear"].AsVector3() / (float)(mass * speed);
                    var displacement = response["displacement"].AsVector3() / (float)mass;
                    if (!velocity.IsFinite() || !displacement.IsFinite()) continue;
                    velocities[index] = velocity.LimitLength(30);
                    points[index] += displacement.LimitLength(.05f);
                    state["points"] = points;
                    state["velocities"] = velocities;
                }
            }
        }
        foreach(var id in prototypes.Keys){var state=states[id].AsGodotDictionary();if(state["type"].AsInt32() is 0 or 2){var actor=Actor(controller,id.AsString());_collision.place(world,id.AsString(),state["pose"].AsTransform3D(),state["active"].AsBool()&&!Get(state,"destruction_detached",false).AsBool()&&_settings.sample(actor,controller._local(actor,time))["collision"].AsBool());}}KiwiPowderFluid.contacts(controller,packed,time);KiwiPowderTransport.after(controller,packed,time);
    }
}
