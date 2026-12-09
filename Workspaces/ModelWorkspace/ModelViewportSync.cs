using Godot;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class ModelViewportSync : RefCounted
{
    private readonly ModelDocumentOperations _documents = new();
    private readonly ModelModifiers _modifiers = new();
    private readonly ModelComponentOperations _components = new();
    private readonly ModelNaturalRender _natural = new();
    public void sync(Control canvas)
    {
        var session = canvas.Get("session").As<RefCounted>(); var document = session.Get("document").As<Resource>(); document.Call("prepare_growth");
        var items = document.Get("components").AsGodotArray(); var state = _documents.hierarchy_state(document, new()); var poses = state["poses"].AsGodotDictionary(); var visible = state["visible"].AsGodotDictionary();
        Dictionary<string, Resource>? lookup = null;
        var visuals = canvas.Get("visuals").AsGodotDictionary(); var evaluated = canvas.Get("evaluated").AsGodotDictionary(); var signatures = canvas.Get("signatures").AsGodotDictionary(); var hidden = canvas.Get("preview_hidden").AsGodotDictionary(); var scope = canvas.Get("_material_scope").AsGodotDictionary();
        System.Func<Material?,Material?> previewMaterial=material=>ModelComponentOperations.PreviewMaterial(material,scope);
        var live = new HashSet<string>(); var liveMaterials = new HashSet<ulong>(); ulong started = Time.GetTicksUsec(); bool uploaded = false, deferred = false, budgeted = items.Count > 64;
        foreach (Variant value in items)
        {
            var item = value.As<Resource>(); string id = item.Get("id").AsString(); live.Add(id); bool growth = item.Get("growth").As<Resource>() != null;
            if (!visuals.TryGetValue(id, out var found)) { MeshInstance3D node = growth ? new KiwiSurfaceGrowthInstance() : new MeshInstance3D(); canvas.Get("world").As<Node3D>().AddChild(node); visuals[id] = node; found = node; }
            var visual = found.As<MeshInstance3D>(); visual.Transform = poses[id].AsTransform3D(); visual.Visible = visible[id].AsBool() && !hidden.ContainsKey(id);
            foreach (Variant material in item.Get("surface_materials").AsGodotArray()) if (material.As<Material>() is ShaderMaterial shader) liveMaterials.Add(shader.GetInstanceId());
            if (growth) { if (visual.HasMethod("configure")) visual.Call("configure", item, false); continue; }
            var mesh = item.Get("mesh").As<Resource>(); if (mesh == null) { visual.Mesh = null; if(visual.HasMeta("kiwi_weighted_preview"))visual.RemoveMeta("kiwi_weighted_preview"); continue; } var binding = item.Get("binding").As<Resource>();
            bool liveFit = ModelRetopologyFit.Active(item);
            long dependencies = ModelModifiers.HasBoolean(item) || liveFit
                ? ModelModifiers.BooleanSignature(item, lookup ??= ModelDocumentOperations.Lookup(document)) : 0;
            bool weightedPreview=item.HasMeta("weighted_transform_preview")&&item.GetMeta("weighted_transform_preview").AsBool();
            long signature = GD.Hash(new Godot.Collections.Array { mesh.Get("vertices"), mesh.Get("faces"), mesh.Get("uv"), mesh.Get("materials"), mesh.Get("smooth"), mesh.Get("hard_edges"), mesh.Get("corner_normals"), mesh.Get("corner_colors"), item.Get("geometry_source"), item.Get("geometry_source_hash"), item.Get("modifiers"), item.Get("surface_materials"), item.Get("skin_mesh"), binding?.Get("revision") ?? Variant.From(0), dependencies, liveFit, weightedPreview });
            if (!signatures.TryGetValue(id, out var previous) || previous.AsInt64() != signature)
            {
                if(visual.HasMeta("kiwi_weighted_preview"))visual.RemoveMeta("kiwi_weighted_preview");
                if (budgeted && uploaded && Time.GetTicksUsec() - started >= canvas.Get("upload_budget_usec").AsUInt64()) { deferred = true; continue; }
                Resource? preview=null;
                if (canvas is KiwiModelViewport extrusionView && extrusionView._extruding &&
                    extrusionView.ExtrusionDisplay is { } extrusionDisplay &&
                    (item.HasMeta("skin_extrusion_preview") || item.HasMeta("shape_extrusion_preview"))) preview=extrusionDisplay;
                else if ((item.HasMeta("imported_morph_transform_preview") || item.HasMeta("skin_transform_preview")) &&
                    ModelViewportPicking.EditableDisplayMesh(canvas, item) is { } shapeDisplay &&
                    (shapeDisplay.HasMeta("kiwi_shape_display") || shapeDisplay.HasMeta("kiwi_skin_display"))) preview = shapeDisplay;
                if(preview==null)
                {
                    // Keep the last stable evaluated mesh during a gesture.
                    // The direct preview already has the edited topology and
                    // does not need another full modifier evaluation per dab.
                    preview=_modifiers.EvaluateInDocument(item,lookup);
                    evaluated[id]=preview;
                }
                bool forcePreview=preview.HasMeta("kiwi_skin_display") || preview.HasMeta("kiwi_extrusion_display");
                visual.Mesh = weightedPreview || forcePreview
                    ? _components.RenderEvaluated(item, scope, preview, forcePreview)
                    : item.Get("skin_mesh").As<Mesh>() ?? (binding != null ? binding.Get("source_mesh").As<Mesh>() : _components.RenderEvaluated(item, scope, preview));
                if(weightedPreview&&visual.Mesh!=null)visual.SetMeta("kiwi_weighted_preview",true);
                signatures[id] = signature;
                uploaded = true;
            }
            var skin=item.Get("skin_mesh").As<Mesh>();
            var materialSource=binding?.Get("source_mesh").As<Mesh>() ?? skin;
            ModelBoundMaterialOverrides.Apply(visual,materialSource,binding!=null||skin!=null,
                item.Get("surface_materials").AsGodotArray<Material>(),previewMaterial,item);
            ModelBlendShapeValues.Apply(visual, item);
            visual.Transparency = canvas.Get("wireframe").AsBool() ? 1 : canvas.Get("xray").AsBool() ? .65f : 0;
        }
        foreach (Variant key in visuals.Keys.ToArray()) if (!live.Contains(key.AsString())) { visuals[key].As<Node>().QueueFree(); visuals.Remove(key); evaluated.Remove(key); signatures.Remove(key); }
        foreach (Variant key in scope.Keys.ToArray()) if (!liveMaterials.Contains(key.AsUInt64())) scope.Remove(key);
        var rig = canvas.Get("rig_tool").As<RefCounted>(); if (rig != null) { rig.Get("editor").As<RefCounted>().Set("session", session); rig.Call("sync"); }
        canvas.Set("_pending_sync", deferred); canvas.Get("overlay").As<Control>().QueueRedraw();
    }
    public void process(Control canvas, double delta)
    {
        if (!canvas.IsVisibleInTree()) return; if (canvas.Get("_pending_sync").AsBool()) canvas.Call("sync");
        double time = canvas.Get("_natural_preview_time").AsDouble() + delta; canvas.Set("_natural_preview_time", time); var visited = new Settings();
        foreach (Variant value in canvas.Get("visuals").AsGodotDictionary().Values) _natural.time(value.As<Node>(), time, visited);
        if (canvas.Get("_navigating").AsBool()) canvas.Get("_navigation_native").As<ModelViewportNavigation>().fly(canvas, delta);
    }
}
