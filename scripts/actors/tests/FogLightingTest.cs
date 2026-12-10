using System;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class FogLightingTest : Node
{
    [Export(PropertyHint.Enum, "Lighting and Shadows,Exclusions,Window Shafts,Performance,Cloud Shadows")] public int Suite { get; set; }
    private int _checks;
    private int _failures;
    private ActorRegistry _registry = null!;
    private SubViewport _view = null!;
    private Camera3D _camera = null!;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async void Run()
    {
        using var registry = new ActorRegistry();
        _registry = registry;
        try
        {
            if (DisplayServer.GetName() == "headless") throw new InvalidOperationException("This fixture requires Forward+ rendering.");
            BasicActors.register_all(registry);
            switch (Suite)
            {
                case 0: await Lighting(); break;
                case 1: await Exclusions(); break;
                case 2: await WindowShafts(); break;
                case 3: await Performance(); break;
                case 4: await CloudShadow(); break;
                default: throw new InvalidOperationException("Unknown fog fixture.");
            }
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            _view?.QueueFree();
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        }
        GD.Print($"FOG_LIGHTING suite={Suite} checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private Godot.Environment Setup(Vector2I size, Color background, double length, Vector3 eye, Vector3? target = null, int atlas = 0)
    {
        _view = new SubViewport
        {
            OwnWorld3D = true, Size = size, RenderTargetUpdateMode = SubViewport.UpdateMode.Always, PositionalShadowAtlasSize = atlas
        };
        AddChild(_view);
        var environment = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = background,
            AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = Colors.Black, AmbientLightEnergy = 0,
            VolumetricFogDensity = 0, VolumetricFogGIInject = 0, VolumetricFogTemporalReprojectionEnabled = false, VolumetricFogLength = (float)length
        };
        _view.FindWorld3D().Environment = environment;
        _camera = new Camera3D { Position = eye, Current = true };
        _view.AddChild(_camera);
        if (target is Vector3 point) _camera.LookAt(point);
        return environment;
    }

    private ActorRuntime Actor(string type, Settings values)
    {
        var definition = _registry.get_definition(type)!;
        var actor = definition.create_actor(values);
        var runtime = definition.create_runtime(actor)!;
        _view.AddChild(runtime);
        runtime.evaluate_transform(actor.values);
        runtime.set_active(true);
        runtime.evaluate(0, actor.values);
        return runtime;
    }

    private static T Content<T>(ActorRuntime runtime) where T : Node3D => (T)runtime.Get("content").As<Node3D>();
    private static Settings Values(ActorRuntime runtime) => runtime.actor!.values;

    private static void Edit(ActorRuntime runtime, string key, Variant value)
    {
        Values(runtime)[new StringName(key)] = value;
        runtime.evaluate(0, Values(runtime));
    }

    private async Task<Image> Capture()
    {
        for (int frame = 0; frame < 7; frame++)
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        return _view.GetTexture().GetImage();
    }

    private static float Brightness(Image image, Vector2I point, int radius = 3)
    {
        float total = 0;
        int count = 0;
        for (int y = Math.Max(0, point.Y - radius); y < Math.Min(image.GetHeight(), point.Y + radius + 1); y++)
        for (int x = Math.Max(0, point.X - radius); x < Math.Min(image.GetWidth(), point.X + radius + 1); x++)
        {
            var color = image.GetPixel(x, y);
            total += (color.R + color.G + color.B) / 3;
            count++;
        }
        return total / Math.Max(count, 1);
    }

    private static float Difference(Image first, Image second)
    {
        float total = 0;
        for (int y = 0; y < first.GetHeight(); y += 4)
        for (int x = 0; x < first.GetWidth(); x += 4)
        {
            var channels = first.GetPixel(x, y) - second.GetPixel(x, y);
            total += Math.Abs(channels.R) + Math.Abs(channels.G) + Math.Abs(channels.B);
        }
        return total;
    }

    private Vector2I Pixel(Vector3 point) => (Vector2I)_camera.UnprojectPosition(point);

    private ActorRuntime Fog(Vector3 position, Vector3 size, double density) => Actor("fog_volume", new Settings
    {
        [new StringName("position")] = position, [new StringName("volume_size")] = size, [new StringName("density")] = density
    });

    private ActorRuntime Block(Vector3 position, Vector3 scale) => Actor("basic_shape", new Settings
    {
        [new StringName("position")] = position, [new StringName("scale")] = scale
    });

    private async Task Lighting()
    {
        Setup(new Vector2I(512, 384), Colors.Black, 30, new Vector3(7, 3, 7), new Vector3(0, 1, -2), 2048);
        Fog(new Vector3(0, 1, -2), new Vector3(12, 8, 16), .06);
        var light = Actor("light_3d", new Settings
        {
            [new StringName("light_type")] = 2, [new StringName("position")] = new Vector3(0, 2, 3), [new StringName("energy")] = 8.0,
            [new StringName("volumetric_fog_energy")] = 2.0, [new StringName("range")] = 16.0, [new StringName("spot_angle")] = 25.0,
            [new StringName("shadows")] = false
        });
        var spot = Content<SpotLight3D>(light);
        spot.LookAt(new Vector3(0, 1, -4));
        using var lit = await Capture();
        Edit(light, "volumetric_fog_energy", 0.0);
        using var unlit = await Capture();
        var probe = Pixel(new Vector3(0, 1.3f, -2));
        float on = Brightness(lit, probe);
        float off = Brightness(unlit, probe);
        Check(on > off + .03 && spot.LightEnergy == 8, "Spotlights illuminate fog independently of surface energy");
        Edit(light, "volumetric_fog_energy", 2.0);
        spot.LookAt(new Vector3(0, 1, -4));
        using var restored = await Capture();
        Check(Brightness(restored, probe) > off + .03, "Restoring volumetric energy restores the spotlight shaft");

        var wall = Block(new Vector3(0, 2, 0), new Vector3(1.8f, 4, .2f));
        using var noShadow = await Capture();
        Edit(light, "shadows", true);
        using var shadow = await Capture();
        var behind = Pixel(new Vector3(0, 1.1f, -3));
        float before = Brightness(noShadow, behind, 6);
        float after = Brightness(shadow, behind, 6);
        Check(before > after + .015, "A native shadow map darkens the fog behind a wall");
        Values(wall)[new StringName("position")] = new Vector3(4, 2, 0);
        wall.evaluate_transform(Values(wall));
        using var moved = await Capture();
        Check(Brightness(moved, behind, 6) > after + .015, "Moving the caster updates the fog shadow");
        Values(light)[new StringName("shadow_casting")] = 0;
        Values(light)[new StringName("shadows")] = false;
        Edit(light, "spot_angle", 10.0);
        using var narrow = await Capture();
        Edit(light, "spot_angle", 45.0);
        using var wide = await Capture();
        Check(Difference(wide, narrow) > 100, "Spot angle changes the rendered fog cone");

        light.set_active(false);
        wall.set_active(false);
        var omni = Actor("light_3d", new Settings
        {
            [new StringName("light_type")] = 1, [new StringName("position")] = new Vector3(0, 1, -2), [new StringName("color")] = Colors.Blue,
            [new StringName("energy")] = 5.0, [new StringName("volumetric_fog_energy")] = 2.0, [new StringName("range")] = 6.0,
            [new StringName("shadows")] = false
        });
        using var blue = await Capture();
        var center = blue.GetPixelv(probe);
        Check(center.B > center.R + .03, "Omni light contributes its own color to fog");
        omni.set_active(false);
        var sun = Actor("directional_light", new Settings
        {
            [new StringName("energy")] = 1.0, [new StringName("volumetric_fog_energy")] = 1.0, [new StringName("color")] = Colors.Red,
            [new StringName("shadows")] = false
        });
        using var sunlight = await Capture();
        center = sunlight.GetPixelv(probe);
        Check(center.R > center.B + .03, "Directional light contributes its own color to fog");
        sun.set_active(false);
        omni.set_active(true);
        light.set_active(true);
        Edit(light, "color", Colors.Red);
        using var mixed = await Capture();
        var mixture = mixed.GetPixelv(probe);
        Check(mixture.R > .03 && mixture.B > .03, "Independent lights contribute to the same fog volume");
        omni.set_active(false);
        using var red = await Capture();
        var redOnly = red.GetPixelv(probe);
        Check(mixture.B > redOnly.B + .03 && redOnly.R > .03, "Disabling one light preserves the other's contribution");
        omni.set_active(true);
        Fog(new Vector3(2, 1, -3), new Vector3(4, 4, 6), .15);
        using var overlap = await Capture();
        Check(Difference(mixed, overlap) > 20, "Overlapping fog volumes use native light composition");

        wall.set_active(true);
        Values(wall)[new StringName("position")] = new Vector3(3, 2, 2);
        Values(wall)[new StringName("scale")] = new Vector3(2, 2, 2);
        wall.evaluate_transform(Values(wall));
        Content<MeshInstance3D>(wall).MaterialOverride =
            new StandardMaterial3D { ShadingMode = BaseMaterial3D.ShadingModeEnum.Unshaded, AlbedoColor = Colors.Green };
        using var foreground = await Capture();
        var solid = foreground.GetPixelv(Pixel(new Vector3(3, 2, 2)));
        Check(solid.G > solid.R + .1 && solid.G > solid.B + .1, "Opaque foreground geometry occludes fog using actual scene depth");
        shadow.SavePng("user://fog_light_shadow.png");
        lit.SavePng("user://fog_light_spot.png");
    }

    private async Task Exclusions()
    {
        Setup(new Vector2I(320, 240), Colors.White, 20, Vector3.Zero);
        var appearance = FogAppearance.definition().create_object();
        appearance.values[new StringName("scattering")] = 0.0;
        var fog = Actor("fog_volume", new Settings
        {
            [new StringName("position")] = new Vector3(0, 0, -4), [new StringName("volume_size")] = new Vector3(4, 4, 4),
            [new StringName("density")] = .5, [new StringName("appearance")] = ActorObjectReference.from_object(appearance)
        });
        using var full = await Capture();
        var field = FogField.definition().create_object();
        field.values[new StringName("mode")] = 6;
        field.values[new StringName("shape")] = 1;
        field.values[new StringName("shape_size")] = Vector3.One * .8f;
        field.values[new StringName("invert")] = true;
        Edit(fog, "field", ActorObjectReference.from_object(field));
        using var excluded = await Capture();
        var point = new Vector2I(160, 120);
        Check(Brightness(excluded, point) > Brightness(full, point) + .05, "Primitive mask removes actual rendered density");

        using var mesh = new BoxMesh();
        const string path = "user://fog-exclusion-box.tres";
        try
        {
            var saved = ResourceSaver.Save(mesh, path);
            int before = GD.Hash(mesh.SurfaceGetArrays(0));
            field.values[new StringName("mode")] = 7;
            field.values[new StringName("boundary_mesh")] = path;
            field.values[new StringName("combine")] = 4;
            field.values[new StringName("invert")] = false;
            fog.evaluate(0, Values(fog));
            using var meshHole = await Capture();
            Check(saved == Error.Ok && Brightness(meshHole, point) > .9 && GD.Hash(mesh.SurfaceGetArrays(0)) == before,
                "Closed geometry masks fog while preserving its source mesh");
            var painted = FogField.definition().create_object();
            painted.values[new StringName("mode")] = 5;
            painted.values[new StringName("combine")] = 4;
            painted.values[new StringName("paint")] = FogField.paint_dab(new Settings(), new Vector3I(16, 16, 16), 15, 1, 0, 2);
            Edit(fog, "field", ActorObjectReference.from_object(painted));
            using var paintHole = await Capture();
            Check(Brightness(paintHole, point) > Brightness(full, point) + .05, "Painted 3D masks remove rendered fog");
            meshHole.SavePng("user://fog_exclusion.png");
            fog.set_active(false);
            await ActorFollowingExclusion(path);
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
        }
    }

    private async Task ActorFollowingExclusion(string meshPath)
    {
        var editor = new ActorTimelineEditor();
        AddChild(editor);
        editor.runtime_holder = new Node3D();
        _view.AddChild(editor.runtime_holder);
        var model = editor.model;
        try
        {
            var targetClip = model.create_actor(editor.registry.get_definition("point_3d")!, 0, new Settings())!;
            var target = model.actor_for_id(targetClip.actor_id)!;
            targetClip.start_time = 0;
            targetClip.duration = 1.5;
            model.playhead_time = 0;
            model.add_keyframe(target, new[] { "position" }, "Mask position", new Vector3(-.65f, 0, -4));
            model.playhead_time = 1;
            model.add_keyframe(target, new[] { "position" }, "Mask position", new Vector3(.65f, 0, -4));
            var definition = editor.registry.get_definition("fog_volume")!;
            var fogClip = model.create_actor(definition, 0, new Settings
            {
                [new StringName("position")] = new Vector3(0, 0, -4), [new StringName("volume_size")] = new Vector3(4, 4, 3),
                [new StringName("density")] = .8, [new StringName("fog_exclusion_shape")] = 6,
                [new StringName("fog_exclusion_size")] = new Vector3(1.2f, 1.5f, 4), [new StringName("fog_exclusion_mesh")] = meshPath
            })!;
            fogClip.start_time = 0;
            fogClip.duration = 3;
            fogClip.layer = 1;
            var data = model.actor_for_id(fogClip.actor_id)!;
            model.edit_property(data, definition, "fog_exclusion_actor", target.id);
            void Seek(double time)
            {
                editor.canvas!.playhead = time;
                editor._evaluate_runtimes();
            }

            var leftPoint = Pixel(new Vector3(-.65f, 0, -4));
            var rightPoint = Pixel(new Vector3(.65f, 0, -4));
            Seek(0);
            using var left = await Capture();
            Seek(1);
            using var right = await Capture();
            Check(Brightness(left, leftPoint) > Brightness(right, leftPoint) + .08f &&
                Brightness(right, rightPoint) > Brightness(left, rightPoint) + .08f,
                "The closed-mesh hole follows keyframed actor motion in actual volumetric pixels");
            Seek(2);
            using var inactive = await Capture();
            Check(Brightness(right, rightPoint) > Brightness(inactive, rightPoint) + .08f, "Fog fills the hole after the source actor clip ends");
            Seek(1);
            model.history.Undo();
            using var undone = await Capture();
            model.history.Redo();
            using var redone = await Capture();
            Check(Brightness(redone, rightPoint) > Brightness(undone, rightPoint) + .08f, "Undo and redo clear and restore the live fog link");
        }
        finally
        {
            editor.physics.dispose();
            model.history.ClearHistory();
            editor.QueueFree();
        }
    }

    private async Task WindowShafts()
    {
        var environment = Setup(new Vector2I(512, 384), Colors.Black, 30, new Vector3(5, 2, 6), new Vector3(0, 1, -3));
        Fog(new Vector3(0, 1, -3), new Vector3(10, 6, 12), .08);
        var sun = Actor("directional_light", new Settings
        {
            [new StringName("energy")] = 2.0, [new StringName("volumetric_fog_energy")] = 2.0, [new StringName("shadows")] = true,
            [new StringName("shadow_max_distance")] = 30.0
        });
        var light = Content<DirectionalLight3D>(sun);
        light.LookAt(light.GlobalPosition + new Vector3(0, -.12f, -1));
        foreach (float x in new[] { -2f, 0f, 2f }) Block(new Vector3(x, 1.5f, 0), new Vector3(.5f, 3, .25f));
        foreach (float y in new[] { 0f, 3f }) Block(new Vector3(0, y, 0), new Vector3(4.5f, .4f, .25f));
        using var open = await Capture();
        var point = Pixel(new Vector3(1, 1.1f, -3));
        var blocker = Block(new Vector3(1, 1.5f, 0), new Vector3(1.5f, 2.6f, .3f));
        using var closed = await Capture();
        float before = Brightness(open, point, 5);
        float after = Brightness(closed, point, 5);
        Check(before > after + .02, "Closing a window darkens the real directional shaft");
        blocker.set_active(false);
        using var restored = await Capture();
        Check(Brightness(restored, point, 5) > after + .02, "Reopening the window restores the native shaft");
        environment.VolumetricFogAnisotropy = .6f;
        using var forward = await Capture();
        environment.VolumetricFogAnisotropy = -.6f;
        using var backward = await Capture();
        Check(Difference(forward, backward) > 100, "Scattering directionality changes the actual shaft illumination");
        _camera.Position = new Vector3(3, 2, 6);
        _camera.LookAt(new Vector3(0, 1, -3));
        using var moved = await Capture();
        Check(Difference(restored, moved) > 100, "Camera movement preserves the three-dimensional shaft parallax");
        open.SavePng("user://fog_window_open.png");
        closed.SavePng("user://fog_window_closed.png");
    }

    private async Task Performance()
    {
        Setup(new Vector2I(512, 384), Colors.Black, 30, new Vector3(6, 3, 7), new Vector3(0, 1, -2));
        var volumes = new ActorRuntime[3];
        for (int index = 0; index < volumes.Length; index++)
        {
            volumes[index] = Fog(new Vector3(index * 2 - 2, 1, -2), new Vector3(8, 6, 12), .04);
            volumes[index].set_active(index == 0);
        }
        var lights = new ActorRuntime[4];
        for (int index = 0; index < lights.Length; index++)
        {
            lights[index] = Actor("light_3d", new Settings
            {
                [new StringName("light_type")] = index % 2 == 0 ? 2 : 1,
                [new StringName("position")] = new Vector3(index * 2 - 3, 2, 2),
                [new StringName("energy")] = 5.0, [new StringName("volumetric_fog_energy")] = 1.0,
                [new StringName("range")] = 12.0, [new StringName("shadows")] = false
            });
            lights[index].set_active(index == 0);
        }
        Block(new Vector3(0, 1, 0), new Vector3(1, 2, .2f));
        bool measurable = RenderingServer.Singleton.HasMethod("viewport_set_measure_render_time");
        var rid = _view.GetViewportRid();
        if (measurable) RenderingServer.Singleton.Call("viewport_set_measure_render_time", rid, true);
        (int Lights, int Shadows, int Volumes, int Size, int Depth)[] scenarios =
        {
            (1, 0, 1, 64, 32), (4, 0, 1, 64, 32), (4, 4, 1, 64, 32), (4, 4, 3, 64, 32), (4, 4, 3, 192, 96)
        };
        try
        {
            foreach (var scenario in scenarios)
            {
                RenderingServer.EnvironmentSetVolumetricFogVolumeSize(scenario.Size, scenario.Depth);
                for (int index = 0; index < lights.Length; index++)
                {
                    lights[index].set_active(index < scenario.Lights);
                    Edit(lights[index], "shadows", index < scenario.Shadows);
                }
                for (int index = 0; index < volumes.Length; index++)
                    volumes[index].set_active(index < scenario.Volumes);
                using var warmed = await Capture();
                var cpu = new double[12];
                var gpu = new double[12];
                var measuredFrames = new double[12];
                for (int i = 0; i < measuredFrames.Length; i++)
                {
                    ulong started = Time.GetTicksUsec();
                    await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
                    measuredFrames[i] = (Time.GetTicksUsec() - started) / 1000.0;
                    if (measurable)
                    {
                        cpu[i] = RenderingServer.Singleton.Call("viewport_get_measured_render_time_cpu", rid).AsDouble();
                        gpu[i] = RenderingServer.Singleton.Call("viewport_get_measured_render_time_gpu", rid).AsDouble();
                    }
                }
                GD.Print($"Fog profile {scenario} frame_ms=[{string.Join(", ", measuredFrames)}]");
                if (measurable) GD.Print($"  render_cpu_ms=[{string.Join(", ", cpu)}] render_gpu_ms=[{string.Join(", ", gpu)}]");
            }
            Check(Mathf.IsEqualApprox(_view.Scaling3DScale, 1), "Shadow refresh restores the authored viewport scale");
        }
        finally
        {
            FogRenderSettings.apply(new Settings());
        }
    }

    private async Task CloudShadow()
    {
        var environment = Setup(new Vector2I(320, 240), new Color(.2f, .2f, .2f), 64, new Vector3(0, 7, 7), Vector3.Zero);
        environment.AmbientLightColor = Colors.White;
        environment.AmbientLightEnergy = 1;
        _view.AddChild(new MeshInstance3D
        {
            Mesh = new PlaneMesh { Size = Vector2.One * 20 },
            MaterialOverride = new StandardMaterial3D { AlbedoColor = Colors.White }
        });
        var sun = new DirectionalLight3D { RotationDegrees = new Vector3(-90, 0, 0) };
        _view.AddChild(sun);
        var appearance = FogAppearance.definition().create_object();
        appearance.values[new StringName("shadow_strength")] = 1.0;
        var field = FogField.definition().create_object();
        field.values.Merge(new Settings
        {
            [new StringName("mode")] = 6, [new StringName("shape")] = 1, [new StringName("shape_size")] = Vector3.One * .8f
        }, true);
        var runtime = Actor("fog_volume", new Settings
        {
            [new StringName("position")] = new Vector3(0, 4, 0), [new StringName("shape")] = 3,
            [new StringName("volume_size")] = new Vector3(4, 2, 4), [new StringName("density")] = 1.0,
            [new StringName("field")] = ActorObjectReference.from_object(field),
            [new StringName("appearance")] = ActorObjectReference.from_object(appearance)
        });
        appearance = ActorAnimation.resolve_reference(Values(runtime)[new StringName("appearance")].As<ActorObjectReference>())!;
        using var before = await Capture();
        appearance.values[new StringName("projected_shadow")] = true;
        runtime.evaluate(0, Values(runtime));
        using var after = await Capture();
        var decal = Content<FogVolume>(runtime).GetNodeOrNull<Decal>("KiwiCloudShadow");
        Check(decal?.TextureAlbedo != null, "Volume density integrates into a real projected decal");
        if (decal?.TextureAlbedo != null)
        {
            var texture = decal.TextureAlbedo;
            using var projection = texture.GetImage();
            Check(projection.GetPixel(8, 8).A > projection.GetPixel(0, 0).A + .1f, "Opacity follows the volume interior");
            Check(after.GetPixel(160, 120).R < before.GetPixel(160, 120).R - .02, "The shadow darkens actual receiving geometry");
            var target = Actor("point_3d", new Settings { [new StringName("position")] = new Vector3(0, 4, 0) });
            Values(runtime)[new StringName("fog_exclusion_size")] = new Vector3(1.2f, 4, 1.2f);
            Edit(runtime, "fog_exclusion_actor", target.actor!.id);
            FogActorOperations.UpdateExclusion((BasicActorRuntime)runtime, target);
            using var cutoutFrame = await Capture();
            using var cutout = texture.GetImage();
            target.apply_remote_transform(new Transform3D(Basis.Identity, new Vector3(3, 4, 0)), true, false, false);
            FogActorOperations.UpdateExclusion((BasicActorRuntime)runtime, target);
            using var restoredFrame = await Capture();
            using var restored = texture.GetImage();
            Check(cutout.GetPixel(8, 8).A < .05f && restored.GetPixel(8, 8).A > projection.GetPixel(8, 8).A - .01f,
                "The projected shadow loses and regains opacity as the fog exclusion moves");
            var initialPosition = decal.GlobalPosition;
            sun.RotationDegrees = new Vector3(-65, 25, 0);
            using var moved = await Capture();
            Check(decal.TextureAlbedo == texture && decal.GlobalPosition.DistanceTo(initialPosition) > .1,
                "Changing the sun direction moves projection while reusing its texture");
            sun.RotationDegrees = new Vector3(-90, 0, 0);
            Edit(runtime, "fog_exclusion_actor", "");
            var meshActor = Actor("basic_shape", new Settings
            {
                [new StringName("position")] = new Vector3(0, 4, 0),
                [new StringName("box_size")] = new Vector3(1.5f, 2, 1.5f)
            });
            Content<Node3D>(meshActor).Hide();
            Edit(runtime, "shape", 7);
            Edit(runtime, "boundary_actor", meshActor.actor!.id);
            FogActorOperations.UpdateActorBoundary((BasicActorRuntime)runtime, meshActor);
            using var meshFrame = await Capture();
            using var meshShadow = texture.GetImage();
            meshActor.apply_remote_transform(new Transform3D(Basis.Identity, new Vector3(1.25f, 4, 0)), true, false, false);
            FogActorOperations.UpdateActorBoundary((BasicActorRuntime)runtime, meshActor);
            using var shiftedFrame = await Capture();
            using var shiftedShadow = texture.GetImage();
            double alphaDifference = 0, alphaTotal = 0;
            for (int y = 0; y < meshShadow.GetHeight(); y++) for (int x = 0; x < meshShadow.GetWidth(); x++)
            {
                float a = meshShadow.GetPixel(x, y).A, b = shiftedShadow.GetPixel(x, y).A;
                alphaDifference += Math.Abs(a - b); alphaTotal += a;
            }
            Check(alphaTotal > .1 && alphaDifference > .1,
                "Projected fog shadows follow the scene mesh boundary as it moves");
            FogActorOperations.UpdateActorBoundary((BasicActorRuntime)runtime, null);
            using var missingFrame = await Capture();
            using var missingShadow = texture.GetImage();
            double remainingAlpha = 0;
            for (int y = 0; y < missingShadow.GetHeight(); y++) for (int x = 0; x < missingShadow.GetWidth(); x++)
                remainingAlpha += missingShadow.GetPixel(x, y).A;
            Check(remainingAlpha < .01, "A missing scene mesh boundary does not cast a false projected shadow");
            Edit(runtime, "shape", 3);
            using var restoredBoxFrame = await Capture();
            using var restoredBoxShadow = texture.GetImage();
            double restoredAlpha = 0;
            for (int y = 0; y < restoredBoxShadow.GetHeight(); y++) for (int x = 0; x < restoredBoxShadow.GetWidth(); x++)
                restoredAlpha += restoredBoxShadow.GetPixel(x, y).A;
            Check(restoredAlpha > .1 && !Content<FogVolume>(runtime).HasMeta("kiwi_actor_boundary_slices"),
                "Switching away from an actor boundary restores the projected shadow and releases its mesh data");
            // The live scene-mesh mask and the CPU shadow projection must
            // use the same geometry, even when the mesh is hidden from view.
            Edit(runtime, "fog_exclusion_shape", 7);
            Edit(runtime, "fog_exclusion_actor", meshActor.actor!.id);
            meshActor.apply_remote_transform(new Transform3D(Basis.Identity, new Vector3(0, 4, 0)), true, false, false);
            FogActorOperations.UpdateExclusion((BasicActorRuntime)runtime, meshActor);
            using var geometryCutFrame = await Capture();
            using var geometryCut = texture.GetImage();
            Check(geometryCut.GetPixel(8, 8).A + .1f < restoredBoxShadow.GetPixel(8, 8).A,
                "A scene actor mesh cuts the corresponding projected cloud shadow");
            meshActor.apply_remote_transform(new Transform3D(Basis.Identity, new Vector3(3, 4, 0)), true, false, false);
            FogActorOperations.UpdateExclusion((BasicActorRuntime)runtime, meshActor);
            using var geometryMovedFrame = await Capture();
            using var geometryMoved = texture.GetImage();
            Check(geometryMoved.GetPixel(8, 8).A > geometryCut.GetPixel(8, 8).A + .1f,
                "Moving the scene-mesh exclusion restores shadow density");
            Edit(runtime, "fog_exclusion_actor", "");
            after.SavePng("user://cloud_shadow.png");
        }
        appearance.values[new StringName("projected_shadow")] = false;
        runtime.evaluate(0, Values(runtime));
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
        Check(decal != null && !decal.Visible, "Disabling projection leaves authored density intact");
    }
}
