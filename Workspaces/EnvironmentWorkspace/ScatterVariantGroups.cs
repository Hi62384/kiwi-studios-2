using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

// Group variants at their original species slot, then choose a geometry using
// a separate seeded roll. This keeps unrelated palette choices stable when
// a species is expanded and conserves its total eligible placement weight.
internal sealed class ScatterVariantGroups
{
    internal static readonly string[] Forms={"Unbiased","Dry / exposed","Humid / sheltered","Balanced"};
    private readonly int[][] _groups;
    private readonly int[] _forms;
    private readonly double[] _influence;
    internal bool Active {get;}
    internal ScatterVariantGroups(GArray palette)
    {
        var groupIds=new Dictionary<string,int>(StringComparer.Ordinal);
        var groups=new List<List<int>>();
        _forms=new int[palette.Count];_influence=new double[palette.Count];
        for(int i=0;i<palette.Count;i++)
        {
            using var row=palette[i].AsGodotDictionary();
            string family=row.GetValueOrDefault("variant_family","").AsString();
            if(family.Length==0||!groupIds.TryGetValue(family,out int group))
            {
                group=groups.Count;groups.Add(new List<int>());
                if(family.Length>0)groupIds[family]=group;
            }
            groups[group].Add(i);
            _forms[i]=row.GetValueOrDefault("variant_form",0).AsInt32();
            _influence[i]=row.GetValueOrDefault("variant_influence",0.0).AsDouble();
        }
        _groups=groups.Select(g=>g.ToArray()).ToArray();
        Active=_groups.Any(g=>g.Length>1);
    }
    internal static bool Valid(Settings row)
    {
        string family=row.GetValueOrDefault("variant_family","").AsString();
        int form=row.GetValueOrDefault("variant_form",0).AsInt32();
        double strength=row.GetValueOrDefault("variant_influence",0.0).AsDouble();
        return family.Length<=128&&form>=0&&form<Forms.Length&&double.IsFinite(strength)&&strength>=0&&strength<=1;
    }
    internal static double Affinity(int form,double strength,ScatterHabitatSample sample)
    {
        // Humidity and slope are a configurable artistic exposure proxy, not a
        // wind simulation. Missing climate remains neutral with slope influence.
        double wet=float.IsFinite(sample.Humidity)?Math.Clamp(sample.Humidity,0,1):.5;
        double steep=float.IsFinite(sample.Slope)?Math.Clamp(sample.Slope/60,0,1):0;
        double exposure=Math.Clamp((1-wet)*.7+steep*.3,0,1);
        double suitability=form switch{1=>exposure,2=>1-exposure,3=>1-Math.Abs(2*exposure-1),_=>.5};
        // Never completely eliminate an otherwise eligible shape. Climate only
        // biases the within-family geometry selection; habitat controls density.
        return form==0?1:1+strength*(.15+1.7*suitability-1);
    }
    private static double Weight(double[] cumulative,int i)=>Math.Max(0,cumulative[i]-(i==0?0:cumulative[i-1]));
    internal int Select(double speciesRoll,double variantRoll,double[] cumulative,ScatterHabitatSample sample)
    {
        double choice=speciesRoll*cumulative[^1];
        int[]? selected=null;
        foreach(var group in _groups)
        {
            double total=0;foreach(int i in group)total+=Weight(cumulative,i);
            if(total<=0)continue;
            selected=group;if(choice<total)break;choice-=total;
        }
        if(selected==null)return 0;
        if(selected.Length==1)return selected[0];
        double weighted=0;
        foreach(int i in selected)weighted+=Weight(cumulative,i)*Affinity(_forms[i],_influence[i],sample);
        double variant=variantRoll*weighted;int last=selected[0];
        foreach(int i in selected)
        {
            double amount=Weight(cumulative,i)*Affinity(_forms[i],_influence[i],sample);
            if(amount<=0)continue;
            last=i;if(variant<amount)return i;variant-=amount;
        }
        return last;
    }
}
