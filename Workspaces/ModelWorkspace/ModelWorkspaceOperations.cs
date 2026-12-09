using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using Settings = Godot.Collections.Dictionary;

public partial class ModelWorkspaceOperations : RefCounted
{
    private static Signal FileJob(Control workspace, string mode, string destination = "")
    { var job = new ModelWorkspaceFileJob(); workspace.AddChild(job); job.start(workspace, mode, destination); return new Signal(job, ModelWorkspaceFileJob.SignalName.completed); }
    public Signal open_dialog(Control workspace) => FileJob(workspace, "open");
    public Signal load_material(Control workspace) => FileJob(workspace, "material");
    public Signal save_material(Control workspace, string componentId, int slot)
    {
        var job = new ModelWorkspaceFileJob(); workspace.AddChild(job); job.start_material(workspace, componentId, slot);
        return new Signal(job, ModelWorkspaceFileJob.SignalName.completed);
    }
    public Signal save(Control workspace) => FileJob(workspace, "save");
    public Signal save_as(Control workspace) => FileJob(workspace, "save_as");
    public Signal save_to_clipboard(Control workspace) => FileJob(workspace, "clipboard");
    public Signal save_to(Control workspace, string destination) => FileJob(workspace, "save_to", destination);
    public Signal to_scene_after_save(Control workspace) => FileJob(workspace, "scene");
    public Signal boolean(Control workspace, string command)
    {
        var active = workspace.GetChildren().OfType<ModelWorkspaceBooleanJob>().FirstOrDefault(job => job.Running);
        if (active != null) return new Signal(active, ModelWorkspaceBooleanJob.SignalName.completed);
        var job = new ModelWorkspaceBooleanJob(); workspace.AddChild(job); job.start(workspace, command);
        return new Signal(job, ModelWorkspaceBooleanJob.SignalName.completed);
    }
    private readonly ModelSelection _selection = new();
    private readonly ModelGeometryOperations _geometry = new();
    private readonly ModelComponentOperations _components = new();
    private readonly ModelMeshOperations _meshes = new();
    private static RefCounted Session(Control workspace) => workspace.Get("session").As<RefCounted>();
    private static void Status(Control workspace, string text) => workspace.Get("status").As<Label>().Text = text;
    private static void Action(RefCounted session, string label, Action operation) { session.Call("begin"); try { operation(); session.Call("commit", label); } catch { session.Call("cancel"); throw; } }
    public void selection(Control workspace, string command)
    {
        var session = Session(workspace); string mode = session.Get("mode").AsString(); var item = session.Call("primary").As<Resource>();
        if (command is "Select boundary edges" or "Select hard edges" or "Select non-manifold edges" or "Select winding conflicts")
        {
            if (mode != "Edge" || item?.Get("mesh").As<Resource>() is not Resource boundaryMesh)
            {
                Status(workspace, "Switch to Edge (3) and select a mesh first.");
                return;
            }
            var snapshot = new ModelMeshOperations.Snapshot(boundaryMesh);
            var edges = ModelGeometryOperations.Edges(snapshot.Faces);
            var hard = new HashSet<(int, int)>();
            for (int index = 0; index + 1 < snapshot.HardEdges.Length; index += 2)
                hard.Add((Math.Min(snapshot.HardEdges[index], snapshot.HardEdges[index + 1]),
                    Math.Max(snapshot.HardEdges[index], snapshot.HardEdges[index + 1])));
            bool WindingConflict(ModelGeometryOperations.Edge edge)
            {
                if (edge.Faces.Count != 2) return false;
                bool Direction(int faceIndex)
                {
                    int[] face = snapshot.Faces[faceIndex];
                    int corner = Array.IndexOf(face, edge.A);
                    return corner >= 0 && face[(corner + 1) % face.Length] == edge.B;
                }
                return Direction(edge.Faces[0]) == Direction(edge.Faces[1]);
            }
            session.Set("elements", Enumerable.Range(0, edges.Count).Where(index => command switch
            {
                "Select boundary edges" => edges[index].Faces.Count == 1,
                "Select non-manifold edges" => edges[index].Faces.Count != 2,
                "Select winding conflicts" => WindingConflict(edges[index]),
                _ => hard.Contains((edges[index].A, edges[index].B))
            }).ToArray());
            session.EmitSignal("changed");
            Status(workspace, command switch
            {
                "Select boundary edges" => "Selected the mesh boundary edges.",
                "Select non-manifold edges" => "Selected open and over-connected edges.",
                "Select winding conflicts" => "Selected edges whose neighboring faces have conflicting winding.",
                _ => "Selected the marked hard edges."
            });
            return;
        }
        if (command is "Select edge loop" or "Select edge ring")
        {
            int[] seeds = session.Get("elements").AsInt32Array();
            if (mode != "Edge" || seeds.Length == 0 || item?.Get("mesh").As<Resource>() is not Resource edgeMesh)
            {
                Status(workspace, "Switch to Edge (3) and select an edge first.");
                return;
            }

            var faces = new ModelMeshOperations.Snapshot(edgeMesh).Faces;
            var edges = ModelGeometryOperations.Edges(faces);
            session.Set("elements", ModelSelection.TraceEdges(faces, edges, seeds, command == "Select edge ring"));
            session.EmitSignal("changed");
            return;
        }
        if (mode == "Object")
        {
            if (command != "Select all" && command != "Invert selection") { Status(workspace, "Switch to vertex, edge, or face selection (2–4) first."); return; }
            var selected = session.Get("selected").AsGodotArray<string>(); var old = new HashSet<string>(selected); selected.Clear(); var lookup = ModelDocumentOperations.Lookup(session.Get("document").As<Resource>());
            foreach (var other in lookup.Values) { string id = other.Get("id").AsString(); if (ModelDocumentOperations.Accessible(lookup, other, true) && (command != "Invert selection" || !old.Contains(id))) selected.Add(id); }
        }
        else if (item?.Get("mesh").As<Resource>() is Resource mesh)
        {
            var data = new ModelMeshOperations.Snapshot(mesh); int count = mode == "Vertex" ? data.Vertices.Length : mode == "Edge" ? ModelGeometryOperations.Edges(data.Faces).Count : data.Faces.Length; int[] old = session.Get("elements").AsInt32Array(); var selected = old.ToList();
            if (command == "Select all" || command == "Invert selection") { var previous = new HashSet<int>(old); selected = Enumerable.Range(0, count).Where(index => command == "Select all" || !previous.Contains(index)).ToList(); }
            else if ((command == "Select similar normals" || command == "Select material") && mode == "Face" && old.Length > 0)
            {
                var seeds=old.Where(index=>(uint)index<(uint)data.Faces.Length).Distinct().ToArray();
                if(seeds.Length==0){session.Set("elements",Array.Empty<int>());session.EmitSignal("changed");Status(workspace,"The face selection changed; select a face and try again.");return;}
                selected=seeds.ToList();var chosen=new HashSet<int>(seeds);
                if(command=="Select material")
                {
                    var materials=data.Materials;var selectedMaterials=new HashSet<int>(seeds.Select(index=>index<materials.Length?materials[index]:0));
                    for(int face=0;face<data.Faces.Length;face++)if(selectedMaterials.Contains(face<materials.Length?materials[face]:0)&&chosen.Add(face))selected.Add(face);
                }
                else
                {
                    // Imported meshes commonly repeat a normal thousands of
                    // times. Compare each distinct direction only once and
                    // avoid retesting faces already in the selection.
                    var referenceNormals=seeds.Select(data.Normal).Where(normal=>normal.IsFinite()&&normal.LengthSquared()>1e-12f).Select(normal=>normal.Normalized()).Distinct().ToArray();
                    var normalIndex=new ModelNormalSelection();foreach(var reference in referenceNormals)normalIndex.Add(reference);
                    for(int face=0;face<data.Faces.Length;face++)
                    {
                        if(chosen.Contains(face))continue;
                        var normal=data.Normal(face);if(!normal.IsFinite()||normal.LengthSquared()<1e-12f)continue;normal=normal.Normalized();
                        if(normalIndex.Matches(normal)&&chosen.Add(face))selected.Add(face);
                    }
                }
            }
            else selected = _selection.expand(mesh, mode, old, command).ToList(); session.Set("elements", selected.ToArray());
        }
        session.EmitSignal("changed");
    }
    public void separate(Control workspace)
    {
        var session=Session(workspace);
        Status(workspace,session.Call("separate_faces").AsString());
    }
    public void center_origin(Control workspace)
    {
        var session = Session(workspace);
        // begin() can cancel a viewport gesture and restore its snapshot,
        // replacing the selected component and mesh. Resolve both afterwards.
        Action(session, "Center origin", () =>
        {
            var item = session.Call("primary").As<Resource>();
            var mesh = item?.Get("mesh").As<Resource>();
            var lookup = ModelDocumentOperations.Lookup(session.Get("document").As<Resource>());
            if (mesh == null || !ModelDocumentOperations.Accessible(lookup, item, true))
            { Status(workspace, "Select a visible, unlocked mesh to center its origin."); return; }
            item!.Set("pivot", _meshes.bounds(mesh).GetCenter());
        });
    }
    public void view_command(Control workspace, int index)
    {
        var canvas = workspace.Get("canvas").As<Control>(); var camera = canvas.Get("camera").As<Camera3D>();
        void Toggle(string field) => canvas.Set(field, !canvas.Get(field).AsBool());
        switch (index)
        {
            case 0: canvas.Call("frame", false); break; case 1: canvas.Call("frame", true); break; case 2: camera.Projection = camera.Projection == Camera3D.ProjectionType.Perspective ? Camera3D.ProjectionType.Orthogonal : Camera3D.ProjectionType.Perspective; break;
            case 9: var grid = canvas.Get("grid").As<Node3D>(); grid.Visible = !grid.Visible; break; case 10: Toggle("show_edges"); break; case 11: Toggle("wireframe"); canvas.Call("request_sync"); break; case 12: Toggle("xray"); canvas.Call("request_sync"); break; case 13: Toggle("show_normals"); break;
            case 14: var hierarchy = workspace.Get("hierarchy").As<Control>(); hierarchy.Visible = !hierarchy.Visible; break; case 15: var inspector = workspace.Get("_inspector_tabs").As<Control>(); inspector.Visible = !inspector.Visible; break;
            default: canvas.Call("set_view", new[] { "Front", "Back", "Left", "Right", "Top", "Bottom" }[index - 3]); break;
        }
        canvas.Get("overlay").As<Control>().QueueRedraw();
    }
    public void operation_dialog(Control workspace, string kind, int[]? originalSelection = null)
    {
        var session = Session(workspace);
        bool weightedEdit = (kind is "Weld" or "Inset" or "Extrude" or "Extrude individual" or "Slide edge" or "Bevel" or "Quadrangulate") && session.Call("primary").As<Resource>() is KiwiModelComponent weightedComponent &&
            (weightedComponent.binding != null || weightedComponent.skin_mesh != null);
        bool weightedPreview=false;
        if(weightedEdit&&session.Call("primary").As<Resource>() is KiwiModelComponent
            { mesh: { } weightedMesh, geometry_source: null, binding: { source_mesh: ArrayMesh weightedSource, rigid_bone_id.Length: 0 } } weightedItem &&
            !ModelSessionEdits.HasActiveModifiers(weightedItem)&&weightedSource.GetBlendShapeCount()==0)
        {
            long renderVertices=0;
            for(int surface=0;surface<weightedSource.GetSurfaceCount();surface++)renderVertices+=weightedSource.SurfaceGetArrayLen(surface);
            // Weight transfer is CPU- and memory-intensive. Keep interactive
            // previews bounded; larger edits remain available via Apply.
            weightedPreview=renderVertices<=3000&&weightedMesh.faces.Count<=2000;
        }
        bool voxelRemesh = kind == "Voxel Remesh";
        bool quadRemesh = kind == "Quad Remesh";
        bool topologyRemesh = voxelRemesh || quadRemesh;
        bool weightedRemesh = topologyRemesh && session.Call("primary").As<Resource>() is KiwiModelComponent
            { binding: { rigid_bone_id.Length: 0 } };
        var popup = new PopupPanel { Name = "GeometryOperation" }; workspace.AddChild(popup); var fields = new VBoxContainer { CustomMinimumSize = new Vector2(300, 100) }; popup.AddChild(fields); workspace.Call("_label", fields, kind + (weightedPreview ? " · live weighted preview" : weightedEdit ? " · keep skin weights" : topologyRemesh ? " · topology changes" : " · live preview"));
        if(weightedEdit&&!weightedPreview)workspace.Call("_label",fields,"Apply to transfer weights; live preview is limited to smaller native meshes.");
        bool quadrangulate = kind == "Quadrangulate";
        var amount = new DragNumber();
        amount.Name = topologyRemesh ? "Resolution" : quadrangulate ? "Maximum normal angle" : "Distance";
        amount.MinValue = topologyRemesh ? 16 : quadrangulate ? 0 : kind == "Slide edge" ? -.95 : kind.StartsWith("Extrude", StringComparison.Ordinal) ? -100 : .00001;
        amount.MaxValue = topologyRemesh ? 96 : quadrangulate ? 60 : kind == "Slide edge" ? .95 : 100;
        amount.Step = topologyRemesh ? 4 : quadrangulate ? 1 : kind == "Weld" ? .00001 : .01;
        amount.Value = topologyRemesh ? 48 : quadrangulate ? 25 : kind == "Weld" ? .0001 : .2;
        if (topologyRemesh)
        {
            amount.Prefix = "Resolution ";
            amount.TooltipText = "Higher resolution preserves smaller details but costs more memory and processing time. The operation is bounded to keep the editor responsive.";
            workspace.Call("_label", fields, quadRemesh
                ? "Editable manifold mesh · voxel remesh, relax, and join compatible triangles; open sheets become thin shells"
                : "Editable manifold mesh · open sheets become thin shells; replaces the current topology");
            if(weightedRemesh)workspace.Call("_label",fields,"Skin weights are transferred on Apply. Locked weights must remain preservable.");
        }
        else if (quadrangulate)
        {
            amount.Prefix = "Angle ° ";
            amount.TooltipText = "Join compatible neighboring triangles whose normals differ by at most this angle. Higher values convert more curved remesh areas; hard edges, material borders, UV seams, and non-convex pairs are preserved.";
            workspace.Call("_label", fields, "Preview only · incompatible or ambiguous triangle pairs remain unchanged");
        }
        fields.AddChild(amount);
        var segments=new SpinBox{Name="BevelSegments",Prefix="Segments ",MinValue=1,MaxValue=16,Step=1,Value=3,Visible=kind=="Bevel",TooltipText="One segment makes a flat chamfer; more segments shape a rounded bevel."};
        fields.AddChild(segments);
        var profile=new SpinBox{Name="BevelShape",Prefix="Shape ",MinValue=0,MaxValue=1,Step=.01,Value=.5,Visible=kind=="Bevel",TooltipText="0 concentrates profile segments near the sides; 0.5 is even; 1 concentrates them near the center. Use 2 or more segments to shape the profile."};
        fields.AddChild(profile);
        var quadAngle = new SpinBox { Name = "QuadAngle", Prefix = "Quad angle ° ", MinValue = 0, MaxValue = 60, Step = 1, Value = 25, Visible = quadRemesh,
            TooltipText = "Maximum angle between joined triangle normals. Increase to make more quads across curved areas." };
        fields.AddChild(quadAngle);
        var before = topologyRemesh || weightedEdit&&!weightedPreview ? null : session.Call("snapshot").AsGodotDictionary(); bool accepted = false, closed = false; workspace.Set("_property_gesture", true);
        bool Live() => GodotObject.IsInstanceValid(workspace) && workspace.IsInsideTree();
        bool Current() => Live() && Session(workspace) == session;
        void Preview() { if (before == null || !Current() || closed) return; session.Call("restore", before); string error = session.Call("edit_mesh", kind, amount.Value, true,(int)segments.Value,profile.Value).AsString(); if (error.Length > 0) Status(workspace, error); }
        void Close(bool free)
        {
            if (closed) return; closed = true; if (Live()) { if (Current() && !accepted) { if (before != null) session.Call("restore", before); if (originalSelection != null) { session.Set("elements", originalSelection); session.EmitSignal("changed"); } } workspace.Set("_property_gesture", false); workspace.Set("_refresh_pending", true); } before?.Clear(); before?.Dispose(); if (free && !popup.IsQueuedForDeletion()) popup.QueueFree();
        }
        if (!topologyRemesh && (!weightedEdit||weightedPreview))
        {
            if(weightedPreview)
            {
                var timer=new Timer { OneShot=true,WaitTime=.2 };popup.AddChild(timer);timer.Timeout+=Preview;
                void Schedule(){if(!closed&&GodotObject.IsInstanceValid(timer))timer.Start();}
                Schedule();amount.ValueChanged+=_=>Schedule();amount.Connect("preview_changed",Callable.From<double>(_=>Schedule()));
                segments.ValueChanged+=_=>Schedule();profile.ValueChanged+=_=>Schedule();
            }
            else { Preview(); amount.ValueChanged += _ => Preview(); amount.Connect("preview_changed", Callable.From<double>(_ => Preview())); segments.ValueChanged+=_=>Preview();profile.ValueChanged+=_=>Preview(); }
        }
        var row = new HBoxContainer(); fields.AddChild(row); var cancel = new Button { Text = "Cancel" }; row.AddChild(cancel); cancel.Pressed += popup.Hide; var apply = new Button { Text = quadRemesh ? "Quad Remesh" : voxelRemesh ? "Remesh" : "Apply" }; row.AddChild(apply);
        apply.Pressed += () =>
        {
            if (!Current() || closed) { popup.Hide(); return; }
            if (before != null) session.Call("restore", before);
            bool selectionExpanded = originalSelection != null &&
                !originalSelection.SequenceEqual(session.Get("elements").AsInt32Array());
            int[]? expandedSelection = null;
            if (selectionExpanded)
            {
                expandedSelection = session.Get("elements").AsInt32Array();
                session.Set("elements", originalSelection!);
                session.Call("begin");
                session.Set("elements", expandedSelection);
            }
            double profileValue = quadRemesh ? quadAngle.Value : profile.Value;
            string error = session.Call("edit_mesh", kind, amount.Value, false,(int)segments.Value,profileValue).AsString();
            if (error.Length > 0)
            {
                if (selectionExpanded)
                {
                    session.Call("cancel");
                    session.Set("elements", expandedSelection!);
                    session.EmitSignal("changed");
                }
                Status(workspace, error);
                return;
            }
            accepted = true;
            if (error.Length == 0)
            {
                workspace.Set("_last_geometry", kind);
                workspace.Set("_last_amount", amount.Value);
                workspace.Set("_last_bevel_segments",(int)segments.Value);
                workspace.Set("_last_bevel_shape",profileValue);
            }
            Status(workspace, error);
            popup.Hide();
        };
        popup.PopupHide += () => Close(true); popup.TreeExiting += () => Close(false); popup.PopupCentered(new Vector2I(380, kind=="Bevel"?225:quadRemesh?205:quadrangulate?190:155));
    }
}
