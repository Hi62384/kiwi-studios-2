using Godot;
using System;
using System.Collections.Generic;
using Settings=Godot.Collections.Dictionary;
using GArray=Godot.Collections.Array;
public partial class ActorInspectorOperations
{
    private readonly ActorSkeletonPoseOperations _bones=new();private readonly ActorTextSettingsOperations _textSettings=new();private readonly ActorFontPickerOperations _fonts=new();
    public void add_skeleton_editor(Control owner,Resource actor)
    {
        var values=actor.Get("values").AsGodotDictionary();var bones=values.GetValueOrDefault("rig_bones",new GArray()).AsGodotArray();var panel=section_page(owner,"Bone Pose","Properties");var diagnostics=new Label{Name="RigRefreshDiagnostics",AutowrapMode=TextServer.AutowrapMode.Word,Modulate=new Color("ffca80")};panel.AddChild(diagnostics);void SyncDiagnostics(){var raw=values.GetValueOrDefault("model_rig_unresolved_animation",default);string[] unresolved=raw.VariantType==Variant.Type.PackedStringArray?raw.AsStringArray():System.Array.Empty<string>();var orphaned=values.GetValueOrDefault("orphaned_bone_poses",new Settings()).AsGodotDictionary();diagnostics.Visible=unresolved.Length>0||orphaned.Count>0;diagnostics.Text="Some bone animation or poses could not be matched safely, or conflict with existing tracks. Their data is preserved; resolve the listed entries or restore the matching bones."+(unresolved.Length>0?"\n"+string.Join(", ",unresolved):"");}SyncDiagnostics();owner.Get("_updaters").AsGodotArray().Add(Callable.From(SyncDiagnostics));if(bones.Count==0){add_label(panel,"Import a rigged model to edit its bones.");return;}AddIkTip(owner,actor,bones);int selected=Math.Clamp(actor.GetMeta("editor_selected_bone",0).AsInt32(),0,bones.Count-1);var choose=new OptionButton{Name="RigBonePicker",SizeFlagsHorizontal=Control.SizeFlags.ExpandFill};foreach(var bone in bones)choose.AddItem(bone.AsGodotDictionary()["name"].AsString());choose.Select(selected);panel.AddChild(choose);choose.ItemSelected+=index=>{actor.SetMeta("editor_selected_bone",index);actor.SetMeta("editor_bone_mode",true);owner.CallDeferred("_rebuild_selected");};var model=Ui<RefCounted>(owner,"model");foreach(string channel in new[]{"position","rotation","scale"}){var heading=new HBoxContainer();panel.AddChild(heading);heading.AddChild(new Label{Text=channel.Capitalize(),SizeFlagsHorizontal=Control.SizeFlags.ExpandFill});var property=_properties.create("bone_"+channel,bones[selected].AsGodotDictionary()["name"].AsString()+" / "+channel.Capitalize(),channel=="scale"?Vector3.One:Vector3.Zero,true);add_keyframe_button(owner,heading,actor,property,_bones.path(actor,selected,channel),default);for(int i=0;i<3;i++){int axis=i;var row=new HBoxContainer();panel.AddChild(row);row.AddChild(new Label{Text=new[]{"X","Y","Z"}[axis],Modulate=new Color(new[]{"ee9e9e","9ed8b5","99bce8"}[axis])});var input=number(owner,_bones.value_at_playhead(model,actor,selected,channel)[axis],.01);input.Name=$"Bone_{channel}_{axis}";row.AddChild(input);var before=new Settings();Vector3 Changed(double value){var next=_bones.value_at_playhead(model,actor,selected,channel);next[axis]=(float)value;return next;}input.Connect("interaction_started",Callable.From(()=>before=_bones.capture(model,actor)));input.Connect("preview_changed",Callable.From<double>(value=>_bones.preview(model,actor,selected,channel,Changed(value))));input.Connect("drag_committed",Callable.From<double>(value=>{_bones.commit(model,before.Count>0?before:_bones.capture(model,actor),selected,new Settings{[channel]=Changed(value)},false);before=new Settings();}));input.Connect("drag_cancelled",Callable.From(()=>{if(before.Count>0){_bones.restore(model,before);before=new Settings();}}));input.ValueChanged+=value=>{if(!owner.Get("_syncing").AsBool())_bones.commit(model,_bones.capture(model,actor),selected,new Settings{[channel]=Changed(value)},false);};owner.Get("_updaters").AsGodotArray().Add(Callable.From(()=>input.SetValueNoSignal(_bones.value_at_playhead(model,actor,selected,channel)[axis])));}}var key=new Button{Text="◆ Key selected bone pose · I",Name="KeyBonePose"};panel.AddChild(key);key.Pressed+=()=>_bones.key_pose(model,actor,selected);var reset=new Button{Text="↺ Reset selected bone pose",Name="ResetBonePose",TooltipText="Restore the selected bone to its rest pose. Animated channels receive keys at the playhead."};panel.AddChild(reset);reset.Pressed+=()=>_bones.reset_pose(model,actor,selected);var keyAll=new Button{Text="◆ Key all bone poses",Name="KeyAllBonePoses",TooltipText="Key position, rotation and scale for every bone as one undoable action."};panel.AddChild(keyAll);keyAll.Pressed+=()=>_bones.key_all_poses(model,actor);if(actor is ActorData rig && model is ActorTimeline timeline)AddRigTransfer(owner,panel,rig,timeline);
    }
    private void AddIkTip(Control owner, Resource actor, GArray bones)
    {
        var definition = _definitions.get_definition(Ui<RefCounted>(owner, "registry"), "skeleton_rig");
        if (definition == null) return;
        var model = Ui<RefCounted>(owner, "model");
        var panel = section_page(owner, "Inverse Kinematics", "Properties");
        add_label(panel, "Two-bone chain tip");
        var picker = new OptionButton
        {
            Name = "RigIkTip",
            FitToLongestItem = false,
            TooltipText = "Choose the tip of a connected two-bone chain. The target and bend direction are relative to the rig."
        };
        picker.AddItem("Off");
        picker.SetItemMetadata(0, -1);
        for (int bone = 0; bone < bones.Count; bone++)
        {
            if (!RigTwoBoneReach.CanReach(bones, bone)) continue;
            picker.AddItem(bones[bone].AsGodotDictionary()["name"].AsString());
            picker.SetItemMetadata(picker.ItemCount - 1, bone);
        }
        picker.Disabled = picker.ItemCount == 1;
        panel.AddChild(picker);
        void Sync()
        {
            int tip = _data.get_value(actor, "ik_tip_bone", -1).AsInt32();
            for (int index = 0; index < picker.ItemCount; index++)
                if (picker.GetItemMetadata(index).AsInt32() == tip) { picker.Select(index); return; }
            picker.Select(0);
        }
        Sync();
        picker.ItemSelected += index => _timeline.edit_property(model, actor, definition, "ik_tip_bone", picker.GetItemMetadata((int)index));
        owner.Get("_updaters").AsGodotArray().Add(Callable.From(Sync));
        if (actor is ActorData data) AddRigChains(owner, data, bones);
    }
    public Button font_editor(Control owner,Control parent,string value,Variant callback)=>FontEditor(owner,parent,value,family=>Invoke(owner,callback,family));
    private Button FontEditor(Control owner,Control parent,string value,Action<string> commit)
    {
        var row=new HBoxContainer();parent.AddChild(row);var button=new Button{Name="SystemFontPicker",Text=value,Alignment=HorizontalAlignment.Left,SizeFlagsHorizontal=Control.SizeFlags.ExpandFill};button.AddThemeFontOverride("font",_textSettings.font(new Settings{[new StringName("font")]=value}));row.AddChild(button);var reset=new Button{Name="font_reset",Text="↺",TooltipText="Reset font",Visible=value!="Arial"};row.AddChild(reset);void Change(string family){button.Text=family;button.AddThemeFontOverride("font",_textSettings.font(new Settings{[new StringName("font")]=family}));reset.Visible=family!="Arial";commit(family);}reset.Pressed+=()=>Change("Arial");owner.Get("_updaters").AsGodotArray().Add(Callable.From(()=>reset.Visible=button.Text!="Arial"));button.Pressed+=()=>{var popup=new ActorFontPicker();button.AddChild(popup);var actor=owner.Get("_actor").As<Resource>();if(actor!=null)popup.Set("preview_text",_data.get_value(actor,"text","").ToString());_fonts.setup(popup,button.Text);popup.Connect("font_chosen",Callable.From<string>(Change));popup.PopupHide+=popup.QueueFree;popup.PopupCentered(new Vector2I(470,460));popup.Get("search").As<Control>().GrabFocus();};return button;
    }
}
