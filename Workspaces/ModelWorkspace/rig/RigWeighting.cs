using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class RigWeighting : RefCounted
{
    public const int MaxVertices = 100000;
    public const int MaxPairs = 3000000;
    internal string LastError { get; private set; } = "";
    private readonly RigGeometry _geometry = new();
    private static Variant Value(Settings values, string key, Variant fallback) => values.TryGetValue(key, out var found) ? found : fallback;
    private static bool Cancelled(RefCounted? cancellation) => cancellation != null && cancellation.Call("is_cancelled").AsBool();
    private static double SegmentDistanceSquared(Vector3 point,Vector3 start,Vector3 end)
    {
        // This runs once for every vertex/bone pair. Keep it in managed code
        // and use doubles for large or very small imported models.
        double dx=(double)end.X-start.X,dy=(double)end.Y-start.Y,dz=(double)end.Z-start.Z;
        double px=(double)point.X-start.X,py=(double)point.Y-start.Y,pz=(double)point.Z-start.Z;
        double length=dx*dx+dy*dy+dz*dz;
        double t=length>0&&double.IsFinite(length)?Math.Clamp((px*dx+py*dy+pz*dz)/length,0,1):0;
        dx=px-t*dx;dy=py-t*dy;dz=pz-t*dz;
        return dx*dx+dy*dy+dz*dz;
    }
    private static double PointDistance(Vector3 first,Vector3 second)
    {
        double dx=(double)first.X-second.X,dy=(double)first.Y-second.Y,dz=(double)first.Z-second.Z;
        return Math.Sqrt(dx*dx+dy*dy+dz*dz);
    }
    private static bool SameWeights(Settings left, Settings right)
    {
        // Weight dictionaries have no meaningful insertion order. Serializing
        // both dictionaries for every vertex was expensive during a paint
        // stroke and could report a change solely because ordering differed.
        if (left.Count != right.Count) return false;
        foreach (var pair in left)
            if (!right.TryGetValue(pair.Key, out var value) || pair.Value.AsDouble() != value.AsDouble())
                return false;
        return true;
    }
    internal readonly struct BindingContext
    {
        public readonly string[] Ids;
        private readonly HashSet<string> _locked;
        private readonly string[] _localLocked;
        private readonly Dictionary<Vector2I, string[]> _lockOverrides;
        public readonly int Count;
        private readonly KiwiRigBinding? _binding;
        public BindingContext(Resource binding) { Ids = binding.Get("bone_ids").AsStringArray(); _locked = new HashSet<string>(binding.Get("locked_bones").AsStringArray()); _localLocked = Array.Empty<string>(); _lockOverrides = new Dictionary<Vector2I, string[]>(); Count = binding.Get("influence_count").AsInt32(); _binding = binding as KiwiRigBinding; }
        private BindingContext(BindingContext source, string[] local)
        {
            Ids = source.Ids;
            Count = source.Count;
            _locked = source._locked;
            _localLocked = local;
            _lockOverrides = source._lockOverrides;
            _binding = source._binding;
        }
        public bool IsLocked(string boneId) => _locked.Contains(boneId) || Array.IndexOf(_localLocked, boneId) >= 0;
        internal BindingContext WithLocks(string[] locks) => new(this, locks);
        internal BindingContext At(int surface, int vertex)
        {
            if (_binding == null) return this;
            var key = new Vector2I(surface, vertex);
            if (_lockOverrides.TryGetValue(key, out var cached)) return new BindingContext(this, cached);
            if (!_binding.vertex_influence_locks.TryGetValue(key, out var value) || value.VariantType != Variant.Type.PackedStringArray) return this;
            var local = value.AsStringArray();
            _lockOverrides[key] = local;
            return new BindingContext(this, local);
        }
    }
    public Settings normalized(Resource binding, Settings values, int fallback, double cutoff) => Normalize(new BindingContext(binding), values, fallback, cutoff);
    internal static Settings Normalize(BindingContext context, Settings values, int fallback, double cutoff, int maximum = 8)
    {
        string[] ids = context.Ids; int count = Math.Min(context.Count, maximum); var fixedValues = new Settings(); double reserved = 0;
        Span<int> bestBones = stackalloc int[8];
        Span<double> bestWeights = stackalloc double[8];
        int bestCount = 0;
        int bestCapacity = Math.Clamp(count, 0, bestBones.Length);
        foreach (var pair in values)
        {
            int bone = pair.Key.AsInt32(); double amount = pair.Value.AsDouble();
            if (bone < 0 || bone >= ids.Length || !double.IsFinite(amount) || amount <= 0) continue;
            if (context.IsLocked(ids[bone])) { fixedValues[bone] = amount; reserved += amount; }
            else if (amount > cutoff && bestCapacity > 0)
            {
                // Keep only the strongest free influences without allocating
                // sorting buffers for every vertex in a bind or cleanup pass.
                int insertion = 0;
                while (insertion < bestCount && bestWeights[insertion] >= amount) insertion++;
                if (insertion >= bestCapacity) continue;
                int last = Math.Min(bestCount, bestCapacity - 1);
                for (int move = last; move > insertion; move--)
                {
                    bestBones[move] = bestBones[move - 1];
                    bestWeights[move] = bestWeights[move - 1];
                }
                bestBones[insertion] = bone;
                bestWeights[insertion] = amount;
                if (bestCount < bestCapacity) bestCount++;
            }
        }
        if (reserved > 1.00001 || fixedValues.Count > count) return values.Duplicate();
        // Locked influences consume slots first, so trim the candidate list to
        // the number of remaining slots before calculating its normalization.
        bestCount = Math.Min(bestCount, Math.Max(0, count - fixedValues.Count));
        // Normalize relative to the largest candidate. A fixed epsilon would
        // discard valid small weights and assign the fallback bone instead;
        // summing raw doubles can also overflow for imported values.
        double scaledTotal = 0;
        if(bestCount>0)
            for(int index=0;index<bestCount;index++)scaledTotal+=bestWeights[index]/bestWeights[0];
        if (bestCount == 0 && reserved < .99999)
        {
            if (ids.Length == 0) return fixedValues;
            int index = Math.Clamp(fallback, 0, ids.Length - 1);
            if (!context.IsLocked(ids[index]) && fixedValues.Count < count) fixedValues[index] = 1 - reserved;
            else for (int i = 0; i < ids.Length; i++) if (!context.IsLocked(ids[i]) && fixedValues.Count < count) { fixedValues[i] = 1 - reserved; break; }
        }
        else for (int index = 0; index < bestCount; index++)
            fixedValues[bestBones[index]] = (bestWeights[index]/bestWeights[0]) / scaledTotal * Math.Max(0, 1 - reserved);
        return fixedValues;
    }

    public Settings prepare_region(Resource document, Resource armature, int selectedBone, Settings region, double amount)
    {
        var before = new Settings(); var after = new Settings(); var bones = armature.Get("bones").AsGodotArray();
        if (selectedBone < 0 || selectedBone >= bones.Count || !double.IsFinite(amount)) return new Settings { ["before"] = before, ["after"] = after };
        amount=Math.Clamp(amount,0,1);
        string selectedId = bones[selectedBone].AsGodotDictionary()["id"].AsString(), rigId = armature.Get("id").AsString();
        var cache = new Dictionary<(string, int), (BindingContext context, int bone, int[] ids, float[] weights)>();
        foreach (var pair in region)
        {
            var entry = pair.Value.AsGodotDictionary(); string id = entry["id"].AsString(); int surface = entry["surface"].AsInt32(), vertex = entry["vertex"].AsInt32();
            if (!cache.TryGetValue((id,surface), out var data))
            {
                var item = document.Call("component",id).As<Resource>(); if (item == null || !document.Call("editable_component",item).AsBool() || item.Get("skeleton_id").AsString() != rigId) continue;
                var binding = item.Get("binding").As<Resource>(); if (binding == null) continue;
                var indices = binding.Get("indices").AsGodotArray(); var weights = binding.Get("weights").AsGodotArray();
                if (surface < 0 || surface >= indices.Count || surface >= weights.Count) continue;
                var context = new BindingContext(binding);
                data = (context,Array.IndexOf(context.Ids,selectedId),indices[surface].AsInt32Array(),weights[surface].AsFloat32Array()); cache[(id,surface)] = data;
            }
            if (data.bone < 0 || data.context.Count <= 0 || vertex < 0 || ((long)vertex+1)*data.context.Count > Math.Min(data.ids.Length,data.weights.Length)) continue;
            // Sparse undo patches cannot restore malformed raw influence slots.
            // Leave those vertices for the explicit Fix Weights operation.
            if(RigBindingGeometry.VertexWeightError(data.ids,data.weights,data.context.Count,data.context.Ids.Length,vertex)!=null)continue;
            var old = ReadVertex(data.ids,data.weights,data.context.Count,vertex,data.context.Ids.Length); var next = Correct(data.context.At(surface, vertex),old.Duplicate(),data.bone,"Replace",amount,new Settings());
            if (SameWeights(old,next)) continue;
            before[pair.Key] = new Settings { ["id"] = id,["surface"] = surface,["vertex"] = vertex,["values"] = old };
            after[pair.Key] = new Settings { ["id"] = id,["surface"] = surface,["vertex"] = vertex,["values"] = next };
        }
        return new Settings { ["before"] = before,["after"] = after };
    }

    private sealed class SeamWeightSample
    {
        public int Surface,Vertex;
        public BindingContext Context;
        public Settings Weights=new();
    }

    // Explicitly average selected coincident render vertices. Locked values
    // must permit a common result for the entire group; otherwise leave all
    // members untouched rather than silently changing an artist's locks.
    internal Settings PrepareSeamMatch(Resource armature,Godot.Collections.Array targets,Settings region)
    {
        var before=new Settings();var after=new Settings();int skipped=0,groupsChanged=0;
        var selected=new Dictionary<string,List<(int Surface,int Vertex)>>();
        foreach(var pair in region)
        {
            if(pair.Value.VariantType!=Variant.Type.Dictionary)continue;
            using var entry=pair.Value.AsGodotDictionary();
            if(!entry.ContainsKey("id")||!entry.ContainsKey("surface")||!entry.ContainsKey("vertex"))continue;
            string id=entry["id"].AsString();if(!selected.TryGetValue(id,out var vertices))selected[id]=vertices=new List<(int,int)>();
            vertices.Add((entry["surface"].AsInt32(),entry["vertex"].AsInt32()));
        }
        foreach(Variant target in targets)
        {
            if(target.As<Resource>() is not Resource item||item.Get("skeleton_id").AsString()!=armature.Get("id").AsString()||
               item.Get("binding").As<KiwiRigBinding>() is not {rigid_bone_id.Length:0,source_mesh:not null} binding||
               binding.influence_count is not (4 or 8))continue;
            using var topology=binding.topology();
            if(!topology.TryGetValue("surfaces",out var rawMappings)||rawMappings.VariantType!=Variant.Type.Array){skipped++;continue;}
            if(!topology.TryGetValue("neighbors",out var rawNeighbors)||rawNeighbors.VariantType!=Variant.Type.Array){skipped++;continue;}
            using var neighbors=rawNeighbors.AsGodotArray();
            using var mappings=rawMappings.AsGodotArray();
            if(mappings.Count!=binding.indices.Count||mappings.Count!=binding.weights.Count){skipped++;continue;}
            string id=item.Get("id").AsString();if(!selected.TryGetValue(id,out var selectedVertices))continue;
            var groups=new Dictionary<int,List<SeamWeightSample>>();
            var invalidNodes=new HashSet<int>();
            var seen=new HashSet<(int,int)>();var surfaceCache=new Dictionary<int,(int[] Mapping,int[] Ids,float[] Weights)>();
            var context=new BindingContext(binding);
            foreach(var vertexRef in selectedVertices)
            {
                int surface=vertexRef.Surface,vertex=vertexRef.Vertex;
                if((uint)surface>=(uint)mappings.Count||vertex<0||!seen.Add((surface,vertex)))continue;
                if(!surfaceCache.TryGetValue(surface,out var data))
                    surfaceCache[surface]=data=(mappings[surface].AsInt32Array(),binding.indices[surface],binding.weights[surface]);
                if((uint)vertex>=(uint)data.Mapping.Length||(uint)data.Mapping[vertex]>=(uint)neighbors.Count)
                {skipped++;continue;}
                int node=data.Mapping[vertex];
                if(RigBindingGeometry.VertexWeightError(data.Ids,data.Weights,context.Count,context.Ids.Length,vertex)!=null)
                {invalidNodes.Add(node);continue;}
                if(!groups.TryGetValue(node,out var samples))groups[node]=samples=new List<SeamWeightSample>();
                samples.Add(new SeamWeightSample {Surface=surface,Vertex=vertex,Context=context.At(surface,vertex),
                    Weights=ReadVertex(data.Ids,data.Weights,context.Count,vertex,context.Ids.Length)});
            }
            skipped+=invalidNodes.Count;
            foreach(var group in groups)
            {
                if(invalidNodes.Contains(group.Key))continue;
                var samples=group.Value;
                if(samples.Count<2)continue;
                using var average=new Settings();
                foreach(var sample in samples)foreach(var pair in sample.Weights)
                    average[pair.Key]=average.GetValueOrDefault(pair.Key,0).AsDouble()+pair.Value.AsDouble()/samples.Count;
                var fixedValues=new Dictionary<int,double>();bool compatible=true;
                foreach(var sample in samples)
                {
                    for(int bone=0;bone<context.Ids.Length;bone++)if(sample.Context.IsLocked(context.Ids[bone]))
                    {
                        double amount=sample.Weights.GetValueOrDefault(bone,0).AsDouble();
                        if(fixedValues.TryGetValue(bone,out double existing)&&Math.Abs(existing-amount)>1e-6)
                        {compatible=false;break;}
                        fixedValues[bone]=amount;
                    }
                    if(!compatible)break;
                }
                if(!compatible||fixedValues.Values.Sum()>1.000001||fixedValues.Values.Count(value=>value>0)>context.Count)
                {skipped++;continue;}
                foreach(var pair in fixedValues)average[pair.Key]=pair.Value;
                var unionContext=context.WithLocks(fixedValues.Keys.Select(index=>context.Ids[index]).ToArray());
                using var common=Normalize(unionContext,average,0,0);
                foreach(var key in common.Keys.Where(key=>common[key].AsDouble()<=0).ToArray())common.Remove(key);
                double total=common.Values.Sum(value=>value.AsDouble());
                if(Math.Abs(total-1)>1e-6||fixedValues.Any(pair=>
                    Math.Abs(common.GetValueOrDefault(pair.Key,0).AsDouble()-pair.Value)>1e-6))
                {
                    skipped++;continue;
                }
                bool changed=false;
                for(int index=0;index<samples.Count;index++)
                {
                    var sample=samples[index];
                    if(SameWeights(sample.Weights,common))continue;
                    string key=$"{id}:{sample.Surface}:{sample.Vertex}";
                    before[key]=new Settings { ["id"]=id,["surface"]=sample.Surface,["vertex"]=sample.Vertex,["values"]=sample.Weights };
                    after[key]=new Settings { ["id"]=id,["surface"]=sample.Surface,["vertex"]=sample.Vertex,["values"]=common };
                    changed=true;
                }
                if(changed)groupsChanged++;
            }
        }
        return new Settings { ["before"]=before,["after"]=after,["skipped"]=skipped,["groups"]=groupsChanged };
    }
    public bool paint_region(Resource item,Settings data,int bone,Transform3D transform,Vector3 hit,Vector3 rayOrigin,double best,double radius,double strength,double target,string mode,bool subtract,bool paintHidden,bool selectedOnly,Settings region,Settings before,Settings after,Settings touched)
    {
        var binding=item.Get("binding").As<Resource>();var context=new BindingContext(binding);
        if(bone<0||bone>=context.Ids.Length||!transform.IsFinite()||!hit.IsFinite()||!rayOrigin.IsFinite()||
           !double.IsFinite(best)||!double.IsFinite(radius)||radius<=0||!double.IsFinite(strength)||!double.IsFinite(target))return false;
        if(context.IsLocked(context.Ids[bone]))return false;
        strength=Math.Clamp(strength,0,1);target=Math.Clamp(target,0,1);
        if(strength<=0)return false;
        double viewLength=RigMath.PointDistance(hit,rayOrigin);
        Vector3 viewDirection=viewLength>0&&double.IsFinite(viewLength)
            ?new Vector3((float)(((double)hit.X-rayOrigin.X)/viewLength),(float)(((double)hit.Y-rayOrigin.Y)/viewLength),(float)(((double)hit.Z-rayOrigin.Z)/viewLength))
            :Vector3.Zero;
        if(!paintHidden&&(!viewDirection.IsFinite()||viewDirection.IsZeroApprox()))return false;
        string effectiveMode=subtract?"Subtract":mode;
        string id=item.Get("id").AsString();var surfaces=data["points"].AsGodotArray();using var handler=new RigBindingWeights();
        using Settings? graph=effectiveMode=="Smooth"?handler.topology(binding):null;
        if(graph!=null&&!graph.GetValueOrDefault("valid",false).AsBool())return false;
        using var sharedVertices=graph!=null&&graph.TryGetValue("shared_vertices",out var sharedValue)?sharedValue.AsGodotDictionary():null;
        // Topology is constant for a dab. Cache its containers once rather
        // than wrapping the same native arrays for every painted vertex.
        using var graphNeighbors=graph!=null?graph["neighbors"].AsGodotArray():null;
        using var graphSurfaces=graph!=null?graph["surfaces"].AsGodotArray():null;
        using var representatives=graph!=null?graph["representatives"].AsGodotDictionary():null;
        var indices=binding.Get("indices").AsGodotArray();var weights=binding.Get("weights").AsGodotArray();
        if(indices.Count!=surfaces.Count||weights.Count!=surfaces.Count)return false;
        bool changed=false;
        var allIds=new int[surfaces.Count][];var allWeights=new float[surfaces.Count][];
        // Each welded vertex can be a neighbor of many painted vertices.
        // Cache its seam-aware average for this dab, whose source weights are
        // kept unchanged until all surfaces have been processed.
        var averagedNeighbors=new Dictionary<int,Dictionary<int,double>?>();
        // Add, subtract, replace, and clear do not use neighbour weights.
        // Share one empty dictionary instead of allocating one per vertex.
        using var emptyAverage=new Settings();
        // Smoothing can sample a neighbor on any material surface. Other
        // brush modes need packed arrays only for surfaces actually touched
        // by this dab; avoid copying the entire skin on every mouse event.
        if(graph!=null)for(int surface=0;surface<surfaces.Count;surface++)
        {allIds[surface]=indices[surface].AsInt32Array();allWeights[surface]=weights[surface].AsFloat32Array();}
        var surfaceBounds=data.TryGetValue("surface_bounds",out var boundsValue)&&boundsValue.VariantType==Variant.Type.Array
            ?boundsValue.AsGodotArray<Aabb>():null;
        var surfaceBlocks=data.TryGetValue("surface_blocks",out var blockValue)&&blockValue.VariantType==Variant.Type.Array
            ?blockValue.AsGodotArray():null;
        for(int surface=0;surface<surfaces.Count;surface++)
        {
            if(surfaceBounds!=null&&surface<surfaceBounds.Count&&
               !RigPaintGeometry.BrushTouchesBounds(surfaceBounds[surface],transform,hit,radius))continue;
            var points=surfaces[surface].AsVector3Array();using var changes=new Settings();
            var blocks=surfaceBlocks!=null&&surface<surfaceBlocks.Count&&surfaceBlocks[surface].VariantType==Variant.Type.Array
                ?surfaceBlocks[surface].AsGodotArray<Aabb>():null;
            int[] welded=graph==null?Array.Empty<int>():graphSurfaces![surface].AsInt32Array();
            for(int vertex=0;vertex<points.Length;vertex++)
            {
                if(vertex%RigPaintGeometry.PaintBoundsBlockSize==0&&blocks!=null)
                {
                    int block=vertex/RigPaintGeometry.PaintBoundsBlockSize;
                    if(block<blocks.Count&&!RigPaintGeometry.BrushTouchesBounds(blocks[block],transform,hit,radius))
                    {vertex+=RigPaintGeometry.PaintBoundsBlockSize-1;continue;}
                }
                Vector3 position=transform*points[vertex];double distance=RigMath.PointDistance(position,hit);
                // Compare depth along the view ray, not distance from the
                // camera. The latter incorrectly rejects vertices near the
                // outside of a large brush on the same visible surface.
                double depth=((double)position.X-rayOrigin.X)*viewDirection.X+((double)position.Y-rayOrigin.Y)*viewDirection.Y+((double)position.Z-rayOrigin.Z)*viewDirection.Z;
                if(distance>radius||(!paintHidden&&depth>best+radius*.15)) continue;
                // Selection needs the vertex key up front; ordinary strokes
                // only need it if this vertex actually changes.
                string? key=selectedOnly?id+":"+surface+":"+vertex:null;
                if(selectedOnly&&!region.ContainsKey(key!)) continue;
                if(allIds[surface]==null){allIds[surface]=indices[surface].AsInt32Array();allWeights[surface]=weights[surface].AsFloat32Array();}
                if(RigBindingGeometry.VertexWeightError(allIds[surface],allWeights[surface],context.Count,context.Ids.Length,vertex)!=null)continue;
                using var old=ReadVertex(allIds[surface],allWeights[surface],context.Count,vertex,context.Ids.Length);
                double t=Math.Clamp(1-distance/radius,0,1),amount=strength*t*t*(3-2*t);
                if(effectiveMode=="Replace") {double current=old.TryGetValue(bone,out var found)?found.AsDouble():0;amount=current+(target-current)*amount;}
                using var sampledAverage=graph!=null?new Settings():null;
                var average=sampledAverage??emptyAverage;
                if(graph!=null)
                {
                    var neighbors = graphNeighbors![welded[vertex]].AsInt32Array();
                    // An isolated vertex has no meaningful smoothing target.
                    if (neighbors.Length == 0) continue;
                    int usableNeighbors=0;
                    foreach(int other in neighbors)
                    {
                        if(!averagedNeighbors.TryGetValue(other,out var neighborWeights))
                        {
                            var representative=representatives![other].AsVector2I();
                            int[] members=sharedVertices!=null&&sharedVertices.TryGetValue(other,out var packed)?packed.AsInt32Array():new[]{representative.X,representative.Y};
                            var sum=new Dictionary<int,double>();int validCopies=0;
                            for(int member=0;member+1<members.Length;member+=2)
                            {
                                int memberSurface=members[member],memberVertex=members[member+1];
                                if(memberSurface<0||memberSurface>=allIds.Length||
                                   RigBindingGeometry.VertexWeightError(allIds[memberSurface],allWeights[memberSurface],context.Count,context.Ids.Length,memberVertex)!=null)continue;
                                validCopies++;
                                using var neighbor=ReadVertex(allIds[memberSurface],allWeights[memberSurface],context.Count,memberVertex,context.Ids.Length);
                                foreach(var pair in neighbor)
                                {
                                    int channel=pair.Key.AsInt32();
                                    sum[channel]=sum.GetValueOrDefault(channel)+pair.Value.AsDouble();
                                }
                            }
                            neighborWeights=validCopies==0?null:sum;
                            if(neighborWeights!=null)foreach(int channel in neighborWeights.Keys.ToArray())neighborWeights[channel]/=validCopies;
                            averagedNeighbors[other]=neighborWeights;
                        }
                        if(neighborWeights==null)continue;
                        usableNeighbors++;
                        foreach(var pair in neighborWeights)
                            average[pair.Key]=(average.TryGetValue(pair.Key,out var previous)?previous.AsDouble():0)+pair.Value;
                    }
                    if(usableNeighbors==0)continue;
                    // Average before applying the painted vertex's locks. In
                    // particular, do not treat sums of locked neighbour weights
                    // as already-normalized fixed weights.
                    foreach (Variant channelKey in average.Keys.ToArray())
                        average[channelKey] = average[channelKey].AsDouble() / usableNeighbors;
                }
                using var next=Correct(context.At(surface, vertex),old.Duplicate(),bone,effectiveMode,amount,average);
                if(SameWeights(old,next)) continue;
                key??=id+":"+surface+":"+vertex;
                if(!before.ContainsKey(key)) before[key]=new Settings{["id"]=id,["surface"]=surface,["vertex"]=vertex,["values"]=old};
                changes[vertex]=next;after[key]=new Settings{["id"]=id,["surface"]=surface,["vertex"]=vertex,["values"]=next};touched[id]=true;
            }
            if(changes.Count>0)
            {
                handler.assign_vertices(binding,surface,changes);
                changed=true;
                // Keep the original snapshot for every surface in this dab.
                // Smoothing reads adjacent vertices across material seams;
                // replacing an earlier surface here made later surfaces use
                // already-smoothed weights, making the result depend on
                // surface order and creating visible seam discontinuities.
            }
        }
        return changed;
    }
    public Settings corrected(Resource binding, int surface, int vertex, int bone, string mode, double amount, Settings neighbors)
        => Correct(new BindingContext(binding).At(surface, vertex), binding.Call("vertex", surface, vertex).AsGodotDictionary(), bone, mode, amount, neighbors);
    private static Settings Correct(BindingContext context, Settings values, int bone, string mode, double amount, Settings neighbors)
    {
        string[] ids = context.Ids;
        if (bone < 0 || bone >= ids.Length || context.IsLocked(ids[bone])) return values;
        double old = values.TryGetValue(bone, out var current) ? current.AsDouble() : 0, next = old;
        switch (mode)
        {
            case "Add": next = Math.Min(1, old + amount); break;
            case "Subtract": next = Math.Max(0, old - amount); break;
            case "Replace": next = Math.Clamp(amount, 0, 1); break;
            // The clear brush must respect strength and radial falloff. The
            // explicit Clear influence command passes 1 and still clears the
            // channel completely.
            case "Clear": next = old * (1 - Math.Clamp(amount, 0, 1)); break;
            case "Smooth":
                var blended = values.Duplicate();
                // Include channels that exist only on this vertex as well as
                // channels present on its neighbours. Otherwise smoothing can
                // add neighbouring influences but never fade an isolated one.
                var channels = new HashSet<int>();
                foreach (var pair in values) channels.Add(pair.Key.AsInt32());
                foreach (var pair in neighbors) channels.Add(pair.Key.AsInt32());
                foreach (int index in channels)
                {
                    if ((uint)index >= (uint)ids.Length || context.IsLocked(ids[index])) continue;
                    double original = values.TryGetValue(index, out var found) ? found.AsDouble() : 0;
                    double target = neighbors.TryGetValue(index, out var neighbor) ? neighbor.AsDouble() : 0;
                    blended[index] = original + (target - original) * amount;
                }
                return Normalize(context, blended, bone, 0);
        }
        double fixedTotal = 0, remainder = 0;
        foreach (var pair in values)
        {
            int index = pair.Key.AsInt32(); if (index == bone) continue;
            if (context.IsLocked(ids[index])) fixedTotal += pair.Value.AsDouble(); else remainder += pair.Value.AsDouble();
        }
        next = Math.Min(next, 1 - fixedTotal); values[bone] = next;
        foreach (Variant key in values.Keys.ToArray())
        {
            int index = key.AsInt32(); if (index == bone || context.IsLocked(ids[index])) continue;
            values[key] = remainder > 0 ? values[key].AsDouble() / remainder * Math.Max(0, 1 - fixedTotal - next) : 0;
        }
        // Any positive remainder already received the available budget above,
        // even if its original weight was tiny. Adding a fallback in that
        // case introduces a new influence and changes the requested weight.
        if (remainder <= 0 && fixedTotal + next < .99999)
            for (int index = 0; index < ids.Length; index++) if (index != bone && !context.IsLocked(ids[index])) { values[index] = 1 - fixedTotal - next; break; }
        return Normalize(context, values, bone, 0);
    }
    private static Dictionary<int, double> NormalizeInto(Dictionary<int, double> scores, int influences,
        Dictionary<int, double> result)
    {
        result.Clear();
        influences = Math.Clamp(influences, 1, 8);
        Span<int> bestBones = stackalloc int[8];
        Span<double> bestWeights = stackalloc double[8];
        int bestCount = 0;
        foreach (var pair in scores)
        {
            if (!double.IsFinite(pair.Value) || pair.Value <= 0) continue;
            int insertion = 0;
            while (insertion < bestCount && bestWeights[insertion] >= pair.Value) insertion++;
            if (insertion >= influences) continue;
            int last = Math.Min(bestCount, influences - 1);
            for (int index = last; index > insertion; index--)
            {
                bestBones[index] = bestBones[index - 1];
                bestWeights[index] = bestWeights[index - 1];
            }
            bestBones[insertion] = pair.Key;
            bestWeights[insertion] = pair.Value;
            bestCount = Math.Min(bestCount + 1, influences);
        }
        if(bestCount==0) { result[0] = 1; return result; }
        double sum = 0;
        for (int index = 0; index < bestCount; index++) sum += bestWeights[index]/bestWeights[0];
        for (int index = 0; index < bestCount; index++) result[bestBones[index]] = (bestWeights[index]/bestWeights[0]) / sum;
        return result;
    }
    private static void WritePacked(Dictionary<int, double> source, int[] bones, double[] weights,
        int offset, int influences)
    {
        Array.Fill(bones, -1, offset, influences);
        Array.Clear(weights, offset, influences);
        foreach (var pair in source)
        {
            int slot = 0;
            while (slot < influences && bones[offset + slot] >= 0) slot++;
            if (slot >= influences) break;
            bones[offset + slot] = pair.Key;
            weights[offset + slot] = pair.Value;
        }
    }
    internal static Settings ReadVertex(int[] ids, float[] weights, int count, int vertex, int boneLimit = int.MaxValue)
    {
        var result = new Settings();
        if (count is not (4 or 8) || vertex < 0 || ids.Length != weights.Length) return result;
        long start = (long)vertex * count;
        if (start < 0 || start + count > ids.Length) return result;
        for (int k = 0; k < count; k++)
        {
            int offset = (int)start + k;
            int bone = ids[offset]; float weight = weights[offset];
            if (bone < 0 || bone >= boneLimit || !float.IsFinite(weight) || weight <= 0) continue;
            result[bone] = (result.TryGetValue(bone, out var previous) ? previous.AsDouble() : 0) + weight;
        }
        return result;
    }
    public Settings prepare_cleanup(Resource armature, Godot.Collections.Array targets, int selectedBone, int axis, double offset, string kind)
        => PrepareCleanup(armature, targets, selectedBone, axis, offset, kind, null);

    internal Settings PrepareCleanup(Resource armature, Godot.Collections.Array targets, int selectedBone, int axis,
        double offset, string kind, Settings? region, double minimumWeight = 0, int maximumInfluences = 8,
        Godot.Collections.Array? mirrorSources = null)
    {
        minimumWeight = double.IsFinite(minimumWeight) ? Math.Clamp(minimumWeight, 0, .25) : .01;
        maximumInfluences = Math.Clamp(maximumInfluences, 1, 8);
        var before = new Settings(); var after = new Settings(); var bones = armature.Get("bones").AsGodotArray();
        int skipped = 0, lockedLimitSkipped = 0;
        Settings Result() => new() { ["before"] = before, ["after"] = after, ["skipped"] = skipped,
            ["locked_limit_skipped"] = lockedLimitSkipped };
        if (bones.Count == 0 || ((kind == "Mirror weights" || kind == "Clear influence") &&
            (selectedBone < 0 || selectedBone >= bones.Count))) return Result();
        if (kind == "Mirror weights" && ((uint)axis >= 3 || !double.IsFinite(offset))) return Result();
        var snapshots = new List<(Resource item, BindingContext context, Transform3D transform, List<(Vector3[] points, int[] ids, float[] weights)> surfaces, bool writable)>();
        var targetIds = new HashSet<ulong>();
        foreach (Variant target in targets) if (target.As<Resource>() is Resource item) targetIds.Add(item.GetInstanceId());
        Aabb mirroredTargetBounds = default;
        bool hasTargetBounds = false, targetBoundsComplete = true;
        float mirrorBoundsPadding = 0;
        if (kind == "Mirror weights") foreach (Variant target in targets)
        {
            if (target.As<Resource>() is not Resource item || item.Get("skeleton_id").AsString() != armature.Get("id").AsString() ||
                item.Get("binding").As<Resource>() is not Resource binding || binding.Get("source_mesh").As<Mesh>() is not Mesh source) continue;
            var transform=binding.Get("mesh_to_rig").AsTransform3D();
            if(!transform.IsFinite()){targetBoundsComplete=false;continue;}
            var bounds=transform*source.GetAabb();
            if(!bounds.Position.IsFinite()||!bounds.Size.IsFinite()||!bounds.End.IsFinite()){targetBoundsComplete=false;continue;}
            Vector3 position=bounds.Position;
            position[axis]=(float)(2*offset-bounds.End[axis]);
            if(!position.IsFinite()){targetBoundsComplete=false;continue;}
            bounds=new Aabb(position,bounds.Size);
            mirroredTargetBounds=hasTargetBounds?mirroredTargetBounds.Merge(bounds):bounds;
            hasTargetBounds=true;
        }
        if(hasTargetBounds&&targetBoundsComplete)
        {
            double magnitude=Math.Max(PointDistance(Vector3.Zero,mirroredTargetBounds.Position),PointDistance(Vector3.Zero,mirroredTargetBounds.End));
            double padding=Math.Max(1e-45,Math.Max(PointDistance(Vector3.Zero,mirroredTargetBounds.Size)*.001,magnitude*1e-6));
            if(!double.IsFinite(padding)||padding>float.MaxValue)hasTargetBounds=false;
            else
            {
                mirrorBoundsPadding=(float)padding;
                var expanded=mirroredTargetBounds.Grow(mirrorBoundsPadding);
                if(!expanded.Position.IsFinite()||!expanded.Size.IsFinite()||!expanded.End.IsFinite())hasTargetBounds=false;
                else mirroredTargetBounds=expanded;
            }
        }
        else if(!targetBoundsComplete)hasTargetBounds=false;
        var candidates = new List<Resource>();
        var seen = new HashSet<ulong>();
        void AddCandidates(Godot.Collections.Array values)
        {
            foreach (Variant value in values)
                if (value.As<Resource>() is Resource item && seen.Add(item.GetInstanceId())) candidates.Add(item);
        }
        AddCandidates(targets);
        if (kind == "Mirror weights" && mirrorSources != null) AddCandidates(mirrorSources);
        foreach (Resource item in candidates)
        {
            bool writable=targetIds.Contains(item.GetInstanceId());
            if (item.Get("skeleton_id").AsString() != armature.Get("id").AsString()) continue;
            var binding = item.Get("binding").As<Resource>();
            if (binding == null || binding.Get("rigid_bone_id").AsString().Length > 0) continue;
            var context = new BindingContext(binding); var source = binding.Get("source_mesh").As<Mesh>(); var indices = binding.Get("indices").AsGodotArray(); var weights = binding.Get("weights").AsGodotArray();
            if (source == null || indices.Count != source.GetSurfaceCount() || weights.Count != indices.Count ||
                context.Count is not (4 or 8)) { if(writable)skipped++; continue; }
            if (!writable && hasTargetBounds)
            {
                var transform=binding.Get("mesh_to_rig").AsTransform3D();
                if(transform.IsFinite())
                {
                    var bounds=transform*source.GetAabb();
                    if(bounds.Position.IsFinite()&&bounds.Size.IsFinite()&&bounds.End.IsFinite())
                    {
                        var expanded=bounds.Grow(mirrorBoundsPadding);
                        if(expanded.Position.IsFinite()&&expanded.Size.IsFinite()&&expanded.End.IsFinite()&&
                            !expanded.Intersects(mirroredTargetBounds))continue;
                    }
                }
            }
            var surfaces = new List<(Vector3[], int[], float[])>();
            for (int surface = 0; surface < indices.Count; surface++)
            {
                using var surfaceArrays=source.SurfaceGetArrays(surface);
                surfaces.Add((surfaceArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array(), indices[surface].AsInt32Array(), weights[surface].AsFloat32Array()));
            }
            snapshots.Add((item, context, binding.Get("mesh_to_rig").AsTransform3D(), surfaces, writable));
        }
        var mirrorSamples = new List<(Vector3 point, int snapshot, int surface, int vertex)>();
        var mirrorLookup = new Dictionary<Vector3I, List<int>>();
        Vector3 mirrorOrigin = Vector3.Zero; double mirrorCell = 1e-7; double mirrorTolerance = 1e-7; double mirrorToleranceSquared = 1e-14;
        Dictionary<string, string> mirrorIds = new(StringComparer.Ordinal); double side = -1;
        if (kind == "Mirror weights")
        {
            using var math = new RigMath(); var rest = math.globals(bones, false); side = Math.Sign(rest[selectedBone].Origin[axis] - offset);
            if (side == 0) side = Math.Sign(math.tail(bones[selectedBone].AsGodotDictionary(), rest[selectedBone])[axis] - offset); if (side == 0) side = -1;
            foreach (Variant value in bones) { var bone = value.AsGodotDictionary(); string id = bone["id"].AsString(), mirrored = bone["mirror_id"].AsString(); mirrorIds[id] = mirrored.Length > 0 ? mirrored : id; }
            bool hasPoint = false; double coordinateMagnitude = 0;
            double minX=double.PositiveInfinity,minY=double.PositiveInfinity,minZ=double.PositiveInfinity;
            double maxX=double.NegativeInfinity,maxY=double.NegativeInfinity,maxZ=double.NegativeInfinity;
            for (int snapshotIndex = 0; snapshotIndex < snapshots.Count; snapshotIndex++)
                for (int surfaceIndex = 0; surfaceIndex < snapshots[snapshotIndex].surfaces.Count; surfaceIndex++)
                    foreach (Vector3 local in snapshots[snapshotIndex].surfaces[surfaceIndex].points)
                    {
                        Vector3 world = snapshots[snapshotIndex].transform * local;
                        if (!world.IsFinite()) continue;
                        minX=Math.Min(minX,world.X);minY=Math.Min(minY,world.Y);minZ=Math.Min(minZ,world.Z);
                        maxX=Math.Max(maxX,world.X);maxY=Math.Max(maxY,world.Y);maxZ=Math.Max(maxZ,world.Z);
                        coordinateMagnitude = Math.Max(coordinateMagnitude, Math.Max(Math.Abs(world.X), Math.Max(Math.Abs(world.Y), Math.Abs(world.Z))));
                        hasPoint = true;
                    }
            if (hasPoint)
            {
                mirrorOrigin = new Vector3((float)minX,(float)minY,(float)minZ);
                // Scale the bin to the model while allowing for float ULP error
                // at large world coordinates. Form the extent in double:
                // subtracting finite opposite-sign floats can overflow an Aabb.
                double extentX=maxX-minX,extentY=maxY-minY,extentZ=maxZ-minZ;
                double diagonal=Math.Sqrt(extentX*extentX+extentY*extentY+extentZ*extentZ);
                mirrorCell = Math.Max(1e-45, Math.Max(diagonal * 1e-4, coordinateMagnitude * 1.2e-7));
                mirrorTolerance = mirrorCell * .87;
                mirrorToleranceSquared = mirrorTolerance * mirrorTolerance;
            }
            Vector3I Cell(Vector3 point) => new(
                (int)Math.Floor(((double)point.X - mirrorOrigin.X) / mirrorCell),
                (int)Math.Floor(((double)point.Y - mirrorOrigin.Y) / mirrorCell),
                (int)Math.Floor(((double)point.Z - mirrorOrigin.Z) / mirrorCell));
            for (int snapshotIndex = 0; snapshotIndex < snapshots.Count; snapshotIndex++)
                for (int surfaceIndex = 0; surfaceIndex < snapshots[snapshotIndex].surfaces.Count; surfaceIndex++)
                {
                    var points = snapshots[snapshotIndex].surfaces[surfaceIndex].points;
                    for (int vertex = 0; vertex < points.Length; vertex++)
                    {
                        Vector3 world = snapshots[snapshotIndex].transform * points[vertex];
                        if (!world.IsFinite()) continue;
                        int sampleIndex = mirrorSamples.Count;
                        mirrorSamples.Add((world, snapshotIndex, surfaceIndex, vertex));
                        Vector3I cell = Cell(mirrorSamples[sampleIndex].point);
                        if (!mirrorLookup.TryGetValue(cell, out var bucket)) mirrorLookup[cell] = bucket = new List<int>();
                        bucket.Add(sampleIndex);
                    }
                }
        }
        bool TryMirrorWeights(Vector3 point, int preferredSnapshot, int preferredSurface, out Dictionary<string, double> values)
        {
            values = null!;
            double nx=((double)point.X-mirrorOrigin.X)/mirrorCell,ny=((double)point.Y-mirrorOrigin.Y)/mirrorCell,nz=((double)point.Z-mirrorOrigin.Z)/mirrorCell;
            if (!double.IsFinite(nx)||!double.IsFinite(ny)||!double.IsFinite(nz)||Math.Abs(nx)>int.MaxValue-2||
                Math.Abs(ny)>int.MaxValue-2||Math.Abs(nz)>int.MaxValue-2) return false;
            Vector3I center = new((int)Math.Floor(nx),(int)Math.Floor(ny),(int)Math.Floor(nz));
            int nearest = -1, nearestRank = int.MaxValue;
            double nearestDistance = mirrorToleranceSquared;
            for (int z = -1; z <= 1; z++) for (int y = -1; y <= 1; y++) for (int x = -1; x <= 1; x++)
            {
                var cell = new Vector3I(center.X + x, center.Y + y, center.Z + z);
                if (!mirrorLookup.TryGetValue(cell, out var bucket)) continue;
                foreach (int candidate in bucket)
                {
                    double distance = SegmentDistanceSquared(point,mirrorSamples[candidate].point,mirrorSamples[candidate].point);
                    var candidateSample=mirrorSamples[candidate];
                    int rank=candidateSample.snapshot==preferredSnapshot
                        ? (candidateSample.surface==preferredSurface?0:1) : 2;
                    if(distance>=mirrorToleranceSquared||rank>nearestRank||(rank==nearestRank&&distance>=nearestDistance))continue;
                    var candidateSnapshot=snapshots[candidateSample.snapshot];
                    var candidateSurface=candidateSnapshot.surfaces[candidateSample.surface];
                    if (RigBindingGeometry.VertexWeightError(candidateSurface.ids,candidateSurface.weights,
                            candidateSnapshot.context.Count,candidateSnapshot.context.Ids.Length,candidateSample.vertex)!=null) continue;
                    nearest=candidate;nearestRank=rank;nearestDistance=distance;
                }
            }
            if (nearest < 0) return false;
            values = new Dictionary<string, double>(StringComparer.Ordinal);
            var sample = mirrorSamples[nearest]; var snapshot = snapshots[sample.snapshot]; var surface = snapshot.surfaces[sample.surface];
            if (RigBindingGeometry.VertexWeightError(surface.ids, surface.weights, snapshot.context.Count,
                    snapshot.context.Ids.Length, sample.vertex) != null) return false;
                    var weights = ReadVertex(surface.ids, surface.weights, snapshot.context.Count, sample.vertex, snapshot.context.Ids.Length);
            foreach (var pair in weights)
            {
                int bone = pair.Key.AsInt32();
                if ((uint)bone >= (uint)snapshot.context.Ids.Length || !double.IsFinite(pair.Value.AsDouble())) continue;
                string id = snapshot.context.Ids[bone];
                string mapped=mirrorIds.GetValueOrDefault(id,id);
                values[mapped]=values.GetValueOrDefault(mapped)+pair.Value.AsDouble();
            }
            return true;
        }
        string selectedId = selectedBone >= 0 && selectedBone < bones.Count
            ? bones[selectedBone].AsGodotDictionary()["id"].AsString() : "";
        var emptyNeighbors = new Settings();
        var restById = new Dictionary<string, (Vector3 head, Vector3 tail)>(StringComparer.Ordinal);
        if (kind == "Fix Weights")
        {
            using var rigMath = new RigMath();
            var restTransforms = rigMath.globals(bones, false);
            for (int i = 0; i < bones.Count && i < restTransforms.Count; i++)
            {
                var bone = bones[i].AsGodotDictionary();
                string boneId = bone.GetValueOrDefault("id", "").AsString();
                var metadata = bone.GetValueOrDefault("metadata", new Settings()).AsGodotDictionary();
                if (boneId.Length == 0 || !metadata.GetValueOrDefault("deform", true).AsBool()) continue;
                Vector3 head = restTransforms[i].Origin, tail = rigMath.tail(bone, restTransforms[i]);
                if (head.IsFinite() && tail.IsFinite()) restById[boneId] = (head, tail);
            }
        }
        for (int snapshotIndex = 0; snapshotIndex < snapshots.Count; snapshotIndex++)
        {
            var snapshot = snapshots[snapshotIndex];
            if (!snapshot.writable) continue;
            string id = snapshot.item.Get("id").AsString();
            int selected = System.Array.IndexOf(snapshot.context.Ids, selectedId);
            for (int surfaceIndex = 0; surfaceIndex < snapshot.surfaces.Count; surfaceIndex++)
            {
                var surface = snapshot.surfaces[surfaceIndex];
                for (int vertex = 0; vertex < surface.points.Length; vertex++)
                {
                    if (region != null && !region.ContainsKey($"{id}:{surfaceIndex}:{vertex}")) continue;
                    var context = snapshot.context.At(surfaceIndex, vertex);
                    // A sparse patch cannot restore missing influence slots on
                    // undo. Leave structurally truncated surfaces untouched;
                    // validation can direct the user to rebind them instead.
                    long end = ((long)vertex + 1) * context.Count;
                    if (context.Count <= 0 || surface.ids.Length != surface.weights.Length ||
                        end > surface.ids.Length) { skipped++; continue; }
                    bool malformed = RigBindingGeometry.VertexWeightError(surface.ids, surface.weights, context.Count, context.Ids.Length, vertex) != null;
                    if (malformed && kind != "Fix Weights") continue;
                    var old = ReadVertex(surface.ids, surface.weights, context.Count, vertex, context.Ids.Length);
                    if (kind == "Remove tiny influences")
                    {
                        int unlockedCount = 0;
                        bool hasTiny = false, hasUsable = false;
                        foreach (var pair in old)
                        {
                            if ((uint)pair.Key.AsInt32() >= (uint)context.Ids.Length ||
                                context.IsLocked(context.Ids[pair.Key.AsInt32()])) continue;
                            unlockedCount++;
                            if (pair.Value.AsDouble() <= minimumWeight) hasTiny = true;
                            else hasUsable = true;
                        }
                        int lockedCount = old.Count - unlockedCount;
                        if ((!hasTiny && old.Count <= maximumInfluences) || !hasUsable ||
                            lockedCount >= maximumInfluences) continue;
                    }
                    else if (kind == "Limit influences")
                    {
                        int lockedCount = old.Count(pair => context.IsLocked(context.Ids[pair.Key.AsInt32()]));
                        if (lockedCount > maximumInfluences)
                        {
                            skipped++;
                            lockedLimitSkipped++;
                            continue;
                        }
                        if (old.Count <= maximumInfluences) continue;
                    }
                    double cutoff = kind == "Fix Weights" ? .00001 : kind == "Remove tiny influences" ? minimumWeight : 0;
                    int fallback = selected >= 0 ? selected : 0;
                    bool hasFiniteInfluence = false;
                    if (kind == "Fix Weights")
                    {
                        foreach (var pair in old)
                        {
                            int candidate = pair.Key.AsInt32();
                            if ((uint)candidate < (uint)context.Ids.Length &&
                                double.IsFinite(pair.Value.AsDouble()) && pair.Value.AsDouble() > 0)
                            {
                                hasFiniteInfluence = true;
                                break;
                            }
                        }
                    }
                    if (kind == "Fix Weights" && !hasFiniteInfluence)
                    {
                        // Repair an unweighted vertex using its closest deform
                        // bone, not an arbitrary first bone in the binding.
                        Vector3 point = snapshot.transform * surface.points[vertex];
                        double nearest = double.PositiveInfinity;
                        fallback = -1;
                        if (point.IsFinite()) for (int candidate = 0; candidate < context.Ids.Length; candidate++)
                        {
                            string boneId = context.Ids[candidate];
                            if (context.IsLocked(boneId) || !restById.TryGetValue(boneId, out var segment)) continue;
                            double distance = SegmentDistanceSquared(point,segment.head,segment.tail);
                            if (distance < nearest) { nearest = distance; fallback = candidate; }
                        }
                        // Do not silently attach to a non-deforming or locked
                        // bone when this binding has no eligible candidate.
                        if (fallback < 0) { skipped++; continue; }
                    }
                    Settings next;
                    if (kind == "Clear influence") next = Correct(context, old.Duplicate(), selected, "Clear", 1, emptyNeighbors);
                    else if (kind == "Mirror weights")
                    {
                        Vector3 point = snapshot.transform * surface.points[vertex]; if ((point[axis] - offset) * side >= -mirrorTolerance) continue;
                        point[axis] = (float)(2 * offset - point[axis]); if (!TryMirrorWeights(point, snapshotIndex, surfaceIndex, out var mirrored)) continue;
                        using var values = new Settings();
                        bool missingInfluence = false;
                        foreach (var pair in mirrored)
                        {
                            int bone = System.Array.IndexOf(snapshot.context.Ids, pair.Key);
                            if (bone < 0 && pair.Value > .000001) { missingInfluence = true; break; }
                            if (bone >= 0 && !context.IsLocked(context.Ids[bone]))
                                values[bone] = pair.Value;
                        }
                        if (missingInfluence) { skipped++; continue; }
                        foreach (var pair in old) if (context.IsLocked(context.Ids[pair.Key.AsInt32()])) values[pair.Key] = pair.Value;
                        next = Normalize(context, values, 0, 0);
                    }
                    else next = Normalize(context, old, fallback, cutoff, maximumInfluences);
                    bool same = !malformed && old.Count == next.Count && old.All(pair => next.TryGetValue(pair.Key, out var value) && pair.Value.Equals(value)); if (same) continue;
                    string key = id + ":" + surfaceIndex + ":" + vertex;
                    var previous = malformed ? new Settings
                    {
                        ["raw_indices"] = surface.ids.AsSpan(vertex * context.Count, context.Count).ToArray(),
                        ["raw_weights"] = surface.weights.AsSpan(vertex * context.Count, context.Count).ToArray()
                    } : old;
                    before[key] = new Settings { ["id"] = id, ["surface"] = surfaceIndex, ["vertex"] = vertex, ["values"] = previous };
                    after[key] = new Settings { ["id"] = id, ["surface"] = surfaceIndex, ["vertex"] = vertex, ["values"] = next };
                }
            }
        }
        return Result();
    }

    public Resource? compute(Mesh source, Godot.Collections.Array bones, Transform3D transform, string method, int count, int iterations, RefCounted? cancellation)
    {
        LastError="";
        if (source == null || !RigBindingGeometry.ValidTransform(transform))
        {LastError="The mesh or its mesh-to-rig transform is invalid.";return null;}
        long sourceVertices = 0;
        for (int surface = 0; surface < source.GetSurfaceCount(); surface++)
        {
            if (RigBindingGeometry.SurfacePrimitive(source,surface) != Mesh.PrimitiveType.Triangles)
            {LastError=$"Surface {surface} is not triangular. Use rigid binding for lines or points.";return null;}
            long surfaceVertices;
            if(source is ArrayMesh arrays)surfaceVertices=arrays.SurfaceGetArrayLen(surface);
            else
            {
                using var surfaceArrays=source.SurfaceGetArrays(surface);
                surfaceVertices=surfaceArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array().LongLength;
            }
            sourceVertices += surfaceVertices;
            if (sourceVertices > MaxVertices || sourceVertices * bones.Count > MaxPairs)
            {LastError="The selection exceeds the weighting limit. Bind smaller meshes or use fewer bones.";return null;}
        }
        if(bones.Count==0){LastError="Create at least one deforming bone before binding.";return null;}
        if(RigBindingGeometry.ArmatureError(bones) is { } armatureError)
        {LastError=armatureError;return null;}
        int influences = count == 8 ? 8 : 4;
        var boneData = bones.Select(value => value.AsGodotDictionary()).ToArray();
        string[] boneIds=boneData.Select(bone => Value(bone, "id", "").AsString()).ToArray();
        if(boneIds.Any(string.IsNullOrEmpty)||boneIds.Distinct(StringComparer.Ordinal).Count()!=boneIds.Length)
        {LastError="The armature has empty or duplicate bone identities.";return null;}
        bool[] deform = boneData.Select(bone => Value(Value(bone, "metadata", new Settings()).AsGodotDictionary(), "deform", true).AsBool()).ToArray();
        if (!deform.Any(value => value))
        {LastError="No deforming bones are enabled. Enable deformation on at least one bone.";return null;}
        using var shape = _geometry.geometry(source, transform, cancellation);
        if (Cancelled(cancellation)) return null;
        if (!shape.GetValueOrDefault("valid", false).AsBool())
        {LastError=shape.GetValueOrDefault("error","The mesh could not be prepared for weighting.").AsString();return null;}
        Vector3[] points = shape["points"].AsVector3Array();
        var mappings = shape["surfaces"].AsGodotArray(); var adjacent = shape["neighbors"].AsGodotArray().Select(value => value.AsInt32Array()).ToArray();
        int[] islands = shape["islands"].AsInt32Array(); int groupCount = shape["groups"].AsGodotArray().Count; double edge = shape["edge"].AsDouble();
        double distanceEpsilon=double.IsFinite(edge)?Math.Max(1e-30,Math.Abs(edge)*1e-4):1e-30;
        using var rigMath=new RigMath();
        var rest=rigMath.globals(bones,false).ToArray();
        var lengths = new double[bones.Count];
        var radii = new double[bones.Count];
        for (int bone = 0; bone < bones.Count; bone++)
        {
            double rawLength = Value(boneData[bone], "length", .25).AsDouble();
            lengths[bone] = double.IsFinite(rawLength) && rawLength > 0 ? Math.Max(distanceEpsilon, rawLength) : Math.Max(distanceEpsilon, edge);
            double rawRadius = Value(boneData[bone], "radius", .25).AsDouble();
            radii[bone] = double.IsFinite(rawRadius) && rawRadius > 0
                ? Math.Max(distanceEpsilon, rawRadius)
                : Math.Max(distanceEpsilon, lengths[bone] * .3);
        }
        Vector3[] tails = rest.Select((pose, index) => pose * new Vector3(0, (float)lengths[index], 0)).ToArray();
        var distances = new double[checked(points.Length * bones.Count)];
        var islandDistance = new double[checked(groupCount * bones.Count)];
        Array.Fill(distances, double.PositiveInfinity);
        Array.Fill(islandDistance, double.PositiveInfinity);
        for (int vertex = 0; vertex < points.Length; vertex++)
        {
            if (vertex % 256 == 0 && Cancelled(cancellation)) return null;
            int distanceOffset = vertex * bones.Count;
            int islandOffset = islands[vertex] * bones.Count;
            for (int bone = 0; bone < bones.Count; bone++)
            {
                if (!deform[bone]) continue;
                double distance = Math.Sqrt(SegmentDistanceSquared(points[vertex],rest[bone].Origin,tails[bone]));
                distances[distanceOffset + bone] = distance;
                islandDistance[islandOffset + bone] = Math.Min(islandDistance[islandOffset + bone], distance);
            }
        }
        var closestIsland = new double[bones.Count]; System.Array.Fill(closestIsland, double.PositiveInfinity);
        for (int island = 0; island < groupCount; island++)
        {
            if ((island & 1023) == 0 && Cancelled(cancellation)) return null;
            for (int bone = 0; bone < bones.Count; bone++)
                closestIsland[bone] = Math.Min(closestIsland[bone], islandDistance[island * bones.Count + bone]);
        }
        bool heat = method == "Heat diffusion";
        bool geodesic = method == "Geodesic" || heat;
        bool NaturallySupported(int island, int bone) =>
            islandDistance[island * bones.Count + bone] <= closestIsland[bone] + Math.Max(distanceEpsilon, Math.Min(edge * .1, radii[bone] * .1));
        // A disconnected detail can be farther from every bone than another
        // island (for example, separate teeth in a head mesh). Such an island
        // still needs a local influence. Seed its nearest deform bone instead
        // of failing the whole bind; islands already supported by a bone
        // retain the existing separation rules.
        var fallbackBone = new int[groupCount];
        var fallbackDistance = new double[groupCount];
        Array.Fill(fallbackBone, -1);
        Array.Fill(fallbackDistance, double.PositiveInfinity);
        for (int island = 0; island < groupCount; island++)
        {
            if ((island & 1023) == 0 && Cancelled(cancellation)) return null;
            bool supported=false; int nearest=-1; double nearestDistance=double.PositiveInfinity;
            for (int bone=0;bone<bones.Count;bone++)
            {
                if(!deform[bone])continue;
                if(NaturallySupported(island,bone))supported=true;
                double distance=islandDistance[island * bones.Count + bone];
                if(double.IsFinite(distance)&&distance<nearestDistance){nearestDistance=distance;nearest=bone;}
            }
            if(!supported){fallbackBone[island]=nearest;fallbackDistance[island]=nearestDistance;}
        }
        bool IsSupportedIsland(int island, int bone) =>
            NaturallySupported(island,bone) || fallbackBone[island]>=0 &&
            (fallbackBone[island]==bone || islandDistance[island * bones.Count + bone]<=fallbackDistance[island]+Math.Max(edge*2,radii[bone]));
        if (geodesic && !TraceSurfaceDistances(points, adjacent, islands, rest, tails, deform, edge, distances,
            IsSupportedIsland, cancellation))
            return null;

        var weightBones = new int[checked(points.Length * influences)];
        var weightValues = new double[weightBones.Length];
        Array.Fill(weightBones, -1);
        var topBones=new int[influences];var topScores=new double[influences];
        // Reuse the temporary score map for each vertex. Allocating one here
        // per vertex creates a large stream of short-lived dictionaries on
        // dense meshes; only the normalized maps need to survive the pass.
        var scores = new Dictionary<int, double>(influences);
        var normalized = new Dictionary<int, double>(influences);
        for (int vertex = 0; vertex < points.Length; vertex++)
        {
            if (vertex % 256 == 0 && Cancelled(cancellation)) return null;
            double peak = 0, nearest = double.PositiveInfinity;int fallback = -1, topCount = 0;
            for (int bone = 0; bone < bones.Count; bone++)
            {
                if (!deform[bone]) continue;
                double distance = distances[vertex * bones.Count + bone], radius = radii[bone];
                if ((method == "Smooth" || geodesic) && groupCount > 1 && !IsSupportedIsland(islands[vertex], bone)) continue;
                double candidateDistance=distance;
                if(geodesic&&!double.IsFinite(candidateDistance))candidateDistance=Math.Sqrt(SegmentDistanceSquared(points[vertex],rest[bone].Origin,tails[bone]));
                if(double.IsFinite(candidateDistance)&&candidateDistance<nearest){nearest=candidateDistance;fallback=bone;}
                double score;
                if(method=="Envelope")
                {
                    double ratio=distance/radius;
                    score=Math.Exp(-2*ratio*ratio);
                }
                else
                {
                    double scaled=distance+Math.Max(distanceEpsilon,edge*.5);
                    score=1/(scaled*scaled*scaled);
                }
                if(!double.IsFinite(score)||score<0)continue;peak = Math.Max(peak, score);
                int insert=0;while(insert<topCount&&score<=topScores[insert])insert++;if(insert>=influences)continue;
                int nextCount=Math.Min(influences,topCount+1);for(int index=nextCount-1;index>insert;index--){topScores[index]=topScores[index-1];topBones[index]=topBones[index-1];}topScores[insert]=score;topBones[insert]=bone;topCount=nextCount;
            }
            // Scores are divided by the peak below, so their absolute size
            // is irrelevant. A fixed cutoff made large-scale rigs collapse
            // to a single fallback bone even when several finite influences
            // had meaningful relative weights.
            if (peak <= 0||topCount==0)
            {
                // No finite deform-bone distance means the mesh or rig data
                // cannot be bound safely.
                if (fallback < 0){LastError="A mesh vertex has no finite supported deform-bone influence.";return null;}
                topCount=1;topBones[0]=fallback;topScores[0]=1;peak=1;
            }
            scores.Clear();for(int index=0;index<topCount;index++)scores[topBones[index]]=topScores[index]/peak;
            NormalizeInto(scores, influences, normalized);
            WritePacked(normalized, weightBones, weightValues, vertex * influences, influences);
        }
        if (heat)
        {
            var diffused = Diffuse(weightBones, weightValues, distances, bones.Count, points, adjacent, edge,
                influences, iterations, cancellation);
            if (diffused == null) return null;
            weightBones = diffused.Value.Bones;
            weightValues = diffused.Value.Weights;
        }
        else if ((method == "Smooth" || geodesic) && iterations > 0)
        {
            // Keep the original per-vertex weights as a compact fixed-width
            // snapshot. Cloning every sparse dictionary here multiplied the
            // object count for large meshes during smoothing.
            var anchorBones = (int[])weightBones.Clone();
            var anchorValues = (double[])weightValues.Clone();
            var nextBones = new int[weightBones.Length]; Array.Fill(nextBones, -1);
            var nextValues = new double[weightValues.Length];
            var sum = new Dictionary<int, double>(influences * 2);
            var neighborSum = new Dictionary<int, double>(influences * 2);
            for (int step = 0; step < Math.Clamp(iterations, 0, geodesic ? 4 : 24); step++)
            {
                if (Cancelled(cancellation)) return null;
                for (int vertex = 0; vertex < points.Length; vertex++)
                {
                    if ((vertex & 1023) == 0 && Cancelled(cancellation)) return null;
                    sum.Clear();
                    int anchorOffset = vertex * influences;
                    for (int slot = 0; slot < influences; slot++)
                    {
                        int bone = anchorBones[anchorOffset + slot];
                        if (bone >= 0) sum[bone] = anchorValues[anchorOffset + slot] * .35;
                    }

                    // Weight neighbors by edge length instead of giving every
                    // edge the same vote. Uniform averaging makes dense areas
                    // behave differently from sparse areas and can pull a
                    // narrow influence boundary across several tiny triangles
                    // in one iteration. The bounded inverse-length conductance
                    // keeps the solve stable for very short or long edges.
                    double conductanceTotal = 0;neighborSum.Clear(); int neighborCount=0;
                    foreach (int other in adjacent[vertex])
                    {
                        if ((++neighborCount & 1023) == 0 && Cancelled(cancellation)) return null;
                        double length = PointDistance(points[vertex],points[other]);
                        double conductance = 1.0 / Math.Clamp(length / Math.Max(edge, distanceEpsilon), .25, 4.0);
                        conductanceTotal += conductance;
                        int neighborOffset = other * influences;
                        for (int slot = 0; slot < influences; slot++)
                        {
                            int bone = weightBones[neighborOffset + slot];
                            if (bone >= 0)
                                neighborSum[bone] = neighborSum.GetValueOrDefault(bone) + weightValues[neighborOffset + slot] * conductance;
                        }
                    }
                    if (conductanceTotal > 0)
                    {
                        double neighborScale = .65 / conductanceTotal;
                        foreach(var pair in neighborSum)
                            sum[pair.Key]=sum.GetValueOrDefault(pair.Key)+pair.Value*neighborScale;
                    }
                    NormalizeInto(sum, influences, normalized);
                    WritePacked(normalized, nextBones, nextValues, vertex * influences, influences);
                }
                (weightBones, nextBones) = (nextBones, weightBones);
                (weightValues, nextValues) = (nextValues, weightValues);
            }
        }
        var indexSurfaces = new Godot.Collections.Array<int[]>(); var weightSurfaces = new Godot.Collections.Array<float[]>();
        Span<int> boneSlots = stackalloc int[8];
        Span<double> weightSlots = stackalloc double[8];
        foreach (Variant mappingValue in mappings)
        {
            int[] mapping = mappingValue.AsInt32Array(); var ids = new int[mapping.Length * influences]; var amounts = new float[ids.Length];
            for (int vertex = 0; vertex < mapping.Length; vertex++)
            {
                if ((vertex & 1023) == 0 && Cancelled(cancellation)) return null;
                int slotCount = 0, offset = vertex * influences, sourceOffset = mapping[vertex] * influences;
                for (int sourceSlot = 0; sourceSlot < influences && slotCount < boneSlots.Length; sourceSlot++)
                {
                    int bone = weightBones[sourceOffset + sourceSlot];
                    double weight = weightValues[sourceOffset + sourceSlot];
                    if (bone < 0 || weight <= 0) continue;
                    int insertion = slotCount;
                    // Descending order matches the earlier serialized weight
                    // layout, with equal weights retaining dictionary order.
                    while (insertion > 0 && weightSlots[insertion - 1] < weight)
                    {
                        boneSlots[insertion] = boneSlots[insertion - 1];
                        weightSlots[insertion] = weightSlots[insertion - 1];
                        insertion--;
                    }
                    boneSlots[insertion] = bone;
                    weightSlots[insertion] = weight;
                    slotCount++;
                }
                for (int slot = 0; slot < slotCount; slot++)
                {
                    ids[offset + slot] = boneSlots[slot];
                    amounts[offset + slot] = (float)weightSlots[slot];
                }
            }
            indexSurfaces.Add(ids); weightSurfaces.Add(amounts);
        }
        if (Cancelled(cancellation)) return null;
        // Native resources should only be allocated once every validation and
        // cancellation point has succeeded; otherwise failed jobs leak the
        // partially initialized binding.
        var result = new KiwiRigBinding();
        result.Set("source_mesh", source); result.Set("mesh_to_rig", transform);
        result.Set("influence_count", influences); result.Set("bone_ids", boneIds);
        result.Set("indices", indexSurfaces); result.Set("weights", weightSurfaces); return result;
    }

    private static (int[] Bones, double[] Weights)? Diffuse(int[] anchorBonesPacked, double[] anchorValuesPacked,
        double[] distances, int boneCount,
        Vector3[] points, int[][] neighbors, double meanEdge, int influences, int iterations, RefCounted? cancellation)
    {
        // A screened diffusion step keeps nearby bones anchored while spreading
        // influence along connected edges. Short edges exchange heat faster.
        int passes = Math.Clamp(iterations, 0, 12) * 3;
        if (passes == 0) return (anchorBonesPacked, anchorValuesPacked);
        double scale = Math.Max(meanEdge, 1e-30);
        // Keep anchor weights in compact buffers and use two packed Jacobi
        // buffers. This avoids per-vertex dictionary objects during the solve.
        var anchorBones = anchorBonesPacked;
        var anchorValues = anchorValuesPacked;
        var conductanceOffsets = new int[points.Length + 1];
        long edgeCount = 0;
        for (int vertex = 0; vertex < points.Length; vertex++)
        {
            if ((vertex & 1023) == 0 && Cancelled(cancellation)) return null;
            edgeCount += neighbors[vertex].Length;
            if (edgeCount > int.MaxValue) return null;
            conductanceOffsets[vertex + 1] = (int)edgeCount;
        }
        var conductance = new float[(int)edgeCount];
        var reaction = new double[points.Length];
        for (int index = 0; index < points.Length; index++)
        {
            if ((index & 1023) == 0 && Cancelled(cancellation)) return null;
            double distance = double.PositiveInfinity;
            int anchorOffset = index * influences;
            for (int slot = 0; slot < influences; slot++)
            {
                int bone = anchorBones[anchorOffset + slot];
                if (bone >= 0) distance = Math.Min(distance, distances[index * boneCount + bone]);
            }
            double ratio = distance / scale;
            reaction[index] = .08 + 6 / (1 + ratio * ratio);
            int conductanceOffset = conductanceOffsets[index];
            for (int edge = 0; edge < neighbors[index].Length; edge++)
            {
                if ((edge & 1023) == 1023 && Cancelled(cancellation)) return null;
                double edgeRatio = PointDistance(points[index],points[neighbors[index][edge]]) / scale;
                conductance[conductanceOffset + edge] = (float)(1 / Math.Max(.0625, edgeRatio * edgeRatio));
            }
        }
        var currentBones = (int[])anchorBonesPacked.Clone();
        var currentValues = (double[])anchorValuesPacked.Clone();
        var nextBones = new int[anchorBones.Length]; Array.Fill(nextBones, -1);
        var nextValues = new double[anchorValues.Length];
        var sum = new Dictionary<int, double>(influences * 2);
        var normalized = new Dictionary<int, double>(influences);
        for (int pass = 0; pass < passes; pass++)
        {
            for (int vertex = 0; vertex < points.Length; vertex++)
            {
                if ((vertex & 1023) == 0 && Cancelled(cancellation)) return null;
                sum.Clear();
                int anchorOffset = vertex * influences;
                for (int slot = 0; slot < influences; slot++)
                {
                    int bone = anchorBones[anchorOffset + slot];
                    if (bone >= 0) sum[bone] = anchorValues[anchorOffset + slot] * reaction[vertex];
                }
                for (int edge = 0; edge < neighbors[vertex].Length; edge++)
                {
                    if ((edge & 1023) == 1023 && Cancelled(cancellation)) return null;
                    double exchange = conductance[conductanceOffsets[vertex] + edge];
                    int neighborOffset = neighbors[vertex][edge] * influences;
                    for (int slot = 0; slot < influences; slot++)
                    {
                        int bone = currentBones[neighborOffset + slot];
                        if (bone >= 0)
                            sum[bone] = sum.GetValueOrDefault(bone) + currentValues[neighborOffset + slot] * exchange;
                    }
                }
                NormalizeInto(sum, influences, normalized);
                WritePacked(normalized, nextBones, nextValues, vertex * influences, influences);
            }
            (currentBones, nextBones) = (nextBones, currentBones);
            (currentValues, nextValues) = (nextValues, currentValues);
        }
        return (currentBones, currentValues);
    }

    private static bool TraceSurfaceDistances(Vector3[] points, int[][] adjacent, int[] islands,
        Transform3D[] rests, Vector3[] tails, bool[] deform, double meanEdge, double[] distances,
        Func<int, int, bool> supportedIsland, RefCounted? cancellation)
    {
        // Mesh vertices and transforms are single precision in Godot. Keep
        // cached edge lengths in that same precision instead of allocating an
        // additional 8 bytes per adjacency entry for doubles. Store them in
        // one CSR-style buffer; a jagged array creates one managed object per
        // vertex, which is costly for the 100,000-vertex bind limit.
        var lengthOffsets = new int[adjacent.Length + 1];
        long edgeCount = 0;
        for (int vertex = 0; vertex < adjacent.Length; vertex++)
        {
            if ((vertex & 1023) == 0 && Cancelled(cancellation)) return false;
            edgeCount += adjacent[vertex].Length;
            if (edgeCount > int.MaxValue) return false;
            lengthOffsets[vertex + 1] = (int)edgeCount;
        }
        var lengths = new float[(int)edgeCount];
        for (int vertex = 0; vertex < adjacent.Length; vertex++)
        {
            if ((vertex & 1023) == 0 && Cancelled(cancellation))
                return false;
            var neighbors = adjacent[vertex];
            int offset = lengthOffsets[vertex];
            for (int edge = 0; edge < neighbors.Length; edge++)
            {
                if ((edge & 1023) == 1023 && Cancelled(cancellation)) return false;
                lengths[offset + edge] = (float)Math.Min(float.MaxValue,Math.Max(Math.Max(meanEdge*1e-6,1e-30), PointDistance(points[vertex],points[neighbors[edge]])));
            }
        }
        var queue = new PriorityQueue<int, double>();
        for (int bone = 0; bone < rests.Length; bone++)
        {
            if (Cancelled(cancellation))
                return false;
            if (!deform[bone])
                continue;

            Vector3 head=rests[bone].Origin,tail=tails[bone];
            double dx=(double)tail.X-head.X,dy=(double)tail.Y-head.Y,dz=(double)tail.Z-head.Z;
            double lengthSquared=dx*dx+dy*dy+dz*dz;
            int bins = (int)Math.Clamp(Math.Ceiling(Math.Sqrt(lengthSquared) / Math.Max(meanEdge * 2, 1e-30)), 1, 16);
            var seeds = new Dictionary<(int Island, int Bin), (int Vertex, double Distance)>();
            for (int vertex = 0; vertex < points.Length; vertex++)
            {
                if ((vertex & 1023) == 0 && Cancelled(cancellation))
                    return false;
                int distanceIndex = vertex * rests.Length + bone;
                double distance = distances[distanceIndex];
                distances[distanceIndex] = double.PositiveInfinity;
                int island = islands[vertex];
                if (!supportedIsland(island, bone))
                    continue;
                var point=points[vertex];
                double along=lengthSquared>0?Math.Clamp((((double)point.X-head.X)*dx+((double)point.Y-head.Y)*dy+((double)point.Z-head.Z)*dz)/lengthSquared,0,1):0;
                var key = (island, Math.Min(bins - 1, (int)(along * bins)));
                if (!seeds.TryGetValue(key, out var seed) || distance < seed.Distance)
                    seeds[key] = (vertex, distance);
            }
            int seeded = 0;
            foreach (var (vertex, distance) in seeds.Values)
            {
                if ((++seeded & 1023) == 0 && Cancelled(cancellation))
                    return false;
                distances[vertex * rests.Length + bone] = distance;
                queue.Enqueue(vertex, distance);
            }

            int visited = 0;
            while (queue.TryDequeue(out int vertex, out double travelled))
            {
                if ((++visited & 1023) == 0 && Cancelled(cancellation))
                    return false;
                int distanceIndex = vertex * rests.Length + bone;
                if (travelled > distances[distanceIndex])
                    continue;
                for (int edge = 0; edge < adjacent[vertex].Length; edge++)
                {
                    if ((edge & 1023) == 1023 && Cancelled(cancellation))
                        return false;
                    int other = adjacent[vertex][edge];
                    double cost = travelled + lengths[lengthOffsets[vertex] + edge];
                    int neighborDistanceIndex = other * rests.Length + bone;
                    if (cost >= distances[neighborDistanceIndex])
                        continue;
                    distances[neighborDistanceIndex] = cost;
                    queue.Enqueue(other, cost);
                }
            }
        }
        return true;
    }
}
