using Godot;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;

public partial class RigViewportGestures : RefCounted
{
    private readonly RigViewportGeometry _geometry=new();
    private readonly RigMath _math=new();
    internal static Vector3 PoseAxis(string tool,int axisIndex,Godot.Collections.Array<Vector3> axes,Vector3 planeNormal)
        =>tool=="Rotate"&&axisIndex<0?planeNormal.Normalized():axes[System.Math.Max(0,axisIndex)];
    internal static Vector3 SnapPoseTranslation(Vector3 translation,Vector3 axis,int axisIndex,float step)
    {
        if(!float.IsFinite(step)||step<=0)return translation;
        return axisIndex>=0?axis*Mathf.Snapped(translation.Dot(axis),step):translation.Snapped(Vector3.One*step);
    }
    internal static bool BeginOnCurrentRig(Control canvas,RigEditor editor,Resource armature)
    {
        var session=canvas.Get("session").As<RefCounted>();
        var document=session.Get("document").As<Resource>();
        // Rig gestures need their own history snapshot. A pending source edit
        // may cancel itself, but an unrelated live model gesture must never
        // be reused as the bone gesture's transaction.
        session.Call("_invoke_pending_source_cancel");
        if(session.Get("document").As<Resource>()!=document||editor.rig()!=armature)
        {
            canvas.EmitSignal("notice","The rig changed; start the gesture again.");
            return false;
        }
        if(session.Get("_gesture").AsGodotDictionary().Count>0||session.Call("_pending_source_valid").AsBool())
        {
            canvas.EmitSignal("notice","Finish the current edit before posing or editing the rig.");
            return false;
        }
        session.Call("begin");
        if(session.Get("document").As<Resource>()==document&&editor.rig()==armature)return true;
        session.Call("cancel");
        canvas.EmitSignal("notice","The rig changed; start the gesture again.");
        return false;
    }
    internal static void AttachGesture(Control canvas,RefCounted state,Resource armature)
    {
        var session=canvas.Get("session").As<RefCounted>();
        string token=System.Guid.NewGuid().ToString("N");
        session.Get("_gesture").AsGodotDictionary()["rig_gesture_token"]=token;
        state.Set("gesture_session",session);state.Set("gesture_document",session.Get("document"));
        state.Set("gesture_rig",armature);state.Set("gesture_token",token);
    }
    internal static bool OwnsGesture(RefCounted state)
    {
        var session=state.Get("gesture_session").As<RefCounted>();
        string token=state.Get("gesture_token").AsString();
        return GodotObject.IsInstanceValid(session)&&token.Length>0&&
            session.Get("document").AsGodotObject()==state.Get("gesture_document").AsGodotObject()&&
            session.Get("_gesture").AsGodotDictionary().GetValueOrDefault("rig_gesture_token","").AsString()==token;
    }
    internal static bool CurrentWeightStroke(Control canvas,RigEditor editor,RefCounted state)
    {
        var session=state.Get("stroke_session").As<RefCounted>();
        return GodotObject.IsInstanceValid(session)&&canvas.Get("session").AsGodotObject()==session&&
            session.Get("document").AsGodotObject()==state.Get("stroke_document").AsGodotObject()&&
            editor.rig()==state.Get("stroke_rig").As<Resource>();
    }
    public void finish(Control canvas,RefCounted state,bool cancel)
    {
        string drag=state.Get("drag").AsString();if(drag.Length==0) return;
        if(drag=="region")
        {
            if(!cancel) {Vector2 start=state.Get("region_start").AsVector2();state.Call("select_region",new Rect2(start,state.Get("mouse").AsVector2()-start).Abs(),state.Get("region_additive"));}
        }
        else if(drag=="bone_region")
        {
            if(!cancel) {Vector2 start=state.Get("region_start").AsVector2();state.Call("select_bones_in_region",new Rect2(start,state.Get("mouse").AsVector2()-start).Abs(),state.Get("region_additive"));}
        }
        else if(drag=="weight")
        {
            var session=state.Get("stroke_session").As<RefCounted>();var before=state.Get("weight_before").AsGodotDictionary();var after=state.Get("weight_after").AsGodotDictionary();var handler=new RigBindingWeights();
            var sourceValue=state.Get("stroke_document");
            var source=sourceValue.VariantType==Variant.Type.Object?sourceValue.As<Resource>():null;
            if(GodotObject.IsInstanceValid(session))
            {
                Variant pending=session.Get("pending_source_cancel"),own=state.Get("stroke_cancel");
                if(pending.VariantType==Variant.Type.Callable&&own.VariantType==Variant.Type.Callable&&pending.AsCallable().Equals(own.AsCallable()))
                    session.Set("pending_source_cancel",default(Variant));
            }
            // Direct programmatic strokes from older callers did not record a
            // source document; only those nil-valued strokes use the current one.
            if(sourceValue.VariantType==Variant.Type.Nil&&GodotObject.IsInstanceValid(session))source=session.Get("document").As<Resource>();
            bool sameDocument=GodotObject.IsInstanceValid(session)&&session.Get("document").AsGodotObject()==source;
            if(!sameDocument)
            {
                if(GodotObject.IsInstanceValid(source))handler.apply_weight_patch_to_document(source!,before);
                canvas.EmitSignal("notice","The weight stroke was canceled because its document changed.");
            }
            else if(cancel) handler.apply_weight_patch(session,before);
            else if(before.Count>0)
            {
                var document=session.Get("document").As<Resource>();var geometry=new RigBindingGeometry();
                foreach(Variant id in state.Get("touched").AsGodotDictionary().Keys)
                {var item=document.Call("component",id).As<Resource>();if(item!=null&&item.Get("binding").As<Resource>() is Resource binding) item.Set("skin_mesh",geometry.render_mesh(binding,-1));}
                var weak=GodotObject.WeakRef(session) ?? throw new System.InvalidOperationException("The model session is no longer available.");var undo=before.Duplicate(true);var redo=after.Duplicate(true);
                session.Call("custom_action","Paint skin weights",Callable.From(()=>handler.apply_weight_patch(weak,undo)),Callable.From(()=>handler.apply_weight_patch(weak,redo)),before.Count * 16L);
            }
            state.Set("weight_before",new Settings());state.Set("weight_after",new Settings());state.Set("touched",new Settings());state.Set("stroke_session",default(Variant));state.Set("stroke_document",default(Variant));state.Set("stroke_rig",default(Variant));state.Set("stroke_cancel",default(Variant));state.Set("last_paint_position",default(Variant));state.Get("stroke_geometry").AsGodotDictionary().Clear();
        }
        else
        {
            var session=state.Get("gesture_session").As<RefCounted>();
            bool owns=OwnsGesture(state);
            var editor=state.Get("editor").As<RigEditor>();
            bool current=canvas.Get("session").AsGodotObject()==session&&GodotObject.IsInstanceValid(editor)&&
                editor.rig()==state.Get("gesture_rig").As<Resource>();
            if(owns&&(cancel||!current)) session.Call("cancel");
            else if(owns) session.Call("commit", drag switch
            {
                "reach" => "Pose two-bone reach",
                "pose" => "Pose bone",
                "envelope" => "Resize bone envelope",
                _ => "Move rig joint"
            });
        }
        state.Set("gesture_session",default(Variant));state.Set("gesture_document",default(Variant));state.Set("gesture_rig",default(Variant));state.Set("gesture_token","");
        state.Get("drag_bones").AsGodotArray<int>().Clear();state.Set("drag","");canvas.Set("_pressed",false);canvas.EmitSignal("gesture_finished");canvas.Call("request_sync");
    }
    public void begin_joint(Control canvas,RigEditor editor,RefCounted state,int index,bool end,Vector2 point)
    {
        if(!editor.can_edit_rest()) {canvas.EmitSignal("gesture_finished");return;}
        editor.selected_bone=index;var world=_geometry.world_bones(canvas,editor,state.Get("compare_rest").AsBool());var armature=editor.rig()!;
        Vector3 origin=end?_math.tail(armature.Get("bones").AsGodotArray()[index].AsGodotDictionary(),world[index]):world[index].Origin;
        Vector3 normal=canvas.Get("camera").As<Camera3D>().GlobalBasis.Z;
        Variant hit=_geometry.plane_hit(canvas,point,origin,normal);
        // A joint behind the camera or a parallel ray has no valid drag
        // plane intersection. Do not start a transaction or assign nil to
        // the Vector3 drag point in that case.
        if(hit.VariantType!=Variant.Type.Vector3||!hit.AsVector3().IsFinite())return;
        state.Set("drag","joint");state.Set("drag_end",end);state.Set("drag_origin",origin);state.Set("drag_normal",normal);state.Set("drag_point",hit);state.Set("drag_mouse",point);
        if(!BeginOnCurrentRig(canvas,editor,armature)){state.Set("drag","");canvas.EmitSignal("gesture_finished");return;}
        AttachGesture(canvas,state,armature);
        canvas.Set("_pressed",true);
    }
    public bool begin_pose(Control canvas,RigEditor editor,RefCounted state,int index,Vector2 point)
    {
        if(!editor.can_edit_rig())return false;
        var geometry=_geometry.handles(canvas,editor,state.Get("compare_rest").AsBool());if(geometry.Count==0) return false;
        Vector3 origin=geometry["origin"].AsVector3();var axes=geometry["axes"].AsGodotArray<Vector3>();
        Vector3 normal=canvas.Get("tool").AsString()=="Rotate"&&index>=0?axes[index]:canvas.Get("camera").As<Camera3D>().GlobalBasis.Z;
        Variant value=_geometry.plane_hit(canvas,point,origin,normal);if(value.VariantType==Variant.Type.Nil){state.Set("drag","");return false;}
        state.Set("drag","pose");state.Set("drag_axis",index);state.Set("drag_origin",origin);state.Set("drag_length",geometry["length"]);state.Set("drag_mouse",point);state.Set("drag_axes",axes);state.Set("drag_normal",normal);state.Set("drag_point",value);
        var armature=editor.rig()!;
        state.Set("drag_before",armature.Get("bones").AsGodotArray().Duplicate(true));state.Set("drag_bones",new Godot.Collections.Array<int>(editor.mode=="Pose"?editor.selected_bones:new[]{editor.selected_bone}));
        if(!BeginOnCurrentRig(canvas,editor,armature)){state.Set("drag","");canvas.EmitSignal("gesture_finished");return false;}
        AttachGesture(canvas,state,armature);
        canvas.Set("_pressed",true);return true;
    }
    internal bool BeginReach(Control canvas, RigEditor editor, RefCounted state, Vector2 mouse)
    {
        if(!editor.can_edit_rig())return false;
        if (editor.rig() is not Resource armature)
            return false;
        var bones = armature.Get("bones").AsGodotArray();
        int index = editor.selected_bone;
        if (!RigTwoBoneReach.CanReach(bones, index))
            return false;
        var world = _geometry.world_bones(canvas, editor, false);
        Vector3 tip = _math.tail(bones[index].AsGodotDictionary(), world[index]);
        var camera = canvas.Get("camera").As<Camera3D>();
        if (camera.IsPositionBehind(tip) || canvas.Call("project", tip).AsVector2().DistanceTo(mouse) > 13)
            return false;

        Variant hit = _geometry.plane_hit(canvas, mouse, tip, camera.GlobalBasis.Z);
        if (hit.VariantType == Variant.Type.Nil)
            return false;
        state.Set("drag", "reach");
        state.Set("drag_origin", tip);
        state.Set("drag_normal", camera.GlobalBasis.Z);
        state.Set("drag_point", hit);
        state.Set("drag_before", bones.Duplicate(true));
        if(!BeginOnCurrentRig(canvas,editor,armature)){state.Set("drag","");canvas.EmitSignal("gesture_finished");return false;}
        AttachGesture(canvas,state,armature);
        canvas.Set("_pressed", true);
        return true;
    }

    public void update_drag(Control canvas,RigEditor editor,RefCounted state,Vector2 point,bool snap)
    {
        if(!OwnsGesture(state)||canvas.Get("session").AsGodotObject()!=state.Get("gesture_session").AsGodotObject()||editor.rig()!=state.Get("gesture_rig").As<Resource>())
        {finish(canvas,state,true);return;}
        var armature=editor.rig();Vector3 origin=state.Get("drag_origin").AsVector3();Variant hit=_geometry.plane_hit(canvas,point,origin,state.Get("drag_normal").AsVector3());
        if(hit.VariantType==Variant.Type.Nil||armature==null) return;
        Vector3 value=hit.AsVector3(),dragPoint=state.Get("drag_point").AsVector3();var session=canvas.Get("session").As<RefCounted>();var document=session.Get("document").As<Resource>();string drag=state.Get("drag").AsString();
        Transform3D rigTransform=document.Call("world_transform",armature).AsTransform3D();
        if(drag=="joint")
        {
            Vector3 next=origin+value-dragPoint;if(snap) next=next.Snapped(Vector3.One*(float)canvas.Get("grid_step").AsDouble());
            editor.move_joint(editor.selected_bone,state.Get("drag_end").AsBool(),rigTransform.AffineInverse()*next);return;
        }
        var bones=armature.Get("bones").AsGodotArray();var bone=bones[editor.selected_bone].AsGodotDictionary();
        if(drag=="envelope") {var inverse=rigTransform.AffineInverse();double radius=RigMath.PointDistance(inverse*value,inverse*origin);if(double.IsFinite(radius)){bone["radius"]=System.Math.Max(1e-30,radius);session.EmitSignal("changed");}return;}
        if (drag == "reach")
        {
            Vector3 target = origin + value - dragPoint;
            if (snap)
                target = target.Snapped(Vector3.One * canvas.Get("grid_step").AsSingle());
            var inverse = rigTransform.AffineInverse();
            var camera = canvas.Get("camera").As<Camera3D>();
            if (RigTwoBoneReach.Apply(_math, state.Get("drag_before").AsGodotArray(), bones,
                editor.selected_bone, inverse * target, inverse.Basis * camera.GlobalBasis.Y))
                session.EmitSignal("changed");
            return;
        }
        if(drag!="pose") return;
        var before=state.Get("drag_before").AsGodotArray();var world=_math.globals(before,true);
        int dragAxis=state.Get("drag_axis").AsInt32();string tool=canvas.Get("tool").AsString();
        Vector3 axis=PoseAxis(tool,dragAxis,state.Get("drag_axes").AsGodotArray<Vector3>(),state.Get("drag_normal").AsVector3());
        Vector3 translation=Vector3.Zero;Basis deltaBasis=Basis.Identity;
        if(tool=="Move")
        {
            translation=value-dragPoint;if(dragAxis>=0) translation=axis*translation.Dot(axis);
            float step=canvas.Get("grid_step").AsSingle();
            if(snap)translation=SnapPoseTranslation(translation,axis,dragAxis,step);
        }
        else if(tool=="Rotate")
        {
            float angle=(dragPoint-origin).Normalized().SignedAngleTo((value-origin).Normalized(),axis);if(snap) angle=Mathf.Snapped(angle,Mathf.Pi/12);deltaBasis=new Basis(axis.Normalized(),angle);
        }
        else
        {
            Vector2 mouse=state.Get("drag_mouse").AsVector2();float factor=Mathf.Max(.01f,1+(point.X-mouse.X-point.Y+mouse.Y)/140);
            if(dragAxis>=0)
            {
                Vector2 projected=canvas.Call("project",origin+axis*(float)state.Get("drag_length").AsDouble()).AsVector2()-canvas.Call("project",origin).AsVector2();
                if(projected.LengthSquared()>100) factor=Mathf.Max(.01f,1+(point-mouse).Dot(projected)/projected.LengthSquared());
            }
            if(snap) factor=Mathf.Max(.01f,Mathf.Snapped(factor,.1f));Vector3 scaling=Vector3.One*factor;if(dragAxis>=0){scaling=Vector3.One;scaling[dragAxis]=factor;}
            var axes=state.Get("drag_axes").AsGodotArray<Vector3>();var frame=new Basis(axes[0].Normalized(),axes[1].Normalized(),axes[2].Normalized());deltaBasis=frame*Basis.FromScale(scaling)*frame.Inverse();
        }
        var pivot=new Transform3D(deltaBasis,origin+translation-deltaBasis*origin);ApplyGroupPose(rigTransform,before,bones,world,state.Get("drag_bones").AsGodotArray<int>(),pivot);
        session.EmitSignal("changed");
    }

    internal static void ApplyGroupPose(Transform3D rigTransform,Godot.Collections.Array before,Godot.Collections.Array bones,Godot.Collections.Array<Transform3D> oldWorld,Godot.Collections.Array<int> selected,Transform3D groupTransform)
    {
        var chosen=new HashSet<int>(selected.Where(index=>index>=0&&index<bones.Count));if(chosen.Count==0)return;
        var newWorld=new Transform3D[bones.Count];var ready=new bool[bones.Count];var visiting=new bool[bones.Count];
        Transform3D Resolve(int index)
        {
            if(ready[index])return newWorld[index];if(visiting[index])return rigTransform*oldWorld[index];visiting[index]=true;
            var oldBone=before[index].AsGodotDictionary();int parent=oldBone["parent"].AsInt32();Transform3D parentWorld=parent>=0&&parent<bones.Count?Resolve(parent):rigTransform;
            Transform3D oldGlobal=rigTransform*oldWorld[index];
            Transform3D target=chosen.Contains(index)?groupTransform*oldGlobal:parentWorld*(parent>=0&&parent<bones.Count?oldWorld[parent].AffineInverse()*oldWorld[index]:oldWorld[index]);
            if(chosen.Contains(index))
            {
                Transform3D local=parentWorld.AffineInverse()*target;var bone=bones[index].AsGodotDictionary();Vector3 scale=local.Basis.Scale;Basis rotation=local.Basis.Orthonormalized();
                var limited=RigJointLimits.Clamp(bone, rotation.GetRotationQuaternion().GetEuler()*(180/Mathf.Pi));
                bone["position"]=local.Origin;bone["rotation"]=limited;bone["scale"]=scale;
                // Children must resolve against the pose actually stored on
                // the parent. The desired target can differ after a joint
                // limit clamps its rotation; using that unreachable target
                // made selected children jump when the limit was reached.
                target=parentWorld*new Transform3D(Basis.FromEuler(limited*(Mathf.Pi/180))*Basis.FromScale(scale),local.Origin);
            }
            newWorld[index]=target;ready[index]=true;visiting[index]=false;return target;
        }
        for(int i=0;i<bones.Count;i++)Resolve(i);
    }
}
