using Godot;
using System;
using System.Linq;
using Settings=Godot.Collections.Dictionary;

public partial class EnvironmentScatterInspector : RefCounted
{
    private readonly EnvironmentDocumentOperations _documents=new();
    private static Variant Get(Settings values,string key,Variant fallback=default)=>values.TryGetValue(key,out var value)?value:fallback;
    private static RefCounted Session(Control owner)=>owner.Get("session").As<RefCounted>();
    private static VBoxContainer Panel(Control owner)=>owner.Get("properties").As<VBoxContainer>();
    private static void Heading(Node parent,string title){var label=new Label {Text=title};label.AddThemeColorOverride("font_color",new Color("7edbc4"));parent.AddChild(label);}
    private static void Button(Node parent,string title,Action action){var button=new Button {Text=title};parent.AddChild(button);button.Pressed+=action;}
    private static void Number(Node parent,string title,double value,double low,double high,double step,Action<double> write)
    {var row=new HBoxContainer();parent.AddChild(row);row.AddChild(new Label {Text=title,SizeFlagsHorizontal=Control.SizeFlags.ExpandFill});var number=new DragNumber();number.MinValue=low;number.MaxValue=high;number.Step=step;number.CustomMinimumSize=new Vector2(85,0);number.SetValueNoSignal(value);row.AddChild(number);number.ValueChanged+=write.Invoke;number.Connect("drag_committed",Callable.From<double>(write));}
    private static void Toggle(Node parent,string title,bool value,Action<bool> write){var button=new CheckButton {Text=title,ButtonPressed=value};parent.AddChild(button);button.Toggled+=enabled=>write(enabled);}
    private static void Choice(Node parent,string[] values,int selected,Action<int> write){var choice=new OptionButton();parent.AddChild(choice);foreach(string value in values)choice.AddItem(value);choice.Select(selected);choice.ItemSelected+=index=>write((int)index);}
    private void ResetOverrides(Control owner, Resource scatter)
    {
        var document = Session(owner).Get("document").As<Resource>();
        using var overrides = scatter.Get("overrides").AsGodotDictionary();
        foreach (var key in overrides.Keys.ToArray())
        {
            using var record = overrides[key].AsGodotDictionary();
            string group = Get(record, "promotion_id", "").AsString();
            if (group.Length == 0 || _documents.component(document, group) == null) overrides.Remove(key);
        }
        scatter.Set("overrides", overrides);
    }
    private static void Edit(Control owner,Resource scatter,string label,Action change)
    {
        if(!GodotObject.IsInstanceValid(owner)||!owner.IsInsideTree())return;var session=Session(owner);bool current=false;foreach(var value in session.Get("document").As<Resource>().Get("component_settings").AsGodotDictionary().Values){var settings=value.AsGodotDictionary();if(Get(settings,"scatter").As<Resource>()==scatter){current=true;break;}}if(!current)return;session.Call("begin");change();session.Call("commit",label);
    }
    public void set_biome(Control owner,Resource scatter,string id,bool enabled)
    {Edit(owner,scatter,"Change scatter biome filter",()=>{var ids=scatter.Get("biome_ids").AsStringArray().ToList();if(enabled&&!ids.Contains(id))ids.Add(id);else if(!enabled)ids.Remove(id);scatter.Set("biome_ids",ids.ToArray());});}
    public void properties(Control owner,Resource item,Resource scatter)
    {
        string id=item.Get("id").AsString();var parent=Panel(owner);var session=Session(owner);var canvas=owner.Get("canvas").As<Control>();Heading(parent,"Scatter rules");var ground=_documents.terrain(session.Get("document").As<Resource>(),scatter.Get("terrain_id").AsString());var biomes=ground?.Get("biomes").As<Resource>();
        if(biomes!=null){Heading(parent,"Suitable biomes");foreach(var value in biomes.Get("definitions").AsGodotArray()){var definition=value.AsGodotDictionary();string biome=definition["id"].AsString();var toggle=new CheckBox {Text=Get(definition,"name","Biome").AsString(),ButtonPressed=scatter.Get("biome_ids").AsStringArray().Contains(biome)};parent.AddChild(toggle);toggle.Toggled+=enabled=>set_biome(owner,scatter,biome,enabled);}}
        void Fields((string Title,string Key,double Low,double High,double Step)[] specs,string label){foreach(var spec in specs)Number(parent,spec.Title,scatter.Get(spec.Key).AsDouble(),spec.Low,spec.High,spec.Step,value=>Edit(owner,scatter,label,()=>scatter.Set(spec.Key,spec.Key is "seed" or "budget" or "cluster_count"?Variant.From((long)value):Variant.From(value))));}
        Fields(new[]{("Density / m²","density",0.0,100.0,.01),("Minimum spacing (m)","minimum_distance",.001,100.0,.05),("Seed","seed",-100000.0,100000.0,1.0),("Instance budget","budget",1.0,20000.0,1.0)},"Change scatter rules");
        Fields(new[]{("Render cluster size (0 = one batch)","render_cluster_size",0.0,4096.0,8.0),("Render distance (0 = all)","render_distance",0.0,100000.0,10.0),("Detail bias","lod_bias",.05,16.0,.05)},"Change scatter rendering");
        Toggle(parent,"Automatic mesh detail",scatter.Get("lod_enabled").AsBool(),value=>Edit(owner,scatter,"Change scatter mesh detail",()=>scatter.Set("lod_enabled",value)));Toggle(parent,"Stream nearby instance clusters",scatter.Get("stream_instances").AsBool(),value=>Edit(owner,scatter,"Change instance streaming",()=>scatter.Set("stream_instances",value)));
        Button(parent,"Regenerate",()=>{canvas.Get("renderer").As<Node3D>().Get("signatures").AsGodotDictionary().Remove(id);canvas.Call("request_sync");});Choice(parent,new[]{"Terrain surface","Cave floors","Cave ceilings","Cave walls","Captured mesh surface"},scatter.Get("surface_domain").AsInt32(),value=>Edit(owner,scatter,"Change scatter surface",()=>scatter.Set("surface_domain",value)));
        if(scatter is KiwiEnvironmentScatter placement)
        {
            if(placement.surface_domain==0&&!placement.use_anchors)
            {
                Choice(parent,new[]{"Random / minimum spacing","Jittered grid"},placement.distribution_mode,
                    value=>Edit(owner,placement,"Change scatter distribution",()=>placement.distribution_mode=value));
                if(placement.distribution_mode==1)
                {
                    Number(parent,"Grid spacing (m)",placement.grid_spacing,.001,10000,.05,
                        value=>Edit(owner,placement,"Change scatter grid spacing",()=>placement.grid_spacing=value));
                    Number(parent,"Grid jitter",placement.grid_jitter,0,1,.01,
                        value=>Edit(owner,placement,"Change scatter grid jitter",()=>placement.grid_jitter=(float)value));
                    parent.AddChild(new Label{Text="Grid uses the density and budget limits; cluster centers are ignored.",AutowrapMode=TextServer.AutowrapMode.WordSmart});
                }
            }
            if(placement.MeshSurface)MeshSurfaceControls(owner,item,placement,parent);
        }
        if(scatter.Get("use_anchors").AsBool())Choice(parent,new[]{"Anchor on terrain","Anchor offset from terrain","Authored anchor elevation"},scatter.Get("anchor_height_mode").AsInt32(),value=>Edit(owner,scatter,"Change anchor height mode",()=>scatter.Set("anchor_height_mode",value)));
        Fields(new[]{("Cluster centers","cluster_count",0.0,4096.0,1.0),("Cluster radius (m)","cluster_radius",.01,1000.0,.1)},"Change scatter clusters");
        void Range(string title,string key,int axis,double low,double high,double step,string label)
        {Vector2 Read()=>key=="region_position"?scatter.Get("region").AsRect2().Position:key=="region_size"?scatter.Get("region").AsRect2().Size:scatter.Get(key).AsVector2();Number(parent,title,Read()[axis],low,high,step,value=>Edit(owner,scatter,label,()=>{var vector=Read();vector[axis]=(float)value;if(key is "region_position" or "region_size"){var rect=scatter.Get("region").AsRect2();if(key=="region_position")rect.Position=vector;else rect.Size=vector;scatter.Set("region",rect);}else scatter.Set(key,vector);}));}
        foreach(var spec in new[]{("Temperature","temperature_range",-100.0,100.0),("Humidity","humidity_range",0.0,1.0),("Shore distance","shore_range",0.0,1000000.0),("Water depth","water_depth_range",0.0,10000.0)})for(int axis=0;axis<2;axis++)Range(spec.Item1+(axis==0?" min":" max"),spec.Item2,axis,spec.Item3,spec.Item4,.1,"Change ecological range");
        if (scatter is KiwiEnvironmentScatter rules && rules.surface_domain == 0)
        {
            Choice(parent,new[]{"Any erosion history","Erosion amount","Deposited material","Water accumulation"},rules.terrain_erosion_filter,
                value=>Edit(owner,rules,"Change scatter erosion filter",()=>rules.terrain_erosion_filter=value));
            if(rules.terrain_erosion_filter>0)
            {
                Number(parent,"Minimum amount",rules.terrain_erosion_range.X,0,1000000,.01,value=>Edit(owner,rules,"Change scatter erosion range",()=>rules.terrain_erosion_range=new Vector2(Math.Min((float)value,rules.terrain_erosion_range.Y),rules.terrain_erosion_range.Y)));
                Number(parent,"Maximum amount",rules.terrain_erosion_range.Y,0,1000000,.01,value=>Edit(owner,rules,"Change scatter erosion range",()=>rules.terrain_erosion_range=new Vector2(rules.terrain_erosion_range.X,Math.Max((float)value,rules.terrain_erosion_range.X))));
                Number(parent,"Range falloff",rules.terrain_erosion_falloff,0,1000000,.01,value=>Edit(owner,rules,"Change scatter erosion falloff",()=>rules.terrain_erosion_falloff=(float)value));
            }
            Choice(parent, new[] { "Any ground", "Base ground", "Painted ground" }, rules.ground_filter,
                value => Edit(owner, rules, "Filter scatter by ground", () => rules.ground_filter = value));
            Number(parent, "Minimum ground coverage", rules.ground_coverage, 0, 1, .01,
                value => Edit(owner, rules, "Change scatter ground coverage", () => rules.ground_coverage = (float)value));
            Number(parent, "Sunlight min", rules.sunlight_range.X, 0, 1, .01,
                value => Edit(owner, rules, "Change scatter sunlight", () =>
                    rules.sunlight_range = new Vector2(Math.Min((float)value, rules.sunlight_range.Y), rules.sunlight_range.Y)));
            Number(parent, "Sunlight max", rules.sunlight_range.Y, 0, 1, .01,
                value => Edit(owner, rules, "Change scatter sunlight", () =>
                    rules.sunlight_range = new Vector2(rules.sunlight_range.X, Math.Max((float)value, rules.sunlight_range.X))));
        }
        Ecology(owner, item, scatter, parent);
        instances(owner,item,scatter);var painting=new HBoxContainer();parent.AddChild(painting);foreach(string mode in new[]{"Paint scatter","Erase scatter"})Button(painting,mode.Split(' ')[0],()=>{canvas.Set("environment_tool",mode);owner.Call("_refresh_context");canvas.GrabFocus();});Button(parent,"Clear painted regions",()=>Edit(owner,scatter,"Clear scatter regions",()=>{scatter.Get("paint_regions").AsGodotArray().Clear();scatter.Get("erase_regions").AsGodotArray().Clear();}));
        Heading(parent,"Density brush");
        if(scatter is KiwiEnvironmentScatter brush)
        {
            Number(parent,"Base density weight (0 = empty)",brush.density_base_weight,0,1,.01,
                value=>Edit(owner,scatter,"Change density base",()=>brush.density_base_weight=(float)value));
            var tools=new OptionButton{FitToLongestItem=false};
            foreach(string mode in ScatterDensityField.Modes)tools.AddItem(mode);
            int active=ScatterDensityField.Mode(canvas.Get("environment_tool").AsString());
            tools.Select(Math.Max(0,active));parent.AddChild(tools);
            Button(parent,"Activate density brush",()=>{canvas.Set("environment_tool",ScatterDensityField.Modes[tools.Selected]);canvas.Set("scatter_density_species",-1);owner.Call("_refresh_context");canvas.GrabFocus();});
            parent.AddChild(new Label{Text=$"{brush.density_strokes.Count:N0} / {ScatterDensityField.MaxStrokes:N0} density dabs",TooltipText="The density setting is the maximum; brushes thin or restore the seeded population. Exclusion and restore use a solid brush, other modes use falloff."});
            Button(parent,"Clear density strokes",()=>Edit(owner,scatter,"Clear density strokes",()=>brush.density_strokes.Clear()));
        }
        foreach(var spec in new[]{("Scale","scale_range",.01,100.0,.01),("Yaw","yaw_range",-360.0,360.0,1.0),("Elevation","height_range",-10000.0,10000.0,.1),("Slope","slope_range",0.0,90.0,1.0)})for(int axis=0;axis<2;axis++)Range(spec.Item1+(axis==0?" min":" max"),spec.Item2,axis,spec.Item3,spec.Item4,spec.Item5,"Change scatter range");
        foreach(var spec in new[]{("Region X","region_position",0,-10000.0,10000.0),("Region Z","region_position",1,-10000.0,10000.0),("Region width","region_size",0,.1,10000.0),("Region length","region_size",1,.1,10000.0)})Range(spec.Item1,spec.Item2,spec.Item3,spec.Item4,spec.Item5,.1,"Change scatter range");
        Toggle(parent,"Follow surface normal",scatter.Get("align_normal").AsBool(),value=>Edit(owner,scatter,"Align scatter",()=>scatter.Set("align_normal",value)));Toggle(parent,"Object collisions",scatter.Get("collisions").AsBool(),value=>Edit(owner,scatter,"Toggle scatter collision",()=>scatter.Set("collisions",value)));
        Heading(parent,"Scatter diagnostics");
        if(canvas is KiwiEnvironmentViewport editor)
        {
            var modes=ScatterViewportDiagnostics.Modes;
            Choice(parent,modes,Math.Max(0,Array.IndexOf(modes,editor.scatter_debug_mode)),value=>
            {editor.scatter_debug_mode=modes[value];editor.overlay.QueueRedraw();});
            parent.AddChild(new Label{Text="Editor-only, sampled from the generated result and active render batches. No diagnostic objects are saved or added to scene physics.",AutowrapMode=TextServer.AutowrapMode.WordSmart});
        }
        Heading(parent, "Weighted asset palette");
        using var palette = scatter.Get("palette").AsGodotArray();
        for (int index = 0; index < palette.Count; index++)
        {
            int slot = index;
            using var entry = palette[index].AsGodotDictionary();
            var row = new HBoxContainer();
            parent.AddChild(row);
            var source = entry["source"];
            bool external = source.VariantType is Variant.Type.String or Variant.Type.StringName;
            string path = external ? source.AsString() : "";
            string title = external ? path.GetFile() : "Model";
            if (source.VariantType == Variant.Type.Object && source.As<Resource>() is KiwiModelDocument resource)
            {
                using var components = resource.Get("components").AsGodotArray();
                if (components.Count > 0) title = components[0].As<Resource>().Get("title").AsString();
            }
            bool missing = external && !FileAccess.FileExists(path);
            EnvironmentWorkspaceOperations.LinkedAssetLabel(row, title.Length > 0 ? title : "Model", external ? path : title, missing);
            if (owner is KiwiEnvironmentWorkspace workspace && source.VariantType != Variant.Type.Nil)
                Button(row, missing ? "Locate…" : "Change…", () => workspace.RelinkPaletteModel(id, slot));
            Button(parent,"Species habitat…",()=>EditSpeciesHabitat(owner,scatter,slot,title));
            if(scatter is KiwiEnvironmentScatter variantLayer)
            {
                Button(parent,"Generate structural variants…",()=>VariantDialog(owner,variantLayer,slot,title));
                if(Get(entry,"variant_family","").AsString().Length>0)
                {
                    parent.AddChild(new Label{Text="Structural variant family · habitat selection preserves total species weight",AutowrapMode=TextServer.AutowrapMode.WordSmart});
                    Choice(parent,ScatterVariantGroups.Forms,Math.Clamp(Get(entry,"variant_form",0).AsInt32(),0,3),value=>
                        Edit(owner,scatter,"Change structural habitat form",()=>scatter.Get("palette").AsGodotArray()[slot].AsGodotDictionary()["variant_form"]=value));
                    Number(parent,"Structural habitat influence",Get(entry,"variant_influence",0.0).AsDouble(),0,1,.01,value=>
                        Edit(owner,scatter,"Change structural habitat influence",()=>scatter.Get("palette").AsGodotArray()[slot].AsGodotDictionary()["variant_influence"]=value));
                    Button(parent,"Detach variant from family",()=>Edit(owner,scatter,"Detach structural variant",()=>
                    {using var row=scatter.Get("palette").AsGodotArray()[slot].AsGodotDictionary();row.Remove("variant_family");row.Remove("variant_form");row.Remove("variant_influence");}));
                }
            }
            Number(parent, "Weight", Get(entry, "weight", 1.0).AsDouble(), 0, 100, .1, value =>
                Edit(owner, scatter, "Change scatter weight", () => scatter.Get("palette").AsGodotArray()[slot].AsGodotDictionary()["weight"] = value));
            Button(row, "×", () => Edit(owner, scatter, "Remove scatter source", () =>
            {
                using var current = scatter.Get("palette").AsGodotArray();
                if(slot < 0 || slot >= current.Count) return;
                current.RemoveAt(slot);
                if(scatter is KiwiEnvironmentScatter densityLayer)ScatterDensityField.RemovePalette(densityLayer,slot);
                using var overrides = scatter.Get("overrides").AsGodotDictionary();
                foreach(var key in overrides.Keys)
                {
                    using var record = overrides[key].AsGodotDictionary();
                    if(!record.TryGetValue("palette",out var old)) continue;
                    int oldIndex = old.AsInt32();
                    if(oldIndex >= slot) record["palette"] = Math.Clamp(oldIndex > slot ? oldIndex-1 : slot,0,Math.Max(0,current.Count-1));
                }
            }));
        }
        Button(parent,"Add palette model…",()=>owner.Call("_add_palette_asset",id));
    }

    private static void VariantDialog(Control owner,KiwiEnvironmentScatter scatter,int slot,string title)
    {
        if(owner.GetMeta("kiwi_variant_pool_pending",false).AsBool())return;
        if(slot<0||slot>=scatter.palette.Count)return;
        using var entry=scatter.palette[slot].AsGodotDictionary();
        var source=NaturalScatterVariants.Source(Get(entry,"source"));
        if(source==null)
        {owner.Get("status").As<Label>().Text="Use a reusable model containing one procedural natural component to generate variants.";return;}
        int maximum=Math.Min(NaturalScatterVariants.MaxVariants,NaturalScatterVariants.MaxPalette-scatter.palette.Count);
        if(maximum<1){owner.Get("status").As<Label>().Text="The variant palette is full.";return;}
        var dialog=new ConfirmationDialog{Title="Structural variants · "+title,OkButtonText="Generate"};
        owner.AddChild(dialog);var body=new VBoxContainer{CustomMinimumSize=new Vector2(360,0)};dialog.AddChild(body);
        body.AddChild(new Label{Text="Creates editable, embedded model variants with different seeds and correlated proportions. Original species weight is shared; each variant can be edited independently.",AutowrapMode=TextServer.AutowrapMode.WordSmart});
        SpinBox Field(string label,double min,double max,double step,double value)
        {
            var row=new HBoxContainer();body.AddChild(row);
            row.AddChild(new Label{Text=label,SizeFlagsHorizontal=Control.SizeFlags.ExpandFill});
            var input=new SpinBox{MinValue=min,MaxValue=max,Step=step,CustomMinimumSize=new Vector2(110,0)};
            row.AddChild(input);input.SetValueNoSignal(value);return input;
        }
        var count=Field("Additional variants",1,maximum,1,Math.Min(4,maximum));
        var seed=Field("Variant seed",0,2147483647,1,Math.Abs((double)scatter.seed%2147483647));
        var spread=Field("Proportion variation",0,.5,.01,.2);
        var stages=new CheckButton{Text="Mix living tree growth stages",Visible=source.generator.StartsWith("Tree",StringComparison.Ordinal)};body.AddChild(stages);
        var habitat=new CheckButton{Text="Generate dry/exposed and humid/sheltered forms",Visible=source.generator.StartsWith("Tree",StringComparison.Ordinal)};body.AddChild(habitat);
        dialog.Canceled+=dialog.QueueFree;
        dialog.Confirmed+=()=>
        {
            int n=(int)count.Value;long s=(long)seed.Value;float v=(float)spread.Value;bool age=stages.Visible&&stages.ButtonPressed,environmental=habitat.Visible&&habitat.ButtonPressed;
            dialog.QueueFree();GenerateVariants(owner,scatter,slot,source,n,s,v,age,environmental);
        };
        dialog.PopupCentered();
    }

    // Reuse the cancellable natural generator worker and run only one variant
    // at a time. Publish on the main thread as a single history transaction.
    private static async void GenerateVariants(Control owner,KiwiEnvironmentScatter scatter,int slot,KiwiModelComponent source,int count,long seed,float variation,bool stages,bool environmental)
    {
        if(!GodotObject.IsInstanceValid(owner)||!owner.IsInsideTree()||owner.GetMeta("kiwi_variant_pool_pending",false).AsBool())return;
        owner.SetMeta("kiwi_variant_pool_pending",true);
        var tree=owner.GetTree();
        var models=new System.Collections.Generic.List<KiwiModelDocument>(count);
        NaturalGenerationJob? job=null;
        bool Live()=>GodotObject.IsInstanceValid(owner)&&owner.IsInsideTree();
        void Status(string text){if(Live())owner.Get("status").As<Label>().Text=text;}
        try
        {
            long signature=scatter.signature();
            using var entry=scatter.palette[slot].AsGodotDictionary();
            long content=KiwiEnvironmentAssets.content_stamp(Get(entry,"source"));
            var plan=NaturalScatterVariants.Plan(source,count,seed,variation,stages,environmental);
            long vertices=0,corners=0;
            for(int i=0;i<plan.Length;i++)
            {
                if(!Live()||scatter.signature()!=signature){Status("Variant generation canceled because scatter rules changed.");return;}
                Status($"Generating natural variant {i+1} / {count}…");
                job=new NaturalGenerationJob();job.start(source.generator,plan[i]);
                while(!job.complete())
                {
                    if(!Live()){job.cancel();job.collect();job=null;return;}
                    await tree.ToSignal(tree,SceneTree.SignalName.ProcessFrame);
                }
                using var data=job.collect();job.Dispose();job=null;
                if(Get(data,"mesh").AsGodotObject() is not KiwiModelMesh mesh)
                {Status(Get(data,"error","Could not generate the variant.").AsString());return;}
                vertices+=mesh.vertices.Length;
                foreach(int[] face in mesh.faces)corners+=face.Length;
                if(vertices>NaturalScatterVariants.MaxVertices||corners>NaturalScatterVariants.MaxCorners)
                {Status("Variant geometry budget exceeded. Reduce detail or variant count.");return;}
                models.Add(NaturalScatterVariants.Build(source,plan[i],mesh,i+1));
            }
            if(!Live()||scatter.signature()!=signature||KiwiEnvironmentAssets.content_stamp(Get(entry,"source"))!=content)
            {Status("The source changed; no variants were installed.");return;}
            string error="The scatter layer is no longer current.";
            Edit(owner,scatter,"Generate natural palette variants",()=>error=NaturalScatterVariants.Append(scatter,slot,models));
            Status(error.Length==0?$"Created {models.Count} editable structural variants.":error);
        }
        catch(Exception error){Status("Variant generation failed: "+error.Message);GD.PushError(error.ToString());}
        finally
        {
            if(job!=null){job.cancel();job.collect();job.Dispose();}
            if(Live())owner.RemoveMeta("kiwi_variant_pool_pending");
        }
    }

    private static void MeshSurfaceControls(Control owner,Resource item,KiwiEnvironmentScatter scatter,Node parent)
    {
        Heading(parent,"Mesh placement snapshot");
        parent.AddChild(new Label{Text=scatter.mesh_surface_faces.Length>0?
            $"{scatter.mesh_surface_name} · {scatter.mesh_surface_faces.Length/3:N0} triangles":
            "Choose a mesh in this environment and capture its surface.",AutowrapMode=TextServer.AutowrapMode.WordSmart});
        parent.AddChild(new Label{Text="The captured surface is embedded in the layer. Re-capture after editing or moving its source. Terrain climate is sampled below the mesh; the region still bounds X/Z.",AutowrapMode=TextServer.AutowrapMode.WordSmart});
        if(Session(owner).Get("document").As<Resource>() is not KiwiEnvironmentDocument document||item is not KiwiModelComponent layer)return;
        var sources=document.components.Where(candidate=>candidate.id!=layer.id&&candidate.mesh!=null&&document.visible_component(candidate)).ToArray();
        var picker=new OptionButton{FitToLongestItem=false};parent.AddChild(picker);
        foreach(var candidate in sources)picker.AddItem(candidate.title);
        if(sources.Length>0)
        {
            picker.Select(0);
            Button(parent,"Capture selected mesh",()=>
            {
                if(picker.Selected<0||picker.Selected>=sources.Length)return;
                var source=sources[picker.Selected];
                var layerPose=document.world_transform(layer);
                if(!layerPose.IsFinite()||Math.Abs(layerPose.Basis.Determinant())<1e-8f)
                {GD.PushWarning("Scatter layer transform is singular.");return;}
                var pose=layerPose.AffineInverse()*document.world_transform(source);
                var faces=ScatterMeshSurface.Capture(source,pose);
                if(faces==null){GD.PushWarning("Could not capture a finite triangle mesh within the surface budget.");return;}
                Edit(owner,scatter,"Capture scatter mesh surface",()=>{scatter.mesh_surface_faces=faces;scatter.mesh_surface_name=source.title;});
            });
        }
        Button(parent,"Clear captured mesh",()=>Edit(owner,scatter,"Clear scatter mesh surface",()=>{scatter.mesh_surface_faces=Array.Empty<Vector3>();scatter.mesh_surface_name="";}));
    }

    private static void EditSpeciesHabitat(Control owner,Resource scatter,int slot,string title)
    {
        using var palette=scatter.Get("palette").AsGodotArray();
        if(slot<0||slot>=palette.Count)return;
        using var entry=palette[slot].AsGodotDictionary();
        var original=entry.GetValueOrDefault("habitat",new Settings()).AsGodotDictionary();
        var settings=original.Duplicate(true);
        var dialog=new ConfirmationDialog {Title="Species habitat · "+title,OkButtonText="Apply"};
        owner.AddChild(dialog);
        var scroll=new ScrollContainer {CustomMinimumSize=new Vector2(440,440),HorizontalScrollMode=ScrollContainer.ScrollMode.Disabled};
        dialog.AddChild(scroll);
        var body=new VBoxContainer {SizeFlagsHorizontal=Control.SizeFlags.ExpandFill};scroll.AddChild(body);
        var enabled=new CheckButton {Text="Use species-specific habitat",ButtonPressed=Get(settings,"enabled",original.Count>0).AsBool()};body.AddChild(enabled);
        body.AddChild(new Label{Text="Within the layer's rules, unsuitable species are excluded and biome weights blend their selection. Missing restricted climate data excludes that species.",AutowrapMode=TextServer.AutowrapMode.WordSmart});
        var inputs=new System.Collections.Generic.Dictionary<string,(SpinBox Low,SpinBox High)>();
        SpinBox Spin(Node parent,float value,float min,float max,float step)
        {
            var input=new SpinBox{MinValue=min,MaxValue=max,Step=step,CustomMinimumSize=new Vector2(95,0)};
            parent.AddChild(input);input.SetValueNoSignal(value);return input;
        }
        foreach(var field in ScatterSpeciesHabitat.Fields)
        {
            var row=new HBoxContainer();body.AddChild(row);
            row.AddChild(new Label{Text=field.Label,SizeFlagsHorizontal=Control.SizeFlags.ExpandFill});
            var range=Get(settings,field.Key,field.Full).AsVector2();
            inputs[field.Key]=(Spin(row,range.X,field.Full.X,field.Full.Y,field.Step),Spin(row,range.Y,field.Full.X,field.Full.Y,field.Step));
        }
        SpinBox Scalar(string key,string label,float fallback,float min,float max,float step)
        {
            var row=new HBoxContainer();body.AddChild(row);row.AddChild(new Label{Text=label,SizeFlagsHorizontal=Control.SizeFlags.ExpandFill});
            return Spin(row,Get(settings,key,fallback).AsSingle(),min,max,step);
        }
        var feather=Scalar("feather","Soft habitat boundary",0,0,1,.01f);
        var growth=Scalar("growth","Moisture/slope growth response",0,0,1,.01f);
        var offset=Scalar("offset","Surface offset / burial (m)",0,-100,100,.05f);
        var alignment=Scalar("alignment","Surface alignment (-1 = layer)",-1,-1,1,.01f);
        Heading(body,"Suitable biomes (none = any)");
        var selected=Get(settings,"biome_ids",Array.Empty<string>()).AsStringArray().ToHashSet(StringComparer.Ordinal);
        var biomeInputs=new System.Collections.Generic.Dictionary<string,CheckBox>(StringComparer.Ordinal);
        var document=Session(owner).Get("document").As<Resource>();
        var terrain=document.Call("terrain",scatter.Get("terrain_id")).As<Resource>();
        var definitions=terrain?.Get("biomes").As<Resource>()?.Get("definitions").AsGodotArray();
        if(definitions!=null)
            foreach(var value in definitions)
            {
                using var data=value.AsGodotDictionary();string id=Get(data,"id","").AsString();
                if(id.Length==0||biomeInputs.ContainsKey(id))continue;
                var box=new CheckBox{Text=Get(data,"name",id).AsString(),ButtonPressed=selected.Contains(id)};
                body.AddChild(box);biomeInputs[id]=box;
            }
        foreach(string id in selected.Where(id=>!biomeInputs.ContainsKey(id)))
        {var box=new CheckBox{Text=id+" (unavailable)",ButtonPressed=true};body.AddChild(box);biomeInputs[id]=box;}
        dialog.Canceled+=dialog.QueueFree;
        dialog.Confirmed+=()=>
        {
            settings["enabled"]=enabled.ButtonPressed;
            foreach(var pair in inputs)
            {
                float a=(float)pair.Value.Low.Value,b=(float)pair.Value.High.Value;
                settings[pair.Key]=new Vector2(Math.Min(a,b),Math.Max(a,b));
            }
            settings["feather"]=feather.Value;settings["growth"]=growth.Value;settings["offset"]=offset.Value;settings["alignment"]=alignment.Value;
            settings["biome_ids"]=biomeInputs.Where(pair=>pair.Value.ButtonPressed).Select(pair=>pair.Key).ToArray();
            Edit(owner,scatter,"Change species habitat",()=>
            {
                using var current=scatter.Get("palette").AsGodotArray();
                if(slot>=current.Count)return;
                using var copy=current[slot].AsGodotDictionary().Duplicate();
                copy["habitat"]=settings;current[slot]=copy;
            });
            dialog.QueueFree();
        };
        dialog.PopupCentered();
    }

    private static void Ecology(Control owner, Resource item, Resource resource, VBoxContainer parent)
    {
        if(resource is not KiwiEnvironmentScatter scatter)return;
        string id=item.Get("id").AsString();
        var document=Session(owner).Get("document").As<Resource>();
        using var settings=document.Get("component_settings").AsGodotDictionary();
        KiwiEnvironmentScatter? Rules(string key)
        {
            if(!settings.TryGetValue(key,out var info))return null;
            using var metadata=info.AsGodotDictionary();
            return Get(metadata,"scatter").AsGodotObject() as KiwiEnvironmentScatter;
        }
        string[]? Dependencies(string key)=>Rules(key)?.Dependencies(false);
        string[] modes={"Avoid nearby","Prefer nearby","Prefer canopy shade","Avoid canopy shade","Root competition","Root facilitation (soil benefit)"};
        var peers=document.Get("components").AsGodotArray().Select(value=>value.As<Resource>())
            .Where(peer=>peer.Get("id").AsString()!=id&&Rules(peer.Get("id").AsString())!=null).ToArray();
        void LayerPicker(string name,string selected,Action<string> write)
        {
            var picker=new OptionButton {Name=name,FitToLongestItem=false};
            picker.AddItem("No linked scatter layer");picker.SetItemMetadata(0,"");picker.Select(0);
            foreach(var peer in peers)
            {
                string candidate=peer.Get("id").AsString();
                // Test adding this edge, including all existing companion edges.
                if(!ScatterDependencyGraph.Valid(id,key=>key==id?
                    scatter.Dependencies(false).Append(candidate).Distinct(StringComparer.Ordinal).ToArray():Dependencies(key)))continue;
                picker.AddItem(peer.Get("title").AsString());
                int index=picker.ItemCount-1;picker.SetItemMetadata(index,candidate);
                if(candidate==selected)picker.Select(index);
            }
            if(selected.Length>0&&picker.Selected==0)
            {picker.AddItem("Unavailable linked layer");picker.SetItemDisabled(picker.ItemCount-1,true);picker.Select(picker.ItemCount-1);}
            parent.AddChild(picker);
            picker.ItemSelected+=index=>write(picker.GetItemMetadata((int)index).AsString());
        }
        Heading(parent,"Nearby vegetation");
        LayerPicker("EcologyScatterLayer",scatter.ecology_layer,next=>Edit(owner,scatter,"Link scatter layers",()=>scatter.ecology_layer=next));
        Choice(parent,modes,scatter.ecology_mode,value=>Edit(owner,scatter,"Change scatter relationship",()=>scatter.ecology_mode=value));
        Number(parent,scatter.UsesCanopy?"Canopy radius (m)":scatter.ecology_mode is 4 or 5?"Root reach (m)":"Radius (m)",
            scatter.ecology_radius,.01,10000,.05,value=>Edit(owner,scatter,"Change scatter relationship radius",()=>scatter.ecology_radius=(float)value));
        if(scatter.UsesCanopy)
            Number(parent,"Canopy center above root (m)",scatter.canopy_height,0,1000,.1,
                value=>Edit(owner,scatter,"Change canopy height",()=>scatter.canopy_height=(float)value));
        Number(parent,"Influence",scatter.ecology_strength,0,1,.01,value=>Edit(owner,scatter,"Change scatter relationship strength",()=>scatter.ecology_strength=(float)value));
        if(scatter.ecology_relations.Count>0)
            parent.AddChild(new Label{Text="Companion influences combine. Root facilitation approximates favorable soil near linked plants.",AutowrapMode=TextServer.AutowrapMode.WordSmart});
        for(int i=0;i<Math.Min(scatter.ecology_relations.Count,KiwiEnvironmentScatter.MaxExtraRelations);i++)
        {
            int slot=i;
            if(scatter.ecology_relations[slot].VariantType!=Variant.Type.Dictionary)continue;
            using var entry=scatter.ecology_relations[slot].AsGodotDictionary();
            var rule=ScatterRelation.From(entry);
            Heading(parent,$"Companion {slot+2}");
            void Set(string field,Variant value)=>Edit(owner,scatter,"Edit companion rule",()=>
            {
                if(slot>=scatter.ecology_relations.Count)return;
                using var changed=scatter.ecology_relations[slot].AsGodotDictionary().Duplicate();
                changed[field]=value;scatter.ecology_relations[slot]=changed;
            });
            LayerPicker("EcologyCompanion"+slot,rule.Layer,next=>Set("layer",next));
            Choice(parent,modes,Math.Clamp(rule.Mode,0,modes.Length-1),next=>Set("mode",next));
            Number(parent,rule.Canopy?"Canopy radius (m)":rule.Roots?"Root reach (m)":"Radius (m)",rule.Radius,.01,10000,.05,next=>Set("radius",(float)next));
            if(rule.Canopy)Number(parent,"Canopy center above root (m)",rule.CanopyHeight,0,1000,.1,next=>Set("height",(float)next));
            Number(parent,"Influence",rule.Strength,0,1,.01,next=>Set("strength",(float)next));
            Button(parent,"Remove companion",()=>Edit(owner,scatter,"Remove companion",()=>
            {if(slot<scatter.ecology_relations.Count)scatter.ecology_relations.RemoveAt(slot);}));
        }
        if(scatter.ecology_relations.Count<KiwiEnvironmentScatter.MaxExtraRelations)
            Button(parent,"Add companion relationship",()=>Edit(owner,scatter,"Add companion relationship",()=>
            {
                if(scatter.ecology_relations.Count<KiwiEnvironmentScatter.MaxExtraRelations)
                    scatter.ecology_relations.Add(new Settings {["layer"]="",["mode"]=0,["radius"]=2f,["strength"]=1f,["height"]=3f});
            }));
    }

    public void instances(Control owner, Resource item, Resource scatter)
    {
        var nodes = owner.Get("canvas").As<Control>().Get("renderer").As<Node3D>().Get("nodes").AsGodotDictionary();
        string itemId = item.Get("id").AsString();
        if(!nodes.TryGetValue(itemId, out var value) || value.As<Node>() is not { } node || !GodotObject.IsInstanceValid(node)) return;
        var result = node.GetMeta("scatter_result",new Settings()).AsGodotDictionary();
        var placements = Get(result,"placements",new Settings()).AsGodotDictionary();
        var parent = Panel(owner);
        string warning = Get(result,"warning","").AsString();
        if(warning.Length>0) parent.AddChild(new Label {Text=warning,AutowrapMode=TextServer.AutowrapMode.WordSmart});
        if(placements.Count==0) return;
        Heading(parent,"Individual instances");
        Button(parent,"Pick / edit in viewport",()=>
        {
            var canvas=owner.Get("canvas").As<Control>();canvas.Set("environment_tool","Pick scatter instance");
            owner.Call("_refresh_context");canvas.GrabFocus();
        });
        var picker = new OptionButton {Name="ScatterInstancePicker", FitToLongestItem=false,TooltipText="Stable candidate identities; up to the first 1000 instances."};
        parent.AddChild(picker);
        var identities=placements.Keys.Take(1000).Select(id=>id.AsString()).ToArray();
        foreach(string id in identities)
        {
            using var placement = placements[id].AsGodotDictionary();
            var pos = placement["transform"].AsTransform3D().Origin;
            picker.AddItem($"{pos.X:F1}, {pos.Y:F1}, {pos.Z:F1} · {id}");
        }
        picker.Select(0);
        string Selected() => identities[picker.Selected];
        var row = new HBoxContainer();
        parent.AddChild(row);
        if(scatter is KiwiEnvironmentScatter native)
            Button(row,"Edit / lock…",() => OpenPickedInstance(owner,itemId,Selected()));
        Button(row,"Remove",()=>Edit(owner,scatter,"Remove scatter instance",()=>
            scatter.Get("overrides").AsGodotDictionary()[Selected()]=new Settings {["deleted"]=true}));
        Button(row,"Make editable",()=>{string id=Selected();owner.Get("status").As<Label>().Text=Session(owner).Call("promote_scatter",itemId,id,placements[id]).AsString();});
        Button(parent,"Reset selected instance",()=>Edit(owner,scatter,"Reset scatter instance",()=>
            scatter.Get("overrides").AsGodotDictionary().Remove(Selected())));
        Button(parent,"Reset instance overrides",()=>Edit(owner,scatter,"Reset scatter overrides",()=>ResetOverrides(owner,scatter)));
    }

    internal static void OpenPickedInstance(Control owner,string layer,string identity)
    {
        var document=Session(owner).Get("document").As<Resource>();
        using var settings=document.Get("component_settings").AsGodotDictionary();
        if(!settings.TryGetValue(layer,out var metadata))return;
        using var data=metadata.AsGodotDictionary();
        if(Get(data,"scatter").AsGodotObject() is not KiwiEnvironmentScatter scatter)return;
        using var nodes=owner.Get("canvas").As<Control>().Get("renderer").As<Node3D>().Get("nodes").AsGodotDictionary();
        if(!nodes.TryGetValue(layer,out var value)||value.As<Node3D>() is not { } node)return;
        if(node.GetMeta("scatter_result_rules_key",-1L).AsInt64()!=scatter.signature())
        {owner.Get("status").As<Label>().Text="Wait for the current scatter preview before editing an instance.";return;}
        using var result=node.GetMeta("scatter_result",new Settings()).AsGodotDictionary();
        using var placements=Get(result,"placements",new Settings()).AsGodotDictionary();
        if(placements.TryGetValue(identity,out var placement))
            EditInstance(owner,scatter,layer,identity,placement.AsGodotDictionary().Duplicate());
    }

    private static void EditInstance(Control owner, KiwiEnvironmentScatter scatter,string layer, string identity, Settings placement)
    {
        var original = placement["transform"].AsTransform3D();
        var dialog = new ConfirmationDialog {Title="Edit and lock scatter instance", OkButtonText="Apply"};
        owner.AddChild(dialog);
        var panel = new VBoxContainer { CustomMinimumSize = new Vector2(350,0) };
        dialog.AddChild(panel);
        panel.AddChild(new Label {Text="Locked poses stay fixed even when the seed or habitat changes.",AutowrapMode=TextServer.AutowrapMode.WordSmart});
        SpinBox[] Fields(string title, Vector3 initial, double min, double max, double step)
        {
            var row = new HBoxContainer(); panel.AddChild(row);
            row.AddChild(new Label {Text=title,SizeFlagsHorizontal=Control.SizeFlags.ExpandFill});
            var fields = new SpinBox[3];
            for(int i=0;i<3;i++)
            {
                var input = new SpinBox {Name=title.Replace(" ","")+i,MinValue=min,MaxValue=max,Step=step,CustomMinimumSize=new Vector2(92,0)};
                input.SetValueNoSignal(initial[i]);row.AddChild(input);fields[i]=input;
            }
            return fields;
        }
        var position = Fields("Position",original.Origin,-1e9,1e9,.01);
        var rotation = Fields("Rotation",original.Basis.GetRotationQuaternion().GetEuler()*180/Mathf.Pi,-360,360,.1);
        var scale = Fields("Scale",original.Basis.Scale,-1000,1000,.001);
        Vector3 Read(SpinBox[] inputs)=>new((float)inputs[0].Value,(float)inputs[1].Value,(float)inputs[2].Value);
        var choice = new OptionButton {Name="ScatterInstanceAsset",FitToLongestItem=false};
        panel.AddChild(choice);
        for(int i=0;i<scatter.palette.Count;i++)
        {
            using var entry=scatter.palette[i].AsGodotDictionary();
            var source=entry["source"];
            string name=source.VariantType is Variant.Type.String or Variant.Type.StringName ? source.AsString().GetFile() : $"Embedded model {i+1}";
            choice.AddItem(name);
        }
        if(choice.ItemCount==0){dialog.QueueFree();return;}
        choice.Select(Math.Clamp(placement["palette"].AsInt32(),0,choice.ItemCount-1));
        var actions=new HBoxContainer();panel.AddChild(actions);
        Button(actions,"Remove instance",()=>
        {
            Edit(owner,scatter,"Remove scatter instance",()=>scatter.overrides[identity]=new Settings{["deleted"]=true,["reserve_slot"]=true});
            dialog.QueueFree();
        });
        Button(actions,"Make editable",()=>
        {
            owner.Get("status").As<Label>().Text=Session(owner).Call("promote_scatter",layer,identity,placement).AsString();
            dialog.QueueFree();
        });
        dialog.Canceled += dialog.QueueFree;
        dialog.Confirmed += () =>
        {
            var sizes=Read(scale);
            var pose=new Transform3D(Basis.FromEuler(Read(rotation)*Mathf.Pi/180)*Basis.FromScale(sizes),Read(position));
            if(!pose.IsFinite() || Math.Abs(pose.Basis.Determinant())<1e-8f || choice.Selected<0)
                owner.Get("status").As<Label>().Text="Choose a finite transform with nonzero scale and an asset.";
            else
                Edit(owner,scatter,"Edit and lock scatter instance",()=>scatter.lock_instance(identity,pose,choice.Selected));
            dialog.QueueFree();
        };
        dialog.PopupCentered();
    }
}
