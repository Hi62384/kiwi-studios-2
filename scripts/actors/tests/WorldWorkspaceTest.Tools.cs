using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;

public partial class WorldWorkspaceTest
{
    private async Task SettlementSites()
    {
        var world = KiwiWorldSession.add(Session, Vector3.Zero, true)!;
        string id = world.id;
        for (int frame = 0; frame < 4; frame++) await Frame();
        var menu = Button<MenuButton>("MenuButton", control => control.Text == "＋ Settlement ▾");
        Check(menu != null && menu.GetPopup().GetItemIndex(100) >= 0,
            "Settlement creation offers automatic terrain placement alongside manual creation");
        if (menu == null) return;

        int history = Session._undo.Count;
        menu.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed, 100);
        ulong deadline = Time.GetTicksMsec() + 30000;
        while (Time.GetTicksMsec() < deadline)
        {
            await Frame();
            if (Source(id).settlements.Count == 1 && !Session._pending_source_valid()) break;
        }
        Check(Source(id).settlements.Count == 1 && _workspace.GetMeta("world_section").AsInt32() == 2 &&
            Session._undo.Count == history + 1, "Automatic placement creates source and settlement as one undoable action");
        for (int frame = 0; frame < 5; frame++) await Frame();
        var finder = Button<Button>("Button", control => control.Text == "Find suitable site");
        Check(finder != null && !finder.Disabled && Session.environment()!.validate().Length == 0,
            "Existing settlements expose the site finder in their contextual inspector");
        Session.undo();
        for (int frame = 0; frame < 5; frame++) await Frame();
        Check(Source(id).settlements.Count == 0 && Session._undo.Count == history, "One undo removes the generated settlement");
        await WorldEdit.Flush(Session);
    }

    private async Task Forests()
    {
        string id = KiwiWorldSession.add(Session, Vector3.Zero, true)!.id;
        var source = Source(id).copy();
        source.dimensions = new Vector2(64, 64);
        source.configure_regions();
        WorldEdit.request(Session, id, source);
        await WorldEdit.Flush(Session);
        for (int frame = 0; frame < 4; frame++) await Frame();
        var create = Button<MenuButton>("MenuButton", control => control.Text == "♧ Add forest ▾");
        Check(create != null && create.GetPopup().ItemCount == 8, "World inspector exposes all eight forest profiles");
        if (create == null) return;
        create.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed, 0);
        await SettleForest();
        Check(Source(id).forests.Count == 1 && _workspace.GetMeta("world_section").AsInt32() == 4,
            "Choosing a profile creates native rules and opens contextual controls");
        var batches = Renderer.nodes.Values.Select(value => value.As<Node3D>())
            .SelectMany(node => node.FindChildren("*", "MultiMeshInstance3D", owned: false).OfType<MultiMeshInstance3D>())
            .Select(node => node.Multimesh).OfType<MultiMesh>().ToArray();
        Check(Renderer.errors.Length == 0 && batches.Length >= 7 && batches.Sum(batch => batch.InstanceCount) > 100,
            "Multi-species vegetation reaches the native renderer in bounded batches");

        const string path = "user://world_forest_workspace.res";
        try
        {
            bool saved = await Save(path);
            using var empty = new KiwiEnvironmentDocument();
            _workspace.open_source(empty);
            await Frame();
            bool opened = _workspace.open_source(path);
            await SettleForest();
            Check(saved && opened && _workspace.GetMeta("world_section").AsInt32() == 4 && Renderer.instances > 100,
                "Reopening restores forest controls, native palettes and rendered instances");
            var edit = Button<Button>("Button", control => control.Text == "Edit Canopy");
            edit?.EmitSignal(BaseButton.SignalName.Pressed);
            Check(edit != null && Session.environment()!.component_kind(Session.primary()!.id) == "scatter",
                "Edit Canopy opens the layer scatter tools");
            Session.select(id);
            await Capture("world_forest_workspace", 85);
        }
        finally { DirAccess.RemoveAbsolute(path); }
    }

    private async Task SettleForest()
    {
        await WorldEdit.Flush(Session);
        for (int frame = 0; frame < 900; frame++)
        {
            await Frame();
            if (frame > 5 && !_workspace.canvas._pending_sync && Renderer.pending_assets.Count == 0 &&
                Renderer.pending_chunks.Count == 0 && Renderer.scatter_jobs.Count == 0) return;
        }
        throw new TimeoutException("Forest render jobs did not settle.");
    }

    private static void RoadClick(KiwiEnvironmentViewport canvas, Vector2 point, bool pressed)
    {
        using var input = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Position = point, Pressed = pressed };
        canvas._GuiInput(input);
    }

    private async Task DrawRoad()
    {
        string id = KiwiWorldSession.add(Session)!.id;
        var canvas = _workspace.canvas;
        canvas.distance = 100;
        canvas.update_camera();
        canvas.environment_tool = "Draw road";
        Vector2 first = canvas.project(new Vector3(-20, 0, 0));
        Vector2 last = canvas.project(new Vector3(20, 0, 0));
        RoadClick(canvas, first, true);
        RoadClick(canvas, first, false);
        Check(canvas.road_tool._first.VariantType == Variant.Type.Vector3 && Source(id).roads.Count == 0,
            "First click previews an endpoint without creating partial geometry");
        using var hover = new InputEventMouseMotion { Position = last };
        canvas._GuiInput(hover);
        await Frame();
        var point = canvas.road_tool._hover;
        Check(point.VariantType == Variant.Type.Vector3 && point.AsVector3().DistanceTo(new Vector3(20, 0, 0)) < 0.05f &&
            Source(id).roads.Count == 0, "Road preview follows the cursor without committing partial geometry");
        RoadClick(canvas, last, true);
        RoadClick(canvas, last, false);
        await Settle();
        var source = Source(id);
        Check(source.roads.Count == 1 && Session.document.components.Count >= 2, "Two clicks generate a continuous road");
        Check(Renderer.nodes.Count == Session.document.components.Count && Renderer.pending_assets.Count == 0,
            "Generated road geometry reaches the renderer within its upload budget");

        canvas.environment_tool = "Road points";
        Vector3 original = source.roads[0]["points"].AsVector3Array()[1];
        Vector3 target = original + new Vector3(0, 0, 12);
        RoadClick(canvas, canvas.project(original), true);
        using var move = new InputEventMouseMotion { Position = canvas.project(target) };
        canvas._GuiInput(move);
        RoadClick(canvas, move.Position, false);
        await WorldEdit.Flush(Session);
        source = Source(id);
        Vector3 moved = source.roads[0]["points"].AsVector3Array()[1];
        Check(moved.DistanceTo(target) < 0.05f && source.nodes[source.roads[0]["to"]].AsVector3().IsEqualApprox(moved),
            "Dragging the handle updates the control point and shared endpoint");
        Session.undo();
        Check(Source(id).roads[0]["points"].AsVector3Array()[1].IsEqualApprox(original), "One undo restores the handle gesture");

        canvas.environment_tool = "Draw road";
        RoadClick(canvas, first, true);
        using var cancel = new InputEventKey { Keycode = Key.Escape, Pressed = true };
        canvas._GuiInput(cancel);
        RoadClick(canvas, first, false);
        Check(canvas.road_tool._first.VariantType == Variant.Type.Nil, "Escape cancels the pending road");
        const string path = "user://world_workspace.res";
        try
        {
            bool saved = await Save(path);
            using var loaded = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved && loaded != null && loaded.validate().Length == 0 &&
                Source(loaded.component(id)!).roads.Count == 1, "Normal save preserves the editable road hierarchy");
        }
        finally { DirAccess.RemoveAbsolute(path); }
        await Capture("world_roads_workspace", 100);
    }

    private async Task Props()
    {
        string id = KiwiWorldSession.add(Session, Vector3.Zero, true)!.id;
        var source = KiwiWorldSession.add_road(Source(id), new Vector3(-40, 0.03f, 0), new Vector3(40, 0.03f, 0));
        using var model = new KiwiModelDocument();
        var component = new KiwiModelComponent { id = "column", title = "Columns", generator = "Architecture / Column" };
        component.parameters = KiwiArchitecturalComponent.defaults(component.generator);
        component.mesh = KiwiArchitecturalComponent.generate(component.generator, component.parameters);
        component.surface_materials.Add(new StandardMaterial3D { AlbedoColor = new Color("ddd4bc") });
        model.components.Add(component);
        WorldEdit.request(Session, id, KiwiWorldProps.create(source, model));
        await WorldEdit.Flush(Session);
        _workspace.SetMeta("world_section", 5);
        _workspace._refresh_properties();
        await SettleForest();

        MenuButton? Menu() => Button<MenuButton>("MenuButton", control => control.Text == "＋ Objects ▾");
        var menu = Menu();
        bool controls = _workspace.FindChildren("*", "Label", owned: false).OfType<Label>()
            .Any(label => label.IsVisibleInTree() && label.Text == "Distance from road");
        Check(menu != null && menu.GetPopup().GetItemIndex(100) >= 0 &&
            menu.GetPopup().GetItemText(0) == "Along roads…" && controls, "Object placement shows file-based and built-in models with roadside controls");
        var edit = Button<Button>("Button", control => control.Text == "Edit layer filters and palette");
        edit?.EmitSignal(BaseButton.SignalName.Pressed);
        Check(edit != null && Session.environment()!.component_kind(Session.primary()!.id) == "scatter",
            "Placement layers open the native palette and filtering tools");
        Session.select(id);
        _workspace.canvas.target = Vector3.Zero;
        _workspace.canvas.distance = 75;
        _workspace.canvas.update_camera();
        const string path = "user://world_props_workspace.res";
        try
        {
            bool saved = await Save(path);
            using var empty = new KiwiEnvironmentDocument();
            _workspace.open_source(empty);
            await Frame();
            bool opened = _workspace.open_source(path);
            await SettleForest();
            Check(saved && opened && _workspace.GetMeta("world_section").AsInt32() == 5 && Renderer.instances > 5,
                "Save and reopen preserve prop placement, rendered instances and contextual controls");
            await Capture("world_props_workspace", 75);
            menu = Menu();
            menu?.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed, 100);
            await WorldEdit.Flush(Session);
            var rules = Source(id).prop_rules;
            Check(menu != null && rules.Count == 2 && rules[^1]["name"].AsString() == "Park bench" && rules[^1]["sidewalk"].AsBool(),
                "Built-in creation installs an editable sidewalk palette");
        }
        finally { DirAccess.RemoveAbsolute(path); }
    }
}
