using System;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class SceneControlsTest
{
    private async Task TemplatesNoiseSplit()
    {
        float Template(string name, double adjustment, float time)
        {
            using var curve = ActorValueCurve.template(name, adjustment);
            return curve.Sample(time);
        }
        foreach (string name in new[] { "Linear", "Ease", "Smoothstep", "Sin wave", "Step" })
        {
            double adjustment = name == "Step" ? 4 : 1;
            Check(CloseTo(Template(name, adjustment, 0), 0) && CloseTo(Template(name, adjustment, 1), 1), $"{name} anchors both curve endpoints");
        }
        Check(CloseTo(Template("Ease", 0, 0.5f), 0.5), "Ease at zero is linear");
        Check(Template("Ease", 2, 0.5f) > 0.5f && Template("Ease", -2, 0.5f) < 0.5f, "Signed ease rounds in opposite directions");
        Check(CloseTo(Template("Smoothstep", 0, 0.25f), 0.25), "Smoothstep at zero is linear");
        Check(Template("Smoothstep", 1, 0.25f) < 0.25f, "Smoothstep strength controls rounding");
        Check(Math.Abs(Template("Sin wave", 1, 0.125f) - Template("Sin wave", 2, 0.125f)) > 0.02f, "Frequency changes the sine waveform");
        Check(CloseTo(Template("Step", 4, 0.3f), 0.25), "Step produces four stairs");
        var editor = Editor();
        var model = editor.model;
        var inspector = new ActorInspector();
        AddChild(inspector);
        ActorRuntime? runtime = null;
        string root = ProjectSettings.GlobalizePath($"user://noise_sampler_{ActorData.new_id()}");
        string projectFile = root.PathJoin(".proj/Project.tres"), file = root.PathJoin("Noise.tres");
        var originalProject = StaticData.get_loaded_project();
        using var project = Project.create("Noise sampler fixture");
        try
        {
            DirAccess.MakeDirRecursiveAbsolute(projectFile.GetBaseDir());
            if (ResourceSaver.Save(project, projectFile) != Error.Ok) throw new InvalidOperationException("Could not save the isolated sampler project.");
            project.TakeOverPath(projectFile);
            StaticData.set_loaded_project(project);
            var clip = model.create_actor(editor.registry.get_definition("point_3d")!, 10)!;
            var actor = model.actor_for_id(clip.actor_id)!;
            clip.source_offset = 3;
            clip.playback_speed = 2;
            model.playhead_time = 10;
            model.add_keyframe(actor, new[] { "position" }, "Position", Vector3.One);
            var right = model.split_clip(clip.id, 12);
            Check(right != null && clip.duration == 2 && right.duration == 3 && right.start_time == 12, "Split divides the clip at the requested time");
            if (right == null) return;
            Check(right.source_offset == 7 && right.playback_speed == 2 && right.layer == clip.layer, "Right side preserves source time, speed and layer");
            Check(model.actor_for_id(right.actor_id)!.animation_tracks.Count == 1, "Split retains animation tracks");
            model.undo();
            Check(model.actors.Count == 1 && clip.duration == 5, "One undo restores the pre-split clip");
            model.redo();
            Check(model.actors.Count == 2 && clip.duration == 2, "Redo restores both clips");
            Check(model.split_clip(right.id, right.start_time) == null, "The split tool rejects an empty interval");
            Check(editor.magnet_button?.Icon != null && editor.undo_button?.Icon != null &&
                editor.redo_button?.Icon != null && editor.split_button?.Icon != null, "Toolbar tools have real icons");

            var imageDefinition = editor.registry.get_definition("image_3d")!;
            var shaderDefinition = editor.registry.get_object_definition("shader_material")!;
            var material = shaderDefinition.create_object();
            material.set_value("shader_path", "res://scripts/actors/tests/fixtures/uniforms_test.gdshader");
            var noise = editor.registry.get_object_definition("noise_image")!.create_object();
            using var uniform = new StringName("mask_texture");
            material.set_value("uniforms", new Settings { [uniform] = ActorObjectReference.from_object(noise) });
            var image = imageDefinition.create_actor();
            image.set_value("material", ActorObjectReference.from_object(material));
            var imageRuntime = (BasicActorRuntime)imageDefinition.create_runtime(image)!;
            runtime = imageRuntime;
            AddChild(runtime);
            using var imageClip = ActorClip.create(image);
            runtime.evaluate_clip(imageClip, 0);
            var visual = runtime.GetChild<MeshInstance3D>(0);
            Check(visual.MaterialOverride is ShaderMaterial shader && shader.GetShaderParameter(uniform).AsGodotObject() is Texture2D,
                "Shader sampler accepts embedded Noise Image");
            Error saved = ResourceSaver.Save(noise, file);
            Check(saved == Error.Ok && imageRuntime._texture_for_value(ProjectSettings.GlobalizePath(file)) is Texture2D,
                "Shader sampler resolves a saved Noise Image");

            inspector.setup(model, editor.registry);
            var selectedClip = model.create_actor(imageDefinition, 20)!;
            var selected = model.actor_for_id(selectedClip.actor_id)!;
            selected.set_value("material", ActorObjectReference.from_object(material));
            inspector._rebuild_selected();
            var slot = inspector.FindChild("mask_texture_file", owned: false) as ActorResourceSlot;
            Check(slot != null, "Sampler exposes a resource slot");
            if (slot != null)
            {
                Check(slot.Text.Contains("Noise Image", StringComparison.Ordinal), "Embedded noise appears in its slot");
                Check(inspector.FindChild("ImageObjectPreview", owned: false) != null, "Noise properties show a preview");
                Node row = slot.GetParent();
                var nested = row.GetParent().GetChild<VBoxContainer>(row.GetIndex() + 1);
                slot.EmitSignal(BaseButton.SignalName.Pressed);
                Check(!nested.Visible, "Clicking the slot collapses its properties");
                slot.EmitSignal(BaseButton.SignalName.Pressed);
                Check(nested.Visible, "Clicking again expands noise properties");
                var frequency = inspector.FindChild("frequency_value", owned: false) as DragNumber;
                Check(frequency != null, "Noise exposes a frequency control");
                if (frequency != null)
                {
                    frequency.EmitSignal(Godot.Range.SignalName.ValueChanged, 0.075);
                    Check(CloseTo(noise.get_value("frequency").AsDouble(), 0.075), "Frequency updates immediately");
                    model.undo();
                    Check(!CloseTo(noise.get_value("frequency").AsDouble(), 0.075), "Frequency change undoes");
                }
            }
            model.edit_shader_uniform(selected, material, shaderDefinition, uniform, default);
            await Frame();
            slot = inspector.FindChild("mask_texture_file", owned: false) as ActorResourceSlot;
            Check(slot != null, "Clearing noise leaves a slot for a replacement");
            if (slot != null)
            {
                slot.GetChild<PopupMenu>(0).EmitSignal(PopupMenu.SignalName.IdPressed, 5);
                await Frame();
                var created = material.get_value("uniforms").AsGodotDictionary().TryGetValue(uniform, out Variant value)
                    ? value.As<ActorObjectReference>() : null;
                Check(created?.object_type.ToString() == "noise_image", "Create Noise Image assigns the sampler resource");
                Check(inspector.FindChild("frequency_value", owned: false) != null, "New noise expands into editable properties");
                Check(created?.embedded != null && ActorAnimation.path_to_object(selected, created.embedded).Length > 0,
                    "Nested noise fields retain an animation path");
            }
            using var fileProperty = new ActorProperty {
                object_type = "image", options = new Settings { ["extensions"] = new[] { "tres", "res" }, ["shader_texture"] = true }
            };
            Check(inspector._file_path_allowed(ProjectSettings.GlobalizePath(file), fileProperty), "The shader picker accepts saved Noise Images");
        }
        finally
        {
            model.history.ClearHistory();
            runtime?.QueueFree();
            inspector.QueueFree();
            editor.QueueFree();
            await Frame();
            StaticData.set_loaded_project(originalProject);
            DirAccess.RemoveAbsolute(file);
            DirAccess.RemoveAbsolute(projectFile);
        }
    }
}
