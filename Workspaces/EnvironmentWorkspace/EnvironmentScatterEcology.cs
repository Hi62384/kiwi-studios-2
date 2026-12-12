using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class EnvironmentRuntimeOperations
{
    private void SyncScatterLayers(Node3D owner, Dictionary<string, (Resource Item, Node3D Node, Settings Metadata)> layers)
    {
        var visited = new Dictionary<string, bool>(StringComparer.Ordinal);
        string[]? Sources(string id) => layers.TryGetValue(id,out var layer)
            ? EcologySources(Get(layer.Metadata,"scatter").AsGodotObject() as KiwiEnvironmentScatter) : null;
        bool Visit(string id)
        {
            if(visited.TryGetValue(id,out bool valid))return valid;
            var layer=layers[id];
            var rules=Get(layer.Metadata,"scatter").AsGodotObject() as KiwiEnvironmentScatter;
            visited[id]=false;
            if(!ScatterDependencyGraph.Valid(id,Sources) || EcologySources(rules).Any(source=>!Visit(source)))
            {
                Error(owner,$"{layer.Item.Get("title").AsString()}: invalid scatter relationship. Choose existing layers without cycles (16 links maximum).");
                var signatures=State(owner,"signatures");
                if(signatures.Remove(id))
                {
                    using var empty=new Settings();
                    layer.Node.SetMeta("scatter_result",empty);
                    if(rules!=null)install_scatter(owner,layer.Node,empty,rules);
                }
                CancelScatterJob(owner,id);
                return false;
            }
            scatter(owner,layer.Item,layer.Node,layer.Metadata);
            world_render(owner,layer.Item,layer.Node);
            return visited[id]=true;
        }
        foreach(string id in layers.Keys)Visit(id);
    }

    private static string[] EcologySources(KiwiEnvironmentScatter? rules)=>rules?.Dependencies()??Array.Empty<string>();

    private static Vector3 TerrainSun(Resource document, Node3D node, KiwiEnvironmentScatter? rules)
    {
        if(rules==null||rules.surface_domain is >=1 and <=3)return Vector3.Zero;
        bool speciesLight=rules.palette.Any(value=>
        {
            if(value.VariantType!=Variant.Type.Dictionary)return false;
            using var entry=value.AsGodotDictionary();return ScatterSpeciesHabitat.Read(entry)?.NeedsLight==true;
        });
        if(!speciesLight&&(rules.surface_domain!=0||rules.sunlight_range==new Vector2(0,1)&&!rules.Relations().Any(rule=>rule.Canopy)))
            return Vector3.Zero;
        using var sunlight = document.Get("sunlight").AsGodotDictionary();
        if (!Get(sunlight, "enabled", true).AsBool() || Mathf.Abs(node.Basis.Determinant()) < 1e-8f) return Vector3.Zero;
        var rotation = Get(sunlight, "rotation", new Vector3(-45, -30, 0)).AsVector3();
        var toward = node.Basis.Inverse() * Basis.FromEuler(rotation * (Mathf.Pi / 180)).Z;
        return toward.IsFinite() ? toward.Normalized() : Vector3.Zero;
    }

    private static void CancelScatterJob(Node3D owner, string id)
    {
        var jobs=State(owner,"scatter_jobs");
        if(!jobs.TryGetValue(id,out var job))return;
        var worker=job.AsGodotDictionary()["job"].As<EnvironmentScatterJob>();
        worker.cancel();
        owner.Get("_retired_scatter").AsGodotArray().Add(worker);
        jobs.Remove(id);
    }

    private static bool EcologyState(Node3D owner,Node3D destination,KiwiEnvironmentScatter? rules,
        out long key,out ScatterEcologyBinding[] bindings)
    {
        key=0;bindings=Array.Empty<ScatterEcologyBinding>();
        if(rules==null)return true;
        var relations=rules.Relations().ToArray();
        if(relations.Length==0)return true;
        if(!destination.Transform.IsFinite()||Mathf.Abs(destination.Transform.Basis.Determinant())<1e-8f)return false;
        var inverse=destination.Transform.AffineInverse();
        var list=new List<ScatterEcologyBinding>(relations.Length);
        using var state=new GArray();
        foreach(var rule in relations)
        {
            string id=rule.Layer;
            if(State(owner,"scatter_jobs").ContainsKey(id)||
                !State(owner,"signatures").TryGetValue(id,out var signature)||
                Get(State(owner,"nodes"),id).As<Node3D>() is not { } node||!node.HasMeta("scatter_result"))return false;
            var relative=inverse*node.Transform;
            if(!relative.IsFinite())return false;
            state.Add(id);state.Add(signature);state.Add(relative);
            if(rule.Canopy||rule.Roots)state.Add(node.Visible);
            list.Add(new ScatterEcologyBinding(rule,node,relative));
        }
        key=Hash(state);bindings=list.ToArray();return true;
    }

    private static ScatterEcologyInput[] EcologyPoints(ScatterEcologyBinding[] bindings)
    {
        var inputs=new ScatterEcologyInput[bindings.Length];
        for(int i=0;i<bindings.Length;i++)
        {
            var (rule,source,relative)=bindings[i];
            var points=new List<Vector3>();
            if(source.Visible||!rule.Canopy&&!rule.Roots)
            {
                using var result=source.GetMeta("scatter_result").AsGodotDictionary();
                using var batches=result.GetValueOrDefault("batches",new Settings()).AsGodotDictionary();
                points.Capacity=Math.Clamp(result.GetValueOrDefault("count",0).AsInt32(),0,20000);
                foreach(var value in batches.Values)
                {
                    using var poses=value.AsGodotArray();
                    foreach(var pose in poses)
                    {
                        var transform=pose.AsTransform3D();
                        if(!transform.IsFinite())continue;
                        var center=rule.Canopy?transform*(Vector3.Up*rule.CanopyHeight):transform.Origin;
                        var point=relative*center;
                        if(point.IsFinite())points.Add(point);
                    }
                }
            }
            inputs[i]=new ScatterEcologyInput(rule,points.ToArray());
        }
        return inputs;
    }
}
