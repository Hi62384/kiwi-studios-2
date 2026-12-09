using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class PhysicsDataTest
{
    private async Task DestructionWorkspace()
    {
        if (DisplayServer.GetName() == "headless") throw new InvalidOperationException("A native renderer is required.");
        var root = GetTree().Root;
        root.Size = new Vector2I(1600, 1000);
        root.GuiEmbedSubwindows = true;
        string folder = ProjectSettings.GlobalizePath($"user://directed_ui_{ActorData.new_id()}");
        string projectPath = folder.PathJoin(".proj/Project.tres");
        DirAccess.MakeDirRecursiveAbsolute(folder.PathJoin(".proj/.trash"));
        using var project = Project.create("Directed destruction");
        if (ResourceSaver.Save(project, projectPath) != Error.Ok) throw new InvalidOperationException("Could not write the fixture project.");
        project.TakeOverPath(projectPath);
        StaticData.set_loaded_project(project);
        var main = GD.Load<PackedScene>("res://scenes/Main.tscn").Instantiate();
        AddChild(main);
        ActorTimelineEditor? editor = null;
        string[] paths = { folder.PathJoin("Directed 12.mp4"), folder.PathJoin("Directed 24.mp4") };
        try
        {
            await PhysicsFrames(12);
            editor = (GetTree().GetFirstNodeInGroup("actor_scene_tabs") as ActorSceneTabs)?.timeline as ActorTimelineEditor
                ?? throw new InvalidOperationException("Scene timeline did not initialize.");
            var inspector = editor.inspector ?? throw new InvalidOperationException("Scene inspector did not initialize.");
            var actor = Destructible(editor, Vector3.Up, Vector3.One, true);
            editor.model.clip_for_actor_id(actor.id)!.duration = 2;
            actor.set_value("physics", new Settings { ["enabled"] = true, ["gravity"] = 0.0 });
            KiwiDestructionDefinition.edit(editor.model, actor, new Settings { ["cut"] = KiwiDestructionDefinition.operation(0, 0.1) });
            inspector.select_main_tab("Properties");
            inspector.select_section("Destruction");
            await PhysicsFrames(8);

            async Task Click(BaseButton button)
            {
                inspector.content_scroll.EnsureControlVisible(button);
                await PhysicsFrames(5);
                Vector2 point = button.GetGlobalTransformWithCanvas() * (button.Size * 0.5f);
                foreach (bool pressed in new[] { true, false })
                {
                    using var input = new InputEventMouseButton
                    {
                        ButtonIndex = MouseButton.Left, Position = point, GlobalPosition = point, Pressed = pressed
                    };
                    root.PushInput(input, true);
                    await PhysicsFrames(1);
                }
                await PhysicsFrames(5);
            }

            var preview = inspector.FindChild("PreviewFracturePattern", true, false) as CheckButton;
            Check(preview != null, "Destruction inspector exposes intact fracture preview");
            if (preview == null) return;
            await Click(preview);
            Check(actor.GetMeta("damage_pattern_preview", false).AsBool(), "Preview click enables the editor-only fracture boundary overlay");
            var duplicate = inspector.FindChild("DamageDuplicate", true, false) as Button;
            Check(duplicate != null, "The operation stack exposes duplication");
            if (duplicate == null) return;
            await Click(duplicate);
            Check(actor.get_value("destruction_operations").AsGodotDictionary().Count == 2, "A real click duplicates an editable operation");
            editor.model.undo();
            await PhysicsFrames(5);
            await PhysicsSeek(editor, 0.3);
            await PhysicsFrames(5);
            var direct = inspector.FindChildren("*", "Button", true, false).OfType<Button>().FirstOrDefault(button => button.Text == "Direct fragments…");
            Check(direct != null, "The inspector provides direct fragment editing");
            if (direct == null) return;
            await Click(direct);
            var dialog = inspector.FindChild("FragmentDirector", true, false) as AcceptDialog;
            Check(dialog?.Visible == true, "Native director opens after fracture");
            if (dialog?.Visible == true)
            {
                var list = (ItemList)dialog.FindChild("FragmentList", true, false);
                list.Select(0);
                list.EmitSignal(ItemList.SignalName.MultiSelected, 0, true);
                await PhysicsFrames(5);
                var strengthControl = dialog.FindChild("Fragment_strength_0", true, false);
                strengthControl.EmitSignal("interaction_started");
                strengthControl.EmitSignal("drag_committed", 40.0);
                string id = list.GetItemMetadata(0).AsString();
                Check(PathMap(actor.values, "destruction_fragments", id)["strength"].AsDouble() == 40, "Fragment gesture writes guidance strength");
                editor.model.undo();
                await PhysicsFrames(5);
                Check(!actor.get_value("destruction_fragments").AsGodotDictionary().ContainsKey(id), "Undo removes the complete strength gesture");
                dialog.Hide();
                dialog.QueueFree();
                await PhysicsFrames(5);
            }

            var physics = Physics(editor);
            async Task<string> Finish(Variant operation)
            {
                if (operation.VariantType != Variant.Type.Signal) return operation.AsString();
                var signal = operation.AsSignal();
                return (await ToSignal(signal.Owner, signal.Name))[0].AsString();
            }
            string status = await Finish(physics.bake_group(editor, 0, 0.5, 60));
            Check(status.Length == 0, $"Scene bake writes topology and interacting physics into chunks ({status})");
            if (status.Length > 0) return;
            await PhysicsSeek(editor, 0.3);
            string key = KiwiDestructionAuthoring.fragment_key(actor.id, Fragments(State(editor, actor))[0]["id"].AsString());
            KiwiDestructionAuthoring.edit_fragments(editor.model, actor, "destruction_overrides", new GArray { key }, "offset", Vector3.Up * 0.3f);
            editor.set_video_duration(0.5);

            using var samples = new GArray();
            for (int take = 0; take < paths.Length; take++)
            {
                int fps = take == 0 ? 12 : 24;
                var frames = new GArray();
                var capture = Callable.From((int frame, int total, string stage) =>
                {
                    if (stage != "Rendering" || (fps == 24 && (frame - 1) % 2 != 0)) return;
                    var state = State(editor, actor);
                    var parts = new GArray();
                    foreach (var fragment in Fragments(state)) parts.Add(new GArray { fragment["id"], Pose(fragment) });
                    var particles = new GArray();
                    foreach (var node in ((KiwiDestructionVFX)physics.vfx).nodes.OrderBy(entry => entry.Key.AsString(), StringComparer.Ordinal))
                    {
                        if (node.Value.AsGodotObject() is MultiMeshInstance3D mesh && mesh.Visible)
                            particles.Add(new GArray { node.Key, mesh.Multimesh.Buffer });
                    }
                    var events = state.TryGetValue("destruction_events", out Variant found) ? found.AsGodotArray().Duplicate(true) : new GArray();
                    frames.Add(new GArray { parts, events, particles });
                });
                status = await Finish(ActorSceneExporter.render(editor, paths[take], 192, 108, fps, capture));
                Check(status.Length == 0 && Godot.FileAccess.FileExists(paths[take]), $"Post-bake corrections render to a {fps} fps scene video ({status})");
                samples.Add(frames);
            }
            Check(samples[0].AsGodotArray().Count > 0 && samples[0].AsGodotArray().RecursiveEqual(samples[1].AsGodotArray()),
                "Corrected transforms and VFX buffers match at common frames across rates");
        }
        finally
        {
            foreach (string path in paths) DirAccess.RemoveAbsolute(path);
            if (editor != null)
            {
                Physics(editor).dispose();
                editor.model.history.ClearHistory();
            }
            main.QueueFree();
            await PhysicsFrames(5);
            StaticData.set_loaded_project(null);
        }
    }
}
