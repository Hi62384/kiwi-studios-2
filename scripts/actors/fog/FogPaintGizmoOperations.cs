using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
public partial class FogPaintGizmoOperations:RefCounted
{
    private readonly FogFieldOperations _field=new();private readonly ActorDataOperations _data=new();private readonly ActorAnimationOperations _animation=new();
    private ShaderMaterial? _previewMaterial;
    private static GodotObject Spatial(RefCounted owner)=>owner.Get("spatial").AsGodotObject();private static Node? Primary(RefCounted owner)=>Spatial(owner).Call("primary").As<Node>();private static Control Canvas(RefCounted owner)=>Spatial(owner).Get("gizmo").As<Control>();private static GodotObject Model(RefCounted owner)=>Spatial(owner).Get("editor").AsGodotObject().Get("model").AsGodotObject();private Variant Value(Resource data,string key,Variant fallback)=>_data.object_get_value(data,new StringName(key),fallback);
    public bool active(RefCounted owner)
    {
        var runtime=Primary(owner);if(!GodotObject.IsInstanceValid(runtime))return false;
        var actor=runtime!.Get("actor").AsGodotObject() as Resource;
        if(!GodotObject.IsInstanceValid(actor)||actor!.Get("type_id").AsString() is not ("fog_volume" or "global_fog")||!actor.HasMeta("editor_fog_field"))return false;
        var meta=actor.GetMeta("editor_fog_field");
        if(meta.VariantType!=Variant.Type.Object||meta.AsGodotObject() is not Resource resource||!GodotObject.IsInstanceValid(resource)||
            !ActorDataOperations.ScriptIs(resource,"res://scripts/actors/core/actor_object_data.gd"))return false;
        // Undo, replacement, or deletion can detach a field while the actor's
        // editor metadata still points at the former object. Never paint it.
        if(_animation.path_to_object(actor,resource).Length==0)return false;
        if(!Model(owner).Get("actors").AsGodotArray().Contains(actor)||Value(resource,"mode",0).AsInt32()!=5||Value(resource,"volume","").AsString().Length>0)return false;
        return runtime.Get("content").AsGodotObject() is FogVolume fog&&GodotObject.IsInstanceValid(fog);
    }
    public Resource? field(RefCounted owner)=>active(owner)?Primary(owner)!.Get("actor").As<Resource>().GetMeta("editor_fog_field").As<Resource>():null;
    public void clear_preview()
    {
        FogPaintPreview.Release(_previewMaterial);
        _previewMaterial=null;
    }
    public void tick(RefCounted owner)
    {
        bool enabled=active(owner);
        if(owner.Get("painting").AsBool()&&(!enabled||field(owner)!=owner.Get("object").As<Resource>()||Primary(owner)!.Get("actor").AsGodotObject()!=owner.Get("owner_actor").AsGodotObject()))finish(owner,true);
        ShaderMaterial? next=null;
        if(enabled&&Primary(owner)!.Get("content").AsGodotObject() is FogVolume fog&&fog.Material is ShaderMaterial material&&FogPaintPreview.Supports(material))next=material;
        if(next==_previewMaterial)return;
        clear_preview();
        if(GodotObject.IsInstanceValid(next)){_previewMaterial=next;FogPaintPreview.Acquire(next);}
    }
    // Match the coordinate mapping used by fog_surface.gdshader. The brush
    // works in editable-field space, while its pointer is in volume space.
    private Func<Vector3,Vector3> FieldMapping(Resource data,FogVolume fog,bool isMask)
    {
        bool worldSpace=!isMask&&Value(data,"world_space",false).AsBool();
        var scaleValue=Value(data,"scale",Vector3.One).AsVector3();
        var offset=Value(data,"offset",Vector3.Zero).AsVector3();
        var motion=MotionMapping(fog,isMask);
        return unit=>{var point=motion(unit);return (worldSpace?point.World:point.Unit)*scaleValue+offset;};
    }
    internal static Func<Vector3,(Vector3 Unit,Vector3 World)> MotionMapping(FogVolume fog,bool isMask)
    {
        var transform=fog.GlobalTransform;var dimensions=fog.Size;var origin=fog.GlobalPosition;
        var rotation=Basis.Identity;var unitOffset=Vector3.Zero;var worldOffset=Vector3.Zero;
        float scale=1,phase=0,seed=0,turbulence=0;bool moving=false;
        if(!isMask&&fog.Material is ShaderMaterial material&&material.GetShaderParameter("procedural_motion").AsBool())
        {
            moving=true;
            var rotationValue=material.GetShaderParameter("motion_rotation");
            rotation=rotationValue.VariantType==Variant.Type.Basis?rotationValue.AsBasis():Basis.Identity;
            unitOffset=material.GetShaderParameter("motion_unit_offset").AsVector3();
            worldOffset=material.GetShaderParameter("motion_world_offset").AsVector3();
            scale=Math.Max(.001f,material.GetShaderParameter("motion_scale").AsSingle());
            phase=material.GetShaderParameter("motion_phase").AsSingle();
            seed=material.GetShaderParameter("motion_seed").AsSingle();
            turbulence=material.GetShaderParameter("motion_turbulence").AsSingle();
        }
        return unit=>
        {
            var world=transform*((unit-Vector3.One*.5f)*dimensions);
            if(moving)
            {
                var local=(unit-Vector3.One*.5f)*dimensions/scale;
                var displacement=new Vector3(
                    Mathf.Sin(local.Z+phase)-Mathf.Sin(local.Z+seed),
                    Mathf.Sin(local.X+phase)-Mathf.Sin(local.X+seed),
                    Mathf.Sin(local.Y+phase)-Mathf.Sin(local.Y+seed))*turbulence;
                unit=rotation*(unit-Vector3.One*.5f)+Vector3.One*.5f-unitOffset+displacement/dimensions;
                world=rotation*(world-origin)+origin-worldOffset+displacement;
            }
            return (unit,world);
        };
    }
    private static bool RayVolumeInterval(Vector3 origin,Vector3 direction,Vector3 size,out double enter,out double exit)
    {
        enter=0;exit=double.PositiveInfinity;
        for(int axis=0;axis<3;axis++)
        {
            double o=origin[axis],d=direction[axis],half=size[axis]*.5;
            if(!double.IsFinite(o)||!double.IsFinite(d)||!double.IsFinite(half)||half<=0)return false;
            if(d==0){if(o < -half||o > half)return false;continue;}
            double a=(-half-o)/d,b=(half-o)/d;
            if(a>b)(a,b)=(b,a);
            enter=Math.Max(enter,a);exit=Math.Min(exit,b);
            if(enter>exit)return false;
        }
        return double.IsFinite(enter)&&double.IsFinite(exit)&&exit>=0;
    }
    public Vector3 point(RefCounted owner,Vector2 screen)
    {
        var spatial=Spatial(owner);if(!active(owner)||!spatial.Call("in_picture",screen).AsBool())return Vector3.Inf;var fog=Primary(owner)!.Get("content").As<FogVolume>();var transform=fog.GlobalTransform;double scale=(double)transform.Basis.X.Length()*transform.Basis.Y.Length()*transform.Basis.Z.Length();double determinant=transform.Basis.Determinant();if(!transform.IsFinite()||!double.IsFinite(scale)||scale<=0||!double.IsFinite(determinant)||Math.Abs(determinant)<=scale*1e-7||!fog.Size.IsFinite()||fog.Size.X<=0||fog.Size.Y<=0||fog.Size.Z<=0)return Vector3.Inf;var inverse=transform.AffineInverse();if(!inverse.IsFinite())return Vector3.Inf;var ray=spatial.Call("_ray",screen).AsGodotDictionary();var origin=inverse*ray["origin"].AsVector3();var direction=inverse.Basis*ray["direction"].AsVector3();var values=field(owner)!.Get("values").AsGodotDictionary();int axis=Math.Clamp(values.GetValueOrDefault("paint_plane",0).AsInt32(),0,5);if(axis==4){var camera=spatial.Call("camera").As<Camera3D>();var rayOrigin=ray["origin"].AsVector3();var rayDirection=ray["direction"].AsVector3();if(!rayOrigin.IsFinite()||!rayDirection.IsFinite()||rayDirection.LengthSquared()==0)return Vector3.Inf;var worldDirection=rayDirection.Normalized();if(!RayVolumeInterval(origin,inverse.Basis*worldDirection,fog.Size,out double entry,out double exit))return Vector3.Inf;using var query=PhysicsRayQueryParameters3D.Create(rayOrigin+worldDirection*(float)entry,rayOrigin+worldDirection*(float)exit);query.CollideWithAreas=false;using var surface=camera.GetWorld3D().DirectSpaceState.IntersectRay(query);if(!surface.ContainsKey("position"))return Vector3.Inf;var surfacePoint=inverse*surface["position"].AsVector3();if(!surfacePoint.IsFinite())return Vector3.Inf;var unit=surfacePoint/fog.Size+Vector3.One*.5f;if(unit.X<-.00001f||unit.Y<-.00001f||unit.Z<-.00001f||unit.X>1.00001f||unit.Y>1.00001f||unit.Z>1.00001f)return Vector3.Inf;return unit.Clamp(Vector3.Zero,Vector3.One-Vector3.One*1e-6f);}var normal=axis is 0 or 5?(transform.Basis.Transposed()*spatial.Call("camera").As<Camera3D>().GlobalBasis.Z).Normalized():new[]{Vector3.Right,Vector3.Up,Vector3.Back}[axis-1];var center=axis==5?(values.GetValueOrDefault("paint_cursor",Vector3.One*.5f).AsVector3().Clamp(Vector3.Zero,Vector3.One)-Vector3.One*.5f)*fog.Size:normal*(values.GetValueOrDefault("paint_depth",.5).AsSingle()-.5f)*(axis==0?normal.Abs().Dot(fog.Size):fog.Size[axis-1]);var hit=new Plane(normal,normal.Dot(center)).IntersectsRay(origin,direction);if(hit==null||!hit.Value.IsFinite())return Vector3.Inf;var planeUnit=hit.Value/fog.Size+Vector3.One*.5f;if(planeUnit.X<-.00001f||planeUnit.Y<-.00001f||planeUnit.Z<-.00001f||planeUnit.X>1.00001f||planeUnit.Y>1.00001f||planeUnit.Z>1.00001f)return Vector3.Inf;return planeUnit.Clamp(Vector3.Zero,Vector3.One-Vector3.One*1e-6f);
    }
    private static void DrawEditingPlane(Control canvas,GodotObject spatial,FogVolume fog,Vector3 cursor,Vector3 unitNormal)
    {
        if(!unitNormal.IsFinite()||unitNormal.LengthSquared()<1e-12f)return;
        var corners=new Vector3[8];
        for(int i=0;i<8;i++)corners[i]=new Vector3(i&1,(i>>1)&1,(i>>2)&1);
        var hits=new List<Vector3>();
        for(int i=0;i<8;i++)for(int axis=0;axis<3;axis++)
        {
            if((i&(1<<axis))!=0)continue;
            var a=corners[i];var b=corners[i|(1<<axis)];
            float da=unitNormal.Dot(a-cursor),db=unitNormal.Dot(b-cursor);
            if(Math.Abs(da)<1e-6f&&!hits.Exists(p=>p.DistanceSquaredTo(a)<1e-10f))hits.Add(a);
            if(da*db<0)
            {
                var intersection=a.Lerp(b,da/(da-db));
                if(!hits.Exists(p=>p.DistanceSquaredTo(intersection)<1e-10f))hits.Add(intersection);
            }
            if(Math.Abs(db)<1e-6f&&!hits.Exists(p=>p.DistanceSquaredTo(b)<1e-10f))hits.Add(b);
        }
        if(hits.Count<3)return;
        var center=Vector3.Zero;foreach(var p in hits)center+=p;center/=hits.Count;
        var tangent=unitNormal.Cross(Vector3.Up).Normalized();
        if(tangent.LengthSquared()<.1f)tangent=unitNormal.Cross(Vector3.Right).Normalized();
        var bitangent=unitNormal.Cross(tangent).Normalized();
        hits.Sort((a,b)=>Math.Atan2((a-center).Dot(bitangent),(a-center).Dot(tangent)).CompareTo(
            Math.Atan2((b-center).Dot(bitangent),(b-center).Dot(tangent))));
        var outline=new Vector2[hits.Count+1];
        for(int i=0;i<hits.Count;i++)outline[i]=spatial.Call("project",fog.GlobalTransform*((hits[i]-Vector3.One*.5f)*fog.Size)).AsVector2();
        outline[hits.Count]=outline[0];
        canvas.DrawPolyline(outline,new Color(.4f,.85f,.8f,.45f),1.2f,true);
    }
    public void draw(RefCounted owner)
    {
        if(!active(owner))return;
        var spatial=Spatial(owner);var canvas=Canvas(owner);
        var cursor=point(owner,canvas.GetLocalMousePosition());owner.Set("cursor",cursor);
        if(cursor==Vector3.Inf)return;
        var runtime=Primary(owner)!;var fog=runtime.Get("content").As<FogVolume>();
        var actor=runtime.Get("actor").As<Resource>();var data=field(owner)!;
        var world=fog.GlobalTransform*((cursor-Vector3.One*.5f)*fog.Size);
        var center=spatial.Call("project",world).AsVector2();
        int axis=Math.Clamp(Value(data,"paint_plane",0).AsInt32(),0,5);
        var normal=axis is 0 or 4 or 5?(fog.GlobalTransform.Basis.Transposed()*spatial.Call("camera").As<Camera3D>().GlobalBasis.Z*fog.Size).Normalized():new[]{Vector3.Right,Vector3.Up,Vector3.Back}[axis-1];
        DrawEditingPlane(canvas,spatial,fog,cursor,normal);
        if(axis==5)
        {
            var fixedCursor=Value(data,"paint_cursor",Vector3.One*.5f).AsVector3().Clamp(Vector3.Zero,Vector3.One);
            var marker=spatial.Call("project",fog.GlobalTransform*((fixedCursor-Vector3.One*.5f)*fog.Size)).AsVector2();
            var color=new Color(.5f,1f,.85f,.95f);
            canvas.DrawCircle(marker,4f,color);
            canvas.DrawLine(marker+Vector2.Left*9,marker+Vector2.Right*9,color,1.5f,true);
            canvas.DrawLine(marker+Vector2.Up*9,marker+Vector2.Down*9,color,1.5f,true);
        }
        // Linearize the field mapping at the cursor so the ring follows scale,
        // rotation and procedural deformation rather than implying a wrong size.
        var path=_animation.path_to_object(actor,data);
        bool isMask=path.Length>0&&path[^1]=="mask";
        var map=FieldMapping(data,fog,isMask);
        var mapped=map(cursor);
        if(!mapped.IsFinite())return;
        const float epsilon=.001f;
        var dx=(map(cursor+Vector3.Right*epsilon)-mapped)/epsilon;
        var dy=(map(cursor+Vector3.Up*epsilon)-mapped)/epsilon;
        var dz=(map(cursor+Vector3.Back*epsilon)-mapped)/epsilon;
        var jacobian=new Basis(dx,dy,dz);
        bool invertible=mapped.IsFinite()&&dx.IsFinite()&&dy.IsFinite()&&dz.IsFinite()&&Math.Abs(jacobian.Determinant())>1e-8;
        var inverse=invertible?jacobian.Inverse():Basis.Identity;
        var fieldNormal=(inverse.Transposed()*normal).Normalized();
        var tangent=fieldNormal.Cross(Vector3.Up).Normalized();
        if(tangent.LengthSquared()<.1f)tangent=fieldNormal.Cross(Vector3.Right).Normalized();
        var bitangent=fieldNormal.Cross(tangent).Normalized();
        int resolution=FogFieldOperations.PaintResolution(Value(data,"paint",new Settings()).AsGodotDictionary());
        float radius=Value(data,"brush_radius",3.0).AsSingle()/resolution;
        var wrapped=mapped-mapped.Floor();
        var centers=new List<Vector3>{wrapped};
        for(int mirrorAxis=0;mirrorAxis<3;mirrorAxis++)
        {
            if(!Value(data,"symmetry_"+new[]{"x","y","z"}[mirrorAxis],false).AsBool())continue;
            int count=centers.Count;
            for(int j=0;j<count;j++){var mirrored=centers[j];mirrored[mirrorAxis]=1-mirrored[mirrorAxis];centers.Add(mirrored);}
        }
        var ring=new Vector2[65];
        foreach(var brushCenter in centers)
        {
            var delta=brushCenter-wrapped;
            delta-=new Vector3(Mathf.Round(delta.X),Mathf.Round(delta.Y),Mathf.Round(delta.Z));
            var unitCenter=cursor+inverse*delta;
            for(int i=0;i<ring.Length;i++)
            {
                float angle=Mathf.Tau*i/(ring.Length-1);
                var p=unitCenter+inverse*(tangent*Mathf.Cos(angle)+bitangent*Mathf.Sin(angle))*radius;
                ring[i]=spatial.Call("project",fog.GlobalTransform*((p-Vector3.One*.5f)*fog.Size)).AsVector2();
            }
            canvas.DrawPolyline(ring,new Color("80e8cb"),2,true);
        }
        canvas.DrawCircle(center,3,new Color("ffda8b"));
        canvas.DrawString(ThemeDB.FallbackFont,new Vector2(12,30),"3D fog paint · Ctrl subtracts · Esc cancels / exits",HorizontalAlignment.Left,-1,12,new Color("d4eee9"));
        if(fog.Material is ShaderMaterial material)
        {
            string warning=material.Shader!=GD.Load<Shader>("res://scripts/actors/fog/fog_surface.gdshader")
                ?"Custom shader: brush placement assumes the standard field mapping."
                :material.GetShaderParameter("has_simulation").AsBool()
                    ?"Painting the source field; simulation returns when paint mode closes."
                    :"";
            if(warning.Length>0)canvas.DrawString(ThemeDB.FallbackFont,new Vector2(12,48),warning,HorizontalAlignment.Left,-1,12,new Color("ffce83"));
        }
    }
    public bool handle_event(RefCounted owner,InputEvent e)
    {
        if(!active(owner))return false;bool painting=owner.Get("painting").AsBool();if(e is InputEventKey key&&key.Pressed&&key.Keycode==Key.Escape){if(painting)finish(owner,true);else Primary(owner)!.Get("actor").As<Resource>().RemoveMeta("editor_fog_field");return true;}if(e is InputEventMouseButton right&&right.ButtonIndex==MouseButton.Right){if(painting){finish(owner,true);return true;}return false;}if(e is InputEventMouseMotion motion){if(painting)dab(owner,motion.Position,motion.CtrlPressed);return painting;}if(e is InputEventMouseButton button&&button.ButtonIndex==MouseButton.Left){if(button.Pressed){if(point(owner,button.Position)==Vector3.Inf)return false;owner.Set("owner_actor",Primary(owner)!.Get("actor"));var data=field(owner)!;owner.Set("object",data);owner.Set("before",_data.copy_value(Value(data,"paint",new Settings())));owner.Set("painting",true);owner.Set("last",Vector3.Inf);Canvas(owner).GrabFocus();dab(owner,button.Position,button.CtrlPressed);}else finish(owner,false);return true;}return false;
    }
    public void dab(RefCounted owner,Vector2 screen,bool subtract)
    {
        var p=point(owner,screen);
        if(p==Vector3.Inf){owner.Set("last",Vector3.Inf);return;}
        var data=owner.Get("object").As<Resource>();
        var actor=owner.Get("owner_actor").As<Resource>();
        var fog=Primary(owner)!.Get("content").As<FogVolume>();
        var voxels=Value(data,"paint",new Settings()).AsGodotDictionary();
        int resolution=FogFieldOperations.PaintResolution(voxels);
        double radius=Value(data,"brush_radius",3.0).AsDouble();
        if(!double.IsFinite(radius)||radius<=0)return;
        radius=Math.Min(radius,resolution);
        var last=owner.Get("last").AsVector3();
        var from=last.IsFinite()?last:p;
        var path=_animation.path_to_object(actor,data);
        bool isMask=path.Length>0&&path[^1]=="mask";
        var map=FieldMapping(data,fog,isMask);
        var mappedFrom=map(from);
        var mappedTo=map(p);
        if(!mappedFrom.IsFinite()||!mappedTo.IsFinite()){owner.Set("last",Vector3.Inf);return;}
        double spacing=Math.Clamp(Value(data,"brush_spacing",.25).AsDouble(),.05,1);
        if(!double.IsFinite(spacing))spacing=.25;
        double distance=mappedFrom.DistanceTo(mappedTo)*resolution;
        if(last.IsFinite()&&distance<Math.Max(.25,radius*spacing))return;
        int steps=Math.Clamp((int)Math.Ceiling(distance/Math.Max(.25,radius*spacing)),1,128);
        double strength=Value(data,"brush_strength",.5).AsDouble(),falloff=Value(data,"brush_falloff",1.0).AsDouble();
        int mode=subtract?1:Value(data,"brush_tool",0).AsInt32();
        double target=Value(data,"brush_target",1.0).AsDouble();
        bool[] symmetry={Value(data,"symmetry_x",false).AsBool(),Value(data,"symmetry_y",false).AsBool(),Value(data,"symmetry_z",false).AsBool()};
        var visited=new HashSet<Vector3I>();bool changed=false;
        for(int i=1;i<=steps;i++)
        {
            var mapped=map(from.Lerp(p,(float)i/steps));
            if(!mapped.IsFinite())continue;
            var q=((mapped-mapped.Floor())*resolution).Floor();
            var centers=new List<Vector3I>{new((int)q.X,(int)q.Y,(int)q.Z)};
            for(int axis=0;axis<3;axis++)
            {
                if(!symmetry[axis])continue;
                int count=centers.Count;
                for(int j=0;j<count;j++){var mirrored=centers[j];mirrored[axis]=resolution-1-mirrored[axis];centers.Add(mirrored);}
            }
            // The shader repeats field textures. A brush touching a seam must
            // continue onto the opposite edge of the voxel grid as well.
            for(int axis=0;axis<3;axis++)
            {
                int count=centers.Count;
                for(int j=0;j<count;j++)
                {
                    var original=centers[j];
                    if(original[axis]<radius){var wrapped=original;wrapped[axis]+=resolution;centers.Add(wrapped);}
                    if(original[axis]+radius>=resolution){var wrapped=original;wrapped[axis]-=resolution;centers.Add(wrapped);}
                }
            }
            foreach(var center in centers)
                if(visited.Add(center)){voxels=_field.paint_dab(voxels,center,radius,strength,falloff,mode,true,target);changed|=_field.LastPaintChanged;}
        }
        owner.Set("last",p);
        if(changed){_data.set_value(data,new StringName("paint"),voxels);Model(owner).EmitSignal("changed");}
        Canvas(owner).QueueRedraw();
    }
    public void finish(RefCounted owner,bool cancel)
    {
        if(!owner.Get("painting").AsBool())return;owner.Set("painting",false);var data=owner.Get("object").AsGodotObject() as Resource;
        if(GodotObject.IsInstanceValid(data))
        {
            var after=_data.copy_value(Value(data!,"paint",new Settings()));
            var before=owner.Get("before");
            using var oldPaint=before.AsGodotDictionary();using var newPaint=after.AsGodotDictionary();
            bool changed=oldPaint.Count!=newPaint.Count;
            if(!changed)foreach(var entry in newPaint)
                if(!oldPaint.TryGetValue(entry.Key,out var oldValue)||!oldValue.Equals(entry.Value)){changed=true;break;}
            _data.set_value(data!,new StringName("paint"),before);
            var actor=owner.Get("owner_actor").AsGodotObject();
            if(!cancel&&changed&&GodotObject.IsInstanceValid(actor))Model(owner).Call("edit_object_property",actor,data!,_field.definition(),new StringName("paint"),after);
            else Model(owner).EmitSignal("changed");
        }
        owner.Set("before",new Settings());owner.Set("object",default(Variant));owner.Set("owner_actor",default(Variant));owner.Set("last",Vector3.Inf);
    }
}
