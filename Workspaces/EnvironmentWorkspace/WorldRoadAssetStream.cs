using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;

// Rendering a large world does not require constructing every road detail and
// static collider before the first visible frame. The editable document and
// stable component nodes stay intact. Full-physics requests install ALL visible
// authored road geometry, regardless of the camera. Small scenes retain their
// original eager/progressive behavior.
internal sealed class WorldRoadAssetStream
{
    private sealed record Entry(KiwiModelComponent Item,Node3D Node,Settings Metadata,Aabb LocalBounds,float Range)
    {
        internal bool Dirty=true;
        internal bool Wanted;
    }

    private readonly Dictionary<string,float> _worlds=new(StringComparer.Ordinal);
    private readonly Dictionary<string,Entry> _entries=new(StringComparer.Ordinal);
    private Camera3D? _camera;
    private Vector3 _eye;
    private Transform3D _root;
    private bool _initialized;
    internal bool PhysicsFull{get;private set;}
    internal int Count=>_entries.Count;
    internal bool Contains(string id)=>_entries.ContainsKey(id);
    internal int WantedCount=>_entries.Values.Count(entry=>entry.Wanted);

    internal void Clear()
    {
        _worlds.Clear();_entries.Clear();_camera=null;_initialized=false;PhysicsFull=false;
    }

    private static string Owner(KiwiModelComponent item)=>item.parameters.GetValueOrDefault("world_owner","").AsString();

    private static bool Eligible(KiwiModelComponent item,string owner,Settings metadata)
    {
        if(owner.Length==0||item.mesh==null||item.modifiers.Count>0||item.binding!=null||item.growth!=null||
            !item.parameters.GetValueOrDefault("world_generated",false).AsBool()||
            metadata.GetValueOrDefault("kind","asset").AsString()!="asset"||
            metadata.GetValueOrDefault("source","").AsString().Length>0)return false;
        return item.parameters.ContainsKey("world_road")||
            item.id.StartsWith(owner+":road:",StringComparison.Ordinal)||
            item.id.StartsWith(owner+":junction:",StringComparison.Ordinal)||
            item.id.StartsWith(owner+":portals:",StringComparison.Ordinal)||
            item.id.StartsWith(owner+":tunnel:",StringComparison.Ordinal);
    }

    internal void Begin(KiwiEnvironmentRuntime runtime)
    {
        _entries.Clear();_worlds.Clear();_initialized=false;
        if(!runtime.progressive||runtime.document==null)return;
        var document=runtime.document;
        var counts=new Dictionary<string,int>(StringComparer.Ordinal);
        foreach(var item in document.components)
        {
            string owner=Owner(item);
            if(owner.Length==0||item.mesh==null)continue;
            if(!document.component_settings.TryGetValue(item.id,out var value))continue;
            using var metadata=value.AsGodotDictionary();
            if(Eligible(item,owner,metadata))counts[owner]=counts.GetValueOrDefault(owner)+1;
        }
        foreach(var pair in counts)
        {
            if(pair.Value<256||!runtime.component_index.TryGetValue(pair.Key,out var value)||value.AsGodotObject() is not KiwiModelComponent root)continue;
            if(root.parameters.GetValueOrDefault("world_source",default(Variant)).AsGodotObject() is not WorldSource source)continue;
            if(source.render_distance>0&&double.IsFinite(source.render_distance))_worlds[pair.Key]=(float)source.render_distance;
        }
    }

    internal bool Register(KiwiModelComponent item,Node3D node,Settings metadata)
    {
        string owner=Owner(item);
        if(!_worlds.TryGetValue(owner,out float range)||!Eligible(item,owner,metadata))return false;
        var bounds=node.Transform*item.mesh!.bounds();
        if(!bounds.Position.IsFinite()||!bounds.Size.IsFinite())return false;
        _entries[item.id]=new Entry(item,node,metadata,bounds,range);
        return true;
    }

    internal void Refresh(KiwiEnvironmentRuntime runtime,bool full,bool force=false)
    {
        bool modeChanged=PhysicsFull!=full;PhysicsFull=full;
        if(_entries.Count==0)return;
        var camera=runtime.IsInsideTree()?runtime.GetViewport()?.GetCamera3D():null;
        if(camera==null&&GodotObject.IsInstanceValid(runtime.priority_camera))camera=runtime.priority_camera;
        var eye=camera?.GlobalPosition??Vector3.Zero;
        var root=runtime.IsInsideTree()?runtime.GlobalTransform:runtime.Transform;
        if(!force&&!modeChanged&&_initialized&&camera==_camera&&root==_root&&eye.DistanceSquaredTo(_eye)<4)return;
        _camera=camera;_eye=eye;_root=root;_initialized=true;
        bool changed=false,removedGeometry=false;
        var queue=new List<(Entry Asset,float Distance)>();
        foreach(var pair in _entries)
        {
            var id=pair.Key;var entry=pair.Value;var node=entry.Node;
            if(!GodotObject.IsInstanceValid(node))continue;
            var box=root*entry.LocalBounds;
            float distance=eye.DistanceSquaredTo(eye.Clamp(box.Position,box.End));
            // Small preload margin and hysteresis avoid repeated work at the
            // visible boundary. No reduction of the authored render distance.
            float limit=entry.Range+Math.Max(12,entry.Range*.05f)+(entry.Wanted?Math.Max(12,entry.Range*.1f):0);
            bool wanted=node.Visible&&(full||camera==null||distance<=limit*limit);
            if(!wanted)
            {
                changed|=runtime.pending_assets.Remove(id);
                if(runtime.signatures.Remove(id))
                {
                    foreach(Node child in node.GetChildren())child.Free();
                    removedGeometry=true;
                }
                entry.Wanted=false;entry.Dirty=false;continue;
            }
            entry.Wanted=true;
            bool loaded=runtime.signatures.TryGetValue(id,out var signature);
            if(!loaded||entry.Dirty&&signature.AsInt64()!=KiwiEnvironmentRuntime._native_asset_key(entry.Item))
                queue.Add((entry,distance));
            else if(entry.Dirty)
            {
                changed|=runtime.pending_assets.Remove(id);
                runtime._sync_asset_collision(node,entry.Metadata.GetValueOrDefault("collision",false).AsBool());
            }
            entry.Dirty=false;
        }
        // Native upload order is stable and near-first. Existing ordinary
        // assets and terrain chunks retain their original scheduling behavior.
        foreach(var task in queue.OrderBy(task=>task.Distance).ThenBy(task=>task.Asset.Item.id,StringComparer.Ordinal))
        {
            var entry=task.Asset;string id=entry.Item.id;
            if(runtime.pending_assets.TryGetValue(id,out var pending))
            {
                using var current=pending.AsGodotDictionary();
                if(current["item"].AsGodotObject()==entry.Item&&current["node"].AsGodotObject()==entry.Node)continue;
            }
            runtime.pending_assets[id]=new Settings {["item"]=entry.Item,["node"]=entry.Node};
            changed=true;
        }
        if(changed)runtime.RebuildAssetUploadOrder();
        if(removedGeometry)
        {
            runtime.PrecipitationSurfaces.Invalidate();
            runtime.Foliage.Invalidate();
        }
    }
}
