using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class PhysicsDataTest
{
    private async Task PowderInteractions()
    {
        string[] labels = { "Footprint", "Wheel track", "Fluid erosion" };
        for (int scenario = 0; scenario < labels.Length; scenario++)
        {
            var editor = new ActorTimelineEditor();
            var view = new SubViewport { Size = new Vector2I(800, 600), OwnWorld3D = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
            AddChild(editor);
            AddChild(view);
            editor.runtime_holder = new Node3D();
            view.AddChild(editor.runtime_holder);
            var camera = new Camera3D { Position = new Vector3(0.85f, 0.9f, 1.25f) };
            view.AddChild(camera);
            camera.LookAt(Vector3.Up * 0.04f);
            camera.MakeCurrent();
            view.AddChild(new WorldEnvironment { Environment = new Godot.Environment
            {
                BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color("18232c"),
                AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = Colors.White, AmbientLightEnergy = 0.8f
            } });
            view.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-55, -30, 0) });
            string label = labels[scenario];
            try
            {
                ActorData Add(string type, Settings properties)
                {
                    var actor = AddActor(editor, type, properties);
                    editor.model.clip_for_actor_id(actor.id)!.duration = 6;
                    return actor;
                }
                var floor = Destructible(editor, Vector3.Down * 0.1f, new Vector3(10, 0.2f, 10), false);
                floor.set_value("physics", new Settings { ["enabled"] = true, ["body_mode"] = 1, ["bounce"] = 0.0 });
                var powder = Add("powder", new Settings
                {
                    [new StringName("powder_dimensions")] = new Vector3(0.66f, 0.08f, 0.66f),
                    [new StringName("position")] = Vector3.Up * 0.17f,
                    [new StringName("powder_spacing")] = 0.11, [new StringName("powder_radius")] = 0.04,
                    [new StringName("powder_density")] = 400.0, [new StringName("powder_deposition")] = true,
                    [new StringName("powder_sleep_delay")] = 0.1, [new StringName("powder_settling")] = 0.15,
                    [new StringName("powder_restitution")] = 0.0
                });
                editor.model.EmitSignal(ActorTimeline.SignalName.changed);
                await PhysicsSeek(editor, 0.8);
                Settings Current() => State(editor, powder);
                Vector3[] Points() => Current()["points"].AsVector3Array();
                double Mass() => KiwiPowderTransport.inventory(Current())["total"].AsDouble();
                var initial = Points();
                double mass = Mass();
                Check(Current()["powder_deposits"].AsGodotDictionary().Count > 20, $"{label} begins with persistent deposits");

                if (scenario == 2)
                {
                    var fluid = Add("fluid", new Settings
                    {
                        [new StringName("position")] = new Vector3(-0.1f, 0.12f, 0),
                        [new StringName("fluid_dimensions")] = new Vector3(0.45f, 0.2f, 0.45f),
                        [new StringName("fluid_spacing")] = 0.1, [new StringName("fluid_budget")] = 128
                    });
                    fluid.set_value("physics", new Settings { ["enabled"] = true, ["activation"] = 0.9, ["gravity"] = 0.0, ["velocity"] = Vector3.Right * 2 });
                }
                else
                {
                    var tool = Destructible(editor, Vector3.Up, new Vector3(0.28f, 0.13f, 0.28f), false);
                    (double Time, Vector3 Position)[] motion;
                    if (scenario == 0)
                    {
                        var contact = Vector3.Down * 0.015f;
                        motion = new[] { (0.0, Vector3.Up), (0.9, Vector3.Up), (1.2, contact), (1.5, contact), (1.8, Vector3.Up) };
                    }
                    else
                    {
                        tool.set_value("shape", 2);
                        tool.set_value("cylinder_top_radius", 0.16);
                        tool.set_value("cylinder_bottom_radius", 0.16);
                        tool.set_value("cylinder_height", 0.14);
                        tool.set_value("rotation", Vector3.Right * 90);
                        motion = new[] { (0.0, new Vector3(-1, 1, 0)), (0.9, new Vector3(-1, 1, 0)),
                            (1.1, new Vector3(-0.5f, 0.1f, 0)), (1.9, new Vector3(0.5f, 0.1f, 0)), (2.1, new Vector3(1, 1, 0)) };
                    }
                    tool.set_value("physics", new Settings { ["enabled"] = true, ["body_mode"] = 2, ["friction"] = 0.8, ["bounce"] = 0.0 });
                    foreach (var (time, position) in motion) TransportKey(tool, new[] { "position" }, time, position);
                }
                editor.model.EmitSignal(ActorTimeline.SignalName.changed);
                await PhysicsSeek(editor, 2.5);
                var moved = Points();
                Check(Current()["powder_releases"].AsInt32() > 0 && initial.Zip(moved).Any(pair => pair.First.DistanceTo(pair.Second) > 0.03),
                    $"{label} displaces real particles");
                Check(Math.Abs(Mass() - mass) < 0.000001, $"{label} conserves powder mass");
                if (DisplayServer.GetName() != "headless")
                {
                    await PhysicsFrames(1);
                    await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                    using var image = view.GetTexture().GetImage();
                    Check(!image.IsEmpty() && image.SavePng($"user://powder_interaction_{scenario}.png") == Error.Ok, $"{label} renders actual scene geometry");
                }
                await PhysicsSeek(editor, 0.4);
                await PhysicsSeek(editor, 2.5);
                Check(Points().SequenceEqual(moved), $"{label} replays deterministically");
            }
            finally
            {
                ResetPhysicsScene(editor);
                editor.QueueFree();
                view.QueueFree();
                await PhysicsFrames(3);
            }
        }
        await PowderSurfaceAbrasion();
    }

    private async Task PowderSurfaceAbrasion()
    {
        var editor = new ActorTimelineEditor();
        var view = new SubViewport { Size = new Vector2I(128, 128), OwnWorld3D = true };
        AddChild(editor); AddChild(view);
        editor.runtime_holder = new Node3D(); view.AddChild(editor.runtime_holder);
        try
        {
            var floor = Destructible(editor, Vector3.Down * .1f, new Vector3(1.2f, .2f, 1.2f), false);
            floor.set_value("box_subdivide_width", 12);
            floor.set_value("box_subdivide_depth", 12);
            floor.set_value("physics", new Settings { ["enabled"] = true, ["body_mode"] = 1, ["shape"] = 6,
                ["powder_erodible"] = true, ["powder_wear_rate"] = .8, ["powder_wear_limit"] = .07,
                ["powder_wear_cell"] = .2, ["bounce"] = 0.0 });
            var powder = AddActor(editor, "powder", new Settings {
                [new StringName("position")] = Vector3.Up * .6f,
                [new StringName("powder_dimensions")] = new Vector3(.22f, .10f, .22f),
                [new StringName("powder_spacing")] = .11,
                [new StringName("powder_radius")] = .04,
                [new StringName("powder_density")] = 1600.0,
                [new StringName("powder_erosion")] = true,
                [new StringName("powder_deposition")] = false,
                [new StringName("powder_restitution")] = 0.0 });
            editor.model.clip_for_actor_id(floor.id)!.duration = 2;
            editor.model.clip_for_actor_id(powder.id)!.duration = 2;
            editor.model.EmitSignal(ActorTimeline.SignalName.changed);
            await PhysicsSeek(editor, 0);
            MeshInstance3D Surface() => (MeshInstance3D)((BasicActorRuntime)editor._runtime_for_clip(editor.model.clip_for_actor_id(floor.id)!.id)!).content!;
            var original = Surface().Mesh;
            var before = original.GetFaces();
            await PhysicsSeek(editor, .7);
            using var state = State(editor, powder);
            var worn = Surface().Mesh;
            var after = worn.GetFaces();
            Check(state.ContainsKey(PowderSurfaceWear.StateKey) && state["powder_wear_count"].AsInt32() > 0,
                "Falling powder records actual abrasion work on an enabled triangle collider");
            Check(worn.HasMeta("kiwi_powder_wear") && before.Length == after.Length &&
                before.Zip(after).Any(pair => pair.First.DistanceTo(pair.Second) > .0001f),
                "Sparse abrasion changes the displayed surface geometry");
            await PhysicsSeek(editor, 0);
            Check(Surface().Mesh.GetFaces().SequenceEqual(before), "Seeking before impact restores the original surface");
            await PhysicsSeek(editor, .7);
            Check(Surface().Mesh.GetFaces().SequenceEqual(after), "Abrasion geometry replays deterministically");
        }
        finally
        {
            ResetPhysicsScene(editor); editor.QueueFree(); view.QueueFree(); await PhysicsFrames(3);
        }
    }
}
