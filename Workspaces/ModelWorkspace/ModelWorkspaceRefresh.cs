using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

public partial class ModelWorkspaceOperations
{
    private static T Service<T>(string name) where T : RefCounted => (T)Engine.GetSingleton("KiwiNativeServices").Call("service", name).As<RefCounted>();
    private static void Clear(Node parent) { foreach (Node child in parent.GetChildren()) { parent.RemoveChild(child); child.QueueFree(); } }
    private static void Label(Node parent, string text) { var label = new Godot.Label { Text = text }; label.AddThemeColorOverride("font_color", new Color("7ddcc4")); parent.AddChild(label); }
    public void changed(Control workspace)
    {
        var canvas = workspace.Get("canvas").As<Control>(); canvas.Call("request_sync"); if (canvas.Get("_drag").AsBool()) workspace.Call("_sync_transform_fields");
        if (!workspace.Get("_property_gesture").AsBool() && !canvas.Get("_drag").AsBool() && canvas.Get("_create_phase").AsInt32() == 0 && !canvas.Get("_pressed").AsBool()) workspace.Set("_refresh_pending", true); workspace.EmitSignal("document_changed");
    }
    public void process(Control workspace)
    {
        var rig = workspace.Get("canvas").As<Control>().Get("rig_tool").As<RefCounted>(); if (rig != null && rig.Get("drag").AsString().Length > 0) return;
        if (workspace.Get("_refresh_pending").AsBool() && workspace.IsVisibleInTree()) { workspace.Set("_refresh_pending", false); workspace.Call("_refresh"); }
    }
    public void refresh(Control workspace)
    {
        if (!workspace.IsInsideTree()) return; workspace.Set("_syncing", true);
        try
        {
            var session = Session(workspace); var canvas = workspace.Get("canvas").As<Control>(); var context = workspace.Get("context").As<Node>(); var properties = workspace.Get("properties").As<Node>(); var modeButtons = workspace.Get("mode_buttons").AsGodotDictionary(); var toolButtons = workspace.Get("_tool_buttons").AsGodotDictionary(); var tabs = workspace.Get("_inspector_tabs").As<TabContainer>(); string path = workspace.Get("path").AsString(), mode = session.Get("mode").AsString(), sculpt = canvas.Get("sculpt").AsString();
            workspace.Get("title").As<Label>().Text = "3D MODEL  /  " + (path.Length > 0 ? path.GetFile() : "Untitled"); foreach (Variant key in modeButtons.Keys) modeButtons[key].As<Button>().SetPressedNoSignal(mode == key.AsString()); foreach (Variant key in toolButtons.Keys) toolButtons[key].As<Button>().SetPressedNoSignal(canvas.Get("tool").AsString() == key.AsString() && sculpt.Length == 0); workspace.Get("_snap_button").As<CheckButton>().SetPressedNoSignal(canvas.Get("snap").AsBool()); var space = workspace.Get("_space_picker").As<OptionButton>(); space.Select(canvas.Get("local_axes").AsBool() ? 1 : 0);
            workspace.Call("_rebuild_tree"); Clear(context); Clear(properties); Clear(workspace.Get("_modifiers").As<Node>()); Clear(workspace.Get("_surfaces").As<Node>()); var transformFields = workspace.Get("_transform_fields").AsGodotDictionary(); transformFields.Clear();
            var item = session.Call("primary").As<Resource>(); var rig = canvas.Get("rig_tool").As<RefCounted>(); var editor = rig?.Get("editor").As<RefCounted>(); bool rigging = editor != null && editor.Get("enabled").AsBool(); foreach (Variant value in modeButtons.Values) value.As<Control>().Visible = !rigging; foreach (Variant value in toolButtons.Values) value.As<Control>().Visible = !rigging || editor!.Get("mode").AsString() == "Pose" || editor.Get("mode").AsString() == "Weight"; space.Visible = !rigging; tabs.SetTabTitle(0, rigging ? "Rig" : "Object"); tabs.SetTabHidden(1, rigging); tabs.SetTabHidden(2, rigging); if (rigging) tabs.CurrentTab = 0;
            if (rigging) { var ui = workspace.Get("rig_ui").As<RefCounted>(); ui.Call("build_context", context); ui.Call("build_properties", properties); return; }
            if (mode == "Object" && item?.Get("mesh").As<Resource>() != null)
                AddButton(context, "UV Editor", () => workspace.Call("run_command", "Open UV Editor")).TooltipText = "Inspect and edit this mesh's per-corner UV coordinates";
            AddButton(context, mode == "Face" ? "Extrude" : "Edit ▾", () => { if (Session(workspace).Get("mode").AsString() == "Face") workspace.Call("run_command", "Extrude"); else workspace.Call("command_search"); });
            if (mode == "Face") { var push = AddButton(context, "Push/pull", () => {
                bool enabled=!canvas.Get("push_pull").AsBool();
                if(enabled)
                {
                    canvas.Call("cancel_sculpt");canvas.Set("sculpt", "");
                    if(canvas.Get("_extruding").AsBool())canvas.Call("finish_extrusion",true);
                    else if(canvas.Get("_drag").AsBool())canvas.Call("finish_transform",true);
                    if(canvas.Get("rig_tool").As<KiwiRigViewport>() is { editor: { } editor } rig)
                    {rig.finish(true);editor.enabled=false;}
                }
                canvas.Set("push_pull",enabled);workspace.Set("_refresh_pending",true);canvas.GrabFocus();
            }); push.ToggleMode = true; push.ButtonPressed = canvas.Get("push_pull").AsBool(); push.TooltipText = "Drag faces to extrude/recess · Alt+drag also works"; foreach (string name in new[] { "Inset", "Bevel", "Separate faces" }) AddButton(context, name, () => workspace.Call("run_command", name)); }
            else foreach (string name in mode switch { "Edge" => new[] { "Bevel", "Subdivide", "Weld", "Connect edges" }, "Vertex" => new[] { "Connect vertices", "Weld" }, _ => new[] { "Duplicate", "Mirror duplicate…", "Group", "Parent", "Unparent" } }) AddButton(context, name, () => workspace.Call("run_command", name));
            if(mode=="Object"&&item?.Get("is_group").AsBool()==true)
                AddButton(context,"Ungroup",()=>workspace.Call("run_command","Ungroup")).TooltipText="Remove this group and keep its children in the same world positions.";
            if (mode == "Edge")
            {
                AddButton(context, "Collapse", () => workspace.Call("run_command", "Collapse edges")).TooltipText = "Collapse the selected edges while preserving valid faces";
                AddButton(context, "Slide", () => workspace.Call("run_command", "Slide edge")).TooltipText = "Slide a selected edge along its adjacent quad with live preview";
                AddButton(context, "Bridge", () => workspace.Call("run_command", "Bridge edges")).TooltipText = "Create faces between compatible selected edge loops";
            }
            AddButton(context, "Deform ▾", () => workspace.Call("_deform_menu")); var proportional = new CheckButton { Text = "Proportional", ButtonPressed = canvas.Get("proportional").AsBool() }; context.AddChild(proportional); proportional.Toggled += next => { canvas.Set("proportional", next); workspace.Set("_refresh_pending", true); };
            if (mode != "Object" && sculpt.Length == 0)
            {
                var mirror = new OptionButton { TooltipText = "Mirror selected vertex transforms across a local axis" };
                foreach (string option in new[] { "Mirror off", "Mirror X", "Mirror Y", "Mirror Z" }) mirror.AddItem(option);
                mirror.Select(Math.Clamp(canvas.Get("transform_symmetry").AsInt32() + 1, 0, 3));
                mirror.ItemSelected += index => { canvas.Set("transform_symmetry", (int)index - 1); canvas.Get("overlay").As<Control>().QueueRedraw(); workspace.Set("_refresh_pending", true); };
                context.AddChild(mirror);
                if (mirror.Selected > 0)
                    Number(workspace, context, "Mirror plane", canvas.Get("transform_symmetry_offset").AsDouble(), -10000, 10000, .01,
                        value => { canvas.Set("transform_symmetry_offset", value); canvas.Get("overlay").As<Control>().QueueRedraw(); });
            }
            if (canvas.Get("proportional").AsBool() || sculpt.Length > 0)
            {
                if (sculpt.Length == 0)
                {
                    var connected = new CheckButton { Text = "Connected", ButtonPressed = canvas.Get("proportional_connected").AsBool(), TooltipText = "Follow connected mesh edges. Turn off to affect all nearby vertices in space." };
                    connected.Toggled += value => canvas.Set("proportional_connected", value);
                    context.AddChild(connected);
                }
                Number(workspace, context, "Radius", canvas.Get("radius").AsDouble(), .02, 100, .05, value => canvas.Set("radius", value));
                var falloff = new OptionButton { TooltipText = "How influence fades from the selected point or brush center" };
                foreach (string option in new[] { "Smooth", "Linear", "Sharp", "Root", "Sphere" }) falloff.AddItem(option);
                string selectedFalloff = sculpt.Length > 0 ? canvas.Get("sculpt_falloff").AsString() : canvas.Get("proportional_falloff").AsString();
                falloff.Select(Math.Max(0, Array.IndexOf(new[] { "Smooth", "Linear", "Sharp", "Root", "Sphere" }, selectedFalloff)));
                falloff.ItemSelected += index =>
                {
                    string value = falloff.GetItemText((int)index);
                    canvas.Set(sculpt.Length > 0 ? "sculpt_falloff" : "proportional_falloff", value);
                    canvas.Get("overlay").As<Control>().QueueRedraw(); workspace.Set("_refresh_pending", true);
                };
                context.AddChild(falloff);
                if (sculpt.Length > 0) Number(workspace, context, "Strength", canvas.Get("strength").AsDouble(), .01, 1, .01, value => canvas.Set("strength", value));
            }
            if (sculpt.Length > 0)
            {
                var symmetry = new OptionButton { TooltipText = "Mirror deformation across a local axis" };
                foreach (string option in new[] { "Mirror off", "Mirror X", "Mirror Y", "Mirror Z" })
                    symmetry.AddItem(option);
                symmetry.Select(Math.Clamp(canvas.Get("sculpt_symmetry").AsInt32() + 1, 0, 3));
                symmetry.ItemSelected += index =>
                {
                    canvas.Set("sculpt_symmetry", (int)index - 1);
                    canvas.Get("overlay").As<Control>().QueueRedraw();
                    workspace.Set("_refresh_pending", true);
                };
                context.AddChild(symmetry);
                if (symmetry.Selected > 0)
                    Number(workspace, context, "Mirror plane", canvas.Get("sculpt_symmetry_offset").AsDouble(), -10000, 10000, .01,
                        value => { canvas.Set("sculpt_symmetry_offset", value); canvas.Get("overlay").As<Control>().QueueRedraw(); });
            }
            if (item == null) { Label(properties, "Start with a shape"); AddButton(properties, "＋ Create geometry", () => workspace.Call("create_menu")); Label(properties, "Or open an existing model"); AddButton(properties, "Open / import…", () => workspace.Call("open_dialog")); return; }
            string id = item.Get("id").AsString(), generator = item.Get("generator").AsString(); var mesh = item.Get("mesh").As<Resource>(); Label(properties, item.Get("title").AsString()); GD.Load<CSharpScript>("res://Workspaces/EnvironmentWorkspace/architecture/BuildingUi.cs").Call("properties", workspace, item, properties);
            if (item.Get("growth").As<Resource>() != null) { growth_build(workspace, item, (VBoxContainer)properties); return; }
            if (mesh != null)
            {
                AddButton(context, "Surface growth…", () => growth_add_menu(workspace)); BuildStructure(workspace, item, properties);
            }
            if (item.Get("locked").AsBool()) Label(properties, "Locked — unlock in Components"); var affine = _documents.transform_values(item.Get("transform").AsTransform3D());
            var shapeBinding = item.Get("binding").As<Resource>();
            var shapeMesh = item.Get("skin_mesh").AsGodotObject() as ArrayMesh ??
                (shapeBinding != null ? shapeBinding.Get("source_mesh").AsGodotObject() as ArrayMesh : null) ??
                item.Get("geometry_source").AsGodotObject() as ArrayMesh;
            if (shapeMesh != null && shapeMesh.GetBlendShapeCount() > 0)
            {
                Label(properties, "SHAPE TARGETS");
                for (int shapeIndex = 0; shapeIndex < shapeMesh.GetBlendShapeCount(); shapeIndex++)
                {
                    string shapeName = shapeMesh.GetBlendShapeName(shapeIndex).ToString();
                    double currentValue = ModelBlendShapeValues.Read(item, shapeName);
                    Number(workspace, properties, shapeName, currentValue, Math.Min(-2, currentValue), Math.Max(2, currentValue), .01, value =>
                    {
                        var current = EditableItem(workspace, id);
                        if (current != null) ModelBlendShapeValues.Write(current, shapeName, value);
                    });
                }
            }
            foreach (var (name, key) in new[] { ("Position", "position"), ("Rotation", "rotation"), ("Scale", "scale") })
            {
                Vector3 vector = affine[key].AsVector3(); Label(properties, name); var row = new HBoxContainer(); properties.AddChild(row); for (int i = 0; i < 3; i++) { int axis = i; var control = Number(workspace, row, new[] { "X", "Y", "Z" }[i], vector[i], -10000, 10000, .01, value => transform_value(workspace, value, name, axis)); control.CustomMinimumSize = new Vector2(62, 0); control.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill; transformFields[name + i] = control; }
            }
            if (Service<ModelNaturalCluster>("natural_cluster").accepts(item)) Service<ModelNaturalCluster>("natural_cluster").properties(workspace, item, properties);
            else if (ModelNaturalSettings.Accepts(generator)) Service<ModelNaturalUi>("natural_ui").properties(workspace, item, properties);
            else if (generator.Length > 0 && item.Get("skin_mesh").As<Mesh>() == null && item.Get("binding").As<Resource>() == null)
            {
                Label(properties, "PARAMETRIC · " + generator); var fields = (new[] { "Box", "Rounded box", "Beam", "Panel", "Plane", "Prism", "Stairs" }.Contains(generator) ? new[] { "width", "height", "depth" } : new[] { "radius", "height", "segments" }).ToList(); if (generator == "Sphere" || generator == "Torus") fields = new() { "radius", "segments" }; if (generator == "Torus") fields.AddRange(new[] { "torus_inner_ratio", "ring_segments" }); if (generator == "Tube") fields = new() { "radius", "segments", "curve_steps" }; if (generator == "Plane") fields = new() { "width", "depth" }; if (generator == "Arch") fields.Add("inner_ratio"); if (generator == "Gear") { fields.Remove("segments"); fields.AddRange(new[] { "teeth", "tooth_depth", "hole", "hub_radius", "hub_height", "gear_bevel" }); } if (generator is "Pipe" or "Ring") fields.Add("hole"); if (generator == "Stairs") fields.Add("steps"); if (generator == "Rounded box") fields.AddRange(new[] { "radius", "segments" }); var parameters = _primitives.defaults(generator); parameters.Merge(item.Get("parameters").AsGodotDictionary(), true); bool dimensions = fields[0] == "width";
                foreach (string field in fields)
                {
                    Vector3 size = parameters.TryGetValue("size", out var saved) ? saved.AsVector3() : Vector3.One;
                    double value = parameters.TryGetValue(field, out var found) ? found.AsDouble() : .5;
                    int axis = Array.IndexOf(new[] { "width", "height", "depth" }, field);
                    if (dimensions && axis >= 0) value = size[axis];
                    bool integer = field is "segments" or "ring_segments" or "teeth" or "steps" or "curve_steps";
                    double minimum = field == "curve_steps" ? 1 : integer ? field == "teeth" ? 4 :
                        (field == "segments" || field == "ring_segments") ? generator == "Rounded box" ? 1 : 3 : 1 :
                        field is "hole" or "tooth_depth" or "hub_height" or "gear_bevel" or "torus_inner_ratio" ||
                        (field == "radius" && generator == "Rounded box") ? 0 : .001;
                    double maximum = field is "inner_ratio" or "torus_inner_ratio" ? .99 : field == "curve_steps" ? 12 :
                        integer ? (field is "teeth" or "steps" ? 64 : field == "segments" && generator == "Rounded box" ? 32 : 128) :
                        field == "radius" && generator == "Rounded box" ? Math.Max(.001, .5 * Math.Min(size.X, Math.Min(size.Y, size.Z))) : 100;
                    if(generator=="Bolt"&&field=="segments"){minimum=6;maximum=126;value=Math.Clamp(Math.Round(value/6)*6,minimum,maximum);}
                    if(generator=="Capsule"&&field=="height")
                    {
                        minimum=Math.Max(.001,parameters.GetValueOrDefault("radius",.5).AsDouble()*2);
                        maximum=Math.Max(200,minimum);
                    }
                    if (generator == "Gear")
                    {
                        double radius=Math.Max(.001,parameters.GetValueOrDefault("radius",.5).AsDouble());
                        double height=Math.Max(.001,parameters.GetValueOrDefault("height",1.0).AsDouble());
                        double bevel=Math.Clamp(parameters.GetValueOrDefault("gear_bevel",0.0).AsDouble(),0,Math.Min(height*.49,radius*.2));
                        bool specialized=bevel>.00001||parameters.GetValueOrDefault("hub_height",0.0).AsDouble()>.00001;
                        double inner=radius-bevel;
                        double bore=Math.Clamp(parameters.GetValueOrDefault("hole",0.0).AsDouble(),0,inner*.9);
                        if(field=="gear_bevel")maximum=Math.Min(height*.49,radius*.2);
                        else if(field=="hole")maximum=specialized?inner*.9:radius*.95;
                        else if(field=="hub_radius"&&specialized)
                        {minimum=Math.Max(inner*.02,bore*1.05);maximum=inner*.98;}
                    }
                    double step=generator=="Bolt"&&field=="segments"?6:integer?1:field=="gear_bevel"?.0001:(field is "hole" or "hub_radius")?.001:.01;
                    Number(workspace, properties, field.Capitalize(), Math.Clamp(value,minimum,maximum), minimum, maximum, step,
                        next => parameter_value(workspace, next, id, field, dimensions));
                }
                if (generator == "Tube" && parameters.TryGetValue("path", out var curvePath)) TubePathFields(workspace, properties, id, curvePath.AsVector3Array());
                AddButton(properties, "Make editable mesh", () => Action(Session(workspace), "Make editable", () =>
                {
                    var current = EditableItem(workspace, id);
                    if (current != null) current.Set("generator", "");
                }));
            }
            properties.AddChild(new Label { Text = mesh != null ? mesh.Call("_vertex_count").AsInt32() + " vertices · " + mesh.Get("faces").AsGodotArray().Count + " faces" : item.Get("is_skeleton").AsBool() ? "Skeleton · " + item.Get("bones").AsGodotArray().Count + " bones" : "Group / transform" }); if (item.Get("skin_mesh").As<Mesh>() != null || item.Get("binding").As<Resource>() != null) Label(properties, "Rigged mesh · topology preserved\nQuick Rig → Pose / Weight to edit"); Label(properties, "PRECISION"); Number(workspace, properties, "Grid", canvas.Get("grid_step").AsDouble(), .01, 100, .01, value => { canvas.Set("grid_step", value); canvas.Call("rebuild_grid"); });
            var snap = new OptionButton(); foreach (string name in new[] { "Grid", "Vertex", "Edge", "Surface", "Origin" }) snap.AddItem(name); snap.Select(Array.IndexOf(new[] { "Grid", "Vertex", "Edge", "Surface", "Origin" }, canvas.Get("snap_kind").AsString())); properties.AddChild(snap); snap.ItemSelected += index => { canvas.Set("snap_kind", snap.GetItemText((int)index)); workspace.Set("_refresh_pending", true); }; if (canvas.Get("snap_kind").AsString() == "Surface") { var align = new CheckButton { Text = "Align to surface normal", ButtonPressed = canvas.Get("align_surface").AsBool() }; properties.AddChild(align); align.Toggled += next => canvas.Set("align_surface", next); }
            AddButton(properties, "Center origin", () => workspace.Call("run_command", "Center origin")); AddButton(properties, "Frame selected", () => canvas.Call("frame", false)); workspace.Call("_build_modifiers", item); workspace.Call("_build_surfaces", item);
        }
        finally { workspace.Set("_syncing", false); }
    }
    private void BuildStructure(Control workspace, Resource item, Node properties)
    {
        var role = new OptionButton
        {
            FitToLongestItem = false,
            TooltipText = "Set the structural role for scene physics. Use the Scene Structure controls to edit strength, pivots and timed failures."
        };
        role.AddItem("Structure: off");
        foreach (Variant name in KiwiStructure.Roles)
            role.AddItem(name.AsString());
        var data = item.Get("structural").AsGodotDictionary();
        var enabledKey = new StringName("structure_enabled");
        var roleKey = new StringName("structure_role");
        var connectionsKey = new StringName("structure_connections");
        int savedRole = data.TryGetValue(roleKey, out var saved) ? saved.AsInt32() : 0;
        role.Select(data.TryGetValue(enabledKey, out var enabled) && enabled.AsBool()
            ? Math.Clamp(savedRole, 0, KiwiStructure.Roles.Count - 1) + 1
            : 0);
        properties.AddChild(role);
        string id = item.Get("id").AsString();
        role.ItemSelected += index => Action(Session(workspace), "Structural support role", () =>
        {
            var current = EditableItem(workspace, id);
            if (current == null) return;
            var structural = current.Get("structural").AsGodotDictionary();
            structural[enabledKey] = index > 0;
            structural[roleKey] = Math.Max(0, index - 1);
        });
        AddButton(properties, "Connect selected components", () =>
        {
            var session = Session(workspace); string[] ids = session.Get("selected").AsGodotArray<string>().ToArray(); if (ids.Length < 2) return;
            Action(session, "Connect model structure", () =>
            {
                var lookup = ModelDocumentOperations.Lookup(session.Get("document").As<Resource>());
                if (!lookup.TryGetValue(ids[0], out var first) || first.Get("mesh").As<Resource>() == null ||
                    !ModelDocumentOperations.Accessible(lookup, first, true))
                { Status(workspace, "Select visible, unlocked meshes to connect."); return; }
                foreach (string selectedId in ids.Skip(1))
                    if (!lookup.TryGetValue(selectedId, out var selectedItem) || selectedItem.Get("mesh").As<Resource>() == null ||
                        !ModelDocumentOperations.Accessible(lookup, selectedItem, true))
                    { Status(workspace, "Select visible, unlocked meshes to connect."); return; }
                foreach (string selectedId in ids)
                    if (!RigBindingGeometry.ValidTransform(ModelDocumentOperations.WorldTransform(lookup, lookup[selectedId])))
                    { Status(workspace, "Each connected mesh needs a finite, nonzero transform."); return; }
                foreach (string otherId in ids.Skip(1))
                {
                    if (!lookup.TryGetValue(otherId, out var other) || first.Get("mesh").As<Resource>() == null || other.Get("mesh").As<Resource>() == null)
                        continue;
                    Transform3D a = ModelDocumentOperations.WorldTransform(lookup, first), b = ModelDocumentOperations.WorldTransform(lookup, other);
                    Vector3 point = (a.Origin + b.Origin) * .5f;
                    var structural = first.Get("structural").AsGodotDictionary();
                    structural[enabledKey] = true;
                    other.Get("structural").AsGodotDictionary()[enabledKey] = true;
                    var connections = structural.TryGetValue(connectionsKey, out var found) ? found.AsGodotDictionary() : new Settings();
                    structural[connectionsKey] = connections;
                    connections[Guid.NewGuid().ToString("N")] = KiwiStructure.connection(otherId, a.AffineInverse() * point, b.AffineInverse() * point);
                }
            });
        });
    }
}
