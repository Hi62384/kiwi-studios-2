using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;

public partial class ArchitectureAuthoringTest
{
    private async Task<Variant> PlanResult(Variant operation)
    {
        if (operation.VariantType != Variant.Type.Signal) return operation;
        var signal = operation.AsSignal();
        return (await ToSignal(signal.Owner, signal.Name))[0];
    }

    private async Task PlanWorkspace()
    {
        GetTree().Root.Size = new Vector2I(1440, 950);
        var workspace = new KiwiEnvironmentWorkspace();
        AddChild(workspace);
        KiwiEnvironmentWorkspace? reopened = null;
        const string path = "user://architecture_editor_state.res";
        try
        {
            await Frames();
            var building = BuildingSession.add(workspace.session, Vector3.Zero, 2)!;
            string id = building.id;
            var plan = (await PlanResult(BuildingUi.show_plan(workspace, building, 1))).As<BuildingPlan>();
            await Frames(5);
            Check(plan != null && plan.Visible && workspace.canvas.Visible && plan.Size.X >= 260, "Floor plan shares a resizable split with the 3D viewport");
            if (plan == null) return;
            BuildingSource Model() => Source(workspace.session.document.component(id)!);
            Godot.Collections.Array Layout(string kind) => Model().floors[0][kind].AsGodotArray();
            void Button(Vector2 point, bool pressed)
            {
                using var input = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = pressed, Position = plan.to_screen(point) };
                plan._GuiInput(input);
            }
            void Move(Vector2 point)
            {
                using var input = new InputEventMouseMotion { ButtonMask = MouseButtonMask.Left, Position = plan.to_screen(point) };
                plan._GuiInput(input);
            }
            void Drag(Vector2 from, Vector2 to)
            {
                Button(from, true);
                Move(to);
                Button(to, false);
            }
            int undo = workspace.session._undo.Count;
            plan.tool = "Wall";
            Drag(new Vector2(-2, 0), new Vector2(2, 0));
            Check(Layout("walls").Count == 5 && workspace.session._undo.Count == undo + 1, "One plan gesture authors a real wall and its geometry");
            workspace.session.undo();
            Check(Layout("walls").Count == 4, "Undo removes the wall");
            var corner = new Vector2(-3, -4);
            plan.tool = "Select";
            Button(corner, true);
            Move(new Vector2(-2.5f, -4));
            plan.cancel();
            Check(Layout("walls")[0].AsGodotDictionary()["a"].AsVector2() == corner, "Cancel restores connected endpoints");
            plan.tool = "Room";
            Drag(new Vector2(-3, 1.5f), new Vector2(-1.5f, 4));
            var rooms = Layout("rooms").Select(room => room.AsGodotDictionary()["polygon"].AsVector2Array()).ToArray();
            Check(rooms.Length == 2 && workspace.session.document.validate().Length == 0, "Room drawing partitions shared walls");
            Check(!rooms.SelectMany((room, index) => rooms.Take(index).SelectMany(other => Geometry2D.IntersectPolygons(other, room)))
                .Any(polygon => Geometry2D.TriangulatePolygon(polygon).Length > 0), "Boundary-attached rooms do not overlap");
            var seen = new HashSet<(Vector2, Vector2)>();
            Check(Layout("walls").All(value =>
            {
                var wall = value.AsGodotDictionary();
                var a = wall["a"].AsVector2();
                var b = wall["b"].AsVector2();
                return !seen.Contains((b, a)) && seen.Add((a, b));
            }), "Room plans retain one wall per shared boundary");
            plan.cutaway = true;
            await Frames(5);
            BuildingUi._frame(workspace);
            bool Visible(string suffix) => ((KiwiEnvironmentRuntime)workspace.canvas.renderer).nodes[id + suffix].As<Node3D>().Visible;
            Check(!Visible(":roof") && !Visible(":floor1:wall:wall0") && Visible(":floor0:wall:wall0"),
                "Interior cutaway hides the roof and upper levels");
            var instance = workspace.session.document.instantiate_model();
            try
            {
                Check(workspace.session.document.components.All(item => item.visible) &&
                    instance.FindChildren("*", "Node3D", owned: false).OfType<Node3D>()
                        .Any(node => node.GetMeta("kiwi_component_id", "").AsString() == id + ":roof" && node.Visible),
                    "Cutaway preserves authored geometry and the roof on instances");
            }
            finally { instance.Free(); }
            Transform3D camera = workspace.canvas.camera.Transform;
            var saved = await PlanResult(workspace.save_to(path));
            Check(saved.AsInt32() == (int)Error.Ok, "Architecture saves via the workspace");
            workspace.Hide();
            reopened = new KiwiEnvironmentWorkspace();
            AddChild(reopened);
            await Frames();
            reopened.open_source(path);
            await Frames(10);
            var restored = reopened.GetMeta("building_plan", default).AsGodotObject() as BuildingPlan;
            Check(restored is { cutaway: true, Visible: true }, "Saved floor plan and cutaway reopen in the editor");
            Check(reopened.canvas.camera.Transform.IsEqualApprox(camera), "Reopening preserves the exact editing camera");
            reopened.QueueFree();
            reopened = null;
            workspace.Show();
            await Frames(5);
            await PlanResult(BuildingUi.show_plan(workspace, workspace.session.document.component(id)!, 2));
            Check(!plan.Visible && workspace.canvas.Visible, "3D-only mode restores the plan's space to the viewport");
        }
        finally
        {
            reopened?.QueueFree();
            workspace.QueueFree();
            await Frames(3);
            DirAccess.RemoveAbsolute(path);
        }
    }
}
