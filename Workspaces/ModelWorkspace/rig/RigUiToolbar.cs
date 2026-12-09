using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class RigUiToolbar : RefCounted
{
    internal static readonly string[] BindingMethods = { "Automatic", "Smooth", "Geodesic", "Heat diffusion", "Distance", "Envelope", "Rigid", "Transfer" };
    internal static Control Canvas(Control workspace)=>workspace.Get("canvas").As<Control>();
    internal static RigEditor Editor(Control workspace)=>Canvas(workspace).Get("rig_tool").As<RefCounted>().Get("editor").As<RefCounted>().Get("_native").As<RigEditor>();
    internal static Button Button(Node parent,string title,Action action,string hint="")
    {var button=new Button {Text=title,TooltipText=hint,CustomMinimumSize=new Vector2(0,28)};parent.AddChild(button);button.Pressed+=action;return button;}
    internal static void Label(Node parent,string title)
    {var label=new Label{Text=title};label.AddThemeColorOverride("font_color",new Color("7ddcc4"));parent.AddChild(label);}
    internal static OptionButton Choice(Node parent,string[] options,string current,Action<string> changed)
    {var input=new OptionButton{SizeFlagsHorizontal=Control.SizeFlags.ExpandFill,ClipText=true};foreach(string title in options) input.AddItem(title);input.Select(Math.Max(0,Array.IndexOf(options,current)));parent.AddChild(input);input.ItemSelected+=index=>changed(input.GetItemText((int)index));return input;}
    internal static CheckButton Toggle(Node parent,string title,bool enabled,Action<bool> changed)
    {var control=new CheckButton{Text=title,ButtonPressed=enabled};parent.AddChild(control);control.Toggled+=value=>changed(value);return control;}
    public void refresh(Control workspace) {workspace.Set("_refresh_pending",true);Canvas(workspace).Call("request_sync");}
    public void set_mode(Control workspace,string value)
    {
        var canvas=Canvas(workspace);canvas.Call("start_creation","");canvas.Call("cancel_sculpt");
        if(canvas.Get("_extruding").AsBool())canvas.Call("finish_extrusion",true);
        else if(canvas.Get("_drag").AsBool())canvas.Call("finish_transform",true);
        canvas.Get("rig_tool").As<RefCounted>().Call("finish",true);canvas.Set("sculpt","");canvas.Set("push_pull",false);var editor=Editor(workspace);editor.mode=value;editor.enabled=true;
        if(value=="Draw"&&editor.rig()==null) editor.empty_rig();if(value=="Pose") canvas.Set("tool","Rotate");refresh(workspace);canvas.GrabFocus();
    }
    public void quick_rig(Control workspace,RefCounted state)
    {
        var popup=new PopupPanel{Name="QuickRig"};workspace.AddChild(popup);var column=new VBoxContainer{CustomMinimumSize=new Vector2(340,180)};popup.AddChild(column);Label(column,"QUICK RIG   /   Create → Bind → Pose");
        var editorForSuggestion = Editor(workspace);
        bool hasSelectedMesh = editorForSuggestion.selected_meshes().Count > 0;
        string suggestion=editorForSuggestion.suggest_template();
        string autoRigHint=!hasSelectedMesh
            ? "Select an editable mesh component first. Manual bone drawing and templates can still create a rig without a mesh."
            : suggestion.Length>0
            ? $"A bounded silhouette check suggests {suggestion}. Fits that editable template to nearby surface samples; inspect and adjust before binding."
            : "No body plan passed the geometry checks. Fits an editable flexible chain to the selected geometry, following a clear folded path when possible; no anatomy guess is made.";
        var autoRig = Button(column,suggestion.Length>0?$"✦ Auto Rig · {suggestion}":"✦ Auto Rig · fitted chain",()=>
        {
            var editor=Editor(workspace);
            if(suggestion.Length>0)editor.create_suggested_template(state.Get("chain_count").AsInt32(),suggestion);
            else editor.create("Flexible chain",state.Get("chain_count").AsInt32());
            popup.Hide();refresh(workspace);
        },autoRigHint);
        autoRig.Disabled = !hasSelectedMesh;
        Button(column,"◇ Choose rig template…",()=>{popup.Hide();templates(workspace,state);});
        Button(column,"✎ Draw bones in viewport",()=>{popup.Hide();set_mode(workspace,"Draw");});
        Button(column,"↳ Attach existing rig",()=>{popup.Hide();AttachExisting(workspace,state);});
        popup.PopupHide+=popup.QueueFree;popup.PopupCentered(new Vector2I(370,230));
    }
    private void AttachExisting(Control workspace, RefCounted state)
    {
        var session = workspace.Get("session").As<RefCounted>();
        var document = session.Get("document").As<Resource>();
        var editor = Editor(workspace);
        var popup = new PopupPanel { Name = "AttachExistingRig" };
        workspace.AddChild(popup);
        var fields = new VBoxContainer { CustomMinimumSize = new Vector2(280, 0) };
        popup.AddChild(fields);
        var rigs = new OptionButton { Name = "ExistingArmature", FitToLongestItem = false };
        fields.AddChild(rigs);
        foreach (var entry in document.Get("components").AsGodotArray())
        {
            if (entry.As<Resource>() is not { } item || !item.Get("is_skeleton").AsBool() ||
                item.Get("bones").AsGodotArray().Count == 0) continue;
            string id = item.Get("id").AsString();
            rigs.AddItem(item.Get("title").AsString());
            rigs.SetItemMetadata(rigs.ItemCount - 1, id);
            if (id == editor.rig_id) rigs.Select(rigs.ItemCount - 1);
        }
        if (rigs.ItemCount == 0)
        {
            rigs.AddItem("No armatures with bones in this model");
            rigs.Disabled = true;
        }
        Choice(fields, BindingMethods, state.Get("method").AsString(),
            value => state.Set("method", value));
        var bind = Button(fields, "Bind selected meshes", () =>
        {
            if (session.Get("document").As<Resource>() != document || editor.selected_meshes().Count == 0) return;
            string id = rigs.GetItemMetadata(rigs.Selected).AsString();
            if (document.Call("component", id).As<Resource>() is not { } rig ||
                rig.Get("bones").AsGodotArray().Count == 0) return;
            editor.rig_id = id;
            editor.enabled = true;
            popup.Hide();
            state.Call("bind_async", state.Get("method"));
            refresh(workspace);
        });
        bind.Disabled = editor.busy || rigs.Disabled || editor.selected_meshes().Count == 0;
        Button(fields, "Load rig preset…", () => { popup.Hide(); state.Call("load_preset"); });
        popup.PopupHide += popup.QueueFree;
        popup.PopupCentered();
    }
    public void templates(Control workspace,RefCounted state)
    {
        var popup=new PopupPanel{Name="RigTemplates"};workspace.AddChild(popup);var column=new VBoxContainer{CustomMinimumSize=new Vector2(350,350)};popup.AddChild(column);Label(column,"RIG TEMPLATES · approximate fitting");
        var count=new SpinBox{MinValue=1,MaxValue=64,Value=state.Get("chain_count").AsInt32(),Prefix="Chain joints / limb segments ",TooltipText="Controls flexible-chain joint count and spider/insect limb articulation. Arthropod templates cap at 12 segments per limb."};column.AddChild(count);
        var scroll=new ScrollContainer{CustomMinimumSize=new Vector2(0,290)};column.AddChild(scroll);var list=new VBoxContainer{SizeFlagsHorizontal=Control.SizeFlags.ExpandFill};scroll.AddChild(list);
        foreach(var category in RigTemplates.Categories)
        {Label(list,category.Key.ToUpperInvariant());foreach(string kind in category.Value) Button(list,kind,()=>{state.Set("chain_count",(int)count.Value);Editor(workspace).create(kind,(int)count.Value);popup.Hide();refresh(workspace);});}
        popup.PopupHide+=popup.QueueFree;popup.PopupCentered(new Vector2I(390,440));
    }
    public void more_menu(Control workspace,RefCounted state)
    {
        string[] options={"Extrude connected bone","Select parent bone","Select first child","Select children","Select chain","Select ancestors","Disconnect joint","Connect to parent","Insert joint","Duplicate chain","Mirror chain","Unparent bone","Delete bone","Reset entire pose","Copy pose from rig…","Save rig preset","Load rig preset","Detach selected meshes","Leave rigging"};
        workspace.Call("_choice_menu","RIG OPERATIONS",new Godot.Collections.Array(options.Select(value=>Variant.From(value))),Callable.From<string>(value=>
        {
            var editor=Editor(workspace);var armature=editor.rig();var bones=armature?.Get("bones").AsGodotArray();
            switch(value)
            {
                case "Extrude connected bone":
                    if(bones!=null&&bones.Count>0){set_mode(workspace,"Draw");var tool=Canvas(workspace).Get("rig_tool").As<RefCounted>().Get("_native").As<RigViewport>();tool.chain_parent=editor.selected_bone;tool.chain=new RigMath().tail(bones[tool.chain_parent].AsGodotDictionary(),tool.world_bones()[tool.chain_parent]);}break;
                case "Select parent bone": if(bones!=null&&bones.Count>0){int parent=bones[editor.selected_bone].AsGodotDictionary()["parent"].AsInt32();if(parent>=0&&parent<bones.Count)editor.select_only(parent);}break;
                case "Select first child": if(bones!=null) for(int i=0;i<bones.Count;i++) if(bones[i].AsGodotDictionary()["parent"].AsInt32()==editor.selected_bone){editor.select_only(i);break;}break;
                case "Select children": editor.select_hierarchy("children");break;
                case "Select chain": editor.select_hierarchy("descendants");break;
                case "Select ancestors": editor.select_hierarchy("ancestors");break;
                case "Disconnect joint": editor.disconnect_joint();break;
                case "Connect to parent": if(bones!=null&&bones.Count>0) editor.parent(bones[editor.selected_bone].AsGodotDictionary()["parent"].AsInt32(),true);break;
                case "Insert joint": editor.insert_joint();break;
                case "Duplicate chain": editor.duplicate_chain(false);break;
                case "Mirror chain": editor.duplicate_chain(true);break;
                case "Unparent bone": editor.parent(-1,false);break;
                case "Delete bone": editor.delete_bone();break;
                case "Reset entire pose": editor.reset_pose(true);break;
                case "Copy pose from rig…": CopyPoseDialog(workspace); return;
                case "Save rig preset": state.Call("save_preset");break;
                case "Load rig preset": state.Call("load_preset");break;
                case "Detach selected meshes": editor.detach();break;
                case "Leave rigging": editor.enabled=false;break;
            }
            refresh(workspace);
        }));
    }

    private void CopyPoseDialog(Control workspace)
    {
        if (workspace is not KiwiModelWorkspace model || Editor(workspace).rig() is not KiwiModelComponent target) return;
        var session = model.session;
        var document = session.document;
        if (!document.editable_component(target))
        {
            Editor(workspace).message = "Unlock the destination rig before copying a pose.";
            refresh(workspace);
            return;
        }
        var donors = document.components.Where(item => item != target && item.is_skeleton && item.bones.Count > 0).ToArray();
        if (donors.Length == 0)
        {
            Editor(workspace).message = "Add a second rig to copy its pose.";
            refresh(workspace);
            return;
        }
        var dialog = new ConfirmationDialog { Name = "CopyRigPose", Title = "Copy Pose to " + target.title, OkButtonText = "Copy pose" };
        workspace.AddChild(dialog);
        var fields = new VBoxContainer { CustomMinimumSize = new Vector2(285, 0) };
        dialog.AddChild(fields);
        var source = new OptionButton { FitToLongestItem = false, TooltipText = "Matches bones by name" };
        foreach (var donor in donors) source.AddItem(donor.title);
        fields.AddChild(source);
        int selectedBone=Editor(workspace).selected_bone;
        var scope=new OptionButton {TooltipText="Choose which bones on the destination rig receive the copied pose."};
        foreach(string label in new[]{"All destination bones","Selected bone","Selected bone and descendants"})scope.AddItem(label);
        fields.AddChild(scope);
        Dictionary<int,int>? explicitMap=null;
        var mappingStatus=new Label {Text="Automatic matching can be overridden with a saved rig map."};fields.AddChild(mappingStatus);
        Button(fields,"Load saved retarget map…",()=>
        {
            if(source.Selected<0||source.Selected>=donors.Length)return;
            var donor=donors[source.Selected];
            using var property=ActorProperty.create("rig_mapping_asset","Rig mapping","");
            property.options["extensions"]=new[]{"tres","res"};property.options["native_resource_types"]=new[]{nameof(KiwiRigRetargetMap)};
            var picker=ActorProjectFilePicker.open(dialog,property,"Choose rig mapping",false);
            picker.Connect(ActorProjectFilePicker.SignalName.finished,Callable.From<string>(path=>
            {
                if(!ProjectFileThumbnailRequest.Current(dialog)||path.Length==0||path==ActorProjectFilePicker.EMPTY_RESOURCE)return;
                if(source.Selected<0||source.Selected>=donors.Length||donors[source.Selected]!=donor||
                    model.session!=session||session.document!=document||Editor(workspace).rig()!=target)
                {mappingStatus.Text="The source or destination rig changed. Reopen Copy Pose and load the mapping again.";return;}
                using var asset=ResourceLoader.Load<KiwiRigRetargetMap>(ProjectSettings.LocalizePath(path),cacheMode:ResourceLoader.CacheMode.IgnoreDeep);
                if(asset==null||asset.source_paths.Length==0||asset.source_paths.Length!=asset.target_paths.Length)
                {mappingStatus.Text="This map has no portable bone paths. Save a path-based map from Scene Workspace.";return;}
                var sourcePaths=RigPoseTransfer.Paths(donor);var targetPaths=RigPoseTransfer.Paths(target);
                var sourceLookup=sourcePaths.Select((value,index)=>(value,index)).Where(pair=>pair.value.Length>0).ToDictionary(pair=>pair.value,pair=>pair.index,StringComparer.Ordinal);
                var targetLookup=targetPaths.Select((value,index)=>(value,index)).Where(pair=>pair.value.Length>0).ToDictionary(pair=>pair.value,pair=>pair.index,StringComparer.Ordinal);
                string[] sourceNames=donor.bones.Select(bone=>bone.GetValueOrDefault("name","").AsString().Trim()).ToArray();
                string[] targetNames=target.bones.Select(bone=>bone.GetValueOrDefault("name","").AsString().Trim()).ToArray();
                int UniqueName(string candidate,string[] names,bool normalize)
                {
                    string key=normalize?RigBoneNames.Normalized(candidate):candidate.Trim();if(key.Length==0)return -1;
                    int found=-1;for(int i=0;i<names.Length;i++)
                    {string current=normalize?RigBoneNames.Normalized(names[i]):names[i].Trim();if(!string.Equals(key,current,StringComparison.OrdinalIgnoreCase))continue;if(found>=0)return -1;found=i;}
                    return found;
                }
                var map=new Dictionary<int,int>();var usedSources=new HashSet<int>();int missing=0;
                for(int i=0;i<asset.source_paths.Length;i++)
                {
                    int sourceIndex=!string.IsNullOrEmpty(asset.source_paths[i])&&sourceLookup.TryGetValue(asset.source_paths[i],out int bySourcePath)?bySourcePath:-1;
                    int targetIndex=!string.IsNullOrEmpty(asset.target_paths[i])&&targetLookup.TryGetValue(asset.target_paths[i],out int byTargetPath)?byTargetPath:-1;
                    if(i<asset.source_names.Length&&sourceIndex<0)sourceIndex=UniqueName(asset.source_names[i],sourceNames,false);
                    if(i<asset.target_names.Length&&targetIndex<0)targetIndex=UniqueName(asset.target_names[i],targetNames,false);
                    if(i<asset.source_names.Length&&sourceIndex<0)sourceIndex=UniqueName(asset.source_names[i],sourceNames,true);
                    if(i<asset.target_names.Length&&targetIndex<0)targetIndex=UniqueName(asset.target_names[i],targetNames,true);
                    if(sourceIndex<0||targetIndex<0||map.ContainsKey(targetIndex)||!usedSources.Add(sourceIndex)){missing++;continue;}
                    map[targetIndex]=sourceIndex;
                }
                if(map.Count==0){explicitMap=null;mappingStatus.Text="No saved bone paths matched these rigs. Automatic matching will be used.";return;}
                explicitMap=map;
                mappingStatus.Text=$"Loaded {map.Count} explicit bone pairs"+(missing>0?$"; {missing} paths did not match and will use automatic matching.":".");
            }));
        },"Uses stable hierarchy paths from a saved Scene Workspace retarget map; unmapped bones retain automatic matching.");
        var manual=new OptionButton {FitToLongestItem=false,Disabled=true,TooltipText="Choose the source bone for the selected destination bone, or use automatic matching. Branches match unambiguous children."};
        fields.AddChild(manual);
        void RefreshSourceBones()
        {
            manual.Clear();manual.AddItem("Automatic bone matching");
            if(source.Selected>=0&&source.Selected<donors.Length)
                foreach(var bone in donors[source.Selected].bones)manual.AddItem(bone["name"].AsString());
            manual.Select(0);
        }
        RefreshSourceBones();source.ItemSelected+=_=>{explicitMap=null;mappingStatus.Text="Automatic matching can be overridden with a saved rig map.";RefreshSourceBones();};scope.ItemSelected+=_=>manual.Disabled=scope.Selected==0;
        var root = new CheckButton { Text = "Include root movement" };
        var joint = new CheckButton { Text = "Include joint translation", TooltipText = "Copy rest-relative joint movement, scaled to the target bone length." };
        var scale = new CheckButton { Text = "Include scale" };
        var influence=new SpinBox {Prefix="Pose influence ",MinValue=0,MaxValue=1,Step=.01,Value=1,TooltipText="Blend from the current destination pose to the copied pose."};
        fields.AddChild(root);
        fields.AddChild(joint);
        fields.AddChild(scale);
        fields.AddChild(influence);
        var normalize = new CheckButton { Text = "Match imported bone names", ButtonPressed = true,
            TooltipText = "Matches unique names despite common prefixes, anatomical synonyms, or left/right naming order. Ambiguous names are skipped." };
        fields.AddChild(normalize);
        Button(fields,"Save mapping file…",async() =>
        {
            if(source.Selected<0||source.Selected>=donors.Length){mappingStatus.Text="Choose a source rig first.";return;}
            if(scope.Selected>0&&selectedBone<0){mappingStatus.Text="Select a destination bone before saving this scoped mapping.";return;}
            var donor=donors[source.Selected];
            if(model.session!=session||session.document!=document||Editor(workspace).rig()!=target)
            {mappingStatus.Text="The destination rig changed. Reopen Copy Pose before saving.";return;}
            int sourceBone=scope.Selected>0?manual.Selected-1:-1;
            var poses=RigPoseTransfer.Build(donor,target,root.ButtonPressed,scale.ButtonPressed,normalize.ButtonPressed,
                joint.ButtonPressed,sourceBone>=0?selectedBone:-1,sourceBone,scope.Selected==2&&sourceBone>=0,explicitMap);
            HashSet<int>? scopedTargets=scope.Selected switch
            {
                1=>new[]{selectedBone}.ToHashSet(),
                2=>new RigMath().descendants(target,selectedBone).ToHashSet(),
                _=>null
            };
            var pairs=poses.Where(pose=>scopedTargets==null||scopedTargets.Contains(pose.Bone))
                .Select(pose=>(Source:pose.SourceBone,Target:pose.Bone)).Distinct().OrderBy(pair=>pair.Target).ToArray();
            if(pairs.Length==0){mappingStatus.Text="No usable bone pairs were found to save.";return;}
            string[] donorPaths=RigPoseTransfer.Paths(donor),recipientPaths=RigPoseTransfer.Paths(target);
            string[] donorNames=donor.bones.Select(bone=>bone.GetValueOrDefault("name","").AsString().Trim()).ToArray();
            string[] recipientNames=target.bones.Select(bone=>bone.GetValueOrDefault("name","").AsString().Trim()).ToArray();
            if(pairs.Any(pair=>pair.Source<0||pair.Source>=donorPaths.Length||pair.Target<0||pair.Target>=recipientPaths.Length||
                donorPaths[pair.Source].Length==0||recipientPaths[pair.Target].Length==0))
            {mappingStatus.Text="Mapped bones need unique named hierarchy paths to save a portable file.";return;}
            string sourceTopology=RigPoseTransfer.TopologySignature(donor),targetTopology=RigPoseTransfer.TopologySignature(target);
            using var asset=new KiwiRigRetargetMap
            {
                source_signature=sourceTopology,target_signature=targetTopology,
                source_bones=pairs.Select(pair=>pair.Source).ToArray(),target_bones=pairs.Select(pair=>pair.Target).ToArray(),
                source_paths=pairs.Select(pair=>donorPaths[pair.Source]).ToArray(),target_paths=pairs.Select(pair=>recipientPaths[pair.Target]).ToArray(),
                source_names=pairs.Select(pair=>donorNames[pair.Source]).ToArray(),target_names=pairs.Select(pair=>recipientNames[pair.Target]).ToArray()
            };
            var answer=await GodotRequest.Resolve(dialog,ActorProjectResourceSaveDialog.pick(dialog,"Save rig mapping",target.title+" Mapping","tres",false,new[]{"tres","res"},asset));
            if(!ProjectFileThumbnailRequest.Current(dialog)||answer.VariantType!=Variant.Type.Dictionary)return;
            using var selection=answer.AsGodotDictionary();if(selection.GetValueOrDefault("cancelled",true).AsBool())return;
            if(source.Selected<0||source.Selected>=donors.Length||donors[source.Selected]!=donor||
                model.session!=session||session.document!=document||Editor(workspace).rig()!=target||
                sourceTopology!=RigPoseTransfer.TopologySignature(donor)||targetTopology!=RigPoseTransfer.TopologySignature(target))
            {mappingStatus.Text="The source or destination rig changed while choosing a file.";return;}
            var error=ResourceSaver.Save(asset,selection["path"].AsString());
            mappingStatus.Text=error==Error.Ok?$"Saved {pairs.Length} bone pairs.":$"Could not save mapping ({error}).";
            if(error==Error.Ok)LocalProjectFilesystem.update_root_folder();
        },"Save the current automatic/manual correspondence as a reusable, path-based rig map.");
        string targetId = target.id;
        dialog.Confirmed += () =>
        {
            if (source.Selected >= 0 && model.session == session && session.document == document)
            {
                var editor = Editor(workspace);
                if(influence.Value<=0){editor.message="Pose influence is zero; no changes were made.";refresh(workspace);dialog.QueueFree();return;}
                int[]? selected=scope.Selected switch {1=>new[]{selectedBone},2=>new RigMath().descendants(target,selectedBone),_=>null};
                int sourceBone=scope.Selected>0?manual.Selected-1:-1;
                int count = editor.CopyPose(donors[source.Selected].id, targetId, root.ButtonPressed, scale.ButtonPressed, normalize.ButtonPressed,joint.ButtonPressed,selected,sourceBone>=0?selectedBone:-1,sourceBone,scope.Selected==2&&sourceBone>=0,(float)influence.Value,explicitMap);
                int missing = Math.Max(0, (selected?.Length??target.bones.Count) - count);
                editor.message = count > 0 ? $"Copied pose to {count} bones." +
                    (missing > 0 ? $" {missing} target bones were unmatched or unusable." : "") : "No usable bone pairs matched. Add semantic roles or create an explicit map.";
                refresh(workspace);
            }
            dialog.QueueFree();
        };
        dialog.Canceled += dialog.QueueFree;
        dialog.PopupCentered();
    }
    public void build_context(Control workspace,RefCounted state,HBoxContainer parent)
    {
        string[] modes={"Draw","Edit","Pose","Weight","Envelope"},titles={"✎ Draw","◇ Edit","↻ Pose","◉ Weight","◯ Envelope"};var editor=Editor(workspace);
        for(int i=0;i<modes.Length;i++){string mode=modes[i];var control=Button(parent,titles[i],()=>set_mode(workspace,mode));control.ToggleMode=true;control.ButtonPressed=editor.mode==mode;}
        if (editor.mode == "Pose")
        {
            var reach = Toggle(parent, "Reach", editor.reach_pose, enabled =>
            {
                editor.reach_pose = enabled;
                if (enabled)
                    Canvas(workspace).Get("rig_tool").As<RefCounted>().Set("compare_rest", false);
                refresh(workspace);
                Canvas(workspace).GrabFocus();
            });
            reach.TooltipText = "Drag a connected bone’s tip to pose its two-bone chain.";
        }
        Button(parent,"↳ Bind",()=>state.Call("bind_async",state.Get("method")),"Bind selected mesh components without joining them");
        var input=Choice(parent,BindingMethods,state.Get("method").AsString(),value=>state.Set("method",value));input.CustomMinimumSize=new Vector2(110,0);
        input.TooltipText = "Automatic uses Smooth, or Heat diffusion for elongated meshes aligned to a deforming bone chain; line, point, and mixed-surface components use rigid attachment. Transfer copies weights from the last selected soft-bound mesh.";
        Button(parent,"⋯",()=>state.Call("more_menu"));
        if(editor.busy) Button(parent,"Cancel weighting",()=>{var job=state.Get("job").As<RigWeightJob>();job?.cancel();});
    }
}
