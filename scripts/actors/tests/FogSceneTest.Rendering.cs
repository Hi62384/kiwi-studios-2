using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class FogSceneTest
{
    private async Task TransportVideo(ActorTimelineEditor editor, string directory, bool bakedCloud = false)
    {
        var viewport = editor.runtime_holder!.GetViewport();
        viewport.GetCamera3D().GlobalTransform = Transform3D.Identity;
        var environment = viewport.FindWorld3D().Environment;
        environment.BackgroundMode = Godot.Environment.BGMode.Color;
        environment.BackgroundColor = Colors.White;
        environment.AmbientLightEnergy = 0;
        environment.VolumetricFogDensity = 0;
        environment.VolumetricFogTemporalReprojectionEnabled = false;
        var emitter = editor.registry.get_object_definition("fog_emitter")!.create_object();
        emitter.set_value("mode", 1);
        emitter.set_value("shape", 1);
        emitter.set_value("size", Vector3.One * 1.4f);
        emitter.set_value("position", new Vector3(-0.6f, 0, 0));
        emitter.set_value("burst", 3.0);
        emitter.set_value("velocity", Vector3.Right * 2);
        var appearance = editor.registry.get_object_definition("fog_appearance")!.create_object();
        appearance.set_value("scattering", 0.0);
        var clip = Create(editor, "fog_volume", new Settings {
            [new StringName("position")] = new Vector3(0, 0, -5), [new StringName("shape")] = 3, [new StringName("volume_size")] = new Vector3(6, 4, 4),
            [new StringName("density")] = 0.6, [new StringName("appearance")] = ActorObjectReference.from_object(appearance),
            [new StringName("fog_motion_mode")] = 2, [new StringName("fog_initial")] = 1,
            [new StringName("fog_wind")] = Vector3.Right * 2, [new StringName("fog_obstacles")] = false,
            [new StringName("fog_velocity_damping")] = 0.0, [new StringName("fog_source_0")] = ActorObjectReference.from_object(emitter)
        });
        clip.start_time = 0;
        clip.layer = 0;
        if (bakedCloud)
        {
            using var preset = FogCloudPresets.configuration(1);
            var actor = Data(editor, clip);
            var field = ActorAnimation.resolve_reference(preset["field"].As<ActorObjectReference>())!;
            field.set_value("resolution", 0);
            actor.set_value("field", preset["field"]);
            actor.set_value("fog_initial", 0);
            actor.set_value("fog_source_0", default(Variant));
            actor.set_value("fog_boundaries", 1);
            actor.set_value("fog_pressure_iterations", 0);
            actor.set_value("fog_quality", 2);
            clip.duration = 2;
            editor.model.EmitSignal(ActorTimeline.SignalName.changed);
            var physics = (KiwiTimelinePhysics)editor.physics;
            physics.mark_dirty();
            await Seek(editor, 1.0 / 6);
            var live = physics.display_states[clip.actor_id].AsGodotDictionary()["fog_density"].AsFloat32Array();
            var bake = physics.bake_group(editor, 0, .2, 30);
            if (bake.VariantType == Variant.Type.Signal)
            {
                var signal = bake.AsSignal();
                bake = (await ToSignal(signal.Owner, signal.Name))[0];
            }
            await Seek(editor, 1.0 / 6);
            Check(bake.AsString().Length == 0 && live.Any(v => v > 0) &&
                live.SequenceEqual(physics.display_states[clip.actor_id].AsGodotDictionary()["fog_density"].AsFloat32Array()),
                "Transported cloud source bakes to the same concentration as the live solver");
            var signature = KiwiPhysicsSettings.fingerprint(editor.model);
            var cache = KiwiPhysicsSettings.authored(actor)["bake"].AsGodotDictionary()["cache"].AsGodotObject();
            appearance.set_value("render_style", 1);
            appearance.set_value("color", new Color(.15f, .35f, .75f));
            editor.model.EmitSignal(ActorTimeline.SignalName.changed);
            await Seek(editor, 1.0 / 6);
            Check(KiwiPhysicsSettings.fingerprint(editor.model) == signature &&
                cache is KiwiPhysicsBakeCache &&
                KiwiPhysicsSettings.authored(actor)["bake"].AsGodotDictionary()["cache"].AsGodotObject() == cache &&
                live.SequenceEqual(physics.display_states[clip.actor_id].AsGodotDictionary()["fog_density"].AsFloat32Array()),
                "Cloud appearance changes keep the same baked physical concentration and cache");
        }
        editor.model.EmitSignal(ActorTimeline.SignalName.changed);
        editor.set_video_duration(0.2);
        var samples = new List<List<(byte[] Pixels, float[] Density)>>();
        foreach (int fps in new[] { 24, 30, 60 })
        {
            var frames = new List<(byte[] Pixels, float[] Density)>();
            string path = directory.PathJoin($"test-fog-motion-{fps}.mp4");
            var progress = Callable.From<int, int, string>((frame, _, stage) =>
            {
                if (stage != "Rendering" || (frame != 1 && frame - 1 != fps / 6)) return;
                using var image = viewport.GetTexture().GetImage();
                image.Convert(Image.Format.Rgba8);
                image.SavePng($"user://fog_motion_video_{fps}_{frame}.png");
                var state = ((KiwiTimelinePhysics)editor.physics).display_states[clip.actor_id].AsGodotDictionary();
                frames.Add((image.GetData(), state["fog_density"].AsFloat32Array()));
            });
            try
            {
                var result = ActorSceneExporter.render(editor, path, 192, 108, fps, progress);
                if (result.VariantType == Variant.Type.Signal)
                {
                    var signal = result.AsSignal();
                    result = (await ToSignal(signal.Owner, signal.Name))[0];
                }
                Check(result.AsString().Length == 0 && FileAccess.FileExists(path), $"Synthetic fog scene frames encode at {fps} FPS");
            }
            finally { DirAccess.RemoveAbsolute(path); }
            samples.Add(frames);
        }
        bool matching = samples.All(run => run.Count == 2);
        bool compatibleImages = matching;
        int maximum = 0;
        long total = 0, count = 0;
        if (matching)
        {
            foreach (var run in samples.Skip(1))
                for (int index = 0; index < 2; index++)
                {
                    var expected = samples[0][index];
                    var actual = run[index];
                    matching &= actual.Density.SequenceEqual(expected.Density);
                    compatibleImages &= actual.Pixels.Length == expected.Pixels.Length;
                    for (int pixel = 0; pixel < Math.Min(actual.Pixels.Length, expected.Pixels.Length); pixel++)
                    {
                        int delta = Math.Abs(actual.Pixels[pixel] - expected.Pixels[pixel]);
                        maximum = Math.Max(maximum, delta);
                        total += delta;
                        count++;
                    }
                }
        }
        Check(matching, "Shared scene timestamps reproduce transported density at all three output frame rates");
        Check(compatibleImages && count > 0 && maximum <= 10 && (double)total / count < 1,
            $"Volumetric pixels remain consistent across output frame rates (maximum {maximum})");
        Check(samples[0].Count == 2 && !samples[0][0].Pixels.SequenceEqual(samples[0][1].Pixels), "Captured pixels show evolving fog");
    }

    private async Task<Image> CaptureFog(SubViewport view, int wait = 6)
    {
        await Frames(wait);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        return view.GetTexture().GetImage();
    }

    private static double PixelDifference(Image a, Image b)
    {
        double difference = 0;
        for (int y = 0; y < a.GetHeight(); y += 3)
            for (int x = 0; x < a.GetWidth(); x += 3)
            {
                Color first = a.GetPixel(x, y);
                Color second = b.GetPixel(x, y);
                difference += Math.Abs(first.R - second.R) + Math.Abs(first.G - second.G) + Math.Abs(first.B - second.B);
            }
        return difference;
    }

    private async Task RenderClouds()
    {
        RenderingServer.EnvironmentSetVolumetricFogVolumeSize(192, 96);
        using var registry = new ActorRegistry();
        BasicActors.register_all(registry);
        var view = new SubViewport { OwnWorld3D = true, Size = new Vector2I(384, 256), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(view);
        var environment = new Godot.Environment {
            BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color(0.08f, 0.14f, 0.25f),
            VolumetricFogDensity = 0, VolumetricFogTemporalReprojectionEnabled = false, VolumetricFogLength = 30,
            AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = Colors.White, AmbientLightEnergy = 0.5f
        };
        view.FindWorld3D().Environment = environment;
        var camera = new Camera3D { Current = true };
        view.AddChild(camera);
        var sun = new DirectionalLight3D { RotationDegrees = new Vector3(-50, -25, 0), LightEnergy = 3 };
        view.AddChild(sun);
        using var config = FogCloudPresets.configuration(0);
        using var fieldKey = new StringName("field");
        using var appearanceKey = new StringName("appearance");
        var field = ActorAnimation.resolve_reference(config[fieldKey].As<ActorObjectReference>())!;
        field.set_value("resolution", 1);
        var appearance = ActorAnimation.resolve_reference(config[appearanceKey].As<ActorObjectReference>())!;
        var definition = registry.get_definition("fog_volume")!;
        using var actor = definition.create_actor(new Settings {
            [new StringName("position")] = new Vector3(0, 0, -7), [new StringName("shape")] = 3, [new StringName("volume_size")] = new Vector3(8, 5, 5)
        });
        actor.values.Merge(config, true);
        var runtime = (BasicActorRuntime)definition.create_runtime(actor)!;
        view.AddChild(runtime);
        runtime.evaluate_transform(actor.values);
        runtime.set_active(true);
        void Refresh() => runtime.evaluate(0, actor.values);
        Refresh();
        try
        {
            using var real = await CaptureFog(view);
            var material = (ShaderMaterial)((FogVolume)runtime.content!).Material;
            var texture = material.GetShaderParameter("field_0").As<Texture3D>();
            long builds = FogField.build_count();
            Check(material.GetShaderParameter("cloud_lod").AsBool() &&
                material.GetShaderParameter("cloud_low").As<Texture3D>().GetWidth() == 16 && texture.GetWidth() == 32,
                "Distance LOD uses a lower resolution field with the authored source intact");
            appearance.set_value("render_style", 1);
            appearance.set_value("shadow_tint", new Color(0.1f, 0.25f, 0.6f));
            Refresh();
            using var cartoon = await CaptureFog(view);
            Check(PixelDifference(real, cartoon) > 1 && material.GetShaderParameter("field_0").As<Texture3D>() == texture &&
                FogField.build_count() == builds, "Stylized illumination changes pixels while reusing the density texture");
            appearance.set_value("render_style", 0);
            Refresh();
            camera.Position = new Vector3(2, 0, 0);
            camera.LookAt(new Vector3(0, 0, -7));
            using var angle = await CaptureFog(view);
            Check(PixelDifference(real, angle) > 10, "Camera movement shows true cloud parallax");
            camera.Position = new Vector3(0, 0, -7);
            camera.Rotation = Vector3.Zero;
            using var inside = await CaptureFog(view);
            Check(PixelDifference(real, inside) > 10, "A camera can enter the volume");
            camera.Position = Vector3.Zero;
            sun.LightColor = new Color(1, 0.15f, 0.03f);
            Refresh();
            using var sunset = await CaptureFog(view);
            Check(PixelDifference(real, sunset) > 2, "Volume responds to directional light color");
            field.set_value("cloud_type", 1);
            Refresh();
            using var stratus = await CaptureFog(view);
            Check(PixelDifference(real, stratus) > 10, "Stratus and cumulus render distinct volumes");
            field.set_value("cloud_type", 0);
            sun.LightColor = Colors.White;
            async Task<double> SilverLining(float angle)
            {
                sun.RotationDegrees = new Vector3(0, angle, 0);
                appearance.set_value("silver_lining", 0.0);
                Refresh();
                using var plain = await CaptureFog(view);
                appearance.set_value("silver_lining", 4.0);
                Refresh();
                using var edge = await CaptureFog(view);
                return PixelDifference(plain, edge);
            }
            double behind = await SilverLining(180);
            double ahead = await SilverLining(0);
            Check(behind > 2 && ahead < behind * 0.2, "Silver lining responds to backlight alignment");
            real.SavePng("user://cloud_cumulus.png");
            cartoon.SavePng("user://cloud_cartoon.png");
            stratus.SavePng("user://cloud_stratus.png");
        }
        finally
        {
            view.QueueFree();
            await Frames(2);
        }
    }
}
