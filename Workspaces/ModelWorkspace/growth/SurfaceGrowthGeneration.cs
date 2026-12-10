using Godot;
using System;
using System.Collections.Generic;
using System.Linq;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

public partial class SurfaceGrowthGeometry
{
    private readonly record struct GeneratedRoot(Settings Data, (long X, long Y, long Z) Cell, int Id);
    private static bool RootCell(Vector3 point, double size, out (long X, long Y, long Z) cell)
    {
        cell = default;
        if (!point.IsFinite() || !double.IsFinite(size) || size <= 0) return false;
        double x = Math.Floor(point.X / size), y = Math.Floor(point.Y / size), z = Math.Floor(point.Z / size);
        const double margin = 4096;
        if (!double.IsFinite(x) || !double.IsFinite(y) || !double.IsFinite(z) ||
            x <= long.MinValue + margin || x >= long.MaxValue - margin ||
            y <= long.MinValue + margin || y >= long.MaxValue - margin ||
            z <= long.MinValue + margin || z >= long.MaxValue - margin) return false;
        cell = ((long)x, (long)y, (long)z);
        return true;
    }
    private static double RootDistanceSquared(Vector3 a, Vector3 b)
    {
        double x = (double)a.X - b.X, y = (double)a.Y - b.Y, z = (double)a.Z - b.Z;
        return x * x + y * y + z * z;
    }
    internal static (KiwiModelMesh Mesh, Godot.Collections.Array<Settings> Weights) GrowthSkinMesh(Mesh source)
    {
        // Keep each imported vertex identity, including coincident vertices
        // across skin seams, so a root follows the weights of its own face.
        var mesh = new KiwiModelMesh();
        var positions = new List<Vector3>();
        var materials = new List<int>();
        var skinWeights = new Godot.Collections.Array<Settings>();
        for (int surface = 0; surface < source.GetSurfaceCount(); surface++)
        {
            if (source is ArrayMesh array && array.SurfaceGetPrimitiveType(surface) != Mesh.PrimitiveType.Triangles) continue;
            using var arrays = source.SurfaceGetArrays(surface);
            if (arrays.Count <= (int)Mesh.ArrayType.Index || arrays[(int)Mesh.ArrayType.Vertex].VariantType != Variant.Type.PackedVector3Array) continue;
            var vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
            var indices = arrays[(int)Mesh.ArrayType.Index].VariantType == Variant.Type.PackedInt32Array
                ? arrays[(int)Mesh.ArrayType.Index].AsInt32Array() : Array.Empty<int>();
            var uvs = arrays[(int)Mesh.ArrayType.TexUV].VariantType == Variant.Type.PackedVector2Array
                ? arrays[(int)Mesh.ArrayType.TexUV].AsVector2Array() : Array.Empty<Vector2>();
            var bones = arrays[(int)Mesh.ArrayType.Bones].VariantType == Variant.Type.PackedInt32Array
                ? arrays[(int)Mesh.ArrayType.Bones].AsInt32Array() : Array.Empty<int>();
            var weights = arrays[(int)Mesh.ArrayType.Weights].VariantType == Variant.Type.PackedFloat32Array
                ? arrays[(int)Mesh.ArrayType.Weights].AsFloat32Array() : Array.Empty<float>();
            int width = vertices.Length > 0 && weights.Length % vertices.Length == 0 && weights.Length == bones.Length
                ? weights.Length / vertices.Length : 0;
            var remap = new int[vertices.Length];
            Array.Fill(remap, -1);
            int vertexCount = indices.Length > 0 ? indices.Length : vertices.Length;
            for (int at = 0; at + 2 < vertexCount; at += 3)
            {
                int a = indices.Length > 0 ? indices[at] : at;
                int b = indices.Length > 0 ? indices[at + 1] : at + 1;
                int c = indices.Length > 0 ? indices[at + 2] : at + 2;
                if ((uint)a >= (uint)vertices.Length || (uint)b >= (uint)vertices.Length || (uint)c >= (uint)vertices.Length ||
                    !vertices[a].IsFinite() || !vertices[b].IsFinite() || !vertices[c].IsFinite() ||
                    vertices[a] == vertices[b] || vertices[b] == vertices[c] || vertices[c] == vertices[a]) continue;
                int[] sourceIndices = { a, b, c }; var face = new int[3]; var faceUv = new Vector2[3];
                for (int corner = 0; corner < 3; corner++)
                {
                    int index = sourceIndices[corner];
                    if (remap[index] < 0)
                    {
                        remap[index] = positions.Count;
                        positions.Add(vertices[index]);
                        var influences = new Settings();
                        for (int k = 0; k < width; k++)
                        {
                            int slot = index * width + k;
                            if (bones[slot] >= 0 && float.IsFinite(weights[slot]) && weights[slot] > 0)
                                influences[bones[slot]] = influences.GetValueOrDefault(bones[slot], 0f).AsSingle() + weights[slot];
                        }
                        skinWeights.Add(influences);
                    }
                    face[corner] = remap[index];
                    faceUv[corner] = index < uvs.Length && uvs[index].IsFinite() ? uvs[index] : Vector2.Zero;
                }
                mesh.faces.Add(face); mesh.uv.Add(faceUv); materials.Add(surface);
            }
        }
        mesh.vertices = positions.ToArray(); mesh.materials = materials.ToArray();
        return (mesh, skinWeights);
    }
    private readonly ModelModifiers _modifiers = new();
    private readonly ModelMeshOperations _meshes = new();
    private readonly ModelDocumentOperations _documents = new();
    private static long Hash(Variant value) => unchecked((uint)GD.Hash(value));
    private static Resource NewResource(string name) => name switch { "growth/surface_growth_data"=>new KiwiSurfaceGrowthData(), "growth/growth_material"=>new KiwiGrowthMaterial(), "model_component"=>new KiwiModelComponent(), "model_mesh"=>new KiwiModelMesh(), _=>throw new ArgumentException("Unknown growth resource: "+name) };
    private static Vector3I Quantize(Vector3 point) => (Vector3I)(point * 100000).Round();
    public string triangle_key(Vector3 a, Vector3 b, Vector3 c)
    {
        string[] keys = { Quantize(a).ToString(), Quantize(b).ToString(), Quantize(c).ToString() }; Array.Sort(keys, StringComparer.Ordinal); return string.Join(":", keys);
    }
    private Resource NewGrowthComponent(Resource source, int kind, RefCounted session)
    {
        var data = NewResource("growth/surface_growth_data"); data.Set("source_id", source.Get("id")); data.Set("settings", _settings.defaults(kind));
        data.Set("faces", session.Get("mode").AsString() == "Face" ? session.Get("elements").AsInt32Array() : Array.Empty<int>());
        var item = NewResource("model_component"); item.Set("id", Guid.NewGuid().ToString("N")); item.Set("parent_id", source.Get("id")); item.Set("title", new[] { "Hair", "Fur", "Feathers" }[kind]); item.Set("growth", data); item.Set("mesh", NewResource("model_mesh")); return item;
    }
    private static void AddTransaction(RefCounted session, Resource[] items, string title)
    {
        session.Call("begin");
        try
        {
            var document = session.Get("document").As<Resource>(); foreach (var item in items) document.Get("components").AsGodotArray().Add(item);
            var selected = session.Get("selected").AsGodotArray(); selected.Clear(); selected.Add(items[0].Get("id")); session.Set("mode", "Object"); session.Set("elements", Array.Empty<int>()); session.Call("commit", title);
        }
        catch { session.Call("cancel"); throw; }
    }
    public string add(RefCounted session, int kind)
    {
        var source = session.Call("primary").As<Resource>();
        if (source == null || source.Get("mesh").As<Resource>() == null || source.Get("growth").As<Resource>() != null) return "Select a source mesh, then optionally select its faces.";
        var item = NewGrowthComponent(source, kind, session); string error = prepare(session.Get("document").As<Resource>(), item, source); if (error.Length > 0) return error;
        AddTransaction(session, new[] { item }, "Generate " + new[] { "Hair", "Fur", "Feathers" }[kind]); return "";
    }
    public string add_layered_fur(RefCounted session)
    {
        var document = session.Get("document").As<Resource>(); var source = session.Call("primary").As<Resource>();
        int[]? inheritedMask = null;
        if (source != null && source.Get("growth").As<Resource>() is Resource oldGrowth)
        {
            inheritedMask = oldGrowth.Get("faces").AsInt32Array();
            source = document.Call("component", oldGrowth.Get("source_id")).As<Resource>();
        }
        if (source == null || source.Get("mesh").As<Resource>() == null) return "Select a source mesh for the coat.";
        var layers = new Resource[2];
        for (int i = 0; i < 2; i++)
        {
            bool guard = i == 1; var item = NewGrowthComponent(source, 1, session); item.Set("title", guard ? "Guard hairs" : "Undercoat"); var data = item.Get("growth").As<Resource>();
            if (inheritedMask != null) data.Set("faces", inheritedMask);
            Dict(data, "settings").Merge(new Settings { ["density"] = guard ? 24.0 : 240.0,
                ["length"] = guard ? .22 : .07, ["thickness"] = guard ? .005 : .002,
                ["seed"] = guard ? 72 : 31, ["guard_hairs"] = 0.0, ["variation"] = guard ? .42 : .3,
                ["shape"] = guard ? 1 : 0, ["curvature"] = guard ? .27 : .12,
                ["orientation_variation"] = guard ? .32 : .24 }, true);
            string error = prepare(document, item, source); if (error.Length > 0) return error;
            var appearance = data.Get("appearance").As<Resource>(); appearance.Set("root_color", new Color(.12f, .105f, .09f)); appearance.Set("tip_color", guard ? new Color(.22f, .19f, .15f) : new Color(.42f, .4f, .36f)); appearance.Set("roughness", guard ? .55 : .8); layers[i] = item;
        }
        AddTransaction(session, layers, "Generate layered fur coat"); return "";
    }
    public string prepare(Resource document, Resource item, Resource? source)
    {
        var data = item.Get("growth").As<Resource>(); if (data == null) return "Missing growth definition.";
        var settings = Dict(data, "settings");
        if (data.Get("appearance").AsGodotObject() == null)
        {
            var material = NewResource("growth/growth_material"); Color color = Get(settings, "color", new Color(.28f, .12f, .055f)).AsColor(); material.Set("root_color", color); material.Set("tip_color", color.Lightened(.15f)); data.Set("appearance", material);
        }
        if (source == null || source == item || source.Get("growth").AsGodotObject() != null) { data.Set("source_valid", false); return "The source mesh is missing or is another growth system."; }
        Transform3D world = _documents.world_transform(document, source);
        ulong start = Time.GetTicksUsec(); Resource editableResource = _modifiers.evaluate(source), meshResource = editableResource;
        var binding = source.Get("binding").As<Resource>(); Mesh? skinMesh = source.Get("skin_mesh").As<Mesh>() ?? binding?.Get("source_mesh").As<Mesh>();
        void SyncAttachment()
        {
            var skin = source.Get("skin").As<Skin>();
            var toRig = binding != null ? binding.Get("mesh_to_rig").AsTransform3D() : world;
            int boneIndex = -1;
            var offset = Transform3D.Identity;
            string boneId = binding?.Get("rigid_bone_id").AsString() ?? "";
            if (boneId.Length > 0 && document.Call("component", source.Get("skeleton_id")).As<Resource>() is Resource armature)
            {
                var bones = armature.Get("bones").AsGodotArray();
                for (int i = 0; i < bones.Count; i++)
                    if (bones[i].AsGodotDictionary()["id"].AsString() == boneId)
                    { boneIndex = i; offset = binding!.Get("attachment_offset").AsTransform3D(); break; }
            }
            bool changed = data.Get("source_skin").As<Skin>() != skin ||
                data.Get("source_to_rig").AsTransform3D() != toRig ||
                data.Get("rigid_bone").AsInt32() != boneIndex ||
                data.Get("rigid_offset").AsTransform3D() != offset ||
                item.Get("skeleton_id").AsString() != source.Get("skeleton_id").AsString();
            data.Set("source_skin", skin); data.Set("source_to_rig", toRig);
            data.Set("rigid_bone", boneIndex); data.Set("rigid_offset", offset);
            item.Set("skeleton_id", source.Get("skeleton_id"));
            if (changed) { data.Set("render_cache", default(Variant)); data.Set("revision", data.Get("revision").AsInt64() + 1); }
        }
        Godot.Collections.Array<Settings>? importedWeights = null;
        bool preserveSkinSeams = skinMesh != null && (data.Get("topology").AsInt64() == 0 || data.GetMeta("growth_skin_seams", false).AsBool());
        if (preserveSkinSeams)
        {
            var skinned = GrowthSkinMesh(skinMesh!);
            meshResource = skinned.Mesh;
            importedWeights = skinned.Weights;
        }
        else if (skinMesh != null)
        {
            meshResource = _meshes.from_mesh(skinMesh);
            long savedTopology = data.Get("topology").AsInt64();
            var points = meshResource.Get("vertices").AsVector3Array();
            using var currentSignature = new GArray { meshResource.Get("faces"), points.Length };
            if (savedTopology != 0 && Hash(currentSignature) != savedTopology)
            {
                var legacy = _meshes.from_legacy_mesh(skinMesh);
                var legacyPoints = legacy.Get("vertices").AsVector3Array();
                using var legacySignature = new GArray { legacy.Get("faces"), legacyPoints.Length };
                if (Hash(legacySignature) == savedTopology) meshResource = legacy;
            }
        }
        var mesh = new ModelMeshOperations.Snapshot(meshResource);
        if (mesh.Faces.Length > 100000 || mesh.Vertices.Length > 100000) return "Growth sources support up to 100,000 vertices/faces. Use a lower-resolution surface.";
        int[] selectedFaces = data.Get("faces").AsInt32Array();
        long signature = Hash(new GArray { meshResource.Get("faces"), mesh.Vertices.Length });
        long key = Hash(new GArray { signature, selectedFaces, Get(settings, "density"), Get(settings, "seed"), Get(settings, "spacing"), Get(settings, "arrangement"), Get(settings, "rows"), Get(settings, "candidate_multiplier"), source.Get("skin_mesh"), binding != null ? binding.Get("revision") : 0 });
        var existing = data.Get("roots").AsGodotArray();
        int[] CollisionIndices()
        {
            // A packed index array is substantially smaller than a
            // dictionary per triangle. Keep a firm native BVH input budget.
            const int limit = 300000;
            var indices = new List<int>(Math.Min(limit, mesh.Faces.Length * 3));
            for (int f = 0; f < mesh.Faces.Length; f++)
            {
                var face = mesh.Faces[f]; var corners = mesh.Triangles(f);
                for (int i = 0; i + 2 < corners.Length; i += 3)
                {
                    int a = face[corners[i]], b = face[corners[i+1]], c = face[corners[i+2]];
                    if ((uint)a >= (uint)mesh.Vertices.Length || (uint)b >= (uint)mesh.Vertices.Length ||
                        (uint)c >= (uint)mesh.Vertices.Length || a == b || b == c || a == c ||
                        !mesh.Vertices[a].IsFinite() || !mesh.Vertices[b].IsFinite() || !mesh.Vertices[c].IsFinite()) continue;
                    if (indices.Count >= limit) return Array.Empty<int>();
                    indices.Add(a); indices.Add(b); indices.Add(c);
                }
            }
            return indices.ToArray();
        }
        if (key == data.Get("generation_key").AsInt64() && existing.Count > 0)
        {
            data.Set("source_valid", true); data.Set("error", "");
            if (data.Get("collision_indices").AsInt32Array().Length == 0 &&
                !data.GetMeta("growth_collision_prepared", false).AsBool())
            {
                data.Set("collision_indices", CollisionIndices());
                data.SetMeta("growth_collision_prepared", true);
            }
            // Skin weights can change without changing the mesh topology or
            // the identity of the source mesh resource. Keep existing groom
            // roots and edits, but refresh their skin attachment when that
            // happens instead of retaining the original weights indefinitely.
            if (importedWeights != null && Hash(importedWeights) != Hash(data.Get("source_weights")))
            {
                data.Set("source_weights", importedWeights);
                data.Set("render_cache", default(Variant));
                data.Set("revision", data.Get("revision").AsInt64() + 1);
            }
            SyncAttachment();
            if (!data.Get("source_points").AsVector3Array().SequenceEqual(mesh.Vertices))
            {
                data.Set("source_points", mesh.Vertices); data.Set("render_cache", default(Variant)); Dict(data, "candidate_grid").Clear(); data.Set("revision", data.Get("revision").AsInt64() + 1);
                foreach (var row in existing) { var root = row.AsGodotDictionary(); var frame = point_frame(data, root, mesh.Vertices); root["position"] = frame.Origin; root["normal"] = frame.Basis.Y; }
            }
            return "";
        }
        if (data.Get("topology").AsInt64() != 0 && data.Get("topology").AsInt64() != signature)
        { data.Set("source_valid", false); return "Source topology changed. Regenerate to reset old attachments/groom, then choose the new face region. Existing data is preserved until you confirm regeneration."; }
        var mapping = new Dictionary<int, int>();
        if (skinMesh != null && selectedFaces.Length > 0)
        {
            var editable = new ModelMeshOperations.Snapshot(editableResource); var lookup = new Dictionary<string, int>();
            Transform3D transform = binding != null && binding.Get("rigid_bone_id").AsString().Length == 0 ? binding.Get("mesh_to_rig").AsTransform3D() : Transform3D.Identity;
            var minimum = Vector3.Zero; var maximum = Vector3.Zero; bool firstVertex = true;
            foreach (var vertex in mesh.Vertices)
            {
                if (!vertex.IsFinite()) continue;
                if (firstVertex) { minimum = maximum = vertex; firstVertex = false; continue; }
                minimum = new Vector3(Math.Min(minimum.X,vertex.X),Math.Min(minimum.Y,vertex.Y),Math.Min(minimum.Z,vertex.Z));
                maximum = new Vector3(Math.Max(maximum.X,vertex.X),Math.Max(maximum.Y,vertex.Y),Math.Max(maximum.Z,vertex.Z));
            }
            if (firstVertex) { const string message = "The skinned surface has no finite vertices."; data.Set("error", message); return message; }
            double extent = Math.Max((double)maximum.X - minimum.X, Math.Max((double)maximum.Y - minimum.Y, (double)maximum.Z - minimum.Z));
            double fallbackTolerance = extent > 0 ? extent * 1e-6 : 1e-12;
            static double AxisTolerance(double extent, double fallback) => extent > 0 ? extent * 1e-6 : fallback;
            double toleranceX=AxisTolerance((double)maximum.X-minimum.X,fallbackTolerance);
            double toleranceY=AxisTolerance((double)maximum.Y-minimum.Y,fallbackTolerance);
            double toleranceZ=AxisTolerance((double)maximum.Z-minimum.Z,fallbackTolerance);
            string CoordinateKey(double value)
            {
                double rounded = Math.Round(value);
                // Formatting negative zero separately would make equivalent
                // transformed vertices fall into different matching keys.
                return (rounded == 0 ? 0 : rounded).ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            }
            string VertexKey(Vector3 point) => string.Join(",", new[] {
                CoordinateKey(((double)point.X - minimum.X) / toleranceX),
                CoordinateKey(((double)point.Y - minimum.Y) / toleranceY),
                CoordinateKey(((double)point.Z - minimum.Z) / toleranceZ) });
            string FaceKey(Vector3 a, Vector3 b, Vector3 c)
            {
                string[] keys = { VertexKey(a), VertexKey(b), VertexKey(c) };
                Array.Sort(keys, StringComparer.Ordinal);
                return string.Join(":", keys);
            }
            for (int f = 0; f < editable.Faces.Length; f++)
            {
                int[] corners = editable.Triangles(f), face = editable.Faces[f];
                for (int i = 0; i < corners.Length; i += 3)
                {
                    var a = transform * editable.Vertices[face[corners[i]]];
                    var b = transform * editable.Vertices[face[corners[i + 1]]];
                    var c = transform * editable.Vertices[face[corners[i + 2]]];
                    if (a.IsFinite() && b.IsFinite() && c.IsFinite()) lookup[FaceKey(a,b,c)] = f;
                }
            }
            for (int f = 0; f < mesh.Faces.Length; f++) { int[] face = mesh.Faces[f]; mapping[f] = lookup.GetValueOrDefault(FaceKey(mesh.Vertices[face[0]], mesh.Vertices[face[1]], mesh.Vertices[face[2]]), -1); }
        }
        var triangles = new Godot.Collections.Array<Settings>(); var cumulative = new List<double>(); double area = 0; var faceMask = new HashSet<int>(selectedFaces);
        for (int f = 0; f < mesh.Faces.Length; f++)
        {
            int faceId = mapping.GetValueOrDefault(f, f); if (selectedFaces.Length > 0 && !faceMask.Contains(faceId)) continue;
            int[] corners = mesh.Triangles(f), face = mesh.Faces[f];
            for (int i = 0; i < corners.Length; i += 3)
            {
                var ids = new Vector3I(face[corners[i]], face[corners[i + 1]], face[corners[i + 2]]); Vector3 a = mesh.Vertices[ids.X], b = mesh.Vertices[ids.Y], c = mesh.Vertices[ids.Z];
                if (!a.IsFinite() || !b.IsFinite() || !c.IsFinite()) continue;
                double ux=(double)b.X-a.X,uy=(double)b.Y-a.Y,uz=(double)b.Z-a.Z;
                double vx=(double)c.X-a.X,vy=(double)c.Y-a.Y,vz=(double)c.Z-a.Z;
                double nx=uy*vz-uz*vy,ny=uz*vx-ux*vz,nz=ux*vy-uy*vx;
                double size=Math.Sqrt(nx*nx+ny*ny+nz*nz)*.5;
                if (!double.IsFinite(size) || size <= 0) continue; area += size; cumulative.Add(area); triangles.Add(new Settings { ["indices"] = ids, ["face"] = faceId, ["normal"] = mesh.Normal(f) });
            }
        }
        if (triangles.Count == 0) { const string message = "The selected surface contains no usable triangles."; data.Set("error", message); return message; }
        double density=Get(settings,"density",35).AsDouble(),multiplier=Get(settings,"candidate_multiplier",2).AsDouble();
        if(!double.IsFinite(area)||!double.IsFinite(density)||density<0||!double.IsFinite(multiplier))
        { const string message="Growth density and surface area must be finite.";data.Set("error",message);return message; }
        double requested = Math.Ceiling(area * density), count = Math.Ceiling(requested * Math.Clamp(multiplier, 1, 4));
        if (count > 20000) { string message = $"Requested {count:0} candidate roots; the limit is 20000. Lower density or reserve multiplier."; data.Set("error", message); return message; }
        int candidates = (int)count; using var rng = new RandomNumberGenerator { Seed = unchecked((ulong)Get(settings, "seed", 31).AsInt64()) };
        var roots = new List<GeneratedRoot>(); float gridSize = data.Get("grid_size").AsSingle(); double spacing = Get(settings, "spacing", 0).AsDouble(); var grid = new Dictionary<(long X,long Y,long Z), List<Vector3>>();
        bool ordered = Get(settings, "arrangement", 0).AsInt32() == 1; Aabb bounds = _meshes.bounds(meshResource); Vector3 rowNormal = triangles[0]["normal"].AsVector3();
        int depth = (int)rowNormal.Abs().MaxAxisIndex(), uAxis = (depth + 1) % 3, vAxis = (depth + 2) % 3, rows = Math.Max(1, Get(settings, "rows", 4).AsInt32()), columns = Math.Max(1, (int)Math.Ceiling((double)candidates / rows));
        if (ordered && (long)candidates * triangles.Count > 2000000) return "Ordered rows exceed the two-million-triangle-query budget. Reduce density or use a smaller face region.";
        for (int i = 0; i < candidates; i++)
        {
            double sample = rng.Randf() * area; int low = 0, high = cumulative.Count - 1;
            while (low < high) { int middle = (low + high) / 2; if (cumulative[middle] < sample) low = middle + 1; else high = middle; }
            var triangle = triangles[low]; double u = Math.Sqrt(rng.Randf()), v = rng.Randf(); var bary = new Vector3((float)(1 - u), (float)(u * (1 - v)), (float)(u * v));
            Vector3I ids = triangle["indices"].AsVector3I(); Vector3 point = mesh.Vertices[ids.X] * bary.X + mesh.Vertices[ids.Y] * bary.Y + mesh.Vertices[ids.Z] * bary.Z;
            if (ordered)
            {
                Vector3 origin = bounds.Position; origin[depth] -= Math.Max(1, bounds.Size[depth]); origin[uAxis] += (float)(bounds.Size[uAxis] * ((double)(i % rows) + .5) / rows); origin[vAxis] += (float)(bounds.Size[vAxis] * ((double)(i / rows) + .5) / columns);
                Vector3 direction = Vector3.Zero; direction[depth] = 1; float nearest = float.PositiveInfinity; bool found = false;
                foreach (var candidate in triangles)
                {
                    Vector3I at = candidate["indices"].AsVector3I(); Variant hit = Geometry3D.RayIntersectsTriangle(origin, direction, mesh.Vertices[at.X], mesh.Vertices[at.Y], mesh.Vertices[at.Z]);
                    if (hit.VariantType == Variant.Type.Nil || origin.DistanceSquaredTo(hit.AsVector3()) >= nearest) continue;
                    point = hit.AsVector3(); nearest = origin.DistanceSquaredTo(point); ids = at; triangle = candidate; found = true;
                }
                if (!found) continue;
                Vector3 a = mesh.Vertices[ids.X], b = mesh.Vertices[ids.Y] - a, c = mesh.Vertices[ids.Z] - a, offset = point - a;
                static double Dot(Vector3 left, Vector3 right) => (double)left.X*right.X+(double)left.Y*right.Y+(double)left.Z*right.Z;
                double bb=Dot(b,b),cc=Dot(c,c),bc=Dot(b,c),ob=Dot(offset,b),oc=Dot(offset,c);
                double denominator = bb * cc - bc * bc;
                if(!double.IsFinite(denominator)||denominator<=bb*cc*1e-12)continue;
                double y = (cc*ob-bc*oc)/denominator, z = (bb*oc-bc*ob)/denominator;
                bary = new Vector3((float)(1 - y - z), (float)y, (float)z);
            }
            bool allowed = true;
            if (spacing > 0)
            {
                if (!RootCell(point, spacing, out var cell))
                {
                    const string message = "Root spacing is too small for the surface coordinates.";
                    data.Set("error", message);
                    return message;
                }
                for (int x = -1; x <= 1; x++) for (int y = -1; y <= 1; y++) for (int z = -1; z <= 1; z++)
                    if (grid.TryGetValue((cell.X+x,cell.Y+y,cell.Z+z), out var nearby)) foreach (Vector3 other in nearby) if (RootDistanceSquared(other, point) < spacing * spacing) allowed = false;
                if (allowed) { if (!grid.TryGetValue(cell, out var nearby)) grid[cell] = nearby = new List<Vector3>(); nearby.Add(point); }
            }
            var random = new Vector4(rng.Randf(), rng.Randf(), rng.Randf(), rng.Randf());
            if (allowed) { RootCell(point, gridSize, out var rootCell); roots.Add(new GeneratedRoot(new Settings { ["id"] = i, ["triangle"] = ids, ["face"] = triangle["face"], ["bary"] = bary, ["normal"] = triangle["normal"], ["random"] = random, ["position"] = point, ["density_rank"] = rng.Randf() }, rootCell, i)); }
        }
        roots.Sort((a, b) => { int result = a.Cell.X.CompareTo(b.Cell.X); if (result == 0) result = a.Cell.Y.CompareTo(b.Cell.Y); if (result == 0) result = a.Cell.Z.CompareTo(b.Cell.Z); return result == 0 ? a.Id.CompareTo(b.Id) : result; });
        data.Set("collision_indices", CollisionIndices());
        data.SetMeta("growth_collision_prepared", true);
        data.Set("surface_triangles", triangles); data.Set("roots", new Godot.Collections.Array<Settings>(roots.Select(root => root.Data))); data.Set("topology", signature); data.Set("source_points", mesh.Vertices); data.Set("generation_key", key);
        var sourceWeights = importedWeights ?? new Godot.Collections.Array<Settings>();
        if (skinMesh != null && importedWeights == null)
        {
            // Keep the prior vertex layout for existing grooms so their root
            // triangle indices and edits remain stable until regeneration.
            var lookup = new Dictionary<Vector3, Settings>();
            for (int surface = 0; surface < skinMesh.GetSurfaceCount(); surface++)
            {
                using var arrays = skinMesh.SurfaceGetArrays(surface);
                if (arrays.Count <= (int)Mesh.ArrayType.Index || arrays[(int)Mesh.ArrayType.Vertex].VariantType != Variant.Type.PackedVector3Array) continue;
                var vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                var bones = arrays[(int)Mesh.ArrayType.Bones].VariantType == Variant.Type.PackedInt32Array ? arrays[(int)Mesh.ArrayType.Bones].AsInt32Array() : Array.Empty<int>();
                var weights = arrays[(int)Mesh.ArrayType.Weights].VariantType == Variant.Type.PackedFloat32Array ? arrays[(int)Mesh.ArrayType.Weights].AsFloat32Array() : Array.Empty<float>();
                int width = vertices.Length > 0 && weights.Length % vertices.Length == 0 && weights.Length == bones.Length ? weights.Length / vertices.Length : 0;
                for (int index = 0; index < vertices.Length; index++)
                {
                    if (!vertices[index].IsFinite()) continue;
                    var influences = new Settings();
                    for (int k = 0; k < width; k++)
                    {
                        int slot = index * width + k;
                        if (bones[slot] >= 0 && float.IsFinite(weights[slot]) && weights[slot] > 0)
                            influences[bones[slot]] = influences.GetValueOrDefault(bones[slot], 0f).AsSingle() + weights[slot];
                    }
                    lookup[vertices[index]] = influences;
                }
            }
            foreach (var vertex in mesh.Vertices) sourceWeights.Add(lookup.TryGetValue(vertex, out var influences) ? influences : new Settings());
        }
        data.Set("source_weights", sourceWeights); data.SetMeta("growth_skin_seams", preserveSkinSeams); data.Set("source_valid", true); Dict(data, "candidate_grid").Clear(); data.Set("render_cache", default(Variant)); data.Set("error", ""); data.Set("generated_usec", Time.GetTicksUsec() - start);
        SyncAttachment();
        return "";
    }
}
