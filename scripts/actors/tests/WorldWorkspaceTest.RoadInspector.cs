using System;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class WorldWorkspaceTest
{
    private async Task RoadInspector()
    {
        CheckRoadDiagnostics();
        CheckRouteCosts();
        var world = KiwiWorldSession.add(Session)!;
        string id = world.id;
        var source = KiwiWorldSession.add_road(Source(world), Vector3.Left * 30, Vector3.Right * 30);
        _workspace.SetMeta("world_section", 1);
        await WorldEdit.Request(Session, id, source, "Add test road");
        await Settle();
        Settings Road(int index) => Source(id).roads[index];
        Vector3[] Points() => Road(0)["points"].AsVector3Array();
        Button Command(string caption) => Button<Button>("Button", button => button.Text == caption)
            ?? throw new InvalidOperationException($"Road inspector command is unavailable: {caption}");
        int editCount = Session._undo.Count;
        Command("Check road network…").EmitSignal(BaseButton.SignalName.Pressed);
        var diagnostics = _workspace.GetChildren().OfType<AcceptDialog>().Single(dialog => dialog.Title == "Road network");
        var findings = (ItemList)diagnostics.FindChild("RoadFindings", true, false)!;
        Check(findings.ItemCount == 2 && findings.GetItemText(0).StartsWith("Dead end", StringComparison.Ordinal),
            "The road editor reports both ends of an isolated road");
        findings.EmitSignal(ItemList.SignalName.ItemActivated, 0L);
        Check(Session._undo.Count == editCount && Math.Abs(_workspace.canvas.target.X) == 30,
            "Opening a finding frames its location without changing the source");
        await Frame();
        var category = Button<OptionButton>("OptionButton", option => option.ItemCount == 10 && option.GetItemText(0) == "Highway");
        Check(category != null, "Road inspector exposes all ten road categories");
        if (category == null) return;
        category.EmitSignal(OptionButton.SignalName.ItemSelected, 0);
        await Settle();
        Check(Road(0)["type"].AsString() == "Highway" && Road(0)["width"].AsDouble() == 20 && Road(0)["lanes"].AsInt32() == 6,
            "Choosing Highway updates width, lanes and the editable cross section");
        string from = Road(0)["from"].AsString();
        Command("Reverse").EmitSignal(BaseButton.SignalName.Pressed);
        await Settle();
        Check(Road(0)["to"].AsString() == from, "Reverse changes the source direction");
        Command("Split").EmitSignal(BaseButton.SignalName.Pressed);
        await Settle();
        Check(Source(id).roads.Count == 2 && Road(0)["to"].AsString() == Road(1)["from"].AsString(), "Split creates connected editable sources");
        var join = Button<MenuButton>("MenuButton", menu => menu.Text == "Join endpoint to road…")
            ?? throw new InvalidOperationException("Road endpoint join menu is unavailable.");
        join.GetPopup().EmitSignal(PopupMenu.SignalName.IdPressed, 1);
        await Settle();
        Check(Source(id).roads.Count == 1 && Points().Length == 3, "Joining endpoints retains the joint control point");

        var canvas = _workspace.canvas;
        canvas.environment_tool = "Road points";
        canvas.road_tool.road_index = 0;
        canvas.road_tool.point_index = 1;
        canvas.GrabFocus();
        using (var erase = new InputEventKey { Keycode = Key.Delete, Pressed = true })
            canvas._GuiInput(erase);
        await Settle();
        Check(Points().Length == 2 && Session.document.component(id) != null, "Viewport Delete edits the focused point and preserves the world");
        Command("Extend").EmitSignal(BaseButton.SignalName.Pressed);
        Check(canvas.road_tool._first.AsVector3() == Points()[^1], "Extend starts its preview at the existing endpoint");
        canvas.distance = 80;
        canvas.target = Vector3.Zero;
        canvas.update_camera();
        Vector2 point = canvas.project(Vector3.Left * 50);
        foreach (bool pressed in new[] { true, false })
        {
            using var click = new InputEventMouseButton { ButtonIndex = MouseButton.Left, Position = point, Pressed = pressed };
            canvas._GuiInput(click);
        }
        await Settle();
        Check(Source(id).roads.Count == 2 && Road(0)["to"].AsString() == Road(1)["from"].AsString(),
            "Completing an extension reuses the existing endpoint");
        Check(Renderer.errors.Length == 0 && !canvas._pending_sync, "Edited cross sections finish uploading without renderer errors");
        Command("Routing costs…").EmitSignal(BaseButton.SignalName.Pressed);
        var choices = _workspace.GetChildren().OfType<ConfirmationDialog>().Single(dialog => dialog.Title == "Routing costs");
        ((SpinBox)choices.FindChild("SlopeCost", true, false)!).Value = 92;
        ((SpinBox)choices.FindChild("CutFillCost", true, false)!).Value = 18;
        ((SpinBox)choices.FindChild("RoadCrossingCost", true, false)!).Value = 23;
        choices.Hide();
        choices.EmitSignal(ConfirmationDialog.SignalName.Confirmed);
        await Settle();
        var installed = RoadRouteCosts.From(Source(id));
        Check(installed is { Slope: 92, CutFill: 18, RoadCrossings: 23 },
            "Apply installs the routing weights in the editable world source");
        const string costsPath = "user://road_routing_cost_test.tres";
        try
        {
            using var saved = Source(id).copy();
            bool written = ResourceSaver.Save(saved, costsPath) == Error.Ok;
            using var reopened = ResourceLoader.Load<WorldSource>(costsPath, cacheMode: ResourceLoader.CacheMode.Ignore);
            Check(written && reopened != null && RoadRouteCosts.From(reopened) == installed,
                "The world source round trip preserves the authored routing weights");
        }
        finally { DirAccess.RemoveAbsolute(costsPath); }
        Session.undo();
        await Settle();
        Check(RoadRouteCosts.From(Source(id)) == RoadRouteCosts.Default,
            "One undo restores the previous routing weights");
    }

    private void CheckRouteCosts()
    {
        using var route = new RoadRoutingOperations();
        var first = Vector3.Left * 8;
        var last = Vector3.Right * 8;
        var bounds = new Rect2(-10, -8, 20, 16);
        bool Barrier(Vector2 point) => Math.Abs(point.X) < 1.5f && Math.Abs(point.Y) < 3f;
        Settings Ridge(Vector2 p) => new() { ["height"] = Barrier(p) ? 2.0 : 0.0 };
        Settings Pond(Vector2 p) => new() { ["height"] = 0.0, ["water"] = Barrier(p), ["water_level"] = -.7 };
        Vector3[] Route(Func<Vector2, Settings> surface, RoadRouteCosts settings, GArray? roads = null, int ignore = -1)
        {
            using var result = route.Route(first, last, bounds, surface, Array.Empty<Vector2[]>(), 41,
                () => false, true, settings, roads, ignore);
            return result["points"].AsVector3Array();
        }
        var leastDistance = RoadRouteCosts.Default with { Slope = 0, Water = 1 };
        var over = Route(Ridge, leastDistance);
        var around = Route(Ridge, leastDistance with { Slope = 200 });
        Check(over.Length >= 2 && around.Length >= 2 && over.Any(point => point.Y > 1) &&
            around.All(point => point.Y < .1f) && around.Any(point => Math.Abs(point.Z) > 2.9f),
            "Increasing slope cost prefers a longer low-grade route to the direct climb");
        var bridge = Route(Pond, leastDistance);
        var avoidWater = Route(Pond, leastDistance with { Water = 50 });
        Check(bridge.Length >= 2 && avoidWater.Length >= 2 && bridge.All(point => Math.Abs(point.Z) < .5f) &&
            avoidWater.Any(point => Math.Abs(point.Z) > 2.9f),
            "Increasing bridge construction cost prefers the longer dry path");
        Settings Uneven(Vector2 p) => new() { ["height"] = Math.Abs(p.X - .25f) < .1f && Math.Abs(p.Y) < 3 ? 1.0 : 0.0 };
        var level = Route(Uneven, leastDistance with { CutFill = 200 });
        Check(level.Any(point => Math.Abs(point.Z) > 2.9f) && Route(Uneven, leastDistance).All(point => Math.Abs(point.Z) < .5f),
            "Earthwork costs detect a bank between grid samples and use an easier grade");
        Settings Flat(Vector2 _) => new() { ["height"] = 0 };
        using var obstacle = new Settings { ["points"] = new[] { new Vector3(.15f, 0, -3), new Vector3(.15f, 0, 3) } };
        using var roads = new GArray { obstacle };
        var repairCost = leastDistance with { RoadCrossings = 200 };
        Check(Route(Flat, repairCost, roads).Any(point => Math.Abs(point.Z) >= 3) &&
            Route(Flat, repairCost, roads, 0).All(point => Math.Abs(point.Z) < .5f),
            "Rerouting avoids crossing an existing road and excludes the road being edited");
        obstacle["points"] = new[] { new Vector3(.15f, 6, -3), new Vector3(.15f, 6, 3) };
        Check(Route(Flat, repairCost, roads).All(point => Math.Abs(point.Z) < .5f),
            "Existing elevated roadways with sufficient clearance carry no crossing penalty");
    }

    private void CheckRoadDiagnostics()
    {
        using var field = new WorldTerrainField
        {
            resolution = 2, dimensions = new Vector2(100, 100), heights = new float[4],
            water_resolution = 2, water_levels = new[] { 2f, 2f, 2f, 2f }, water_depths = new[] { 2f, 2f, 2f, 2f }
        };
        var positions = new[] { new Vector3(-10, 0, 0), new Vector3(0, 3, 0), new Vector3(10, 3, 0),
            new Vector3(-10, 2, 18), new Vector3(10, 2, 18) };
        using var nodes = new Settings();
        for (int i = 0; i < positions.Length; i++) nodes[i.ToString()] = positions[i];
        Settings Road(string name, int start, int end, string mode) => new()
        {
            ["name"] = name, ["from"] = start.ToString(), ["to"] = end.ToString(),
            ["points"] = new[] { positions[start], positions[end] }, ["mode"] = mode, ["max_grade"] = .12f, ["width"] = 6f
        };
        using var graph = new Settings
        {
            ["nodes"] = nodes, ["edges"] = new Godot.Collections.Array
            {
                Road("Wet slope", 0, 1, "Ground"), Road("High ground", 1, 2, "Ground"), Road("Bridge", 3, 4, "Bridge")
            }
        };
        var report = WorldRoadDiagnostics.Inspect(graph, field);
        Check(report.Count(finding => finding.Type == WorldRoadDiagnostics.Kind.DeadEnd) == 4 &&
            report.Count(finding => finding.Type == WorldRoadDiagnostics.Kind.Disconnected) == 1,
            "The report distinguishes neighbor edges from one disconnected road network");
        Check(report.Single(finding => finding.Type == WorldRoadDiagnostics.Kind.Grade).Message.Contains("Wet slope") &&
            report.Single(finding => finding.Type == WorldRoadDiagnostics.Kind.Water).Message.Contains("Wet slope"),
            "The report finds the steep or flooded road and allows an authored bridge");
        using var roads = graph["edges"].AsGodotArray();
        void Bridge(string name, float x, float elevation)
        {
            var points = new[] { new Vector3(x, elevation, -8), new Vector3(x, elevation, 8) };
            string from = name + " start", to = name + " end";
            nodes[from] = points[0];
            nodes[to] = points[1];
            roads.Add(new Settings { ["name"] = name, ["from"] = from, ["to"] = to,
                ["points"] = points, ["width"] = 6f, ["mode"] = "Bridge" });
        }
        Bridge("Low bridge", -5, 4.5f);
        Bridge("High bridge", -8, 8);
        using var plots = new Godot.Collections.Array
        {
            new Settings
            {
                ["frontage"] = "Bridge", ["pose"] = new Transform3D(Basis.Identity, new Vector3(-8, 0, 0)),
                ["polygon"] = new[] { new Vector2(-9, -1), new Vector2(-7, -1), new Vector2(-7, 1), new Vector2(-9, 1) }
            }
        };
        using var areas = new Godot.Collections.Array
        {
            new Settings { ["name"] = "Reserved habitat", ["protected"] = true,
                ["polygon"] = new[] { new Vector2(-9, -1), new Vector2(-7, -1), new Vector2(-7, 1), new Vector2(-9, 1) } }
        };
        var extended = WorldRoadDiagnostics.Inspect(graph, field, plots, areas);
        Check(extended.Single(finding => finding.Type == WorldRoadDiagnostics.Kind.Clearance).Message.Contains("Low bridge"),
            "The report flags inadequate crossing clearance while allowing a higher bridge");
        Check(extended.Any(finding => finding.Type == WorldRoadDiagnostics.Kind.PlotOverlap) &&
            extended.Any(finding => finding.Type == WorldRoadDiagnostics.Kind.PlotAccess),
            "The report detects a plot intruding on a road with frontage in a disconnected network");
        // A pair of parallel streets can collide without their centerlines crossing.
        using var parallelNodes=new Settings {["a"]=new Vector3(-20,0,0),["b"]=new Vector3(20,0,0),
            ["c"]=new Vector3(-20,0,4),["d"]=new Vector3(20,0,4),["e"]=new Vector3(-20,12,0),["f"]=new Vector3(20,12,0)};
        using var parallelEdges=new GArray();
        void Parallel(string id,string a,string b,string mode)
        {
            parallelEdges.Add(new Settings {["id"]=id,["name"]=id,["from"]=a,["to"]=b,["width"]=6.0,["mode"]=mode,
                ["points"]=new[]{parallelNodes[a].AsVector3(),parallelNodes[b].AsVector3()}});
        }
        Parallel("Street A","a","b","Ground");Parallel("Street B","c","d","Ground");Parallel("High deck","e","f","Bridge");
        using var parallelGraph=new Settings {["nodes"]=parallelNodes,["edges"]=parallelEdges};
        using var volumes=new GArray
        {
            new Settings {["owner"]="high building",["polygon"]=new[]{new Vector2(-1,-1),new Vector2(1,-1),new Vector2(1,1),new Vector2(-1,1)},["vertical_range"]=new Vector2(8,14)},
            new Settings {["owner"]="small low object",["polygon"]=new[]{new Vector2(-1,-1),new Vector2(1,-1),new Vector2(1,1),new Vector2(-1,1)},["vertical_range"]=new Vector2(0,2)}
        };
        var widthReport=WorldRoadDiagnostics.Inspect(parallelGraph,null,occupied:volumes);
        Check(widthReport.Count(finding=>finding.Type==WorldRoadDiagnostics.Kind.RoadEnvelopeOverlap)==1,
            "Parallel road edges collide while a vertically separated deck clears them");
        Check(widthReport.Count(finding=>finding.Type==WorldRoadDiagnostics.Kind.OccupiedOverlap)==2&&
            widthReport.Any(finding=>finding.Type==WorldRoadDiagnostics.Kind.OccupiedOverlap&&finding.Message.Contains("High deck")),
            "Height-aware occupancy catches bridge-deck obstructions without confusing vertically separated objects");
        using var model=new KiwiModelDocument();
        var root=new KiwiModelComponent {id="volumes",title="World"};model.components.Add(root);
        Check(!WorldVolumeDiagnostics.Inspect(model,root.id,volumes,()=>false).Any(finding=>finding.Type==WorldRoadDiagnostics.Kind.StructureCollision),
            "Disjoint vertical ranges allow stacked structures");
        volumes.Add(new Settings {["owner"]="overlap",["polygon"]=volumes[0].AsGodotDictionary()["polygon"],["vertical_range"]=new Vector2(9,10)});
        Check(WorldVolumeDiagnostics.Inspect(model,root.id,volumes,()=>false).Any(finding=>finding.Type==WorldRoadDiagnostics.Kind.StructureCollision),
            "Intersecting three-dimensional structure reservations are diagnosed");
        var support=new KiwiModelComponent {id=root.id+":road:bridge:supports",parent_id=root.id,title="Supports",
            transform=new Transform3D(Basis.Identity,new Vector3(0,4,0)),mesh=KiwiModelPrimitives.box(new Vector3(.6f,8,.8f)),
            parameters=new Settings {["world_owner"]=root.id}};
        model.components.Add(support);
        Check(WorldVolumeDiagnostics.Inspect(model,root.id,volumes,()=>false).Any(finding=>finding.Type==WorldRoadDiagnostics.Kind.SupportCollision),
            "Actual bridge support boxes are tested against structure heights");
        using var large=KiwiModelPrimitives.box(Vector3.One*4);
        using var small=KiwiModelPrimitives.box(Vector3.One*.5f);
        var budget=new WorldMeshContacts.Budget(()=>false);
        var outer=WorldMeshContacts.MeshData.Create(large,Transform3D.Identity,budget);
        var contained=WorldMeshContacts.MeshData.Create(small,Transform3D.Identity,budget);
        var crossing=WorldMeshContacts.MeshData.Create(small,new Transform3D(Basis.Identity,new Vector3(1.9f,0,0)),budget);
        var separated=WorldMeshContacts.MeshData.Create(small,new Transform3D(Basis.Identity,new Vector3(3,0,0)),budget);
        Check(outer!=null&&contained!=null&&crossing!=null&&separated!=null&&
            outer.Intersects(contained,budget,out _)==WorldMeshContacts.Result.Contact&&
            outer.Intersects(crossing,budget,out _)==WorldMeshContacts.Result.Contact&&
            outer.Intersects(separated,budget,out _)==WorldMeshContacts.Result.Clear,
            "Mesh narrow phase distinguishes solid containment, crossing surfaces and separated solids");
        var triangleA=new WorldMeshContacts.Triangle(Vector3.Zero,new Vector3(2,0,0),new Vector3(0,2,0));
        var triangleB=new WorldMeshContacts.Triangle(new Vector3(1.2f,1.2f,0),new Vector3(2,1.2f,0),new Vector3(1.2f,2,0));
        Check(triangleA.Box.Overlaps(triangleB.Box)&&!WorldMeshContacts.Overlap(triangleA,triangleB),
            "Coplanar triangles with overlapping bounds but separated surfaces do not collide");
        Check(extended.Any(finding => finding.Type == WorldRoadDiagnostics.Kind.Protected &&
            finding.Message == "Wet slope crosses Reserved habitat."),
            "The report identifies authored roads that cross a named protected region");
    }
}
