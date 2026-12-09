using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using Godot;
using Settings = Godot.Collections.Dictionary;

internal static class RigPoseTransfer
{
    internal readonly record struct Pose(int Bone, int SourceBone, Vector3 Rotation, Vector3 Position, Vector3 Scale);

    // Auto-generated numeric suffixes are not anatomical identities. When
    // both sides have e.g. Twist and Twist 2, preserve parent context even
    // if the importer happened to enumerate the left/right branches differently.
    private static string OrdinalFamily(string name)
    {
        string raw=name.Trim(), suffix="";
        if(raw.EndsWith("_L",StringComparison.OrdinalIgnoreCase)||raw.EndsWith("_R",StringComparison.OrdinalIgnoreCase))
        {suffix=raw[^2..];raw=raw[..^2].TrimEnd();}
        int start=raw.Length;
        while(start>0&&char.IsDigit(raw[start-1]))start--;
        if(start>0&&start<raw.Length&&char.IsWhiteSpace(raw[start-1])&&
            int.TryParse(raw[start..],out int ordinal)&&ordinal>=2)
            raw=raw[..start].TrimEnd();
        return RigBoneNames.Normalized(raw+suffix);
    }

    private static HashSet<string> AmbiguousOrdinalFamilies(KiwiModelComponent source,KiwiModelComponent target)
    {
        var families=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var rig in new[]{source,target})
            foreach(var group in rig.bones.GroupBy(bone=>OrdinalFamily(bone["name"].AsString()),StringComparer.OrdinalIgnoreCase))
                if(group.Key.Length>0&&group.Select(bone=>bone["name"].AsString()).Distinct(StringComparer.OrdinalIgnoreCase).Count()>1)
                    families.Add(group.Key);
        return families;
    }

    internal static Pose[] Build(KiwiModelComponent source, KiwiModelComponent target, bool rootMotion, bool scale,
        bool normalizeNames = false, bool jointMotion = false, int manualTarget = -1, int manualSource = -1, bool manualBranch = false,
        IReadOnlyDictionary<int,int>? explicitMap = null)
    {
        if(explicitMap!=null&&(explicitMap.Any(pair=>pair.Key<0||pair.Key>=target.bones.Count||pair.Value<0||pair.Value>=source.bones.Count)||
            explicitMap.Values.Distinct().Count()!=explicitMap.Count))return Array.Empty<Pose>();
        bool hasManualTarget=manualTarget>=0||manualSource>=0;
        if(hasManualTarget&&(manualTarget<0||manualTarget>=target.bones.Count||manualSource<0||manualSource>=source.bones.Count))
            return Array.Empty<Pose>();
        Dictionary<int,int>? branch = manualBranch && manualTarget>=0 && manualTarget<target.bones.Count && manualSource>=0 && manualSource<source.bones.Count
            ? MatchBranch(source,target,manualSource,manualTarget,normalizeNames) : null;
        var assignedTargets=explicitMap?.Keys.ToHashSet()??new HashSet<int>();
        var assignedSources=explicitMap?.Values.ToHashSet()??new HashSet<int>();
        if(branch==null&&manualTarget>=0&&manualSource>=0&&!assignedTargets.Contains(manualTarget)&&!assignedSources.Contains(manualSource))
        {assignedTargets.Add(manualTarget);assignedSources.Add(manualSource);}
        var ambiguousFamilies=AmbiguousOrdinalFamilies(source,target);
        bool GlobalName(string value)=>!ambiguousFamilies.Contains(OrdinalFamily(value));
        var byName = source.bones.Where(bone=>GlobalName(bone["name"].AsString())).GroupBy(bone => bone["name"].AsString().Trim(), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Key.Length > 0 && group.Count() == 1).ToDictionary(group => group.Key,
                group => group.Single(), StringComparer.OrdinalIgnoreCase);
        var result = new List<Pose>();
        string Name(Settings bone) => bone["name"].AsString().Trim();
        var aliases = normalizeNames ? source.bones.Where((bone,index)=>!assignedSources.Contains(index)&&GlobalName(Name(bone))).GroupBy(bone => RigBoneNames.Normalized(Name(bone)), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Key.Length > 0 && group.Count() == 1)
            .ToDictionary(group => group.Key, group => group.Single(), StringComparer.OrdinalIgnoreCase) : null;
        var uniqueTargets = normalizeNames ? target.bones.Where((bone,index)=>!assignedTargets.Contains(index)&&GlobalName(Name(bone))).GroupBy(bone => RigBoneNames.Normalized(Name(bone)), StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
        var uniqueExactTargets = target.bones.Where(bone=>GlobalName(Name(bone))).GroupBy(Name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Key.Length > 0 && group.Count() == 1)
            .Select(group => group.Key).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Global name matching intentionally refuses duplicate names. Once a
        // parent pair is known, however, a repeated child name can be safely
        // resolved within that branch (for example, left and right "twist"
        // bones). Keep this fallback conservative: only unique sibling names
        // are paired, and no source bone can be consumed twice.
        var hierarchyMatches = MatchContextual(source, target, normalizeNames, Name, explicitMap,
            branch==null?manualTarget:-1,branch==null?manualSource:-1);
        var claimedSources = new HashSet<int>();
        var sourceIndexById=new Dictionary<string,int>(StringComparer.Ordinal);
        for(int i=0;i<source.bones.Count;i++)sourceIndexById.TryAdd(source.bones[i]["id"].AsString(),i);
        // Reserve explicit source assignments once. Scanning the entire map
        // for every target bone made large retargets quadratic.
        var explicitSourceCounts=new Dictionary<int,int>();
        if(explicitMap!=null)foreach(var pair in explicitMap)
            explicitSourceCounts[pair.Value]=explicitSourceCounts.GetValueOrDefault(pair.Value)+1;
        // A single manually selected source must not be consumed by an
        // earlier automatic match before its destination is visited.
        bool reserveManual=branch==null&&manualTarget>=0&&manualSource>=0&&
            (explicitMap==null||!explicitMap.ContainsKey(manualTarget))&&
            !explicitSourceCounts.ContainsKey(manualSource);
        if(reserveManual)
            explicitSourceCounts[manualSource]=explicitSourceCounts.GetValueOrDefault(manualSource)+1;
        // Reserve exact matches first, so an earlier alias cannot steal their source.
        var exactSources = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        for(int targetIndex=0;targetIndex<target.bones.Count;targetIndex++)
        {
            // An explicit destination replaces its automatic name match. Its
            // chosen source is already protected by explicitSourceCounts;
            // reserving its old exact-name source would strand that bone.
            if(explicitMap?.ContainsKey(targetIndex)==true||targetIndex==manualTarget&&manualSource>=0||
                branch?.ContainsKey(targetIndex)==true)continue;
            var targetBone=target.bones[targetIndex];
            if (uniqueExactTargets.Contains(Name(targetBone)) && byName.TryGetValue(Name(targetBone), out var match))
                exactSources.Add(Name(match));
        }
        for (int index = 0; index < target.bones.Count; index++)
        {
            Settings bone = target.bones[index];
            string name = Name(bone);
            Settings? donor = null;
            int mappedSource=-1;bool hasExplicit=explicitMap!=null&&explicitMap.TryGetValue(index,out mappedSource);
            if(branch!=null&&!branch.ContainsKey(index)&&!hasExplicit)continue;
            int sourceIndex=branch!=null&&branch.TryGetValue(index,out int branchSource)?branchSource:manualSource;
            bool manual=branch!=null || index==manualTarget && manualSource>=0 && manualSource<source.bones.Count;
            bool exact = false, contextual = false;
            int donorIndex = -1;
            if(hasExplicit&&mappedSource>=0&&mappedSource<source.bones.Count)
            {donor=source.bones[mappedSource];donorIndex=mappedSource;manual=true;}
            else if(manual) { donor=source.bones[sourceIndex]; donorIndex=sourceIndex; }
            else if (uniqueExactTargets.Contains(name) && byName.TryGetValue(name, out donor))
                exact = true;
            else if (hierarchyMatches.TryGetValue(index, out int hierarchyIndex))
            { donor=source.bones[hierarchyIndex]; donorIndex=hierarchyIndex; contextual=true; }
            if (exact && donor != null) donorIndex = sourceIndexById.GetValueOrDefault(donor["id"].AsString(),-1);
            if (!manual && !exact && !contextual)
            {
                string key = RigBoneNames.Normalized(name);
                if (GlobalName(name) && aliases != null && uniqueTargets?.Contains(key) == true && aliases.TryGetValue(key, out var aliasDonor))
                {
                    donor = aliasDonor;
                    donorIndex = sourceIndexById.GetValueOrDefault(donor["id"].AsString(),-1);
                    if (exactSources.Contains(Name(donor))) donorIndex = -1;
                }
                if (donorIndex < 0 && hierarchyMatches.TryGetValue(index, out int contextualIndex))
                {
                    donorIndex = contextualIndex;
                    donor = source.bones[donorIndex];
                }
                if (donorIndex < 0) continue;
            }
            // Structural or semantic guesses must not consume a source bone
            // that has a unique exact-name destination later in the rig.
            if(!manual&&!exact&&donor!=null&&exactSources.Contains(Name(donor)))continue;
            int ownReservation=hasExplicit&&mappedSource==donorIndex||
                reserveManual&&!hasExplicit&&index==manualTarget&&donorIndex==manualSource?1:0;
            bool sourceReservedElsewhere=explicitSourceCounts.GetValueOrDefault(donorIndex)>ownReservation;
            if (donorIndex < 0 || donor == null || sourceReservedElsewhere || claimedSources.Contains(donorIndex)) continue;
            var donorRest = donor["rest"].AsTransform3D();
            var targetRest = bone["rest"].AsTransform3D();
            if (!UsableRest(donorRest) || !UsableRest(targetRest)) continue;
            var donorEuler = donor["rotation"].AsVector3();
            if (!donorEuler.IsFinite()) continue;
            // Rest bases may contain scale; extract only their rotation before
            // computing a rest-relative pose. Canonicalize reflected bases so
            // quaternion extraction always receives a proper rotation.
            var offset = ProperRotationBasis(donorRest.Basis).GetRotationQuaternion().Inverse() *
                Quaternion.FromEuler(donorEuler * (Mathf.Pi / 180));
            var rotation = (ProperRotationBasis(targetRest.Basis).GetRotationQuaternion() * offset).Normalized().GetEuler() * (180 / Mathf.Pi);
            var position = bone["position"].AsVector3();
            var boneScale = bone["scale"].AsVector3();
            bool targetRoot=bone["parent"].AsInt32()<0;
            // Decide which translation control applies by the destination's
            // role, even when a manually matched source lives at another depth.
            if (targetRoot ? rootMotion : jointMotion)
            {
                // Use the same proper rest rotations as the orientation
                // transfer. Raw reflected orthonormal bases can mirror joint
                // movement even though the copied rotation was canonicalized.
                var axes = ProperRotationBasis(targetRest.Basis) * ProperRotationBasis(donorRest.Basis).Inverse();
                var movement = donor["position"].AsVector3() - donorRest.Origin;
                double sourceLength=donor.GetValueOrDefault("length",.25).AsDouble();
                double targetLength=bone.GetValueOrDefault("length",.25).AsDouble();
                if (movement.IsFinite()&&double.IsFinite(sourceLength)&&double.IsFinite(targetLength)&&sourceLength>0&&targetLength>0)
                {
                    float ratio=(float)Math.Clamp(targetLength/sourceLength,.05,20);
                    position=targetRest.Origin+axes*movement*ratio;
                }
            }
            if (scale)
            {
                var original = donorRest.Basis.Scale;
                var copied = donor["scale"].AsVector3();
                if (copied.IsFinite() && original.IsFinite() && copied.X != 0 && copied.Y != 0 && copied.Z != 0 &&
                    original.X != 0 && original.Y != 0 && original.Z != 0)
                {
                    // Calculate the ratio in double precision. A fixed scale
                    // cutoff discarded valid pose edits on small imported rigs,
                    // and float division could overflow before multiplication
                    // brought the resulting target scale back into range.
                    var restScale=targetRest.Basis.Scale;
                    var transferred=new Vector3((float)((double)restScale.X*copied.X/original.X),
                        (float)((double)restScale.Y*copied.Y/original.Y),
                        (float)((double)restScale.Z*copied.Z/original.Z));
                    if(transferred.IsFinite()&&transferred.X!=0&&transferred.Y!=0&&transferred.Z!=0)boneScale=transferred;
                }
            }
            if (rotation.IsFinite() && position.IsFinite() && boneScale.IsFinite())
            {
                claimedSources.Add(donorIndex);
                result.Add(new Pose(index, donorIndex, rotation, position, boneScale));
            }
        }
        return result.ToArray();
    }

    private static bool UsableRest(Transform3D pose) => RigBindingGeometry.ValidTransform(pose);

    private static Basis ProperRotationBasis(Basis basis)
    {
        basis = basis.Orthonormalized();
        if (basis.Determinant() < 0) basis = new Basis(-basis.X, basis.Y, basis.Z);
        return basis;
    }

    internal static string[] Paths(KiwiModelComponent rig)
    {
        string[] names=rig.bones.Select(bone=>bone.GetValueOrDefault("name","").AsString().Trim()).ToArray();
        int[] parents=rig.bones.Select(bone=>bone.GetValueOrDefault("parent",-1).AsInt32()).ToArray();
        var paths=new string[names.Length];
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

    // Keep the signature format compatible with Scene Workspace's reusable
    // retarget-map files. Topology signatures deliberately ignore per-instance
    // IDs and pose/rest data so the map remains portable between equivalent rigs.
    internal static string TopologySignature(KiwiModelComponent rig)
    {
        var signature=new System.Text.StringBuilder();
        foreach(Settings bone in rig.bones)
        {
            foreach(string field in new[]{"name","parent"})
            {
                string value=field=="name"?bone.GetValueOrDefault("name","").AsString().Trim():
                    bone.GetValueOrDefault("parent",-1).AsInt32().ToString(CultureInfo.InvariantCulture);
                signature.Append(value.Length).Append(':').Append(value).Append('|');
            }
            string role=bone.GetValueOrDefault("semantic_role","").AsString().Trim();
            if(role.Length>0)signature.Append("role:").Append(role.Length).Append(':').Append(role).Append('|');
        }
        return signature.ToString();
    }

    private static Dictionary<int, int> MatchContextual(KiwiModelComponent source, KiwiModelComponent target,
        bool normalize, Func<Settings, string> name, IReadOnlyDictionary<int,int>? explicitMap,
        int manualTarget, int manualSource)
    {
        var ambiguousFamilies=AmbiguousOrdinalFamilies(source,target);
        bool GlobalName(string value)=>!ambiguousFamilies.Contains(OrdinalFamily(value));
        var targetToSource = new Dictionary<int, int>();
        var usedSources = new HashSet<int>();
        if(explicitMap!=null)
            foreach(var pair in explicitMap)
                if(usedSources.Add(pair.Value))targetToSource[pair.Key]=pair.Value;
        if(manualTarget>=0&&manualSource>=0&&!targetToSource.ContainsKey(manualTarget)&&usedSources.Add(manualSource))
            targetToSource[manualTarget]=manualSource;
        List<int>[] Children(KiwiModelComponent rig)
        {
            var children = Enumerable.Range(0, rig.bones.Count).Select(_ => new List<int>()).ToArray();
            for (int index = 0; index < rig.bones.Count; index++)
            {
                int parent = rig.bones[index]["parent"].AsInt32();
                if (parent >= 0 && parent < children.Length && parent != index) children[parent].Add(index);
            }
            return children;
        }
        var sourceChildrenByParent = Children(source);
        var targetChildrenByParent = Children(target);
        string Key(Settings bone, int mode)
        {
            string role = bone.GetValueOrDefault("semantic_role", "").AsString().Trim();
            if (mode == -1) return role.Length == 0 ? "" : "role:" + role;
            string raw = name(bone);
            if (mode == 0) return raw;
            string normalized = RigBoneNames.Normalized(raw);
            if (mode == 1) return normalized;
            // Model and DCC imports often make a duplicate label unique by
            // appending an ordinal ("Twist", "Twist 2"). Treat that suffix as
            // a last-resort alias only inside already matched sibling groups;
            // uniqueness checks below still reject multiple candidates.
            return OrdinalFamily(raw);
        }

        string ContextualAnatomyKey(KiwiModelComponent rig,List<int>[] children,int index)
        {
            string key=RigBoneNames.Normalized(name(rig.bones[index]));
            string side=key.EndsWith("left",StringComparison.Ordinal)?"left":
                key.EndsWith("right",StringComparison.Ordinal)?"right":"";
            string stem=side.Length==0?key:key[..^side.Length];
            if(stem!="leg")return key;
            int parent=rig.bones[index].GetValueOrDefault("parent",-1).AsInt32();
            if(parent<0||(uint)parent>=(uint)rig.bones.Count)return key;
            string parentKey=RigBoneNames.Normalized(name(rig.bones[parent]));
            string parentStem=parentKey.EndsWith("left",StringComparison.Ordinal)?parentKey[..^4]:
                parentKey.EndsWith("right",StringComparison.Ordinal)?parentKey[..^5]:parentKey;
            bool belowThigh=parentStem is "thigh" or "upperleg" or "upleg";
            bool aboveThigh=parentStem is "pelvis" or "hip" or "hips" or "root";
            bool continuesToFoot=children[index].Any(child=>
            {
                string childKey=RigBoneNames.Normalized(name(rig.bones[child]));
                return childKey.Contains("foot",StringComparison.Ordinal)||childKey.Contains("ankle",StringComparison.Ordinal);
            });
            // "Leg" is ambiguous across DCC naming schemes. Resolve it only
            // within an already paired parent branch: below a thigh (or above
            // a foot) it is a shin; directly under the pelvis/root it is a
            // thigh. Other layouts remain for structural/manual matching.
            if(belowThigh||continuesToFoot)stem="shin";
            else if(aboveThigh)stem="thigh";
            return stem+side;
        }

        bool GeometryCompatible(int sourceIndex, int targetIndex, double maximumProportionRatio = 5,
            bool allowParentMismatch = false)
        {
            Settings from=source.bones[sourceIndex],to=target.bones[targetIndex];
            double fromLength=from.GetValueOrDefault("length",.25).AsDouble();
            double toLength=to.GetValueOrDefault("length",.25).AsDouble();
            int fromParent=from.GetValueOrDefault("parent",-1).AsInt32();
            int toParent=to.GetValueOrDefault("parent",-1).AsInt32();
            if(!double.IsFinite(fromLength)||!double.IsFinite(toLength)||fromLength<=0||toLength<=0)return false;
            if(fromParent<0||toParent<0)
            {
                if(fromParent<0&&toParent<0)return true;
                if(!allowParentMismatch)return false;
                return Math.Max(fromLength,toLength)/Math.Min(fromLength,toLength)<=maximumProportionRatio;
            }
            if(fromParent>=source.bones.Count||toParent>=target.bones.Count)return false;
            double fromParentLength=source.bones[fromParent].GetValueOrDefault("length",.25).AsDouble();
            double toParentLength=target.bones[toParent].GetValueOrDefault("length",.25).AsDouble();
            if(!double.IsFinite(fromParentLength)||!double.IsFinite(toParentLength)||fromParentLength<=0||toParentLength<=0)return false;
            double fromRelativeLength=fromLength/fromParentLength,toRelativeLength=toLength/toParentLength;
            if(!double.IsFinite(fromRelativeLength)||!double.IsFinite(toRelativeLength)||
                Math.Max(fromRelativeLength,toRelativeLength)/Math.Min(fromRelativeLength,toRelativeLength)>maximumProportionRatio)return false;
            Vector3 fromOffset=from.GetValueOrDefault("rest",Transform3D.Identity).AsTransform3D().Origin;
            Vector3 toOffset=to.GetValueOrDefault("rest",Transform3D.Identity).AsTransform3D().Origin;
            double fromRelative=RigMath.PointDistance(fromOffset,Vector3.Zero)/fromParentLength,
                toRelative=RigMath.PointDistance(toOffset,Vector3.Zero)/toParentLength;
            return fromOffset.IsFinite()&&toOffset.IsFinite()&&double.IsFinite(fromRelative)&&double.IsFinite(toRelative)&&
                (fromRelative<.02&&toRelative<.02||fromRelative>=.02&&toRelative>=.02&&
                    Math.Max(fromRelative,toRelative)/Math.Min(fromRelative,toRelative)<=maximumProportionRatio);
        }

        var discovered=new List<(int Source,int Target)>();
        void Record(int targetIndex,int sourceIndex)
        {
            targetToSource.Add(targetIndex,sourceIndex);
            discovered.Add((sourceIndex,targetIndex));
        }
        void PairSiblings(List<int> sourceIndices, List<int> targetIndices)
        {
            // Explicit semantic roles survive renaming and are considered
            // before inferred aliases. The per-sibling uniqueness checks keep
            // repeated roles from being guessed on symmetrical branches.
            int[] modes = normalize ? new[] { -1, 0, 1, 2 } : new[] { -1, 0, 2 };
            foreach (int mode in modes)
            {
                var sourceGroups = sourceIndices.Where(index => !usedSources.Contains(index))
                    .GroupBy(index => Key(source.bones[index], mode), StringComparer.OrdinalIgnoreCase)
                    .Where(group => group.Key.Length > 0 && group.Count() == 1)
                    .ToDictionary(group => group.Key, group => group.Single(), StringComparer.OrdinalIgnoreCase);
                var targetGroups = targetIndices.Where(index => !targetToSource.ContainsKey(index))
                    .GroupBy(index => Key(target.bones[index], mode), StringComparer.OrdinalIgnoreCase)
                    .Where(group => group.Key.Length > 0 && group.Count() == 1);
                foreach (var group in targetGroups)
                    if (sourceGroups.TryGetValue(group.Key, out int sourceIndex) && usedSources.Add(sourceIndex))
                        Record(group.Single(), sourceIndex);
            }

            var sourceAnatomy=sourceIndices.Where(index=>!usedSources.Contains(index))
                .GroupBy(index=>ContextualAnatomyKey(source,sourceChildrenByParent,index),StringComparer.OrdinalIgnoreCase)
                .Where(group=>group.Key.Length>0&&group.Count()==1)
                .ToDictionary(group=>group.Key,group=>group.Single(),StringComparer.OrdinalIgnoreCase);
            var targetAnatomy=targetIndices.Where(index=>!targetToSource.ContainsKey(index))
                .GroupBy(index=>ContextualAnatomyKey(target,targetChildrenByParent,index),StringComparer.OrdinalIgnoreCase)
                .Where(group=>group.Key.Length>0&&group.Count()==1);
            foreach(var group in targetAnatomy)
            {
                int targetIndex=group.Single();
                if(sourceAnatomy.TryGetValue(group.Key,out int sourceIndex)&&
                    GeometryCompatible(sourceIndex,targetIndex,20)&&usedSources.Add(sourceIndex))
                    Record(targetIndex,sourceIndex);
            }

            // Different DCCs often give the same role unrelated names. Within
            // an already matched parent branch, use a bounded hierarchy-shape
            // signature as a final fallback. Only one-to-one signatures are
            // accepted; symmetric limbs and repeated helper chains stay
            // unmatched instead of being guessed by array order.
            var sourceShapes = sourceIndices.Where(index => !usedSources.Contains(index))
                .GroupBy(index => HierarchyShape(sourceChildrenByParent, index), StringComparer.Ordinal)
                .Where(group => group.Key.Length > 0 && group.Count() == 1)
                .ToDictionary(group => group.Key, group => group.Single(), StringComparer.Ordinal);
            var targetShapes = targetIndices.Where(index => !targetToSource.ContainsKey(index))
                .GroupBy(index => HierarchyShape(targetChildrenByParent, index), StringComparer.Ordinal)
                .Where(group => group.Key.Length > 0 && group.Count() == 1);
            foreach (var group in targetShapes)
            {
                int targetIndex=group.Single();
                if (sourceShapes.TryGetValue(group.Key, out int sourceIndex) &&
                    GeometryCompatible(sourceIndex,targetIndex)&&usedSources.Add(sourceIndex))
                    Record(targetIndex, sourceIndex);
            }

        }

        void PairThroughLinearHelpers(List<int> sourceIndices, List<int> targetIndices)
        {
            // DCC exports often insert one-child helper bones between a
            // semantic joint and its parent. Permit a unique name match
            // through that chain, but stop at a branch and never consume a
            // source bone that was already paired elsewhere.
            var sourceCandidates = new HashSet<int>();
            foreach (int root in sourceIndices)
            {
                int current = root;
                for (int depth = 0; depth < 8 && (uint)current < (uint)sourceChildrenByParent.Length &&
                    !usedSources.Contains(current) && sourceCandidates.Add(current); depth++)
                {
                    var children = sourceChildrenByParent[current];
                    if (children.Count != 1) break;
                    current = children[0];
                }
            }
            var targetCandidates = new HashSet<int>();
            foreach (int root in targetIndices)
            {
                int current = root;
                for (int depth = 0; depth < 8 && (uint)current < (uint)targetChildrenByParent.Length &&
                    !targetToSource.ContainsKey(current) && targetCandidates.Add(current); depth++)
                {
                    var children = targetChildrenByParent[current];
                    if (children.Count != 1) break;
                    current = children[0];
                }
            }
            int[] modes = normalize ? new[] { -1, 0, 1, 2 } : new[] { -1, 0, 2 };
            foreach (int mode in modes)
            {
                var sourceGroups = sourceCandidates.Where(index => !usedSources.Contains(index))
                    .GroupBy(index => Key(source.bones[index], mode), StringComparer.OrdinalIgnoreCase)
                    .Where(group => group.Key.Length > 0 && group.Count() == 1)
                    .ToDictionary(group => group.Key, group => group.Single(), StringComparer.OrdinalIgnoreCase);
                var targetGroups = targetCandidates.Where(index => !targetToSource.ContainsKey(index))
                    .GroupBy(index => Key(target.bones[index], mode), StringComparer.OrdinalIgnoreCase)
                    .Where(group => group.Key.Length > 0 && group.Count() == 1);
                foreach (var group in targetGroups)
                    if (sourceGroups.TryGetValue(group.Key, out int sourceIndex) && usedSources.Add(sourceIndex))
                        Record(group.Single(), sourceIndex);
            }
        }

        // Reserve exact names globally before role-based matching. This keeps
        // role aliases from taking a source bone that already has an
        // unambiguous exact-name destination.
        var sourceExactNames = Enumerable.Range(0, source.bones.Count).Where(index=>!usedSources.Contains(index))
            .Select(index => (Index: index, Name: name(source.bones[index])))
            .Where(item => item.Name.Length > 0 && GlobalName(item.Name)).GroupBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single().Index, StringComparer.OrdinalIgnoreCase);
        var targetExactNames = Enumerable.Range(0, target.bones.Count).Where(index=>!targetToSource.ContainsKey(index))
            .Select(index => (Index: index, Name: name(target.bones[index])))
            .Where(item => item.Name.Length > 0 && GlobalName(item.Name)).GroupBy(item => item.Name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1);
        foreach (var group in targetExactNames)
            if (sourceExactNames.TryGetValue(group.Key, out int sourceIndex) && usedSources.Add(sourceIndex))
                targetToSource.Add(group.Single().Index, sourceIndex);

        // A globally unique authored role is a strong cross-rig identity
        // even when the two armatures have unrelated root hierarchies;
        // ambiguous labels remain available for explicit mapping.
        var sourceRoles = Enumerable.Range(0, source.bones.Count).Where(index=>!usedSources.Contains(index))
            .Select(index => (Index: index, Role: source.bones[index].GetValueOrDefault("semantic_role", "").AsString().Trim()))
            .Where(item => item.Role.Length > 0).GroupBy(item => item.Role, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single().Index, StringComparer.OrdinalIgnoreCase);
        var targetRoles = Enumerable.Range(0, target.bones.Count).Where(index=>!targetToSource.ContainsKey(index))
            .Select(index => (Index: index, Role: target.bones[index].GetValueOrDefault("semantic_role", "").AsString().Trim()))
            .Where(item => item.Role.Length > 0).GroupBy(item => item.Role, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single().Index, StringComparer.OrdinalIgnoreCase);
        foreach (var pair in targetRoles)
            if (!targetToSource.ContainsKey(pair.Value) && sourceRoles.TryGetValue(pair.Key, out int sourceIndex) && usedSources.Add(sourceIndex))
                targetToSource.Add(pair.Value, sourceIndex);

        // Imported rigs often have no authored semantic_role metadata. Use
        // the shared DCC-aware anatomy normalizer as a conservative global
        // fallback so aliases such as hips/pelvis and calf/shin can match even
        // when their roots or intermediate helper chains differ. Accept only
        // globally unique labels with compatible relative bone geometry;
        // repeated fingers, spine segments, and ambiguous helper names remain
        // for contextual or explicit mapping instead of being guessed.
        string InferredAnatomy(Settings bone)
        {
            string authoredRole = bone.GetValueOrDefault("semantic_role", "").AsString().Trim();
            if (authoredRole.StartsWith("template:", StringComparison.OrdinalIgnoreCase))
                return RigBoneNames.Normalized(authoredRole["template:".Length..]);
            if (authoredRole.Length > 0 || !GlobalName(name(bone))) return "";
            return RigBoneNames.Normalized(name(bone));
        }
        var sourceAnatomy = Enumerable.Range(0, source.bones.Count).Where(index=>!usedSources.Contains(index))
            .Select(index => (Index: index, Role: InferredAnatomy(source.bones[index])))
            .Where(item => item.Role.Length > 0).GroupBy(item => item.Role, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).ToDictionary(group => group.Key, group => group.Single().Index, StringComparer.OrdinalIgnoreCase);
        var targetAnatomy = Enumerable.Range(0, target.bones.Count).Where(index=>!targetToSource.ContainsKey(index))
            .Select(index => (Index: index, Role: InferredAnatomy(target.bones[index])))
            .Where(item => item.Role.Length > 0).GroupBy(item => item.Role, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1);
        foreach (var pair in targetAnatomy)
        {
            int targetIndex = pair.Single().Index;
            if (!targetToSource.ContainsKey(targetIndex) && sourceAnatomy.TryGetValue(pair.Key, out int sourceIndex) &&
                // Named anatomy is a stronger identity cue than branch shape.
                // Permit larger proportion changes here; pose translation is
                // already scaled and bounded by the donor/target bone lengths.
                !usedSources.Contains(sourceIndex) && GeometryCompatible(sourceIndex, targetIndex, 20, allowParentMismatch: true) && usedSources.Add(sourceIndex))
                targetToSource.Add(targetIndex, sourceIndex);
        }

        // Seed only names unique across their whole rig, preserving the
        // existing automatic matching behavior for differently ordered rigs.
        var sourceRoots = Enumerable.Range(0, source.bones.Count)
            .Where(index => source.bones[index]["parent"].AsInt32() < 0).ToList();
        var targetRoots = Enumerable.Range(0, target.bones.Count)
            .Where(index => target.bones[index]["parent"].AsInt32() < 0).ToList();
        PairSiblings(sourceRoots, targetRoots);
        // A single root on each rig is an unambiguous anchor even when the
        // imported rigs use different wrapper names and have different helper
        // chains beneath them. Pair that anchor so contextual matching can
        // continue below it; never apply this fallback to multi-root rigs.
        if (sourceRoots.Count == 1 && targetRoots.Count == 1 &&
            !targetToSource.ContainsKey(targetRoots[0]) && !usedSources.Contains(sourceRoots[0]))
        {
            targetToSource.Add(targetRoots[0], sourceRoots[0]);
            usedSources.Add(sourceRoots[0]);
        }

        // Work down paired branches. A duplicate label is accepted only when
        // it is unique among the corresponding siblings on both rigs.
        var pending = new Queue<(int Source, int Target)>(targetToSource.Select(pair => (pair.Value, pair.Key)));
        var processed = new HashSet<(int Source, int Target)>();
        while (pending.Count > 0)
        {
            var pair = pending.Dequeue();
            if (!processed.Add(pair)) continue;
            var sourceChildren = pair.Source >= 0 && pair.Source < sourceChildrenByParent.Length
                ? sourceChildrenByParent[pair.Source].ToList() : new List<int>();
            var targetChildren = pair.Target >= 0 && pair.Target < targetChildrenByParent.Length
                ? targetChildrenByParent[pair.Target].ToList() : new List<int>();
            // PairThroughLinearHelpers can match descendants beyond the
            // immediate children. Those matches must also be visited: without
            // this, matching stops at the first inserted helper bone and the
            // rest of the limb is silently omitted from the retarget.
            discovered.Clear();
            PairSiblings(sourceChildren, targetChildren);
            PairThroughLinearHelpers(sourceChildren, targetChildren);
            foreach (var match in discovered) pending.Enqueue(match);
        }
        return targetToSource;
    }

    private static string HierarchyShape(List<int>[] children, int root)
    {
        if (root < 0 || root >= children.Length) return "";
        // Describe the sorted child-degree pattern at each of eight levels.
        // Total node counts alone collide for different layouts (a balanced
        // fork can look like a chain plus a side branch), which made this
        // fallback overconfident when names were unrelated. Sorting keeps
        // sibling order irrelevant; repeated signatures still remain
        // ambiguous and are rejected by the caller.
        const int maximumVisitedNodes=512;
        var levels=new string[8];int visited=0;
        var frontier = new List<int> { root };
        for (int depth = 0; depth < levels.Length && frontier.Count > 0; depth++)
        {
            if((long)visited+frontier.Count>maximumVisitedNodes)return "";
            visited+=frontier.Count;
            var degrees=new int[frontier.Count];
            var next = new List<int>();
            for(int index=0;index<frontier.Count;index++)
            {
                int parent=frontier[index];
                if(parent<0||parent>=children.Length)return "";
                degrees[index]=children[parent].Count;
                if(depth<levels.Length-1)
                {
                    if((long)next.Count+children[parent].Count>maximumVisitedNodes)return "";
                    next.AddRange(children[parent]);
                }
            }
            Array.Sort(degrees);
            levels[depth]=string.Join(",",degrees);
            frontier = next;
        }
        return string.Join(";",levels);
    }

    private static Dictionary<int,int> MatchBranch(KiwiModelComponent source,KiwiModelComponent target,int sourceRoot,int targetRoot,bool normalize)
    {
        var map=new Dictionary<int,int> {{targetRoot,sourceRoot}};
        var pending=new Queue<(int Source,int Target)>();pending.Enqueue((sourceRoot,targetRoot));
        var visitedSources=new HashSet<int> {sourceRoot};
        List<int>[] Children(KiwiModelComponent rig)
        {
            var children=Enumerable.Range(0,rig.bones.Count).Select(_=>new List<int>()).ToArray();
            for(int index=0;index<rig.bones.Count;index++)
            {
                int parent=rig.bones[index].GetValueOrDefault("parent",-1).AsInt32();
                if(parent>=0&&parent<children.Length&&parent!=index)children[parent].Add(index);
            }
            return children;
        }
        var sourceChildrenByParent=Children(source);
        var targetChildrenByParent=Children(target);
        string Name(Settings bone)=>bone["name"].AsString().Trim();
        while(pending.Count>0)
        {
            var current=pending.Dequeue();
            var sourceChildren=sourceChildrenByParent[current.Source].Where(i=>!visitedSources.Contains(i)).ToList();
            var targetChildren=targetChildrenByParent[current.Target].Where(i=>!map.ContainsKey(i)).ToList();
            var pairs=new List<(int Source,int Target)>();
            void PairUnique(Func<Settings,string> key)
            {
                var sources=sourceChildren.GroupBy(i=>key(source.bones[i]),StringComparer.OrdinalIgnoreCase)
                    .Where(group=>group.Key.Length>0&&group.Count()==1).ToDictionary(group=>group.Key,group=>group.Single(),StringComparer.OrdinalIgnoreCase);
                var targets=targetChildren.GroupBy(i=>key(target.bones[i]),StringComparer.OrdinalIgnoreCase)
                    .Where(group=>group.Key.Length>0&&group.Count()==1).ToArray();
                foreach(var group in targets)if(sources.TryGetValue(group.Key,out int s))pairs.Add((s,group.Single()));
                foreach(var pair in pairs){sourceChildren.Remove(pair.Source);targetChildren.Remove(pair.Target);}
            }
            PairUnique(Name);
            if(normalize)PairUnique(bone=>RigBoneNames.Normalized(Name(bone)));
            // A manually anchored branch should tolerate the same exported
            // one-child helper chains as automatic retargeting. Look through
            // each unmatched branch for unique named descendants before the
            // structural one-child fallback pairs the helpers themselves.
            // Never cross a fork or guess between duplicate labels.
            List<(int Bone,int Root,int Depth)> LinearCandidates(List<int> roots,List<int>[] children,HashSet<int> used)
            {
                var candidates=new List<(int,int,int)>();
                foreach(int root in roots)
                {
                    int current=root;
                    var seen=new HashSet<int>();
                    for(int depth=0;depth<8&&(uint)current<(uint)children.Length&&
                        !used.Contains(current)&&seen.Add(current);depth++)
                    {
                        candidates.Add((current,root,depth));
                        if(children[current].Count!=1)break;
                        current=children[current][0];
                    }
                }
                return candidates;
            }
            void PairThroughHelpers(Func<Settings,string> key)
            {
                var sourceCandidates=LinearCandidates(sourceChildren,sourceChildrenByParent,visitedSources);
                var targetCandidates=LinearCandidates(targetChildren,targetChildrenByParent,map.Keys.ToHashSet());
                var sourceNames=sourceCandidates.GroupBy(candidate=>key(source.bones[candidate.Bone]),StringComparer.OrdinalIgnoreCase)
                    .Where(group=>group.Key.Length>0&&group.Count()==1)
                    .ToDictionary(group=>group.Key,group=>group.Single(),StringComparer.OrdinalIgnoreCase);
                var candidates=targetCandidates.GroupBy(candidate=>key(target.bones[candidate.Bone]),StringComparer.OrdinalIgnoreCase)
                    .Where(group=>group.Key.Length>0&&group.Count()==1&&sourceNames.ContainsKey(group.Key))
                    .Select(group=>(Source:sourceNames[group.Key],Target:group.Single()))
                    .OrderBy(pair=>pair.Source.Depth+pair.Target.Depth).ToArray();
                var consumedSourceRoots=new HashSet<int>();var consumedTargetRoots=new HashSet<int>();
                foreach(var pair in candidates)
                {
                    if(consumedSourceRoots.Contains(pair.Source.Root)||consumedTargetRoots.Contains(pair.Target.Root))continue;
                    consumedSourceRoots.Add(pair.Source.Root);consumedTargetRoots.Add(pair.Target.Root);
                    pairs.Add((pair.Source.Bone,pair.Target.Bone));
                }
                sourceChildren.RemoveAll(consumedSourceRoots.Contains);
                targetChildren.RemoveAll(consumedTargetRoots.Contains);
            }
            PairThroughHelpers(Name);
            if(normalize)PairThroughHelpers(bone=>RigBoneNames.Normalized(Name(bone)));
            if(sourceChildren.Count==1&&targetChildren.Count==1)pairs.Add((sourceChildren[0],targetChildren[0]));
            foreach(var pair in pairs)if(!map.ContainsKey(pair.Target)&&visitedSources.Add(pair.Source))
            {map.Add(pair.Target,pair.Source);pending.Enqueue(pair);}
        }
        return map;
    }
}
