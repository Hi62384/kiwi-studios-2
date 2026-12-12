using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;

internal static class NaturalScatterVariants
{
    internal const int MaxVariants=19,MaxPalette=128,MaxVertices=200000;
    internal const long MaxCorners=1000000;
    internal static KiwiModelComponent? Source(Variant source)
    {
        var model=source.VariantType==Variant.Type.Object?source.AsGodotObject() as KiwiModelDocument:null;
        if(model==null&&source.VariantType is Variant.Type.String or Variant.Type.StringName)
        {
            string path=source.AsString();
            if(path.GetExtension().ToLowerInvariant() is "res" or "tres"&&FileAccess.FileExists(path))
                model=ResourceLoader.Load(path,"",ResourceLoader.CacheMode.Ignore) as KiwiModelDocument;
        }
        if(model==null||model is KiwiEnvironmentDocument||model.components.Count!=1)return null;
        var component=model.components[0];
        return component.mesh!=null&&KiwiNaturalGenerator.accepts(component.generator)&&
            !component.is_skeleton&&component.binding==null&&component.growth==null?component:null;
    }

    internal static Settings[] Plan(KiwiModelComponent source,int count,long seed,float variation,bool stages,bool environmental=false)
    {
        if(count<1||count>MaxVariants||!float.IsFinite(variation)||variation<0||variation>.5f)
            throw new ArgumentOutOfRangeException(nameof(count),"Choose 1–19 variants and a variation range from zero to fifty percent.");
        using var defaults=KiwiNaturalGenerator.defaults(source.generator);
        defaults.Merge(source.parameters,true);
        using var rng=new RandomNumberGenerator{Seed=unchecked((ulong)seed)};
        var result=new Settings[count];
        var used=new HashSet<long>{defaults["seed"].AsInt64()};
        for(int i=0;i<count;i++)
        {
            var settings=defaults.Duplicate(true);
            long next;
            do{next=rng.Randi();}while(!used.Add(next));
            settings["seed"]=next;
            float proportion=1+rng.RandfRange(-variation,variation);
            settings["height"]=Math.Clamp(defaults["height"].AsDouble()*proportion,.02,200);
            // Radius follows height rather than independently making saplings
            // disproportionately thick; mild residual variation keeps silhouettes distinct.
            settings["radius"]=Math.Clamp(defaults["radius"].AsDouble()*Math.Pow(proportion,.8)*
                (1+rng.RandfRange(-variation*.2f,variation*.2f)),.005,30);
            if(source.generator.StartsWith("Tree",StringComparison.Ordinal))
            {
                settings["crown_width"]=Math.Clamp(defaults.GetValueOrDefault("crown_width",1).AsDouble()*(1+rng.RandfRange(-variation,variation)),.2,2.5);
                settings["length"]=Math.Clamp(defaults["length"].AsDouble()*(1+rng.RandfRange(-variation*.5f,variation*.5f)),.05,1.5);
                if(stages&&defaults.GetValueOrDefault("growth_stage",0).AsInt32()!=4)settings["growth_stage"]=(i+1)%4;
                if(environmental)
                {
                    // Authored, correlated geometric forms rather than a per-instance
                    // scale change. Habitat chooses from a shared bounded pool.
                    int form=1+i%3;
                    settings["_scatter_growth_form"]=form;
                    double height=settings["height"].AsDouble(),radius=settings["radius"].AsDouble();
                    double crown=settings["crown_width"].AsDouble(),length=settings["length"].AsDouble();
                    double lean=defaults.GetValueOrDefault("lean",0).AsDouble();
                    double foliage=defaults.GetValueOrDefault("foliage",1).AsDouble();
                    if(form==1) // drier / exposed: shorter, thicker, sparser, asymmetric
                    {
                        settings["height"]=Math.Clamp(height*.78,.02,200);
                        settings["radius"]=Math.Clamp(radius*.94,.005,30);
                        settings["crown_width"]=Math.Clamp(crown*.88,.2,2.5);
                        settings["length"]=Math.Clamp(length*.82,.05,1.5);
                        settings["lean"]=Math.Clamp(lean+.28,-1,1);
                        settings["crown_asymmetry"]=Math.Max(.42,defaults.GetValueOrDefault("crown_asymmetry",0).AsDouble());
                        settings["crown_direction"]=rng.RandfRange(-180,180);
                        settings["foliage"]=Math.Clamp(foliage*.64,0,3);
                    }
                    else if(form==2) // humid / sheltered: taller, narrower, denser
                    {
                        settings["height"]=Math.Clamp(height*1.18,.02,200);
                        settings["radius"]=Math.Clamp(radius*1.05,.005,30);
                        settings["crown_width"]=Math.Clamp(crown*.78,.2,2.5);
                        settings["length"]=Math.Clamp(length*.92,.05,1.5);
                        settings["lean"]=Math.Clamp(lean*.45,-1,1);
                        settings["crown_asymmetry"]=defaults.GetValueOrDefault("crown_asymmetry",0).AsDouble()*.45;
                        settings["foliage"]=Math.Clamp(foliage*1.2,0,3);
                    }
                }
                else settings.Remove("_scatter_growth_form");
            }
            result[i]=settings;
        }
        return result;
    }

    internal static KiwiModelDocument Build(KiwiModelComponent source,Settings parameters,KiwiModelMesh mesh,int number)
    {
        var model=new KiwiModelDocument();
        var component=new KiwiModelComponent
        {
            id=source.id,title=source.title+" · variant "+number,parent_id="",transform=source.transform,
            pivot=source.pivot,visible=source.visible,generator=source.generator,parameters=parameters.Duplicate(true),mesh=mesh,
            modifiers=source.modifiers.Duplicate(true),surface_materials=source.surface_materials.Duplicate(false)
        };
        model.components.Add(component);return model;
    }

    // Publish only a complete bounded pool. Existing indices and manual
    // overrides remain valid, and the original entry's aggregate weight is conserved.
    internal static string Append(KiwiEnvironmentScatter scatter,int slot,IReadOnlyList<KiwiModelDocument> models)
    {
        if(slot<0||slot>=scatter.palette.Count||models.Count<1||models.Count>MaxVariants||
            scatter.palette.Count+models.Count>MaxPalette)return "The palette or variant count exceeds the supported budget.";
        long vertices=0,corners=0;
        foreach(var model in models)
        {
            if(model.components.Count!=1||model.components[0].mesh is not KiwiModelMesh mesh)return "A variant has no editable source geometry.";
            vertices+=mesh.vertices.Length;
            foreach(int[] face in mesh.faces)corners+=face.Length;
            if(vertices>MaxVertices||corners>MaxCorners)return "Variant geometry budget exceeded. Reduce source detail or the number of variants.";
        }
        using var original=scatter.palette[slot].AsGodotDictionary();
        double weight=original.GetValueOrDefault("weight",1.0).AsDouble();
        if(!double.IsFinite(weight)||weight<0)return "The source has an invalid palette weight.";
        weight/=models.Count+1;
        string family=original.GetValueOrDefault("variant_family","").AsString();
        if(family.Length==0)family=Guid.NewGuid().ToString("N");
        using var additions=new Godot.Collections.Array();
        foreach(var model in models)
        {
            // Do not clone the original high-detail mesh only to discard it.
            using var row=original.Duplicate(false);
            if(original.TryGetValue("habitat",out var habitat)&&habitat.VariantType==Variant.Type.Dictionary)
            {using var profile=habitat.AsGodotDictionary().Duplicate(true);row["habitat"]=profile;}
            row["source"]=model;row["weight"]=weight;row["variant_family"]=family;
            int form=model.components[0].parameters.GetValueOrDefault("_scatter_growth_form",0).AsInt32();
            row["variant_form"]=form;
            row["variant_influence"]=form>0?1.0:0.0;
            additions.Add(row);
        }
        original["weight"]=weight;original["variant_family"]=family;
        if(!original.ContainsKey("variant_form"))
        {original["variant_form"]=0;original["variant_influence"]=0.0;}
        foreach(var row in additions)scatter.palette.Add(row);
        return "";
    }
}
