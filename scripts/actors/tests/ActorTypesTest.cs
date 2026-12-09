using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Environment = Godot.Environment;
using Settings = Godot.Collections.Dictionary;

public partial class ActorTypesTest : Node
{
    private ActorRegistry _registry = null!;
    private Node3D _root = null!;
    private int _checks;
    private int _failures;
    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool value, string label)
    {
        _checks++;
        if (!value) _failures++;
        GD.Print(value ? "PASS " : "FAIL ", label);
    }

    private async Task Settle(int count = 2)
    {
        for (int frame = 0; frame < count; frame++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private ActorDefinition Type(string name) => _registry.get_definition(name)!;
    private ActorObjectDefinition ObjectType(string name) => _registry.get_object_definition(name)!;
    private BasicActorRuntime Runtime(ActorDefinition def, ActorData actor)
    {
        var runtime = (BasicActorRuntime)def.create_runtime(actor)!;
        _root.AddChild(runtime);
        Evaluate(runtime, actor);
        return runtime;
    }

    private static void Evaluate(BasicActorRuntime runtime, ActorData actor)
    {
        using var clip = ActorClip.create(actor);
        runtime.evaluate_clip(clip, 0);
    }

    private async Task ShapesAndMeshes()
    {
        var shape = Type("basic_shape");
        var mesh = Type("basic_mesh");
        Check(shape.find_property("shape")!.options["choices"].AsGodotArray().Count == 8, "Basic Shape offers its eight primitive choices");
        var actor = shape.create_actor();
        var red = ObjectType("material").create_object();
        red.set_value("tint", Colors.Red);
        red.set_value("albedo_map", ActorObjectReference.from_object(ObjectType("noise_image").create_object()));
        red.set_value("uv_triplanar", true);
        red.set_value("uv_world_triplanar", true);
        actor.set_value("material", ActorObjectReference.from_object(red));
        var runtime = Runtime(shape, actor);
        var visual = (MeshInstance3D)runtime.content!;
        var material = (StandardMaterial3D)visual.MaterialOverride!;
        Check(visual.Mesh is BoxMesh && material.AlbedoColor == Colors.Red && material.AlbedoTexture != null, "Shape applies Material tint and procedural texture");
        Check(material.Uv1Triplanar && material.Uv1WorldTriplanar, "Shape material applies triplanar UV modes");
        Check(material.Transparency == BaseMaterial3D.TransparencyEnum.Disabled && material.CullMode == BaseMaterial3D.CullModeEnum.Back &&
            material.ShadingMode == BaseMaterial3D.ShadingModeEnum.PerPixel, "Solid primitive uses opaque correctly lit surfaces");
        actor.set_value("shape", 1);
        Evaluate(runtime, actor);
        Check(visual.Mesh is SphereMesh, "Primitive can switch to sphere");
        actor.set_value("shape", 2);
        actor.set_value("cylinder_radial_segments", 12);
        actor.set_value("cylinder_rings", 3);
        actor.set_value("cylinder_cap_top", false);
        actor.set_value("cylinder_cap_bottom", true);
        Evaluate(runtime, actor);
        Check(visual.Mesh is CylinderMesh { RadialSegments: 12, Rings: 3, CapTop: false, CapBottom: true }, "Cylinder applies per-shape segments and cap settings");
        var modelActor = mesh.create_actor(new Settings { [new StringName("mesh_path")] = new BoxMesh() });
        var modelRuntime = Runtime(mesh, modelActor);
        MeshInstance3D[] Visuals() => modelRuntime.content!.FindChildren("*", "MeshInstance3D", true, false).OfType<MeshInstance3D>().ToArray();
        Check(Visuals().Length == 1, "Basic Mesh displays embedded Mesh resources");
        string suffix = ActorData.new_id();
        string savedMesh = $"user://basic_mesh_{suffix}.tres", glb = $"user://basic_mesh_{suffix}.glb";
        string pickerMesh = $"res://.godot/native_mesh_picker_{suffix}.tres";
        var glbScene = new Node3D();
        try
        {
            using var sphere = new SphereMesh();
            var save = ResourceSaver.Save(sphere, savedMesh);
            modelActor.set_value("mesh_path", ProjectSettings.GlobalizePath(savedMesh));
            Evaluate(modelRuntime, modelActor);
            Check(save == Error.Ok && Visuals() is [MeshInstance3D { Mesh: SphereMesh }], "Basic Mesh loads an absolute resource path");
            var slot = mesh.find_property("mesh_path")!;
            string[] extensions = slot.options["extensions"].AsStringArray();
            Check(new[] { "glb", "fbx", "gltf" }.All(extensions.Contains), "Mesh picker supports common imported model formats");
            glbScene.AddChild(new MeshInstance3D { Mesh = new BoxMesh() });
            using var writer = new GltfDocument();
            using var format = new GltfState();
            bool written = writer.AppendFromScene(glbScene, format) == Error.Ok && writer.WriteToFilesystem(format, glb) == Error.Ok;
            Check(written, "GLB test model writes");
            modelActor.set_value("mesh_path", ProjectSettings.GlobalizePath(glb));
            Evaluate(modelRuntime, modelActor);
            Check(written && Visuals().Length == 1, "Basic Mesh loads its GLB from the project filesystem");
            var filter = new ActorInspector();
            try
            {
                Check(ResourceSaver.Save(sphere, pickerMesh) == Error.Ok &&
                    filter._file_path_allowed(ProjectSettings.GlobalizePath(pickerMesh), slot) &&
                    !filter._file_path_allowed(ProjectSettings.GlobalizePath("res://resources/environments/DefaultEnvironment.tres"), slot) &&
                    !filter._file_path_allowed(ProjectSettings.GlobalizePath("res://resources/StyleBoxes/Default.tres"), slot),
                    "Mesh .tres picker identifies resource type");
            }
            finally
            {
                filter.Free();
                DirAccess.RemoveAbsolute(pickerMesh);
            }
        }
        finally
        {
            glbScene.Free();
            DirAccess.RemoveAbsolute(savedMesh);
            DirAccess.RemoveAbsolute(glb);
        }
        using var timeline = new ActorTimeline();
        timeline.create_actor(shape, 0);
        var inspector = new ActorInspector();
        AddChild(inspector);
        try
        {
            inspector.setup(timeline, _registry, new ActorInspectorState());
            Node? Find(string name) => inspector.FindChild(name, true, false);
            Check(Find("box_size_0") != null && Find("sphere_radius") == null, "Inspector only shows the chosen primitive's settings");
            ((OptionButton)Find("shape_choice")!).EmitSignal(OptionButton.SignalName.ItemSelected, 1);
            await Settle();
            Check(Find("box_size_0") == null && Find("sphere_radius") != null, "Changing primitive rebuilds the relevant inspector controls");
        }
        finally
        {
            timeline.ReleaseHistory();
            inspector.QueueFree();
            await Settle();
        }
    }

    private void LightsCameraFog()
    {
        var light = Type("light_3d");
        var omni = light.create_actor();
        omni.set_value("light_type", 1);
        Check(Runtime(light, omni).content is OmniLight3D, "Light actor switches to the native OmniLight type");
        var sun = Type("directional_light");
        var directional = sun.create_actor();
        directional.set_value("angular_distance", 1.5);
        directional.set_value("shadow_mode", 1);
        directional.set_value("shadow_max_distance", 250.0);
        var lamp = (DirectionalLight3D)Runtime(sun, directional).content!;
        Check(Mathf.IsEqualApprox(lamp.LightAngularDistance, 1.5f) && (int)lamp.DirectionalShadowMode == 1 && lamp.DirectionalShadowMaxDistance == 250,
            "Directional lights apply angular size and cascaded shadows");
        var camera = Type("camera_3d");
        Check(camera.find_property("material")!.object_type == new StringName("canvas_shader_material"), "Camera exposes a Canvas ShaderMaterial post-process slot");
        var lens = camera.create_actor();
        var cameraData = ObjectType("canvas_shader_material").create_object();
        cameraData.set_value("shader_path", new Shader
        {
            Code = "shader_type canvas_item;\nuniform vec4 tint : source_color = vec4(1.0);\nvoid fragment() { COLOR = texture(TEXTURE, UV) * tint; }"
        });
        cameraData.set_value("uniforms", new Settings { [new StringName("tint")] = Colors.Red });
        lens.set_value("material", ActorObjectReference.from_object(cameraData));
        var lensRuntime = Runtime(camera, lens);
        var cameraMaterial = lensRuntime.camera_shader_material!;
        Check(cameraMaterial.Shader!.Code.Contains("hint_screen_texture") && cameraMaterial.GetShaderParameter("tint").AsColor() == Colors.Red &&
            lensRuntime.camera_overlay!.Material == cameraMaterial, "Camera shader samples its output and uses linked uniforms");
        ((Camera3D)lensRuntime.content!).MakeCurrent();
        lensRuntime.update_camera_overlay();
        Check(lensRuntime.camera_overlay!.Visible, "Active camera applies its overlay");
        lensRuntime.set_active(false);
        Check(!lensRuntime.camera_overlay.Visible, "Inactive camera hides its overlay");
        var fog = Type("fog_volume");
        var fogShader = ObjectType("fog_shader_material");
        Check(fog.find_property("material")!.object_type == new StringName("fog_shader_material") &&
            fogShader.base_type == new StringName("shader_material") && fogShader.find_property("shader_path")!.options["new_file_template"].AsString().StartsWith("shader_type fog;"),
            "Fog Volume exposes a dedicated fog shader slot");
        var volume = fog.create_actor();
        var fogMaterial = fogShader.create_object();
        fogMaterial.set_value("shader_path", new Shader
        {
            Code = "shader_type fog;\nuniform float density = 0.6;\nvoid fog() { DENSITY = density; ALBEDO = vec3(0.7); }"
        });
        fogMaterial.set_value("uniforms", new Settings { [new StringName("density")] = 0.8 });
        volume.set_value("material", ActorObjectReference.from_object(fogMaterial));
        var cloud = Runtime(fog, volume);
        var fogInspector = new ActorInspector { registry = _registry };
        try
        {
            var density = fog.find_property("density")!;
            bool volumetric = FogEnvironmentCoordinator.SupportsRendering;
            Check(volumetric ? ((FogVolume)cloud.content!).Material is ShaderMaterial && Math.Abs(cloud.fog_shader_material!.GetShaderParameter("density").AsDouble() - 0.8) < 0.0001
                : ((FogVolume)cloud.content!).Material == null && volume.get_value("material").VariantType == Variant.Type.Object,
                "Fog Volume applies custom density on Forward+ and retains authored settings on Compatibility");
            Check(!fogInspector._property_is_visible(density, volume), "Fog shader hides incompatible standard controls");
            volume.set_value("material", default);
            Evaluate(cloud, volume);
            Check((volumetric ? ((FogVolume)cloud.content!).Material is FogMaterial : ((FogVolume)cloud.content!).Material == null) &&
                fogInspector._property_is_visible(density, volume), "Clearing shader restores built-in fog settings");
        }
        finally
        {
            fogInspector.Free();
            cloud.Free();
        }
    }

    private async Task WorldSettings(SubViewport viewport)
    {
        var world = Type("world_environment");
        var environment = ObjectType("environment");
        Check(world.properties.Count == 1 && world.find_property("environment")!.object_type == new StringName("environment"), "World stores its settings in one Environment resource");
        var groups = environment.properties.Select(item => item.options["group"].AsString()).ToHashSet();
        foreach (string group in new[] { "Background", "Ambient Light", "Reflected Light", "Tonemap", "SSR", "SSIL", "SDFGI", "Glow", "Fog", "Volumetric Fog", "Adjustments" })
            Check(groups.Contains(group), $"Environment exposes its {group} section");
        using var baseline = new Environment();
        viewport.World3D.Environment = baseline;
        var actor = world.create_actor();
        var settings = environment.create_object();
        settings.set_value("background_color", new Color("345678"));
        actor.set_value("environment", ActorObjectReference.from_object(settings));
        var runtime = Runtime(world, actor);
        Environment Active() => viewport.World3D.Environment!;
        Check(Active().BackgroundColor == new Color("345678"), "World Environment controls viewport background");
        settings.set_value("background_mode", 2);
        settings.set_value("sky_top_color", Colors.Red);
        Evaluate(runtime, actor);
        Check(Active().BackgroundMode == Environment.BGMode.Sky && Active().Sky!.SkyMaterial is ProceduralSkyMaterial { SkyTopColor: var color } &&
            color == Colors.Red, "Procedural environment uses native sky material");
        using var ownedEnvironment = Active();
        using var sharedSky = ownedEnvironment.Sky!;
        var procedural = sharedSky.SkyMaterial;
        settings.set_value("sky_top_color", Colors.Blue);
        Evaluate(runtime, actor);
        Check(Active().Sky == sharedSky && sharedSky.SkyMaterial == procedural && procedural is ProceduralSkyMaterial { SkyTopColor: var changed } &&
            changed == Colors.Blue, "Procedural color edits preserve the sky resource and update its live material");
        using var model = new ActorTimeline();
        model.create_actor(world, 0);
        model.selected_actor()!.set_value("environment", ActorObjectReference.from_object(settings));
        var inspector = new ActorInspector();
        AddChild(inspector);
        try
        {
            inspector.setup(model, _registry, new ActorInspectorState());
            Node? Find(string name) => inspector.FindChild(name, true, false);
            Check(Find("environment_resource") is ActorResourceSlot slot && slot.Text.Contains("Environment") &&
                Find("sky_top_color") is LiveColorPickerButton && Find("background_color") == null, "Environment slot expands with mode-specific properties");
            ((Button)Find("background_mode_reset")!).EmitSignal(Button.SignalName.Pressed);
            await Settle();
            Check(Find("background_color") is LiveColorPickerButton && Find("sky_top_color") == null, "Background reset restores Color fields");
            using var sky = new Shader { Code = "shader_type sky;\nuniform float blue = 0.3;\nvoid sky() { COLOR = vec3(0.1, 0.2, blue); }" };
            var shader = ObjectType("shader_material").create_object();
            shader.set_value("shader_path", sky);
            settings.set_value("background_mode", 3);
            settings.set_value("sky_material", ActorObjectReference.from_object(shader));
            Evaluate(runtime, actor);
            Check(Active().Sky!.SkyMaterial is ShaderMaterial value && value.Shader!.Code == sky.Code, "Shader Sky uses the editable ShaderMaterial");
            var shaderProgram = (ShaderMaterial)Active().Sky!.SkyMaterial!;
            using var evaluated = ActorClip.create(actor);
            shader.set_value("uniforms", new Settings { [new StringName("blue")] = .8 });
            for (int sample = 1; sample <= 8; sample++) runtime.evaluate_clip(evaluated, sample / 10.0);
            Check(Active().Sky == sharedSky && sharedSky.SkyMaterial == shaderProgram &&
                Mathf.IsEqualApprox(shaderProgram.GetShaderParameter("blue").AsDouble(), .8),
                "Scrubbing reuses the existing sky and shader program and updates its uniforms");
            if (DisplayServer.GetName() != "headless")
            {
                var camera = new Camera3D { Position = new Vector3(100, 100, 100), CullMask = 0, Current = true };
                viewport.AddChild(camera);
                viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Always;
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var frame = viewport.GetTexture().GetImage();
                var pixel = frame.GetPixel(viewport.Size.X / 2, viewport.Size.Y / 2);
                Check(pixel.B > pixel.R + .25f, $"The configured shader sky appears in the actual viewport ({pixel})");
                viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
                camera.QueueFree();
            }
            inspector._rebuild_selected();
            await Settle();
            Check(Find("sky_material_resource") is ActorResourceSlot material && material.Text.Contains("ShaderMaterial") && Find("sky_shader_file") == null,
                "Shader Sky inspector offers the editable material slot");
        }
        finally
        {
            model.ReleaseHistory();
            inspector.QueueFree();
            await Settle();
        }
        runtime.Free();
        Check(Active() == baseline, "Deleting World Environment restores the previous viewport environment");
        viewport.World3D.Environment = null;
        ownedEnvironment.Sky = null;
        await Settle();
    }

    private async void Run()
    {
        using var registry = new ActorRegistry();
        _registry = registry;
        var viewport = new SubViewport { Size = new Vector2I(640, 480), World3D = new World3D() };
        _root = new Node3D();
        AddChild(viewport);
        viewport.AddChild(_root);
        try
        {
            BasicActors.register_all(registry);
            Check(registry.get_definition("cube") == null && registry.get_definition("sphere") == null &&
                Type("basic_shape") != null && Type("basic_mesh") != null && Type("light_3d") != null && Type("world_environment") != null,
                "The catalog uses unified actors for primitives, meshes, lights, and environments");
            await ShapesAndMeshes();
            LightsCameraFog();
            await Settle();
            await WorldSettings(viewport);
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            viewport.QueueFree();
            await Settle(8);
            ActorImageGenerator.ClearCaches();
            for (int pass = 0; pass < 3; pass++)
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                await Settle(2);
            }
        }
        GD.Print($"ACTOR_TYPES checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }
}
