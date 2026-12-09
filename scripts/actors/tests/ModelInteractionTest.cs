using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;

public partial class ModelInteractionTest : Node
{
    private int _checks;
    private int _failures;
    private KiwiModelWorkspace _workspace = null!;
    private KiwiModelSession Session => _workspace.session;
    private KiwiModelViewport Canvas => _workspace.canvas;
    private KiwiModelComponent Selected => Session.primary()!;
    private KiwiModelMesh Mesh => Selected.mesh!;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool result, string label)
    {
        _checks++;
        if (!result) _failures++;
        GD.Print(result ? "PASS " : "FAIL ", label);
    }

    private async Task Settle(int frames = 4)
    {
        for (int frame = 0; frame < frames; frame++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private void Click(Vector2 point, bool pressed)
    {
        var position = Canvas.GetGlobalTransformWithCanvas() * point;
        using var input = new InputEventMouseButton
        {
            ButtonIndex = MouseButton.Left, Pressed = pressed, Position = position, GlobalPosition = position
        };
        GetTree().Root.PushInput(input, true);
    }

    private void Motion(Vector2 point)
    {
        var position = Canvas.GetGlobalTransformWithCanvas() * point;
        using var input = new InputEventMouseMotion { Position = position, GlobalPosition = position, ButtonMask = MouseButtonMask.Left };
        GetTree().Root.PushInput(input, true);
    }

    private static Vector2 End(Settings geometry, int axis) => geometry["ends"].AsVector2Array()[axis];
    private static Vector2 Center(Settings geometry) => geometry["center"].AsVector2();

    private Vector2 Extend(Settings geometry, int axis, float scale) =>
        Canvas.project(geometry["pivot"].AsVector3() + geometry["axes"].AsGodotArray()[axis].AsVector3() * (geometry["length"].AsSingle() * scale));

    private async void Run()
    {
        try
        {
            GetTree().Root.Size = new Vector2I(1440, 960);
            GetTree().Root.GuiEmbedSubwindows = true;
            _workspace = new KiwiModelWorkspace();
            AddChild(_workspace);
            _workspace.open_source(new KiwiModelDocument());
            string box = Session.add("Box").id;
            Canvas.frame();
            await Settle();
            HistoryAndTransforms();
            await SelectionAndPlacement(box);
            await SelfSnapping();
            await SnapExcludesMovingHierarchy();
            await FeatureSnapWithoutTarget();
            await SmallTransformPicking();
            await DeformedSelection();
            await ShapeAwareObjectSelection();
            RetopologyDeformationSignature();
            await SurfaceDrawing();
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            _workspace?.QueueFree();
            await Settle(2);
            GD.Print($"MODEL_INTERACTION checks={_checks} failures={_failures}");
            GetTree().Quit(_failures);
        }
    }

    private void RetopologyDeformationSignature()
    {
        var visual = new MeshInstance3D();
        var skeleton = new Skeleton3D { Name = "RetopologySkeleton" };
        using var skin = new Skin();
        using var mesh = new ArrayMesh();
        using var arrays = new Godot.Collections.Array(); arrays.Resize((int)Godot.Mesh.ArrayType.Max);
        arrays[(int)Godot.Mesh.ArrayType.Vertex] = new[] { Vector3.Zero, Vector3.Right, Vector3.Up };
        using var shape = new Godot.Collections.Array(); shape.Resize((int)Godot.Mesh.ArrayType.Max);
        shape[(int)Godot.Mesh.ArrayType.Vertex] = new[] { Vector3.Up, Vector3.One, Vector3.Up * 2 };
        mesh.AddBlendShape("Expression");
        mesh.AddSurfaceFromArrays(Godot.Mesh.PrimitiveType.Triangles, arrays, new Godot.Collections.Array<Godot.Collections.Array> { shape });
        visual.Mesh = mesh; visual.Skin = skin; AddChild(visual); visual.AddChild(skeleton);
        visual.Skeleton = new NodePath("RetopologySkeleton"); skeleton.AddBone("Root");
        const string id = "retopology-deformation-test"; Canvas.visuals[id] = visual;
        long initial = ModelViewportInput.RetopologyVisualSignature(Canvas, id);
        visual.SetBlendShapeValue(0, .5f);
        long shaped = ModelViewportInput.RetopologyVisualSignature(Canvas, id);
        skeleton.SetBonePosePosition(0, Vector3.Right);
        long posed = ModelViewportInput.RetopologyVisualSignature(Canvas, id);
        Check(initial != shaped && shaped != posed,
            "Retopology detects changes to reference blend shapes and bone poses");
        Canvas.visuals.Remove(id); visual.Skeleton=new NodePath();visual.Skin=null;visual.Mesh=null;visual.Free();
    }

    private async Task ShapeAwareObjectSelection()
    {
        _workspace.open_source(new KiwiModelDocument());
        var item = Session.add("Box");
        var topology = item.mesh!;
        using var rendered = topology.render_mesh(item.surface_materials);
        var shaped = new ArrayMesh { BlendShapeMode = Godot.Mesh.BlendShapeMode.Relative };
        shaped.AddBlendShape("Move");
        for (int surface = 0; surface < rendered.GetSurfaceCount(); surface++)
        {
            using var arrays = rendered.SurfaceGetArrays(surface);
            var shape = new Godot.Collections.Array(); shape.Resize((int)Godot.Mesh.ArrayType.Max);
            int count = arrays[(int)Godot.Mesh.ArrayType.Vertex].AsVector3Array().Length;
            shape[(int)Godot.Mesh.ArrayType.Vertex] = Enumerable.Repeat(Vector3.Right * 1.5f, count).ToArray();
            if (arrays[(int)Godot.Mesh.ArrayType.Normal].VariantType != Variant.Type.Nil)
                shape[(int)Godot.Mesh.ArrayType.Normal] = arrays[(int)Godot.Mesh.ArrayType.Normal];
            if (arrays[(int)Godot.Mesh.ArrayType.Tangent].VariantType != Variant.Type.Nil)
                shape[(int)Godot.Mesh.ArrayType.Tangent] = arrays[(int)Godot.Mesh.ArrayType.Tangent];
            shaped.AddSurfaceFromArrays(rendered.SurfaceGetPrimitiveType(surface), arrays,
                new Godot.Collections.Array<Godot.Collections.Array> { shape }, flags: rendered.SurfaceGetFormat(surface));
        }
        item.geometry_source = shaped;
        item.geometry_source_hash = GD.Hash(new Godot.Collections.Array { topology.vertices, topology.faces,
            topology.uv, topology.materials, topology.corner_colors });
        ModelBlendShapeValues.Write(item, "Move", 1);
        Session.mode = "Object";
        Canvas.set_view("Front"); Canvas.frame(); Canvas.xray = true; Canvas.sync();
        await Settle();
        var point = Canvas.project(Vector3.Right * 1.5f);
        Canvas.box_select(new Rect2(point - Vector2.One * 3, Vector2.One * 6), false);
        Check(Session.selected.Contains(item.id), "Object rectangle selection follows the displayed blend shape");
        Session.mode = "Vertex"; Session.elements = new[] { 0 }; Canvas.tool = "Move";
        using var before = Canvas.geometry();
        Vector3 originalBase = topology.vertices[0];
        Vector3 originalVisible = originalBase + Vector3.Right * 1.5f;
        Check(before.Count > 0 && before["pivot"].AsVector3().IsEqualApprox(originalVisible),
            "Vertex handles follow the displayed blend shape");
        if (before.Count > 0)
        {
            Vector2 start = before["center"].AsVector2();
            bool began = Canvas.begin_transform(-1, start);
            if (began)
            {
                Canvas.update_transform(start + new Vector2(25, 0));
                Canvas.sync();
                using var during = Canvas.geometry();
                Check(during.Count > 0 && during["pivot"].AsVector3().DistanceTo(originalVisible) > .001f,
                    "The shaped vertex preview moves with its handle during a drag");
                Canvas.finish_transform(); Canvas.sync();
                var updated = Session.document.component(item.id)!;
                Check(updated.geometry_source is ArrayMesh updatedSource && updatedSource.GetBlendShapeCount() == 1 &&
                    Math.Abs(ModelBlendShapeValues.Read(updated, "Move") - 1) < .001 &&
                    updated.mesh!.vertices[0].DistanceTo(originalBase) > .001f,
                    "Committing the edit preserves the active shape target and its value");
                using var next = Canvas.geometry();
                if (next.Count > 0 && Canvas.begin_transform(-1, next["center"].AsVector2()))
                {
                    var beforeGesture = (Vector3[])updated.mesh!.vertices.Clone();
                    Canvas.update_transform(next["center"].AsVector2() + new Vector2(12, 0));
                    var beforeStale = (Vector3[])updated.mesh.vertices.Clone();
                    ModelBlendShapeValues.Write(updated, "Move", 0);
                    Canvas.update_transform(next["center"].AsVector2() + new Vector2(25, 0));
                    Check(updated.mesh.vertices.SequenceEqual(beforeStale),
                        "Changing an active shape to zero cannot apply a stale vertex transform");
                    Canvas.finish_transform(); Canvas.sync();
                    Check(Session.document.component(item.id)!.mesh!.vertices.SequenceEqual(beforeGesture),
                        "Releasing a drag after a shape change cancels the whole stale edit");
                }
                else Check(false, "A second shaped vertex transform can begin");
            }
            else Check(false, "A shaped vertex transform can begin");
        }
        // A rigidly attached shaped mesh must use its posed bone transform
        // and the displayed shape for picking, handles and vertex edits.
        string shapedId=item.id;
        Session.mode="Object"; Session.select(shapedId);
        using var rigEditor=KiwiRigEditor.for_session(Session);
        var rig=rigEditor.create("Tentacle",2);
        if(rig!=null)
        {
            Session.select(shapedId); rigEditor.selected_bone=0;
            string error=rigEditor.bind("Rigid");
            var attached=Session.document.component(shapedId);
            Check(error.Length==0 && attached?.binding is { rigid_bone_id.Length: > 0 },
                "An imported shaped mesh can be attached rigidly to a bone");
            if(error.Length==0 && attached?.mesh!=null)
            {
                var root=Session.document.component(rig.id)!.bones[0]; root["position"]=root["position"].AsVector3()+new Vector3(.7f,.2f,0);
                root["rotation"]=new Vector3(0,0,35);
                Session.mode="Vertex"; Session.elements=new[]{0}; Canvas.sync(); await Settle(); Canvas.sync();
                var displayed=Canvas.visuals[shapedId].As<MeshInstance3D>();
                Vector3 baseBefore=attached.mesh.vertices[0];
                Vector3 expected=displayed.Transform*(baseBefore+Vector3.Right*1.5f);
                using var rigidHandles=Canvas.geometry();
                Check(rigidHandles.Count>0&&rigidHandles["pivot"].AsVector3().DistanceTo(expected)<.001f,
                    "Rigid shaped vertex handles follow the posed bone and shape");
                if(rigidHandles.Count>0 && Canvas.begin_transform(-1,rigidHandles["center"].AsVector2()))
                {
                    Canvas.update_transform(rigidHandles["center"].AsVector2()+new Vector2(25,0)); Canvas.sync();
                    using var preview=Canvas.geometry();
                    Check(preview.Count>0&&preview["pivot"].AsVector3().DistanceTo(expected)>.001f,
                        "Rigid shaped geometry follows its handles during a drag");
                    Canvas.finish_transform(); Canvas.sync();
                    var committed=Session.document.component(shapedId);
                    Check(committed?.binding is { rigid_bone_id.Length: > 0 } binding &&
                          committed.geometry_source is ArrayMesh shapeMesh && binding.source_mesh==shapeMesh &&
                          shapeMesh.GetBlendShapeCount()==1 && committed.mesh!.vertices[0].DistanceTo(baseBefore)>.001f,
                        "Committing a rigid shaped vertex edit preserves the attachment and shape target");
                    Session.select(shapedId);Session.mode="Vertex";Session.elements=new[]{0};
                    string smoothError=Session.edit_mesh("Smooth",.25);
                    Check(smoothError.Length==0&&Session.document.component(shapedId)?.binding is { rigid_bone_id.Length: > 0 },
                        "Selected vertices on a rigid attachment can be smoothed while preserving the binding");
                    if(smoothError.Length==0)Session.undo();
                }
                else Check(false,"A rigid shaped vertex transform can begin");
            }
            Session.mode="Object"; Session.select(shapedId);
            string softError=rigEditor.bind("Distance");
            var softItem=Session.document.component(shapedId);
            Check(softError.Length==0 && softItem?.binding is { rigid_bone_id.Length: 0 } && softItem.skin_mesh!=null,
                "The shaped mesh can be switched to a soft skin");
            if(softError.Length==0 && softItem?.binding is { } softBinding && softItem.mesh!=null)
            {
                Session.mode="Vertex"; Session.elements=new[]{0}; Canvas.sync(); await Settle(); Canvas.sync();
                var softVisual=Canvas.visuals[shapedId].As<MeshInstance3D>();
                Check(ModelViewportPicking.SelectedForViewport(Session).SequenceEqual(new[]{0}),
                    "Viewport transforms retain the selected vertex on a bound skin");
                var skeleton=softVisual.GetNodeOrNull<Skeleton3D>(softVisual.Skeleton);
                System.Collections.Generic.Dictionary<int,Transform3D> frames=new();
                bool mapped=skeleton!=null && softVisual.Skin!=null &&
                    ModelViewportInput.ProjectionSkinFrames(softBinding,skeleton,softVisual.Skin,
                        softItem.mesh.vertices,new[]{0},out frames);
                if(skeleton!=null&&softVisual.Skin!=null&&softBinding.source_mesh is ArrayMesh sourceSkin)
                {
                    var repeated=new[]{softItem.mesh.vertices[0],softItem.mesh.vertices[0]};
                    bool framesMapped=ModelViewportInput.ProjectionSkinFrames(softBinding,skeleton,softVisual.Skin,repeated,new[]{0,1,0},out var repeatedFrames);
                    bool offsetsMapped=ModelViewportInput.ProjectionBlendOffsets(sourceSkin,repeated,new[]{0,1,0},
                        ModelViewportPicking.ShapeWeights(softItem,sourceSkin),out var repeatedOffsets);
                    Check(framesMapped&&offsetsMapped&&repeatedFrames.Count==2&&repeatedOffsets.Count==2&&
                        repeatedFrames[0].IsEqualApprox(repeatedFrames[1])&&repeatedOffsets[0].IsEqualApprox(repeatedOffsets[1]),
                        "Skin projection maps repeated positions and selected indices consistently");
                    var restVertices=softItem.mesh.vertices;
                    bool created=ModelSkinEditProjection.TryCreate(softBinding,skeleton,softVisual.Skin,
                        skeleton.GlobalTransform,softVisual.GlobalTransform,restVertices,
                        new float[sourceSkin.GetBlendShapeCount()],out var zeroShapeProjection);
                    bool roundTrip=false,originPreview=false;
                    if(created&&zeroShapeProjection!=null&&zeroShapeProjection.Display(restVertices,out var visible))
                    {
                        roundTrip=zeroShapeProjection.RestPosition(0,visible[0],out var restored)&&
                            restored.IsEqualApprox(restVertices[0]);
                        originPreview=zeroShapeProjection.DisplayOrigins(new[]{restVertices[0]},new[]{0},out var duplicated)&&
                            duplicated[0].IsEqualApprox(visible[0]);
                    }
                    Check(created&&roundTrip&&originPreview,
                        "Skin projection without active shape offsets round-trips and previews generated vertices");
                }
                Vector3 expected=mapped ? softVisual.GlobalTransform*(frames[0]*(softItem.mesh.vertices[0]+Vector3.Right*1.5f)) : Vector3.Zero;
                if(ModelViewportPicking.PosedReferenceGeometry(Canvas,softItem,softVisual,out var posedTriangles,out var posedTransform) && posedTriangles!=null)
                {
                    var faces=posedTriangles.GetFaces();
                    if(faces.Length>=3)
                    {
                        Vector3 center=posedTransform*((faces[0]+faces[1]+faces[2])/3);
                        Vector2 screen=Canvas.project(center);
                        Session.mode="Object";Canvas.xray=true;Session.selected.Clear();
                        Canvas.box_select(new Rect2(screen-Vector2.One*3,Vector2.One*6),false);
                        Check(Session.selected.Contains(shapedId),"Object box selection follows the posed skinned surface");
                        Canvas.xray=false;Session.select(shapedId);Session.mode="Vertex";Session.elements=new[]{0};
                    }
                    else Check(false,"Posed skin has triangles for object selection");
                }
                else Check(false,"Posed skin can be used for object box selection");
                using var softHandles=Canvas.geometry();
                Check(mapped && softHandles.Count>0 && softHandles["pivot"].AsVector3().DistanceTo(expected)<.001f,
                    "Soft-skinned shaped vertex handles follow the posed surface");
                Vector3 beforeSoft=softItem.mesh.vertices[0];
                if(mapped && softHandles.Count>0 && Canvas.begin_transform(-1,softHandles["center"].AsVector2()))
                {
                    Canvas.update_transform(softHandles["center"].AsVector2()+new Vector2(25,0)); Canvas.sync();
                    using var preview=Canvas.geometry();
                    Check(preview.Count>0 && preview["pivot"].AsVector3().DistanceTo(expected)>.001f,
                        "Soft-skinned shaped geometry follows the vertex drag");
                    Canvas.finish_transform(); Canvas.sync();
                    var committed=Session.document.component(shapedId);
                    Check(committed?.binding is { rigid_bone_id.Length: 0 } && committed.skin_mesh!=null &&
                          committed.geometry_source is ArrayMesh shapedSource && shapedSource.GetBlendShapeCount()==1 &&
                          committed.mesh!.vertices[0].DistanceTo(beforeSoft)>.001f,
                        "Committing a posed soft-skin edit preserves its weights and shape target");
                    if(committed?.mesh!=null)
                    {
                        Session.select(shapedId); Session.mode="Face"; Session.elements=new[]{0}; Canvas.sync();
                        Vector2 extrusionStart=Canvas.project(expected);
                        int originalCount=committed.mesh.vertices.Length;
                        if(Canvas.begin_extrusion(extrusionStart))
                        {
                            Canvas.update_extrusion(extrusionStart+new Vector2(0,-35)); Canvas.sync();
                            Check(Canvas.ExtrusionDisplay!=null && Canvas.ExtrusionDisplay.vertices.Length>originalCount,
                                "A posed soft-skin extrusion previews newly generated vertices");
                            Canvas.finish_extrusion(); Canvas.sync();
                            committed=Session.document.component(shapedId);
                            Check(committed?.binding is { rigid_bone_id.Length: 0 } && committed.skin_mesh!=null &&
                                  committed.mesh!.vertices.Length>originalCount && committed.geometry_source is ArrayMesh extrudedSource &&
                                  extrudedSource.GetBlendShapeCount()==1,
                                "Posed soft-skin extrusion preserves the skin and shape target: "+_workspace.Get("status").As<Label>().Text);
                            if(committed?.mesh!=null)
                            {
                                Session.mode="Face"; Session.elements=new[]{0}; Canvas.sync();
                                var beforeInterrupted=(Vector3[])committed.mesh.vertices.Clone();
                                if(Canvas.begin_extrusion(extrusionStart))
                                {
                                    Canvas.update_extrusion(extrusionStart+new Vector2(0,-20));
                                    var posedRoot=Session.document.component(rig.id)!.bones[0];
                                    posedRoot["rotation"]=posedRoot["rotation"].AsVector3()+new Vector3(0,0,15);
                                    Canvas.sync(); Canvas.finish_extrusion(); Canvas.sync();
                                    committed=Session.document.component(shapedId);
                                    Check(committed?.mesh!=null && committed.mesh.vertices.SequenceEqual(beforeInterrupted),
                                        "Changing the rig pose cancels an in-progress skin extrusion");
                                }
                                else Check(false,"A second soft-skin extrusion can begin");
                            }
                        }
                        else Check(false,"A posed soft-skin face extrusion can begin");
                        Session.select(shapedId); Session.mode="Vertex"; Session.elements=new[]{0}; Canvas.sync();
                        using var next=Canvas.geometry(); var beforeSwitch=(Vector3[])committed.mesh.vertices.Clone();
                        if(next.Count>0 && Canvas.begin_transform(-1,next["center"].AsVector2()))
                        {
                            Canvas.update_transform(next["center"].AsVector2()+new Vector2(12,0));
                            Session.select(rig.id);
                            Canvas.update_transform(next["center"].AsVector2()+new Vector2(25,0));
                            Check(!Canvas._drag && Session.document.component(shapedId)!.mesh!.vertices.SequenceEqual(beforeSwitch),
                                "Changing the selected component cancels the pending skin edit");
                        }
                        else Check(false,"A second soft-skin transform can begin");
                    }
                }
                else Check(false,"A soft-skinned shaped vertex transform can begin");
            }
        }
        else Check(false,"A rig can be created for the shaped mesh");
        Canvas.xray = false;
    }

    private async Task FeatureSnapWithoutTarget()
    {
        _workspace.open_source(new KiwiModelDocument());
        Session.add("Box");
        Session.mode = "Object";
        Canvas.set_view("Front");
        Canvas.frame();
        await Settle();
        Canvas.sync();
        using var geometry = Canvas.geometry();
        Vector2 start = Center(geometry) + new Vector2(55, 10);
        Vector2 end = new(-50, -40);
        Canvas.grid_step = 5;
        Canvas.snap_kind = "Vertex";
        using var noTarget = Canvas.snap_target(end);
        Check(noTarget.Count == 0, "Feature-snap regression uses a point with no target");
        foreach (string tool in new[] { "Move", "Rotate", "Scale" })
        {
            Canvas.tool = tool;
            Canvas.snap = false;
            if (!Canvas.begin_transform(-1, start)) { Check(false, tool + " gesture starts"); continue; }
            Canvas.update_transform(end);
            Transform3D free = Selected.transform;
            Canvas.finish_transform(true);
            Canvas.snap = true;
            if (!Canvas.begin_transform(-1, start)) { Check(false, tool + " snapped gesture starts"); continue; }
            Canvas.update_transform(end);
            Transform3D withFeatureSnap = Selected.transform;
            Canvas.finish_transform(true);
            Check(free.IsEqualApprox(withFeatureSnap), tool + " stays free when feature snapping has no target");
        }
        Canvas.start_creation("Tube");
        using var tubeMotion = new InputEventMouseMotion { Position = end };
        Canvas.snap = false;
        Canvas._creation_input(tubeMotion);
        Vector3 freeTubePoint = Canvas.TubeCursor;
        Canvas.snap = true;
        Canvas._creation_input(tubeMotion);
        Check(freeTubePoint.IsEqualApprox(Canvas.TubeCursor),
            "Tube creation stays free when feature snapping has no target");
        using var escape = new InputEventKey { Pressed = true, Keycode = Key.Escape };
        Canvas._creation_input(escape);
        Canvas.snap = false;
    }

    private async Task SnapExcludesMovingHierarchy()
    {
        _workspace.open_source(new KiwiModelDocument());
        var child=Session.add("Box");
        var group=new KiwiModelComponent { id="snap-moving-group",is_group=true };
        Session.document.components.Add(group);child.parent_id=group.id;
        Canvas.set_view("Front");Canvas.frame();await Settle();Canvas.sync();
        Vector2 point=Canvas.project(new Vector3(0,0,.5f));
        Session.select(group.id);Session.mode="Object";Canvas.snap_kind="Surface";
        using var hit=Canvas.snap_target(point);
        Check(hit.Count==0,"Object snapping excludes the moving parent's child geometry");
    }

    private async Task SelfSnapping()
    {
        _workspace.open_source(new KiwiModelDocument());
        var box=Session.add("Box");
        Session.mode="Vertex";Canvas.set_view("Front");Canvas.frame();
        await Settle();Canvas.sync();
        Canvas.snap_kind="Vertex";
        Vector2 center=Canvas.project(Vector3.Zero);
        bool found=false,selectedExcluded=false;
        int foundTarget=-1,foundSelected=-1;Vector2 foundPoint=Vector2.Zero;
        for(int target=0;target<box.mesh!.vertices.Length&&!found;target++)
        {
            Vector3 position=box.mesh.vertices[target];
            Vector2 screen=Canvas.project(position);
            if(!screen.IsFinite()||screen.DistanceTo(center)<20)continue;
            Vector2 point=screen+(center-screen).Normalized()*3;
            int selected=Enumerable.Range(0,box.mesh.vertices.Length)
                .FirstOrDefault(index=>Canvas.project(box.mesh.vertices[index]).DistanceTo(screen)>30,-1);
            if(selected<0)continue;
            Session.elements=new[]{selected};
            using var hit=Canvas.snap_target(point);
            if(hit.Count==0||hit["point"].AsVector3().DistanceTo(position)>.001f)continue;
            found=true;
            foundTarget=target;foundSelected=selected;foundPoint=point;
            Session.elements=new[]{target};
            using var blocked=Canvas.snap_target(point);
            selectedExcluded=blocked.Count==0||blocked["point"].AsVector3().DistanceTo(position)>.001f;
        }
        Check(found,"Vertex snapping can target an unselected vertex on the edited mesh");
        Check(selectedExcluded,"Vertex snapping does not target the vertex being moved");
        if(found)
        {
            Session.elements=new[]{foundSelected};Canvas._selected_lookup.Clear();Canvas._selected_lookup[foundSelected]=true;
            Canvas._drag=true;Canvas.proportional=true;Canvas._weights_radius=Canvas.radius;
            Canvas._weights_falloff=Canvas.proportional_falloff;Canvas._weights_connected=Canvas.proportional_connected;
            Canvas._weights=new float[box.mesh.vertices.Length];Canvas._weights[foundTarget]=.5f;
            using var affected=Canvas.snap_target(foundPoint);
            Check(affected.Count==0||affected["point"].AsVector3().DistanceTo(box.mesh.vertices[foundTarget])>.001f,
                "Proportional editing does not snap to another moving vertex");
            Canvas.proportional=false;Canvas.transform_symmetry=0;
            Canvas.TransformMirrorSources=new[]{foundSelected};Canvas.TransformMirrorPairs=new[]{foundTarget};
            using var mirrored=Canvas.snap_target(foundPoint);
            Check(mirrored.Count==0||mirrored["point"].AsVector3().DistanceTo(box.mesh.vertices[foundTarget])>.001f,
                "Symmetry editing does not snap to a mirrored moving vertex");
            Canvas._drag=false;Canvas.transform_symmetry=-1;Canvas._selected_lookup.Clear();
            Canvas.snap = true;
            Canvas.start_creation("Tube");
            using (var motion = new InputEventMouseMotion { Position = foundPoint }) Canvas._creation_input(motion);
            Check(Canvas.TubeCursor.DistanceTo(box.mesh.vertices[foundTarget]) < .001f,
                "Tube points can snap to a vertex on the selected component");
            using (var cancel = new InputEventKey { Pressed = true, Keycode = Key.Escape }) Canvas._creation_input(cancel);
            Canvas.start_creation("Box");
            using (var press = new InputEventMouseButton { Pressed = true, ButtonIndex = MouseButton.Left, Position = foundPoint }) Canvas._creation_input(press);
            Check(Canvas._create_origin.DistanceTo(box.mesh.vertices[foundTarget]) < .001f,
                "Primitive creation can start at a selected component's vertex");
            using (var release = new InputEventMouseButton { Pressed = false, ButtonIndex = MouseButton.Left, Position = foundPoint }) Canvas._creation_input(release);
            using (var height = new InputEventMouseMotion { Position = foundPoint + new Vector2(0, -40) }) Canvas._creation_input(height);
            Check(Canvas._create_component != null && Math.Abs(Canvas._create_component.transform.Origin.Y -
                Canvas._create_component.parameters["height"].AsSingle() * .5f - Canvas._create_origin.Y) < .001f,
                "Setting primitive height keeps the snapped base elevation");
            using (var cancel = new InputEventKey { Pressed = true, Keycode = Key.Escape }) Canvas._creation_input(cancel);
            Canvas.snap = false;
        }
    }

    private async Task DeformedSelection()
    {
        _workspace.open_source(new KiwiModelDocument());
        var box = Session.add("Box");
        box.modifiers.Add(new Settings { ["type"] = "Twist", ["axis"] = 1, ["amount"] = 70.0, ["enabled"] = true });
        Session.mode = "Vertex"; Session.elements = Array.Empty<int>();
        Session.EmitSignal("changed"); Canvas.set_view("Front"); Canvas.frame();
        await Settle(); Canvas.sync(); Canvas.xray = true;
        var evaluated = Canvas.evaluated[box.id].As<KiwiModelMesh>();
        var screen = evaluated.vertices.Select(Canvas.project).ToArray();
        int vertex = Enumerable.Range(0, screen.Length).OrderByDescending(index =>
            Enumerable.Range(0, screen.Length).Where(other => other != index).Min(other => screen[index].DistanceSquaredTo(screen[other]))).First();
        Check(Canvas.element_at(screen[vertex]) == vertex,
            "Vertex selection follows the displayed topology-preserving deformation");
        Session.elements = new[] { vertex }; Canvas.tool = "Move";
        using var geometry = Canvas.geometry();
        Vector3 start = geometry["pivot"].AsVector3();
        Vector2 handle = geometry["center"].AsVector2(), end = handle + new Vector2(8, -5);
        using var transformOps = new ModelViewportTransforms();
        Vector3 expected = start + transformOps.screen_plane(Canvas, end, start, Vector3.Zero) -
            transformOps.screen_plane(Canvas, handle, start, Vector3.Zero);
        Click(handle, true); Motion(end); Click(end, false);
        await Settle(); Canvas.sync();
        var moved = Canvas.evaluated[box.id].As<KiwiModelMesh>().vertices[vertex];
        Check(moved.DistanceTo(expected) < .001f, "Dragging a modified vertex follows the cursor in displayed space");
        Session.undo(); Canvas.sync();
        Check(Canvas.evaluated[box.id].As<KiwiModelMesh>().vertices[vertex].DistanceTo(start) < .001f,
            "Undo restores the original deformed vertex");
        Canvas.xray = false;
    }

    private async Task SmallTransformPicking()
    {
        _workspace.open_source(new KiwiModelDocument());
        var box = Session.add("Box");
        box.transform = new Transform3D(Basis.FromScale(Vector3.One * .001f), Vector3.Zero);
        Session.EmitSignal("changed");
        Canvas.set_view("Front"); Canvas.frame();
        await Settle();
        Check(Canvas.camera.Size < .01f, "Framing a small component fills the orthographic view");
        Vector2 center = Canvas.project(Vector3.Zero);
        using var hit = Canvas.pick(center, new Godot.Collections.Array<string>());
        Check(hit.Count > 0 && hit["id"].AsString() == box.id && Canvas.face_at(box, center) >= 0,
            "Small invertibly scaled components remain pickable in object and face modes");
        var occluder=Session.add("Box");
        occluder.transform=new Transform3D(Basis.FromScale(Vector3.One*.003f),Canvas.camera.GlobalBasis.Z.Normalized()*.003f);
        Session.select(box.id);Session.EmitSignal("changed");await Settle();Canvas.sync();
        Canvas.xray=false;
        Check(Canvas.face_at(box,center)<0,"Face picking ignores a selected mesh hidden by another object");
        Canvas.xray=true;
        Check(Canvas.face_at(box,center)>=0,"X-ray face picking can select through an occluding object");
        Vector3 hiddenByNear=Canvas.camera.GlobalTransform*new Vector3(0,0,-Canvas.camera.Near*.5f);
        occluder.transform=new Transform3D(Basis.FromScale(Vector3.One*Canvas.camera.Near*.2f),hiddenByNear);
        Session.EmitSignal("changed");await Settle();Canvas.sync();Canvas.xray=false;
        using(var visibleHit=Canvas.pick(center,new Godot.Collections.Array<string>()))
            Check(visibleHit.GetValueOrDefault("id","").AsString()==box.id&&Canvas.face_at(box,center)>=0,
                "Geometry in front of the near plane does not block picking the visible mesh");
        Session.document.components.Remove(occluder);Session.select(box.id);Session.EmitSignal("changed");await Settle();Canvas.sync();
        Canvas.xray=true;
        Vector3 beforeNear=Canvas.camera.GlobalTransform*new Vector3(0,0,-Canvas.camera.Near*.5f);
        Vector3 beyondFar=Canvas.camera.GlobalTransform*new Vector3(0,0,-Canvas.camera.Far*1.1f);
        Check(!Canvas.visible_point(beforeNear)&&!Canvas.visible_point(beyondFar),
            "X-ray selection excludes points outside the camera clipping range");
        Session.mode = "Vertex"; Session.elements = Array.Empty<int>(); Canvas.xray = false;
        Canvas.box_select(new Rect2(Vector2.Zero, Canvas.Size), false);
        int visible = Session.elements.Length;
        Canvas.xray = true;
        Canvas.box_select(new Rect2(Vector2.Zero, Canvas.Size), false);
        Check(visible > 0 && visible < Session.elements.Length && Session.elements.Length == 8,
            "Small geometry excludes hidden vertices unless X-ray selection is enabled");
        Session.mode="Object";
        var child=Session.add("Box");child.parent_id=box.id;box.locked=true;
        Session.EmitSignal("changed");await Settle();
        Canvas.box_select(new Rect2(Vector2.Zero,Canvas.Size),false);
        Check(!Session.selected.Contains(child.id),"Box selection respects a locked parent component");
        box.locked=false;Session.EmitSignal("changed");await Settle();
        Canvas.box_select(new Rect2(Vector2.Zero,Canvas.Size),false);
        Check(Session.selected.Contains(child.id),"Unlocking the parent makes its child box-selectable again");
        var point=new KiwiModelComponent {id=ActorData.new_id(),title="Hierarchy point"};
        Session.document.components.Add(point);
        Session.EmitSignal("changed");await Settle();
        var pointScreen=Canvas.project(Vector3.Zero);
        Canvas.box_select(new Rect2(pointScreen-Vector2.One*3,Vector2.One*6),false);
        Check(Session.selected.Contains(point.id),"Object box selection includes a meshless hierarchy point in X-ray mode");
        Canvas.select_at(pointScreen,false);
        Check(Session.selected.Count==1&&Session.selected[0]==point.id,
            "Clicking the visible origin selects a meshless hierarchy point");
        Canvas.xray = false;
    }

    private async Task SurfaceDrawing()
    {
        using (var historySession = new KiwiModelSession())
        {
            historySession.add("Box");
            historySession.add("Box");
            historySession.undo();
            string originalTitle = historySession.document.components[0].title;
            historySession.begin();
            historySession.document.components[0].title = "Unfinished gesture";
            historySession.redo();
            Check(historySession._gesture.Count == 0 && historySession._redo.Count == 1 &&
                historySession.document.components.Count == 1 && historySession.document.components[0].title == originalTitle,
                "Redo first cancels an active model gesture without consuming history");
            historySession.redo();
            Check(historySession.document.components.Count == 2,
                "Redo remains available after canceling the gesture");
        }
        _workspace.open_source(new KiwiModelDocument());
        var panel = Session.add("Box", new Settings { ["size"] = new Vector3(3, 3, .4f) });
        panel.transform = new Transform3D(new Basis(Vector3.Up, .4f), Vector3.Zero);
        Session.EmitSignal("changed");
        Canvas.set_view("Front");
        Canvas.frame();
        Canvas.snap = false;
        await Settle();
        Vector2 start = Canvas.project(Vector3.Zero);
        using var hit = Canvas.pick(start, new Godot.Collections.Array<string>());
        if (hit.Count == 0) { Check(false, "An angled model surface is visible to the drawing tool"); return; }
        Vector3 surface = hit["point"].AsVector3(), normal = hit["normal"].AsVector3();
        foreach (string command in new[] { "Draw Box on surface", "Draw Box" })
        {
            Session.begin();
            Session.document.components[0].title = "Pending edit";
            _workspace.run_command(command);
            Click(start, true);
            Check(Canvas._create_phase == 0 && Session._gesture.Count > 0 &&
                Session.document.components.Count == 1 && Session.document.components[0].title == "Pending edit",
                command + " does not join an unrelated pending edit");
            Session.cancel();
            Click(start, false);
            await Settle();
        }
        _workspace.run_command("Draw Box on surface");
        Click(start, true);
        Motion(start + new Vector2(25, 20));
        Session.undo();
        Click(start, false);
        Check(Canvas._create_phase == 0 && Session._gesture.Count == 0 && Session.document.components.Count == 1,
            "Releasing a surface draft after undo cannot revive the canceled creation");
        await Settle();
        _workspace.run_command("Draw Box on surface");
        Click(start,true);Motion(start+new Vector2(25,20));
        Session.undo();Session.begin();Session.document.components[0].title="New unrelated edit";
        Click(start,false);
        Check(Canvas._create_phase==0&&Session._gesture.Count>0&&Session.document.components[0].title=="New unrelated edit",
            "A stale surface draft cannot cancel or commit a newer edit");
        Session.cancel();await Settle();
        _workspace.run_command("Draw Box on surface");
        Click(start,true);Motion(start+new Vector2(25,20));
        Session.undo();Session.begin();Session.document.components[0].title="Another unrelated edit";
        _workspace.run_command("Draw Cylinder on surface");
        Check(Session._gesture.Count>0&&Session.document.components[0].title=="Another unrelated edit",
            "Switching tools after a stale surface draft preserves the newer edit");
        Session.cancel();Click(start,false);await Settle();
        _workspace.run_command("Draw Box");
        Click(start,true);Motion(start+new Vector2(25,20));
        Session.undo();Session.begin();Session.document.components[0].title="Primitive unrelated edit";
        Click(start,false);
        Check(Canvas._create_phase==0&&Session._gesture.Count>0&&Session.document.components[0].title=="Primitive unrelated edit",
            "A stale primitive draft cannot commit or cancel a newer edit");
        Session.cancel();await Settle();
        _workspace.run_command("Draw Box");Click(start,true);Motion(start+new Vector2(25,20));
        Session.undo();Session.begin();Session.document.components[0].title="Primitive tool switch";
        _workspace.run_command("Draw Cylinder");
        Check(Session._gesture.Count>0&&Session.document.components[0].title=="Primitive tool switch",
            "Switching tools after a stale primitive draft preserves the newer edit");
        Session.cancel();Click(start,false);await Settle();
        _workspace.run_command("Draw Box");Click(start,true);Motion(start+new Vector2(25,20));
        Session.undo();Session.begin();Session.document.components[0].title="Primitive cancel all";
        Canvas.cancel_all();
        Check(Session._gesture.Count>0&&Session.document.components[0].title=="Primitive cancel all",
            "Canceling a stale creation does not roll back a newer edit");
        Session.cancel();Click(start,false);await Settle();
        _workspace.run_command("Draw Sketch on surface");
        Click(start, true);
        Session.begin();
        Session.document.components[0].title = "Unrelated edit";
        using (var cancelSketch = new InputEventKey { Keycode = Key.Escape, Pressed = true }) Canvas._GuiInput(cancelSketch);
        Check(Canvas._create_phase == 0 && Session._gesture.Count > 0 &&
            Session.document.components[0].title == "Unrelated edit",
            "Canceling an unfinished surface outline does not cancel another edit");
        Session.cancel();
        Click(start, false);
        await Settle();
        _workspace.run_command("Draw Sketch on surface");
        Click(start, true);
        Session.begin();
        Session.document.components[0].title = "Another edit";
        _workspace.run_command("Draw Box on surface");
        Check(Session._gesture.Count > 0 && Session.document.components[0].title == "Another edit",
            "Switching away from an unfinished outline preserves another edit");
        Session.cancel();
        Click(start, false);
        await Settle();
        _workspace.run_command("Draw Sketch on surface");
        Click(start, true);
        Session.document = Session.document.snapshot();
        Click(start, false);
        Check(Canvas._create_phase == 0 && Session._gesture.Count == 0 && Session.document.components.Count == 1,
            "A surface sketch stops if its source document changes before the outline is finished");
        await Settle();
        Session.pending_source_cancel = Variant.From(Callable.From(() =>
        {
            Session.pending_source_cancel = default;
            Session.document = Session.document.snapshot();
        }));
        _workspace.run_command("Draw Box on surface");
        Click(start, true);
        Check(Canvas._create_phase == 0 && Session._gesture.Count == 0 && Session.document.components.Count == 1,
            "Surface drawing cancels when beginning the gesture replaces the picked document");
        Click(start, false);
        await Settle();
        _workspace.run_command("Draw Box on surface");
        var end = start + new Vector2(43, 34);
        Click(start, true);
        Motion(end);
        Click(end, false);
        Motion(end - new Vector2(18, 38));
        Click(end - new Vector2(18, 38), true);
        Click(end - new Vector2(18, 38), false);
        await Settle();
        var box = Session.primary()!;
        Vector3 size = box.parameters.TryGetValue("size", out var authoredSize) ? authoredSize.AsVector3() : Vector3.Zero;
        var placed = box.transform;
        Vector3 basePoint = placed.Origin - placed.Basis.Y * size.Y * .5f;
        Check(Session.document.components.Count == 2 && box.mesh?.faces.Count == 6 &&
            placed.Basis.Y.Dot(normal) > .9999f && Mathf.Abs((basePoint - surface).Dot(normal)) < .0001f &&
            size.X > .05f && size.Z > .05f && size.Y > .05f, "Drawing on an angled surface creates a solid aligned to its picked plane");
        Session.undo();
        bool reverted = Session.document.components.Count == 1;
        Session.redo();
        Check(reverted && Session.document.components.Count == 2 && Session.primary()!.transform.IsEqualApprox(placed),
            "The full surface drawing gesture undoes and redoes together");
        Session.undo();
        await Settle();
        _workspace.run_command("Draw Cylinder on surface");
        Click(start, true);
        Motion(end);
        using var escape = new InputEventKey { Keycode = Key.Escape, Pressed = true };
        GetTree().Root.PushInput(escape, true);
        Check(Session.document.components.Count == 1 && Canvas._create_phase == 0,
            "Escape cancels a cylinder drawing without changing the source surface");

        _workspace.run_command("Cut Cylinder on surface");
        Click(start, true);
        Motion(end);
        Click(end, false);
        var depthPoint = end - new Vector2(18, 38);
        Motion(depthPoint);
        Click(depthPoint, true);
        Click(depthPoint, false);
        await Settle();
        var cut = Session.document.components.Single();
        using var rendered = cut.render_mesh();
        using var triangles = rendered.GenerateTriangleMesh();
        Transform3D inverse = cut.transform.AffineInverse();
        Vector3 rayStart = inverse * (surface + normal * 2);
        Vector3 rayDirection = (inverse.Basis * -normal).Normalized();
        using var center = triangles.IntersectRay(rayStart, rayDirection);
        Vector3 localSurface = inverse * surface;
        bool opening = center.Count == 0 || (center["position"].AsVector3() - localSurface).Dot(rayDirection) > .04f;
        using var outside = triangles.IntersectRay(rayStart + Vector3.Up, rayDirection);
        Check(cut.mesh!.faces.Count > 6 && opening && outside.Count > 0,
            "A cylinder drawn on an angled surface cuts an actual recess or through hole");
        Session.undo();
        bool restored = Session.document.components.Single().mesh!.faces.Count == 6;
        Session.redo();
        Check(restored && Session.document.components.Single().mesh!.faces.Count > 6,
            "Surface cutting undoes and redoes the mesh without leaving a temporary cutter");

        Session.undo();
        var sample = Session.add("Box", new Settings { ["size"] = Vector3.One * .4f }, new Vector3(1.8f, 0, .5f));
        string placedId = sample.id;
        var unaligned = sample.transform;
        int face = Enumerable.Range(0, sample.mesh!.faces.Count).First(index => sample.mesh.normal(index).Dot(Vector3.Up) > .99f);
        Session.mode = "Face";
        Session.elements = new[] { face };
        await Settle();
        _workspace.run_command("Align face to surface");
        Click(start, true);
        Click(start, false);
        await Settle();
        var fitted = Session.document.component(placedId)!;
        Vector3 fittedNormal = (fitted.transform.Basis.Inverse().Transposed() * fitted.mesh!.normal(face)).Normalized();
        Check(fittedNormal.Dot(normal) < -.999f &&
            (fitted.transform * fitted.mesh.center(face)).DistanceTo(surface) < .0001f,
            "Face alignment places the chosen face flush against the target surface");
        Session.undo();
        Check(Session.document.component(placedId)!.transform.IsEqualApprox(unaligned), "Face alignment undoes as one transform");
    }

    private void HistoryAndTransforms()
    {
        var geometry = Canvas.geometry();
        int history = Session._undo.Count;
        bool initialGroup=Session.primary()!.is_group;
        Session.begin();Session.primary()!.is_group=!initialGroup;Session.commit("Group flag change");
        Check(Session._undo.Count==history+1,"Group-only edits are recorded in undo history");
        Session.undo();Check(Session.primary()!.is_group==initialGroup,"Undo restores the group flag");
        Session.redo();Check(Session.primary()!.is_group!=initialGroup,"Redo restores the changed group flag");
        Session.undo();
        geometry=Canvas.geometry();
        Session.begin();
        Session.primary()!.title = "Unrelated pending edit";
        int originalCount = Session.document.components.Count;
        Session.duplicate_selected(true);
        bool startedOnPending = Canvas.begin_transform(-1, Center(geometry));
        using (var duplicateShortcut = new InputEventKey { Keycode = Key.D, CtrlPressed = true, Pressed = true })
            Canvas._GuiInput(duplicateShortcut);
        Check(!startedOnPending && Session._gesture.Count > 0 && Session.document.components.Count == originalCount &&
            Session.primary()!.title == "Unrelated pending edit",
            "Duplicate and transform cannot join an unrelated pending model edit");
        Session.cancel();
        geometry = Canvas.geometry();
        Canvas.begin_transform(0, End(geometry, 0));
        Canvas.finish_transform();
        Check(Session._undo.Count == history, "Clicking a handle without movement adds no history");
        var beforeInterrupted = Session.primary()!.transform;
        geometry = Canvas.geometry();
        Canvas.begin_transform(-1, Center(geometry));
        Canvas.update_transform(Center(geometry) + new Vector2(20, 0));
        Session.undo();
        Canvas.update_transform(Center(geometry) + new Vector2(45, 0));
        Check(!Canvas._drag && Session._gesture.Count == 0 && Session.primary()!.transform.IsEqualApprox(beforeInterrupted) &&
            Session._undo.Count == history,
            "Mouse motion cannot resume a transform canceled by undo");
        geometry=Canvas.geometry();Canvas.begin_transform(-1,Center(geometry));
        Canvas.update_transform(Center(geometry)+new Vector2(20,0));Session.undo();
        Session.begin();Session.primary()!.title="Newer transform edit";
        Canvas.finish_transform(true);
        Check(!Canvas._drag&&Session._gesture.Count>0&&Session.primary()!.title=="Newer transform edit",
            "A stale transform cannot cancel a newer transaction");
        Session.cancel();
        geometry=Canvas.geometry();Canvas.begin_transform(-1,Center(geometry));
        Canvas.update_transform(Center(geometry)+new Vector2(20,0));Session.undo();
        Session.begin();Session.primary()!.title="Newer cancel-all edit";Canvas.cancel_all();
        Check(!Canvas._drag&&Session._gesture.Count>0&&Session.primary()!.title=="Newer cancel-all edit",
            "Cancel all does not roll back a transaction started after a stale transform");
        Session.cancel();
        var beforeToolSwitch=Session.primary()!.transform;
        geometry=Canvas.geometry();Canvas.begin_transform(-1,Center(geometry));
        Canvas.update_transform(Center(geometry)+new Vector2(20,0));Canvas.start_creation("Box");
        Check(!Canvas._drag&&Session._gesture.Count==0&&Session.primary()!.transform.IsEqualApprox(beforeToolSwitch),
            "Starting a drawing tool cancels the active transform before taking the pointer");
        Canvas.start_creation("");
        Session.duplicate_selected(true);
        geometry = Canvas.geometry();
        Canvas.begin_transform(-1, Center(geometry));
        Canvas.update_transform(Center(geometry) + new Vector2(20, 0));
        Canvas.finish_transform(true);
        Check(Session.document.components.Count == 1 && Session._undo.Count == history, "Cancel restores the pre-duplicate model");
        Session.duplicate_selected(true);
        geometry = Canvas.geometry();
        Canvas.begin_transform(-1, Center(geometry));
        Canvas.update_transform(Center(geometry) + new Vector2(20, 0));
        Canvas.finish_transform();
        Check(Session.document.components.Count == 2 && Session._undo.Count == history + 1, "Duplicate-and-move commits one action");
        Session.undo();
        Check(Session.document.components.Count == 1, "One undo removes the moved duplicate");
        Session.mode = "Face";
        Session.elements = new[] { 0, 1 };
        Session.begin();Session.primary()!.title="Unrelated extrusion edit";
        bool joinedExtrusion=Canvas.begin_extrusion(Center(Canvas.geometry()));
        Check(!joinedExtrusion&&Session._gesture.Count>0&&Session.primary()!.title=="Unrelated extrusion edit",
            "Extrusion cannot join an unrelated pending transaction");
        Session.cancel();Session.mode="Face";Session.elements=new[]{0,1};
        bool switchExtrusion=Canvas.begin_extrusion(Center(Canvas.geometry()));
        if(switchExtrusion)Canvas.start_creation("Box");
        Check(switchExtrusion&&!Canvas._extruding&&Session._gesture.Count==0,
            "Starting a drawing tool cancels an active extrusion");
        Canvas.start_creation("");Session.mode="Face";Session.elements=new[]{0,1};
        bool beganExtrusion=Canvas.begin_extrusion(Center(Canvas.geometry()));
        if(beganExtrusion)
        {
            Session.undo();Session.begin();Session.primary()!.title="Newer extrusion edit";
            Canvas.finish_extrusion(true);
            Check(!Canvas._extruding&&Session._gesture.Count>0&&Session.primary()!.title=="Newer extrusion edit",
                "A stale extrusion cannot cancel a newer transaction");
            Session.cancel();Session.mode="Face";Session.elements=new[]{0,1};
        }
        else Check(false,"Extrusion starts for the transaction ownership check");
        Vector3[] initial = (Vector3[])Mesh.vertices.Clone();
        Session.duplicate_faces(true);
        geometry = Canvas.geometry();
        Canvas.begin_transform(-1, Center(geometry));
        Canvas.update_transform(Center(geometry) + new Vector2(38, -10));
        Canvas.finish_transform();
        Check(Session.document.components.Count == 1 && Mesh.faces.Count == 8 &&
            Session.elements.SequenceEqual(new[] { 6, 7 }) && Mesh.vertices.Take(initial.Length).SequenceEqual(initial),
            "Face duplicate and move only transforms the cloned faces");
        Session.undo();
        Check(Mesh.faces.Count == 6 && Mesh.vertices.SequenceEqual(initial),
            "Undo restores the source topology after face duplication");
        Session.mode = "Vertex";
        Session.elements = new[] { 7 };
        Vector3[] original = (Vector3[])Mesh.vertices.Clone();
        geometry = Canvas.geometry();
        Canvas.begin_transform(0, End(geometry, 0));
        Canvas.update_transform(Extend(geometry, 0, 1.5f));
        Canvas.finish_transform();
        Check(Mesh.vertices[7].X > original[7].X && Mesh.vertices[0] == original[0], "Vertex handle moves selected geometry");
        Session.undo();
        Check(Mesh.vertices.SequenceEqual(original), "Vertex undo restores exact positions");
        Canvas.proportional = true;
        Canvas.radius = 2;
        geometry = Canvas.geometry();
        Canvas.begin_transform(0, End(geometry, 0));
        Vector2 endpoint = Extend(geometry, 0, 1.5f);
        Canvas.update_transform(endpoint);
        float selected = Mesh.vertices[7].X - original[7].X;
        float neighbor = Mesh.vertices[6].X - original[6].X;
        Check(neighbor > 0 && neighbor < selected, "Proportional editing moves neighbors with distance falloff");
        Canvas.radius = .4;
        Canvas.update_transform(endpoint);
        Check(Mesh.vertices[6] == original[6], "Smaller proportional radius restores vertices outside the falloff");
        Canvas.finish_transform(true);
        Canvas.proportional = false;
        Session.mode = "Edge";
        Session.elements = new[] { 0 };
        var edge = Mesh.edges()[0];
        geometry = Canvas.geometry();
        Canvas.begin_transform(1, End(geometry, 1));
        Canvas.update_transform(Extend(geometry, 1, 1.4f));
        Canvas.finish_transform();
        int first = edge["a"].AsInt32(), second = edge["b"].AsInt32();
        Check(Mesh.vertices[first].Y > original[first].Y && Mesh.vertices[second].Y > original[second].Y,
            "Edge handle transforms connected endpoints");

        Session.undo();
        Session.mode = "Object";
        Session.elements = Array.Empty<int>();
        Canvas.tool = "Scale";
        geometry = Canvas.geometry();
        Vector2 scaleHandle = End(geometry, 2);
        Canvas.begin_transform(2, scaleHandle);
        Canvas.update_transform(scaleHandle + (scaleHandle - Center(geometry)) * .5f);
        Canvas.finish_transform();
        Check(Math.Abs(Selected.transform.Basis.Scale.Z - 1.5) < .01, "Axis scale follows its projected handle");
        Session.undo();
        Canvas.tool = "Rotate";
        geometry = Canvas.geometry();
        var ring = geometry["rings"].AsGodotArray()[1].AsVector2Array();
        Canvas.begin_transform(1, ring[0]);
        Canvas.update_transform(ring[8]);
        Canvas.finish_transform();
        Check(Math.Abs(Selected.transform.Basis.GetEuler().Y) > .1, "Rotation ring turns around its axis");
        Session.undo();
    }

    private async Task SelectionAndPlacement(string box)
    {
        Canvas.tool = "Move";
        Canvas.set_view("Front");
        Session.mode = "Vertex";
        Session.elements = Array.Empty<int>();
        await Settle();
        Canvas.xray = false;
        var selection = new Rect2(Vector2.Zero, Canvas.Size);
        Canvas.box_select(selection, false);
        int visible = Session.elements.Length;
        Canvas.xray = true;
        Canvas.box_select(selection, false);
        Check(visible < Session.elements.Length && Session.elements.Length == 8, "X-ray selection includes hidden vertices");
        var edges=ModelGeometryOperations.Edges(Mesh.faces.ToArray());
        int crossingEdge=edges.FindIndex(edge=>Canvas.project(Selected.transform*Mesh.vertices[edge.A]).DistanceTo(
            Canvas.project(Selected.transform*Mesh.vertices[edge.B]))>40);
        if(crossingEdge>=0)
        {
            var edge=edges[crossingEdge];var a=Canvas.project(Selected.transform*Mesh.vertices[edge.A]);
            var b=Canvas.project(Selected.transform*Mesh.vertices[edge.B]);var crossing=a.Lerp(b,.25f);
            Session.mode="Edge";Session.elements=Array.Empty<int>();Canvas.box_select(new Rect2(crossing-Vector2.One*3,Vector2.One*6),false);
            Check(Session.elements.Contains(crossingEdge),"A rectangle crossing an edge selects it away from its midpoint");
        }
        int crossingFace=Array.FindIndex(Mesh.faces.ToArray(),face=>face.Length>=3&&
            Math.Abs((Canvas.project(Selected.transform*Mesh.vertices[face[1]])-Canvas.project(Selected.transform*Mesh.vertices[face[0]])).Cross(
                Canvas.project(Selected.transform*Mesh.vertices[face[2]])-Canvas.project(Selected.transform*Mesh.vertices[face[0]])))>200);
        if(crossingFace>=0)
        {
            var face=Mesh.faces[crossingFace];var a=Canvas.project(Selected.transform*Mesh.vertices[face[0]]);
            var b=Canvas.project(Selected.transform*Mesh.vertices[face[1]]);var c=Canvas.project(Selected.transform*Mesh.vertices[face[2]]);
            var crossing=a*.8f+b*.1f+c*.1f;Session.mode="Face";Session.elements=Array.Empty<int>();
            Canvas.box_select(new Rect2(crossing-Vector2.One*2,Vector2.One*4),false);
            Check(Session.elements.Contains(crossingFace),"A rectangle inside a face selects it away from its center");
            Session.mode="Object";
            Canvas.box_select(new Rect2(crossing-Vector2.One*2,Vector2.One*4),false);
            Check(Session.selected.Contains(box),"A rectangle over an object's visible surface selects it even when its center is outside");
            Session.select(box);
        }
        Canvas.xray = false;
        Session.mode = "Object";
        Session.elements = Array.Empty<int>();
        string other = Session.add("Cylinder", new Settings(), new Vector3(2, 0, 0)).id;
        Canvas.sync();
        ulong cached = Canvas.visuals[other].As<MeshInstance3D>().Mesh.GetInstanceId();
        Session.select(box);
        Session.action("Edit one component", Callable.From(() => Mesh.vertices[0].X -= .1f));
        Canvas.sync();
        Check(Canvas.visuals[other].As<MeshInstance3D>().Mesh.GetInstanceId() == cached, "Unchanged components retain rendering meshes");
        Canvas.camera.Projection = Camera3D.ProjectionType.Perspective;
        Canvas.pitch = -.5;
        Canvas.yaw = .6;
        Canvas.frame(true);
        await Settle();
        Session.mode = "Face"; Session.elements = new[] { 0 };
        int count = Session.document.components.Count, history = Session._undo.Count;
        Canvas.snap = true; Canvas.snap_kind = "Grid"; Canvas.grid_step = .25;
        Canvas.start_creation("Box");
        Vector2 start = Canvas.Size * .5f;
        Vector2 footprint = start + new Vector2(70, 45), height = start + new Vector2(70, -20);
        Click(start, true);
        Motion(footprint);
        Click(footprint, false);
        Motion(height);
        Click(height, true);
        Click(height, false);
        Check(Session.document.components.Count == count + 1 && Mesh.validate().Length == 0, "Interactive footprint and height create valid geometry");
        Check(Selected.parameters.ContainsKey("segments") && Selected.parameters.ContainsKey("teeth") &&
            Selected.parameters.ContainsKey("tooth_depth"),
            "Viewport creation keeps the primitive's editable default parameters");
        Check(Session.mode == "Object" && Session.elements.Length == 0,
            "A newly drawn object does not inherit the previous mesh's face selection");
        Vector3 snappedSize = Selected.parameters["size"].AsVector3();
        Check(new[] { snappedSize.X, snappedSize.Y, snappedSize.Z }.All(value =>
            Mathf.IsEqualApprox(value, .001f) || Mathf.IsEqualApprox(value, Mathf.Snapped(value, .25f))),
            "Viewport creation snaps footprint and height to the grid");
        Check(Session._undo.Count == history + 1, "Interactive creation is one undoable gesture");
        Session.undo();
        Canvas.snap = false;
        Check(Session.document.components.Count == count, "Undo removes the interactively created component");
        Check(Session.mode == "Face" && Session.elements.SequenceEqual(new[] { 0 }),
            "Undo restores the previous component's selection mode and elements");
        Session.mode = "Object"; Session.elements = Array.Empty<int>();
        _workspace.run_command("Draw Tube");
        foreach (Vector2 pathPoint in new[] { start + new Vector2(-90, 20), start + new Vector2(0, -60), start + new Vector2(110, 35) })
        {
            Click(pathPoint, true);
            Click(pathPoint, false);
        }
        Check(Session.document.components.Count == count && Canvas.TubePath.Count == 3,
            "Draw Tube stages a three-point path before confirmation");
        using (var enter = new InputEventKey { Pressed = true, Keycode = Key.Enter })
            GetTree().Root.PushInput(enter);
        Check(Session.document.components.Count == count + 1 && Selected.generator == "Tube" &&
            Selected.parameters["path"].AsVector3Array().Length == 3 && Mesh.validate().Length == 0,
            "Viewport confirmation builds a parametric tube");
        await Settle();
        var properties = _workspace.Get("properties").As<Control>();
        var pathPicker = properties.GetChildren().OfType<OptionButton>()
            .Single(button => button.ItemCount == 3 && button.GetItemText(0) == "Point 1");
        pathPicker.Select(1);
        pathPicker.EmitSignal(OptionButton.SignalName.ItemSelected, 1);
        var pointFields = properties.GetChild(pathPicker.GetIndex() + 1);
        var xField = pointFields.GetChild(0).GetChild<DragNumber>(1);
        float initialX = Selected.parameters["path"].AsVector3Array()[1].X;
        xField.Value += .2;
        Check(Math.Abs(Selected.parameters["path"].AsVector3Array()[1].X - initialX - .2) < .02
            && Mesh.validate().Length == 0, "The tube inspector reshapes the selected path point");
        Session.undo();
        Session.undo();
        Check(Session.document.components.Count == count, "Drawing a tube is one undoable action");
        _workspace.run_command("Draw Tube");
        Click(start, true);
        Click(start, false);
        using (var escape = new InputEventKey { Pressed = true, Keycode = Key.Escape })
            GetTree().Root.PushInput(escape);
        Check(Session.document.components.Count == count && Canvas._create.Length == 0 && Canvas.TubePath.Count == 0,
            "Escape clears a staged tube without changing the document");
        var plate = Session.add("Box", new Settings { ["size"] = new Vector3(3, .2f, 3) }, new Vector3(0, -1, 0));
        plate.transform = new Transform3D(new Basis(Vector3.Forward, .3f), plate.transform.Origin);
        string bolt = Session.add("Bolt", new Settings { ["radius"] = .2, ["height"] = .6 }, new Vector3(0, 2, 0)).id;
        Canvas.frame(true);
        await Settle();
        Canvas.sync();
        Canvas.snap = true;
        Canvas.snap_kind = "Surface";
        Canvas.align_surface = true;
        Canvas.tool = "Move";
        var data = Canvas.geometry();
        var point = Canvas.project(Session.document.world_transform(plate) * new Vector3(0, .1f, 0));
        var hit = Canvas.pick(point, new Godot.Collections.Array<string> { bolt });
        Check(hit.Count > 0, "Surface placement finds the angled target");
        Canvas.begin_transform(-1, Center(data));
        Canvas.update_transform(point);
        Canvas.finish_transform();
        if (hit.Count > 0)
        {
            var normal = hit["normal"].AsVector3();
            Check(Selected.transform.Basis.Y.Normalized().Dot(normal) > .99, "Surface placement aligns to the hit normal");
            var transform = Session.document.world_transform(Selected);
            var contact = hit["point"].AsVector3();
            Check(Math.Abs(Mesh.vertices.Min(vertex => (transform * vertex - contact).Dot(normal))) < .001, "Mesh rests on the target surface");
        }
        Canvas.snap = false;
        data = Canvas.geometry();
        var original = Selected.transform;
        Canvas.begin_transform(0, End(data, 0));
        Canvas.update_transform(End(data, 0) + new Vector2(30, 0));
        var retained = _workspace.capture_state();
        Check(Session._gesture.Count == 0 && Selected.transform.IsEqualApprox(original), "Capturing tab state cancels in-progress transforms");
        var prior = Session;
        _workspace.open_source(new KiwiModelDocument());
        Session.add("Cone");
        _workspace.open_source(new KiwiModelDocument(), retained);
        Check(Session == prior && Selected.id == bolt, "Model tabs retain independent edit sessions");
        var root = GetTree().Root;
        root.Size = new Vector2I(960, 700);
        _workspace._initial_layout();
        await Settle();
        Check(Canvas.Size.X > root.Size.X * .5f, "Compact layout prioritizes the viewport");
    }
}
