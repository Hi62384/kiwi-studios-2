using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

public partial class ModelWorkspaceOperations
{
    private readonly ModelModifiers _modifierEngine = new();
    private static Button AddButton(Node parent, string text, Action action, string tooltip = "")
    { var button = new Button { Text = text, TooltipText = tooltip, CustomMinimumSize = new Vector2(0, 28) }; parent.AddChild(button); button.Pressed += action; return button; }
    private static Resource? Item(Control workspace, string id) => Session(workspace).Get("document").As<Resource>().Call("component", id).As<Resource>();
    private static Resource? EditableItem(Control workspace, string id)
    {
        var document = Session(workspace).Get("document").As<Resource>();
        var item = document.Call("component", id).As<Resource>();
        return item != null && ModelDocumentOperations.Accessible(ModelDocumentOperations.Lookup(document), item, true) ? item : null;
    }
    private static void ReplaceLinkedMaterial(Control workspace, Material source, Material replacement)
    {
        var components = Session(workspace).Get("document").As<Resource>().Get("components").AsGodotArray();
        ulong sourceId = source.GetInstanceId();
        foreach (Variant value in components)
        {
            var slots = value.As<Resource>().Get("surface_materials").AsGodotArray<Material>();
            for (int index = 0; index < slots.Count; index++)
                if (slots[index]?.GetInstanceId() == sourceId) slots[index] = replacement;
        }
    }
    public void build_modifiers(Control workspace, Resource item)
    {
        var parent = workspace.Get("_modifiers").As<Node>(); if (item.Get("mesh").As<Resource>() == null) { workspace.Call("_label", parent, "Select a mesh component"); return; }
        if (item.Get("skin_mesh").As<Mesh>() != null || item.Get("binding").As<Resource>() != null) { workspace.Call("_label", parent, "Rigged geometry is preserved.\nDetach before changing modifiers."); return; } string id = item.Get("id").AsString();
        var displayedDocument = Session(workspace).Get("document").As<Resource>();
        if (item is KiwiModelComponent { geometry_source: ArrayMesh importedSource, mesh: { } authored } model &&
            importedSource.GetBlendShapeCount() > 0 && model.modifiers.Any(entry => entry.GetValueOrDefault("enabled", true).AsBool()))
        {
            bool unsupported = model.modifiers.Any(entry => entry.GetValueOrDefault("enabled", true).AsBool() &&
                entry.GetValueOrDefault("type", "").AsString() is not ("Twist" or "Taper" or "Linear array" or "Radial array" or "Smooth" or "Mirror"));
            bool changed = model.modifiers.Any(entry => entry.GetValueOrDefault("enabled", true).AsBool() &&
                entry.GetValueOrDefault("type", "").AsString() is ("Twist" or "Taper") &&
                entry.GetValueOrDefault("amount", 1.0).AsDouble() != 0);
            var visuals = workspace.Get("canvas").As<Control>().Get("visuals").AsGodotDictionary();
            bool previewUnavailable = visuals.TryGetValue(id, out var visualValue) &&
                visualValue.AsGodotObject() is MeshInstance3D visual && GodotObject.IsInstanceValid(visual) && visual.Mesh != null &&
                visual.Mesh.HasMeta("kiwi_shape_targets_unavailable");
            int hash = GD.Hash(new Godot.Collections.Array { authored.vertices, authored.faces, authored.uv, authored.materials, authored.corner_colors });
            if (unsupported || previewUnavailable || ModelBlendShapeDeformation.ExceedsArrayBudget(importedSource, model.modifiers) ||
                (changed && ModelBlendShapeDeformation.HasRelativeDirections(importedSource)) ||
                model.geometry_source_hash != hash || ModelRetopologyFit.Active(model))
                Label(parent, "This modifier stack cannot yet preserve imported blend shapes in the preview.");
        }
        void Edit(string label, int index, Action<Resource, Godot.Collections.Array<Settings>> write)
        {
            var session = Session(workspace);
            var originalDocument = session.Get("document").As<Resource>();
            if (originalDocument != displayedDocument)
            { Status(workspace, "The model changed; choose the modifier again."); return; }
            // Beginning an edit may cancel a pending viewport gesture and
            // restore its snapshot, replacing every component instance.
            // Resolve the target only after beginning the transaction; never
            // write through a control's stale component or modifier array.
            session.Call("begin");
            if (session.Get("document").As<Resource>() != originalDocument)
            {
                session.Call("cancel");
                Status(workspace, "The model changed; choose the modifier again.");
                return;
            }
            var current = EditableItem(workspace, id);
            if (current == null) { session.Call("cancel"); return; }
            var list = current.Get("modifiers").AsGodotArray<Settings>();
            if (index >= list.Count) { session.Call("cancel"); return; }
            try { write(current, list); session.Call("commit", label); }
            catch { session.Call("cancel"); throw; }
        }
        AddButton(parent, "＋ Add modifier", () => Choice(workspace, "MODIFIERS", Choices(workspace.Call("_command_choices").AsGodotDictionary(), "modifiers"), kind => Edit("Add " + kind, -1, (_, list) => list.Add(new Settings { ["type"] = kind, ["enabled"] = true, ["amount"] = new[] { "Bevel", "Solidify", "Smooth" }.Contains(kind) ? .1 : 1.0, ["axis"] = 0, ["count"] = 3,["segments"]=3,["shape"]=.5 }))));
        var stackResults = workspace.Get("canvas").As<Control>().Get("evaluated").AsGodotDictionary();
        if (stackResults.TryGetValue(id, out var stackResult) && stackResult.As<Resource>() is Resource stackMesh &&
            stackMesh.HasMeta("boolean_error"))
            Label(parent, stackMesh.GetMeta("boolean_error").AsString());
        var modifiers = item.Get("modifiers").AsGodotArray<Settings>();
        for (int i = 0; i < modifiers.Count; i++)
        {
            int index = i; var settings = modifiers[i]; string type = settings["type"].AsString(); var row = new HBoxContainer(); parent.AddChild(row); var toggle = new CheckButton { Text = type, ButtonPressed = !settings.TryGetValue("enabled", out var enabled) || enabled.AsBool(), SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; row.AddChild(toggle); toggle.Toggled += next => Edit("Enable modifier", index, (_, list) => list[index]["enabled"] = next);
            var moveUp = AddButton(row, "↑", () => { if (index > 0) Edit("Reorder modifiers", index, (_, list) => { var entry = list[index]; list.RemoveAt(index); list.Insert(index - 1, entry); }); });
            moveUp.Disabled = index == 0;
            moveUp.TooltipText = "Move this modifier earlier in the stack";
            var moveDown = AddButton(row, "↓", () => { if (index + 1 < modifiers.Count) Edit("Reorder modifiers", index, (_, list) => { var entry = list[index]; list.RemoveAt(index); list.Insert(index + 1, entry); }); });
            moveDown.Disabled = index + 1 >= modifiers.Count;
            moveDown.TooltipText = "Move this modifier later in the stack";
            AddButton(row, "×", () => Edit("Remove modifier", index, (_, list) => list.RemoveAt(index)));
            if (type == "Boolean")
            {
                var mode = new OptionButton();
                foreach (string operation in new[] { "Union", "Intersection", "Difference" })
                    mode.AddItem(operation);
                mode.Select(settings.TryGetValue("operation", out var stored) ? stored.AsInt32() : 2);
                mode.ItemSelected += choice => Edit("Boolean operation", index, (_, list) => list[index]["operation"] = choice);
                parent.AddChild(mode);

                var lookup = ModelDocumentOperations.Lookup(Session(workspace).Get("document").As<Resource>());
                var candidates = lookup.Values.Where(candidate => ModelModifiers.CanCut(item, candidate, lookup)).ToArray();
                string cutterId = settings.TryGetValue("cutter_id", out var cutter) ? cutter.AsString() : "";
                var picker = new OptionButton { ClipText = true, TooltipText = "Choose the mesh used by this Boolean" };
                picker.AddItem("Choose cutter");
                foreach (var candidate in candidates)
                    picker.AddItem(candidate.Get("title").AsString());
                picker.Select(Array.FindIndex(candidates, candidate => candidate.Get("id").AsString() == cutterId) + 1);
                // Keep identifiers rather than resource instances: beginning an edit can
                // restore a pending gesture snapshot and replace all components.
                string[] candidateIds = candidates.Select(candidate => candidate.Get("id").AsString()).ToArray();
                picker.ItemSelected += choice => Edit("Choose Boolean cutter", index, (_, list) =>
                    list[index]["cutter_id"] = choice <= 0 || choice > candidateIds.Length ? "" : candidateIds[choice - 1]);
                parent.AddChild(picker);
                if (lookup.TryGetValue(cutterId, out var cutterComponent))
                {
                    var show = new CheckButton { Text = "Show cutter", ButtonPressed = cutterComponent.Get("visible").AsBool() };
                    show.Toggled += next => Edit("Show Boolean cutter", index, (_, _) =>
                    {
                        var currentCutter = Item(workspace, cutterId);
                        currentCutter?.Set("visible", next);
                    });
                    parent.AddChild(show);
                }
            }
            bool customLinearOffset = type == "Linear array" && settings.GetValueOrDefault("custom_step_enabled",false).AsBool();
            if (new[] { "Mirror", "Linear array", "Radial array", "Twist", "Taper" }.Contains(type) && !customLinearOffset)
            {
                var axis = new OptionButton();
                foreach (string name in new[] { "X axis", "Y axis", "Z axis" }) axis.AddItem(name);
                if (type == "Mirror") axis.AddItem("Custom plane");
                axis.Select(Math.Clamp(settings.GetValueOrDefault("axis", 0).AsInt32(), 0, axis.ItemCount - 1));
                parent.AddChild(axis);
                axis.ItemSelected += next => Edit("Modifier axis", index, (_, list) => list[index]["axis"] = next);
            }
            if (type == "Mirror")
            {
                void Update(Action<Settings> write)
                {
                    var current = EditableItem(workspace, id)?.Get("modifiers").AsGodotArray<Settings>();
                    if (current != null && index < current.Count) write(current[index]);
                }
                if (settings.GetValueOrDefault("axis", 0).AsInt32() == 3)
                {
                    var normal = settings.GetValueOrDefault("plane_normal", Vector3.Right).AsVector3();
                    string[] components = { "Normal X", "Normal Y", "Normal Z" };
                    for (int component = 0; component < 3; component++)
                    {
                        int coordinate = component;
                        Number(workspace, parent, components[coordinate], normal[coordinate], -1, 1, .01, next =>
                            Update(entry =>
                            {
                                var vector = entry.GetValueOrDefault("plane_normal", Vector3.Right).AsVector3();
                                vector[coordinate] = (float)next;
                                entry["plane_normal"] = vector;
                            }));
                    }
                }
                Number(workspace, parent, "Plane offset", settings.GetValueOrDefault("plane_offset", 0.0).AsDouble(),
                    -10000, 10000, .01, next => Update(entry => entry["plane_offset"] = next));
                var bisect = new CheckButton
                {
                    Text = "Keep half + mirror",
                    ButtonPressed = settings.GetValueOrDefault("bisect", true).AsBool(),
                    TooltipText = "Edit the retained half; Apply the modifier to edit the full result."
                };
                parent.AddChild(bisect);
                bisect.Toggled += next => Edit("Mirror bisection", index, (_, list) => list[index]["bisect"] = next);
            }
            if (type is not ("Mirror" or "Subdivision" or "Boolean") && !customLinearOffset) Number(workspace, parent, type == "Bevel" ? "Width" : type == "Radial array" ? "Radius" : type == "Linear array" ? "Spacing" : "Amount", settings.TryGetValue("amount", out var amount) ? amount.AsDouble() : 1, type == "Bevel" || type == "Smooth" ? .0001 : -360, type == "Smooth" ? 1 : 360, .01, next => { var current = EditableItem(workspace, id); if (current == null) return; var list = current.Get("modifiers").AsGodotArray<Settings>(); if (index < list.Count) list[index]["amount"] = next; });
            if (new[] { "Linear array", "Radial array", "Subdivision", "Smooth" }.Contains(type)) Number(workspace, parent, "Count", settings.TryGetValue("count", out var count) ? count.AsInt32() : 3, 1, type == "Subdivision" ? 3 : type == "Smooth" ? 8 : 64, 1, next => { var current = EditableItem(workspace, id); if (current == null) return; var list = current.Get("modifiers").AsGodotArray<Settings>(); if (index < list.Count) list[index]["count"] = (int)next; });
            if (type == "Linear array")
            {
                bool custom = settings.GetValueOrDefault("custom_step_enabled",false).AsBool();
                var customStep = new CheckButton { Text = "Custom offset", ButtonPressed = custom };
                parent.AddChild(customStep);
                customStep.Toggled += next => Edit("Linear array offset", index, (_, list) => list[index]["custom_step_enabled"] = next);
                if (custom)
                {
                    Vector3 fallback=Vector3.Zero;
                    fallback[Math.Clamp(settings.GetValueOrDefault("axis",0).AsInt32(),0,2)]=settings.GetValueOrDefault("amount",1.0).AsSingle();
                    Vector3 step=settings.GetValueOrDefault("custom_step",fallback).AsVector3();
                    for(int component=0;component<3;component++)
                    {
                        int axisIndex=component;
                        Number(workspace,parent,"Offset "+"XYZ"[component],step[component],-10000,10000,.01,next=>
                        {
                            var current=EditableItem(workspace,id);if(current==null)return;
                            var list=current.Get("modifiers").AsGodotArray<Settings>();if(index>=list.Count)return;
                            var vector=list[index].GetValueOrDefault("custom_step",fallback).AsVector3();vector[axisIndex]=(float)next;
                            list[index]["custom_step"]=vector;
                        });
                    }
                }
            }
            if (type == "Radial array")
            {
                Number(workspace, parent, "Sweep °", settings.GetValueOrDefault("sweep_degrees",360.0).AsDouble(), -360, 360, 1,
                    next => { var current=EditableItem(workspace,id); if(current==null)return; var list=current.Get("modifiers").AsGodotArray<Settings>(); if(index<list.Count)list[index]["sweep_degrees"]=next; });
                Number(workspace, parent, "Start angle °", settings.GetValueOrDefault("phase_degrees",0.0).AsDouble(), -3600, 3600, 1,
                    next => { var current=EditableItem(workspace,id); if(current==null)return; var list=current.Get("modifiers").AsGodotArray<Settings>(); if(index<list.Count)list[index]["phase_degrees"]=next; });
                Vector3 radialCenter=settings.GetValueOrDefault("center",Vector3.Zero).AsVector3();
                for(int component=0;component<3;component++)
                {
                    int axisIndex=component;
                    Number(workspace,parent,"Center "+"XYZ"[component],radialCenter[component],-10000,10000,.01,next=>
                    {
                        var current=EditableItem(workspace,id);if(current==null)return;
                        var list=current.Get("modifiers").AsGodotArray<Settings>();if(index>=list.Count)return;
                        var center=list[index].GetValueOrDefault("center",Vector3.Zero).AsVector3();center[axisIndex]=(float)next;
                        list[index]["center"]=center;
                    });
                }
                var includeEnd = new CheckButton
                {
                    Text = "Include arc end",
                    ButtonPressed = settings.GetValueOrDefault("include_end",false).AsBool(),
                    TooltipText = "Place the last copy at the end of the sweep. A full circle will overlap its first copy."
                };
                parent.AddChild(includeEnd);
                includeEnd.Toggled += next => Edit("Radial array end", index, (_, list) => list[index]["include_end"] = next);
                var rotateCopies = new CheckButton
                {
                    Text = "Rotate copies",
                    ButtonPressed = settings.GetValueOrDefault("rotate_copies",true).AsBool(),
                    TooltipText = "Turn each copy with the array, or keep all copies at the source orientation."
                };
                parent.AddChild(rotateCopies);
                rotateCopies.Toggled += next => Edit("Radial array orientation", index, (_, list) => list[index]["rotate_copies"] = next);
            }
            if (type == "Bevel")
            {
                Number(workspace,parent,"Segments",settings.GetValueOrDefault("segments",3).AsInt32(),1,16,1,next=>{var current=EditableItem(workspace,id);if(current==null)return;var list=current.Get("modifiers").AsGodotArray<Settings>();if(index<list.Count)list[index]["segments"]=(int)next;});
                Number(workspace,parent,"Shape",settings.GetValueOrDefault("shape",.5).AsDouble(),0,1,.01,next=>{var current=EditableItem(workspace,id);if(current==null)return;var list=current.Get("modifiers").AsGodotArray<Settings>();if(index<list.Count)list[index]["shape"]=next;});
            }
            AddButton(parent, "Apply through here", () => Edit("Apply modifier", index, (current, list) =>
            {
                ArrayMesh? deformedSource = null;
                if(current.Get("geometry_source").As<ArrayMesh>() is { } imported&&
                    Enumerable.Range(0,index+1).Any(i=>list[i].GetValueOrDefault("enabled",true).AsBool()))
                {
                    deformedSource = current is KiwiModelComponent model ? ModelBlendShapeDeformation.Evaluate(model, index + 1) : null;
                    if (deformedSource == null && imported.GetBlendShapeCount()>0)
                    { Status(workspace,"Applying these modifiers cannot preserve the imported blend shapes. Keep the stack editable."); return; }
                }
                var lookup = ModelDocumentOperations.Lookup(Session(workspace).Get("document").As<Resource>());
                var evaluated = _modifierEngine.EvaluateInDocument(current, lookup, index + 1);
                if (evaluated.HasMeta("boolean_error"))
                {
                    Status(workspace, evaluated.GetMeta("boolean_error").AsString());
                    deformedSource?.Dispose();
                    evaluated.Dispose();
                    return;
                }
                var originalMaterials=current.Get("surface_materials").AsGodotArray<Material>();
                if (evaluated.HasMeta("boolean_materials"))
                {
                    current.Set("surface_materials", ModelModifiers.Materials(current, evaluated));
                    evaluated.RemoveMeta("boolean_materials");
                }
                if(deformedSource!=null&&!ModelBlendShapeDeformation.RemapAppliedMaterials(current,evaluated,deformedSource))
                {
                    current.Set("surface_materials",originalMaterials);
                    Status(workspace,"Applying these modifiers could not preserve material assignments.");
                    deformedSource.Dispose();evaluated.Dispose();return;
                }
                current.Set("mesh", evaluated);
                if (deformedSource != null)
                {
                    current.Set("geometry_source", deformedSource);
                    current.Set("geometry_source_hash", GD.Hash(new Godot.Collections.Array { evaluated.Get("vertices"), evaluated.Get("faces"),
                        evaluated.Get("uv"), evaluated.Get("materials"), evaluated.Get("corner_colors") }));
                }
                for (int j = 0; j <= index; j++)
                    list.RemoveAt(0);
                current.Set("generator", "");
            }));
        }
    }
    internal static bool FaceMaterialChangeNeedsRebuild(Resource item)
    {
        // Imported source surfaces and rig bindings own per-vertex channels
        // that cannot be preserved by simply changing topology material IDs.
        // Keep them intact until a surface-remapping rebuild is available.
        return item.Get("geometry_source").AsGodotObject() is Mesh ||
            item.Get("skin_mesh").AsGodotObject() is Mesh ||
            item.Get("binding").AsGodotObject() is KiwiRigBinding;
    }
    public void build_surfaces(Control workspace, Resource item)
    {
        var mesh = item.Get("mesh").As<Resource>(); if (mesh == null) return; var parent = workspace.Get("_surfaces").As<Node>(); string id = item.Get("id").AsString();
        var displayedDocument = Session(workspace).Get("document").As<Resource>();
        void Edit(string label, Action<Resource> write)
        {
            var session = Session(workspace);
            if (session.Get("document").As<Resource>() != displayedDocument)
            { Status(workspace, "The model changed; choose the material again."); return; }
            session.Call("begin");
            if (session.Get("document").As<Resource>() != displayedDocument)
            {
                session.Call("cancel");
                Status(workspace, "The model changed; choose the material again.");
                return;
            }
            var current = EditableItem(workspace, id);
            if (current == null) { session.Call("cancel"); return; }
            try { write(current); session.Call("commit", label); }
            catch { session.Call("cancel"); throw; }
        }
        var shading = new CheckButton { Text = "Smooth normals", ButtonPressed = mesh.Get("smooth").AsBool() }; parent.AddChild(shading);
        shading.Toggled += next =>
        {
            // The mesh edit also rebuilds imported shading and preserves rig
            // data; changing only the flag leaves explicit corner normals in
            // place and can make the toggle appear to do nothing.
            Session(workspace).Call("_invoke_pending_source_cancel");
            var current = EditableItem(workspace, id);
            if (current == null || Session(workspace).Call("primary").As<Resource>() != current)
            { shading.SetPressedNoSignal(mesh.Get("smooth").AsBool()); return; }
            string error = Session(workspace).Call("edit_mesh", next ? "Shade smooth" : "Shade flat", .3, false).AsString();
            if (error.Length > 0) { shading.SetPressedNoSignal(mesh.Get("smooth").AsBool()); Status(workspace, error); }
        };
        if (Session(workspace).Get("mode").AsString() == "Edge")
        {
            var edgeRow = new HBoxContainer(); parent.AddChild(edgeRow);
            AddButton(edgeRow, "Hard edges", () => workspace.Call("run_command", "Mark hard edges"));
            AddButton(edgeRow, "Smooth edges", () => workspace.Call("run_command", "Mark smooth edges"));
        }
        var materialActions = new HBoxContainer(); parent.AddChild(materialActions);
        AddButton(materialActions, "＋ Material", () => Edit("Add material", current => current.Get("surface_materials").AsGodotArray<Material>().Add(new StandardMaterial3D { AlbedoColor = new Color("91bfc8"), Roughness = .55f })));
        var linkShared = AddButton(materialActions, "Link shared…", () => { });
        var sources = new List<(Resource component, int slot, Material material)>();
        foreach (Variant componentValue in Session(workspace).Get("document").As<Resource>().Get("components").AsGodotArray())
        {
            var sourceComponent = componentValue.As<Resource>();
            var sourceSlots = sourceComponent.Get("surface_materials").AsGodotArray<Material>();
            for (int sourceSlot = 0; sourceSlot < sourceSlots.Count; sourceSlot++)
                if (sourceSlots[sourceSlot] is Material sourceMaterial)
                    sources.Add((sourceComponent, sourceSlot, sourceMaterial));
        }
        linkShared.Disabled = sources.Count == 0;
        linkShared.TooltipText = sources.Count == 0
            ? "Add or load a material first. Linked slots share the same material resource across mesh components."
            : "Add a slot that references an existing material resource; later edits can remain shared across components.";
        linkShared.Pressed += () =>
        {
            if (sources.Count == 0 || !GodotObject.IsInstanceValid(workspace)) return;
            var popup = new PopupMenu { Name = "SharedMaterialPicker" };
            workspace.AddChild(popup);
            for (int sourceIndex = 0; sourceIndex < sources.Count; sourceIndex++)
            {
                var source = sources[sourceIndex];
                popup.AddItem($"{source.component.Get("title").AsString()} · Material {source.slot + 1}", sourceIndex);
            }
            popup.IdPressed += sourceIndex =>
            {
                if (sourceIndex < 0 || sourceIndex >= sources.Count) return;
                Material sharedMaterial = sources[(int)sourceIndex].material;
                Edit("Link shared material", current => current.Get("surface_materials").AsGodotArray<Material>().Add(sharedMaterial));
                popup.QueueFree();
            };
            popup.Popup(new Rect2I((Vector2I)(linkShared.GlobalPosition + new Vector2(0, linkShared.Size.Y)), new Vector2I(Math.Max(260, (int)Math.Ceiling(linkShared.Size.X)), 0)));
            popup.PopupHide += () => { if (GodotObject.IsInstanceValid(popup)) popup.QueueFree(); };
        };
        var materials = item.Get("surface_materials").AsGodotArray<Material>();
        for (int i = 0; i < materials.Count; i++)
        {
            int slot = i; var row = new HBoxContainer(); parent.AddChild(row); workspace.Call("_label", row, "Material " + (i + 1)); var material = materials[i] as BaseMaterial3D; var color = new ColorPickerButton { CustomMinimumSize = new Vector2(50, 26), Color = material?.AlbedoColor ?? Colors.White, Disabled = material == null, TooltipText = material != null ? "Albedo tint" : "Shader material — edit its shader parameters in the shader workspace" }; row.AddChild(color); var session = Session(workspace); bool began = false, closed = false;
            bool Current() => !closed && GodotObject.IsInstanceValid(workspace) && workspace.IsInsideTree() && Session(workspace) == session && session.Get("document").As<Resource>() == displayedDocument;
            color.Pressed += () =>
            {
                if (!Current()) return;
                session.Call("begin");
                if (!Current()) { session.Call("cancel"); return; }
                began = true;
                workspace.Set("_property_gesture", true);
            };
            color.PopupClosed += () => { if (!began) return; began = false; if (!Current()) { session.Call("cancel"); return; } workspace.Set("_property_gesture", false); session.Call("commit", "Material color"); };
            color.ColorChanged += next => { if (!began || !Current()) return; var current = EditableItem(workspace, id); if (current == null) return; var slots = current.Get("surface_materials").AsGodotArray<Material>(); if (slot >= slots.Count || slots[slot] is not BaseMaterial3D original || original.Duplicate(false) is not BaseMaterial3D copy) return; copy.AlbedoColor = next; ReplaceLinkedMaterial(workspace, original, copy); session.EmitSignal("changed"); };
            color.TreeExiting += () => { if (began) { session.Call("cancel"); if (Current()) workspace.Set("_property_gesture", false); } closed = true; };
            if(material is BaseMaterial3D basicMaterial)
            {
                void SetScalar(double value,Action<BaseMaterial3D> assign)
                {
                    var current=EditableItem(workspace,id);if(current==null)return;
                    var slots=current.Get("surface_materials").AsGodotArray<Material>();if(slot>=slots.Count||slots[slot] is not BaseMaterial3D original||original.Duplicate(false) is not BaseMaterial3D copy)return;
                    assign(copy);ReplaceLinkedMaterial(workspace,original,copy);
                }
                var controls=new HBoxContainer{SizeFlagsHorizontal=Control.SizeFlags.ExpandFill};parent.AddChild(controls);
                Number(workspace,controls,"Metallic",basicMaterial.Metallic,0,1,.01,value=>SetScalar(value,copy=>copy.Metallic=(float)value));
                Number(workspace,controls,"Roughness",basicMaterial.Roughness,0,1,.01,value=>SetScalar(value,copy=>copy.Roughness=(float)value));
            }
            if(materials[i] is ShaderMaterial shaderMaterial && shaderMaterial.Shader is Shader shader)
            {
                bool parameterGesture = false;
                ShaderMaterial? parameterGestureOriginal = null;
                // Undo/redo restores earlier material resources. Track the
                // versions produced by this link so it can follow history
                // without adopting an unrelated replacement in the slot.
                var linkedMaterialVersions = new HashSet<ulong> { shaderMaterial.GetInstanceId() };
                bool CurrentSlot()
                {
                    // The shader workspace can outlive this inspector row.
                    // Rebuilding the inspector must not sever its material
                    // link as long as the same document and slot are active.
                    if(!GodotObject.IsInstanceValid(workspace)||!workspace.IsInsideTree()||Session(workspace)!=session)return false;
                    var current=EditableItem(workspace,id);if(current==null)return false;
                    var slots=current.Get("surface_materials").AsGodotArray<Material>();
                    if(slot>=slots.Count||slots[slot] is not ShaderMaterial candidate||!linkedMaterialVersions.Contains(candidate.GetInstanceId()))return false;
                    shaderMaterial=candidate;
                    return true;
                }
                AddButton(row,"Edit Shader ↗",()=>
                {
                    var tabs=workspace.GetTree().GetFirstNodeInGroup("actor_scene_tabs");if(tabs==null)return;
                    Settings Read()
                    {
                        if(!CurrentSlot())return new Settings();
                        var values=new Settings();
                        foreach(Variant raw in shader.GetShaderUniformList())
                        {
                            var info=raw.AsGodotDictionary();if(!info.TryGetValue("name",out var found))continue;
                            var name=new StringName(found.AsString());if(name.IsEmpty)continue;var value=shaderMaterial.GetShaderParameter(name);if(value.VariantType!=Variant.Type.Nil)values[name]=value;
                        }
                        return values;
                    }
                    var reader=Callable.From(()=>Read());
                    var writer=Callable.From<StringName,Variant,string,Variant,Variant>((name,value,mode,original)=>
                    {
                        if(!CurrentSlot()||!GodotObject.IsInstanceValid(shaderMaterial))
                        {
                            if(parameterGesture){session.Call("cancel");shaderMaterial=parameterGestureOriginal??shaderMaterial;parameterGestureOriginal=null;parameterGesture=false;}
                            return default;
                        }
                        if(mode=="cancel")
                        {
                            if(parameterGesture)
                            {
                                session.Call("cancel");
                                shaderMaterial=parameterGestureOriginal??shaderMaterial;
                                parameterGestureOriginal=null;
                                parameterGesture=false;
                                session.EmitSignal("changed");
                            }
                            return value;
                        }
                        if(!parameterGesture){parameterGestureOriginal=shaderMaterial;session.Call("begin");parameterGesture=true;}
                        if(shaderMaterial.Duplicate(false) is not ShaderMaterial updated)
                        {
                            session.Call("cancel");shaderMaterial=parameterGestureOriginal??shaderMaterial;parameterGestureOriginal=null;parameterGesture=false;return default;
                        }
                        updated.SetShaderParameter(name,value);
                        ReplaceLinkedMaterial(workspace,shaderMaterial,updated);
                        linkedMaterialVersions.Add(updated.GetInstanceId());
                        shaderMaterial=updated;
                        session.EmitSignal("changed");
                        if(mode is "edit" or "commit")
                        {
                            session.Call("commit","Change linked shader parameter");
                            parameterGestureOriginal=null;
                            parameterGesture=false;
                        }
                        return value;
                    });
                    tabs.Call("open_shader",shader,new Settings{["values"]=Read(),["reader"]=reader,["writer"]=writer});
                });
            }
            AddButton(row, "Assign", () => Edit("Assign material", current =>
            {
                var source = current.Get("mesh").As<Resource>(); int[] slots = source.Get("materials").AsInt32Array();
                var selected = new HashSet<int>(Session(workspace).Get("elements").AsInt32Array());
                bool faces = Session(workspace).Get("mode").AsString() == "Face";
                bool changes=Enumerable.Range(0,slots.Length).Any(face=>(!faces||selected.Contains(face))&&slots[face]!=slot);
                if(!changes)return;
                for(int face=0;face<slots.Length;face++)if(!faces||selected.Contains(face))slots[face]=slot;
                if(FaceMaterialChangeNeedsRebuild(current))
                {
                    if(current is not KiwiModelComponent imported)
                    {Status(workspace,"The imported material source is unavailable.");return;}
                    if(imported.geometry_source==null&&imported.binding is { rigid_bone_id.Length: > 0 })
                    {
                        if(!ModelImportedMaterialRemap.RebuildNativeRigid(imported,slots,imported.surface_materials,out var rigid,out string rigidError))
                        {Status(workspace,rigidError);return;}
                        source.Set("materials",slots);imported.binding=rigid;return;
                    }
                    if(imported.geometry_source==null&&imported.binding is { rigid_bone_id.Length: 0 })
                    {
                        if(!ModelImportedMaterialRemap.RebuildNativeWeighted(imported,slots,imported.surface_materials,out var weighted,out var weightedSkin,out string weightedError))
                        {Status(workspace,weightedError);return;}
                        source.Set("materials",slots);imported.binding=weighted;imported.skin_mesh=weightedSkin;return;
                    }
                    var rebuilt=ModelImportedMaterialRemap.RebuildForComponent(imported,slots,out var rebound,out var skinMesh,out string error);
                    if(rebuilt==null){Status(workspace,error);return;}
                    source.Set("materials",slots);imported.geometry_source=rebuilt;
                    if(rebound!=null){imported.binding=rebound;if(rebound.rigid_bone_id.Length==0)imported.skin_mesh=skinMesh;}
                    using var hashInput=new Godot.Collections.Array {source.Get("vertices"),source.Get("faces"),source.Get("uv"),source.Get("materials"),source.Get("corner_colors")};
                    imported.geometry_source_hash=GD.Hash(hashInput);
                    return;
                }
                source.Set("materials",slots);
            }));
            AddButton(row, "Save Material…", () => workspace.Call("_save_material", id, slot)).TooltipText = "Save this material as a reusable .tres or .res project asset.";
            AddButton(row, "Make Unique", () => Edit("Make material unique", current =>
            {
                var slots = current.Get("surface_materials").AsGodotArray<Material>();
                if ((uint)slot < (uint)slots.Count && slots[slot]?.Duplicate(false) is Material unique)
                    slots[slot] = unique;
            }), "Detach this slot from other components by copying its material resource. Textures remain shared.");
            AddButton(row, "Remove", () => Edit("Remove material", current =>
            {
                var materials = current.Get("surface_materials").AsGodotArray<Material>();
                if ((uint)slot >= (uint)materials.Count) return;
                var source = current.Get("mesh").As<Resource>();
                int[] assignments = source.Get("materials").AsInt32Array();
                bool changes=assignments.Any(assignment=>assignment>=slot);
                for (int face = 0; face < assignments.Length; face++)
                {
                    if (assignments[face] == slot) assignments[face] = -1;
                    else if (assignments[face] > slot) assignments[face]--;
                }
                if(changes&&FaceMaterialChangeNeedsRebuild(current))
                {
                    if(current is not KiwiModelComponent imported)
                    {Status(workspace,"The imported material source is unavailable.");return;}
                    var remaining=new Godot.Collections.Array<Material>();
                    for(int index=0;index<materials.Count;index++)if(index!=slot)remaining.Add(materials[index]);
                    if(imported.geometry_source==null&&imported.binding is { rigid_bone_id.Length: > 0 })
                    {
                        if(!ModelImportedMaterialRemap.RebuildNativeRigid(imported,assignments,remaining,out var rigid,out string rigidError))
                        {Status(workspace,rigidError);return;}
                        materials.RemoveAt(slot);source.Set("materials",assignments);imported.binding=rigid;return;
                    }
                    if(imported.geometry_source==null&&imported.binding is { rigid_bone_id.Length: 0 })
                    {
                        if(!ModelImportedMaterialRemap.RebuildNativeWeighted(imported,assignments,remaining,out var weighted,out var weightedSkin,out string weightedError))
                        {Status(workspace,weightedError);return;}
                        materials.RemoveAt(slot);source.Set("materials",assignments);imported.binding=weighted;imported.skin_mesh=weightedSkin;return;
                    }
                    var rebuilt=ModelImportedMaterialRemap.RebuildForComponent(imported,assignments,out var rebound,out var skinMesh,out string error,remaining);
                    if(rebuilt==null){Status(workspace,error);return;}
                    materials.RemoveAt(slot);source.Set("materials",assignments);imported.geometry_source=rebuilt;
                    if(rebound!=null){imported.binding=rebound;if(rebound.rigid_bone_id.Length==0)imported.skin_mesh=skinMesh;}
                    using var hashInput=new Godot.Collections.Array {source.Get("vertices"),source.Get("faces"),source.Get("uv"),source.Get("materials"),source.Get("corner_colors")};
                    imported.geometry_source_hash=GD.Hash(hashInput);
                    return;
                }
                materials.RemoveAt(slot);source.Set("materials", assignments);
            }), "Remove this slot and keep other face assignments mapped to their materials.");
        }
        AddButton(parent, "Load Material…", () => workspace.Call("_load_material"));
    }
}
