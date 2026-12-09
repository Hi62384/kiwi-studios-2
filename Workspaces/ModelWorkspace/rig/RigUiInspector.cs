using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings=Godot.Collections.Dictionary;
using static RigUiToolbar;

public partial class RigUiInspector : RefCounted
{
    private readonly RigMath _math=new();
    private readonly RigUiToolbar _toolbar=new();
    private static RigViewport View(Control workspace)=>Canvas(workspace).Get("rig_tool").As<RefCounted>().Get("_native").As<RigViewport>();
    private static RefCounted Session(Control workspace)=>workspace.Get("session").As<RefCounted>();
    private static Settings Bone(RigEditor editor)=>editor.rig()!.Get("bones").AsGodotArray()[editor.selected_bone].AsGodotDictionary();
    private static Control Number(Control workspace,Node parent,string title,double value,double min,double max,double step,Action<double> changed)
    {
        var session = Session(workspace);
        var document = session.Get("document").As<Resource>();
        var editor = Editor(workspace);
        var rig = editor.rig();
        string rigId = rig?.Get("id").AsString() ?? "";
        string mode = editor.mode;
        int index = editor.selected_bone;
        var bones = rig?.Get("bones").AsGodotArray();
        string boneId = bones != null && index >= 0 && index < bones.Count
            ? bones[index].AsGodotDictionary().GetValueOrDefault("id", "").AsString() : "";
        return workspace.Call("_number",parent,title,value,min,max,step,Callable.From<double>(next=>
        {
            if (!GodotObject.IsInstanceValid(workspace) || Session(workspace) != session ||
                session.Get("document").As<Resource>() != document || editor.mode != mode) return;
            var currentRig = editor.rig();
            if ((currentRig?.Get("id").AsString() ?? "") != rigId || editor.selected_bone != index) return;
            if (boneId.Length > 0)
            {
                var currentBones = currentRig!.Get("bones").AsGodotArray();
                if (index < 0 || index >= currentBones.Count ||
                    currentBones[index].AsGodotDictionary().GetValueOrDefault("id", "").AsString() != boneId) return;
            }
            changed(next);
        })).As<Control>();
    }
    private static void Vector(Control workspace,VBoxContainer parent,string title,Vector3 value,Action<Vector3> changed,double step=.01)
    {
        Label(parent,title);var row=new HBoxContainer();parent.AddChild(row);
        for(int i=0;i<3;i++){int axis=i;var control=Number(workspace,row,new[]{"X","Y","Z"}[axis],value[axis],-10000,10000,step,next=>{value[axis]=(float)next;changed(value);});control.CustomMinimumSize=new Vector2(55,control.CustomMinimumSize.Y);control.SizeFlagsHorizontal=Control.SizeFlags.ExpandFill;}
    }
    public void build_properties(Control workspace,RefCounted state,VBoxContainer parent)
    {
        var editor=Editor(workspace);var tool=View(workspace);void Refresh()=>_toolbar.refresh(workspace);
        Label(parent,"ARMATURE / RIGGING");var rigs=Session(workspace).Get("document").As<Resource>().Get("components").AsGodotArray().Select(v=>v.As<Resource>()).Where(r=>r.Get("is_skeleton").AsBool()).ToList();var armature=editor.rig();
        var picker=new OptionButton{Name="RigPicker",SizeFlagsHorizontal=Control.SizeFlags.ExpandFill,ClipText=true};parent.AddChild(picker);foreach(var rig in rigs) picker.AddItem(rig.Get("title").AsString());if(armature!=null) picker.Select(rigs.IndexOf(armature));
        picker.ItemSelected+=index=>{editor.rig_id=rigs[(int)index].Get("id").AsString();editor.select_only(0);Refresh();};
        if(armature==null){Button(parent,"＋ Quick Rig",()=>_toolbar.quick_rig(workspace,state));Button(parent,"Load rig preset…",()=>state.Call("load_preset"));return;}
        var bones=armature.Get("bones").AsGodotArray();
        if(bones.Count>0)
        {
            var input=new OptionButton{Name="AuthoringBonePicker",SizeFlagsHorizontal=Control.SizeFlags.ExpandFill,ClipText=true};parent.AddChild(input);foreach(Variant b in bones) input.AddItem(b.AsGodotDictionary()["name"].AsString());input.Select(editor.selected_bone);input.ItemSelected+=index=>{editor.select_only((int)index);Refresh();};var bone=Bone(editor);
            var sourceSession=Session(workspace);var sourceDocument=sourceSession.Get("document").As<Resource>();
            string sourceRig=armature.Get("id").AsString(),sourceBone=bone.GetValueOrDefault("id","").AsString(),sourceMode=editor.mode;
            int sourceIndex=editor.selected_bone;
            bool CurrentBone()
            {
                if(!GodotObject.IsInstanceValid(workspace)||Session(workspace)!=sourceSession||
                   sourceSession.Get("document").As<Resource>()!=sourceDocument||editor.mode!=sourceMode||editor.selected_bone!=sourceIndex)return false;
                var currentRig=editor.rig();if(currentRig==null||currentRig.Get("id").AsString()!=sourceRig)return false;
                var currentBones=currentRig.Get("bones").AsGodotArray();
                return sourceIndex>=0&&sourceIndex<currentBones.Count&&
                    currentBones[sourceIndex].AsGodotDictionary().GetValueOrDefault("id","").AsString()==sourceBone;
            }
            if(editor.mode is "Edit" or "Draw" or "Envelope")
            {
                var name=new LineEdit{Text=bone["name"].AsString(),PlaceholderText="Bone name"};parent.AddChild(name);name.TextSubmitted+=value=>{if(!CurrentBone())return;editor.rename(value);Refresh();};
                var role = new LineEdit
                {
                    Text = bone.GetValueOrDefault("semantic_role", "").AsString(),
                    PlaceholderText = "Semantic role (optional)",
                    TooltipText = "Unique stable label for pose and animation transfer, such as pelvis, left_hand, or tail_tip. It lets renamed bones match across rigs."
                };
                parent.AddChild(role);
                role.TextSubmitted += value => { if(!CurrentBone())return;editor.set_bone_semantic_role(value); Refresh(); };
                string[] names=new[]{"No parent"}.Concat(bones.Select(v=>v.AsGodotDictionary()["name"].AsString())).ToArray();int parentIndex=bone["parent"].AsInt32();
                Choice(parent,names,parentIndex<0?"No parent":names[parentIndex+1],value=>{if(!CurrentBone())return;editor.parent(Array.IndexOf(names,value)-1,editor.connected);Refresh();});
                Toggle(parent,"Preserve connected joints",editor.connected,value=>editor.connected=value);Toggle(parent,"Mirror edits",editor.symmetry,value=>{editor.symmetry=value;Refresh();});
                if(editor.symmetry)
                {
                    string[] axes={"X symmetry","Y symmetry","Z symmetry"};Choice(parent,axes,axes[editor.symmetry_axis],value=>editor.symmetry_axis=Array.IndexOf(axes,value));
                    Number(workspace,parent,"Mirror plane offset",editor.symmetry_offset,-10000,10000,.01,value=>editor.symmetry_offset=value);
                }
                double boneLength=bone.GetValueOrDefault("length",.25).AsDouble();
                double positionStep=double.IsFinite(boneLength)&&boneLength>0?Math.Clamp(boneLength*.01,1e-30,.01):.01;
                Number(workspace,parent,"Envelope radius",bone["radius"].AsDouble(),1e-30,1000,positionStep,value=>{if(editor.can_edit_rest())Bone(editor)["radius"]=value;});
                Number(workspace,parent,"Roll (degrees)",Mathf.RadToDeg((float)bone["roll"].AsDouble()),-360,360,.1,value=>editor.set_roll(editor.selected_bone,Mathf.DegToRad((float)value)));
                var world=_math.globals(bones,false);Vector(workspace,parent,"Joint Head",world[editor.selected_bone].Origin,value=>editor.move_joint(editor.selected_bone,false,value),positionStep);Vector(workspace,parent,"Joint Tail",_math.tail(bone,world[editor.selected_bone]),value=>editor.move_joint(editor.selected_bone,true,value),positionStep);
            }
            else
            {
                foreach(string channel in new[]{"position","rotation","scale"}) Vector(workspace,parent,"Pose "+channel,bone[channel].AsVector3(),value=>{if(channel=="scale") for(int axis=0;axis<3;axis++) if(Mathf.Abs(value[axis])<.001f) value[axis]=.001f;editor.pose(channel,value);});
                Label(parent,"LOCAL ROTATION LIMITS");
                bool limitsEnabled=bone.GetValueOrDefault("rotation_limits_enabled",false).AsBool();
                Toggle(parent,"Constrain local rotation",limitsEnabled,value=>{editor.set_rotation_limits_enabled(value);Refresh();});
                if(limitsEnabled)
                {
                    var minimum=bone.GetValueOrDefault("rotation_limits_min",Vector3.One*-180).AsVector3();
                    var maximum=bone.GetValueOrDefault("rotation_limits_max",Vector3.One*180).AsVector3();
                    Vector(workspace,parent,"Minimum (degrees)",minimum,value=>{editor.set_rotation_limits("rotation_limits_min",value);});
                    Vector(workspace,parent,"Maximum (degrees)",maximum,value=>{editor.set_rotation_limits("rotation_limits_max",value);});
                    Label(parent,"Limits clamp each local Euler axis. Use a narrow range on the hinge axis for mechanical joints.");
                }
                Label(parent,"MECHANICAL JOINT DRIVER");
                bool driverEnabled=bone.GetValueOrDefault("driver_enabled",false).AsBool();
                Toggle(parent,"Drive this bone from another",driverEnabled,value=>{editor.set_driver_property("driver_enabled",value);Refresh();});
                if(driverEnabled)
                {
                    int[] sourceIndices=Enumerable.Range(0,bones.Count).Where(index=>index!=editor.selected_bone).ToArray();
                    string[] sourceNames=sourceIndices.Select(index=>$"{index}: {bones[index].AsGodotDictionary()["name"].AsString()}").ToArray();
                    int driverSourceIndex=bone.GetValueOrDefault("driver_source",-1).AsInt32();
                    if(sourceNames.Length>0)
                    {
                        int sourcePosition=Array.IndexOf(sourceIndices,driverSourceIndex);
                        string selectedSource=sourceNames[sourcePosition>=0?sourcePosition:0];
                        Choice(parent,sourceNames,selectedSource,name=>{int position=Array.IndexOf(sourceNames,name);if(position>=0)editor.set_driver_property("driver_source",sourceIndices[position]);Refresh();});
                    }
                    else Label(parent,"Add another bone to choose a driver source.");
                    string[] axisNames={"X","Y","Z"};
                    int inputAxis=Math.Clamp(bone.GetValueOrDefault("driver_input_axis",0).AsInt32(),0,2);
                    int outputAxis=Math.Clamp(bone.GetValueOrDefault("driver_output_axis",0).AsInt32(),0,2);
                    string outputMode=bone.GetValueOrDefault("driver_output_mode","Rotation").AsString();
                    Choice(parent,new[]{"Rotation","Translation"},outputMode,name=>{editor.set_driver_property("driver_output_mode",name);Refresh();});
                    Choice(parent,new[]{"Input axis: X","Input axis: Y","Input axis: Z"},"Input axis: "+axisNames[inputAxis],name=>editor.set_driver_property("driver_input_axis",Array.IndexOf(new[]{"Input axis: X","Input axis: Y","Input axis: Z"},name)));
                    string prefix=outputMode=="Translation"?"Translation axis: ":"Rotation axis: ";
                    string[] outputAxes={prefix+"X",prefix+"Y",prefix+"Z"};
                    Choice(parent,outputAxes,outputAxes[outputAxis],name=>editor.set_driver_property("driver_output_axis",Array.IndexOf(outputAxes,name)));
                    Number(workspace,parent,"Input minimum (degrees)",bone.GetValueOrDefault("driver_input_min",-90.0).AsDouble(),-360,360,.1,value=>editor.set_driver_property("driver_input_min",value));
                    Number(workspace,parent,"Input maximum (degrees)",bone.GetValueOrDefault("driver_input_max",90.0).AsDouble(),-360,360,.1,value=>editor.set_driver_property("driver_input_max",value));
                    Number(workspace,parent,outputMode=="Translation"?"Output minimum (units)":"Output minimum (degrees)",bone.GetValueOrDefault("driver_output_min",0.0).AsDouble(),outputMode=="Translation"?-1000:-360,outputMode=="Translation"?1000:360,outputMode=="Translation"?.001:.1,value=>editor.set_driver_property("driver_output_min",value));
                    Number(workspace,parent,outputMode=="Translation"?"Output maximum (units)":"Output maximum (degrees)",bone.GetValueOrDefault("driver_output_max",outputMode=="Translation"?.25:90.0).AsDouble(),outputMode=="Translation"?-1000:-360,outputMode=="Translation"?1000:360,outputMode=="Translation"?.001:.1,value=>editor.set_driver_property("driver_output_max",value));
                    Label(parent,outputMode=="Translation"?"Maps the source bone's local angle range to this bone's linear travel range.":"Maps the source bone's local angle range to this bone's output angle range.");
                }
                Label(parent,"TEST JOINT BEND");string[] axes={"Bend X","Bend Y","Bend Z"};int testAxis=Math.Clamp(state.Get("test_axis").AsInt32(),0,2);
                Choice(parent,axes,axes[testAxis],value=>{state.Set("test_axis",Array.IndexOf(axes,value));Refresh();});
                Vector3 restRotation=bone["rest"].AsTransform3D().Basis.GetRotationQuaternion().GetEuler()*(180/Mathf.Pi);
                Vector3 currentRotation=bone.GetValueOrDefault("rotation",restRotation).AsVector3();
                var slider=new HSlider{MinValue=-150,MaxValue=150,Step=1,Value=Math.Clamp(currentRotation[testAxis]-restRotation[testAxis],-150,150),Editable=Session(workspace).Get("document").As<Resource>().Call("editable_component",armature).AsBool()};parent.AddChild(slider);
                var bendSession=Session(workspace);int bendBone=editor.selected_bone;string bendBoneId=bone.GetValueOrDefault("id","").AsString();bool bendActive=false;double lastBend=slider.Value;
                bool BendCurrent()
                {
                    if(!GodotObject.IsInstanceValid(workspace)||!workspace.IsInsideTree()||Session(workspace)!=bendSession||editor.rig()!=armature||editor.selected_bone!=bendBone||!bendSession.Get("document").As<Resource>().Call("editable_component",armature).AsBool())return false;
                    var currentBones=armature.Get("bones").AsGodotArray();
                    return (uint)bendBone<(uint)currentBones.Count&&currentBones[bendBone].AsGodotDictionary().GetValueOrDefault("id","").AsString()==bendBoneId;
                }
                bool BendCanBegin()
                {
                    if(!BendCurrent())return false;
                    if(bendSession.Get("_gesture").AsGodotDictionary().Count==0||bendSession.Call("_pending_source_valid").AsBool())return true;
                    workspace.Get("status").As<Label>().Text="Finish the current modeling gesture before testing a pose.";
                    return false;
                }
                slider.DragStarted+=()=>{if(!BendCanBegin())return;bendSession.Call("begin");if(!BendCurrent()){bendSession.Call("cancel");return;}bendActive=true;workspace.Set("_property_gesture",true);};
                slider.ValueChanged+=value=>{if(!BendCurrent()){slider.SetValueNoSignal(lastBend);return;}bool standalone=!bendActive;if(standalone){if(!BendCanBegin()){slider.SetValueNoSignal(lastBend);return;}bendSession.Call("begin");if(!BendCurrent()){bendSession.Call("cancel");slider.SetValueNoSignal(lastBend);return;}}var selected=Bone(editor);Vector3 rest=selected["rest"].AsTransform3D().Basis.GetRotationQuaternion().GetEuler()*(180/Mathf.Pi);Vector3 rotation=selected.GetValueOrDefault("rotation",rest).AsVector3();rotation[testAxis]=rest[testAxis]+(float)value;selected["rotation"]=RigJointLimits.Clamp(selected,rotation);lastBend=value;bendSession.EmitSignal("changed");if(standalone)bendSession.Call("commit","Test bone bend");};
                slider.DragEnded+=_=>{if(!bendActive)return;bendActive=false;bool current=BendCurrent();if(GodotObject.IsInstanceValid(workspace)&&Session(workspace)==bendSession)workspace.Set("_property_gesture",false);if(current)bendSession.Call("commit","Test bone bend");else if(GodotObject.IsInstanceValid(bendSession))bendSession.Call("cancel");};
                slider.TreeExiting+=()=>{if(!bendActive)return;bendActive=false;if(GodotObject.IsInstanceValid(workspace)&&Session(workspace)==bendSession)workspace.Set("_property_gesture",false);if(GodotObject.IsInstanceValid(bendSession))bendSession.Call("cancel");};
                Button(parent,"↺ Reset selected pose",()=>{editor.reset_pose(false);Refresh();});
                if (editor.mode is "Pose" or "Weight")
                    Button(parent, "Mirror pose", () => { editor.mirror_pose(); Refresh(); },
                        "Swap mirrored bone poses across the rig’s configured symmetry plane.");
            }
        }
        if(editor.mode=="Draw") {Label(parent,"DEPTH PLACEMENT");Choice(parent,new[]{"Inside mesh","Surface","View plane","XY","YZ","XZ"},tool.construction,value=>tool.construction=value);Number(workspace,parent,"Plane / depth",tool.depth,-10000,10000,.01,value=>tool.depth=value);}
        if(editor.mode=="Weight") weight_controls(workspace,state,parent);
        if ((editor.mode is "Pose" or "Weight") && armature is KiwiModelComponent editableRig && bones.Count > 0)
            AddDiagnosticPoses(workspace, parent, editableRig, Refresh);
        var row=new HBoxContainer();parent.AddChild(row);Button(row,"Save rig…",()=>state.Call("save_preset"));Button(row,"Load rig…",()=>state.Call("load_preset"));
        Toggle(parent,"Show skeleton",editor.show_bones,value=>{editor.show_bones=value;Refresh();});Toggle(parent,"Selected chain only",editor.only_chain,value=>{editor.only_chain=value;Refresh();});Toggle(parent,"Compare rest",tool.compare_rest,value=>{tool.compare_rest=value;Refresh();});
        parent.AddChild(new Label{AutowrapMode=TextServer.AutowrapMode.WordSmart,Text=editor.message,Modulate=new Color("a6bfd0")});
    }
    public void weight_controls(Control workspace,RefCounted state,VBoxContainer parent)
    {
        var editor=Editor(workspace);var tool=View(workspace);void Refresh()=>_toolbar.refresh(workspace);var armature=editor.rig();
        if(armature==null||armature.Get("bones").AsGodotArray().Count==0){Label(parent,"Draw or load bones before painting weights.");return;}
        Label(parent,"WEIGHT BRUSH");Choice(parent,new[]{"Brush","Select vertices","Select faces"},tool.weight_tool,value=>{tool.weight_tool=value;Refresh();});Choice(parent,new[]{"Add","Subtract","Replace","Smooth","Clear"},tool.brush_mode,value=>tool.brush_mode=value);
        Toggle(parent,"Mirror brush",editor.symmetry,value=>{editor.symmetry=value;Refresh();});
        if(editor.symmetry)
        {
            string[] axes={"X symmetry","Y symmetry","Z symmetry"};
            Choice(parent,axes,axes[Math.Clamp(editor.symmetry_axis,0,2)],value=>editor.symmetry_axis=Array.IndexOf(axes,value));
            Number(workspace,parent,"Mirror plane offset",editor.symmetry_offset,-10000,10000,.01,value=>editor.symmetry_offset=value);
            if(Bone(editor).GetValueOrDefault("mirror_id","").AsString().Length==0)
                Label(parent,"Unpaired bones mirror only when centered on the symmetry plane.");
        }
        double radiusStep=Math.Clamp(tool.brush_radius*.01,1e-30,.01);
        Number(workspace,parent,"Radius · Shift+wheel",tool.brush_radius,1e-30,100,radiusStep,value=>tool.brush_radius=value);Number(workspace,parent,"Strength",tool.brush_strength,.001,1,.01,value=>tool.brush_strength=value);
        if(tool.brush_mode=="Replace") Number(workspace,parent,"Target weight",tool.brush_value,0,1,.01,value=>tool.brush_value=value);Number(workspace,parent,"Region weight",tool.brush_value,0,1,.01,value=>tool.brush_value=value);
        Button(parent,"Assign selected region",()=>{tool.fill_region();Refresh();});Button(parent,"Clear region selection",()=>{tool.region.Clear();Refresh();});
        var regionLocks = new HBoxContainer();
        parent.AddChild(regionLocks);
        Button(regionLocks, "Lock region influence", () => SetRegionInfluenceLock(workspace, tool.region, true));
        Button(regionLocks, "Unlock region influence", () => SetRegionInfluenceLock(workspace, tool.region, false));
        Toggle(parent,"Paint selected vertices only",tool.selected_only,value=>tool.selected_only=value);Toggle(parent,"Paint hidden / back side",tool.paint_hidden,value=>tool.paint_hidden=value);
        string id=Bone(editor)["id"].AsString();bool locked=editor.meshes().Any(item=>item.Get("binding").As<Resource>() is Resource binding&&binding.Get("locked_bones").AsStringArray().Contains(id));
        var lockSession=Session(workspace);var lockDocument=lockSession.Get("document").As<Resource>();var lockRig=editor.rig();
        CheckButton? lockToggle=null;
        lockToggle=Toggle(parent,"Lock selected influence",locked,value=>
        {
            void Reject(){lockToggle?.SetPressedNoSignal(locked);}
            if(!GodotObject.IsInstanceValid(workspace)||Session(workspace)!=lockSession||
               lockSession.Get("document").As<Resource>()!=lockDocument||editor.rig()!=lockRig||!editor.can_edit_rig()) {Reject();return;}
            var session=lockSession;var bones=lockRig!.Get("bones").AsGodotArray();
            if((uint)editor.selected_bone>=(uint)bones.Count||bones[editor.selected_bone].AsGodotDictionary().GetValueOrDefault("id","").AsString()!=id) {Reject();return;}
            if(session.Get("_gesture").AsGodotDictionary().Count>0&&!session.Call("_pending_source_valid").AsBool())
            {workspace.Get("status").As<Label>().Text="Finish the current modeling gesture before changing weight locks.";Reject();return;}
            session.Call("_invoke_pending_source_cancel");
            if(session.Get("document").As<Resource>()!=lockDocument||editor.rig()!=lockRig||
               (uint)editor.selected_bone>=(uint)bones.Count||bones[editor.selected_bone].AsGodotDictionary().GetValueOrDefault("id","").AsString()!=id) {Reject();return;}
            var meshes=editor.meshes();session.Call("begin");
            foreach(var item in meshes)
            {var binding=item.Get("binding").As<Resource>();if(binding==null) continue;var ids=binding.Get("locked_bones").AsStringArray().ToList();if(value&&!ids.Contains(id)) ids.Add(id);else if(!value) ids.RemoveAll(key=>key==id);binding.Set("locked_bones",ids.ToArray());}
            session.Call("commit","Lock bone weights");
            locked=value;
        });
        Button(parent,"Adopt imported weights",()=>{editor.message=editor.adopt_imported();Refresh();});
        foreach(string action in new[]{"Fix Weights","Normalize","Mirror weights","Clear influence"}) Button(parent,action,()=>{editor.message=editor.cleanup(action);Refresh();},action=="Mirror weights"?"Copy from the selected bone's side to matching vertices across the symmetry plane. Other meshes bound to this armature can provide source weights.":"");
        Button(parent,"Validate skin weights",()=>{var errors=editor.meshes().Where(item=>item.Get("binding").As<Resource>()!=null).SelectMany(item=>item.Get("binding").As<Resource>().Call("validate",editor.rig()!).AsStringArray()).ToArray();editor.message=errors.Length==0?"Weights valid.":string.Join("\n",errors.Take(5));Refresh();});
        Button(parent, "Fix selected weights", () => { editor.message = editor.Cleanup("Fix Weights", tool.region); Refresh(); });
        Button(parent, "Match selected seam weights", () => { editor.message=editor.MatchSelectedSeamWeights(tool.region);Refresh(); },
            "Average selected coincident vertices on each mesh. Groups with incompatible locked weights are left unchanged.");
        Button(parent, "Mirror selected weights", () => { editor.message = editor.Cleanup("Mirror weights", tool.region); Refresh(); },
            "Copy from the selected bone's side to selected target vertices on the opposite side of the symmetry plane.");
        void ShowInfluenceCleanup(bool limitOnly)
        {
            var dialog = new ConfirmationDialog { Title = limitOnly ? "Limit Influences" : "Remove Tiny Influences", OkButtonText = "Apply" };
            var fields = new VBoxContainer { CustomMinimumSize = new Vector2(280, 0) };
            dialog.AddChild(fields);
            var limit = new SpinBox { Prefix = "Weight cutoff ", MinValue = 0, MaxValue = .25, Step = .001, Value = limitOnly ? 0 : .01 };
            var maximum = new SpinBox { Prefix = "Maximum influences ", MinValue = 1, MaxValue = 8, Step = 1, Value = 8 };
            var scope = new CheckButton { Text = "Selected region only", ButtonPressed = tool.region.Count > 0 };
            fields.AddChild(limit);
            limit.Visible = !limitOnly;
            fields.AddChild(maximum);
            fields.AddChild(scope);
            workspace.AddChild(dialog);
            var rig = editor.rig();
            dialog.Confirmed += () =>
            {
                if (editor.rig() == rig)
                {
                    editor.message = editor.Cleanup(limitOnly ? "Limit influences" : "Remove tiny influences",
                        scope.ButtonPressed ? tool.region : null, limit.Value, (int)maximum.Value);
                    Refresh();
                }
                dialog.QueueFree();
            };
            dialog.Canceled += dialog.QueueFree;
            dialog.CloseRequested += dialog.QueueFree;
            dialog.PopupCentered();
        }
        Button(parent, "Remove tiny influences…", () => ShowInfluenceCleanup(false));
        Button(parent, "Limit influences…", () => ShowInfluenceCleanup(true));
        Button(parent, "Select invalid weights", () => SelectWeightIssues(false));
        Button(parent, "Select abrupt weight changes…", () =>
        {
            var dialog = new ConfirmationDialog { Title = "Abrupt Weight Changes", OkButtonText = "Select vertices" };
            var fields = new VBoxContainer { CustomMinimumSize = new Vector2(300, 0) };
            dialog.AddChild(fields);
            var cutoff = new SpinBox { Prefix = "Change cutoff ", MinValue = .05, MaxValue = 2, Step = .05, Value = .8 };
            fields.AddChild(cutoff);
            fields.AddChild(new Label { Text = "Find adjacent vertices whose bone influence changes sharply. This highlights possible pinches and hard seams without modifying weights.", AutowrapMode = TextServer.AutowrapMode.WordSmart, CustomMinimumSize = new Vector2(300, 48) });
            workspace.AddChild(dialog);
            var currentRig = editor.rig();
            dialog.Confirmed += () =>
            {
                if (editor.rig() == currentRig)
                {
                    editor.message = SelectWeightDiscontinuities(editor, tool, (float)cutoff.Value);
                    Refresh();
                }
                dialog.QueueFree();
            };
            dialog.Canceled += dialog.QueueFree;
            dialog.CloseRequested += dialog.QueueFree;
            dialog.PopupCentered();
        }, "Select the vertices on both sides of sharp bone-weight transitions for quick inspection and correction.");
        Button(parent, "Select disconnected influences…", () =>
        {
            var dialog=new ConfirmationDialog {Title="Disconnected Bone Influences",OkButtonText="Select regions"};
            var fields=new VBoxContainer {CustomMinimumSize=new Vector2(300,0)};dialog.AddChild(fields);
            var cutoff=new SpinBox {Prefix="Minimum influence ",MinValue=.01,MaxValue=1,Step=.01,Value=.05};fields.AddChild(cutoff);
            var minimum=new SpinBox {Prefix="Minimum region vertices ",MinValue=1,MaxValue=10000,Step=1,Value=3};fields.AddChild(minimum);
            fields.AddChild(new Label {Text="Find smaller connected areas using the selected bone. The largest connected region on each mesh is treated as the main area; the tool only selects smaller regions meeting both thresholds.",AutowrapMode=TextServer.AutowrapMode.WordSmart,CustomMinimumSize=new Vector2(300,64)});
            workspace.AddChild(dialog);var currentRig=editor.rig();
            string boneId="";
            if(currentRig!=null)
            {
                using var bones=currentRig.Get("bones").AsGodotArray();
                if((uint)editor.selected_bone<(uint)bones.Count)
                    boneId=bones[editor.selected_bone].AsGodotDictionary().GetValueOrDefault("id","").AsString();
            }
            dialog.Confirmed+=()=>
            {
                if(currentRig!=null&&editor.rig()==currentRig&&boneId.Length>0)
                {
                    using var bones=currentRig.Get("bones").AsGodotArray();
                    if((uint)editor.selected_bone<(uint)bones.Count&&
                       bones[editor.selected_bone].AsGodotDictionary().GetValueOrDefault("id","").AsString()==boneId)
                    {editor.message=SelectDisconnectedInfluence(editor,tool,(float)cutoff.Value,(int)minimum.Value);Refresh();}
                }
                dialog.QueueFree();
            };
            dialog.Canceled+=dialog.QueueFree;dialog.CloseRequested+=dialog.QueueFree;dialog.PopupCentered();
        }, "Inspect smaller disconnected regions weighted to the current bone. Choose an influence cutoff and minimum island size; weights stay editable.");
        Button(parent, "Select isolated weight spikes…", () =>
        {
            var dialog = new ConfirmationDialog { Title = "Isolated Weight Spikes and Gaps", OkButtonText = "Select vertices" };
            var fields = new VBoxContainer { CustomMinimumSize = new Vector2(300, 0) };
            dialog.AddChild(fields);
            var weight = new SpinBox { Prefix = "Minimum weight ", MinValue = 0, MaxValue = 1, Step = .01, Value = .15 };
            var deviation = new SpinBox { Prefix = "Neighborhood deviation ", MinValue = .05, MaxValue = 1, Step = .01, Value = .25 };
            fields.AddChild(weight);
            fields.AddChild(deviation);
            fields.AddChild(new Label
            {
                Text = "Find vertices whose influence for a bone differs sharply from the average of connected neighbors. This selects likely paint speckles and holes without changing any weights.",
                AutowrapMode = TextServer.AutowrapMode.WordSmart,
                CustomMinimumSize = new Vector2(300, 60)
            });
            workspace.AddChild(dialog);
            var currentRig = editor.rig();
            dialog.Confirmed += () =>
            {
                if (editor.rig() == currentRig)
                {
                    editor.message = SelectWeightOutliers(editor, tool, (float)weight.Value, (float)deviation.Value);
                    Refresh();
                }
                dialog.QueueFree();
            };
            dialog.Canceled += dialog.QueueFree;
            dialog.CloseRequested += dialog.QueueFree;
            dialog.PopupCentered();
        }, "Select isolated high or low per-bone weights compared with connected neighbors. No weights are modified.");
        Button(parent, "Select distant influences…", () =>
        {
            var dialog = new ConfirmationDialog { Title = "Distant Influences", OkButtonText = "Select vertices" };
            var fields = new VBoxContainer { CustomMinimumSize = new Vector2(300, 0) };
            dialog.AddChild(fields);
            var weight = new SpinBox { Prefix = "Minimum weight ", MinValue = .01, MaxValue = 1, Value = .5, Step = .01 };
            var distance = new SpinBox { Prefix = "Distance multiplier ", MinValue = .25, MaxValue = 8, Value = 1, Step = .05 };
            fields.AddChild(weight);
            fields.AddChild(distance);
            workspace.AddChild(dialog);
            var currentRig = editor.rig();
            dialog.Confirmed += () =>
            {
                if (editor.rig() == currentRig) SelectWeightIssues(true, (float)weight.Value, (float)distance.Value);
                dialog.QueueFree();
            };
            dialog.Canceled += dialog.QueueFree;
            dialog.CloseRequested += dialog.QueueFree;
            dialog.PopupCentered();
        }, "Find vertices whose strongest influences lie outside their bones’ rest envelopes.");
        void SelectWeightIssues(bool distant, float minWeight = .5f, float distanceMultiplier = 1)
        {
            using var invalid = new Settings();
            var segments = new Dictionary<string, (Vector3 Head, Vector3 Tail, float Limit)>();
            if (distant && editor.rig() is { } rig)
            {
                using var bones = rig.Get("bones").AsGodotArray();
                var rest = _math.globals(bones, false);
                for (int i = 0; i < bones.Count; i++)
                {
                    using var bone = bones[i].AsGodotDictionary();
                    var head = rest[i].Origin;
                    var tail = _math.tail(bone, rest[i]);
                    float limit = Mathf.Max(.001f, Mathf.Max(3 * bone["radius"].AsSingle(), .75f * head.DistanceTo(tail))) * distanceMultiplier;
                    if (head.IsFinite() && tail.IsFinite() && float.IsFinite(limit))
                        segments[bone["id"].AsString()] = (head, tail, limit);
                }
            }
            int total = 0, invalidSurfaces = 0;
            var issueCounts = new Dictionary<string, int>();
            foreach (var mesh in editor.meshes())
            {
                if (mesh.Get("binding").As<KiwiRigBinding>() is not { rigid_bone_id: "", source_mesh: { } source } binding ||
                    binding.influence_count is not (4 or 8)) continue;
                string id = mesh.Get("id").AsString();
                int count = binding.influence_count;
                string[] boneIds = binding.bone_ids;
                var envelopes = distant ? boneIds.Select(bone => segments.GetValueOrDefault(bone)).ToArray() : null;
                for (int surface = 0; surface < source.GetSurfaceCount(); surface++)
                {
                    using var arrays = source.SurfaceGetArrays(surface);
                    var points = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                    int vertices = points.Length;
                    if (surface >= binding.indices.Count || surface >= binding.weights.Count)
                    {
                        invalidSurfaces++;
                        continue;
                    }
                    var ids = binding.indices[surface];
                    var weights = binding.weights[surface];
                    if (ids.Length != (long)vertices * count || ids.Length != weights.Length)
                    {
                        invalidSurfaces++;
                        continue;
                    }
                    for (int vertex = 0; vertex < vertices; vertex++)
                    {
                        string? weightIssue = RigBindingGeometry.VertexWeightError(ids, weights, count, boneIds.Length, vertex);
                        bool bad = weightIssue != null;
                        if (distant)
                        {
                            if (bad || envelopes == null) continue;
                            var point = binding.mesh_to_rig * points[vertex];
                            for (int slot = vertex * count, end = slot + count; slot < end; slot++)
                            {
                                if (weights[slot] < minWeight) continue;
                                var envelope = envelopes[ids[slot]];
                                if (envelope.Limit > 0 && point.DistanceSquaredTo(Geometry3D.GetClosestPointToSegment(
                                    point, envelope.Head, envelope.Tail)) > envelope.Limit * envelope.Limit)
                                {
                                    bad = true;
                                    break;
                                }
                            }
                        }
                        if (!bad) continue;
                        if (!distant && weightIssue != null)
                            issueCounts[weightIssue] = issueCounts.GetValueOrDefault(weightIssue) + 1;
                        if (++total <= 2048)
                            invalid[$"{id}:{surface}:{vertex}"] = new Settings { ["id"] = id, ["surface"] = surface, ["vertex"] = vertex };
                    }
                }
            }
            tool.region.Clear();
            if (invalid.Count > 0) tool.region.Merge(invalid);
            if (editor.session?.Get("document").As<Resource>() is { } regionDocument)
                RigPaintGeometry.ExpandSplitRegion(regionDocument,tool.region);
            string issue = distant ? "vertices with distant influences" : "vertices with invalid weights";
            editor.message = total == 0 ? $"No {issue} found." : $"Selected {invalid.Count:N0} of {total:N0} {issue}.";
            if(tool.region.Count>invalid.Count)editor.message+=$" Included {tool.region.Count-invalid.Count:N0} matching split-surface copies.";
            if (!distant && issueCounts.Count > 0)
                editor.message += " " + string.Join(", ", issueCounts.OrderByDescending(pair => pair.Value)
                    .Select(pair => $"{pair.Key}: {pair.Value:N0}")) + ".";
            if (invalidSurfaces > 0) editor.message += $" {invalidSurfaces:N0} surfaces need a new binding.";
            Refresh();
        }
    }

    private void SetRegionInfluenceLock(Control workspace, Settings region, bool locked)
    {
        var editor = Editor(workspace);
        if (Session(workspace) is not KiwiModelSession session || editor.rig() is not { } rig ||
            region.Count == 0) return;
        RigPaintGeometry.ExpandSplitRegion(session.document,region);
        string bone = Bone(editor)["id"].AsString();
        string rigId = rig.Get("id").AsString();
        session.action(locked ? "Lock region influence" : "Unlock region influence", Callable.From(() =>
        {
            var surfaceLengths = new Dictionary<(KiwiRigBinding Binding, int Surface), int>();
            foreach (var pair in region)
            {
                using var vertex = pair.Value.AsGodotDictionary();
                var item = session.document.component(vertex["id"].AsString());
                if (item?.binding is not KiwiRigBinding binding || item.skeleton_id != rigId ||
                    !session.document.editable_component(item) || Array.IndexOf(binding.bone_ids, bone) < 0) continue;
                int surface = vertex["surface"].AsInt32(), index = vertex["vertex"].AsInt32();
                if ((uint)surface >= (uint)binding.indices.Count || index < 0 || binding.influence_count <= 0) continue;
                if (!surfaceLengths.TryGetValue((binding, surface), out int length))
                    surfaceLengths[(binding, surface)] = length = binding.indices[surface].Length;
                if (((long)index + 1) * binding.influence_count > length) continue;
                var key = new Vector2I(surface, index);
                var values = binding.vertex_influence_locks.GetValueOrDefault(key, Array.Empty<string>()).AsStringArray();
                if (locked && Array.IndexOf(values, bone) < 0)
                    binding.vertex_influence_locks[key] = values.Append(bone).ToArray();
                else if (!locked && Array.IndexOf(values, bone) >= 0)
                {
                    var remaining = values.Where(id => id != bone).ToArray();
                    if (remaining.Length == 0) binding.vertex_influence_locks.Remove(key);
                    else binding.vertex_influence_locks[key] = remaining;
                }
            }
        }));
        _toolbar.refresh(workspace);
    }
}
