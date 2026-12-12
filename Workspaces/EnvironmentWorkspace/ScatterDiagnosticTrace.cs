using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;

// Fixed-size reservoirs of actual generation evaluations. Independent of the
// candidate RNG: enabling diagnostics cannot change seeds or placement results.
// Each category is bounded even for 200k rejected candidates.
internal sealed class ScatterDiagnosticTrace
{
    internal const int Limit=384;
    private sealed class Reservoir<T>
    {
        private readonly List<T> _samples=new(Limit);
        private uint _seen;
        internal IReadOnlyList<T> Samples=>_samples;
        internal void Add(T sample)
        {
            uint count=++_seen;
            if(_samples.Count<Limit){_samples.Add(sample);return;}
            uint x=unchecked(count*0x9e3779b9u);
            x=unchecked((x^(x>>16))*0x7feb352du);
            x=unchecked((x^(x>>15))*0x846ca68bu);
            uint slot=(x^(x>>16))%count;
            if(slot<Limit)_samples[(int)slot]=sample;
        }
    }
    private readonly Reservoir<(Vector3 Point,float Score)> _biome=new(),_density=new();
    private readonly Reservoir<(Vector3 Point,Vector3 Direction)> _normals=new();
    internal void Biome(Vector3 p,float score)=>_biome.Add((p,score));
    internal void Density(Vector3 p,float score)=>_density.Add((p,score));
    internal void Normal(Vector3 p,Vector3 normal)=>_normals.Add((p,normal));
    internal Settings Export()
    {
        (Vector3[],float[]) Read(Reservoir<(Vector3 Point,float Score)> source)
        {
            var points=new Vector3[source.Samples.Count];var scores=new float[points.Length];
            for(int i=0;i<points.Length;i++){points[i]=source.Samples[i].Point;scores[i]=source.Samples[i].Score;}
            return(points,scores);
        }
        var (biomes,suitability)=Read(_biome);var (density,weights)=Read(_density);
        var origins=new Vector3[_normals.Samples.Count];var directions=new Vector3[origins.Length];
        for(int i=0;i<origins.Length;i++){origins[i]=_normals.Samples[i].Point;directions[i]=_normals.Samples[i].Direction;}
        return new Settings{["biome_points"]=biomes,["biome_scores"]=suitability,["density_points"]=density,
            ["density_scores"]=weights,["normal_points"]=origins,["normals"]=directions};
    }
}
