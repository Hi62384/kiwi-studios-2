using Godot;
using System;
using GArray=Godot.Collections.Array;
using Settings=Godot.Collections.Dictionary;

public partial class DestructionBridgeOperations
{
    // Accumulate bounded cutter samples in checkpoint state. The prepared
    // geometry key stays unchanged between samples.
    private Settings ExpandSweeps(KiwiTimelinePhysics controller,Settings state,Settings operations,double localTime)
    {
        var history=Get(state,"destruction_sweeps",new Settings()).AsGodotDictionary();
        var result=new Settings();bool used=false;int globalSamples=0;
        foreach(var entry in operations)
        {
            var operation=entry.Value.AsGodotDictionary();string key=entry.Key.AsString();
            int kind=Get(operation,"type",0).AsInt32();
            if(!Get(operation,"enabled",true).AsBool()||kind is not (3 or 6 or 7 or 8)||
                !Get(operation,"sweep",false).AsBool()||Get(operation,"path",Array.Empty<Vector3>()).AsVector3Array().Length>1)
            {result[entry.Key]=operation;continue;}
            used=true;
            var samples=Get(history,key,new GArray()).AsGodotArray();
            var point=Get(operation,"position",Vector3.Zero).AsVector3();
            var direction=Get(operation,"direction",Vector3.Right).AsVector3();
            double radius=Get(operation,"radius",.5).AsDouble(),amount=Get(operation,"amount",.5).AsDouble();
            double spacing=Math.Clamp(Get(operation,"path_spacing",.1).AsDouble(),.005,10);
            if(!point.IsFinite()||!direction.IsFinite()||!double.IsFinite(radius)||!double.IsFinite(amount)||!double.IsFinite(spacing))
            {result[entry.Key]=operation;continue;}
            spacing=Math.Min(spacing,Math.Max(.005,radius*.75));
            double end=Get(operation,"sweep_end",-1).AsDouble();
            bool live=end<0||localTime<=end+1e-8;
            if(samples.Count==0&&globalSamples<64) samples.Add(operation.Duplicate(true));
            else if(live&&samples.Count<32&&globalSamples+samples.Count<64)
            {
                var previous=samples[^1].AsGodotDictionary();var origin=Get(previous,"position",point).AsVector3();
                float distance=origin.DistanceTo(point);
                double priorRadius=Get(previous,"radius",radius).AsDouble(),priorAmount=Get(previous,"amount",amount).AsDouble();
                var priorDirection=Get(previous,"direction",direction).AsVector3();
                int steps=(int)Math.Min(32,Math.Floor(distance/spacing));
                bool shapeChanged=Math.Abs(radius-priorRadius)>=spacing*.5||Math.Abs(amount-priorAmount)>=spacing*.5||
                    (priorDirection.Normalized()-direction.Normalized()).Length()>.1f;
                if(steps==0&&shapeChanged)steps=1;
                int append=Math.Min(steps,Math.Min(32-samples.Count,64-globalSamples-samples.Count));
                for(int k=1;k<=append;k++)
                {
                    float t=distance>1e-6f?(float)Math.Min(1,spacing*k/distance):1;
                    var copy=operation.Duplicate(true);copy["position"]=origin.Lerp(point,t);
                    copy["radius"]=priorRadius+(radius-priorRadius)*t;copy["amount"]=priorAmount+(amount-priorAmount)*t;
                    copy["direction"]=priorDirection.Lerp(direction,t).Normalized();samples.Add(copy);
                }
            }
            if(samples.Count>=32||globalSamples+samples.Count>=64)controller._warn("Animated carving reached its bounded sample limit. Shorten the cut or increase sample spacing.");
            history[key]=samples;globalSamples+=samples.Count;
            for(int k=0;k<samples.Count;k++)
            {
                var copy=samples[k].AsGodotDictionary().Duplicate();
                if(k>0)copy["depends_on"]=new GArray{k==1?key:key+":sweep:"+(k-1)};
                result[k==0?key:key+":sweep:"+k]=copy;
            }
        }
        if(used)state["destruction_sweeps"]=history;
        return result;
    }
}
