using Godot;
using System;
using System.Linq;

public partial class EnvironmentWorkspaceOperations
{
    private static readonly string[] BrushTools={"Raise","Lower","Smooth","Flatten","Level to height","Terrace","Noise","Ridge","Valley","Pinch / sharpen","Relax","Erode brush","Stamp","Smooth shoreline"};
    public void refresh_context(Control owner)
    {
        var parent=owner.Get("_context").As<HBoxContainer>();Clear(parent);var canvas=owner.Get("canvas").As<Control>();string tool=canvas.Get("environment_tool").AsString();
        if(ScatterDensityField.IsMode(tool)||BrushTools.Contains(tool)||new[]{"Paint material","Paint biome","Erase biome","Paint cave biome","Erase cave biome","Paint scatter","Erase scatter"}.Contains(tool))
        {
            parent.AddChild(new Label {Text=tool});foreach(var spec in new[]{("Radius","brush_radius",.05,1000.0,.05),("Strength","brush_strength",.001,(ScatterDensityField.IsMode(tool)||tool is "Paint material" or "Paint cave biome" or "Erase cave biome")?1.0:10.0,.01),("Falloff","brush_falloff",.01,8.0,.01),("Spacing","brush_spacing",.05,1.0,.05)})Number(parent,spec.Item1,canvas.Get(spec.Item2).AsDouble(),spec.Item3,spec.Item4,spec.Item5,value=>canvas.Set(spec.Item2,value));
            if(ScatterDensityField.IsMode(tool))
            {
                var species=new OptionButton{FitToLongestItem=false,TooltipText="Limit density painting to a specific palette entry."};
                parent.AddChild(species);species.AddItem("All species");
                var selected=Session(owner).Call("primary").As<Resource>();
                using var components=Document(Session(owner)).Get("component_settings").AsGodotDictionary();
                using var densitySettings=selected==null?new Godot.Collections.Dictionary():Get(components,selected.Get("id").AsString(),new Godot.Collections.Dictionary()).AsGodotDictionary();
                if(Get(densitySettings,"scatter").AsGodotObject() is KiwiEnvironmentScatter scatter)
                    for(int i=0;i<scatter.palette.Count;i++)
                    {
                        using var row=scatter.palette[i].AsGodotDictionary();var source=row.GetValueOrDefault("source");
                        string name=source.VariantType==Variant.Type.String?source.AsString().GetFile():$"Model {i+1}";
                        species.AddItem(name.Length>0?name:$"Species {i+1}");
                    }
                species.Select(Math.Clamp(canvas.Get("scatter_density_species").AsInt32()+1,0,species.ItemCount-1));
                canvas.Set("scatter_density_species",species.Selected-1);
                species.ItemSelected+=index=>canvas.Set("scatter_density_species",(int)index-1);
                if(tool=="Set density")Number(parent,"Target",canvas.Get("scatter_density_target").AsDouble(),0,1,.01,value=>canvas.Set("scatter_density_target",value));
            }
            if(tool=="Paint material")
            {
                var selectedTerrain=Session(owner).Call("primary").As<Resource>();
                var terrain=selectedTerrain==null?null:_documents.terrain(Document(Session(owner)),selectedTerrain.Get("id").AsString()) as KiwiEnvironmentTerrain;
                var layerChoice=new OptionButton {FitToLongestItem=false,TooltipText="Select an independent authored material mask."};parent.AddChild(layerChoice);
                layerChoice.AddItem("Ground / legacy paint");layerChoice.SetItemMetadata(0,"");
                if(terrain!=null)foreach(var entry in terrain.paint_layers)
                {
                    using var layer=entry.AsGodotDictionary();string layerId=Get(layer,"id","").AsString();
                    layerChoice.AddItem(Get(layer,"name","Material").AsString());layerChoice.SetItemMetadata(layerChoice.ItemCount-1,layerId);
                    if(layerId==canvas.Get("material_brush_layer").AsString())layerChoice.Select(layerChoice.ItemCount-1);
                }
                if(layerChoice.Selected==0)canvas.Set("material_brush_layer","");
                layerChoice.ItemSelected+=index=>{canvas.Set("material_brush_layer",layerChoice.GetItemMetadata((int)index));refresh_context(owner);};
                var mode=new OptionButton {FitToLongestItem=false,TooltipText="Ctrl temporarily erases; Ctrl in erase mode paints."};parent.AddChild(mode);
                foreach(string label in new[]{"Paint","Erase","Blend weight","Smooth weights","Replace opposite material","Fill brush region"})mode.AddItem(label);
                mode.Select(Math.Clamp(canvas.Get("material_brush_mode").AsInt32(),0,5));
                mode.ItemSelected+=index=>{canvas.Set("material_brush_mode",(int)index);refresh_context(owner);};
                int selected=mode.Selected;
                if(selected is 2 or 5)Number(parent,"Weight",canvas.Get("material_brush_weight").AsDouble(),0,1,.01,value=>canvas.Set("material_brush_weight",value));
                if(selected==4)
                {
                    var target=new OptionButton {FitToLongestItem=false};parent.AddChild(target);
                    target.AddItem("Replace with underlying materials");target.AddItem("Replace with selected material");
                    target.Select(canvas.Get("material_brush_weight").AsDouble()>=.5?1:0);
                    target.ItemSelected+=index=>canvas.Set("material_brush_weight",(double)index);
                }
            }
            if(tool is "Paint biome" or "Erase biome" or "Paint cave biome" or "Erase cave biome")
            {
                var editor=canvas.Get("biome_tool").As<RefCounted>();var info=editor.Call("target").AsGodotDictionary();if(info.Count>0){var chooser=new OptionButton {FitToLongestItem=false};parent.AddChild(chooser);var biomes=info["terrain"].As<Resource>().Get("biomes").As<Resource>();foreach(var entry in biomes.Get("definitions").AsGodotArray()){var definition=entry.AsGodotDictionary();if(!Get(definition,"enabled",true).AsBool()||Get(definition,"domain","surface").AsString()!=(tool is "Paint cave biome" or "Erase cave biome"?"cave":"surface"))continue;string id=definition["id"].AsString();chooser.AddItem(Get(definition,"name","Biome").AsString());chooser.SetItemMetadata(chooser.ItemCount-1,id);if(id==editor.Get("biome_id").AsString())chooser.Select(chooser.ItemCount-1);}chooser.ItemSelected+=index=>{editor.Set("biome_id",chooser.GetItemMetadata((int)index).AsString());canvas.Call("request_sync");};}
            }
            if(tool is "Paint cave biome" or "Erase cave biome")parent.AddChild(new Label {Text="3D sphere · apply on release · Ctrl reverses stroke"});
            if(tool=="Level to height")Number(parent,"Height",canvas.Get("brush_target_height").AsDouble(),-10000,10000,.1,value=>canvas.Set("brush_target_height",value));if(tool=="Terrace")Number(parent,"Step",canvas.Get("brush_terrace_step").AsDouble(),.01,1000,.1,value=>canvas.Set("brush_terrace_step",value));
            if(tool=="Smooth shoreline")Number(parent,"Shore width (m)",canvas.Get("brush_shore_width").AsDouble(),.05,1000,.1,value=>canvas.Set("brush_shore_width",value));
            var settings=new MenuButton {Text="Brush ▾"};parent.AddChild(settings);var popup=settings.GetPopup();string[] keys={"brush_square","brush_symmetry_x","brush_symmetry_z"};string[] labels={"Square brush","Mirror X","Mirror Z"};for(int index=0;index<3;index++){popup.AddCheckItem(labels[index]);popup.SetItemChecked(index,canvas.Get(keys[index]).AsBool());}popup.HideOnCheckableItemSelection=false;popup.IdPressed+=index=>{string key=keys[index];bool value=!canvas.Get(key).AsBool();canvas.Set(key,value);popup.SetItemChecked((int)index,value);};if(tool=="Stamp"){string path=canvas.Get("stamp_path").AsString();Button(parent,path.Length==0?"Choose stamp…":path.GetFile(),()=>owner.Call("_choose_stamp"));}
        }
        else if(tool is "Cave dig" or "Cave fill" or "Cave smooth")
        {parent.AddChild(new Label {Text=tool});Number(parent,"Radius",canvas.Get("brush_radius").AsDouble(),.1,100,.1,value=>canvas.Set("brush_radius",value));var editor=canvas.Get("cave_tool").As<RefCounted>();Number(parent,"Strength",editor.Get("strength").AsDouble(),.05,1,.05,value=>editor.Set("strength",value));}
        else if(tool is "Cave path" or "Water paths")parent.AddChild(new Label {Text="Drag a point · Shift-click inserts · Right-click removes · Esc cancels"});
        else if(tool=="Pick scatter instance")parent.AddChild(new Label{Text="Click visible scatter geometry to edit or lock an instance · Esc cancels"});
        else if(tool=="Place"){string asset=canvas.Get("placement_asset").AsString();Button(parent,asset.Length>0?asset.GetFile():"Choose a model…",()=>owner.Call("choose_asset"));}
        parent.Visible=parent.GetChildCount()>0;
    }
}
