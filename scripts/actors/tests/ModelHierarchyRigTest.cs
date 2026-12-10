using Godot;
using System;
using System.Linq;
using System.Threading.Tasks;
using Settings = Godot.Collections.Dictionary;
using StringArray = Godot.Collections.Array<string>;

public partial class ModelHierarchyRigTest : Node
{
    private int _checks;
    private int _failures;
    private ActorTimelineEditor _editor = null!;
    private ActorUIGizmo _gizmo = null!;
    private SubViewport _viewport = null!;
    private Node3D _runtime = null!;
    private ActorTimeline Model => _editor.model;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool result, string label)
    {
        _checks++;
        if (!result) _failures++;
        GD.Print(result ? "PASS " : "FAIL ", label);
    }

    private async Task Settle()
    {
        for (int frame = 0; frame < 5; frame++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private ActorData Named(string title) => Model.actors.First(actor => actor.display_name == title);
    private ActorClip Clip(ActorData actor) => Model.clip_for_actor_id(actor.id)!;
    private ActorRuntime Runtime(ActorData actor) => _editor._runtime_for_clip(Clip(actor).id)!;
    private ActorDefinition MeshDefinition() => _editor.registry.get_definition("basic_mesh")!;

    private void Click(Vector2 point, bool pressed = true)
    {
        var position = _gizmo.GetGlobalTransformWithCanvas() * point;
        using var input = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = pressed, Position = position, GlobalPosition = position };
        GetTree().Root.PushInput(input, true);
    }

    private void Motion(Vector2 point)
    {
        var position = _gizmo.GetGlobalTransformWithCanvas() * point;
        using var input = new InputEventMouseMotion { Position = position, GlobalPosition = position, ButtonMask = MouseButtonMask.Left };
        GetTree().Root.PushInput(input, true);
    }

    private void Press(Key key)
    {
        using var down = new InputEventKey { Keycode = key, PhysicalKeycode = key, Pressed = true };
        GetTree().Root.PushInput(down, true);
        using var up = (InputEventKey)down.Duplicate();
        up.Pressed = false;
        GetTree().Root.PushInput(up, true);
    }

    internal static PackedScene RigFixture()
    {
        var source = new Node3D { Name = "Character" };
        try
        {
            var group = new Node3D { Name = "ModelGroup" };
            source.AddChild(group);
            group.Owner = source;
            var rig = new Skeleton3D { Name = "Rig" };
            group.AddChild(rig);
            rig.Owner = source;
            rig.AddBone("Root");
            rig.SetBoneRest(0, Transform3D.Identity);
            rig.AddBone("Arm");
            rig.SetBoneParent(1, 0);
            rig.SetBoneRest(1, new Transform3D(Basis.Identity, Vector3.Up));
            rig.SetBonePosePosition(1, Vector3.Up);
            using var box = new BoxMesh();
            var arrays = box.SurfaceGetArrays(0);
            int count = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length;
            int[] bones = new int[count * 4];
            float[] weights = new float[count * 4];
            for (int index = 0; index < bones.Length; index += 4)
            {
                bones[index] = 1;
                weights[index] = 1;
            }
            arrays[(int)Mesh.ArrayType.Bones] = bones;
            arrays[(int)Mesh.ArrayType.Weights] = weights;
            var geometry = new ArrayMesh();
            geometry.AddBlendShape("Expression");
            var shape = new Godot.Collections.Array(); shape.Resize((int)Mesh.ArrayType.Max);
            shape[(int)Mesh.ArrayType.Vertex] = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array()
                .Select(point => point + Vector3.Up * .1f).ToArray();
            if (arrays[(int)Mesh.ArrayType.Normal].VariantType != Variant.Type.Nil)
                shape[(int)Mesh.ArrayType.Normal] = arrays[(int)Mesh.ArrayType.Normal];
            if (arrays[(int)Mesh.ArrayType.Tangent].VariantType != Variant.Type.Nil)
                shape[(int)Mesh.ArrayType.Tangent] = arrays[(int)Mesh.ArrayType.Tangent];
            geometry.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays,
                new Godot.Collections.Array<Godot.Collections.Array> { shape });
            geometry.SurfaceSetMaterial(0, new StandardMaterial3D { AlbedoColor = new Color("f49d5b") });
            var body = new MeshInstance3D { Name = "Body", Mesh = geometry, Skin = rig.CreateSkinFromRestTransforms(), Skeleton = new NodePath("..") };
            body.SetBlendShapeValue(0, .65f);
            rig.AddChild(body);
            body.Owner = source;
            var result = new PackedScene();
            if (result.Pack(source) != Error.Ok)
                throw new InvalidOperationException("Could not pack the rigged model.");
            return result;
        }
        finally { source.Free(); }
    }

    private async void Run()
    {
        string dir = $"user://rig_model_{ActorData.new_id()}";
        var host = new Control();
        AddChild(host);
        host.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        try
        {
            GetTree().Root.Size = new Vector2I(1400, 850);
            GetTree().Root.GuiEmbedSubwindows = true;
            DirAccess.MakeDirRecursiveAbsolute(dir);
            var session = new KiwiModelSession();
            var worldPose = await BuildHierarchy(host, session, dir.PathJoin("Nested Model.tres"));
            CreateEditor(host);
            await VerifySceneHierarchy(session, dir, worldPose);
            await VerifyRigImport(dir);
            await VerifyPoseEditing(dir);
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            host.QueueFree();
            await Settle();
            KiwiAudioRenderer._remove_owned(dir);
            GD.Print($"MODEL_HIERARCHY_RIG checks={_checks} failures={_failures}");
            GetTree().Quit(_failures);
        }
    }

    private async Task<Transform3D> BuildHierarchy(Node host, KiwiModelSession session, string path)
    {
        var parent = session.add("Box", new Settings(), Vector3.Right);
        parent.title = "ParentMesh";
        parent.transform = new Transform3D(Basis.FromEuler(new Vector3(.1f, .5f, .2f)) * Basis.FromScale(new Vector3(1.5f, .8f, 1)), parent.transform.Origin);
        var child = session.add("Box", new Settings(), new Vector3(-1, 1, 0));
        child.title = "ChildMesh";
        var childWorld = child.transform;
        session.reparent_components(new StringArray { child.id }, parent.id);
        Check(session.document.world_transform(child).IsEqualApprox(childWorld), "Parenting under rotated nonuniform scale preserves world pose");
        var grandchild = session.add("Cylinder", new Settings(), new Vector3(0, 2, 0));
        grandchild.title = "Grandchild";
        var world = grandchild.transform;
        session.reparent_components(new StringArray { grandchild.id }, child.id);
        Check(grandchild.parent_id == child.id && session.document.world_transform(grandchild).IsEqualApprox(world), "Meshes form multiple parent levels");
        int before = session._undo.Count;
        session.reparent_components(new StringArray { parent.id }, grandchild.id);
        Check(session._undo.Count == before && parent.parent_id.Length == 0, "Cyclic parenting adds no history");
        session.undo();
        Check(session.document.component(grandchild.id)!.parent_id.Length == 0, "Undo restores the previous hierarchy");
        session.redo();
        Check(session.document.component(grandchild.id)!.parent_id == child.id, "Redo restores nested parenting");

        var workspace = new KiwiModelWorkspace { session = session };
        host.AddChild(workspace);
        await Settle();
        var tree = workspace.hierarchy;
        var data = new Settings { ["kiwi_model_tree"] = tree.GetInstanceId(), ["ids"] = new StringArray { child.id, grandchild.id } };
        var empty = new Vector2(30, tree.Size.Y - 20);
        Check(tree._CanDropData(empty, data), "Hierarchy accepts drag-to-empty unparenting");
        tree._DropData(empty, data);
        await Settle();
        Check(session.document.component(child.id)!.parent_id.Length == 0 && session.document.component(grandchild.id)!.parent_id == child.id,
            "Dragging a subtree preserves its internal links");
        Check(session.document.world_transform(session.document.component(grandchild.id)!).IsEqualApprox(world),
            "Drag/drop preserves descendant world poses");
        session.undo();
        await Settle();
        var parentRow = tree.GetRoot().GetFirstChild();
        var childRow = parentRow.GetFirstChild();
        data["ids"] = new StringArray { parent.id };
        Check(!tree._CanDropData(tree.GetItemAreaRect(childRow).GetCenter(), data), "Hierarchy rejects a parent dropped onto its child");
        parentRow.Select(0);
        childRow.Select(0);
        workspace._tree_selected(parentRow, 0, true);
        Check(session.primary()?.id == parent.id, "Last-clicked item is the parenting target");
        Check(ResourceSaver.Save(session.document, path) == Error.Ok, "Nested model saves");
        workspace.Hide();
        return world;
    }

    private void CreateEditor(Node host)
    {
        _editor = new ActorTimelineEditor();
        host.AddChild(_editor);
        _editor.Hide();
        var inspector = new ActorInspector { Position = new Vector2(1040, 20), Size = new Vector2(340, 780) };
        _editor.inspector = inspector;
        host.AddChild(inspector);
        inspector.setup(Model, _editor.registry, _editor.inspector_ui_state);
        _viewport = new SubViewport { Size = new Vector2I(1000, 700), RenderTargetUpdateMode = SubViewport.UpdateMode.Always, OwnWorld3D = true };
        host.AddChild(_viewport);
        var camera = new Camera3D { Position = new Vector3(0, .3f, 5) };
        _viewport.AddChild(camera);
        camera.MakeCurrent();
        _viewport.AddChild(new WorldEnvironment
        {
            Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color("172330"),
                AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = Colors.White, AmbientLightEnergy = 1
            }
        });
        _runtime = new Node3D();
        _editor.runtime_holder = _runtime;
        _viewport.AddChild(_runtime);
        var display = new TextureRect
        {
            Position = new Vector2(20, 20), Size = new Vector2(1000, 700), Texture = _viewport.GetTexture(),
            ExpandMode = TextureRect.ExpandModeEnum.IgnoreSize
        };
        host.AddChild(display);
        _gizmo = new ActorUIGizmo { editor = _editor, display = display };
        display.AddChild(_gizmo);
    }

    private async Task VerifySceneHierarchy(KiwiModelSession session, string directory, Transform3D world)
    {
        string path = ProjectSettings.GlobalizePath(directory.PathJoin("Nested Model.tres"));
        var root = Model.create_actor(MeshDefinition(), 0, new Settings { ["mesh_path"] = path })!;
        await Settle();
        Check(Model.actors.Count == 4, "Model insertion creates a parent and separate component actors");
        var parent = Named("ParentMesh");
        var child = Named("ChildMesh");
        var grandchild = Named("Grandchild");
        Check(child.parent_id == parent.id && grandchild.parent_id == child.id && parent.parent_id == root.actor_id, "Scene preserves the exact model hierarchy");
        Check(Model.world_transform_for(grandchild.id).IsEqualApprox(world), "Scene preserves affine transforms");
        Check(Runtime(grandchild).remote_transform().IsEqualApprox(world), "Rendered nested meshes match saved world transforms");
        int MeshCount() => _runtime.FindChildren("*", "MeshInstance3D", owned: false).Count;
        Check(MeshCount() == 3, "Each component renders once");
        using var reduced = session.document.snapshot();
        reduced.components.RemoveAt(2);
        ResourceSaver.Save(reduced, path);
        GetTree().CallGroup("actor_shader_runtimes", "refresh_saved_model", path);
        _editor._evaluate_runtimes();
        await Settle();
        Check(MeshCount() == 2, "Removing a source component does not render the whole model in its place");
        ResourceSaver.Save(session.document, path);
        GetTree().CallGroup("actor_shader_runtimes", "refresh_saved_model", path);
        _editor._evaluate_runtimes();
        await Settle();
        Check(MeshCount() == 3, "Restoring a shared component refreshes it");
        var selected = Model.selected_actor();
        Check(selected is { link_timeline_children: true, show_timeline_children: false }, "Instanced model root links and folds child clips");
        string[] ids = Model.actors.Select(actor => actor.id).ToArray();
        Model.history.Undo();
        await Settle();
        Check(Model.actors.Count == 0, "One undo removes the entire model");
        Model.history.Redo();
        await Settle();
        Check(Model.actors.Select(actor => actor.id).SequenceEqual(ids), "One redo restores all nodes with stable IDs");
        Model.unparent(grandchild.id);
        await Settle();
        Check(Runtime(grandchild).remote_transform().IsEqualApprox(world), "Unparenting preserves affine world pose");
        Model.history.Undo();
        await Settle();
        await Roundtrip(directory.PathJoin("Nested Scene.tres"));
        Check(Named("Grandchild").parent_id == Named("ChildMesh").id, "Scene roundtrip preserves editable mesh parents");
    }

    private async Task VerifyRigImport(string directory)
    {
        using var fixture = RigFixture();
        using var imported = KiwiModelImport.load_document(fixture);
        Check(imported.components.Count == 4 && imported.components[0].title == "Character" && imported.components[1].title == "ModelGroup", "Model import retains non-mesh groups");
        var rig = imported.components[2];
        var body = imported.components[3];
        Check(rig.is_skeleton && rig.bones.Count == 2 && rig.bones[1]["parent"].AsInt32() == 0, "Import retains Skeleton3D bone hierarchy and rests");
        Check(body.skeleton_id == rig.id && body.skin != null && body.skin_mesh != null, "Import retains skin weights and binding");
        Check(Math.Abs(ModelBlendShapeValues.Read(body, "Expression") - .65) < .001,
            "Import retains the model's current blend-shape value");
        var instance = imported.instantiate_model();
        try
        {
            var importedVisual = instance.FindChildren("*", "MeshInstance3D", owned: false).OfType<MeshInstance3D>().Single();
            Check(Math.Abs(importedVisual.GetBlendShapeValue(0) - .65f) < .001f,
                "Instantiating a native model restores its blend-shape value");
        }
        finally { instance.Free(); }
        var source = fixture.Instantiate();
        using var gltf = new GltfDocument();
        using var state = new GltfState();
        string glb = ProjectSettings.GlobalizePath(directory.PathJoin("Rigged Model.glb"));
        bool wrote;
        try { wrote = gltf.AppendFromScene(source, state) == Error.Ok && gltf.WriteToFilesystem(state, glb) == Error.Ok; }
        finally { source.Free(); }
        Check(wrote, "Fixture writes an actual rigged GLB");
        if (wrote)
        {
            using var loaded = KiwiModelImport.load_document(glb);
            var rigs = loaded.components.Where(item => item.is_skeleton).ToArray();
            Check(rigs.Length == 1 && rigs[0].bones.Count == 2, "Runtime GLB import retains the skeleton");
        }
        string path = ProjectSettings.GlobalizePath(directory.PathJoin("Rigged Native.tres"));
        ResourceSaver.Save(imported, path);
        using var saved = ResourceLoader.Load<KiwiModelDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
        Check(saved.components[3].skin_mesh!.SurfaceGetArrays(0)[(int)Mesh.ArrayType.Weights].AsFloat32Array().Length > 0,
            "Native resource roundtrip retains the original skin weights");
        Check(Math.Abs(ModelBlendShapeValues.Read(saved.components[3], "Expression") - .65) < .001,
            "Native resource roundtrip retains the shape value");
        _editor.restore_scene_data(new ActorSceneData());
        await Settle();
        Model.create_actor(MeshDefinition(), 0, new Settings { ["mesh_path"] = path });
        await Settle();
        var rigActor = Named("Rig");
        var bodyActor = Named("Body");
        Check(rigActor.type_id == "skeleton_rig" && bodyActor.parent_id == rigActor.id, "Rigged model creates a Skeleton Rig actor within the hierarchy");
        Check(bodyActor.values["model_skeleton_actor"].AsString() == rigActor.id, "Skin references remap to the instantiated actor");
        var visual = ((BasicActorRuntime)Runtime(bodyActor)).content!.GetChild<MeshInstance3D>(0);
        Check(visual.Skin != null && visual.GetNode(visual.Skeleton) == ((ActorSkeletonRigRuntime)Runtime(rigActor)).skeleton,
            "The scene mesh resolves the runtime skeleton for GPU skinning");
        Check(Math.Abs(visual.GetBlendShapeValue(0) - .65f) < .001f,
            "The scene actor restores the imported blend-shape value");
        Check(Math.Abs(bodyActor.values["model_shape_weights"].AsGodotDictionary()["Expression"].AsDouble() - .65) < .001,
            "The scene actor stores an independent shape default");
        using (var refreshedMesh = new ArrayMesh())
        using (var refreshedComponent = new KiwiModelComponent { geometry_source = refreshedMesh })
        using (var refreshedActor = new ActorData())
        {
            refreshedMesh.AddBlendShape("Expression");
            refreshedMesh.AddBlendShape("Blink");
            ModelBlendShapeValues.Write(refreshedComponent, "Blink", .4);
            refreshedActor.values["model_component_data"] = refreshedComponent;
            refreshedActor.values["model_shape_weights"] = new Settings { ["Expression"] = .8, ["Blink"] = double.NaN, ["Removed"] = .2 };
            var refreshed = ActorInspectorOperations.model_shape_values(refreshedActor);
            Check(refreshed.ContainsKey("Blink") && Math.Abs(refreshed["Blink"].AsDouble() - .4) < .001 &&
                  Math.Abs(refreshed["Expression"].AsDouble() - .8) < .001 && !refreshed.ContainsKey("Removed"),
                "The inspector reflects changed model shape targets while retaining instance overrides");
        }
        Model.select(Clip(bodyActor).id);
        var shapeInspector = new ActorInspector();
        AddChild(shapeInspector);
        shapeInspector.setup(Model, _editor.registry, new ActorInspectorState());
        await Settle();
        var shapeInput = shapeInspector.FindChild("ShapeWeight_Expression", true, false) as SpinBox;
        Check(shapeInput != null, "The scene inspector exposes the imported shape key");
        if (shapeInput != null)
        {
            shapeInput.EmitSignal("preview_changed", .2);
            Check(bodyActor.animation_previews.Count > 0, "Dragging a shape control previews its value");
            shapeInput.EmitSignal("drag_cancelled");
            Check(bodyActor.animation_previews.Count == 0, "Canceling a shape drag removes its preview");
            shapeInput.Value = .25;
            Check(Math.Abs(bodyActor.values["model_shape_weights"].AsGodotDictionary()["Expression"].AsDouble() - .25) < .001,
                "Editing a shape control changes the scene instance");
            Model.history.Undo();
            Check(Math.Abs(bodyActor.values["model_shape_weights"].AsGodotDictionary()["Expression"].AsDouble() - .65) < .001,
                "Undo restores the previous shape control value");
        }
        shapeInspector.QueueFree();
        var shapePath = new[] { "model_shape_weights", "Expression" };
        var shapeTrack = new ActorAnimationTrack { path = shapePath, label = "Shape Keys / Expression" };
        shapeTrack.keys.Add(new ActorKeyframe { time = 0, value = 0.0 });
        shapeTrack.keys.Add(new ActorKeyframe { time = 2, value = 1.0 });
        bodyActor.animation_tracks.Add(shapeTrack);
        var sampled = new ActorAnimationOperations().sampled_values(bodyActor, 1);
        ((BasicActorRuntime)Runtime(bodyActor)).evaluate(1, sampled);
        Check(Math.Abs(visual.GetBlendShapeValue(0) - .5f) < .001f,
            "A scene shape key interpolates on the rendered mesh");
        Check(Math.Abs(bodyActor.values["model_shape_weights"].AsGodotDictionary()["Expression"].AsDouble() - .65) < .001 &&
              Math.Abs(ModelBlendShapeValues.Read(saved.components[3], "Expression") - .65) < .001,
            "Sampling a scene shape does not mutate the actor default or the model asset");
        bodyActor.values.Remove("model_shape_weights");
        var legacySample = new ActorAnimationOperations().sampled_values(bodyActor, 1);
        ((BasicActorRuntime)Runtime(bodyActor)).evaluate(1, legacySample);
        Check(Math.Abs(visual.GetBlendShapeValue(0) - .5f) < .001f && !bodyActor.values.ContainsKey("model_shape_weights"),
            "Shape animation also plays on older scene actors without changing their saved defaults");
        bodyActor.animation_tracks.Remove(shapeTrack);
        var restored = new ActorAnimationOperations().sampled_values(bodyActor, 1);
        ((BasicActorRuntime)Runtime(bodyActor)).evaluate(1, restored);
        Check(Math.Abs(visual.GetBlendShapeValue(0) - .65f) < .001f,
            "Removing the last legacy shape override restores the source model value");
    }

    private async Task Roundtrip(string path)
    {
        ResourceSaver.Save(_editor.capture_scene_data(), path);
        _editor.restore_scene_data(ResourceLoader.Load<ActorSceneData>(path, cacheMode: ResourceLoader.CacheMode.Ignore));
        await Settle();
    }

    private static Vector2 TranslationHandle(Settings value) =>
        value["center"].AsVector2().Lerp(value["ends"].AsVector2Array()[0], .65f);

    private void Drag(Vector2 start, Vector2 delta)
    {
        Click(start);
        Motion(start + delta);
        Click(start + delta, false);
    }

    private async Task VerifyPoseEditing(string directory)
    {
        var actor = Named("Rig");
        var rig = (ActorSkeletonRigRuntime)Runtime(actor);
        var skeleton = rig.skeleton ?? throw new InvalidOperationException("No runtime skeleton.");
        var spatial = _gizmo.spatial;
        Model.select(Clip(actor).id);
        await Settle();
        Check(_editor.inspector!.FindChild("RigBonePicker", owned: false) != null
            && _editor.inspector.FindChild("KeyBonePose", owned: false) != null, "Rig inspector exposes bone selection, transforms and pose keys");
        Vector2 tool = spatial.rig.toolbar_rect(0).GetCenter();
        Click(tool);
        Click(tool, false);
        await Settle();
        Check(spatial.rig.active(), "Bones tool enables viewport bone guides");
        Vector2 joint = spatial.project(skeleton.GlobalTransform * skeleton.GetBoneGlobalPose(1).Origin);
        Click(joint);
        Click(joint, false);
        await Settle();
        Check(spatial.rig.selected() == 1, "Clicking a visible bone selects it");
        bool rendered = DisplayServer.GetName() != "headless";
        if (rendered)
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var beforeImage = _viewport.GetTexture().GetImage();
        actor.animation_previews["unrelated_property"] = new Godot.Collections.Dictionary { ["value"] = 42.0 };
        var version = Model.history.GetVersion();
        spatial.mode = "move";
        Vector2 handle = TranslationHandle(spatial.geometry());
        Click(handle);
        Motion(handle + new Vector2(50, 0));
        await Settle();
        Click(handle + new Vector2(50, 0), false);
        await Settle();
        Check(skeleton.GetBonePosePosition(1).X > .1, "Move handle transforms the selected bone");
        Check(actor.get_value("position").AsVector3() == Vector3.Zero && Model.history.GetVersion() == version + 1,
            "Bone drag commits once and preserves the actor transform");
        Check(actor.animation_previews.ContainsKey("unrelated_property"), "A bone commit preserves unrelated property previews");
        if (rendered)
        {
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            using var afterImage = _viewport.GetTexture().GetImage();
            Check(!beforeImage.GetData().SequenceEqual(afterImage.GetData()), "Moving a bound bone visibly deforms the mesh");
        }
        string otherBonePreview = string.Join(" / ", ActorSkeletonPose.path(0, "position"));
        actor.animation_previews[otherBonePreview] = new Godot.Collections.Dictionary { ["value"] = Vector3.One };
        Model.history.Undo();
        await Settle();
        Check(actor.animation_previews.ContainsKey("unrelated_property"), "Undoing a bone pose preserves unrelated property previews");
        Check(actor.animation_previews.ContainsKey(otherBonePreview), "Undoing a bone pose preserves another bone's preview");
        Check(skeleton.GetBonePosePosition(1).IsEqualApprox(Vector3.Up), "Bone gesture undo restores the original pose");
        Model.history.Redo();
        await Settle();
        Check(actor.animation_previews.ContainsKey("unrelated_property"), "Redoing a bone pose preserves unrelated property previews");
        Check(actor.animation_previews.ContainsKey(otherBonePreview), "Redoing a bone pose preserves another bone's preview");
        actor.animation_previews.Remove(otherBonePreview);
        actor.animation_previews.Remove("unrelated_property");
        Check(skeleton.GetBonePosePosition(1).X > .1, "Bone gesture redo restores deformation");
        Press(Key.E);
        var ring = spatial.geometry()["rings"].AsGodotArray()[2].AsVector2Array();
        Check(spatial.begin(2, ring[0]), "Bone rotation uses the visible viewport ring");
        spatial.rig.update(ring[12], false);
        spatial.rig.finish();
        await Settle();
        Check(Math.Abs(skeleton.GetBonePoseRotation(1).GetEuler().Z) > .3, "Rotation ring turns the selected bone");
        Model.history.Undo();
        await Settle();
        Check(skeleton.GetBonePoseRotation(1).IsEqualApprox(Quaternion.Identity), "Bone rotation is undoable");
        Press(Key.R);
        Drag(spatial.geometry()["center"].AsVector2(), new Vector2(70, 0));
        await Settle();
        Check(skeleton.GetBonePoseScale(1).IsEqualApprox(Vector3.One * 1.5f), "Bone scale handles scale the selected bone");
        Model.history.Undo();
        await Settle();
        Press(Key.W);
        handle = TranslationHandle(spatial.geometry());
        Vector3 prior = skeleton.GetBonePosePosition(1);
        version = Model.history.GetVersion();
        Click(handle);
        Motion(handle + new Vector2(25, 0));
        Press(Key.Escape);
        Click(handle + new Vector2(25, 0), false);
        await Settle();
        Check(skeleton.GetBonePosePosition(1).IsEqualApprox(prior) && actor.animation_previews.Count == 0 && Model.history.GetVersion() == version,
            "Escape cancels a bone transform without preview residue or undo history");
        string otherPreview = string.Join(" / ", ActorSkeletonPose.path(0, "position"));
        actor.animation_previews[otherPreview] = new Godot.Collections.Dictionary { ["value"] = Vector3.One };
        ActorSkeletonPose.commit(Model, ActorSkeletonPose.capture(Model, actor), 1,
            new Godot.Collections.Dictionary { ["position"] = ActorSkeletonPose.value(actor, 1, "position") }, false);
        Check(actor.animation_previews.ContainsKey(otherPreview) && Model.history.GetVersion() == version,
            "An unchanged bone gesture preserves other bone previews and creates no undo action");
        actor.animation_previews.Remove(otherPreview);
        await VerifyAnimation(directory, actor, skeleton);
    }

    private async Task VerifyAnimation(string directory, ActorData actor, Skeleton3D skeleton)
    {
        Press(Key.I);
        await Settle();
        Check(actor.animation_tracks.Count == 3, "I keys position, rotation and scale");
        var origin = ActorSkeletonPose.value(actor, 1, "position");
        _editor.canvas!.playhead = 2;
        _editor._evaluate_runtimes();
        await Settle();
        var pose = new Settings { ["position"] = origin + Vector3.Right, ["rotation"] = new Vector3(0, 0, 90) };
        ActorSkeletonPose.commit(Model, ActorSkeletonPose.capture(Model, actor), 1, pose, false);
        await Settle();
        // Authored tracks are keyed by stable bone ID, not the legacy bone index.
        using var addresses = new ActorSkeletonPoseOperations();
        string[] positionPath = addresses.path(actor, 1, "position"), rotationPath = addresses.path(actor, 1, "rotation");
        Check(actor.animation_track(positionPath)?.keys.Count == 2, "Editing an animated bone inserts a key at the playhead");
        Model.history.Undo();
        await Settle();
        Check(actor.animation_track(positionPath)?.keys.Count == 1, "Undo removes all keys in the pose edit");
        Model.history.Redo();
        await Settle();
        Check(actor.animation_track(rotationPath)?.keys.Count == 2, "Redo restores all edited animation channels");
        _editor.canvas.playhead = 1;
        _editor._evaluate_runtimes();
        await Settle();
        Check(Mathf.IsEqualApprox(skeleton.GetBonePosePosition(1).X, origin.X + .5f), "Scrubbing interpolates bone positions");
        Check(Math.Abs(skeleton.GetBonePoseRotation(1).GetEuler().Z - Math.PI / 4) < .001, "Scrubbing interpolates bone rotations");
        await Roundtrip(directory.PathJoin("Bone Animation Scene.tres"));
        actor = Named("Rig");
        skeleton = ((ActorSkeletonRigRuntime)Runtime(actor)).skeleton!;
        Check(actor.animation_tracks.Count == 3 && Mathf.IsEqualApprox(skeleton.GetBonePosePosition(1).X, origin.X + .5f),
            "Scene roundtrip preserves rig pose, animation and playhead");
        using var wrap = new ActorAnimationTrack { path = rotationPath };
        wrap.keys.Add(new ActorKeyframe { time = 0, value = new Vector3(0, 170, 0) });
        wrap.keys.Add(new ActorKeyframe { time = 1, value = new Vector3(0, -170, 0) });
        var rotation = Quaternion.FromEuler(wrap.sample(.5).AsVector3() * (Mathf.Pi / 180));
        Check(Math.Abs(rotation.Dot(Quaternion.FromEuler(new Vector3(0, Mathf.Pi, 0)))) > .999,
            "Bone rotation takes the shortest arc across the Euler wrap");
        if (DisplayServer.GetName() != "headless")
        {
            await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
            const string output = "res://.godot/verification/model_workspace/rig_pose_tools.png";
            DirAccess.MakeDirRecursiveAbsolute(output.GetBaseDir());
            using var image = GetTree().Root.GetTexture().GetImage();
            Check(image.SavePng(output) == Error.Ok, "Rig viewport screenshot saves");
        }
        float originalX = skeleton.GetBonePosePosition(1).X;
        int originalCount = Model.actors.Count;
        Model.set_selection(new StringArray(Model.clips.Select(clip => clip.id)));
        _editor.duplicate_selected();
        await Settle();
        var copiedRig = Named("Rig Copy");
        var copiedBody = Named("Body Copy");
        var copySkeleton = ((ActorSkeletonRigRuntime)Runtime(copiedRig)).skeleton!;
        var copyMesh = ((BasicActorRuntime)Runtime(copiedBody)).content!.GetChild<MeshInstance3D>(0);
        Check(copiedBody.values["model_skeleton_actor"].AsString() == copiedRig.id && copyMesh.GetNode(copyMesh.Skeleton) == copySkeleton,
            "Duplicating a hierarchy remaps skin bindings to the copied rig");
        ActorSkeletonPose.commit(Model, ActorSkeletonPose.capture(Model, copiedRig), 1, new Settings { ["position"] = new Vector3(3, 1, 0) }, false);
        await Settle();
        Check(Mathf.IsEqualApprox(skeleton.GetBonePosePosition(1).X, originalX) && copySkeleton.GetBonePosePosition(1).X > 2.9,
            "Copied rig animation is independent");
        Model.history.Undo();
        Model.history.Undo();
        await Settle();
        Check(Model.actors.Count == originalCount, "Copied poses and the hierarchy undo cleanly");
    }
}
