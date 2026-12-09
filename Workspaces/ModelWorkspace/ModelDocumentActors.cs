using Godot;
using System;
using System.Linq;
using Settings=Godot.Collections.Dictionary;

public partial class ModelDocumentOperations
{
    private readonly GrowthActorOperations _growthActors=new();
    private readonly ModelModifiers _actorModifiers = new();
    private static bool ScriptType(GodotObject value,string path)
    {var script=value.GetScript().As<Script>();while(script!=null){if(script.ResourcePath==path||script.ResourcePath==LegacyResourceLoader.NativeScriptPath(path))return true;script=script.GetBaseScript();}return false;}
    private static string[] BoneIds(Godot.Collections.Array bones)
    {var result=new string[bones.Count];for(int index=0;index<result.Length;index++)result[index]=bones[index].AsGodotDictionary().GetValueOrDefault("id","").AsString();return result;}
    private static string[] MapBoneIds(string[] ids,string[] oldIds,string[] newIds)
    {
        var occurrences=new System.Collections.Generic.Dictionary<string,System.Collections.Generic.Queue<int>>(StringComparer.Ordinal);
        for(int index=0;index<oldIds.Length;index++)
        {if(!occurrences.TryGetValue(oldIds[index],out var queue))occurrences[oldIds[index]]=queue=new();queue.Enqueue(index);}
        var result=new string[ids.Length];
        for(int index=0;index<ids.Length;index++)
        {
            if(!occurrences.TryGetValue(ids[index],out var queue)||queue.Count==0)return Array.Empty<string>();
            result[index]=newIds[queue.Dequeue()];
        }
        return result;
    }
    private static string[] AllMappedBoneIds(string[] ids,string[] oldIds,string[] newIds)
    {
        var result=new System.Collections.Generic.List<string>();
        foreach(string id in ids)
            for(int index=0;index<oldIds.Length;index++)
                if(oldIds[index]==id&&!result.Contains(newIds[index],StringComparer.Ordinal))result.Add(newIds[index]);
        return result.ToArray();
    }
    private static bool ContainsOnlyKnownIds(string[] ids,string[] known)
    {var set=new System.Collections.Generic.HashSet<string>(known,StringComparer.Ordinal);return ids.All(set.Contains);}
    private static bool RemapCopiedBinding(Resource component,string[] oldIds,string[] newIds)
    {
        if(component.Get("binding").As<KiwiRigBinding>() is not { } binding||oldIds.Length!=newIds.Length)return false;
        if(!ContainsOnlyKnownIds(binding.locked_bones,oldIds)||
            binding.vertex_influence_locks.Values.Any(value=>value.VariantType!=Variant.Type.PackedStringArray||!ContainsOnlyKnownIds(value.AsStringArray(),oldIds))||
            binding.rigid_bone_id.Length>0&&!oldIds.Contains(binding.rigid_bone_id,StringComparer.Ordinal))return false;
        string[] mappedBoneIds=Array.Empty<string>();
        if(binding.bone_ids.Length>0)
        {
            mappedBoneIds=MapBoneIds(binding.bone_ids,oldIds,newIds);
            if(mappedBoneIds.Length==0)return false;
        }
        string[] mappedGlobalLocks=AllMappedBoneIds(binding.locked_bones,oldIds,newIds);
        var mappedVertexLocks=new Settings();
        foreach(var entry in binding.vertex_influence_locks)
        {
            if(entry.Key.VariantType!=Variant.Type.Vector2I||entry.Value.VariantType!=Variant.Type.PackedStringArray)return false;
            string[] mapped=AllMappedBoneIds(entry.Value.AsStringArray(),oldIds,newIds);
            // An empty per-vertex lock list means there are no local locks.
            // Older or externally edited bindings can retain such entries;
            // they must not prevent an otherwise valid rig from instancing.
            if(mapped.Length>0)mappedVertexLocks[entry.Key]=mapped;
        }
        string rigidBone=binding.rigid_bone_id;
        if(rigidBone.Length>0)
            for(int index=oldIds.Length-1;index>=0;index--)
                if(oldIds[index]==rigidBone){rigidBone=newIds[index];break;}
        if(mappedBoneIds.Length>0)binding.bone_ids=mappedBoneIds;
        binding.locked_bones=mappedGlobalLocks;
        binding.vertex_influence_locks=mappedVertexLocks;
        binding.rigid_bone_id=rigidBone;
        return true;
    }
    public Resource actor_scene(Resource document,RefCounted registry,string sourcePath)
    {
        prepare_growth(document);var scene=new ActorSceneData();if(validate(document).Length>0)return scene;
        string extension=sourcePath.GetExtension().ToLowerInvariant();var saved=extension is "tres" or "res"?KiwiModelSourceLink.load_resource(sourcePath):null;bool native=saved!=null&&ScriptType(saved,"res://Workspaces/ModelWorkspace/model_document.gd");
        var sourceRigIds=new System.Collections.Generic.Dictionary<string,string[]>(StringComparer.Ordinal);
        var sceneRigBones=new System.Collections.Generic.Dictionary<string,Godot.Collections.Array>(StringComparer.Ordinal);
        foreach(var item in Components(document))if(item.Get("is_skeleton").AsBool())
        {
            string id=Text(item,"id");var original=item.Get("bones").AsGodotArray();sourceRigIds[id]=BoneIds(original);
            sceneRigBones[id]=ActorRigBoneAddress.EnsureIds(original,id);
        }
        var actors=scene.Get("actors").AsGodotArray();var clips=scene.Get("clips").AsGodotArray();var visible=hierarchy_state(document,new Godot.Collections.Array<string>())["visible"].AsGodotDictionary();
        foreach(var item in Components(document))
        {
            bool skeleton=item.Get("is_skeleton").AsBool();var mesh=item.Get("mesh").As<Resource>();var definition=registry.Call("get_definition",new StringName(skeleton?"skeleton_rig":mesh!=null?"basic_mesh":"point_3d")).As<RefCounted>();if(definition==null)return new ActorSceneData();
            var actor=definition.Call("create_actor").As<Resource>();actor.Set("id",item.Get("id"));actor.Set("parent_id",item.Get("parent_id"));actor.Set("display_name",item.Get("title"));var values=actor.Get("values").AsGodotDictionary();values.Merge(transform_values(item.Get("transform").AsTransform3D()),true);var structural=item.Get("structural").AsGodotDictionary();values.Merge(structural.Duplicate(true),true);
            void Set(string key,Variant value)=>values[new StringName(key)]=value;
            Set("model_component_source",sourcePath);Set("model_component_id",item.Get("id"));Set("model_component_bind_transform",item.Get("transform"));Set("model_component_bind_parent",item.Get("parent_id"));Set("model_component_bind_structure",structural.Duplicate(true));actor.Set("show_timeline_children",true);actor.Set("link_timeline_children",true);
            var bones=sceneRigBones.TryGetValue(Text(item,"id"),out var stableBones)?stableBones:ActorRigBoneAddress.EnsureIds(item.Get("bones").AsGodotArray(),item.Get("id").AsString());
            if(skeleton)
            {
                Set("rig_bones",bones.Duplicate(true));var poses=new Settings();for(int i=0;i<bones.Count;i++){var bone=bones[i].AsGodotDictionary();poses[ActorRigBoneAddress.Key(bones,i)]=new Settings{["position"]=bone["position"],["rotation"]=bone["rotation"],["scale"]=bone["scale"]};}Set("bone_poses",poses);
            }
            if(mesh!=null)
            {
                Set("mesh_path",sourcePath);Set("model_component_source",sourcePath);Set("model_component_id",item.Get("id"));string skeletonId=Text(item,"skeleton_id");
                var shapeWeights=ModelBlendShapeValues.Snapshot(item);if(shapeWeights.Count>0)Set("model_shape_weights",shapeWeights);
                if(skeletonId.Length>0)
                {
                    Set("model_skeleton_actor",skeletonId);var armature=component(document,skeletonId);if(armature!=null){var rigBones=sceneRigBones.GetValueOrDefault(skeletonId,armature.Get("bones").AsGodotArray());Set("model_rig_bind_signature",_rig.bind_signature(rigBones));}
                }
                var binding=item.Get("binding").As<Resource>();
                if(binding!=null)
                {
                    bool rigid=Text(binding,"rigid_bone_id").Length>0;Set("model_skin_in_rig_space",!rigid);
                    if(rigid)
                    {
                        var armature=component(document,skeletonId);if(armature!=null)
                        {
                            var sourceBones=armature.Get("bones").AsGodotArray();
                            var sceneBones=sceneRigBones.GetValueOrDefault(skeletonId,sourceBones);
                            string[] sourceIds=sourceRigIds.GetValueOrDefault(skeletonId,BoneIds(sourceBones));
                            var sceneGlobals=_rig.globals(sceneBones,false);
                            // Rigid IDs resolve to the last duplicate in the
                            // source binding, matching RigBindingGeometry's
                            // ID lookup. Keep that array index, but derive the
                            // stored rest inverse from the repaired scene rig.
                            for(int i=sourceIds.Length-1;i>=0;i--)
                                if(sourceIds[i]==Text(binding,"rigid_bone_id")&&i<sceneBones.Count)
                                {Set("model_rigid_bone",i);Set("model_rigid_rest_inverse",sceneGlobals[i].AffineInverse());break;}
                        }
                    }
                }
                var growth=item.Get("growth").As<Resource>();
                bool fitted = ModelRetopologyFit.Active(item);
                if (!native || growth != null || fitted || skeletonId.Length>0)
                {
                    var copied=_components.copy_component(item,false);
                    if(copied.Get("binding").As<Resource>()!=null&&sourceRigIds.TryGetValue(skeletonId,out var oldIds)&&sceneRigBones.TryGetValue(skeletonId,out var rigBones)&&
                        !RemapCopiedBinding(copied,oldIds,BoneIds(rigBones)))return new ActorSceneData();
                    if(copied is KiwiModelComponent { binding: { rigid_bone_id.Length: 0 } softBinding } rigged &&
                        sceneRigBones.TryGetValue(skeletonId,out var boundBones))
                    {
                        // Scene actors carry an independent fallback for a
                        // missing or changed model file. Ensure that fallback
                        // includes derived skin resources even when the source
                        // document did not have its preview caches populated.
                        rigged.skin_mesh??=_bindings.render_mesh(softBinding,-1);
                        if(rigged.skin==null)
                        {
                            using var copiedRig=new KiwiModelComponent();
                            copiedRig.Set("bones",boundBones);
                            rigged.skin=_bindings.make_skin(softBinding,copiedRig);
                        }
                    }
                    Set("model_component_data",copied);
                }
                if (growth != null) _growthActors.initialize(actor, growth);
                if (fitted || !native && ModelModifiers.HasBoolean(item))
                {
                    var evaluated = _actorModifiers.EvaluateInDocument(item, Lookup(document));
                    if (!evaluated.HasMeta("boolean_error"))
                    {
                        var fallback = values[new StringName("model_component_data")].As<Resource>();
                        fallback.Set("surface_materials", ModelModifiers.Materials(item, evaluated));
                        fallback.Set("mesh", evaluated);
                        fallback.Get("modifiers").AsGodotArray().Clear();
                        fallback.Get("parameters").AsGodotDictionary().Remove(ModelRetopologyFit.Enabled);
                        evaluated.RemoveMeta("boolean_materials");
                    }
                }
            }
            if(!visible[Text(item,"id")].AsBool())Set("model_component_hidden",true);actors.Add(actor);var clip=ActorClip.create(actor,0.0,5.0);clip.Set("layer",clips.Count);clips.Add(clip);
        }
        return scene;
    }
}
