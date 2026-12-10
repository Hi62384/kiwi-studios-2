using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;

public partial class DestructionBridgeOperations
{
    // New authored operations are applied exactly once, to the surviving
    // geometry in each fragment's original actor-local coordinate system.
    // Build a replacement inventory before mutating live state.
    private void ApplyLaterOperations(KiwiDestructionBridge owner,KiwiTimelinePhysics controller,string id,
        Settings state,Settings values,Settings authored,double time)
    {
        var applied=Get(state,"destruction_applied",new Settings()).AsGodotDictionary();var failed=Get(state,"destruction_failed",new Settings()).AsGodotDictionary();state["destruction_failed"]=failed;
        state["destruction_applied"]=applied;
        var geometryOps=_authoring.geometry_operations(authored);
        foreach(var entry in authored)
        {
            string key=entry.Key.AsString();
            var source=entry.Value.AsGodotDictionary();
            if(applied.ContainsKey(key)||failed.ContainsKey(key)||!Get(source,"enabled",true).AsBool())continue;
            if(Get(source,"depends_on",new GArray()).AsGodotArray().Any(dep=>!applied.ContainsKey(dep)))continue;
            if(!geometryOps.ContainsKey(key)){applied[key]=true;continue;}
            var old=Get(state,"destruction_fragments",new GArray()).AsGodotArray();
            var next=new GArray();
            var replaced=new List<string>();
            int sceneOthers=0;
            foreach(var value in controller.states.Values)sceneOthers+=Get(value.AsGodotDictionary(),"destruction_fragments",new GArray()).AsGodotArray().Count;
            sceneOthers-=old.Count;
            int limit=Math.Min(256-sceneOthers,Math.Clamp(Get(values,"debris_budget",96).AsInt32(),2,256));
            long bytes=0;
            string failure="";
            int kind=Get(source,"type",0).AsInt32();
            int interior=state["destruction_geometry"].AsGodotDictionary()["materials"].AsGodotArray().Count;
            foreach(var value in old)
            {
                var parent=value.AsGodotDictionary();
                var mesh=parent["mesh"].As<Resource>();
                var origin=Get(parent,"structure_origin",Vector3.Zero).AsVector3();
                var op=geometryOps[key].AsGodotDictionary().Duplicate(true);
                op["position"]=Get(op,"position",Vector3.Zero).AsVector3()-origin;
                if(op.ContainsKey("region_center"))op["region_center"]=op["region_center"].AsVector3()-origin;
                if(op.ContainsKey("path"))op["path"]=op["path"].AsVector3Array().Select(v=>v-origin).ToArray();
                foreach(var item in Get(op,"protected_regions",new GArray()).AsGodotArray())
                {
                    var region=item.AsGodotDictionary();region["position"]=region["position"].AsVector3()-origin;
                }
                if(kind is 1 or 2)op["pieces"]=Math.Clamp((int)Math.Ceiling(Get(op,"pieces",6).AsDouble()/Math.Max(1,old.Count)),2,16);
                var output=_geometry.evaluate(mesh,new Settings{[key]=op},interior);
                if(output["error"].AsString().Length>0){failure=output["error"].AsString();break;}
                var parts=output["parts"].AsGodotArray();
                // Missed or protected planes must not disturb identity or velocity.
                if((kind is 0 or 1 or 2 or 5)&&!output["detached"].AsBool()&&parts.Count==1)
                {next.Add(parent);continue;}
                if(parts.Count==1)
                {
                    var part=parts[0].As<Resource>();
                    if(part.Get("vertices").AsVector3Array().SequenceEqual(mesh.Get("vertices").AsVector3Array())&&
                        GD.Hash(part.Get("faces"))==GD.Hash(mesh.Get("faces")))
                    {next.Add(parent);continue;}
                }
                var pose=parent["pose"].AsTransform3D();
                var weight=parts.Select(item=>_geometry.mass_measure(item.As<Resource>())).ToArray();
                double sum=weight.Sum();
                double denominator=kind is 3 or 6 or 7 or 8?Math.Max(sum,_geometry.mass_measure(mesh)):sum;
                string parentId=parent["id"].AsString();
                replaced.Add(parentId);
                for(int i=0;i<parts.Count;i++)
                {
                    var part=parts[i].As<Resource>();
                    var center=_meshes.bounds(part).GetCenter();
                    var local=_meshes.copy_mesh(part);
                    var vertices=local.Get("vertices").AsVector3Array();
                    for(int j=0;j<vertices.Length;j++)vertices[j]-=center;
                    local.Set("vertices",vertices);
                    bytes+=vertices.Length*12L;
                    foreach(var face in local.Get("faces").AsGodotArray())bytes+=face.AsInt32Array().Length*16L+64;
                    if(bytes>33554432){failure="Later destruction exceeded the 32 MiB geometry budget.";break;}
                    var child=parts.Count==1?parent.Duplicate():new Settings();
                    child["id"]=parts.Count==1?parentId:parentId+":op:"+key+":"+i;
                    child["mesh"]=local;child["pose"]=pose*new Transform3D(Basis.Identity,center);
                    child["v"]=parent["v"].AsVector3()+parent["w"].AsVector3().Cross(pose.Basis*center);
                    if(parts.Count>1)child["v"]=child["v"].AsVector3()+(pose.Basis*center).Normalized()*(float)(Get(source,"impulse",1).AsDouble()*Get(values,"debris_impulse",1).AsDouble());
                    child["w"]=parent["w"];child["mass"]=Math.Max(1e-12,parent["mass"].AsDouble()*weight[i]/Math.Max(1e-12,denominator));
                    child["sleep"]=0.0;child["structure_origin"]=origin+center;child["depth"]=Get(parent,"depth",0);child["source_surface"]=DestructionGeometryOperations.DominantSurface(local,interior);
                    child["structure_contacts"]=new GArray();next.Add(child);
                    if(next.Count>limit){failure="Later destruction exceeded the physical debris budget.";break;}
                }
                if(failure.Length>0)break;
            }
            if(failure.Length>0||next.Count>limit)
            {
                state["destruction_error"]=failure.Length>0?failure:"Later destruction exceeded the physical debris budget.";
                failed[key]=state["destruction_error"];controller._warn(state["destruction_error"].AsString());continue;
            }
            applied[key]=true;if(replaced.Count==0)continue;
            foreach(string fragmentId in replaced){_collision.remove(controller.world,fragmentId);owner.collider_keys.Remove(fragmentId);}
            state["destruction_fragments"]=next;state["destruction_error"]="";
            controller.EmitSignal("mesh_fractured",id,time,next.Count);
            controller.debris.emit(controller,id,id+":op:"+key,"fracture",time,state["pose"].AsTransform3D().Origin,
                Get(source,"direction",Vector3.Up).AsVector3(),state["v"].AsVector3(),Get(source,"energy",20).AsDouble());
        }
    }
}
