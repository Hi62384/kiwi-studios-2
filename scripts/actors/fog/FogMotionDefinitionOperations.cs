using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;
public partial class FogMotionDefinitionOperations:RefCounted
{
    private readonly ActorPropertyOperations _properties=new();private readonly ActorDefinitionOperations _definitions=new();private readonly ActorAnimationOperations _animation=new();
    private GArray Rows(string name)=>name switch
    {
        "MOTION_ROWS" => FogMotionDefinition.MOTION_ROWS,
        "EMITTER_ROWS" => FogMotionDefinition.EMITTER_ROWS,
        "VELOCITY_ROWS" => FogMotionDefinition.VELOCITY_ROWS,
        "RESOLUTIONS" => FogMotionDefinition.RESOLUTIONS,
        _ => throw new ArgumentOutOfRangeException(nameof(name))
    };
    private Resource Property(Resource d,string key,string title,Variant value,bool keyed=false){var p=_properties.create(new StringName(key),title,value,keyed);d.Get("properties").AsGodotArray().Add(p);return p;}
    public void extend_actor(Resource d)
    {
        string type=d.Get("type_id").AsString();if(type is not ("fog_volume" or "global_fog")||_definitions.find_property(d,new StringName("fog_motion_mode"))!=null)return;bool global=type=="global_fog";var mode=Property(d,"fog_motion_mode","Movement",0);mode.Get("options").AsGodotDictionary().Merge(new Settings{["group"]="Motion & simulation",["choices"]=global?new GArray{"Static","Procedural"}:new GArray{"Static","Procedural","Simulated","Simulated + procedural detail"},["refresh_inspector"]=true,["no_keyframes"]=true});
        foreach(var item in Rows("MOTION_ROWS")){var row=item.AsGodotArray();string group=row[3].AsString();if(global&&group is not ("Wind" or "Turbulence" or "Procedural detail"))continue;var p=Property(d,row[0].AsString(),row[1].AsString(),row[2],true);var options=p.Get("options").AsGodotDictionary();options.Merge(row[4].AsGodotDictionary());options["group"]=group;options["visible_when"]=new Settings{["property"]="fog_motion_mode",["values"]=group is "Wind" or "Turbulence"?new GArray{1,2,3}:group=="Procedural detail"?new GArray{1,3}:new GArray{2,3}};}
        if (global) return;
        for (int index = 0; index < FogMotionDefinition.MeshObstacleSlots.Length; index++)
        {
            var meshObstacle = Property(d, FogMotionDefinition.MeshObstacleSlots[index],
                "Posed mesh obstacle " + (index + 1), "");
            meshObstacle.Get("options").AsGodotDictionary().Merge(new Settings
            {
                ["group"] = "Obstacles", ["actor_reference"] = true, ["actor_dimension"] = "3d",
                ["no_keyframes"] = true,
                ["tooltip"] = "Optional closed posed mesh or imported model group (up to 16 active child meshes). Replaces linked mesh collision proxies and rig capsules. Higher CPU cost; use simplified meshes. Local wake follows the occupancy bounds.",
                ["visible_when"] = new Settings { ["property"] = "fog_motion_mode", ["values"] = new GArray { 2, 3 } }
            });
        }
        var bakeSpeed = Property(d, "fog_bake_playback_speed", "Baked playback speed", 1.0, true);
        bakeSpeed.Get("options").AsGodotDictionary().Merge(new Settings
        {
            ["group"] = "Motion & simulation", ["min"] = 0.0, ["max"] = 8.0,
            ["tooltip"] = "Retimes an existing baked fog simulation without changing the source or rebaking.",
            ["visible_when"] = new Settings { ["property"] = "fog_motion_mode", ["values"] = new GArray { 2, 3 } }
        });
        var bakeOffset = Property(d, "fog_bake_time_offset", "Baked time offset (s)", 0.0, true);
        bakeOffset.Get("options").AsGodotDictionary().Merge(new Settings
        {
            ["group"] = "Motion & simulation", ["min"] = -86400.0, ["max"] = 86400.0,
            ["tooltip"] = "Offset the sampled time inside an existing bake; the first and last samples are held at its ends.",
            ["visible_when"] = new Settings { ["property"] = "fog_motion_mode", ["values"] = new GArray { 2, 3 } }
        });
        var sink = Property(d, "fog_dissipation_mask", "Dissipation mask", default);
        sink.Set("object_type", new StringName("fog_field"));
        sink.Get("options").AsGodotDictionary().Merge(new Settings
        {
            ["group"] = "Transport", ["no_keyframes"] = true,
            ["visible_when"] = new Settings { ["property"] = "fog_motion_mode", ["values"] = new GArray { 2, 3 } }
        });
        var environmentWind = Property(d, "fog_environment_wind", "Environment wind influence", 0.0, true);
        environmentWind.Get("options").AsGodotDictionary().Merge(new Settings
        {
            ["group"] = "Wind", ["min"] = 0.0, ["max"] = 8.0,
            ["visible_when"] = new Settings { ["property"] = "fog_motion_mode", ["values"] = new GArray { 2, 3 } }
        });
        var links=Property(d,"fog_motion_links","Source attachment remapping",new Settings());links.Get("options").AsGodotDictionary().Merge(new Settings{["hidden"]=true,["no_keyframes"]=true,["group"]="Motion & simulation"});
        AddStack(FogMotionDefinition.SourceSlots, FogMotionDefinition.AddSource, "Emission", "Emission source", "fog_emitter");
        AddStack(FogMotionDefinition.VelocitySlots, FogMotionDefinition.AddVelocity, "Velocity fields", "Velocity influence", "fog_velocity_field");
        Property(d,"fog_motion_status","Transport status",false).Get("options").AsGodotDictionary().Merge(new Settings{["group"]="Motion & simulation",["fog_motion_status"]=true,["no_keyframes"]=true});

        void AddStack(string[] slots, string action, string group, string title, string objectType)
        {
            using var visible = new Settings { ["property"] = "fog_motion_mode", ["values"] = new GArray { 2, 3 } };
            for (int index = 0; index < slots.Length; index++)
            {
                var property = Property(d, slots[index], title + " " + (index + 1), default);
                property.Set("object_type", new StringName(objectType));
                using var options = property.Get("options").AsGodotDictionary();
                options["group"] = group;
                options["visible_when"] = visible;
                options["fog_motion_slot"] = true;
                options["no_keyframes"] = true;
            }
            var add = Property(d, action, "Add " + title.ToLowerInvariant(), false);
            using var addOptions = add.Get("options").AsGodotDictionary();
            addOptions["group"] = group;
            addOptions["visible_when"] = visible;
            addOptions["no_keyframes"] = true;
        }
    }
    private Resource Definition(string type,string title){var d=new ActorObjectDefinition();d.Set("type_id",new StringName(type));d.Set("display_name",title);return d;}
    public Resource emitter_definition(){var d=Definition("fog_emitter","Fog Emission Source");add_rows(d,Rows("EMITTER_ROWS"));var p=Property(d,"mesh","Closed source mesh","");p.Get("options").AsGodotDictionary().Merge(new Settings{["file_picker"]=true,["extensions"]=new GArray{"tres","res","mesh"},["native_resource_types"]=new GArray{"Mesh"},["file_resource_mode"]="uneditable",["group"]="Source",["visible_when"]=new Settings{["property"]="shape",["values"]=new GArray{5}}});return d;}
    public Resource velocity_definition(){var d=Definition("fog_velocity_field","Fog Velocity Influence");add_rows(d,Rows("VELOCITY_ROWS"));return d;}
    public void add_rows(Resource d,GArray rows){foreach(var item in rows){var row=item.AsGodotArray();var p=Property(d,row[0].AsString(),row[1].AsString(),row[2],true);var options=p.Get("options").AsGodotDictionary();options.Merge(row[3].AsGodotDictionary());options["group"]=d.Get("type_id").AsString()=="fog_emitter"?"Source":"Influence";}}
    public int resolution(Settings values){int index=Math.Clamp(values.GetValueOrDefault("fog_quality",0).AsInt32(),0,4);return index==4?Math.Clamp(values.GetValueOrDefault("fog_resolution",16).AsInt32(),4,32):new[]{8,12,16,24}[index];}
    public bool physical_path(string[] path){if(path.Length==0)return false;string key=path[0];return key is "position" or "rotation" or "scale" or "volume_size" or "shape" or "boundary_mesh" or "boundary_actor" or "field" or "fog_motion_links"||key.StartsWith("fog_",StringComparison.Ordinal)&&key is not ("fog_presets" or "fog_motion_status" or "fog_bake_playback_speed" or "fog_bake_time_offset" or FogMotionDefinition.AddSource or FogMotionDefinition.AddVelocity);}
    public Variant content(Variant value,int depth)
    {
        if(depth>12)return "reference depth limit";if(value.VariantType==Variant.Type.Object&&value.AsGodotObject() is Resource resource){if(ActorDataOperations.ScriptIs(resource,"res://scripts/actors/core/actor_object_reference.gd")){var resolved=_animation.resolve_reference(resource);return content(resolved==null?default:Variant.From(resolved),depth+1);}if(ActorDataOperations.ScriptIs(resource,"res://scripts/actors/core/actor_object_data.gd")){var result=new Settings{["type"]=resource.Get("type_id")};foreach(var entry in resource.Get("values").AsGodotDictionary()){string key=entry.Key.AsString();if(key.StartsWith("brush_",StringComparison.Ordinal)||key is "paint_tool" or "paint_plane" or "paint_depth" or "paint_symmetry" or "quality" or "custom_size")continue;result[key]=content(entry.Value,depth+1);}return result;}}if(value.VariantType==Variant.Type.Dictionary){var result=new Settings();foreach(var entry in value.AsGodotDictionary())result[entry.Key]=content(entry.Value,depth+1);return result;}return value;
    }
    private Resource? Resolve(Variant value)=>value.VariantType==Variant.Type.Object&&value.AsGodotObject() is Resource r&&ActorDataOperations.ScriptIs(r,"res://scripts/actors/core/actor_object_reference.gd")?_animation.resolve_reference(r):null;
    public GArray dependencies(Resource actor)
    {
        var result = new GArray();
        using var values = actor.Get("values").AsGodotDictionary();
        using var links = values.GetValueOrDefault("fog_motion_links", new Settings()).AsGodotDictionary();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        string boundary = values.GetValueOrDefault("boundary_actor", "").AsString();
        if (boundary.Length > 0 && seen.Add(boundary)) result.Add(boundary);
        foreach (string slot in FogMotionDefinition.MeshObstacleSlots)
        {
            string target = values.GetValueOrDefault(slot, "").AsString();
            if (target.Length > 0 && seen.Add(target)) result.Add(target);
        }
        foreach (string attachment in Attachments(values))
        {
            string target = links.GetValueOrDefault(attachment, attachment).AsString();
            if (target.Length > 0 && seen.Add(target)) result.Add(target);
        }
        return result;
    }

    public void remap_actor(Resource actor, Settings ids, bool clearExternal)
    {
        if (actor.Get("type_id").AsString() != "fog_volume") return;
        using var values = actor.Get("values").AsGodotDictionary();
        foreach (string slot in new[] { "boundary_actor" }.Concat(FogMotionDefinition.MeshObstacleSlots))
        {
            if (!values.TryGetValue(slot, out var raw)) continue;
            string target = raw.AsString();
            values[slot] = ids.GetValueOrDefault(target, clearExternal ? "" : target);
        }
        using var original = values.GetValueOrDefault("fog_motion_links", new Settings()).AsGodotDictionary();
        using var links = original.Duplicate(false);
        foreach (string attachment in Attachments(values))
        {
            string target = original.GetValueOrDefault(attachment, attachment).AsString();
            links[attachment] = ids.GetValueOrDefault(target, clearExternal ? "" : target);
        }
        if (links.Count > 0) values["fog_motion_links"] = links;
    }

    private IEnumerable<string> Attachments(Settings values)
    {
        foreach (string slot in FogMotionDefinition.SourceSlots.Concat(FogMotionDefinition.VelocitySlots))
        {
            if (Resolve(values.GetValueOrDefault(slot, default(Variant))) is not { } resource) continue;
            using var options = resource.Get("values").AsGodotDictionary();
            string id = options.GetValueOrDefault("source_actor", "").AsString();
            if (id.Length > 0) yield return id;
        }
    }
}
