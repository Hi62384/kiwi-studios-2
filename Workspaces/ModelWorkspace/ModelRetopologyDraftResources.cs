using Godot;
using System;
using System.Collections.Generic;

// A draft only subscribes to the resources it was traced against. In-place
// ArrayMesh/Skin edits do not necessarily increment the model session revision.
// Release subscriptions as soon as the draft ends or the viewport exits.
internal sealed class ModelRetopologyDraftResources : IDisposable
{
    private readonly HashSet<Resource> _resources=new();
    internal bool Dirty { get; private set; }
    private void OnChanged()=>Dirty=true;
    internal void Watch(Resource? resource)
    {
        if(resource!=null&&GodotObject.IsInstanceValid(resource)&&_resources.Add(resource))
            resource.Changed+=OnChanged;
    }
    internal void Clear()
    {
        foreach(var resource in _resources)
            if(GodotObject.IsInstanceValid(resource))resource.Changed-=OnChanged;
        _resources.Clear();
        Dirty=false;
    }
    public void Dispose()=>Clear();
}
