using Godot;
using System;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

[GlobalClass]
public partial class KiwiGrowthUI : RefCounted
{

    public static Texture2D icon(string title)
    {
        using var operations = new ModelWorkspaceOperations();
        return operations.growth_icon(title);
    }
    public static void add_menu(KiwiModelWorkspace workspace)
    {
        using var operations = new ModelWorkspaceOperations();
        operations.growth_add_menu(workspace);
    }
    public static void build(KiwiModelWorkspace workspace, KiwiModelComponent item, VBoxContainer parent)
    {
        using var operations = new ModelWorkspaceOperations();
        operations.growth_build(workspace, item, parent);
    }
    public static void choice(KiwiModelWorkspace workspace, Node parent, KiwiSurfaceGrowthData data, string key, string title, GArray choices)
    {
        using var operations = new ModelWorkspaceOperations();
        operations.growth_choice(workspace, parent, data, key, title, choices);
    }
    public static void build_guides(KiwiModelWorkspace workspace, Node parent, KiwiSurfaceGrowthData data)
    {
        using var operations = new ModelWorkspaceOperations();
        operations.growth_build_guides(workspace, parent, data);
    }
    public static void build_presets(KiwiModelWorkspace workspace, Node parent, KiwiSurfaceGrowthData data)
    {
        using var operations = new ModelWorkspaceOperations();
        operations.growth_build_presets(workspace, parent, data);
    }
    public static void build_individual(KiwiModelWorkspace workspace, Node parent, KiwiSurfaceGrowthData data)
    {
        using var operations = new ModelWorkspaceOperations();
        operations.growth_build_individual(workspace, parent, data);
    }
}
