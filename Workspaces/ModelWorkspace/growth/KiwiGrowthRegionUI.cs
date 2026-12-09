using Godot;
using System;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiGrowthRegionUI : RefCounted
{

    public static void build(KiwiModelWorkspace workspace, Node parent, KiwiSurfaceGrowthData data)
    {
        using var operations = new ModelWorkspaceOperations();
        operations.growth_regions(workspace, parent, data);
    }
}
