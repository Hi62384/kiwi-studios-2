using Godot;
using System;
using System.Linq;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class DestructionBridgeOperations:RefCounted
{
    private readonly ModelMeshOperations _meshes=new();private readonly DestructionGeometryOperations _geometry=new();private readonly PhysicsGeometryOperations _physicsGeometry=new();private readonly PhysicsCollisionWorldOperations _collision=new();private readonly PhysicsSettingsOperations _settings=new();private readonly ActorAnimationOperations _animation=new();private readonly DestructionAuthoringOperations _authoring=new();private readonly DestructionMaterialOperations _materials=new();private readonly ModelGeometryOperations _modelGeometry=new();private readonly DestructionDefinitionOperations _definition=new();
    private static Variant Get(Settings values,string key,Variant fallback=default)=>values.TryGetValue(key,out var value)?value:fallback;private static ActorData Actor(KiwiTimelinePhysics controller,string id)=>controller.prototypes[id].AsGodotDictionary()["actor"].As<ActorData>();private Settings Config(KiwiTimelinePhysics controller,string id,double time){var actor=Actor(controller,id);return _settings.sample(actor,controller._local(actor,time));}private Settings Values(KiwiTimelinePhysics controller,string id,double time){var actor=Actor(controller,id);return _animation.sampled_values(actor,controller._local(actor,time));}
    public void reset(KiwiDestructionBridge owner,bool keepPrepared){foreach(var value in owner.nodes.Values)foreach(var item in value.AsGodotArray()){var node=item.AsGodotObject() as Node;if(GodotObject.IsInstanceValid(node))node!.Free();}owner.nodes.Clear();owner.collider_keys.Clear();owner.interiors.Clear();owner.sources.Clear();if(!keepPrepared){owner.cache.Clear();owner.cache_bytes=0;}}
    public Settings source(KiwiDestructionBridge owner,KiwiTimelinePhysics controller,string id,Settings state)
        => SourceAt(owner,controller,id,state,null);

    private Settings SourceAt(KiwiDestructionBridge owner,KiwiTimelinePhysics controller,string id,Settings state,double? time)
    {
        var prototype=controller.prototypes[id].AsGodotDictionary();var runtime=controller._runtime(id);
        if(prototype["geometry"].AsGodotDictionary()["meshes"].AsGodotArray().Count==0&&runtime!=null)
            prototype["geometry"]=_physicsGeometry.capture(runtime,controller.prototypes);
        var captured=prototype["geometry"].AsGodotDictionary();
        var items=captured["meshes"].AsGodotArray();
        bool posed=items.Any(value=>Get(value.AsGodotDictionary(),"skin").AsGodotObject() is Skin);
        if(!posed&&owner.sources.ContainsKey(id))return owner.sources[id].AsGodotDictionary();
        using var sample=state.Duplicate();
        if(posed&&time.HasValue)
        {
            sample["initial_time"]=time.Value;
            sample["initial_pose"]=controller.animated_world(id,time.Value,true);
        }
        if(posed)
        {
            if(controller._model is not ActorTimeline model)return new Settings{["error"]="Skinned destruction requires the original armature in the scene."};
            foreach(var value in items)
            {
                var item=value.AsGodotDictionary();
                if(Get(item,"skin").AsGodotObject() is not Skin skin)continue;
                var actor=model.actor_for_id(item["actor_id"].AsString());
                var rig=actor==null?null:model.actor_for_id(Get(actor.values,"model_skeleton_actor","").AsString());
                if(rig==null||skin.GetBindCount()==0)
                    return new Settings{["error"]="Cannot sample the source skin. Keep its armature in the scene, or use a static posed copy."};
                var bones=Get(rig.values,"rig_bones",new GArray()).AsGodotArray();
                for(int bind=0;bind<skin.GetBindCount();bind++)
                {
                    int index=skin.GetBindBone(bind);string name=skin.GetBindName(bind).ToString();
                    if(name.Length>0? !bones.Any(b=>b.AsGodotDictionary()["name"].AsString()==name):index<0||index>=bones.Count)
                        return new Settings{["error"]="A skin bind is missing its bone. Repair the armature before fracture."};
                }
            }
        }
        var geometry=controller._simulation_geometry(id,sample,captured);
        var mesh=new KiwiModelMesh();var materials=new Godot.Collections.Array<Material>();
        foreach(var value in geometry["meshes"].AsGodotArray())
        {
            var item=value.AsGodotDictionary();var polygon=Get(item,"polygon");
            bool skinned=Get(item,"skin").AsGodotObject() is Skin;
            Resource native;
            if(!skinned&&polygon.AsGodotObject() is KiwiModelMesh editable)native=editable;
            else
            {
                using var render=new ArrayMesh();
                foreach(var surface in item["surfaces"].AsGodotArray())
                {
                    using var arrays=surface.AsGodotArray().Duplicate();
                    if(skinned)
                    {
                        // The shared solver has already evaluated positions from
                        // the skin. Recompute normals on the posed shape and
                        // detach weights only in the temporary fracture mesh.
                        arrays[(int)Mesh.ArrayType.Bones]=default(Variant);
                        arrays[(int)Mesh.ArrayType.Weights]=default(Variant);
                        arrays[(int)Mesh.ArrayType.Normal]=default(Variant);
                        arrays[(int)Mesh.ArrayType.Tangent]=default(Variant);
                    }
                    else if(arrays[(int)Mesh.ArrayType.Bones].VariantType!=Variant.Type.Nil&&arrays[(int)Mesh.ArrayType.Bones].AsInt32Array().Length>0)
                        return new Settings{["error"]="Mesh has skin weights without a compatible armature. Use a static posed copy."};
                    render.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays);
                }
                native=_meshes.from_mesh(render);
            }
            // The converter preserves UVs, imported corner colors and normals.
            _meshes.append_mesh(mesh,native,item["local"].AsTransform3D(),materials.Count);
            foreach(var material in item["materials"].AsGodotArray())materials.Add(material.As<Material>());
            if(mesh.vertices.Length>20000)return new Settings{["error"]="Source exceeds the 20,000-vertex destruction limit. Simplify or split its components."};
        }
        if(mesh.vertices.Length==0)return new Settings{["error"]="Source geometry is not ready. Retry after the actor has loaded."};
        var result=new Settings{["error"]="",["mesh"]=mesh,["materials"]=materials,["posed"]=posed};
        if(!posed)owner.sources[id]=result;
        return result;
    }
    public void synchronize(KiwiDestructionBridge owner,KiwiTimelinePhysics controller,double time){var keep=new Settings();var keys=owner.collider_keys;foreach(var id in controller.prototypes.Keys){var state=controller.states[id].AsGodotDictionary();foreach(var value in Get(state,"destruction_fragments",new GArray()).AsGodotArray())keep[value.AsGodotDictionary()["id"]]=true;if(state.ContainsKey("destruction_geometry"))sync_actor_world(owner,controller,id.AsString(),state,time);else if(keys.ContainsKey(id)){var config=Config(controller,id.AsString(),time);using var shape=_physicsGeometry.collider(controller.prototypes[id].AsGodotDictionary()["geometry"].AsGodotDictionary(),config);_collision.remove(controller.world,id.AsString());_collision.AddOwnedCollider(controller.world,id.AsString(),shape,config["layer"].AsInt32(),config["mask"].AsInt32());_collision.place(controller.world,id.AsString(),state["pose"].AsTransform3D(),config["collision"].AsBool()&&state["active"].AsBool());keys.Remove(id);}}foreach(var key in keys.Keys.ToArray())if(key.AsString().Contains(":fragment:",StringComparison.Ordinal)&&!keep.ContainsKey(key)){_collision.remove(controller.world,key.AsString());keys.Remove(key);}}
    public Settings prepare(KiwiDestructionBridge owner,KiwiTimelinePhysics controller,string id,Settings state,Settings values,Settings operations) => PrepareAt(owner,controller,id,state,values,operations,null);
    private Settings PrepareAt(KiwiDestructionBridge owner,KiwiTimelinePhysics controller,string id,Settings state,Settings values,Settings operations,double? time)
    {
        var data=SourceAt(owner,controller,id,state,time);if(data["error"].AsString().Length>0)return data;var seen=new Settings();foreach(var entry in operations){string operationId=entry.Key.AsString();var operation=entry.Value.AsGodotDictionary();if(!Get(operation,"enabled",true).AsBool())continue;foreach(var dependency in Get(operation,"depends_on",new GArray()).AsGodotArray())if(!seen.ContainsKey(dependency))return new Settings{["error"]="Operation "+operationId+" requires an earlier active operation "+dependency.AsString()+". Restore it or adjust the dependency/timing."};if(Get(operation,"enabled",true).AsBool())seen[entry.Key]=true;}int budget=Math.Clamp(Get(values,"debris_budget",96).AsInt32(),2,256);operations=_authoring.geometry_operations(operations);foreach(var value in operations.Values){var operation=value.AsGodotDictionary();if(Get(operation,"type",0).AsInt32() is 1 or 2)operation["pieces"]=Math.Min(Get(operation,"pieces",6).AsInt32(),budget);}var sourceMesh=data["mesh"].As<Resource>();
        // The effective operations above already include any piece-count clamp.
        // An otherwise unchanged capacity limit must not rename fragments or duplicate
        // their prepared meshes. Keep the legacy default-budget hash for existing IDs.
        const int identityBudget=96;
        using var identity=new GArray{sourceMesh.Get("vertices"),sourceMesh.Get("faces"),sourceMesh.Get("uv"),sourceMesh.Get("materials"),sourceMesh.Get("corner_normals"),sourceMesh.Get("corner_colors"),sourceMesh.Get("hard_edges"),sourceMesh.Get("smooth"),operations,identityBudget};
        long key=(long)GD.Hash(identity);
        var cache=owner.cache;
        if(cache.ContainsKey(key))
        {
            var cached=cache[key].AsGodotDictionary();
            if(cached["detached"].AsBool()&&cached["rows"].AsGodotArray().Count>budget)
                return BudgetFailure();
            var result=cached.Duplicate();result["materials"]=data["materials"];return result;
        }
        ulong started=Godot.Time.GetTicksUsec();var output=_geometry.evaluate(sourceMesh,operations,data["materials"].AsGodotArray().Count);owner.builds++;if(output["error"].AsString().Length>0)return output;bool detached=output["detached"].AsBool();if(Get(data,"posed",false).AsBool()&&!detached)return new Settings{["error"]="This operation would leave edited geometry attached to a live armature. Use a separating fracture or a static posed copy; source skinning was preserved."};var parts=output["parts"].AsGodotArray();if(detached&&parts.Count>budget)return BudgetFailure();var rows=new GArray();for(int i=0;i<parts.Count;i++){var mesh=parts[i].As<Resource>();var center=_geometry.CenterOfMass(mesh);var local=_meshes.copy_mesh(mesh);var vertices=local.Get("vertices").AsVector3Array();for(int j=0;j<vertices.Length;j++)vertices[j]-=center;local.Set("vertices",vertices);rows.Add(new Settings{["id"]=key+":"+i,["mesh"]=local,["center"]=center,["volume"]=_geometry.volume(local),["weight"]=Math.Max(1e-12,_geometry.mass_measure(local)),["source_surface"]=DestructionGeometryOperations.DominantSurface(local,data["materials"].AsGodotArray().Count)});}long bytes=0;foreach(var value in rows){var mesh=value.AsGodotDictionary()["mesh"].As<Resource>();bytes+=mesh.Get("vertices").AsVector3Array().Length*12L;foreach(var face in mesh.Get("faces").AsGodotArray())bytes+=face.AsInt32Array().Length*16L+64;}if(bytes>33554432)return new Settings{["error"]="Prepared destruction exceeds the 32 MiB geometry budget. Lower mesh/fracture resolution."};output=new Settings{["error"]="",["rows"]=rows,["materials"]=data["materials"],["detached"]=detached,["key"]=key,["bytes"]=bytes};long cacheBytes=owner.cache_bytes;while(cache.Count>0&&(cache.Count>=24||cacheBytes+bytes>33554432)){var oldest=cache.Keys.First();cacheBytes-=Get(cache[oldest].AsGodotDictionary(),"bytes",0).AsInt64();cache.Remove(oldest);}owner.cache_bytes=cacheBytes+bytes;cache[key]=output;owner.elapsed_usec=(long)(Godot.Time.GetTicksUsec()-started);return output;
    }
    private static Settings BudgetFailure()=>new Settings{["error"]="Fracture exceeds the actor's physical debris budget. Use fewer cuts/pieces or increase the budget; source geometry was preserved."};
    private int SurfaceAt(KiwiDestructionBridge owner,KiwiTimelinePhysics controller,string id,Settings state,Settings values,Vector3 point,double time){if(!_materials.has_surface_regions(values))return -1;var source=SourceAt(owner,controller,id,state,time);return source["error"].AsString().Length==0?DestructionGeometryOperations.NearestSurface(source["mesh"].As<Resource>(),point):-1;}
    public double mass(KiwiDestructionBridge owner,KiwiTimelinePhysics controller,string id,Settings state,Settings values,double fallback){if(!Get(values,"destruction_use_density",false).AsBool())return fallback;var material=_materials.resolve(values,Vector3.Zero);if(material==null)return fallback;var data=source(owner,controller,id,state);if(data["error"].AsString().Length>0)return fallback;return Math.Max(.0001,_geometry.volume(data["mesh"].As<Resource>())*Math.Abs(state["pose"].AsTransform3D().Basis.Determinant())*Get(material.Get("values").AsGodotDictionary(),"density",1000).AsDouble());}
    public void hide(KiwiDestructionBridge owner){foreach(var value in owner.nodes.Values)foreach(var item in value.AsGodotArray()){var node=item.AsGodotObject() as MeshInstance3D;if(GodotObject.IsInstanceValid(node))node!.Hide();}}
    private static readonly string[] DiscreteDestructionFields =
    {
        "destruction_geometry", "destruction_detached", "destruction_fragments",
        "destruction_damage", "destruction_damage_cells", "destruction_damage_serial",
        "destruction_applied", "destruction_failed", "destruction_sweeps",
        "destruction_impacts", "destruction_events", "destruction_error",
        "directed_impacts", "debris_recent"
    };

    public void interpolate(Settings result, Settings left, Settings right, double fraction)
    {
        // Live display starts from the ceiling snapshot; bake interpolation
        // starts from the floor snapshot. Select one coherent discrete state
        // in either case. Topology, damage history and event counters cannot
        // be interpolated or revealed before their fixed-step sample.
        bool atRight = fraction >= 1;
        var sample = atRight ? right : left;
        foreach (string key in DiscreteDestructionFields)
        {
            if (!sample.TryGetValue(key, out var value))
            {
                result.Remove(key);
                continue;
            }
            result[key] = value.VariantType switch
            {
                Variant.Type.Dictionary => Variant.From(value.AsGodotDictionary().Duplicate(true)),
                Variant.Type.Array => Variant.From(value.AsGodotArray().Duplicate(true)),
                _ => value
            };
        }

        // The selected fragment state is independent of solver checkpoints.
        // Interpolate only poses of matching surviving geometry. A fracture,
        // replacement mesh or changed fragment identity stays discrete.
        if (atRight || !double.IsFinite(fraction) || fraction <= 0 ||
            !Get(left, "destruction_detached", false).AsBool() ||
            !Get(right, "destruction_detached", false).AsBool() ||
            !left.ContainsKey("destruction_fragments") || !right.ContainsKey("destruction_fragments")) return;
        using var a = left["destruction_fragments"].AsGodotArray();
        using var b = right["destruction_fragments"].AsGodotArray();
        if (a.Count != b.Count || a.Count == 0) return;
        for (int index = 0; index < a.Count; index++)
        {
            using var previous = a[index].AsGodotDictionary();
            using var next = b[index].AsGodotDictionary();
            if (previous["id"].AsString() != next["id"].AsString() ||
                previous["mesh"].AsGodotObject() != next["mesh"].AsGodotObject()) return;
        }
        using var fragments = result["destruction_fragments"].AsGodotArray();
        for (int index = 0; index < a.Count; index++)
        {
            using var previous = a[index].AsGodotDictionary();
            using var next = b[index].AsGodotDictionary();
            using var displayed = fragments[index].AsGodotDictionary();
            displayed["pose"] = previous["pose"].AsTransform3D().InterpolateWith(
                next["pose"].AsTransform3D(), (float)Math.Clamp(fraction, 0, 1));
        }
    }
}
