using Godot;
using System;
using System.Linq;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;
public partial class ActorUIGizmoOperations:RefCounted
{
    private const float PreviewTitleHeight = 24;
    private ulong _nextPreviewFrame;
    private readonly ActorDefinitionOperations _definitions = new();
    private static Node? Editor(Control owner)=>owner.Get("editor").AsGodotObject() as Node;
    private static RefCounted Model(Node editor)=>editor.Get("model").As<RefCounted>();
    private static Node3D? Runtime(Node editor,Resource? clip)=>clip!=null?editor.Call("_runtime_for_clip",clip.Get("id")).AsGodotObject() as Node3D:null;
    private static Node2D Anchor(Node runtime)=>runtime.Get("anchor").As<Node2D>();
    private static bool IsUi(Node? node){if(node==null)return false;var script=node.GetScript().As<Script>();while(script!=null){if(script.ResourcePath=="res://scripts/actors/examples/ActorUIRuntime.cs")return true;script=script.GetBaseScript();}return false;}
    public Transform2D display_transform(Control owner)
    {
        var display=owner.Get("display").As<TextureRect>();var editor=Editor(owner);
        var holder=editor?.Get("runtime_holder").AsGodotObject() as Node;
        if(display==null||!GodotObject.IsInstanceValid(editor)||!GodotObject.IsInstanceValid(holder))return Transform2D.Identity;
        var size=holder!.GetViewport().GetVisibleRect().Size;
        if(!size.IsFinite()||size.X<=0||size.Y<=0||!display.Size.IsFinite()||display.Size.X<=0||display.Size.Y<=0)
            return Transform2D.Identity;
        float ratio=Math.Min(display.Size.X/size.X,display.Size.Y/size.Y);
        return new Transform2D(0,new Vector2(ratio,ratio),0,(display.Size-size*ratio)/2);
    }
    public Vector2 scene_point(Control owner,Vector2 point)=>display_transform(owner).AffineInverse()*point;
    public Node3D? selected_runtime(Control owner){var editor=Editor(owner);if(!GodotObject.IsInstanceValid(editor))return null;var runtime=Runtime(editor!,Model(editor!).Call("selected_clip").As<Resource>());return IsUi(runtime)?runtime:null;}
    public Vector2[] corners(Control owner,Node3D runtime){var rect=runtime.Call("bounds").AsRect2();var transform=display_transform(owner)*Anchor(runtime).Transform;return new[]{transform*rect.Position,transform*new Vector2(rect.End.X,rect.Position.Y),transform*rect.End,transform*new Vector2(rect.Position.X,rect.End.Y)};}
    public Settings handle_points(Control owner,Node3D runtime){var points=corners(owner,runtime);var origin=display_transform(owner)*Anchor(runtime).Position;var top=(points[0]+points[1])/2;return new Settings{["rotation"]=top+(top-origin).Normalized()*30,["scale"]=points[2]+(points[2]-origin).Normalized()*28,["edges"]=new Godot.Collections.Array<Vector2>{(points[0]+points[3])/2,(points[1]+points[2])/2,(points[0]+points[1])/2,(points[2]+points[3])/2}};}
    public void ready(Control owner)
    {
        owner.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);owner.ClipContents=true;owner.MouseFilter=Control.MouseFilterEnum.Pass;owner.FocusMode=Control.FocusModeEnum.All;var editor=Editor(owner)!;var batch=owner.Get("batch").As<RefCounted>();batch.Set("model",editor.Get("model"));batch.Set("registry",editor.Get("registry"));var spatial=owner.Get("spatial").As<Node>();spatial.Set("editor",editor);spatial.Set("gizmo",owner);owner.AddChild(spatial);var preview=new SubViewport{Name="SelectedCameraPreview",Size=new Vector2I(640,360),RenderTargetUpdateMode=SubViewport.UpdateMode.Disabled,World3D=editor.Get("runtime_holder").As<Node>().GetViewport().FindWorld3D()};owner.Set("camera_preview",preview);owner.AddChild(preview);var lens=new Camera3D{CullMask=1};owner.Set("preview_lens",lens);preview.AddChild(lens);lens.MakeCurrent();var layer=new CanvasLayer{Layer=100};preview.AddChild(layer);var overlay=new ColorRect{Color=Colors.White,MouseFilter=Control.MouseFilterEnum.Ignore};owner.Set("preview_shader_overlay",overlay);layer.AddChild(overlay);overlay.SetAnchorsAndOffsetsPreset(Control.LayoutPreset.FullRect);overlay.Hide();
    }
    private static readonly string[] PreviewLensProperties =
        ["projection", "fov", "size", "near", "far", "keep_aspect", "frustum_offset", "h_offset", "v_offset", "attributes", "compositor"];
    private static readonly string[] PreviewViewportProperties =
        ["use_hdr_2d", "msaa_3d", "screen_space_aa", "use_taa", "transparent_bg", "positional_shadow_atlas_size", "positional_shadow_atlas_16_bits"];

    private static Vector2I PreviewSize(Control owner, Vector2I dimensions)
    {
        int width = Math.Max(1, dimensions.X), height = Math.Max(1, dimensions.Y);
        double availableWidth = Math.Max(1, Math.Min(220, owner.Size.X - 24));
        double availableHeight = Math.Max(1, Math.Min(160, owner.Size.Y - 24 - PreviewTitleHeight));
        // The card is small; render up to twice its displayed dimensions for
        // high-density displays without allocating a full-size scene target.
        double scale = Math.Min(1, Math.Min(availableWidth * 2 / width, availableHeight * 2 / height));
        return new Vector2I(Math.Max(1, (int)Math.Round(width * scale)), Math.Max(1, (int)Math.Round(height * scale)));
    }

    public void process(Control owner)
    {
        var editor = Editor(owner);
        var preview = owner.Get("camera_preview").As<SubViewport>();
        if (!owner.IsVisibleInTree() || !GodotObject.IsInstanceValid(editor) || editor!.Get("exporting").AsBool())
        {
            // The source-only fog preview is an editor aid and must never
            // leak into a captured or exported scene frame.
            owner.Get("spatial").As<Node>().Get("fog_paint").AsGodotObject().Call("clear_preview");
            if (owner.Get("preview_active").AsBool())
            {
                owner.Set("preview_active", false);
                owner.Set("preview_dragging", false);
                preview.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
                var displayOverlay = owner.Get("preview_shader_overlay").As<ColorRect>();
                displayOverlay.Hide();
                displayOverlay.Material = null;
                sync_preview_2d(owner);
                owner.QueueRedraw();
            }
            _nextPreviewFrame = 0;
            return;
        }
        bool wasActive = owner.Get("preview_active").AsBool();
        owner.Get("spatial").As<Node>().Call("sync");owner.Set("preview_active",false);Material? material=null;var holder=editor.Get("runtime_holder").AsGodotObject() as Node;if(GodotObject.IsInstanceValid(editor)&&GodotObject.IsInstanceValid(holder)){var model=Model(editor!);var actor=model.Call("selected_actor").As<Resource>();if(actor!=null&&actor.Get("type_id").AsString()=="camera_3d"){var runtime=Runtime(editor!,model.Call("clip_for_actor_id",actor.Get("id")).As<Resource>());if(runtime!=null&&runtime.Get("active").AsBool()&&runtime.Get("content").AsGodotObject() is Camera3D source){var viewport=holder!.GetViewport();var world=viewport.FindWorld3D();if(preview.World3D!=world)preview.World3D=world;var lens=owner.Get("preview_lens").As<Camera3D>();lens.GlobalTransform=source.GlobalTransform;foreach(string key in PreviewLensProperties){var value=source.Get(key);if(!lens.Get(key).Equals(value))lens.Set(key,value);}lens.CullMask=source.CullMask & ~2u;lens.Environment=source.Environment??world.Environment;var dimensions=viewport.Get("size").AsVector2I();var size=PreviewSize(owner,dimensions);if(preview.Size!=size)preview.Size=size;foreach(string key in PreviewViewportProperties){var value=viewport.Get(key);if(!preview.Get(key).Equals(value))preview.Set(key,value);}material=runtime.Get("camera_shader_material").As<ShaderMaterial>();owner.Set("preview_active",true);}}}
        if (!owner.Get("preview_active").AsBool()) owner.Set("preview_dragging", false);
        bool active = owner.Get("preview_active").AsBool();
        var overlay=owner.Get("preview_shader_overlay").As<ColorRect>();overlay.Material=material;overlay.Visible=active&&material!=null;
        if (!active)
        {
            _nextPreviewFrame = 0;
            preview.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
            if (wasActive) sync_preview_2d(owner);
        }
        else
        {
            ulong now = Time.GetTicksMsec();
            if (!wasActive || now >= _nextPreviewFrame)
            {
                sync_preview_2d(owner);
                preview.RenderTargetUpdateMode = SubViewport.UpdateMode.Once;
                _nextPreviewFrame = now + 33;
            }
        }
        owner.QueueRedraw();
    }
    public void sync_preview_2d(Control owner)
    {
        using var clones = owner.Get("preview_clones").AsGodotDictionary();
        bool active = owner.Get("preview_active").AsBool();
        if (!active && clones.Count == 0) return;
        using var live = new Settings();
        if (active && Editor(owner) is ActorTimelineEditor editor)
        {
            var preview = owner.Get("camera_preview").As<SubViewport>();
            var dimensions = editor.runtime_holder!.GetViewport().GetVisibleRect().Size;
            var ratio = (Vector2)preview.Size / dimensions.Max(Vector2.One);
            foreach (var clip in editor.model.clips)
            {
                if (editor._runtime_for_clip(clip.id) is not ActorUIRuntime { active: true, actor: { } actor } original)
                    continue;

                var mirror = clones.TryGetValue(clip.id, out var value) ? value.AsGodotObject() as ActorUIRuntime : null;
                if (GodotObject.IsInstanceValid(mirror) &&
                    (mirror!.actor != actor || mirror.GetMeta("kiwi_preview_type", "").AsString() != actor.type_id.ToString()))
                {
                    if (mirror.canvas_layer is { } oldLayer) oldLayer.Visible = false;
                    mirror.QueueFree();
                    clones.Remove(clip.id);
                    mirror = null;
                }
                if (!GodotObject.IsInstanceValid(mirror))
                {
                    var created = editor.registry.get_definition(actor.type_id)?.create_runtime(actor);
                    if (created is not ActorUIRuntime ui)
                    {
                        created?.QueueFree();
                        continue;
                    }
                    mirror = ui;
                    mirror.SetMeta("kiwi_preview_type", actor.type_id.ToString());
                    preview.AddChild(mirror);
                    clones[clip.id] = mirror;
                }

                live[clip.id] = true;
                // Video previews can share the already decoded frame with the
                // scene runtime instead of starting duplicate preview work.
                mirror!.SetMeta("kiwi_preview_source", original);
                mirror!.evaluate_clip(clip, editor.canvas!.playhead);
                mirror.ParticleEmitters?.Seek(clip.local_time(editor.canvas.playhead), editor.playing);
                var layerTransform = original.canvas_layer?.Transform ?? Transform2D.Identity;
                mirror.anchor.Transform = Transform2D.Identity.Scaled(ratio) * layerTransform * original.anchor.Transform;
                mirror.anchor.Visible = original.anchor.Visible;
                if (mirror.canvas_layer is { } mirrorLayer && original.canvas_layer is { } sourceLayer)
                {
                    mirrorLayer.Visible = sourceLayer.Visible;
                    mirrorLayer.Layer = sourceLayer.Layer;
                }
            }
        }

        foreach (var id in clones.Keys.ToArray())
        {
            if (live.ContainsKey(id)) continue;
            if (clones[id].AsGodotObject() is Node old && GodotObject.IsInstanceValid(old))
            {
                if (old is ActorUIRuntime { canvas_layer: { } layer }) layer.Visible = false;
                old.QueueFree();
            }
            clones.Remove(id);
        }
    }

    public Rect2 preview_rect(Control owner)
    {
        const float margin = 12;
        float widthLimit = Math.Min(220, owner.Size.X - 2 * margin);
        float heightLimit = Math.Min(160, owner.Size.Y - 2 * margin - PreviewTitleHeight);
        if (widthLimit < 1 || heightLimit < 1)
            return new Rect2();

        var preview = owner.Get("camera_preview").As<SubViewport>();
        float aspect = (float)preview.Size.X / Math.Max(1, preview.Size.Y);
        float width = Math.Min(widthLimit, heightLimit * aspect);
        var size = new Vector2(width, PreviewTitleHeight + width / aspect);
        var position = owner.Get("preview_user_moved").AsBool()
            ? owner.Get("preview_position").AsVector2()
            : new Vector2(margin, owner.Size.Y - size.Y - margin);
        position = position.Clamp(Vector2.One * margin, (owner.Size - size - Vector2.One * margin).Max(Vector2.One * margin));
        owner.Set("preview_position", position);
        return new Rect2(position, size);
    }
    public void draw(Control owner)
    {
        var editor=Editor(owner);if(!GodotObject.IsInstanceValid(editor)||editor!.Get("exporting").AsBool())return;owner.Get("spatial").As<Node>().Call("draw");var model=Model(editor);var primary=model.Call("selected_actor").As<Resource>();foreach(var value in model.Call("selected_actors").AsGodotArray()){var actor=value.As<Resource>();if(actor==primary)continue;var runtime=Runtime(editor,model.Call("clip_for_actor_id",actor.Get("id")).As<Resource>());if(!IsUi(runtime)||!runtime!.Get("active").AsBool())continue;var outline=corners(owner,runtime);owner.DrawPolyline(outline.Append(outline[0]).ToArray(),new Color("7ebadf"),2,true);}if(primary!=null&&owner.Get("preview_active").AsBool()){var card=preview_rect(owner);if(card.HasArea()){owner.DrawRect(card.Grow(2),new Color("0b1720"));owner.DrawRect(new Rect2(card.Position,new Vector2(card.Size.X,PreviewTitleHeight)),new Color("1c3944"));owner.DrawString(ThemeDB.FallbackFont,card.Position+new Vector2(9,17),"CAMERA  ·  "+primary.Get("display_name").AsString(),HorizontalAlignment.Left,card.Size.X-16,12,new Color("b5f1e8"));owner.DrawTextureRect(owner.Get("camera_preview").As<SubViewport>().GetTexture(),new Rect2(card.Position+new Vector2(0,PreviewTitleHeight),new Vector2(card.Size.X,card.Size.Y-PreviewTitleHeight)),false);owner.DrawRect(card.Grow(2),new Color("70d7f2"),false,1);}}var selected=selected_runtime(owner);if(selected==null||!selected.Get("active").AsBool())return;var points=corners(owner,selected);var handles=handle_points(owner,selected);var rotation=handles["rotation"].AsVector2();var scale=handles["scale"].AsVector2();var blue=new Color("80bdff");owner.DrawLine((points[0]+points[1])/2,rotation,blue,2);owner.DrawCircle(rotation,8,new Color("152a40"));owner.DrawArc(rotation,8,0,Mathf.Tau,32,blue,3,true);owner.DrawLine(points[2],scale,blue,2);owner.DrawCircle(scale,9,new Color("152a40"));owner.DrawArc(scale,9,0,Mathf.Tau,32,new Color("bfa4ed"),3,true);owner.DrawLine(scale-new Vector2(4,4),scale+new Vector2(4,4),new Color("bfa4ed"),2);foreach(var point in points.Concat(handles["edges"].AsGodotArray().Select(value=>value.AsVector2()))){var rect=new Rect2(point-new Vector2(6,6),new Vector2(12,12));owner.DrawRect(rect,new Color("152a40"));owner.DrawRect(rect,blue,false,2);}owner.DrawPolyline(points.Append(points[0]).ToArray(),blue,3,true);
    }
}
