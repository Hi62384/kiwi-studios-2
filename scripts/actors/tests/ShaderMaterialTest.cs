using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class ShaderMaterialTest : Node
{
    private const string UniformFixture = "res://scripts/actors/tests/fixtures/uniforms_test.gdshader";
    private int _checks;
    private int _failures;
    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async Task Frames(int count = 2)
    {
        for (int frame = 0; frame < count; frame++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async void Run()
    {
        var host = new Control();
        AddChild(host);
        string recoveryPath = $"user://shader_recovery_{ActorData.new_id()}.gdshader";
        using var registry = new ActorRegistry();
        using var model = new ActorTimeline();
        using var replacement = new ActorTimeline();
        try
        {
            BasicActors.register_all(registry);
            var image = registry.get_definition("image_3d")!;
            var shaderDefinition = registry.get_object_definition("shader_material")!;
            var shaderPath = shaderDefinition.find_property("shader_path")!;
            Check(shaderDefinition.base_type == new StringName("material") &&
                shaderPath.options["extensions"].AsStringArray().SequenceEqual(new[] { "gdshader" }) && shaderPath.options["create_file"].AsBool(),
                "ShaderMaterial can be created in a Material slot and uses gdshader files");
            using var embedded = new Shader { Code = "shader_type spatial;" };
            Check(shaderPath.accepts(embedded), "Shader slot accepts an embedded resource");
            var empty = image.create_actor();
            empty.set_value("material", ActorObjectReference.from_object(shaderDefinition.create_object()));
            var emptyRuntime = image.create_runtime(empty)!;
            host.AddChild(emptyRuntime);
            emptyRuntime.evaluate_clip(ActorClip.create(empty), 0);
            Check(((MeshInstance3D)emptyRuntime.GetChild(0)).MaterialOverride is ShaderMaterial { Shader: null }, "Empty shader material can render safely");
            emptyRuntime.QueueFree();
            var actor = image.create_actor();
            var data = shaderDefinition.create_object();
            data.set_value("shader_path", UniformFixture);
            data.set_value("uniforms", new Settings { [new StringName("strength")] = 2.5, [new StringName("tint")] = new Vector3(0.2f, 0.4f, 0.8f) });
            var reference = ActorObjectReference.from_object(data);
            Check(image.find_property("material")!.accepts(reference), "Image material slot accepts ShaderMaterial");
            actor.set_value("material", reference);
            var runtime = image.create_runtime(actor)!;
            host.AddChild(runtime);
            using var clip = ActorClip.create(actor);
            runtime.evaluate_clip(clip, 0);
            var mesh = (MeshInstance3D)runtime.GetChild(0);
            ShaderMaterial Applied() => (ShaderMaterial)mesh.MaterialOverride!;
            Check(Applied().GetShaderParameter("strength").AsDouble() == 2.5 &&
                Applied().GetShaderParameter("tint").AsVector3() == new Vector3(0.2f, 0.4f, 0.8f), "Viewport material receives scalar and vector uniforms");
            model.create_actor(image, 0);
            var modelActor = model.selected_actor()!;
            modelActor.set_value("material", ActorObjectReference.from_object(data));
            var inspector = new ActorInspector { Size = new Vector2(320, 220) };
            host.AddChild(inspector);
            inspector.setup(model, registry, new ActorInspectorState());
            T Field<T>(string name) where T : Node => (T)inspector.FindChild(name, true, false);
            var materialSlot = Field<ActorResourceSlot>("material_resource");
            Check(materialSlot.Text.Contains("ShaderMaterial"), "Inspector identifies the concrete material type");
            var strength = Field<DragNumber>("strength_value");
            var tint = Field<DragNumber>("tint_0");
            Check(strength != null && tint != null && Field<ActorResourceSlot>("mask_texture_file") != null, "Uniforms generate numeric, vector and texture controls");
            Variant Uniform(ActorObjectData value, string key) => value.get_value("uniforms").AsGodotDictionary()[new StringName(key)];
            var tintDefault = inspector._shader_uniform_default(GD.Load<Shader>(UniformFixture), "tint", (int)Variant.Type.Vector3);
            tint!.EmitSignal(DragNumber.SignalName.interaction_started);
            tint.EmitSignal(DragNumber.SignalName.preview_changed, 0.65);
            Check(Mathf.IsEqualApprox(Uniform(data, "tint").AsVector3().X, 0.65f), "Vector uniform previews during drag");
            tint.EmitSignal(DragNumber.SignalName.drag_committed, 0.65);
            model.undo();
            Check(Mathf.IsEqualApprox(Uniform(data, "tint").AsVector3().X, 0.2f), "Vector drag is one undo action");
            tint.EmitSignal(Godot.Range.SignalName.ValueChanged, 0.9);
            var reset = Field<Button>("tint_reset");
            Check(reset.Visible, "Changed vector uniform exposes Reset");
            reset.EmitSignal(Button.SignalName.Pressed);
            await Frames();
            Check(Uniform(data, "tint").AsVector3() == tintDefault.AsVector3(), "Vector reset restores the declared default");
            var open = Field<Button>("shader_path_open_workspace");
            Check(open.Visible && open.Text.Contains("Edit"), "Shader property has a workspace edit button");
            ActorResourceSlot ShaderSlot() => Field<ActorResourceSlot>("shader_path_file");
            PopupMenu Menu() => (PopupMenu)ShaderSlot().GetChild(0);
            var actions = new[] { "New Shader", "Load from project…", "Make Unique", "Save As…", "Clear" };
            Check(actions.Select((action, id) => Menu().GetItemText(Menu().GetItemIndex(id)) == action).All(passed => passed), "Shader uses the unified resource menu");
            strength = Field<DragNumber>("strength_value");
            strength.EmitSignal(Godot.Range.SignalName.ValueChanged, 3.25);
            Check(Uniform(data, "strength").AsDouble() == 3.25, "Uniform edits update material data");
            model.undo();
            Check(Uniform(data, "strength").AsDouble() == 2.5, "Uniform editing is undoable");
            var binding = inspector.shader_workspace_parameter_binding(modelActor.id, ActorAnimation.path_to_object(modelActor, data), modelActor);
            void Write(Settings bound, double amount) => bound["writer"].AsCallable().Call(new StringName("strength"), amount, "edit", default);
            Write(binding, 4.75);
            Check(Field<DragNumber>("strength_value").Value == 4.75, "A linked workspace edit refreshes the visible scene inspector");
            model.undo();

            var code = new ShaderCodeEditor();
            host.AddChild(code);
            Check(code.workspace_picker.ItemCount == 2 && code.workspace_picker.GetItemText(0) == "Scene Tree" &&
                code.workspace_picker.GetItemText(1) == "Shader Editor" && code.scene_tree.Visible, "Mini editor starts with Scene Tree and offers Shader Editor");
            ShaderSlot().EmitSignal(Button.SignalName.Pressed);
            Check(code.current_path.EndsWith("uniforms_test.gdshader") && code.workspace_picker.Selected == 1 && code.shader_workspace.Visible &&
                code.code.Text.Contains("uniform float strength"), "Clicking the slot opens the shader code in the mini editor");
            var fileMaterial = Applied();
            code._notify_shader_changed(code.current_path);
            Check(Applied() != fileMaterial, "Saving an on-disk shader refreshes visible runtimes");
            code.code.EmitSignal(CodeEdit.SignalName.CodeCompletionRequested);
            Check(code.code.CodeCompletionEnabled && code.code.GuttersDrawLineNumbers, "Mini editor supplies completions and line numbers");
            Check(!code.FindChildren("*", "Button", true, false).OfType<Button>().Any(button => button.Text == "Save") &&
                code.documentation_button.Text.Contains("Shader docs"), "Mini editor offers shader docs and uses automatic save");
            var docs = code.documentation!;
            string[] topics = ShaderDocumentationPopup.Topics.Select(topic => topic.AsGodotDictionary()["title"].AsString()).ToArray();
            Check(topics.Length >= 18 && new[] { "Spatial vertex()", "Spatial fragment()", "Spatial light()", "Global constants and values", "Texture lookup" }.All(topics.Contains) &&
                !topics.Contains("Types and uniforms") && !topics.Contains("Shader anatomy"), "Reference covers shader processors, constants and function families");
            docs.open();
            await Frames();
            Check(docs.Visible && docs.search != null, "Shader reference is searchable");
            docs._select_topic(0);
            await Frames();
            Check(docs.FindChild("CopyShaderSample", true, false) is Button, "Shader documentation samples support Copy");
            docs.Hide();
            using (var file = Godot.FileAccess.Open(recoveryPath, Godot.FileAccess.ModeFlags.Write))
                file.StoreString("shader_type spatial;\nvoid fragment() { ALBEDO = vec3(0.2); }\n");
            data.set_value("shader_path", recoveryPath);
            runtime.evaluate_clip(clip, 0);
            code.open_shader(recoveryPath);
            GD.Print("EXPECTED_SHADER_COMPILER_ERROR_BEGIN");
            code.code.Text = "shader_type spatial;\nvoid fragment() { BROKEN_SHADER }\n";
            code.save();
            GD.Print("EXPECTED_SHADER_COMPILER_ERROR_END");
            var failing = Applied();
            code.code.Text = "shader_type spatial;\nuniform float file_recovered = 0.6;\nvoid fragment() { ALBEDO = vec3(file_recovered); }\n";
            code.save();
            Check(Applied() != failing && Applied().Shader!.Code.Contains("file_recovered"), "Valid correction flushes to disk and refreshes material immediately");
            data.set_value("shader_path", UniformFixture);
            runtime.evaluate_clip(clip, 0);
            code.open_shader(UniformFixture);
            var focus = new FocusableKeyInput();
            FocusableKeyInput.set_focused_instance(focus);
            using (var click = new InputEventMouseButton { Pressed = true, ButtonIndex = MouseButton.Left }) code._code_input(click);
            Check(FocusableKeyInput.focused_instance() == null, "Clicking code releases project file keyboard focus");
            focus.Free();
            Menu().EmitSignal(PopupMenu.SignalName.IdPressed, 0);
            var created = data.get_value("shader_path").As<Shader>();
            Check(created != null && code.current_shader == created && code.current_path.Length == 0, "New Shader opens an embedded resource directly");
            runtime.evaluate_clip(clip, 0);
            var before = Applied();
            code.code.Text = "shader_type spatial;\nuniform float live_amount = 0.75;\nvoid fragment() { ALBEDO = vec3(live_amount); }\n";
            code.save();
            await Frames();
            var amount = Field<DragNumber>("live_amount_value");
            Check(amount != null && Applied() != before && Applied().Shader!.Code == created!.Code, "Embedded code edits refresh both uniforms and runtime material");
            Check(!inspector.FindChildren("*", "Button", true, false).OfType<Button>().Any(button => button.Text == "↺" &&
                button.GetParent().GetChild(0) is Label { Text: "Uniforms" }), "Uniform group avoids an unrelated reset action");
            double defaultAmount = amount!.Value;
            amount.EmitSignal(Godot.Range.SignalName.ValueChanged, 2.0);
            reset = Field<Button>("live_amount_reset");
            Check(reset.Visible, "Editing a uniform exposes its reset action");
            reset.EmitSignal(Button.SignalName.Pressed);
            await Frames();
            Check(Uniform(data, "live_amount").AsDouble() == defaultAmount && Field<DragNumber>("live_amount_value").Value == defaultAmount, "Reset restores the declared value and refreshes the inspector");

            void Validate(string source)
            {
                code.code.Text = source;
                code._validate_syntax();
            }
            Validate("shader_type spatial;\nuniform float broken\nvoid fragment() { ALBEDO = vec3(1.0);\n");
            Check(code.diagnostics.Visible && code.diagnostics.Text.Contains("Line"), "Invalid shader syntax shows line diagnostics");
            Validate("shader_type spatial;\nuniform float repeated;\nuniform float repeated;\nrandom_letters\nvoid fragment() { ALBEDO = vec3(1.0); }\n");
            Check(code.diagnostics.Text.Contains("already declared") && code.diagnostics.Text.Contains("Unexpected token"), "Diagnostics identify duplicate uniforms and stray source text");
            Validate("shader_type spatial;\nfloat a(float v) { float result = v; return result; }\nfloat b(float v) { float result = v; return result; }\nvoid fragment() { float result = 1.0; ALBEDO = vec3(result); }\n");
            Check(!code.diagnostics.Text.Contains("already declared"), "Separate functions may reuse a local variable name");
            Validate("shader_type spatial;\nstruct Sample { vec3 color; };\nfloat blend(float v) {\n float blend = v;\n for (int i = 0; i < 3; i++) { if (i == 1) { break; } }\n float other = 2.0;\n return blend *\n other;\n}\nvoid fragment() { Sample sample = Sample(vec3(blend(1.0))); ALBEDO = sample.color; }\n");
            Check(!code.diagnostics.Visible, $"Structs, break, function-name locals and multiline expressions pass syntax checks ({code.diagnostics.Text})");
            Validate("shader_type spatial;\nstruct SurfaceData\n{\nvec3 color;\n};\nvoid fragment() { SurfaceData surface = SurfaceData(vec3(1.0)); ALBEDO = surface.color; }\n");
            Check(!code.diagnostics.Visible, "Struct brace can start on the following line");
            code.save();
            await Frames();
            var later = Applied();
            code.code.Text = "shader_type spatial;\nuniform float recovered = 0.4;\nvoid fragment() { ALBEDO = vec3(recovered); }\n";
            code.save();
            await Frames();
            Check(created!.GetShaderUniformList().Any(info => info.AsGodotDictionary()["name"].AsString() == "recovered") && Applied() != later &&
                Applied().Shader!.Code == created.Code, "Fixing embedded shader code restores declared uniforms and rendered material");

            replacement.create_actor(image, 0);
            var original = replacement.selected_actor()!;
            var linked = shaderDefinition.create_object();
            linked.set_value("shader_path", embedded);
            linked.set_value("uniforms", new Settings { [new StringName("strength")] = 1.0 });
            original.set_value("material", ActorObjectReference.from_object(linked));
            var otherInspector = new ActorInspector();
            host.AddChild(otherInspector);
            otherInspector.setup(replacement, registry, new ActorInspectorState());
            var rebound = otherInspector.shader_workspace_parameter_binding(original.id, ActorAnimation.path_to_object(original, linked), original);
            var restored = original.copy_actor();
            restored.id = original.id;
            replacement.actors[0] = restored;
            Write(rebound, 6.5);
            var restoredData = ActorAnimation.resolve_reference(restored.get_value("material").As<ActorObjectReference>())!;
            Check(Uniform(restoredData, "strength").AsDouble() == 6.5 && Uniform(linked, "strength").AsDouble() == 1,
                "Linked shader tab resolves a restored actor by ID and object path");
            replacement.actors.Clear();
            Write(rebound, 4.25);
            Check(Uniform(linked, "strength").AsDouble() == 4.25, "Shader tab stays linked to its originating scene while another is open");
            await Frames();
            var scroll = inspector.content_scroll.GetVScrollBar();
            int remembered = (int)Math.Min(90, Math.Max(0, scroll.MaxValue - scroll.Page));
            inspector.content_scroll.ScrollVertical = remembered;
            await Frames();
            string originalClip = model.selected_id;
            model.create_actor(image, 7);
            model.select(originalClip);
            await Frames();
            Check(Math.Abs(inspector.content_scroll.ScrollVertical - remembered) <= 1, "Switching actors restores inspector scroll");
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            model.history.ClearHistory();
            replacement.history.ClearHistory();
            host.QueueFree();
            await Frames(8);
            DirAccess.RemoveAbsolute(recoveryPath);
        }
        GD.Print($"SHADER_MATERIAL checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }
}
