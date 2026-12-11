using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;

internal readonly record struct ScatterRelation(string Layer,int Mode,float Radius,float Strength,float CanopyHeight)
{
    internal bool Canopy => Mode is 2 or 3;
    internal bool Roots => Mode is 4 or 5;
    internal bool Active => Layer.Length>0 && Strength>0;
    internal bool Valid => Mode is >=0 and <=5 && float.IsFinite(Radius) && Radius is >=.01f and <=10000 &&
        float.IsFinite(Strength) && Strength is >=0 and <=1 &&
        float.IsFinite(CanopyHeight) && CanopyHeight is >=0 and <=1000;
    internal static ScatterRelation From(Settings entry) => new(
        entry.GetValueOrDefault("layer","").AsString(),entry.GetValueOrDefault("mode",0).AsInt32(),
        entry.GetValueOrDefault("radius",2f).AsSingle(),entry.GetValueOrDefault("strength",1f).AsSingle(),
        entry.GetValueOrDefault("height",3f).AsSingle());
}
internal sealed record ScatterEcologyInput(ScatterRelation Rule,Vector3[] Points);
internal readonly record struct ScatterEcologyBinding(ScatterRelation Rule,Node3D Node,Transform3D Relative);

internal static class ScatterDependencyGraph
{
    // A DAG may contain shared dependencies. Memoize by remaining depth so
    // both link limits and cycle detection are independent of insertion order.
    internal static bool Valid(string id,Func<string,string[]?> dependencies,int limit=16)
    {
        var active=new HashSet<string>(StringComparer.Ordinal);
        var memo=new Dictionary<(string,int),bool>();
        bool Walk(string node,int remaining)
        {
            if(remaining<0||active.Contains(node))return false;
            if(memo.TryGetValue((node,remaining),out bool valid))return valid;
            var children=dependencies(node);
            if(children==null)return false;
            active.Add(node);
            bool result=true;
            foreach(string child in children)
                if(!Walk(child,remaining-1)){result=false;break;}
            active.Remove(node);
            return memo[(node,remaining)]=result;
        }
        return Walk(id,limit);
    }
}
