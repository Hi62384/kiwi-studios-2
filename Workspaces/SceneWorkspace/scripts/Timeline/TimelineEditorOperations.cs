using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;
public partial class TimelineEditorOperations:RefCounted
{
    private readonly ActorDefinitionOperations _definitions=new();private readonly ActorTimelineOperations _timeline=new();private readonly ActorRuntimeOperations _clips=new();private readonly ActorDataOperations _data=new();private readonly TimelinePhysicsOperations _physics=new();private readonly ActorAudioSystemOperations _audio=new();
    private static RefCounted Model(Control owner)=>owner.Get("model").As<RefCounted>();private static KiwiTimelinePhysics Physics(Control owner)=>((ActorTimelineEditor)owner).physics;private static Settings Runtimes(Control owner)=>owner.Get("_runtimes").AsGodotDictionary();private static GArray Actors(Control owner)=>Model(owner).Get("actors").AsGodotArray();private static GArray Clips(Control owner)=>Model(owner).Get("clips").AsGodotArray();private static Control Canvas(Control owner)=>owner.Get("canvas").As<Control>();private static double Time(Control owner)=>Canvas(owner).Get("playhead").AsDouble();private static bool Playing(Control owner)=>owner.Get("playing").AsBool();private static bool Recording(Control owner)=>owner.Get("audio_recorder").AsGodotObject().Get("recording").AsBool()||owner.Get("screen_recorder").AsGodotObject().Get("recording").AsBool();
    public Node3D? runtime_for_clip(Control owner,string id){var runtimes=Runtimes(owner);if(!runtimes.TryGetValue(id,out var value))return null;var node=value.VariantType==Variant.Type.Object?value.AsGodotObject() as Node3D:null;if(GodotObject.IsInstanceValid(node))return node;runtimes.Remove(id);return null;}
    private void ApplyRigActorGoals(Control owner)
    {
        if (Model(owner) is not ActorTimeline timeline) return;
        using var runtimes = Runtimes(owner);
        foreach (var value in runtimes.Values)
        {
            if (value.AsGodotObject() is not ActorSkeletonRigRuntime rig || !GodotObject.IsInstanceValid(rig)) continue;
            rig.ApplyActorGoals(id =>
            {
                if (id == rig.actor?.id || timeline.clip_for_actor_id(id) is not { } clip ||
                    runtime_for_clip(owner, clip.id) is not ActorRuntime { active: true } anchor ||
                    !anchor.supports_remote_transform()) return null;
                return anchor.remote_transform().Origin;
            });
        }
    }
    public void setup_runtime_holder(Control owner){var viewport=owner.GetNodeOrNull<SubViewport>("../../../../World/SubViewport");if(viewport==null)return;var camera=viewport.GetNodeOrNull<Camera3D>("Freecam/Head/Camera3D");if(camera!=null){camera.CullMask|=2;camera.MakeCurrent();}var holder=new Node3D{Name="ActorRuntimes"};owner.Set("runtime_holder",holder);viewport.AddChild(holder);var gizmo=new ActorUIGizmo();owner.Set("viewport_gizmo",gizmo);gizmo.Set("editor",owner);var display=owner.GetNodeOrNull<TextureRect>("../HSplitContainer/VBoxContainer/Viewport");if(display!=null){gizmo.Set("display",display);display.AddChild(gizmo);}else{var overlay=new CanvasLayer{Layer=100};holder.AddChild(overlay);overlay.AddChild(gizmo);}sync_runtimes(owner);}
    public void connect_shader_editor(Control owner){var editor=owner.GetTree().GetFirstNodeInGroup("shader_code_editor");if(editor==null||!editor.HasSignal("shader_changed"))return;var callback=new Callable(owner,"_on_shader_source_changed");if(!editor.IsConnected("shader_changed",callback))editor.Connect("shader_changed",callback);}
    public void refresh_saved_shader(Control owner,Variant source){on_model_changed(owner);var inspector=owner.Get("inspector").As<Control>();if(inspector!=null)inspector.Call("refresh_shader_source",source);}
    public void recreate_runtimes(Control owner){_physics.dispose(Physics(owner),false);if(owner.Get("runtime_holder").As<Node3D>()==null)return;var runtimes=Runtimes(owner);foreach(var value in runtimes.Values){var runtime=value.AsGodotObject() as Node;if(GodotObject.IsInstanceValid(runtime)&&runtime!.GetParent()!=null)runtime.GetParent().RemoveChild(runtime);}foreach(var value in runtimes.Values){var runtime=value.AsGodotObject() as Node;if(GodotObject.IsInstanceValid(runtime))runtime!.QueueFree();}runtimes.Clear();owner.Get("_particle_seek_states").AsGodotDictionary().Clear();sync_runtimes(owner);}
    public void on_model_changed(Control owner){_physics.mark_dirty(Physics(owner));_timeline.validate_focus(Model(owner));sync_runtimes(owner);owner.Call("_refresh");}
    public void sync_runtimes(Control owner)
    {
        var holder=owner.Get("runtime_holder").As<Node3D>();if(holder==null)return;var actors=Actors(owner);var clips=Clips(owner);var runtimes=Runtimes(owner);int count=Math.Min(actors.Count,clips.Count);var live=new HashSet<string>();var byActor=new Dictionary<string,string>();for(int i=0;i<count;i++){var actor=actors[i].As<Resource>();var clip=clips[i].As<Resource>();string id=clip.Get("id").AsString();live.Add(id);byActor[actor.Get("id").AsString()]=id;if(!runtimes.ContainsKey(id)){var definition=_definitions.get_definition(owner.Get("registry").As<RefCounted>(),actor.Get("type_id").AsStringName());var runtime=definition!=null?_definitions.create_runtime(definition,actor):null;if(runtime!=null){holder.AddChild(runtime);runtimes[id]=runtime;}}}for(int i=0;i<count;i++){var actor=actors[i].As<Resource>();var runtime=runtime_for_clip(owner,clips[i].As<Resource>().Get("id").AsString());if(runtime==null)continue;Node3D? parent=null;if(byActor.TryGetValue(actor.Get("parent_id").AsString(),out var id))parent=runtime_for_clip(owner,id);var target=parent!=null?parent.Call("parenting_node").As<Node>():holder;if(target!=null&&runtime.GetParent()!=target){runtime.GetParent()?.RemoveChild(runtime);target.AddChild(runtime);}}foreach(var id in runtimes.Keys.ToArray()){if(live.Contains(id.AsString()))continue;var runtime=runtimes[id].AsGodotObject() as Node;if(GodotObject.IsInstanceValid(runtime))runtime!.Free();runtimes.Remove(id);}evaluate_runtimes(owner);
    }
    public int actor_depth(Control owner,Resource actor){int depth=0;var parent=_timeline.actor_for_id(Model(owner),actor.Get("parent_id").AsString());var visited=new HashSet<string>();while(parent!=null&&visited.Add(parent.Get("id").AsString())){depth++;parent=_timeline.actor_for_id(Model(owner),parent.Get("parent_id").AsString());}return depth;}
    public void evaluate_runtimes(Control owner)
    {
        var audio=owner.Get("audio_system").As<Node>();var model=Model(owner);double time=Time(owner);if(Recording(owner)){owner.Call("_route_timeline_audio");if(owner.Call("_recording_timeline_audio").AsBool()){model.Set("playhead_time",time);if(audio!=null)_audio.synchronize(audio,model,time,Playing(owner));}else if(audio!=null)foreach(var player in audio.Get("players").AsGodotDictionary().Values)player.As<AudioStreamPlayer>().Stop();return;}if(audio!=null&&audio.Get("output_bus").AsString()!="Master")_audio.set_output_bus(audio,"Master");model.Set("playhead_time",time);_physics.restore_visuals(Physics(owner));var actors=Actors(owner);var clips=Clips(owner);int count=Math.Min(actors.Count,clips.Count);for(int i=0;i<count;i++)actors[i].As<Resource>().Set("animation_time",_clips.local_time(clips[i].As<Resource>(),time));if(audio!=null)_audio.synchronize(audio,model,time,Playing(owner));var indices=Enumerable.Range(0,count).Select(i=>(Index:i,Depth:actor_depth(owner,actors[i].As<Resource>()))).OrderBy(pair=>pair.Depth).Select(pair=>pair.Index).ToArray();foreach(int i in indices){var clip=clips[i].As<Resource>();var runtime=runtime_for_clip(owner,clip.Get("id").AsString());if(runtime!=null)_clips.evaluate_clip(runtime,clip,time,new Settings());}
        ApplyRigActorGoals(owner);
        var bases=new Dictionary<string,Transform3D>();foreach(int i in indices){var runtime=runtime_for_clip(owner,clips[i].As<Resource>().Get("id").AsString());if(runtime==null)continue;var actor=runtime.Get("actor").As<Resource>();if(actor.Get("values").AsGodotDictionary().ContainsKey("model_rigid_bone"))bases[actor.Get("id").AsString()]=runtime.Call("remote_transform").AsTransform3D();if(runtime.HasMethod("apply_rig_attachment"))runtime.Call("apply_rig_attachment");}apply_remote_transforms(owner);apply_particle_wind(owner,time);var physics=Physics(owner);_physics.evaluate(physics,model,Runtimes(owner),time,240);foreach(int i in indices){var runtime=runtime_for_clip(owner,clips[i].As<Resource>().Get("id").AsString());if(runtime==null||physics.prototypes.Count==0||!runtime.HasMethod("apply_rig_attachment"))continue;string id=runtime.Get("actor").As<Resource>().Get("id").AsString();if(bases.TryGetValue(id,out var transform)){if(physics.display_states.GetValueOrDefault(id,new Settings()).AsGodotDictionary().GetValueOrDefault("initialized",false).AsBool())continue;runtime.Call("apply_remote_transform",transform,true,true,true);}runtime.Call("apply_rig_attachment");}UpdateFogExclusions((ActorTimelineEditor)owner);if(!owner.Get("exporting").AsBool()){sync_particle_seeks(owner);var camera=owner.GetNodeOrNull<Camera3D>("../../../../World/SubViewport/Freecam/Head/Camera3D");if(camera!=null&&!camera.IsCurrent())camera.MakeCurrent();}update_camera_overlays(owner);
    }
    private void UpdateFogExclusions(ActorTimelineEditor owner)
    {
        foreach (var clip in owner.model.clips)
        {
            if (runtime_for_clip(owner, clip.id) is not BasicActorRuntime { active: true, content: FogVolume fog } runtime) continue;
            if (fog.HasMeta("kiwi_exclusion_target"))
            {
                string id = fog.GetMeta("kiwi_exclusion_target").AsString();
                var source = id.Length > 0 ? owner.model.clip_for_actor_id(id) : null;
                FogActorOperations.UpdateExclusion(runtime, source == null ? null : runtime_for_clip(owner, source.id) as ActorRuntime);
            }
            if (fog.HasMeta("kiwi_boundary_actor"))
            {
                string id = fog.GetMeta("kiwi_boundary_actor").AsString();
                var source = id.Length > 0 ? owner.model.clip_for_actor_id(id) : null;
                FogActorOperations.UpdateActorBoundary(runtime, source == null ? null : runtime_for_clip(owner, source.id) as ActorRuntime);
            }
        }
    }

    public void update_camera_overlays(Control owner){var actors=Actors(owner);var clips=Clips(owner);for(int i=0;i<Math.Min(actors.Count,clips.Count);i++){if(actors[i].As<Resource>().Get("type_id").AsString()!="camera_3d")continue;var runtime=runtime_for_clip(owner,clips[i].As<Resource>().Get("id").AsString());if(runtime!=null&&runtime.HasMethod("update_camera_overlay"))runtime.Call("update_camera_overlay");}}
    private static void apply_particle_wind(Control owner, double time)
    {
        using var runtimes = Runtimes(owner);
        EnvironmentActorRuntime? environment = null;
        bool found = false;
        foreach (var value in runtimes.Values)
        {
            if (value.AsGodotObject() is not ActorRuntime { active: true } runtime || runtime.ParticleEmitters is not { } emitters ||
                !emitters.UsesWind()) continue;
            if (!found)
            {
                found = true;
                foreach (var candidate in runtimes.Values)
                    if (candidate.AsGodotObject() is EnvironmentActorRuntime { active: true } activeEnvironment)
                    { environment = activeEnvironment; break; }
            }
            var wind = Vector3.Zero;
            if (environment != null)
            {
                using var weather = environment.environment_at(runtime.GlobalPosition, time);
                if (weather.TryGetValue("wind_velocity", out var vector))
                    wind = environment.GlobalBasis.Orthonormalized() * vector.AsVector3();
            }
            emitters.ApplyWind(wind);
        }
    }
    internal static IReadOnlyList<ParticleCueGraph.SceneCue> DestructionCues(Settings states, ActorClip clip, double time,
        ParticleCueGraph.Source source, ParticleCueGraph.SceneQuery? query = null)
    {
        if (string.IsNullOrEmpty(source.Actor) || !states.TryGetValue(source.Actor, out var state) || state.VariantType != Variant.Type.Dictionary)
            return Array.Empty<ParticleCueGraph.SceneCue>();
        using var actor = state.AsGodotDictionary();
        if (!actor.TryGetValue("destruction_events", out var records) || records.VariantType != Variant.Type.Array)
            return Array.Empty<ParticleCueGraph.SceneCue>();
        using var events = records.AsGodotArray();
        return DestructionCuesFromEvents(events, clip, time, source, query);
    }

    private static IReadOnlyList<ParticleCueGraph.SceneCue> DestructionCuesFromEvents(IEnumerable<Variant> events,
        ActorClip clip, double time, ParticleCueGraph.Source source, ParticleCueGraph.SceneQuery? query)
    {
        if (!double.IsFinite(time) || !double.IsFinite(clip.start_time) || !double.IsFinite(clip.duration) ||
            clip.duration <= 0 || !double.IsFinite(clip.start_time + clip.duration) || !double.IsFinite(clip.source_offset) ||
            !double.IsFinite(clip.playback_speed) || clip.playback_speed == 0 ||
            query is { } invalid && (double.IsNaN(invalid.Earliest) || double.IsNaN(invalid.Latest) || invalid.Earliest > invalid.Latest))
            return Array.Empty<ParticleCueGraph.SceneCue>();
        var cues = new List<ParticleCueGraph.SceneCue>();
        foreach (var raw in events)
        {
            if (raw.VariantType != Variant.Type.Dictionary) continue;
            using var entry = raw.AsGodotDictionary();
            var eventTime = entry.GetValueOrDefault("time", default(Variant));
            var eventPoint = entry.GetValueOrDefault("point", default(Variant));
            var eventEnergy = entry.GetValueOrDefault("energy", 0.0);
            if (eventTime.VariantType is not (Variant.Type.Float or Variant.Type.Int) ||
                eventPoint.VariantType != Variant.Type.Vector3 ||
                eventEnergy.VariantType is not (Variant.Type.Float or Variant.Type.Int)) continue;
            double at = eventTime.AsDouble();
            var point = eventPoint.AsVector3();
            double energy = eventEnergy.AsDouble();
            if (!double.IsFinite(at) || at < clip.start_time || at >= clip.start_time+clip.duration ||
                (clip.playback_speed > 0 ? at > time : at < time) || !point.IsFinite() ||
                !source.Accepts(energy) ||
                !string.IsNullOrEmpty(source.Kind) && entry.GetValueOrDefault("type", "").AsString() != source.Kind)
                continue;
            double local = clip.local_time(at);
            if (!double.IsFinite(local)) continue;
            if (query is { } range && (local < range.Earliest - 1e-9 || local > range.Latest + 1e-9)) continue;
            var recordedVelocity = entry.GetValueOrDefault("velocity", default(Variant));
            Vector3? velocity = recordedVelocity.VariantType == Variant.Type.Vector3 &&
                recordedVelocity.AsVector3().IsFinite() ? recordedVelocity.AsVector3() : null;
            double? speed = velocity?.Length();
            if (source.Speed is { } filter && !filter.Accepts(speed)) continue;
            var info = new ParticleCueGraph.SceneEventInfo(entry.GetValueOrDefault("id", "").AsString(),
                entry.GetValueOrDefault("source_actor", source.Actor).AsString(),
                entry.GetValueOrDefault("fragment", "").AsString(), entry.GetValueOrDefault("type", "").AsString(),
                entry.TryGetValue("seed", out var seed) && seed.VariantType == Variant.Type.Int ? seed.AsInt64() : null,
                ParticleCueGraph.SceneMaterial.FromRecord(entry));
            var cue = new ParticleCueGraph.SceneCue(local, point, energy,
                Direction(entry.GetValueOrDefault("normal", default(Variant))),
                Direction(recordedVelocity), speed, velocity, info);
            if (!source.Accepts(cue)) continue;
            if (query is not { LatestOnly: true } || cues.Count == 0) cues.Add(cue);
            else if (local > cues[0].Time) cues[0] = cue;
        }
        return cues;

        static Vector3? Direction(Variant value)
        {
            if (value.VariantType != Variant.Type.Vector3) return null;
            var direction = value.AsVector3();
            return direction.IsFinite() && direction.LengthSquared() > 1e-10f ? direction.Normalized() : null;
        }
    }

    internal static void SyncEmitterEvents(ActorTimelineEditor? editor, ActorRuntime? runtime,
        ActorClip clip, double time, Settings physics, bool playing)
    {
        if (runtime is not { active: true, ParticleEmitters: { } effect }) return;
        double local = Math.Max(0, clip.local_time(time));
        effect.ApplySceneCues(local, query => ResolveParticleCue(editor, runtime, clip, time, physics, query),
            editor == null ? null : id => editor.model.clip_for_actor_id(id) is { } target
                ? editor._runtime_for_clip(target.id) as ActorRuntime
                : null);
        Transform3D AuthoredPose(double localAt)
        {
            if (editor == null || !double.IsFinite(clip.playback_speed) || Math.Abs(clip.playback_speed) < 1e-9)
                return runtime.GlobalTransform;
            double sceneAt = clip.start_time + (localAt - clip.source_offset) / clip.playback_speed;
            return double.IsFinite(sceneAt) ? editor.physics.animated_world(clip.actor_id, sceneAt, false) : runtime.GlobalTransform;
        }
        Transform3D LinkedPose(string actorId, double localAt)
        {
            if (editor == null || !double.IsFinite(clip.playback_speed) || Math.Abs(clip.playback_speed) < 1e-9)
                return runtime.GlobalTransform;
            double sceneAt = clip.start_time + (localAt - clip.source_offset) / clip.playback_speed;
            return double.IsFinite(sceneAt) ? editor.physics.animated_world(actorId, sceneAt, false) : runtime.GlobalTransform;
        }
        bool baking = editor?.HasMeta(ParticleCpuBake.BakingMarker) == true;
        using var state = physics.GetValueOrDefault(clip.actor_id, new Settings()).AsGodotDictionary();
        using var historical = state.GetValueOrDefault(ParticleHistoricalSimulation.StateKey, new Settings()).AsGodotDictionary();
        effect.Seek(local, playing && NativeParticlePlayback(clip), world: editor?.physics.world,
            authoredPose: editor == null ? null : AuthoredPose,
            poseRevision: editor == null ? 0 : unchecked((long)editor.model.history.GetVersion()),
            sceneTime: time,
            dependency: editor != null && effect.HasCpuBake() && !baking ? () => ParticleCpuBakeDependencies.Current(editor) : null,
            ignoreBake: baking,
            sceneColliders: editor != null && effect.HasCpuCollisions() ? ParticleSceneColliders.Capture(editor) : null,
            linkedPose: editor == null ? null : LinkedPose, historical: historical);
    }

    internal static IReadOnlyList<ParticleCueGraph.SceneCue> ResolveParticleCue(ActorTimelineEditor? editor,
        ActorRuntime runtime, ActorClip clip, double time, Settings physics, ParticleCueGraph.SceneQuery query) =>
        query.Source.Kind switch
        {
            "timeline_marker" => TimelineMarkerCue(editor?.model, clip, query,
                at => editor!.physics.animated_world(clip.actor_id, at, true).Origin),
            "lightning" or "weather_override_key" or "rain_override_key" or "wind_override_key" => EnvironmentCues(editor, runtime, clip, query),
            "clip_start" or "clip_end" or "keyframe_pulse" or "any_keyframe" => editor?.model.clip_for_actor_id(query.Source.Actor) is { } source
                ? TimelineCues(editor.model.actor_for_id(source.actor_id), source, clip, query,
                    at => editor.physics.animated_world(source.actor_id, at, true))
                : [],
            _ => DestructionCuesWithBake(editor, physics, clip, time, query)
        };

    private static IReadOnlyList<ParticleCueGraph.SceneCue> DestructionCuesWithBake(ActorTimelineEditor? editor,
        Settings physics, ActorClip effect, double time, ParticleCueGraph.SceneQuery query)
    {
        var live = DestructionCues(physics, effect, time, query.Source, query);
        if (!double.IsFinite(effect.playback_speed) || effect.playback_speed >= 0 ||
            editor?.model.actor_for_id(query.Source.Actor) is not { } actor) return live;
        using var settings = new PhysicsSettingsOperations();
        using var config = settings.authored(actor);
        if (config.GetValueOrDefault("mode", 0).AsInt32() != 4 ||
            config.GetValueOrDefault("bake", default(Variant)).VariantType != Variant.Type.Dictionary) return live;
        using var bake = config["bake"].AsGodotDictionary();
        if (bake.GetValueOrDefault("portable", false).AsBool())
            return PortableDestructionCues(editor, actor, bake, effect, time, query, live);
        double last = Math.Min(Math.BitDecrement(effect.start_time + effect.duration), bake.GetValueOrDefault("to", double.NegativeInfinity).AsDouble());
        if (double.IsFinite(query.Earliest))
        {
            double queryEnd = effect.start_time + (query.Earliest - effect.source_offset) / effect.playback_speed;
            if (double.IsFinite(queryEnd)) last = Math.Min(last, queryEnd + 1e-9);
        }
        double first = bake.GetValueOrDefault("from", double.PositiveInfinity).AsDouble();
        if (!double.IsFinite(first) || !double.IsFinite(last) || last < first || last < time) return live;
        if (bake.GetValueOrDefault("signature", "").AsString() != editor.physics.signature) return live;
        if (bake.GetValueOrDefault("event_history", default(Variant)) is var index && index.VariantType == Variant.Type.Dictionary)
        {
            using var history = index.AsGodotDictionary();
            var indexed = DestructionCuesFromEvents(history.Values, effect, time, query.Source, query);
            var combined = live.Concat(indexed).DistinctBy(cue => (cue.Info?.Id, cue.Time, cue.Point))
                .OrderBy(cue => cue.Time).ToArray();
            return query.LatestOnly && combined.Length > 0 ? [combined[^1]] : combined;
        }
        Settings frame;
        if (bake.GetValueOrDefault("frames", default(Variant)) is var packed && packed.VariantType == Variant.Type.Array)
        {
            using var frames = packed.AsGodotArray();
            double rate = bake.GetValueOrDefault("rate", 0.0).AsDouble();
            if (frames.Count == 0 || !double.IsFinite(rate) || rate <= 0) return live;
            int frameIndex = (int)Math.Floor(Math.Clamp((last - first) * rate, 0, frames.Count - 1));
            if (frames[frameIndex].VariantType != Variant.Type.Dictionary) return live;
            frame = frames[frameIndex].AsGodotDictionary();
        }
        else frame = editor.physics._baked(bake, last);
        using var ownedFrame = frame;
        if (frame.Count == 0) return live;
        using var sample = new Settings { [query.Source.Actor] = frame };
        var recorded = DestructionCues(sample, effect, time, query.Source, query);
        var merged = live.Concat(recorded).DistinctBy(cue => (cue.Info?.Id, cue.Time, cue.Point))
            .OrderBy(cue => cue.Time).ToArray();
        return query.LatestOnly && merged.Length > 0 ? [merged[^1]] : merged;
    }

    private static IReadOnlyList<ParticleCueGraph.SceneCue> PortableDestructionCues(ActorTimelineEditor editor,
        ActorData actor, Settings bake, ActorClip effect, double time, ParticleCueGraph.SceneQuery query,
        IReadOnlyList<ParticleCueGraph.SceneCue> live)
    {
        if (bake.GetValueOrDefault("portable_authored", "").AsString() != KiwiBakeEditing.portable_signature(actor) ||
            editor.model.clip_for_actor_id(actor.id) is not { } sourceClip || !double.IsFinite(sourceClip.playback_speed) || sourceClip.playback_speed == 0 ||
            bake.GetValueOrDefault("event_history", default(Variant)).VariantType != Variant.Type.Dictionary) return live;
        double originalStart = bake.GetValueOrDefault("source_start", 0.0).AsDouble();
        double originalOffset = bake.GetValueOrDefault("source_offset", 0.0).AsDouble();
        double originalSpeed = bake.GetValueOrDefault("source_speed", 1.0).AsDouble();
        if (!double.IsFinite(originalStart) || !double.IsFinite(originalOffset) || !double.IsFinite(originalSpeed) || originalSpeed == 0 ||
            !double.IsFinite(sourceClip.start_time) || !double.IsFinite(sourceClip.source_offset)) return live;
        using var history = bake["event_history"].AsGodotDictionary();
        using var ids = bake.GetValueOrDefault("portable_ids", new Settings()).AsGodotDictionary();
        string root = bake.GetValueOrDefault("portable_root", "").AsString();
        IEnumerable<Variant> MappedEvents()
        {
          foreach (var raw in history.Values)
          {
            if (raw.VariantType != Variant.Type.Dictionary) continue;
            using var original = raw.AsGodotDictionary();
            double sourceTime = original.GetValueOrDefault("time", double.NaN).AsDouble();
            if (!double.IsFinite(sourceTime)) continue;
            double at = sourceClip.start_time + ((sourceTime - originalStart) * originalSpeed + originalOffset - sourceClip.source_offset) / sourceClip.playback_speed;
            if (!double.IsFinite(at) || at < time || !effect.contains_time(at) || !sourceClip.contains_time(at)) continue;
            double local = effect.local_time(at);
            if (!double.IsFinite(local) || local < query.Earliest - 1e-9 || local > query.Latest + 1e-9) continue;
            var transform = root.Length == 0 ? Transform3D.Identity : editor.physics.animated_world(root, at, true);
            if (!transform.IsFinite() || Math.Abs(transform.Basis.Determinant()) < 1e-10f) continue;
            using var entry = original.Duplicate(true);
            entry["time"] = at;
            entry["source_actor"] = actor.id;
            if (entry.TryGetValue("fragment", out var fragment)) entry["fragment"] = KiwiBakeEditing.remap_id(fragment.AsString(), ids);
            if (entry.TryGetValue("point", out var point) && point.VariantType == Variant.Type.Vector3)
                entry["point"] = transform * point.AsVector3();
            if (entry.TryGetValue("normal", out var normal) && normal.VariantType == Variant.Type.Vector3)
                entry["normal"] = (transform.Basis.Inverse().Transposed() * normal.AsVector3()).Normalized();
            if (entry.TryGetValue("velocity", out var velocity) && velocity.VariantType == Variant.Type.Vector3)
            {
                double speedScale = sourceClip.playback_speed / originalSpeed;
                entry["velocity"] = transform.Basis * velocity.AsVector3() * (float)speedScale;
            }
            yield return entry;
          }
        }
        var recorded = DestructionCuesFromEvents(MappedEvents(), effect, time, query.Source, query);
        var combined = live.Concat(recorded).DistinctBy(cue => (cue.Info?.Id, cue.Time, cue.Point))
            .OrderBy(cue => cue.Time).ToArray();
        return query.LatestOnly && combined.Length > 0 ? [combined[^1]] : combined;
    }

    internal static IReadOnlyList<ParticleCueGraph.SceneCue> TimelineMarkerCue(ActorTimeline? model,
        ActorClip effect, ParticleCueGraph.SceneQuery query, Func<double, Vector3> position)
    {
        if (query.Source.Speed.HasValue || model?.FindMarker(query.Source.Actor) is not { } marker || model.MarkerTime(marker) is not { } sceneTime ||
            !double.IsFinite(sceneTime) || !double.IsFinite(effect.start_time) || !double.IsFinite(effect.duration) ||
            !double.IsFinite(effect.start_time + effect.duration) ||
            !double.IsFinite(effect.playback_speed) || !double.IsFinite(effect.source_offset) ||
            double.IsNaN(query.Earliest) || double.IsNaN(query.Latest) || query.Earliest > query.Latest ||
            !effect.contains_time(sceneTime) ||
            effect.playback_speed == 0 || !query.Source.Accepts(1)) return [];
        double local = effect.local_time(sceneTime);
        if (!double.IsFinite(local) || local < query.Earliest - 1e-9 || local > query.Latest + 1e-9) return [];
        var point = position(sceneTime);
        var info = new ParticleCueGraph.SceneEventInfo(marker.id, marker.id, "", "timeline_marker", null);
        return point.IsFinite() ? [new(local, point, 1, Info: info)] : [];
    }

    private static readonly string[] TriggerPulsePath = { "trigger_pulse" };

    internal static IReadOnlyList<ParticleCueGraph.SceneCue> TimelineCues(ActorData? actor, ActorClip source,
        ActorClip effect, ParticleCueGraph.SceneQuery query, Func<double, Transform3D> authoredPose)
    {
        if (query.Source.Speed.HasValue || !double.IsFinite(source.start_time) || !double.IsFinite(source.duration) ||
            !double.IsFinite(source.start_time + source.duration) || !double.IsFinite(effect.start_time) ||
            !double.IsFinite(effect.duration) || !double.IsFinite(effect.start_time + effect.duration) || !double.IsFinite(effect.playback_speed) ||
            !double.IsFinite(effect.source_offset) || double.IsNaN(query.Earliest) || double.IsNaN(query.Latest) ||
            query.Earliest > query.Latest || source.duration <= 0 || effect.duration <= 0 || effect.playback_speed == 0 || !query.Source.Accepts(1))
            return [];
        ParticleCueGraph.SceneCue? CueAt(double time, string eventId, bool end = false)
        {
            if (!double.IsFinite(time) || time < effect.start_time || time >= effect.start_time + effect.duration) return null;
            double local = effect.local_time(time);
            if (!double.IsFinite(local) || local < query.Earliest - 1e-9 || local > query.Latest + 1e-9) return null;
            var point = authoredPose(end ? Math.BitDecrement(time) : time).Origin;
            var info = new ParticleCueGraph.SceneEventInfo(eventId, source.actor_id, "", query.Source.Kind, null);
            return point.IsFinite() ? new ParticleCueGraph.SceneCue(local, point, 1, Info: info) : null;
        }
        if (query.Source.Kind == "any_keyframe")
        {
            if (!double.IsFinite(source.playback_speed) || !double.IsFinite(source.source_offset) || source.playback_speed == 0 || actor == null) return [];
            var cues = new List<ParticleCueGraph.SceneCue>();
            ParticleCueGraph.SceneCue? latest = null;
            string pathFilter = string.Join("/", (query.Source.PropertyPath ?? "").Split('/').Select(part => part.Trim()));
            double sceneA = effect.start_time + (query.Earliest - 1e-9 - effect.source_offset) / effect.playback_speed;
            double sceneB = effect.start_time + (query.Latest + 1e-9 - effect.source_offset) / effect.playback_speed;
            double sceneFirst = Math.Max(Math.Max(source.start_time, effect.start_time), Math.Min(sceneA, sceneB));
            double sceneLast = Math.Min(Math.Min(source.start_time + source.duration, effect.start_time + effect.duration), Math.Max(sceneA, sceneB));
            if (sceneLast < sceneFirst) return [];
            double sourceA = source.local_time(sceneFirst), sourceB = source.local_time(sceneLast);
            double firstKeyTime = Math.Min(sourceA, sourceB), lastKeyTime = Math.Max(sourceA, sourceB);
            foreach (var track in actor.animation_tracks)
            {
                string path = string.Join("/", track.path);
                if (pathFilter.Length > 0 && !path.Equals(pathFilter, StringComparison.OrdinalIgnoreCase)) continue;
                int low = 0, high = track.keys.Count;
                while (low < high)
                {
                    int middle = low + (high - low) / 2;
                    if (track.keys[middle].time < firstKeyTime) low = middle + 1;
                    else high = middle;
                }
                int first = low;
                high = track.keys.Count;
                while (low < high)
                {
                    int middle = low + (high - low) / 2;
                    if (track.keys[middle].time <= lastKeyTime) low = middle + 1;
                    else high = middle;
                }
                int end = low;
                bool descending = query.LatestOnly && (source.playback_speed > 0) == (effect.playback_speed > 0);
                for (int offset = 0; offset < end - first; offset++)
                {
                    var key = track.keys[descending ? end - 1 - offset : first + offset];
                    double at = source.start_time + (key.time - source.source_offset) / source.playback_speed;
                    if (!double.IsFinite(at) || !source.contains_time(at) || at < effect.start_time ||
                        at >= effect.start_time + effect.duration) continue;
                    double local = effect.local_time(at);
                    // The remaining keys are older in effect-local time. Keep
                    // visiting equal times so the stable event ID breaks ties.
                    if (query.LatestOnly && latest.HasValue && local < latest.Value.Time) break;
                    string eventId = source.id + ":" + key.id;
                    if (!double.IsFinite(local) || local < query.Earliest - 1e-9 || local > query.Latest + 1e-9 ||
                        query.LatestOnly && latest.HasValue && local == latest.Value.Time &&
                        string.CompareOrdinal(eventId, latest.Value.Info?.Id) <= 0) continue;
                    if (CueAt(at, eventId) is not { } sampledCue) continue;
                    sampledCue = sampledCue with { Payload = ParticleCueGraph.SceneEventPayload.From(key.value) };
                    if (query.LatestOnly)
                    {
                        latest = sampledCue;
                    }
                    else cues.Add(sampledCue);
                }
            }
            if (query.LatestOnly) return latest.HasValue ? [latest.Value] : [];
            cues.Sort((first, second) =>
            {
                int byTime = first.Time.CompareTo(second.Time);
                return byTime != 0 ? byTime : string.CompareOrdinal(first.Info?.Id, second.Info?.Id);
            });
            return cues;
        }
        if (query.Source.Kind == "keyframe_pulse")
        {
            if (!double.IsFinite(source.playback_speed) || !double.IsFinite(source.source_offset) || source.playback_speed == 0 || actor?.animation_track(TriggerPulsePath) is not { } track) return [];
            var cues = new List<ParticleCueGraph.SceneCue>();
            for (int offset = 0; offset < track.keys.Count; offset++)
            {
                // Start with the latest effect-local key for either playback direction.
                int index = (source.playback_speed > 0) == (effect.playback_speed > 0) ? track.keys.Count - 1 - offset : offset;
                var key = track.keys[index];
                if (key.value.VariantType != Variant.Type.Bool || !key.value.AsBool()) continue;
                double time = source.start_time + (key.time - source.source_offset) / source.playback_speed;
                if (source.contains_time(time) && CueAt(time, source.id + ":" + key.id) is { } pulse)
                {
                    cues.Add(pulse with { Payload = ParticleCueGraph.SceneEventPayload.From(key.value) });
                    if (query.LatestOnly) break;
                }
            }
            return cues;
        }
        bool ends = query.Source.Kind == "clip_end";
        double boundary = source.start_time + (ends ? source.duration : 0);
        return CueAt(boundary, source.id + ":" + query.Source.Kind, ends) is { } cue ? [cue] : [];
    }

    // Reversed, frozen, retimed and offset clips cannot use unmodified engine wall-clock playback.
    internal static bool NativeParticlePlayback(ActorClip clip) =>
        Math.Abs(clip.playback_speed - 1.0) < .000001 && Math.Abs(clip.source_offset) < .000001;

    public void sync_particle_seeks(Control owner)
    {
        var editor = (ActorTimelineEditor)owner;
        var clips = editor.model.clips;
        var states = editor._particle_seek_states;
        var physics = editor.physics.display_states;
        double time = Time(owner);
        bool playing = Playing(owner);
        foreach (var clip in clips)
        {
            string? type = editor.model.actor_for_id(clip.actor_id)?.type_id.ToString();
            if (type is not ("particles_2d" or "particles_3d")) continue;
            if (runtime_for_clip(owner, clip.id) is not ActorRuntime runtime) continue;
            double local = Math.Max(0, clip.local_time(time));
            SyncEmitterEvents(editor, runtime, clip, time, physics, playing);
            (Node? Particle, long Signature, bool Emitting) playback = runtime switch
            {
                ActorUIRuntime { particles_2d: { } two } ui => (two, ui._particle_settings_hash, two.Emitting),
                BasicActorRuntime { content: GpuParticles3D three } basic => (three, basic._particle_settings_hash, three.Emitting),
                _ => (null, -1, false)
            };
            var (particle, signature, emitting) = playback;
            if (particle == null) continue;
            if (!runtime.active || !emitting)
            {
                states.Remove(clip.id);
                continue;
            }
            if (playing && NativeParticlePlayback(clip))
            {
                particle.Set("speed_scale", 1.0);
                states.Remove(clip.id);
                continue;
            }
            long shaderRevision = runtime.ParticleShaderRevision;
            using var previous = states.GetValueOrDefault(clip.id, new Settings()).AsGodotDictionary();
            particle.Set("speed_scale", 0.0);
            if (previous.GetValueOrDefault("instance", -1L).AsInt64() == unchecked((long)particle.GetInstanceId()) &&
                Mathf.IsEqualApprox(previous.GetValueOrDefault("time", -1.0).AsDouble(), local) &&
                previous.GetValueOrDefault("settings", -1L).AsInt64() == signature &&
                previous.GetValueOrDefault("shader_revision", -1L).AsInt64() == shaderRevision) continue;
            ParticleTimelineReplay.Seek(particle, local);
            using var snapshot = new Settings
            {
                ["instance"] = particle.GetInstanceId(), ["time"] = local, ["settings"] = signature,
                ["shader_revision"] = shaderRevision
            };
            states[clip.id] = snapshot;
        }
    }
    public void apply_remote_transforms(Control owner){var actors=Actors(owner);var clips=Clips(owner);for(int i=0;i<Math.Min(actors.Count,clips.Count);i++){var remote=actors[i].As<Resource>();if(remote.Get("type_id").AsString()!="remote_transform"||!_clips.contains_time(clips[i].As<Resource>(),Time(owner)))continue;var target=_timeline.actor_for_id(Model(owner),_data.get_value(remote,"remote_actor","").AsString());if(target==null||target==remote)continue;var source=runtime_for_clip(owner,clips[i].As<Resource>().Get("id").AsString());var targetClip=_timeline.clip_for_actor_id(Model(owner),target.Get("id").AsString());var destination=targetClip!=null?runtime_for_clip(owner,targetClip.Get("id").AsString()):null;if(source==null||destination==null||!source.Call("supports_remote_transform").AsBool()||!destination.Call("supports_remote_transform").AsBool())continue;destination.Call("apply_remote_transform",source.Call("remote_transform"),_data.get_value(remote,"set_position",true),_data.get_value(remote,"set_rotation",true),_data.get_value(remote,"set_scale",true));}}
}
