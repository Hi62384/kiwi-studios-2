using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class SceneDataWorkflowTest
{
    private async Task ShaderTabs(string folder)
    {
        int original = _tabs.documents.Count;
        _tabs.new_shader();
        await Frames();
        int shaderTab = _tabs.CurrentTab;
        var shader = (KiwiShaderWorkspace)_tabs.shader_workspace!;
        var code = (ShaderCodeEditor)shader.editor;
        Check(_tabs.documents.Count == original + 1 && Tab["type"].AsString() == "shader" && shader.Visible && !_workspace.Visible,
            "New Shader Editor opens a first-class workspace");
        Check(shader.viewport.OwnWorld3D && shader.mesh_holder.GetChildCount() > 0 && code.code.Text.Contains("shader_type spatial"), "Shader preview owns an isolated world and a live model");
        Check(code.dedicated_mode && !code.workspace_picker.Visible && !code.scene_tree.Visible && code.shader_workspace.Visible, "Dedicated shader workspace has no Scene Tree");
        Check(shader.HasNode("ShaderWorkspaceRoot/PreviewSettings") && shader.HasNode("ShaderWorkspaceRoot/ShaderWorkspaceSplit/ViewportColumn") &&
            shader.GetNode("ShaderWorkspaceRoot/ShaderWorkspaceSplit/ShaderSideColumn") is VSplitContainer &&
            shader.HasNode("ShaderWorkspaceRoot/ShaderWorkspaceSplit/ShaderSideColumn/ShaderCodePanel"), "Preview settings span the top and code shares a resizable side column");
        Check(shader.environment_node.Environment?.Sky?.SkyMaterial is PanoramaSkyMaterial { Panorama: not null }, "Studio uses a textured panorama environment");
        var previewEnvironment = shader.environment_node.Environment!;
        var previewPanorama = previewEnvironment.Sky;
        void Edit(string text)
        {
            code.code.Text = text;
            code.code.EmitSignal(TextEdit.SignalName.TextChanged);
        }
        T Field<T>(string name) where T : Node => (T)shader.parameters_list.FindChild(name, true, false);
        const string spatial = "shader_type spatial;\nuniform vec4 preview_tint : source_color = vec4(1., .1, .05, 1.);\nuniform float preview_strength = 0.65;\nvoid fragment(){ALBEDO = preview_tint.rgb * preview_strength;}";
        Edit(spatial);
        await Frames();
        var previewMesh = shader.mesh_holder.FindChildren("*", "MeshInstance3D", true, false).OfType<MeshInstance3D>().First();
        Check(previewMesh.MaterialOverride == shader.spatial_material && shader.spatial_material.Shader!.Code.Contains("ALBEDO = preview_tint.rgb"),
            "Spatial shader affects the actual mesh");
        Check(shader.environment_node.Environment == previewEnvironment && previewEnvironment.Sky == previewPanorama,
            "Editing shader code reuses the same panorama and preview environment");
        Check(shader.parameters_list.FindChild("Uniform_preview_tint", true, false) != null &&
            Math.Abs(Field<DragNumber>("preview_strength_value").Value - 0.65) < 0.0001, "Shader controls show declared defaults");
        var tint = new Color(0.1f, 0.8f, 0.3f);
        shader._set_preview_parameter("preview_tint", tint);
        Check(shader.spatial_material.GetShaderParameter("preview_tint").AsColor() == tint, "Test parameters immediately update preview materials");
        Edit("shader_type canvas_item;\nuniform float amount = 0.75;\nvoid fragment(){ COLOR=texture(TEXTURE,UV)*amount; }");
        await Frames();
        var preview = shader.canvas_preview;
        Check(shader.shader_kind == "canvas_item" && preview.Visible && !shader.preview_root.Visible && shader.canvas_image_group!.Visible &&
            !shader.mesh_group!.Visible && !shader.environment_group!.Visible, "Canvas previews switch to 2D image controls");
        Check(preview.Texture != null && preview.Material == shader.canvas_material && shader.canvas_material.Shader!.Code.Contains("shader_type canvas_item"),
            "Canvas preview uses a default image and the edited shader");
        float SourceRatio(Texture2D texture) => (float)texture.GetWidth() / texture.GetHeight();
        Check(Mathf.IsEqualApprox(preview.Size.Aspect(), SourceRatio(preview.Texture!)), "Canvas preview respects its source aspect ratio");
        using var portrait = Image.CreateEmpty(120, 300, false, Image.Format.Rgba8);
        preview.Texture = ImageTexture.CreateFromImage(portrait);
        shader._fit_canvas_preview();
        Check(Mathf.IsEqualApprox(preview.Size.Aspect(), 0.4f), "Canvas preview preserves portrait aspect ratio");
        shader._update_canvas_texture();
        Edit("shader_type canvas_item;\nuniform sampler2D generated_noise;\nvoid fragment(){ COLOR = texture(generated_noise, UV); }");
        await Frames();
        Check(Field<ActorResourceSlot>("generated_noise_texture_slot").Text.Contains("Empty"), "Sampler uniform has an image resource slot");
        var noise = ObjectType("noise_image");
        var generated = new StringName("generated_noise");
        shader.parameter_expanded[generated] = true;
        shader._set_preview_parameter(generated, ActorObjectReference.from_object(noise.create_object()));
        shader._rebuild_parameters();
        Check(Field<TextureRect>("generated_noise_noise_preview") != null, "Noise image expands to editable controls and a preview");
        Field<DragNumber>("generated_noise_noise_frequency").EmitSignal(Godot.Range.SignalName.ValueChanged, 0.12);
        ActorObjectData ResolveNoise(Variant reference) => ActorAnimation.resolve_reference(reference.As<ActorObjectReference>())!;
        Check(Math.Abs(ResolveNoise(shader.parameter_values[generated]).get_value("frequency").AsDouble() - 0.12) < 0.0001 &&
            shader.canvas_material.GetShaderParameter(generated).AsGodotObject() is Texture2D, "Noise editor regenerates the live shader texture");
        Edit(spatial);
        await Frames();
        code.code.GrabFocus();
        using (var pointer = new InputEventMouseButton { ButtonIndex = MouseButton.Right, Pressed = true })
        {
            shader._viewport_input(pointer);
            Check(shader.viewport_display.HasFocus() && !code.code.HasFocus(), "Viewport navigation releases code focus");
            pointer.Pressed = false;
            shader._viewport_input(pointer);
            double speed = shader.camera_speed;
            pointer.Pressed = true;
            pointer.ButtonIndex = MouseButton.WheelUp;
            shader._viewport_input(pointer);
            Check(shader.camera_speed > speed, "Wheel changes shader viewport fly speed");
        }
        var environment = new ActorProjectFilePicker
        {
            project_root = ProjectSettings.GlobalizePath("res://"),
            allowed_extensions = new[] { "tres", "res" },
            allowed_native_types = new[] { "Environment" }
        };
        try
        {
            Check(environment._path_allowed(ProjectSettings.GlobalizePath("res://resources/environments/DefaultEnvironment.tres")),
                "Environment picker includes native Environment resources");
        }
        finally { environment.Free(); }
        var mini = new ShaderCodeEditor();
        _workspace.AddChild(mini);
        mini._workspace_selected(1);
        Check(mini.current_path.Length == 0 && mini.shader_workspace.Visible && !mini.scene_tree.Visible &&
            _tabs.documents.Count == original + 1, "Scene still offers its compact shader editor");
        mini.QueueFree();
        const string sky = "shader_type sky;\nvoid sky(){ COLOR = vec3(.15,.3,.7); }";
        Edit(sky);
        Check(shader.shader_kind == "sky" && shader.environment_node.Environment == previewEnvironment &&
            previewEnvironment.Sky!.SkyMaterial == shader.sky_material, "Sky code drives the preview sky in the same preview environment");
        Edit("shader_type fog;\nuniform float density = 0.8;\nvoid fog(){ DENSITY = density; ALBEDO = vec3(.7,.85,1.); }");
        bool supportsFog = RenderingServer.GetCurrentRenderingMethod() == "forward_plus";
        Check(!code.diagnostics.Visible && shader.shader_kind == "fog" && !shader.mesh_holder.Visible && !shader.mesh_group!.Visible &&
            (supportsFog ? shader.fog_preview.Visible && shader.fog_preview.Material == shader.fog_preview_material &&
                shader.environment_node.Environment!.VolumetricFogEnabled :
                !shader.fog_preview.Visible && shader.fog_preview_guide.Visible && shader.status.Text.Contains("requires Forward+")),
            "Fog code accepts native DENSITY and uses the available preview mode");
        shader._set_preview_parameter("density", 0.45);
        double density = supportsFog ? shader.fog_preview_material.GetShaderParameter("density").AsDouble() :
            shader.parameter_values["density"].AsDouble();
        Check(Math.Abs(density - 0.45) < 0.0001, "Fog parameters remain editable in the active renderer");
        Edit(sky);
        string meshPath = folder.PathJoin("Shader Preview Mesh.tres");
        using var mesh = new BoxMesh();
        ResourceSaver.Save(mesh, meshPath);
        shader._mesh_mode = "file";
        shader._mesh_path = meshPath;
        shader._rebuild_mesh();
        Check(shader.mesh_holder.GetChildren().Any(node => node is MeshInstance3D) && shader.mesh_label.Text.Contains(meshPath.GetFile()), "Shader tab can preview a mesh from the project filesystem");
        Switch(0);
        Check(_workspace.Visible && !shader.Visible, "Switching tabs restores the scene workspace");
        Switch(shaderTab);
        Check(code.code.Text.StartsWith("shader_type sky"), "Shader tab preserves code and preview settings");
        string path = folder.PathJoin("Workspace Shader.gdshader");
        shader.current_path = path;
        shader.current_source = path;
        shader.requires_path = false;
        code.current_path = path;
        await Resolve(shader.save());
        Check(Godot.FileAccess.FileExists(path) && !Tab["dirty"].AsBool() && !_tabs.GetTabTitle(shaderTab).Contains('•'), "Saving writes the shader and clears unsaved marker");
        await VerifyShaderLink(shader, path, shaderTab);
        Switch(0);
        string import = folder.PathJoin("Imported Canvas Shader.gdshader");
        using (var file = Godot.FileAccess.Open(import, Godot.FileAccess.ModeFlags.Write))
            file.StoreString("shader_type canvas_item;\nvoid fragment(){COLOR=vec4(.2,.4,.8,1.);}");
        _tabs.new_shader();
        await Frames();
        Check(shader.load_shader_button?.Visible == true, "Unsaved shader has a Load Shader action");
        int current = _tabs.documents.Count;
        _tabs.load_shader_into_current_tab(import);
        Check(_tabs.documents.Count == current && shader.current_path == import && code.code.Text.Contains("shader_type canvas_item") &&
            shader.load_shader_button?.Visible == false, "Load replaces the shader in its current tab");
    }

    private async Task VerifyShaderLink(KiwiShaderWorkspace shader, string path, int shaderTab)
    {
        var code = (ShaderCodeEditor)shader.editor;
        const string text = "shader_type spatial;\nuniform float synced_gain = 0.25;\nuniform vec4 synced_color : source_color = vec4(.1,.7,.3,1.);\nuniform sampler2D synced_noise;\nvoid fragment(){ALBEDO = synced_color.rgb*synced_gain;}\n";
        using (var file = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Write)) file.StoreString(text);
        Switch(0);
        _tabs._external_shader_changed(path);
        var gain = new StringName("synced_gain");
        var tint = new StringName("synced_color");
        var noise = new StringName("synced_noise");
        var linkedTint = new Color(0.8f, 0.2f, 0.55f, 1);
        var linked = new Settings { [gain] = 0.8, [tint] = linkedTint };
        var reader = Callable.From(() => linked.Duplicate(true));
        var writer = Callable.From<StringName, Variant, string, Variant>((name, value, mode, original) => linked[name] = value);
        _tabs.open_shader(path, new Settings { ["values"] = reader.Call(), ["reader"] = reader, ["writer"] = writer });
        await Frames();
        bool Near(Variant value, double expected) => Math.Abs(value.AsDouble() - expected) < 0.0001;
        Check(code.code.Text == text && Near(shader.spatial_material.GetShaderParameter(gain), 0.8) && Near(shader.parameter_values[gain], 0.8),
            "Existing shader tab refreshes scene edits and imports linked material parameters");
        Check(shader.parameter_link.Visible && shader.parameter_link.ButtonPressed, "Material-opened shader workspace exposes the active link toggle");
        shader._set_preview_parameter(gain, 0.6);
        Check(Near(linked[gain], 0.6), "Shader-tab property changes reach the scene material");
        linked[gain] = 0.35;
        Switch(0);
        Switch(shaderTab);
        Check(Near(shader.parameter_values[gain], 0.35), "Scene material parameters refresh in the shader workspace");
        shader.parameter_link.ButtonPressed = false;
        shader._set_preview_parameter(gain, 0.9);
        Check(Near(linked[gain], 0.35), "Turning off link makes test parameters independent");
        shader.parameter_link.ButtonPressed = true;
        shader.parameter_values[gain] = 0.72;
        GD.Print("EXPECTED_SHADER_COMPILER_ERROR_BEGIN");
        code.code.Text = "shader_type spatial;\nuniform float synced_gain";
        code.code.EmitSignal(TextEdit.SignalName.TextChanged);
        await Frames();
        GD.Print("EXPECTED_SHADER_COMPILER_ERROR_END");
        code.code.Text = text;
        code.code.EmitSignal(TextEdit.SignalName.TextChanged);
        await Frames();
        var gainInput = (DragNumber)shader.parameters_list.FindChild("synced_gain_value", true, false);
        Check(Near(shader.parameter_values[gain], 0.72) && Near(gainInput.Value, 0.72), "Temporary syntax errors preserve edited linked parameters");
        await Resolve(shader.save());
        Check(Near(linked[gain], 0.72), "Save flushes pending linked values");
        var color = shader.parameters_list.FindChildren("*", "ColorPickerButton", true, false).OfType<LiveColorPickerButton>().First();
        Check(color.GetThemeStylebox("normal") is StyleBoxFlat style && style.BgColor.IsEqualApprox(linkedTint), "Color uniform renders its actual swatch");
        code.code.Text += "// shortcut save\n";
        code.code.EmitSignal(TextEdit.SignalName.TextChanged);
        using var key = new InputEventKey { Keycode = Key.S, CtrlPressed = true, Pressed = true };
        code._code_input(key);
        await Frames();
        using (var saved = Godot.FileAccess.Open(path, Godot.FileAccess.ModeFlags.Read))
            Check(saved.GetAsText().Contains("shortcut save"), "Ctrl+S saves current shader");
        bool saveAs = false;
        void Shortcut(bool distinct) => saveAs = distinct;
        code.save_shortcut_requested += Shortcut;
        key.ShiftPressed = true;
        code._code_input(key);
        code.save_shortcut_requested -= Shortcut;
        Check(saveAs, "Ctrl+Shift+S requests Save As");
        if (shader.GetChildren().OfType<ActorProjectResourceSaveDialog>().FirstOrDefault(dialog => dialog.Visible) is { } dialog)
            dialog._resolve(new Settings { ["cancelled"] = true });
        int count = _tabs.documents.Count;
        Switch(0);
        var browser = (ProjectFileBrowser)_workspace.FindChild("FileSystem", true, false);
        browser.EmitSignal(ProjectFileBrowser.SignalName.shader_file_opened, path);
        Check(_tabs.documents.Count == count && _tabs.CurrentTab == shaderTab && Tab["type"].AsString() == "shader",
            "Opening an existing shader from the filesystem focuses its tab");
        Check((await Resolve(FileOperations.get_file_thumbnail(path))).AsGodotObject() == FileOperations.shader_texture(), "Shaders have a unique filesystem thumbnail");
        _tabs.open_shader(path);
        Check(_tabs.documents.Count == count, "Opening the same shader never duplicates its tab");
        Switch(0);

        using var before = _editor.capture_scene_data();
        var actor = Model.actor_for_id(Model.create_actor(ActorType("image_3d"), 0)!.actor_id)!;
        string actorId = actor.id;
        var material = ObjectType("shader_material").create_object();
        var noiseType = ObjectType("noise_image");
        material.set_value("shader_path", path);
        material.set_value("uniforms", new Settings { [gain] = 0.18, [tint] = linkedTint, [noise] = ActorObjectReference.from_object(noiseType.create_object()) });
        actor.set_value("material", ActorObjectReference.from_object(material));
        var binding = new ActorInspector();
        AddChild(binding);
        try
        {
            binding.setup(Model, _editor.registry, new ActorInspectorState());
            _tabs.open_shader(path, binding.shader_workspace_parameter_binding(actorId, ActorAnimation.path_to_object(actor, material), actor));
            shader._set_preview_parameter(gain, 0.64);
            shader.parameter_expanded[noise] = true;
            shader._rebuild_parameters();
            var frequency = (DragNumber)shader.parameters_list.FindChild("synced_noise_noise_frequency", true, false);
            ActorObjectData Noise(ActorObjectData value) => ActorAnimation.resolve_reference(value.get_value("uniforms").AsGodotDictionary()[noise].As<ActorObjectReference>())!;
            frequency.EmitSignal(DragNumber.SignalName.interaction_started);
            frequency.EmitSignal(DragNumber.SignalName.preview_changed, 0.09);
            Check(Near(Noise(material).get_value("frequency"), 0.09), "Linked noise drag previews in the scene material");
            frequency.EmitSignal(DragNumber.SignalName.drag_committed, 0.12);
            Check(Near(Noise(material).get_value("frequency"), 0.12), "Linked noise retains the committed value");
            Model.undo();
            Check(Near(Noise(material).get_value("frequency"), noiseType.find_property("frequency")!.create_default().AsDouble()), "Noise drag undoes as one edit");
            Model.redo();
            await Frames();
            Check(binding.FindChild("frequency_value", true, false) is DragNumber control && Near(control.Value, 0.12), "Linked noise refreshes scene inspector without reselection");
            await Resolve(shader.save());
            Switch(0);
            var restored = ActorAnimation.resolve_reference(Model.actor_for_id(actorId)!.get_value("material").As<ActorObjectReference>())!;
            Check(Near(restored.get_value("uniforms").AsGodotDictionary()[gain], 0.64), "Shader Save persists linked gain after tab switch");
            await Frames();
            ((DragNumber)binding.FindChild("frequency_value", true, false)).EmitSignal(Godot.Range.SignalName.ValueChanged, 0.21);
            Check(Near(Noise(restored).get_value("frequency"), 0.21), "Scene inspector edits current noise resource");
            Switch(shaderTab);
            var tabNoise = ActorAnimation.resolve_reference(shader.parameter_values[noise].As<ActorObjectReference>())!;
            Check(Near(tabNoise.get_value("frequency"), 0.21), "Scene noise changes synchronize back to shader tab");
        }
        finally
        {
            Switch(0);
            binding.QueueFree();
            _editor.restore_scene_data(before);
            await Frames();
        }
    }
}
