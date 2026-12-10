using System;
using System.Linq;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class FogFieldTest : Node
{
    private int _checks;
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private void Occupancy()
    {
        const string path = "user://fog-boundary.tres";
        try
        {
            using var box = new BoxMesh();
            var direct = FogMesh.prepare_mesh(box);
            var directTexture = direct.GetValueOrDefault("texture", default).AsGodotObject();
            Check(direct.GetValueOrDefault("error", "").AsString().Length == 0 && directTexture != null &&
                FogMesh.prepare_mesh(box).GetValueOrDefault("texture", default).AsGodotObject() == directTexture,
                "Scene mesh resources prepare and reuse closed occupancy volumes");
            box.Size = new Vector3(1.5f, 1, 1);
            var updated = FogMesh.prepare_mesh(box);
            Check(updated.GetValueOrDefault("error", "").AsString().Length == 0 &&
                updated.GetValueOrDefault("texture", default).AsGodotObject() != directTexture,
                "Editing a scene mesh regenerates its occupancy volume");
            var saved = ResourceSaver.Save(box, path);
            var result = FogMesh.prepare(path);
            var texture = result.TryGetValue("texture", out var value) ? value.AsGodotObject() : null;
            Check(saved == Error.Ok && result["error"].AsString().Length == 0 && texture != null,
                "Closed geometry prepares a real interior volume");
            if (texture != null)
            {
                var slices = result["slices"].AsGodotArray();
                Check(slices.Count == 32 && slices[16].As<Image>().GetPixel(16, 16).R > .9f,
                    "Occupancy fills actual closed interiors");
                Check(FogMesh.prepare(path)["texture"].AsGodotObject() == texture, "Unchanged meshes reuse occupancy textures");
            }
            DirAccess.RemoveAbsolute(path);
            using var plane = new PlaneMesh();
            saved = ResourceSaver.Save(plane, path);
            result = FogMesh.prepare(path);
            Check(saved == Error.Ok && result["error"].AsString().Length > 0 &&
                (!result.TryGetValue("texture", out var invalid) || invalid.AsGodotObject() == null), "Open meshes report actionable validation");
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
        }
        for (int i = 0; i < 6; i++)
        {
            using var openMesh = new PlaneMesh { Size = new Vector2(1 + i * .1f, 1) };
            using var rejected = FogMesh.prepare_mesh(openMesh);
        }
        Check(FogMesh.cache.Count <= 4, "Invalid mesh boundaries respect the occupancy cache limit");
        var multiActor = new ActorRuntime();
        var multiRoot = new Node3D();
        multiActor.AddChild(multiRoot);
        var firstMesh = new MeshInstance3D { Mesh = new BoxMesh { Size = Vector3.One * 2 }, Position = Vector3.Left * .5f };
        var secondMesh = new MeshInstance3D { Mesh = new BoxMesh { Size = Vector3.One * 2 }, Position = Vector3.Right * .5f };
        multiRoot.AddChild(firstMesh);
        multiRoot.AddChild(secondMesh);
        AddChild(multiActor);
        using (var union = FogActorOperations.PrepareActorBoundary(multiActor))
        {
            var texture = union.GetValueOrDefault("texture", default).AsGodotObject() as Texture3D;
            Check(texture != null && union.GetValueOrDefault("error", "").AsString().Length == 0,
                "A scene actor with multiple closed meshes prepares a combined fog boundary");
            if (texture != null)
            {
                using var slices = union["slices"].AsGodotArray();
                var voxels = FogExclusionVoxels.Read(texture, slices);
                var map = union["world_to_unit"].AsTransform3D();
                Check(voxels.Sample(map * Vector3.Zero) > .9f && voxels.Sample(map * Vector3.Left) > .9f &&
                    voxels.Sample(map * Vector3.Right) > .9f,
                    "Overlapping mesh components form a filled union");
                multiActor.Position = Vector3.Right * 3;
                using var moved = FogActorOperations.PrepareActorBoundary(multiActor);
                var movedMap = moved["world_to_unit"].AsTransform3D();
                Check(moved["texture"].AsGodotObject() == texture && voxels.Sample(movedMap * (Vector3.Right * 3)) > .9f,
                    "Moving a multi-mesh actor reuses its occupancy and updates its transform");
                multiActor.Rotation = new Vector3(0, 0, Mathf.Pi * .5f);
                multiActor.Scale = new Vector3(2, 1, .75f);
                using var transformed = FogActorOperations.PrepareActorBoundary(multiActor);
                var transformedTexture = transformed["texture"].As<Texture3D>();
                using var transformedSlices = transformed["slices"].AsGodotArray();
                var transformedVoxels = FogExclusionVoxels.Read(transformedTexture, transformedSlices);
                var transformedMap = transformed["world_to_unit"].AsTransform3D();
                Check(transformedVoxels.Sample(transformedMap * (multiActor.GlobalTransform * Vector3.Left)) > .9f &&
                    transformedVoxels.Sample(transformedMap * (multiActor.GlobalTransform * Vector3.Right)) > .9f,
                    "Rotated and nonuniformly scaled actors keep their mesh boundaries aligned");
                multiActor.Rotation = Vector3.Zero;
                multiActor.Scale = Vector3.One;
                secondMesh.Position = Vector3.Right * 2;
                using var edited = FogActorOperations.PrepareActorBoundary(multiActor);
                Check(edited.GetValueOrDefault("texture", default).AsGodotObject() != texture,
                    "Changing a component transform rebuilds the combined boundary");
                var editedTexture = edited.GetValueOrDefault("texture", default).AsGodotObject();
                ((BoxMesh)secondMesh.Mesh!).Size = new Vector3(2, 1.5f, 2);
                using var reshaped = FogActorOperations.PrepareActorBoundary(multiActor);
                Check(reshaped.GetValueOrDefault("texture", default).AsGodotObject() != editedTexture,
                    "Editing a component mesh rebuilds the combined boundary");
                secondMesh.Mesh = new PlaneMesh();
                using var invalid = FogActorOperations.PrepareActorBoundary(multiActor);
                Check(invalid.GetValueOrDefault("error", "").AsString().Length > 0,
                    "A non-closed mesh component rejects the combined boundary with a warning");
                secondMesh.Mesh = new BoxMesh();
                secondMesh.Scale = Vector3.One * .00001f;
                using var tiny = FogActorOperations.PrepareActorBoundary(multiActor);
                Check(tiny.GetValueOrDefault("error", "").AsString().Length == 0,
                    "A small but non-degenerate component remains a valid boundary");
            }
        }
        multiActor.QueueFree();
        Check(Enumerable.Range(0, 6).All(kind =>
            FogField.shape_distance(Vector3.Zero, Vector3.One, kind) < 0 &&
            FogField.shape_distance(Vector3.One * 2, Vector3.One, kind) > 0), "All six primitives have valid interior and exterior distances");
        Check(FogField.combine(0, 1, 2, 1) == 1 && FogField.combine(1, 0, 3, 1) == 0 && FogField.combine(1, 1, 4, 1) == 0,
            "Maximum, minimum and subtraction compose occupancy");
    }

    private void VoxelOperations()
    {
        using var operations = new FogFieldOperations();
        using var empty = new Settings { [FogFieldOperations.PaintResolutionKey] = 16 };
        var center = new Vector3I(8, 8, 8);
        using var added = operations.paint_dab(empty, center, 2, .8, 1, 0);
        Check(added.GetValueOrDefault(center, 0.0).AsDouble() > .79, "Add density writes a 3D voxel field");
        using var set = operations.paint_dab(added, center, 2, 1, 1, 2, false, .3);
        Check(Math.Abs(set.GetValueOrDefault(center, 0.0).AsDouble() - .3) < .00001, "Set density uses its independent target");
        using var subtracted = operations.paint_dab(added, center, 2, .4, 1, 1);
        Check(Math.Abs(subtracted.GetValueOrDefault(center, 0.0).AsDouble() - .4) < .00001, "Subtract reduces density");
        using var smoothed = operations.paint_dab(added, center, 2, 1, 1, 3);
        Check(smoothed.GetValueOrDefault(center, 0.0).AsDouble() < added.GetValueOrDefault(center, 0.0).AsDouble(), "Smooth averages neighboring density");
        using var reset = operations.paint_dab(added, center, 2, 1, 1, 4);
        Check(!reset.ContainsKey(center), "Reset removes density from the brush center");
        using var resized = FogFieldOperations.ResizePaint(added, 32);
        Check(FogFieldOperations.PaintResolution(resized) == 32 && resized.Count > 1, "Resizing preserves authored density and grid resolution");
        const string path = "user://fog-painted-field-roundtrip.tres";
        try
        {
            using var field = FogField.definition().create_object();
            field.set_value("mode", 5);
            field.set_value("paint", resized);
            var saved = ResourceSaver.Save(field, path);
            using var restored = ResourceLoader.Load<ActorObjectData>(path, "", ResourceLoader.CacheMode.Ignore);
            using var restoredPaint = restored?.get_value("paint", new Settings()).AsGodotDictionary();
            bool matches = saved == Error.Ok && restoredPaint != null && restoredPaint.Count == resized.Count;
            if (matches) foreach (var entry in resized)
            {
                if (!restoredPaint!.TryGetValue(entry.Key, out var loaded) ||
                    Math.Abs(loaded.AsDouble() - entry.Value.AsDouble()) > .000001) { matches = false; break; }
            }
            Check(matches,
                "Painted voxels and their resolution survive a resource save and reload");
        }
        finally { DirAccess.RemoveAbsolute(path); }
    }

    private void PreviewOwnership()
    {
        using var material = new ShaderMaterial { Shader = GD.Load<Shader>("res://scripts/actors/fog/fog_surface.gdshader") };
        var holder = new Node3D();
        holder.AddChild(new FogVolume { Material = material });
        AddChild(holder);
        FogPaintPreview.Acquire(material);
        FogPaintPreview.Acquire(material);
        FogPaintPreview.Release(material);
        Check(material.GetShaderParameter("editor_paint_preview").AsBool(), "Closing one painter keeps the other painter's source preview");
        FogPaintPreview.SetCapture(holder, true);
        Check(!material.GetShaderParameter("editor_paint_preview").AsBool(), "Scene capture suppresses the editor preview");
        FogPaintPreview.SetCapture(holder, false);
        Check(material.GetShaderParameter("editor_paint_preview").AsBool(), "Ending capture restores an active source preview");
        FogPaintPreview.Release(material);
        Check(!material.GetShaderParameter("editor_paint_preview").AsBool(), "Closing the last painter restores the simulation");
        holder.QueueFree();
    }

    private async void Run()
    {
        using var registry = new ActorRegistry();
        using var model = new ActorTimeline();
        FogPainter? painter = null;
        ActorInspector? host = null;
        try
        {
            Occupancy();
            DeformedOccupancy();
            VoxelOperations();
            PreviewOwnership();
            BasicActors.register_all(registry);
            var clip = model.create_actor(registry.get_definition("fog_volume")!, 0)!;
            var actor = model.actor_for_id(clip.actor_id)!;
            var definition = FogField.definition();
            var data = definition.create_object();
            data.set_value("mode", 5);
            actor.values[new StringName("field")] = ActorObjectReference.from_object(data);
            host = new ActorInspector { model = model, registry = registry };
            AddChild(host);
            host._actor = actor;
            var actorDefinition = registry.get_definition("fog_volume")!;
            var guideControls = new VBoxContainer();
            host.AddChild(guideControls);
            host._add_special_property(actorDefinition.find_property("shape")!, actorDefinition, guideControls);
            var guideToggle = guideControls.GetChildren().OfType<CheckButton>()
                .FirstOrDefault(button => button.Text == "Show fog shape and simulation guides");
            guideToggle?.SetPressed(true);
            Check(guideToggle != null && actor.GetMeta("editor_fog_guides", false).AsBool(),
                "The fog shape inspector can enable editor guides without simulation");
            guideControls.QueueFree();
            painter = new FogPainter();
            AddChild(painter);
            painter.setup(host, actor, data, definition);
            painter.Size = new Vector2I(620, 620);
            painter.Show();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            Settings Paint() => data.get_value("paint", new Settings()).AsGodotDictionary();
            painter.painting = true;
            painter.before = new Settings();
            painter.dab(painter.view!.Size * .5f);
            painter.commit();
            var voxels = Paint().Duplicate();
            Check(voxels.Count > 10, "The brush paints three-dimensional density");
            model.history.Undo();
            Check(Paint().Count == 0, "The entire density stroke undoes atomically");
            model.history.Redo();
            Check(Paint().Count == voxels.Count, "Redo restores the voxel count");
            painter.painting = true;
            painter.before = voxels.Duplicate();
            painter.last = Vector2.Inf;
            painter.dab(painter.view.Size * .25f);
            using var escape = new InputEventKey { Pressed = true, Keycode = Key.Escape };
            painter._UnhandledKeyInput(escape);
            Check(Paint().RecursiveEqual(voxels), "Escape cancels the incomplete stroke");
            var grid = painter.FindChild("FogPaintResolution", true, false) as OptionButton;
            Check(grid != null, "Slice painter exposes an editable grid resolution");
            if (grid != null)
            {
                grid.Select(0);
                grid.EmitSignal(OptionButton.SignalName.ItemSelected, 0L);
                Check(FogFieldOperations.PaintResolution(Paint()) == 16 && Paint().Count > 1,
                    "Changing slice resolution resamples the painted density");
                model.history.Undo();
                Check(Paint().RecursiveEqual(voxels) && FogFieldOperations.PaintResolution(Paint()) == 32,
                    "One undo restores the original painted grid and its resolution");
                model.history.Redo();
                Check(FogFieldOperations.PaintResolution(Paint()) == 16,
                    "Redo restores the resized painted grid");
            }
            const string scenePath = "user://fog-painted-scene-roundtrip.tres";
            try
            {
                using var scene = new ActorSceneData();
                scene.actors.Add(actor);
                scene.clips.Add(clip);
                var expectedPaint = Paint();
                var saved = ResourceSaver.Save(scene, scenePath);
                using var loaded = ResourceLoader.Load<ActorSceneData>(scenePath, "", ResourceLoader.CacheMode.Ignore);
                var reference = loaded?.actors.Count > 0 ? loaded.actors[0].get_value("field", default).As<ActorObjectReference>() : null;
                var loadedField = reference != null ? ActorAnimation.resolve_reference(reference) : null;
                var loadedPaint = loadedField?.get_value("paint", new Settings()).AsGodotDictionary();
                bool sceneMatches = saved == Error.Ok && loadedPaint != null && loadedPaint.Count == expectedPaint.Count;
                if (sceneMatches) foreach (var entry in expectedPaint)
                {
                    if (!loadedPaint!.TryGetValue(entry.Key, out var value) ||
                        Math.Abs(value.AsDouble() - entry.Value.AsDouble()) > .000001) { sceneMatches = false; break; }
                }
                Check(sceneMatches, "Scene save and reload preserve the actor's painted voxel field");
            }
            finally { DirAccess.RemoveAbsolute(scenePath); }

            data.set_value("paint", new Settings());
            model.EmitSignal(ActorTimeline.SignalName.changed);
            var slicePoint = painter.view!.Size * .5f;
            using (var press = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = slicePoint })
            using (var release = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = slicePoint })
            {
                painter._input_slice(press);
                painter._input_slice(release);
            }
            var sliceStroke = Paint().Duplicate(true);
            Check(sliceStroke.Count > 1, "Slice mouse input begins and commits a 3D brush stroke");
            model.history.Undo();
            Check(Paint().Count == 0, "A slice mouse stroke undoes in one action");
            model.history.Redo();
            Check(Paint().RecursiveEqual(sliceStroke), "Redo restores a slice mouse stroke");
            var sliceCenter = painter.point(16, 16);
            double priorDensity = Paint().GetValueOrDefault(sliceCenter, 0.0).AsDouble();
            using (var press = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = slicePoint, CtrlPressed = true })
            using (var release = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = slicePoint, CtrlPressed = true })
            {
                painter._input_slice(press);
                painter._input_slice(release);
            }
            Check(priorDensity > 0 && Paint().GetValueOrDefault(sliceCenter, 0.0).AsDouble() < priorDensity,
                "Ctrl temporarily subtracts density in the slice painter");
            var beforeUndoKey = Paint().Duplicate(true);
            using (var press = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = painter.view.Size * .25f })
            using (var undo = new InputEventKey { PhysicalKeycode = Key.Z, CtrlPressed = true, Pressed = true })
            {
                painter._input_slice(press);
                painter._UnhandledKeyInput(undo);
            }
            Check(!painter.painting && Paint().RecursiveEqual(beforeUndoKey),
                "Undo during a slice stroke cancels the unfinished stroke");
            using (var undo = new InputEventKey { PhysicalKeycode = Key.Z, CtrlPressed = true, Pressed = true })
                painter._UnhandledKeyInput(undo);
            Check(Paint().RecursiveEqual(sliceStroke), "Undo in the slice window changes scene history after a stroke ends");
            using (var redo = new InputEventKey { PhysicalKeycode = Key.Y, CtrlPressed = true, Pressed = true })
                painter._UnhandledKeyInput(redo);
            Check(Paint().RecursiveEqual(beforeUndoKey), "Redo in the slice window restores the previous paint edit");

            data.set_value("mode", 1);
            var previewControls = new VBoxContainer();
            host.AddChild(previewControls);
            host._add_special_object_value(actor, data, definition, definition.find_property("paint")!, previewControls);
            var previewButton = previewControls.GetChildren().OfType<Button>()
                .FirstOrDefault(button => button.Text == "Preview density slice…");
            previewButton?.EmitSignal(Button.SignalName.Pressed);
            var fieldPreview = host.GetChildren().OfType<FogFieldSlicePreview>().FirstOrDefault();
            Check(fieldPreview != null, "The inspector opens a density-field slice preview");
            if (fieldPreview == null) throw new InvalidOperationException("The field slice preview did not open.");
            var previewImage = fieldPreview.Snapshot;
            Check(previewImage != null && previewImage.GetPixel(24, 40).B > previewImage.GetPixel(24, 8).B,
                "Density slice previews the evaluated height field");
            var previewAxis = fieldPreview.FindChild("FogFieldSliceAxis", true, false) as OptionButton;
            var previewDepth = fieldPreview.FindChild("FogFieldSliceDepth", true, false) as HSlider;
            Check(previewAxis != null && previewDepth != null, "Density preview exposes slice axis and depth controls");
            if (previewAxis != null && previewDepth != null)
            {
                previewAxis.Select(0);
                previewAxis.EmitSignal(OptionButton.SignalName.ItemSelected, 0L);
                await ToSignal(GetTree().CreateTimer(.25), SceneTreeTimer.SignalName.Timeout);
                var yz = fieldPreview.Snapshot;
                Check(yz != null && yz.GetPixel(40, 24).B > yz.GetPixel(8, 24).B,
                    "The X slice shows the Y gradient along its horizontal axis");
                previewAxis.Select(1);
                previewAxis.EmitSignal(OptionButton.SignalName.ItemSelected, 1L);
                previewDepth.Value = .2;
                await ToSignal(GetTree().CreateTimer(.25), SceneTreeTimer.SignalName.Timeout);
                float lowSlice = fieldPreview.Snapshot?.GetPixel(24, 24).B ?? 0;
                previewDepth.Value = .8;
                await ToSignal(GetTree().CreateTimer(.25), SceneTreeTimer.SignalName.Timeout);
                float highSlice = fieldPreview.Snapshot?.GetPixel(24, 24).B ?? 0;
                Check(highSlice > lowSlice + .4f, "The Y slice depth changes the evaluated height density");
                previewAxis.Select(2);
                previewAxis.EmitSignal(OptionButton.SignalName.ItemSelected, 2L);
                previewDepth.Value = .5;
                await ToSignal(GetTree().CreateTimer(.25), SceneTreeTimer.SignalName.Timeout);
            }
            float unmasked = fieldPreview.Snapshot?.GetPixel(24, 40).B ?? 0;
            var localMask = FogField.definition().create_object();
            localMask.set_value("value", .25);
            data.set_value("mask", ActorObjectReference.from_object(localMask));
            model.EmitSignal(ActorTimeline.SignalName.changed);
            await ToSignal(GetTree().CreateTimer(.25), SceneTreeTimer.SignalName.Timeout);
            float masked = fieldPreview.Snapshot?.GetPixel(24, 40).B ?? 0;
            Check(unmasked > .1f && masked < unmasked * .4f, "Density slice applies the selected field's local mask");
            data.set_value("mask", default);
            model.EmitSignal(ActorTimeline.SignalName.changed);
            model.playhead_time = 0;
            model.add_keyframe(actor, new[] { "field", "offset" }, "Field offset", Vector3.Zero);
            model.playhead_time = 1;
            model.add_keyframe(actor, new[] { "field", "offset" }, "Field offset", Vector3.Up * .4f);
            actor.animation_time = 0;
            fieldPreview._Process(0);
            await ToSignal(GetTree().CreateTimer(.25), SceneTreeTimer.SignalName.Timeout);
            float beforeAnimation = fieldPreview.Snapshot?.GetPixel(24, 24).B ?? 0;
            actor.animation_time = 1;
            fieldPreview._Process(0);
            await ToSignal(GetTree().CreateTimer(.25), SceneTreeTimer.SignalName.Timeout);
            float afterAnimation = fieldPreview.Snapshot?.GetPixel(24, 24).B ?? 0;
            Check(afterAnimation > beforeAnimation + .2f, "Density slice follows keyframed field settings at the playhead");
            actor.set_value("density", .4);
            data.set_value("mode", 0);
            data.set_value("value", .5);
            var appearance = FogAppearance.definition().create_object();
            var addedField = FogField.definition().create_object();
            addedField.set_value("value", .3);
            addedField.set_value("combine", 0);
            appearance.set_value("layer_0", ActorObjectReference.from_object(addedField));
            actor.set_value("appearance", ActorObjectReference.from_object(appearance));
            var previewMode = fieldPreview.FindChild("FogFieldSliceView", true, false) as OptionButton;
            previewMode?.Select(1);
            previewMode?.EmitSignal(OptionButton.SignalName.ItemSelected, 1L);
            model.EmitSignal(ActorTimeline.SignalName.changed);
            await ToSignal(GetTree().CreateTimer(.25), SceneTreeTimer.SignalName.Timeout);
            float combinedDensity = fieldPreview.Snapshot?.GetPixel(24, 24).B ?? -1;
            Check(Math.Abs(combinedDensity - .5f) < .03f,
                "Combined density preview applies the base density and ordered field operations");
            var layerMask = FogField.definition().create_object();
            layerMask.set_value("value", .25);
            addedField.set_value("mask", ActorObjectReference.from_object(layerMask));
            model.EmitSignal(ActorTimeline.SignalName.changed);
            await ToSignal(GetTree().CreateTimer(.25), SceneTreeTimer.SignalName.Timeout);
            float combinedMasked = fieldPreview.Snapshot?.GetPixel(24, 24).B ?? -1;
            Check(Math.Abs(combinedMasked - .275f) < .035f,
                "Combined density preview weights each operation by its local mask");
            addedField.set_value("enabled", false);
            model.EmitSignal(ActorTimeline.SignalName.changed);
            await ToSignal(GetTree().CreateTimer(.25), SceneTreeTimer.SignalName.Timeout);
            float combinedDisabled = fieldPreview.Snapshot?.GetPixel(24, 24).B ?? -1;
            Check(Math.Abs(combinedDisabled - .2f) < .03f,
                "Combined density preview excludes disabled fields");
            fieldPreview.QueueFree();
            data.set_value("mode", 5);

            var freshClip = model.create_actor(registry.get_definition("fog_volume")!, 0)!;
            var freshActor = model.actor_for_id(freshClip.actor_id)!;
            var freshInspector = new ActorInspector();
            AddChild(freshInspector);
            freshInspector.setup(model, registry);
            var controls = new VBoxContainer();
            freshInspector.AddChild(controls);
            using var fogControls = new FogControlOperations();
            fogControls.setup(controls, freshInspector, freshActor);
            var create = controls.GetChildren().OfType<Button>().FirstOrDefault(button => button.Text == "Create painted density field");
            create?.EmitSignal(Button.SignalName.Pressed);
            var createdReference = freshActor.get_value("field", default).AsGodotObject() as ActorObjectReference;
            var createdField = createdReference != null ? ActorAnimation.resolve_reference(createdReference) : null;
            Check(createdField?.get_value("mode", 0).AsInt32() == 5 &&
                freshActor.GetMeta("editor_fog_field", default).AsGodotObject() == createdField,
                "The inspector creates and selects an editable painted field");
            model.history.Undo();
            Check(freshActor.get_value("field", default).VariantType == Variant.Type.Nil,
                "Creating a painted field is undoable");
            model.history.Redo();
            Check(freshActor.get_value("field", default).AsGodotObject() is ActorObjectReference,
                "Redo recreates the painted field");
            freshInspector.QueueFree();
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            model.history.ClearHistory();
            if (GodotObject.IsInstanceValid(painter)) painter!.QueueFree();
            if (GodotObject.IsInstanceValid(host)) host!.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        GD.Print($"FOG_FIELDS checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }
}
