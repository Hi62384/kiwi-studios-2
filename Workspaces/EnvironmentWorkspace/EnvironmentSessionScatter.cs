using Godot;
using System;
using GArray = Godot.Collections.Array;
using Settings = Godot.Collections.Dictionary;

public partial class EnvironmentSessionOperations
{
    private static Resource? Scatter(RefCounted session, string id) => Get(Get(Dict(Doc(session), "component_settings"), id, new Settings()).AsGodotDictionary(), "scatter").As<Resource>();
    public bool begin_scatter(RefCounted session, string id)
    {
        var item = _documents.component(Doc(session), id); var scatter = Scatter(session, id); if (item == null || scatter == null || !_documents.editable_component(Doc(session), item)) return false;
        session.Set("_scatter_stroke", new Settings { ["id"] = id, ["paint"] = scatter.Get("paint_regions").AsGodotArray().Duplicate(), ["erase"] = scatter.Get("erase_regions").AsGodotArray().Duplicate(), ["density"] = scatter.Get("density_strokes").AsGodotArray().Duplicate() }); return true;
    }
    public void paint_scatter(RefCounted session, Vector2 point, double radius, bool erase)
    {
        var stroke = Dict(session, "_scatter_stroke"); if (stroke.Count == 0) return; var scatter = Scatter(session, stroke["id"].AsString()); if (scatter == null) return;
        scatter.Get(erase ? "erase_regions" : "paint_regions").AsGodotArray().Add(new Vector3(point.X, point.Y, (float)radius)); Changed(session);
    }
    public bool paint_scatter_density(RefCounted session,Vector2 point,double radius,double strength,double falloff,int mode,int palette,double target,bool square)
    {
        using var stroke=Dict(session,"_scatter_stroke");
        if(stroke.Count==0||Scatter(session,stroke["id"].AsString()) is not KiwiEnvironmentScatter scatter)return false;
        if(!ScatterDensityField.Append(scatter,new ScatterDensityField.Stroke(point,(float)radius,(float)strength,(float)falloff,mode,palette,(float)target,square)))return false;
        Changed(session);return true;
    }
    public void apply_scatter_regions(RefCounted session, string id, GArray paint, GArray erase)
    { var scatter = Scatter(session, id); if (scatter != null) { scatter.Set("paint_regions", paint.Duplicate()); scatter.Set("erase_regions", erase.Duplicate()); } }
    public void finish_scatter(RefCounted session, bool cancelled)
    {
        var stroke = Dict(session, "_scatter_stroke"); if (stroke.Count == 0) return; session.Set("_scatter_stroke", new Settings()); string id = stroke["id"].AsString(); var scatter = Scatter(session, id); if (scatter == null) return;
        var paint=stroke["paint"].AsGodotArray();var erase=stroke["erase"].AsGodotArray();var density=stroke["density"].AsGodotArray();
        if(cancelled){apply_scatter_regions(session,id,paint,erase);scatter.Set("density_strokes",density.Duplicate());Changed(session);return;}
        var nextPaint=scatter.Get("paint_regions").AsGodotArray();var nextErase=scatter.Get("erase_regions").AsGodotArray();
        var nextDensity=scatter.Get("density_strokes").AsGodotArray();
        if(paint.RecursiveEqual(nextPaint)&&erase.RecursiveEqual(nextErase)&&density.RecursiveEqual(nextDensity))return;
        nextPaint=nextPaint.Duplicate();nextErase=nextErase.Duplicate();nextDensity=nextDensity.Duplicate();
        var reference=GodotObject.WeakRef(session)??throw new InvalidOperationException("Cannot retain scatter history owner.");
        void Apply(GArray a,GArray b,GArray c)
        {
            var owner=reference.GetRef().As<RefCounted>();if(owner==null)return;
            apply_scatter_regions(owner,id,a,b);
            Scatter(owner,id)?.Set("density_strokes",c.Duplicate());
        }
        session.Call("custom_action","Paint scatter region",Callable.From(()=>Apply(paint,erase,density)),Callable.From(()=>Apply(nextPaint,nextErase,nextDensity)),nextPaint.Count+nextErase.Count+nextDensity.Count);
    }
}
