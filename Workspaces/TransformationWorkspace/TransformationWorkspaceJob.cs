using Godot;
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Settings=Godot.Collections.Dictionary;

public partial class TransformationWorkspaceJob : Node
{
    [Signal] public delegate void completedEventHandler();
    [Signal] public delegate void save_completedEventHandler(int error);
    public bool finished {get;private set;}
    public int result=(int)Error.Ok;
    public Image? detach_mask;
    private void Done(){if(finished)return;finished=true;if(GodotObject.IsInstanceValid(this)){EmitSignal(SignalName.save_completed,result);EmitSignal(SignalName.completed);}}
    public override void _ExitTree()=>Done();
    private static bool Current(Control owner,RefCounted session)=>GodotObject.IsInstanceValid(owner)&&owner.IsInsideTree()&&!owner.IsQueuedForDeletion()&&owner.Get("session").As<RefCounted>()==session;
    private static bool SameSelection(RefCounted session, string[] ids)
    {
        var selected = session.Get("selected").AsGodotArray();
        if (selected.Count != ids.Length) return false;
        var remaining = new HashSet<string>(ids, StringComparer.Ordinal);
        if (remaining.Count != ids.Length) return false;
        foreach (var value in selected) if (!remaining.Remove(value.AsString())) return false;
        return remaining.Count == 0;
    }
    private static void Status(Control owner,string message)=>owner.Get("status").As<Label>().Text=message;
    public void start(Control owner,string kind,string path){_ = Run(owner,kind,path);}
    private async Task<Variant> Pick(Variant selection)
    {
        if (selection.VariantType != Variant.Type.Signal) return selection;
        var signal = selection.AsSignal();
        var values = await ToSignal(signal.Owner, signal.Name);
        return values.Length > 0 ? values[0] : default;
    }
    private async Task Run(Control owner,string kind,string path)
    {
        var session=owner.Get("session").As<RefCounted>();Node? capture=null;try
        {
            using var operations=new TransformationWorkspaceOperations();using var resources=new TransformationResourceOperations();
            if(kind=="tool")
            {
                operations.finish_pending(owner);operations.edit_mode(owner);var canvas=owner.Get("canvas").As<KiwiTransformationCanvas>();
                canvas.Set("tool",path);canvas.Set("paint_new_layer",false);owner.Set("_ui_pending",true);canvas.GrabFocus();
                if(path=="pixel_select")
                {
                    canvas.pixel_source=null;
                    operations.sync_edit_document(owner);
                    var component=session.Call("primary").As<Resource>();
                    var editDocument=canvas.Get("document").As<KiwiImageDocument>();
                    if(component==null||component.Get("locked").AsBool()||editDocument==null)
                    {Status(owner,"Select an unlocked component to select its pixels.");return;}
                    string id=component.Get("id").AsString();
                    string stateId=session.Call("active_state",component).As<Resource>()?.Get("id").AsString()??"";
                    var layer=editDocument.Call("layer_for_id",id).As<KiwiImageLayer>();
                    if(layer==null){Status(owner,"The selected component is unavailable.");return;}
                    long revision=session.Get("revision").AsInt64();
                    var isolated=new KiwiImageDocument {canvas_size=editDocument.canvas_size};
                    foreach(var template in editDocument.live_materials)isolated.live_materials.Add(template);
                    var copy=layer.copy_layer();copy.parent_id="";copy.blend=0;isolated.layers.Add(copy);
                    var renderer=new KiwiImageRenderer();capture=renderer;owner.AddChild(renderer);renderer.sync(isolated);
                    var bitmap=await renderer.ReadFlattened();
                    if(!Current(owner,session)||session.Get("revision").AsInt64()!=revision||canvas.tool!="pixel_select"||
                        session.Call("primary").As<Resource>()?.Get("id").AsString()!=id||
                        session.Call("active_state",component).As<Resource>()?.Get("id").AsString()!=stateId||bitmap==null)
                    {bitmap?.Dispose();return;}
                    bitmap.Convert(Image.Format.Rgba8);canvas.pixel_source=bitmap;
                    var area=copy.local_transform()*new Rect2(Vector2.Zero,copy.dimensions);
                    canvas.pixel_domain=new Rect2I((Vector2I)area.Position.Floor(),(Vector2I)area.Size.Ceil())
                        .Intersection(new Rect2I(Vector2I.Zero,editDocument.canvas_size));
                }
                return;
            }
            if(kind=="detach")
            {
                if (DisplayServer.GetName() == "headless" || detach_mask == null)
                { Status(owner, "A graphics display is required to capture the in-between drawing."); return; }
                long revision = session.Get("revision").AsInt64();
                double at = session.Get("playhead").AsDouble();
                string id = path;
                string stateId = session.Call("active_state", default(Variant)).As<Resource>()?.Get("id").AsString() ?? "";
                if (!double.IsFinite(at) || stateId.Length == 0)
                { Status(owner, "The selected state or playhead is unavailable."); return; }
                var capturedDocument = session.Get("document").As<Resource>();
                using var snapshot = new KiwiTransformationSession();
                var document = resources.snapshot(capturedDocument);
                snapshot.Set("document", document);
                foreach (var raw in document.Get("components").AsGodotArray())
                {
                    var component = raw.As<Resource>();
                    component.Set("visible", component.Get("visible").AsBool() && component.Get("id").AsString() == id);
                }
                var render = new KiwiTransformationRenderer(); capture = render; owner.AddChild(render);
                Status(owner, "Preparing the selected drawing at the playhead…");
                ulong began = Time.GetTicksMsec(); bool ready = false;
                while (Time.GetTicksMsec() - began < 15000)
                {
                    render.sync(snapshot, at);
                    await ToSignal(owner.GetTree(), SceneTree.SignalName.ProcessFrame);
                    if (!Current(owner, session)) return;
                    var cache = render.cache;
                    if (cache.worker == null && cache.requests.Count == 0 && !render.HasPendingLiveArtwork)
                    {
                        render.sync(snapshot, at);
                        if (cache.worker == null && cache.requests.Count == 0 && !render.HasPendingLiveArtwork)
                        { ready = true; break; }
                    }
                }
                if (!ready) { Status(owner, "Split preparation timed out; the original drawing is unchanged."); return; }
                if (render.LiveArtworkError.Length > 0)
                { Status(owner, render.LiveArtworkError + " Split canceled; the original drawing is unchanged."); return; }
                using var projected = TransformationSplitProjection.ProjectView(render, id, detach_mask);
                if (projected == null) { Status(owner, "The selection could not be mapped safely. Simplify extreme folds or use a smaller canvas."); return; }
                using var renderer = new TransformationRendererOperations();
                var flattened = renderer.flatten(render);
                if (!flattened.finished) await ToSignal(flattened, "completed");
                using var image = flattened.result;
                if (!Current(owner, session)) return;
                double currentTime = session.Get("playhead").AsDouble();
                if (revision != session.Get("revision").AsInt64() || capturedDocument != session.Get("document").As<Resource>() ||
                    !double.IsFinite(currentTime) || Math.Abs(at - currentTime) > .000001 ||
                    session.Call("primary").As<Resource>()?.Get("id").AsString() != id ||
                    session.Call("active_state", default(Variant)).As<Resource>()?.Get("id").AsString() != stateId ||
                    session.Get("pending").AsGodotDictionary().Count != 0 || owner.Get("_gesture").AsBool() || owner.Get("_number_drag").AsBool())
                { Status(owner, "Split canceled because the document, selection, or playhead changed."); return; }
                if (image == null) { Status(owner, "The in-between drawing could not be captured."); return; }
                using var events = new TransformationComponentEvents();
                string message = events.DetachSampled(session, id, at, detach_mask, projected, image);
                if (message.Length > 0) Status(owner, message);
                else { operations.seek(owner, at); Status(owner, "Region detached at the playhead. Earlier animation remains unchanged."); }
                return;
            }
            if(kind=="merge")
            {
                operations.finish_pending(owner);var chosen=session.Get("selected").AsGodotArray();if(chosen.Count<2){Status(owner,"Choose at least two adjacent components to merge at the playhead.");return;}long revision=session.Get("revision").AsInt64();double at=session.Get("playhead").AsDouble();var ids=new string[chosen.Count];for(int index=0;index<ids.Length;index++)ids[index]=chosen[index].AsString();using var snapshot=new KiwiTransformationSession();var mergeDocument=session.Get("document").As<Resource>();var document=resources.snapshot(mergeDocument);snapshot.Set("document",document);foreach(var raw in document.Get("components").AsGodotArray()){var item=raw.As<Resource>();item.Set("visible",item.Get("visible").AsBool()&&Array.IndexOf(ids,item.Get("id").AsString())>=0);}capture=new KiwiTransformationRenderer();owner.AddChild(capture);capture.Call("sync",snapshot,at,new Settings());Status(owner,"Preparing the selected components for a non-destructive mergeâ€¦");ulong began=Time.GetTicksMsec();bool ready=false;while(Time.GetTicksMsec()-began<15000){await ToSignal(owner.GetTree(),SceneTree.SignalName.ProcessFrame);if(!Current(owner,session))return;capture.Call("sync",snapshot,at,new Settings());var cache=capture.Get("cache").AsGodotObject();ready=cache.Get("worker").AsGodotObject()==null&&cache.Get("requests").AsGodotArray().Count==0&&!(capture is KiwiTransformationRenderer liveCapture&&liveCapture.HasPendingLiveArtwork);if(ready){capture.Call("sync",snapshot,at,new Settings());ready=cache.Get("worker").AsGodotObject()==null&&cache.Get("requests").AsGodotArray().Count==0&&!(capture is KiwiTransformationRenderer refreshed&&refreshed.HasPendingLiveArtwork);if(ready)break;}}if(!ready){Status(owner,"Merge preparation timed out; original components are unchanged.");return;}if(capture is KiwiTransformationRenderer mergeCapture && mergeCapture.LiveArtworkError.Length>0){Status(owner,mergeCapture.LiveArtworkError+" Merge canceled; original components are unchanged.");return;}using var renderer=new TransformationRendererOperations();var flattened=renderer.flatten(capture);if(!flattened.finished)await ToSignal(flattened,"completed");using var image=flattened.result;if(!Current(owner,session))return;if(revision!=session.Get("revision").AsInt64()||mergeDocument!=session.Get("document").As<Resource>()||!SameSelection(session,ids)||!double.IsFinite(session.Get("playhead").AsDouble())||Math.Abs(at-session.Get("playhead").AsDouble())>.000001||session.Get("pending").AsGodotDictionary().Count!=0||owner.Get("_gesture").AsBool()||owner.Get("_number_drag").AsBool()){Status(owner,"Merge canceled because the document, selection, or playhead changed.");return;}using var events=new TransformationComponentEvents();string message=events.merge(session,ids,image,at);if(message.Length>0)Status(owner,message);else{operations.seek(owner,at);Status(owner,"Merged snapshot starts here. Earlier source animation remains editable and can be scrubbed backward.");}return;
            }
            if(kind is "import" or "import_component" or "open")
            {
                var state=session.Call("active_state",default(Variant)).As<Resource>();var property=new ActorProperty();property.Set("options",kind=="open"?new Settings {["extensions"]=new[]{"tres","res"},["native_resource_types"]=new[]{"KiwiTransformationImage2D"}}:new Settings {["extensions"]=new[]{"png","jpg","jpeg","webp","bmp","svg","tga"},["raw_extensions"]=new[]{"png","jpg","jpeg","webp","bmp","svg","tga"}});var value=await Pick(ActorProjectFilePicker.pick(owner,property,kind=="open"?"Open Transformation Image 2D":kind=="import_component"?"Import image as component":"Load artwork for this state",false));if(!Current(owner,session)||value.VariantType!=Variant.Type.String)return;string selected=value.AsString();if(selected.Length==0||selected=="::empty-resource::")return;if(kind=="import_component"){operations.import_image(owner,selected,true);}else if(kind=="import"){if(state==session.Call("active_state",default(Variant)).As<Resource>())operations.import_image(owner,selected);}else{var tabs=owner.GetTree().GetFirstNodeInGroup("actor_scene_tabs");if(tabs!=null)tabs.Call("open_transformation",selected);else operations.open_source(owner,selected,new Settings());}return;
            }
            if(kind=="save_as"||(kind=="save"&&path.Length==0))
            {
                string current=owner.Get("path").AsString();var provider=Callable.From<Resource>(()=>{operations.finish_pending(owner);return resources.snapshot(owner.Get("session").AsGodotObject().Get("document").As<Resource>());});var picked=await Pick(ActorProjectResourceSaveDialog.pick(owner,"Save editable Transformation Image 2D",current.Length>0?current.GetFile().GetBaseName():"Transformation Image","tres",false,new[]{"tres","res"},provider));if(!Current(owner,session)||picked.VariantType!=Variant.Type.Dictionary)return;var response=picked.AsGodotDictionary();if(!response.TryGetValue("cancelled",out var cancelled)||cancelled.AsBool())return;path=response["path"].AsString();
            }
            operations.finish_pending(owner);var original=session.Get("document").As<Resource>();var errors=resources.validate(original);if(errors.Length>0){Status(owner,errors[0]);result=(int)Error.InvalidData;return;}long savedRevision=session.Get("revision").AsInt64();using var saved=resources.snapshot(original);saved.Set("workspace_state",operations.ui_state(owner));if(DisplayServer.GetName()!="headless"){saved.Set("preview_png",Array.Empty<byte>());await ToSignal(Engine.GetSingleton("RenderingServer"),RenderingServer.SignalName.FramePostDraw);if(Current(owner,session)&&session.Get("revision").AsInt64()==savedRevision&&session.Get("pending").AsGodotDictionary().Count==0&&!owner.Get("_gesture").AsBool()&&!owner.Get("_number_drag").AsBool()){var texture=owner.Get("canvas").AsGodotObject().Get("preview").As<Texture2D>();using var image=texture?.GetImage();if(image!=null){double scale=Math.Min(192.0/image.GetWidth(),144.0/image.GetHeight());image.Resize(Math.Max(1,(int)Math.Round(image.GetWidth()*scale,MidpointRounding.AwayFromZero)),Math.Max(1,(int)Math.Round(image.GetHeight()*scale,MidpointRounding.AwayFromZero)),Image.Interpolation.Bilinear);saved.Set("preview_png",image.SavePngToBuffer());}}else saved.Set("preview_png",Array.Empty<byte>());}var error=ResourceSaver.Save(saved,path);result=(int)error;if(error==Error.Ok)ActorTransformationStates.invalidate(path);if(!Current(owner,session))return;if(error!=Error.Ok){Status(owner,"Save failed ("+(int)error+").");return;}if(Current(owner,session)){owner.Set("path",path);original.Set("workspace_state",saved.Get("workspace_state"));original.Set("preview_png",saved.Get("preview_png"));}session.Set("dirty",session.Get("revision").AsInt64()!=savedRevision);owner.EmitSignal("asset_saved",path,session);using var filesystem=new LocalProjectFilesystemOperations();filesystem.update_root_folder();owner.Get("header").As<Label>().Text="TRANSFORMATION 2D / "+owner.Get("path").AsString().GetFile();Status(owner,"Saved editable states and animation Â· "+path);
        }
        catch(Exception error){result=(int)Error.Failed;GD.PushError(error.ToString());if(Current(owner,session))Status(owner,"The operation failed. See the output for details.");}
        finally{detach_mask?.Dispose();detach_mask=null;if(GodotObject.IsInstanceValid(capture))capture!.QueueFree();Done();if(GodotObject.IsInstanceValid(this)&&IsInsideTree())QueueFree();}
    }
}
public partial class TransformationWorkspaceOperations
{
    public TransformationWorkspaceJob job(Control owner,string kind,string path){var job=new TransformationWorkspaceJob();owner.AddChild(job);job.start(owner,kind,path);return job;}
}
