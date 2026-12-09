using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class WorldWorkspaceTest : Node
{
    [Export(PropertyHint.Enum, "Connections,Recipes,Road Blocks,Districts,Settlement Sites,Forests,Draw Road,Props,Road Inspector,Settlement Workspace,Live Dependencies")] public int Suite { get; set; }
    private int _checks;
    private int _failures;
    private KiwiEnvironmentWorkspace _workspace = null!;
    private KiwiEnvironmentSession Session => _workspace.session;
    private KiwiEnvironmentRuntime Renderer => (KiwiEnvironmentRuntime)_workspace.canvas.renderer;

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
        GetTree().Root.Size = new Vector2I(1440, 950);
        _workspace = new KiwiEnvironmentWorkspace();
        AddChild(_workspace);
        try
        {
            for (int frame = 0; frame < 4; frame++) await Frame();
            switch (Suite)
            {
                case 0: await Connections(); break;
                case 1: await Recipes(); break;
                case 2: await RoadBlocks(); break;
                case 3: await Districts(); break;
                case 4: await SettlementSites(); break;
                case 5: await Forests(); break;
                case 6: await DrawRoad(); break;
                case 7: await Props(); break;
                case 8: await RoadInspector(); break;
                case 9: await SettlementWorkspace(); break;
                case 10: await LiveDependencies(); break;
                default: throw new InvalidOperationException("Unknown world workspace fixture.");
            }
        }
        catch (Exception error)
        {
            _failures++;
            GD.PushError(error.ToString());
        }
        finally
        {
            Session._undo.Clear();
            Session._redo.Clear();
            _workspace.QueueFree();
            await Frame();
            for (int frame = 0; frame < 3; frame++)
            {
                await Frame();
                GC.Collect();
                GC.WaitForPendingFinalizers();
            }
            GD.Print($"WORLD_WORKSPACE suite={Suite} checks={_checks} failures={_failures}");
            GetTree().Quit(_failures);
        }
    }

    private async Task Settle()
    {
        await WorldEdit.Flush(Session);
        for (int frame = 0; frame < 900; frame++)
        {
            await Frame();
            if (frame > 5 && !_workspace.canvas._pending_sync && Renderer.pending_assets.Count == 0 && Renderer.pending_chunks.Count == 0)
                return;
        }
        throw new TimeoutException("Workspace renderer did not flush its queued updates.");
    }

    private async Task<bool> Save(string path)
    {
        Variant result = _workspace.save_to(path);
        if (result.VariantType == Variant.Type.Signal)
        {
            var signal = result.AsSignal();
            var args = await ToSignal(signal.Owner, signal.Name);
            if (args.Length != 1) return false;
            result = args[0];
        }
        return result.VariantType == Variant.Type.Int && result.AsInt32() == (int)Error.Ok;
    }

    private async Task Capture(string name, double distance)
    {
        if (DisplayServer.GetName() == "headless") return;
        _workspace.canvas.target = Vector3.Zero;
        _workspace.canvas.distance = distance;
        _workspace.canvas.update_camera();
        for (int frame = 0; frame < 3; frame++) await ToSignal(RenderingServer.Singleton, RenderingServer.SignalName.FramePostDraw);
        using var image = GetTree().Root.GetTexture().GetImage();
        image.SavePng($"user://{name}.png");
    }

    private T? Button<T>(string type, Func<T, bool> matches) where T : BaseButton =>
        _workspace.FindChildren("*", type, owned: false).OfType<T>().FirstOrDefault(button =>
            button.IsVisibleInTree() && !button.IsQueuedForDeletion() && matches(button));

    private KiwiModelComponent WorldRoot(string id) => Session.document.component(id)!;
    private static WorldSource Source(KiwiModelComponent item) => (WorldSource)KiwiWorldSession.source(item)!;
    private WorldSource Source(string id) => Source(WorldRoot(id));
    private KiwiEnvironmentTerrain Terrain(string id) => (KiwiEnvironmentTerrain)Session.environment()!.terrain(id)!;
    private static bool Good(Settings result) => result["errors"].AsStringArray().Length == 0;

    private async Task Connections()
    {
        var world = KiwiWorldSession.add(Session, Vector3.Zero, true)!;
        string id = world.id;
        var initial = Source(world);
        var terrain = Terrain(initial.terrain_id);
        var hydrology = new KiwiTerrainHydrology { automatic_rivers = false, automatic_lakes = false };
        hydrology.manual_rivers.Add(new Settings
        {
            ["id"] = "river", ["points"] = new Vector3[] { new(0, 0, -128), new(0, 0, 128) }, ["width"] = 12.0,
            ["depth"] = 1.0, ["follow_terrain"] = false
        });
        terrain.hydrology = hydrology;
        terrain.prepare_water();
        var first = KiwiWorldSettlement.create(initial, new Vector3(-70, 0, 0));
        var source = (WorldSource)KiwiWorldSettlement.create(first, new Vector3(70, 0, 0));
        foreach (var settlement in source.settlements)
        {
            settlement["radius"] = 16.0;
            settlement["blocks"] = 1;
            settlement["height_max"] = 1;
        }
        _workspace.SetMeta("world_section", 6);
        var result = (await WorldEdit.Request(Session, id, source, "Build connections")).AsGodotDictionary();
        await Settle();
        var connections = WorldRoot(id).parameters["world_connections"].AsGodotArray();
        Check(Good(result) && connections.Count == 1 && connections[0].AsGodotDictionary()["bridges"].AsInt32() > 0,
            "Actual workspace renders two connected settlements across river terrain");
        var edit = Button<Button>("Button", button => button.Text == "Make connection roads editable");
        var settings = Button<Button>("Button", button => button.Text == "Allow bridges and approaches");
        Check(edit != null && settings != null && Renderer.errors.Length == 0, "Connection inspector is visible with completed native uploads");
        await Capture("world_connections_workspace", 140);
        edit?.EmitSignal(BaseButton.SignalName.Pressed);
        await Settle();
        Check(Source(id).roads.Count > 0 && _workspace.GetMeta("world_section").AsInt32() == 1,
            "Inspector promotes connections to editable road sources");
        Session.undo();
        await Settle();
        const string path = "user://world_connections_workspace.res";
        try
        {
            bool saved = await Save(path);
            using var restored = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved && restored != null && restored.validate().Length == 0 &&
                restored.component(id)!.parameters["world_connections"].AsGodotArray().Count == 1,
                "Saving preserves native water, bridge meshes and editable source settings");
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
        }
    }

    private async Task Recipes()
    {
        var world = KiwiWorldSession.add(Session, Vector3.Zero, true)!;
        string id = world.id;
        var source = Source(world);
        string terrainId = source.terrain_id;
        source.dimensions = new Vector2(96, 96);
        source.configure_regions();
        _workspace.canvas.request_sync();
        _workspace._refresh_properties();
        await Frame();
        var menu = Button<MenuButton>("MenuButton", button => button.Text == "Generate world preset…");
        Check(menu != null && !menu.Disabled && menu.GetPopup().ItemCount == 7, "Empty worlds expose all seven complete presets");
        long signature = Terrain(terrainId).signature();
        int history = Session._undo.Count;
        menu?.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed, 1);
        const string path = "user://world_recipes_workspace.res";
        try
        {
            bool saved = await Save(path);
            await Settle();
            using var loaded = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            var current = Source(id);
            Check(saved && WorldRoot(id).parameters["world_recipe"].AsString() == "Suburban Town" &&
                current.settlements.Count == 1 && current.forests.Count == 1 &&
                loaded?.component(id)?.parameters["world_recipe"].AsString() == "Suburban Town",
                "Saving waits for complete terrain, settlement and vegetation output");
            Check(Session._undo.Count == history + 1 && Terrain(terrainId).dimensions == new Vector2(96, 96) && Renderer.errors.Length == 0,
                "Recipe content commits as one valid undoable edit");
            Session.undo();
            await Settle();
            Check(WorldRecipes.empty(Source(id)) && Terrain(terrainId).signature() == signature, "Undo restores the previous terrain and empty world");
            WorldRecipes.request(_workspace, id, "Tropical Island");
            Session.undo();
            bool completed = await WorldRecipes.Flush(Session);
            await Settle();
            Check(!completed && WorldRecipes.empty(Source(id)) && Terrain(terrainId).signature() == signature && Session._undo.Count == history,
                "Cancellation leaves the previous world and history intact");
            Session.redo();
            await Settle();
            Check(WorldRoot(id).parameters["world_recipe"].AsString() == "Suburban Town" && Session.environment()!.validate().Length == 0,
                "Redo restores the previous generated world after cancellation");
            await Capture("world_recipes_workspace", 100);
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
        }
    }

    private (string Id, WorldSource Source) BlockSource()
    {
        var world = KiwiWorldSession.add(Session, Vector3.Zero, true)!;
        Resource source = Source(world);
        Vector3[] corners = { new(-40, .03f, -40), new(40, .03f, -40), new(40, .03f, 40), new(-40, .03f, 40) };
        for (int i = 0; i < corners.Length; i++)
            source = KiwiWorldSession.add_road(source, corners[i], corners[(i + 1) % corners.Length]);
        var town = (WorldSource)KiwiWorldSettlement.create(source, Vector3.Zero);
        town.settlements[0]["radius"] = 64.0;
        town.settlements[0]["height_max"] = 1;
        return (world.id, town);
    }

    private async Task RoadBlocks()
    {
        var (id, source) = BlockSource();
        source.settlements[0]["blocks"] = 1;
        _workspace.SetMeta("world_section", 2);
        var result = (await WorldEdit.Request(Session, id, source, "Build block workspace")).AsGodotDictionary();
        await Settle();
        var layout = Button<OptionButton>("OptionButton", control => control.ItemCount == 2 && control.GetItemText(1) == "Use drawn road network");
        Check(Good(result) && layout != null, "Visible settlement inspector exposes road-network layout");
        if (layout != null)
        {
            layout.Select(1);
            layout.EmitSignal(OptionButton.SignalName.ItemSelected, 1);
            await Settle();
        }
        int buildings = Session.document.components.Count(item => item.parameters.ContainsKey("architecture_source"));
        Check(Source(id).settlements[0]["layout_mode"].AsString() == "Road network" &&
            WorldRoot(id).parameters["world_blocks"].AsGodotArray().Count == 1 && buildings >= 4,
            "Switching the inspector generates architecture in the drawn block");
        Check(Renderer.errors.Length == 0 && Session.environment()!.validate().Length == 0, "Generated block geometry uploads and remains valid");
        await Capture("world_blocks_workspace", 135);
        const string path = "user://world_blocks_workspace.res";
        try
        {
            bool saved = await Save(path);
            using var restored = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved && restored != null && restored.validate().Length == 0 &&
                restored.component(id)!.parameters["world_blocks"].AsGodotArray().Count == 1, "Saved sources retain blocks and editable architecture");
            Session.undo();
            await Settle();
            var settlement = Source(id).settlements[0];
            Check(!settlement.TryGetValue("layout_mode", out var mode) || mode.AsString() == "Grid", "Layout switching is undoable");
            Session.redo();
            await Settle();
            Check(Source(id).settlements[0]["layout_mode"].AsString() == "Road network" &&
                WorldRoot(id).parameters["world_blocks"].AsGodotArray().Count == 1, "Redo restores the road-derived building layout");
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
        }
    }

    private async Task Districts()
    {
        var (id, source) = BlockSource();
        source.settlements[0]["layout_mode"] = "Road network";
        source.settlements[0]["lot_size"] = 64.0;
        _workspace.SetMeta("world_section", 7);
        var result = (await WorldEdit.Request(Session, id, source, "Build district workspace")).AsGodotDictionary();
        await Settle();
        var add = Button<MenuButton>("MenuButton", button => button.Text == "＋ District");
        Check(Good(result) && add != null && add.GetPopup().ItemCount == 10, "The real District page offers ten presets");
        add?.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed, 2);
        await Settle();
        GArray DistrictList(WorldSource authored) => authored.settlements[0]["districts"].AsGodotArray();
        Settings District(WorldSource authored) => DistrictList(authored)[0].AsGodotDictionary();
        Vector2[] Polygon(WorldSource authored) => District(authored)["polygon"].AsVector2Array();
        var current = Source(id);
        Check(DistrictList(current).Count == 1 && District(current)["template"].As<BuildingSource>().style == "Industrial",
            "Creating a district installs its actual architecture preset");
        var edit = Button<Button>("Button", button => button.Text == "✎ Edit district boundary");
        edit?.EmitSignal(BaseButton.SignalName.Pressed);
        var canvas = _workspace.canvas;
        canvas.target = Vector3.Zero;
        canvas.distance = 135;
        canvas.update_camera();
        await Frame();
        var tool = canvas.road_tool.district_tool;
        var info = tool.selection();
        var original = Polygon(current);
        Vector2 Project(Vector2 point) => canvas.project(tool._world(info, point));
        using var press = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = Project(original[0]) };
        bool began = tool.input(press);
        using var move = new InputEventMouseMotion { Position = Project(original[0] + new Vector2(6, 0)) };
        tool.input(move);
        using var release = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Position = move.Position };
        tool.input(release);
        await Settle();
        var edited = Polygon(Source(id));
        Check(edit != null && began && edited[0].DistanceTo(original[0]) > 3 && edited[1] == original[1],
            "Dragging a visible point changes only the intended source vertex");
        Session.undo();
        await Settle();
        Check(Polygon(Source(id)).SequenceEqual(original), "Boundary edit undoes source and geometry together");
        Session.redo();
        await Settle();
        Check(Polygon(Source(id)).SequenceEqual(edited) && Renderer.errors.Length == 0, "Redo restores boundaries and completed native mesh uploads");
        await PlotEditing(id, canvas, tool);
        await Capture("world_districts_workspace", 135);
        const string path = "user://world_districts_workspace.res";
        try
        {
            bool saved = await Save(path);
            using var restored = ResourceLoader.Load<KiwiEnvironmentDocument>(path, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(saved && restored != null && restored.validate().Length == 0 && Polygon(Source(restored.component(id)!)).SequenceEqual(edited),
                "World workspace reopens editable polygons and native geometry");
        }
        finally
        {
            DirAccess.RemoveAbsolute(path);
        }
    }

    private async Task PlotEditing(string id, KiwiEnvironmentViewport canvas, WorldDistrictTool tool)
    {
        Settings[] Plots() => WorldRoot(id).parameters["world_plots"].AsGodotArray().Select(value => value.AsGodotDictionary()).ToArray();
        var button = Button<Button>("Button", control => control.Text == "Edit plot boundary");
        Check(button != null && Plots().Length > 0, "A generated city block exposes a plot boundary editor");
        if (button == null || Plots().Length == 0) return;
        button.EmitSignal(BaseButton.SignalName.Pressed);
        var info = tool.selection();
        var plot = info["plot"].AsGodotDictionary();
        string plotId = plot["id"].AsString();
        var boundary = plot["polygon"].AsVector2Array();
        var center = boundary.Aggregate(Vector2.Zero, (sum, point) => sum + point) / boundary.Length;
        Vector2 Project(Vector2 point) => canvas.project(tool._world(info, point));
        using var press = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Pressed = true, Position = Project(boundary[0]) };
        bool captured = tool.input(press);
        using var drag = new InputEventMouseMotion { Position = Project(boundary[0].Lerp(center, .12f)) };
        tool.input(drag);
        using var release = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Position = drag.Position };
        tool.input(release);
        await Settle();
        Settings Current() => Plots().Single(item => item["id"].AsString() == plotId);
        using var geometry = new WorldBlockOperations();
        Check(captured && !Current()["polygon"].AsVector2Array().SequenceEqual(boundary) &&
            geometry.contains_rectangle(Current()["polygon"].AsVector2Array(), Current()["pose"].AsTransform3D(),
                Current()["width"].AsDouble(), Current()["depth"].AsDouble()),
            "A viewport boundary drag keeps the plot ID and fits its building inside the edited polygon");
        Session.undo();
        await Settle();
        Check(Current()["polygon"].AsVector2Array().SequenceEqual(boundary), "Undo restores the plot boundary and its generation");

        var split = Button<Button>("Button", control => control.Text == "Split plot");
        var beforeSplit = Plots().Select(item => item["id"].AsString()).ToHashSet();
        split?.EmitSignal(BaseButton.SignalName.Pressed);
        await Settle();
        var newPlot = Plots().FirstOrDefault(item => !beforeSplit.Contains(item["id"].AsString()));
        Check(split != null && newPlot != null && Plots().Length == beforeSplit.Count + 1 &&
            Math.Abs(Math.Abs(geometry.area(Current()["polygon"].AsVector2Array())) +
                Math.Abs(geometry.area(newPlot["polygon"].AsVector2Array())) - Math.Abs(geometry.area(boundary))) < .01,
            "Splitting keeps the selected identity and adds a second parcel with the same total area");
        if (newPlot != null)
        {
            string childId = newPlot["id"].AsString();
            var ordered = Plots().Where(item => item["block"].AsString() == Current()["block"].AsString()).ToArray();
            string option = "Plot " + (Array.FindIndex(ordered, item => item["id"].AsString() == childId) + 1);
            var merge = Button<MenuButton>("MenuButton", control => control.Text == "Merge with adjacent plot");
            var popup = merge?.GetPopup();
            int index = popup == null ? -1 : Enumerable.Range(0, popup.ItemCount).FirstOrDefault(i => popup.GetItemText(i) == option, -1);
            if (index >= 0) popup!.EmitSignal(PopupMenu.SignalName.IdPressed, (long)popup.GetItemId(index));
            await Settle();
            Check(index >= 0 && Plots().All(item => item["id"].AsString() != childId) &&
                Math.Abs(Math.Abs(geometry.area(Current()["polygon"].AsVector2Array())) - Math.Abs(geometry.area(boundary))) < .01,
                "Merging adjacent parcels restores the combined footprint and keeps the selected identity");
            if (index >= 0)
            {
                Session.undo();
                await Settle();
                Check(Plots().Any(item => item["id"].AsString() == childId), "Undo merge restores the same split parcel");
            }
            Session.undo();
            await Settle();
            Check(Current()["polygon"].AsVector2Array().SequenceEqual(boundary) && Plots().Length == beforeSplit.Count,
                "Undo split restores the original polygon and plot count");
        }

        string buildingId = id + ":building:" + plotId;
        var type = Button<OptionButton>("OptionButton", control => control.ItemCount > 2 && control.GetItemText(0) == "Use district design");
        type?.EmitSignal(OptionButton.SignalName.ItemSelected, 2L);
        await Settle();
        var building = Session.environment()!.component(buildingId);
        Check(type != null && building?.parameters["architecture_source"].As<BuildingSource>().floors.Count >= 2,
            "Assigning the Commercial design creates the chosen native architecture on the same plot");
        var reserve = Button<CheckButton>("CheckButton", control => control.Text == "Reserve plot");
        reserve?.EmitSignal(BaseButton.SignalName.Toggled, true);
        await Settle();
        Check(reserve != null && Current()["id"].AsString() == plotId && Session.environment()!.component(buildingId) == null,
            "Reserving a plot keeps its boundary and removes its procedural building");
        var delete = Button<Button>("Button", control => control.Text == "Delete plot");
        delete?.EmitSignal(BaseButton.SignalName.Pressed);
        await Settle();
        Check(delete != null && Plots().All(item => item["id"].AsString() != plotId), "Deleting a plot removes its parcel from the generated layout");
        Session.undo();
        await Settle();
        Check(Plots().Any(item => item["id"].AsString() == plotId), "Undo restores the deleted plot with its stable identity");
    }
}
