using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class TimelineSafetyTest
{
    private async Task TerrainPhysics(bool water)
    {
        var root = GetTree().Root;
        root.Size = new Vector2I(1280, 800);
        root.GuiEmbedSubwindows = true;
        string name = water ? "Water physics" : "Cave physics";
        string folder = ProjectSettings.GlobalizePath($"user://terrain_physics_{ActorData.new_id()}");
        DirAccess.MakeDirRecursiveAbsolute(folder.PathJoin(".proj/.trash"));
        var project = Project.create(name);
        string projectPath = folder.PathJoin(".proj/Project.tres");
        if (ResourceSaver.Save(project, projectPath) != Error.Ok) throw new InvalidOperationException("Failed to save the isolated fixture project.");
        project.TakeOverPath(projectPath);
        StaticData.set_loaded_project(project);
        using var terrain = new KiwiEnvironmentTerrain { resolution = 33, dimensions = new Vector2(16, 16) };
        using var document = new KiwiEnvironmentDocument();
        Node? main = null;
        ActorTimelineEditor? editor = null;
        try
        {
            if (water)
            {
                terrain.base_height = -3;
                terrain.hydrology = new KiwiTerrainHydrology { automatic_rivers = false, automatic_lakes = false, ocean_enabled = true };
                terrain.prepare_water();
                var flow = terrain.water_data["flow"].AsVector2Array();
                Array.Fill(flow, new Vector2(.5f, 0));
                terrain.water_data["flow"] = flow;
            }
            else
            {
                var cave = new KiwiTerrainCave
                {
                    radius = 1.5, radius_variation = 0, roughness = 0, chambers = new Vector4[] { new(0, -3, 0, 2) }
                };
                cave.paths.Add(new Vector3[] { new(0, 1, -6), new(0, -3, 0) });
                terrain.caves.Add(cave);
                terrain.prepare_volumes();
            }
            document.add_terrain(terrain);
            string path = folder.PathJoin(water ? "Water.tres" : "Cave.tres");
            if (ResourceSaver.Save(document, path) != Error.Ok) throw new InvalidOperationException("Failed to save terrain fixture.");
            main = GD.Load<PackedScene>("res://scenes/Main.tscn").Instantiate();
            AddChild(main);
            for (int frame = 0; frame < 10; frame++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            editor = (ActorTimelineEditor)((ActorSceneTabs)GetTree().GetFirstNodeInGroup("actor_scene_tabs")).timeline!;
            var physics = (KiwiTimelinePhysics)editor.physics;
            var environment = editor.model.create_actor(editor.registry.get_definition("environment_asset")!, 0,
                new Settings { [new StringName("environment_path")] = path })!;
            environment.start_time = 0;
            environment.duration = 5;
            ActorData Body(Vector3 position, int layer, Settings settings)
            {
                var clip = editor.model.create_actor(editor.registry.get_definition("basic_shape")!, 0, new Settings
                {
                    [new StringName("position")] = position, [new StringName("box_size")] = Vector3.One * .5f
                })!;
                clip.start_time = 0;
                clip.duration = 5;
                clip.layer = layer;
                var actor = editor.model.actor_for_id(clip.actor_id)!;
                actor.values[new StringName("physics")] = settings;
                return actor;
            }

            async Task Seek(double time)
            {
                editor.canvas!.Set("playhead", time);
                editor._evaluate_runtimes();
                ulong deadline = Time.GetTicksMsec() + 20000;
                while (physics.pending && Time.GetTicksMsec() < deadline)
                {
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                    editor._evaluate_runtimes();
                }
                if (physics.pending) throw new TimeoutException("Physics seek did not finish.");
            }

            Settings State(ActorData actor) => physics.display_states.TryGetValue(actor.id, out var value) ? value.AsGodotDictionary() : new Settings();
            Vector3 Position(ActorData actor) => State(actor).TryGetValue("pose", out var pose) ? pose.AsTransform3D().Origin : Vector3.Zero;

            if (water)
            {
                var actors = new ActorData[3];
                for (int i = 0; i < actors.Length; i++)
                    actors[i] = Body(new Vector3((i - 1) * 2, 1, 0), i + 1, new Settings
                    {
                        ["enabled"] = true, ["bounce"] = 0.0, ["mass"] = i == 1 ? 300.0 : 50.0, ["water_interaction"] = i != 2
                    });
                editor.model.EmitSignal("changed");
                await Seek(3);
                var positions = actors.Select(Position).ToArray();
                Check(positions[0].Y is > -.2f and < .3f, "Light rigid actor floats at displacement equilibrium");
                Check(positions[1].Y < -.5f && positions[2].Y < -2.4f, "Dense actors sink and disabled actors ignore buoyancy");
                Check(positions[0].X > -1.7f && State(actors[0]).TryGetValue("water_fraction", out var fraction) && fraction.AsDouble() > 0,
                    "Native water flow pushes submerged bodies");
                await Seek(.5);
                await Seek(3);
                Check(actors.Select(Position).Zip(positions).All(pair => pair.First.DistanceTo(pair.Second) < .001f),
                    "Rewinding reproduces flow, buoyancy and collision");
                ((KiwiTerrainHydrology)terrain.hydrology!).water_physics = false;
                var saved = ResourceSaver.Save(document, path);
                var runtime = (EnvironmentActorRuntime)physics._runtime(environment.actor_id)!;
                runtime.Call("reload_environment", path);
                physics.invalidate_asset(path);
                await Seek(3);
                Check(saved == Error.Ok && Position(actors[0]).Y < -2.4f, "Reopening disables buoyancy and invalidates physics replay");
            }
            else
            {
                var actor = Body(new Vector3(0, -3, 0), 1, new Settings { ["enabled"] = true, ["bounce"] = 0.0, ["friction"] = .8 });
                editor.model.EmitSignal("changed");
                await Seek(1.5);
                var position = Position(actor);
                Check(State(actor).Count > 0 && position.Y is > -5 and < -4.4f, "Rigid body lands on the real cave floor");
                await Seek(.5);
                await Seek(1.5);
                Check(Position(actor).DistanceTo(position) < .001f, "Rewinding reproduces cave collision");
            }
        }
        finally
        {
            if (editor != null)
            {
                ((KiwiTimelinePhysics)editor.physics).dispose();
                editor.model.history.ClearHistory();
            }
            main?.QueueFree();
            for (int frame = 0; frame < 2; frame++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            StaticData.set_loaded_project(null);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
    }
}
