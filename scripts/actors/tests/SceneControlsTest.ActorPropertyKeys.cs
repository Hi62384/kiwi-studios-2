using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using StringArray = Godot.Collections.Array<string>;

public partial class SceneControlsTest
{
    private async Task ActorPropertyKeyframes()
    {
        var editor = Editor();
        await Frame();
        var model = editor.model;
        var definition = editor.registry.get_definition("point_3d")!;
        var clip = model.create_actor(definition, 10)!;
        var actor = model.selected_actor()!;
        var canvas = editor.canvas!;
        const string assetPath = "user://keyframe_material.tres";
        const string scenePath = "user://keyframed_actor.tres";
        var inspector = new ActorInspector();
        AddChild(inspector);
        var runtime = definition.create_runtime(actor)!;
        AddChild(runtime);
        try
        {
            string[] position = { "position" };
            ActorAnimationTrack Track() => actor.animation_track(position)!;
            void SelectTime(double time)
            {
                canvas.playhead = time;
                model.playhead_time = time;
            }
            void Add(string[] path, string name, double time, Variant value)
            {
                SelectTime(time);
                model.add_keyframe(actor, path, name, value);
            }
            Add(position, "Transform / Position", 10, Vector3.Zero);
            Add(position, "Transform / Position", 14, new Vector3(8, 4, 2));
            Check(Track().keys.Select(key => key.time).SequenceEqual(new[] { 0.0, 4.0 }), "Keys use clip-local source time");
            var linear = new Vector3(4, 2, 1);
            var eased = new Vector3(2, 1, 0.5f);
            bool Samples(Vector3 expected) => Track().sample(2).AsVector3().IsEqualApprox(expected);
            Check(Samples(linear), "Vector tracks interpolate");
            using (var invalidEase = new ActorAnimationTrack { path = new[] { "opacity" } })
            {
                invalidEase.keys.Add(new ActorKeyframe { time = 0, value = 0.0,
                    interpolation = ActorKeyframe.Interpolation.EASE, attenuation = double.NaN });
                invalidEase.keys.Add(new ActorKeyframe { time = 1, value = 1.0 });
                Check(Math.Abs(invalidEase.sample(.5).AsDouble() - .5) < .0001,
                    "Invalid legacy easing falls back to a finite linear sample");
            }
            string keyId = Track().keys[0].id;
            model.edit_keyframe(actor, keyId, new Settings { ["interpolation"] = (int)ActorKeyframe.Interpolation.EASE, ["attenuation"] = 2.0 });
            Check(Samples(eased), "Legacy easing attenuation still samples correctly");
            model.undo();
            Check(Samples(linear), "Undo restores interpolation");
            model.redo();
            Check(Samples(eased), "Redo restores easing");
            var snapshot = model.animation_snapshot(actor);
            model.preview_keyframe(actor, keyId, new Settings { ["value"] = Vector3.One });
            model.restore_animation(actor, snapshot);
            Check(Track().keys[0].value.AsVector3() == Vector3.Zero, "Cancel restores the exact original key value");
            model.edit_keyframe(actor, keyId, new Settings { ["time"] = 1.0 });
            Check(Track().keys[0].time == 1, "Key time is editable");
            model.undo();
            SelectTime(12);
            var preview = Vector3.One * 7;
            model.preview_property(actor, definition, "position", preview);
            Check(ActorAnimation.sampled_values(actor, 2)[new StringName("position")].AsVector3() == preview &&
                actor.values[new StringName("position")].AsVector3() == Vector3.Zero, "Animated drag previews without changing base values");
            model.commit_property_preview(actor, definition, "position", Vector3.Zero, preview);
            Check(Track().key_at(2)?.value.AsVector3() == preview, "Releasing inserts a key at the cursor");
            model.undo();
            Check(Track().key_at(2) == null && actor.animation_previews.Count == 0, "Undo removes the key and clears the preview");
            runtime.evaluate_clip(clip, 12);
            Check(actor.get_value("position").AsVector3().IsEqualApprox(eased), "The runtime samples position when seeking");
            model.move_clip(clip.id, 20);
            Check(Track().keys[1].time == 4, "Moving the actor preserves clip-local keys");
            model.undo();

            var materialDefinition = editor.registry.get_object_definition("material")!;
            using var material = materialDefinition.create_object();
            Check(ResourceSaver.Save(material, assetPath) == Error.Ok, "Create a file-backed object for animation");
            actor.set_value("material", ActorObjectReference.from_asset(assetPath, "material"));
            string[] roughness = { "material", "roughness" };
            Add(roughness, "Material / Roughness", 10, 0.0);
            Add(roughness, "Material / Roughness", 14, 1.0);
            var current = ActorAnimation.sampled_values(actor, 2)[new StringName("material")].As<ActorObjectReference>().resolve()!;
            Check(Mathf.IsEqualApprox(current.get_value("roughness").AsDouble(), 0.5), "A file-backed property animates as an actor-owned value");
            var original = ResourceLoader.Load<ActorObjectData>(assetPath);
            double old = original.get_value("roughness").AsDouble();
            SelectTime(12);
            model.edit_object_property(actor, original, materialDefinition, "roughness", 0.75);
            Check(actor.animation_track(roughness)?.key_at(2)?.value.AsDouble() == 0.75, "Inspector edits create object property keys");
            using var reread = ResourceLoader.Load<ActorObjectData>(assetPath, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(reread.get_value("roughness").AsDouble() == old, "Keying never overwrites the file-backed material");
            model.undo();
            Check(actor.animation_track(roughness)?.key_at(2) == null, "Object key edits undo");
            using var duplicate = actor.copy_actor();
            Check(duplicate.animation_tracks.Count == actor.animation_tracks.Count && duplicate.animation_tracks[0] != actor.animation_tracks[0],
                "Copies own independent tracks");
            var saved = ResourceSaver.Save(actor, scenePath);
            using var reopened = ResourceLoader.Load<ActorData>(scenePath, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved == Error.Ok && reopened?.animation_track(position)?.keys.Count == 2, "Tracks and keys survive native persistence");
            var keys = new StringArray { keyId };
            model.delete_keyframes(actor, keys);
            Check(model.keyframe_for_id(actor, keyId) == null, "A timeline key can be deleted");
            model.undo();
            Check(model.keyframe_for_id(actor, keyId) != null, "One undo restores the deleted key");
            var panel = editor.keyframe_editor!;
            var lanes = panel.lanes!;
            lanes.selected_keys.Add(keyId);
            panel._build_details();
            Check(panel.details!.GetChildCount() >= 6, "Selecting a vector key exposes its time, curve and components");
            double KeyTime() => model.keyframe_for_id(actor, keyId)!.time;
            panel._move_keys(keys, 0.5);
            Check(KeyTime() == 0.5, "Moving the key changes its source time");
            model.undo();
            Check(KeyTime() == 0, "One undo restores key position");
            void DragKey()
            {
                int row = actor.animation_tracks.IndexOf(Track());
                var screen = new Vector2(100, 100);
                using var press = new InputEventMouseButton
                {
                    Pressed = true, ButtonIndex = MouseButton.Left, Position = lanes.key_position(model.keyframe_for_id(actor, keyId)!, row),
                    GlobalPosition = screen
                };
                lanes._GuiInput(press);
                using var motion = new InputEventMouseMotion { Position = screen + Vector2.Right * (float)(canvas.pixels_per_second * 0.5) };
                lanes._Input(motion);
            }
            DragKey();
            Check(KeyTime() == 0.5, "Pointer dragging previews the real key position");
            using (var release = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = false }) lanes._Input(release);
            model.undo();
            Check(KeyTime() == 0, "Pointer key dragging produces one undo entry");
            DragKey();
            using (var escape = new InputEventKey { Pressed = true, Keycode = Key.Escape }) lanes._Input(escape);
            Check(KeyTime() == 0, "Escape restores the previous key position");
            string[] switchPath = { "test_switch" }, tintPath = { "test_color" };
            Add(switchPath, "Test switch", 10, false);
            Add(switchPath, "Test switch", 14, true);
            var discrete = actor.animation_track(switchPath)!;
            Check(!discrete.sample(2).AsBool() && discrete.sample(4).AsBool(), "Boolean keys use discrete steps");
            Add(tintPath, "Test color", 10, Colors.Black);
            Add(tintPath, "Test color", 14, Colors.White);
            Check(actor.animation_track(tintPath)!.sample(2).AsColor().IsEqualApprox(new Color(0.5f, 0.5f, 0.5f)), "Color keys interpolate");
            var shaders = editor.registry.get_object_definition("shader_material")!;
            var shader = shaders.create_object();
            actor.set_value("test_shader", ActorObjectReference.from_object(shader));
            string[] uniform = { "test_shader", "uniforms", "gain" };
            Add(uniform, "Shader gain", 14, 0.2);
            SelectTime(12);
            model.edit_shader_uniform(actor, shader, shaders, "gain", 0.8);
            Check(actor.animation_track(uniform)?.key_at(2)?.value.AsDouble() == 0.8, "Shader uniforms can have individual keys");
            Check(!shader.get_value("uniforms", new Settings()).AsGodotDictionary().ContainsKey(new StringName("gain")),
                "Animated uniforms leave the source object alone");
            model.edit_shader_uniform(actor, shader, shaders, "other", 0.4);
            Check(shader.get_value("uniforms").AsGodotDictionary()[new StringName("other")].AsDouble() == 0.4,
                "Unanimated uniforms remain directly editable");
            var sampled = ActorAnimation.sampled_values(actor, 2)[new StringName("test_shader")].As<ActorObjectReference>().resolve()!;
            Check(sampled.get_value("uniforms").AsGodotDictionary()[new StringName("gain")].AsDouble() == 0.8,
                "Runtime sampling applies animated uniforms to private object values");
            model.preview_animation_value(actor, uniform, 0.1);
            model.preview_animation_value(actor, uniform, 0.8);
            Check(actor.animation_previews.Count == 0, "Returning to the sampled value clears the preview");
            inspector.setup(model, editor.registry);
            Check(inspector.fields.FindChild("position_keyframe", true, false) != null, "Actor inspector exposes position keyframes");
            var shape = model.create_actor(editor.registry.get_definition("basic_shape")!, 0)!;
            model.actor_for_id(shape.actor_id)!.set_value("material", ActorObjectReference.from_asset(assetPath, "material"));
            inspector._rebuild_selected();
            Check(inspector.fields.FindChild("roughness_keyframe", true, false) != null, "File-backed object inspectors expose nested keyframes");
        }
        finally
        {
            model.history.ClearHistory();
            runtime.QueueFree();
            inspector.QueueFree();
            editor.QueueFree();
            await Frame();
            DirAccess.RemoveAbsolute(scenePath);
            DirAccess.RemoveAbsolute(assetPath);
        }
    }
}
