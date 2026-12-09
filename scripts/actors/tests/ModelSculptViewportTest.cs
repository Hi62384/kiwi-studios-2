using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;

public partial class ModelSculptViewportTest : Node
{
    private async Task Settle() { for (int i = 0; i < 5; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame); }
    public override async void _Ready()
    {
        try
        {
            GetTree().Root.Size = new Vector2I(1200, 800); GetTree().Root.GuiEmbedSubwindows = true;
            var workspace = new KiwiModelWorkspace(); AddChild(workspace);
            workspace.Call("open_source", new KiwiModelDocument());
            var session = workspace.Get("session").As<RefCounted>(); session.Call("add", "Box"); var canvas = workspace.Get("canvas").As<Control>(); canvas.Call("set_view", "Front"); canvas.Call("frame", false); await Settle();
            var transforms = canvas.Get("_transforms_native").As<ModelViewportTransforms>(); var picking = canvas.Get("_picking_native").As<ModelViewportPicking>();
            canvas.Set("radius", 4f); canvas.Set("strength", .6f);
            using (var pointer = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true })
            {
                canvas.Set("sculpt", "Inflate");
                if (!ModelViewportInput.MeshToolOwnsInput(canvas, pointer))
                    throw new Exception("The sculpt tool did not receive the initial pointer press.");
                canvas.Set("_pressed", true);
                if (!ModelViewportInput.OwnsPointer(canvas))
                    throw new Exception("An active sculpt stroke lost pointer ownership.");
                canvas.Set("_pressed", false);
                canvas.Set("sculpt", "");
                canvas.Set("_extruding", true);
                if (!ModelViewportInput.MeshToolOwnsInput(canvas, pointer))
                    throw new Exception("An active extrusion lost pointer ownership.");
                canvas.Set("_extruding", false);
                if (canvas.Get("rig_tool").As<KiwiRigViewport>()?.editor is { } rigEditor)
                {
                    bool wasEnabled = rigEditor.enabled;
                    rigEditor.enabled = true;
                    session.Set("mode", "Face");
                    canvas.Set("push_pull", true);
                    pointer.AltPressed = true;
                    if (ModelViewportInput.MeshToolOwnsInput(canvas, pointer))
                        throw new Exception("The remembered face tool intercepted the selected armature tool.");
                    canvas.Set("_create","Box");
                    if(!ModelViewportInput.MeshToolOwnsInput(canvas,pointer))
                        throw new Exception("The active drawing tool lost pointer priority to the armature tool.");
                    canvas.Set("_create","");
                    rigEditor.enabled = wasEnabled;
                    session.Set("mode", "Object");
                    canvas.Set("push_pull", false);
                }
            }
            foreach (string tool in new[] { "Grab", "Inflate", "Smooth", "Flatten", "Pinch" })
            {
                var item = session.Call("primary").As<Resource>(); Vector3[] before = item.Get("mesh").As<Resource>().Get("vertices").AsVector3Array();
                canvas.Set("sculpt", tool); Vector2 point = picking.project(canvas, Vector3.Zero); session.Call("begin"); transforms.sculpt_at(canvas, point, point - new Vector2(15, 0), false);
                Vector3[] after = session.Call("primary").As<Resource>().Get("mesh").As<Resource>().Get("vertices").AsVector3Array();
                if (before.SequenceEqual(after) || after.Any(p => !p.IsFinite())) throw new Exception(tool + " did not produce a valid visible sculpt change.");
                session.Call("commit", "Test " + tool); session.Call("undo");
                if (!before.SequenceEqual(session.Call("primary").As<Resource>().Get("mesh").As<Resource>().Get("vertices").AsVector3Array())) throw new Exception(tool + " did not undo exactly.");
                session.Call("redo"); if (!after.SequenceEqual(session.Call("primary").As<Resource>().Get("mesh").As<Resource>().Get("vertices").AsVector3Array())) throw new Exception(tool + " did not redo exactly.");
                session.Call("undo"); await Settle(); GD.Print("PASS native " + tool + " sculpt changes vertices and preserves exact undo/redo");
            }
            canvas.Set("sculpt", "Inflate"); var original = session.Call("primary").As<Resource>().Get("mesh").As<Resource>().Get("vertices").AsVector3Array(); Vector2 center = picking.project(canvas, Vector3.Zero);
            session.Call("begin"); transforms.sculpt_at(canvas, center, center, true); session.Call("cancel");
            if (!original.SequenceEqual(session.Call("primary").As<Resource>().Get("mesh").As<Resource>().Get("vertices").AsVector3Array())) throw new Exception("Cancelled subtract sculpt did not restore vertices.");
            GD.Print("PASS cancel subtract sculpt restores the exact mesh");
            session.Call("begin");session.Call("primary").As<Resource>().Set("title","Pending unrelated sculpt edit");
            using(var blockedPress=new InputEventMouseButton {ButtonIndex=MouseButton.Left,Pressed=true,Position=center})
                ((KiwiModelViewport)canvas)._GuiInput(blockedPress);
            if(canvas.Get("_pressed").AsBool()||session.Get("_gesture").AsGodotDictionary().Count==0||
                session.Call("primary").As<Resource>().Get("title").AsString()!="Pending unrelated sculpt edit")
                throw new Exception("Sculpting joined an unrelated pending edit.");
            session.Call("cancel");
            GD.Print("PASS sculpting does not join another pending transaction");
            canvas.Set("radius", 4f);
            session.Set("mode", "Face");
            canvas.Set("push_pull", true);
            using (var press = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = center })
                ((KiwiModelViewport)canvas)._GuiInput(press);
            if (!canvas.Get("_pressed").AsBool() || canvas.Get("_extruding").AsBool())
                throw new Exception("Push/pull intercepted the active sculpt tool.");
            canvas.Call("start_creation", "Box");
            if (canvas.Get("_pressed").AsBool() ||
                !original.SequenceEqual(session.Call("primary").As<Resource>().Get("mesh").As<Resource>().Get("vertices").AsVector3Array()))
                throw new Exception("Switching to creation did not cancel the active sculpt gesture.");
            canvas.Set("_create", "");
            canvas.Set("push_pull", false);
            session.Set("mode", "Object");
            canvas.Set("sculpt", "Inflate");
            GD.Print("PASS changing tools cancels an unfinished sculpt stroke");
            using (var press = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = center })
                ((KiwiModelViewport)canvas)._GuiInput(press);
            using (var shortcut = new InputEventKey { Keycode = Key.G, Pressed = true })
                ((KiwiModelViewport)canvas)._GuiInput(shortcut);
            if (canvas.Get("_pressed").AsBool() || canvas.Get("sculpt").AsString().Length != 0)
                throw new Exception("The transform shortcut did not end the sculpt stroke.");
            if (canvas.Get("_drag").AsBool()) transforms.finish_transform(canvas, true);
            canvas.Set("sculpt", "Inflate");
            GD.Print("PASS transform shortcut cancels the active sculpt stroke");
            using (var press = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = center })
                ((KiwiModelViewport)canvas)._GuiInput(press);
            using (var undo = new InputEventKey { Keycode = Key.Z, CtrlPressed = true, Pressed = true })
                ((KiwiModelViewport)canvas)._GuiInput(undo);
            if (canvas.Get("_pressed").AsBool() || session.Get("_gesture").AsGodotDictionary().Count != 0 ||
                !original.SequenceEqual(session.Call("primary").As<Resource>().Get("mesh").As<Resource>().Get("vertices").AsVector3Array()))
                throw new Exception("Undo did not cancel the active sculpt stroke cleanly.");
            GD.Print("PASS undo cancels and releases the active sculpt stroke");
            using (var press = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = center })
                ((KiwiModelViewport)canvas)._GuiInput(press);
            session.Call("undo");session.Call("begin");session.Call("primary").As<Resource>().Set("title","Newer sculpt edit");
            canvas.Call("cancel_sculpt");
            if(canvas.Get("_pressed").AsBool()||session.Get("_gesture").AsGodotDictionary().Count==0||
                session.Call("primary").As<Resource>().Get("title").AsString()!="Newer sculpt edit")
                throw new Exception("A stale sculpt stroke canceled a newer edit.");
            session.Call("cancel");
            GD.Print("PASS stale sculpt cancellation preserves a newer transaction");
            var untouchedItem = session.Call("primary").As<Resource>();
            string generator = untouchedItem.Get("generator").AsString();
            canvas.Set("radius", .01f);
            canvas.Set("sculpt_remesh", true);
            session.Call("begin");
            transforms.sculpt_at(canvas, center, center, false);
            var sculptCanvas=(KiwiModelViewport)canvas;
            sculptCanvas.MeshGestureDocument=session.Get("document").As<KiwiModelDocument>();
            sculptCanvas.MeshGestureToken=Guid.NewGuid().ToString("N");
            session.Get("_gesture").AsGodotDictionary()["sculpt_gesture_token"]=sculptCanvas.MeshGestureToken;
            canvas.Set("_pressed", true);
            using (var emptyRelease = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = center })
                ((KiwiModelViewport)canvas)._GuiInput(emptyRelease);
            canvas.Set("sculpt_remesh", false);
            if (untouchedItem.Get("generator").AsString() != generator ||
                !original.SequenceEqual(untouchedItem.Get("mesh").As<Resource>().Get("vertices").AsVector3Array()))
                throw new Exception("A brush that misses all vertices changed the procedural mesh.");
            GD.Print("PASS an empty sculpt stroke does not remesh or discard the procedural primitive");
            session.Call("begin"); canvas.Set("_pressed", true); session.Call("cancel");
            transforms.sculpt_at(canvas, center, center, false);
            if (canvas.Get("_pressed").AsBool() ||
                !original.SequenceEqual(session.Call("primary").As<Resource>().Get("mesh").As<Resource>().Get("vertices").AsVector3Array()))
                throw new Exception("A canceled sculpt transaction continued to change geometry.");
            GD.Print("PASS a canceled sculpt transaction cannot keep changing geometry");
            canvas.Set("sculpt_symmetry", 0);
            canvas.Set("radius", .36f);
            Vector2 nearCorner = picking.project(canvas, new Vector3(.4f, .4f, .5f));
            session.Call("begin");
            transforms.sculpt_at(canvas, nearCorner, nearCorner, false);
            session.Call("commit", "Mirrored inflate");
            Vector3[] changed = session.Call("primary").As<Resource>().Get("mesh").As<Resource>().Get("vertices").AsVector3Array();
            int[] touched = Enumerable.Range(0, original.Length).Where(index => changed[index] != original[index]).ToArray();
            if (touched.Length != 2 || !changed[touched[0]].IsEqualApprox(ModelViewportTransforms.Reflect(changed[touched[1]], 0)))
                throw new Exception("Mirror X did not apply the sculpt equally to both corners.");
            session.Call("undo");
            if (!original.SequenceEqual(session.Call("primary").As<Resource>().Get("mesh").As<Resource>().Get("vertices").AsVector3Array()))
                throw new Exception("Mirrored sculpt did not undo both sides together.");
            GD.Print("PASS mirrored brush affects two symmetric corners and undoes together");

            var nativeSession = (KiwiModelSession)session;
            string weightedId = nativeSession.primary()!.id;
            using (var rigEditor = KiwiRigEditor.for_session(nativeSession))
            {
                var rig = rigEditor.create("Flexible chain", 3)!;
                string bindError = rigEditor.bind("Smooth");
                if (bindError.Length > 0) throw new Exception("Could not prepare sculpt skin: " + bindError);
                var weighted = nativeSession.document.component(weightedId)!;
                var beforeWeighted = (Vector3[])weighted.mesh!.vertices.Clone();
                string beforeWeights = GD.VarToStr(weighted.binding!.weights);
                var restRotation = rig.bones[0]["rotation"].AsVector3();
                rig.bones[0]["rotation"] = restRotation + Vector3.Back * 20;
                if (ModelViewportInput.SculptPreflight(nativeSession, weighted).Length > 0)
                    throw new Exception("A valid posed skin was rejected for sculpting.");
                canvas.Set("radius", 4f);
                canvas.Set("sculpt_symmetry", -1);
                if(canvas.Get("rig_tool").As<KiwiRigViewport>()?.editor is { } viewportRig) viewportRig.enabled=false;
                await Settle(); canvas.Call("sync");
                using (var press = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = center })
                    ((KiwiModelViewport)canvas)._GuiInput(press);
                using (var release = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = center })
                    ((KiwiModelViewport)canvas)._GuiInput(release);
                weighted = nativeSession.document.component(weightedId)!;
                if (beforeWeighted.SequenceEqual(weighted.mesh!.vertices) || weighted.binding == null ||
                    weighted.binding.validate(rig).Length != 0)
                    throw new Exception("Sculpting did not preserve a valid bound skin.");
                nativeSession.undo();
                weighted = nativeSession.document.component(weightedId)!;
                if (!beforeWeighted.SequenceEqual(weighted.mesh!.vertices) || weighted.binding == null ||
                    GD.VarToStr(weighted.binding.weights) != beforeWeights)
                    throw new Exception("Undo did not restore the sculpted mesh and weights.");
                nativeSession.undo(); // bind
                nativeSession.undo(); // create rig
                await Settle();
                GD.Print("PASS sculpting a posed skin transfers weights and undoes together");
            }

            var imported = session.Call("primary").As<KiwiModelComponent>();
            using var rendered = imported.mesh!.render_mesh();
            using var arrays = rendered.SurfaceGetArrays(0);
            var vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var baseArrays = new Godot.Collections.Array();
            baseArrays.Resize((int)Mesh.ArrayType.Max);
            baseArrays[(int)Mesh.ArrayType.Vertex] = vertices;
            baseArrays[(int)Mesh.ArrayType.TexUV] = arrays[(int)Mesh.ArrayType.TexUV];
            baseArrays[(int)Mesh.ArrayType.Index] = arrays[(int)Mesh.ArrayType.Index];
            var shape = new Godot.Collections.Array();
            shape.Resize((int)Mesh.ArrayType.Max);
            shape[(int)Mesh.ArrayType.Vertex] = vertices.Select(_ => Vector3.Up * .1f).ToArray();
            using var source = new ArrayMesh { BlendShapeMode = Mesh.BlendShapeMode.Relative };
            source.AddBlendShape("Expression");
            source.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, baseArrays,
                new Godot.Collections.Array<Godot.Collections.Array> { shape });
            source.SurfaceSetName(0, "Imported surface");
            imported.mesh = KiwiModelMesh.from_mesh(source);
            imported.geometry_source = source;
            imported.geometry_source_hash = GD.Hash(new Godot.Collections.Array { imported.mesh.vertices,
                imported.mesh.faces, imported.mesh.uv, imported.mesh.materials, imported.mesh.corner_colors });
            ModelBlendShapeValues.Write(imported, "Expression", .5);
            string importedId = imported.id;
            var importedBefore = (Vector3[])imported.mesh.vertices.Clone();
            session.EmitSignal("changed");
            canvas.Set("sculpt_symmetry", -1);
            canvas.Set("radius", 4f);
            await Settle(); canvas.Call("sync");
            using (var press = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = center })
                ((KiwiModelViewport)canvas)._GuiInput(press);
            using (var release = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = center })
                ((KiwiModelViewport)canvas)._GuiInput(release);
            var sculpted = session.Call("primary").As<KiwiModelComponent>();
            if (importedBefore.SequenceEqual(sculpted.mesh!.vertices) || sculpted.geometry_source is not ArrayMesh updated ||
                updated.GetBlendShapeCount() != 1 || updated.SurfaceGetName(0) != "Imported surface")
                throw new Exception("Imported sculpt did not preserve its shape target and surface metadata.");
            session.Call("undo");
            var undone = session.Get("document").As<KiwiModelDocument>().component(importedId)!;
            if (!importedBefore.SequenceEqual(undone.mesh!.vertices) || undone.geometry_source is not ArrayMesh previous || previous.GetBlendShapeCount() != 1)
                throw new Exception("Undo did not restore imported sculpt geometry and shape target.");
            session.Call("redo");
            var redone = session.Get("document").As<KiwiModelDocument>().component(importedId)!;
            if (importedBefore.SequenceEqual(redone.mesh!.vertices) || redone.geometry_source is not ArrayMesh final || final.GetBlendShapeCount() != 1)
                throw new Exception("Redo did not restore the imported sculpt and shape target.");
            GD.Print("PASS imported sculpt preserves shape targets and surface names through undo and redo");
            session.Call("undo");
            // Leave sculpt mode before invoking the face transform gizmo.
            canvas.Set("sculpt", "");
            session.Set("mode", "Face");
            session.Set("elements", new[] { 0 });
            canvas.Call("sync");
            int beforeFaces = session.Call("primary").As<KiwiModelComponent>().mesh!.faces.Count;
            if (!session.Call("duplicate_faces", true).AsBool())
                throw new Exception("Imported face duplication preview failed: " + session.Get("last_edit_error").AsString());
            if (!canvas.Call("begin_transform", -1, center, true).AsBool())
                throw new Exception("Could not start moving duplicated imported faces: "+workspace.Get("status").As<Label>().Text);
            var transformSource = canvas.Get("_source").As<KiwiModelDocument>();
            if (transformSource.component(importedId)!.mesh!.faces.Count != beforeFaces + 1)
                throw new Exception("The move baseline did not include the duplicated faces.");
            canvas.Call("finish_transform", true);
            if (session.Call("primary").As<KiwiModelComponent>().mesh!.faces.Count != beforeFaces)
                throw new Exception("Canceling duplicate-and-move did not restore the original mesh.");
            GD.Print("PASS duplicate-and-move uses the duplicated topology and cancels as one action");
            workspace.QueueFree(); await Settle(); GetTree().Quit();
        }
        catch (Exception error) { GD.PushError(error.ToString()); GetTree().Quit(1); }
    }
}
