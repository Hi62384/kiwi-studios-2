using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class RigSceneAuthoringTest : Node
{
    private int _checks;
    private int _failures;
    public override void _Ready() => Callable.From(Run).CallDeferred();

    private void Check(bool passed, string label)
    {
        _checks++;
        if (!passed) _failures++;
        GD.Print(passed ? "PASS " : "FAIL ", label);
    }

    private async Task Frames(int count = 5)
    {
        for (int frame = 0; frame < count; frame++) await ToSignal(GetTree(), SceneTree.SignalName.ProcessFrame);
    }

    private async void Run()
    {
        try { await Scene(); }
        catch (Exception error)
        {
            GD.PushError(error.ToString());
            _failures++;
        }
        for (int i = 0; i < 3; i++)
        {
            await Frames(1);
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        GD.Print($"RIG_SCENE_AUTHORING checks={_checks} failures={_failures}");
        GetTree().Quit(_failures);
    }

    private async Task Scene()
    {
        using (var missing = new GArray { new Settings { ["name"]="Root", ["parent"]=-1, ["rest"]=Transform3D.Identity } })
        using (var generated = ActorRigBoneAddress.EnsureIds(missing,"collision-test"))
        {
            string generatedId=generated[0].AsGodotDictionary()["id"].AsString();
            using var colliding=new GArray
            {
                new Settings { ["name"]="Root", ["parent"]=-1, ["rest"]=Transform3D.Identity },
                new Settings { ["name"]="Authored", ["parent"]=-1, ["rest"]=Transform3D.Identity, ["id"]=generatedId }
            };
            using var repaired=ActorRigBoneAddress.EnsureIds(colliding,"collision-test");
            Check(repaired[1].AsGodotDictionary()["id"].AsString()==generatedId&&
                  repaired[0].AsGodotDictionary()["id"].AsString()!=generatedId,
                "Repairing a missing bone ID preserves a later bone's explicitly authored identity");
        }
        using (var oldBones=new GArray { new Settings { ["id"]="old",["name"]="Old",["parent"]=-1,
            ["rest"]=new Transform3D(Basis.FromScale(Vector3.One*.0001f),Vector3.Zero),["length"]=1.0 } })
        using (var newBones=new GArray { new Settings { ["id"]="new",["name"]="New",["parent"]=-1,
            ["rest"]=new Transform3D(Basis.FromScale(Vector3.One*.0001f),Vector3.Zero),["length"]=1.0 } })
        {
            var mapping=ActorSkeletonRigSourceOperations.BoneMap(oldBones,newBones);
            Check(mapping.TryGetValue(0,out int target)&&target==0,
                "Rig refresh can match geometrically equivalent bones with small valid rest scales");
        }
        using var session = new KiwiModelSession();
        var body = session.add("Cylinder", new Settings { ["radius"] = 0.4, ["height"] = 4.0 })!;
        body.title = "Skinned body";
        var author = KiwiRigEditor.for_session(session);
        var rig = author.create("Tentacle", 4)!;
        rig.title = "Authored armature";
        using (var miniature = body.copy_component(true))
        using (var importer = new RigBindingImport())
        {
            using var unknown = importer.prepare_bind(session.document, rig, new GArray { body }, 0, "Unknown", 4);
            using var invalidTransfer = importer.prepare_bind(session.document, rig, new GArray { body }, 0, "Transfer", 4);
            using var queuedUnknown = importer.PrepareTasks(session.document, rig, new GArray { body }, false, "Unknown");
            using var queuedTransfer = importer.PrepareTasks(session.document, rig, new GArray { body }, true, "Transfer");
            Check(unknown["message"].AsString().Contains("Unknown") &&
                invalidTransfer["message"].AsString().Contains("transfer") &&
                queuedUnknown["message"].AsString().Contains("Unknown") && body.binding == null,
                "Unsupported binding methods are rejected without changing the mesh");
            Check(queuedTransfer["message"].AsString().Length==0 && queuedTransfer["tasks"].AsGodotArray().Count==1,
                "The explicit transfer workflow still prepares a target mesh");
            miniature.transform = new Transform3D(Basis.FromScale(new Vector3(.00001f, .00002f, .00001f)), Vector3.Zero);
            using var preparation = importer.PrepareTasks(session.document, rig, new GArray { miniature }, false, "Automatic");
            var tasks = preparation.GetValueOrDefault("tasks", new GArray()).AsGodotArray();
            Check(tasks.Count == 1 && tasks[0].AsGodotDictionary()["method"].AsString() == "Heat diffusion",
                "Automatic weighting recognizes an elongated miniature mesh without a world-unit size cutoff");
        }
        Check(author.bind("Smooth").Length == 0, "The authored armature binds smooth skin");
        body.binding!.vertex_influence_locks[new Vector2I(0,0)]=Array.Empty<string>();
        var gear = session.add("Gear", new Settings(), new Vector3(0.8f, 1, 0))!;
        gear.title = "Rigid gear";
        using (var importer = new RigBindingImport())
        {
            var originalTransform = gear.transform;
            gear.transform = new Transform3D(Basis.FromScale(new Vector3(0, 1, 1)), originalTransform.Origin);
            var targets = new GArray { gear };
            using var immediate = importer.prepare_bind(session.document, rig, targets, 2, "Rigid", 4);
            using var queued = importer.PrepareTasks(session.document, rig, targets, false, "Rigid", 2);
            Check(immediate["message"].AsString().Contains("singular") && queued["message"].AsString().Contains("singular") && gear.binding == null,
                "Immediate and queued rigid binding reject singular mesh transforms without changing the model");
            gear.transform = originalTransform;
        }
        author.selected_bone = 2;
        Check(author.bind("Rigid").Length == 0, "The rigid gear binds to an authored bone");
        var container = new KiwiModelComponent
        {
            id = ActorData.new_id(), title = "Model root",
            transform = new Transform3D(Basis.FromEuler(new Vector3(0.1f, 0.2f, -0.1f)) * Basis.FromScale(new Vector3(1.2f, 1.1f, 0.9f)),
                new Vector3(1, 0.2f, -0.4f))
        };
        session.document.components.Add(container);
        foreach (var item in new[] { body, rig, gear }) item.parent_id = container.id;
        Check(session.document.validate().Length == 0, "A scaled parent preserves a valid mixed-rig hierarchy");
        using (var uncached = session.document.snapshot())
        {
            var uncachedBody = uncached.component(body.id)!;
            uncachedBody.skin = null;
            uncachedBody.skin_mesh = null;
            var rebuilt = uncached.instantiate_model();
            AddChild(rebuilt);
            var rebuiltBody = rebuilt.FindChildren("*", "Node3D", owned: false).OfType<Node3D>()
                .Single(node => node.HasMeta("kiwi_component_id") && node.GetMeta("kiwi_component_id").AsString() == body.id);
            var rebuiltVisual = rebuiltBody.GetChildren().OfType<MeshInstance3D>().Single();
            using var arrays = rebuiltVisual.Mesh!.SurfaceGetArrays(0);
            Check(rebuiltVisual.Skin != null && arrays[(int)Mesh.ArrayType.Bones].AsInt32Array().Length > 0 &&
                rebuiltVisual.GetNodeOrNull(rebuiltVisual.Skeleton) is Skeleton3D,
                "Instancing rebuilds missing derived skin caches from the saved binding");
            using var registry = new ActorRegistry();
            BasicActors.register_all(registry);
            using var recoveredScene = uncached.actor_scene(registry, "");
            var recoveredActor = recoveredScene.actors.Single(actor => actor.id == body.id);
            var fallback = recoveredActor.get_value("model_component_data").As<KiwiModelComponent>();
            Check(fallback?.skin != null && fallback.skin_mesh != null && uncachedBody.skin == null && uncachedBody.skin_mesh == null,
                "Scene conversion embeds recovered skin resources without changing the model");
            rebuilt.QueueFree();
        }
        using(var invalid=session.document.snapshot())
        using(var registry=new ActorRegistry())
        {
            BasicActors.register_all(registry);
            var invalidBinding=invalid.component(body.id)!.binding!;
            invalidBinding.vertex_influence_locks[new Vector2I(0,0)]=new[]{"missing-bone"};
            var beforeIds=invalidBinding.bone_ids.ToArray();
            using var rejected=invalid.actor_scene(registry,"");
            Check(rejected.actors.Count==0&&invalidBinding.bone_ids.SequenceEqual(beforeIds)&&
                invalidBinding.vertex_influence_locks[new Vector2I(0,0)].AsStringArray()[0]=="missing-bone",
                "Unknown local weight locks reject scene conversion without changing the source binding");
        }
        string path = ProjectSettings.GlobalizePath("user://Authored Scene Rig.tres");
        const string saved = "user://Authored Animation.tres";
        if (ResourceSaver.Save(session.document, path) != Error.Ok)
            throw new InvalidOperationException("The authored rig fixture failed to save.");
        var modelRuntime = session.document.instantiate_model();
        AddChild(modelRuntime);
        await Frames();
        var nodes = modelRuntime.FindChildren("*", "Node3D", owned: false).OfType<Node3D>()
            .Where(node => node.HasMeta("kiwi_component_id"))
            .ToDictionary(node => node.GetMeta("kiwi_component_id").AsString());
        var skeleton = (Skeleton3D)nodes[rig.id];
        string sourceBone=skeleton.GetBoneName(2).ToString();
        Check(ActorRigAnimationTransfer.TryResolveBoneTrack(skeleton,new NodePath(".:"+sourceBone),Animation.TrackType.Position3D,
                out var namedSkeleton,out int namedBone,out string namedChannel,out _) &&
            namedSkeleton==skeleton&&namedBone==2&&namedChannel=="position",
            "Native named 3D animation tracks resolve to the source skeleton bone");
        Check(ActorRigAnimationTransfer.TryResolveBoneTrack(skeleton,new NodePath(".:bone_pose:2:rotation_degrees"),Animation.TrackType.Value,
                out _,out int indexedBone,out string indexedChannel,out bool degrees) &&
            indexedBone==2&&indexedChannel=="rotation"&&degrees,
            "Indexed bone-pose tracks retain their degree rotation semantics");
        Check(!ActorRigAnimationTransfer.TryResolveBoneTrack(skeleton,new NodePath(".:missing_bone"),Animation.TrackType.Rotation3D,
                out _,out _,out _,out _),"Unknown bone names are rejected");
        Check(!ActorRigAnimationTransfer.TryResolveBoneTrack(skeleton,new NodePath("missing_skeleton:"+sourceBone),Animation.TrackType.Rotation3D,
                out _,out _,out _,out _),"A missing skeleton path is not silently redirected to the animation root");
        Check(!ActorRigAnimationTransfer.TryResolveBoneTrack(skeleton,new NodePath(".:bone_pose:2:scale"),Animation.TrackType.Position3D,
                out _,out _,out _,out _),"A typed track cannot be imported as a different bone channel");
        using(var namedRoot=new Skeleton3D())
        {
            namedRoot.AddBone("bones");
            Check(ActorRigAnimationTransfer.TryResolveBoneTrack(namedRoot,new NodePath(".:bones"),Animation.TrackType.Rotation3D,
                    out _,out int markerBone,out string markerChannel,out _)&&markerBone==0&&markerChannel=="rotation",
                "A bone whose name matches a property marker resolves as a native track");
        }
        var rest = skeleton.GetBonePoseRotation(2);
        var before = nodes[gear.id].GlobalTransform;
        skeleton.SetBonePoseRotation(2, new Quaternion(Vector3.Back, 0.7f) * rest);
        await Frames();
        Check(!nodes[gear.id].GlobalTransform.IsEqualApprox(before), "Direct model instancing evaluates rigid attachment transforms");
        Check(nodes[gear.id].GetParent() == nodes[container.id], "Rigid follow preserves the original node parent");
        modelRuntime.QueueFree();
        await Frames();
        var editor = new ActorTimelineEditor();
        var holder = new Node3D();
        ActorInspector? inspector = null;
        AddChild(editor);
        editor.Hide();
        AddChild(holder);
        editor.runtime_holder = holder;
        try
        {
            var model = editor.model;
            model.create_actor(editor.registry.get_definition("basic_mesh")!, 0, new Settings { [new StringName("mesh_path")] = path });
            await Frames();
            ActorData Named(string name) => model.actors.First(actor => actor.display_name == name);
            ActorRuntime Runtime(ActorData actor) => editor._runtime_for_clip(model.clip_for_actor_id(actor.id)!.id)!;
            Node3D Content(ActorData actor) => Runtime(actor).Get("content").As<Node3D>();
            MeshInstance3D Visual() => Content(Named(body.title)).GetChild<MeshInstance3D>(0);
            var rigActor = Named(rig.title);
            Check(rigActor.type_id.ToString() == "skeleton_rig", "A model skeleton imports as an editable Skeleton Rig actor");
            var copiedBody=Named(body.title).get_value("model_component_data").As<KiwiModelComponent>();
            Check(copiedBody?.binding!=null&&!copiedBody.binding.vertex_influence_locks.ContainsKey(new Vector2I(0,0)),
                "Instancing a rig tolerates and removes empty local weight-lock entries");
            Check(GodotObject.IsInstanceValid(copiedBody) && GodotObject.IsInstanceValid(copiedBody?.binding) &&
                GodotObject.IsInstanceValid(copiedBody?.binding?.source_mesh),
                "Scene actors retain their copied model and binding after the intermediate conversion scene is released");
            var rigRuntime = (ActorSkeletonRigRuntime)Runtime(rigActor);
            var actorSkeleton = rigRuntime.skeleton!;
            var sourcePlayer=new AnimationPlayer { RootNode=new NodePath("..") };
            actorSkeleton.AddChild(sourcePlayer);
            using(var sourceAnimation=new Animation { Length=1 })
            {
                int sourceTrack=sourceAnimation.AddTrack(Animation.TrackType.Position3D);
                sourceAnimation.TrackSetPath(sourceTrack,new NodePath(".:"+actorSkeleton.GetBoneName(2)));
                Vector3 restPosition=actorSkeleton.GetBoneRest(2).Origin;
                sourceAnimation.PositionTrackInsertKey(sourceTrack,0,restPosition);
                sourceAnimation.PositionTrackInsertKey(sourceTrack,.250005,restPosition+Vector3.Up*.050001f);
                sourceAnimation.PositionTrackInsertKey(sourceTrack,1,restPosition+Vector3.Up*.2f);
                sourceAnimation.PositionTrackInsertKey(sourceTrack,2,restPosition+Vector3.Up*.4f);
                int discreteTrack=sourceAnimation.AddTrack(Animation.TrackType.Value);
                sourceAnimation.TrackSetPath(discreteTrack,new NodePath(".:bone_pose:2:rotation_degrees"));
                sourceAnimation.ValueTrackSetUpdateMode(discreteTrack,Animation.UpdateMode.Discrete);
                sourceAnimation.TrackInsertKey(discreteTrack,0,Vector3.Zero);
                sourceAnimation.TrackInsertKey(discreteTrack,1,new Vector3(0,0,30));
                string imported=ActorRigAnimationTransfer.ImportAnimation(model,rigActor,actorSkeleton,sourcePlayer,sourceAnimation,4);
                bool importSucceeded=imported.StartsWith("Imported ",StringComparison.Ordinal);
                Check(importSucceeded&&rigActor.animation_tracks.Any(track=>
                    track.path.Length==3&&track.path[0]=="bone_poses"&&track.path[2]=="position"&&track.keys.Count>=2),
                    "Native named bone animation imports as editable timeline keys");
                Check(importSucceeded&&rigActor.animation_tracks.Any(track=>track.path.Length==3&&track.path[0]=="bone_poses")&&
                    rigActor.animation_tracks.Where(track=>track.path.Length==3&&track.path[0]=="bone_poses")
                    .SelectMany(track=>track.keys).All(key=>key.time>=0&&key.time<=sourceAnimation.Length),
                    "Imported bone keys stay within the source animation duration");
                var importedPosition = rigActor.animation_tracks.FirstOrDefault(track => track.path.Length == 3 && track.path[2] == "position");
                Check(importSucceeded && importedPosition != null && importedPosition.keys.Zip(importedPosition.keys.Skip(1),
                    (left, right) => right.time - left.time >= .00001).All(spaced => spaced),
                    "Generated animation samples do not overlap nearby authored keys");
                Check(rigActor.animation_tracks.Any(track=>track.path.Length==3&&track.path[0]=="bone_poses"&&
                    track.path[2]=="rotation"&&track.keys.Count>=2&&track.keys[0].interpolation==ActorKeyframe.Interpolation.STEP),
                    "Discrete source tracks retain hold interpolation");
                if(importSucceeded)
                {
                    editor.canvas!.playhead=.5;editor._evaluate_runtimes();await Frames();
                    Check(actorSkeleton.GetBonePosePosition(2).DistanceTo(restPosition+Vector3.Up*.1f)<.01f,
                        "Imported bone animation evaluates at the scene playhead");
                    model.undo();
                    Check(rigActor.animation_tracks.Count==0,"Undo removes the imported bone animation");
                    int duplicateTrack = sourceAnimation.AddTrack(Animation.TrackType.Position3D);
                    sourceAnimation.TrackSetPath(duplicateTrack, new NodePath(".:" + actorSkeleton.GetBoneName(2)));
                    sourceAnimation.PositionTrackInsertKey(duplicateTrack, 0, restPosition + Vector3.Right);
                    sourceAnimation.PositionTrackInsertKey(duplicateTrack, 1, restPosition + Vector3.Right * 2);
                    string duplicateResult = ActorRigAnimationTransfer.ImportAnimation(model, rigActor, actorSkeleton, sourcePlayer, sourceAnimation, 4);
                    Check(duplicateResult.Contains("same bone channel", StringComparison.Ordinal) && rigActor.animation_tracks.Count == 0,
                        "Ambiguous imported tracks are rejected without changing animation");
                    sourcePlayer.RootNode = new NodePath("missing_root");
                    string missingRoot = ActorRigAnimationTransfer.ImportAnimation(model, rigActor, actorSkeleton, sourcePlayer, sourceAnimation, 4);
                    Check(missingRoot.Contains("root node could not be found", StringComparison.Ordinal) && rigActor.animation_tracks.Count == 0,
                        "An invalid AnimationPlayer root is rejected without redirecting tracks");
                    sourcePlayer.RootNode = new NodePath("..");
                    editor.canvas.playhead=0;editor._evaluate_runtimes();await Frames();
                }
            }
            sourcePlayer.QueueFree();
            var targetRig = rigActor.copy_actor();
            targetRig.id = ActorData.new_id();
            model.actors.Add(targetRig);
            using (var rigBones = rigActor.values["rig_bones"].AsGodotArray())
            {
                string[] pathToRotation = ActorRigBoneAddress.Path(rigBones, 2, "rotation");
                using(var rotationTrack=new ActorAnimationTrack{path=pathToRotation})
                {
                    rotationTrack.keys.Add(new ActorKeyframe{time=0,value=new Vector3(0,170,0)});
                    rotationTrack.keys.Add(new ActorKeyframe{time=1,value=new Vector3(0,-170,0)});
                    var halfwayRotation=Quaternion.FromEuler(rotationTrack.sample(.5).AsVector3()*(Mathf.Pi/180));
                    var expectedRotation=Quaternion.FromEuler(new Vector3(0,Mathf.Pi,0));
                    Check(Math.Abs(halfwayRotation.Dot(expectedRotation))>.9999f,"Bone rotation keys interpolate across the shortest arc");
                }
                using(var sampledActor=new ActorData())
                {
                    sampledActor.values["rig_bones"]=rigBones.Duplicate(true);
                    sampledActor.values["bone_poses"]=new Settings{[pathToRotation[1]]=new Settings{["rotation"]=Vector3.Zero}};
                    for(int axis=0;axis<2;axis++)
                    {
                        var componentTrack=new ActorAnimationTrack{path=pathToRotation,component=axis,component_base=Vector3.Zero};
                        componentTrack.keys.Add(new ActorKeyframe{time=0,value=(double)(axis+1)});
                        componentTrack.keys.Add(new ActorKeyframe{time=1,value=(double)(axis+3)});
                        sampledActor.animation_tracks.Add(componentTrack);
                    }
                    using var valuesAtHalf=ActorAnimation.sampled_values(sampledActor,.5);
                    var sampledRotation=valuesAtHalf["bone_poses"].AsGodotDictionary()[pathToRotation[1]].AsGodotDictionary()["rotation"].AsVector3();
                    Check(sampledRotation==new Vector3(2,3,0),"Separated bone channels sample together at the playhead");
                    sampledActor.animation_previews["preview"]=new Settings{["path"]=pathToRotation,["value"]=new Vector3(8,9,10)};
                    using var previewValues=ActorAnimation.sampled_values(sampledActor,.5);
                    Check(previewValues["bone_poses"].AsGodotDictionary()[pathToRotation[1]].AsGodotDictionary()["rotation"].AsVector3()==new Vector3(8,9,10),
                        "Bone animation previews override the sampled tracks");
                }
                if(pathToRotation[1]!="2")
                {
                    using var mixedActor=new ActorData{id=ActorData.new_id(),type_id=new StringName("skeleton_rig")};
                    mixedActor.values["rig_bones"]=rigBones.Duplicate(true);
                    mixedActor.values["bone_poses"]=new Settings{[pathToRotation[1]]=new Settings{["rotation"]=Vector3.Zero}};
                    ActorAnimationTrack Part(string bone,int component,float value)
                    {
                        var part=new ActorAnimationTrack{path=new[]{"bone_poses",bone,"rotation"},component=component,component_base=Vector3.Zero};
                        part.keys.Add(new ActorKeyframe{id=ActorData.new_id(),time=0,value=value});return part;
                    }
                    mixedActor.animation_tracks.Add(Part("2",0,4));mixedActor.animation_tracks.Add(Part("2",1,9));
                    mixedActor.animation_tracks.Add(Part(pathToRotation[1],0,7));
                    using var mixed=ActorAnimation.sampled_values(mixedActor,0);
                    var rotation=mixed["bone_poses"].AsGodotDictionary()[pathToRotation[1]].AsGodotDictionary()["rotation"].AsVector3();
                    Check(rotation==new Vector3(7,9,0),
                        "Separated legacy and stable bone tracks merge per component with stable precedence");
                    mixedActor.animation_tracks.Clear();
                    mixedActor.animation_tracks.Add(Part(pathToRotation[1],0,7));
                    var precedenceWhole=new ActorAnimationTrack{path=pathToRotation};
                    precedenceWhole.keys.Add(new ActorKeyframe{id=ActorData.new_id(),time=0,value=new Vector3(4,9,12)});
                    mixedActor.animation_tracks.Add(precedenceWhole);
                    using(var wholeValues=ActorAnimation.sampled_values(mixedActor,0))
                    {
                        var sampled=wholeValues["bone_poses"].AsGodotDictionary()[pathToRotation[1]].AsGodotDictionary()["rotation"].AsVector3();
                        var sampledInspector=ActorAnimation.sampled_value(mixedActor,pathToRotation,0,Vector3.Zero).AsVector3();
                        Check(sampled==new Vector3(4,9,12)&&sampledInspector==sampled,
                            "A whole stable bone track overrides stale separated tracks regardless of track order");
                    }
                    mixedActor.animation_tracks.Clear();
                    var wholeLegacy=new ActorAnimationTrack{path=new[]{"bone_poses","2","rotation"}};
                    wholeLegacy.keys.Add(new ActorKeyframe{id=ActorData.new_id(),time=0,value=new Vector3(4,9,12)});
                    mixedActor.animation_tracks.Add(wholeLegacy);mixedActor.animation_tracks.Add(Part(pathToRotation[1],0,7));
                    using var mixedWhole=ActorAnimation.sampled_values(mixedActor,0);
                    var combined=mixedWhole["bone_poses"].AsGodotDictionary()[pathToRotation[1]].AsGodotDictionary()["rotation"].AsVector3();
                    Check(combined==new Vector3(7,9,12),
                        "A legacy whole-vector bone track supplies channels not overridden by stable components");
                    Check(ActorAnimation.sampled_value(mixedActor,pathToRotation,0,Vector3.Zero).AsVector3()==combined,
                        "Inspector sampling agrees with playback for mixed bone tracks");
                    mixedActor.animation_previews["legacy-preview"]=new Settings{["path"]=new[]{"bone_poses","2","rotation"},["value"]=new Vector3(3,5,7)};
                    using(var previewMixed=ActorAnimation.sampled_values(mixedActor,0))
                    {
                        var playbackPreview=previewMixed["bone_poses"].AsGodotDictionary()[pathToRotation[1]].AsGodotDictionary()["rotation"].AsVector3();
                        Check(ActorAnimation.sampled_value(mixedActor,pathToRotation,0,Vector3.Zero).AsVector3()==playbackPreview&&playbackPreview==new Vector3(3,5,7),
                            "Legacy bone previews agree with stable-ID inspector values");
                    }
                    mixedActor.animation_previews.Clear();
                    model.actors.Add(mixedActor);
                    string copiedMixed=ActorRigAnimationTransfer.Copy(model,mixedActor,targetRig,true,true,
                        new Dictionary<int,int>{{2,2}});
                    using var copiedValues=ActorAnimation.sampled_values(targetRig,0);
                    string[] targetPath=ActorRigBoneAddress.Path(targetRig.values["rig_bones"].AsGodotArray(),2,"rotation");
                    var copiedRotation=copiedValues["bone_poses"].AsGodotDictionary()[targetPath[1]].AsGodotDictionary()["rotation"].AsVector3();
                    Check(copiedMixed.StartsWith("Copied",StringComparison.Ordinal)&&copiedRotation.DistanceTo(combined)<.01f,
                        "Copying rig animation preserves combined legacy and stable bone channels");
                    // Do not leave this successful retarget on the destination
                    // of the later atomic-rejection test.
                    if(copiedMixed.StartsWith("Copied",StringComparison.Ordinal))model.undo();
                    model.actors.Remove(mixedActor);
                    mixedActor.animation_tracks.Clear();
                    mixedActor.animation_tracks.Add(wholeLegacy);
                    Check(ActorAnimation.sampled_value(mixedActor,pathToRotation,0,Vector3.Zero).AsVector3()==new Vector3(4,9,12),
                        "The stable bone inspector reads a legacy-only animation track");
                    mixedActor.animation_tracks.Clear();
                    var wholeStable=new ActorAnimationTrack{path=pathToRotation};
                    wholeStable.keys.Add(new ActorKeyframe{id=ActorData.new_id(),time=0,value=new Vector3(11,12,13)});
                    mixedActor.animation_tracks.Add(wholeStable);
                    Check(ActorAnimation.sampled_value(mixedActor,new[]{"bone_poses","2","rotation"},0,Vector3.Zero).AsVector3()==new Vector3(11,12,13),
                        "A legacy bone inspector address reads a stable-only animation track");
                    mixedActor.animation_tracks.Add(wholeLegacy);
                    Check(ActorAnimation.sampled_value(mixedActor,new[]{"bone_poses","2","rotation"},0,Vector3.Zero).AsVector3()==new Vector3(11,12,13),
                        "Stable bone animation takes precedence even through a legacy inspector address");
                    using var smallSource=new ActorData{id=ActorData.new_id(),type_id=new StringName("skeleton_rig")};
                    using var smallTarget=new ActorData{id=ActorData.new_id(),type_id=new StringName("skeleton_rig")};
                    Settings SmallBone(string id,float length,Basis basis)=>new(){["id"]=id,["name"]="Root",["parent"]=-1,
                        ["rest"]=new Transform3D(basis,Vector3.Zero),["length"]=length};
                    smallSource.values["rig_bones"]=new GArray{SmallBone("s",1e-10f,Basis.FromScale(new Vector3(-1,1,1)))};
                    smallTarget.values["rig_bones"]=new GArray{SmallBone("t",2e-10f,Basis.Identity)};
                    smallSource.values["bone_poses"]=new Settings{["s"]=new Settings{["position"]=Vector3.Zero}};
                    smallTarget.values["bone_poses"]=new Settings{["t"]=new Settings{["position"]=Vector3.Zero}};
                    var smallMotion=new ActorAnimationTrack{path=new[]{"bone_poses","s","position"}};
                    smallMotion.keys.Add(new ActorKeyframe{id=ActorData.new_id(),time=0,value=Vector3.Right*1e-10f});
                    smallSource.animation_tracks.Add(smallMotion);model.actors.Add(smallSource);model.actors.Add(smallTarget);
                    string smallStatus=ActorRigAnimationTransfer.Copy(model,smallSource,smallTarget,true,false,new Dictionary<int,int>{{0,0}});
                    using var smallValues=ActorAnimation.sampled_values(smallTarget,0);
                    var smallPosition=smallValues["bone_poses"].AsGodotDictionary()["t"].AsGodotDictionary()["position"].AsVector3();
                    Check(smallStatus.StartsWith("Copied",StringComparison.Ordinal)&&Math.Abs(smallPosition.X/2e-10f-1)<.0001,
                        "Copying translation between reflected and tiny rigs uses proper axes and relative bone lengths");
                    if(smallStatus.StartsWith("Copied",StringComparison.Ordinal))model.undo();
                    model.actors.Remove(smallSource);model.actors.Remove(smallTarget);
                }
                var hold = new ActorAnimationTrack { path = pathToRotation, component = 0, component_base = Vector3.Zero };
                hold.keys.Add(new ActorKeyframe { id = ActorData.new_id(), time = 0, value = 0.0, interpolation = ActorKeyframe.Interpolation.STEP });
                hold.keys.Add(new ActorKeyframe { id = ActorData.new_id(), time = 1, value = 60.0 });
                var eased = new ActorAnimationTrack { path = pathToRotation, component = 1, component_base = Vector3.Zero };
                var curve = new Curve(); curve.AddPoint(Vector2.Zero); curve.AddPoint(new Vector2(.5f, .1f)); curve.AddPoint(Vector2.One);
                eased.keys.Add(new ActorKeyframe { id = ActorData.new_id(), time = 0, value = 0.0, value_curve = curve });
                eased.keys.Add(new ActorKeyframe { id = ActorData.new_id(), time = 1, value = 90.0 });
                rigActor.animation_tracks.Add(hold); rigActor.animation_tracks.Add(eased);
                var legacy = new ActorAnimationTrack { path = new[] { "bone_poses", "2", "rotation" } };
                legacy.keys.Add(new ActorKeyframe { id = ActorData.new_id(), time = 0, value = Vector3.One * 40 });
                legacy.keys.Add(new ActorKeyframe { id = ActorData.new_id(), time = 1, value = Vector3.One * 80 });
                if (pathToRotation[1] != "2") rigActor.animation_tracks.Add(legacy);
                string copied = ActorRigAnimationTransfer.Copy(model, rigActor, targetRig, false, false,
                    new Dictionary<int, int> { [2] = 2 }, samplesPerSecond: 1);
                var resultTrack = targetRig.animation_tracks.FirstOrDefault(track => track.path.Length == 3 && track.path[2] == "rotation");
                Check(copied.StartsWith("Copied ", StringComparison.Ordinal) && resultTrack != null &&
                    Math.Abs(resultTrack.sample(.5).AsVector3().Y - eased.sample(.5).AsSingle()) < 2,
                    "Retargeting preserves an eased component while another component holds a step");
                Check(targetRig.animation_tracks.Count(track => track.path.Length == 3 && track.path[2] == "rotation") == 1,
                    "Retargeting resolves legacy and stable paths to one preferred bone track");
                if (copied.StartsWith("Copied ", StringComparison.Ordinal)) model.undo();
                rigActor.animation_tracks.Remove(legacy);
                hold.keys.Add(new ActorKeyframe { id = ActorData.new_id(), time = .500005, value = 30.0 }); hold.sort_keys();
                eased.keys.Add(new ActorKeyframe { id = ActorData.new_id(), time = .5, value = 15.0 }); eased.sort_keys();
                var unchangedTracks=targetRig.animation_tracks.ToArray();
                string overlapping = ActorRigAnimationTransfer.Copy(model, rigActor, targetRig, false, false,
                    new Dictionary<int, int> { [2] = 2 }, samplesPerSecond: 1);
                Check(overlapping.Contains("less than 0.00001", StringComparison.Ordinal) &&
                    unchangedTracks.SequenceEqual(targetRig.animation_tracks),
                    "Retargeting rejects component keys that cannot be represented distinctly without replacing existing tracks: "+overlapping);
                rigActor.animation_tracks.Remove(hold); rigActor.animation_tracks.Remove(eased);
            }
            model.actors.Remove(targetRig);
            async Task Seek(double time)
            {
                editor.canvas!.playhead = time;
                editor._evaluate_runtimes();
                await Frames();
            }
            // Temporary animation tracks were edited directly for the
            // retargeting fixture. Evaluate after removing them before
            // using the rendered attachment as a rest-pose baseline.
            await Seek(0);
            var visual = Visual();
            Check(visual.Skin != null && visual.GetNode(visual.Skeleton) == actorSkeleton, "The imported mesh resolves its corresponding skin and skeleton");
            Check(visual.GlobalTransform.IsEqualApprox(actorSkeleton.GlobalTransform), "Rig-local vertices avoid double transforms");
            var gearActor = Named(gear.title);
            Transform3D bind = Content(gearActor).GlobalTransform;
            Check(bind.IsEqualApprox(session.document.world_transform(gear)), $"The rigid part starts at its original affine pose: actual {bind}, expected {session.document.world_transform(gear)}");
            model.select(model.clip_for_actor_id(rigActor.id)!.id);
            await Frames();
            using var rigBoneDefinitions=rigActor.get_value("rig_bones").AsGodotArray();
            var stableRotationPath=ActorRigBoneAddress.Path(rigBoneDefinitions,2,"rotation");
            var original = rigActor.get_value("bone_poses").AsGodotDictionary()[stableRotationPath[1]].AsGodotDictionary()["rotation"].AsVector3();
            ActorSkeletonPose.key_pose(model, rigActor, 2);
            await Seek(2);
            ActorSkeletonPose.commit(model, ActorSkeletonPose.capture(model, rigActor), 2,
                new Settings { ["rotation"] = original + Vector3.Back * 70 }, false);
            await Seek(1);
            Check(rigActor.animation_tracks.Count == 3 && rigActor.animation_track(stableRotationPath)?.keys.Count == 2,
                "Authored rig poses use editable scene keyframes");
            Check(!Content(gearActor).GlobalTransform.IsEqualApprox(bind), "Rigid mechanical parts follow animated bones");
            Transform3D relativeRest = KiwiRigMath.globals((GArray)rig.bones)[2];
            var world = actorSkeleton.GlobalTransform;
            var expected = world * actorSkeleton.GetBoneGlobalPose(2) * relativeRest.AffineInverse() *
                world.AffineInverse() * session.document.world_transform(gear);
            Check(actorSkeleton.GetBoneCount() == rig.bones.Count && Content(gearActor).GlobalTransform.IsEqualApprox(expected),
                $"Rigid attachments match the exact rest-to-pose delta: actual {Content(gearActor).GlobalTransform}, expected {expected}");
            using var baked = visual.BakeMeshFromCurrentSkeletonPose();
            Check(baked?.GetSurfaceCount() > 0, "Native skin can bake the current rendered pose");
            await Seek(1);
            Check(Content(gearActor).GlobalTransform.IsEqualApprox(expected), "Evaluating the same frame does not compound transforms");
            var affine = new Transform3D(new Basis(new Vector3(1, .2f, 0), new Vector3(.3f, 1, 0), Vector3.Back),
                new Vector3(2, 3, 4));
            Runtime(gearActor).Call("apply_remote_transform", affine, true, true, true);
            Check(Content(gearActor).GlobalTransform.IsEqualApprox(affine),
                "Restoring a rigid attachment retains its full affine basis");
            var movedAffine = affine; movedAffine.Origin += Vector3.Right;
            Runtime(gearActor).Call("apply_remote_transform", movedAffine, true, false, false);
            Check(Content(gearActor).GlobalTransform.IsEqualApprox(movedAffine),
                "Changing only remote position preserves an existing sheared basis");
            Runtime(gearActor).Call("apply_remote_transform", Transform3D.Identity, false, false, false);
            Check(Content(gearActor).GlobalTransform.IsEqualApprox(movedAffine),
                "Disabling all remote transform channels leaves the rigid attachment unchanged");
            var modelRootRuntime = Runtime(Named(container.title));
            var rootNode = modelRootRuntime.Get("transform_node").As<Node3D>();
            var rootAnchor = modelRootRuntime.Get("parenting_anchor").As<Node3D>();
            modelRootRuntime.Call("apply_remote_transform", affine, true, true, true);
            Check(rootNode.GlobalTransform.IsEqualApprox(affine) && rootAnchor.GlobalTransform.IsEqualApprox(affine),
                "A model hierarchy point preserves the complete affine transform for its children");
            modelRootRuntime.Call("apply_remote_transform", movedAffine, true, false, false);
            Check(rootNode.GlobalTransform.IsEqualApprox(movedAffine) && rootAnchor.GlobalTransform.IsEqualApprox(movedAffine),
                "Moving a model hierarchy point preserves its sheared basis");
            modelRootRuntime.Call("apply_remote_transform", Transform3D.Identity, false, false, false);
            Check(rootNode.GlobalTransform.IsEqualApprox(movedAffine),
                "Disabling all remote channels leaves a hierarchy point unchanged");
            await Seek(1);
            using var captured = editor.capture_scene_data();
            Check(ResourceSaver.Save(captured, saved) == Error.Ok, "A rigged composition saves as an ordinary scene");
            async Task Reopen()
            {
                using var loaded = ResourceLoader.Load<ActorSceneData>(saved, cacheMode: ResourceLoader.CacheMode.Ignore);
                editor.restore_scene_data(loaded);
                await Frames();
            }
            await Reopen();
            Check(Named(rig.title).animation_tracks.Count == 3 && Content(Named(gear.title)).GlobalTransform.IsEqualApprox(expected),
                "The reopened scene retains poses and rigid attachments");
            using var revised = session.document.snapshot();
            var changed = revised.component(rig.id)!;
            var joints = KiwiRigMath.globals((GArray)changed.bones);
            KiwiRigMath.move_joint(changed, 1, true, KiwiRigMath.tail(changed.bones[1], joints[1]) + Vector3.Right * 0.4f);
            KiwiRigEditor.refresh_bindings(revised, changed);
            Check(ResourceSaver.Save(revised, path) == Error.Ok, "Changed source rest data can be saved independently");
            KiwiModelSourceLink.invalidate(path);
            GetTree().CallGroup("actor_shader_runtimes", "refresh_saved_model", path);
            await Seek(1);
            var compatible = Named(body.title).get_value("model_component_data").As<KiwiModelComponent>().skin!;
            Check(Visual().Skin.GetBindPose(2).IsEqualApprox(compatible.GetBindPose(2)), "A rest-structure change keeps the scene's compatible embedded skin");
            Check(Content(Named(gear.title)).GlobalTransform.IsEqualApprox(expected), "Source rest edits preserve existing scene animation");
            var oldBind = compatible.GetBindPose(2);
            await Reopen();
            Check(Visual().Skin.GetBindPose(2).IsEqualApprox(oldBind), "Reopening still restores the compatible skin snapshot");
            var constrained = Named(rig.title);
            var definition = editor.registry.get_definition("skeleton_rig")!;
            model.select(model.clip_for_actor_id(constrained.id)!.id);
            await Seek(.5);
            var installed = ((ActorSkeletonRigRuntime)Runtime(constrained)).skeleton!;
            Vector3 root = installed.GetBoneGlobalPose(1).Origin;
            float firstLength = root.DistanceTo(installed.GetBoneGlobalPose(2).Origin);
            using var authored = constrained.get_value("rig_bones").AsGodotArray();
            float tipLength = (float)authored[2].AsGodotDictionary()["length"].AsDouble();
            float span = firstLength + tipLength;
            Vector3 startTarget = root + new Vector3(.3f, .65f, 0) * span;
            Vector3 endTarget = root + new Vector3(-.16f, .78f, 0) * span;
            model.edit_property(constrained, definition, "ik_target", startTarget);
            inspector = new ActorInspector();
            AddChild(inspector);
            inspector.setup(model, editor.registry, new ActorInspectorState());
            await Frames();
            var picker = inspector.FindChild("RigIkTip", true, false) as OptionButton;
            int option = picker == null ? -1 : Enumerable.Range(0, picker.ItemCount)
                .FirstOrDefault(index => picker.GetItemMetadata(index).AsInt32() == 2, -1);
            Check(option >= 0, "The rig inspector lists connected bones as IK chain tips");
            if (option >= 0) picker!.EmitSignal(OptionButton.SignalName.ItemSelected, (long)option);
            else model.edit_property(constrained, definition, "ik_tip_bone", 2);
            Vector3 Tip()
            {
                var native = ((ActorSkeletonRigRuntime)Runtime(Named(rig.title))).skeleton!;
                return native.GetBoneGlobalPose(2) * (Vector3.Up * tipLength);
            }
            await Seek(.5);
            Check(Tip().DistanceTo(startTarget) < .003f, $"A live IK chain moves the rendered skeleton tip to its target ({Tip().DistanceTo(startTarget):F4})");
            model.undo();
            await Seek(.5);
            Check(Tip().DistanceTo(startTarget) > .05f, "Undo removes the IK override and restores the authored pose");
            model.redo();
            model.add_keyframe(constrained, new[] { "ik_target" }, "IK target", startTarget);
            await Seek(1.5);
            model.add_keyframe(constrained, new[] { "ik_target" }, "IK target", endTarget);
            await Seek(1);
            var halfway = startTarget.Lerp(endTarget, .5f);
            Check(Tip().DistanceTo(halfway) < .003f, $"The scene timeline interpolates the IK target while scrubbing ({Tip().DistanceTo(halfway):F4})");
            using (var animatedRig = editor.capture_scene_data())
                Check(ResourceSaver.Save(animatedRig, saved) == Error.Ok, "A scene saves the live IK constraint and its keys");
            await Reopen();
            await Seek(.5);
            Check(Tip().DistanceTo(startTarget) < .003f &&
                Named(rig.title).animation_track(new[] { "ik_target" })?.keys.Count == 2,
                "Reopening and rewinding reproduce the keyed IK result");
            constrained = Named(rig.title);
            model.select(model.clip_for_actor_id(constrained.id)!.id);
            model.edit_property(constrained, definition, "ik_tip_bone", -1);
            await Seek(.5);
            var addChain = (Button?)inspector.FindChild("AddRigChain", true, false);
            if (addChain == null) throw new InvalidOperationException("The multi-chain IK inspector did not appear.");
            string[] Chains()
            {
                using var state = ActorRigChains.Read(constrained);
                return ActorRigChains.Order(state);
            }
            Skeleton3D Live() => ((ActorSkeletonRigRuntime)Runtime(constrained)).skeleton!;
            Vector3 ChainTail(int bone)
            {
                using var data = constrained.get_value("rig_bones").AsGodotArray();
                using var row = data[bone].AsGodotDictionary();
                return Live().GetBoneGlobalPose(bone) * (Vector3.Up * row["length"].AsSingle());
            }
            float ChainSpan(int rootBone, int tipBone) =>
                Live().GetBoneGlobalPose(rootBone).Origin.DistanceTo(Live().GetBoneGlobalPose(tipBone).Origin) +
                Live().GetBoneGlobalPose(tipBone).Origin.DistanceTo(ChainTail(tipBone));
            constrained.SetMeta("editor_selected_bone", 1);
            addChain.EmitSignal(Button.SignalName.Pressed);
            string first = Chains().Single();
            Vector3 targetA = Live().GetBoneGlobalPose(0).Origin + new Vector3(.29f, .72f, 0) * ChainSpan(0, 1);
            ActorRigChains.Set(model, constrained, first, "target", targetA);
            await Seek(.5);
            constrained.SetMeta("editor_selected_bone", 3);
            addChain.EmitSignal(Button.SignalName.Pressed);
            string second = Chains()[1];
            Vector3 targetB = Live().GetBoneGlobalPose(2).Origin + new Vector3(-.24f, .68f, 0) * ChainSpan(2, 3);
            ActorRigChains.Set(model, constrained, second, "target", targetB);
            await Seek(.5);
            Check(ChainTail(1).DistanceTo(targetA) < .003f && ChainTail(3).DistanceTo(targetB) < .003f,
                "Two independent IK chains solve together in the actual scene skeleton");
            ((Button)inspector.FindChild("rig_chain_target_insert_keyframe", true, false)!).EmitSignal(Button.SignalName.Pressed);
            await Seek(1.5);
            var targetX = (DragNumber)inspector.FindChild("RigChain_target_0", true, false)!;
            targetX.Value += .12;
            var editedTarget = ActorRigChains.Value(constrained, second, "target").AsVector3();
            await Seek(1);
            string[] trackPath = ActorRigChains.Path(second, "target");
            Check(constrained.animation_track(trackPath)?.keys.Count == 2 && ChainTail(1).DistanceTo(targetA) < .003f &&
                ChainTail(3).DistanceTo(targetB.Lerp(editedTarget, .5f)) < .003f,
                "Editing a keyed chain inserts a new target key and keeps the other chain stable");
            ((Button)inspector.FindChild("RemoveRigChain", true, false)!).EmitSignal(Button.SignalName.Pressed);
            Check(Chains().SequenceEqual(new[] { first }) && constrained.animation_track(trackPath) == null,
                "Removing an IK chain removes only its own tracks");
            model.undo();
            Check(Chains().SequenceEqual(new[] { first, second }) && constrained.animation_track(trackPath)?.keys.Count == 2,
                "One undo restores the chain and its animation");
            using (var multiChain = editor.capture_scene_data())
                Check(ResourceSaver.Save(multiChain, saved) == Error.Ok, "Multiple chains save with the scene");
            await Reopen();
            constrained = Named(rig.title);
            await Seek(.5);
            Check(Chains().SequenceEqual(new[] { first, second }) && ChainTail(3).DistanceTo(targetB) < .003f,
                "Saved chains and their targets reproduce the scrubbed pose after reopening");
            model.select(model.clip_for_actor_id(constrained.id)!.id);
            await Frames();
            var list = (OptionButton)inspector.FindChild("RigChains", true, false)!;
            int secondSlot = Enumerable.Range(0, list.ItemCount).Single(i => list.GetItemMetadata(i).AsString() == second);
            list.EmitSignal(OptionButton.SignalName.ItemSelected, (long)secondSlot);
            float Angle()
            {
                Vector3 root = Live().GetBoneGlobalPose(2).Origin, joint = Live().GetBoneGlobalPose(3).Origin;
                return Mathf.RadToDeg((joint - root).AngleTo(ChainTail(3) - joint));
            }
            float free = Angle();
            var min = (DragNumber)inspector.FindChild("RigChainMinimumFlexion", true, false)!;
            var max = (DragNumber)inspector.FindChild("RigChainMaximumFlexion", true, false)!;
            float lowerBound = Math.Min(165, free + 26), upperBound = Math.Max(10, free - 24);
            min.Value = lowerBound;
            await Seek(.5);
            Check(Math.Abs(Angle() - lowerBound) < .04 &&
                ChainTail(1).DistanceTo(targetA) < .003f,
                $"The selected chain limits extension without moving unrelated bones ({Angle():F2}°, required {lowerBound:F2}°)");
            model.undo();
            await Seek(.5);
            Check(Math.Abs(Angle() - free) < .04, "Undo restores the unrestricted chain response");
            max.Value = upperBound;
            await Seek(.5);
            Check(Math.Abs(Angle() - upperBound) < .04,
                $"Maximum flexion prevents the chain folding farther ({Angle():F2}°, limit {upperBound:F2}°)");
            ((Button)inspector.FindChild("rig_chain_flexion_insert_keyframe", true, false)!).EmitSignal(Button.SignalName.Pressed);
            await Seek(1.5);
            max.Value = 180;
            await Seek(.5);
            Check(constrained.animation_track(ActorRigChains.Path(second, "flexion"))?.keys.Count == 2 &&
                Math.Abs(Angle() - upperBound) < .04, "The scene can keyframe the hinge limits independently of the target");
            using (var limitedRig = editor.capture_scene_data())
                Check(ResourceSaver.Save(limitedRig, saved) == Error.Ok, "The scene saves keyed joint limits");
            await Reopen();
            constrained = Named(rig.title);
            await Seek(.5);
            Check(Math.Abs(Angle() - upperBound) < .04, "Reopening the scene reproduces the keyed joint limit");

            var pointDefinition = editor.registry.get_definition("point_3d")!;
            Vector3 shoulder = Live().GetBoneGlobalPose(0).Origin;
            float reach = ChainSpan(0, 1);
            Vector3 localGoal = shoulder + new Vector3(.30f, .58f, .13f) * reach;
            Vector3 nextGoal = shoulder + new Vector3(.16f, .66f, .28f) * reach;
            Vector3 localPole = shoulder + new Vector3(-.25f, .8f, .65f) * reach;
            var rigWorld = Live().GlobalTransform;
            model.selected_layer = 40;
            var goalClip = model.create_actor(pointDefinition, 0, new Settings { [new StringName("position")] = rigWorld * localGoal })!;
            model.selected_layer = 41;
            var poleClip = model.create_actor(pointDefinition, 0, new Settings { [new StringName("position")] = rigWorld * localPole })!;
            var goal = model.actor_for_id(goalClip.actor_id)!;
            var pole = model.actor_for_id(poleClip.actor_id)!;
            model.select(model.clip_for_actor_id(constrained.id)!.id);
            await Seek(.5);
            var chainPicker = (OptionButton)inspector.FindChild("RigChains", true, false)!;
            int firstSlot = Enumerable.Range(0, chainPicker.ItemCount).Single(i => chainPicker.GetItemMetadata(i).AsString() == first);
            chainPicker.EmitSignal(OptionButton.SignalName.ItemSelected, (long)firstSlot);
            void Link(string field, ActorData binding)
            {
                var optionPicker = (OptionButton)inspector.FindChild("RigChain_" + field, true, false)!;
                int slot = Enumerable.Range(0, optionPicker.ItemCount).Single(i => optionPicker.GetItemMetadata(i).AsString() == binding.id);
                optionPicker.EmitSignal(OptionButton.SignalName.ItemSelected, (long)slot);
            }
            Link("target_actor", goal);
            Link("pole_actor", pole);
            await Seek(.5);
            var forward = (localGoal - shoulder).Normalized();
            var wantedBend = localPole - shoulder;
            var actualBend = Live().GetBoneGlobalPose(1).Origin - shoulder;
            Vector3 Perpendicular(Vector3 direction) => (direction - forward * direction.Dot(forward)).Normalized();
            Check(ChainTail(1).DistanceTo(localGoal) < .003f &&
                Perpendicular(wantedBend).Dot(Perpendicular(actualBend)) > .99f,
                "Scene actors drive the actual IK target and pole in rig-local space");
            model.add_keyframe(goal, new[] { "position" }, "Goal position", rigWorld * localGoal);
            await Seek(1.5);
            model.add_keyframe(goal, new[] { "position" }, "Goal position", rigWorld * nextGoal);
            await Seek(1);
            Check(ChainTail(1).DistanceTo(localGoal.Lerp(nextGoal, .5f)) < .003f,
                "The rig follows the anchor's interpolated position in the same scene frame");
            string goalBone = authored[1].AsGodotDictionary()["name"].AsString();
            var physics = (KiwiTimelinePhysics)editor.physics;
            Transform3D visibleBone = Live().GlobalTransform * Live().GetBoneGlobalPose(1);
            var attachmentPose = physics.bone_world(constrained.id, goalBone, 1);
            Check(attachmentPose.IsEqualApprox(visibleBone), "Physics and guide attachments sample the same linked IK bone pose as rendering");
            using (var copy = constrained.copy_actor())
            {
                using var ids = new Settings { [goal.id] = "copied_goal", [pole.id] = "copied_pole" };
                ActorRigChains.RemapActorLinks(copy, ids, true);
                Check(ActorRigChains.Value(copy, first, "target_actor").AsString() == "copied_goal" &&
                    ActorRigChains.Value(copy, first, "pole_actor").AsString() == "copied_pole" &&
                    ActorRigChains.Value(constrained, first, "target_actor").AsString() == goal.id,
                    "Instancing remaps both anchor IDs without changing the linked source rig");
            }
            using (var anchoredRig = editor.capture_scene_data())
                Check(ResourceSaver.Save(anchoredRig, saved) == Error.Ok, "The scene saves its rig's actor links");
            await Reopen();
            constrained = Named(rig.title);
            await Seek(1);
            Check(ActorRigChains.Value(constrained, first, "target_actor").AsString() == goal.id &&
                ChainTail(1).DistanceTo(localGoal.Lerp(nextGoal, .5f)) < .003f,
                "Reopening reproduces the rig pose driven by an animated scene actor");
            Check(physics.bone_world(constrained.id, goalBone, 1).IsEqualApprox(
                Live().GlobalTransform * Live().GetBoneGlobalPose(1)), "Attachment sampling remains aligned after reopening");

            ActorRigChains.Set(model, constrained, first, "enabled", false);
            ActorRigChains.Set(model, constrained, second, "enabled", false);
            model.select(model.clip_for_actor_id(constrained.id)!.id);
            await Seek(.5);
            Vector3 chainRoot = Live().GetBoneGlobalPose(0).Origin;
            Vector3[] measurement = Enumerable.Range(0, 4).Select(i => Live().GetBoneGlobalPose(i).Origin)
                .Append(ChainTail(3)).ToArray();
            float[] lengths = Enumerable.Range(0, 4).Select(i => measurement[i].DistanceTo(measurement[i + 1])).ToArray();
            var fullTarget = chainRoot + new Vector3(.27f, .61f, .26f) * lengths.Sum();
            var laterTarget = chainRoot + new Vector3(.37f, .51f, -.12f) * lengths.Sum();
            constrained.SetMeta("editor_selected_bone", 3);
            ((Button)inspector.FindChild("AddRigChain", true, false)!).EmitSignal(Button.SignalName.Pressed);
            string full = Chains()[^1];
            var countPicker = (OptionButton)inspector.FindChild("RigChainSegments", true, false)!;
            int allFour = Enumerable.Range(0, countPicker.ItemCount).Single(index => countPicker.GetItemId(index) == 4);
            countPicker.EmitSignal(OptionButton.SignalName.ItemSelected, (long)allFour);
            model.undo();
            bool reverted = ActorRigChains.Value(constrained, full, "segments", 2).AsInt32() == 2;
            model.redo();
            ActorRigChains.Set(model, constrained, full, "target", fullTarget);
            await Seek(.5);
            var updated = Enumerable.Range(0, 4).Select(i => Live().GetBoneGlobalPose(i).Origin).Append(ChainTail(3)).ToArray();
            Check(reverted && ChainTail(3).DistanceTo(fullTarget) < .003f &&
                Enumerable.Range(0, 4).All(i => Math.Abs(updated[i].DistanceTo(updated[i + 1]) - lengths[i]) < .001f),
                $"Four-bone IK reaches the target without stretching the chain and supports undo ({ChainTail(3).DistanceTo(fullTarget):F4})");
            model.add_keyframe(constrained, ActorRigChains.Path(full, "target"), "Full chain target", fullTarget);
            await Seek(1.5);
            model.add_keyframe(constrained, ActorRigChains.Path(full, "target"), "Full chain target", laterTarget);
            await Seek(1);
            using var fullBone = authored[3].AsGodotDictionary();
            string fullName = fullBone["name"].AsString();
            Check(ChainTail(3).DistanceTo(fullTarget.Lerp(laterTarget, .5f)) < .003f &&
                physics.bone_world(constrained.id, fullName, 1).IsEqualApprox(
                    Live().GlobalTransform * Live().GetBoneGlobalPose(3)),
                "A long chain follows interpolated keys and physics samples the same solved pose");
            using (var longRig = editor.capture_scene_data())
                Check(ResourceSaver.Save(longRig, saved) == Error.Ok, "The scene saves the full chain and its target keys");
            await Reopen();
            constrained = Named(rig.title);
            await Seek(1);
            Check(ActorRigChains.Value(constrained, full, "segments", 2).AsInt32() == 4 &&
                ChainTail(3).DistanceTo(fullTarget.Lerp(laterTarget, .5f)) < .003f,
                "Reopening reproduces the keyed four-bone pose");
            ActorRigChains.Set(model, constrained, full, "flexion", new Vector2(26, 33));
            await Seek(1);
            bool LimitsAndLength(bool individual = false)
            {
                var joints = Enumerable.Range(0, 4).Select(index => Live().GetBoneGlobalPose(index).Origin)
                    .Append(ChainTail(3)).ToArray();
                var segments = Enumerable.Range(0, 4).Select(index => joints[index + 1] - joints[index]).ToArray();
                return Enumerable.Range(0, 4).All(index => Math.Abs(segments[index].Length() - lengths[index]) < .001f) &&
                    Enumerable.Range(1, 3).All(index =>
                    {
                        float angle = Mathf.RadToDeg(segments[index - 1].AngleTo(segments[index]));
                        return index == 2 && individual ? angle is > 53.95f and < 58.05f : angle is > 25.95f and < 33.05f;
                    });
            }
            Check(LimitsAndLength() && physics.bone_world(constrained.id, fullName, 1).IsEqualApprox(
                Live().GlobalTransform * Live().GetBoneGlobalPose(3)),
                "Every joint in the long chain respects flexion limits in rendering and attachment physics");
            model.undo();
            await Seek(1);
            bool reset = ChainTail(3).DistanceTo(fullTarget.Lerp(laterTarget, .5f)) < .003f;
            model.redo();
            await Seek(1);
            Check(reset && LimitsAndLength(), "Long-chain flexion settings undo and redo with the same pose");
            model.select(model.clip_for_actor_id(constrained.id)!.id);
            await Seek(1);
            var currentChains = (OptionButton)inspector.FindChild("RigChains", true, false)!;
            int longIndex = Enumerable.Range(0, currentChains.ItemCount).Single(index =>
                currentChains.GetItemMetadata(index).AsString() == full);
            currentChains.EmitSignal(OptionButton.SignalName.ItemSelected, (long)longIndex);
            var jointMenu = ((MenuButton)inspector.FindChild("RigJointFlexion", true, false)!).GetPopup();
            jointMenu.EmitSignal(Popup.SignalName.AboutToPopup);
            Check(jointMenu.ItemCount == 3 && jointMenu.GetItemIndex(2) >= 0,
                "Individual limits are offered for each bend in the selected chain");
            jointMenu.EmitSignal(PopupMenu.SignalName.IdPressed, 2L);
            var jointDialog = (ConfirmationDialog)inspector.FindChild("JointFlexionDialog", true, false)!;
            ((CheckButton)jointDialog.FindChild("InheritJointFlexion", true, false)!).ButtonPressed = false;
            ((SpinBox)jointDialog.FindChild("JointFlexionMax", true, false)!).Value = 58;
            ((SpinBox)jointDialog.FindChild("JointFlexionMin", true, false)!).Value = 54;
            jointDialog.GetOkButton().EmitSignal(Button.SignalName.Pressed);
            await Seek(1);
            Check(LimitsAndLength(true) && physics.bone_world(constrained.id, fullName, 1).IsEqualApprox(
                Live().GlobalTransform * Live().GetBoneGlobalPose(3)),
                "The inspector sets a distinct range on one joint in both render and attachment evaluation");
            model.undo();
            await Seek(1);
            Check(LimitsAndLength(), "Undo restores the joint's inherited range");
            model.redo();
            await Seek(1);
            using (var rigWithOverride = editor.capture_scene_data())
                Check(LimitsAndLength(true) && ResourceSaver.Save(rigWithOverride, saved) == Error.Ok,
                    "Redo restores the individual joint range and saves it alongside the chain");
            await Reopen();
            constrained = Named(rig.title);
            await Seek(1);
            Check(LimitsAndLength(true), "Reopening the scene restores the individual joint range");
        }
        finally
        {
            ((KiwiTimelinePhysics)editor.physics).dispose();
            editor.model.history.ClearHistory();
            inspector?.QueueFree();
            editor.QueueFree();
            holder.QueueFree();
            await Frames();
            DirAccess.RemoveAbsolute(saved);
            DirAccess.RemoveAbsolute(path);
        }
    }
}
