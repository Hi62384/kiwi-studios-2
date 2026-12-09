using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

// Small per-viewport cache for ray-picking unadopted imported skins. A pose
// or shape change, or an edit to the mesh/skin resource, invalidates the BVH.
internal sealed class ModelImportedSkinProjectionCache : IDisposable
{
    private sealed class Entry : IDisposable
    {
        internal readonly Mesh Mesh;
        internal readonly Skin Skin;
        internal readonly Skeleton3D Skeleton;
        internal readonly TriangleMesh Triangles;
        internal readonly Transform3D[] Poses;
        internal readonly string[] Names;
        internal readonly float[] Shapes;
        internal long Used;
        internal bool Dirty;
        private readonly Action _changed;
        internal Entry(Mesh mesh,Skin skin,Skeleton3D skeleton,TriangleMesh triangles,
            Transform3D[] poses,string[] names,float[] shapes,long used)
        {
            Mesh=mesh;Skin=skin;Skeleton=skeleton;Triangles=triangles;Poses=poses;Names=names;Shapes=shapes;Used=used;
            _changed=()=>Dirty=true;Mesh.Changed+=_changed;Skin.Changed+=_changed;
        }
        public void Dispose()
        {
            if(GodotObject.IsInstanceValid(Mesh))Mesh.Changed-=_changed;
            if(GodotObject.IsInstanceValid(Skin))Skin.Changed-=_changed;
            if(GodotObject.IsInstanceValid(Triangles))Triangles.Dispose();
        }
    }
    private readonly Dictionary<ulong,Entry> _entries=new();
    private long _clock;
    private const int Capacity=4;

    internal TriangleMesh? Get(MeshInstance3D visual)
    {
        if(!GodotObject.IsInstanceValid(visual)||visual.Mesh is not { } mesh||visual.Skin is not { } skin||
           visual.GetNodeOrNull<Skeleton3D>(visual.Skeleton) is not { } skeleton||
           !GodotObject.IsInstanceValid(skeleton)||!skeleton.IsInsideTree())return null;
        int count=skeleton.GetBoneCount();if(count>4096)return null;
        var poses=new Transform3D[count];var names=new string[count];
        for(int i=0;i<count;i++){poses[i]=skeleton.GetBoneGlobalPose(i);names[i]=skeleton.GetBoneName(i).ToString();}
        var shapes=new float[mesh is ArrayMesh array?array.GetBlendShapeCount():0];
        for(int i=0;i<shapes.Length;i++){shapes[i]=visual.GetBlendShapeValue(i);if(!float.IsFinite(shapes[i]))return null;}
        ulong id=visual.GetInstanceId();
        if(_entries.TryGetValue(id,out var cached)&&!cached.Dirty&&cached.Mesh==mesh&&cached.Skin==skin&&cached.Skeleton==skeleton&&
           GodotObject.IsInstanceValid(cached.Triangles)&&cached.Poses.AsSpan().SequenceEqual(poses)&&
           cached.Names.AsSpan().SequenceEqual(names)&&cached.Shapes.AsSpan().SequenceEqual(shapes))
        {cached.Used=++_clock;return cached.Triangles;}
        if(_entries.Remove(id,out cached))cached.Dispose();
        var triangles=ModelImportedSkinBounds.BuildTriangles(mesh,skin,skeleton,shapes);
        if(triangles==null)return null;
        if(_entries.Count>=Capacity)
        {
            ulong oldest=_entries.MinBy(pair=>pair.Value.Used).Key;
            if(_entries.Remove(oldest,out var evicted))evicted.Dispose();
        }
        _entries[id]=new Entry(mesh,skin,skeleton,triangles,poses,names,shapes,++_clock);
        return triangles;
    }
    public void Dispose()
    {
        foreach(var entry in _entries.Values)entry.Dispose();
        _entries.Clear();
    }
}
