using Godot;
using System;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;
public partial class DestructionBridgeOperations
{
    private NaturalMaterialEngineOperations? _natural;
    private Resource? Reference(Variant value)=>value.VariantType==Variant.Type.Object&&value.AsGodotObject() is Resource reference&&ActorDataOperations.ScriptIs(reference,"res://scripts/actors/core/actor_object_reference.gd")?_animation.resolve_reference(reference):null;
    private void AppendCollisionParts(GArray shapes,Resource mesh,Vector3 center,bool isStatic,int budget,Settings state)
    {
        if(_modelGeometry.convex(mesh))
        {
            shapes.Add(new Settings{["shape"]=new ConvexPolygonShape3D{Points=mesh.Get("vertices").AsVector3Array()},["offset"]=new Transform3D(Basis.Identity,center)});
            return;
        }
        if(isStatic)
        {
            using var render=_meshes.render_mesh(mesh,new Godot.Collections.Array<Material>());
            shapes.Add(new Settings{["shape"]=render.CreateTrimeshShape(),["offset"]=new Transform3D(Basis.Identity,center)});
            return;
        }
        var pieces=_geometry.CollisionPieces(mesh,budget,out bool approximate);
        foreach(var piece in pieces)
            shapes.Add(new Settings{["shape"]=new ConvexPolygonShape3D{Points=piece.Get("vertices").AsVector3Array()},["offset"]=new Transform3D(Basis.Identity,center)});
        if(approximate)state["destruction_error"]="Remaining concavities use bounded convex collision proxies.";
    }

    public void sync_actor_world(KiwiDestructionBridge owner,KiwiTimelinePhysics controller,string id,Settings state,double time)
    {
        if(!state.ContainsKey("destruction_geometry"))return;
        var config=Config(controller,id,time);var values=Values(controller,id,time);
        var world=controller.world;var keys=owner.collider_keys;
        int layer=config["layer"].AsInt32(),mask=config["mask"].AsInt32();
        bool active=config["collision"].AsBool()&&state["active"].AsBool();
        if(Get(state,"destruction_detached",false).AsBool())
        {
            _collision.place(world,id,state["pose"].AsTransform3D(),false);
            var rules=Get(values,"destruction_fragments",new Settings()).AsGodotDictionary();
            double small=Get(values,"debris_small_size",.08).AsDouble();
            foreach(var value in Get(state,"destruction_fragments",new GArray()).AsGodotArray())
            {
                var fragment=value.AsGodotDictionary();string fragmentId=fragment["id"].AsString();
                var mesh=fragment["mesh"].As<Resource>();
                // Stable fragment identity does not imply stable topology, especially
                // after a later deformation or restoring a baked checkpoint.
                long key=(long)GD.Hash(new GArray{unchecked((long)mesh.GetInstanceId()),small,layer,mask});
                if(!world.bodies.ContainsKey(fragmentId)||!keys.TryGetValue(fragmentId,out var previous)||previous.AsInt64()!=key)
                {
                    var bounds=_meshes.bounds(mesh);
                    if(bounds.Size.Length()<small)
                        _collision.AddOwnedShape(world,fragmentId,new SphereShape3D{Radius=Math.Max(.005f,bounds.Size.Length()*.5f)},new Transform3D(Basis.Identity,bounds.GetCenter()),layer,mask);
                    else if(Math.Min(bounds.Size.X,Math.Min(bounds.Size.Y,bounds.Size.Z))<.001f)
                        _collision.AddOwnedShape(world,fragmentId,new BoxShape3D{Size=bounds.Size.Max(Vector3.One*.005f)},new Transform3D(Basis.Identity,bounds.GetCenter()),layer,mask);
                    else if(_modelGeometry.convex(mesh))
                        _collision.AddOwnedShape(world,fragmentId,new ConvexPolygonShape3D{Points=mesh.Get("vertices").AsVector3Array()},Transform3D.Identity,layer,mask);
                    else
                    {
                        using var shapes=new GArray();
                        AppendCollisionParts(shapes,mesh,Vector3.Zero,false,6,state);
                        _collision.AddCompound(world,fragmentId,shapes,layer,mask,true);
                    }
                    keys[fragmentId]=key;
                }
                var rule=Get(rules,_authoring.fragment_key(id,fragmentId),new Settings()).AsGodotDictionary();
                _collision.place(world,fragmentId,fragment["pose"].AsTransform3D(),active&&Get(values,"debris_collision",true).AsBool()&&Get(rule,"collision",true).AsBool());
            }
        }
        else
        {
            var output=state["destruction_geometry"].AsGodotDictionary();
            bool isStatic=config["body_mode"].AsInt32()==1;
            long key=(long)GD.Hash(new GArray{output["key"],isStatic,layer,mask});
            if(!world.bodies.ContainsKey(id)||!keys.TryGetValue(id,out var previous)||previous.AsInt64()!=key)
            {
                using var shapes=new GArray();
                var rows=output["rows"].AsGodotArray();
                int perPiece=Math.Clamp(96/Math.Max(1,rows.Count),1,8);
                foreach(var value in rows)
                {
                    var row=value.AsGodotDictionary();
                    AppendCollisionParts(shapes,row["mesh"].As<Resource>(),row["center"].AsVector3(),isStatic,perPiece,state);
                }
                _collision.AddCompound(world,id,shapes,layer,mask,true);
                keys[id]=key;
            }
            _collision.place(world,id,state["pose"].AsTransform3D(),active);
        }
    }
    public void apply(KiwiDestructionBridge owner,KiwiTimelinePhysics controller,double time)
    {
        var nodes=owner.nodes;var interiors=owner.interiors;foreach(var idValue in controller.prototypes.Keys){string id=idValue.AsString();var state=Get(controller.display_states,id,new Settings()).AsGodotDictionary();if(!state.ContainsKey("destruction_geometry"))continue;var runtime=controller._runtime(id);if(runtime==null)continue;var output=state["destruction_geometry"].AsGodotDictionary();bool detached=Get(state,"destruction_detached",false).AsBool();var rows=detached?Get(state,"destruction_fragments",new GArray()).AsGodotArray():output["rows"].AsGodotArray();if(!nodes.ContainsKey(id))nodes[id]=new GArray();var list=nodes[id].AsGodotArray();while(list.Count<rows.Count){var node=new MeshInstance3D{Name="DamagePiece"+list.Count};runtime.AddChild(node);node.TopLevel=true;list.Add(node);}var values=Values(controller,id,time);var materials=new Godot.Collections.Array<Material>();var meshes=controller.prototypes[id].AsGodotDictionary()["geometry"].AsGodotDictionary()["meshes"].AsGodotArray();foreach(var value in meshes){var item=value.AsGodotDictionary();var source=item["node"].AsGodotObject() as MeshInstance3D;var surfaces=item["surfaces"].AsGodotArray();for(int surface=0;surface<surfaces.Count;surface++)materials.Add(GodotObject.IsInstanceValid(source)?source!.GetActiveMaterial(surface)!:item["materials"].AsGodotArray()[surface].As<Material>());}if(materials.Count==0)foreach(var value in output["materials"].AsGodotArray())materials.Add(value.As<Material>());var data=Reference(Get(values,"destruction_interior"));if(data==null){var damage=_materials.resolve(values,Vector3.Zero);if(damage!=null)data=Reference(Get(damage.Get("values").AsGodotDictionary(),"interior"));}long materialKey=(long)GD.Hash(new GArray{Get(values,"destruction_interior_color"),data!=null?data.Get("values"):new Settings()});if(!interiors.ContainsKey(id)||interiors[id].AsGodotDictionary()["key"].AsInt64()!=materialKey){var inside=new StandardMaterial3D{AlbedoColor=Get(values,"destruction_interior_color",new Color(.24f,.19f,.13f)).AsColor(),Roughness=.8f};Material interior=inside;if(data!=null){var properties=data.Get("values").AsGodotDictionary();switch(data.Get("type_id").AsString()){case "shader_material":var candidate=runtime.Call("_create_shader_material",data).As<ShaderMaterial>();if(candidate.Shader!=null&&candidate.Shader.GetMode()==Shader.Mode.Spatial)interior=candidate;else controller._warn("Destruction interiors require a spatial shader; using the interior color instead.");break;case "natural_material":interior=(_natural??=new NaturalMaterialEngineOperations()).create_spatial_material(Get(properties,"material_settings",new Settings()).AsGodotDictionary());break;default:inside.AlbedoColor=Get(properties,"tint",inside.AlbedoColor).AsColor();inside.Roughness=Get(properties,"roughness",.8).AsSingle();inside.AlbedoTexture=runtime.Call("_texture_for_value",Get(properties,"albedo_map")).As<Texture2D>();break;}}interiors[id]=new Settings{["key"]=materialKey,["material"]=interior};}materials.Add(interiors[id].AsGodotDictionary()["material"].As<Material>());for(int i=0;i<list.Count;i++){var node=list[i].As<MeshInstance3D>();node.Visible=i<rows.Count&&runtime.active;if(i>=rows.Count)continue;var row=rows[i].AsGodotDictionary();long signature=(long)GD.Hash(new GArray{row["mesh"],materials});if(node.GetMeta("damage_mesh_key",-1).AsInt64()!=signature){node.Mesh=_meshes.render_mesh(row["mesh"].As<Resource>(),materials);node.SetMeta("damage_mesh_key",signature);}node.GlobalTransform=detached?row["pose"].AsTransform3D():state["pose"].AsTransform3D()*new Transform3D(Basis.Identity,row["center"].AsVector3());}foreach(var value in meshes){var node=value.AsGodotDictionary()["node"].AsGodotObject() as Node3D;if(GodotObject.IsInstanceValid(node)){node!.SetMeta("kiwi_physics_hidden",true);node.Hide();}}}
    }
}
