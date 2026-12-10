using Godot;
using System;
using Settings=Godot.Collections.Dictionary;

public partial class EnvironmentWorkspaceOperations
{
    private readonly BuildingUiOperations _buildingUi=new();
    private readonly BuildingSessionOperations _buildingSession=new();
    private readonly ModelNaturalSettings _naturalSettings=new();
    private readonly ModelNaturalUi _naturalUi=new();
    private readonly ModelNaturalCluster _naturalCluster=new();
    private readonly EnvironmentClimateInspector _climateUi=new();
    private readonly EnvironmentLightingInspector _lightingUi=new();
    private readonly EnvironmentScatterInspector _scatterUi=new();
    private static void Clear(Node node){foreach(Node child in node.GetChildren()){node.RemoveChild(child);child.QueueFree();}}
    private static void Heading(Node parent,string text){var label=new Label {Text=text};label.AddThemeColorOverride("font_color",new Color("7edbc4"));parent.AddChild(label);}
    private static Button Button(Node parent,string text,Action action){var button=new Button {Text=text};parent.AddChild(button);button.Pressed+=action;return button;}
    private static SpinBox Number(Node parent,string text,double value,double low,double high,double step,Action<double> write)
    {var row=new HBoxContainer();parent.AddChild(row);row.AddChild(new Label {Text=text,SizeFlagsHorizontal=Control.SizeFlags.ExpandFill});var number=new DragNumber();number.MinValue=low;number.MaxValue=high;number.Step=step;number.CustomMinimumSize=new Vector2(85,0);number.SetValueNoSignal(value);row.AddChild(number);number.ValueChanged+=write.Invoke;number.Connect("drag_committed",Callable.From<double>(write));return number;}
    public void restore_property_scroll(Control owner,string id)
    {if(id==owner.Get("_last_selection").AsString())owner.Get("_right").As<ScrollContainer>().ScrollVertical=Get(State(owner,"_property_scrolls"),id,0).AsInt32();}
    private void EditTerrain(Control owner,string id,Resource source,string label,Action edit)
    {var session=Session(owner);if(_documents.terrain(Document(session),id)!=source)return;session.Call("begin");edit();session.Call("commit",label);}
    public void refresh_properties(Control owner)
    {
        string last=owner.Get("_last_selection").AsString();if(last.Length>0)State(owner,"_property_scrolls")[last]=owner.Get("_right").As<ScrollContainer>().ScrollVertical;var parent=owner.Get("properties").As<VBoxContainer>();Clear(parent);State(owner,"_transform_inputs").Clear();var session=Session(owner);var document=Document(session);var item=session.Call("primary").As<Resource>();bool settings=owner.Get("_settings_mode").AsBool();string selection=settings?"@environment":item?.Get("id").AsString()??"";owner.Set("_last_selection",selection);owner.CallDeferred("_restore_property_scroll",selection);
        if(settings){if(owner.Get("_climate_mode").AsBool())_climateUi.properties(owner);else _lightingUi.properties(owner);return;}
        if(item==null){Heading(parent,"Build an environment");Button(parent,"＋ Add terrain",()=>Session(owner).Call("add_terrain"));Button(parent,"Browse model assets…",()=>owner.Call("choose_asset"));return;}
        string id=item.Get("id").AsString();_buildingUi.properties(owner,item,parent);GD.Load<CSharpScript>("res://Workspaces/EnvironmentWorkspace/world/KiwiWorldUi.cs").Call("properties",owner,item,parent);
        if(_buildingSession.source(item)!=null)Button(parent,"Save reusable building model…",()=>owner.Call("_save_component"));if(_naturalSettings.accepts(item.Get("generator").AsString())){_naturalUi.properties(owner,item,parent);Button(parent,"Save reusable natural model…",()=>owner.Call("_save_component"));}if(_naturalCluster.accepts(item)){_naturalCluster.properties(owner,item,parent);Button(parent,"Save reusable natural cluster…",()=>owner.Call("_save_component"));}
        Heading(parent,item.Get("title").AsString());foreach(string kind in new[]{"Position","Rotation","Scale"})for(int axis=0;axis<3;axis++){int component=axis;var input=Number(parent,kind+" "+new[]{"X","Y","Z"}[axis],transform_value(item,kind,axis),-100000,100000,.01,value=>edit_transform(owner,item,kind,component,value));State(owner,"_transform_inputs")[kind+":"+axis]=input;}
        var terrain=_documents.terrain(document,id);if(terrain!=null)TerrainProperties(owner,item,terrain,parent);
        var componentSettings=document.Get("component_settings").AsGodotDictionary();var values=Get(componentSettings,id,new Settings()).AsGodotDictionary();var scatter=Get(values,"scatter").As<Resource>();if(scatter!=null)_scatterUi.properties(owner,item,scatter);string source=Get(values,"source","").AsString();
        if(values.ContainsKey("scatter_promotion"))
        {
            Heading(parent,"Generated source");
            Button(parent,"Restore generated instance",()=>owner.Get("status").As<Label>().Text=
                Session(owner).Call("finish_scatter_promotion",id,true).AsString());
            Button(parent,"Keep independent",()=>owner.Get("status").As<Label>().Text=
                Session(owner).Call("finish_scatter_promotion",id,false).AsString());
        }
        if(source.Length>0)
        {
            bool missing = !FileAccess.FileExists(source);
            LinkedAssetLabel(parent, source.GetFile(), source, missing);
            if (!missing) Button(parent,"Edit source model ↗",()=>owner.Call("_open_model",source));
            Button(parent,missing?"Locate model…":"Change source model…",()=>choose_file(owner,"replace_asset",id,0));
            var collision=new CheckButton {Text="Object collision",ButtonPressed=Get(values,"collision",false).AsBool()};parent.AddChild(collision);collision.Toggled+=value=>{if(Document(Session(owner))!=document)return;session.Call("begin");componentSettings[id].AsGodotDictionary()["collision"]=value;session.Call("commit","Toggle object collision");};
        }
    }

    internal static void LinkedAssetLabel(Node parent, string name, string path, bool missing)
    {
        var label = new Label { Text = missing ? "Missing · " + name : name, TooltipText = path,
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
        if (missing) label.AddThemeColorOverride("font_color", new Color("ffad90"));
        parent.AddChild(label);
    }

    internal static bool MissingAsset(string path) => path.Length > 0 &&
        !FileAccess.FileExists(path) && !ResourceLoader.Exists(path);
    private void TerrainProperties(Control owner,Resource item,Resource terrain,Node parent)
    {
        string id=item.Get("id").AsString();Heading(parent,"Terrain generator");var geology=new OptionButton {FitToLongestItem=false};parent.AddChild(geology);foreach(string text in new[]{"Mixed","Granite","Limestone","Sandstone","Basalt","Volcanic"})geology.AddItem(text);geology.Select(terrain.Get("geology").AsInt32());geology.ItemSelected+=index=>regenerate_terrain(owner,id,new Settings {["geology"]=index},false,false);
        foreach(string method in new[]{"_generation_properties","_erosion_properties","_cave_properties","_water_properties","_biome_properties"})owner.Call(method,item,terrain);
        Number(parent,"Width (m)",terrain.Get("dimensions").AsVector2().X,.1,100000,.1,value=>regenerate_terrain(owner,id,new Settings {["dimensions"]=new Vector2((float)value,terrain.Get("dimensions").AsVector2().Y)},false,false));Number(parent,"Length (m)",terrain.Get("dimensions").AsVector2().Y,.1,100000,.1,value=>regenerate_terrain(owner,id,new Settings {["dimensions"]=new Vector2(terrain.Get("dimensions").AsVector2().X,(float)value)},false,false));
        foreach(var spec in new[]{("Seed","seed",-100000.0,100000.0,1.0),("Base elevation","base_height",-10000.0,10000.0,.1),("Noise height","amplitude",0.0,10000.0,.1),("Noise frequency","frequency",.00001,10.0,.001)})Number(parent,spec.Item1,terrain.Get(spec.Item2).AsDouble(),spec.Item3,spec.Item4,spec.Item5,value=>regenerate_terrain(owner,id,new Settings {[spec.Item2]=spec.Item2=="seed"?Variant.From((long)value):Variant.From(value)},false,false));
        int[] resolutions={33,65,129,257,513,1025};var resolution=new OptionButton {FitToLongestItem=false};parent.AddChild(resolution);foreach(int count in resolutions){resolution.AddItem(count+" × "+count+" samples");resolution.SetItemMetadata(resolution.ItemCount-1,count);if(count==terrain.Get("resolution").AsInt32())resolution.Select(resolution.ItemCount-1);}resolution.ItemSelected+=index=>regenerate_terrain(owner,id,new Settings {["resolution"]=resolutions[index]},false,false);
        using var componentSettings = Document(Session(owner)).Get("component_settings").AsGodotDictionary();
        using var settings = Get(componentSettings, id, new Settings()).AsGodotDictionary();
        TerrainMaterialButton("material", "Ground material", paint: false);
        TerrainMaterialButton("paint_material", "Paint material", paint: true);
        if(terrain is KiwiEnvironmentTerrain paletteTerrain)
        {
            Heading(parent,"Manual material layers");
            if(paletteTerrain.paint_layers.Count<TerrainMaterialLayers.MaxLayers)
                Button(parent,"＋ Add paint layer…",()=>choose_file(owner,"terrain_layer",id,-1));
            for(int i=0;i<paletteTerrain.paint_layers.Count;i++)
            {
                int slot=i;using var layer=paletteTerrain.paint_layers[i].AsGodotDictionary();
                string layerId=Get(layer,"id","").AsString(),name=Get(layer,"name","Material").AsString();
                var row=new HBoxContainer();parent.AddChild(row);
                Button(row,name,()=>{var canvas=owner.Get("canvas").As<Control>();canvas.Set("material_brush_layer",layerId);canvas.Set("environment_tool","Paint material");refresh_context(owner);canvas.GrabFocus();});
                Button(row,"Change…",()=>choose_file(owner,"terrain_layer",id,slot));
                Button(row,"Clear",()=>EditTerrain(owner,id,terrain,"Clear terrain layer paint",()=>{using var target=TerrainMaterialLayers.Find(paletteTerrain,layerId);if(target!=null){target["mask"]=Array.Empty<float>();paletteTerrain.revision++;}}));
                Button(row,"×",()=>EditTerrain(owner,id,terrain,"Remove terrain paint layer",()=>{paletteTerrain.paint_layers.RemoveAt(slot);paletteTerrain.revision++;}));
            }
            var hint=new Label {Text="Four extra masks maximum. Manual layers share the renderer's finite material palette with biomes. Overlapping masks blend; erase reveals underlying materials."};hint.AutowrapMode=TextServer.AutowrapMode.WordSmart;parent.AddChild(hint);
        }
        if(terrain is KiwiEnvironmentTerrain erosionTerrain)
        {
            var choice=new OptionButton {FitToLongestItem=false,TooltipText="Blend the paint material into areas affected by erosion."};parent.AddChild(choice);
            foreach(string label in new[]{"Manual material paint","Paint from erosion","Paint from deposition","Paint from water accumulation"})choice.AddItem(label);
            choice.Select(Math.Clamp(erosionTerrain.erosion_paint_field,0,3));
            choice.ItemSelected+=value=>EditTerrain(owner,id,terrain,"Change erosion material",()=>erosionTerrain.erosion_paint_field=(int)value);
            if(erosionTerrain.erosion_paint_field>0)
            {
                parent.AddChild(new Label {Text="Blend with painted material"});
                var blend=new OptionButton { FitToLongestItem=false };parent.AddChild(blend);
                foreach(string label in new[]{"Maximum","Add","Subtract","Multiply","Replace"})blend.AddItem(label);
                blend.Select(Math.Clamp(erosionTerrain.erosion_paint_blend,0,4));
                blend.TooltipText="How the erosion mask combines with hand-painted material.";
                blend.ItemSelected+=value=>EditTerrain(owner,id,terrain,"Change erosion material blend",()=>erosionTerrain.erosion_paint_blend=(int)value);
                var invert=new CheckButton {Text="Invert erosion mask",ButtonPressed=erosionTerrain.erosion_paint_invert};parent.AddChild(invert);
                invert.Toggled+=value=>EditTerrain(owner,id,terrain,"Invert erosion material mask",()=>erosionTerrain.erosion_paint_invert=value);
                Number(parent,"Effect starts",erosionTerrain.erosion_paint_range.X,0,1000000,.01,value=>EditTerrain(owner,id,terrain,"Change erosion material range",()=>erosionTerrain.erosion_paint_range=new Vector2(Math.Min((float)value,erosionTerrain.erosion_paint_range.Y),erosionTerrain.erosion_paint_range.Y)));
                Number(parent,"Effect full",erosionTerrain.erosion_paint_range.Y,0,1000000,.01,value=>EditTerrain(owner,id,terrain,"Change erosion material range",()=>erosionTerrain.erosion_paint_range=new Vector2(erosionTerrain.erosion_paint_range.X,Math.Max((float)value,erosionTerrain.erosion_paint_range.X))));
                Number(parent,"Effect strength",erosionTerrain.erosion_paint_strength,0,1,.01,value=>EditTerrain(owner,id,terrain,"Change erosion material strength",()=>erosionTerrain.erosion_paint_strength=(float)value));
            }
        }
        Button(parent,"Reset sculpt edits",()=>regenerate_terrain(owner,id,new Settings(),true,false));Button(parent,"Bake to editable model…",()=>owner.Call("_bake_terrain",id));Button(parent,"Paint terrain",()=>{var canvas=owner.Get("canvas").As<Control>();canvas.Set("environment_tool","Paint material");owner.Call("_refresh_context");canvas.GrabFocus();});Heading(parent,"Render detail");
        var lod=new CheckButton {Text="Automatic terrain LOD",ButtonPressed=terrain.Get("lod_enabled").AsBool()};parent.AddChild(lod);lod.Toggled+=value=>EditTerrain(owner,id,terrain,"Toggle terrain LOD",()=>terrain.Set("lod_enabled",value));Number(parent,"LOD detail bias",terrain.Get("lod_bias").AsDouble(),.1,4,.1,value=>EditTerrain(owner,id,terrain,"Change terrain LOD",()=>terrain.Set("lod_bias",value)));Number(parent,"Render distance (0 = all)",terrain.Get("render_distance").AsDouble(),0,100000,10,value=>EditTerrain(owner,id,terrain,"Change terrain render distance",()=>terrain.Set("render_distance",value)));
        if (terrain is KiwiEnvironmentTerrain native)
        {
            Heading(parent,"Editor preview");
            var canvas=owner.Get("canvas").As<Control>();
            var quality=new OptionButton {FitToLongestItem=false,TooltipText="Changes editor LOD bias and per-frame mesh upload budget, not saved geometry or scene quality."};
            parent.AddChild(quality);foreach(string name in TerrainDiagnosticOverlay.Quality)quality.AddItem(name);
            quality.Select(Math.Clamp(canvas.Get("terrain_preview_quality").AsInt32(),0,3));quality.ItemSelected+=index=>{canvas.Set("terrain_preview_quality",(int)index);canvas.Call("request_sync");};
            var diagnostic=new OptionButton {FitToLongestItem=false,TooltipText="Preview only. Generate the relevant water, erosion or biome fields before selecting a derived diagnostic."};
            parent.AddChild(diagnostic);foreach(string mode in TerrainDiagnosticOverlay.Modes)diagnostic.AddItem(mode);
            diagnostic.Select(Math.Max(0,Array.IndexOf(TerrainDiagnosticOverlay.Modes,canvas.Get("terrain_debug_mode").AsString())));diagnostic.ItemSelected+=index=>{canvas.Set("terrain_debug_mode",TerrainDiagnosticOverlay.Modes[(int)index]);canvas.Call("request_sync");};
            var legend=new Label {Text="Scalar fields: dark = low, teal = middle, gold = high. Flow: hue = direction. Cave entrances: gold = surface opening. Collision: exact nearest active shapes. LOD: live renderer statistics; wireframe in Forward+."};legend.AutowrapMode=TextServer.AutowrapMode.WordSmart;parent.AddChild(legend);
            PuddleMaskProperties(owner, parent, id, native);
        }

        void TerrainMaterialButton(string property, string name, bool paint)
        {
            var authored = Get(settings, property);
            string path = authored.VariantType is Variant.Type.String or Variant.Type.StringName ? authored.AsString() : "";
            bool missing = MissingAsset(path);
            if (path.Length > 0) LinkedAssetLabel(parent, name + " · " + path.GetFile(), path, missing);
            Button(parent, missing ? "Locate " + name.ToLowerInvariant() + "…" : name + "…",
                () => owner.Call("_choose_material", id, paint));
        }
    }

    private void PuddleMaskProperties(Control owner, Node parent, string id, KiwiEnvironmentTerrain terrain)
    {
        Heading(parent, "Rain puddles");
        var surface = new OptionButton { FitToLongestItem = false, TooltipText = "Limit puddles using the terrain's material paint." };
        parent.AddChild(surface);
        foreach (string label in new[] { "Any ground surface", "Base material only", "Painted material only" }) surface.AddItem(label);
        surface.Select(Math.Clamp(terrain.puddle_surface, 0, surface.ItemCount - 1));
        surface.ItemSelected += mode => EditTerrain(owner, id, terrain, "Change puddle surface", () => terrain.puddle_surface = (int)mode);
        Number(parent, "Maximum shore distance (m, 0 = off)", terrain.puddle_shore_distance, 0, 100000, .25,
            value => EditTerrain(owner, id, terrain, "Change puddle shore distance", () => terrain.puddle_shore_distance = (float)value));

        var row = new HBoxContainer();
        parent.AddChild(row);
        bool linked = terrain.puddle_mask_path.Length > 0;
        bool missing = MissingAsset(terrain.puddle_mask_path);
        var mask = new Button
        {
            Text = missing ? "Locate puddle mask…" : linked ? terrain.puddle_mask_path.GetFile() : "Choose puddle mask…",
            TextOverrunBehavior = TextServer.OverrunBehavior.TrimEllipsis,
            SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
            TooltipText = "White allows water in existing depressions. Black blocks it. Map the terrain's +X to the right and +Z down."
        };
        if (missing) LinkedAssetLabel(parent, terrain.puddle_mask_path.GetFile(), terrain.puddle_mask_path, true);
        row.AddChild(mask);
        mask.Pressed += () =>
        {
            using var file = ActorProperty.create("puddle_mask", "Puddle mask", "");
            file.options["extensions"] = new[] { "png", "webp", "jpg", "jpeg", "bmp" };
            var picker = ActorProjectFilePicker.open(owner, file, "Choose a puddle mask image", false);
            picker.finished += path =>
            {
                if (path.Length == 0 || !GodotObject.IsInstanceValid(owner) || owner.IsQueuedForDeletion()) return;
                EditTerrain(owner, id, terrain, "Change puddle mask",
                    () => terrain.puddle_mask_path = path == ActorProjectFilePicker.EMPTY_RESOURCE ? "" : path);
            };
        };
        if (linked)
            Button(row, "Clear", () => EditTerrain(owner, id, terrain, "Clear puddle mask", () => terrain.puddle_mask_path = ""));
        if (linked || terrain.puddle_surface != 0)
            Number(parent, "Puddle coverage threshold", terrain.puddle_mask_threshold, .01, 1, .01,
                value => EditTerrain(owner, id, terrain, "Change puddle mask threshold", () => terrain.puddle_mask_threshold = (float)value));
    }
}
