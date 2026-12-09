using Godot;
using System;
using System.Collections.Generic;
using System.Linq;

public partial class ActorInspectorOperations
{
    private sealed record AnimationChoice(AnimationPlayer Player, Animation Animation, string Label);
    private sealed record ImportBone(ulong SkeletonId, string SkeletonName, int BoneIndex, string BoneName,
        int SuggestedTargetIndex);

    private static IEnumerable<T> Descendants<T>(Node node) where T : Node
    {
        if (node is T match) yield return match;
        foreach (Node child in node.GetChildren())
            foreach (T descendant in Descendants<T>(child)) yield return descendant;
    }

    private static ImportBone[] ImportBones(Node sceneRoot, AnimationPlayer player, Animation animation, ActorData target)
    {
        Node? animationRoot = player.GetNodeOrNull<Node>(player.RootNode);
        if (animationRoot == null) return Array.Empty<ImportBone>();
        var bones = new Dictionary<(ulong Skeleton, int Bone), ImportBone>();
        var suggestions = new Dictionary<ulong, Dictionary<int, int>>();
        for (int track = 0; track < animation.GetTrackCount(); track++)
        {
            if (!animation.TrackIsEnabled(track)) continue;
            var type = animation.TrackGetType(track);
            if (type is not (Animation.TrackType.Value or Animation.TrackType.Position3D or
                Animation.TrackType.Rotation3D or Animation.TrackType.Scale3D)) continue;
            NodePath path = animation.TrackGetPath(track);
            if(!ActorRigAnimationTransfer.TryResolveBoneTrack(animationRoot,path,type,out var skeleton,out int boneIndex,out _,out _))continue;
            var key = (skeleton.GetInstanceId(), boneIndex);
            if (!suggestions.TryGetValue(key.Item1, out var automatic))
                suggestions[key.Item1] = automatic = ActorRigAnimationTransfer.DefaultMapForSkeleton(skeleton, target);
            bones.TryAdd(key, new ImportBone(key.Item1, skeleton.Name.ToString(), boneIndex,
                skeleton.GetBoneName(boneIndex).ToString(), automatic.GetValueOrDefault(boneIndex, -1)));
        }
        return bones.Values.OrderBy(bone => bone.SkeletonName, StringComparer.Ordinal)
            .ThenBy(bone => bone.BoneIndex).ToArray();
    }

    private static void AddRigTransfer(Control owner, VBoxContainer parent, ActorData target, ActorTimeline timeline)
    {
        var import = new Button { Text = "Import AnimationPlayer…", Name = "ImportRigAnimation" };
        parent.AddChild(import);
        var open = new Button { Text = "Copy animation from rig…", Name = "CopyRigAnimation" };
        parent.AddChild(open);
        var status = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart, Visible = false };
        parent.AddChild(status);
        import.Pressed += () =>
        {
            var chooser = new FileDialog
            {
                Title = "Choose a scene with an AnimationPlayer",
                Access = FileDialog.AccessEnum.Resources,
                FileMode = FileDialog.FileModeEnum.OpenFile,
                Filters = new[] { "*.tscn, *.scn, *.glb, *.gltf ; Scenes and 3D model files" }
            };
            owner.AddChild(chooser);
            chooser.FileSelected += path =>
            {
                chooser.QueueFree();
                if (!GodotObject.IsInstanceValid(owner) || !timeline.actors.Contains(target)) return;
                PackedScene? packed;
                try { packed = ResourceLoader.Load<PackedScene>(path); }
                catch (Exception exception) { status.Text = "Could not load source scene: " + exception.Message; status.Show(); return; }
                if (packed == null) { status.Text = "The selected file is not an importable scene."; status.Show(); return; }
                Node? instance;
                try { instance = packed.Instantiate(); }
                catch (Exception exception) { status.Text = "Could not inspect source scene: " + exception.Message; status.Show(); return; }
                if (instance == null) { status.Text = "The selected scene could not be instantiated."; status.Show(); return; }
                var choices = new List<AnimationChoice>();
                foreach (var player in Descendants<AnimationPlayer>(instance))
                    foreach (StringName animationName in player.GetAnimationList())
                    {
                        var animation = player.GetAnimation(animationName);
                        if (animation != null) choices.Add(new AnimationChoice(player, animation,
                            $"{player.Name} / {animationName}"));
                    }
                if (choices.Count == 0)
                {
                    instance.Free(); status.Text = "No AnimationPlayer clips were found in that scene."; status.Show(); return;
                }
                var dialog = new ConfirmationDialog { Title = "Import AnimationPlayer clip", OkButtonText = "Import tracks" };
                owner.AddChild(dialog);
                var form = new VBoxContainer { CustomMinimumSize = new Vector2(460, 0) };
                dialog.AddChild(form);
                form.AddChild(new Label { Text = "Animation clip" });
                var picker = new OptionButton { FitToLongestItem = false, SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                foreach (var choice in choices) picker.AddItem(choice.Label);
                picker.Select(0); form.AddChild(picker);
                var rate = new SpinBox { Prefix = "Sample ", Suffix = " / s", MinValue = 1, MaxValue = 240,
                    Step = 1, Value = 60, TooltipText = "Linear and cubic source curves are sampled before conversion to timeline keys." };
                form.AddChild(rate);
                var mappingToggle = new CheckButton { Text = "Show bone mapping overrides",
                    TooltipText = "Automatic matches remain active unless you choose a specific target bone." };
                form.AddChild(mappingToggle);
                var mappingScroll = new ScrollContainer { CustomMinimumSize = new Vector2(460, 190), Visible = false,
                    HorizontalScrollMode = ScrollContainer.ScrollMode.Disabled };
                form.AddChild(mappingScroll);
                var mappingList = new ItemList { SizeFlagsHorizontal = Control.SizeFlags.ExpandFill,
                    CustomMinimumSize = new Vector2(0, 180), AllowReselect = true };
                mappingScroll.AddChild(mappingList);
                var mappingTargetRow = new HBoxContainer();
                form.AddChild(mappingTargetRow);
                mappingTargetRow.AddChild(new Label { Text = "Target for selected bone" });
                var mappingChoice = new OptionButton { FitToLongestItem = false,
                    SizeFlagsHorizontal = Control.SizeFlags.ExpandFill };
                mappingChoice.AddItem("Automatic", -2);
                mappingChoice.AddItem("Skip this bone", -1);
                string[] targetBoneTitles = ActorRigAnimationTransfer.BoneTitles(target);
                string targetRigSignature = ActorRigAnimationTransfer.RigSignature(target);
                for (int targetBone = 0; targetBone < targetBoneTitles.Length; targetBone++)
                    mappingChoice.AddItem(targetBoneTitles[targetBone], targetBone);
                mappingTargetRow.AddChild(mappingChoice);
                ImportBone[] currentImportBones = Array.Empty<ImportBone>();
                int selectedImportBone = -1;
                var manualOverrides = new Dictionary<(ulong Skeleton, int Bone), int>();
                string AutomaticLabel(ImportBone bone) => bone.SuggestedTargetIndex >= 0 &&
                    bone.SuggestedTargetIndex < targetBoneTitles.Length
                    ? "Automatic → " + targetBoneTitles[bone.SuggestedTargetIndex]
                    : "Automatic → unmatched";
                string MappingLabel(ImportBone bone)
                {
                    var key = (bone.SkeletonId, bone.BoneIndex);
                    if (!manualOverrides.TryGetValue(key, out int targetBone)) return AutomaticLabel(bone);
                    if (targetBone < 0 || targetBone >= targetBoneTitles.Length) return "Skipped";
                    return "Manual → " + targetBoneTitles[targetBone];
                }
                void RefreshMappingList()
                {
                    mappingList.Clear();
                    foreach (var bone in currentImportBones)
                        mappingList.AddItem($"{bone.SkeletonName} / {bone.BoneName}    {MappingLabel(bone)}");
                }
                void SelectMappingRow()
                {
                    selectedImportBone = mappingList.GetSelectedItems().FirstOrDefault(-1);
                    mappingTargetRow.Visible = selectedImportBone >= 0 && selectedImportBone < currentImportBones.Length;
                    if (!mappingTargetRow.Visible) return;
                    var bone = currentImportBones[selectedImportBone];
                    var key = (bone.SkeletonId, bone.BoneIndex);
                    int desiredId = manualOverrides.GetValueOrDefault(key, -2);
                    int desiredIndex = 0;
                    for (int index = 0; index < mappingChoice.ItemCount; index++)
                        if (mappingChoice.GetItemId(index) == desiredId) { desiredIndex = index; break; }
                    mappingChoice.Select(desiredIndex);
                    mappingChoice.TooltipText = desiredId == -2
                        ? "Use the displayed automatic match. Choose a bone to override it."
                        : desiredId == -1 ? "This source bone will not be imported."
                        : "This source bone will map to the chosen destination bone.";
                }
                mappingList.ItemSelected += _ => SelectMappingRow();
                mappingChoice.ItemSelected += _ =>
                {
                    if ((uint)selectedImportBone >= (uint)currentImportBones.Length) return;
                    var sourceBone = currentImportBones[selectedImportBone];
                    int targetId = mappingChoice.GetSelectedId();
                    var sourceKey = (sourceBone.SkeletonId, sourceBone.BoneIndex);
                    if (targetId == -2) manualOverrides.Remove(sourceKey);
                    else manualOverrides[sourceKey] = targetId;
                    if (targetId >= 0)
                    {
                        // Explicit choices win deterministically; every conflicting
                        // source assignment is made visibly skipped so the import
                        // cannot silently drop a second channel on target.
                        foreach (var other in currentImportBones.Where(bone => bone.SkeletonId == sourceBone.SkeletonId &&
                                     bone.BoneIndex != sourceBone.BoneIndex))
                        {
                            var otherKey = (other.SkeletonId, other.BoneIndex);
                            int effectiveTarget = manualOverrides.GetValueOrDefault(otherKey, other.SuggestedTargetIndex);
                            if (effectiveTarget == targetId) manualOverrides[otherKey] = -1;
                        }
                    }
                    RefreshMappingList();
                    mappingList.Select(selectedImportBone);
                };
                void RefreshMappingRows()
                {
                    mappingList.Clear();
                    currentImportBones = Array.Empty<ImportBone>();
                    selectedImportBone = -1;
                    mappingTargetRow.Hide();
                    if (choices.Count == 0 || picker.Selected < 0 || picker.Selected >= choices.Count) return;
                    var choice = choices[picker.Selected];
                    currentImportBones = ImportBones(instance, choice.Player, choice.Animation, target);
                    RefreshMappingList();
                    if (currentImportBones.Length > 0)
                    {
                        mappingList.Select(0);
                        SelectMappingRow();
                    }
                    else mappingList.AddItem(choice.Player.GetNodeOrNull<Node>(choice.Player.RootNode) == null
                        ? "AnimationPlayer root is missing; fix its root path before importing."
                        : "No supported Skeleton3D bone-pose tracks in this clip.");
                }
                mappingToggle.Toggled += pressed => mappingScroll.Visible = pressed;
                picker.ItemSelected += _ => RefreshMappingRows();
                RefreshMappingRows();
                form.AddChild(new Label { Text = "Imports Skeleton3D bone-pose position, rotation, and scale tracks. Unique names are preferred; unambiguous hierarchy/rest-shape matches can map renamed bones. Existing matching tracks are replaced.",
                    AutowrapMode = TextServer.AutowrapMode.WordSmart });
                dialog.Confirmed += () =>
                {
                    var manual = new Dictionary<ulong, IReadOnlyDictionary<int, int>>();
                    foreach (var group in manualOverrides
                                 .GroupBy(pair => pair.Key.Skeleton))
                        manual[group.Key] = group.ToDictionary(pair => pair.Key.Bone, pair => pair.Value);
                    string message = !timeline.actors.Contains(target)
                        ? "The destination rig is no longer in this scene."
                        : targetRigSignature != ActorRigAnimationTransfer.RigSignature(target)
                            ? "The destination rig changed while this dialog was open. Reopen the import dialog to refresh bone mappings."
                            : ActorRigAnimationTransfer.ImportAnimation(timeline, target, instance, choices[picker.Selected].Player,
                                choices[picker.Selected].Animation, rate.Value, manual);
                    if (GodotObject.IsInstanceValid(status) && !status.IsQueuedForDeletion())
                    { status.Text = message; status.Show(); }
                    if (GodotObject.IsInstanceValid(instance)) instance.Free();
                    dialog.QueueFree();
                };
                dialog.Canceled += () => { if (GodotObject.IsInstanceValid(instance)) instance.Free(); dialog.QueueFree(); };
                dialog.CloseRequested += () => { if (GodotObject.IsInstanceValid(instance)) instance.Free(); dialog.QueueFree(); };
                dialog.PopupCentered();
            };
            chooser.Canceled += chooser.QueueFree;
            chooser.PopupCenteredRatio(.75f);
        };
        void Update()
        {
            open.Disabled = !timeline.actors.Any(actor => actor != target && actor.type_id.ToString() == "skeleton_rig");
        }
        Update();
        owner.Get("_updaters").AsGodotArray().Add(Callable.From(Update));

        open.Pressed += () =>
        {
            var sources = timeline.actors.Where(actor => actor != target && actor.type_id.ToString() == "skeleton_rig").ToArray();
            if (sources.Length == 0) return;
            var dialog = new ConfirmationDialog { Title = "Copy rig animation", OkButtonText = "Copy tracks" };
            owner.AddChild(dialog);
            var form = new VBoxContainer { CustomMinimumSize = new Vector2(440, 0) };
            dialog.AddChild(form);
            var picker = new OptionButton { FitToLongestItem = false };
            form.AddChild(picker);
            foreach (var source in sources) picker.AddItem(source.display_name);
            picker.Select(0);
            var showAll=new CheckButton {Text="Map all source bones",TooltipText="Include bones without animation in the saved mapping."};
            form.AddChild(showAll);
            var root = new CheckButton { Text = "Copy root bone movement", ButtonPressed = true };
            var boneMovement = new CheckButton { Text = "Copy other bone movement",
                TooltipText = "Transfer animated local translation on non-root bones, adjusted to each bone's rest orientation and length." };
            var scale = new CheckButton { Text = "Copy scale animation" };
            var links = new ItemList { CustomMinimumSize = new Vector2(0, 152) };
            form.AddChild(links);
            var choice = new OptionButton { FitToLongestItem = false };
            var destinationRow = new HBoxContainer();
            destinationRow.AddChild(new Label { Text = "Target bone" });
            choice.SizeFlagsHorizontal = Control.SizeFlags.ExpandFill;
            destinationRow.AddChild(choice);
            form.AddChild(destinationRow);
            var mapStatus = new Label { AutowrapMode = TextServer.AutowrapMode.WordSmart };
            form.AddChild(mapStatus);
            form.AddChild(root);
            form.AddChild(boneMovement);
            form.AddChild(scale);
            var rate=new SpinBox {Prefix="Sampling ",Suffix=" / s",MinValue=1,MaxValue=240,Step=1,Value=60,
                TooltipText="Sampling preserves transferred rotations and separate component curves. Lower rates use fewer keys."};
            form.AddChild(rate);
            form.AddChild(new Label
            {
                Text = "Copy replaces the mapped channels and keeps their clip-local key times.",
                AutowrapMode = TextServer.AutowrapMode.WordSmart
            });
            string[] targetTitles = ActorRigAnimationTransfer.BoneTitles(target);
            string targetSignature = ActorRigAnimationTransfer.RigSignature(target);
            choice.AddItem("Skip this bone");
            foreach (string title in targetTitles) choice.AddItem(title);
            var map = new Dictionary<int, int>();
            string[] sourceTitles = Array.Empty<string>();
            string sourceSignature = "";
            int[] animated = Array.Empty<int>();
            int[] sourceAnimated = Array.Empty<int>();
            int selected = -1;
            const string mapsProperty=ActorRigAnimationTransfer.MapsProperty;

            string LinkTitle(int source) => sourceTitles[source] + "  →  " +
                (map.TryGetValue(source, out int match) ? targetTitles[match] : "Skipped");

            void UpdateMap()
            {
                choice.Disabled = selected < 0;
                choice.Select(selected >= 0 && map.TryGetValue(animated[selected], out int match) ? match + 1 : 0);
                mapStatus.Text = $"{animated.Count(index=>map.ContainsKey(index))} of {animated.Length} shown bones mapped";
                dialog.GetOkButton().Disabled = !sourceAnimated.Any(index=>map.ContainsKey(index));
            }

            void PickSource(bool keepExisting=false)
            {
                var source = sources[picker.Selected];
                if(targetSignature!=ActorRigAnimationTransfer.RigSignature(target))
                {map.Clear();animated=Array.Empty<int>();sourceAnimated=Array.Empty<int>();links.Clear();UpdateMap();mapStatus.Text="The destination rig changed. Reopen this dialog.";return;}
                if(sourceSignature.Length>0&&sourceSignature!=ActorRigAnimationTransfer.RigSignature(source))keepExisting=false;
                var previous=animated.ToHashSet();
                sourceTitles = ActorRigAnimationTransfer.BoneTitles(source);
                sourceSignature = ActorRigAnimationTransfer.RigSignature(source);
                sourceAnimated=ActorRigAnimationTransfer.AnimatedBones(source,sourceTitles.Length);
                if(!keepExisting&&sourceAnimated.Length==0)showAll.SetPressedNoSignal(true);
                animated=showAll.ButtonPressed?Enumerable.Range(0,sourceTitles.Length).ToArray():sourceAnimated;
                var defaults=ActorRigAnimationTransfer.DefaultMap(source,target,showAll.ButtonPressed);
                if(!keepExisting)map=defaults;
                else
                {
                    var used=map.Values.ToHashSet();
                    foreach(var pair in defaults)if(!previous.Contains(pair.Key)&&!map.ContainsKey(pair.Key)&&used.Add(pair.Value))map.Add(pair.Key,pair.Value);
                }
                links.Clear();
                foreach (int bone in animated) links.AddItem(LinkTitle(bone));
                selected = animated.Length > 0 ? 0 : -1;
                if (selected >= 0) links.Select(selected);
                UpdateMap();
            }

            var mapActions=new HBoxContainer();form.AddChild(mapActions);
            var saveMap=new Button {Text="Save mapping"};var loadMap=new Button {Text="Load mapping"};
            mapActions.AddChild(saveMap);mapActions.AddChild(loadMap);
            saveMap.Pressed+=()=>
            {
                var donor=sources[picker.Selected];
                if(map.Count==0){mapStatus.Text="Map at least one bone before saving.";return;}
                if(!timeline.actors.Contains(target)||!timeline.actors.Contains(donor)||
                   sourceSignature!=ActorRigAnimationTransfer.RigSignature(donor)||targetSignature!=ActorRigAnimationTransfer.RigSignature(target))
                {mapStatus.Text="The rig changed. Reopen this dialog before saving the mapping.";return;}
                var saved=target.values.GetValueOrDefault(mapsProperty,new Godot.Collections.Dictionary());
                using var original=saved.VariantType==Variant.Type.Dictionary?saved.AsGodotDictionary().Duplicate(true):new Godot.Collections.Dictionary();
                using var changed=original.Duplicate(true);var ordered=map.OrderBy(pair=>pair.Key).ToArray();
                changed[donor.id]=new Godot.Collections.Dictionary { ["source_signature"]=sourceSignature,["target_signature"]=targetSignature,
                    ["source_bones"]=ordered.Select(pair=>pair.Key).ToArray(),["target_bones"]=ordered.Select(pair=>pair.Value).ToArray() };
                var tracks=timeline.animation_snapshot(target);
                timeline.replace_animated_dictionary(target,mapsProperty,original,changed,tracks,tracks,"Save rig mapping");
                mapStatus.Text="Mapping saved with the destination actor.";
            };
            loadMap.Pressed+=()=>
            {
                var donor=sources[picker.Selected];var saved=target.values.GetValueOrDefault(mapsProperty,new Godot.Collections.Dictionary());
                if(saved.VariantType!=Variant.Type.Dictionary||!saved.AsGodotDictionary().TryGetValue(donor.id,out var raw)||raw.VariantType!=Variant.Type.Dictionary)
                {mapStatus.Text="No saved mapping for this source rig.";return;}
                var record=raw.AsGodotDictionary();
                if(sourceSignature!=ActorRigAnimationTransfer.RigSignature(donor)||targetSignature!=ActorRigAnimationTransfer.RigSignature(target)||
                   record.GetValueOrDefault("source_signature","").AsString()!=sourceSignature||
                   record.GetValueOrDefault("target_signature","").AsString()!=targetSignature)
                {mapStatus.Text="The rig changed since this mapping was saved. Make a new mapping.";return;}
                var savedFrom=record.GetValueOrDefault("source_bones");var savedTo=record.GetValueOrDefault("target_bones");
                if(savedFrom.VariantType!=Variant.Type.PackedInt32Array||savedTo.VariantType!=Variant.Type.PackedInt32Array)
                {mapStatus.Text="The saved mapping is invalid.";return;}
                var from=savedFrom.AsInt32Array();var to=savedTo.AsInt32Array();
                if(from.Length!=to.Length||from.Distinct().Count()!=from.Length||to.Distinct().Count()!=to.Length||
                   from.Any(index=>index<0||index>=sourceTitles.Length)||to.Any(index=>index<0||index>=targetTitles.Length))
                {mapStatus.Text="The saved mapping is invalid.";return;}
                map=new Dictionary<int,int>();for(int i=0;i<from.Length;i++)map.Add(from[i],to[i]);
                for(int i=0;i<animated.Length;i++)links.SetItemText(i,LinkTitle(animated[i]));UpdateMap();
                mapStatus.Text=$"Loaded {map.Count} saved mappings.";
            };
            var assetActions=new HBoxContainer();form.AddChild(assetActions);
            var saveAsset=new Button {Text="Save mapping file…"};var loadAsset=new Button {Text="Load mapping file…"};
            assetActions.AddChild(saveAsset);assetActions.AddChild(loadAsset);
            saveAsset.Pressed+=async()=>
            {
                var donor=sources[picker.Selected];
                if(map.Count==0){mapStatus.Text="Map at least one bone before saving.";return;}
                if(sourceSignature!=ActorRigAnimationTransfer.RigSignature(donor)||targetSignature!=ActorRigAnimationTransfer.RigSignature(target))
                {mapStatus.Text="The rig changed. Reopen this dialog before saving.";return;}
                var ordered=map.OrderBy(pair=>pair.Key).ToArray();
                var donorPaths=ActorRigAnimationTransfer.BonePaths(donor);var recipientPaths=ActorRigAnimationTransfer.BonePaths(target);
                var donorNames=ActorRigAnimationTransfer.BoneNames(donor);var recipientNames=ActorRigAnimationTransfer.BoneNames(target);
                if(ordered.Any(pair=>donorPaths[pair.Key].Length==0||recipientPaths[pair.Value].Length==0))
                {mapStatus.Text="Mapped bones need unique named hierarchy paths to save a portable file.";return;}
                using var asset=new KiwiRigRetargetMap {source_signature=ActorRigAnimationTransfer.RigSignature(donor,false,true),
                    target_signature=ActorRigAnimationTransfer.RigSignature(target,false,true),source_bones=ordered.Select(pair=>pair.Key).ToArray(),
                    target_bones=ordered.Select(pair=>pair.Value).ToArray(),source_paths=ordered.Select(pair=>donorPaths[pair.Key]).ToArray(),
                    target_paths=ordered.Select(pair=>recipientPaths[pair.Value]).ToArray(),source_names=ordered.Select(pair=>donorNames[pair.Key]).ToArray(),
                    target_names=ordered.Select(pair=>recipientNames[pair.Value]).ToArray()};
                var answer=await GodotRequest.Resolve(dialog,ActorProjectResourceSaveDialog.pick(dialog,"Save rig mapping",target.display_name+" Mapping","tres",false,new[]{"tres","res"},asset));
                if(!ProjectFileThumbnailRequest.Current(dialog)||answer.VariantType!=Variant.Type.Dictionary)return;
                using var selection=answer.AsGodotDictionary();if(selection.GetValueOrDefault("cancelled",true).AsBool())return;
                if(sources[picker.Selected]!=donor||sourceSignature!=ActorRigAnimationTransfer.RigSignature(donor)||targetSignature!=ActorRigAnimationTransfer.RigSignature(target))
                {mapStatus.Text="The selected rig changed while choosing a file.";return;}
                var error=ResourceSaver.Save(asset,selection["path"].AsString());
                mapStatus.Text=error==Error.Ok?"Mapping file saved.":$"Could not save mapping ({error}).";
                if(error==Error.Ok)LocalProjectFilesystem.update_root_folder();
            };
            loadAsset.Pressed+=()=>
            {
                var donor=sources[picker.Selected];
                using var property=ActorProperty.create("rig_mapping_asset","Rig mapping","");
                property.options["extensions"]=new[]{"tres","res"};property.options["native_resource_types"]=new[]{nameof(KiwiRigRetargetMap)};
                var pickerDialog=ActorProjectFilePicker.open(dialog,property,"Choose rig mapping",false);
                pickerDialog.Connect(ActorProjectFilePicker.SignalName.finished,Callable.From<string>(path=>
                {
                    if(!ProjectFileThumbnailRequest.Current(dialog)||path.Length==0||path==ActorProjectFilePicker.EMPTY_RESOURCE)return;
                    if(sources[picker.Selected]!=donor||sourceSignature!=ActorRigAnimationTransfer.RigSignature(donor)||targetSignature!=ActorRigAnimationTransfer.RigSignature(target))
                    {mapStatus.Text="The selected rig changed while choosing a file.";return;}
                    var asset=ResourceLoader.Load<KiwiRigRetargetMap>(ProjectSettings.LocalizePath(path),cacheMode:ResourceLoader.CacheMode.IgnoreDeep);
                    if(asset==null){mapStatus.Text="Could not load the mapping file.";return;}
                    int[] from,to;int missingPaths=0,matchedByName=0;
                    if(asset.source_paths.Length>0||asset.target_paths.Length>0)
                    {
                        var sourcePaths=ActorRigAnimationTransfer.BonePaths(donor);var targetPaths=ActorRigAnimationTransfer.BonePaths(target);
                        var sourceLookup=sourcePaths.Select((value,index)=>(value,index)).Where(pair=>pair.value.Length>0).ToDictionary(pair=>pair.value,pair=>pair.index,StringComparer.Ordinal);
                        var targetLookup=targetPaths.Select((value,index)=>(value,index)).Where(pair=>pair.value.Length>0).ToDictionary(pair=>pair.value,pair=>pair.index,StringComparer.Ordinal);
                        if(asset.source_paths.Length!=asset.target_paths.Length||asset.source_paths.Any(string.IsNullOrEmpty)||asset.target_paths.Any(string.IsNullOrEmpty)||
                           asset.source_paths.Distinct(StringComparer.Ordinal).Count()!=asset.source_paths.Length||asset.target_paths.Distinct(StringComparer.Ordinal).Count()!=asset.target_paths.Length)
                        {mapStatus.Text="The mapping file contains invalid or duplicate bone paths.";return;}
                        var sourceIndices=new List<int>();var targetIndices=new List<int>();var pending=new List<int>();
                        for(int i=0;i<asset.source_paths.Length;i++)
                        {
                            if(!sourceLookup.TryGetValue(asset.source_paths[i],out int sourceIndex)||!targetLookup.TryGetValue(asset.target_paths[i],out int targetIndex)){pending.Add(i);continue;}
                            sourceIndices.Add(sourceIndex);targetIndices.Add(targetIndex);
                        }
                        if(asset.source_names.Length==asset.source_paths.Length&&asset.target_names.Length==asset.target_paths.Length)
                        {
                            static Dictionary<string,int> UniqueNames(string[] names)=>names.Select((name,index)=>(name,index))
                                .Where(pair=>!string.IsNullOrWhiteSpace(pair.name)).GroupBy(pair=>pair.name,StringComparer.OrdinalIgnoreCase)
                                .Where(group=>group.Count()==1).ToDictionary(group=>group.Key,group=>group.Single().index,StringComparer.OrdinalIgnoreCase);
                            var currentSource=ActorRigAnimationTransfer.BoneNames(donor);var currentTarget=ActorRigAnimationTransfer.BoneNames(target);
                            var usedSource=sourceIndices.ToHashSet();var usedTarget=targetIndices.ToHashSet();var unresolved=pending;
                            void MatchNames(bool normalize)
                            {
                                string Key(string name)=>string.IsNullOrWhiteSpace(name)?"":normalize?RigBoneNames.Normalized(name):name.Trim();
                                var sourceNames=UniqueNames(currentSource.Select(Key).ToArray());var targetNames=UniqueNames(currentTarget.Select(Key).ToArray());
                                var savedSource=UniqueNames(asset.source_names.Select(Key).ToArray());var savedTarget=UniqueNames(asset.target_names.Select(Key).ToArray());
                                var remaining=new List<int>();
                                foreach(int i in unresolved)
                                {
                                    string sourceKey=Key(asset.source_names[i]),targetKey=Key(asset.target_names[i]);
                                    // Preserve either exact hierarchy match even if the other
                                    // hierarchy moved. Name uniqueness is needed only on
                                    // the side for which the path no longer resolves.
                                    bool sourceFound=sourceLookup.TryGetValue(asset.source_paths[i],out int s);
                                    bool targetFound=targetLookup.TryGetValue(asset.target_paths[i],out int t);
                                    if(!sourceFound && sourceKey.Length>0 && savedSource.ContainsKey(sourceKey)) sourceFound=sourceNames.TryGetValue(sourceKey,out s);
                                    if(!targetFound && targetKey.Length>0 && savedTarget.ContainsKey(targetKey)) targetFound=targetNames.TryGetValue(targetKey,out t);
                                    if(!sourceFound||!targetFound||usedSource.Contains(s)||usedTarget.Contains(t)){remaining.Add(i);continue;}
                                    sourceIndices.Add(s);targetIndices.Add(t);usedSource.Add(s);usedTarget.Add(t);matchedByName++;
                                }
                                unresolved=remaining;
                            }
                            MatchNames(false);MatchNames(true);missingPaths=unresolved.Count;
                        }
                        else missingPaths=pending.Count;
                        if(sourceIndices.Count==0&&missingPaths>0){mapStatus.Text="None of the saved bone paths matched the current rigs.";return;}
                        from=sourceIndices.ToArray();to=targetIndices.ToArray();
                    }
                    else
                    {
                        if(asset.source_signature!=ActorRigAnimationTransfer.RigSignature(donor,false,true)||asset.target_signature!=ActorRigAnimationTransfer.RigSignature(target,false,true))
                        {mapStatus.Text="The mapping file belongs to different rig structures.";return;}
                        from=asset.source_bones;to=asset.target_bones;
                    }
                    if(from.Length!=to.Length||from.Distinct().Count()!=from.Length||to.Distinct().Count()!=to.Length||
                       from.Any(index=>index<0||index>=sourceTitles.Length)||to.Any(index=>index<0||index>=targetTitles.Length))
                    {mapStatus.Text="The mapping file is invalid or belongs to different rig structures.";return;}
                    map=new Dictionary<int,int>();for(int i=0;i<from.Length;i++)map.Add(from[i],to[i]);
                    for(int i=0;i<animated.Length;i++)links.SetItemText(i,LinkTitle(animated[i]));UpdateMap();
                    mapStatus.Text=$"Loaded {map.Count} saved mappings."+(matchedByName>0?$" {matchedByName} matched by unique name or imported-name alias.":"")+(missingPaths>0?$" {missingPaths} missing or ambiguous pairs were skipped.":"");
                }), (uint)(GodotObject.ConnectFlags.OneShot|GodotObject.ConnectFlags.Deferred));
            };

            picker.ItemSelected += _ => PickSource();
            showAll.Toggled += _ => PickSource(true);
            links.ItemSelected += index => { selected = (int)index; UpdateMap(); };
            choice.ItemSelected += index =>
            {
                if (selected < 0) return;
                int source = animated[selected], recipient = (int)index - 1;
                if (recipient >= 0 && map.Any(entry => entry.Key != source && entry.Value == recipient))
                {
                    UpdateMap();
                    mapStatus.Text = "That target bone already has a source. Choose another target or remove its current mapping.";
                    return;
                }
                if (recipient < 0) map.Remove(source);
                else map[source] = recipient;
                links.SetItemText(selected, LinkTitle(source));
                UpdateMap();
            };
            PickSource();
            dialog.Canceled += dialog.QueueFree;
            dialog.Confirmed += () =>
            {
                var source = sources[picker.Selected];
                string message = sourceSignature == ActorRigAnimationTransfer.RigSignature(source) &&
                    targetSignature == ActorRigAnimationTransfer.RigSignature(target) &&
                    sourceAnimated.SequenceEqual(ActorRigAnimationTransfer.AnimatedBones(source, sourceTitles.Length))
                    ? ActorRigAnimationTransfer.Copy(timeline, source, target, root.ButtonPressed, scale.ButtonPressed, map, boneMovement.ButtonPressed,rate.Value)
                    : "The rig changed while the dialog was open. Reopen the dialog to choose the current bones.";
                if (GodotObject.IsInstanceValid(status) && !status.IsQueuedForDeletion())
                {
                    status.Text = message;
                    status.Show();
                }
                dialog.QueueFree();
            };
            dialog.PopupCentered();
        };
    }
}
