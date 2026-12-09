using Godot;
using System;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiGrowthAppearanceUI : RefCounted
{

    public static void styles(KiwiModelWorkspace workspace, Node parent, KiwiSurfaceGrowthData data)
    {
        using var operations = new ModelWorkspaceOperations();
        operations.growth_styles(workspace, parent, data);
    }
    public static void load_style(KiwiModelWorkspace workspace, KiwiSurfaceGrowthData data)
    {
        using var operations = new ModelWorkspaceOperations();
        operations.growth_load_style(workspace, data);
    }
    public static void save_style(KiwiModelWorkspace workspace, KiwiSurfaceGrowthData data)
    {
        using var operations = new ModelWorkspaceOperations();
        operations.growth_save_style(workspace, data);
    }
    public static void build(KiwiModelWorkspace workspace, Node parent, KiwiSurfaceGrowthData data)
    {
        using var operations = new ModelWorkspaceOperations();
        operations.growth_appearance(workspace, parent, data);
    }
    public static void asset_actions(KiwiModelWorkspace workspace, Node parent, KiwiSurfaceGrowthData data)
    {
        using var operations = new ModelWorkspaceOperations();
        operations.growth_asset_actions(workspace, parent, data);
    }
    public static void save(KiwiModelWorkspace workspace, KiwiSurfaceGrowthData data)
    {
        using var operations = new ModelWorkspaceOperations();
        operations.growth_save_material(workspace, data);
    }
    public static void name_field(KiwiModelWorkspace workspace, Node parent, Resource resource)
    {
        using var operations = new ModelWorkspaceOperations();
        operations.growth_name_field(workspace, parent, resource);
    }
}
