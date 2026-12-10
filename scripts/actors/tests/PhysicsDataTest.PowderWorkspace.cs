using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class PhysicsDataTest
{
    private async Task PowderWorkspace(ActorTimelineEditor editor, string folder)
    {
        var actor = AddActor(editor, "powder", new Settings { [new StringName("powder_dimensions")] = Vector3.One * 0.64f });
        var clip = editor.model.clip_for_actor_id(actor.id)!;
        clip.duration = 2;
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        await PhysicsFrames(5);
        var lens = editor.runtime_holder!.GetViewport().GetCamera3D();
        lens.GlobalPosition = new Vector3(1.5f, 1.2f, 2);
        lens.LookAt(Vector3.Zero);
        var inspector = editor.inspector!;
        inspector.select_main_tab("Properties");
        inspector.select_section("Powder");
        await PhysicsFrames(5);
        var status = InspectorControl<Label>(inspector, "PowderStatus");
        Check(status.Text.StartsWith("64 grains", StringComparison.Ordinal), "Paused inspector displays generated grain count without reselection");
        BaseButton SimulationToggle() => InspectorControl<BaseButton>(inspector, "powder_simulate");
        await ClickInspector(inspector, SimulationToggle());
        Check(!actor.get_value("powder_simulate").AsBool(), "A real mouse click toggles source-only preview");
        await ClickInspector(inspector, SimulationToggle());
        Check(actor.get_value("powder_simulate").AsBool(), "A second click re-enables granular simulation");
        inspector.select_main_tab("Actor");
        inspector.select_section("Physics");
        await PhysicsFrames(5);
        Check(inspector.FindChild("Physics_type", true, false) == null && inspector.FindChild("Physics_attachment", true, false) != null,
            "Powder exposes actor and bone attachments");
        inspector.select_main_tab("Properties");
        inspector.select_section("Physical Properties");
        await PhysicsFrames(5);
        var friction = InspectorControl<DragNumber>(inspector, "powder_friction");
        Check(friction.IsVisibleInTree(), "Physical properties use a visible draggable numeric field");
        var definition = editor.registry.get_definition("powder")!;
        Check(definition.find_property("powder_radius")?.can_keyframe() == false && definition.find_property("powder_friction")?.can_keyframe() == true,
            "Friction is keyframeable and structural particle size is fixed");
        double Friction() => actor.get_value("powder_friction").AsDouble();
        double prior = Friction();
        friction.EmitSignal("interaction_started");
        friction.EmitSignal("preview_changed", 0.3);
        friction.EmitSignal("preview_changed", 0.9);
        friction.EmitSignal("drag_committed", 0.9);
        friction.EmitSignal("interaction_ended");
        await PhysicsFrames(5);
        Check(Mathf.IsEqualApprox(Friction(), 0.9), "Continuous friction edit previews and commits");
        editor.model.undo();
        await PhysicsFrames(5);
        Check(Mathf.IsEqualApprox(Friction(), prior), "One undo restores the whole drag");
        editor.model.redo();
        await PhysicsFrames(5);
        Check(Mathf.IsEqualApprox(Friction(), 0.9), "Redo restores the drag");
        double effective = KiwiPowderSettings.effective(actor.values)["static_friction"].AsDouble();
        inspector.property_batch.edit(actor, "powder_advanced_material", true);
        await PhysicsFrames(5);
        Check(Mathf.IsEqualApprox(actor.get_value("powder_static_friction").AsDouble(), effective), "Advanced controls inherit the effective simple friction");
        editor.model.undo();
        await PhysicsFrames(5);
        Check(!actor.get_value("powder_advanced_material").AsBool() && Mathf.IsEqualApprox(Friction(), 0.9), "Contact mode changes are undoable");
        await PhysicsSeek(editor, 0.05);
        await InspectorCapture("powder_workspace");
        var runtime = (KiwiPowderRuntime)editor._runtime_for_clip(clip.id)!;
        Check(runtime.instance_count() == 64 && runtime.grains?.GetChildCount() == 0, "The viewport displays real grains in a bounded set of instanced batches");
        string statusText = await PhysicsBake(editor, actor, 0.25);
        Check(statusText.Length == 0, $"The workspace bakes native powder simulation ({statusText})");
        editor.set_video_duration(0.25);
        using var takes = new GArray();
        foreach (int index in new[] { 0, 1 })
        {
            await PhysicsSeek(editor, index == 0 ? 0.8 : 0.1);
            var frames = new GArray();
            var progress = Callable.From((int frame, int total, string stage) =>
            {
                if (stage == "Rendering") frames.Add(Points(editor, actor));
            });
            string path = folder.PathJoin($"powder-take-{index}.mp4");
            try
            {
                var result = ActorSceneExporter.render(editor, path, 192, 108, 12, progress);
                if (result.VariantType == Variant.Type.Signal)
                {
                    var signal = result.AsSignal();
                    result = (await ToSignal(signal.Owner, signal.Name))[0];
                }
                Check(result.AsString().Length == 0 && Godot.FileAccess.FileExists(path), $"A synthetic scene clip renders through the normal viewport ({result.AsString()})");
                takes.Add(frames);
            }
            finally { DirAccess.RemoveAbsolute(path); }
        }
        Check(takes[0].AsGodotArray().Count > 0 && takes[0].AsGodotArray().RecursiveEqual(takes[1].AsGodotArray()),
            "Baked output is independent of prior cursor seeks");
        string scenePath = folder.PathJoin("Powder.tres");
        try
        {
            using var scene = editor.capture_scene_data();
            Check(ResourceSaver.Save(scene, scenePath) == Error.Ok, "Scene saves its baked powder state");
            await PhysicsSeek(editor, 0.2);
            var wanted = Points(editor, actor);
            using var loaded = ResourceLoader.Load<ActorSceneData>(scenePath, cacheMode: ResourceLoader.CacheMode.Ignore);
            editor.restore_scene_data(loaded);
            await PhysicsFrames(5);
            await PhysicsSeek(editor, 0.2);
            Check(Points(editor, actor).SequenceEqual(wanted), "Reopening reconstructs the identical baked viewport state");
        }
        finally { DirAccess.RemoveAbsolute(scenePath); }
    }
}
