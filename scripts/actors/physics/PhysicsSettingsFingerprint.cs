using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class PhysicsSettingsOperations
{

    private static HashSet<string> NameSet(GArray names){var result=new HashSet<string>();foreach(var value in names)result.Add(value.AsString());return result;}
    private static GArray FileStamps(string path)
    {
        string resolved = path.Trim();
        if (resolved.StartsWith("uid://", StringComparison.Ordinal))
        {
            long id = ResourceUid.TextToId(resolved);
            resolved = ResourceUid.HasId(id) ? ResourceUid.GetIdPath(id) : "";
        }
        else if (ProjectAssetReference.IsProjectRelative(resolved))
            resolved = ProjectAssetReference.Resolve(resolved, ProjectAssetReference.Root());

        ulong Stamp(string file) => !string.IsNullOrEmpty(file) && Godot.FileAccess.FileExists(file)
            ? Godot.FileAccess.GetModifiedTime(file) : 0;
        if (resolved.Length > 0) resolved = ProjectAssetReference.Normalize(resolved);
        return new GArray { resolved, Stamp(resolved), resolved.Length > 0 ? Stamp(resolved + ".import") : 0UL };
    }
    public string fingerprint(RefCounted model)
    {
        var fileStamps=new Dictionary<string,GArray>(OperatingSystem.IsWindows()?StringComparer.OrdinalIgnoreCase:StringComparer.Ordinal);GArray Stamps(string path){if(!fileStamps.TryGetValue(path,out var found))fileStamps[path]=found=FileStamps(path);return found;}var actors=model.Get("actors").AsGodotArray();var needed=new HashSet<string>();var queue=new Stack<string>();var geometryRoots=new HashSet<string>();var debrisVisual=NameSet(KiwiDebris.Visual);var damageVisual=NameSet(KiwiDestructionMaterial.Visual);var fluidAppearance=new HashSet<string>(KiwiFluidSettings.Appearance,StringComparer.Ordinal);var revisions=KiwiEnvironmentAssets.Revisions;var omittedValues=new HashSet<string>{"structure_overlay","structure_assembly","destruction_overrides","destruction_setup","destruction_setup_actions","destruction_vfx_offset","growth_overrides"};var interiors=new HashSet<string>{"destruction_interior","destruction_interior_color","destruction_preset"};var visualValues=new HashSet<string>{"material","color","text_settings","image_path","shader","uniforms","text","physics"};
        foreach(var item in actors){var actor=item.As<Resource>();bool enabled=configured(actor);if(enabled||actor is ActorData source&&TimelinePhysicsOperations.HasParticleWaveImpact(source))queue.Push(actor.Get("id").AsString());if(enabled&&Type(actor)=="powder")geometryRoots.Add(Get(Values(actor),"powder_mesh_actor","").AsString());if(enabled&&Type(actor)=="fluid"){geometryRoots.Add(Get(Values(actor),"fluid_mesh_actor","").AsString());geometryRoots.Add(Get(Values(actor),"fluid_emission_mesh","").AsString());}}
        // Explicit fog mesh links can point at a non-physical imported model
        // root. Its descendants are part of the physical obstacle geometry
        // even when the child actors have their own physics disabled.
        foreach (var item in actors)
        {
            if (item.AsGodotObject() is not ActorData fog || fog.type_id.ToString() != "fog_volume" || !configured(fog)) continue;
            foreach (string slot in FogMotionDefinition.MeshObstacleSlots)
            {
                string target = fog.values.GetValueOrDefault(slot, "").AsString();
                if (target.Length > 0) geometryRoots.Add(target);
            }
        }
        foreach (var item in actors)
            if (item.AsGodotObject() is ActorData effect)
                foreach (string source in TimelinePhysicsOperations.ParticleWaveSceneSources(effect).Concat(ParticleHistoricalSimulation.SceneSources(effect)))
                    queue.Push(source);
        // Wind is sampled from timeline environments during physics steps. Include the
        // sources when fingerprinting replay snapshots and bakes that depend on them.
        if (queue.Count > 0)
        {
            foreach (var item in actors)
                if (item.AsGodotObject() is ActorData environment && environment.type_id == "environment_asset")
                    queue.Push(environment.id);
        }
        void Characters(){foreach(var item in actors){var candidate=item.As<Resource>();if(Get(Values(candidate),"rig_bones",new GArray()).AsGodotArray().Count>0)queue.Push(candidate.Get("id").AsString());}}
        while(queue.Count>0){string id=queue.Pop();if(needed.Contains(id))continue;var actor=model.Call("actor_for_id",id).As<Resource>();if(actor==null)continue;needed.Add(id);var values=Values(actor);string type=Type(actor);if(actor is ActorData rig&&type=="skeleton_rig")foreach(string anchor in ActorRigChains.LinkedActors(rig))queue.Push(anchor);if(type=="fog_volume"){foreach(var dependency in FogMotionDefinition.dependencies((ActorData)actor))queue.Push(dependency);if(Get(values,"fog_character_proxies",true).AsBool())Characters();}string skeleton=Get(values,"model_skeleton_actor","").AsString();if(skeleton.Length>0)queue.Push(skeleton);foreach(string category in new[]{"powder","fluid"})if(type==category){queue.Push(Get(values,category+"_mesh_actor","").AsString());if(category=="fluid"){queue.Push(Get(values,"fluid_emission_mesh","").AsString());string receiver=Get(values,"fluid_absorb_actor","").AsString();if(receiver.Length>0)queue.Push(receiver);}if(Get(values,category+"_characters",true).AsBool())Characters();}foreach(var item in actors){var driver=item.As<Resource>();if(Type(driver)=="remote_transform"&&Get(Values(driver),"remote_actor","").AsString()==id)queue.Push(driver.Get("id").AsString());}string parentId=actor.Get("parent_id").AsString();if(parentId.Length>0)queue.Push(parentId);var settings=authored(actor);foreach(string key in new[]{"attachment","end_actor"})if(settings[key].AsString().Length>0)queue.Push(settings[key].AsString());foreach(var item in settings["pins"].AsGodotArray()){string target=Get(item.AsGodotDictionary(),"actor","").AsString();if(target.Length>0)queue.Push(target);}if(configured(actor)||geometryRoots.Contains(id))foreach(var item in actors){var candidate=item.As<Resource>();var parent=model.Call("actor_for_id",candidate.Get("parent_id")).As<Resource>();var seen=new HashSet<string>();while(parent!=null&&seen.Add(parent.Get("id").AsString())){if(parent.Get("id").AsString()==id){queue.Push(candidate.Get("id").AsString());break;}parent=model.Call("actor_for_id",parent.Get("parent_id")).As<Resource>();}}}
        var data=new GArray();foreach(var item in actors)
        {
            var actor=item.As<Resource>();if(!needed.Contains(actor.Get("id").AsString()))continue;string type=Type(actor);var source=Values(actor);var values=new Settings();var clip=model.Call("clip_for_actor_id",actor.Get("id")).As<Resource>();if(type is "basic_shape" or "basic_mesh"){var material=KiwiDestructionMaterial.resolve(source);if(material!=null)values["resolved_damage_material"]=KiwiDestructionMaterial.physical(material);}
            foreach(var entry in source){string key=entry.Key.AsString();if(type=="fog_volume"){if(FogMotionDefinition.physical_path(new[]{key}))values[key]=canonical(FogMotionDefinition.content(entry.Value));continue;}if(key=="shadow_casting"||key.StartsWith("growth_",StringComparison.Ordinal)||omittedValues.Contains(key)||debrisVisual.Contains(key)||interiors.Contains(key))continue;if(key is "destruction_material" or "destruction_region" or "destruction_region_2" or "destruction_region_3" or "destruction_region_4"){values[key]=KiwiDestructionMaterial.physical(entry.Value);continue;}if(type=="fluid"&&fluidAppearance.Contains(key)||type=="powder"&&!KiwiPowderMaterial.physical_path(new[]{key})||visualValues.Contains(key))continue;if(key==ParticleEmitterStack.Property&&entry.Value.VariantType==Variant.Type.Dictionary){using var clean=ParticleCpuBakeDependencies.WithoutBakes(entry.Value.AsGodotDictionary(),false);values[key]=canonical(clean);}else values[key]=canonical(entry.Value);if((entry.Value.VariantType is Variant.Type.String or Variant.Type.StringName)&&(key=="mesh_path"||key=="environment_path"||type=="fluid"&&key=="fluid_emission_mask")){string sourcePath=entry.Value.AsString();var stamps=Stamps(sourcePath);if(key=="mesh_path")values["mesh_modified"]=stamps;if(type=="fluid"&&key=="fluid_emission_mask")values["fluid_emission_mask_modified"]=stamps;if(key=="environment_path"){string resolved=stamps[0].AsString();values["environment_modified"]=new GArray{stamps[1],Get(revisions,sourcePath,0),Get(revisions,resolved.Length>0?ProjectAssetReference.Normalize(resolved):sourcePath,0)};}}}
            if (type == "fog_volume") values["fog_mesh_surface_motion_revision"] = 1;
            var config=authored(actor);if(config["mode"].AsInt32()==4)config["mode"]=Get(config["bake"].AsGodotDictionary(),"source_mode",1).AsInt32();config.Remove("bake");if(config["type"].AsInt32()!=4||config["cloth_air_pressure"].AsDouble()<=0&&config["cloth_air_velocity"].AsVector3()==Vector3.Zero){config.Remove("cloth_air_pressure");config.Remove("cloth_air_velocity");}if(config["type"].AsInt32()!=4||!config["collision"].AsBool()||!config["cloth_rigid_feedback"].AsBool())config.Remove("cloth_rigid_feedback");if(config["type"].AsInt32()!=5||!config["rope_self_collision"].AsBool())config.Remove("rope_self_collision");else config["rope_contact_solver_revision"]=2;if(config["type"].AsInt32()!=5||!config["collision"].AsBool()||!config["rope_segment_collision"].AsBool())config.Remove("rope_segment_collision");if(config["type"].AsInt32()!=4||!config["cloth_self_collision"].AsBool()||!config["cloth_surface_contacts"].AsBool())config.Remove("cloth_surface_contacts");if(config["type"].AsInt32()!=4||!config["cloth_self_collision"].AsBool()||!config["cloth_edge_contacts"].AsBool())config.Remove("cloth_edge_contacts");if(config["type"].AsInt32()!=4||!config["cloth_self_collision"].AsBool()){config.Remove("cloth_self_collision");config.Remove("cloth_thickness");}if(config["type"].AsInt32()!=8||!config["collision"].AsBool()||!config["growth_segment_collision"].AsBool())config.Remove("growth_segment_collision");if(config["type"].AsInt32()!=8||!config["growth_self_collision"].AsBool()){config.Remove("growth_self_collision");config.Remove("growth_contact_distance");}var tracks=new GArray();foreach(var trackValue in actor.Get("animation_tracks").AsGodotArray()){var track=trackValue.As<Resource>();var path=track.Get("path").AsStringArray();if(path.Length>0&&path[0]=="physics"&&(path.Length==1||path[1] is "type" or "rope_self_collision"))config["rope_contact_solver_revision"]=2;if(type=="fog_volume"&&!FogMotionDefinition.physical_path(path))continue;if(path.Length>0&&(path[0]=="shadow_casting"||path[0].StartsWith("growth_",StringComparison.Ordinal)||path[0] is "destruction_overrides" or "destruction_vfx_offset"||debrisVisual.Contains(path[0])||interiors.Contains(path[0])))continue;if(path.Length>1&&path[0]=="destruction_material"&&damageVisual.Contains(path[1]))continue;if(type=="fluid"&&path.Length>0&&fluidAppearance.Contains(path[0])||type=="powder"&&!KiwiPowderMaterial.physical_path(path))continue;if(path.Length==0||new[]{"material","color","text_settings","image_path","shader","uniforms","text"}.Contains(path[0]))continue;var keys=new GArray();foreach(var keyValue in track.Get("keys").AsGodotArray()){var key=keyValue.As<Resource>();var playbackKey = new GArray { key.Get("time"), canonical(key.Get("value")), key.Get("interpolation"),
                    key.Get("attenuation"), canonical(key.Get("value_curve")) };
                if (key.Get("interpolation").AsInt32()!=2 && key.Get("curve_template").AsString() == "Step" && key.Get("value_curve").VariantType == Variant.Type.Object && key.Get("value_curve").AsGodotObject() is Curve)
                    playbackKey.Add(key.Get("curve_adjustment"));
                if(path.Length==1&&(path[0]=="mesh_path"||path[0]=="environment_path"||type=="fluid"&&path[0]=="fluid_emission_mask")&&key.Get("value").VariantType is Variant.Type.String or Variant.Type.StringName){string assetPath=key.Get("value").AsString();var assetStamps=Stamps(assetPath);playbackKey.Add(assetStamps);if(path[0]=="environment_path"){string resolved=assetStamps[0].AsString();playbackKey.Add(new GArray{Get(revisions,assetPath,0),Get(revisions,resolved.Length>0?ProjectAssetReference.Normalize(resolved):assetPath,0)});}}keys.Add(playbackKey);}tracks.Add(new GArray{path,track.Get("component"),track.Get("component").AsInt32()>=0?canonical(track.Get("component_base")):default(Variant),keys});}
            var previews=new Settings();var previewSources=new Settings();foreach(var previewEntry in actor.Get("animation_previews").AsGodotDictionary()){var preview=previewEntry.Value.AsGodotDictionary();var path=preview["path"].AsStringArray();if(path.Length>0&&path[0]=="physics"&&(path.Length==1||path[1] is "type" or "rope_self_collision"))config["rope_contact_solver_revision"]=2;if(type=="fog_volume"){if(FogMotionDefinition.physical_path(path))previews[previewEntry.Key]=preview;continue;}if(path.Length==0)continue;string key=path[0];if(key is "destruction_overrides" or "destruction_vfx_offset"||key.StartsWith("growth_",StringComparison.Ordinal))continue;if(key.StartsWith("destruction_",StringComparison.Ordinal)&&!interiors.Contains(key)&&(path.Length<2||!damageVisual.Contains(path[1])))previews[previewEntry.Key]=preview;if(new[]{"physics","position","rotation","scale","bone_poses","mesh_path","model_shape_weights","environment_path"}.Contains(key)||type=="environment_asset"&&key.StartsWith("climate_",StringComparison.Ordinal)||type=="fluid"&&!fluidAppearance.Contains(key)||type=="powder"&&KiwiPowderMaterial.physical_path(path))previews[previewEntry.Key]=preview;if(key.StartsWith("structure_",StringComparison.Ordinal)&&key is not ("structure_overlay" or "structure_assembly"))previews[previewEntry.Key]=preview;if(key==ParticleEmitterStack.Property&&actor is ActorData vfx&&ParticleHistoricalSimulation.HasHistorical(vfx))previews[previewEntry.Key]=preview;if(path.Length==1&&(key=="mesh_path"||key=="environment_path"||type=="fluid"&&key=="fluid_emission_mask")&&preview.TryGetValue("value",out var previewValue)&&previewValue.VariantType is Variant.Type.String or Variant.Type.StringName){string previewPath=previewValue.AsString();var previewStamps=Stamps(previewPath);if(key=="environment_path"){string resolved=previewStamps[0].AsString();previewSources[previewEntry.Key]=new GArray{previewStamps,Get(revisions,previewPath,0),Get(revisions,resolved.Length>0?resolved:previewPath,0)};}else previewSources[previewEntry.Key]=previewStamps;}}
            data.Add(new GArray{actor.Get("id"),actor.Get("type_id"),actor.Get("parent_id"),values,config,tracks,canonical(previews),canonical(previewSources),clip!=null?new GArray{clip.Get("id"),clip.Get("actor_id"),clip.Get("start_time"),clip.Get("duration"),clip.Get("source_offset"),clip.Get("playback_speed")}:new GArray()});
        }
        if (model is ActorTimeline timeline && timeline.Markers.Count > 0)
        {
            var markers = new GArray();
            foreach (var (marker, time) in timeline.ActiveMarkers().OrderBy(entry => entry.Marker.id, StringComparer.Ordinal))
                markers.Add(new GArray { marker.id, time });
            data.Add(new GArray { "@timeline_markers", markers });
        }
        return GD.VarToStr(canonical(data)).Sha256Text();
    }
}
