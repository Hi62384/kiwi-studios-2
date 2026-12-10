using System;
using System.Collections.Generic;
using Godot;
using Settings = Godot.Collections.Dictionary;
using GArray = Godot.Collections.Array;

internal sealed class PowderSurfaceWear
{
    internal const string StateKey = "powder_surface_wear";
    internal const int MaxCells = 4096;
    private const int MaxVertices = 150000;
    private const float Quantum = .0005f;
    private readonly Dictionary<string, CollisionCache> _collision = new(StringComparer.Ordinal);
    private readonly Dictionary<ulong, VisualCache> _visuals = new();

    private sealed class Field
    {
        internal float Size, Limit;
        internal readonly Dictionary<Vector3I, Vector3> Cells = new();
        internal ulong Hash;
        internal Vector3 Sample(Vector3 point) => SampleCells(Cells, Size, point).LimitLength(Limit);
    }

    private sealed class CollisionCache
    {
        internal ConcavePolygonShape3D Shape = null!;
        internal Vector3[] Rest = Array.Empty<Vector3>();
        internal ulong Hash;
        internal Field? Field;
    }

    private sealed class VisualCache
    {
        internal MeshInstance3D Node = null!;
        internal Mesh Original = null!;
        internal ArrayMesh Result = null!;
        internal ulong Hash;
        internal string Actor = "";
    }

    private static Variant Get(Settings data, string key, Variant fallback = default) =>
        data.TryGetValue(key, out var value) ? value : fallback;

    internal static bool Eligible(Settings config) =>
        Get(config, "powder_erodible", false).AsBool() && Get(config, "collision", false).AsBool() &&
        Get(config, "body_mode", 0).AsInt32() == 1 && Get(config, "type", 0).AsInt32() is 0 or 2 &&
        Get(config, "shape", 0).AsInt32() == 6;

    private static bool Cell(Vector3 point, float size, out Vector3I cell)
    {
        cell = default;
        if (!point.IsFinite() || !float.IsFinite(size) || size <= 0) return false;
        Vector3 scaled = point / size;
        if (!scaled.IsFinite() || scaled.Abs().X > 1000000000 || scaled.Abs().Y > 1000000000 || scaled.Abs().Z > 1000000000)
            return false;
        cell = new Vector3I((int)Math.Floor(scaled.X), (int)Math.Floor(scaled.Y), (int)Math.Floor(scaled.Z));
        return true;
    }

    // A bounded, actor-local wear field. Each cell stores a cumulative inward
    // displacement vector. Original triangles and authored meshes are never edited.
    internal static bool Add(Settings state, string actor, Vector3 point, Vector3 inward, double energy, Settings config)
    {
        double rate = Get(config, "powder_wear_rate", .02).AsDouble();
        float limit = Get(config, "powder_wear_limit", .1).AsSingle();
        float size = Get(config, "powder_wear_cell", .1).AsSingle();
        if (!Eligible(config) || !double.IsFinite(rate) || rate <= 0 || !double.IsFinite(energy) || energy <= 0 ||
            !float.IsFinite(limit) || limit <= 0 || !inward.IsFinite() || inward.IsZeroApprox() || !Cell(point, size, out var key)) return false;
        using var fields = Get(state, StateKey, new Settings()).AsGodotDictionary();
        if (!fields.TryGetValue(actor, out var stored))
            fields[actor] = stored = new Settings { ["size"] = size, ["limit"] = limit, ["cells"] = new Settings() };
        using var field = stored.AsGodotDictionary();
        if (Math.Abs(field["size"].AsSingle() - size) > 1e-6) return false;
        field["limit"] = limit;
        using var cells = field["cells"].AsGodotDictionary();
        int count = Get(state, "powder_wear_count", 0).AsInt32();
        bool known = cells.TryGetValue(key, out var previous);
        if (!known && count >= MaxCells)
        {
            state["powder_wear_warning"] = "Surface abrasion cell budget reached. Increase wear cell size or reduce affected area.";
            return false;
        }
        // Rate has units of local displacement per joule. Bound each hit and
        // the total depth so prolonged contact cannot invert the entire surface.
        float depth = (float)Math.Min(limit, energy * rate);
        Vector3 next = ((known ? previous.AsVector3() : Vector3.Zero) + inward.Normalized() * depth).LimitLength(limit);
        if (!next.IsFinite()) return false;
        cells[key] = next;
        if (!known) state["powder_wear_count"] = count + 1;
        state[StateKey] = fields;
        return true;
    }

    internal void Collect(KiwiTimelinePhysics controller, GArray batches, Settings configs)
    {
        foreach (var item in batches)
        {
            using var batch = item.AsGodotDictionary();
            if (!batch["moving"].AsBool()) continue;
            using var state = batch["state"].AsGodotDictionary();
            using var settings = batch["settings"].AsGodotDictionary();
            double restore = Get(settings, "powder_restore_surface_at", -1).AsDouble();
            if (restore >= 0 && Get(state, "powder_time", 0).AsDouble() >= restore && !Get(state, "powder_wear_restored", false).AsBool())
            {
                state.Remove(StateKey); state["powder_wear_count"] = 0; state["powder_wear_restored"] = true;
                state.Remove("powder_wear_warning");
                continue;
            }
            if (!Get(settings, "powder_erosion", true).AsBool()) continue;
            using var supports = Get(state, "powder_supports", new Settings()).AsGodotDictionary();
            foreach (var support in supports.Values)
            {
                using var hit = support.AsGodotDictionary();
                double energy = Get(hit, "powder_wear_energy", 0).AsDouble();
                if (!(energy > 0)) continue;
                string id = Get(hit, "actor", "").AsString();
                if (!configs.TryGetValue(id, out var configValue) || !controller.states.TryGetValue(id, out var targetValue)) continue;
                using var config = configValue.AsGodotDictionary();
                if (!Eligible(config)) continue;
                using var target = targetValue.AsGodotDictionary();
                if (!Get(target, "active", false).AsBool() || Get(target, "destruction_detached", false).AsBool()) continue;
                Transform3D pose = target["pose"].AsTransform3D();
                if (!pose.IsFinite() || Math.Abs(pose.Basis.Determinant()) < 1e-8) continue;
                var point = pose.AffineInverse() * hit["point"].AsVector3();
                var inward = -(pose.Basis.Transposed() * hit["normal"].AsVector3()).Normalized();
                Add(state, id, point, inward, energy, config);
            }
            string warning = Get(state, "powder_wear_warning", "").AsString();
            if (warning.Length > 0) controller._warn(warning);
        }
    }

    private static Vector3 SampleCells(Dictionary<Vector3I, Vector3> cells, float size, Vector3 point)
    {
        if (!Cell(point - Vector3.One * (size * .5f), size, out var origin)) return Vector3.Zero;
        Vector3 fraction = point / size - Vector3.One * .5f - new Vector3(origin.X, origin.Y, origin.Z);
        Vector3 sum = Vector3.Zero;
        for (int x = 0; x <= 1; x++)
        for (int y = 0; y <= 1; y++)
        for (int z = 0; z <= 1; z++)
        {
            if (!cells.TryGetValue(origin + new Vector3I(x, y, z), out var value)) continue;
            float weight = (x == 0 ? 1 - fraction.X : fraction.X) *
                (y == 0 ? 1 - fraction.Y : fraction.Y) * (z == 0 ? 1 - fraction.Z : fraction.Z);
            sum += value * weight;
        }
        return sum;
    }

    private static Dictionary<string, Field> Fields(Settings states)
    {
        var result = new Dictionary<string, Field>(StringComparer.Ordinal);
        foreach (var entry in states.Values)
        {
            using var state = entry.AsGodotDictionary();
            if (!state.TryGetValue(StateKey, out var stored)) continue;
            using var fields = stored.AsGodotDictionary();
            foreach (var row in fields)
            {
                using var field = row.Value.AsGodotDictionary();
                string actor = row.Key.AsString();
                float size = field["size"].AsSingle(), limit = field["limit"].AsSingle();
                if (!(size > 0 && limit > 0) || !float.IsFinite(size) || !float.IsFinite(limit)) continue;
                if (!result.TryGetValue(actor, out var target))
                    result[actor] = target = new Field { Size = size, Limit = limit };
                if (Math.Abs(target.Size - size) > 1e-6f) continue;
                target.Limit = Math.Max(target.Limit, limit);
                using var cells = field["cells"].AsGodotDictionary();
                foreach (var cell in cells)
                {
                    var key = cell.Key.AsVector3I();
                    var delta = cell.Value.AsVector3();
                    if (!delta.IsFinite() || !target.Cells.ContainsKey(key) && target.Cells.Count >= MaxCells) continue;
                    target.Cells[key] = (target.Cells.GetValueOrDefault(key) + delta).LimitLength(target.Limit);
                }
            }
        }
        foreach (var field in result.Values)
        {
            // Sub-millimetre changes accumulate in the stored field, but native
            // triangle acceleration structures need not rebuild for each hit.
            var keys = new List<Vector3I>(field.Cells.Keys);
            ulong hash = 1469598103934665603UL;
            foreach (var key in keys)
            {
                var quantized = field.Cells[key].Snapped(Vector3.One * Quantum);
                if (quantized.IsZeroApprox()) { field.Cells.Remove(key); continue; }
                field.Cells[key] = quantized;
                hash = unchecked((hash ^ (uint)key.GetHashCode()) * 1099511628211UL);
                hash = unchecked((hash ^ (uint)quantized.GetHashCode()) * 1099511628211UL);
            }
            field.Hash = field.Cells.Count == 0 ? 0 : unchecked(hash ^ (uint)field.Size.GetHashCode() ^ ((ulong)(uint)field.Limit.GetHashCode() << 32));
        }
        return result;
    }

    internal void ApplyCollision(KiwiTimelinePhysics controller)
    {
        var fields = Fields(controller.states);
        var keys = new HashSet<string>(_collision.Keys, StringComparer.Ordinal);
        keys.UnionWith(fields.Keys);
        foreach (string id in keys)
        {
            if (!controller.world.bodies.TryGetValue(id, out var bodyValue)) { _collision.Remove(id); continue; }
            using var body = bodyValue.AsGodotDictionary();
            if (body["shape"].AsGodotObject() is not ConcavePolygonShape3D shape) continue;
            fields.TryGetValue(id, out var field);
            ulong hash = field?.Hash ?? 0;
            if (!_collision.TryGetValue(id, out var cache) || !GodotObject.IsInstanceValid(cache.Shape) || cache.Shape.GetInstanceId() != shape.GetInstanceId())
            {
                if (hash == 0) continue;
                var rest = shape.GetFaces();
                if (rest.Length > MaxVertices)
                {
                    controller._warn("Powder surface abrasion supports up to 150,000 collision vertices per surface.");
                    continue;
                }
                _collision[id] = cache = new CollisionCache { Shape = shape, Rest = rest };
            }
            if (cache.Hash == hash) continue;
            var faces = (Vector3[])cache.Rest.Clone();
            if (hash != 0 && field != null)
                for (int i = 0; i < faces.Length; i++) faces[i] += field.Sample(faces[i]);
            shape.SetFaces(faces);
            cache.Hash = hash; cache.Field = hash == 0 ? null : field;
        }
    }

    internal Vector3 Offset(string actor, Vector3 point) =>
        _collision.TryGetValue(actor, out var cache) && cache.Field != null ? cache.Field.Sample(point) : Vector3.Zero;

    internal void ApplyVisual(KiwiTimelinePhysics controller, double time)
    {
        var fields = Fields(controller.display_states);
        var live = new HashSet<ulong>();
        foreach (var (id, field) in fields)
        {
            if (field.Hash == 0 || !controller.prototypes.TryGetValue(id, out var prototypeValue)) continue;
            using var prototype = prototypeValue.AsGodotDictionary();
            var actor = prototype["actor"].As<ActorData>();
            using var config = KiwiPhysicsSettings.sample(actor, controller._local(actor, time));
            if (!Eligible(config)) continue;
            using var geometry = prototype["geometry"].AsGodotDictionary();
            foreach (var entry in geometry["meshes"].AsGodotArray())
            {
                using var item = entry.AsGodotDictionary();
                if (item["node"].AsGodotObject() is not MeshInstance3D node || !GodotObject.IsInstanceValid(node) ||
                    item["skin"].AsGodotObject() is Skin || item["original"].AsGodotObject() is not Mesh original) continue;
                ulong key = node.GetInstanceId();
                if (_visuals.TryGetValue(key, out var saved) && saved.Hash == field.Hash)
                { node.SetMeta("kiwi_powder_original", saved.Original); node.Mesh = saved.Result; live.Add(key); continue; }
                var transform = item["local"].AsTransform3D();
                if (!transform.IsFinite() || Math.Abs(transform.Basis.Determinant()) < 1e-8) continue;
                var surfaces = item["surfaces"].AsGodotArray();
                int vertexCount = 0;
                foreach (var surface in surfaces) vertexCount += surface.AsGodotArray()[(int)Mesh.ArrayType.Vertex].AsVector3Array().Length;
                if (vertexCount > MaxVertices) continue;
                var mesh = new ArrayMesh();
                mesh.SetMeta("kiwi_physics_mesh", true);
                mesh.SetMeta("kiwi_powder_wear", true);
                for (int i = 0; i < surfaces.Count; i++)
                {
                    using var arrays = surfaces[i].AsGodotArray().Duplicate(true);
                    var vertices = arrays[(int)Mesh.ArrayType.Vertex].AsVector3Array();
                    var inverse = transform.AffineInverse();
                    for (int vertex = 0; vertex < vertices.Length; vertex++)
                    {
                        var point = transform * vertices[vertex];
                        vertices[vertex] = inverse * (point + field.Sample(point));
                    }
                    arrays[(int)Mesh.ArrayType.Vertex] = vertices;
                    RecalculateNormals(arrays, vertices);
                    mesh.AddSurfaceFromArrays(Mesh.PrimitiveType.Triangles, arrays);
                    if (i < original.GetSurfaceCount()) mesh.SurfaceSetMaterial(i, original.SurfaceGetMaterial(i));
                }
                if (mesh.GetSurfaceCount() == 0) { mesh.Dispose(); continue; }
                node.SetMeta("kiwi_powder_original", original);
                node.Mesh = mesh;
                _visuals[key] = new VisualCache { Actor = id, Node = node, Original = original, Result = mesh, Hash = field.Hash };
                live.Add(key);
            }
        }
        var expired = new List<ulong>();
        foreach (var (key, cached) in _visuals)
            if (!live.Contains(key))
            {
                if (GodotObject.IsInstanceValid(cached.Node)) { if (cached.Node.Mesh == cached.Result) cached.Node.Mesh = cached.Original; cached.Node.RemoveMeta("kiwi_powder_original"); }
                expired.Add(key);
            }
        foreach (ulong key in expired) _visuals.Remove(key);
    }

    private static void RecalculateNormals(GArray arrays, Vector3[] vertices)
    {
        var normal = new Vector3[vertices.Length];
        var previous = arrays[(int)Mesh.ArrayType.Normal].VariantType == Variant.Type.Nil ? Array.Empty<Vector3>() : arrays[(int)Mesh.ArrayType.Normal].AsVector3Array();
        var indices = arrays[(int)Mesh.ArrayType.Index].VariantType == Variant.Type.Nil ? Array.Empty<int>() : arrays[(int)Mesh.ArrayType.Index].AsInt32Array();
        int count = indices.Length > 0 ? indices.Length : vertices.Length;
        for (int i = 0; i + 2 < count; i += 3)
        {
            int a = indices.Length > 0 ? indices[i] : i, b = indices.Length > 0 ? indices[i+1] : i+1, c = indices.Length > 0 ? indices[i+2] : i+2;
            if ((uint)a >= (uint)vertices.Length || (uint)b >= (uint)vertices.Length || (uint)c >= (uint)vertices.Length) continue;
            var face = (vertices[c] - vertices[a]).Cross(vertices[b] - vertices[a]);
            if (previous.Length == vertices.Length && face.Dot(previous[a] + previous[b] + previous[c]) < 0) face = -face;
            normal[a] += face; normal[b] += face; normal[c] += face;
        }
        for (int i = 0; i < normal.Length; i++)
            normal[i] = normal[i].IsZeroApprox() && previous.Length == normal.Length ? previous[i] : normal[i].Normalized();
        arrays[(int)Mesh.ArrayType.Normal] = normal;
        // Existing tangent frames no longer match the displaced geometry.
        arrays[(int)Mesh.ArrayType.Tangent] = default(Variant);
    }

    internal static Vector3 SampleForTest(Settings state, string actor, Vector3 point)
    {
        using var states = new Settings { ["source"] = state };
        return Fields(states).TryGetValue(actor, out var field) ? field.Sample(point) : Vector3.Zero;
    }

    internal void RestoreVisuals()
    {
        foreach (var cached in _visuals.Values)
            if (GodotObject.IsInstanceValid(cached.Node)) { if (cached.Node.Mesh == cached.Result) cached.Node.Mesh = cached.Original; cached.Node.RemoveMeta("kiwi_powder_original"); }
        _visuals.Clear();
    }

    internal void Reset() { RestoreVisuals(); _collision.Clear(); }
}
