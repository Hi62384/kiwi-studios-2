using Godot;
using System;

// Several editor tools can preview the same painted source at once. Keep
// ownership on the material so closing one tool cannot disable another.
internal static class FogPaintPreview
{
    private static readonly StringName CountKey = "kiwi_editor_paint_preview_count";
    private static Shader BuiltIn => GD.Load<Shader>("res://scripts/actors/fog/fog_surface.gdshader");

    public static bool Supports(ShaderMaterial? material) =>
        GodotObject.IsInstanceValid(material) && material!.Shader == BuiltIn;

    public static void Acquire(ShaderMaterial? material)
    {
        if (!Supports(material)) return;
        int count = Math.Max(0, material!.GetMeta(CountKey, 0).AsInt32());
        material.SetMeta(CountKey, count + 1);
        material.SetShaderParameter("editor_paint_preview", true);
    }

    public static void Release(ShaderMaterial? material)
    {
        if (!GodotObject.IsInstanceValid(material)) return;
        int count = Math.Max(0, material!.GetMeta(CountKey, 0).AsInt32() - 1);
        if (count == 0) material.RemoveMeta(CountKey);
        else material.SetMeta(CountKey, count);
        if (Supports(material)) material.SetShaderParameter("editor_paint_preview", count > 0);
    }

    public static void SetCapture(Node holder, bool capture)
    {
        foreach (var node in holder.FindChildren("*", "FogVolume", true, false))
        {
            if (node is not FogVolume fog || fog.Material is not ShaderMaterial material || !Supports(material)) continue;
            bool enabled = !capture && material.GetMeta(CountKey, 0).AsInt32() > 0;
            material.SetShaderParameter("editor_paint_preview", enabled);
        }
    }
}
