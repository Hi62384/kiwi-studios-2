using Godot;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;

public partial class RigBindingWeights : RefCounted
{
    public string prepare_install(Resource document, Resource armature, Settings bindings)
    {
        if (bindings.Count == 0) return "No usable weights were generated. Nothing changed.";
        // Check every target before touching any generated binding. A stale
        // target later in the batch must not leave earlier candidates partly
        // remapped or have their influence locks copied into them.
        foreach(var pair in bindings)
        {
            var target=document.Call("component",pair.Key).As<Resource>();
            var candidate=pair.Value.VariantType==Variant.Type.Object?pair.Value.AsGodotObject() as Resource:null;
            if(!GodotObject.IsInstanceValid(target)||!GodotObject.IsInstanceValid(candidate))
                return "A mesh or generated binding is no longer available. Generate the weights again.";
        }
        foreach (var pair in bindings)
        {
            var item = document.Call("component", pair.Key).As<Resource>(); var data = pair.Value.VariantType==Variant.Type.Object?pair.Value.AsGodotObject() as Resource:null;
            // Weight generation can finish after the user changes or removes
            // a mesh. Reject the entire installation rather than silently
            // installing only the remaining subset or dereferencing bad data.
            if(!GodotObject.IsInstanceValid(item)||!GodotObject.IsInstanceValid(data))
                return "A mesh or generated binding is no longer available. Generate the weights again.";
            var old = item!.Get("binding").As<Resource>();
            if (old == null) continue;
            string[] locked = old.Get("locked_bones").AsStringArray();
            var localLocks = (old as KiwiRigBinding)?.vertex_influence_locks;
            // Rigid attachment has no per-vertex weights. Replacing a soft
            // binding with it would discard every locked influence, so make
            // the user explicitly unlock those channels first.
            if (data.Get("rigid_bone_id").AsString().Length > 0)
            {
                if (locked.Length > 0 || localLocks is { Count: > 0 })
                    return "Unlock the existing influences before replacing this skin with a rigid attachment.";
                continue;
            }
            if (locked.Length == 0 && (localLocks == null || localLocks.Count == 0)) continue;
            data.Set("locked_bones", locked);
            var native = data as KiwiRigBinding;
            bool sameSource = old.Get("source_mesh").As<Mesh>()?.GetInstanceId() == data.Get("source_mesh").As<Mesh>()?.GetInstanceId();
            if (localLocks is { Count: > 0 } && native == null)
                return "Per-vertex influence locks require a native binding transfer.";
            if (!sameSource && (locked.Length > 0 || localLocks is { Count: > 0 }) &&
                (native?.transfer_preserves_locked_channels != true || old is not KiwiRigBinding previousBinding ||
                 native.transfer_source_signature != previousBinding.signature()))
                return "Changed topology needs a source-weight transfer to preserve locked influences.";
            if (native != null && localLocks != null)
            {
                if (sameSource) native.vertex_influence_locks = localLocks.Duplicate(true);
                else if (localLocks.Count > 0 && native.vertex_influence_locks.Count == 0)
                    return "Per-vertex influence locks could not be mapped to the changed topology.";
            }
            var effectiveLocalLocks = native?.vertex_influence_locks ?? localLocks;
            var context = new RigWeighting.BindingContext(data);
            if (context.Count is not (4 or 8)) return "Unsupported influence count";
            var available = new HashSet<string>(context.Ids); foreach (string id in locked) if (!available.Contains(id)) return "Locked influences do not exist on the chosen armature. Unlock them before rebinding to another rig.";
            if (effectiveLocalLocks != null && effectiveLocalLocks.Values.Any(value =>
                value.AsStringArray().Any(id => !available.Contains(id))))
                return "A vertex locks an influence absent from the chosen armature. Unlock it before rebinding.";
            if (sameSource)
            {
                string[] oldIds = old.Get("bone_ids").AsStringArray();
                if (oldIds.Length == 0 || oldIds.Any(string.IsNullOrWhiteSpace) || oldIds.Distinct(System.StringComparer.Ordinal).Count() != oldIds.Length)
                    return "The previous binding has missing or duplicate bone identities.";
                var oldLookup = new Dictionary<string, int>(); for (int i = 0; i < oldIds.Length; i++) oldLookup.Add(oldIds[i], i);
                var newLookup = new Dictionary<string, int>();
                for (int i = 0; i < context.Ids.Length; i++) newLookup.TryAdd(context.Ids[i], i);
                var indices = data.Get("indices").AsGodotArray(); var weights = data.Get("weights").AsGodotArray(); var previousIndices = old.Get("indices").AsGodotArray(); var previousWeights = old.Get("weights").AsGodotArray(); int previousCount = old.Get("influence_count").AsInt32();
                if (previousCount is not (4 or 8) || indices.Count != weights.Count || indices.Count != previousIndices.Count || indices.Count != previousWeights.Count)
                    return "The previous binding has incompatible weight surfaces.";
                for (int surface = 0; surface < indices.Count; surface++)
                {
                    int[] ids = indices[surface].AsInt32Array(), oldIndices = previousIndices[surface].AsInt32Array(); float[] amounts = weights[surface].AsFloat32Array(), oldAmounts = previousWeights[surface].AsFloat32Array(); var changes = new Settings();
                    if (ids.Length != amounts.Length || oldIndices.Length != oldAmounts.Length ||
                        amounts.Length % context.Count != 0 || (long)(amounts.Length / context.Count) * previousCount != oldAmounts.Length)
                        return "The previous binding has incompatible vertex weights.";
                    for (int vertex = 0; vertex < amounts.Length / context.Count; vertex++)
                    {
                        if (RigBindingGeometry.VertexWeightError(oldIndices, oldAmounts, previousCount, oldIds.Length, vertex) is { } previousError)
                            return $"The previous binding has invalid weights on surface {surface}, vertex {vertex}: {previousError}.";
                        var values = RigWeighting.ReadVertex(ids, amounts, context.Count, vertex); var previous = RigWeighting.ReadVertex(oldIndices, oldAmounts, previousCount, vertex);
                        var vertexContext = context.At(surface, vertex);
                        int occupiedLocks = 0;
                        foreach (string id in vertexContext.Ids)
                        {
                            if(!vertexContext.IsLocked(id))continue;
                            double amount = previous.TryGetValue(oldLookup.GetValueOrDefault(id, -1), out var stored) ? stored.AsDouble() : 0;
                            if (amount > 0) occupiedLocks++;
                            values[newLookup[id]] = amount;
                        }
                        if (occupiedLocks > context.Count)
                            return "The new influence limit is too low to preserve locked weights.";
                        changes[vertex] = RigWeighting.Normalize(vertexContext, values, 0, 0);
                    }
                    assign_vertices(data, surface, changes);
                }
            }
        }
        using var geometry = new RigBindingGeometry();
        foreach (var pair in bindings) { string[] errors = geometry.validate(pair.Value.As<Resource>(), armature); if (errors.Length > 0) return errors[0]; }
        return "";
    }
    public void install_bindings(Resource document, Resource armature, Settings bindings)
    {
        using var geometry = new RigBindingGeometry();
        foreach (var pair in bindings)
        {
            var item = document.Call("component", pair.Key).As<Resource>(); if (item == null) continue; var binding = pair.Value.As<Resource>();
            item.Set("binding", binding); item.Set("skeleton_id", armature.Get("id"));
            if(binding is KiwiRigBinding { adopted_imported_skin: true })
            {
                if(binding.Get("source_mesh").AsGodotObject() is ArrayMesh shaped && shaped.GetBlendShapeCount()>0)
                {
                    // Adoption verified that this is identical to the saved
                    // editable source. Share the exact object so subsequent
                    // geometry edits can preserve its shape targets and skin.
                    item.Set("geometry_source", shaped);
                }
                else
                {
                    // Native non-morph skins continue to use the editable
                    // topology and weight-transfer path.
                    item.Set("geometry_source", default(Variant));
                    item.Set("geometry_source_hash", -1L);
                }
            }
            if (binding.Get("rigid_bone_id").AsString().Length == 0) { item.Set("skin", geometry.make_skin(binding, armature)); item.Set("skin_mesh", geometry.render_mesh(binding, -1)); }
            else { item.Set("skin", default(Variant)); item.Set("skin_mesh", default(Variant)); }
        }
    }
    public void refresh_bindings(Resource document, Resource armature, bool remapWeights, Settings fallback)
    {
        using var geometry = new RigBindingGeometry(); using var math = new RigMath();
        Godot.Collections.Array<Transform3D>? rest = null; var bones = armature.Get("bones").AsGodotArray(); string rigId = armature.Get("id").AsString();
        string? armatureError=RigBindingGeometry.ArmatureError(bones);
        var available = armatureError==null
            ? new HashSet<string>(bones.Select(value => value.AsGodotDictionary().GetValueOrDefault("id","").AsString()), System.StringComparer.Ordinal)
            : new HashSet<string>(System.StringComparer.Ordinal);
        if (available.Count != bones.Count || available.Contains("") || armatureError!=null)
        {
            // Never remap weights against an ambiguous index table: doing so
            // would overwrite the original influences before it can be repaired.
            foreach (Variant value in document.Get("components").AsGodotArray())
            {
                var item=value.As<Resource>();
                if(item.Get("skeleton_id").AsString()==rigId&&item.Get("binding").As<Resource>()!=null)
                    item.Set("skin",default(Variant));
            }
            GD.PushWarning("Cannot refresh rig bindings: "+(armatureError??"the armature has an empty or duplicate bone identity.")+" Repair the armature before rebinding.");
            return;
        }
        foreach (Variant value in document.Get("components").AsGodotArray())
        {
            var item = value.As<Resource>(); var binding = item.Get("binding").As<Resource>();
            if (item.Get("skeleton_id").AsString() != rigId || binding == null) continue;
            if (remapWeights && !remap(binding, armature, fallback))
            {
                item.Set("skin", default(Variant));
                continue;
            }
            string rigid = binding.Get("rigid_bone_id").AsString();
            if (rigid.Length == 0)
            {
                string missing = binding.Get("bone_ids").AsStringArray().FirstOrDefault(id => !available.Contains(id));
                if (missing != null)
                {
                    // The previous skin references a different armature layout;
                    // retaining it can deform the mesh with unrelated bones.
                    item.Set("skin", default(Variant));
                    GD.PushWarning($"Cannot refresh skin for '{item.Get("title").AsString()}': bone '{missing}' is missing. Rebind or restore the bone.");
                    continue;
                }
                item.Set("skin", geometry.make_skin(binding, armature)); if (remapWeights) item.Set("skin_mesh", geometry.render_mesh(binding, -1));
            }
            else
            {
                bool found=false;
                for (int i = 0; i < bones.Count; i++)
                    if (bones[i].AsGodotDictionary()["id"].AsString() == rigid)
                    { rest ??= math.globals(bones, false); binding.Set("attachment_offset", rest[i].AffineInverse() * binding.Get("mesh_to_rig").AsTransform3D()); found=true; break; }
                if(!found)GD.PushWarning($"Cannot refresh rigid attachment for '{item.Get("title").AsString()}': bone '{rigid}' is missing. The original attachment data was retained.");
            }
        }
    }
    public void apply_weight_patch(Variant target, Settings patch)
    {
        if (target.VariantType != Variant.Type.Object) return;
        GodotObject? owner = target.AsGodotObject(); if (owner is WeakRef) owner = owner.Call("get_ref").AsGodotObject();
        if (owner == null || !GodotObject.IsInstanceValid(owner)) return;
        var document = owner.Get("document").As<Resource>(); if (document == null) return;
        apply_weight_patch_to_document(document,patch);
        owner.EmitSignal("changed");
    }
    internal void apply_weight_patch_to_document(Resource document, Settings patch)
    {
        if(!GodotObject.IsInstanceValid(document))return;
        var touched = new Dictionary<string, Resource>(); var surfaces = new Dictionary<(string id, int surface), (Resource binding, Settings changes)>();
        foreach (var pair in patch)
        {
            var entry = pair.Value.AsGodotDictionary(); string id = entry["id"].AsString(); var item = document.Call("component", id).As<Resource>();
            var binding = item?.Get("binding").As<Resource>(); if (item == null || binding == null) continue;
            var key = (id, entry["surface"].AsInt32());
            if (!surfaces.TryGetValue(key, out var group)) { group = (binding, new Settings()); surfaces[key] = group; }
            group.changes[entry["vertex"].AsInt32()] = entry["values"]; touched[item.Get("id").AsString()] = item;
        }
        foreach (var pair in surfaces) assign_vertices(pair.Value.binding, pair.Key.surface, pair.Value.changes);
        using var geometry = new RigBindingGeometry();
        foreach (var item in touched.Values) item.Set("skin_mesh", geometry.render_mesh(item.Get("binding").As<Resource>(), -1));
    }
    public Godot.Collections.Dictionary topology(Resource binding)
    {
        var source = binding.Get("source_mesh").As<Mesh>();
        var transform = binding.Get("mesh_to_rig").AsTransform3D();
        var cached = binding.Get("_topology").AsGodotDictionary();
        if (source == null) return new Settings { ["valid"] = false, ["error"] = "Missing topology source mesh." };
        if (cached.TryGetValue("source_instance_id", out var sourceId) && sourceId.VariantType == Variant.Type.Int && sourceId.AsInt64() == unchecked((long)source.GetInstanceId()) &&
            cached.TryGetValue("mesh_to_rig", out var cachedTransform) && cachedTransform.VariantType == Variant.Type.Transform3D && cachedTransform.AsTransform3D().IsEqualApprox(transform) &&
            cached.TryGetValue("valid", out var valid) && valid.AsBool()) return cached;
        using var geometry = new RigGeometry(); cached = geometry.geometry(source, transform);
        if (!cached.GetValueOrDefault("valid", false).AsBool()) return cached;
        var representatives = new Settings(); var mappings = cached["surfaces"].AsGodotArray();
        var duplicates = new Dictionary<int,List<int>>();
        for (int surface = 0; surface < mappings.Count; surface++)
        {
            int[] mapping = mappings[surface].AsInt32Array();
            for (int vertex = 0; vertex < mapping.Length; vertex++)
            {
                int welded=mapping[vertex];
                if(representatives.TryGetValue(welded,out var first))
                {
                    if(!duplicates.TryGetValue(welded,out var members))
                    {
                        var original=first.AsVector2I();
                        duplicates[welded]=members=new List<int>{original.X,original.Y};
                    }
                    members.Add(surface);members.Add(vertex);
                }
                else representatives[welded]=new Vector2I(surface,vertex);
            }
        }
        var sharedVertices=new Settings();foreach(var pair in duplicates)sharedVertices[pair.Key]=pair.Value.ToArray();
        cached["representatives"] = representatives;
        cached["shared_vertices"] = sharedVertices;
        cached["source_instance_id"] = (long)source.GetInstanceId();
        cached["mesh_to_rig"] = transform;
        binding.Set("_topology", cached); return cached;
    }
    public Resource copy_binding(Resource binding)
    {
        var copy = (Resource)binding.Duplicate(false); copy.Set("source_mesh", binding.Get("source_mesh"));
        var indices = new Godot.Collections.Array<int[]>(); foreach (Variant array in binding.Get("indices").AsGodotArray()) indices.Add(array.AsInt32Array());
        var weights = new Godot.Collections.Array<float[]>(); foreach (Variant array in binding.Get("weights").AsGodotArray()) weights.Add(array.AsFloat32Array());
        copy.Set("indices", indices); copy.Set("weights", weights); copy.Set("bone_ids", binding.Get("bone_ids").AsStringArray()); copy.Set("locked_bones", binding.Get("locked_bones").AsStringArray());
        if (binding is KiwiRigBinding source && copy is KiwiRigBinding target)
        {
            target.vertex_influence_locks = source.vertex_influence_locks.Duplicate(true);
            target.adopted_imported_skin = source.adopted_imported_skin;
        }
        copy.Set("revision", binding.Get("revision")); copy.Set("_topology", binding.Get("_topology")); return copy;
    }
    public long signature(Resource binding) => GD.Hash(new Godot.Collections.Array { binding.Get("source_mesh"), binding.Get("mesh_to_rig"), binding.Get("bone_ids"), binding.Get("influence_count"), binding.Get("indices"), binding.Get("weights"), binding.Get("locked_bones"), binding.Get("rigid_bone_id"), binding.Get("attachment_offset"), binding is KiwiRigBinding native ? Variant.From(native.vertex_influence_locks) : default, binding is KiwiRigBinding imported && imported.adopted_imported_skin });
    public void assign_vertices(Resource binding, int surface, Settings changes)
    {
        var indexSurfaces = binding.Get("indices").AsGodotArray(); var weightSurfaces = binding.Get("weights").AsGodotArray();
        if (surface < 0 || surface >= indexSurfaces.Count || surface >= weightSurfaces.Count) return;
        int[] ids = indexSurfaces[surface].AsInt32Array(); float[] amounts = weightSurfaces[surface].AsFloat32Array(); int count = binding.Get("influence_count").AsInt32();
        int boneCount = binding.Get("bone_ids").AsStringArray().Length;
        if (count is not (4 or 8) || boneCount <= 0 || ids.Length != amounts.Length || ids.Length % count != 0) return;
        foreach (var change in changes)
        {
            int vertex = change.Key.AsInt32();
            if ((uint)vertex >= (uint)(ids.Length / count)) continue;
            using var values = change.Value.AsGodotDictionary();
            if (values.TryGetValue("raw_indices", out var rawIndices) && values.TryGetValue("raw_weights", out var rawWeights))
            {
                var originalIds = rawIndices.AsInt32Array();
                var originalWeights = rawWeights.AsFloat32Array();
                if (originalIds.Length == count && originalWeights.Length == count)
                {
                    System.Array.Copy(originalIds, 0, ids, vertex * count, count);
                    System.Array.Copy(originalWeights, 0, amounts, vertex * count, count);
                }
                continue;
            }
            var ordered = values.Where(pair => pair.Key.VariantType == Variant.Type.Int &&
                    (pair.Value.VariantType is Variant.Type.Float or Variant.Type.Int) &&
                    pair.Key.AsInt32() >= 0 && pair.Key.AsInt32() < boneCount &&
                    double.IsFinite(pair.Value.AsDouble()) && pair.Value.AsDouble() > 0)
                .OrderByDescending(pair => pair.Value.AsDouble()).Take(count).ToArray();
            double total = ordered.Sum(pair => pair.Value.AsDouble());
            // Patch data is normally normalized by the editing operation, but
            // stale or malformed history must never write an unnormalized skin
            // into the live binding. An empty patch is ignored so it cannot
            // turn a previously valid vertex into an unweighted one.
            if (!double.IsFinite(total) || total <= 1e-12) continue;
            for (int k = 0; k < count; k++)
            {
                int offset = vertex * count + k;
                ids[offset] = k < ordered.Length ? ordered[k].Key.AsInt32() : 0;
                amounts[offset] = k < ordered.Length ? (float)(ordered[k].Value.AsDouble() / total) : 0;
            }
        }
        indexSurfaces[surface] = ids; weightSurfaces[surface] = amounts; binding.Set("indices", indexSurfaces); binding.Set("weights", weightSurfaces); binding.Set("revision", binding.Get("revision").AsInt64() + 1);
    }

    public bool remap(Resource binding, Resource rig, Settings fallbackIds)
    {
        var bones = rig.Get("bones").AsGodotArray(); var nextIds = bones.Select(value => value.AsGodotDictionary()["id"].AsString()).ToArray();
        var lookup = new Dictionary<string, int>(); for (int i = 0; i < nextIds.Length; i++) lookup[nextIds[i]] = i;
        string Remapped(string id) => fallbackIds.TryGetValue(id, out var found) ? found.AsString() : id;
        string[] old = binding.Get("bone_ids").AsStringArray();
        // Resolve every old identity before changing the binding. Otherwise a
        // missing fallback silently drops that bone's influences and locks,
        // leaving no original data available for a later repair.
        foreach(string id in old)
        {
            if (lookup.ContainsKey(Remapped(id))) continue;
            GD.PushWarning($"Cannot remap rig weights: bone '{id}' has no valid replacement. Existing binding data was retained.");
            return false;
        }
        int influenceCount=binding.Get("influence_count").AsInt32();
        var oldIndices=binding.Get("indices").AsGodotArray();
        var oldWeights=binding.Get("weights").AsGodotArray();
        if(influenceCount is not (4 or 8)||oldIndices.Count!=oldWeights.Count)
        {
            GD.PushWarning("Cannot remap rig weights: the influence count or surface arrays are invalid. Existing binding data was retained.");
            return false;
        }
        bool rigidBinding=binding.Get("rigid_bone_id").AsString().Length>0;
        var source=binding.Get("source_mesh").As<Mesh>();
        if(!rigidBinding&&(source==null||source.GetSurfaceCount()!=oldIndices.Count))
        {
            GD.PushWarning("Cannot remap rig weights: the source mesh and weight surfaces do not match. Existing binding data was retained.");
            return false;
        }
        for(int surface=0;surface<oldIndices.Count;surface++)
        {
            int[] ids=oldIndices[surface].AsInt32Array();float[] amounts=oldWeights[surface].AsFloat32Array();
            if(ids.Length!=amounts.Length||ids.Length%influenceCount!=0||
                (!rigidBinding&&(long)source!.SurfaceGetArrays(surface)[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length*influenceCount!=ids.LongLength))
            {
                GD.PushWarning($"Cannot remap rig weights: surface {surface} has inconsistent influence arrays. Existing binding data was retained.");
                return false;
            }
            for(int vertex=0;vertex<ids.Length/influenceCount;vertex++)
            {
                string? error=RigBindingGeometry.VertexWeightError(ids,amounts,influenceCount,old.Length,vertex);
                if(error==null)continue;
                GD.PushWarning($"Cannot remap rig weights: surface {surface}, vertex {vertex}: {error}. Existing binding data was retained.");
                return false;
            }
        }
        binding.Set("bone_ids", nextIds);
        var remappedLocks = new List<string>(); foreach (string id in binding.Get("locked_bones").AsStringArray()) { string mapped = Remapped(id); if (lookup.ContainsKey(mapped) && !remappedLocks.Contains(mapped)) remappedLocks.Add(mapped); }
        binding.Set("locked_bones", remappedLocks.ToArray()); int count = binding.Get("influence_count").AsInt32();
        if (binding is KiwiRigBinding native && native.vertex_influence_locks.Count > 0)
        {
            var updated = new Settings();
            foreach (var entry in native.vertex_influence_locks)
            {
                if (entry.Key.VariantType != Variant.Type.Vector2I ||
                    entry.Value.VariantType != Variant.Type.PackedStringArray) continue;
                string[] locks = entry.Value.AsStringArray().Select(Remapped)
                    .Where(lookup.ContainsKey).Distinct(System.StringComparer.Ordinal).ToArray();
                if (locks.Length > 0) updated[entry.Key] = locks;
            }
            native.vertex_influence_locks = updated;
        }
        var context = new RigWeighting.BindingContext(binding); var indices = binding.Get("indices").AsGodotArray(); var weights = binding.Get("weights").AsGodotArray();
        for (int surface = 0; surface < indices.Count; surface++)
        {
            var changes = new Settings(); int[] ids = indices[surface].AsInt32Array(); float[] amounts = weights[surface].AsFloat32Array();
            for (int vertex = 0; vertex < amounts.Length / count; vertex++)
            {
                var values = new Settings();
                for (int k = 0; k < count; k++)
                {
                    int offset = vertex * count + k, index = ids[offset]; if (index < 0 || index >= old.Length) continue;
                    if (lookup.TryGetValue(Remapped(old[index]), out int bone)) values[bone] = (values.TryGetValue(bone, out var previous) ? previous.AsDouble() : 0) + amounts[offset];
                }
                changes[vertex] = RigWeighting.Normalize(context.At(surface, vertex), values, 0, 0);
            }
            assign_vertices(binding, surface, changes);
        }
        return true;
    }
}
