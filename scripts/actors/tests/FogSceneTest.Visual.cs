using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class FogSceneTest
{
    private async Task RenderFogAppearance()
    {
        if (DisplayServer.GetName() == "headless") throw new InvalidOperationException("Forward+ rendering is required.");
        using var registry = new ActorRegistry();
        BasicActors.register_all(registry);
        var view = new SubViewport { OwnWorld3D = true, Size = new Vector2I(320, 240), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(view);
        var world = view.FindWorld3D();
        var environment = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = Colors.White, VolumetricFogDensity = 0,
            VolumetricFogTemporalReprojectionEnabled = false, VolumetricFogLength = 20
        };
        world.Environment = environment;
        var camera = new Camera3D();
        view.AddChild(camera);
        camera.MakeCurrent();
        const string imagePath = "user://fog-color-map.png", volumePath = "user://fog-density-map.res";
        try
        {
            var definition = registry.get_definition("fog_volume")!;
            var actor = definition.create_actor(new Settings
            {
                [new StringName("position")] = new Vector3(0, 0, -4), [new StringName("volume_size")] = new Vector3(6, 6, 4),
                [new StringName("density")] = 0.5
            });
            var appearance = FogAppearance.definition().create_object();
            appearance.set_value("color", Colors.Red);
            appearance.set_value("emission", Colors.Red);
            actor.set_value("appearance", ActorObjectReference.from_object(appearance));
            var runtime = definition.create_runtime(actor)!;
            view.AddChild(runtime);
            runtime.evaluate_transform(actor.values);
            runtime.set_active(true);
            void Evaluate() => runtime.evaluate(0, actor.values);
            ShaderMaterial Material() => (ShaderMaterial)runtime.Get("content").As<FogVolume>().Material;
            async Task<Color> Center()
            {
                using var image = await CaptureFog(view);
                return image.GetPixel(160, 120);
            }
            Evaluate();
            using var red = await CaptureFog(view, 10);
            var first = red.GetPixel(160, 120);
            Check(first.R > first.G + 0.1f, "Fog appearance changes real volumetric pixels");
            var material = Material();
            long built = FogField.build_count();
            appearance.set_value("color", Colors.Blue);
            appearance.set_value("emission", Colors.Blue);
            Evaluate();
            var blue = await Center();
            Check(blue.B > blue.R + 0.1f && Material() == material && FogField.build_count() == built,
                "Changing color updates uniforms without rebuilding the field or shader");
            appearance.set_value("opacity", 0.0);
            Evaluate();
            var clear = await Center();
            Check(clear.R > 0.9f && clear.G > 0.9f && clear.B > 0.9f, "Zero opacity renders fully transparent");
            Check(!environment.VolumetricFogEnabled && world.Environment != environment, "Local fog uses an owned temporary environment");
            runtime.set_active(false);
            await Frames(2);
            Check(world.Environment == environment, "Removing the last volume restores the authored environment");

            var globals = registry.get_definition("global_fog")!;
            ActorRuntime Global(string id, bool haze = false)
            {
                var data = globals.create_actor();
                data.id = id;
                if (haze)
                {
                    data.set_value("haze_enabled", true);
                    data.set_value("haze_visibility_distance", 420.0);
                    data.set_value("haze_color", new Color(.8f, .7f, .6f));
                    data.set_value("haze_height", 12.0);
                    data.set_value("haze_height_falloff", .04);
                    data.set_value("haze_horizon_blend", .6);
                    data.set_value("haze_scattering", .75);
                    data.set_value("haze_sky_influence", .6);
                }
                var result = globals.create_runtime(data)!;
                view.AddChild(result);
                result.set_active(true);
                result.evaluate(0, data.values);
                return result;
            }
            var a = Global("a", true);
            var b = Global("b");
            var hazeCameraSource = new Godot.Environment { VolumetricFogDensity = .4f, VolumetricFogSkyAffect = .2f };
            camera.Environment = hazeCameraSource;
            var hazeMaterial = (ShaderMaterial)a.Get("content").As<FogVolume>().Material;
            Check(hazeMaterial.GetShaderParameter("haze_enabled").AsBool() &&
                Mathf.IsEqualApprox((float)hazeMaterial.GetShaderParameter("haze_visibility_distance").AsDouble(), 420) &&
                Mathf.IsEqualApprox(hazeMaterial.GetShaderParameter("haze_color").AsColor().R, .8f) &&
                Mathf.IsEqualApprox((float)hazeMaterial.GetShaderParameter("haze_height_falloff").AsDouble(), .04f) &&
                Mathf.IsEqualApprox((float)hazeMaterial.GetShaderParameter("haze_horizon_blend").AsDouble(), .6f) &&
                Mathf.IsEqualApprox((float)hazeMaterial.GetShaderParameter("haze_sky_influence").AsDouble(), .6f),
                "Global haze controls reach the live volumetric material");
            bool Active(ActorRuntime candidate) => candidate.Get("content").As<Node3D>().Visible;
            await Frames(3);
            Check(Active(a) && !Active(b) && world.Environment.VolumetricFogDensity == 0 &&
                Mathf.IsEqualApprox(world.Environment.VolumetricFogSkyAffect, .6f), "A stable global owner controls sky haze without double-counting environment density");
            Check(camera.Environment != hazeCameraSource && camera.Environment!.VolumetricFogDensity == 0 &&
                Mathf.IsEqualApprox(camera.Environment.VolumetricFogSkyAffect, .6f) &&
                Mathf.IsEqualApprox(hazeCameraSource.VolumetricFogDensity, .4f) &&
                Mathf.IsEqualApprox(hazeCameraSource.VolumetricFogSkyAffect, .2f),
                "Global haze updates an isolated camera environment without mutating its source");
            await Frames(2);
            Check(Active(a) && !Active(b), "Global fog never flickers between equal owners");
            a.set_active(false);
            await Frames(2);
            Check(Active(b), "The next global actor takes over when the first ends");
            Check(world.Environment.BackgroundColor == environment.BackgroundColor, "Global fog keeps the rest of the environment appearance");
            b.set_active(false);
            await Frames(2);
            Check(world.Environment == environment, "Ending all global fog restores the original environment");
            Check(camera.Environment == hazeCameraSource, "Ending global fog restores the camera's authored environment");
            camera.Environment = null;

            environment.BackgroundColor = Colors.Black;
            environment.AmbientLightSource = Godot.Environment.AmbientSource.Color;
            environment.AmbientLightColor = Colors.White;
            environment.AmbientLightEnergy = 1;
            view.AddChild(new DirectionalLight3D { LightEnergy = 2, LightVolumetricFogEnergy = 1 });
            runtime.set_active(true);
            appearance.set_value("opacity", 1.0);
            appearance.set_value("emission", Colors.Black);
            appearance.set_value("color", Colors.Red);
            appearance.set_value("secondary", Colors.Blue);
            appearance.set_value("gradient", 1);
            Evaluate();
            using var gradient = await CaptureFog(view, 8);
            var upper = gradient.GetPixel(160, 55);
            var lower = gradient.GetPixel(160, 185);
            Check(upper.B - upper.R > lower.B - lower.R + 0.03f, "The rendered volume displays its three-dimensional gradient");
            actor.set_value("rotation", Vector3.Back * 90);
            runtime.evaluate_transform(actor.values);
            Evaluate();
            using var turned = await CaptureFog(view);
            var left = turned.GetPixel(70, 120);
            var right = turned.GetPixel(250, 120);
            Check(Math.Abs((left.R - left.B) - (right.R - right.B)) > 0.03f, "Rotating the volume rotates its local gradient");
            actor.set_value("rotation", Vector3.Zero);
            runtime.evaluate_transform(actor.values);
            environment.BackgroundColor = Colors.White;
            appearance.set_value("gradient", 0);
            appearance.set_value("scattering", 0.0);
            actor.set_value("volume_size", new Vector3(6, 6, 1));
            Evaluate();
            var thin = await Center();
            actor.set_value("volume_size", new Vector3(6, 6, 4));
            Evaluate();
            var thick = await Center();
            Check(thin.R > thick.R + 0.05f, "Longer paths through the same material produce greater attenuation");
            appearance.set_value("opacity", 0.5);
            Evaluate();
            Check((await Center()).R > thick.R + 0.03f, "Opacity controls native volumetric attenuation");

            environment.BackgroundColor = Colors.Black;
            appearance.set_value("gradient", 1);
            appearance.set_value("scattering", 1.0);
            appearance.set_value("opacity", 1.0);
            var field = FogField.definition().create_object();
            field.set_value("mode", 6);
            field.set_value("shape", 1);
            field.set_value("shape_size", new Vector3(.7f, .7f, .7f));
            field.set_value("combine", 4);
            appearance.set_value("layer_0", ActorObjectReference.from_object(field));
            Evaluate();
            using var hollow = await CaptureFog(view);
            field.set_value("strength", 0.0);
            Evaluate();
            using var solid = await CaptureFog(view);
            Check(PixelDifference(hollow, solid) > .001, "A subtractive shape cuts a visible hole in fog density");
            field.set_value("strength", 1.0);
            var zeroMask = FogField.definition().create_object();
            zeroMask.set_value("value", 0.0);
            field.set_value("mask", ActorObjectReference.from_object(zeroMask));
            Evaluate();
            using var maskedShape = await CaptureFog(view);
            Check(PixelDifference(maskedShape, solid) < .003, "A zero mask disables the subtractive shape");
            var boundaryDefinition = registry.get_definition("basic_shape")!;
            var boundaryActor = boundaryDefinition.create_actor(new Settings
            {
                [new StringName("position")] = new Vector3(0, 0, -4),
                [new StringName("box_size")] = new Vector3(2, 2, 2)
            });
            var boundaryRuntime = boundaryDefinition.create_runtime(boundaryActor)!;
            view.AddChild(boundaryRuntime);
            boundaryRuntime.evaluate_transform(boundaryActor.values);
            boundaryRuntime.evaluate(0, boundaryActor.values);
            boundaryRuntime.set_active(true);
            if (boundaryRuntime.Get("content").AsGodotObject() is Node3D boundaryVisual) boundaryVisual.Hide();
            actor.set_value("shape", 7);
            actor.set_value("boundary_actor", boundaryActor.id);
            field.set_value("strength", 0.0);
            Evaluate();
            FogActorOperations.UpdateActorBoundary((BasicActorRuntime)runtime, boundaryRuntime);
            using var centeredBoundary = await CaptureFog(view);
            bool boundaryReady = Material().GetShaderParameter("has_boundary").AsBool();
            boundaryActor.set_value("position", new Vector3(1.5f, 0, -4));
            boundaryRuntime.evaluate_transform(boundaryActor.values);
            FogActorOperations.UpdateActorBoundary((BasicActorRuntime)runtime, boundaryRuntime);
            using var movedBoundary = await CaptureFog(view);
            Check(boundaryReady && PixelDifference(centeredBoundary, movedBoundary) > .0001,
                "Rendered fog follows a closed scene mesh actor when it moves");
            if (boundaryRuntime.Get("content").AsGodotObject() is Node3D multiRoot)
            {
                var second = new MeshInstance3D { Mesh = new BoxMesh { Size = Vector3.One * 1.5f }, Position = Vector3.Left * 2 };
                multiRoot.AddChild(second);
                FogActorOperations.UpdateActorBoundary((BasicActorRuntime)runtime, boundaryRuntime);
                using var multiBoundary = await CaptureFog(view);
                Check(PixelDifference(multiBoundary, movedBoundary) > .0001,
                    "Rendered fog includes multiple closed mesh components from its boundary actor");
            }
            FogActorOperations.UpdateActorBoundary((BasicActorRuntime)runtime, null);
            Check(!Material().GetShaderParameter("has_boundary").AsBool() &&
                runtime.Get("content").As<FogVolume>().GetMeta("fog_boundary_error", "").AsString().Length > 0,
                "A missing boundary actor produces a warning and no false boundary");
            var boundaryShaderMaterial = registry.get_object_definition("fog_shader_material")!.create_object();
            boundaryShaderMaterial.set_value("shader_path", new Shader
            {
                Code = "shader_type fog; uniform bool kiwi_fog_has_boundary = false; uniform sampler3D kiwi_fog_boundary; uniform mat4 kiwi_fog_boundary_world_to_unit; void fog(){ vec3 p=(kiwi_fog_boundary_world_to_unit*vec4(WORLD_POSITION,1.0)).xyz; float b=kiwi_fog_has_boundary?textureLod(kiwi_fog_boundary,p,0.0).r:1.0; DENSITY=b; ALBEDO=vec3(1.0); }"
            });
            actor.set_value("boundary_actor", boundaryActor.id);
            actor.set_value("material", ActorObjectReference.from_object(boundaryShaderMaterial));
            Evaluate();
            FogActorOperations.UpdateActorBoundary((BasicActorRuntime)runtime, boundaryRuntime);
            var customBoundaryMaterial = Material();
            var customBoundaryPose = customBoundaryMaterial.GetShaderParameter("kiwi_fog_boundary_world_to_unit").AsTransform3D();
            boundaryActor.set_value("position", new Vector3(-1.25f, 0.5f, -4));
            boundaryRuntime.evaluate_transform(boundaryActor.values);
            FogActorOperations.UpdateActorBoundary((BasicActorRuntime)runtime, boundaryRuntime);
            Check(customBoundaryMaterial.GetShaderParameter("kiwi_fog_has_boundary").AsBool() &&
                customBoundaryMaterial.GetShaderParameter("kiwi_fog_boundary").AsGodotObject() is Texture3D &&
                customBoundaryMaterial.GetShaderParameter("kiwi_fog_boundary_world_to_unit").AsTransform3D() != customBoundaryPose,
                "Custom fog shaders receive a live scene-mesh boundary texture and world mapping");
            boundaryShaderMaterial.set_value("uniforms", new Settings { [new StringName("kiwi_fog_has_boundary")] = false });
            Evaluate();
            FogActorOperations.UpdateActorBoundary((BasicActorRuntime)runtime, boundaryRuntime);
            Check(!Material().GetShaderParameter("kiwi_fog_has_boundary").AsBool(),
                "Explicit custom fog uniform values take precedence over automatic boundary binding");
            boundaryShaderMaterial.set_value("uniforms", new Settings());
            actor.set_value("material", default);
            Evaluate();
            actor.set_value("boundary_actor", "");
            boundaryRuntime.QueueFree();
            actor.set_value("shape", 3);
            field.set_value("strength", 1.0);
            field.set_value("mask", default(Variant));
            field.set_value("combine", 1);
            field.set_value("mode", 4);
            field.set_value("resolution", 0);
            appearance.set_value("layer_0", ActorObjectReference.from_object(field));
            Evaluate();
            using var noisy = await CaptureFog(view);
            Check(PixelDifference(noisy, gradient) > 0.001, "A procedural 3D density field changes the rendered fog");
            field.set_value("mode", 5);
            field.set_value("paint", new Settings());
            Evaluate();
            using var emptyPaint = await CaptureFog(view);
            using var paintOps = new FogFieldOperations();
            using var paint = paintOps.paint_dab(new Settings(), new Vector3I(16, 16, 16), 9, 1, 0, 0);
            field.set_value("paint", paint);
            Evaluate();
            using var painted = await CaptureFog(view);
            Check(PixelDifference(painted, emptyPaint) > .001, "Painting voxel density changes the actual rendered fog");
            var simulationSlices = new Godot.Collections.Array<Image>();
            for (int z = 0; z < 4; z++) simulationSlices.Add(Image.CreateEmpty(4, 4, false, Image.Format.Rf));
            using var simulation = new ImageTexture3D();
            var simulationError = simulation.Create(Image.Format.Rf, 4, 4, 4, false, simulationSlices);
            Material().SetShaderParameter("simulation_density", simulation);
            Material().SetShaderParameter("simulation_to_unit", Transform3D.Identity);
            Material().SetShaderParameter("has_simulation", true);
            using var simulatedEmpty = await CaptureFog(view);
            FogPaintPreview.Acquire(Material());
            using var sourcePreview = await CaptureFog(view);
            Check(simulationError == Error.Ok && PixelDifference(sourcePreview, simulatedEmpty) > .001,
                "Painting preview displays the source while a simulation is active");
            FogPaintPreview.Release(Material());
            using var simulationRestored = await CaptureFog(view);
            Check(PixelDifference(simulationRestored, simulatedEmpty) < .002,
                "Leaving paint mode restores the simulated fog display");
            Material().SetShaderParameter("has_simulation", false);
            field.set_value("mode", 4);
            long originalBuilds = FogField.build_count();
            ulong start = Time.GetTicksUsec();
            for (int frame = 0; frame < 30; frame++)
            {
                appearance.set_value("color", new Color(frame / 30f, 0.2f, 0.4f));
                Evaluate();
            }
            Check(FogField.build_count() == originalBuilds, "Animating color retains the same cached density texture");
            GD.Print($"FOG_COLOR average_update_ms={(Time.GetTicksUsec() - start) / 30000.0:F3} fields={originalBuilds}");
            var mask = FogField.definition().create_object();
            mask.set_value("value", 0.0);
            field.set_value("mask", ActorObjectReference.from_object(mask));
            Evaluate();
            Check(Material().GetShaderParameter("field_has_mask").AsFloat32Array()[0] == 1, "Appearance binds reusable field masks");
            using var sprite = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8);
            sprite.Fill(Colors.Green);
            sprite.SavePng(imagePath);
            var imageAsset = registry.get_object_definition("image")!.create_object();
            imageAsset.set_value("source", imagePath);
            appearance.set_value("color_texture", ActorObjectReference.from_object(imageAsset));
            Evaluate();
            Check(Material().GetShaderParameter("has_color").AsBool(), "Existing project images bind as fog color maps");
            using var volume = new ImageTexture3D();
            var slices = new Godot.Collections.Array<Image>();
            for (int z = 0; z < 4; z++)
            {
                var slice = Image.CreateEmpty(4, 4, false, Image.Format.Rgba8);
                slice.Fill(new Color(z / 3f, 0, 0));
                slices.Add(slice);
            }
            var created = volume.Create(Image.Format.Rgba8, 4, 4, 4, false, slices);
            var saved = ResourceSaver.Save(volume, volumePath);
            appearance.set_value("density_volume", volumePath);
            Evaluate();
            Check(created == Error.Ok && saved == Error.Ok && Material().GetShaderParameter("has_density_volume").AsBool() &&
                Material().GetShaderParameter("density_volume").AsGodotObject() is Texture3D, "Native volume textures bind to the sampler3D density channel");
            using var converted = FogFieldOperations.VolumeToPaint(volumePath, 16, out var conversionError);
            Check(converted != null && conversionError.Length == 0 && FogFieldOperations.PaintResolution(converted) == 16 &&
                converted.GetValueOrDefault(new Vector3I(8, 8, 8), 0.0).AsDouble() > .2,
                "A 3D density texture converts into an editable painted voxel grid");
            using (var conversionModel = new ActorTimeline())
            {
                var conversionClip = conversionModel.create_actor(registry.get_definition("fog_volume")!, 0)!;
                var conversionActor = conversionModel.actor_for_id(conversionClip.actor_id)!;
                var conversionDefinition = FogField.definition();
                var conversionField = conversionDefinition.create_object();
                conversionField.set_value("mode", 5);
                conversionField.set_value("volume", volumePath);
                using var priorPaint = new Settings { [new Vector3I(1, 2, 3)] = .4 };
                conversionField.set_value("paint", priorPaint);
                conversionActor.values[new StringName("field")] = ActorObjectReference.from_object(conversionField);
                var inspector = new ActorInspector { model = conversionModel, registry = registry };
                var controls = new VBoxContainer();
                AddChild(inspector);
                inspector.AddChild(controls);
                inspector._add_special_object_value(conversionActor, conversionField, conversionDefinition,
                    conversionDefinition.find_property("paint")!, controls);
                var convertButton = controls.GetChildren().OfType<Button>().First(button => button.Text == "Convert texture to editable voxels");
                conversionModel.history.ClearHistory();
                convertButton.EmitSignal(Button.SignalName.Pressed);
                Check(conversionField.get_value("volume", "").AsString().Length == 0 &&
                    conversionField.get_value("paint", new Settings()).AsGodotDictionary().Count > 1,
                    "Inspector conversion replaces the texture with editable density");
                conversionModel.history.Undo();
                Check(conversionField.get_value("volume", "").AsString() == volumePath &&
                    conversionField.get_value("paint", new Settings()).AsGodotDictionary().RecursiveEqual(priorPaint),
                    "One undo restores both the original texture and prior painted voxels");
                conversionModel.history.Redo();
                Check(conversionField.get_value("volume", "").AsString().Length == 0 &&
                    conversionField.get_value("paint", new Settings()).AsGodotDictionary().Count > 1,
                    "Redo restores the converted editable volume");
                conversionModel.history.ClearHistory();
                inspector.QueueFree();
            }
            var custom = registry.get_object_definition("fog_shader_material")!.create_object();
            var shader = new Shader { Code = "shader_type fog; uniform float amount = .2; void fog(){DENSITY=amount;ALBEDO=vec3(0.,1.,0.);}" };
            custom.set_value("shader_path", shader);
            custom.set_value("uniforms", new Settings { [new StringName("amount")] = 0.3 });
            actor.set_value("material", ActorObjectReference.from_object(custom));
            Evaluate();
            Check(Material() != material && Math.Abs(Material().GetShaderParameter("amount").AsDouble() - 0.3) < 0.00001 &&
                shader.Code.Contains("DENSITY=amount", StringComparison.Ordinal), "Custom fog source and uniforms evaluate in the native shader");
            actor.set_value("material", default);
            Evaluate();
            Check(Material() == material, "Clearing custom material restores built-in fog appearance");
            var cameraEnvironment = new Godot.Environment { BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color(0.1f, 0.2f, 0.3f) };
            camera.Environment = cameraEnvironment;
            await Frames(2);
            Check(camera.Environment != cameraEnvironment && camera.Environment.VolumetricFogEnabled &&
                !cameraEnvironment.VolumetricFogEnabled, "Camera-local fog never mutates the original camera environment");
            runtime.set_active(false);
            await Frames(2);
            Check(camera.Environment == cameraEnvironment, "Camera environment ownership restores when the last fog clip ends");
            gradient.SavePng("user://fog_gradient.png");
            red.SavePng("user://fog_appearance_red.png");
        }
        finally
        {
            view.QueueFree();
            await Frames(3);
            DirAccess.RemoveAbsolute(volumePath);
            DirAccess.RemoveAbsolute(imagePath);
        }
    }
}
