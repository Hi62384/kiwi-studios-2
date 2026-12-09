using System;
using System.Threading.Tasks;
using Godot;

public partial class SceneControlsTest
{
    private async Task ViewportAndScroll()
    {
        var workspace = new Control { Size = new Vector2(1000, 650) };
        AddChild(workspace);
        var world = new Node3D { Name = "World" };
        workspace.AddChild(world);
        var viewport = new SubViewport { Name = "SubViewport", Size = new Vector2I(640, 360) };
        world.AddChild(viewport);
        viewport.AddChild(new Camera3D { CullMask = 1, Current = true });
        var column = new VBoxContainer();
        workspace.AddChild(column);
        var shaders = new ShaderCodeEditor();
        workspace.AddChild(shaders);
        var row = new HSplitContainer();
        column.AddChild(row);
        var timeline = new VSplitContainer();
        row.AddChild(timeline);
        var upper = new HSplitContainer { Name = "HSplitContainer" };
        timeline.AddChild(upper);
        upper.AddChild(new Control());
        upper.AddChild(new Panel { Name = "PropertiesPanel" });
        var editor = GD.Load<PackedScene>("res://Workspaces/SceneWorkspace/Timeline.tscn").Instantiate<ActorTimelineEditor>();
        timeline.AddChild(editor);
        var model = editor.model;
        try
        {
            async Task Settle(int count = 3)
            {
                for (int i = 0; i < count; i++) await Frame();
            }
            await Settle();
            Check(editor.runtime_holder?.GetParent() == viewport, "Actor runtimes belong to the main viewport");
            var shape = editor.registry.get_definition("basic_shape")!;
            int typeIndex = editor._definitions.IndexOf(shape);
            async Task Create()
            {
                var creation = editor.create_actor(typeIndex);
                if (creation.VariantType != Variant.Type.Signal) return;
                var signal = creation.AsSignal();
                await ToSignal(signal.Owner, signal.Name);
            }
            await Create();
            var clip = model.clips[0];
            var actor = model.actor_for_id(clip.actor_id)!;
            ActorRuntime Runtime() => editor._runtime_for_clip(clip.id)!;
            var runtime = (BasicActorRuntime)Runtime();
            var mesh = runtime.content as MeshInstance3D ?? throw new InvalidOperationException("The primitive actor did not create its visible mesh.");
            Check(mesh.Layers == 1 && mesh.Position == new Vector3(0, 0, -3) && mesh.Visible, "New shapes render in front of the main camera");
            var material = editor.registry.get_object_definition("material")!;
            model.edit_property(actor, shape, "material", ActorObjectReference.from_object(material.create_object()));
            model.history.ClearHistory();
            var inspector = editor.inspector!;
            var hint = editor.hint_label!;
            inspector._rebuild_selected();
            inspector.select_main_tab("Actor");
            inspector.select_section("Transform");
            T Find<T>(string name) where T : Control => (T)inspector.FindChild(name, true, false);
            var position = Find<DragNumber>("position_0");
            string action = model.history.GetCurrentActionName();
            position.EmitSignal("interaction_started");
            position.SetValueNoSignal(2);
            position.EmitSignal("preview_changed", 2.0);
            Check(mesh.Position.X == 2 && actor.get_value("position").AsVector3().X == 2, "Numeric preview updates the actor before release");
            Check(model.history.GetCurrentActionName() == action, "Dragging a numeric value does not create premature history");
            position.EmitSignal("drag_committed", 2.0);
            position.EmitSignal("interaction_ended");
            Check(model.history.GetCurrentActionName() == "Change Position", "Releasing commits a single position edit");
            editor.undo();
            Check(mesh.Position.X == 0, "Undo restores the earlier viewport pose");
            inspector.select_main_tab("Properties");
            inspector.select_section("Appearance");
            var materialSlot = Find<ActorResourceSlot>("material_resource");
            materialSlot.ButtonPressed = true;
            await Settle();
            var color = Find<LiveColorPickerButton>("tint");
            var swatch = (ColorRect)color.FindChild("ColorSwatch", false, false);
            Color OriginalColor() => ((StandardMaterial3D)mesh.MaterialOverride).AlbedoColor;
            var original = OriginalColor();
            Check(swatch.Color == color.Color, "Color property button displays the current swatch");
            action = model.history.GetCurrentActionName();
            color.begin_session();
            color.GetPopup().Show();
            color.Color = Colors.Red;
            color._on_color_changed(Colors.Red);
            Check(swatch.Color == Colors.Red, "Color preview updates its swatch");
            Check(color.dragging && hint.Text == "Esc cancels color drag", "The first color change starts a cancelable gesture");
            Check(OriginalColor() == Colors.Red && model.history.GetCurrentActionName() == action,
                "The viewport previews the selected color without recording history");
            color.finish_drag();
            Check(model.history.GetCurrentActionName() == "Change Tint" && !hint.Text.Contains("Esc cancels", StringComparison.Ordinal),
                "Color release records one edit and clears the hint");
            editor.undo();
            Check(OriginalColor() == original, "Undo restores the original material color");
            color.begin_drag();
            color.Color = Colors.Blue;
            color.EmitSignal("preview_changed", Colors.Blue);
            color.cancel_drag();
            Check(OriginalColor() == original, "Cancel restores the live material without committing");
            color.GetPopup().Hide();
            Check(!hint.Text.Contains("Esc cancels", StringComparison.Ordinal), "Popup closing clears the color hint");

            inspector.Size = new Vector2(260, 170);
            await Settle();
            inspector.scroll_vertical = 70;
            await Settle();
            int scroll = inspector.scroll_vertical;
            Check(scroll > 0 && editor.inspector_ui_state.page_scroll_for(actor.id, inspector._main_tab, inspector._section) > 0,
                "The actor's page owns its inspector scroll");
            model.create_actor(shape, 6);
            await Settle();
            model.select(clip.id);
            await Settle();
            Check(inspector.scroll_vertical == scroll, "Reselecting an actor restores its inspector scroll");
            inspector._rebuild_selected();
            await Settle();
            Check(inspector.scroll_vertical == scroll, "Rebuilding controls preserves scroll");
            var canvas = editor.canvas!;
            var horizontal = editor.h_scroll!;
            var vertical = editor.v_scroll!;
            canvas.Size = new Vector2(500, 180);
            editor._refresh();
            void Wheel(MouseButton button, float y)
            {
                using var input = new InputEventMouseButton { ButtonIndex = button, Pressed = true, Position = new Vector2(250, y), Factor = 1 };
                canvas._GuiInput(input);
            }
            double x = horizontal.Value;
            Wheel(MouseButton.WheelDown, 10);
            Check(horizontal.Value > x && canvas.scroll_time == horizontal.Value, "Wheel over the time ruler scrolls horizontally");
            for (int layer = 1; layer <= 8; layer++)
            {
                model.selected_layer = layer;
                await Create();
            }
            editor._refresh();
            double y = vertical.Value;
            x = horizontal.Value;
            float rows = (float)ActorTimelineCanvas.header_height() + 20;
            Wheel(MouseButton.WheelDown, rows);
            Check(vertical.Value > y && canvas.scroll_rows == vertical.Value, "Wheel over the layers scrolls vertically");
            Wheel(MouseButton.WheelUp, rows);
            Check(horizontal.Value == x, "Layer scrolling leaves horizontal position intact");
            ulong identity = Runtime().GetInstanceId();
            shaders.EmitSignal(ShaderCodeEditor.SignalName.shader_changed, default(Variant));
            Check(Runtime().GetInstanceId() != identity, "Shader changes recreate affected viewport runtimes");
        }
        finally
        {
            model.history.ClearHistory();
            workspace.QueueFree();
            await Frame();
        }
    }
}
