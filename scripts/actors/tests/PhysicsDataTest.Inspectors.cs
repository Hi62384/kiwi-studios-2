using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class PhysicsDataTest
{
    private async Task PhysicsInspector(Func<ActorTimelineEditor, string, Task> verify)
    {
        if (DisplayServer.GetName() == "headless") throw new InvalidOperationException("A native renderer is required.");
        var root = GetTree().Root;
        root.Size = new Vector2I(1600, 1000);
        root.GuiEmbedSubwindows = true;
        string folder = ProjectSettings.GlobalizePath($"user://physics_inspector_{ActorData.new_id()}");
        string path = folder.PathJoin(".proj/Project.tres");
        DirAccess.MakeDirRecursiveAbsolute(folder.PathJoin(".proj/.trash"));
        using var project = Project.create("Physics inspector verification");
        if (ResourceSaver.Save(project, path) != Error.Ok) throw new InvalidOperationException("Could not create the fixture project.");
        project.TakeOverPath(path);
        StaticData.set_loaded_project(project);
        var main = GD.Load<PackedScene>("res://scenes/Main.tscn").Instantiate();
        AddChild(main);
        ActorTimelineEditor? editor = null;
        try
        {
            await PhysicsFrames(12);
            editor = (GetTree().GetFirstNodeInGroup("actor_scene_tabs") as ActorSceneTabs)?.timeline as ActorTimelineEditor
                ?? throw new InvalidOperationException("Timeline did not initialize.");
            await verify(editor, folder);
        }
        finally
        {
            if (editor != null)
            {
                Physics(editor).dispose();
                editor.model.history.ClearHistory();
            }
            main.QueueFree();
            await PhysicsFrames(4);
            StaticData.set_loaded_project(null);
        }
    }

    private static T InspectorControl<T>(ActorInspector inspector, string name) where T : Control =>
        inspector.FindChildren(name, owned: false)
            .OfType<T>().FirstOrDefault(item => !item.IsQueuedForDeletion())
            ?? throw new InvalidOperationException($"Missing inspector control {name}.");

    private async Task ClickInspector(ActorInspector inspector, BaseButton button)
    {
        inspector.content_scroll.EnsureControlVisible(button);
        await PhysicsFrames(4);
        Vector2 point = button.GetGlobalTransformWithCanvas() * (button.Size * 0.5f);
        foreach (bool pressed in new[] { true, false })
        {
            using var input = new InputEventMouseButton { Position = point, GlobalPosition = point, Pressed = pressed, ButtonIndex = MouseButton.Left };
            GetTree().Root.PushInput(input, true);
            await PhysicsFrames(1);
        }
        await PhysicsFrames(5);
    }

    private async Task InspectorCapture(string filename)
    {
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var image = GetTree().Root.GetTexture().GetImage();
        Check(!image.IsEmpty() && image.SavePng($"user://{filename}.png") == Error.Ok, $"Rendered {filename} UI");
    }

    private async Task PowderInspector(ActorTimelineEditor editor)
    {
        var inspector = editor.inspector!;
        var actors = Enumerable.Range(0, 5).Select(index =>
        {
            var actor = AddActor(editor, "powder", new Settings
            {
                [new StringName("position")] = new Vector3((index - 2) * 0.7f, 0.3f, 0),
                [new StringName("powder_dimensions")] = Vector3.One * 0.55f,
                [new StringName("powder_simulate")] = false, [new StringName("powder_show_source")] = false
            });
            actor.display_name = KiwiPowderMaterial.preset_name(index);
            KiwiPowderMaterial.apply(editor.model, new GArray { actor }, ActorObjectReference.from_object(KiwiPowderMaterial.preset(index)));
            return actor;
        }).ToArray();
        var lens = editor.runtime_holder!.GetViewport().GetCamera3D();
        lens.GlobalPosition = new Vector3(1.4f, 1.9f, 3.8f);
        lens.LookAt(Vector3.Up * 0.3f);
        editor.canvas!.playhead = 0;
        editor.model.select(editor.model.clip_for_actor_id(actors[0].id)!.id);
        inspector.select_main_tab("Properties");
        inspector.select_section("Appearance");
        await PhysicsFrames(8);
        var recipes = InspectorControl<OptionButton>(inspector, "PowderPreset");
        var apply = InspectorControl<Button>(inspector, "ApplyPowderPreset");
        Check(recipes.ItemCount == 7 && recipes.GetItemIcon(0) != null, "Powder inspector shows all seven recipes with thumbnails");
        Check(apply.GetGlobalRect().End.X <= inspector.GetGlobalRect().End.X + 2, "Powder recipe controls fit inside the inspector");
        string MaterialName(ActorData actor, string field) =>
            ActorAnimation.resolve_reference(actor.get_value(field).As<ActorObjectReference>())?.get_value("material_name").AsString() ?? "";
        recipes.Select(5);
        await ClickInspector(inspector, apply);
        Check(MaterialName(actors[0], "powder_material") == "Salt", "Recipe click applies salt");
        editor.model.undo();
        await PhysicsFrames(5);
        Check(MaterialName(actors[0], "powder_material") == "Sand", "Undo restores the previous powder material");
        foreach (var actor in actors)
        {
            var runtime = editor._runtime_for_clip(editor.model.clip_for_actor_id(actor.id)!.id) as KiwiPowderRuntime;
            Check(runtime != null && runtime.instance_count() > 0 && runtime.batches.Count <= 8 && runtime.grain_material != null,
                $"{actor.display_name} renders with bounded instanced batches");
        }
        await InspectorCapture("powder_material_workspace");
        var mesh = Destructible(editor, Vector3.Up * 1.5f, Vector3.One, false);
        inspector.select_main_tab("Properties");
        inspector.select_section("Destruction");
        await PhysicsFrames(5);
        await ClickInspector(inspector, InspectorControl<BaseButton>(inspector, "destruction_enabled"));
        var materials = InspectorControl<OptionButton>(inspector, "DamageMaterialPreset");
        Check(mesh.get_value("destruction_enabled").AsBool(), "Destruction setup is available on an ordinary mesh");
        materials.Select(3);
        await ClickInspector(inspector, InspectorControl<BaseButton>(inspector, "ApplyDamageMaterial"));
        Check(MaterialName(mesh, "destruction_material") == "Wood", "Damage material chooser applies reusable wood physics");
        await ClickInspector(inspector, InspectorControl<BaseButton>(inspector, "AddDamageOperation"));
        Check(mesh.get_value("destruction_operations").AsGodotDictionary().Count == 1, "Inspector adds an editable damage operation");
        await ClickInspector(inspector, InspectorControl<BaseButton>(inspector, "DamageViewportHandle"));
        Check(mesh.GetMeta("damage_viewport_tool", false).AsBool(), "Inspector activates viewport damage placement");
        await InspectorCapture("destruction_workspace");
    }

    private async Task StructuralInspector(ActorTimelineEditor editor, string folder)
    {
        var inspector = editor.inspector!;
        var support = StructureElement(editor, new Vector3(-1, 1, 0), 1);
        var beam = Destructible(editor, new Vector3(1, 1, 0), Vector3.One, false);
        editor.model.select(editor.model.clip_for_actor_id(support.id)!.id);
        inspector.select_main_tab("Properties");
        inspector.select_section("Structure");
        await PhysicsFrames(8);
        var connect = InspectorControl<Button>(inspector, "ConnectStructure");
        Check(!connect.Disabled, "The structure inspector offers explicit joint creation");
        await ClickInspector(inspector, connect);
        var links = support.get_value("structure_connections").AsGodotDictionary();
        string id = links.Keys.First().AsString();
        Check(Link(support, id)["target"].AsString() == beam.id && beam.get_value("structure_enabled").AsBool(),
            "The connection enables both elements and targets the correct actor");
        editor.model.undo();
        await PhysicsFrames(5);
        Check(support.get_value("structure_connections").AsGodotDictionary().Count == 0 && !beam.get_value("structure_enabled").AsBool(),
            "Undo restores both elements before the inspector connection");
        editor.model.redo();
        await PhysicsFrames(5);
        await ClickInspector(inspector, InspectorControl<Button>(inspector, "StructuralViewport"));
        Check(support.GetMeta("structure_tool", false).AsBool(), "Inspector activates joint handles");
        string[] property = { "structure_connections", id, "strength" };
        editor.canvas!.playhead = 0;
        editor.model.playhead_time = 0;
        editor.model.add_keyframe(support, property, "Joint strength", 1.0);
        await PhysicsSeek(editor, 0.3);
        await PhysicsFrames(5);
        var strength = InspectorControl<Control>(inspector, "Structure_strength");
        strength.EmitSignal("interaction_started");
        strength.EmitSignal("preview_changed", 0.8);
        strength.EmitSignal("drag_committed", 0.8);
        Check(support.animation_track(property)?.keys.Count == 2 && Link(support, id)["strength"].AsDouble() == 1,
            "Strength drag adds an animation key and preserves the authored default");
        editor.model.undo();
        await PhysicsFrames(5);
        Check(support.animation_track(property)?.keys.Count == 1, "The strength gesture uses one undo entry");

        var lens = editor.runtime_holder!.GetViewport().GetCamera3D();
        lens.GlobalPosition = new Vector3(2, 2.4f, 5);
        lens.LookAt(Vector3.Up);
        await PhysicsFrames(5);
        var gizmo = editor.viewport_gizmo!;
        var runtime = editor._runtime_for_clip(editor.model.clip_for_actor_id(support.id)!.id)!;
        var baseline = Link(support, id)["pivot"].AsVector3();
        Vector2 screen = gizmo.spatial.project(runtime.remote_transform() * baseline);
        Vector2 destination = gizmo.GetGlobalTransformWithCanvas() * (screen + new Vector2(35, 10));
        Vector2 origin = gizmo.GetGlobalTransformWithCanvas() * screen;
        var root = GetTree().Root;
        using var press = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = origin, GlobalPosition = origin };
        using var motion = new InputEventMouseMotion { ButtonMask = MouseButtonMask.Left, Position = destination, GlobalPosition = destination };
        using var release = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false, Position = destination, GlobalPosition = destination };
        root.PushInput(press, true);
        root.PushInput(motion, true);
        root.PushInput(release, true);
        await PhysicsFrames(5);
        Check(Link(support, id)["pivot"].AsVector3() != baseline, "Dragging a visible joint endpoint changes its local attachment");
        await InspectorCapture("structure_workspace");
        KiwiStructure.set_value(editor.model, support, id, "type", 1);
        await PhysicsFrames(5);
        var hinge = InspectorControl<Button>(inspector, "StructuralHingeMotion");
        hinge.ButtonPressed = true;
        var drive = InspectorControl<DragNumber>(inspector, "Structure_drive_angle");
        drive.Value = -12.5;
        Check(Math.Abs(Link(support, id)["drive_angle"].AsDouble() + 12.5) < .001,
            "The hinge inspector authors signed drive targets");
        editor.model.select(editor.model.clip_for_actor_id(beam.id)!.id);
        await PhysicsFrames(3);
        editor.model.select(editor.model.clip_for_actor_id(support.id)!.id);
        await PhysicsFrames(5);
        Check(InspectorControl<Button>(inspector, "StructuralHingeMotion").ButtonPressed,
            "The hinge inspector restores the fold for the selected joint");
        editor.model.undo();
        editor.model.undo();
        await PhysicsFrames(5);
        Check(Link(support, id)["type"].AsInt32() == 0 &&
            !Link(support, id).ContainsKey("drive_angle"), "Hinge controls and joint type participate in scene undo");
        var cut = KiwiDestructionDefinition.operation(0, 0.12);
        cut["impulse"] = 0.2;
        beam.set_value("destruction_enabled", true);
        beam.set_value("physics", new Settings { ["enabled"] = true, ["gravity"] = 0.0 });
        KiwiDestructionDefinition.edit(editor.model, beam, new Settings { ["cut"] = cut });
        editor.set_video_duration(0.5);
        var samples = new GArray();
        foreach (int rate in new[] { 12, 24 })
        {
            string path = folder.PathJoin($"structure-{rate}.mp4");
            var frames = new GArray();
            try
            {
                var progress = Callable.From((int frame, int _, string stage) =>
                {
                    if (stage != "Rendering" || (rate == 24 && (frame - 1) % 2 != 0)) return;
                    var state = State(editor, beam);
                    var fragments = new GArray(Fragments(state).Select(fragment => (Variant)new GArray { fragment["id"], Pose(fragment) }));
                    var effects = new GArray();
                    foreach (var entry in ((KiwiDestructionVFX)Physics(editor).vfx).nodes.OrderBy(node => node.Key.AsString(), StringComparer.Ordinal))
                    {
                        if (entry.Value.AsGodotObject() is MultiMeshInstance3D instance && instance.Visible)
                            effects.Add(new GArray { entry.Key, instance.Multimesh.InstanceCount, instance.Multimesh.Buffer });
                    }
                    var events = state.TryGetValue("destruction_events", out var value) ? value.AsGodotArray().Duplicate(true) : new GArray();
                    frames.Add(new GArray { fragments, events, effects });
                });
                var result = ActorSceneExporter.render(editor, path, 192, 108, rate, progress);
                if (result.VariantType == Variant.Type.Signal)
                {
                    var signal = result.AsSignal();
                    result = (await ToSignal(signal.Owner, signal.Name))[0];
                }
                Check(result.AsString().Length == 0 && Godot.FileAccess.FileExists(path), $"Live destruction renders at {rate} fps");
                samples.Add(frames);
            }
            finally { DirAccess.RemoveAbsolute(path); }
        }
        Check(samples[0].AsGodotArray().Count > 0 && samples[0].AsGodotArray().RecursiveEqual(samples[1].AsGodotArray()),
            "Live fracture transforms, event timing and VFX match at shared frames");
    }
}
