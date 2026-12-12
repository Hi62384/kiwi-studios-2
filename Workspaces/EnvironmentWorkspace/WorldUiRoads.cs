using Godot;
using System;
using System.Linq;
using Settings=Godot.Collections.Dictionary;

public partial class WorldUiOperations
{
    private static Control Canvas(Control owner)=>owner.Get("canvas").As<Control>();
    private static GodotObject RoadTool(Control owner)=>Canvas(owner).Get("road_tool").AsGodotObject();
    private static void EditedResult(Control owner,string id,Settings result,string label,bool joined=false)
    {var next=Get(result,"source").As<Resource>();if(next==null)owner.Get("status").As<Label>().Text=result["error"].AsString();else{if(joined)owner.SetMeta("world_road_index",result["index"]);Apply(owner,id,next,label);}}
    private void Roads(Control owner,Resource item,Resource source,Node parent,string[] types)
    {
        Button(owner, parent, "Check road network…", () =>
        {
            if (owner is KiwiEnvironmentWorkspace workspace) ShowRoadDiagnostics(workspace, item.Get("id").AsString());
        });
        Button(owner, parent, "Check mesh contacts…", () =>
        {
            if(owner is KiwiEnvironmentWorkspace workspace)ShowRoadDiagnostics(workspace,item.Get("id").AsString(),true);
        });
        Button(owner, parent, "Routing costs…", () => ShowRoutingCosts(owner, item.Get("id").AsString()));
        if(item.Get("parameters").AsGodotDictionary().TryGetValue("world_quality",out var qualityValue))
        {
            var quality=qualityValue.AsGodotDictionary();
            parent.AddChild(new Label {Text="Last generation: "+Get(quality,"issues",0).AsInt32()+" issue(s) · "+
                Get(quality,"advisories",0).AsInt32()+" advisory finding(s)",AutowrapMode=TextServer.AutowrapMode.WordSmart});
        }
        string id=item.Get("id").AsString();var roads=source.Get("roads").AsGodotArray();int index=Math.Clamp(owner.GetMeta("world_road_index",0).AsInt32(),0,Math.Max(0,roads.Count-1));Choice(owner,parent,roads.Select(value=>Get(value.AsGodotDictionary(),"name","Road").AsString()).ToArray(),index,next=>{owner.SetMeta("world_road_index",next);var tool=RoadTool(owner);tool.Set("road_index",next);tool.Set("point_index",0);owner.Call("_refresh_properties");});if(roads.Count==0)return;var road=roads[index].AsGodotDictionary();parent.AddChild(new Label {Text="━ "+Get(road,"name","Road").AsString()});
        Choice(owner,parent,types,Math.Max(0,Array.IndexOf(types,Get(road,"type","Residential Street").AsString())),value=>ModifyEntry(owner,id,"roads",index,next=>next.Merge(new RoadSectionOperations().defaults(types[value]),true),"Change road type"));var modes=new[]{"Ground","Bridge","Tunnel"};Choice(owner,parent,modes,Math.Max(0,Array.IndexOf(modes,Get(road,"mode","Ground").AsString())),value=>ModifyEntry(owner,id,"roads",index,next=>next["mode"]=modes[value],"Change road crossing"));
        Value(owner,parent,"Elevation",road["points"].AsVector3Array()[0].Y,-1000,1000,.1,value=>Modify(owner,id,next=>{var entries=next.Get("roads").AsGodotArray();if(index>=entries.Count)return;var entry=entries[index].AsGodotDictionary();var points=entry["points"].AsVector3Array();double offset=value-points[0].Y;for(int point=0;point<points.Length;point++)points[point]+=Vector3.Up*(float)offset;entry["points"]=points;entry["follow_terrain"]=false;var nodes=next.Get("nodes").AsGodotDictionary();nodes[entry["from"]]=points[0];nodes[entry["to"]]=points[^1];},"Set road elevation"));
        string mode=Get(road,"mode","Ground").AsString();if(mode=="Ground")Toggle(owner,parent,"Follow terrain",Get(road,"follow_terrain",false).AsBool(),on=>ModifyEntry(owner,id,"roads",index,next=>next["follow_terrain"]=on,"Change terrain following"));if (mode == "Bridge")
        {
            bool automatic = Get(road, "auto_piers", false).AsBool();
            Toggle(owner, parent, "Ground piers on terrain", automatic,
                on => ModifyEntry(owner, id, "roads", index, next => next["auto_piers"] = on, "Change bridge pier footing"));
            if (!automatic)
                Value(owner, parent, "Pier height", Get(road, "pier_height", 8.0).AsDouble(), .3, 100, .1,
                    value => ModifyEntry(owner, id, "roads", index, next => next["pier_height"] = value, "Change bridge pier height"));
            Value(owner, parent, "Pier spacing", Get(road, "pier_spacing", 6.0).AsDouble(), 2, 50, .25,
                value => ModifyEntry(owner, id, "roads", index, next => next["pier_spacing"] = value, "Change bridge pier spacing"));
        }
        Value(owner,parent,"Width",road["width"].AsDouble(),.5,40,.25,value=>ModifyEntry(owner,id,"roads",index,next=>next["width"]=value,"Change road width"));
        Toggle(owner,parent,"Road section details",Get(road,"section",false).AsBool(),on=>ModifyEntry(owner,id,"roads",index,next=>{next.Merge(new RoadSectionOperations().defaults("Residential Street"));next["section"]=on;},"Toggle road section details"));if(Get(road,"section",false).AsBool())
        {
            foreach(var spec in new[]{("Thickness","thickness",0.0,2.0,.01),("Shoulder width","shoulder",0.0,8.0,.1),("Sidewalk width","sidewalk",0.0,8.0,.1),("Curb height","curb_height",0.0,.5,.01),("Lanes","lanes",1.0,12.0,1.0),("Speed limit","speed_limit",0.0,200.0,5.0)})Value(owner,parent,spec.Item1,Get(road,spec.Item2,0.0).AsDouble(),spec.Item3,spec.Item4,spec.Item5,value=>ModifyEntry(owner,id,"roads",index,next=>next[spec.Item2]=spec.Item2=="lanes"?Variant.From((int)value):Variant.From(value),"Change road "+spec.Item2));foreach(string field in new[]{"markings","one_way"})Toggle(owner,parent,field=="markings"?"Lane markings":"One way",Get(road,field,false).AsBool(),on=>ModifyEntry(owner,id,"roads",index,next=>next[field]=on,"Change road "+field));
        }
        var fitting=new HFlowContainer();parent.AddChild(fitting);foreach(string caption in new[]{"Fit terrain","Route around hills"})Button(owner,fitting,caption,()=>{var current=Source(owner,id);if(current!=null)EditedResult(owner,id,new WorldTerrainOperations().fit(Session(owner),id,current,index,caption=="Route around hills"),"Fit road to terrain");});
        if (mode == "Ground")
        {
            var crossings = new MenuButton { Text = "Build crossing…" };
            fitting.AddChild(crossings);
            var menu = crossings.GetPopup();
            string[] actions = { "Bridge water crossings", "Bridge low terrain", "Bridge road crossings", "Tunnel through hill" };
            for (int itemIndex = 0; itemIndex < actions.Length; itemIndex++) menu.AddItem(actions[itemIndex], itemIndex);
            menu.IdPressed += action =>
            {
                if (!Fresh(crossings, owner)) return;
                var current = Source(owner, id);
                if (current == null || action < 0 || action >= actions.Length) return;
                using var tool = new WorldTerrainOperations();
                var session = Session(owner);
                var result = action switch
                {
                    0 => tool.bridge_water(session, id, current, index),
                    1 => tool.bridge_terrain(session, id, current, index),
                    2 => tool.bridge_roads(session, id, current, index),
                    _ => tool.tunnel_terrain(session, id, current, index)
                };
                EditedResult(owner, id, result, actions[(int)action]);
            };
        }
        if(mode=="Ground")
        {
            var roundabout=new MenuButton {Text="Build roundabout…"};fitting.AddChild(roundabout);
            for(int other=0;other<roads.Count;other++)
                if(other!=index&&Get(roads[other].AsGodotDictionary(),"mode","Ground").AsString()=="Ground")
                    roundabout.GetPopup().AddItem(Get(roads[other].AsGodotDictionary(),"name","Road").AsString(),other);
            roundabout.Disabled=roundabout.GetPopup().ItemCount==0;
            roundabout.GetPopup().IdPressed+=other=>
            {
                if(!Fresh(roundabout,owner))return;
                var current=Source(owner,id);if(current==null)return;
                using var tool=new WorldTerrainOperations();
                EditedResult(owner,id,tool.roundabout(Session(owner),id,current,index,(int)other),"Build roundabout");
            };
        }
        if(mode=="Bridge")
        {
            var interchange=new MenuButton {Text="Build diamond interchange…"};fitting.AddChild(interchange);
            for(int other=0;other<roads.Count;other++)
                if(other!=index&&Get(roads[other].AsGodotDictionary(),"mode","Ground").AsString() is ("Ground" or "Bridge"))
                    interchange.GetPopup().AddItem(Get(roads[other].AsGodotDictionary(),"name","Road").AsString(),other);
            interchange.Disabled=interchange.GetPopup().ItemCount==0;
            interchange.GetPopup().IdPressed+=other=>
            {
                if(!Fresh(interchange,owner))return;
                var current=Source(owner,id);if(current==null)return;
                using var tool=new WorldTerrainOperations();
                EditedResult(owner,id,tool.diamond_interchange(Session(owner),id,current,index,(int)other),"Build diamond interchange");
            };
        }
        var operations=new HFlowContainer();parent.AddChild(operations);foreach(string caption in new[]{"Reverse","Split","Delete point","Extend"})Button(owner,operations,caption,()=>
        {
            var current=Source(owner,id);if(current==null||index>=current.Get("roads").AsGodotArray().Count)return;var canvas=Canvas(owner);var tool=RoadTool(owner);if(caption=="Extend"){canvas.Set("environment_tool","Draw road");tool.Set("_world_id",id);tool.Set("_first",current.Get("roads").AsGodotArray()[index].AsGodotDictionary()["points"].AsVector3Array()[^1]);tool.Set("_hover",default);canvas.GrabFocus();canvas.Get("overlay").As<CanvasItem>().QueueRedraw();return;}int point=tool.Get("road_index").AsInt32()==index?tool.Get("point_index").AsInt32():-1;var editing=new RoadEditingOperations();var result=caption=="Reverse"?editing.reverse(current,index):caption=="Split"?editing.split(current,index,point):editing.remove_point(current,index,point);EditedResult(owner,id,result,caption+" road");
        });
        var joining=new MenuButton {Text="Join endpoint to road…",Disabled=roads.Count<2};parent.AddChild(joining);for(int other=0;other<roads.Count;other++)if(other!=index)joining.GetPopup().AddItem(Get(roads[other].AsGodotDictionary(),"name","Road").AsString(),other);joining.GetPopup().IdPressed+=other=>{if(!Fresh(joining,owner))return;var current=Source(owner,id);if(current!=null)EditedResult(owner,id,new RoadEditingOperations().join(current,index,(int)other),"Join roads",true);};Button(owner,parent,"Remove road",()=>Modify(owner,id,next=>{var values=next.Get("roads").AsGodotArray();if(index<values.Count)values.RemoveAt(index);},"Remove road"));
    }

    private static void ShowRoutingCosts(Control owner, string id)
    {
        if (Source(owner, id) is not WorldSource source) return;
        var costs = RoadRouteCosts.From(source);
        var dialog = new ConfirmationDialog { Title = "Routing costs", OkButtonText = "Apply" };
        owner.AddChild(dialog);
        var grid = new GridContainer { Columns = 2, CustomMinimumSize = new Vector2(325, 0) };
        dialog.AddChild(grid);
        SpinBox Field(string name, string title, double value, double low, double high, double step, string suffix)
        {
            grid.AddChild(new Label { Text = title, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill });
            var control = new SpinBox { Name = name, MinValue = low, MaxValue = high, Step = step, Value = value, Suffix = suffix };
            grid.AddChild(control);
            return control;
        }
        var distance = Field("DistanceCost", "Distance", costs.Distance, .1, 20, .1, "×");
        var slope = Field("SlopeCost", "Sloping ground", costs.Slope, 0, 500, 1, "");
        var steep = Field("SteepCost", "Extra steep-ground cost", costs.Steep, 0, 500, 1, "");
        var grade = Field("SteepGrade", "Steep-grade threshold", costs.Grade * 100, 1, 100, 1, "%");
        var water = Field("WaterCost", "Bridge construction", costs.Water, 1, 100, .5, "×");
        var construction = Field("CutFillCost", "Cut and fill", costs.CutFill, 0, 500, 1, "");
        var crossings = Field("RoadCrossingCost", "Existing road crossing", costs.RoadCrossings, 0, 5000, 1, "");
        dialog.Confirmed += () =>
        {
            var selected = new Settings
            {
                ["distance"] = distance.Value, ["slope"] = slope.Value, ["steep"] = steep.Value,
                ["grade"] = grade.Value / 100, ["water"] = water.Value, ["cut_fill"] = construction.Value,
                ["road_crossings"] = crossings.Value
            };
            Modify(owner, id, next => ((WorldSource)next).routing_costs = selected, "Change road routing costs");
            dialog.QueueFree();
        };
        dialog.Canceled += dialog.QueueFree;
        dialog.CloseRequested += dialog.QueueFree;
        dialog.PopupCentered();
    }

    private static void ShowRoadDiagnostics(KiwiEnvironmentWorkspace workspace, string id,bool meshOnly=false)
    {
        var root = workspace.session.document.component(id);
        if (root == null || !root.parameters.TryGetValue("world_graph", out var data) ||
            data.VariantType != Variant.Type.Dictionary)
        {
            workspace.status.Text = "Generate roads before checking the network.";
            return;
        }
        using var graph = data.AsGodotDictionary();
        var source = KiwiWorldSession.source(root) as WorldSource;
        WorldTerrainField? terrain = null;
        if (source?.terrain_id.Length > 0)
        {
            using var field = KiwiWorldTerrainField.capture(workspace.session, id, source);
            if (field.TryGetValue("field", out var snapshot) && snapshot.VariantType == Variant.Type.Object)
                terrain = snapshot.AsGodotObject() as WorldTerrainField;
        }
        using var plots = Get(root.parameters, "world_plots", new Godot.Collections.Array()).AsGodotArray();
        using var protectedAreas = source == null ? new Godot.Collections.Array() :
            new Godot.Collections.Array(source.exclusions.Select(area => Variant.From(area)));
        using var occupied=new Godot.Collections.Array();
        if(source!=null)
        {
            using var snapshot=source.copy();snapshot.respect_existing_objects=true;
            using var placement=new WorldPlacementOperations();
            string captureError=placement.capture(workspace.session,id,snapshot);
            if(captureError.Length>0){workspace.status.Text=captureError;return;}
            foreach(var entry in snapshot.occupied)occupied.Add(entry);
        }
        using var reservations=WorldVolumeDiagnostics.Reservations(workspace.session.document,id,occupied);
        var findings = meshOnly?WorldMeshDiagnostics.Inspect(workspace.session.document,id,()=>false):WorldRoadDiagnostics.Inspect(graph, terrain, plots, protectedAreas, reservations)
            .Concat(WorldQualityReport.PlotFindings(plots,Get(root.parameters,"world_blocks",new Godot.Collections.Array()).AsGodotArray(),()=>false))
            .Concat(WorldVolumeDiagnostics.Inspect(workspace.session.document,id,reservations,()=>false)).ToArray();
        var dialog = new AcceptDialog { Title = meshOnly?"Mesh contacts":"Road network", OkButtonText = "Done" };
        workspace.AddChild(dialog);
        var content = new VBoxContainer { CustomMinimumSize = new Vector2(480, 260) };
        dialog.AddChild(content);
        var list = new ItemList
        {
            Name = "RoadFindings", SizeFlagsVertical = Control.SizeFlags.ExpandFill,
            SelectMode = ItemList.SelectModeEnum.Single
        };
        content.AddChild(list);
        foreach (var finding in findings)
        {
            string label = finding.Type switch
            {
                WorldRoadDiagnostics.Kind.Disconnected => "Disconnected",
                WorldRoadDiagnostics.Kind.DeadEnd => "Dead end",
                WorldRoadDiagnostics.Kind.Grade => "Steep grade",
                WorldRoadDiagnostics.Kind.MissingApproach => "Missing junction",
                WorldRoadDiagnostics.Kind.Water => "Water crossing",
                WorldRoadDiagnostics.Kind.Clearance => "Crossing clearance",
                WorldRoadDiagnostics.Kind.RoadOverlap => "Road overlap",
                WorldRoadDiagnostics.Kind.RoadEnvelopeOverlap => "Road width collision",
                WorldRoadDiagnostics.Kind.StructureCollision => "Structure volume collision",
                WorldRoadDiagnostics.Kind.SupportCollision => "Bridge support collision",
                WorldRoadDiagnostics.Kind.MeshContact => "Mesh contact",
                WorldRoadDiagnostics.Kind.PlotAccess => "Plot access",
                WorldRoadDiagnostics.Kind.PlotOverlap => "Plot overlap",
                WorldRoadDiagnostics.Kind.OccupiedOverlap => "Structure overlap",
                WorldRoadDiagnostics.Kind.BuildingOutsidePlot => "Building footprint",
                WorldRoadDiagnostics.Kind.PlotOutsideBlock => "Block boundary",
                WorldRoadDiagnostics.Kind.Protected => "Protected land",
                _ => "Scan limit"
            };
            list.AddItem(label + "  ·  " + finding.Message);
        }
        if (findings.Length == 0) list.SetItemDisabled(list.AddItem(meshOnly?"No contacts found in scanned native geometry.":"No road issues found."), true);
        var frame = new Button { Text = "Frame finding", Disabled = true };
        content.AddChild(frame);
        void Frame(int index)
        {
            if (index < 0 || index >= findings.Length) return;
            var world = workspace.session.document.component(id);
            if (world == null) return;
            workspace.canvas.target = workspace.session.document.world_transform(world) * findings[index].Position;
            workspace.canvas.distance = Math.Min(workspace.canvas.distance, 30);
            workspace.canvas.update_camera();
            dialog.QueueFree();
        }
        list.ItemSelected += _ => frame.Disabled = findings.Length == 0;
        list.ItemActivated += index => Frame((int)index);
        frame.Pressed += () => { if (list.GetSelectedItems() is [int selected]) Frame(selected); };
        dialog.Confirmed += dialog.QueueFree;
        dialog.CloseRequested += dialog.QueueFree;
        dialog.PopupCentered();
    }
}
