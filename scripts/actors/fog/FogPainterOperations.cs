using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
public partial class FogPainterOperations:RefCounted
{
    private readonly FogFieldOperations _field=new();
    private readonly ActorAnimationOperations _animation=new();
    private static Control View(Window owner)=>owner.Get("view").As<Control>();private static Resource Field(Window owner)=>owner.Get("field").As<Resource>();private static GodotObject Model(Window owner)=>owner.Get("host").AsGodotObject().Get("model").AsGodotObject();private static Settings Paint(Window owner)=>Field(owner).Call("get_value",new StringName("paint"),new Settings()).AsGodotDictionary();private static void SetPaint(Window owner,Settings values)=>Field(owner).Call("set_value",new StringName("paint"),values);
    public void sync_preview(Window owner)
    {
        if(owner is not FogPainter painter||!owner.IsInsideTree()||owner.IsQueuedForDeletion())return;
        ulong now=Time.GetTicksMsec();if(now<painter.next_preview_check)return;painter.next_preview_check=now+250;
        ShaderMaterial? next=null;string message="";var actor=painter.actor;var host=painter.host;
        if(GodotObject.IsInstanceValid(actor)&&GodotObject.IsInstanceValid(host))
        {
            var model=host!.Get("model").AsGodotObject();
            if(GodotObject.IsInstanceValid(model))foreach(var editor in owner.GetTree().GetNodesInGroup("actor_timeline_editors"))
            {
                if(editor.Get("model").AsGodotObject()!=model||editor.Get("exporting").AsBool())continue;
                var clip=model.Call("clip_for_actor_id",actor!.Get("id")).AsGodotObject() as Resource;
                if(!GodotObject.IsInstanceValid(clip))continue;
                var runtime=editor.Call("_runtime_for_clip",clip!.Get("id")).AsGodotObject() as Node;
                if(GodotObject.IsInstanceValid(runtime)&&runtime!.Get("content").AsGodotObject() is FogVolume fog&&fog.Material is ShaderMaterial material)
                {
                    if(FogPaintPreview.Supports(material))
                    {
                        next=material;
                        if(material.GetShaderParameter("has_simulation").AsBool())message="Showing the editable source. The simulation returns when painting closes.";
                    }
                    else message="Custom fog shaders determine how the painted field is displayed.";
                }
                break;
            }
        }
        if(owner.FindChild("FogPaintPreviewStatus",true,false) is Label status){status.Text=message;status.Visible=message.Length>0;}
        if(next==painter.preview_material)return;
        FogPaintPreview.Release(painter.preview_material);painter.preview_material=next;FogPaintPreview.Acquire(next);
    }
    public void setup(Window owner,Control inspector,Resource actor,Resource field,Resource definition)
    {
        owner.Set("host",inspector);owner.Set("actor",actor);owner.Set("field",field);owner.Set("definition",definition);owner.Title="3D density · slice painter";owner.MinSize=new Vector2I(480,480);owner.CloseRequested+=()=>close(owner);owner.Set("grid_size",FogFieldOperations.PaintResolution(Paint(owner)));foreach(var setting in new[]{("radius","brush_radius",3.0),("strength","brush_strength",.5),("target_density","brush_target",1.0),("spacing","brush_spacing",.25),("falloff","brush_falloff",1.0)})owner.Set(setting.Item1,field.Call("get_value",new StringName(setting.Item2),setting.Item3));owner.Set("paint_mode",field.Call("get_value",new StringName("brush_tool"),0));var column=new VBoxContainer();owner.AddChild(column);column.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);var toolbar=new HFlowContainer();column.AddChild(toolbar);HSlider? radiusSlider=null;var grid=new OptionButton{Name="FogPaintResolution",TooltipText="Editable voxel resolution. Changing it resamples the field and can be undone."};foreach(int resolution in new[]{16,32,64})grid.AddItem(resolution+"³",resolution);toolbar.AddChild(grid);int selectedSize=owner.Get("grid_size").AsInt32();for(int i=0;i<grid.ItemCount;i++)if(grid.GetItemId(i)==selectedSize)grid.Select(i);grid.ItemSelected+=index=>{commit(owner);int resolution=grid.GetItemId((int)index);var resized=FogFieldOperations.ResizePaint(Paint(owner),resolution);Model(owner).Call("edit_object_property",owner.Get("actor"),Field(owner),owner.Get("definition"),new StringName("paint"),resized);owner.Set("grid_size",resolution);refresh(owner);};var clear=new Button{Text="Clear field",TooltipText="Remove all painted density; undo restores it."};toolbar.AddChild(clear);clear.Pressed+=()=>{commit(owner);var empty=new Settings{[FogFieldOperations.PaintResolutionKey]=FogFieldOperations.PaintResolution(Paint(owner))};Model(owner).Call("edit_object_property",owner.Get("actor"),Field(owner),owner.Get("definition"),new StringName("paint"),empty);refresh(owner);};var planes=new OptionButton();toolbar.AddChild(planes);foreach(string name in new[]{"YZ · X depth","XZ · Y depth","XY · Z depth"})planes.AddItem(name);planes.Select(owner.Get("axis").AsInt32());planes.ItemSelected+=value=>{commit(owner);owner.Set("axis",value);refresh(owner);};var tools=new OptionButton();toolbar.AddChild(tools);foreach(string name in new[]{"Add","Subtract","Set","Smooth","Reset"})tools.AddItem(name);tools.Select(Math.Clamp(owner.Get("paint_mode").AsInt32(),0,4));tools.ItemSelected+=value=>{commit(owner);owner.Set("paint_mode",value);};foreach(var row in new[]{("Depth",0.0,1.0,.5,"depth"),("Radius",1.0,16.0,3.0,"radius"),("Strength",0.0,1.0,.5,"strength"),("Target",0.0,1.0,1.0,"target_density"),("Spacing",.05,1.0,.25,"spacing"),("Falloff",0.0,4.0,1.0,"falloff")}){toolbar.AddChild(new Label{Text=row.Item1});var slider=new HSlider{CustomMinimumSize=new Vector2(75,0),MinValue=row.Item2,MaxValue=row.Item3,Step=.01,Value=Math.Clamp(owner.Get(row.Item5).AsDouble(),row.Item2,row.Item3)};toolbar.AddChild(slider);if(row.Item5=="radius")radiusSlider=slider;slider.ValueChanged+=value=>{commit(owner);owner.Set(row.Item5,value);if(row.Item5=="depth")refresh(owner);else if(row.Item5=="radius")View(owner).QueueRedraw();};}foreach(string axisName in new[]{"x","y","z"}){string property="symmetry_"+axisName;owner.Set(property,field.Call("get_value",new StringName(property),false));var toggle=new CheckButton{Text="Mirror "+axisName.ToUpperInvariant(),ButtonPressed=owner.Get(property).AsBool(),TooltipText="Mirror the brush across the "+axisName.ToUpperInvariant()+" axis."};toolbar.AddChild(toggle);toggle.Toggled+=enabled=>{commit(owner);owner.Set(property,enabled);};}var view=new Control{SizeFlagsVertical=Control.SizeFlags.ExpandFill,MouseFilter=Control.MouseFilterEnum.Stop};owner.Set("view",view);column.AddChild(view);view.Draw+=()=>draw(owner);view.GuiInput+=e=>{if(e is InputEventMouseButton wheel&&wheel.Pressed&&wheel.ShiftPressed&&radiusSlider!=null&&(wheel.ButtonIndex==MouseButton.WheelUp||wheel.ButtonIndex==MouseButton.WheelDown)){double direction=wheel.ButtonIndex==MouseButton.WheelUp?1:-1;radiusSlider.Value=Math.Clamp(radiusSlider.Value+direction*Math.Max(.25,radiusSlider.Value*.1),radiusSlider.MinValue,radiusSlider.MaxValue);view.AcceptEvent();return;}input_slice(owner,e);};view.MouseExited+=()=>{owner.Set("cursor",new Vector2(-10000,-10000));owner.Set("last",Vector2.Inf);view.QueueRedraw();};view.Resized+=view.QueueRedraw;var model=Model(owner);var onChanged=Callable.From(()=>{if(!GodotObject.IsInstanceValid(owner)||owner.IsQueuedForDeletion())return;var currentActor=owner.Get("actor").AsGodotObject() as Resource;var currentField=owner.Get("field").AsGodotObject() as Resource;if(!GodotObject.IsInstanceValid(currentActor)||!GodotObject.IsInstanceValid(currentField)||!model.Get("actors").AsGodotArray().Contains(currentActor)||_animation.path_to_object(currentActor!,currentField!).Length==0||currentField!.Call("get_value",new StringName("mode"),0).AsInt32()!=5||currentField.Call("get_value",new StringName("volume"),"").AsString().Length>0){if(owner.Get("painting").AsBool()&&GodotObject.IsInstanceValid(currentField)){SetPaint(owner,owner.Get("before").AsGodotDictionary());owner.Set("painting",false);}owner.QueueFree();return;}if(!owner.Get("painting").AsBool())refresh(owner);});model.Connect("changed",onChanged);owner.TreeExiting+=()=>{if(owner is FogPainter painter){FogPaintPreview.Release(painter.preview_material);painter.preview_material=null;}if(GodotObject.IsInstanceValid(model)&&model.IsConnected("changed",onChanged))model.Disconnect("changed",onChanged);if(owner.Get("painting").AsBool()){var edited=owner.Get("field").AsGodotObject();if(GodotObject.IsInstanceValid(edited)){edited!.Call("set_value",new StringName("paint"),owner.Get("before"));if(GodotObject.IsInstanceValid(model))model.EmitSignal("changed");}owner.Set("painting",false);}};column.AddChild(new Label{Name="FogPaintPreviewStatus",Visible=false,AutowrapMode=TextServer.AutowrapMode.WordSmart,Modulate=new Color("ffce83")});column.AddChild(new Label{Text="Ctrl subtracts · Shift + wheel changes radius · Right click or Esc cancels the stroke.",AutowrapMode=TextServer.AutowrapMode.WordSmart});refresh(owner);
    }
    public Vector3I point(Window owner,int x,int y){int n=owner.Get("grid_size").AsInt32();int z=Math.Clamp(Mathf.RoundToInt(owner.Get("depth").AsSingle()*(n-1)),0,n-1);return owner.Get("axis").AsInt32() switch{0=>new Vector3I(z,x,y),1=>new Vector3I(x,z,y),_=>new Vector3I(x,y,z)};}
    public void refresh(Window owner)
    {
        var voxels=Paint(owner);int n=FogFieldOperations.PaintResolution(voxels);owner.Set("grid_size",n);if(owner.FindChild("FogPaintResolution",true,false) is OptionButton grid)for(int i=0;i<grid.ItemCount;i++)if(grid.GetItemId(i)==n)grid.Select(i);var image=Image.CreateEmpty(n,n,false,Image.Format.Rgba8);for(int y=0;y<n;y++)for(int x=0;x<n;x++){float value=voxels.GetValueOrDefault(point(owner,x,y),0.0).AsSingle();image.SetPixel(x,y,new Color(value*.4f,value*.85f,value,1));}owner.Set("image",image);
        var texture=owner.Get("texture").AsGodotObject() as ImageTexture;
        if(GodotObject.IsInstanceValid(texture)&&texture!.GetWidth()==n&&texture.GetHeight()==n)texture.Update(image);
        else owner.Set("texture",ImageTexture.CreateFromImage(image));
        View(owner).QueueRedraw();
    }
    public void draw(Window owner)
    {
        var view=View(owner);view.DrawTextureRect(owner.Get("texture").As<Texture2D>(),new Rect2(Vector2.Zero,view.Size),false);
        // The slice can be rectangular, so the same voxel radius has a
        // different screen-space radius on each axis.
        var center=owner.Get("cursor").AsVector2();
        var radii=view.Size*(owner.Get("radius").AsSingle()/owner.Get("grid_size").AsInt32());
        if (!new Rect2(Vector2.Zero,view.Size).HasPoint(center)) return;
        int plane=owner.Get("axis").AsInt32();
        bool horizontal=owner.Get(plane==0?"symmetry_y":"symmetry_x").AsBool();
        bool vertical=owner.Get(plane==2?"symmetry_y":"symmetry_z").AsBool();
        var centers=new List<Vector2>{center};
        if(horizontal)centers.Add(new Vector2(view.Size.X-center.X,center.Y));
        if(vertical){int count=centers.Count;for(int i=0;i<count;i++)centers.Add(new Vector2(centers[i].X,view.Size.Y-centers[i].Y));}
        var outline=new Vector2[65];
        foreach(var cursor in centers)
        {
            for(int i=0;i<outline.Length;i++){float angle=Mathf.Tau*i/(outline.Length-1);outline[i]=cursor+new Vector2(Mathf.Cos(angle)*radii.X,Mathf.Sin(angle)*radii.Y);}
            view.DrawPolyline(outline,cursor==center?Colors.White:new Color("80e8cb"),1.5f,true);
        }
    }
    public void input_slice(Window owner,InputEvent e)
    {
        if(e is InputEventMouseMotion motion){owner.Set("cursor",motion.Position);View(owner).QueueRedraw();if(owner.Get("painting").AsBool())dab(owner,motion.Position,motion.CtrlPressed);}
        if(e is InputEventMouseButton button&&button.ButtonIndex==MouseButton.Right&&button.Pressed&&owner.Get("painting").AsBool())
        {cancel(owner);View(owner).AcceptEvent();return;}
        if(e is InputEventMouseButton left&&left.ButtonIndex==MouseButton.Left){if(left.Pressed){owner.Set("before",Paint(owner).Duplicate());owner.Set("painting",true);owner.Set("last",Vector2.Inf);dab(owner,left.Position,left.CtrlPressed);}else commit(owner);}
    }
    public void unhandled_key_input(Window owner,InputEvent e)
    {
        if(e is not InputEventKey key||!key.Pressed||key.Echo)return;
        if(key.Keycode==Key.Escape)
        {
            if(owner.Get("painting").AsBool())cancel(owner);else close(owner);
            owner.SetInputAsHandled();
        }
        else if(e.IsActionPressed("undo")||e.IsActionPressed("redo"))
        {
            if(owner.Get("painting").AsBool())cancel(owner);
            else Model(owner).Call(e.IsActionPressed("redo")?"redo":"undo");
            owner.SetInputAsHandled();
        }
    }
    private void cancel(Window owner){SetPaint(owner,owner.Get("before").AsGodotDictionary());owner.Set("painting",false);owner.Set("last",Vector2.Inf);refresh(owner);Model(owner).EmitSignal("changed");}
    public void dab(Window owner,Vector2 position,bool subtract=false)
    {
        var view=View(owner);int n=owner.Get("grid_size").AsInt32();
        if (view.Size.X <= 0 || view.Size.Y <= 0 || !position.IsFinite()) return;
        // Mouse capture continues delivering motion after the pointer leaves
        // the slice. Do not clamp those positions onto the edge and keep
        // depositing density there; restart spacing when the pointer returns.
        if (!new Rect2(Vector2.Zero,view.Size).HasPoint(position))
        {
            owner.Set("last",Vector2.Inf);
            return;
        }
        var pixel=(position/view.Size*n).Clamp(Vector2.Zero,Vector2.One*(n-1));
        var last=owner.Get("last").AsVector2();double radius=owner.Get("radius").AsDouble();
        double spacing=Math.Clamp(owner.Get("spacing").AsDouble(),.05,1);
        if(last!=Vector2.Inf&&pixel.DistanceTo(last)<Math.Max(.25,radius*spacing))return;
        var from=last.IsFinite()?last:pixel;
        int steps=Math.Clamp((int)Math.Ceiling(from.DistanceTo(pixel)/Math.Max(.25,radius*spacing)),1,128);
        double strength=owner.Get("strength").AsDouble(),falloff=owner.Get("falloff").AsDouble();
        int mode=subtract?1:owner.Get("paint_mode").AsInt32();double target=owner.Get("target_density").AsDouble();
        bool[] symmetry={owner.Get("symmetry_x").AsBool(),owner.Get("symmetry_y").AsBool(),owner.Get("symmetry_z").AsBool()};
        // The original field is already snapshotted once at stroke start.
        // Reuse the working dictionary instead of copying every voxel on each
        // mouse movement; smoothing defers its writes until sampling finishes.
        var voxels=Paint(owner);
        var visited=new HashSet<Vector3I>();
        bool changed=false;
        for(int i=1;i<=steps;i++)
        {
            var sample=from.Lerp(pixel,(float)i/steps);
            var center=point(owner,Math.Clamp((int)sample.X,0,n-1),Math.Clamp((int)sample.Y,0,n-1));
            var centers=new List<Vector3I>{center};
            for(int axis=0;axis<3;axis++)
            {
                if(!symmetry[axis])continue;
                int existing=centers.Count;
                for(int j=0;j<existing;j++){var mirrored=centers[j];mirrored[axis]=n-1-mirrored[axis];centers.Add(mirrored);}
            }
            foreach(var candidate in centers)
                if(visited.Add(candidate)){voxels=_field.paint_dab(voxels,candidate,radius,strength,falloff,mode,true,target);changed|=_field.LastPaintChanged;}
        }
        owner.Set("last",pixel);if(changed){SetPaint(owner,voxels);Model(owner).EmitSignal("changed");refresh(owner);}
    }
    public void commit(Window owner)
    {
        if(!owner.Get("painting").AsBool())return;
        owner.Set("painting",false);
        var after=Paint(owner);var before=owner.Get("before").AsGodotDictionary();
        // Do not create an undo entry for a cancelled or unchanged stroke.
        bool changed=after.Count!=before.Count;
        if(!changed)foreach(var entry in after)
            if(!before.TryGetValue(entry.Key,out var oldValue)||!oldValue.Equals(entry.Value)){changed=true;break;}
        if(!changed)return;
        SetPaint(owner,before);Model(owner).Call("edit_object_property",owner.Get("actor"),Field(owner),owner.Get("definition"),new StringName("paint"),after);
    }
    public void close(Window owner){commit(owner);owner.QueueFree();}
}
