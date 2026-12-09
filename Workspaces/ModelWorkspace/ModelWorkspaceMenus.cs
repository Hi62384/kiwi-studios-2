using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

public partial class ModelWorkspaceOperations
{
    private static readonly string[] DrawTools = { "Draw Box", "Draw Cylinder", "Draw Tube", "Draw Box on surface", "Draw Cylinder on surface", "Cut Box on surface", "Cut Cylinder on surface", "Draw Sketch on surface", "Cut Sketch on surface" };
    public bool matches(string query, string label)
    { int at = 0; string text = label.ToLowerInvariant(); foreach (char letter in query.ToLowerInvariant()) { at = text.IndexOf(letter, at); if (at < 0) return false; at++; } return true; }
    private void Choice(Control workspace, string heading, IEnumerable<string> choices, Action<string> chosen, Action? release = null)
    {
        var labels = choices.ToArray(); var popup = new PopupPanel(); var style = new StyleBoxFlat { BgColor = new Color("13212d"), BorderColor = new Color("4b8e83"), ContentMarginLeft = 12, ContentMarginRight = 12, ContentMarginTop = 12, ContentMarginBottom = 12 }; style.SetBorderWidthAll(1); style.SetCornerRadiusAll(10); popup.AddThemeStyleboxOverride("panel", style); workspace.AddChild(popup);
        var column = new VBoxContainer { CustomMinimumSize = new Vector2(340, 0) }; popup.AddChild(column); workspace.Call("_label", column, heading); var search = new LineEdit { PlaceholderText = "Search…" }; column.AddChild(search); var scroll = new ScrollContainer { CustomMinimumSize = new Vector2(0, 330) }; column.AddChild(scroll); var list = new VBoxContainer { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill }; scroll.AddChild(list);
        var visibleChoices = new List<string>();
        int highlighted = 0;
        void Activate(string label) { popup.Hide(); chosen(label); }
        void Highlight()
        {
            for (int index = 0; index < list.GetChildCount(); index++)
                if (list.GetChild(index) is Button button)
                    button.Modulate = index == highlighted ? new Color(0.62f, 1f, 0.91f) : Colors.White;
        }
        void Rebuild(string query)
        {
            foreach (Node child in list.GetChildren()) { list.RemoveChild(child); child.QueueFree(); }
            visibleChoices.Clear(); highlighted = 0;
            foreach (string label in labels) if (matches(query, label)) { visibleChoices.Add(label); var button = new Button { Text = label, CustomMinimumSize = new Vector2(0, 28) }; list.AddChild(button); button.Pressed += () => Activate(label); }
            Highlight();
        }
        search.GuiInput += input =>
        {
            if (input is not InputEventKey key || !key.Pressed || key.Echo || visibleChoices.Count == 0) return;
            if (key.Keycode is Key.Up or Key.Down)
            {
                highlighted = Math.Clamp(highlighted + (key.Keycode == Key.Down ? 1 : -1), 0, visibleChoices.Count - 1);
                Highlight();
                if (list.GetChild(highlighted) is Control item) scroll.EnsureControlVisible(item);
                search.AcceptEvent();
            }
            else if (key.Keycode is Key.Enter or Key.KpEnter)
            {
                string label = visibleChoices[highlighted];
                search.AcceptEvent();
                Activate(label);
            }
        };
        search.TextChanged += Rebuild; Rebuild(""); popup.PopupHide += popup.QueueFree; if (release != null) popup.TreeExiting += release; popup.PopupCentered(new Vector2I(360, 420)); search.GrabFocus();
    }
    public void choice_menu(Control workspace, string heading, Godot.Collections.Array choices, RefCounted callback)
    { Choice(workspace, heading, choices.Select(value => value.AsString()), value => callback.Call("invoke", value), () => callback.Call("release")); }
    private static string[] Choices(Settings schema, string key) => schema[key].AsGodotArray().Select(value => value.AsString()).ToArray();
    public void create_menu(Control workspace)
    {
        var schema = workspace.Call("_command_choices").AsGodotDictionary();
        var choices = Choices(schema, "shapes").ToList();
        choices.AddRange(DrawTools);
        using (var natural = new ModelNaturalSettings()) choices.AddRange(natural.kinds().Select(value => value.AsString()));
        using (var clusters = new ModelNaturalCluster()) choices.AddRange(clusters.kinds().Select(value => value.AsString()));
        choices.Add("Building");
        var architecture = GD.Load<CSharpScript>("res://Workspaces/EnvironmentWorkspace/architecture/KiwiArchitecturalComponent.cs");
        if (architecture != null)
            choices.AddRange(architecture.Call("kinds").AsGodotArray().Select(value => value.AsString()));
        var session = Session(workspace);
        var canvas = workspace.Get("canvas").As<Control>();
        Choice(workspace, "CREATE GEOMETRY", choices, kind =>
        {
            // The user may have switched documents while this popup was open.
            // Do not insert geometry into a different model accidentally.
            if (!GodotObject.IsInstanceValid(workspace) || !GodotObject.IsInstanceValid(canvas) ||
                !GodotObject.IsInstanceValid(session) || Session(workspace) != session) return;
            if (DrawTools.Contains(kind))
                canvas.Call("start_creation", kind.StartsWith("Draw ", StringComparison.Ordinal) ? kind[5..] : kind);
            else session.Call("add", kind, new Settings(), canvas.Get("target"));
            canvas.Call("request_sync"); canvas.GrabFocus();
        });
    }
    public void deform_menu(Control workspace)
    {
        var canvas = workspace.Get("canvas").As<KiwiModelViewport>();
        var popup = new PopupPanel { Name = "DeformBrushOptions" };
        var style = new StyleBoxFlat { BgColor = new Color("13212d"), BorderColor = new Color("4b8e83"), ContentMarginLeft = 12, ContentMarginRight = 12, ContentMarginTop = 12, ContentMarginBottom = 12 };
        style.SetBorderWidthAll(1); style.SetCornerRadiusAll(10); popup.AddThemeStyleboxOverride("panel", style); workspace.AddChild(popup);
        var column = new VBoxContainer { CustomMinimumSize = new Vector2(300, 0) }; popup.AddChild(column);
        workspace.Call("_label", column, "DEFORM BRUSH");
        foreach (string kind in new[] { "Grab", "Inflate", "Smooth", "Relax", "Flatten", "Pinch", "Off" })
        {
            var button = new Button { Text = (kind == canvas.sculpt ? "✓  " : "") + kind, CustomMinimumSize = new Vector2(0, 28) }; column.AddChild(button);
            button.Pressed += () =>
            {
                canvas.cancel_sculpt();
                if(canvas._extruding)canvas.finish_extrusion(true);
                else if(canvas._drag)canvas.finish_transform(true);
                canvas.sculpt = kind == "Off" ? "" : kind;
                if(canvas.sculpt.Length>0)canvas.push_pull=false;
                if(canvas.sculpt.Length>0&&canvas.rig_tool is KiwiRigViewport rig && rig.editor is { } editor)
                {
                    rig.finish(true);
                    editor.enabled=false;
                }
                popup.Hide(); workspace.Call("_refresh"); canvas.Call("request_sync"); canvas.GrabFocus();
            };
        }
        var remesh = new CheckBox { Text = "Remesh after each stroke", ButtonPressed = canvas.sculpt_remesh,
            TooltipText = "Runs the bounded voxel remesher before the stroke is committed, so Undo restores both the sculpt and remesh." };
        column.AddChild(remesh);
        canvas.sculpt_remesh_resolution = Math.Clamp(canvas.sculpt_remesh_resolution, 16, 48);
        var resolution = new SpinBox { MinValue = 16, MaxValue = 48, Step = 4, Value = canvas.sculpt_remesh_resolution,
            Prefix = "Resolution ", Editable = true, TooltipText = "Higher values retain smaller detail and use more processing and memory." };
        resolution.Editable = canvas.sculpt_remesh;
        column.AddChild(resolution);
        remesh.Toggled += enabled => { canvas.sculpt_remesh = enabled; resolution.Editable = enabled; };
        resolution.ValueChanged += value => canvas.sculpt_remesh_resolution = Math.Clamp((int)Math.Round(value), 16, 48);
        popup.PopupHide += popup.QueueFree;
        popup.PopupCentered(new Vector2I(320, 0));
    }
    public void command_search(Control workspace)
    {
        var schema = workspace.Call("_command_choices").AsGodotDictionary();
        var commands = workspace.Get("_recent").AsGodotArray<string>().ToList();
        var included = new HashSet<string>(commands, StringComparer.Ordinal);
        void Add(string command) { if (included.Add(command)) commands.Add(command); }
        foreach (string command in Choices(schema, "operations")) Add(command);
        foreach (string shape in Choices(schema, "shapes")) Add("Add " + shape);
        foreach (string command in DrawTools) Add(command);
        foreach (Variant value in new ModelNaturalSettings().kinds()) Add("Add " + value.AsString());
        foreach (Variant value in new ModelNaturalCluster().kinds()) Add("Add " + value.AsString());
        Add("Add Building");
        var architecture = GD.Load<CSharpScript>("res://Workspaces/EnvironmentWorkspace/architecture/KiwiArchitecturalComponent.cs");
        if (architecture != null)
            foreach (Variant value in architecture.Call("kinds").AsGodotArray()) Add("Add " + value.AsString());
        foreach (string command in new[] { "Quick Rig", "Draw Bones", "Rig Pose", "Weight Paint", "Bind Rig", "Rig Templates" }) Add(command);
        foreach (string modifier in Choices(schema, "modifiers")) Add("Modifier: " + modifier);
        Choice(workspace, "MODELING COMMANDS", commands, command => workspace.Call("run_command", command));
    }
    private void MirrorDuplicateMenu(Control workspace)
    {
        var session=Session(workspace);
        string[] selected=session.Get("selected").AsGodotArray<string>().ToArray();
        if(selected.Length==0){Status(workspace,"Select components to mirror.");return;}
        var dialog=new ConfirmationDialog {Title="Mirror Duplicate",OkButtonText="Duplicate"};
        var column=new VBoxContainer {CustomMinimumSize=new Vector2(260,0)};dialog.AddChild(column);
        Label(column,"World mirror plane");
        var axis=new OptionButton();foreach(string name in new[]{"X axis","Y axis","Z axis"})axis.AddItem(name);axis.Select(0);column.AddChild(axis);
        var offset=new SpinBox {Prefix="Plane offset ",MinValue=-10000,MaxValue=10000,Step=.01,AllowLesser=true,AllowGreater=true};column.AddChild(offset);
        workspace.AddChild(dialog);
        dialog.Confirmed+=()=>
        {
            if(GodotObject.IsInstanceValid(workspace)&&Session(workspace)==session&&
               session.Get("selected").AsGodotArray<string>().SequenceEqual(selected))
                Status(workspace,session.Call("mirror_duplicate",axis.Selected,offset.Value).AsString());
            else if(GodotObject.IsInstanceValid(workspace))Status(workspace,"The selection changed; open Mirror Duplicate again.");
            dialog.QueueFree();
        };
        dialog.Canceled+=dialog.QueueFree;dialog.CloseRequested+=dialog.QueueFree;
        dialog.PopupCentered(new Vector2I(300,0));
    }
    private void AlignmentMenu(KiwiModelWorkspace workspace)
    {
        var commands = new (string Label, ModelSessionEdits.Alignment Mode, int Axis)[]
        {
            ("Align centers", ModelSessionEdits.Alignment.Center, -1),
            ("Align X centers", ModelSessionEdits.Alignment.Center, 0),
            ("Align Y centers", ModelSessionEdits.Alignment.Center, 1),
            ("Align Z centers", ModelSessionEdits.Alignment.Center, 2),
            ("Align left bounds", ModelSessionEdits.Alignment.MinimumFace, 0),
            ("Align right bounds", ModelSessionEdits.Alignment.MaximumFace, 0),
            ("Align bottom bounds", ModelSessionEdits.Alignment.MinimumFace, 1),
            ("Align top bounds", ModelSessionEdits.Alignment.MaximumFace, 1),
            ("Align −Z bounds", ModelSessionEdits.Alignment.MinimumFace, 2),
            ("Align +Z bounds", ModelSessionEdits.Alignment.MaximumFace, 2),
            ("Place left of reference", ModelSessionEdits.Alignment.PlaceBefore, 0),
            ("Place right of reference", ModelSessionEdits.Alignment.PlaceAfter, 0),
            ("Place below reference", ModelSessionEdits.Alignment.PlaceBefore, 1),
            ("Place above reference", ModelSessionEdits.Alignment.PlaceAfter, 1),
            ("Place on −Z side", ModelSessionEdits.Alignment.PlaceBefore, 2),
            ("Place on +Z side", ModelSessionEdits.Alignment.PlaceAfter, 2),
            ("Match orientation", ModelSessionEdits.Alignment.Orientation, -1),
            ("Match dimensions", ModelSessionEdits.Alignment.Dimensions, -1),
            ("Match world bounds", ModelSessionEdits.Alignment.WorldDimensions, -1),
            ("Distribute along X", ModelSessionEdits.Alignment.Distribute, 0),
            ("Distribute along Y", ModelSessionEdits.Alignment.Distribute, 1),
            ("Distribute along Z", ModelSessionEdits.Alignment.Distribute, 2),
            ("Equal gaps along X", ModelSessionEdits.Alignment.EqualGaps, 0),
            ("Equal gaps along Y", ModelSessionEdits.Alignment.EqualGaps, 1),
            ("Equal gaps along Z", ModelSessionEdits.Alignment.EqualGaps, 2),
            ("Place last selected between the other two", ModelSessionEdits.Alignment.Between, -1)
        };
        var session = workspace.session;
        string reference = session.primary()?.title ?? "Last selected";
        Choice(workspace, $"Align to {reference} or distribute", commands.Select(command => command.Label), name =>
        {
            if (workspace.session != session) return;
            var command = commands.First(item => item.Label == name);
            Status(workspace, session.AlignComponents(command.Mode, command.Axis));
            workspace.canvas.GrabFocus();
        });
    }
    public void run_command(Control workspace, string command)
    {
        if (command == "Search") { workspace.Call("command_search"); return; }
        var recent = workspace.Get("_recent").AsGodotArray<string>();
        recent.Remove(command);
        recent.Insert(0, command);
        while (recent.Count > 8) recent.RemoveAt(recent.Count - 1);
        var rig = workspace.Get("rig_ui").As<RefCounted>();
        if(command=="Mirror duplicate…"){MirrorDuplicateMenu(workspace);return;}
        switch (command) { case "Quick Rig": rig.Call("quick_rig"); return; case "Draw Bones": rig.Call("set_mode", "Draw"); return; case "Rig Pose": rig.Call("set_mode", "Pose"); return; case "Weight Paint": rig.Call("set_mode", "Weight"); return; case "Bind Rig": rig.Call("bind_async", rig.Get("method")); return; case "Rig Templates": rig.Call("templates"); return; }
        if (command == "Open UV Editor") { open_uv_editor(workspace); return; }
        var session = Session(workspace); var canvas = workspace.Get("canvas").As<Control>();
        string edit = command == "Repeat operation" ? workspace.Get("_last_geometry").AsString() : command;
        if(command=="Repeat operation"&&edit.Length==0)
        {Status(workspace,"No geometry operation to repeat yet.");return;}
        int[] originalElements = session.Get("elements").AsInt32Array();
        bool weightedEdit = edit is "Shade smooth" or "Shade flat" || session.Get("mode").AsString() == "Object" && (edit is "Weld" or "Smooth" or "Bevel" or "Triangles to Quads" or "Quadrangulate" or "Subdivide" or "Voxel Remesh" or "Quad Remesh" or "Flip normals" or "Make winding consistent" or "Unwrap UV (face atlas)" or "Unwrap UV (seams)") ||
            session.Get("mode").AsString() == "Edge" && (edit is "Mark hard edges" or "Mark smooth edges" or "Subdivide" or "Connect edges" or "Collapse edges" or "Bridge edges" or "Slide edge" or "Extrude" or "Bevel") ||
            session.Get("mode").AsString() == "Face" && (edit is "Inset" or "Extrude" or "Extrude individual" or "Subdivide" or "Triangles to Quads" or "Quadrangulate" or "Separate faces" or "Flip normals" or "Bevel") ||
            session.Get("mode").AsString() == "Vertex" && edit == "Connect vertices" ||
            (session.Get("mode").AsString() is "Vertex" or "Edge" or "Face") && (edit is "Weld" or "Smooth");
        if (new[] { "Extrude", "Extrude individual", "Inset", "Bevel", "Bridge edges", "Collapse edges", "Slide edge", "Subdivide",
            "Triangles to Quads", "Quadrangulate", "Voxel Remesh", "Quad Remesh", "Connect vertices", "Connect edges", "Weld", "Smooth", "Shade smooth", "Shade flat", "Flip normals", "Make winding consistent", "Mark hard edges", "Mark smooth edges", "Unwrap UV (seams)", "Unwrap UV (face atlas)", "Separate faces",
            "Join meshes", "Center origin", "Repeat operation" }.Contains(command) ||
            command.StartsWith("Boolean ", StringComparison.Ordinal) || command.StartsWith("Modifier: ", StringComparison.Ordinal))
        {
            var selected = session.Get("selected").AsGodotArray<string>();
            if (!weightedEdit || selected.Count != 1)
            {
                var lookup = ModelDocumentOperations.Lookup(session.Get("document").As<Resource>());
                foreach (string id in selected)
                {
                    if (!lookup.TryGetValue(id, out var item) ||
                        item.Get("skin_mesh").As<Mesh>() == null && item.Get("binding").As<Resource>() == null)
                        continue;
                    Status(workspace, "For other topology operations, detach the mesh from its armature in Rigging.");
                    return;
                }
            }
        }
        if (canvas is KiwiModelViewport mirrorCanvas && mirrorCanvas.transform_symmetry is >= 0 and < 3 &&
            edit is "Extrude" or "Extrude individual" or "Inset" or "Bevel" or "Subdivide" or "Weld" or "Smooth" or "Flip normals" or "Mark hard edges" or "Mark smooth edges" or "Collapse edges" or "Triangles to Quads" or "Quadrangulate" or "Delete" or "Duplicate" or "Separate faces")
            if (!ExpandMirrorSelection(mirrorCanvas)) return;
        bool immediateMirrorGesture = command is "Subdivide" or "Smooth" or "Flip normals" or "Mark hard edges" or "Mark smooth edges" or "Collapse edges" or "Triangles to Quads" or "Delete" or "Duplicate" or "Separate faces" or "Repeat operation" &&
            !originalElements.SequenceEqual(session.Get("elements").AsInt32Array());
        if (immediateMirrorGesture)
        {
            int[] expanded = session.Get("elements").AsInt32Array();
            session.Set("elements", originalElements);
            session.Call("begin");
            session.Set("elements", expanded);
        }
        if (command.StartsWith("Add ", StringComparison.Ordinal)) session.Call("add", command[4..], new Settings(), canvas.Get("target"));
        else if (command.StartsWith("Draw ", StringComparison.Ordinal)) canvas.Call("start_creation", command[5..]);
        else if (command.StartsWith("Cut ", StringComparison.Ordinal) && DrawTools.Contains(command)) canvas.Call("start_creation", command);
        else if (command.StartsWith("Modifier: ", StringComparison.Ordinal))
        {
            Action(session, command, () =>
            {
                // The transaction may restore a canceled viewport gesture.
                // Re-resolve the mesh and its inherited lock state afterwards.
                var document = session.Get("document").As<Resource>();
                var item = session.Call("primary").As<Resource>();
                if (item == null || item.Get("mesh").As<Resource>() == null ||
                    !ModelDocumentOperations.Accessible(ModelDocumentOperations.Lookup(document), item, true))
                { Status(workspace, "Select a visible, unlocked mesh to add a modifier."); return; }
                if (item.Get("binding").As<Resource>() != null || item.Get("skin_mesh").As<Mesh>() != null)
                { Status(workspace, "Detach the mesh from its armature before changing modifiers."); return; }
                item.Get("modifiers").AsGodotArray().Add(new Settings { ["type"] = command[10..], ["enabled"] = true, ["amount"] = .2, ["axis"] = 0, ["count"] = 2 });
            });
        }
        else switch (command)
        {
            case "Align and distribute" when workspace is KiwiModelWorkspace model: AlignmentMenu(model); return;
            case "Align face to surface":
                if (session.Get("mode").AsString() != "Face" || session.Get("elements").AsInt32Array().Length != 1)
                    Status(workspace, "Select one face in Face mode, then choose a target surface.");
                else canvas.Call("start_creation", "Align face");
                break;
            case "Project vertices to surface":
                if (session.Get("mode").AsString() != "Vertex" || session.Get("elements").AsInt32Array().Length == 0)
                    Status(workspace, "Select vertices, then choose the reference surface.");
                else canvas.Call("start_creation", "Project vertices");
                break;
            case "Retopology face": canvas.Call("start_creation", "Retopology face"); break;
            case "Refit retopology mesh": canvas.Call("start_creation", "Refit retopology"); break;
            case "Live retopology fit" when canvas is KiwiModelViewport fit:
                ShowRetopologyFit(workspace, fit);
                break;
            case "Retopology surface offset" when canvas is KiwiModelViewport retopology:
                if (retopology.RetopologyPoints.Count > 0)
                {
                    Status(workspace, "Finish or cancel the current face before changing the surface offset.");
                    break;
                }
                var dialog = new ConfirmationDialog { Title = "Retopology Surface Offset", OkButtonText = "Apply" };
                var offset = new SpinBox { MinValue = -100, MaxValue = 100, Step = .001, Prefix = "Surface offset ",
                    Value = retopology.RetopologyOffset,
                    TooltipText = "Move new points along the reference surface normal, in world units." };
                dialog.AddChild(offset);
                workspace.AddChild(dialog);
                dialog.Confirmed += () =>
                {
                    retopology.RetopologyOffset = (float)offset.Value;
                    dialog.QueueFree();
                };
                dialog.Canceled += dialog.QueueFree;
                dialog.CloseRequested += dialog.QueueFree;
                dialog.PopupCentered(new Vector2I(310, 0));
                break;
            case "Extrude": case "Extrude individual": case "Inset": case "Bevel": case "Slide edge": case "Weld": case "Voxel Remesh": case "Quadrangulate": case "Quad Remesh": operation_dialog(workspace, command, originalElements); break;
            case "Bridge edges": case "Collapse edges": case "Subdivide": case "Triangles to Quads": case "Connect vertices": case "Connect edges": case "Smooth": case "Shade smooth": case "Shade flat": case "Flip normals": case "Make winding consistent": case "Mark hard edges": case "Mark smooth edges": case "Unwrap UV (seams)": case "Unwrap UV (face atlas)":
                string editError = session.Call("edit_mesh", command, .3, false).AsString();
                Status(workspace, editError);
                if (editError.Length == 0)
                {
                    workspace.Set("_last_geometry", command);
                    workspace.Set("_last_amount", .3);
                }
                break;
            case "Duplicate" when session.Get("mode").AsString() == "Face":
                if (!session.Call("duplicate_faces", false).AsBool())
                {
                    string error = session.Get("last_edit_error").AsString();
                    Status(workspace, error.Length > 0 ? error : "Select faces on an unlocked, unbound mesh.");
                }
                break;
            case "Duplicate": session.Call("duplicate_selected", false); break; case "Delete": Status(workspace, session.Call("delete_selected").AsString()); break; case "Parent": session.Call("parent_selected", false); break; case "Group": session.Call("group_selected"); Status(workspace, session.Get("last_edit_error").AsString()); break; case "Ungroup": session.Call("ungroup_selected"); Status(workspace, session.Get("last_edit_error").AsString()); break; case "Unparent": session.Call("parent_selected", true); break; case "Join meshes": session.Call("join_selected"); Status(workspace, session.Get("last_edit_error").AsString()); break; case "Separate faces": workspace.Call("_separate"); break; case "Center origin": workspace.Call("_center_origin"); break; case "Frame selected": canvas.Call("frame", false); break; case "Frame all": canvas.Call("frame", true); break;
            case "Repeat operation": Status(workspace, session.Call("edit_mesh", workspace.Get("_last_geometry"), workspace.Get("_last_amount"), false,workspace.Get("_last_bevel_segments").AsInt32(),workspace.Get("_last_bevel_shape").AsDouble()).AsString()); break;
            case "Select edge loop": case "Select edge ring": case "Select boundary edges": case "Select hard edges": case "Select non-manifold edges": case "Select winding conflicts": selection(workspace, command); break;
            default: if (command.StartsWith("Boolean ", StringComparison.Ordinal)) workspace.Call("_boolean", command); else if (new[] { "Select all", "Invert selection", "Select connected", "Grow selection", "Shrink selection", "Select similar normals", "Select material" }.Contains(command)) workspace.Call("_selection", command); break;
        }
        if (immediateMirrorGesture && session.Get("_gesture").AsGodotDictionary().Count > 0) session.Call("cancel");
        workspace.Set("_refresh_pending", true); canvas.GrabFocus();
    }
}
