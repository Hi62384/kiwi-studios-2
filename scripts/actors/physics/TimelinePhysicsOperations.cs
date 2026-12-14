using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class TimelinePhysicsOperations:RefCounted
{
    private readonly PhysicsCollisionWorldOperations _collision=new();private readonly PhysicsGeometryOperations _geometry=new();private readonly ActorAnimationOperations _animation=new();private readonly ActorRuntimeOperations _clips=new();private readonly PhysicsSettingsOperations _settings=new();private readonly Expression _size=new();
    public TimelinePhysicsOperations(){_size.Parse("value.size()",new[]{"value"});}
    private static RefCounted? Model(KiwiTimelinePhysics owner)=>owner._model;private static Variant Get(Settings values,string key,Variant fallback=default)=>values.TryGetValue(key,out var value)?value:fallback;private static Settings Values(Resource actor)=>actor.Get("values").AsGodotDictionary();
    private static bool Derived(Node node,string path){var script=node.GetScript().As<Script>();while(script!=null){if(script.ResourcePath==path||script.ResourcePath==LegacyResourceLoader.NativeScriptPath(path))return true;script=script.GetBaseScript();}return false;}
    private int Count(Variant value)
    {
        if (value.VariantType == Variant.Type.Nil) return 0;
        if (value.VariantType == Variant.Type.Array) return value.AsGodotArray().Count;
        if (value.VariantType == Variant.Type.Dictionary) return value.AsGodotDictionary().Count;
        using var arguments = new GArray { value };
        return _size.Execute(arguments).AsInt32();
    }
    public bool is_baking(KiwiTimelinePhysics owner,string id)=>id==owner._baking_actor||owner._baking_actors.ContainsKey(id);
    public void cancel_bake(KiwiTimelinePhysics owner)=>owner.bake_cancelled=true;public void mark_dirty(KiwiTimelinePhysics owner)=>owner.dirty=true;
    public Node3D? runtime(KiwiTimelinePhysics owner,string actorId){var clip=FindClip(owner,actorId);var value=clip!=null?Get(owner._runtimes,clip.Get("id").AsString()):default;var runtime=value.AsGodotObject() as Node3D;return GodotObject.IsInstanceValid(runtime)?runtime:null;}
    public double local(KiwiTimelinePhysics owner,Resource actor,double time){var clip=FindClip(owner,actor.Get("id").AsString());return clip!=null?_clips.local_time(clip,time):time;}
    public void warn(KiwiTimelinePhysics owner,string message){var warnings=owner._warnings;if(!warnings.Contains(message))warnings.Add(message);}
    private static string Identity(string path)=>ProjectSettings.GlobalizePath(path).Replace('\\','/').SimplifyPath();
    public void invalidate_asset(KiwiTimelinePhysics owner,string path){var model=Model(owner);var prototypes=owner.prototypes;if(model==null||prototypes.Count==0)return;string identity=Identity(path);if(model is ActorTimeline timeline && FogObstacleAssetChanged(timeline,prototypes,identity)){owner.signature="";mark_dirty(owner);return;}foreach(var value in prototypes.Values){var actor=value.AsGodotDictionary()["actor"].As<Resource>();if(actor.Get("type_id").AsString()!="environment_asset")continue;string environmentPath=Get(Values(actor),"environment_path","").AsString();var environment=environmentPath.Length>0&&ResourceLoader.Exists(environmentPath)?ResourceLoader.Load(environmentPath):null;bool references=ActorDataOperations.ScriptIs(environment,"res://Workspaces/EnvironmentWorkspace/environment_document.gd")&&environment!.Call("references_asset",path).AsBool();if(Identity(environmentPath)==identity||references){owner.signature="";mark_dirty(owner);return;}}foreach(var value in prototypes.Values)foreach(var entry in value.AsGodotDictionary()["geometry"].AsGodotDictionary()["meshes"].AsGodotArray()){var item=entry.AsGodotDictionary();var actor=model.Call("actor_for_id",item["actor_id"].AsString()).As<Resource>();if(actor==null)continue;var source=Get(Values(actor),"mesh_path","");string sourcePath=source.VariantType==Variant.Type.Object&&source.AsGodotObject() is Resource resource?resource.ResourcePath:source.ToString();if(sourcePath.Length>0&&Identity(sourcePath)==identity){owner.signature="";mark_dirty(owner);return;}}}
    // Non-physics obstacle meshes are not in the collider geometry snapshot.
    // Asset saves must still discard checkpoints for fog that references them.
    private static bool FogObstacleAssetChanged(ActorTimeline model, Settings prototypes, string identity)
    {
        var roots = new HashSet<string>(StringComparer.Ordinal);
        foreach (var raw in prototypes.Values)
        {
            using var proto = raw.AsGodotDictionary();
            if (proto["actor"].AsGodotObject() is not ActorData fog || fog.type_id.ToString() != "fog_volume") continue;
            foreach (string slot in FogMotionDefinition.MeshObstacleSlots)
            {
                string id = fog.values.GetValueOrDefault(slot, "").AsString();
                if (id.Length > 0) roots.Add(id);
            }
            string boundary = fog.values.GetValueOrDefault("boundary_actor", "").AsString();
            if (boundary.Length > 0) roots.Add(boundary);
            string boundaryMesh = fog.values.GetValueOrDefault("boundary_mesh", "").AsString();
            if (boundaryMesh.Length > 0 && Identity(boundaryMesh) == identity) return true;
        }
        if (roots.Count == 0) return false;
        foreach (var meshActor in model.actors)
        {
            if (meshActor.type_id.ToString() != "basic_mesh") continue;
            var source = meshActor.values.GetValueOrDefault("mesh_path", default(Variant));
            string sourcePath = source.VariantType == Variant.Type.Object && source.AsGodotObject() is Resource resource
                ? resource.ResourcePath : source.VariantType is Variant.Type.String or Variant.Type.StringName ? source.AsString() : "";
            if (sourcePath.Length == 0 || Identity(sourcePath) != identity) continue;
            var seen = new HashSet<string>(StringComparer.Ordinal);
            ActorData? cursor = meshActor;
            while (cursor != null && seen.Add(cursor.id))
            {
                if (roots.Contains(cursor.id)) return true;
                cursor = model.actor_for_id(cursor.parent_id);
            }
        }
        return false;
    }
    public void restore_visuals(KiwiTimelinePhysics owner){owner.powder.SurfaceWear.RestoreVisuals();owner.destruction.hide();var prototypes=owner.prototypes;foreach(var id in prototypes.Keys){var node=runtime(owner,id.AsString());if(node!=null&&prototypes[id].AsGodotDictionary()["actor"].As<Resource>().Get("type_id").AsString()=="fog_volume")FogMotionRender.clear(node);}foreach(var id in prototypes.Keys){if(!prototypes[id].AsGodotDictionary().ContainsKey("growth"))continue;var node=runtime(owner,id.AsString());if(node==null)continue;foreach(var child in node.FindChildren("*","MeshInstance3D",true,false)){if(!Derived(child,"res://Workspaces/ModelWorkspace/growth/surface_growth_instance.gd"))continue;var data=child.Get("data").AsGodotObject();data.Get("motion_guides").AsGodotDictionary().Clear();data.Get("motion_weights").AsGodotDictionary().Clear();child.Call("update_growth");}}foreach(var value in prototypes.Values){var prototype=value.AsGodotDictionary();foreach(var item in prototype["geometry"].AsGodotDictionary()["meshes"].AsGodotArray()){var entry=item.AsGodotDictionary();var candidate=entry["node"].AsGodotObject();if(!GodotObject.IsInstanceValid(candidate)||candidate is not MeshInstance3D node)continue;if(node.Mesh!=null&&node.Mesh.GetMeta("kiwi_physics_mesh",false).AsBool()){node.Mesh=entry["original"].As<Mesh>();node.Skin=entry["skin"].As<Skin>();}if(node.GetMeta("kiwi_physics_hidden",false).AsBool()){node.Visible=entry["visible"].AsBool();node.RemoveMeta("kiwi_physics_hidden");}}var rope=Get(prototype,"rope_node").AsGodotObject();if(GodotObject.IsInstanceValid(rope)&&rope is Node3D visual)visual.Hide();}}
    public void dispose(KiwiTimelinePhysics owner,bool keepPrepared){restore_visuals(owner);foreach(var value in owner.prototypes.Values){var rope=Get(value.AsGodotDictionary(),"rope_node").AsGodotObject();if(GodotObject.IsInstanceValid(rope)&&rope is Node node)node.Free();}_historicalVfx.Clear();_historicalFog.Clear();owner.vfx.reset();owner.debris.reset();owner.structure.reset();owner.destruction.reset(keepPrepared);owner.world.reset();owner.fluid.reset();owner.powder.reset();foreach(var cache in new[]{owner.prototypes,owner.states,owner.checkpoints,owner.display_states,owner.base_display_states,owner._floor_states})cache.Clear();owner._floor_step=-1;owner._applied_time=double.NaN;owner.signature="";owner.dirty=true;owner.pending=false;owner.requested_time=double.NaN;}
    private static Variant PackedCopy(Variant value)=>value.VariantType switch{Variant.Type.PackedByteArray=>Variant.From(value.AsByteArray()),Variant.Type.PackedInt32Array=>Variant.From(value.AsInt32Array()),Variant.Type.PackedInt64Array=>Variant.From(value.AsInt64Array()),Variant.Type.PackedFloat32Array=>Variant.From(value.AsFloat32Array()),Variant.Type.PackedFloat64Array=>Variant.From(value.AsFloat64Array()),Variant.Type.PackedVector2Array=>Variant.From(value.AsVector2Array()),Variant.Type.PackedVector3Array=>Variant.From(value.AsVector3Array()),Variant.Type.PackedVector4Array=>Variant.From(value.AsVector4Array()),Variant.Type.PackedColorArray=>Variant.From(value.AsColorArray()),Variant.Type.PackedStringArray=>Variant.From(value.AsStringArray()),Variant.Type.Array=>Variant.From(value.AsGodotArray().Duplicate()),Variant.Type.Dictionary=>Variant.From(value.AsGodotDictionary().Duplicate()),_=>value};
    private void NormalizePowderOptional(Settings state)
    {
        if (!state.TryGetValue("powder_ids", out var ids)) return;
        int count = Count(ids);
        if (!state.TryGetValue("powder_phase", out var phase) || phase.VariantType != Variant.Type.PackedByteArray || Count(phase) != count)
        {
            var values = phase.VariantType == Variant.Type.PackedByteArray ? phase.AsByteArray() : Array.Empty<byte>();
            Array.Resize(ref values, count);
            state["powder_phase"] = values;
        }
        if (!state.TryGetValue("powder_settle", out var settle) || settle.VariantType != Variant.Type.PackedFloat32Array || Count(settle) != count)
        {
            var values = settle.VariantType == Variant.Type.PackedFloat32Array ? settle.AsFloat32Array() : Array.Empty<float>();
            Array.Resize(ref values, count);
            state["powder_settle"] = values;
        }
    }
    public Settings snapshot(Settings value){var result=value.Duplicate(true);var powder=KiwiPowderSource.Arrays;foreach(var item in result.Values){var state=item.AsGodotDictionary();if(state.ContainsKey("powder_ids")){foreach(string key in new[]{"powder_deposits","powder_cells","powder_supports"})if(!state.ContainsKey(key))state[key]=new Settings();if(!state.ContainsKey("powder_releases"))state["powder_releases"]=0;NormalizePowderOptional(state);}foreach(string key in new[]{"points","velocities","fluid_ids","fluid_masses","fluid_foam","fluid_density","fog_density","fog_heat","fog_velocity","fog_solid","fog_boundary_velocity","fog_pressure"})if(state.TryGetValue(key,out var data))state[key]=PackedCopy(data);foreach(var key in powder)if(state.TryGetValue(key,out var data))state[key]=PackedCopy(data);}return result;}
    public int depth(KiwiTimelinePhysics owner,string id){int depth=0;var seen=new HashSet<string>();var actor=FindActor(owner,id);while(actor!=null&&actor.Get("parent_id").AsString().Length>0&&seen.Add(actor.Get("id").AsString())){depth++;actor=FindActor(owner,actor.Get("parent_id").AsString());}return depth;}
    private long ParticleWaveHitBytes(Settings state)
    {
        long bytes = 0;
        foreach (string key in new[] { "fluid_wave_hits", "powder_wave_hits" })
        {
            if (!state.TryGetValue(key, out var value) || value.VariantType != Variant.Type.Dictionary) continue;
            using var waves = value.AsGodotDictionary();
            foreach (var wave in waves.Values)
            {
                if (wave.VariantType != Variant.Type.Dictionary) continue;
                using var entry = wave.AsGodotDictionary();
                bytes += 128L + Count(Get(entry, "ids", Array.Empty<int>())) * sizeof(int);
            }
        }
        return bytes;
    }
    public void cache(KiwiTimelinePhysics owner)
    {
        long step = owner.step;
        if (step % 30 != 0) return;
        var checkpoints = owner.checkpoints;
        var states = owner.states;
        long points = 0, bonds = 0, extraBytes = 0;
        foreach (var value in states.Values)
        {
            using var state = value.AsGodotDictionary();
            points += Count(state["points"]) + Count(state["bones"]);
            bonds += Count(Get(state, "powder_bonds", new Settings())) + Count(Get(Get(state, "structural", new Settings()).AsGodotDictionary(), "links", new Settings()));
            extraBytes += Count(Get(state, "destruction_events", new GArray())) * 2048L + Count(Get(state, "destruction_fragments", new GArray())) * 2048L +
                Count(Get(state, "debris_recent", new Settings())) * 128L + Count(Get(state, "fog_density", Array.Empty<float>())) * 40L + Count(Get(state, "fog_heat", Array.Empty<float>())) * 4L + ParticleWaveHitBytes(state) + ParticleHistoricalSimulation.StateBytes(state);
        }
        long estimate = Math.Max(1, owner.prototypes.Count * 512L + points * 128 + bonds * 512 + extraBytes);
        int limit = (int)Math.Min(96, Math.Max(1, 67108864 / estimate));
        if (checkpoints.ContainsKey(step))
        {
            if (limit == 1)
            {
                var earliest = checkpoints.Keys.OrderBy(value => value.AsInt64()).First();
                if (earliest.AsInt64() != step)
                {
                    foreach (var key in checkpoints.Keys.ToArray()) if (key.AsInt64() != earliest.AsInt64()) checkpoints.Remove(key);
                    return;
                }
            }
            while (checkpoints.Count > limit)
            {
                var keys = checkpoints.Keys.OrderBy(value => value.AsInt64()).ToArray();
                // Keep the initial checkpoint and the one being refreshed.
                var candidate = keys.Skip(1).FirstOrDefault(key => key.AsInt64() != step);
                if (candidate.VariantType == Variant.Type.Nil) break;
                checkpoints.Remove(candidate);
            }
            checkpoints[step] = snapshot(states);
            return;
        }
        // Preserve the initial checkpoint and evict old intermediate ones
        // before duplicating the current state, limiting transient RAM use.
        if (limit == 1 && checkpoints.Count > 0)
        {
            while (checkpoints.Count > 1)
            {
                var keys = checkpoints.Keys.OrderBy(value => value.AsInt64()).ToArray();
                checkpoints.Remove(keys[1]);
            }
            return;
        }
        while (checkpoints.Count >= limit)
        {
            var keys = checkpoints.Keys.OrderBy(value => value.AsInt64()).ToArray();
            checkpoints.Remove(keys[1]);
        }
        checkpoints[step] = snapshot(states);
    }
}
