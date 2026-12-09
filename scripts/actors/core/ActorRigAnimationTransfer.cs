using Godot;
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using GArray = Godot.Collections.Array;
using Settings = Godot.Collections.Dictionary;

internal static class ActorRigAnimationTransfer
{
    private const int KeyBudget = 16384;
    internal const string MapsProperty = "rig_retarget_maps";
    private readonly record struct Bone(string Id, string Name, string SemanticRole, Transform3D Rest, float Length, int Parent)
    { internal bool Root => Parent < 0; }

    internal static ActorAnimationTrack[] SelectSourceTracks(IEnumerable<ActorAnimationTrack> tracks,string stable,string preferred)
    {
        var active=tracks.Where(track=>track.keys.Count>0).ToArray();
        var stableTracks=active.Where(track=>track.path[1]==stable).ToArray();
        if(stableTracks.Length==0||stableTracks.Any(track=>track.component<0))
            return active.Where(track=>track.path[1]==preferred).ToArray();
        var result=new List<ActorAnimationTrack>(stableTracks);
        var components=stableTracks.Select(track=>track.component).ToHashSet();
        foreach(var track in active)
        {
            if(track.path[1]==stable)continue;
            if(track.component<0||components.Add(track.component))result.Add(track);
        }
        return result.ToArray();
    }

    internal static void RemapSavedMaps(ActorData rig,Settings ids,bool clearExternal)
    {
        if(!rig.values.TryGetValue(MapsProperty,out var value))return;
        if(value.VariantType!=Variant.Type.Dictionary)return;
        using var original=value.AsGodotDictionary();using var remapped=new Settings();
        foreach(var entry in original)
        {
            string source=entry.Key.AsString();if(source.Length==0)continue;
            string mapped=ids.TryGetValue(source,out var replacement)?replacement.AsString():clearExternal?"":source;
            if(mapped.Length==0||remapped.ContainsKey(mapped)||entry.Value.VariantType!=Variant.Type.Dictionary)continue;
            remapped[mapped]=entry.Value.AsGodotDictionary().Duplicate(true);
        }
        rig.set_value(MapsProperty,remapped.Duplicate(true));
    }

    internal static string Copy(ActorTimeline timeline, ActorData source, ActorData target, bool translation, bool scale,
        IReadOnlyDictionary<int, int>? boneMap = null, bool boneTranslation = false, double samplesPerSecond = 60)
    {
        if(!double.IsFinite(samplesPerSecond)||samplesPerSecond<1||samplesPerSecond>240)return "Choose a sampling rate from 1 to 240 samples per second.";
        if (source == target || !timeline.actors.Contains(source) || !timeline.actors.Contains(target) ||
            source.type_id.ToString() != "skeleton_rig" || target.type_id.ToString() != "skeleton_rig")
            return "Choose two different rigs from this scene.";
        var sourceBones = ReadBones(source);
        var targetBones = ReadBones(target);
        using var sourceEntries = source.values.GetValueOrDefault("rig_bones", new GArray()).AsGodotArray();
        using var targetEntries = target.values.GetValueOrDefault("rig_bones", new GArray()).AsGodotArray();
        var animatedBones = AnimatedBones(source, sourceBones.Length);
        boneMap ??= DefaultMap(source, sourceBones, targetBones);
        var assigned = new HashSet<int>();
        foreach (var (from, to) in boneMap)
            if ((uint)from >= (uint)sourceBones.Length || (uint)to >= (uint)targetBones.Length || !assigned.Add(to))
                return "Each mapped source needs a different target bone.";
        var copied = new List<ActorAnimationTrack>();
        using var animation = new ActorAnimationOperations();
        int total = 0;
        // Legacy numeric paths and stable bone IDs can both exist in a scene.
        // Group by the resolved bone, then use the same preferred address as
        // runtime playback; otherwise one source bone produces duplicate
        // destination tracks with conflicting animation.
        foreach (var group in source.animation_tracks.Where(IsBoneTrack).GroupBy(track =>
            (Bone: ActorRigBoneAddress.Index(sourceEntries, track.path[1]), Channel: track.path[2])))
        {
            int index = group.Key.Bone;
            if (index < 0 ||
                !boneMap.TryGetValue(index, out int recipientIndex)) continue;
            string preferred = ActorRigBoneAddress.ReadPath(source, sourceEntries, index, group.Key.Channel)[1];
            string stable=ActorRigBoneAddress.Key(sourceEntries,index);
            var selectedTracks = SelectSourceTracks(group,stable,preferred);
            if(selectedTracks.Length==0)continue;
            var donor = sourceBones[index];
            var recipient = targetBones[recipientIndex];
            if (!Usable(donor.Rest) || !Usable(recipient.Rest)) continue;
            string channel = group.Key.Channel;
            // Translation controls describe the destination channel, even when
            // an explicit map connects bones at different hierarchy depths.
            if (channel == "position" && !(recipient.Root ? translation : boneTranslation) || channel == "scale" && !scale) continue;

            var whole = selectedTracks.FirstOrDefault(track => track.component < 0);
            var componentTracks = selectedTracks.Where(track => track.component is >= 0 and <= 2).ToArray();
            var path = ActorRigBoneAddress.Path(targetEntries, recipientIndex, channel);
            var result = new ActorAnimationTrack { path = path, label = $"Bones / {recipient.Name} / {channel.Capitalize()}" };
            // Converting a rotation through rest bases is nonlinear in Euler
            // space. Transforming only the endpoints and keeping their curve
            // can produce a visibly different path between them. Sample the
            // evaluated source animation before changing coordinate frames.
            if (whole != null && componentTracks.Length == 0 && channel != "rotation")
            {
                foreach (var key in whole.keys)
                {
                    if (!double.IsFinite(key.time) || key.time < 0 || key.value.VariantType != Variant.Type.Vector3) continue;
                    var value = Retarget(donor, recipient, channel, key.value.AsVector3());
                    if (!value.IsFinite()) continue;
                    if (++total > KeyBudget) return "The animation is too large for one copy.";
                    var copy = key.copy_key();
                    copy.id = ActorData.new_id();
                    copy.value = value;
                    result.keys.Add(copy);
                }
            }
            else
            {
                var times = new SortedSet<double>();
                foreach (var track in selectedTracks)
                foreach (var key in track.keys)
                {
                    if (!double.IsFinite(key.time) || key.time < 0) continue;
                    times.Add(key.time);
                    if (times.Count + total > KeyBudget) return "The animation is too large for one copy.";
                }
                double priorTime = double.NegativeInfinity;
                foreach (double time in times)
                {
                    if (time - priorTime < .00001)
                        return "The source animation has keys less than 0.00001 seconds apart. Separate them before copying.";
                    priorTime = time;
                }
                var sourcePath = selectedTracks[0].path;
                var fallback = animation.value_at_path(source, sourcePath);
                double last = double.NaN;
                Vector3? lastRotation = null;
                var wholeKeys = whole?.keys.Where(key => double.IsFinite(key.time) && key.time >= 0)
                    .OrderBy(key => key.time).ToArray() ?? Array.Empty<ActorKeyframe>();
                var componentKeys = componentTracks.Length > 0 ? componentTracks
                    .Select(track=>track.keys.Where(key=>double.IsFinite(key.time)&&key.time>=0).OrderBy(key=>key.time).ToArray()).ToArray()
                    : Array.Empty<ActorKeyframe[]>();
                var beforeJump=new HashSet<double>();
                if(componentKeys.Length>0)
                {
                    var jumps=new SortedSet<double>();
                    foreach(var keys in componentKeys)for(int k=1;k<keys.Length;k++)
                        if(keys[k-1].interpolation==ActorKeyframe.Interpolation.STEP&&keys[k].time>0)jumps.Add(keys[k].time);
                    // A whole-vector step also needs its pre-jump hold when
                    // component tracks are overlaid; otherwise sampled linear
                    // output would smear that discontinuity across one sample.
                    if(whole!=null)for(int k=1;k<wholeKeys.Length;k++)
                        if(wholeKeys[k-1].interpolation==ActorKeyframe.Interpolation.STEP&&wholeKeys[k].time>0)jumps.Add(wholeKeys[k].time);
                    foreach(double jump in jumps)
                    {
                        var earlier=times.GetViewBetween(0,Math.BitDecrement(jump));
                        if(earlier.Count==0||jump-earlier.Max<.00008)continue;
                        double beforeTime=jump-.00002;
                        if(!(beforeTime>earlier.Max&&beforeTime<jump)||jump-beforeTime<=.00001)continue;
                        times.Add(beforeTime);beforeJump.Add(beforeTime);
                    }
                    if(times.Count+total>KeyBudget)return "The animation is too large for one copy.";
                }
                int sourceKey = 0;
                bool StepAt(ActorKeyframe[] keys, double at)
                {
                    int low = 0, high = keys.Length;
                    while (low < high)
                    {
                        int middle = low + (high - low) / 2;
                        if (keys[middle].time <= at) low = middle + 1;
                        else high = middle;
                    }
                    int index = low - 1;
                    return index >= 0 && keys[index].interpolation == ActorKeyframe.Interpolation.STEP;
                }
                foreach (double time in times)
                {
                    if (double.IsFinite(last))
                    {
                        // Separate axes can use different curves, and rotations are
                        // nonlinear across rest frames. Sample the evaluated result
                        // before changing coordinates so the combined motion stays coherent.
                        double span = time - last;
                        if (span * samplesPerSecond > KeyBudget - total) return "The animation exceeds the key budget. Try a lower sampling rate or copy fewer bones.";
                        int steps = Math.Max(1, (int)Math.Ceiling(span * samplesPerSecond));
                        double cursor = last;
                        for (int step = 1; step <= steps; step++)
                        {
                            double next = last + span * step / steps;
                            bool finalStep = step == steps;
                            // A step on one separated axis does not make the
                            // other axes step. Continue adaptive sampling of
                            // their curves, while retaining the short hold
                            // immediately before an actual component jump.
                            bool stepped = (componentTracks.Length == 0 && StepAt(wholeKeys, cursor)) || beforeJump.Contains(cursor);
                            if (!stepped && next - cursor >= .00002 && result.keys.Count > 0)
                            {
                                var startValue = result.keys[result.keys.Count - 1].value.AsVector3();
                                double middleTime = cursor + (next - cursor) * .5;
                                Vector3? reference = channel == "rotation" ? startValue : null;
                                var middleValue = Evaluate(middleTime, reference);
                                var endValue = Evaluate(next, reference);
                                if (middleValue is Vector3 middle && endValue is Vector3 end)
                                {
                                    var error = middle - startValue.Lerp(end, .5f);
                                    if (channel == "rotation")
                                        error = new Vector3(Mathf.Wrap(error.X, -180f, 180f), Mathf.Wrap(error.Y, -180f, 180f), Mathf.Wrap(error.Z, -180f, 180f));
                                    float tolerance = channel switch
                                    {
                                        "rotation" => .35f,
                                        "position" => Math.Max(.0001f, recipient.Length * .0025f),
                                        _ => .0025f
                                    };
                                    if (Math.Max(Math.Abs(error.X), Math.Max(Math.Abs(error.Y), Math.Abs(error.Z))) > tolerance)
                                    {
                                        Sample(middleTime);
                                        if (total > KeyBudget) return "The animation is too large for one copy.";
                                    }
                                }
                            }
                            if (!finalStep) Sample(next);
                            cursor = next;
                        }
                    }
                    Sample(time);
                    if (total > KeyBudget) return "The animation is too large for one copy.";
                    last = time;
                }
                Vector3? Evaluate(double time, Vector3? referenceRotation)
                {
                    // Sample tracks directly: the inspector may have a transient
                    // animation preview which is not part of the stored animation.
                    Variant sampled;
                    if (whole != null) sampled = whole.sample(time, fallback);
                    else if(componentTracks.Length>0)
                    {
                        sampled = componentTracks[0].component_base;
                        if (sampled.VariantType != Variant.Type.Vector3) sampled = fallback;
                    }
                    else return null;
                    if(sampled.VariantType!=Variant.Type.Vector3)return null;
                    // A component track overlays the corresponding axis of the
                    // whole-vector track. Copying only the whole track loses
                    // authored component edits; copying only components loses
                    // the other two axes.
                    foreach(var part in componentTracks)
                    {
                        var baseValue=ActorAnimationOperations.Component(sampled,part.component);
                        sampled=ActorAnimationOperations.WithComponent(sampled,part.component,part.sample(time,baseValue));
                    }
                    var value = Retarget(donor, recipient, channel, sampled.AsVector3());
                    if (!value.IsFinite()) return null;
                    if (channel == "rotation" && referenceRotation is Vector3 previous)
                        value = previous + new Vector3(Mathf.Wrap(value.X - previous.X, -180f, 180f),
                            Mathf.Wrap(value.Y - previous.Y, -180f, 180f), Mathf.Wrap(value.Z - previous.Z, -180f, 180f));
                    return value;
                }
                void Sample(double time)
                {
                    if (Evaluate(time, lastRotation) is not Vector3 value) return;
                    if (channel == "rotation") lastRotation = value;
                    while (sourceKey + 1 < wholeKeys.Length && wholeKeys[sourceKey + 1].time <= time) sourceKey++;
                    bool step=(componentTracks.Length==0&&wholeKeys.Length>0&&wholeKeys[sourceKey].interpolation==ActorKeyframe.Interpolation.STEP)||beforeJump.Contains(time);
                    var interpolation = step ? ActorKeyframe.Interpolation.STEP : ActorKeyframe.Interpolation.LINEAR;
                    result.keys.Add(new ActorKeyframe { id = ActorData.new_id(), time = time, value = value, interpolation = interpolation });
                    total++;
                }
            }
            if (result.keys.Count == 0) continue;
            result.sort_keys();
            copied.Add(result);
        }
        if (copied.Count == 0) return "No enabled animation channels matched the bone mapping.";

        var addresses = copied.Select(track => (ActorRigBoneAddress.Index(targetEntries, track.path[1]), track.path[2])).ToHashSet();
        var before = timeline.animation_snapshot(target);
        var after = new Godot.Collections.Array<ActorAnimationTrack>(before.Where(track =>
            track.path.Length != 3 || track.path[0] != "bone_poses" ||
            !addresses.Contains((ActorRigBoneAddress.Index(targetEntries, track.path[1]), track.path[2]))).Concat(copied));
        timeline.commit_animation_edit(target, before, after, "Copy rig animation");
        int unmapped = animatedBones.Count(index => !boneMap.ContainsKey(index));
        return $"Copied {copied.Count} bone tracks and {total} keys." +
            (unmapped > 0 ? $" {unmapped} animated source bones were not mapped." : "");
    }

    internal static bool TryResolveBoneTrack(Node animationRoot,NodePath path,Animation.TrackType type,
        out Skeleton3D skeleton,out int bone,out string channel,out bool rotationDegrees)
    {
        skeleton=null!;bone=-1;channel="";rotationDegrees=false;
        string nodePath=path.GetConcatenatedNames();
        var found=nodePath.Length==0||nodePath=="."
            ?animationRoot as Skeleton3D
            :animationRoot.GetNodeOrNull<Skeleton3D>(nodePath);
        if(found==null)return false;
        skeleton=found;int marker=-1;
        for(int part=0;part+2<path.GetSubNameCount();part++)
            if(path.GetSubName(part) is "bone_pose" or "bones"){marker=part;break;}
        if(marker>=0)
        {
            if(marker+2>=path.GetSubNameCount()||marker+3<path.GetSubNameCount()||
                !int.TryParse(path.GetSubName(marker+1),NumberStyles.None,CultureInfo.InvariantCulture,out bone))return false;
            channel=path.GetSubName(marker+2);
            if(channel is not ("position" or "rotation" or "rotation_degrees" or "scale"))return false;
            rotationDegrees=channel=="rotation_degrees";
            if(rotationDegrees)channel="rotation";
        }
        else
        {
            if(path.GetSubNameCount()!=1)return false;
            channel=type switch {Animation.TrackType.Position3D=>"position",Animation.TrackType.Rotation3D=>"rotation",Animation.TrackType.Scale3D=>"scale",_=>""};
            if(channel.Length==0)return false;
            bone=skeleton.FindBone(path.GetSubName(0));
        }
        bool channelMatches=type switch
        {
            Animation.TrackType.Value=>true,
            Animation.TrackType.Position3D=>channel=="position",
            Animation.TrackType.Rotation3D=>channel=="rotation",
            Animation.TrackType.Scale3D=>channel=="scale",
            _=>false
        };
        return channelMatches&&(uint)bone<(uint)skeleton.GetBoneCount();
    }

    internal static string ImportAnimation(ActorTimeline timeline, ActorData target, Node sceneRoot,
        AnimationPlayer player, Animation animation, double samplesPerSecond = 60,
        IReadOnlyDictionary<ulong, IReadOnlyDictionary<int, int>>? manualMapping = null)
    {
        if (!double.IsFinite(samplesPerSecond) || samplesPerSecond < 1 || samplesPerSecond > 240)
            return "Choose an import sampling rate from 1 to 240 samples per second.";
        if (!timeline.actors.Contains(target) || target.type_id.ToString() != "skeleton_rig" ||
            animation == null || animation.Length < 0 || !double.IsFinite(animation.Length))
            return "Choose a valid animation and a skeleton rig in this scene.";

        using var bones = target.values.GetValueOrDefault("rig_bones", new GArray()).AsGodotArray();
        var targetBones = ReadBones(target);
        Node? animationRoot = player.GetNodeOrNull<Node>(player.RootNode);
        if (animationRoot == null)
            return "The AnimationPlayer root node could not be found. Fix its root path before importing.";
        var tracks = new Dictionary<string, ActorAnimationTrack>(StringComparer.Ordinal);
        var trackTimes = new Dictionary<string, HashSet<double>>(StringComparer.Ordinal);
        var skeletonLengths = new Dictionary<ulong, float[]>();
        var sourceMappings = new Dictionary<ulong, Dictionary<int, int>>();
        var unmappedSourceBones = new HashSet<(ulong Skeleton, int Bone)>();
        int totalKeys = 0;
        for (int sourceTrack = 0; sourceTrack < animation.GetTrackCount(); sourceTrack++)
        {
            if (!animation.TrackIsEnabled(sourceTrack)) continue;
            var type = animation.TrackGetType(sourceTrack);
            if (type is not (Animation.TrackType.Value or Animation.TrackType.Position3D or
                Animation.TrackType.Rotation3D or Animation.TrackType.Scale3D)) continue;
            NodePath trackPath = animation.TrackGetPath(sourceTrack);
            if(!TryResolveBoneTrack(animationRoot,trackPath,type,out var skeleton,out int sourceBone,out string channel,out bool rotationDegrees))continue;
            ulong skeletonId = skeleton.GetInstanceId();
            if (!sourceMappings.TryGetValue(skeletonId, out var sourceMapping))
            {
                if (!skeletonLengths.TryGetValue(skeletonId, out var cachedLengths))
                    skeletonLengths[skeletonId] = cachedLengths = SkeletonBoneLengths(skeleton);
                using var sourceRig = ActorFromSkeleton(skeleton, cachedLengths);
                sourceMappings[skeletonId] = sourceMapping = DefaultMap(sourceRig, target, allBones: true);
                if (manualMapping != null && manualMapping.TryGetValue(skeletonId, out var overrides))
                {
                    var accepted = new Dictionary<int, int>();
                    var explicitlyMapped = new HashSet<int>();
                    var usedTargets = new HashSet<int>();
                    foreach (var pair in overrides.OrderBy(pair => pair.Key))
                        if ((uint)pair.Key < (uint)skeleton.GetBoneCount())
                        {
                            explicitlyMapped.Add(pair.Key);
                            if ((uint)pair.Value < (uint)targetBones.Length && usedTargets.Add(pair.Value))
                                accepted[pair.Key] = pair.Value;
                        }
                    foreach (int source in explicitlyMapped) sourceMapping.Remove(source);
                    var reservedTargets = accepted.Values.ToHashSet();
                    foreach (var pair in sourceMapping.Where(pair => reservedTargets.Contains(pair.Value)).ToArray())
                        sourceMapping.Remove(pair.Key);
                    foreach (var pair in accepted) sourceMapping[pair.Key] = pair.Value;
                }
            }
            if (!sourceMapping.TryGetValue(sourceBone, out int targetBone) || (uint)targetBone >= (uint)targetBones.Length)
            { unmappedSourceBones.Add((skeletonId, sourceBone)); continue; }
            // Imported pose channels are expressed in the source skeleton's
            // rest frame. Retarget them through the same rest-frame mapping as
            // scene-to-scene rig animation copies, otherwise matching names
            // alone makes differently oriented or proportioned rigs drift.
            var sourceRest = skeleton.GetBoneRest(sourceBone);
            if (!skeletonLengths.TryGetValue(skeletonId, out var sourceLengths))
                skeletonLengths[skeletonId] = sourceLengths = SkeletonBoneLengths(skeleton);
            var sourceRigBone = new Bone("", skeleton.GetBoneName(sourceBone).ToString(), "", sourceRest,
                sourceLengths[sourceBone], skeleton.GetBoneParent(sourceBone));
            var targetRigBone = targetBones[targetBone];
            if (!Usable(sourceRigBone.Rest) || !Usable(targetRigBone.Rest)) continue;
            string[] path = ActorRigBoneAddress.Path(bones, targetBone, channel);
            string trackKey = string.Join("\u001f", path);
            int keyCount = animation.TrackGetKeyCount(sourceTrack);
            if (keyCount == 0) continue;
            double firstTime = animation.TrackGetKeyTime(sourceTrack, 0);
            double lastTime = animation.TrackGetKeyTime(sourceTrack, keyCount - 1);
            if (!double.IsFinite(firstTime) || !double.IsFinite(lastTime) || lastTime < firstTime) continue;
            // Track resources may contain keys outside the AnimationPlayer's
            // playable interval. Import only the portion that can be played,
            // sampling the boundary so a clipped transition starts correctly.
            if(lastTime<0||firstTime>animation.Length)continue;
            firstTime=Math.Max(0,firstTime);lastTime=Math.Min(animation.Length,lastTime);
            if (tracks.ContainsKey(trackKey))
                return "More than one source animation track maps to the same bone channel. Choose an unambiguous mapping or remove the duplicate track before importing.";
            using var bone = bones[targetBone].AsGodotDictionary();
            var destination = new ActorAnimationTrack { path = path,
                label = $"Bones / {bone.GetValueOrDefault("name", "Bone").AsString()} / {channel.Capitalize()}" };
            tracks.Add(trackKey, destination);
            trackTimes.Add(trackKey, new HashSet<double>());
            var times = new SortedSet<double>();
            for (int key = 0; key < keyCount; key++)
            {
                double time = animation.TrackGetKeyTime(sourceTrack, key);
                if (double.IsFinite(time) && time >= firstTime && time <= lastTime) times.Add(time);
            }
            times.Add(firstTime);times.Add(lastTime);
            double previousTime = double.NegativeInfinity;
            foreach (double authoredTime in times)
            {
                if (authoredTime - previousTime < .00001)
                    return "The source animation has keys less than 0.00001 seconds apart. Separate them before importing.";
                previousTime = authoredTime;
            }
            var interpolation = animation.TrackGetInterpolationType(sourceTrack);
            bool stepped=interpolation==Animation.InterpolationType.Nearest||
                type==Animation.TrackType.Value&&animation.ValueTrackGetUpdateMode(sourceTrack)==Animation.UpdateMode.Discrete;
            if (!stepped)
            {
                double requestedSamples = Math.Ceiling((lastTime - firstTime) * samplesPerSecond);
                if (!double.IsFinite(requestedSamples) || requestedSamples > KeyBudget ||
                    requestedSamples + totalKeys > KeyBudget)
                    return "The imported animation exceeds the key budget. Choose a lower sampling rate or a shorter animation.";
                long sampleCount = (long)requestedSamples;
                for (long sample = 0; sample <= sampleCount; sample++)
                {
                    double at = firstTime + (lastTime - firstTime) * sample / Math.Max(1, sampleCount);
                    // Preserve authored keys and avoid creating a generated key
                    // within the timeline editor's key-at-time tolerance.
                    if (times.GetViewBetween(Math.Max(0, at - .00001), at + .00001).Count == 0)
                        times.Add(at);
                }
            }
            if (times.Count + totalKeys > KeyBudget)
                return "The imported animation exceeds the 16,384-key budget.";

            Vector3? previousRetargetedRotation = null;
            foreach (double time in times)
            {
                Variant raw = type switch
                {
                    Animation.TrackType.Position3D => animation.PositionTrackInterpolate(sourceTrack, (float)time),
                    Animation.TrackType.Rotation3D => animation.RotationTrackInterpolate(sourceTrack, (float)time),
                    Animation.TrackType.Scale3D => animation.ScaleTrackInterpolate(sourceTrack, (float)time),
                    _ => animation.ValueTrackInterpolate(sourceTrack, (float)time)
                };
                Variant value;
                if (channel == "rotation" && raw.VariantType == Variant.Type.Quaternion)
                    value = raw.AsQuaternion().GetEuler() * (180f / Mathf.Pi);
                else if (channel == "rotation" && raw.VariantType == Variant.Type.Vector3 &&
                    type == Animation.TrackType.Value && !rotationDegrees)
                    value = raw.AsVector3() * (180f / Mathf.Pi);
                else value = raw;
                Variant.Type expected = channel switch
                {
                    "position" or "rotation" or "scale" => Variant.Type.Vector3,
                    _ => Variant.Type.Nil
                };
                if (value.VariantType != expected || !value.AsVector3().IsFinite()) continue;
                value = Retarget(sourceRigBone, targetRigBone, channel, value.AsVector3());
                if (!value.AsVector3().IsFinite()) continue;
                if (channel == "rotation")
                {
                    var rotation = value.AsVector3();
                    if (previousRetargetedRotation is Vector3 previous)
                        rotation = previous + new Vector3(Mathf.Wrap(rotation.X - previous.X, -180f, 180f),
                            Mathf.Wrap(rotation.Y - previous.Y, -180f, 180f), Mathf.Wrap(rotation.Z - previous.Z, -180f, 180f));
                    value = rotation;
                    previousRetargetedRotation = rotation;
                }
                if (!trackTimes[trackKey].Add(time)) continue;
                destination.keys.Add(new ActorKeyframe { id = ActorData.new_id(), time = time, value = value,
                    interpolation = stepped
                        ? ActorKeyframe.Interpolation.STEP : ActorKeyframe.Interpolation.LINEAR });
                if (++totalKeys > KeyBudget) return "The imported animation exceeds the 16,384-key budget.";
            }
        }
        if (tracks.Count == 0 || totalKeys == 0)
            return "No supported AnimationPlayer bone-pose tracks matched this rig. Use Skeleton3D bone tracks or bone_pose position, rotation, or scale channels; ambiguous bone matches are skipped."+
                (unmappedSourceBones.Count>0?$" {unmappedSourceBones.Count} source bones had no unambiguous target.":"");

        var clip = timeline.clip_for_actor_id(target.id);
        if (clip == null) return "The destination rig has no timeline clip.";
        var linkedClips = timeline.linked_clip_ids(new Godot.Collections.Array<string> { clip.id });
        if (animation.Length > clip.duration &&
            linkedClips.Count <= 1 && !timeline.can_place(target.id, clip.start_time, animation.Length, clip.layer))
            return "The imported animation is longer than this clip can be without overlapping another actor. Move the neighboring clip and retry.";

        var before = timeline.animation_snapshot(target);
        var importedPaths = tracks.Values.Select(track => track.path).ToArray();
        var after = new Godot.Collections.Array<ActorAnimationTrack>();
        foreach (var existing in before)
        {
            bool replaced = importedPaths.Any(path => existing.Get("path").AsStringArray().SequenceEqual(path));
            if (!replaced) after.Add(existing);
        }
        foreach (var track in tracks.Values)
        {
            track.sort_keys();
            after.Add(track);
        }
        timeline.commit_animation_import(target, before, after, clip, clip.start_time,
            Math.Max(clip.duration, animation.Length), clip.source_offset, "Import AnimationPlayer rig animation");
        return $"Imported {tracks.Count} bone tracks and {totalKeys} keys from AnimationPlayer."+
            (unmappedSourceBones.Count>0?$" {unmappedSourceBones.Count} source bones had no unambiguous target.":"");
    }

    private static float[] SkeletonBoneLengths(Skeleton3D skeleton)
    {
        var lengths = new float[skeleton.GetBoneCount()];
        for (int child = 0; child < skeleton.GetBoneCount(); child++)
        {
            int parent = skeleton.GetBoneParent(child);
            if ((uint)parent >= (uint)lengths.Length) continue;
            float candidate = skeleton.GetBoneRest(child).Origin.Length();
            if (float.IsFinite(candidate)) lengths[parent] = Math.Max(lengths[parent], candidate);
        }
        for (int bone = 0; bone < lengths.Length; bone++)
            if (lengths[bone] <= 1e-8f)
            {
                // A leaf has no child offset to measure. Use its own rest
                // offset from its parent before falling back to a unit length.
                float own=skeleton.GetBoneParent(bone)>=0?skeleton.GetBoneRest(bone).Origin.Length():0;
                lengths[bone]=float.IsFinite(own)&&own>1e-8f?own:1f;
            }
        return lengths;
    }

    private static ActorData ActorFromSkeleton(Skeleton3D skeleton, float[] lengths)
    {
        var source = new ActorData { id = "animation-import-source", type_id = "skeleton_rig" };
        var entries = new GArray();
        for (int index = 0; index < skeleton.GetBoneCount(); index++)
            entries.Add(new Settings
            {
                ["id"] = "animation-import-" + index.ToString(CultureInfo.InvariantCulture),
                ["name"] = skeleton.GetBoneName(index).ToString(),
                ["parent"] = skeleton.GetBoneParent(index),
                ["rest"] = skeleton.GetBoneRest(index),
                ["length"] = index < lengths.Length ? lengths[index] : 1f
            });
        source.values["rig_bones"] = entries;
        return source;
    }

    internal static bool IsBoneTrack(ActorAnimationTrack track) =>
        track.path.Length == 3 && track.path[0] == "bone_poses" &&
        (track.path[2] is "position" or "rotation" or "scale") && track.keys.Count > 0;

    internal static int[] AnimatedBones(ActorData rig, int count) => rig.animation_tracks
        .Where(IsBoneTrack)
        .Select(track => ActorRigBoneAddress.Index(rig.values.GetValueOrDefault("rig_bones", new GArray()).AsGodotArray(), track.path[1]))
        .Where(index => index >= 0 && index < count)
        .Distinct().OrderBy(index => index).ToArray();

    internal static string[] BoneTitles(ActorData rig) => ReadBones(rig)
        .Select((bone, index) => bone.Name.Length == 0 ? $"Bone {index + 1}" : $"{bone.Name} · {index + 1}").ToArray();
    internal static string[] BoneNames(ActorData rig) => ReadBones(rig).Select(bone=>bone.Name).ToArray();

    // A path identifies a bone independently of array order. Length prefixes
    // keep separators in imported names from making distinct paths collide.
    internal static string[] BonePaths(ActorData rig)
    {
        using var entries=rig.values.GetValueOrDefault("rig_bones",new GArray()).AsGodotArray();
        var names=new string[entries.Count];var parents=new int[entries.Count];
        for(int i=0;i<entries.Count;i++)
        {using var bone=entries[i].AsGodotDictionary();names[i]=bone.GetValueOrDefault("name","").AsString().Trim();parents[i]=bone.GetValueOrDefault("parent",-1).AsInt32();}
        var paths=new string[entries.Count];
        for(int i=0;i<paths.Length;i++)
        {
            var seen=new HashSet<int>();var segments=new Stack<string>();int index=i;
            while(index>=0&&index<names.Length&&seen.Add(index)&&names[index].Length>0)
            {string name=names[index];segments.Push(name.Length.ToString(CultureInfo.InvariantCulture)+":"+name);index=parents[index];}
            paths[i]=index==-1?string.Join("/",segments):"";
        }
        var duplicates=paths.Where(path=>path.Length>0).GroupBy(path=>path,StringComparer.Ordinal)
            .Where(group=>group.Count()>1).Select(group=>group.Key).ToHashSet(StringComparer.Ordinal);
        for(int i=0;i<paths.Length;i++)if(duplicates.Contains(paths[i]))paths[i]="";
        return paths;
    }

    // Names alone do not identify an unchanged rig: two same-named bones can
    // be reordered, reparented, or rebound while the mapping dialog is open.
    internal static string RigSignature(ActorData rig, bool includeIds = true, bool topologyOnly = false)
    {
        using var entries = rig.values.GetValueOrDefault("rig_bones", new GArray()).AsGodotArray();
        var signature = new System.Text.StringBuilder();
        foreach (var entry in entries)
        {
            using var bone = entry.AsGodotDictionary();
            foreach (string field in topologyOnly ? new[] { "name", "parent" } : includeIds ? new[] { "id", "name", "parent", "rest", "length" } : new[] { "name", "parent", "rest", "length" })
            {
                string value = bone.GetValueOrDefault(field, default).ToString();
                signature.Append(value.Length).Append(':').Append(value).Append('|');
            }
            // Keep legacy role-less signatures byte-for-byte stable while
            // ensuring a saved map is invalidated if its authored semantic
            // identity changes.
            string role = bone.GetValueOrDefault("semantic_role", "").AsString().Trim();
            if (role.Length > 0) signature.Append("role:").Append(role.Length).Append(':').Append(role).Append('|');
        }
        return signature.ToString();
    }

    internal static Dictionary<int, int> DefaultMap(ActorData source, ActorData target, bool allBones = false) =>
        DefaultMap(source, ReadBones(source), ReadBones(target),allBones);

    internal static Dictionary<int, int> DefaultMapForSkeleton(Skeleton3D source, ActorData target)
    {
        var lengths = SkeletonBoneLengths(source);
        using var sourceRig = ActorFromSkeleton(source, lengths);
        return DefaultMap(sourceRig, target, allBones: true);
    }

    private static Dictionary<int, int> DefaultMap(ActorData source, Bone[] sourceBones, Bone[] targetBones, bool allBones = false)
    {
        var targetNames = targetBones.Select((bone, index) => (bone.Name, index)).Where(item => item.Name.Length > 0)
            .GroupBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single().index, StringComparer.OrdinalIgnoreCase);
        var sourceNames = sourceBones.GroupBy(bone => bone.Name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var map = new Dictionary<int, int>();
        var candidates=allBones?Enumerable.Range(0,sourceBones.Length).ToArray():AnimatedBones(source,sourceBones.Length);
        foreach (int index in candidates)
            if (sourceNames.Contains(sourceBones[index].Name) && targetNames.TryGetValue(sourceBones[index].Name, out int target))
                map.Add(index, target);
        // Exact bone names remain the strongest automatic match. For the
        // remaining bones, an authored semantic role can survive renamed or
        // re-exported labels (for example, "wrist_ctrl" -> "hand.L"). Roles
        // must be unique across both complete rigs; duplicate labels are left
        // for the saved/manual retarget map.
        var sourceRoles = sourceBones.Select((bone, index) => (Key: bone.SemanticRole.Trim(), index))
            .Where(item => item.Key.Length > 0).GroupBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single().index, StringComparer.OrdinalIgnoreCase);
        var targetRoles = targetBones.Select((bone, index) => (Key: bone.SemanticRole.Trim(), index))
            .Where(item => item.Key.Length > 0).GroupBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single().index, StringComparer.OrdinalIgnoreCase);
        var roleTargets = map.Values.ToHashSet();
        foreach (int index in candidates)
        {
            string role = sourceBones[index].SemanticRole.Trim();
            if (map.ContainsKey(index) || role.Length == 0 || !sourceRoles.TryGetValue(role, out int unique) || unique != index ||
                !targetRoles.TryGetValue(role, out int target) || roleTargets.Contains(target)) continue;
            map.Add(index, target);
            roleTargets.Add(target);
        }
        // Retain exact matches and fill only unambiguous imported-name aliases.
        // Count all bones, not just animated ones, to avoid hiding ambiguity.
        var sourceAliases = sourceBones.Select((bone, index) => (Key: RigBoneNames.Normalized(bone.Name), index))
            .Where(item => item.Key.Length > 0).GroupBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single().index, StringComparer.OrdinalIgnoreCase);
        var targetAliases = targetBones.Select((bone, index) => (Key: RigBoneNames.Normalized(bone.Name), index))
            .Where(item => item.Key.Length > 0).GroupBy(item => item.Key, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single().index, StringComparer.OrdinalIgnoreCase);
        var used = map.Values.ToHashSet();
        foreach (int index in candidates)
        {
            string key = RigBoneNames.Normalized(sourceBones[index].Name);
            if (!map.ContainsKey(index) && sourceAliases.TryGetValue(key, out int unique) && unique == index &&
                targetAliases.TryGetValue(key, out int target) && used.Add(target)) map.Add(index, target);
        }

        // Fill differently named branches only when their hierarchy shape is
        // unique among the unmatched siblings on both rigs. Symmetric limbs or
        // repeated helper chains remain available for a saved/manual map.
        List<int>[] Children(Bone[] bones)
        {
            var children = Enumerable.Range(0, bones.Length).Select(_ => new List<int>()).ToArray();
            for (int index = 0; index < bones.Length; index++)
                if (bones[index].Parent >= 0 && bones[index].Parent < children.Length && bones[index].Parent != index)
                    children[bones[index].Parent].Add(index);
            return children;
        }
        var sourceChildren = Children(sourceBones);
        var targetChildren = Children(targetBones);
        var usedSources = map.Keys.ToHashSet();
        var usedTargets = map.Values.ToHashSet();
        bool GeometryCompatible(int sourceIndex,int targetIndex)
        {
            Bone from=sourceBones[sourceIndex],to=targetBones[targetIndex];
            if(!float.IsFinite(from.Length)||!float.IsFinite(to.Length)||from.Length<=0||to.Length<=0)return false;
            if(from.Parent<0||to.Parent<0)return from.Parent<0&&to.Parent<0;
            if(from.Parent>=sourceBones.Length||to.Parent>=targetBones.Length)return false;
            double fromParentLength=Math.Max(.001f,sourceBones[from.Parent].Length);
            double toParentLength=Math.Max(.001f,targetBones[to.Parent].Length);
            double fromRelativeLength=from.Length/fromParentLength,toRelativeLength=to.Length/toParentLength;
            if(!double.IsFinite(fromRelativeLength)||!double.IsFinite(toRelativeLength)||
                Math.Max(fromRelativeLength,toRelativeLength)/Math.Min(fromRelativeLength,toRelativeLength)>5)return false;
            double fromRelative=from.Rest.Origin.Length()/fromParentLength;
            double toRelative=to.Rest.Origin.Length()/toParentLength;
            return from.Rest.Origin.IsFinite()&&to.Rest.Origin.IsFinite()&&double.IsFinite(fromRelative)&&double.IsFinite(toRelative)&&
                (fromRelative<.02&&toRelative<.02||fromRelative>=.02&&toRelative>=.02&&
                    Math.Max(fromRelative,toRelative)/Math.Min(fromRelative,toRelative)<=5);
        }
        string Shape(List<int>[] children, int root)
        {
            if ((uint)root >= (uint)children.Length) return "";
            var counts = new int[8];
            var frontier = new List<int> { root };
            for (int depth = 0; depth < counts.Length && frontier.Count > 0; depth++)
            {
                counts[depth] = frontier.Count;
                if (depth + 1 == counts.Length) break;
                var next = new List<int>();
                foreach (int parent in frontier) next.AddRange(children[parent]);
                frontier = next;
            }
            return string.Join(",", counts);
        }
        void PairSiblings(List<int> from, List<int> to)
        {
            var fromShapes = from.Where(index => !usedSources.Contains(index))
                .GroupBy(index => Shape(sourceChildren, index), StringComparer.Ordinal)
                .Where(group => group.Count() == 1)
                .ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal);
            var toShapes = to.Where(index => !usedTargets.Contains(index))
                .GroupBy(index => Shape(targetChildren, index), StringComparer.Ordinal)
                .Where(group => group.Count() == 1);
            foreach (var group in toShapes)
                if (fromShapes.TryGetValue(group.Key, out int sourceIndex))
                {
                    int targetIndex = group.Single();
                    if(!GeometryCompatible(sourceIndex,targetIndex))continue;
                    if (!usedSources.Add(sourceIndex) || !usedTargets.Add(targetIndex)) continue;
                    map[sourceIndex] = targetIndex;
                }

            // Different rigs often repeat the same branch topology (for
            // example, two renamed legs or several finger chains). Topology
            // alone cannot distinguish those siblings. Compare each branch's
            // scale-free distances to the other siblings instead. These
            // distances are invariant to a whole-rig rotation, and mutual
            // best matches with a clear margin are safe to accept. Symmetric
            // or otherwise ambiguous branches are intentionally left for an
            // explicit retarget map.
            var fromGroups = from.Where(index => !usedSources.Contains(index))
                .GroupBy(index => Shape(sourceChildren, index), StringComparer.Ordinal)
                .Where(group => group.Key.Length > 0 && group.Count() > 1)
                .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
            var toGroups = to.Where(index => !usedTargets.Contains(index))
                .GroupBy(index => Shape(targetChildren, index), StringComparer.Ordinal)
                .Where(group => group.Key.Length > 0 && group.Count() > 1)
                .ToDictionary(group => group.Key, group => group.ToArray(), StringComparer.Ordinal);
            foreach (var (shape, sourceGroup) in fromGroups)
            {
                if (!toGroups.TryGetValue(shape, out int[]? targetGroup) || sourceGroup.Length != targetGroup.Length || sourceGroup.Length > 128)
                    continue;
                double sourceScale = SiblingReferenceLength(sourceBones, sourceGroup);
                double targetScale = SiblingReferenceLength(targetBones, targetGroup);
                var sourceLayout = sourceGroup.ToDictionary(index => index,
                    index => SiblingDistances(sourceBones, index, sourceGroup, sourceScale));
                var targetLayout = targetGroup.ToDictionary(index => index,
                    index => SiblingDistances(targetBones, index, targetGroup, targetScale));
                var proposals = new List<(int Source, int Target, double Cost)>();
                foreach (int sourceIndex in sourceGroup)
                {
                    var ranked = targetGroup
                        .Where(targetIndex => !usedTargets.Contains(targetIndex) && GeometryCompatible(sourceIndex, targetIndex))
                        .Select(targetIndex => (Target: targetIndex, Cost: SiblingLayoutCost(sourceIndex, targetIndex, sourceLayout, targetLayout, sourceScale, targetScale)))
                        .OrderBy(candidate => candidate.Cost).ToArray();
                    if (ranked.Length < 2 || !double.IsFinite(ranked[0].Cost) || ranked[0].Cost > .45 ||
                        ranked[1].Cost - ranked[0].Cost < .12)
                        continue;
                    int bestTarget = ranked[0].Target;
                    var reverse = sourceGroup.Where(candidate => !usedSources.Contains(candidate) && GeometryCompatible(candidate, bestTarget))
                        .Select(candidate => (Source: candidate, Cost: SiblingLayoutCost(candidate, bestTarget, sourceLayout, targetLayout, sourceScale, targetScale)))
                        .OrderBy(candidate => candidate.Cost).ToArray();
                    if (reverse.Length >= 2 && reverse[0].Source == sourceIndex && reverse[1].Cost - reverse[0].Cost >= .12)
                        proposals.Add((sourceIndex, bestTarget, ranked[0].Cost));
                }
                foreach (var proposal in proposals.OrderBy(candidate => candidate.Cost))
                {
                    if (usedSources.Contains(proposal.Source) || usedTargets.Contains(proposal.Target)) continue;
                    usedSources.Add(proposal.Source);
                    usedTargets.Add(proposal.Target);
                    map[proposal.Source] = proposal.Target;
                }
            }
        }

        double SiblingReferenceLength(Bone[] bones, int[] siblings)
        {
            int parent = bones[siblings[0]].Parent;
            if (parent >= 0 && parent < bones.Length) return Math.Max(.001, bones[parent].Length);
            var lengths = siblings.Select(index => (double)bones[index].Length)
                .Where(length => double.IsFinite(length) && length > .001).OrderBy(length => length).ToArray();
            return lengths.Length == 0 ? 1 : Math.Max(.001, lengths[lengths.Length / 2]);
        }

        double[] SiblingDistances(Bone[] bones, int index, int[] siblings, double parentLength)
        {
            Bone bone = bones[index];
            return siblings.Where(other => other != index)
                .Select(other => bones[other].Rest.Origin.DistanceTo(bone.Rest.Origin) / parentLength)
                .Where(double.IsFinite).OrderBy(value => value).ToArray();
        }

        double SiblingLayoutCost(int sourceIndex, int targetIndex,
            Dictionary<int, double[]> sourceLayout, Dictionary<int, double[]> targetLayout,
            double sourceScale, double targetScale)
        {
            Bone fromBone = sourceBones[sourceIndex], toBone = targetBones[targetIndex];
            double[] sourceDistances = sourceLayout[sourceIndex], targetDistances = targetLayout[targetIndex];
            if (sourceDistances.Length != targetDistances.Length) return double.PositiveInfinity;
            double positionCost = 0;
            for (int index = 0; index < sourceDistances.Length; index++)
                positionCost += Math.Min(2, Math.Abs(sourceDistances[index] - targetDistances[index]));
            double sourceLength = fromBone.Length / sourceScale;
            double targetLength = toBone.Length / targetScale;
            double lengthCost = Math.Abs(Math.Log(Math.Max(.001, sourceLength) / Math.Max(.001, targetLength)));
            double sourceOffset = fromBone.Rest.Origin.Length() / sourceScale;
            double targetOffset = toBone.Rest.Origin.Length() / targetScale;
            double offsetCost = Math.Abs(Math.Log(Math.Max(.001, sourceOffset) / Math.Max(.001, targetOffset)));
            return positionCost / Math.Max(1, sourceDistances.Length) + lengthCost * .35 + offsetCost * .2;
        }
        var sourceRoots = Enumerable.Range(0, sourceBones.Length).Where(index => sourceBones[index].Root).ToList();
        var targetRoots = Enumerable.Range(0, targetBones.Length).Where(index => targetBones[index].Root).ToList();
        PairSiblings(sourceRoots, targetRoots);
        var pending = new Queue<(int Source, int Target)>(map.Select(pair => (pair.Key, pair.Value)));
        var visited = new HashSet<(int Source, int Target)>();
        while (pending.Count > 0)
        {
            var pair = pending.Dequeue();
            if (!visited.Add(pair)) continue;
            int before = map.Count;
            PairSiblings(sourceChildren[pair.Source], targetChildren[pair.Target]);
            if (map.Count == before) continue;
            foreach (var added in map)
                if (!visited.Contains((added.Key, added.Value)) &&
                    sourceBones[added.Key].Parent == pair.Source && targetBones[added.Value].Parent == pair.Target)
                    pending.Enqueue((added.Key, added.Value));
        }

        // A rig may insert twist/helper bones between corresponding joints.
        // Exact sibling topology cannot pair the branches in that case. From
        // each already matched anchor, compare remaining descendants in the
        // anchor's rest-space frame, normalized by its length. Accept only
        // reciprocal, clearly separated best matches; mirrored/ambiguous
        // branches remain available to the explicit retarget map.
        Transform3D[] RestGlobals(Bone[] bones)
        {
            var globals=new Transform3D[bones.Length];var state=new byte[bones.Length];
            Transform3D Resolve(int index)
            {
                if(state[index]==2)return globals[index];
                if(state[index]==1)return Transform3D.Identity;
                state[index]=1;int parent=bones[index].Parent;
                globals[index]=parent>=0&&parent<bones.Length&&parent!=index
                    ?Resolve(parent)*bones[index].Rest:bones[index].Rest;
                state[index]=2;return globals[index];
            }
            for(int index=0;index<bones.Length;index++)Resolve(index);
            return globals;
        }
        var sourceGlobals=RestGlobals(sourceBones);var targetGlobals=RestGlobals(targetBones);
        bool DescendsFrom(Bone[] bones,int index,int ancestor)
        {
            var seen=new HashSet<int>();int parent=bones[index].Parent;
            while(parent>=0&&parent<bones.Length&&seen.Add(parent))
            {if(parent==ancestor)return true;parent=bones[parent].Parent;}
            return false;
        }
        double CrossDepthCost(int sourceAnchor,int sourceIndex,int targetAnchor,int targetIndex)
        {
            Bone from=sourceBones[sourceIndex],to=targetBones[targetIndex];
            double sourceScale=Math.Max(.001,sourceBones[sourceAnchor].Length);
            double targetScale=Math.Max(.001,targetBones[targetAnchor].Length);
            var sourceAnchorGlobal=sourceGlobals[sourceAnchor];var targetAnchorGlobal=targetGlobals[targetAnchor];
            if(!sourceAnchorGlobal.IsFinite()||!targetAnchorGlobal.IsFinite()||
                Math.Abs(sourceAnchorGlobal.Basis.Determinant())<1e-8f||Math.Abs(targetAnchorGlobal.Basis.Determinant())<1e-8f)
                return double.PositiveInfinity;
            var sourceFrame=sourceAnchorGlobal.AffineInverse();
            var targetFrame=targetAnchorGlobal.AffineInverse();
            var sourcePosition=sourceFrame*sourceGlobals[sourceIndex].Origin/(float)sourceScale;
            var targetPosition=targetFrame*targetGlobals[targetIndex].Origin/(float)targetScale;
            if(!sourcePosition.IsFinite()||!targetPosition.IsFinite()||!float.IsFinite(from.Length)||!float.IsFinite(to.Length)||from.Length<=0||to.Length<=0)
                return double.PositiveInfinity;
            double position=sourcePosition.DistanceTo(targetPosition);
            double sourceLength=from.Length/sourceScale,targetLength=to.Length/targetScale;
            double length=Math.Abs(Math.Log(Math.Max(.001,sourceLength)/Math.Max(.001,targetLength)));
            Vector3 sourceDirection=(sourceFrame.Basis.Orthonormalized()*sourceGlobals[sourceIndex].Basis.Orthonormalized().Y).Normalized();
            Vector3 targetDirection=(targetFrame.Basis.Orthonormalized()*targetGlobals[targetIndex].Basis.Orthonormalized().Y).Normalized();
            double direction=sourceDirection.IsFinite()&&targetDirection.IsFinite()?1-Math.Clamp(sourceDirection.Dot(targetDirection),-1,1):1;
            int sourceDepth=DepthFrom(sourceBones,sourceIndex,sourceAnchor),targetDepth=DepthFrom(targetBones,targetIndex,targetAnchor);
            double depth=Math.Abs(sourceDepth-targetDepth);
            return Math.Min(2,position)*.42+Math.Min(1.5,length)*.28+Math.Min(2,direction)*.18+Math.Min(3,depth)*.04;
        }
        static int DepthFrom(Bone[] bones,int index,int ancestor)
        {
            int depth=0,parent=bones[index].Parent;var seen=new HashSet<int>();
            while(parent>=0&&parent<bones.Length&&seen.Add(parent))
            {depth++;if(parent==ancestor)return depth;parent=bones[parent].Parent;}
            return int.MaxValue/4;
        }
        var crossAnchors=new Queue<(int Source,int Target)>(map.Select(pair=>(pair.Key,pair.Value)));
        var crossVisited=new HashSet<(int Source,int Target)>();
        while(crossAnchors.Count>0)
        {
            var anchor=crossAnchors.Dequeue();if(!crossVisited.Add(anchor))continue;
            var from=Enumerable.Range(0,sourceBones.Length).Where(index=>!usedSources.Contains(index)&&DescendsFrom(sourceBones,index,anchor.Source)).ToArray();
            var to=Enumerable.Range(0,targetBones.Length).Where(index=>!usedTargets.Contains(index)&&DescendsFrom(targetBones,index,anchor.Target)).ToArray();
            if(from.Length==0||to.Length==0||from.Length>256||to.Length>256)continue;
            var proposals=new List<(int Source,int Target,double Cost)>();
            foreach(int sourceIndex in from)
            {
                var ranked=to.Select(targetIndex=>(Target:targetIndex,Cost:CrossDepthCost(anchor.Source,sourceIndex,anchor.Target,targetIndex)))
                    .OrderBy(candidate=>candidate.Cost).ToArray();
                if(ranked.Length==0||!double.IsFinite(ranked[0].Cost)||ranked[0].Cost>.45)continue;
                bool unique=ranked.Length==1
                    ? from.Length==1&&to.Length==1&&ranked[0].Cost<=.18
                    : ranked[1].Cost-ranked[0].Cost>=.12;
                if(!unique)continue;
                int targetIndex=ranked[0].Target;
                var reverse=from.Select(candidate=>(Source:candidate,Cost:CrossDepthCost(anchor.Source,candidate,anchor.Target,targetIndex)))
                    .OrderBy(candidate=>candidate.Cost).ToArray();
                if(reverse.Length==0||reverse[0].Source!=sourceIndex)continue;
                bool reverseUnique=reverse.Length==1
                    ? from.Length==1&&to.Length==1&&reverse[0].Cost<=.18
                    : reverse[1].Cost-reverse[0].Cost>=.12;
                if(reverseUnique)proposals.Add((sourceIndex,targetIndex,ranked[0].Cost));
            }
            foreach(var proposal in proposals.OrderBy(candidate=>candidate.Cost))
            {
                if(usedSources.Contains(proposal.Source)||usedTargets.Contains(proposal.Target))continue;
                usedSources.Add(proposal.Source);usedTargets.Add(proposal.Target);
                map[proposal.Source]=proposal.Target;
                crossAnchors.Enqueue((proposal.Source,proposal.Target));
            }
        }
        return map;
    }

    private static Bone[] ReadBones(ActorData rig)
    {
        using var entries = rig.values.GetValueOrDefault("rig_bones", new GArray()).AsGodotArray();
        var bones = new Bone[entries.Count];
        for (int index = 0; index < bones.Length; index++)
        {
            using var bone = entries[index].AsGodotDictionary();
            bones[index] = new Bone(bone.GetValueOrDefault("id", "").AsString(), bone.GetValueOrDefault("name", "").AsString().Trim(),
                bone.GetValueOrDefault("semantic_role", "").AsString().Trim(),
                bone.GetValueOrDefault("rest", Transform3D.Identity).AsTransform3D(),
                bone.GetValueOrDefault("length", 1f).AsSingle(), bone.GetValueOrDefault("parent", -1).AsInt32());
        }
        return bones;
    }

    private static bool Usable(Transform3D pose) => RigBindingGeometry.ValidTransform(pose) &&
        pose.Basis.Scale.X != 0 && pose.Basis.Scale.Y != 0 && pose.Basis.Scale.Z != 0;

    private static Basis ProperRotationBasis(Basis basis)
    {
        basis = basis.Orthonormalized();
        // Quaternion extraction requires a proper rotation (determinant +1).
        // Put any reflected rest axis into the scale/reflection part before
        // comparing rotational offsets; Godot's signed scale convention puts
        // the handedness on X, so use the same deterministic correction here.
        if (basis.Determinant() < 0) basis = new Basis(-basis.X, basis.Y, basis.Z);
        return basis;
    }

    private static Vector3 Retarget(Bone from, Bone to, string channel, Vector3 value)
    {
        if (channel == "scale")
        {
            var source=from.Rest.Basis.Scale;var target=to.Rest.Basis.Scale;
            return new Vector3((float)((double)target.X*value.X/source.X),
                (float)((double)target.Y*value.Y/source.Y),(float)((double)target.Z*value.Z/source.Z));
        }
        if (channel == "position")
        {
            var axes = ProperRotationBasis(to.Rest.Basis) * ProperRotationBasis(from.Rest.Basis).Inverse();
            float ratio = from.Length>0&&to.Length>0&&float.IsFinite(from.Length)&&float.IsFinite(to.Length)
                ?(float)Math.Clamp((double)to.Length/from.Length,.05,20):1;
            return to.Rest.Origin + axes * (value - from.Rest.Origin) * ratio;
        }
        var sourceRotation = ProperRotationBasis(from.Rest.Basis).GetRotationQuaternion();
        var targetRotation = ProperRotationBasis(to.Rest.Basis).GetRotationQuaternion();
        var offset = sourceRotation.Inverse() * Quaternion.FromEuler(value * (Mathf.Pi / 180));
        return (targetRotation * offset).Normalized().GetEuler() * (180 / Mathf.Pi);
    }
}
