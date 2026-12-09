using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class ShaderLibraryBrowserTest : Node
{
    [Export] public bool FullUi { get; set; }
    private int _checks;
    private int _failures;

    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async Task Frames(int count = 1)
    {
        for (int i = 0; i < count; i++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async void Run()
    {
        try
        {
            if (FullUi) await Workspace();
            else await BrowserModel();
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            _failures++;
        }
        for (int i = 0; i < 3; i++)
        {
            await Frames();
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        GD.Print($"SHADER_LIBRARY_BROWSER ui={FullUi} checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private async Task BrowserModel()
    {
        var sample = new Settings
        {
            ["id"] = "flow", ["name"] = "Flowing Water", ["description"] = "Moving river surface", ["category"] = "Water",
            ["tags"] = new[] { "ripple", "animated" }, ["shader_type"] = "spatial", ["template"] = false
        };
        bool Match(string query = "", string type = "", string category = "", bool template = false, int collection = 0,
            string[]? favorites = null, string[]? recent = null) =>
            ShaderSampleBrowser.matches(sample, query, type, category, template, collection, favorites ?? Array.Empty<string>(), recent ?? Array.Empty<string>());
        Check(Match("water ripple", "spatial", "Water"), "Search joins category and tag terms");
        Check(!Match("water", "canvas_item"), "Type filter rejects incompatible entries");
        Check(!Match("water", template: true), "Samples and templates use separate catalogs");
        Check(!Match(collection: 1), "Favorites excludes unstarred samples");
        Check(Match(collection: 1, favorites: new[] { "flow" }), "Favorites retains starred samples");
        Check(Match(collection: 2, recent: new[] { "flow" }), "Recent includes used samples");
        using var registry = new ActorRegistry();
        BasicActors.register_all(registry);
        using var model = new ActorTimeline();
        Settings Target(string kind) => ShaderSampleApplication.target_for_model(model, registry, kind);
        Check(!Target("spatial").ContainsKey("actor"), "Apply requires an actor selection");
        var shape = registry.get_definition("basic_shape")!;
        var clip = model.create_actor(shape, 0)!;
        var actor = model.actor_for_id(clip.actor_id)!;
        Check(!Target("canvas_item").ContainsKey("actor"), "Spatial surfaces reject canvas shaders");
        Check(!Target("fog").ContainsKey("actor"), "Spatial surfaces reject fog shaders");
        Check(!Target("particles").ContainsKey("actor"), "Surface actors reject particle process shaders");
        var spatial = Target("spatial");
        Check(spatial.ContainsKey("actor"), "Surfaces accept compatible spatial samples");
        Variant original = actor.get_value("material");
        const string code = "shader_type spatial; void fragment(){ALBEDO=vec3(0.3,0.8,0.5);}";
        Check(ShaderSampleApplication.apply_to_target(spatial, code, "Test") == "", "Apply runs through the actor model");
        ActorObjectData? Resolve(ActorData owner, string property) =>
            owner.get_value(property).AsGodotObject() is ActorObjectReference reference ? ActorAnimation.resolve_reference(reference) : null;
        var material = Resolve(actor, "material");
        var shader = material?.get_value("shader_path").AsGodotObject() as Shader;
        Check(shader != null, "Apply embeds a fresh editable shader resource");
        Check(shader?.Code == code, "The applied source is complete");
        model.history.Undo();
        Check(actor.get_value("material").AsGodotObject() == original.AsGodotObject(), "Undo restores the exact original material reference");
        model.history.Redo();
        Check(Resolve(actor, "material") != null, "Redo restores the sample material");
        await ParticleProcessSamples(model, registry);
        var skyDefinition = registry.get_definition("world_environment")!;
        var skyClip = model.create_actor(skyDefinition, 0)!;
        var skyActor = model.actor_for_id(skyClip.actor_id)!;
        var sky = Target("sky");
        var previousEnvironment = skyActor.get_value("environment");
        Check(sky.ContainsKey("actor") && !Target("spatial").ContainsKey("actor"), "Environment actor accepts only the appropriate shader kind");
        const string skyCode = "shader_type sky; void sky(){COLOR=vec3(0.3,0.5,0.8);}";
        Check(ShaderSampleApplication.apply_to_target(sky, skyCode, "Test Sky") == "", "The sky sample applies through the environment slot");
        var data = Resolve(skyActor, "environment")!;
        Check(data.get_value("background_mode").AsInt32() == 3, "Applying a sky selects shader background mode");
        var skyMaterial = ActorAnimation.resolve_reference(data.get_value("sky_material").As<ActorObjectReference>());
        Check(skyMaterial?.type_id.ToString() == "shader_material" &&
            skyMaterial.get_value("shader_path").As<Shader>().Code == skyCode, "The existing sky material slot receives the sample source");
        var runtime = (BasicActorRuntime)skyDefinition.create_runtime(skyActor)!;
        AddChild(runtime);
        try
        {
            using var environment = new Godot.Environment();
            runtime._apply_environment_background(environment, data);
            Check(environment.Sky?.SkyMaterial is ShaderMaterial material3d && material3d.Shader.GetMode() == Shader.Mode.Sky,
                "The running actor uses an actual sky shader material");
            model.history.Undo();
            Check(skyActor.get_value("environment").AsGodotObject() == previousEnvironment.AsGodotObject(), "Sky undo restores the previous environment");
            using var assets = new ShaderPreviewAssets();
            using var testImage = assets.test_texture().GetImage();
            Check(testImage.GetWidth() == 192 && testImage.GetPixel(0, 0).A < 0.01f, "Canvas preview includes transparent edges");
            var popup = new ShaderDocumentationPopup();
            AddChild(popup);
            Check(popup.sections.TabCount == 3 && popup.documentation_body != null, "Documentation, samples and templates are available together");
            popup.QueueFree();
        }
        finally
        {
            runtime.QueueFree();
            model.history.ClearHistory();
            await Frames();
        }
    }

    private async Task ParticleProcessSamples(ActorTimeline model, ActorRegistry registry)
    {
        const string code = """
            shader_type particles;
            uniform float distance = 1.0;
            void start() {
                TRANSFORM = EMISSION_TRANSFORM;
                TRANSFORM[3].x += distance + TIME;
                COLOR = vec4(1.0);
            }
            """;
        var viewport = new SubViewport { OwnWorld3D = true, Size = new Vector2I(80, 64), RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        AddChild(viewport);
        try
        {
            var camera = new Camera3D { Position = Vector3.Back * 8 };
            viewport.AddChild(camera);
            camera.MakeCurrent();
            foreach (string kind in new[] { "particles_2d", "particles_3d" })
            {
                var definition = registry.get_definition(kind)!;
                var clip = model.create_actor(definition, 0, new Settings { ["amount"] = 1, ["explosiveness"] = 1.0 })!;
                var actor = model.actor_for_id(clip.actor_id)!;
                using var target = ShaderSampleApplication.target_for_model(model, registry, "particles");
                string result = ShaderSampleApplication.apply_to_target(target, code, "GPU process test");
                Check(result.Length == 0, $"A library sample applies to the {kind} process slot");
                if (result.Length > 0) continue;
                var reference = actor.get_value("process_shader").As<ActorObjectReference>();
                var editable = ActorAnimation.resolve_reference(reference)!;
                editable.set_value("uniforms", new Settings { [new StringName("distance")] = 2.5 });
                var runtime = (ActorRuntime)definition.create_runtime(actor)!;
                viewport.AddChild(runtime);
                double sampleTime = clip.start_time + .25;
                runtime.evaluate_clip(clip, sampleTime);
                Node emitter = kind == "particles_3d" ? ((BasicActorRuntime)runtime).content! : ((ActorUIRuntime)runtime).particles_2d!;
                var selected = emitter.Get("process_material").AsGodotObject() as ShaderMaterial;
                Check(selected?.Shader?.GetMode() == Shader.Mode.Particles &&
                    Mathf.IsEqualApprox(selected.GetShaderParameter("distance").AsDouble(), 2.5) &&
                    Mathf.IsEqualApprox(selected.GetShaderParameter("kiwi_timeline_time").AsDouble(), sampleTime),
                    $"The running {kind} emitter receives process uniforms and scene time");
                if (emitter is GpuParticles3D native && RenderingServer.GetCurrentRenderingMethod() == "forward_plus" && DisplayServer.GetName() != "headless")
                {
                    native.SpeedScale = 0;
                    native.Restart(true);
                    native.RequestParticlesProcess(.2f);
                    for (int frame = 0; frame < 8; frame++)
                        await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                    float position = native.CaptureAabb().GetCenter().X;
                    Check(Math.Abs(position - (2.5 + sampleTime)) < .075, $"The GPU runs the applied process shader ({position:F2})");
                }
                model.history.Undo();
                runtime.evaluate_clip(clip, sampleTime);
                Check(emitter.Get("process_material").AsGodotObject() is ParticleProcessMaterial, $"Process shader undo restores the standard {kind} emitter");
                viewport.RemoveChild(runtime);
                runtime.QueueFree();
            }
        }
        finally { viewport.QueueFree(); }
    }

    private async Task Workspace()
    {
        GetTree().Root.Size = new Vector2I(1300, 850);
        const string preferences = "user://shader_library_ui_test.cfg", copy = "user://shader_library_ui_copy.gdshader";
        var browser = new ShaderSampleBrowser { preferences_path = preferences };
        AddChild(browser);
        browser.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        async Task WaitForSelection()
        {
            for (int frame = 0; frame < 120 && (browser._selection_busy || browser._thumbnail_busy); frame++) await Frames();
        }
        try
        {
            await WaitForSelection();
            int samples = browser._cards.Count;
            Check(samples >= 100, "Full shader catalog loads");
            Check(browser.GetChildren().OfType<SubViewport>().Count() == 2, "The browser reuses two rendering targets");
            browser.search.Text = "water";
            browser.refresh();
            Check(browser._cards.Count >= 3 && browser._cards.Count < samples, "Search filters actual water samples");
            browser.type_filter.Select(2);
            browser.refresh();
            Check(browser._cards.Count > 0 && browser._cards.Values.All(card =>
                card.AsGodotDictionary()["entry"].AsGodotDictionary()["shader_type"].AsString() == "spatial"), "Type and text search apply together");
            browser.type_filter.Select(0);
            browser.search.Text = "";
            browser.set_templates(true);
            Check(browser._cards.Count >= 20, "Templates have their own catalog");
            browser.set_templates(false);
            await WaitForSelection();
            using var selected = browser.selected.Duplicate(true);
            string id = selected["id"].AsString();
            string source = ShaderSampleCatalog.get_code(selected);
            browser.favorites = Array.Empty<string>();
            browser.recent = Array.Empty<string>();
            browser._toggle_favorite();
            browser._mark_used();
            using var config = new ConfigFile();
            Check(config.Load(preferences) == Error.Ok && config.GetValue("library", "favorites").AsStringArray().Contains(id), "Favorites are persisted to disk");
            browser.favorites = Array.Empty<string>();
            browser.recent = Array.Empty<string>();
            browser._load_preferences();
            Check(browser.favorites.Contains(id) && browser.recent.Contains(id), "Favorites and recent use both survive reopening");
            string copied = "";
            browser.CopyText = _ => false;
            browser._copy();
            Check(browser.status.Text.Contains("Clipboard is busy", StringComparison.Ordinal),
                "Copy Code shows a recoverable message when the clipboard is busy");
            browser.CopyText = value => { copied = value; return true; };
            browser._copy();
            Check(copied == source && browser.status.Text.Contains("copied", StringComparison.Ordinal),
                "Copy Code passes the complete source to the platform clipboard");
            if (DisplayServer.GetName() != "headless")
            {
                await Frames(100);
                await WaitForSelection();
                Check(browser._textures.Count > 0 && Godot.FileAccess.FileExists(ShaderSampleBrowser.CACHE + browser._cache_key(selected) + ".png"),
                    "Lazy thumbnails capture real pixels and cache the result");
            }
            var tabs = new SampleTestTabs();
            AddChild(tabs);
            tabs.AddToGroup("actor_scene_tabs");
            var editor = new ShaderCodeEditor { dedicated_mode = true, auto_save_enabled = false };
            AddChild(editor);
            editor.Hide();
            var rejected = ShaderSampleCatalog.get_entries().Where(entry =>
            {
                editor.code.Text = entry["source"].AsString();
                editor._validate_syntax();
                return editor.diagnostics.Visible;
            }).Select(entry => entry["id"].AsString()).ToArray();
            Check(rejected.Length == 0, $"All {samples} complete library samples pass editor syntax checks ({string.Join(", ", rejected)})");
            using var original = new Shader { Code = "shader_type spatial; void fragment(){ALBEDO=vec3(0.4);}" };
            editor.current_shader = original;
            editor.code.Text = "shader_type spatial; void fragment(){ALBEDO=vec3(0.9);} // unsaved";
            string before = editor.code.Text;
            editor._open_library_sample(selected);
            Check(tabs.opened != null && tabs.opened != original && tabs.opened.Code == source, "Opening a sample creates a new complete shader resource");
            Check(editor.code.Text == before && !original.Code.Contains("unsaved", StringComparison.Ordinal), "Opening a sample preserves existing unsaved editor text");
            Check(ShaderSampleBrowser.write_shader_copy(copy, source) == Error.Ok, "Create Shader File writes a project copy");
            using var saved = ResourceLoader.Load<Shader>(copy, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved?.Code == source, "The new file loads as the full shader");
            Check(ShaderSampleBrowser.write_shader_copy(selected["path"].AsString(), source) == Error.Unauthorized, "Library originals cannot be overwritten");

            var workspace = new KiwiShaderWorkspace();
            AddChild(workspace);
            using var particles = new Shader { Code = "shader_type particles; uniform float speed=1.0; void start(){VELOCITY=vec3(0.0,speed,0.0);}" };
            workspace.open_source(particles);
            Check(workspace.particle_preview.Visible && workspace.particle_preview.Emitting && !workspace.mesh_holder.Visible &&
                (workspace.particle_preview.ProcessMaterial as ShaderMaterial)?.Shader.Code == particles.Code, "Particle programs preview on real emitting particles");
            workspace._set_preview_parameter("speed", 2.0);
            Check(workspace.particle_material.GetShaderParameter("speed").AsDouble() == 2.0, "Particle parameters update the preview live");
            using var screen = new Shader { Code = "shader_type canvas_item; uniform sampler2D screen_texture: hint_screen_texture; void fragment(){COLOR=texture(screen_texture,SCREEN_UV);}" };
            workspace.open_source(screen);
            Check(workspace.canvas_preview_background.Visible && workspace.canvas_preview.Size == (Vector2)workspace.viewport.Size,
                "Canvas postprocessing samples a full-size screen-input preview");
            workspace.Hide();
            Check(workspace.viewport.RenderTargetUpdateMode == SubViewport.UpdateMode.Disabled, "The hidden workspace releases viewport updates");
            workspace.QueueFree();
            editor.QueueFree();
            tabs.QueueFree();
        }
        finally
        {
            browser.QueueFree();
            DirAccess.RemoveAbsolute(preferences);
            DirAccess.RemoveAbsolute(copy);
            await Frames(3);
        }
    }
}

internal partial class SampleTestTabs : Node
{
    public Node? shader_workspace { get; set; }
    public Shader? opened { get; private set; }

    public bool open_shader(Shader input)
    {
        opened = input;
        return true;
    }
}
