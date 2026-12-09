using System;
using System.Linq;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class ShaderSceneFixtures : Node
{
    [Export(PropertyHint.Enum, "Library Preview,Uniform Groups,Natural Materials,Timeline Time")] public int Suite { get; set; }
    private int _checks;
    private int _failures;
    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async void Run()
    {
        try
        {
            switch (Suite)
            {
                case 0: await SamplePreview(); break;
                case 1: await UniformGroups(); break;
                case 2: await NaturalMaterials(); break;
                case 3: await TimelineTime(); await FileBackedCanvasMaterial(); break;
                default: throw new InvalidOperationException("Unknown shader scene fixture.");
            }
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        for (int frame = 0; frame < 3; frame++)
        {
            await Frames(1);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        GD.Print($"SHADER_SCENE suite={Suite} checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private async Task Frames(int count, bool rendered = false)
    {
        for (int index = 0; index < count; index++)
        {
            await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
            if (rendered) await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        }
    }

    private static void RequireGraphics()
    {
        if (DisplayServer.GetName() == "headless")
            throw new InvalidOperationException("This fixture measures real rendered pixels and requires a display.");
    }

    private async Task FileBackedCanvasMaterial()
    {
        string path = $"user://canvas_clock_{ActorData.new_id()}.gdshader";
        const string source = "shader_type canvas_item; uniform float level = 0.2; void fragment(){ COLOR = vec4(level, TIME, 0.0, 1.0); }";
        void Write(string code)
        {
            using var file = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Write);
            file.StoreString(code);
        }

        using var registry = new ActorRegistry();
        BasicActors.register_all(registry);
        var definition = registry.get_definition("basic_shape_2d")!;
        using var actor = definition.create_actor();
        using var material = registry.get_object_definition("canvas_shader_material")!.create_object();
        material.set_value("shader_path", path);
        material.set_value("uniforms", new Settings { ["level"] = .75 });
        actor.set_value("material", ActorObjectReference.from_object(material));
        using var clip = ActorClip.create(actor, 0, 5);
        var runtime = (ActorUIRuntime)definition.create_runtime(actor)!;
        try
        {
            Write(source);
            AddChild(runtime);
            runtime.evaluate_clip(clip, .3);
            var first = runtime.canvas_shader_material!;
            var shader = first.Shader!;
            for (int frame = 0; frame < 8; frame++) runtime.evaluate_clip(clip, .5 + frame * .1);
            Check(runtime.canvas_shader_material == first && first.Shader == shader &&
                Mathf.IsEqualApprox(first.GetShaderParameter("level").AsDouble(), .75) &&
                Mathf.IsEqualApprox(first.GetShaderParameter(first.GetMeta("kiwi_time_uniform").AsString()).AsDouble(), 1.2),
                "A saved 2D shader keeps one runtime material while scrubbing and updates its timeline uniform");
            material.set_value("uniforms", new Settings());
            runtime.evaluate_clip(clip, .5);
            var level = first.GetShaderParameter("level");
            Check(runtime.canvas_shader_material == first && (level.VariantType == Variant.Type.Nil ||
                Mathf.IsEqualApprox(level.AsDouble(), .2)), "Removing a 2D shader override restores its authored default");
            Write(source.Replace("0.0, 1.0", "0.3, 1.0", StringComparison.Ordinal));
            runtime.evaluate_clip(clip, .5);
            Check(runtime.canvas_shader_material != first && runtime.canvas_shader_material?.Shader?.Code.Contains("0.3, 1.0") == true,
                "Editing the saved shader reloads the canvas program at the same playhead");
        }
        finally
        {
            runtime.QueueFree();
            await Frames(1);
            DirAccess.RemoveAbsolute(path);
        }
    }

    private async Task SamplePreview()
    {
        RequireGraphics();
        var renderer = new ShaderSamplePreview();
        AddChild(renderer);
        try
        {
            var cases = new (string Id, string Kind, string Source)[] {
                ("canvas", "canvas_item", "shader_type canvas_item; void fragment(){COLOR=texture(TEXTURE,UV)*vec4(0.2,0.8,1.0,1.0);}"),
                ("spatial", "spatial", "shader_type spatial; void fragment(){ALBEDO=vec3(UV,0.35);ROUGHNESS=0.35;}"),
                ("sky", "sky", "shader_type sky; void sky(){COLOR=mix(vec3(0.04,0.12,0.4),vec3(0.9,0.5,0.2),pow(1.0-abs(EYEDIR.y),3.0));}"),
                ("fog", "fog", "shader_type fog; void fog(){DENSITY=0.7;ALBEDO=vec3(0.2,0.65,0.9);EMISSION=vec3(0.1,0.2,0.4);}"),
                ("particles", "particles", "shader_type particles; void start(){TRANSFORM[0].xyz*=0.07;TRANSFORM[1].xyz*=0.07;TRANSFORM[2].xyz*=0.07;TRANSFORM[3].xyz=vec3(sin(float(NUMBER)*12.7),cos(float(NUMBER)*8.3),0.0);VELOCITY=vec3(0.0,0.3,0.0);COLOR=vec4(1.0,0.4,0.05,1.0);} void process(){TRANSFORM[3].xyz+=VELOCITY*DELTA;}")
            };
            using var results = new GArray();
            foreach (var entry in cases)
            {
                ulong start = Time.GetTicksUsec();
                using var fixture = new Settings { ["id"] = entry.Id, ["shader_type"] = entry.Kind, ["source"] = entry.Source };
                string error = renderer.show_entry(fixture);
                Check(error.Length == 0, $"{entry.Id} starts a live preview {error}");
                await Frames(10, rendered: true);
                error = renderer.check_errors();
                Check(error.Length == 0, $"{entry.Id} compiles on GPU {error}");
                Check(renderer.material.Shader.Code == entry.Source, "Preview runs the complete shader source");
                using var image = renderer.GetTexture().GetImage();
                Check(image != null && !image.IsEmpty(), $"{entry.Id} renders into a texture");
                if (image != null && !image.IsEmpty())
                {
                    image.SavePng($"user://library_fixture_{entry.Id}.png");
                    results.Add(new Settings { ["id"] = entry.Id, ["milliseconds"] = (Time.GetTicksUsec() - start) / 1000.0,
                        ["sha256"] = Convert.ToHexString(SHA256.HashData(image.GetData())) });
                }
                renderer.set_active(false);
            }
            GD.Print("EXPECTED_SHADER_COMPILER_ERROR_BEGIN");
            using var invalid = new Settings { ["shader_type"] = "spatial", ["source"] = "shader_type spatial; void fragment(){ALBEDO=undefined_library_test_symbol;}" };
            renderer.show_entry(invalid);
            await Frames(3, rendered: true);
            Check(renderer.check_errors().Contains("compilation failed", StringComparison.Ordinal), "A shader compiler error is explicit");
            GD.Print("EXPECTED_SHADER_COMPILER_ERROR_END");
            using var file = FileAccess.Open("user://shader_library_render_results.json", FileAccess.ModeFlags.Write);
            file.StoreString(Json.Stringify(new Settings {
                ["renderer"] = RenderingServer.GetCurrentRenderingMethod(), ["failures"] = _failures, ["results"] = results
            }, "  "));
        }
        finally
        {
            renderer.QueueFree();
            await Frames(1);
        }
    }

    private const string GroupedShader = """
        shader_type spatial;
        uniform float ungrouped_before = 0.25;
        group_uniforms Surface;
        uniform float strength = 0.5;
        group_uniforms Surface.Details;
        uniform vec3 offset = vec3(1.0);
        group_uniforms Surface;
        uniform float roughness = 0.6;
        group_uniforms;
        uniform float ungrouped_after = 0.75;
        void fragment() { ALBEDO = vec3(strength); }
        """;

    private async Task UniformGroups()
    {
        using var registry = new ActorRegistry();
        BasicActors.register_all(registry);
        using var model = new ActorTimeline();
        var clip = model.create_actor(registry.get_definition("image_3d")!, 0)!;
        var actor = model.actor_for_id(clip.actor_id)!;
        using var shader = new Shader { Code = GroupedShader };
        var definition = registry.get_object_definition("shader_material")!;
        using var material = definition.create_object();
        material.set_value("shader_path", shader);
        actor.set_value("material", ActorObjectReference.from_object(material));
        var inspector = new ActorInspector();
        var editor = new ShaderCodeEditor();
        AddChild(inspector);
        AddChild(editor);
        string path = $"user://shader_group_material_{ActorData.new_id()}.tres";
        try
        {
            inspector.setup(model, registry);
            var panel = new VBoxContainer();
            inspector.fields!.AddChild(panel);
            var layout = inspector._shader_uniform_layout(shader, panel, actor.id, "GroupsTest");
            Check(layout.Count == 5, "Group markers are excluded from editable uniforms");
            var parents = layout.ToDictionary(entry => entry["info"].AsGodotDictionary()["name"].AsString(), entry => entry["parent"].As<Control>());
            var surface = parents["strength"];
            Check(parents["ungrouped_before"] == panel && parents["ungrouped_after"] == panel, "A bare group directive ends grouping");
            Check(surface == parents["roughness"] && surface != panel, "Reopened groups share one category");
            Check(parents["offset"].GetParent().GetParent() == surface, "Subgroups nest under the parent category");
            surface.GetParent().GetChild<Button>(0).ButtonPressed = false;
            Check(!surface.Visible, "Shader group can collapse");
            var rebuilt = new VBoxContainer();
            inspector.fields.AddChild(rebuilt);
            var rebuiltLayout = inspector._shader_uniform_layout(shader, rebuilt, actor.id, "GroupsTest");
            Check(!rebuiltLayout[1]["parent"].As<Control>().Visible, "Collapsed state survives inspector rebuild");
            inspector._add_shader_uniforms(actor, material, definition, panel);
            Check(panel.FindChild("Surface_reset", owned: false) == null, "Group header has no reset control");
            using var uniform = new StringName("strength");
            model.edit_shader_uniform(actor, material, definition, uniform, 0.9);
            Check(Mathf.IsEqualApprox(material.get_value("uniforms").AsGodotDictionary()[uniform].AsSingle(), 0.9f),
                "Group edits use the original uniform name");
            model.history.Undo();
            Check(!material.get_value("uniforms").AsGodotDictionary().ContainsKey(uniform), "Grouped edits retain normal undo");

            Check(ResourceSaver.Save(material, path) == Error.Ok, "Save a grouped material");
            inspector.inspect_file_resource(path);
            var headers = inspector.FindChildren("Category_*", "Button", owned: false).OfType<Button>().Select(header => header.Text).ToArray();
            Check(headers.Any(text => text.Contains("SURFACE", StringComparison.Ordinal)), "The file inspector displays shader groups");
            Check(headers.Any(text => text.Contains("DETAILS", StringComparison.Ordinal)), "The file inspector displays shader subgroups");

            editor.code.Text = GroupedShader;
            editor._validate_syntax();
            Check(!editor.diagnostics.Visible, "Group, subgroup and end directives validate");
            editor.code.Text = "shader_type spatial;\ngroup_uniforms Surface; uniform float strength;\nvoid fragment() { ALBEDO = vec3(strength); }";
            editor._validate_syntax();
            Check(!editor.diagnostics.Visible, "Inline group declarations validate");
            editor.code.Text = "shader_type spatial;\ngroup_uniforms Broken\n";
            editor._validate_syntax();
            Check(editor.diagnostics.Visible, "Malformed declarations produce diagnostics");
            var colors = editor.code.SyntaxHighlighter as CodeHighlighter;
            Check(colors?.GetKeywordColor("group_uniforms") == new Color("c586c0"), "The editor highlights the group keyword");
        }
        finally
        {
            model.history.ClearHistory();
            editor.QueueFree();
            inspector.QueueFree();
            await Frames(1);
            DirAccess.RemoveAbsolute(path);
        }
    }

    private async Task NaturalMaterials()
    {
        RequireGraphics();
        var viewport = new SubViewport { Size = new Vector2I(1200, 600), OwnWorld3D = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(viewport);
        try
        {
            viewport.AddChild(new WorldEnvironment { Environment = new Godot.Environment {
                BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color("18212e"),
                AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = new Color("d5e3ff"), AmbientLightEnergy = 0.55f
            } });
            viewport.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-35, -35, 0), LightEnergy = 1.1f });
            viewport.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(25, 160, 0), LightEnergy = 0.6f });
            viewport.AddChild(new Camera3D { Projection = Camera3D.ProjectionType.Orthogonal, Size = 5, Position = new Vector3(0, 0.25f, 8) });
            using var registry = new ActorRegistry();
            BasicActors.register_all(registry);
            string[] materials = { "wood/oak", "fabric/denim", "metal/hammered_metal", "stone/marble" };
            string[] names = { "Oak", "Denim", "Hammered metal", "Marble" };
            var panel = new Control();
            viewport.AddChild(panel);
            for (int index = 0; index < materials.Length; index++)
            {
                using var settings = NaturalMaterialEngine.defaults(materials[index]);
                settings["relief"] = 0.4;
                settings["parameters"].AsGodotDictionary()["seed"] = 31;
                settings["texture_size"] = 96.0;
                var material = registry.get_object_definition("natural_material")!.create_object();
                material.set_value("material_settings", settings);
                var definition = registry.get_definition("basic_shape")!;
                var actor = definition.create_actor();
                actor.set_value("shape", 1);
                actor.set_value("sphere_radius", 0.95);
                actor.set_value("sphere_height", 1.9);
                actor.set_value("material", ActorObjectReference.from_object(material));
                actor.set_value("position", new Vector3((index - 1.5f) * 2.5f, 0.8f, 0));
                var runtime = definition.create_runtime(actor)!;
                viewport.AddChild(runtime);
                using var clip = ActorClip.create(actor);
                runtime.evaluate_clip(clip, 0);
                var label = new Label { Text = names[index], Position = new Vector2(20 + index * 300, 365) };
                label.AddThemeFontSizeOverride("font_size", 18);
                panel.AddChild(label);
                var swatch = new ColorRect { Position = new Vector2(20 + index * 300, 410), Size = new Vector2(260, 160) };
                using var source = NaturalMaterialEngine.material_from_settings(settings);
                swatch.Material = TextureMaterialRenderer.material(source, swatch.Size);
                panel.AddChild(swatch);
            }
            ulong start = Time.GetTicksUsec();
            await Frames(8, rendered: true);
            double warmup = (Time.GetTicksUsec() - start) / 1000.0;
            start = Time.GetTicksUsec();
            await Frames(30, rendered: true);
            GD.Print($"NATURAL_MATERIAL_SCENE_RENDER warmup_ms={warmup:F2} warm_frame_ms={(Time.GetTicksUsec() - start) / 30000.0:F2}");
            using var image = viewport.GetTexture().GetImage();
            Check(image.GetSize() == new Vector2I(1200, 600) && image.SavePng("user://natural_scene_surfaces.png") == Error.Ok,
                "Natural material spheres and swatches render together");
            var fingerprints = Enumerable.Range(0, 4).Select(index => image.GetPixel(130 + index * 300, 490)).Distinct().Count();
            Check(fingerprints == 4, "Rendered material swatches have distinct colors");
        }
        finally
        {
            viewport.QueueFree();
            await Frames(1);
        }
    }

    private async Task TimelineTime()
    {
        const string source = """
            shader_type spatial;
            render_mode unshaded;
            // TIME should stay in this comment.
            /* TIME should stay here too. */
            uniform float TIMELINE = 1.0;
            void fragment() { ALBEDO = vec3(TIME / 5.0); }
            """;
        using var prepared = ActorShaderTime.prepare(source);
        string transformed = prepared["code"].AsString();
        string uniform = prepared["uniform"].AsString();
        Check(source.Contains("vec3(TIME / 5.0)", StringComparison.Ordinal), "Authored source is preserved");
        Check(transformed.Contains($"vec3({uniform} / 5.0)", StringComparison.Ordinal), "Runtime shader substitutes standalone TIME");
        Check(transformed.Contains("// TIME", StringComparison.Ordinal) && transformed.Contains("/* TIME", StringComparison.Ordinal) &&
            transformed.Contains("TIMELINE", StringComparison.Ordinal), "Comments and longer identifiers stay intact");
        Check(transformed.Contains($"uniform float {uniform};", StringComparison.Ordinal), "Runtime declares its timeline uniform");
        const string staticShader = "shader_type spatial; void fragment() { ALBEDO = vec3(0.5); }";
        Check(ActorShaderTime.prepare(staticShader)["code"].AsString() == staticShader, "Shaders without TIME stay intact");
        using var colliding = ActorShaderTime.prepare("shader_type spatial; uniform float kiwi_timeline_time; void fragment() { ALBEDO = vec3(TIME); }");
        Check(colliding["uniform"].AsString() != "kiwi_timeline_time", "Generated uniform avoids an existing name");

        using var registry = new ActorRegistry();
        BasicActors.register_all(registry);
        using var shader = new Shader { Code = source };
        var shaderDefinition = registry.get_object_definition("shader_material")!;
        using var materialData = shaderDefinition.create_object();
        materialData.set_value("shader_path", shader);
        var shape = registry.get_definition("basic_shape")!;
        using var actor = shape.create_actor();
        actor.set_value("material", ActorObjectReference.from_object(materialData));
        var runtime = (BasicActorRuntime)shape.create_runtime(actor)!;
        AddChild(runtime);
        SubViewport? viewport = null;
        try
        {
            using var clip = ActorClip.create(actor);
            runtime.evaluate_clip(clip, 2.25);
            var material = runtime.shader_material;
            Check(material != null && material.Shader != shader && shader.Code == source, "Runtime transforms a private shader resource");
            Check(material != null && Mathf.IsEqualApprox(material.GetShaderParameter(uniform).AsSingle(), 2.25f),
                "Shader receives current timeline time");
            runtime.evaluate_clip(clip, 3.75);
            Check(material == runtime.shader_material && Mathf.IsEqualApprox(material!.GetShaderParameter(uniform).AsSingle(), 3.75f),
                "Scrubbing updates the uniform on the same shader material");

            using var authoredSky = new Shader { Code = "shader_type sky; void sky() { COLOR = vec3(TIME); }" };
            using var skyData = shaderDefinition.create_object();
            skyData.set_value("shader_path", authoredSky);
            using var sky = runtime._create_shader_material(skyData);
            string skyUniform = sky?.GetMeta("kiwi_time_uniform", "").AsString() ?? "";
            Check(skyUniform.Length > 0 && sky!.Shader.Code.Contains($"vec3({skyUniform})", StringComparison.Ordinal), "Sky shaders get timeline time");
            using var resource = new Godot.Environment { Sky = new Sky { SkyMaterial = sky } };
            runtime._world_environment_resource = resource;
            runtime.set_timeline_time(1.5);
            Check(sky != null && Mathf.IsEqualApprox(sky.GetShaderParameter(skyUniform).AsSingle(), 1.5f), "Sky material receives timeline time");
            runtime._world_environment_resource = null;
            using var environmentData = registry.get_object_definition("environment")!.create_object();
            environmentData.set_value("background_mode", 3);
            environmentData.set_value("sky_material", ActorObjectReference.from_object(skyData));
            var world = registry.get_definition("world_environment")!;
            using var worldActor = world.create_actor();
            worldActor.set_value("environment", ActorObjectReference.from_object(environmentData));
            var worldRuntime = (BasicActorRuntime)world.create_runtime(worldActor)!;
            AddChild(worldRuntime);
            try
            {
                using var worldClip = ActorClip.create(worldActor);
                worldRuntime.evaluate_clip(worldClip, 1.5);
                var process = RenderingServer.GetCurrentRenderingMethod() == "gl_compatibility"
                    ? Sky.ProcessModeEnum.Incremental : Sky.ProcessModeEnum.Realtime;
                Check(worldRuntime._world_environment_resource?.Sky?.ProcessMode == process,
                    "Animated sky uses the active renderer's radiance update mode");
            }
            finally { worldRuntime.Free(); }

            if (DisplayServer.GetName() == "headless") return;
            viewport = new SubViewport { Size = new Vector2I(64, 64), OwnWorld3D = true,
                RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
            AddChild(viewport);
            viewport.AddChild(new Camera3D { Position = new Vector3(0, 0, 3), Current = true });
            actor.set_value("position", Vector3.Zero);
            runtime.Reparent(viewport, keepGlobalTransform: false);
            async Task<float> RenderAt(double time)
            {
                runtime.evaluate_clip(clip, time);
                await Frames(2, rendered: true);
                using var image = viewport.GetTexture().GetImage();
                return image.GetPixel(32, 32).R;
            }
            float dark = await RenderAt(0);
            float bright = await RenderAt(4);
            Check(bright > dark + 0.3f, $"Rendered center pixels brighten as shader time advances ({dark:F2} to {bright:F2})");
        }
        finally
        {
            if (viewport != null) viewport.QueueFree();
            else runtime.QueueFree();
            await Frames(1);
        }
    }
}
