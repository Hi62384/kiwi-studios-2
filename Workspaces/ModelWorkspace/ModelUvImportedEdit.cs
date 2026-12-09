using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using GArray = Godot.Collections.Array;

// Completes a UV gesture before the session snapshot is committed. Imported
// surfaces and skin bindings must follow the edited UVs in the same undo step.
internal static class ModelUvImportedEdit
{
    private static long MeshHash(KiwiModelMesh mesh)
    {
        using var values = new GArray { mesh.vertices, mesh.faces, mesh.uv, mesh.materials, mesh.corner_colors };
        return GD.Hash(values);
    }

    internal static Vector2[][]? SourceUvs(Mesh source, Mesh rebuilt, IReadOnlyList<int[]> cornerMap)
    {
        if (cornerMap.Count != rebuilt.GetSurfaceCount() || source.GetSurfaceCount() != rebuilt.GetSurfaceCount()) return null;
        var oldUvs = new Vector2[rebuilt.GetSurfaceCount()][];
        for (int surface = 0; surface < oldUvs.Length; surface++)
        {
            using var oldArrays = source.SurfaceGetArrays(surface);
            using var newArrays = rebuilt.SurfaceGetArrays(surface);
            var oldPoints = oldArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var newPoints = newArrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var sourceUvs = oldArrays[(int)Mesh.ArrayType.TexUV].AsVector2Array();
            var indices = cornerMap[surface];
            if (indices.Length != newPoints.Length || sourceUvs.Length != 0 && sourceUvs.Length != oldPoints.Length) return null;
            oldUvs[surface] = new Vector2[indices.Length];
            for (int corner = 0; corner < indices.Length; corner++)
            {
                int index = indices[corner];
                if ((uint)index >= (uint)oldPoints.Length || oldPoints[index] != newPoints[corner]) return null;
                if (sourceUvs.Length > 0) oldUvs[surface][corner] = sourceUvs[index];
            }
        }
        return oldUvs;
    }

    internal static bool PreserveSurfaceMaterials(KiwiModelComponent item, KiwiModelMesh topology, ArrayMesh rebuilt, ArrayMesh donor)
    {
        if (rebuilt.GetSurfaceCount() != donor.GetSurfaceCount()) return false;
        int[] slots;
        if (rebuilt.HasMeta("kiwi_modifier_source_surfaces"))
        {
            var raw = rebuilt.GetMeta("kiwi_modifier_source_surfaces");
            if (raw.VariantType != Variant.Type.PackedInt32Array) return false;
            slots = raw.AsInt32Array();
        }
        else slots = Enumerable.Range(0, rebuilt.GetSurfaceCount()).ToArray();
        if (slots.Length != rebuilt.GetSurfaceCount() || slots.Any(slot => slot < -1)) return false;
        var available = slots.ToHashSet();
        if (topology.materials.Any(slot => !available.Contains(slot))) return false;
        for (int surface = 0; surface < slots.Length; surface++)
        {
            int slot = slots[surface];
            Material? material = (uint)slot < (uint)item.surface_materials.Count
                ? item.surface_materials[slot] : donor.SurfaceGetMaterial(surface);
            rebuilt.SurfaceSetMaterial(surface, material);
        }
        return true;
    }

    internal static string Complete(KiwiModelSession session, string id)
    {
        if (!session._gesture.TryGetValue("document", out var raw)) return "The UV edit no longer has an undo snapshot.";
        var before = raw.As<KiwiModelDocument>()?.component(id);
        var current = session.document.component(id);
        if (before?.mesh == null || current?.mesh == null) return "The edited mesh is no longer available.";
        var original = before.mesh; var edited = current.mesh;
        if (original.uv.Count == edited.uv.Count &&
            Enumerable.Range(0, original.uv.Count).All(face => original.uv[face].AsSpan().SequenceEqual(edited.uv[face])))
            return ""; // Pins and seam marks do not change rendered UVs.

        bool imported = before.geometry_source is ArrayMesh && before.geometry_source_hash == MeshHash(original);
        var donor = before.binding;
        if (donor == null && before.skin_mesh != null)
            return "The skin has no editable binding; the UV edit was canceled to preserve its weights.";
        if (!imported && donor == null) return "";
        var source = donor?.source_mesh as ArrayMesh ?? (imported ? before.geometry_source as ArrayMesh : null);
        if (source == null || donor != null && donor.source_mesh != source)
            return "The original mesh source is unavailable; the UV edit was canceled.";
        if (donor != null && imported && before.geometry_source != donor.source_mesh)
            return "The imported mesh and binding sources differ; the UV edit was canceled.";
        using var shading = new ModelImportedShading();
        var cornerMap = new List<int[]>();
        var rebuilt = donor != null && donor.rigid_bone_id.Length == 0
            ? shading.RebuildWithCornerMap(source, edited, edited.smooth, useTopologyUv: true,
                sourceTopology: original, preserveCornerNormals: true, cornerMap: cornerMap)
            : shading.rebuild(source, edited, edited.smooth, useTopologyUv: true,
                sourceTopology: original, preserveCornerNormals: true);
        if (rebuilt == null) return "The UV edit could not preserve the original surface attributes.";
        if (rebuilt.GetSurfaceCount() != source.GetSurfaceCount())
        { rebuilt.Dispose(); return "The UV edit changed the imported material surfaces unexpectedly."; }

        KiwiRigBinding? binding = null; Skin? skin = null; ArrayMesh? render = null;
        if (donor != null && donor.rigid_bone_id.Length == 0)
        {
            var rig = session.document.component(before.skeleton_id);
            if (rig == null || !rig.is_skeleton)
            { rebuilt.Dispose(); return "The bound armature is unavailable; the UV edit was canceled."; }
            // The rebuild records each output corner's exact donor index.
            // This remains unambiguous even when source UVs are absent and
            // coincident corners have different weights.
            var oldUvs = SourceUvs(source, rebuilt, cornerMap);
            if (oldUvs == null)
            { rebuilt.Dispose(); return "The UV edit could not match the original skin corners."; }
            var transfer = RigWeightTransfer.Create(donor, static () => false);
            binding = transfer?.Transfer(rebuilt, donor.mesh_to_rig, static () => false,
                preserveCorners: true, requireExactCorners: true,
                sourceSurfaces: Enumerable.Range(0, source.GetSurfaceCount()).ToArray(), sourceCornerUvs: oldUvs,
                sourceCornerIndices: cornerMap);
            if (binding == null)
            { rebuilt.Dispose(); return "The UV edit could not preserve the original skin weights and locks."; }
            var errors = binding.validate(rig);
            if (errors.Length != 0)
            { binding.Dispose(); rebuilt.Dispose(); return "The UV edit could not preserve the skin: " + errors[0]; }
            try { skin = binding.make_skin(rig); render = binding.render_mesh(); }
            catch (Exception error)
            { render?.Dispose(); skin?.Dispose(); binding.Dispose(); rebuilt.Dispose(); return "Could not rebuild the edited skin: " + error.Message; }
            if (render == null || render.GetSurfaceCount() != rebuilt.GetSurfaceCount())
            { render?.Dispose(); skin?.Dispose(); binding.Dispose(); rebuilt.Dispose(); return "The edited skin has missing material surfaces."; }
        }
        else if (donor != null)
        {
            binding = donor.copy_binding(); binding.source_mesh = rebuilt;
            binding._topology = new Godot.Collections.Dictionary(); binding.revision++;
        }
        if (imported) { current.geometry_source = rebuilt; current.geometry_source_hash = MeshHash(edited); }
        if (binding != null) { current.binding = binding; current.skin = skin; current.skin_mesh = render; }
        return "";
    }
}
