using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using Strings = Godot.Collections.Array<string>;

public partial class SceneControlsTest
{
    private async Task Sections()
    {
        using var registry = new ActorRegistry();
        BasicActors.register_all(registry);
        using var model = new ActorTimeline();
        var definition = registry.get_definition("point_3d")!;
        var tree = new ActorSceneTree();
        AddChild(tree);
        try
        {
            Check(model.sections.Count == 1, "A new timeline has a default section");
            var first = model.create_actor(definition, 0)!;
            var child = model.create_actor(definition, 6)!;
            model.set_parent(child.actor_id, first.actor_id);
            var section = model.create_section()!;
            Check(model.visible_clips().Count == 0 && model.selected_ids.Count == 0, "Switching sections resets selection and filters clips");
            var second = model.create_actor(definition, 0)!;
            var parent = model.actor_for_id(first.actor_id)!;
            var childActor = model.actor_for_id(child.actor_id)!;
            Check(second.start_time == 0 && model.actor_for_id(second.actor_id)!.section_id == section.id,
                "Actors create in the selected section without cross-section collisions");
            model.select_all();
            Check(model.selected_ids.SequenceEqual(new[] { second.id }), "Select all stays in the selected section");
            Check(!model.can_set_parent(first.actor_id, second.actor_id), "Cross-section parenting is rejected");
            model.move_to_section(new Strings { first.actor_id, child.actor_id }, section.id);
            Check(model.visible_clips().Count == 3 && childActor.parent_id == first.actor_id, "Moving a branch preserves hierarchy");
            Check(model.can_place_group(new Settings()), "Moving into an occupied section preserves non-overlap");
            model.undo();
            Check(parent.section_id == "default" && childActor.section_id == "default", "Undo restores both section memberships");
            model.redo();
            Check(childActor.section_id == section.id, "Redo restores the move");
            model.select_section("default");
            Check(model.visible_clips().Count == 0, "The previous section is empty after moving the branch");
            model.select_section(section.id);
            var grandchild = model.create_actor(definition, 12)!;
            model.set_parent(grandchild.actor_id, child.actor_id);
            bool Visible(ActorClip clip) => model.clip_is_visible(model._index_of(clip.id));
            model.set_timeline_children_visible(first.actor_id, false);
            Check(Visible(first) && !Visible(child) && !Visible(grandchild), "Hiding a branch hides descendants");
            Check(!model.can_place(first.id, child.start_time, first.duration, child.layer), "Parents cannot overlap hidden children");
            model.select_all();
            Check(!model.is_selected(child.id) && !model.is_selected(grandchild.id), "Timeline select all omits hidden descendants");
            model.undo();
            Check(Visible(grandchild), "Undo restores descendants");
            model.set_timeline_children_visible(child.actor_id, false);
            model.set_timeline_children_visible(first.actor_id, false);
            model.set_timeline_children_visible(first.actor_id, true);
            Check(Visible(child) && !Visible(grandchild), "Expanding an ancestor respects the child's visibility toggle");
            using var copy = childActor.copy_actor();
            Check(!copy.show_timeline_children, "Copying an actor preserves child visibility");
            tree.setup(model, registry);
            await Frame();
            await Frame();
            int count = model.sections.Count;
            tree._section_button_clicked(tree._items[child.actor_id].As<TreeItem>(), 0, 1, (int)MouseButton.Left);
            Check(childActor.show_timeline_children && model.sections.Count == count, "Tree control reveals descendants without creating a section");
            await Frame();
            Check(Visible(grandchild), "Scene tree visibility updates the timeline immediately");
            string[] selection = model.selected_ids.ToArray();
            model.delete_section(section.id);
            Check(model.actors.Count == 0 && model.sections.Count == 1 && model.selected_section_id == "default",
                "Deleting a section removes its contents and selects another");
            model.undo();
            Check(model.actors.Count == 4 && model.selected_ids.SequenceEqual(selection) &&
                model.actor_for_id(grandchild.actor_id)!.parent_id == child.actor_id, "Undo restores section, hierarchy and selection");
            model.redo();
            Check(model.actors.Count == 0 && model.section_for_id(section.id) == null, "Redo removes the section again");
            model.delete_section("default");
            Check(model.sections.Count == 1 && model.sections[0].id != "default", "Deleting the last section replaces it with a blank section");
            model.undo();
            Check(model.sections.Count == 1 && model.selected_section_id == "default", "Undo restores the last section without the replacement");
        }
        finally
        {
            model.history.ClearHistory();
            tree.QueueFree();
            await Frame();
        }
    }

    private async Task Parenting()
    {
        using var registry = new ActorRegistry();
        BasicActors.register_all(registry);
        var definition = registry.get_definition("point_3d")!;
        using var model = new ActorTimeline();
        var parentClip = model.create_actor(definition, 0)!;
        var childClip = model.create_actor(definition, 6)!;
        var grandchildClip = model.create_actor(definition, 12)!;
        var parent = model.actor_for_id(parentClip.actor_id)!;
        var child = model.actor_for_id(childClip.actor_id)!;
        var grandchild = model.actor_for_id(grandchildClip.actor_id)!;
        Vector3 Local(ActorData actor) => actor.get_value("position").AsVector3();
        Vector3 World(ActorData actor) => model.world_transform_for(actor.id).Origin;
        Vector3 X(float distance) => Vector3.Right * distance;
        parent.set_value("position", X(10));
        child.set_value("position", X(12));
        grandchild.set_value("position", X(13));
        var tree = new ActorSceneTree { CustomMinimumSize = new Vector2(300, 240), Size = new Vector2(300, 240) };
        AddChild(tree);
        try
        {
            model.set_parent(child.id, parent.id);
            Check(child.parent_id == parent.id && Local(child).IsEqualApprox(X(2)) && World(child).IsEqualApprox(X(12)),
                "Parenting preserves a child's world transform");
            model.set_parent(grandchild.id, child.id);
            Check(grandchild.parent_id == child.id && Local(grandchild).IsEqualApprox(X(1)) && World(grandchild).IsEqualApprox(X(13)),
                "Nested parenting preserves world transforms");
            Check(!model.can_set_parent(parent.id, grandchild.id), "Parent cycles are rejected");
            model.set_parent(parent.id, grandchild.id);
            Check(parent.parent_id.Length == 0, "A cycle attempt leaves the hierarchy intact");
            model.unparent(child.id);
            Check(child.parent_id.Length == 0 && Local(child).IsEqualApprox(X(12)), "Unparenting preserves world transform");
            model.undo();
            Check(child.parent_id == parent.id && Local(child).IsEqualApprox(X(2)), "Undo restores parent and local transform");
            model.redo();
            Check(child.parent_id.Length == 0 && Local(child).IsEqualApprox(X(12)), "Redo restores the root transform");
            model.set_parent(child.id, parent.id);
            tree.setup(model, registry);
            await Frame();
            TreeItem Row(ActorData actor) => tree._items[actor.id].As<TreeItem>();
            Check(Row(child).GetParent() == Row(parent) && Row(grandchild).GetParent() == Row(child), "Scene tree displays nested parenting");
            using var mouse = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true };
            void Click(ActorData actor)
            {
                mouse.Position = tree.GetItemAreaRect(Row(actor)).GetCenter();
                tree._GuiInput(mouse);
            }
            Click(parent);
            mouse.CtrlPressed = true;
            Click(grandchild);
            Check(model.selected_ids.Count == 2 && model.selected_id == grandchildClip.id, "Ctrl-click adds an actor and makes it primary");
            mouse.CtrlPressed = false;
            mouse.ShiftPressed = true;
            tree._selection_anchor = parent.id;
            Click(grandchild);
            Check(model.selected_ids.Count == 3 && model.selected_id == grandchildClip.id, "Shift-click selects the visible range");

            var root = tree.GetRoot();
            tree.ScrollToItem(root);
            await Frame();
            Vector2 location = tree.GetItemAreaRect(root).GetCenter();
            using var drag = new Settings { ["type"] = "actor_scene_tree", ["actor_id"] = grandchild.id };
            Check(tree._CanDropData(location, drag), "The scene root accepts reparenting");
            tree._DropData(location, drag);
            Check(grandchild.parent_id.Length == 0, "Dropping on the root unparents the actor");
            model.undo();
            Check(grandchild.parent_id == child.id, "Undo restores the dragged actor hierarchy");

            var parentRuntime = definition.create_runtime(parent)!;
            var childRuntime = definition.create_runtime(child)!;
            var grandchildRuntime = definition.create_runtime(grandchild)!;
            AddChild(parentRuntime);
            AddChild(childRuntime);
            AddChild(grandchildRuntime);
            childRuntime.Reparent(parentRuntime.parenting_node());
            grandchildRuntime.Reparent(childRuntime.parenting_node());
            parentRuntime.evaluate_clip(parentClip, 12);
            childRuntime.evaluate_clip(childClip, 12);
            grandchildRuntime.evaluate_clip(grandchildClip, 12);
            Check(grandchildRuntime.GetNode<Node3D>("Transform").GlobalPosition.IsEqualApprox(X(13)),
                "Transforms evaluate through inactive parent clips");
            parentRuntime.Free();
            model.select(parentClip.id);
            model.delete_selected();
            Check(model.actor_for_id(parent.id) == null && child.parent_id.Length == 0 && World(child).IsEqualApprox(X(12)),
                "Deleting a root promotes children and preserves world transforms");
            model.undo();
            Check(model.actor_for_id(parent.id) == parent && child.parent_id == parent.id && Local(child).IsEqualApprox(X(2)),
                "Undo restores the hierarchy and local transforms");
            model.select(childClip.id);
            model.delete_selected();
            Check(grandchild.parent_id == parent.id && World(grandchild).IsEqualApprox(X(13)),
                "Deleting a middle parent promotes descendants to their grandparent");
            model.undo();
            Check(grandchild.parent_id == child.id && Local(grandchild).IsEqualApprox(X(1)), "Undo restores the nested branch");
        }
        finally
        {
            model.history.ClearHistory();
            tree.QueueFree();
            await Frame();
        }
    }
}
