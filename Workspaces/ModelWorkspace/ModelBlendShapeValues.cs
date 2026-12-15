using Godot;
using System;
using Settings = Godot.Collections.Dictionary;

// Values belong to the model component, not the generated Mesh resource.
// Store them by target name so rebuilt meshes can reorder their shape slots.
internal static class ModelBlendShapeValues
{
    private const string Key = "_kiwi_blend_shape_values";
    private const string SceneDefaults = "_kiwi_scene_shape_defaults";

    internal static void Capture(MeshInstance3D visual, Resource component)
    {
        if (visual.Mesh is not ArrayMesh mesh || mesh.GetBlendShapeCount() == 0) return;
        var values = new Settings();
        for (int index = 0; index < mesh.GetBlendShapeCount(); index++)
        {
            float value = visual.GetBlendShapeValue(index);
            if (float.IsFinite(value)) values[mesh.GetBlendShapeName(index).ToString()] = value;
        }
        component.Get("parameters").AsGodotDictionary()[Key] = values;
    }

    internal static double Read(Resource component, string name)
    {
        var parameters = component.Get("parameters").AsGodotDictionary();
        if (!parameters.TryGetValue(Key, out var raw) || raw.VariantType != Variant.Type.Dictionary) return 0;
        var values = raw.AsGodotDictionary();
        if (!values.TryGetValue(name, out var value) || value.VariantType is not (Variant.Type.Float or Variant.Type.Int)) return 0;
        double result = value.AsDouble();
        return double.IsFinite(result) && Math.Abs(result) <= float.MaxValue ? result : 0;
    }

    internal static void Write(Resource component, string name, double value)
    {
        if (name.Length == 0 || !double.IsFinite(value) || Math.Abs(value) > float.MaxValue) return;
        var parameters = component.Get("parameters").AsGodotDictionary();
        var values = parameters.TryGetValue(Key, out var raw) && raw.VariantType == Variant.Type.Dictionary
            ? raw.AsGodotDictionary() : new Settings();
        values[name] = value;
        parameters[Key] = values;
    }

    // Copy the authored defaults into each scene actor so its animation can
    // change independently of the source model and of other instances.
    internal static Settings Snapshot(Resource component)
    {
        var result = new Settings();
        var binding = component.Get("binding").As<Resource>();
        var mesh = (component.Get("skin_mesh").AsGodotObject() as ArrayMesh)
            ?? (binding?.Get("source_mesh").AsGodotObject() as ArrayMesh)
            ?? (component.Get("geometry_source").AsGodotObject() as ArrayMesh);
        if (mesh == null) return result;
        for (int index = 0; index < mesh.GetBlendShapeCount(); index++)
        {
            string name = mesh.GetBlendShapeName(index).ToString();
            if (name.Length > 0) result[name] = Read(component, name);
        }
        return result;
    }

    internal static void CaptureSceneDefaults(MeshInstance3D visual, Resource component)
    {
        if (visual.Mesh is not ArrayMesh mesh || mesh.GetBlendShapeCount() == 0) return;
        var defaults = new Settings();
        for (int index = 0; index < mesh.GetBlendShapeCount(); index++)
        {
            string name = mesh.GetBlendShapeName(index).ToString();
            defaults[name] = Read(component, name);
        }
        visual.SetMeta(SceneDefaults, defaults);
    }

    internal static void ApplyOverrides(MeshInstance3D visual, Settings values)
    {
        if (visual.Mesh is not ArrayMesh mesh || mesh.GetBlendShapeCount() == 0) return;
        var weights = values.TryGetValue("model_shape_weights", out var raw) && raw.VariantType == Variant.Type.Dictionary
            ? raw.AsGodotDictionary() : null;
        Variant saved = visual.HasMeta(SceneDefaults) ? visual.GetMeta(SceneDefaults) : default;
        var defaults = saved.VariantType == Variant.Type.Dictionary ? saved.AsGodotDictionary() : null;
        for (int index = 0; index < mesh.GetBlendShapeCount(); index++)
        {
            string name = mesh.GetBlendShapeName(index).ToString();
            Variant candidate = default;
            bool valid = weights != null && weights.TryGetValue(name, out candidate) &&
                (candidate.VariantType is Variant.Type.Float or Variant.Type.Int) &&
                double.IsFinite(candidate.AsDouble()) && Math.Abs(candidate.AsDouble()) <= float.MaxValue;
            if (!valid && (defaults == null || !defaults.TryGetValue(name, out candidate))) continue;
            if (candidate.VariantType is not (Variant.Type.Float or Variant.Type.Int)) continue;
            double number = candidate.AsDouble();
            if (!double.IsFinite(number) || Math.Abs(number) > float.MaxValue) continue;
            float weight = (float)number;
            if (visual.GetBlendShapeValue(index) != weight) visual.SetBlendShapeValue(index, weight);
        }
    }

    internal static void Apply(MeshInstance3D visual, Resource component)
    {
        if (visual.Mesh is not ArrayMesh mesh) return;
        for (int index = 0; index < mesh.GetBlendShapeCount(); index++)
        {
            float value = (float)Read(component, mesh.GetBlendShapeName(index).ToString());
            if (visual.GetBlendShapeValue(index) != value) visual.SetBlendShapeValue(index, value);
        }
    }
}
