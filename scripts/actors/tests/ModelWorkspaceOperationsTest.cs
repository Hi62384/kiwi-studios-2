using Godot;
using System;
using System.Linq;
using System.Collections.Generic;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class ModelWorkspaceOperationsTest : Node
{
    private static IEnumerable<Node> Descendants(Node root) { foreach (Node child in root.GetChildren()) { yield return child; foreach (var nested in Descendants(child)) yield return nested; } }
    private async Task Settle() { for (int i = 0; i < 5; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }
    public override async void _Ready()
    {
        try
        {
            GetTree().Root.Size = new Vector2I(1200, 800); GetTree().Root.GuiEmbedSubwindows = true; var workspace = new KiwiModelWorkspace(); AddChild(workspace); await Settle(); var session = workspace.Get("session").As<RefCounted>(); var box = session.Call("add", "Box").As<Resource>(); string id = box.Get("id").AsString(); await Settle();
            // Exercise a welded UV point with only one authored pin. Both
            // corners must remain fixed, and toggling either must update the
            // whole point without affecting a separate seam.
            var previousMesh=box.Get("mesh").As<KiwiModelMesh>();
            using(var joinedUv=new KiwiModelMesh {
                vertices=new[] {Vector3.Zero,Vector3.Right,Vector3.One,Vector3.Up},
                faces=new Godot.Collections.Array<int[]> {new[] {0,1,2},new[] {0,2,3}},
                uv=new Godot.Collections.Array<Vector2[]> {new[] {Vector2.Zero,Vector2.Right,Vector2.One},new[] {Vector2.Zero,Vector2.One,Vector2.Down}},
                uv_pins=new byte[] {1,0,0,0,0,0} })
            {
                box.Set("mesh",joinedUv);
                var uvCanvas=new KiwiModelUvCanvas {workspace=workspace,component_id=id,Size=new Vector2(400,400)};
                AddChild(uvCanvas);
                var flags=System.Reflection.BindingFlags.Instance|System.Reflection.BindingFlags.NonPublic;
                var begin=typeof(KiwiModelUvCanvas).GetMethod("begin_island_drag",flags)!;
                var move=typeof(KiwiModelUvCanvas).GetMethod("move_island",flags)!;
                begin.Invoke(uvCanvas,new object[] {0});move.Invoke(uvCanvas,new object[] {new Vector2(.2f,.3f)});
                if(joinedUv.uv[0][0]!=Vector2.Zero||joinedUv.uv[1][0]!=Vector2.Zero||
                    !joinedUv.uv[0][1].IsEqualApprox(Vector2.Right+new Vector2(.2f,.3f)))
                    throw new Exception("A pinned welded UV point split during island drag.");
                uvCanvas.selected_face=1;uvCanvas.selected_corner=0;
                if(!uvCanvas.toggle_selected_pin()||joinedUv.uv_pins[0]!=0||joinedUv.uv_pins[3]!=0||
                    !uvCanvas.toggle_selected_pin()||joinedUv.uv_pins[0]!=1||joinedUv.uv_pins[3]!=1)
                    throw new Exception("Pin toggle did not update both copies of a welded UV point.");
                joinedUv.uv_seams=new[] {0,2};
                if(!uvCanvas.toggle_selected_pin()||joinedUv.uv_pins[0]!=1||joinedUv.uv_pins[3]!=0)
                    throw new Exception("Pin toggle crossed a UV seam.");
                bool blocked=false;uvCanvas.edit_blocked+=_=>blocked=true;
                uvCanvas.selected_seam_a=0;uvCanvas.selected_seam_b=1;
                session.Call("begin");
                if(uvCanvas.toggle_selected_seam()||!blocked||!joinedUv.uv_seams.SequenceEqual(new[]{0,2})||
                    session.Get("_gesture").AsGodotDictionary().Count==0)
                    throw new Exception("A UV operation interfered with a different active gesture.");
                session.Call("cancel");
                // A stale UV window must not cancel a gesture it did not open.
                uvCanvas.owner_session=(KiwiModelSession)session;
                session.Call("begin");
                var activeGesture=((KiwiModelSession)session)._gesture;
                uvCanvas.CancelOwnedEdit();
                if(!ReferenceEquals(((KiwiModelSession)session)._gesture,activeGesture)||activeGesture.Count==0)
                    throw new Exception("Closing a UV editor canceled a different edit.");
                session.Call("cancel");
                uvCanvas.QueueFree();session.Get("document").As<KiwiModelDocument>().component(id)!.mesh=previousMesh;
            }
            GD.Print("PASS welded UV pins preserve island edits and respect seams");
            var searchable = new HashSet<string>(KiwiModelWorkspace.operations());
            if (new[] { "Weld", "Smooth", "Shade smooth", "Shade flat", "Flip normals", "Make winding consistent", "Mark hard edges", "Mark smooth edges", "Unwrap UV (seams)", "Unwrap UV (face atlas)" }.Any(command => !searchable.Contains(command)))
                throw new Exception("Supported geometry and surface operations are missing from command search.");
            Resource Current() => session.Get("document").As<Resource>().Call("component", id).As<Resource>();
            bool originalShading = Current().Get("mesh").As<KiwiModelMesh>().smooth;
            workspace.run_command(originalShading ? "Shade flat" : "Shade smooth");
            if (Current().Get("mesh").As<KiwiModelMesh>().smooth == originalShading)
                throw new Exception("The searchable shading command did not change the mesh shading.");
            session.Call("undo");
            if (Current().Get("mesh").As<KiwiModelMesh>().smooth != originalShading)
                throw new Exception("Undo did not restore the original mesh shading.");
            var originalFace = Current().Get("mesh").As<KiwiModelMesh>().faces[0].ToArray();
            session.Set("mode", "Face"); session.Set("elements", new[] { 0 });
            workspace.run_command("Flip normals");
            if (!Current().Get("mesh").As<KiwiModelMesh>().faces[0].SequenceEqual(originalFace.Reverse()))
                throw new Exception("The searchable Flip normals command did not reverse the selected face.");
            session.Call("undo");
            if (!Current().Get("mesh").As<KiwiModelMesh>().faces[0].SequenceEqual(originalFace))
                throw new Exception("Undo did not restore the face after Flip normals.");
            session.Set("mode", "Edge");
            session.Set("elements", new[] { 0 });
            workspace.run_command("Select edge ring");
            if (session.Get("elements").AsInt32Array().Length != 4)
                throw new Exception("Edge ring command did not select the four opposite edges around the box.");
            session.Set("elements", new[] { 0 });
            workspace.run_command("Select edge loop");
            if (!session.Get("elements").AsInt32Array().SequenceEqual(new[] { 0 }))
                throw new Exception("Edge loop continued through an ambiguous three-edge junction.");
            GD.Print("PASS edge loop and ring commands use quad topology");
            {
                var geometry = Current().Get("mesh").As<KiwiModelMesh>();
                var face = geometry.faces[0];
                session.Set("mode", "Vertex");
                session.Set("elements", new[] { face[0], face[2] });
            }
            session.EmitSignal("changed");
            await Settle();
            var context = workspace.Get("context").As<Control>();
            Descendants(context).OfType<Button>().Single(button => button.Text == "Connect vertices")
                .EmitSignal(BaseButton.SignalName.Pressed);
            if (Current().Get("mesh").As<KiwiModelMesh>().faces.Count != 7 || session.Get("elements").AsInt32Array().Length != 2)
                throw new Exception("The vertex tool did not divide the face and keep its endpoint selection.");
            session.Call("undo");
            if (Current().Get("mesh").As<KiwiModelMesh>().faces.Count != 6)
                throw new Exception("The face division did not undo.");
            GD.Print("PASS the vertex toolbar connects selected corners and preserves undo");
            session.Set("mode", "Face"); session.Set("elements", new[] { 0 }); workspace.Call("_selection", "Select material"); if (session.Get("elements").AsInt32Array().Length != 6) throw new Exception("Select material did not include all six matching faces."); session.Set("elements", new[] { 0 }); workspace.Call("_selection", "Select similar normals"); if (!session.Get("elements").AsInt32Array().SequenceEqual(new[] { 0 })) throw new Exception("Similar-normal selection included differently oriented box faces."); GD.Print("PASS native material and normal face selection");
            workspace.Call("_separate"); var items = session.Get("document").As<Resource>().Get("components").AsGodotArray(); if (items.Count != 2 || Current().Get("mesh").As<Resource>().Get("faces").AsGodotArray().Count != 5 || session.Call("primary").As<Resource>().Get("mesh").As<Resource>().Get("faces").AsGodotArray().Count != 1) throw new Exception("Separate faces did not partition editable topology."); session.Call("undo"); if (session.Get("document").As<Resource>().Get("components").AsGodotArray().Count != 1 || Current().Get("mesh").As<Resource>().Get("faces").AsGodotArray().Count != 6) throw new Exception("Face separation did not undo exactly."); GD.Print("PASS native face separation partitions topology and supports undo");
            var mesh = Current().Get("mesh").As<Resource>(); mesh.Set("vertices", mesh.Get("vertices").AsVector3Array().Select(vertex => vertex + new Vector3(2, 0, 0)).ToArray()); workspace.Call("_center_origin"); if (!Current().Get("pivot").AsVector3().IsEqualApprox(new Vector3(2, 0, 0))) throw new Exception("Center origin did not use the mesh bounds."); session.Call("undo"); if (Current().Get("pivot").AsVector3() != Vector3.Zero) throw new Exception("Center origin did not undo."); GD.Print("PASS native center-origin command uses bounds and preserves undo");
            workspace.Call("_operation_dialog", "Inset"); await Settle(); var popup = workspace.GetNode<PopupPanel>("GeometryOperation"); var newDocument = new KiwiModelDocument(); workspace.Call("open_source", newDocument); popup.Hide(); await Settle(); var currentSession = workspace.Get("session").As<RefCounted>(); if (currentSession == session || currentSession.Get("document").As<Resource>().Get("components").AsGodotArray().Count != 0 || workspace.Get("_property_gesture").AsBool()) throw new Exception("Closing a stale operation dialog altered the new document or left its inspector blocked."); GD.Print("PASS native operation dialog cannot restore its preview into another document");
            session = currentSession; var target = session.Call("add", "Box", new Godot.Collections.Dictionary { ["size"] = new Vector3(2, 2, 2) }).As<Resource>(); var cutter = session.Call("add", "Cylinder", new Godot.Collections.Dictionary { ["radius"] = .3, ["height"] = 3.0, ["segments"] = 16 }).As<Resource>(); string targetId = target.Get("id").AsString(), cutterId = cutter.Get("id").AsString(); var selected = session.Get("selected").AsGodotArray<string>(); selected.Clear(); selected.Add(targetId); selected.Add(cutterId); workspace.MouseFilter = Control.MouseFilterEnum.Pass; workspace.Call("_boolean", "Boolean difference"); workspace.Call("_boolean", "Boolean difference");
            if (workspace.GetChildren().OfType<ModelWorkspaceBooleanJob>().Count() != 1) throw new Exception("Duplicate Boolean requests started multiple jobs.");
            for (int frame = 0; frame < 300 && workspace.GetChildren().OfType<ModelWorkspaceBooleanJob>().Any(); frame++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (workspace.MouseFilter != Control.MouseFilterEnum.Pass) throw new Exception("Boolean job did not restore the workspace mouse filter.");
            var output = session.Get("document").As<Resource>().Call("component", targetId).As<Resource>(); var hidden = session.Get("document").As<Resource>().Call("component", cutterId).As<Resource>(); if (output.Get("mesh").As<Resource>().Get("faces").AsGodotArray().Count <= 6 || hidden.Get("visible").AsBool() || output.Get("generator").AsString().Length > 0) throw new Exception("Native workspace Boolean did not bake editable topology and retain its hidden cutter."); session.Call("undo"); output = session.Get("document").As<Resource>().Call("component", targetId).As<Resource>(); hidden = session.Get("document").As<Resource>().Call("component", cutterId).As<Resource>(); if (output.Get("mesh").As<Resource>().Get("vertices").AsVector3Array().Length != 8 || !hidden.Get("visible").AsBool()) throw new Exception("Workspace Boolean did not undo geometry and cutter visibility together."); GD.Print("PASS native workspace Boolean bakes editable geometry and undoes in one action");
            // A model gesture can start while the asynchronous CSG operation
            // waits for its engine update. Its preview must never be restored
            // over by the Boolean's old input snapshot.
            workspace.Call("_boolean","Boolean difference");
            for(int frame=0;frame<30&&!workspace.Get("status").As<Label>().Text.Contains("Evaluating Boolean");frame++)
                await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
            if(!workspace.Get("status").As<Label>().Text.Contains("Evaluating Boolean"))
                throw new Exception("The asynchronous Boolean did not reach evaluation.");
            session.Call("begin");
            var pendingTransform=new Transform3D(Basis.Identity,Vector3.Right*4);
            output.Set("transform",pendingTransform);
            for(int frame=0;frame<300&&workspace.GetChildren().OfType<ModelWorkspaceBooleanJob>().Any();frame++)
                await ToSignal(GetTree(),SceneTree.SignalName.ProcessFrame);
            if(session.Get("_gesture").AsGodotDictionary().Count==0||output.Get("transform").AsTransform3D()!=pendingTransform||
               !hidden.Get("visible").AsBool())
                throw new Exception("An asynchronous Boolean overwrote an unrelated active edit.");
            session.Call("cancel");
            output=session.Get("document").As<Resource>().Call("component",targetId).As<Resource>();
            hidden=session.Get("document").As<Resource>().Call("component",cutterId).As<Resource>();
            GD.Print("PASS asynchronous Boolean preserves an unrelated active gesture and both source meshes");
            // A Boolean cannot safely replace a bound mesh without transferring
            // its skin. Reject either bound input before touching the sources.
            foreach (Resource bound in new[] { output, hidden })
            {
                var originalMesh = bound.Get("mesh").As<Resource>();
                var binding = new KiwiRigBinding();
                bound.Set("binding", binding);
                workspace.Call("_boolean", "Boolean difference");
                for (int frame = 0; frame < 20 && workspace.GetChildren().OfType<ModelWorkspaceBooleanJob>().Any(); frame++)
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                if (bound.Get("mesh").As<Resource>() != originalMesh || bound.Get("binding").As<Resource>() != binding ||
                    !hidden.Get("visible").AsBool() || !workspace.Get("status").As<Label>().Text.Contains("unbound"))
                    throw new Exception("A Boolean did not safely reject a bound input.");
                bound.Set("binding", default(Variant));
            }
            GD.Print("PASS Boolean preserves both sources when either input has a skin binding");
            workspace.Call("_boolean", "Boolean difference"); workspace.Call("open_source", new KiwiModelDocument()); await Settle(); if (workspace.Get("session").As<RefCounted>().Get("document").As<Resource>().Get("components").AsGodotArray().Count != 0) throw new Exception("A stale Boolean changed the newly opened document."); GD.Print("PASS stale native Boolean cannot alter a replacement document");
            session = workspace.Get("session").As<RefCounted>(); var primitive = session.Call("add", "Box").As<Resource>(); string primitiveId = primitive.Get("id").AsString(); await Settle(); var properties = workspace.Get("properties").As<Control>(); var widthLabel = Descendants(properties).OfType<Label>().Single(label => label.Text == "Width"); var width = widthLabel.GetParent().GetChildren().OfType<SpinBox>().Single();
            session.Call("begin");
            double oldWidth = width.Value;
            // Godot Range snaps relative to MinValue, so the displayed
            // value can be rounded differently from authored dimensions.
            var beforeWidthPoints=primitive.Get("mesh").As<KiwiModelMesh>().vertices;
            double originalWidth=beforeWidthPoints.Max(point=>point.X)-beforeWidthPoints.Min(point=>point.X);
            width.Value = oldWidth + 1;
            width.EmitSignal("interaction_started");
            width.EmitSignal("preview_changed", oldWidth + 2);
            width.EmitSignal("drag_committed", oldWidth + 2);
            if (session.Get("_gesture").AsGodotDictionary().Count == 0 || width.Value != oldWidth ||
                Math.Abs(primitive.Get("mesh").As<KiwiModelMesh>().vertices.Max(point => point.X) -
                    primitive.Get("mesh").As<KiwiModelMesh>().vertices.Min(point => point.X) - originalWidth) > .00001)
                throw new Exception($"An inspector value consumed or changed an unrelated modeling gesture: gesture={session.Get("_gesture").AsGodotDictionary().Count}, expected field={oldWidth:R}, expected mesh={originalWidth:R}, field={width.Value:R}, mesh width={primitive.Get("mesh").As<KiwiModelMesh>().vertices.Max(point=>point.X)-primitive.Get("mesh").As<KiwiModelMesh>().vertices.Min(point=>point.X):R}, status={workspace.Get("status").As<Label>().Text}");
            session.Call("cancel"); await Settle();
            properties = workspace.Get("properties").As<Control>();
            widthLabel = Descendants(properties).OfType<Label>().Single(label => label.Text == "Width");
            width = widthLabel.GetParent().GetChildren().OfType<SpinBox>().Single();
            width.Value = 2.25; double expectedWidth = width.Value; await Settle();
            Resource Primitive() => session.Get("document").As<Resource>().Call("component", primitiveId).As<Resource>();
            var points = Primitive().Get("mesh").As<Resource>().Get("vertices").AsVector3Array(); if (Math.Abs(points.Max(point => point.X) - points.Min(point => point.X) - expectedWidth) > .00001) throw new Exception("Native numeric setter did not regenerate the displayed primitive width."); session.Call("undo"); await Settle(); points = Primitive().Get("mesh").As<Resource>().Get("vertices").AsVector3Array(); if (Math.Abs(points.Max(point => point.X) - points.Min(point => point.X) - 1) > .00001) throw new Exception("Native primitive numeric edit did not undo."); GD.Print("PASS native generic numeric callback regenerates primitive dimensions and undoes");
            var second = session.Call("add", "Box").As<Resource>(); string secondId = second.Get("id").AsString(); selected = session.Get("selected").AsGodotArray<string>(); selected.Clear(); selected.Add(primitiveId); selected.Add(secondId); session.EmitSignal("changed"); await Settle(); var position = workspace.Get("_transform_fields").AsGodotDictionary()["Position0"].As<SpinBox>(); position.Value = 2.5; double expectedPosition = position.Value; await Settle();
            if (Math.Abs(Primitive().Get("transform").AsTransform3D().Origin.X - expectedPosition) > .00001 || Math.Abs(session.Get("document").As<Resource>().Call("component", secondId).As<Resource>().Get("transform").AsTransform3D().Origin.X - expectedPosition) > .00001) throw new Exception("Native transform inspector did not update all selected components."); session.Call("undo"); await Settle(); if (Primitive().Get("transform").AsTransform3D().Origin != Vector3.Zero || session.Get("document").As<Resource>().Call("component", secondId).As<Resource>().Get("transform").AsTransform3D().Origin != Vector3.Zero) throw new Exception("Multi-component transform inspector edit did not undo."); GD.Print("PASS native transform inspector edits the complete selection and undoes");
            Resource Selected() => session.Get("document").As<Resource>().Call("component", secondId).As<Resource>();
            var tabs = workspace.Get("_inspector_tabs").As<TabContainer>(); tabs.CurrentTab = 1; var modifiers = workspace.Get("_modifiers").As<Control>(); Descendants(modifiers).OfType<Button>().Single(button => button.Text == "＋ Add modifier").EmitSignal(BaseButton.SignalName.Pressed); await Settle(); var choice = workspace.GetChildren().OfType<PopupPanel>().Last(panel => panel.Visible); Descendants(choice).OfType<Button>().Single(button => button.Text == "Mirror").EmitSignal(BaseButton.SignalName.Pressed); await Settle();
            if (Selected().Get("modifiers").AsGodotArray().Count != 1 || Selected().Get("modifiers").AsGodotArray()[0].AsGodotDictionary()["type"].AsString() != "Mirror") throw new Exception("Native modifier chooser did not add the selected modifier."); var half = Descendants(modifiers).OfType<CheckButton>().Single(button => button.Text == "Keep half + mirror"); half.ButtonPressed = false; await Settle(); if (Selected().Get("modifiers").AsGodotArray()[0].AsGodotDictionary()["bisect"].AsBool()) throw new Exception("Native mirror bisection control did not update its modifier."); session.Call("undo"); await Settle(); GD.Print("PASS native modifier chooser and bisection checkbox preserve undo");
            // A pending viewport edit can restore a snapshot when another
            // operation begins. Its old inspector controls must not mutate
            // the replaced document or create a misleading history entry.
            var staleToggle = Descendants(modifiers).OfType<CheckButton>().Single(button => button.Text == "Keep half + mirror");
            // Undo restores the original sparse modifier dictionary. Its
            // effective bisection setting defaults to true, just like the UI.
            bool priorBisect = Selected().Get("modifiers").AsGodotArray()[0].AsGodotDictionary().GetValueOrDefault("bisect", true).AsBool();
            if (!priorBisect || !staleToggle.ButtonPressed)
                throw new Exception("Mirror bisection undo did not restore the enabled default.");
            session.Call("begin");
            session.Set("pending_source_cancel", Callable.From(() =>
            {
                session.Set("pending_source_cancel", default(Variant));
                session.Call("cancel");
            }));
            staleToggle.ButtonPressed = !priorBisect;
            await Settle();
            if (Selected().Get("modifiers").AsGodotArray()[0].AsGodotDictionary().GetValueOrDefault("bisect", true).AsBool() != priorBisect ||
                session.Get("_gesture").AsGodotDictionary().Count != 0)
                throw new Exception("A stale modifier control changed a restored document.");
            GD.Print("PASS modifier controls reject a document replaced by a pending viewport edit");
            var basePoints = Selected().Get("mesh").As<Resource>().Get("vertices").AsVector3Array(); Descendants(modifiers).OfType<Button>().Single(button => button.Text == "Apply through here").EmitSignal(BaseButton.SignalName.Pressed); await Settle(); if (Selected().Get("modifiers").AsGodotArray().Count != 0 || Selected().Get("generator").AsString().Length != 0) throw new Exception("Native modifier Apply did not bake and clear its procedural stack."); session.Call("undo"); await Settle(); if (Selected().Get("modifiers").AsGodotArray().Count != 1 || !basePoints.SequenceEqual(Selected().Get("mesh").As<Resource>().Get("vertices").AsVector3Array())) throw new Exception("Modifier Apply did not undo to the original editable source."); GD.Print("PASS native modifier Apply bakes its stack and undoes exactly");
            tabs.CurrentTab = 2; var surfaces = workspace.Get("_surfaces").As<Control>(); Descendants(surfaces).OfType<Button>().Single(button => button.Text == "＋ Material").EmitSignal(BaseButton.SignalName.Pressed); await Settle(); var originalColor = ((BaseMaterial3D)Selected().Get("surface_materials").AsGodotArray<Material>()[0]).AlbedoColor; var picker = Descendants(surfaces).OfType<ColorPickerButton>().Single(); picker.EmitSignal(BaseButton.SignalName.Pressed); var editedColor = new Color(.2f, .4f, .8f); picker.EmitSignal(ColorPickerButton.SignalName.ColorChanged, editedColor); picker.EmitSignal(ColorPickerButton.SignalName.PopupClosed); await Settle(); if (!((BaseMaterial3D)Selected().Get("surface_materials").AsGodotArray<Material>()[0]).AlbedoColor.IsEqualApprox(editedColor)) throw new Exception("Native material picker did not update its cloned material."); session.Call("undo"); await Settle(); if (!((BaseMaterial3D)Selected().Get("surface_materials").AsGodotArray<Material>()[0]).AlbedoColor.IsEqualApprox(originalColor)) throw new Exception("Native material color edit did not undo."); GD.Print("PASS native material color previews clone materials and preserve undo");
            Descendants(surfaces).OfType<Button>().Single(button => button.Text == "＋ Material").EmitSignal(BaseButton.SignalName.Pressed); await Settle(); session.Set("mode", "Face"); session.Set("elements", new[] { 0 }); var materialLabel = Descendants(surfaces).OfType<Label>().Single(label => label.Text == "Material 2"); materialLabel.GetParent().GetChildren().OfType<Button>().Single(button => button.Text == "Assign").EmitSignal(BaseButton.SignalName.Pressed); await Settle(); int[] slots = Selected().Get("mesh").As<Resource>().Get("materials").AsInt32Array(); if (slots[0] != 1 || slots.Skip(1).Any(slot => slot != 0)) throw new Exception("Native material assignment did not respect the selected faces."); session.Call("undo"); await Settle(); if (Selected().Get("mesh").As<Resource>().Get("materials").AsInt32Array().Any(slot => slot != 0)) throw new Exception("Native face material assignment did not undo."); GD.Print("PASS native material assignment respects face selection and undoes");
            await TestPendingSourceMeshEdit(workspace);
            await TestShadingInspector(workspace);
            await TestStaleMaterialControl(workspace);
            await TestLiveBoolean(workspace);
            await TestAlignmentMenu(workspace);
            await TestMirrorPlane(workspace);
            await TestPrimitiveControls(workspace);
            await TestMirrorDuplicate(workspace);
            await TestImportedMaterialHistory(workspace);
            workspace.QueueFree(); await Settle(); GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }

    private async Task TestImportedMaterialHistory(KiwiModelWorkspace workspace)
    {
        workspace.open_source(new KiwiModelDocument());
        var session=workspace.session;var item=session.add("Box",new Settings(),Vector3.Zero);string id=item.id;
        using var source=new ArrayMesh();using var arrays=new Godot.Collections.Array();arrays.Resize((int)Mesh.ArrayType.Max);
        arrays[(int)Mesh.ArrayType.Vertex]=new[] {Vector3.Zero,Vector3.Right,Vector3.Up,Vector3.One,new Vector3(2,0,0),new Vector3(2,1,0)};
        arrays[(int)Mesh.ArrayType.Index]=new[] {0,1,2,1,3,2,1,4,3,4,5,3};
        using var lods=new Godot.Collections.Dictionary {{10.0,new[] {0,1,2,1,4,3}}};
        source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles,arrays,lods:lods);
        item.mesh=KiwiModelMesh.from_mesh(source);item.geometry_source=source;
        item.surface_materials.Clear();item.surface_materials.Add(new StandardMaterial3D());item.surface_materials.Add(new StandardMaterial3D());
        using(var hash=new Godot.Collections.Array {item.mesh.vertices,item.mesh.faces,item.mesh.uv,item.mesh.materials,item.mesh.corner_colors})item.geometry_source_hash=GD.Hash(hash);
        using var binding=new KiwiRigBinding {source_mesh=source,bone_ids=new[] {"bone"},influence_count=4,
            indices=new() {new int[24]},weights=new() {Enumerable.Range(0,24).Select(index=>index%4==0?1f:0f).ToArray()}};
        item.binding=binding;item.skin_mesh=binding.render_mesh();
        session.mode="Face";session.elements=new[] {2,3};session.EmitSignal("changed");await Settle();
        workspace.Get("_inspector_tabs").As<TabContainer>().CurrentTab=2;await Settle();
        var surfaces=workspace.Get("_surfaces").As<Control>();
        var row=Descendants(surfaces).OfType<Label>().Single(label=>label.Text=="Material 2").GetParent();
        row.GetChildren().OfType<Button>().Single(button=>button.Text=="Assign").EmitSignal(BaseButton.SignalName.Pressed);await Settle();
        KiwiModelComponent Current()=>session.document.component(id)!;
        void Verify(bool split)
        {
            var current=Current();var currentSource=current.geometry_source as ArrayMesh;
            if(currentSource==null||currentSource.GetSurfaceCount()!=(split?2:1)||current.binding==null||current.binding.source_mesh!=currentSource||
                current.skin_mesh==null||current.skin_mesh.GetSurfaceCount()!=(split?2:1)||
                !current.mesh!.materials.SequenceEqual(split?new[] {0,0,1,1}:new[] {0,0,0,0}))
                throw new Exception("Imported rigged material edit or history lost its mesh/binding state.");
            for(int surface=0;surface<currentSource.GetSurfaceCount();surface++)
            {
                using var actual=RigBindingGeometry.SurfaceLods(currentSource,currentSource.Get("_surfaces").AsGodotArray(),surface,6);
                if(actual.Count!=1||!actual[10.0].AsInt32Array().SequenceEqual(split?(surface==0?new[] {0,1,2}:new[] {1,4,3}):new[] {0,1,2,1,4,3}))
                    throw new Exception("Imported material history lost LOD triangles.");
            }
        }
        Verify(true);session.undo();await Settle();Verify(false);session.redo();await Settle();Verify(true);
        GD.Print("PASS imported rigged material assignment preserves LOD and skin through undo and redo");
    }

    private async Task TestPrimitiveControls(KiwiModelWorkspace workspace)
    {
        workspace.open_source(new KiwiModelDocument());
        var capsule=workspace.session.add("Capsule",new Settings(),Vector3.Zero);
        await Settle();
        var properties=workspace.Get("properties").As<Control>();
        var radiusLabel=Descendants(properties).OfType<Label>().Single(label=>label.Text=="Radius");
        var radius=radiusLabel.GetParent().GetChildren().OfType<SpinBox>().Single();
        radius.Value=1;
        await Settle();
        var current=workspace.session.document.component(capsule.id)!;
        if(current.parameters["height"].AsDouble()<2 || current.mesh!.bounds().Size.Y<1.999f)
            throw new Exception("Increasing capsule radius did not keep its height and geometry consistent.");
        var heightLabel=Descendants(properties).OfType<Label>().Single(label=>label.Text=="Height");
        var height=heightLabel.GetParent().GetChildren().OfType<SpinBox>().Single();
        if(height.MinValue<2 || height.Value<2)
            throw new Exception("The capsule height control allows a height smaller than its diameter.");
        workspace.session.add("Gear",new Settings(),Vector3.Zero);
        await Settle();
        if(Descendants(properties).OfType<Label>().Any(label=>label.Text=="Segments"))
            throw new Exception("Gear exposes a segment control that does not affect its geometry.");
        GD.Print("PASS primitive controls reflect their generated geometry");
    }

    private async Task TestMirrorDuplicate(KiwiModelWorkspace workspace)
    {
        workspace.open_source(new KiwiModelDocument());
        var session=workspace.session;
        var parent=session.add("Box",new Settings(),new Vector3(2,0,0));
        var child=session.add("Sphere",new Settings(),new Vector3(0,1,0));
        child.parent_id=parent.id;
        session.selected.Clear();session.selected.Add(parent.id);
        string error=session.mirror_duplicate(0,0);
        if(error.Length>0 || session.document.components.Count!=4 || session.selected.Count!=1)
            throw new Exception("Mirror duplicate did not create the complete hierarchy: "+error);
        var mirrored=session.document.component(session.selected[0])!;
        var mirroredChild=session.document.components.Single(item=>item.parent_id==mirrored.id);
        if(!session.document.world_transform(mirrored).Origin.IsEqualApprox(new Vector3(-2,0,0)) ||
           !session.document.world_transform(mirroredChild).Origin.IsEqualApprox(new Vector3(-2,1,0)))
            throw new Exception("Mirror duplicate did not reflect hierarchy positions across the requested plane.");
        session.undo();
        if(session.document.components.Count!=2)throw new Exception("Mirror duplicate did not undo as one action.");
        session.redo();
        if(session.document.components.Count!=4)throw new Exception("Mirror duplicate did not redo the hierarchy.");
        workspace.open_source(new KiwiModelDocument());
        session=workspace.session;
        var target=session.add("Box",new Settings(),new Vector3(2,0,0));
        var cutter=session.add("Cylinder",new Settings(),new Vector3(2,0,0));
        cutter.visible=false;
        target.modifiers.Add(new Settings {["type"]="Boolean",["enabled"]=true,["cutter_id"]=cutter.id});
        session.selected.Clear();session.selected.Add(target.id);
        error=session.mirror_duplicate(0,0);
        if(error.Length>0||session.document.components.Count!=4||session.selected.Count!=1)
            throw new Exception("Mirror duplicate did not copy its external Boolean cutter: "+error);
        var copy=session.document.component(session.selected[0])!;
        string copiedCutterId=copy.modifiers[0]["cutter_id"].AsString();
        var copiedCutter=session.document.component(copiedCutterId);
        if(copiedCutter==null||copiedCutterId==cutter.id||copiedCutter.visible||
           !session.document.world_transform(copiedCutter).Origin.IsEqualApprox(new Vector3(-2,0,0)))
            throw new Exception("Mirrored Boolean cutter was not reflected and relinked.");
        session.undo();
        if(session.document.components.Count!=2)throw new Exception("Mirrored Boolean dependencies did not undo together.");
        await Settle();
        GD.Print("PASS mirrored component hierarchy preserves transforms and undo");
    }

    private async Task TestPendingSourceMeshEdit(KiwiModelWorkspace workspace)
    {
        workspace.open_source(new KiwiModelDocument());
        var session=workspace.session;
        string id=session.add("Box",new Godot.Collections.Dictionary(),Vector3.Zero).id;
        session.mode="Object";
        var before=session.snapshot();
        session.pending_source_cancel=Callable.From(()=>
        {
            session.pending_source_cancel=default;
            session.restore(before);
        });
        string error=session.edit_mesh("Subdivide",.2,false);
        var current=session.document.component(id);
        if(error.Length>0||current==null||current.mesh.faces.Count<=6)
            throw new Exception("Mesh edit did not apply to the restored document after pending source cancellation: "+error);
        session.undo();
        if(session.document.component(id).mesh.faces.Count!=6)
            throw new Exception("Mesh edit after pending source cancellation did not undo.");
        GD.Print("PASS mesh editing resolves the restored source before applying topology changes");
        session.document.component(id)!.pivot = new Vector3(1, 2, 3);
        var beforeCenter = session.snapshot();
        session.pending_source_cancel = Callable.From(() =>
        {
            session.pending_source_cancel = default;
            session.restore(beforeCenter);
        });
        workspace.run_command("Center origin");
        if (!session.document.component(id)!.pivot.IsEqualApprox(Vector3.Zero))
            throw new Exception("Center origin did not update the component restored after a pending gesture.");
        session.undo();
        if (!session.document.component(id)!.pivot.IsEqualApprox(new Vector3(1, 2, 3)))
            throw new Exception("Center origin after pending gesture cancellation did not undo.");
        var beforeModifier = session.snapshot();
        session.pending_source_cancel = Callable.From(() =>
        {
            session.pending_source_cancel = default;
            session.restore(beforeModifier);
        });
        workspace.run_command("Modifier: Mirror");
        if (session.document.component(id)!.modifiers.Count != 1)
            throw new Exception("Adding a modifier did not update the restored component.");
        session.undo();
        if (session.document.component(id)!.modifiers.Count != 0)
            throw new Exception("Adding a modifier after pending gesture cancellation did not undo.");
        session.document.component(id)!.locked = true;
        workspace.run_command("Center origin");
        if (!session.document.component(id)!.pivot.IsEqualApprox(new Vector3(1, 2, 3)))
            throw new Exception("Center origin modified a locked component.");
        var lockedSize = session.document.component(id)!.parameters["size"].AsVector3();
        workspace._parameter_value(lockedSize.X + 1, id, "width", true);
        if (session.document.component(id)!.parameters["size"].AsVector3() != lockedSize)
            throw new Exception("A primitive parameter control modified a locked component.");
        workspace.run_command("Modifier: Mirror");
        if (session.document.component(id)!.modifiers.Count != 0)
            throw new Exception("The modifier command modified a locked component.");
        session.document.component(id)!.locked = false;
        var lockedParent = new KiwiModelComponent { id = ActorData.new_id(), title = "Locked parent", locked = true };
        session.document.components.Add(lockedParent);
        session.document.component(id)!.parent_id = lockedParent.id;
        workspace.run_command("Center origin");
        workspace._parameter_value(lockedSize.X + 1, id, "width", true);
        workspace.run_command("Modifier: Mirror");
        var protectedChild = session.document.component(id)!;
        if (!protectedChild.pivot.IsEqualApprox(new Vector3(1, 2, 3)) ||
            protectedChild.parameters["size"].AsVector3() != lockedSize || protectedChild.modifiers.Count != 0)
            throw new Exception("A modeling action modified a child of a locked component.");
        protectedChild.parent_id = "";
        session.document.components.Remove(lockedParent);
        string second=session.add("Box",new Godot.Collections.Dictionary(),new Vector3(2,0,0)).id;
        int firstMaterials = session.document.component(id)!.surface_materials.Count;
        int secondMaterials = session.document.component(second)!.surface_materials.Count;
        using (var material = new StandardMaterial3D())
        {
            var beforeLoad = session.snapshot();
            session.pending_source_cancel = Callable.From(() =>
            {
                session.pending_source_cancel = default;
                session.restore(beforeLoad);
            });
            if (!ModelWorkspaceFileJob.ApplyLoadedMaterial(session, id, material) ||
                session.document.component(id)!.surface_materials.Count != firstMaterials + 1 ||
                session.document.component(second)!.surface_materials.Count != secondMaterials)
                throw new Exception("Loading a material did not target the original component after selection and document changes.");
            session.undo();
            if (session.document.component(id)!.surface_materials.Count != firstMaterials)
                throw new Exception("Loading a material into the original component did not undo.");
            session.document.component(id)!.locked = true;
            if (ModelWorkspaceFileJob.ApplyLoadedMaterial(session, id, material) ||
                session.document.component(id)!.surface_materials.Count != firstMaterials)
                throw new Exception("Loading a material modified a locked component.");
            session.document.component(id)!.locked = false;
        }
        session.select(id);session.select(second,true);
        var beforeJoin=session.snapshot();
        session.pending_source_cancel=Callable.From(()=>
        {
            session.pending_source_cancel=default;
            session.restore(beforeJoin);
        });
        session.join_selected();
        if(session.document.components.Count!=1 || session.document.component(second)?.mesh.faces.Count!=12)
            throw new Exception("Joining did not update the restored mesh hierarchy: "+session.last_edit_error);
        session.undo();
        if(session.document.components.Count!=2)
            throw new Exception("Joining after pending source cancellation did not undo.");
        GD.Print("PASS joining resolves the restored hierarchy before changing meshes");
        await Settle();
    }

    private async Task TestAlignmentMenu(KiwiModelWorkspace workspace)
    {
        workspace.open_source(new KiwiModelDocument());
        var session = workspace.session;
        string target = session.add("Box", new Godot.Collections.Dictionary(), new Vector3(-2, 1, 0)).id;
        string reference = session.add("Cylinder", new Godot.Collections.Dictionary(), new Vector3(3, 2, 0)).id;
        session.select(target);
        session.select(reference, true);
        workspace.run_command("Align and distribute");
        await Settle();
        var menu = workspace.GetChildren().OfType<PopupPanel>().Single(panel => panel.Visible);
        var align = Descendants(menu).OfType<Button>().Single(button => button.Text == "Align X centers");
        align.EmitSignal(BaseButton.SignalName.Pressed);
        await Settle();
        if (!session.document.component(target)!.transform.Origin.IsEqualApprox(new Vector3(3, 1, 0)))
            throw new Exception("The alignment menu did not use the last selected reference and the world X axis.");
        session.undo();
        if (!session.document.component(target)!.transform.Origin.IsEqualApprox(new Vector3(-2, 1, 0)))
            throw new Exception("The alignment menu edit did not undo.");
        GD.Print("PASS Model alignment menu uses the last selected reference and supports undo");
    }

    private async Task TestMirrorPlane(KiwiModelWorkspace workspace)
    {
        workspace.open_source(new KiwiModelDocument());
        var session = workspace.session;
        string id = session.add("Box").id;
        workspace.run_command("Modifier: Mirror");
        workspace.Get("_inspector_tabs").As<TabContainer>().CurrentTab = 1;
        await Settle();
        var panel = workspace.Get("_modifiers").As<Control>();
        var axis = Descendants(panel).OfType<OptionButton>().Single(control => control.GetItemText(0) == "X axis");
        axis.EmitSignal(OptionButton.SignalName.ItemSelected, 3L);
        await Settle();
        SpinBox Field(string text) => Descendants(panel).OfType<Label>().Single(label => label.Text == text)
            .GetParent().GetChildren().OfType<SpinBox>().Single();
        Field("Normal Y").Value = .6;
        await Settle();
        Field("Plane offset").Value = .16;
        await Settle();
        Settings Mode() => session.document.component(id)!.modifiers[0];
        var normal = Mode().GetValueOrDefault("plane_normal", Vector3.Right).AsVector3();
        double offset = Mode().GetValueOrDefault("plane_offset", 0.0).AsDouble();
        if (!normal.IsEqualApprox(new Vector3(1, .6f, 0)) || Math.Abs(offset - .16) > .001)
            throw new Exception($"Custom mirror plane editing did not reach the modifier ({normal}, {offset:R}).");
        session.undo();
        await Settle();
        if (Mode().GetValueOrDefault("plane_offset", 0.0).AsDouble() != 0 || Mode()["axis"].AsInt32() != 3)
            throw new Exception("Undo did not restore the mirror offset and preserve its custom plane.");
        GD.Print("PASS custom mirror plane controls edit live and undo");
    }

    private async Task TestShadingInspector(KiwiModelWorkspace workspace)
    {
        workspace.open_source(new KiwiModelDocument());
        var session = workspace.session;
        string id = session.add("Box").id;
        var mesh = session.document.component(id)!.mesh!;
        mesh.corner_normals.Clear();
        foreach (var face in mesh.faces)
            mesh.corner_normals.Add(Enumerable.Repeat(Vector3.Up, face.Length).ToArray());
        bool original = mesh.smooth;
        session.EmitSignal("changed");
        workspace.Get("_inspector_tabs").As<TabContainer>().CurrentTab = 2;
        await Settle();
        var panel = workspace.Get("_surfaces").As<Control>();
        var toggle = Descendants(panel).OfType<CheckButton>().Single(item => item.Text == "Smooth normals");
        toggle.ButtonPressed = !original;
        await Settle();
        var changed = session.document.component(id)!.mesh!;
        if (changed.smooth == original || changed.corner_normals.Count != 0)
            throw new Exception("The shading inspector did not clear explicit normals and apply the chosen shading.");
        session.undo();
        var restored = session.document.component(id)!.mesh!;
        if (restored.smooth != original || restored.corner_normals.Count != restored.faces.Count)
            throw new Exception("Undo did not restore explicit corner normals and shading.");
    }

    private async Task TestStaleMaterialControl(KiwiModelWorkspace workspace)
    {
        workspace.open_source(new KiwiModelDocument());
        var session = workspace.session;
        string id = session.add("Box").id;
        workspace.Get("_inspector_tabs").As<TabContainer>().CurrentTab = 2;
        await Settle();
        var panel = workspace.Get("_surfaces").As<Control>();
        var add = Descendants(panel).OfType<Button>().Single(button => button.Text == "＋ Material");
        int before = session.document.component(id)!.surface_materials.Count;
        session.Call("begin");
        session.Set("pending_source_cancel", Callable.From(() =>
        {
            session.Set("pending_source_cancel", default(Variant));
            session.Call("cancel");
        }));
        add.EmitSignal(BaseButton.SignalName.Pressed);
        await Settle();
        if (session.document.component(id)!.surface_materials.Count != before ||
            session.Get("_gesture").AsGodotDictionary().Count != 0)
            throw new Exception("A stale material control changed the restored document or left an edit open.");
        Descendants(panel).OfType<Button>().Single(button => button.Text == "＋ Material")
            .EmitSignal(BaseButton.SignalName.Pressed);
        await Settle();
        var original = ((BaseMaterial3D)session.document.component(id)!.surface_materials[0]).AlbedoColor;
        var picker = Descendants(panel).OfType<ColorPickerButton>().First();
        session.Call("begin");
        session.Set("pending_source_cancel", Callable.From(() =>
        {
            session.Set("pending_source_cancel", default(Variant));
            session.Call("cancel");
        }));
        picker.EmitSignal(BaseButton.SignalName.Pressed);
        picker.EmitSignal(ColorPickerButton.SignalName.ColorChanged, Colors.Red);
        picker.EmitSignal(ColorPickerButton.SignalName.PopupClosed);
        await Settle();
        if (!((BaseMaterial3D)session.document.component(id)!.surface_materials[0]).AlbedoColor.IsEqualApprox(original) ||
            session.Get("_gesture").AsGodotDictionary().Count != 0)
            throw new Exception("A stale material color picker changed the restored document or left an edit open.");
    }

    private async Task TestLiveBoolean(KiwiModelWorkspace workspace)
    {
        workspace.open_source(new KiwiModelDocument());
        var session = workspace.session;
        var target = session.add("Box", new Godot.Collections.Dictionary { ["size"] = Vector3.One * 2 });
        string targetId = target.id;
        var cutter = session.add("Cylinder", new Godot.Collections.Dictionary { ["radius"] = .3, ["height"] = 3.0, ["segments"] = 12 });
        string cutterId = cutter.id;
        KiwiModelComponent Target() => session.document.component(targetId)!;
        KiwiModelComponent Cutter() => session.document.component(cutterId)!;
        session.select(targetId);
        workspace.run_command("Modifier: Boolean");
        workspace.Get("_inspector_tabs").As<TabContainer>().CurrentTab = 1;
        await Settle();
        var panel = workspace.Get("_modifiers").As<Control>();
        var picker = Descendants(panel).OfType<OptionButton>().Single(button => button.GetItemText(0) == "Choose cutter");
        picker.Select(1);
        picker.EmitSignal(OptionButton.SignalName.ItemSelected, 1);
        await Settle();
        var visibility = Descendants(panel).OfType<CheckButton>().Single(button => button.Text == "Show cutter");
        visibility.ButtonPressed = false;
        await Settle();
        // Canceling a pending viewport gesture restores the document and its
        // components. An old inspector control must never mutate its old cutter.
        visibility = Descendants(panel).OfType<CheckButton>().Single(button => button.Text == "Show cutter");
        session.Call("begin");
        session.Set("pending_source_cancel", Callable.From(() =>
        {
            session.Set("pending_source_cancel", default(Variant));
            session.Call("cancel");
        }));
        visibility.ButtonPressed = true;
        await Settle();
        if (Cutter().visible || session.Get("_gesture").AsGodotDictionary().Count != 0)
            throw new Exception("A stale Boolean visibility control changed the restored document or left an edit open.");
        Mesh Preview() => workspace.canvas.visuals[targetId].As<MeshInstance3D>().Mesh;
        bool HasHole(Mesh mesh)
        {
            using var triangles = mesh.GenerateTriangleMesh();
            return triangles != null && triangles.IntersectRay(new Vector3(0, 4, 0), Vector3.Down).Count == 0
                && triangles.IntersectRay(new Vector3(.8f, 4, .8f), Vector3.Down).Count > 0;
        }
        if (!HasHole(Preview()) || Target().mesh!.faces.Count != 6 || Cutter().visible)
            throw new Exception("A live Boolean failed to cut the preview while retaining its editable source.");

        var previousMesh = Preview();
        session.EmitSignal("changed");
        await Settle();
        if (Preview() != previousMesh)
            throw new Exception("An unchanged live Boolean rebuilt its render mesh.");

        session.action("Move cutter", Callable.From(() => Cutter().transform = new Transform3D(Basis.Identity, Vector3.Right * 3)));
        await Settle();
        if (HasHole(Preview()))
            throw new Exception("Moving the cutter did not invalidate the Boolean.");
        session.undo();
        await Settle();
        if (!HasHole(Preview()))
            throw new Exception("Undo did not restore the live Boolean hole.");
        GD.Print("PASS live Boolean preview follows the cutter, caches and undoes");

        var branch = session.add("Cylinder", new Godot.Collections.Dictionary { ["radius"] = .3, ["height"] = 3.0, ["segments"] = 12 });
        string branchId = branch.id;
        KiwiModelComponent Branch() => session.document.component(branchId)!;
        session.action("Link a second cutter", Callable.From(() =>
        {
            Cutter().modifiers.Add(new Godot.Collections.Dictionary { ["type"] = "Boolean", ["operation"] = 0, ["cutter_id"] = branchId });
            Branch().transform = new Transform3D(Basis.Identity, Vector3.Right * .5f);
            Branch().visible = false;
        }));
        session.select(targetId);
        await Settle();
        bool HasOuterHole(Mesh mesh)
        {
            using var triangles = mesh.GenerateTriangleMesh();
            return triangles != null && triangles.IntersectRay(new Vector3(.5f, 4, 0), Vector3.Down).Count == 0;
        }
        if (!HasHole(Preview()) || !HasOuterHole(Preview()) || Target().mesh!.faces.Count != 6)
            throw new Exception("A nested Boolean did not cut with the evaluated shape of its cutter.");
        session.action("Move second cutter", Callable.From(() => Branch().transform = new Transform3D(Basis.Identity, Vector3.Right * 3)));
        await Settle();
        if (HasOuterHole(Preview())) throw new Exception("Moving a deeper dependency did not invalidate the target mesh.");
        session.undo();
        await Settle();
        if (!HasOuterHole(Preview())) throw new Exception("Undo did not restore the nested Boolean hole.");
        var lookup = ModelDocumentOperations.Lookup(session.document);
        if (ModelModifiers.CanCut(Branch(), Target(), lookup))
            throw new Exception("The cutter picker would permit an indirect cycle.");
        session.action("Test a malformed dependency", Callable.From(() =>
            Branch().modifiers.Add(new Godot.Collections.Dictionary { ["type"] = "Boolean", ["operation"] = 0, ["cutter_id"] = targetId })));
        await Settle();
        using (var modifiers = new ModelModifiers())
        using (var result = modifiers.EvaluateInDocument(Target(), ModelDocumentOperations.Lookup(session.document)))
        {
            if (!result.HasMeta("boolean_error") || !result.GetMeta("boolean_error").AsString().Contains("own result") ||
                HasHole(Preview()))
                throw new Exception("A circular Boolean chain should report an error and preserve editable geometry.");
        }
        session.undo();
        await Settle();
        GD.Print("PASS nested Boolean dependencies update the preview, reject cycles and restore with undo");

        string path = $"user://boolean_{ActorData.new_id()}.tres";
        try
        {
            if (ResourceSaver.Save(session.document, path) != Error.Ok)
                throw new Exception("Could not save the live Boolean fixture.");
            using var reloaded = ResourceLoader.Load<KiwiModelDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            var model = reloaded.instantiate_model();
            try
            {
                var rendered = model.GetChildren().OfType<Node3D>().Single(node => node.GetMeta("kiwi_component_id").AsString() == targetId);
                if (!HasHole(rendered.GetChild<MeshInstance3D>(0).Mesh) || !HasOuterHole(rendered.GetChild<MeshInstance3D>(0).Mesh))
                    throw new Exception("A reopened live Boolean did not evaluate in the instantiated hierarchy.");
            }
            finally
            {
                model.Free();
            }
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
        }
        GD.Print("PASS live Boolean survives save, reload and instantiation");

        Descendants(panel).OfType<Button>().Single(button => button.Text == "Apply through here").EmitSignal(BaseButton.SignalName.Pressed);
        await Settle();
        if (Target().modifiers.Count != 0 || Target().mesh!.faces.Count <= 6 || !HasHole(Preview()) || !HasOuterHole(Preview()))
            throw new Exception("Apply did not bake the computed Boolean into editable topology.");
        session.undo();
        await Settle();
        if (Target().modifiers.Count != 1 || Target().mesh!.faces.Count != 6 || !HasHole(Preview()))
            throw new Exception("Undo did not restore the editable Boolean stack.");
        GD.Print("PASS live Boolean applies to editable geometry and restores its stack on undo");
    }
}
