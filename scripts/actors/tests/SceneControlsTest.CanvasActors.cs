using System;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;

public partial class SceneControlsTest
{
    private async Task CanvasActors()
    {
        var editor = Editor();
        var viewport = new SubViewport { Size = new Vector2I(800, 600) };
        AddChild(viewport);
        editor.runtime_holder = new Node3D();
        viewport.AddChild(editor.runtime_holder);
        var gizmo = new ActorUIGizmo { editor = editor };
        viewport.AddChild(gizmo);
        var model = editor.model;
        var shape = editor.registry.get_definition("basic_shape_2d")!;
        var clip = model.create_actor(shape, 0)!;
        var actor = model.selected_actor()!;
        ActorUIRuntime Current() => (ActorUIRuntime)editor._runtime_for_clip(clip.id)!;
        string shaderPath = $"user://canvas_shape_{ActorData.new_id()}.gdshader";
        string root = ProjectSettings.GlobalizePath($"user://canvas_fixture_{ActorData.new_id()}");
        string projectFile = root.PathJoin(".proj/Project.tres"), textPath = root.PathJoin("TextSettings.tres");
        var originalProject = StaticData.get_loaded_project();
        using var project = Project.create("Canvas actor fixture");
        try
        {
            DirAccess.MakeDirRecursiveAbsolute(projectFile.GetBaseDir());
            if (ResourceSaver.Save(project, projectFile) != Error.Ok) throw new InvalidOperationException("Could not save the isolated canvas project.");
            project.TakeOverPath(projectFile);
            StaticData.set_loaded_project(project);
            var center = new Vector2(400, 300);
            Check(Current().anchor.Position.IsEqualApprox(center), "2D actors begin centered in screen space");
            Check(Current().visual.shape == 0, "The default 2D shape is a rectangle");
            var definition = editor.registry.get_object_definition("canvas_shader_material")!;
            Check(definition.base_type.ToString() == "shader_material" &&
                definition.find_property("shader_path")!.options["new_file_template"].AsString().Contains("shader_type canvas_item", StringComparison.Ordinal),
                "Canvas ShaderMaterial creates programs with the right shader type");
            foreach (string type in new[] { "text_2d", "image_2d", "video_2d", "basic_shape_2d", "line_2d", "particles_2d" })
                Check(editor.registry.get_definition(type)?.find_property("material")?.object_type.ToString() == "canvas_shader_material",
                    $"{type} accepts canvas shader materials");
            using var asset = definition.create_object();
            actor.set_value("material", ActorObjectReference.from_object(asset));
            void Evaluate() => Current().evaluate_clip(clip, 0);
            Evaluate();
            Check(Current().visual.Material == null, "An empty canvas material safely renders before code is supplied");
            string code = "shader_type canvas_item;\nuniform vec4 tint : source_color = vec4(1.0);\nvoid fragment() { COLOR = texture(TEXTURE, UV) * tint; }\n";
            var tint = new Color(0.2f, 0.7f, 0.9f, 1);
            var shader = new Shader { Code = code };
            asset.set_value("shader_path", shader);
            asset.set_value("uniforms", new Settings { [new StringName("tint")] = tint });
            Evaluate();
            Check(Current().visual.Material is ShaderMaterial assigned && assigned.GetShaderParameter("tint").AsColor() == tint,
                "The shape visual receives the canvas program and uniform");
            Check(Current().visual.solid_texture?.GetSize() == Vector2.One, "Canvas shapes expose a texture for shader UV sampling");
            using (var file = FileAccess.Open(shaderPath, FileAccess.ModeFlags.Write)) file.StoreString(code);
            asset.set_value("shader_path", shaderPath);
            Evaluate();
            Check(Current().visual.Material is ShaderMaterial loaded && loaded.Shader.GetMode() == Shader.Mode.CanvasItem,
                "Canvas shapes render shaders loaded from disk");
            var moved = new Vector2(50, -20);
            gizmo.begin_drag("position", center);
            gizmo.update_drag(center + moved);
            Check(actor.get_value("position").AsVector2() == moved, "Move handle previews live position");
            gizmo.finish_drag();
            model.undo();
            Check(actor.get_value("position").AsVector2() == Vector2.Zero, "One undo restores the exact pre-gesture position");
            model.redo();
            Check(actor.get_value("position").AsVector2() == moved, "Redo restores the move");
            Vector2 Anchor() => Current().anchor.Position;
            gizmo.begin_drag("rotation", Anchor() + Vector2.Right * 100);
            gizmo.update_drag(Anchor() + Vector2.Down * 100);
            gizmo.finish_drag();
            Check(Mathf.IsEqualApprox(actor.get_value("rotation").AsDouble(), 90), "The rotation handle turns the actor");
            model.undo();
            gizmo.begin_drag("scale", Anchor() + Vector2.Right * 100);
            gizmo.update_drag(Anchor() + Vector2.Right * 200);
            gizmo.finish_drag();
            Check(actor.get_value("scale").AsVector2() == Vector2.One * 2, "The scale handle resizes the actor");
            model.undo();
            gizmo.begin_drag("position", Anchor());
            gizmo.update_drag(Anchor() + Vector2.Right * 100);
            gizmo.finish_drag(true);
            Check(actor.get_value("position").AsVector2() == moved, "Cancel restores the original transform");
            model.selected_layer = 3;
            var parentClip = model.create_actor(shape, 0, new Settings
            {
                [new StringName("position")] = new Vector2(-100, 80), [new StringName("scale")] = Vector2.One * 2
            })!;
            var parent = model.actor_for_id(parentClip.actor_id)!;
            model.set_parent(actor.id, parent.id);
            Check(model.world_transform_2d_for(actor.id).Origin.IsEqualApprox(moved), "2D parenting preserves world position");
            Check(Anchor().IsEqualApprox(center + moved), "The nested viewport visual composes its parent transform");
            model.unparent(actor.id);
            Check(actor.get_value("position").AsVector2().IsEqualApprox(moved), "Unparent preserves position");
            model.undo();
            Check(actor.parent_id == parent.id, "Unparent supports undo");
            using var text = editor.registry.get_object_definition("text_settings")!.create_object();
            text.set_value("bold", true);
            text.set_value("font_size", 64.0);
            text.set_value("color", Colors.Coral);
            text.set_value("shadow", true);
            var textReference = ActorObjectReference.from_object(text);
            model.selected_layer = 1;
            var overlay = model.create_actor(editor.registry.get_definition("text_2d")!, 0, new Settings
            {
                [new StringName("text")] = "Hello", [new StringName("text_settings")] = textReference
            })!;
            var label = ((ActorUIRuntime)editor._runtime_for_clip(overlay.id)!).label;
            Check(label.Text == "Hello" && label.LabelSettings.FontSize == 64, "2D text evaluates reusable settings");
            Check(label.UseParentMaterial, "2D text inherits the actor canvas material");
            Check(label.LabelSettings.Font is SystemFont { FontWeight: 700 }, "System fonts support bold text");
            model.selected_layer = 2;
            var spatial = model.create_actor(editor.registry.get_definition("text_3d")!, 0,
                new Settings { [new StringName("text_settings")] = textReference })!;
            var spatialRuntime = (BasicActorRuntime)editor._runtime_for_clip(spatial.id)!;
            Check(spatialRuntime.content is Label3D { FontSize: 64 } && spatialRuntime.text_shadow?.Visible == true,
                "3D text uses the same authored size and shadow");
            var saved = ResourceSaver.Save(text, textPath);
            string absolute = ProjectSettings.GlobalizePath(textPath);
            Check(saved == Error.Ok && ActorFileImport.type_for_path(absolute).ToString() == "text_3d", "Text settings files map to text actor placement");
            var thumbnail = FileOperations.get_file_thumbnail(absolute);
            if (thumbnail.VariantType == Variant.Type.Signal)
            {
                var signal = thumbnail.AsSignal();
                var loadedThumbnail = await ToSignal(signal.Owner, signal.Name);
                thumbnail = loadedThumbnail.Length > 0 ? loadedThumbnail[0] : default;
            }
            Check(thumbnail.AsGodotObject() is Texture2D, "Text settings files have a native thumbnail");
            var placement = new ActorDimensionDialog();
            AddChild(placement);
            placement.build("Image");
            Check(placement.FindChild("Choose2D", true, false) != null && placement.FindChild("Choose3D", true, false) != null,
                "Image placement offers both 2D and 3D actors");
            placement.QueueFree();
        }
        finally
        {
            model.history.ClearHistory();
            editor.QueueFree();
            viewport.QueueFree();
            await Frame();
            DirAccess.RemoveAbsolute(shaderPath);
            DirAccess.RemoveAbsolute(textPath);
            DirAccess.RemoveAbsolute(projectFile);
            StaticData.set_loaded_project(originalProject);
        }
    }
}
