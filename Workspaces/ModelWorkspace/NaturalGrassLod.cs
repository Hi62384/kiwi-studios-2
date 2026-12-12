using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;

// Generated grass blades have seven authored UV rings, left and right.
// Reduce curved ribbons along their length, not by deleting disconnected
// blades. Every clump keeps every root, blade tip, width and material.
internal static class NaturalGrassLod
{
    internal static Settings Build(GArray arrays)
    {
        var lods=new Settings();
        var vertices=arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
        var uv=arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
        if(vertices.Length==0||vertices.Length>20000||uv.Length!=vertices.Length)return lods;
        int[] indices=arrays[(int)Mesh.ArrayType.Index].VariantType==Variant.Type.Nil?
            Array.Empty<int>():arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
        if(indices.Length<36||indices.Length%3!=0)return lods;
        var parents=new int[vertices.Length];var rank=new byte[vertices.Length];
        for(int i=0;i<parents.Length;i++)parents[i]=i;
        int Find(int i){while(parents[i]!=i){parents[i]=parents[parents[i]];i=parents[i];}return i;}
        void Join(int a,int b)
        {
            a=Find(a);b=Find(b);if(a==b)return;
            if(rank[a]<rank[b])parents[a]=b;
            else{parents[b]=a;if(rank[a]==rank[b])rank[a]++;}
        }
        // Mesh rendering can split vertices at normal/UV seams. Rejoin only
        // exact coincident position/UV corners; ambiguous custom topology is
        // detected below and keeps its full authored mesh.
        var coincident=new Dictionary<(Vector3,Vector2),int>();
        var used=new bool[vertices.Length];
        foreach(int i in indices)
        {
            if((uint)i>=(uint)vertices.Length||!vertices[i].IsFinite()||!uv[i].IsFinite())return lods;
            if(used[i])continue;used[i]=true;
            var key=(vertices[i],uv[i]);
            if(coincident.TryGetValue(key,out int previous))Join(i,previous);else coincident[key]=i;
        }
        for(int i=0;i<indices.Length;i+=3){Join(indices[i],indices[i+1]);Join(indices[i+1],indices[i+2]);}
        var blades=new Dictionary<int,int[]>();
        for(int i=0;i<vertices.Length;i++)
        {
            if(!used[i])continue;
            int root=Find(i),ring=Mathf.RoundToInt(uv[i].Y*6),side=Mathf.RoundToInt(uv[i].X);
            if(ring is <0 or >6||side is <0 or >1||Math.Abs(uv[i].Y-ring/6f)>.001f||Math.Abs(uv[i].X-side)>.001f)return lods;
            if(!blades.TryGetValue(root,out var slots)){slots=new int[14];Array.Fill(slots,-1);blades[root]=slots;}
            int slot=ring*2+side;
            if(slots[slot]>=0&&vertices[slots[slot]]!=vertices[i])return lods;
            if(slots[slot]<0)slots[slot]=i;
        }
        if(blades.Count==0||blades.Count>64)return lods;
        float extent=0;
        foreach(var blade in blades.Values)
        {
            foreach(int i in blade)if(i<0)return lods;
            extent=Math.Max(extent,vertices[blade[0]].DistanceTo(vertices[blade[12]]));
        }
        if(!float.IsFinite(extent)||extent<=.0001f)return lods;
        int[] Reduce(int[] rings)
        {
            var reduced=new int[blades.Count*(rings.Length-1)*6];int at=0;
            foreach(var blade in blades.Values)
                for(int i=0;i+1<rings.Length;i++)
                {
                    int a=blade[2*rings[i]],b=blade[2*rings[i]+1],c=blade[2*rings[i+1]+1],d=blade[2*rings[i+1]];
                    // Preserve the generator's clockwise ribbon winding.
                    reduced[at++]=a;reduced[at++]=b;reduced[at++]=c;
                    reduced[at++]=a;reduced[at++]=c;reduced[at++]=d;
                }
            return reduced;
        }
        var medium=Reduce(new[]{0,2,4,6});var far=Reduce(new[]{0,3,6});
        if(medium.Length>=indices.Length||far.Length>=medium.Length)return lods;
        // Thresholds are deliberately conservative. Godot chooses the native
        // index LOD based on projected error and preserves UV wind anchoring.
        lods[Math.Max(.001f,extent*.035f)]=medium;
        lods[Math.Max(.002f,extent*.12f)]=far;
        return lods;
    }
}
