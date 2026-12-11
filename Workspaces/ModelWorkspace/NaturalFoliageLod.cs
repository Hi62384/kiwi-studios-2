using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

// Keep complete connected leaf/blade islands rather than arbitrary isolated
// triangles. Stratified representative selection retains canopy coverage.
internal static class NaturalFoliageLod
{
    private sealed class Island
    {
        internal readonly List<int> Triangles = new();
        internal Aabb Bounds;
        internal float Area;
        internal bool Started;
        internal void Add(Vector3 a, Vector3 b, Vector3 c, int triangle)
        {
            if (!Started) { Bounds = new Aabb(a, Vector3.Zero); Started = true; }
            Bounds = Bounds.Expand(a).Expand(b).Expand(c);
            Area += (b-a).Cross(c-a).Length()*.5f;
            Triangles.Add(triangle);
        }
    }

    internal static Settings Build(GArray arrays)
    {
        var lods=new Settings();
        var vertices=arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        int[] indices=arrays[(int)Mesh.ArrayType.Index].VariantType==Variant.Type.Nil
            ? Array.Empty<int>() : arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
        // This runs on the indexed source produced by the native importer.
        if (indices.Length<384 || indices.Length%3!=0 || vertices.Length==0 || vertices.Length>600000) return lods;
        var parents=new int[vertices.Length];var ranks=new byte[vertices.Length];
        for(int i=0;i<parents.Length;i++)parents[i]=i;
        int Find(int i)
        {
            while(parents[i]!=i){parents[i]=parents[parents[i]];i=parents[i];}
            return i;
        }
        void Join(int a,int b)
        {
            a=Find(a);b=Find(b);if(a==b)return;
            if(ranks[a]<ranks[b])parents[a]=b;
            else{parents[b]=a;if(ranks[a]==ranks[b])ranks[a]++;}
        }
        for(int i=0;i<indices.Length;i+=3)
        {
            int a=indices[i],b=indices[i+1],c=indices[i+2];
            if((uint)a>=(uint)vertices.Length||(uint)b>=(uint)vertices.Length||(uint)c>=(uint)vertices.Length)return lods;
            Join(a,b);Join(b,c);
        }
        var islands=new Dictionary<int,Island>();
        Aabb bounds=new(vertices[indices[0]],Vector3.Zero);
        for(int i=0;i<indices.Length;i+=3)
        {
            int a=indices[i],b=indices[i+1],c=indices[i+2],root=Find(a);
            if(!islands.TryGetValue(root,out var island))islands[root]=island=new Island();
            island.Add(vertices[a],vertices[b],vertices[c],i);
            bounds=bounds.Expand(vertices[a]).Expand(vertices[b]).Expand(vertices[c]);
        }
        if(islands.Count<12)return lods; // a single continuous leaf/card is preserved
        var ordered=islands.Values.OrderByDescending(island=>island.Area).ThenBy(island=>island.Triangles[0]).ToArray();
        // Include extremal islands to preserve the actual source bounds and silhouette.
        var keep=new HashSet<Island>();
        for(int axis=0;axis<3;axis++)
        {
            int a=axis;
            keep.Add(ordered.MinBy(island=>island.Bounds.Position[a])!);
            keep.Add(ordered.MaxBy(island=>island.Bounds.End[a])!);
        }
        var size=bounds.Size.Max(Vector3.One*.00001f);
        float threshold=Math.Max(.002f,Math.Max(bounds.Size.Length()/32f,ordered[ordered.Length/2].Bounds.Size.Length()));
        int previous=indices.Length;
        var candidates=ordered;
        // The next level selects from the previous level, avoiding density popping
        // caused by unrelated leaf choices at each transition.
        int first=Math.Clamp((int)Math.Ceiling(Math.Pow(islands.Count,1.0/3.0)),2,12);
        foreach(int divisions in new[]{first,Math.Max(1,first/2),Math.Max(1,first/4),1}.Distinct())
        {
            var bins=new Dictionary<Vector3I,Island>();
            foreach(var island in candidates)
            {
                var p=(island.Bounds.GetCenter()-bounds.Position)/size*divisions;
                var cell=new Vector3I(Math.Clamp((int)p.X,0,divisions-1),Math.Clamp((int)p.Y,0,divisions-1),Math.Clamp((int)p.Z,0,divisions-1));
                bins.TryAdd(cell,island); // descending area, deterministic first representative
            }
            var selected=new HashSet<Island>(bins.Values);selected.UnionWith(keep);
            candidates=ordered.Where(selected.Contains).ToArray();
            int length=candidates.Sum(island=>island.Triangles.Count)*3;
            if(length<previous*.9f && length>=3)
            {
                var result=new int[length];int at=0;
                foreach(var triangle in candidates.SelectMany(island=>island.Triangles).OrderBy(i=>i))
                {
                    result[at++]=indices[triangle];result[at++]=indices[triangle+1];result[at++]=indices[triangle+2];
                }
                lods[threshold]=result;previous=length;
            }
            threshold*=2;
        }
        return lods;
    }
}
