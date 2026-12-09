using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class RigAuthoringViewportTest : Node
{
    private int _checks;
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool condition, string label)
    {
        _checks++;
        if (!condition) _failures++;
        GD.Print(condition ? "PASS " : "FAIL ", label);
    }

    private async Task Settle(int count = 5)
    {
        for (int frame = 0; frame < count; frame++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async void Run()
    {
        var window = GetTree().Root;
        window.Size = new Vector2I(1440, 960);
        window.GuiEmbedSubwindows = true;
        var workspace = new KiwiModelWorkspace();
        AddChild(workspace);
        string path = ProjectSettings.GlobalizePath($"user://Drawn Rig {ActorData.new_id()}.tres");
        try
        {
            workspace.open_source(new KiwiModelDocument());
            var session = workspace.session;
            var canvas = workspace.canvas;
            var ui = (KiwiRigUI)workspace.rig_ui!;
            var tool = (KiwiRigViewport)canvas.rig_tool!;
            var editor = tool.editor!;
            Check(RigPaintGeometry.StrokeDabCount(160, 8) == 20 &&
                  RigPaintGeometry.StrokeDabCount(10000, 1) == 64,
                "Fast weight strokes sample their path while bounding work per event");
            var surfaceBounds = new Aabb(new Vector3(-1, -1, -1), Vector3.One * 2);
            var surfaceTransform = new Transform3D(new Basis(Vector3.Up, .4f), new Vector3(10, 0, 0));
            Check(RigPaintGeometry.BrushTouchesBounds(surfaceBounds, surfaceTransform, new Vector3(10, 0, 0), .5) &&
                  !RigPaintGeometry.BrushTouchesBounds(surfaceBounds, surfaceTransform, Vector3.Zero, .5),
                "Weight painting skips distant transformed surfaces without skipping nearby ones");
            var body = session.add("Cylinder", new Settings { ["height"] = 4.0, ["radius"] = 0.6, ["segments"] = 24 });
            string bodyId = body.id;
            void Pointer(Vector2 point, bool pressed = true)
            {
                var screen = canvas.GetGlobalTransformWithCanvas() * point;
                using var input = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = pressed, Position = screen, GlobalPosition = screen };
                window.PushInput(input, true);
            }
            void Drag(Vector2 from, Vector2 to)
            {
                Pointer(from);
                var screen = canvas.GetGlobalTransformWithCanvas() * to;
                using var input = new InputEventMouseMotion { Position = screen, GlobalPosition = screen, ButtonMask = MouseButtonMask.Left };
                window.PushInput(input, true);
                Pointer(to, false);
            }
            KiwiModelComponent ActiveRig() => editor.rig()!;
            KiwiModelComponent Body() => session.document.component(bodyId)!;
            Godot.Collections.Array<Transform3D> BoneTransforms() => KiwiRigMath.globals((GArray)ActiveRig().bones);
            Vector3[] Vertices(Mesh mesh) => mesh.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            Vector3 Rotation() => ActiveRig().bones[1]["rotation"].AsVector3();
            canvas.set_view("Front");
            canvas.frame();
            await Settle();
            canvas.push_pull = true;
            ui.set_mode("Draw");
            Check(!canvas.push_pull && editor.enabled, "Choosing an armature tool releases the face push/pull tool");
            tool.construction = "XY";
            await Settle();
            string rigId = ActiveRig().id;
            int history = session._undo.Count;
            foreach (var position in new[] { Vector3.Down * 2, Vector3.Zero, Vector3.Up * 2 })
            {
                var screen = canvas.project(position);
                Pointer(screen);
                Pointer(screen, false);
            }
            await Settle();
            Check(ActiveRig().bones.Count == 2 && ActiveRig().bones[1]["parent"].AsInt32() == 0, "Clicking draws a connected bone chain on the current plane");
            Check(session._undo.Count == history + 2, "Each new bone commits one action");
            session.begin();
            var rigDuringEdit=ActiveRig();
            string originalTitle=session.document.components[0].title;
            session.document.components[0].title="Unfinished model edit";
            Check(!RigViewportGestures.BeginOnCurrentRig(canvas,editor._native,rigDuringEdit)&&
                  session._gesture.Count>0&&session.document.components[0].title=="Unfinished model edit",
                "A rig gesture cannot join or cancel another model edit");
            session.cancel();
            await Settle();
            Check(session.document.components[0].title==originalTitle,"Canceling the original edit restores its own snapshot");
            var originalRig=ActiveRig();
            Check(RigViewportGestures.BeginOnCurrentRig(canvas,editor._native,originalRig),"A rig gesture can start after the prior edit ends");
            RigViewportGestures.AttachGesture(canvas,tool._native,originalRig);
            tool.drag="pose";
            session.cancel();session.begin();
            tool.finish(true);
            Check(session._gesture.Count>0,"A stale rig drag cannot cancel a newer model edit");
            session.cancel();await Settle();
            using (var enter = new InputEventKey { Keycode = Key.Enter, Pressed = true }) window.PushInput(enter, true);
            Check(tool.chain.VariantType == Variant.Type.Nil, "Enter ends drawing without an extra bone");
            ui.set_mode("Edit");
            editor._native.select_only(1);editor.only_chain=true;
            await Settle();
            var hiddenRoot=canvas.project(BoneTransforms()[0].Origin);
            using(var hiddenHit=tool.pick_bone(hiddenRoot,true))
                Check(hiddenHit.Count==0,"Only-chain mode does not pick a hidden bone joint");
            tool._native.select_bones_in_region(new Rect2(hiddenRoot-Vector2.One*4,Vector2.One*8),false);
            Check(!editor._native.selected_bones.Contains(0),"Only-chain box selection ignores hidden bones");
            editor.only_chain=false;editor._native.select_only(0);
            editor.selected_bone = 0;
            await Settle();
            history = session._undo.Count;
            Drag(canvas.project(Vector3.Zero), canvas.project(new Vector3(0.18f, 0.1f, 0)));
            await Settle();
            var globals = BoneTransforms();
            Check(KiwiRigMath.tail(ActiveRig().bones[0], globals[0]).DistanceTo(globals[1].Origin) < 0.0001, "Dragging a joint keeps connected bone endpoints together");
            Check(session._undo.Count == history + 1, "Joint dragging commits one history entry");
            session.undo();
            await Settle();
            Check(BoneTransforms()[1].Origin.Length() < 0.0001, "Undo restores exact joint placement");

            // Looking away from the rig puts its drag plane behind the camera.
            // Starting a joint gesture must leave the session and drag state
            // untouched when there is no forward ray intersection.
            var cameraTransform = canvas.camera.GlobalTransform;
            history = session._undo.Count;
            canvas.camera.GlobalTransform = cameraTransform.RotatedLocal(Vector3.Up, Mathf.Pi);
            tool._native.begin_joint(0, true, canvas.Size * .5f);
            Check(tool._native.drag == "" && session._undo.Count == history && session._gesture.Count == 0,
                "A joint behind the camera does not start a drag or history transaction");
            canvas.camera.GlobalTransform = cameraTransform;

            // A camera can have a rotated parent. The drag plane must still
            // face the camera in world space, not in its parent's local space.
            var cameraParent = canvas.camera.GetParent();
            var rotatedParent = new Node3D();
            cameraParent.AddChild(rotatedParent);
            rotatedParent.Rotation = new Vector3(.35f, .4f, .15f);
            canvas.camera.Reparent(rotatedParent, true);
            canvas.camera.GlobalTransform = cameraTransform;
            tool._native.begin_joint(0, true, canvas.project(Vector3.Zero));
            Check(tool._native.drag == "joint" &&
                tool._native.drag_normal.IsEqualApprox(canvas.camera.GlobalBasis.Z),
                "Joint dragging uses the camera's world orientation under a rotated parent");
            tool._native.finish(true);
            canvas.camera.Reparent(cameraParent, true);
            rotatedParent.QueueFree();
            canvas.camera.GlobalTransform = cameraTransform;

            ui.bind_async("Smooth");
            ulong deadline = Time.GetTicksMsec() + 20000;
            while (editor.busy && Time.GetTicksMsec() < deadline) await Settle(1);
            await Settle();
            Check(Body().binding?.validate(ActiveRig()).Length == 0 && !editor.busy, "Threaded automatic weights install a valid skin");
            session.mode="Object";session.selected.Clear();session.selected.Add(rigId);session.selected.Add(bodyId);
            using(var transformHandles=canvas.geometry())
            {
                Vector2 start=transformHandles.TryGetValue("center",out var centerValue)?centerValue.AsVector2():canvas.Size*.5f;
                var beforeRig=session.document.world_transform(ActiveRig());
                var beforeBody=session.document.world_transform(Body());
                var originalRelative=beforeRig.AffineInverse()*beforeBody;
                bool oldSnap=canvas.snap;canvas.snap=false;
                bool together=canvas.begin_transform(-1,start,false);
                bool movedTogether=false;
                if(together)
                {
                    canvas.update_transform(start+new Vector2(30,0),false);canvas.finish_transform(false);
                    var movedRig=session.document.world_transform(ActiveRig());
                    var movedBody=session.document.world_transform(Body());
                    movedTogether=!movedRig.IsEqualApprox(beforeRig)&&
                        (movedRig.AffineInverse()*movedBody).IsEqualApprox(originalRelative);
                    if(movedTogether)session.undo();
                }
                session.select(bodyId);
                bool alone=canvas.begin_transform(-1,start,false);
                if(alone)canvas.finish_transform(true);
                canvas.snap=oldSnap;
                Check(together&&movedTogether&&!alone,"Object transforms move a soft-bound mesh with its rig and reject the mesh alone");
            }
            var boundGroup=new KiwiModelComponent { id="bound-drag-group",is_group=true };
            session.document.components.Add(boundGroup);Body().parent_id=boundGroup.id;session.select(boundGroup.id);
            bool groupStarted=canvas.begin_transform(-1,canvas.Size*.5f,false);
            if(groupStarted)canvas.finish_transform(true);
            Check(!groupStarted,"Object transforms reject a parent that would separate its soft-bound child from the rig");
            Body().parent_id="";
            var groupToRemove=session.document.component("bound-drag-group");
            if(groupToRemove!=null)session.document.components.Remove(groupToRemove);
            boundGroup.Dispose();
            session.selected.Clear();session.selected.Add(rigId);session.selected.Add(bodyId);
            string mirrorError=session.mirror_duplicate(0,0);
            bool copiedRig=false;
            if(mirrorError.Length==0&&session.selected.Count==2)
            {
                var mirrorRig=session.document.component(session.selected[0]);
                var mirrorBody=session.document.component(session.selected[1]);
                copiedRig=mirrorRig!=null&&mirrorBody?.binding!=null&&mirrorBody.skeleton_id==mirrorRig.id&&
                    mirrorBody.binding.validate(mirrorRig).Length==0;
                await Settle();
                if(copiedRig&&canvas.visuals.TryGetValue(bodyId,out var sourceValue)&&
                   canvas.visuals.TryGetValue(mirrorBody!.id,out var mirroredValue))
                {
                    var sourceVisual=sourceValue.As<MeshInstance3D>();var mirrorVisual=mirroredValue.As<MeshInstance3D>();
                    await ToSignal(RenderingServer.Singleton,RenderingServer.SignalName.FramePostDraw);
                    using var sourceBake=sourceVisual.BakeMeshFromCurrentSkeletonPose();
                    using var mirrorBake=mirrorVisual.BakeMeshFromCurrentSkeletonPose();
                    var sourceVertices=Vertices(sourceBake);var mirrorVertices=Vertices(mirrorBake);
                    copiedRig=sourceVertices.Length>0&&sourceVertices.Length==mirrorVertices.Length&&
                        sourceVertices.Zip(mirrorVertices).All(pair=>
                        {
                            var point=sourceVisual.Transform*pair.First;point.X=-point.X;
                            return point.DistanceTo(mirrorVisual.Transform*pair.Second)<.0005f;
                        });
                }
                else copiedRig=false;
            }
            Check(copiedRig,"Mirroring a rig and bound mesh preserves their binding and mirrors the rendered skin");
            if(mirrorError.Length==0)session.undo();
            await Settle();
            using(var brokenPart=new KiwiModelComponent {id="missing-binding"})
            using(var emptySource=new ArrayMesh())
            using(var emptyBinding=new KiwiRigBinding {source_mesh=emptySource})
            {
                Check(tool._paint_geometry(brokenPart).Count==0,
                    "Weight picking ignores a component with no binding");
                brokenPart.binding=emptyBinding;
                Check(tool._paint_geometry(brokenPart).Count==0,
                    "Weight picking ignores a binding with no drawable surfaces");
            }
            var shell = session.add("Box", new Settings { ["size"] = new Vector3(.3f, 1.5f, .3f) });
            string shellId = shell.id;
            session.select(shellId);
            session.select(bodyId, true);
            long donorSignature = Body().binding!.signature();
            history = session._undo.Count;
            ui.bind_async("Transfer");
            deadline = Time.GetTicksMsec() + 20000;
            while (editor.busy && Time.GetTicksMsec() < deadline) await Settle(1);
            await Settle();
            KiwiModelComponent Shell() => session.document.component(shellId)!;
            Check(Shell().binding?.validate(ActiveRig()).Length == 0 && Shell().skeleton_id == rigId &&
                Body().binding!.signature() == donorSignature && session._undo.Count == history + 1,
                "Transfer installs weights on different topology and leaves the donor mesh unchanged");
            session.undo();
            bool unbound = Shell().binding == null;
            session.redo();
            Check(unbound && Shell().binding?.validate(ActiveRig()).Length == 0,
                "One undo and redo restores the whole transferred binding");
            session.undo();
            session.undo();
            session.select(bodyId);
            await Settle();
            session.mode = "Object";
            int originalFaces = Body().mesh!.faces.Count;
            workspace.run_command("Subdivide");
            await Settle();
            var subdividedVisual = canvas.visuals[bodyId].As<MeshInstance3D>();
            Check(Body().mesh!.faces.Count > originalFaces && Body().binding?.validate(ActiveRig()).Length == 0 &&
                subdividedVisual.Skin != null && !subdividedVisual.Skeleton.IsEmpty,
                "The Subdivide command updates weighted geometry and its skin in the live viewport");
            session.undo();
            await Settle();
            Check(Body().mesh!.faces.Count == originalFaces && Body().binding!.signature() == donorSignature,
                "Undo from the workspace restores the original skin and geometry");
            var referenceVisual=canvas.visuals[bodyId].As<MeshInstance3D>();
            if(referenceVisual.Skin is { } canonicalSkin&&Body().binding is { } currentBinding)
            {
                using var customSkin=(Skin)canonicalSkin.Duplicate();
                customSkin.SetBindPose(0,new Transform3D(Basis.Identity,Vector3.Right*7));
                Check(ModelViewportPicking.CanonicalSkin(currentBinding,ActiveRig(),canonicalSkin)&&
                    !ModelViewportPicking.CanonicalSkin(currentBinding,ActiveRig(),customSkin),
                    "Posed picking accepts canonical binds and rejects a custom inverse bind");
                var smallOffset=canonicalSkin.GetBindPose(0);smallOffset.Origin+=Vector3.Right*1e-7f;
                customSkin.SetBindPose(0,smallOffset);
                Check(!ModelViewportPicking.CanonicalSkin(currentBinding,ActiveRig(),customSkin),
                    "Posed picking rejects a small noncanonical bind offset");
            }
            bool posedReference=ModelViewportPicking.PosedReferenceGeometry(canvas,Body(),referenceVisual,out var referenceTriangles,out var referenceTransform);
            Check(posedReference&&referenceTriangles!=null&&referenceTransform.IsFinite(),
                "The viewport prepares a rigged reference surface from the displayed skeleton pose");
            if(posedReference&&referenceTriangles!=null&&referenceVisual.GetNodeOrNull<Skeleton3D>(referenceVisual.Skeleton) is { } displayedRig)
            {
                var beforeFaces=referenceTriangles.GetFaces();
                var positions=Enumerable.Range(0,displayedRig.GetBoneCount()).Select(displayedRig.GetBonePosePosition).ToArray();
                for(int boneIndex=0;boneIndex<positions.Length;boneIndex++)
                    if(displayedRig.GetBoneParent(boneIndex)<0)displayedRig.SetBonePosePosition(boneIndex,positions[boneIndex]+Vector3.Right*.25f);
                bool updated=ModelViewportPicking.PosedReferenceGeometry(canvas,Body(),referenceVisual,out var movedTriangles,out _);
                Check(updated&&movedTriangles!=null&&!beforeFaces.SequenceEqual(movedTriangles.GetFaces()),
                    "Reference picking follows the displayed skeleton even when its pose differs from authored values");
                if(updated&&movedTriangles!=null)
                {
                    using var placementSnapshot=session.document.snapshot();
                    var originalItems=ModelDocumentOperations.Lookup(placementSnapshot);
                    var currentItems=ModelDocumentOperations.Lookup(session.document);
                    bool posedBounds=ModelViewportTransforms.TryPosedSurfaceBounds(canvas,bodyId,originalItems,currentItems,
                        out var placementWorld,out var placementBounds);
                    var expectedBounds=movedTriangles.GetMeta("kiwi_deformed_bounds").AsAabb();
                    Check(posedBounds&&placementWorld.IsEqualApprox(placementSnapshot.world_transform(placementSnapshot.component(rigId)!))&&
                        placementBounds.Position.IsEqualApprox(expectedBounds.Position)&&placementBounds.Size.IsEqualApprox(expectedBounds.Size),
                        "Surface placement uses the displayed posed-skin bounds in the original rig space");
                    using var placementRay=canvas.ray(canvas.project(new Vector3(.25f,0,.55f)));
                    var inverse=referenceTransform.AffineInverse();
                    var origin=inverse*placementRay["origin"].AsVector3();
                    var direction=(inverse.Basis*placementRay["direction"].AsVector3()).Normalized();
                    using var front=movedTriangles.IntersectRay(origin,direction);
                    bool placed=false;
                    if(front.TryGetValue("position",out var frontValue)&&frontValue.VariantType==Variant.Type.Vector3)
                    {
                        var surface=referenceTransform*frontValue.AsVector3();
                        var inside=RigViewportGeometry.InsideMeshPoint(movedTriangles,referenceTransform,surface,placementRay["direction"].AsVector3());
                        placed=inside.DistanceTo(surface)>.01f&&Math.Abs(inside.X-.25f)<.05f;
                    }
                    Check(placed,"Inside-mesh bone placement traces the currently posed skin");
                }
                for(int boneIndex=0;boneIndex<positions.Length;boneIndex++)displayedRig.SetBonePosePosition(boneIndex,positions[boneIndex]);
            }
            session.mode = "Face";
            session.elements = new[] { 0 };
            workspace.run_command("Separate faces");
            await Settle();
            var separated = session.primary();
            bool split = separated != null && separated.id != bodyId &&
                separated.binding?.validate(ActiveRig()).Length == 0 && Body().binding?.validate(ActiveRig()).Length == 0;
            Check(split, "The workspace command separates a rigged face while retaining both skins");
            if (split) session.undo();
            session.select(bodyId);
            session.mode = "Object";
            foreach (string command in new[] { "Quadrangulate", "Voxel Remesh", "Quad Remesh" })
            {
                workspace.run_command(command);
                var dialog = workspace.FindChild("GeometryOperation", true, false);
                Check(dialog != null, $"The {command} workspace command opens for a rigged mesh");
                if (command == "Voxel Remesh" && dialog != null)
                {
                    var resolution = dialog.FindChild("Resolution", true, false) as DragNumber;
                    var apply = dialog.FindChildren("*", "Button", true, false).OfType<Button>()
                        .FirstOrDefault(button => button.Text == "Remesh");
                    if (resolution != null) resolution.Value = 16;
                    int remeshHistory = session._undo.Count;
                    apply?.EmitSignal(Button.SignalName.Pressed);
                    await Settle();
                    bool remeshed = resolution != null && apply != null && session._undo.Count == remeshHistory + 1 &&
                        Body().binding?.validate(ActiveRig()).Length == 0 && Body().skin_mesh != null;
                    Check(remeshed, "Applying voxel remesh from the workspace retains the rigged skin");
                    if (remeshed) session.undo();
                    if (GodotObject.IsInstanceValid(dialog) && !dialog.IsQueuedForDeletion()) dialog.QueueFree();
                }
                else dialog?.QueueFree();
                await Settle();
            }
            ui.set_mode("Pose");
            // Setting the primary bone is not a single-selection operation.
            // Retained ancestor selections cause a group rotation to leave
            // a child's local orientation unchanged. Select only this bone.
            editor._native.select_only(1);
            canvas.tool = "Rotate";
            await Settle();
            var visual = canvas.visuals[bodyId].As<MeshInstance3D>();
            var skeleton = tool.nodes[rigId].As<Skeleton3D>();
            Check(visual.Skin != null && visual.GetNode(visual.Skeleton) == skeleton, "Authored mesh uses the preview Skeleton3D");
            var savedBinding=Body().binding;var savedSkin=Body().skin;var savedSkinMesh=Body().skin_mesh;
            Body().binding=null;Body().skin=null;Body().skin_mesh=null;
            tool.sync();
            Check(visual.Skin==null&&visual.Skeleton.IsEmpty,
                "A component without an active binding clears its previous viewport skin even when its rig association remains");
            Body().binding=savedBinding;Body().skin=savedSkin;Body().skin_mesh=savedSkinMesh;
            tool.sync();
            Check(visual.Skin!=null&&!visual.Skeleton.IsEmpty,"Restoring the binding reconnects the viewport skin");
            var originalMesh = Body().skin_mesh;
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var bakedBefore = visual.BakeMeshFromCurrentSkeletonPose();
            var before = Vertices(bakedBefore);
            var beforeRotation=Quaternion.FromEuler(Rotation()*(Mathf.Pi/180));
            var beforeWorldRotation=tool.world_bones()[1].Basis.Orthonormalized();
            var handles = tool.handles();
            var ring = handles["rings"].AsGodotArray()[2].AsVector2Array();
            bool rotationStarted=tool.begin_pose(2, ring[0]);
            tool.update_drag(ring[10]);
            tool.finish();
            await Settle();
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var bakedAfter = visual.BakeMeshFromCurrentSkeletonPose();
            var after = Vertices(bakedAfter);
            var rotationDelta=tool.world_bones()[1].Basis.Orthonormalized()*beforeWorldRotation.Inverse();
            float rotatedDegrees=Mathf.RadToDeg(rotationDelta.GetRotationQuaternion().GetAngle());
            if(rotatedDegrees>180)rotatedDegrees=360-rotatedDegrees;
            Check(rotationStarted&&Math.Abs(rotatedDegrees-56.25f)<.5f&&
                (rotationDelta*Vector3.Back).DistanceTo(Vector3.Back)<.001f&&
                beforeRotation.AngleTo(Quaternion.FromEuler(Rotation()*(Mathf.Pi/180)))>Mathf.DegToRad(20),
                $"Pose rotation handle rotates only the selected bone about the world Z axis by the dragged angle: {rotatedDegrees:F3} degrees");
            Check(!before.SequenceEqual(after) && Body().skin_mesh == originalMesh, "GPU skinning deforms actual mesh without rebuilding it");
            var expected = Body().binding!.deformed_points(ActiveRig(), 0);
            Check(expected.Length == after.Length && expected.Zip(after).All(pair => pair.First.DistanceTo(pair.Second) < 0.0002),
                "Rendered deformation matches the geometry used for picking");
            session.undo();
            await Settle();
            Check(beforeRotation.AngleTo(Quaternion.FromEuler(Rotation()*(Mathf.Pi/180))) < 0.001f, "Pose rotation is undoable");
            editor._native.select_many(new[]{0,1},false);canvas.tool="Move";
            var groupBefore=tool.world_bones().ToArray();var groupHandles=tool.handles();
            var groupOrigin=groupHandles["origin"].AsVector3();var groupHandle=groupHandles["ends"].AsVector2Array()[0];
            var groupTarget=groupHandle+canvas.project(groupOrigin+Vector3.Right*.25f)-canvas.project(groupOrigin);
            bool poseGroupStarted=tool.begin_pose(0,groupHandle);
            Check(poseGroupStarted&&tool._native.drag_bones.Count==2,"A multi-bone gesture retains the complete selection");
            if(poseGroupStarted){tool.update_drag(groupTarget);tool.finish();await Settle();}
            var groupAfter=tool.world_bones().ToArray();
            Check(poseGroupStarted&&groupAfter[0].Origin.DistanceTo(groupBefore[0].Origin+Vector3.Right*.25f)<.003f&&
                groupAfter[1].Origin.DistanceTo(groupBefore[1].Origin+Vector3.Right*.25f)<.003f&&tool._native.drag_bones.Count==0,
                "A group move transforms both bones once and clears gesture state");
            if(poseGroupStarted)session.undo();editor._native.select_only(1);canvas.tool="Rotate";await Settle();
            handles = tool.handles();
            var viewRing = handles["view_ring"].AsVector2Array();
            var beforeViewRotation = tool.world_bones()[1].Basis.Orthonormalized();
            Check(tool.handle_at(viewRing[0], handles) == -1 && tool.begin_pose(-1, viewRing[0]),
                "The outer rotation ring selects view-axis bone rotation");
            tool.update_drag(viewRing[16]);
            tool.finish();
            await Settle();
            var afterViewRotation = tool.world_bones()[1].Basis.Orthonormalized();
            var viewDelta = afterViewRotation * beforeViewRotation.Inverse();
            var viewAxis = canvas.camera.GlobalBasis.Z.Normalized();
            Check((viewDelta * viewAxis).DistanceTo(viewAxis) < .001f &&
                Math.Abs(viewDelta.GetRotationQuaternion().GetAngle()) > .5f,
                "The view ring rotates bones around the camera axis");
            session.undo();
            await Settle();
            canvas.tool = "Move";
            double previousGridStep = canvas.grid_step;
            canvas.grid_step = .25;
            handles = tool.handles();
            Vector3 moveOrigin = handles["origin"].AsVector3();
            Vector2 moveHandle = handles["ends"].AsVector2Array()[0];
            Vector2 moveTarget = moveHandle + canvas.project(moveOrigin + Vector3.Right * .37f) - canvas.project(moveOrigin);
            Check(tool.begin_pose(0, moveHandle), "Bone move handle starts");
            tool.update_drag(moveTarget, true);
            tool.finish();
            await Settle();
            Vector3 movedOrigin = tool.world_bones()[1].Origin;
            Check(Math.Abs(movedOrigin.X - moveOrigin.X - .25f) < .003f &&
                Math.Abs(movedOrigin.Y - moveOrigin.Y) < .003f,
                "Bone movement uses the configured grid increment on the selected axis");
            session.undo();
            canvas.grid_step = previousGridStep;
            canvas.tool = "Rotate";
            await Settle();
            var context = workspace.Get("context").As<Control>();
            var reach = context.GetChildren().OfType<CheckButton>().Single(button => button.Text == "Reach");
            reach.ButtonPressed = true;
            await Settle();
            Vector3 Tip()
            {
                var world = tool.world_bones();
                return KiwiRigMath.tail(ActiveRig().bones[1], world[1]);
            }
            Vector3 oldTip = Tip();
            Vector3 target = oldTip + new Vector3(.65f, -.5f, 0);
            int beforeReach = session._undo.Count;
            Drag(canvas.project(oldTip), canvas.project(target));
            await Settle();
            Check(Tip().DistanceTo(target) < .003f && session._undo.Count == beforeReach + 1,
                "Reach poses both bones so the tip follows the viewport cursor as one action");
            session.undo();
            await Settle();
            Check(Tip().DistanceTo(oldTip) < .001f, "Undo restores both poses after Reach");
            context.GetChildren().OfType<CheckButton>().Single(button => button.Text == "Reach").ButtonPressed = false;
            canvas.tool = "Scale";
            handles = tool.handles();
            var axis = handles["ends"].AsVector2Array()[0];
            tool.begin_pose(0, axis);
            tool.update_drag(axis + (axis - handles["center"].AsVector2()) * 0.5f);
            tool.finish();
            await Settle();
            Check(ActiveRig().bones[1]["scale"].AsVector3().DistanceTo(new Vector3(1.5f, 1, 1)) < 0.001, "Axis scale handle scales the selected bone axis");
            session.undo();
            canvas.tool = "Rotate";
            await Settle();

            ui.set_mode("Weight");
            editor.selected_bone = 1;
            tool.weight_tool = "Select vertices";
            tool.select_region(new Rect2(Vector2.Zero, canvas.Size));
            Check(tool.region.Count > 0, "Weight mode box selects actual vertices");
            var weights = Body().binding!.weights[0].ToArray();
            tool.brush_value = 0.17;
            history = session._undo.Count;
            tool.fill_region();
            await Settle();
            Check(!Body().binding!.weights[0].SequenceEqual(weights) && session._undo.Count == history + 1 &&
                session._undo[^1].ContainsKey("custom"), "Region fill changes weights with sparse undo");
            session.undo();
            await Settle();
            Check(Body().binding!.weights[0].SequenceEqual(weights), "Undo restores exact region weights");
            tool.weight_tool = "Select faces";
            tool.region.Clear();
            tool.select_region(new Rect2(canvas.project(new Vector3(0.25f, 1, 0.55f)), Vector2.Zero));
            await Settle();
            Check(tool.region.Count == 3, "Face weighting selects only the hit triangle");
            tool.weight_tool = "Brush";
            tool.region.Clear();
            tool.brush_mode = "Replace";
            tool.brush_value = 0.31;
            tool.brush_radius = 1.2;
            tool.brush_strength = 1;
            tool.paint_hidden = true;
            long original = Body().binding!.signature();
            var sample = canvas.project(new Vector3(0.3f, 1, 0.55f));
            void StartWeight(bool subtract)
            {
                tool.drag = "weight";
                tool.stroke_session = session;
                tool.paint(sample, subtract, true);
            }
            int paintNotifications = 0;
            void CountPaintNotification() => paintNotifications++;
            session.changed += CountPaintNotification;
            tool.brush_strength = 0;
            StartWeight(false);
            Check(tool.weight_before.Count == 0 && paintNotifications == 0,
                "A zero-strength weight stroke does not rebuild the preview or create weight changes");
            tool.finish();
            session.changed -= CountPaintNotification;
            tool.brush_strength = 1;
            StartWeight(false);
            Check(tool.weight_before.Count > 0, "Weight brush hits the deformed mesh");
            using (var paintGeometry = tool._paint_geometry(Body()))
            {
                var surfaces = paintGeometry["points"].AsGodotArray();
                var blocks = paintGeometry["surface_blocks"].AsGodotArray();
                Check(blocks.Count == surfaces.Count && Enumerable.Range(0, surfaces.Count).All(surface =>
                    blocks[surface].AsGodotArray<Aabb>().Count ==
                    (surfaces[surface].AsVector3Array().Length + RigPaintGeometry.PaintBoundsBlockSize - 1) /
                    RigPaintGeometry.PaintBoundsBlockSize),
                    "Weight-paint hit geometry includes bounds for every vertex block");
            }
            long frozenGeometry=tool._paint_geometry(Body())["key"].AsInt64();
            tool._native.last_geometry_refresh=-1000;
            tool.paint(sample+Vector2.Right,false,true);
            long refreshedGeometry=tool._paint_geometry(Body())["key"].AsInt64();
            Check(refreshedGeometry!=frozenGeometry,
                "A continuing weight stroke refreshes its posed hit geometry after weights change");
            tool.finish();
            await Settle();
            Check(Body().binding!.validate(ActiveRig()).Length == 0 && visual.MaterialOverride is StandardMaterial3D { VertexColorUseAsAlbedo: true },
                "Weight paint stays normalized and appears on the non-destructive heatmap");
            long painted = Body().binding!.signature();
            session.undo();
            await Settle();
            Check(Body().binding!.signature() == original, "Brush undo restores the original influences");
            session.redo();
            await Settle();
            Check(Body().binding!.signature() == painted, "Brush redo restores painted influences");
            tool.brush_mode="Smooth";
            StartWeight(false);
            bool smoothed=tool.weight_before.Count>0;
            tool.finish();
            await Settle();
            Check(Body().binding!.validate(ActiveRig()).Length==0,
                "Smoothing a weight stroke keeps influences valid");
            if(smoothed)
            {
                session.undo();await Settle();
                Check(Body().binding!.signature()==painted,"Undo restores the weights before smoothing");
            }
            tool.brush_mode="Replace";
            StartWeight(true);
            Check(tool.weight_before.Count > 0, "A subtract stroke records changed vertices");
            tool.finish(true);
            await Settle();
            Check(Body().binding!.signature() == painted, "Cancelling restores exact weights");
            tool.brush_value=.83;StartWeight(false);
            var originalDocument=session.document;
            tool._native.stroke_document=originalDocument;tool._native.stroke_rig=ActiveRig();
            var replacementDocument=originalDocument.snapshot();
            long replacementWeights=replacementDocument.component(bodyId)!.binding!.signature();
            session.document=replacementDocument;
            tool.finish(true);
            Check(originalDocument.component(bodyId)!.binding!.signature()==painted&&
                  replacementDocument.component(bodyId)!.binding!.signature()==replacementWeights,
                "An interrupted weight stroke restores only its original document");
            session.document=originalDocument;
            await Settle();
            // Exercise the real pointer-entry path: the stroke must register
            // with model history so starting a different edit cannot capture
            // half-painted weights in its own snapshot.
            tool.brush_value = .83;
            using (var press = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = sample })
                tool.handle_event(press);
            Check(tool.drag == "weight" && session._pending_source_valid() && tool.weight_before.Count > 0,
                "A live weight stroke registers a pending cancellation");
            session.begin();
            Check(tool.drag == "" && !session._pending_source_valid() && Body().binding!.signature() == painted,
                "Starting another edit cancels and restores the unfinished weight stroke");
            session.cancel();
            await Settle();
            using(var componentCopies=new ModelComponentOperations())
            {
                var second=(KiwiModelComponent)componentCopies.copy_component(Body(),true);
                session.document.components.Add(second);session.select(bodyId);session.select(second.id,true);
                long firstBefore=Body().binding!.signature(),secondBefore=second.binding!.signature();
                tool.brush_value=.83;StartWeight(false);tool.finish();await Settle();
                Check(Body().binding!.signature()!=firstBefore&&second.binding!.signature()!=secondBefore,
                    "One weight brush stroke updates every selected skinned component under the brush");
                session.undo();await Settle();
                Check(Body().binding!.signature()==firstBefore&&session.document.component(second.id)?.binding?.signature()==secondBefore,
                    "One undo restores the entire multi-component weight stroke");
                session.document.components.Remove(session.document.component(second.id)!);session.select(bodyId);
            }
            editor.detach();
            await Settle();
            Check(visual.Skin == null && visual.Skeleton.IsEmpty && visual.MaterialOverride == null, "Detach removes the preview skin and heatmap");
            session.undo();
            await Settle();
            Check(visual.Skin != null && visual.MaterialOverride != null, "Undo restores skin and heatmap together");
            ui.set_mode("Envelope");
            editor.selected_bone = 1;
            await Settle();
            var bone = ActiveRig().bones[1];
            var boneTransform = BoneTransforms()[1];
            var center = boneTransform.Origin.Lerp(KiwiRigMath.tail(bone, boneTransform), 0.5f);
            float radius = bone["radius"].AsSingle();
            Drag(canvas.project(center + Vector3.Right * radius), canvas.project(center + Vector3.Right * radius * 1.5f));
            await Settle();
            Check(ActiveRig().bones[1]["radius"].AsSingle() > radius * 1.3, "Viewport envelope radius can be dragged");

            var gear = session.add("Gear", new Settings(), new Vector3(1, 1, 0));
            string gearId = gear.id;
            editor.rig_id = rigId;
            editor.selected_bone = 1;
            Check(editor.bind("Rigid").Length == 0, "Mechanical component binds rigidly");
            ui.set_mode("Pose");
            await Settle();
            var gearVisual = canvas.visuals[gearId].As<MeshInstance3D>();
            var gearBefore = gearVisual.Transform;
            editor.pose("rotation", Vector3.Back * 40);
            await Settle();
            Check(!gearVisual.Transform.IsEqualApprox(gearBefore) && session.document.component(gearId)?.skin == null, "Rigid attachments follow the bone without deforming");
            using(var savedScene=session.document.snapshot())
            {
                var savedItems=ModelDocumentOperations.Lookup(savedScene);var liveItems=ModelDocumentOperations.Lookup(session.document);
                bool driven=ModelViewportTransforms.MovesWithSelection(savedItems,savedItems[gearId],new[]{rigId})&&
                    ModelViewportTransforms.TryRigDrivenRigidBounds(canvas,savedItems[gearId],liveItems[gearId],savedItems,liveItems,out var drivenWorld,out _)&&
                    drivenWorld.IsEqualApprox(gearVisual.Transform);
                Check(driven,"Surface placement includes a posed rigid attachment driven by the selected rig");
            }
            session.select(gearId);session.mode="Object";
            using(var handleGeometry=canvas.geometry())
                Check(handleGeometry.TryGetValue("pivot",out var handlePivot)&&
                    handlePivot.AsVector3().IsEqualApprox(gearVisual.Transform*session.document.component(gearId)!.pivot),
                    "Object transform handles follow a posed rigid attachment");
            session.begin();
            var sourceDocument=session._gesture["document"].As<Resource>();
            var gestureLookup=ModelDocumentOperations.Lookup(session.document);
            var originalVisual=gearVisual.Transform;
            string captureError=RigidObjectGesture.Capture(canvas,gestureLookup,new[]{gearId});
            var gestureGear=session.document.component(gearId)!;
            var move=new Transform3D(new Basis(Vector3.Up,.3f),new Vector3(.4f,.2f,0));
            gestureGear.transform=move*gestureGear.transform;
            canvas.sync();
            bool previewCorrect=captureError.Length==0&&gearVisual.Transform.IsEqualApprox(move*originalVisual);
            string finishError=captureError.Length==0?RigidObjectGesture.Commit(canvas,gestureLookup):captureError;
            if(gestureGear.HasMeta(RigidObjectGesture.StateKey))gestureGear.RemoveMeta(RigidObjectGesture.StateKey);
            if(gestureGear.HasMeta("rigid_object_transform_preview"))gestureGear.RemoveMeta("rigid_object_transform_preview");
            if(finishError.Length==0)finishError=session.complete_rigid_object_transforms(sourceDocument);
            if(finishError.Length==0)session.commit("Move rigid attachment");else session.cancel();
            await Settle();
            bool committed=finishError.Length==0&&canvas.visuals[gearId].As<MeshInstance3D>().Transform.IsEqualApprox(move*originalVisual);
            if(finishError.Length==0)session.undo();
            await Settle();
            Check(previewCorrect&&committed&&canvas.visuals[gearId].As<MeshInstance3D>().Transform.IsEqualApprox(originalVisual),
                "Rigid attachment preview, commit and undo preserve its displayed bone pose: "+finishError);
            Variant saved = workspace.save_to(path);
            if (saved.VariantType == Variant.Type.Signal)
            {
                var signal = saved.AsSignal();
                var result = await ToSignal(signal.Owner, signal.Name);
                saved = result[0];
            }
            Check(saved.AsInt32() == (int)Error.Ok, "Editable mixed rig saves through the workspace");
            var state = workspace.capture_state();
            workspace.open_source(new KiwiModelDocument());
            workspace.open_source(path, state);
            await Settle();
            Check(workspace.session == session && tool.editor?.rig_id == rigId && tool.editor.enabled, "Tab switching restores the active rig and undo session");
            using var loaded = ResourceLoader.Load<KiwiModelDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(loaded.validate().Length == 0 && loaded.component(bodyId)?.binding != null &&
                loaded.component(gearId)?.binding?.rigid_bone_id.Length > 0, "Round-trip preserves soft and rigid bindings");
            const string capture = "res://.godot/verification/model_workspace/rig_authoring.png";
            DirAccess.MakeDirRecursiveAbsolute(capture.GetBaseDir());
            await Settle(1);
            RenderingServer.ForceSync();
            RenderingServer.ForceDraw(false);
            using (var snapshot = window.GetTexture().GetImage()) Check(snapshot.SavePng(capture) == Error.Ok, "Rendered rig viewport is captured");
            session.select(bodyId);
            ui.bind_async("Smooth");
            Check(ui.worker.VariantType == Variant.Type.Object, "A new weight job is active before switching documents");
            workspace.open_source(new KiwiModelDocument());
            await Settle();
            Check(workspace.session.document.components.Count == 0 && ui.worker.VariantType == Variant.Type.Nil,
                "Switching documents cancels the weight worker");
            tool.editor!.empty_rig();
            ui.set_mode("Weight");
            await Settle();
            Check(workspace.properties.GetChildCount() > 0, "Empty armatures enter Weight mode safely");
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            workspace.QueueFree();
            await Settle(8);
            DirAccess.RemoveAbsolute(path);
        }
        GD.Print($"RIG_AUTHORING_VIEWPORT checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }
}
