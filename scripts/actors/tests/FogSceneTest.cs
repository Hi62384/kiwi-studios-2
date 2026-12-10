using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class FogSceneTest : Node
{
    [Export(PropertyHint.Enum, "Ground Sampling,Project Settings,Scene Video,Motion,Lighting Video,Transport Timeline,Transport Obstacles,Appearance,Solver,Cloud Fields,Transport Video,Render Clouds,Rendered Appearance,Mixed Atmosphere,Baked Cloud Video")] public int Suite { get; set; }
    private int _checks;
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async Task Frames(int count)
    {
        for (int i = 0; i < count; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async void Run()
    {
        Node? main = null;
        SubViewport? viewport = null;
        ActorTimelineEditor? editor = null;
        Project? project = null;
        try
        {
            if (Suite == 7) Appearance();
            else if (Suite == 8) Solver();
            else if (Suite == 9) CloudFields();
            else if (Suite == 11) await RenderClouds();
            else if (Suite == 12) await RenderFogAppearance();
            else if (Suite is 0 or 3 or 5 or 6 or 13)
            {
                editor = new ActorTimelineEditor();
                AddChild(editor);
                viewport = new SubViewport { OwnWorld3D = true, Size = Suite == 0 ? new Vector2I(400, 300) : new Vector2I(320, 240) };
                AddChild(viewport);
                editor.runtime_holder = new Node3D();
                viewport.AddChild(editor.runtime_holder);
                if (Suite == 0) await Ground(editor);
                else if (Suite == 3) await Motion(editor, viewport);
                else if (Suite == 5) await TransportTimeline(editor);
                else if (Suite == 13) await MixedAtmosphere(editor, viewport);
                else await TransportObstacles(editor);
            }
            else
            {
                var window = GetTree().Root;
                window.Size = new Vector2I(1400, 900);
                window.GuiEmbedSubwindows = true;
                string folder = ProjectSettings.GlobalizePath($"user://fog_scene_{ActorData.new_id()}");
                DirAccess.MakeDirRecursiveAbsolute(folder.PathJoin(".proj/.trash"));
                string projectPath = folder.PathJoin(".proj/Project.tres");
                project = Project.create("Fog validation");
                if (ResourceSaver.Save(project, projectPath) != Error.Ok) throw new InvalidOperationException("Could not save the isolated project.");
                project.TakeOverPath(projectPath);
                StaticData.set_loaded_project(project);
                main = GD.Load<PackedScene>("res://scenes/Main.tscn").Instantiate();
                AddChild(main);
                await Frames(12);
                var tabs = (ActorSceneTabs)GetTree().GetFirstNodeInGroup("actor_scene_tabs");
                editor = (ActorTimelineEditor)tabs.timeline!;
                if (Suite == 1) await SettingsPanel(main, tabs, editor, project, folder);
                else if (Suite == 2) await SceneVideo(editor, folder);
                else if (Suite == 4) await LightingVideo(editor, folder);
                else if (Suite == 10 || Suite == 14) await TransportVideo(editor, folder, Suite == 14);
                else throw new InvalidOperationException("Unknown fog scene fixture.");
            }
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            if (editor != null)
            {
                ((KiwiTimelinePhysics)editor.physics).dispose();
                editor.model.history.ClearHistory();
            }
            if (main != null) main.QueueFree();
            else editor?.QueueFree();
            viewport?.QueueFree();
            await Frames(2);
            if (project != null) StaticData.set_loaded_project(null);
            for (int pass = 0; pass < 2; pass++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                await Frames(1);
            }
            GD.Print($"FOG_SCENE suite={Suite} checks={_checks} failures={_failures}");
            GetTree().Quit(_failures);
        }
    }

    private static ActorClip Create(ActorTimelineEditor editor, string type, Settings settings) =>
        editor.model.create_actor(editor.registry.get_definition(type)!, 0, settings)!;

    private static ActorData Data(ActorTimelineEditor editor, ActorClip clip) => editor.model.actor_for_id(clip.actor_id)!;

    private static ActorRuntime Runtime(ActorTimelineEditor editor, ActorClip clip) => editor._runtime_for_clip(clip.id)!;

    private async Task Seek(ActorTimelineEditor editor, double time)
    {
        editor.canvas!.playhead = time;
        editor._evaluate_runtimes();
        var physics = (KiwiTimelinePhysics)editor.physics;
        ulong deadline = Time.GetTicksMsec() + 20000;
        while (physics.pending && Time.GetTicksMsec() < deadline)
        {
            await Frames(1);
            editor._evaluate_runtimes();
        }
        if (physics.pending) throw new TimeoutException("Fog timeline did not finish replaying.");
    }

    private async Task Ground(ActorTimelineEditor editor)
    {
        ActorData Collider(Vector3 position, Vector3 size)
        {
            var clip = Create(editor, "basic_shape", new Settings { [new StringName("position")] = position, [new StringName("box_size")] = size });
            clip.start_time = 0;
            clip.duration = 5;
            clip.layer = editor.model.clips.Count - 1;
            var actor = Data(editor, clip);
            actor.values[new StringName("physics")] = new Settings { ["enabled"] = true, ["body_mode"] = 1 };
            return actor;
        }
        Collider(new Vector3(0, -.1f, 0), new Vector3(8, .2f, 8));
        var hill = Collider(new Vector3(1, 1, 0), new Vector3(2, 2, 6));
        var field = editor.registry.get_object_definition("fog_field")!.create_object();
        field.values.Merge(new Settings
        {
            [new StringName("mode")] = 8, [new StringName("cloud_type")] = 4, [new StringName("cloud_follow_ground")] = true,
            [new StringName("cloud_ground_falloff")] = .5, [new StringName("cloud_coverage")] = 1.0
        }, true);
        var reference = ActorObjectReference.from_object(field);
        var fog = Create(editor, "fog_volume", new Settings
        {
            [new StringName("position")] = new Vector3(0, 2, 0), [new StringName("volume_size")] = new Vector3(6, 6, 6),
            [new StringName("shape")] = 3, [new StringName("field")] = reference
        });
        fog.start_time = 0;
        fog.duration = 5;
        fog.layer = editor.model.clips.Count - 1;
        editor.model.EmitSignal("changed");
        await Seek(editor, 0);
        var content = Runtime(editor, fog).Get("content").As<FogVolume>();
        var settings = ActorAnimation.resolve_reference(reference)!.values;
        Settings Sample() => FogGroundSampler.prepare(editor.physics, content.GlobalTransform, content.Size, settings);
        var map = Sample();
        Check(map.TryGetValue("image", out var source) && source.AsGodotObject() is Image && map["hits"].AsInt32() > 0,
            "Ground mist samples real collision surfaces");
        if (source.AsGodotObject() is not Image image) return;
        var valley = new Vector3(.2f, .5f, .5f);
        var peak = new Vector3(.65f, .5f, .5f);
        double low = FogGroundSampler.sample_height(image, valley);
        double high = FogGroundSampler.sample_height(image, peak);
        Check(high > low + 1.5, "Fog follows raised terrain and valleys");
        var repeated = Sample();
        Check(repeated["texture"].AsGodotObject() == map["texture"].AsGodotObject(), "Unchanged surfaces reuse the bounded height texture");
        await Frames(3);
        if (FogEnvironmentCoordinator.SupportsRendering)
            Check(content.Material is ShaderMaterial program && program.GetShaderParameter("scene_ground").AsBool(),
                "Native fog shader receives the terrain height field");
        else
            Check(content.Material == null, "Compatibility keeps ground simulation available without allocating unsupported fog shaders");
        long previous = map["key"].AsInt64();
        hill.values[new StringName("position")] = new Vector3(1, 2, 0);
        editor.model.EmitSignal("changed");
        await Seek(editor, 0);
        map = Sample();
        Check(map["key"].AsInt64() != previous && FogGroundSampler.sample_height(map["image"].As<Image>(), peak) > high + .8,
            "Moving a collider invalidates the field and updates the mist");
        if (FogEnvironmentCoordinator.SupportsRendering)
        {
            // Two layers independently select real collision receiver groups.
            hill.values[new StringName("physics")] = new Settings { ["enabled"] = true, ["body_mode"] = 1, ["layer"] = 2 };
            settings["cloud_ground_mask"] = 1;
            using var layer = FogField.definition().create_object();
            layer.values.Merge(settings.Duplicate(true), true);
            layer.set_value("cloud_ground_mask", 2);
            using var appearance = FogAppearance.definition().create_object();
            appearance.set_value("layer_0", ActorObjectReference.from_object(layer));
            Data(editor, fog).set_value("appearance", ActorObjectReference.from_object(appearance));
            editor.model.EmitSignal("changed");
            ((KiwiTimelinePhysics)editor.physics).mark_dirty();
            await Seek(editor, 0);
            await Frames(3);
            content = Runtime(editor, fog).Get("content").As<FogVolume>();
            var program = (ShaderMaterial)content.Material;
            using var groundImages = content.GetMeta("kiwi_fog_ground_images", new Godot.Collections.Array()).AsGodotArray();
            var flags = program.GetShaderParameter("scene_ground_flags").AsFloat32Array();
            Check(flags.Length == 5 && flags[0] == 1 && flags[1] == 1 &&
                program.GetShaderParameter("scene_ground_height").As<Texture2D>().GetWidth() == 80,
                "Multiple mist layers share a bounded height atlas without sharing their collision masks");
            Check(groundImages.Count == 5 && groundImages[0].AsGodotObject() is Image lower &&
                groundImages[1].AsGodotObject() is Image upper &&
                FogGroundSampler.sample_height(upper,peak) > FogGroundSampler.sample_height(lower,peak)+2,
                "The terrain atlas retains the independent floor and elevated receiver heights");
        }
    }

    private async Task SettingsPanel(Node main, ActorSceneTabs tabs, ActorTimelineEditor editor, Project project, string folder)
    {
        var button = main.GetNode<Button>("MainUI/ColorRect/VBoxContainer/HBoxContainer/EditorButton");
        button.EmitSignal(BaseButton.SignalName.Pressed);
        await Frames(2);
        Check(button.GetNodeOrNull<Window>("FogRenderingSettings")?.Visible == true, "Editor opens the compact volumetric render settings");
        try
        {
            FogRenderSettings.edit(tabs, new Settings { ["size"] = 192, ["depth"] = 96, ["filter"] = true });
            Check(project.fog_rendering["size"].AsInt32() == 192, "Detailed quality sets real froxel dimensions");
            editor.model.undo();
            Check(project.fog_rendering.Count == 0, "Undo restores the previous project quality");
            editor.model.redo();
            Check(project.fog_rendering["depth"].AsInt32() == 96, "Redo restores authored depth");
            using var loaded = ResourceLoader.Load<Project>(project.ResourcePath, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(loaded.fog_rendering.RecursiveEqual(project.fog_rendering), "Project quality persists on disk");

            var light = Create(editor, "light_3d", new Settings
            {
                [new StringName("light_type")] = 2, [new StringName("energy")] = 8.0, [new StringName("volumetric_fog_energy")] = 0.0
            });
            var actor = Data(editor, light);
            string[] path = { "volumetric_fog_energy" };
            editor.model.playhead_time = 0;
            editor.model.add_keyframe(actor, path, "Fog light energy", 0.0);
            editor.model.playhead_time = 1;
            editor.model.add_keyframe(actor, path, "Fog light energy", 2.0);
            await Seek(editor, .5);
            await Frames(3);
            var spot = Runtime(editor, light).Get("content").AsGodotObject() as SpotLight3D;
            Check(spot != null && Mathf.IsEqualApprox(spot.LightVolumetricFogEnergy, 1) && spot.LightEnergy == 8,
                "Keyframes animate volumetric energy independently of surface energy");

            var environment = editor.registry.get_object_definition("environment")!.create_object();
            environment.values[new StringName("volumetric_fog_temporal_reprojection_enabled")] = false;
            environment.values[new StringName("volumetric_fog_temporal_reprojection_amount")] = .65;
            environment.values[new StringName("volumetric_fog_ambient_inject")] = .25;
            var world = Create(editor, "world_environment", new Settings
            {
                [new StringName("environment")] = ActorObjectReference.from_object(environment)
            });
            world.start_time = 0;
            world.layer = 2;
            editor.model.EmitSignal("changed");
            editor._evaluate_runtimes();
            await Frames(2);
            var runtime = (BasicActorRuntime)Runtime(editor, world);
            var settings = runtime._world_environment_resource!;
            Check(!settings.VolumetricFogTemporalReprojectionEnabled &&
                Mathf.IsEqualApprox(settings.VolumetricFogTemporalReprojectionAmount, .65f) &&
                Mathf.IsEqualApprox(settings.VolumetricFogAmbientInject, .25f), "World Environment applies temporal and ambient controls");
            string scenePath = folder.PathJoin("Lighting.tres");
            var saved = ResourceSaver.Save(editor.capture_scene_data(), scenePath);
            using var reopened = ResourceLoader.Load<ActorSceneData>(scenePath, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved == Error.Ok && reopened.actors.Any(item => item.type_id == new StringName("light_3d") &&
                item.animation_track(path) != null), "Scene serialization preserves volumetric light animation");
        }
        finally
        {
            FogRenderSettings.apply(new Settings());
        }
    }

    private async Task SceneVideo(ActorTimelineEditor editor, string folder)
    {
        var appearance = FogAppearance.definition().create_object();
        appearance.values[new StringName("emission")] = Colors.Red;
        appearance.values[new StringName("color")] = Colors.Red;
        var actor = Data(editor, Create(editor, "global_fog", new Settings
        {
            [new StringName("appearance")] = ActorObjectReference.from_object(appearance), [new StringName("density")] = .5
        }));
        foreach (string key in new[] { "color", "emission" })
        {
            string[] property = { "appearance", key };
            editor.model.playhead_time = 0;
            editor.model.add_keyframe(actor, property, "Fog " + key, Colors.Red);
            editor.model.playhead_time = 1.0 / 6;
            editor.model.add_keyframe(actor, property, "Fog " + key, Colors.Blue);
        }
        editor.set_video_duration(.25);
        var frames = new List<Color>(3);
        var viewport = editor.runtime_holder!.GetViewport();
        var progress = Callable.From<long, long, string>((frame, total, stage) =>
        {
            if (stage != "Rendering") return;
            using var image = viewport.GetTexture().GetImage();
            frames.Add(image.GetPixel(96, 54));
        });
        string path = folder.PathJoin("fog-validation.mp4");
        try
        {
            Variant result = ActorSceneExporter.render(editor, path, 192, 108, 12, progress);
            if (result.VariantType == Variant.Type.Signal)
            {
                var signal = result.AsSignal();
                result = (await ToSignal(signal.Owner, signal.Name))[0];
            }
            Check(result.AsString().Length == 0 && FileAccess.FileExists(path), "Native fog renders and encodes a local test clip");
            Check(frames.Count == 3 && frames[0].R > frames[0].B + .1f, "The first captured frame includes active fog");
            Check(frames.Count == 3 && frames[^1].B > frames[^1].R + .1f, "Nested fog appearance keyframes affect the final frame");
            var info = ActorVideo.info(path);
            Check(info.TryGetValue("duration", out var duration) && Math.Abs(duration.AsDouble() - .25) < .05,
                "The test clip preserves the chosen duration");
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
        }
    }

    private async Task LightingVideo(ActorTimelineEditor editor, string folder)
    {
        var viewport = editor.runtime_holder!.GetViewport();
        var camera = viewport.GetCamera3D()!;
        camera.GlobalPosition = new Vector3(7, 3, 7);
        camera.LookAt(new Vector3(0, 1, -2));
        var world = viewport.FindWorld3D().Environment;
        world.BackgroundMode = Godot.Environment.BGMode.Color;
        world.BackgroundColor = Colors.Black;
        world.AmbientLightSource = Godot.Environment.AmbientSource.Color;
        world.AmbientLightColor = Colors.Black;
        world.AmbientLightEnergy = 0;
        world.VolumetricFogDensity = 0;
        world.VolumetricFogTemporalReprojectionEnabled = false;
        var fog = Create(editor, "fog_volume", new Settings
        {
            [new StringName("position")] = new Vector3(0, 1, -2), [new StringName("volume_size")] = new Vector3(12, 8, 16),
            [new StringName("density")] = .06
        });
        fog.layer = 0;
        fog.start_time = 0;
        var light = Create(editor, "light_3d", new Settings
        {
            [new StringName("light_type")] = 2, [new StringName("position")] = new Vector3(0, 2, 3),
            [new StringName("rotation")] = new Vector3(-8, 0, 0), [new StringName("energy")] = 8.0,
            [new StringName("volumetric_fog_energy")] = 2.0, [new StringName("range")] = 16.0,
            [new StringName("spot_angle")] = 30.0, [new StringName("shadows")] = true
        });
        light.layer = 1;
        light.start_time = 0;
        var wall = Create(editor, "basic_shape", new Settings
        {
            [new StringName("position")] = new Vector3(0, 2, 0), [new StringName("scale")] = new Vector3(1.8f, 4, .2f)
        });
        wall.layer = 2;
        wall.start_time = 0;
        void Keyframes(ActorClip clip, string property, Variant start, Variant end)
        {
            string[] path = { property };
            var model = editor.model;
            model.playhead_time = 0;
            model.add_keyframe(Data(editor, clip), path, "Lighting animation", start);
            model.playhead_time = 5.0 / 24;
            model.add_keyframe(Data(editor, clip), path, "Lighting animation", end);
        }
        Keyframes(light, "color", Colors.Red, Colors.Blue);
        Keyframes(light, "position", new Vector3(0, 2, 3), new Vector3(.5f, 2, 3));
        Keyframes(wall, "position", new Vector3(0, 2, 0), new Vector3(3, 2, 0));
        editor.model.EmitSignal("changed");
        editor.set_video_duration(.25);
        async Task<List<Color>> Render(int fps)
        {
            var samples = new List<Color>(6);
            string path = folder.PathJoin($"lighting-{fps}.mp4");
            var progress = Callable.From<long, long, string>((frame, total, stage) =>
            {
                if (stage != "Rendering" || fps != 24 && (frame - 1) % 2 != 0) return;
                using var image = viewport.GetTexture().GetImage();
                samples.Add(image.GetPixel(96, 54));
            });
            try
            {
                Variant result = ActorSceneExporter.render(editor, path, 192, 108, fps, progress);
                if (result.VariantType == Variant.Type.Signal)
                {
                    var signal = result.AsSignal();
                    result = (await ToSignal(signal.Owner, signal.Name))[0];
                }
                string error = result.AsString();
                Check(error.Length == 0 && FileAccess.FileExists(path), $"Animated lighting encodes at {fps} FPS {error}");
                return samples;
            }
            finally
            {
                DirAccess.RemoveAbsolute(path);
            }
        }
        var first = await Render(24);
        var second = await Render(48);
        Check(first.Count == 6 && first[0].R > first[0].B + .02f && first[^1].B > first[^1].R + .02f,
            "Captured lighting colors follow authored scene times");
        Check(first.Count == second.Count && first.Zip(second).All(pair =>
            Math.Abs(pair.First.R - pair.Second.R) < .04f && Math.Abs(pair.First.G - pair.Second.G) < .04f &&
            Math.Abs(pair.First.B - pair.Second.B) < .04f), "Matching times render consistently at both frame rates");
    }
}
