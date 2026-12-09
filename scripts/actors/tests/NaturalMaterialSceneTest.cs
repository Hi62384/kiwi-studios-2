using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class NaturalMaterialSceneTest : Node
{
    [Export] public bool Browser { get; set; }
    private int _checks;
    private int _failures;
    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async Task Frame() => await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);

    private async void Run()
    {
        try
        {
            using var registry = new ActorRegistry();
            Check(BasicActors.register_all(registry), "The catalog includes Natural Material");
            if (Browser) await SharedBrowser(registry);
            else await SceneMaterial(registry);
        }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            _failures++;
        }
        for (int frame = 0; frame < 3; frame++)
        {
            await Frame();
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        GD.Print($"NATURAL_MATERIAL_SCENE browser={Browser} checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private static Settings MaterialSettings(ActorObjectData resource) => resource.get_value("material_settings").AsGodotDictionary();
    private static Settings Parameters(Settings material) => material["parameters"].AsGodotDictionary();
    private static void Apply(ActorObjectData asset, Settings settings) => asset.set_value("material_settings", settings);
    private static ActorNaturalMaterialEditor? Editor(ActorInspector inspector) =>
        inspector.FindChildren("NaturalMaterialEditor", owned: false).OfType<ActorNaturalMaterialEditor>()
            .FirstOrDefault(item => !item.IsQueuedForDeletion());

    private async Task SceneMaterial(ActorRegistry registry)
    {
        var definition = registry.get_object_definition("natural_material")!;
        Check(definition.base_type.ToString() == "material", "Natural Material extends ordinary surface slots");
        Check(registry.object_definitions_for("material").Count == 3, "Surface slots offer three material types");
        using var asset = definition.create_object();
        using var original = NaturalMaterialEngine.defaults("wood/oak");
        Parameters(original)["seed"] = 631;
        original["rotation"] = 23.0;
        original["texture_size"] = 77.0;
        original["relief"] = 0.4;
        Apply(asset, original);
        using var reference = ActorObjectReference.from_object(asset);
        foreach (string type in new[] { "basic_shape", "basic_mesh", "image_3d" })
        {
            var builder = registry.get_definition(type)!;
            Check(builder.find_property("material")!.accepts(reference), $"{type} accepts Natural Material");
            var actor = builder.create_actor();
            if (type == "basic_mesh") actor.set_value("mesh_path", new BoxMesh());
            actor.set_value("material", reference);
            var runtime = builder.create_runtime(actor)!;
            AddChild(runtime);
            try
            {
                using var clip = ActorClip.create(actor);
                void Render(double time) => runtime.evaluate_clip(clip, time);
                Render(0);
                var mesh = runtime.FindChildren("*", "MeshInstance3D", owned: false).OfType<MeshInstance3D>().FirstOrDefault();
                var material = mesh?.MaterialOverride as ShaderMaterial;
                Check(material != null, $"{type} renders the procedural material");
                if (mesh == null || material == null) continue;
                Variant Uniform(string name) => material.GetShaderParameter(name);
                bool Near(string name, double expected) => Mathf.IsEqualApprox(Uniform(name).AsDouble(), expected);
                Check(material.Shader != null, "The actual spatial shader is assigned");
                Check(Near("texture_size", 77), "Material size reaches the renderer independently of geometry");
                Check(Near("angle", Mathf.DegToRad(23.0)), "Material rotation reaches the shader");
                Check(Near("relief", 0.4), "Height-derived relief reaches the shader");
                Render(0.2);
                Check(mesh.MaterialOverride == material, "Pausing or advancing unchanged material reuses the GPU allocation");
                using var edited = original.Duplicate(true);
                var color = new Color("2b4d66");
                Parameters(edited)["primary"] = color;
                Parameters(edited)["roughness"] = 0.27;
                edited["mapping"] = "triplanar";
                edited["metallic"] = 0.6;
                Apply(asset, edited);
                Render(0.4);
                Check(mesh.MaterialOverride == material, "Parameter changes update the same material");
                Check(runtime.Get("_natural_settings").AsGodotDictionary().RecursiveEqual(edited), "Renderer consumes current settings");
                Check(Uniform("primary").AsColor() == color && Uniform("triplanar").AsBool(), "Live editing updates color and projection");
                Check(Near("roughness", 0.27) && Near("metallic_override", 0.6), "Live editing updates roughness and metallic");
                Apply(asset, original);
                ActorObjectReference BuiltIn(string name) => ActorObjectReference.from_object(registry.get_object_definition(name)!.create_object());
                actor.set_value("material", BuiltIn("material"));
                Render(0.6);
                Check(mesh.MaterialOverride is StandardMaterial3D, "Ordinary materials still work after a procedural material");
                actor.set_value("material", BuiltIn("shader_material"));
                Render(0.8);
                Check(mesh.MaterialOverride is ShaderMaterial && mesh.MaterialOverride != material, "Custom shader material remains independently available");
            }
            finally { runtime.Free(); }
        }
        foreach (string type in new[] { "camera_3d", "fog_volume" })
            Check(registry.get_definition(type)!.find_property("material")?.accepts(reference) == false, $"{type} rejects incompatible materials");
        Check(registry.get_object_definition("environment")!.find_property("sky_material")?.accepts(reference) == false, "Sky slots reject surface materials");
        using var copied = reference.make_unique() ?? throw new InvalidOperationException("Material duplication did not produce an embedded copy.");
        using var denim = NaturalMaterialEngine.defaults("fabric/denim");
        Apply(copied.embedded!, denim);
        Check(MaterialSettings(asset).RecursiveEqual(original), "Making a unique copy isolates changes");
        using var editable = NaturalMaterialEngine.material_from_settings(original);
        Check(NaturalMaterialEngine.settings_from_material(editable).RecursiveEqual(NaturalMaterialEngine.normalize(original)),
            "Image and Scene share one native material representation");
        var shape = registry.get_definition("basic_shape")!;
        const string scenePath = "user://natural_material_scene_test.tres", materialPath = "user://natural_material_test_asset.tres";
        try
        {
            using var scene = new ActorSceneData();
            var entry = shape.create_actor();
            entry.set_value("material", reference);
            scene.actors.Add(entry);
            Check(ResourceSaver.Save(scene, scenePath) == Error.Ok, "The scene saves an embedded Natural Material");
            using var reopened = ResourceLoader.Load<ActorSceneData>(scenePath, cacheMode: ResourceLoader.CacheMode.Ignore);
            var restored = reopened?.actors[0].get_value("material").As<ActorObjectReference>().resolve();
            Check(restored != null && MaterialSettings(restored).RecursiveEqual(original), "Reopening preserves all material settings");
            Check(ResourceSaver.Save(asset, materialPath) == Error.Ok, "A reusable material saves independently");
            using var linked = ActorObjectReference.from_asset(materialPath, "natural_material");
            Check(linked.resolve(Callable.From<string, Resource>(path => GD.Load<Resource>(path))) != null,
                "Existing asset references resolve a saved natural material");
        }
        finally
        {
            DirAccess.RemoveAbsolute(materialPath);
            DirAccess.RemoveAbsolute(scenePath);
        }
        using var model = new ActorTimeline();
        model.create_actor(shape, 0);
        var selected = model.selected_actor()!;
        model.edit_property(selected, shape, "material", reference);
        var owned = selected.get_value("material").As<ActorObjectReference>().embedded!;
        model.edit_object_property(selected, owned, definition, "material_settings", denim);
        Check(MaterialSettings(owned).RecursiveEqual(denim), "Material edits commit to the active actor");
        model.undo();
        Check(MaterialSettings(owned).RecursiveEqual(original), "Undo restores every authored parameter");
        model.redo();
        Check(MaterialSettings(owned).RecursiveEqual(denim), "Redo restores the material edit");
        var inspector = new ActorInspector();
        AddChild(inspector);
        try
        {
            inspector.setup(model, registry);
            var editor = Editor(inspector);
            Check(editor != null, "Actor inspector opens the shared natural material editor");
            if (editor == null) return;
            Check(editor.FindChild("natural_material_browse", true, false) != null, "The inspector can open the shared browser");
            Check(editor.FindChild("NaturalMaterialPreview", true, false) is ColorRect { Material: ShaderMaterial },
                "The swatch uses the actual procedural shader");
            editor._change("mapping", "triplanar");
            Check(MaterialSettings(owned)["mapping"].AsString() == "triplanar", "Continuous changes preview immediately");
            editor._finish_edit();
            model.undo();
            Check(MaterialSettings(owned)["mapping"].AsString() == "uv", "One undo removes the continuous edit");
            model.redo();
            Check(MaterialSettings(owned)["mapping"].AsString() == "triplanar", "Redo restores the live surface settings");
        }
        finally
        {
            inspector.QueueFree();
            await Frame();
            model.history.ClearHistory();
        }
    }

    private async Task SharedBrowser(ActorRegistry registry)
    {
        GetTree().Root.Size = new Vector2I(1280, 800);
        GetTree().Root.ContentScaleSize = new Vector2I(1280, 800);
        var host = new Control { Name = "SceneWorkspace" };
        AddChild(host);
        host.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var backdrop = new ColorRect { Color = new Color("15212d"), MouseFilter = Control.MouseFilterEnum.Ignore };
        host.AddChild(backdrop);
        backdrop.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);
        var container = new SubViewportContainer { Position = new Vector2(440, 120), Size = new Vector2(430, 470), Stretch = true };
        host.AddChild(container);
        var scene = new SubViewport { Size = new Vector2I(430, 470), OwnWorld3D = true, RenderTargetUpdateMode = SubViewport.UpdateMode.Always };
        container.AddChild(scene);
        scene.AddChild(new WorldEnvironment { Environment = new Godot.Environment
        {
            BackgroundMode = Godot.Environment.BGMode.Color, BackgroundColor = new Color("15212d"),
            AmbientLightSource = Godot.Environment.AmbientSource.Color, AmbientLightColor = Colors.White, AmbientLightEnergy = 0.55f
        } });
        scene.AddChild(new DirectionalLight3D { RotationDegrees = new Vector3(-35, -30, 0) });
        scene.AddChild(new Camera3D { Position = Vector3.Back * 4, Projection = Camera3D.ProjectionType.Orthogonal, Size = 2.8f, Current = true });
        using var model = new ActorTimeline();
        var builder = registry.get_definition("basic_shape")!;
        var clip = model.create_actor(builder, 0)!;
        var actor = model.selected_actor()!;
        actor.set_value("shape", 1);
        actor.set_value("sphere_radius", 0.9);
        actor.set_value("sphere_height", 1.8);
        using var asset = registry.get_object_definition("natural_material")!.create_object();
        Apply(asset, NaturalMaterialEngine.defaults("wood/oak"));
        actor.set_value("material", ActorObjectReference.from_object(asset));
        var runtime = builder.create_runtime(actor)!;
        scene.AddChild(runtime);
        void Update() => runtime.evaluate_clip(clip, 0);
        Update();
        model.changed += Update;
        var inspector = new ActorInspector { Position = new Vector2(12, 12), Size = new Vector2(420, 760) };
        host.AddChild(inspector);
        inspector.setup(model, registry);
        const string path = "user://material_browser_file.tres";
        string preset = "";
        try
        {
            var editor = Editor(inspector);
            Check(editor != null, "Scene inspector exposes the natural material editor");
            if (editor == null) return;
            editor._open_browser();
            var initial = editor._browser;
            Check(initial is PanelContainer && initial.GetParent() == host, "Scene opens a nonmodal dock in the current workspace");
            host.Hide();
            Check(initial?.IsVisibleInTree() == false, "Leaving the scene hides the dock");
            host.Show();
            editor._open_browser();
            Check(editor._browser == initial, "Reopening the live dock reuses it");
            initial!.Call("close");
            editor._open_browser();
            var browser = editor._browser!;
            Check(browser != initial, "A just-closed dock can be reopened immediately");
            using var denim = NaturalMaterialEngine.material_from_settings(NaturalMaterialEngine.defaults("fabric/denim"));
            denim.parameters["seed"] = 313;
            denim.parameters["primary"] = new Color("215b70");
            denim.texture_size = 85;
            browser.Call("set_material_value", denim);
            browser.Call("changed");
            string MaterialId() => MaterialSettings(asset)["material_id"].AsString();
            KiwiTextureMaterial BrowserValue() => browser.Get("value").As<KiwiTextureMaterial>();
            Check(MaterialId() == "fabric/denim" && runtime.Get("_natural_settings").AsGodotDictionary()["material_id"].AsString() == "fabric/denim",
                "Browser changes immediately update the scene object and its runtime");
            Check(Parameters(MaterialSettings(asset))["seed"].AsInt32() == 313, "Material seed transfers with the browser edit");
            browser.EmitSignal("edit_committed");
            model.undo();
            Check(MaterialId() == "wood/oak" && BrowserValue().material_id == "wood/oak", "Undo updates the scene and the open browser");
            model.redo();
            Check(BrowserValue().material_id == "fabric/denim", "Redo updates the open browser");
            preset = NaturalMaterialPresets.save_material(denim);
            using var restored = NaturalMaterialPresets.load_material(preset);
            Check(preset.Length > 0 && restored?.texture_size == 85 && restored.parameters["seed"].AsInt32() == 313,
                "A shared preset restores the same material-specific settings");
            if (restored != null)
            {
                restored.parameters["seed"] = 1;
                using var saved = NaturalMaterialPresets.load_material(preset);
                Check(saved?.parameters["seed"].AsInt32() == 313, "Local edits leave the stored preset intact");
            }
            if (DisplayServer.GetName() != "headless")
            {
                for (int frame = 0; frame < 6; frame++) await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
                using var image = GetTree().Root.GetTexture().GetImage();
                Check(image.SavePng("user://natural_material_browser.png") == Error.Ok, "Actual dock and material preview render");
            }
            Check(ResourceSaver.Save(asset, path) == Error.Ok, "The material can be saved as a reusable resource");
            inspector.inspect_file_resource(path);
            await Frame();
            var file = Editor(inspector);
            Check(file?.FindChild("NaturalMaterialOwnership", true, false) is Label label && label.Text.StartsWith("Saved resource", StringComparison.Ordinal),
                "The file editor identifies shared-resource ownership");
            if (file == null) return;
            file._change("texture_size", 143.0);
            file._finish_edit();
            double FileSize()
            {
                using var saved = ResourceLoader.Load<ActorObjectData>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
                return MaterialSettings(saved)["texture_size"].AsDouble();
            }
            Check(FileSize() == 143, "File edit commits the shared setting to disk");
            model.undo();
            Check(FileSize() == 85, "Undo restores the previous value on disk");
            if (IsInstanceValid(browser) && !browser.IsQueuedForDeletion()) browser.Call("close");
        }
        finally
        {
            model.changed -= Update;
            host.QueueFree();
            await Frame();
            model.history.ClearHistory();
            if (preset.Length > 0) NaturalMaterialPresets.remove(preset);
            DirAccess.RemoveAbsolute(path);
        }
    }
}
