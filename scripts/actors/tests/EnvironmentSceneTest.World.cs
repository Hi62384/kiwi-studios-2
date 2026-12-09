using System;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class EnvironmentSceneTest
{
    private async Task WorldTunnel(ActorTimelineEditor editor, string folder)
    {
        using var session = new KiwiEnvironmentSession();
        var ground = session.add_terrain()!;
        var document = session.environment()!;
        var terrain = (KiwiEnvironmentTerrain)document.terrain(ground.id)!;
        terrain.resolution = 33;
        terrain.dimensions = new Vector2(32, 32);
        terrain.amplitude = 0;
        terrain.generation = new KiwiTerrainGenerator
        {
            profile = 0, layers = new GArray
            {
                new Settings { ["id"] = "hill", ["type"] = "Mesa", ["height"] = 8.0, ["width"] = 8.0, ["length"] = 8.0, ["center"] = Vector2.Zero }
            }
        };
        terrain.prepare();
        var root = KiwiWorldSession.add(session)!;
        var source = ((WorldSource)KiwiWorldSession.source(root)!).copy();
        source.terrain_id = ground.id;
        source = (WorldSource)KiwiWorldSession.add_road(source, new Vector3(-14, 0, 3), new Vector3(14, 0, 3));
        source.roads[0]["mode"] = "Tunnel";
        source.roads[0]["width"] = 4.0;
        var generated = (await WorldEdit.Request(session, root.id, source, "Build scene road tunnel")).AsGodotDictionary();
        Check(generated["errors"].AsStringArray().Length == 0, "World generates actual tunnel geometry before save");
        string path = folder.PathJoin("Road tunnel.tres");
        if (ResourceSaver.Save(session.environment(), path) != Error.Ok) throw new InvalidOperationException("Could not save the generated tunnel.");
        var environment = editor.model.create_actor(editor.registry.get_definition("environment_asset")!, 0,
            new Settings { [new StringName("environment_path")] = path })!;
        environment.start_time = 0;
        environment.duration = 5;
        var clip = editor.model.create_actor(editor.registry.get_definition("basic_shape")!, 0,
            new Settings { [new StringName("position")] = new Vector3(0, 3, 3), [new StringName("box_size")] = Vector3.One * .5f })!;
        clip.start_time = 0;
        clip.duration = 5;
        clip.layer = 1;
        var actor = editor.model.actor_for_id(clip.actor_id)!;
        actor.values[new StringName("physics")] = new Settings { ["enabled"] = true, ["bounce"] = 0.0, ["friction"] = .8 };
        editor.model.EmitSignal("changed");
        var physics = (KiwiTimelinePhysics)editor.physics;
        Vector3 Position() => physics.display_states[actor.id].AsGodotDictionary()["pose"].AsTransform3D().Origin;
        await Seek(editor, 1);
        var atRest = Position();
        Check(atRest.Y is > .1f and < .4f, "The rigid body lands on the road in the excavated tunnel");
        var collision = (KiwiPhysicsCollisionWorld)physics.world;
        Vector3 Probe(Vector3 start, Vector3 end) => collision.point_motion("world-probe", start, end, .1, 1, 1,
            new GArray { actor.id })["position"].AsVector3();
        Check(Probe(new Vector3(-12, 2, 3), new Vector3(12, 2, 3)).X > 11.8f, "Collision sweep travels through the actual tunnel");
        Check(Probe(new Vector3(0, 2, 3), new Vector3(0, 7, 3)).Y is > 4 and < 6,
            "The underground ceiling blocks the sweep below the hill surface");
        await Seek(editor, .1);
        await Seek(editor, 1);
        Check(Position().DistanceTo(atRest) < .001f, "World collision rewinds deterministically");
        Check(editor.model.actors.Count == 2, "The entire static world remains one environment actor");
        string scene = folder.PathJoin("Road Scene.tres");
        var saved = ResourceSaver.Save(editor.capture_scene_data(), scene);
        using var reopened = ResourceLoader.Load<ActorSceneData>(scene, cacheMode: ResourceLoader.CacheMode.Ignore);
        Check(saved == Error.Ok && reopened != null && reopened.actors[0].get_value("environment_path", "").AsString() == path,
            "A reopened scene retains the editable world link");
        if (DisplayServer.GetName() == "headless") return;

        var view = new SubViewport { OwnWorld3D = true, Size = new Vector2I(800, 540), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(view);
        try
        {
            var runtime = new KiwiEnvironmentRuntime();
            view.AddChild(runtime);
            runtime.configure(session.environment()!);
            view.AddChild(new WorldEnvironment
            {
                Environment = new Godot.Environment
                {
                    BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color("182531"),
                    AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = Colors.White, AmbientLightEnergy = .8f
                }
            });
            view.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-45, -30, 0) });
            var camera = new Camera3D { Position = new Vector3(-25, 15, 23), Current = true };
            view.AddChild(camera);
            camera.LookAt(new Vector3(0, 2, 3));
            async Task<Image> Capture(int count)
            {
                for (int frame = 0; frame < count; frame++)
                    await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                return view.GetTexture().GetImage();
            }
            using var outside = await Capture(5);
            outside.SavePng("user://world_tunnel_outside.png");
            camera.Position = new Vector3(0, 2.2f, 3);
            camera.LookAt(new Vector3(-15, 1, 3));
            using var inside = await Capture(4);
            inside.SavePng("user://world_tunnel_inside.png");
        }
        finally
        {
            view.QueueFree();
            await Frames(2);
        }
    }
}
