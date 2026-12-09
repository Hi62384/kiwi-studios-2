using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class RigUiInspector
{
    private static void AddWeightCandidate(int bone, int stamp, int boneCount,
        int[] candidateStamp, List<int> candidates)
    {
        if ((uint)bone >= (uint)boneCount || candidateStamp[bone] == stamp) return;
        candidateStamp[bone] = stamp;
        candidates.Add(bone);
    }

    internal static float WeightDifference(int[] firstIds,float[] firstWeights,int firstOffset,
        int[] secondIds,float[] secondWeights,int secondOffset,int slots)
    {
        float difference=0;
        for(int side=0;side<2;side++)
        {
            var ids=side==0?firstIds:secondIds;var weights=side==0?firstWeights:secondWeights;
            int offset=side==0?firstOffset:secondOffset;
            for(int i=0;i<slots;i++)
            {
                int bone=ids[offset+i];if(weights[offset+i]<=0)continue;
                bool seen=false;
                for(int prior=0;prior<i;prior++)if(weights[offset+prior]>0&&ids[offset+prior]==bone){seen=true;break;}
                if(seen)continue;
                if(side==1)
                {
                    for(int k=0;k<slots;k++)if(firstWeights[firstOffset+k]>0&&firstIds[firstOffset+k]==bone){seen=true;break;}
                    if(seen)continue;
                }
                float first=0,second=0;
                for(int k=0;k<slots;k++)
                {
                    if(firstIds[firstOffset+k]==bone)first+=firstWeights[firstOffset+k];
                    if(secondIds[secondOffset+k]==bone)second+=secondWeights[secondOffset+k];
                }
                difference+=Math.Abs(first-second);
            }
        }
        return difference;
    }

    private static string SelectWeightDiscontinuities(RigEditor editor, RigViewport viewport, float threshold)
    {
        if (editor.rig() == null) return "Select an armature first.";
        using var selection = new Settings();
        int comparedEdges = 0, selectedEdges = 0, comparedSeams=0, selectedSeams=0, skippedDense=0;
        bool seamBudgetExceeded=false,selectionLimitReached=false;
        const int selectionLimit = 4096;
        const int seamComparisonLimit = 1000000;

        foreach (var item in editor.meshes())
        {
            if (item.Get("binding").As<KiwiRigBinding>() is not
                { source_mesh: not null, rigid_bone_id: "" } binding || binding.influence_count is not (4 or 8)) continue;
            using var topology = binding.topology();
            if (!topology.TryGetValue("neighbors", out var neighborsValue) ||
                !topology.TryGetValue("surfaces", out var mappingsValue)) continue;
            using var neighbors = neighborsValue.AsGodotArray();
            using var mappings = mappingsValue.AsGodotArray();
            if (mappings.Count != binding.indices.Count || mappings.Count != binding.weights.Count) continue;

            int nodeCount = neighbors.Count, slots = binding.influence_count;
            if((long)nodeCount*slots>1_600_000){skippedDense++;continue;}
            var boneSlots = new int[nodeCount * slots];
            var nodeWeights = new float[nodeCount * slots];
            var hasRepresentative = new bool[nodeCount];
            var representativeSurface = new int[nodeCount];
            var representativeVertex = new int[nodeCount];
            var seamMembers = new Dictionary<int,List<(int Surface,int Vertex,int[] Ids,float[] Weights)>>();
            string meshId = item.Get("id").AsString();
            int boneCount = binding.bone_ids.Length;
            for (int surface = 0; surface < mappings.Count; surface++)
            {
                using var arrays = binding.source_mesh.SurfaceGetArrays(surface);
                int vertexCount = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length;
                int[] mapping = mappings[surface].AsInt32Array();
                int[] ids = binding.indices[surface];
                float[] weights = binding.weights[surface];
                if (mapping.Length != vertexCount || ids.Length != (long)vertexCount * slots || ids.Length != weights.Length) continue;
                for (int vertex = 0; vertex < vertexCount; vertex++)
                {
                    int node = mapping[vertex];
                    if ((uint)node >= (uint)nodeCount) continue;
                    if (RigBindingGeometry.VertexWeightError(ids, weights, slots, boneCount, vertex) != null) continue;
                    int start = node * slots;
                    if(hasRepresentative[node])
                    {
                        if(!seamMembers.TryGetValue(node,out var previous))
                        {
                            previous=new List<(int,int,int[],float[])>();
                            // The first copy is stored in the compact node arrays.
                            previous.Add((representativeSurface[node],representativeVertex[node],boneSlots,nodeWeights));
                            seamMembers[node]=previous;
                        }
                        foreach(var other in previous)
                        {
                            if(comparedSeams>=seamComparisonLimit){seamBudgetExceeded=true;break;}
                            comparedSeams++;
                            int otherOffset=ReferenceEquals(other.Ids,boneSlots)?start:other.Vertex*slots;
                            if(WeightDifference(other.Ids,other.Weights,otherOffset,ids,weights,vertex*slots,slots)<threshold)continue;
                            selectedSeams++;AddSpecific(other.Surface,other.Vertex);AddSpecific(surface,vertex);
                        }
                        if(!seamBudgetExceeded)previous.Add((surface,vertex,ids,weights));
                        continue;
                    }
                    for (int k = 0; k < slots; k++)
                    {
                        int offset = vertex * slots + k, bone = ids[offset];
                        float weight = weights[offset];
                        if ((uint)bone >= (uint)boneCount || weight <= 0 || !float.IsFinite(weight)) continue;
                        boneSlots[start + k] = bone;
                        nodeWeights[start + k] = weight;
                    }
                    hasRepresentative[node] = true;
                    representativeSurface[node] = surface;
                    representativeVertex[node] = vertex;
                }
            }

            for (int node = 0; node < nodeCount; node++)
            {
                if (!hasRepresentative[node]) continue;
                int[] adjacent = neighbors[node].AsInt32Array();
                foreach (int other in adjacent)
                {
                    if (other <= node || (uint)other >= (uint)nodeCount || !hasRepresentative[other]) continue;
                    comparedEdges++;
                    int aStart = node * slots, bStart = other * slots;
                    float difference=WeightDifference(boneSlots,nodeWeights,aStart,boneSlots,nodeWeights,bStart,slots);
                    if (difference < threshold) continue;
                    selectedEdges++;
                    AddVertex(node);
                    AddVertex(other);
                }
            }

            void AddVertex(int node)
            {
                AddSpecific(representativeSurface[node],representativeVertex[node]);
            }
            void AddSpecific(int surface,int vertex)
            {
                string key=$"{meshId}:{surface}:{vertex}";
                if (selection.ContainsKey(key)) return;
                if (selection.Count >= selectionLimit) { selectionLimitReached=true; return; }
                selection[key] = new Settings
                {
                    ["id"] = meshId,
                    ["surface"] = surface,
                    ["vertex"] = vertex
                };
            }
        }

        string skipped=skippedDense>0?$" Skipped {skippedDense:N0} very dense mesh(es); inspect them in smaller pieces.":"";
        if(seamBudgetExceeded)skipped+=" Seam comparison limit reached; some seam copies were not compared.";
        if(selectionLimitReached)skipped+=" Selection limit reached; some matching vertices were not selected.";
        if (selection.Count == 0) return (comparedEdges == 0&&comparedSeams==0
            ? "No valid soft-bound mesh edges to inspect."
            : $"No weight changes met the {threshold:P0} cutoff across {comparedEdges:N0} mesh edges and {comparedSeams:N0} seam pairs.")+skipped;
        viewport.region.Clear();
        viewport.region.Merge(selection);
        if(editor.session?.Get("document").As<Resource>() is { } document)RigPaintGeometry.ExpandSplitRegion(document,viewport.region);
        return $"Selected {viewport.region.Count:N0} vertices along {selectedEdges:N0} abrupt edges and {selectedSeams:N0} mismatched seam pairs (cutoff {threshold:P0})."+skipped;
    }

    private static string SelectDisconnectedInfluence(RigEditor editor, RigViewport viewport,float threshold,int minimumRegionVertices)
    {
        if (editor.rig() is not { } rig) return "Select an armature first.";
        using var bones = rig.Get("bones").AsGodotArray();
        if ((uint)editor.selected_bone >= (uint)bones.Count) return "Select a bone first.";
        if(!float.IsFinite(threshold)||threshold<=0||threshold>1)return "Choose an influence threshold from 0% to 100%.";
        minimumRegionVertices=Math.Clamp(minimumRegionVertices,1,10000);
        using var selected = bones[editor.selected_bone].AsGodotDictionary();
        string boneId = selected["id"].AsString();
        using var selection = new Settings();
        int selectedVertices = 0, disconnected = 0, skippedSmall = 0;
        foreach (var item in editor.meshes())
        {
            if (item.Get("binding").As<KiwiRigBinding>() is not { source_mesh: not null, rigid_bone_id: "" } binding ||
                binding.influence_count is not (4 or 8)) continue;
            int influence = Array.IndexOf(binding.bone_ids, boneId);
            if (influence < 0) continue;
            using var topology = binding.topology();
            if (!topology.TryGetValue("neighbors", out var adjacencyValue) ||
                !topology.TryGetValue("surfaces", out var surfacesValue)) continue;
            using var adjacency = adjacencyValue.AsGodotArray();
            using var surfaces = surfacesValue.AsGodotArray();
            if (surfaces.Count != binding.indices.Count || surfaces.Count != binding.weights.Count) continue;
            var active = new bool[adjacency.Count];
            var members = new List<(int Surface, int Vertex, int Node)>();
            int slots = binding.influence_count;
            for (int surface = 0; surface < surfaces.Count; surface++)
            {
                var mapping = surfaces[surface].AsInt32Array();
                var ids = binding.indices[surface];
                var weights = binding.weights[surface];
                if ((long)mapping.Length * slots != ids.Length || ids.Length != weights.Length) continue;
                for (int vertex = 0; vertex < mapping.Length; vertex++)
                {
                    int node = mapping[vertex];
                    if ((uint)node >= (uint)active.Length) continue;
                    float amount = 0;
                    for (int i = vertex * slots, end = i + slots; i < end; i++)
                        if (ids[i] == influence && float.IsFinite(weights[i]) && weights[i] > 0) amount += weights[i];
                    if (amount < threshold) continue;
                    active[node] = true;
                    members.Add((surface, vertex, node));
                }
            }
            var labels = new int[active.Length];
            var queue = new Queue<int>();
            int components = 0, largest = 0, largestSize = 0;
            for (int node = 0; node < active.Length; node++)
            {
                if (!active[node] || labels[node] != 0) continue;
                labels[node] = ++components;
                queue.Enqueue(node);
                int size = 0;
                while (queue.TryDequeue(out int next))
                {
                    size++;
                    foreach (int neighbor in adjacency[next].AsInt32Array())
                    {
                        if ((uint)neighbor >= (uint)active.Length || !active[neighbor] || labels[neighbor] != 0) continue;
                        labels[neighbor] = components;
                        queue.Enqueue(neighbor);
                    }
                }
                if (size > largestSize) { largestSize = size; largest = components; }
            }
            if (components <= 1) continue;
            var componentSizes=new int[components+1];
            for(int node=0;node<labels.Length;node++)if(labels[node]>0)componentSizes[labels[node]]++;
            for(int component=1;component<=components;component++)
                if(component!=largest)
                {if(componentSizes[component]<minimumRegionVertices)skippedSmall++;else disconnected++;}
            string meshId = item.Get("id").AsString();
            foreach (var member in members)
            {
                int region=labels[member.Node];
                if (region==largest||region<=0||componentSizes[region]<minimumRegionVertices||selectedVertices>=2048)continue;
                selection[$"{meshId}:{member.Surface}:{member.Vertex}"] =
                    new Settings { ["id"] = meshId, ["surface"] = member.Surface, ["vertex"] = member.Vertex };
                selectedVertices++;
            }
        }
        if (selection.Count == 0) return skippedSmall>0
            ? $"No smaller regions of at least {minimumRegionVertices} vertices met the {threshold:P0} influence cutoff; {skippedSmall:N0} smaller islands were below the size limit."
            : $"No smaller connected regions met the {threshold:P0} influence cutoff.";
        viewport.region.Clear();
        viewport.region.Merge(selection);
        if(editor.session?.Get("document").As<Resource>() is { } document)RigPaintGeometry.ExpandSplitRegion(document,viewport.region);
        return $"Selected {viewport.region.Count:N0} vertices across {disconnected:N0} smaller influence regions at {threshold:P0} influence; minimum island size {minimumRegionVertices} vertices."+
            (skippedSmall>0?$" Skipped {skippedSmall:N0} smaller islands below the size limit.":"");
    }

    private static string SelectWeightOutliers(RigEditor editor, RigViewport viewport, float minimumWeight,
        float minimumDeviation)
    {
        if (editor.rig() == null) return "Select an armature first.";
        if (!float.IsFinite(minimumWeight) || minimumWeight < 0 || minimumWeight > 1 ||
            !float.IsFinite(minimumDeviation) || minimumDeviation <= 0 || minimumDeviation > 1)
            return "Choose valid weight and deviation thresholds.";
        using var selection = new Settings();
        int outlierVertices = 0, inspected = 0;
        const int selectionLimit = 4096;
        foreach (var item in editor.meshes())
        {
            if (item.Get("binding").As<KiwiRigBinding>() is not
                { source_mesh: not null, rigid_bone_id: "" } binding || binding.influence_count is not (4 or 8)) continue;
            using var topology = binding.topology();
            if (!topology.TryGetValue("neighbors", out var neighborsValue) ||
                !topology.TryGetValue("surfaces", out var mappingsValue)) continue;
            using var neighbors = neighborsValue.AsGodotArray();
            using var mappings = mappingsValue.AsGodotArray();
            if (mappings.Count != binding.indices.Count || mappings.Count != binding.weights.Count) continue;

            int nodeCount = neighbors.Count, slots = binding.influence_count, boneCount = binding.bone_ids.Length;
            var boneSlots = new int[nodeCount * slots];
            var nodeWeights = new float[nodeCount * slots];
            var candidateStamp = new int[boneCount];
            var candidates = new List<int>(slots * 8);
            var hasRepresentative = new bool[nodeCount];
            var representativeSurface = new int[nodeCount];
            var representativeVertex = new int[nodeCount];
            for (int surface = 0; surface < mappings.Count; surface++)
            {
                using var arrays = binding.source_mesh.SurfaceGetArrays(surface);
                int vertexCount = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length;
                int[] mapping = mappings[surface].AsInt32Array();
                int[] ids = binding.indices[surface];
                float[] weights = binding.weights[surface];
                if (mapping.Length != vertexCount || ids.Length != (long)vertexCount * slots || ids.Length != weights.Length) continue;
                for (int vertex = 0; vertex < vertexCount; vertex++)
                {
                    int node = mapping[vertex];
                    if ((uint)node >= (uint)nodeCount || hasRepresentative[node] ||
                        RigBindingGeometry.VertexWeightError(ids, weights, slots, boneCount, vertex) != null) continue;
                    int start = node * slots;
                    for (int slot = 0; slot < slots; slot++)
                    {
                        int source = vertex * slots + slot;
                        boneSlots[start + slot] = ids[source];
                        nodeWeights[start + slot] = weights[source];
                    }
                    hasRepresentative[node] = true;
                    representativeSurface[node] = surface;
                    representativeVertex[node] = vertex;
                }
            }

            string meshId = item.Get("id").AsString();
            for (int node = 0; node < nodeCount && selection.Count < selectionLimit; node++)
            {
                if (!hasRepresentative[node]) continue;
                int[] adjacent = neighbors[node].AsInt32Array();
                if (adjacent.Length < 2) continue;
                int start = node * slots;
                bool outlier = false;
                candidates.Clear();
                int stamp = node + 1;
                for (int slot = 0; slot < slots; slot++)
                    if (nodeWeights[start + slot] > 0)
                        AddWeightCandidate(boneSlots[start + slot], stamp, boneCount, candidateStamp, candidates);
                int validNeighborCount = 0;
                foreach (int other in adjacent)
                {
                    if ((uint)other >= (uint)nodeCount || !hasRepresentative[other]) continue;
                    validNeighborCount++;
                    int otherStart = other * slots;
                    for (int otherSlot = 0; otherSlot < slots; otherSlot++)
                        if (nodeWeights[otherStart + otherSlot] > 0)
                            AddWeightCandidate(boneSlots[otherStart + otherSlot], stamp, boneCount, candidateStamp, candidates);
                }
                if (validNeighborCount < 2) continue;
                foreach (int bone in candidates)
                {
                    float amount = 0;
                    for (int slot = 0; slot < slots; slot++)
                        if (boneSlots[start + slot] == bone && float.IsFinite(nodeWeights[start + slot]))
                            amount += nodeWeights[start + slot];
                    float neighborTotal = 0;
                    foreach (int other in adjacent)
                    {
                        if ((uint)other >= (uint)nodeCount || !hasRepresentative[other]) continue;
                        float neighborAmount = 0;
                        int otherStart = other * slots;
                        for (int otherSlot = 0; otherSlot < slots; otherSlot++)
                            if (boneSlots[otherStart + otherSlot] == bone && float.IsFinite(nodeWeights[otherStart + otherSlot]))
                                neighborAmount += nodeWeights[otherStart + otherSlot];
                        neighborTotal += neighborAmount;
                    }
                    float average = neighborTotal / validNeighborCount;
                    outlier = amount >= minimumWeight && amount - average >= minimumDeviation ||
                        average >= minimumWeight && average - amount >= minimumDeviation;
                    if (outlier) break;
                }
                if (!outlier) continue;
                string key = $"{meshId}:{representativeSurface[node]}:{representativeVertex[node]}";
                selection[key] = new Settings
                {
                    ["id"] = meshId,
                    ["surface"] = representativeSurface[node],
                    ["vertex"] = representativeVertex[node]
                };
                outlierVertices++;
            }
            inspected += hasRepresentative.Count(value => value);
        }
        if (selection.Count == 0) return inspected == 0
            ? "No valid soft-bound vertices to inspect."
            : $"No isolated weight spikes or gaps met the {minimumDeviation:P0} neighborhood deviation and {minimumWeight:P0} weight thresholds across {inspected:N0} vertices.";
        viewport.region.Clear();
        viewport.region.Merge(selection);
        if(editor.session?.Get("document").As<Resource>() is { } document)RigPaintGeometry.ExpandSplitRegion(document,viewport.region);
        return $"Selected {outlierVertices:N0} vertices with isolated weight spikes or gaps (deviation {minimumDeviation:P0}, weight threshold {minimumWeight:P0})." +
            (outlierVertices >= selectionLimit ? $" Selection capped at {selectionLimit:N0} vertices." : "");
    }
}
